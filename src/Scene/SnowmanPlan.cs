namespace CatsLandscape.Scene;

/// <summary>
/// The snowman that the cats build together: on which hill, at which place, with which balls, and who
/// works on it. There is only one at a time. What is done stays done, also when other cats go on with it.
/// </summary>
public sealed partial class SnowmanPlan
{
    /// <summary>In cat pixels. Cats that don't work on it don't sit or play this close to it.</summary>
    public const float WorkRoom = 45;

    private const int MostWorkers = 2;
    // From the place of the snowman to a ball that is still good for it, in cat pixels.
    private const float FarthestBall = 150;
    // From the edge of the picture to the snowman.
    private const int Aside = 95;
    private const int MostFailures = 10;
    // After so many balls that sank away because they got stuck, they don't make another one.
    private const int MostStuck = 10;
    // Seconds without any progress: while somebody is at work, and in all.
    private const float LongestStandstill = 7 * 60;
    private const float LongestBreak = 30 * 60;
    // The nearest two hills. The others only when there is no good place on these for a while.
    private const int NearHill = SnowScene.LaneCount - 2;
    private const float WaitForNearHill = 3 * 60;
    // How many flakes a ball takes up. A few less than what is allowed, and a few more than what is needed.
    private static readonly int[] MostFlakes = [120, 67, 33];
    private static readonly int[] Enough = [112, 61, 31];

    private readonly SnowScene _scene;
    private readonly Random _random;
    private readonly List<CatMind> _workers = [];
    private readonly List<CatMind> _builders = [];
    private readonly HashSet<CatMind> _lookedAtIt = [];
    // From the bottom up.
    private readonly Snowball?[] _balls = new Snowball?[MostFlakes.Length];

    // A float would stop counting after a few days.
    private double _clock;
    private float _now => (float)_clock;
    private float _next;
    private float _look;
    private readonly float _resume;
    private bool _wasThere;
    // The one that they gave up.
    private Snowman? _refused;
    private Snowball? _stuck;
    private int _stuckCount;

    private int _failures;
    private int _most;
    private float _standstill;
    private float _lastProgress;
    private float _nextWorker;
    private float _finishedAt;
    // How long the whole work should take, and when it would have begun if all of it had gone at that pace.
    private float _duration;
    private float _startedAt;

    public SnowmanPlan(SnowScene scene, Random random)
    {
        _scene = scene;
        _random = random;
        _next = Between(4, 10) * 60;
        // One from an earlier run that isn't finished.
        _resume = Between(1, 2.5f) * 60;
        Stands = PickStands();
    }

    /// <summary>The hill where they are building, or null.</summary>
    public int? Hill { get; private set; }
    /// <summary>The X where it stands or is going to stand.</summary>
    public float Place { get; private set; }
    public Snowman? Snowman => Hill is { } hill ? _scene.Lanes[hill].Balls.Snowman : null;
    /// <summary>How many balls are on their place.</summary>
    public int Stacked => Snowman?.Balls.Count ?? 0;
    public bool IsFinished => Snowman is { IsFinished: true };
    public IReadOnlyList<CatMind> Workers => _workers;
    /// <summary>For how many seconds a finished one stands before a cat jumps on it.</summary>
    public float Stands { get; private set; }
    /// <summary>How many seconds they are ahead, so that they can take their time.</summary>
    public float SecondsAhead => MathF.Max(0, GetPartDone() * _duration - (_now - _startedAt));

    public bool HasWorker(CatMind cat) => _workers.Contains(cat);
    /// <summary>Whether this cat worked on the last one.</summary>
    public bool WasBuiltBy(CatMind cat) => _builders.Contains(cat);
    public bool IsOurs(Snowball ball) => Hill != null && _balls.Contains(ball);
    public bool HasLookedAtIt(CatMind cat) => _lookedAtIt.Contains(cat);
    public void LookAtIt(CatMind cat) => _lookedAtIt.Add(cat);

    /// <summary>One of the three balls, from the bottom up. Null when nobody has made it yet.</summary>
    public Snowball? GetBall(int number) => _balls[number];

