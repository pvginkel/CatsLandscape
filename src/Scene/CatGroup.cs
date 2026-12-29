namespace CatsLandscape.Scene;

/// <summary>
/// Which of the cats are in the picture. Each of them stays for some minutes and is then away for
/// some minutes, so that there are usually three or four.
/// </summary>
public sealed class CatGroup
{
    // With this many or less in the picture, nobody leaves.
    private const int Fewest = 2;
    // How long none of them jumps on another one after the last time, in minutes. After that it takes about 20 more until one
    // gets close enough to a cat that doesn't look, so that it happens about once in 30 to 45 minutes for all of them together.
    private const float SoonestJump = 10;
    private const float LatestJump = 22;
    // How many have to be in the picture for it, because the other one runs off.
    private const int FewestToJump = 3;

    private readonly IReadOnlyList<Cat> _cats;
    private readonly Random _random;
    // Until when each of them stays, or stays away.
    private readonly Dictionary<Cat, float> _until = [];
    // A float would stop counting after a few days.
    private double _clock;
    private float _now => (float)_clock;
    private float _nextArrival;
    private float _untilFollowers;
    private float _nextBall;
    private float _nextJump;
    private int _wanted = 4;

    public CatGroup(SnowScene scene, IReadOnlyList<Cat> cats, Random random)
    {
        _cats = cats;
        _random = random;
        // One by one at the start, and the last ones only later. Another one is the first each time.
        var order = 0;
        foreach (var cat in cats.OrderBy(_ => random.Next()))
            _until[cat] = order++ < _wanted ? 0 : Between(4, 9) * 60;
        _nextBall = Between(1, 5) * 60;
        Plan = new SnowmanPlan(scene, new Random(random.Next()));
        _nextJump = Between(5, 15) * 60;
    }

    /// <summary>The snowman that they build together.</summary>
    public SnowmanPlan Plan { get; }

    /// <summary>Whether one of them can roll a snowball again. All of them together do that only once in a while, and not while two of them build a snowman.</summary>
    public bool IsTimeForBall => _now > _nextBall && Plan.Hill == null;

    public void StartBall() => _nextBall = _now + Between(4, 7.5f) * 60;

    /// <summary>One rolled out of the picture. They don't wait as long as usual with the next one.</summary>
    public void MissBall() => _nextBall = MathF.Min(_nextBall, _now + Between(1, 2.5f) * 60);

    /// <summary>Whether one of them can jump on the back of another one again.</summary>
    public bool IsTimeToJump => _now > _nextJump && CountHere() >= FewestToJump;

    public void StartJump() => _nextJump = _now + Between(SoonestJump, LatestJump) * 60;

    /// <summary>One got such a fright that it ran out of the picture. That takes it a few minutes, whatever happens there meanwhile.</summary>
    public void KeepAway(Cat cat) => _until[cat] = _now + Between(2, 5) * 60;

    /// <summary>How many cats may join the first one at the mouse. Not always the same, also when it hangs still for long.</summary>
    public int Followers { get; private set; } = 1;

    public void Update(float dt, float mouseRest)
    {
        _clock += dt;
        Plan.Update(dt);
        _untilFollowers -= dt;
        if (mouseRest > 0 && _untilFollowers > 0)
            return;
        _untilFollowers = Between(60, 180);
        Followers = _random.Next(20) switch { < 3 => 0, < 13 => 1, _ => 2 };
    }

    /// <summary>Whether a cat that is away can come in now. If so, it stays for a while.</summary>
    public bool MayComeIn(Cat cat)
    {
        // One that is needed for the snowman doesn't wait for its turn. Neither does one that is over its fright: its place is still free.
        if (cat.Mind.IsFrightened ? _now < _until[cat] : !Plan.HasWorker(cat.Mind) && (_now < _nextArrival || _now < _until[cat] || CountHere() + CountFrightened() >= _wanted))
            return false;
        _until[cat] = _now + Between(4, 13) * 60;
        _nextArrival = _now + Between(20, 60);
        return true;
    }

    /// <summary>Whether a cat has been here long enough, and there are enough others. If so, it is away for a while.</summary>
    public bool MayLeave(Cat cat)
    {
        if (_now < _until[cat] || CountHere() <= Fewest)
            return false;
        _until[cat] = _now + Between(2, 7) * 60;
        PickWanted();
        return true;
    }

    /// <summary>How many of them there should be. All six only now and then, and then the last ones don't wait until their time is over.</summary>
    private void PickWanted()
    {
        _wanted = _random.Next(20) switch { < 5 => 3, < 15 => 4, < 18 => 5, _ => 6 };
        if (_wanted < 6)
            return;
        foreach (var cat in _cats.Where(p => p.Mind is { IsGone: true, IsFrightened: false }))
            _until[cat] = MathF.Min(_until[cat], _now + Between(0, 60));
    }

    /// <summary>How many cats are in the picture, or back in a moment.</summary>
    private int CountHere() => _cats.Count(p => p.Mind.IsHere);

    private int CountFrightened() => _cats.Count(p => p.Mind.IsFrightened);

    private float Between(float least, float most) => least + (most - least) * _random.NextSingle();
}