    public void Use(int number, Snowball ball)
    {
        _balls[number] = ball;
        ball.MostFlakes = MostFlakes[number];
    }

    /// <summary>A ball can't be rolled to either side. After the second time that one sinks away, and they make another one.</summary>
    public void GetStuck(int number)
    {
        if (_balls[number] is { } ball && ball == _stuck)
        {
            ball.KeepSeconds = 0;
            _balls[number] = null;
            // The next one is a new start. But not for ever, or they would never give up.
            if (++_stuckCount == MostStuck)
            {
                GiveUp();
                return;
            }
            _most = 0;
        }
        _stuck = _balls[number];
        Fail();
    }

    /// <summary>Balls push each other along, so another one that lies between two places would stay in the way. It sinks away.</summary>
    /// <param name="ball">The one that they need there.</param>
    public void ClearWay(Snowball ball, float from, float to)
    {
        foreach (var other in _scene.Lanes[Hill!.Value].Balls.All)
        {
            if (other == ball || other.Snowman != null || other.Position.X + other.Radius < MathF.Min(from, to) || other.Position.X - other.Radius > MathF.Max(from, to))
                continue;
            other.KeepSeconds = 0;
            if (Array.IndexOf(_balls, other) is var number && number >= 0)
                _balls[number] = null;
        }
    }

    /// <summary>Whether a ball is large enough.</summary>
    public bool IsLargeEnough(int number) => !IsOnItsWay(number) && _balls[number] is { IsGone: false } ball && ball.Count >= Enough[number];

    /// <summary>Something didn't work out. After a lot of that they leave it.</summary>
    public void Fail()
    {
        if (++_failures >= MostFailures)
            GiveUp();
    }

    public void Update(float dt)
    {
        _clock += dt;
        UpdateBrought();
        var snowman = _scene.Snowman;
        // One that was finished isn't built again while it falls apart or sinks away.
        if (snowman is { IsFinished: true })
            _refused = snowman;
        if (_wasThere && snowman == null)
        {
            _next = _now + Between(30, 60) * 60;
            Stop();
        }
        else if (Hill is { } hill)
        {
            Go(hill, dt);
        }
        else if (snowman is { IsFinished: false } && snowman != _refused && _now > _resume)
        {
            var lane = Array.FindIndex(_scene.Lanes, p => p.Balls.Snowman == snowman);
            Start(lane, snowman.Base.Position.X);
        }
        else if (snowman == null && _now > _next && _now > _look)
        {
            _look = _now + 5;
            LookForPlace();
        }
        _wasThere = _scene.Snowman != null;
    }

    private void Start(int hill, float place)
    {
        (Hill, Place) = (hill, place);
        _workers.Clear();
        _builders.Clear();
        _lookedAtIt.Clear();
        Array.Clear(_balls);
        (_failures, _stuckCount, _most, _standstill, _lastProgress, _nextWorker, _finishedAt) = (0, 0, 0, 0, _now, _now, float.MaxValue);
        (_broughtCount, _lookForBall) = (0, _now);
        Stands = PickStands();
        SortBalls(_scene.Lanes[hill]);
        _duration = Between(12, 17) * 60;
        // The rest of one that somebody else began.
        _startedAt = _now - (Stacked > 0 ? GetPartDone() * _duration : 0);
    }

    private void Stop()
    {
        Hill = null;
        _workers.Clear();
        Array.Clear(_balls);
    }

    /// <summary>What is there already sinks away by itself after some time.</summary>
    private void GiveUp()
    {
        _refused = _scene.Snowman;
        _next = _now + Between(15, 30) * 60;
        Stop();
    }

    /// <summary>How much of the work is done, from 0 to 1.</summary>
    private float GetPartDone()
    {
        float GetSize(int number) => MathF.Min(1, CountIn(number) / (float)Enough[number]);
        return Stacked switch
        {
            0 => 0.3f * GetSize(0),
            1 => 0.35f + 0.15f * GetSize(1) + 0.08f * GetSize(2),
            2 => 0.65f + 0.08f * GetSize(2),
            _ => 0.9f
        };
    }

    /// <summary>The flakes in a ball. One that is still on its way doesn't count yet.</summary>
    private int CountIn(int number) => IsOnItsWay(number) ? 0 : _balls[number]?.Count ?? 0;

    private void Go(int hill, float dt)
    {
        var lane = _scene.Lanes[hill];
        SortBalls(lane);

        // It doesn't sink away while they are still at it, and nobody else plays with the balls.
        if (!IsFinished)
            Snowman?.Touch();
        foreach (var ball in _balls)
            ball?.Touch();

        var done = 1000 * Stacked + (Snowman is { HasFace: true } ? 1000 : 0) + (IsFinished ? 1000 : 0);
        for (var i = Stacked; i < _balls.Length; i++)
            done += CountIn(i);
        if (done > _most)
            (_most, _failures, _standstill, _lastProgress) = (done, 0, 0, _now);
        else if (_workers.Any(p => p.IsAtWork))
            _standstill += dt;
        if (IsFinished)
        {
            _finishedAt = MathF.Min(_finishedAt, _now);
            // They have had a good look at it, or something else came up.
            if (_workers.Count == 0 || _workers.All(p => HasLookedAtIt(p)) || _now > _finishedAt + 120)
                Stop();
            return;
        }
        if (_standstill > LongestStandstill || _now > _lastProgress + LongestBreak)
        {
            GiveUp();
            return;
        }
        FindWorkers(hill);
    }

    /// <summary>Which ball is for what. Others that lie around on this hill are good for it as well.</summary>
    private void SortBalls(Lane lane)
    {
        var stacked = Stacked;
        for (var i = 0; i < _balls.Length; i++)
        {
            if (i < stacked)
                _balls[i] = Snowman!.Balls[i];
            else if (_balls[i] is { } ball && !IsOnItsWay(i) && (!lane.Balls.All.Contains(ball) || ball.Count > Snowman.GetSize(i)!.Value.Most))
                _balls[i] = null;
        }
        if (stacked > 0)
            Place = Snowman!.Base.Position.X;

        var free = lane.Balls.All.Where(p => p.Snowman == null && !_balls.Contains(p) && p.Untouched > 3 && p.KeepSeconds > 0 && p.Count >= Snowball.Smallest && !_scene.Cats.Any(q => q.Mind.IsBusyWith(p))).ToList();
        if (free.Count == 0)
            return;
        var isMissing = false;
        for (var i = stacked; i < (stacked == 0 ? 1 : _balls.Length); i++)
        {
            if (_balls[i] != null)
                continue;
            if (free.Where(p => p.Count <= Snowman.GetSize(i)!.Value.Most && MathF.Abs(p.Position.X - Place) < FarthestBall * lane.PixelSize).MaxBy(p => p.Count) is { } ball)
            {
                Use(i, ball);
                free.Remove(ball);
            }
            else
            {
                isMissing = true;
            }
        }
        // One that is too large or too far away takes up the room of one that they need. That sinks away.
        if (isMissing && free.Count > 0 && !_scene.MayMakeBall(lane))
            free[0].KeepSeconds = 0;
    }

    #region Who works on it

    private void FindWorkers(int hill)
    {
        // One that looks up from its ball goes on with it in a moment.
        _workers.RemoveAll(p => !p.CanStillBuildOn(hill) && Brought?.Cat != p);
        if (_workers.Count >= MostWorkers)
            return;
        if (_now > _lookForBall)
        {
            _lookForBall = _now + 1;
            if (TryBring())
                return;
        }
        if (_now < _nextWorker)
            return;
        var others = _scene.Cats.Select(p => p.Mind).Where(p => !_workers.Contains(p)).ToList();
        var next = PickWorker(others.Where(p => p.CanBuildOn(hill)));
        // Nobody on this hill has time: one comes in from outside, or goes there from another hill.
        if (next == null && _now > _nextWorker + 25)
            next = PickWorker(others.Where(p => p is { IsGone: true, IsFrightened: false })) ?? PickWorker(others.Where(p => p.CanGoAndBuild));
        if (next != null)
            AddWorker(next);
    }

    /// <returns>Whether it is one of them now.</returns>
    private bool AddWorker(CatMind cat)
    {
        if (HasWorker(cat))
            return true;
        if (_workers.Count >= MostWorkers)
            return false;
        _workers.Add(cat);
        if (!_builders.Contains(cat))
            _builders.Add(cat);
        _nextWorker = _now + Between(25, 60);
        return true;
    }

    /// <summary>Whether one of them is busy with a ball that isn't there yet.</summary>
    private bool IsBeingMade(int number) => _workers.Any(p => p.IsMakingBall(number));

    /// <summary>Rather one that has worked on it before, and otherwise a playful one.</summary>
    private CatMind? PickWorker(IEnumerable<CatMind> cats) => cats.MaxBy(p => (_builders.Contains(p) ? 3 : 1) * p.Zeal * Between(0.3f, 1));

    #endregion

    #region Where it comes

    private void LookForPlace()
    {
        var hills = Enumerable.Range(0, SnowScene.LaneCount).Where(p => p >= NearHill || _now > _next + WaitForNearHill)
            .OrderBy(p => (p >= NearHill ? 0 : 1) + _random.NextSingle()).ToList();
        foreach (var hill in hills)
        {
            var lane = _scene.Lanes[hill];
            if (!_scene.MayMakeBall(lane))
                continue;
            var places = new List<float>();
            for (var x = (float)Aside * lane.PixelSize; x < _scene.Width - Aside * lane.PixelSize; x += 4 * lane.PixelSize)
            {
                if (IsGoodPlace(lane, hill, x) && HasRoom(lane, hill, x))
                    places.Add(x);
            }
            if (places.Count == 0)
                continue;
            Start(hill, places[_random.Next(places.Count)]);
            return;
        }
    }

    /// <summary>Picks the good place that is closest to another one, for when the lowest ball is large enough.</summary>
    public bool TryMoveTo(float near)
    {
        if (Hill is not { } hill || Stacked > 0)
            return false;
        var lane = _scene.Lanes[hill];
        for (var distance = 0f; distance < 150 * lane.PixelSize; distance += 2 * lane.PixelSize)
        {
            foreach (var x in (ReadOnlySpan<float>)[near - distance, near + distance])
            {
                if (x < Aside * lane.PixelSize || x > _scene.Width - Aside * lane.PixelSize || !IsGoodPlace(lane, hill, x))
                    continue;
                Place = x;
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether it is level there, no nearer hill is in front of it, and nobody else sits there.</summary>
    private bool IsGoodPlace(Lane lane, int hill, float x)
    {
        var pixel = lane.PixelSize;
        return MathF.Abs(lane.Snow.GetCover(x - 14 * pixel) - lane.Snow.GetCover(x + 14 * pixel)) < 3 * pixel
            && _scene.GetNearerCover(hill, x) > lane.Snow.GetCover(x) + 8 * pixel
            && !_scene.Cats.Any(p => p.LaneIndex == hill && !p.IsAway && p.Speed == 0 && !HasWorker(p.Mind) && MathF.Abs(p.Position.X - x) < WorkRoom * pixel);
    }

    /// <summary>Whether there is enough room on both sides to roll the balls, and to see that.</summary>
    private bool HasRoom(Lane lane, int hill, float x)
    {
        var pixel = lane.PixelSize;
        for (var aside = -75; aside <= 75; aside += 15)
        {
            var at = x + aside * pixel;
            var cover = lane.Snow.GetCover(at);
            if (_scene.GetNearerCover(hill, at) < cover + 5 * pixel || MathF.Abs(lane.Snow.GetCover(at + 8 * pixel) - lane.Snow.GetCover(at - 8 * pixel)) > 0.42f * 16 * pixel)
                return false;
        }
        return true;
    }

    #endregion

    /// <summary>Most of them stand for 10 to 40 minutes: after this time a cat still has to come up with it.</summary>
    private float PickStands() => Between(10, 22) * 60;

    private float Between(float least, float most) => least + (most - least) * _random.NextSingle();
}
