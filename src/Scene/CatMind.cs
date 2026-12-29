using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>
/// What a cat wants. Everything it does is a routine that runs for a while, one step per frame,
/// and can use other routines on the way. Something interesting ends the current one early.
/// </summary>
public sealed partial class CatMind
{
    private enum Urgency
    {
        None,
        Curious,
        Playful,
        Alarmed
    }

    private const float Creep = 11;
    private const float Stroll = 18;
    private const float Trot = 32;
    private const float Dash = 90;

    // Where its front paws can get, above the snow it stands on and ahead of its middle: upright,
    // and sitting with one paw out. In cat pixels.
    private const float HighPaw = 21;
    private const float HighPawAhead = 6.5f;
    private const float LowPaw = 13;
    private const float LowPawAhead = 13;
    private const float HighestJump = 28;
    private const float FarthestLeap = 60;
    private const float DeepestDig = 9;
    // A pile higher than this many flakes is too much for one cat.
    private const int HighestPile = 28;
    private const int UsualLayers = 7;
    // How far it stays away from the edges of the picture, by itself and for the mouse.
    private const float UsualMargin = 16;
    private const float LeastMargin = 5;

    private readonly Cat _cat;
    private readonly SnowScene _scene;
    private readonly Random _random;
    private readonly Character _character;
    private readonly Stack<IEnumerator<object?>> _doing = new();
    private Urgency _urgency;
    private Func<IEnumerator<object?>>? _last;
    // A float would stop counting after a few days.
    private double _clock;
    private float _now => (float)_clock;
    private float _frame;
    private float _energy = 0.8f;
    private float _playFrom = 30;
    private int _playsLeft;

    // How much it feels like playing with a mouse that moves about. Always the same game gets boring.
    private float _interest = 1;
    private float _slowFor;
    private float _notSlowFor;
    private float _playAgain;
    private float _watchAgain;
    private float _curiousAgain;
    private float _patience;
    private Vector2 _boredWith;
    private float _boredUntil;
    // The pile it was building when the mouse left: for which place, on which hill, where, and until when it still feels like it.
    private (Vector2 Place, int Hill, float? Beside, float Until)? _unfinishedPile;
    private float _turnAgain;
    private float _feelAgain;
    private int _shiftsSeen;
    private int _layersSeen;
    private Lane? _shiftLane;
    // A shift takes a moment to get through to it.
    private float _feltAt = float.MaxValue;
    private int _sunk;

    /// <param name="isGone">Whether it isn't in the picture yet, and waits for its turn to come in.</param>
    public CatMind(Cat cat, SnowScene scene, Character character, bool isGone, Random random)
    {
        _cat = cat;
        _scene = scene;
        _character = character;
        _random = random;
        _patience = 5 / character.Curious;
        _togetherAgain = Between(20, 80);
        _room = OwnRoom;
        IsGone = isGone;
    }

    /// <summary>The name of what it is doing, for checking.</summary>
    public string Activity { get; private set; } = "";

    private bool IsAsleep => _cat.Move == CatMove.Sleep;
    private bool IsLying => _cat.Move is CatMove.Sleep or CatMove.Loaf or CatMove.WashBelly or CatMove.Roll;
    private bool IsSitting => _cat.Move is CatMove.Sit or CatMove.Wash or CatMove.Itch;

    public void Update(float dt)
    {
        _clock += dt;
        _frame = dt;
        _energy = Math.Clamp(_energy + dt * _cat.Move switch
        {
            // A lazy cat never gets really fit.
            CatMove.Sleep => 0.012f / _character.Lazy,
            CatMove.Loaf or CatMove.Sit or CatMove.Wash or CatMove.WashBelly => 0.004f / _character.Lazy,
            CatMove.Run or CatMove.Leap or CatMove.Bat => -0.03f,
            CatMove.Dig => -0.012f,
            _ => -0.002f
        }, 0.05f, 1);

        Notice(dt);
        FeelCrowded(dt);
        FeelBed();
        HoldBall();

        // Routines that turn out to have nothing to do must not keep us here.
        for (var turns = 0; turns < 40; turns++)
        {
            if (_doing.Count == 0)
            {
                // First whatever has been waiting for its attention.
                _urgency = Urgency.None;
                Notice(0);
            }
            if (_doing.Count == 0)
                Begin(Choose(), Urgency.None);
            var current = _doing.Peek();
            if (!current.MoveNext())
                _doing.Pop();
            else if (current.Current is IEnumerator<object?> next)
                _doing.Push(next);
            else
                return;
        }
    }

    private void Begin(Func<IEnumerator<object?>> routine, Urgency urgency)
    {
        _cat.Stop();
        _cat.Lean = 0;
        _cat.Margin = UsualMargin;
        ForgetPlans();
        _doing.Clear();
        _doing.Push(routine());
        // Whatever it is going to do, it isn't on the back of another cat.
        if (_cat.Below != null)
        {
            _isGettingDown = true;
            _doing.Push(GetDown());
        }
        _urgency = urgency;
        Activity = routine.Method.Name;
    }

    private float Between(float least, float most) => least + (most - least) * _random.NextSingle();
    private bool Chance(float chance) => _random.NextSingle() < chance;

    #region Noticing things

    private void Notice(float dt)
    {
        // Out of the picture there is nothing to notice.
        var margin = LeastMargin * _cat.Pixel;
        if (_cat.Position.X < margin || _cat.Position.X > _scene.Width - margin)
        {
            (_shiftLane, _feltAt) = (null, float.MaxValue);
            return;
        }
        // In the air it has other things to do. If the snow shifts under it, it feels that when it lands.
        if (_cat.IsInAir || _cat.Move == CatMove.Burrow)
            return;
        _interest = MathF.Min(_interest + dt / 240 * _character.Playful, 1);
        // One thing at a time: a pose of a single frame would flicker.
        if (_cat.MoveSeconds < 0.17f)
            return;
        FeelSnow();

        if (_scene.Mouse is not { } mouse)
        {
            _slowFor = 0;
            return;
        }

        var way = (mouse - _cat.Position) / _cat.Pixel;
        var speed = _scene.MouseSpeed;
        // Nobody moves a mouse at a steady speed.
        _notSlowFor = speed is > 25 and < 700 ? 0 : _notSlowFor + dt;
        _slowFor = _notSlowFor < 0.25f ? _slowFor + dt : 0;
        if (WouldChase(mouse) && MayChase(mouse))
        {
            Begin(Chase, Urgency.Playful);
            return;
        }
        if (WouldStalk(mouse) && MayStalk(mouse))
        {
            Begin(Stalk, Urgency.Playful);
            return;
        }
        if (_urgency != Urgency.None)
            return;
        if (_scene.MouseRest > (IsAsleep ? 5 * _patience : _patience) && _now > _curiousAgain && !IsBoredWith(mouse) && MayVisit(mouse))
        {
            _patience = Between(3, 9) / _character.Curious;
            Begin(Investigate, Urgency.Curious);
        }
        else if (IsNear(way) && !IsLying && _now > _watchAgain && (_slowFor > 0.6f || speed > 1300))
        {
            Begin(Watch, Urgency.Curious);
        }
    }

    /// <summary>Whether something is close enough to look up for. A cat that sleeps only wakes up for something right in front of it.</summary>
    private bool IsNear(Vector2 way) => IsAsleep ? way.Length() < 45 : MathF.Abs(way.X) < 170 && way.Y is > -110 and < 40;

    private bool WouldPlay(Vector2 way) => IsNear(way) && _urgency < Urgency.Playful && _now > _playAgain && _energy > 0.2f && !_cat.IsInAir;

    private bool WouldChase(Vector2 mouse) =>
        _scene.MouseSpeed > 1300 && (mouse - _cat.Position) / _cat.Pixel is var way && MathF.Abs(way.X) < 130 && WouldPlay(way)
        && _interest > (IsLying ? 0.8f : 0.5f) + 0.25f * (1 - _character.Playful);

    private bool WouldStalk(Vector2 mouse) =>
        _slowFor > 0.5f && WouldPlay((mouse - _cat.Position) / _cat.Pixel) && _interest > 0.25f
        && GetHeight(mouse) is < HighPaw + HighestJump and > -40 && IsOnThisHill(mouse);

    /// <summary>Feels it when the snow under its feet shifts.</summary>
    private void FeelSnow()
    {
        var snow = _cat.Lane.Snow;
        var column = snow.GetColumn(_cat.Position.X);
        var layers = snow.GetLayers(column);
        // On top of another cat it only feels what that one does.
        var isNew = _cat.Below == null && _shiftLane == _cat.Lane && _shiftsSeen != snow.ShiftCount && column >= snow.LastShift.From && column <= snow.LastShift.To;
        var sunk = _layersSeen - layers;
        (_shiftLane, _shiftsSeen, _layersSeen) = (_cat.Lane, snow.ShiftCount, layers);
        if (isNew && _urgency != Urgency.Alarmed)
            (_feltAt, _sunk) = (MathF.Min(_feltAt, _now + _character.Reaction), Math.Max(_sunk, sunk));
        if (_now < _feltAt)
            return;
        (_feltAt, sunk, _sunk) = (float.MaxValue, _sunk, 0);
        if (_urgency == Urgency.Alarmed)
            return;
        if (sunk > 4)
        {
            BeginAtPlace(SlideDown);
            return;
        }
        // With another one on top of it, it hardly wakes up for that.
        if (_now < _feelAgain || IsAsleep && Chance(_cat.Above != null ? 0.95f : 0.8f))
            return;
        _feelAgain = _now + Between(40, 120);
        BeginAtPlace(Chance(0.3f) ? Startle : LookDown);
    }

    /// <summary>Reacts to a shift. A cat that was at the mouse keeps its place there, and goes on when it is over it.</summary>
    private void BeginAtPlace(Func<IEnumerator<object?>> routine)
    {
        var (visit, since, hill) = (_visit, _visitSince, _visitHill);
        Begin(routine, Urgency.Alarmed);
        (_visit, _visitSince, _visitHill) = (visit, since, hill);
    }

    /// <summary>How high something hangs above the paws of a cat that stands at this X, in cat pixels.</summary>
    private float GetRise(Vector2 place, float x) => (_cat.GetGround(x).Y - place.Y) / _cat.Pixel;

    /// <summary>How high something hangs above the snow on this hill, in cat pixels. Below 0 it is in the snow.</summary>
    private float GetHeight(Vector2 place) => (_cat.Lane.Snow.GetCover(place.X) - place.Y) / _cat.Pixel;

    /// <summary>Whether a place isn't in front of a nearer hill.</summary>
    private bool IsOnThisHill(Vector2 place) => place.Y < _scene.GetNearerCover(_cat.LaneIndex, place.X);

    #endregion

    #region Choosing something to do

    /// <summary>Quiet most of the time, and now and then a few games in a row.</summary>
    private Func<IEnumerator<object?>> Choose()
    {
        var (left, right) = _cat.GetWalkingRoom();
        if (_cat.Position.X < left || _cat.Position.X > right)
            return IsGone ? StayAway : Plan.IsBringing(this) ? BringBall : ComeIn;
        if (Plan.HasWorker(this))
            return _last = ChooseWork();
        if (HasUnfinishedBall)
            return _last = RollBall;
        if (HasUnfinishedPile)
            return _last = FinishPile;
        if (_last != GiveWay && !IsFree(_cat.Position.X))
            return _last = GiveWay;
        if (_scene.Group.MayLeave(_cat))
            return Leave;
        if (ChooseTogether() is { } together)
            return _last = together;

        if (_playsLeft == 0 && _now > _playFrom && _energy > 0.35f)
            _playsLeft = (int)MathF.Round(_random.Next(2, 5) * MathF.Sqrt(_character.Playful));
        else if (_playsLeft > 0 && --_playsLeft == 0)
            _playFrom = _now + Between(70, 210) * (1.5f - _energy) / _character.Playful;

        var (playful, lazy, curious, grumpy, _) = _character;
        var (isTired, back) = (IsTired, IsTired ? FindBack() : null);
        var company = 16 * (1.1f - _energy) * lazy / grumpy;
        // Somebody has to stay.
        var mayGoOut = _scene.Cats.Count == 1 || Others.Any(p => !p._isGoingOut);
        (Func<IEnumerator<object?>> Routine, float Weight)[] options = _playsLeft > 0
            ?
            [
                (DigHole, 2 * curious),
                (HeapUp, 1.6f),
                (Plough, 1.5f),
                (RollAbout, 1.3f * lazy),
                (DiveIn, 1.8f * playful),
                (SnapAtFlakes, 1.2f * playful),
                (RaceAbout, 0.9f * playful / lazy),
                (RollBall, _scene.Group.IsTimeForBall ? 8 : 0),
                (BatBall, FindBall() != null ? 1.6f * playful : 0),
                (PounceOnBall, (FindSnowman() != null ? 3 : FindBall(60) != null ? 1.1f : 0) * playful * playful)
            ]
            :
            [
                (Wander, 3 / lazy),
                (SitAndWatch, 3 * curious),
                (Nap, 4 * (1.1f - _energy) * lazy),
                (SleepAgainst, isTired && FindBed() != null ? company * (back != null ? 1 - OnTopShare : 1) : 0),
                (SleepOnTop, back != null ? company * (back._cat.Below == null ? OnTopShare : ThirdShare) : 0),
                (StretchOut, 0.4f),
                (CallOut, 0.3f * grumpy),
                (GoOut, mayGoOut ? 1.6f / lazy : 0),
                (SitOnTop, 1.4f * curious),
                (SitByBall, FindBall(20) != null ? 1.5f * curious : 0)
            ];

        var toGo = _random.NextSingle() * options.Where(p => p.Routine != _last).Sum(p => p.Weight);
        foreach (var (routine, weight) in options)
        {
            if (routine == _last)
                continue;
            toGo -= weight;
            if (toGo <= 0)
                return _last = routine;
        }
        return _last = Wander;
    }

    /// <summary>From outside the picture, or from right at its edge.</summary>
    private IEnumerator<object?> ComeIn()
    {
        var (left, right) = _cat.GetWalkingRoom();
        // Together they would all stay near the edges.
        var distance = Between(20, _scene.Cats.Count == 1 ? 120 : 0.45f * _scene.Width / _cat.Pixel) * _cat.Pixel;
        var place = _cat.Position.X < _scene.Width / 2f ? left + distance : right - distance;
        return GoTo(IsFree(place) ? place : FindRoom(place), Stroll);
    }

    private IEnumerator<object?> Wander()
    {
        yield return StandUp();
        yield return GoTo(PickPlace(50, 220), _energy > 0.6f && Chance(0.3f * _character.Playful) ? Trot : Stroll);
        if (Chance(0.6f))
            yield return Keep(CatMove.Idle, 8, Between(1.5f, 5));
    }

    private IEnumerator<object?> SitAndWatch()
    {
        yield return SitDown();
        for (var until = _now + Between(8, 28); _now < until;)
        {
            if (Chance(0.12f))
                yield return Keep(CatMove.Wash, 6, Between(2, 5));
            else if (Chance(0.05f))
                yield return Keep(CatMove.Itch, 9, Between(1, 2));
            else
                yield return GlanceAround();
        }
    }

    private IEnumerator<object?> Nap()
    {
        yield return LieDown();
        yield return Keep(CatMove.Loaf, 0.9f, Between(4, 15));
        if (Chance(0.2f))
            yield return Keep(CatMove.WashBelly, 6, Between(3, 6));
        if (IsTired)
            yield return Sleep(Between(40, 140) * Math.Clamp(_character.Lazy, 0.6f, 1.4f));
        yield return GetUp();
    }

    private IEnumerator<object?> StretchOut()
    {
        yield return StandUp();
        _cat.Do(CatMove.Stretch, 8);
        while (_cat.Rounds < 1)
            yield return null;
        _cat.Do(CatMove.Idle, 8);
    }

    private IEnumerator<object?> CallOut()
    {
        yield return StandUp();
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            yield return Keep(CatMove.Meow, 6, 0.65f);
            yield return Keep(CatMove.Idle, 8, Between(0.4f, 1.2f));
        }
    }

    /// <summary>Takes a walk outside the picture, and may come back on another hill.</summary>
    private IEnumerator<object?> GoOut()
    {
        var hill = Chance(0.4f) ? FindCompany() : null;
        yield return GoRound(hill ?? _random.Next(SnowScene.LaneCount), Chance(0.5f) ? 1 : -1, Stroll, Between(5, 20), () => true);
        yield return ComeIn();
    }

    /// <summary>Goes to the highest pile around and sits on it.</summary>
    private IEnumerator<object?> SitOnTop()
    {
        var (snow, best) = (_cat.Lane.Snow, 0f);
        var top = _cat.Position.X;
        var (left, right) = _cat.GetWalkingRoom();
        for (var x = left; x < right; x += 2 * _cat.Lane.Spacing)
        {
            if (!IsFree(x))
                continue;
            var column = snow.GetColumn(x);
            var layers = snow.GetLayers(column) + (snow.GetLayers(snow.GetColumn(x - 6 * _cat.Pixel)) + snow.GetLayers(snow.GetColumn(x + 6 * _cat.Pixel))) / 2f;
            if (layers - 0.02f * MathF.Abs(x - _cat.Position.X) / _cat.Pixel > best)
                (best, top) = (layers - 0.02f * MathF.Abs(x - _cat.Position.X) / _cat.Pixel, x);
        }
        yield return StandUp();
        yield return GoTo(top, Stroll);
        yield return Chance(0.2f) ? CallOut() : SitAndWatch();
    }

    private IEnumerator<object?> DigHole()
    {
        yield return MakeRoom(DigRoom);
        if (!IsFree(_cat.Position.X, DigRoom))
            yield break;
        _room = DigRoom;
        yield return StandUp();
        yield return Sniff();
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            var distance = Between(9, 14);
            yield return Dig(Between(2.5f, 5), () => AtSnow(_cat.Position.X - _cat.Facing * distance * _cat.Lane.Spacing));
            yield return Sniff();
        }
        if (Chance(0.3f))
        {
            // Proud of it, or not so sure.
            yield return TurnRound(Between(1, 2.5f));
        }
        else if (Chance(0.3f))
        {
            yield return Dive(_cat.Position.X + _cat.Facing * 14 * _cat.Pixel);
        }
    }

    /// <summary>Builds a pile for the fun of it.</summary>
    private IEnumerator<object?> HeapUp()
    {
        var place = PickPlace(15, 60, room: HeapRoom);
        if (!IsFree(place, HeapRoom))
            yield break;
        _workplace = place;
        yield return StandUp();
        yield return Pile(place, Between(14, 38), () => true);
        _workplace = null;
        if (Chance(0.4f))
            yield return Dive(place);
        else
            yield return SitOnTop();
    }

    /// <summary>Pushes a wave of snow along in front of its chest.</summary>
    private IEnumerator<object?> Plough()
    {
        yield return StandUp();
        // Where there is most to push.
        var targets = Enumerable.Range(0, 5).Select(_ => PickPlace(35, 75)).ToList();
        targets.RemoveAll(p => !IsWayFree(_cat.Position.X, p + 24 * MathF.Sign(p - _cat.Position.X) * _cat.Pixel));
        if (targets.Count == 0)
            yield break;
        var target = targets.MaxBy(p => CountLayers(_cat.Position.X, p));
        yield return TurnTo(target);
        yield return Sniff();
        yield return Push(target, (int)CountLayers(_cat.Position.X, target) - _random.Next(2, 5), () => true);
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.5f));
        if (Chance(0.5f))
            yield return Dive(_cat.Position.X + _cat.Facing * 16 * _cat.Pixel);
    }

    private IEnumerator<object?> RollAbout()
    {
        yield return LieDown();
        yield return Roll();
        if (Chance(0.4f))
            yield return Roll();
        yield return StandUp();
        yield return ShakeSnow();
    }

    /// <summary>Hears something under the snow, like a fox.</summary>
    private IEnumerator<object?> DiveIn()
    {
        yield return StandUp();
        yield return Sniff();
        var distance = Between(18, 34) * _cat.Facing * _cat.Pixel;
        yield return Dive(_cat.Position.X + (IsFree(_cat.Position.X + distance) ? distance : -distance));
        if (Chance(0.4f))
            yield return Dig(Between(1.5f, 3), () => AtSnow(_cat.Position.X - _cat.Facing * 10 * _cat.Lane.Spacing));
    }

    private IEnumerator<object?> SnapAtFlakes()
    {
        yield return StandUp();
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            _cat.Pose(CatMove.Alert, 1);
            yield return Wait(Between(0.4f, 1.2f));
            // Until one comes down close enough.
            Vector2? flake = null;
            for (var until = _now + 5; _now < until && flake == null;)
            {
                yield return null;
                flake = _scene.FindFlake(_cat.LaneIndex, _cat.Position - new Vector2(0, 45 * _cat.Pixel), 14 * _cat.Pixel);
            }
            if (flake is not { } prey)
                break;
            Face(prey.X);
            // It will have come down a bit by then.
            yield return JumpUp(Math.Clamp(GetHeight(prey) - HighPaw - 12, 6, HighestJump), prey.X);
            yield return Keep(CatMove.Idle, 8, Between(0.3f, 1));
        }
        yield return Keep(CatMove.Idle, 8, 1);
    }

    private IEnumerator<object?> RaceAbout()
    {
        yield return StandUp();
        for (var i = _random.Next(3, 6); i > 0; i--)
        {
            yield return RunTo(PickPlace(60, 200));
            yield return Brake();
        }
        yield return Keep(CatMove.Idle, 10, Between(1, 3));
    }

    #endregion

    #region The mouse

    private Vector2 GetMouse() => _scene.Mouse ?? _cat.Position;

    /// <summary>Where the mouse will be some time later, about the length of a leap, if it goes on like this.</summary>
    private Vector2 GetNextMouse(float seconds = 0.45f)
    {
        var most = new Vector2(30 * _cat.Pixel);
        return GetMouse() + Vector2.Clamp(seconds * _scene.MouseVelocity, -most, most);
    }

    /// <summary>Follows the mouse with its eyes.</summary>
    private IEnumerator<object?> Watch()
    {
        var isSitting = IsSitting;
        if (!isSitting)
            yield return StandUp();
        for (var until = _now + Between(2, 6); _now < until && _scene.Mouse is { } mouse && _scene.MouseRest < 2.5f;)
        {
            var way = (mouse - _cat.Position) / _cat.Pixel;
            if (isSitting)
                _cat.Pose(CatMove.Sit, MathF.Abs(way.X) < 0.5f * -way.Y ? 4 : way.X * _cat.Facing > 0 ? 3 : 2);
            else
            {
                Face(mouse.X);
                if (way.Y < -25)
                    _cat.Pose(CatMove.Alert, 1);
                else
                    _cat.Do(CatMove.Idle, 8);
            }
            yield return Wait(Between(0.2f, 0.5f));
        }
        _watchAgain = _now + Between(6, 25);
    }

    /// <summary>Runs after a mouse that darts past.</summary>
    private IEnumerator<object?> Chase()
    {
        _interest -= 0.4f;
        yield return StandUp(true);
        for (var until = _now + Between(2, 4.5f); _now < until && _scene.Mouse is { } mouse && MathF.Abs(mouse.X - _cat.Position.X) > (IsTooLate(mouse) ? 62 : 24) * _cat.Pixel;)
        {
            if ((mouse.X - _cat.Position.X) * _cat.Facing < 0)
            {
                // It can't turn at full speed.
                if (_cat.Speed > 0)
                    yield return Brake();
                yield return TurnTo(mouse.X);
                continue;
            }
            if (!HasRoomAhead())
                break;
            _cat.Go(Dash);
            yield return null;
        }
        if (_scene.Mouse is { } prey && MathF.Abs(prey.X - _cat.Position.X) < 45 * _cat.Pixel && GetHeight(prey) < 75 && !IsTooLate(prey))
            yield return Pounce();
        else if (_cat.Speed > 0)
            yield return Brake();
        yield return Keep(CatMove.Idle, 10, Between(0.5f, 1.2f));
        if (Chance(0.4f))
        {
            // As if nothing happened.
            yield return SitDown();
            yield return Keep(CatMove.Wash, 6, Between(2, 4));
        }
        _playAgain = _now + Between(4, 14);
    }

    /// <summary>Something moves slowly over or through the snow.</summary>
    private IEnumerator<object?> Stalk()
    {
        _interest -= 0.15f;
        _cat.Margin = LeastMargin;
        yield return StandUp(true);
        var leaps = _random.Next(1, 4);
        var pace = 0f;
        for (var until = _now + 15; _now < until && leaps > 0 && _scene.Mouse is { } mouse && _scene.MouseRest < 2 && GetHeight(mouse) < 70;)
        {
            var distance = MathF.Abs(mouse.X - _cat.Position.X) / _cat.Pixel;
            // Once it crouches it stays there, unless the mouse really goes away.
            if (distance > (_cat.Move == CatMove.Crouch ? 46 : 36))
            {
                if (pace == Dash && (mouse.X - _cat.Position.X) * _cat.Facing < 0)
                    yield return Brake();
                yield return TurnTo(mouse.X);
                // Fast while it is far away, and on its toes once it is close.
                pace = distance > 90 || pace == Dash && distance > 50 ? Dash : distance > 60 ? Trot : Stroll;
                for (var (least, next) = (_now + 0.2f, _now + 0.3f); _now < next && HasRoomAhead() && (_now < least || (GetMouse().X - _cat.Position.X) * _cat.Facing > 30 * _cat.Pixel);)
                {
                    _cat.Go(pace);
                    yield return null;
                }
                if (!HasRoomAhead())
                    break;
                continue;
            }
            if (pace == Dash)
                yield return Brake();
            pace = 0;
            yield return TurnTo(mouse.X);
            _cat.Stop();
            yield return Keep(CatMove.Crouch, 10, Between(0.5f, 1.4f));
            if (_scene.Mouse is not { } prey || MathF.Abs(prey.X - _cat.Position.X) > 55 * _cat.Pixel)
                continue;
            leaps--;
            yield return GetHeight(prey) < 2 ? Dive(GetNextMouse().X - 12 * _cat.Facing * _cat.Pixel) : Pounce();
        }
        _cat.Stop();
        _playAgain = _now + Between(4, 12);
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.5f));
    }

    /// <summary>Leaps at the mouse, so that its front paws come down on it.</summary>
    private IEnumerator<object?> Pounce()
    {
        yield return TurnTo(GetNextMouse().X);
        var prey = GetNextMouse();
        var rise = GetRise(prey, prey.X);
        var distance = MathF.Abs(prey.X - _cat.Position.X) / _cat.Pixel;
        if (distance < 18 && rise > 12)
        {
            yield return JumpUp(Math.Clamp(rise - HighPaw, 5, HighestJump), prey.X);
            yield break;
        }
        // The paws are 15 ahead of its middle, and touch it on the way down.
        var top = Math.Clamp(rise + 1, Between(10, 15), HighestJump);
        var part = 0.5f + 0.5f * MathF.Sqrt(1 - Math.Clamp((rise - 4) / top, 0, 1));
        var seconds = part * MathF.Sqrt(8 * top * _cat.Pixel / _cat.Lane.Flying.Gravity);
        distance = Math.Clamp((GetNextMouse(seconds).X - _cat.Position.X) * _cat.Facing / _cat.Pixel, 0, FarthestLeap);
        yield return Leap(_cat.Position.X + MathF.Max((distance - 15) / part, 3) * _cat.Facing * _cat.Pixel, top);
    }

    /// <summary>
    /// The mouse hangs still somewhere. The cat goes there, if need be on another hill, and plays
    /// with it. If it hangs too high, the cat piles up snow to reach it.
    /// </summary>
    private IEnumerator<object?> Investigate()
    {
        // The same place for all that come to see, also when the mouse moves a bit.
        var place = Others.FirstOrDefault(p => p.IsVisiting(GetMouse()))?._visit ?? GetMouse();
        (_visit, _visitSince) = (place, _now);
        bool Stays() => _scene.Mouse is { } mouse && Vector2.Distance(mouse, place) < 30 * _scene.Scale;

        yield return LookAt(place, Between(0.8f, 1.8f));
        if (Stays() && (_visitHill = ChooseHill(place)) is { } hill && hill != _cat.LaneIndex)
        {
            yield return GoRound(hill, place.X < _scene.Width / 2f ? -1 : 1, Trot, Between(4, 8), Stays);
            if (_cat.IsAway && !Stays())
            {
                yield return ComeIn();
                yield break;
            }
        }
        _cat.Margin = LeastMargin;
        if (Stays() && !IsTaken(place))
            yield return ComeCloser(place, Stays);

        var waited = 0f;
        for (var rounds = Math.Clamp((int)(_random.Next(3, 6) * _character.Curious / _character.Grumpy), 2, 7); rounds > 0 && Stays();)
        {
            if (IsTaken(place))
            {
                var since = _now;
                yield return WaitForTurn(place, Stays);
                waited += _now - since;
                // A pile that grows is worth waiting for.
                if (waited > (Neighbours.Any(p => p._workplace == GetSite(place)) ? 300 : 90) * _character.Curious / _character.Grumpy)
                    break;
                continue;
            }
            (_hasTurn, _isWaiting) = (true, false);
            _beside = ChoosePile(place);
            _workplace = IsTooHigh(place) && !IsOutOfReach(place) ? GetSite(place) : null;
            if (IsOutOfReach(place))
            {
                yield return LongFor(place, Stays);
                break;
            }
            if (IsTooHigh(place))
            {
                yield return BuildTowards(place, Stays);
                continue;
            }
            // Digging for something gets boring sooner.
            if (GetRise(place, place.X) < 0)
                rounds = Math.Min(rounds, 2);
            yield return PlayWith(Stays);
            if (--rounds > 0)
            {
                yield return LetOthers(place, Stays);
                yield return Rest(Between(3, 9), Stays);
            }
        }

        if (Stays())
        {
            // Bored with it for now.
            (_boredWith, _boredUntil) = (place, _now + Between(90, 240) * _character.Grumpy / _character.Curious);
            yield return LetOthers(place, Stays);
            (_hasTurn, _workplace) = (false, null);
            yield return Rest(Between(8, 25), Stays);
            yield break;
        }
        _curiousAgain = _now + Between(2, 8);
        // It got away. The cat takes that personally.
        yield return StandUp();
        _cat.Pose(CatMove.Alert, 2);
        yield return Wait(Between(0.6f, 1.2f));
        if (Chance(0.5f))
        {
            yield return SitDown();
            yield return Keep(CatMove.Wash, 6, Between(2, 5));
        }
    }

    /// <summary>
    /// The hill from where a place is easiest to reach. Building a pile is a lot of work, but so is
    /// going to another hill.
    /// </summary>
    private int ChooseHill(Vector2 place)
    {
        // Together, where the first one is already busy with it.
        if (Others.FirstOrDefault(p => p._visitHill != null && p.IsVisiting(place)) is { } first)
            return first._visitHill!.Value;
        var (best, least) = (_cat.LaneIndex, float.MaxValue);
        for (var i = 0; i < SnowScene.LaneCount; i++)
        {
            var lane = _scene.Lanes[i];
            var cover = lane.Snow.GetCover(place.X);
            // Hidden there behind a nearer hill, or the mouse is in front of that hill.
            if (_scene.GetNearerCover(i, place.X) < MathF.Max(cover, place.Y))
                continue;
            var rise = (cover - place.Y) / lane.PixelSize;
            var layers = lane.Snow.GetLayers(lane.Snow.GetColumn(place.X));
            // Less if they can go on with a pile that is there already.
            var missing = (FindPile(place, i)?.Missing ?? rise - HighPaw - HighestJump) / 2;
            // It can dig, but not for long: the snow closes again.
            var effort = rise < -DeepestDig || missing + layers - UsualLayers > HighestPile ? 100
                : missing > 0 ? 12 + 0.4f * missing
                : rise > HighPaw + 2 ? 12
                : 0;
            if (i != _cat.LaneIndex)
            {
                var (toEdge, fromEdge) = (MathF.Min(_cat.Position.X, _scene.Width - _cat.Position.X), MathF.Min(place.X, _scene.Width - place.X));
                effort += 11 + 4 * (toEdge + fromEdge) / _scene.Width;
            }
            if (effort < least)
                (best, least) = (i, effort);
        }
        return best;
    }

    /// <summary>Where to stand to have something this far ahead, and which way to look.</summary>
    private (float X, int Side) GetStand(Vector2 place, float ahead)
    {
        var way = place.X - _cat.Position.X;
        var side = MathF.Abs(way) > 4 * _cat.Pixel ? Math.Sign(way) : _cat.Facing;
        var (left, right) = _cat.GetWalkingRoom();
        // Unless that is outside the picture.
        if (place.X - side * ahead * _cat.Pixel is var x && (x < left || x > right))
            side = -side;
        return (Math.Clamp(place.X - side * ahead * _cat.Pixel, left, right), side);
    }

    /// <summary>
    /// A pile next to something that hangs too high, if it is easier to reach with a leap from there, and how much
    /// higher that pile must be, in cat pixels. Null if the place right under it is about as good.
    /// </summary>
    private (float X, float Missing)? FindPile(Vector2 place, int hill)
    {
        var lane = _scene.Lanes[hill];
        float GetMissingFrom(float x)
        {
            // Between its paws, as it would stand there.
            var cover = (lane.Snow.GetCover(x - 8 * lane.PixelSize) + lane.Snow.GetCover(x) + lane.Snow.GetCover(x + 8 * lane.PixelSize)) / 3;
            return (cover - place.Y) / lane.PixelSize - HighPaw - GetHighestJump(MathF.Abs(place.X - x) / lane.PixelSize - HighPawAhead);
        }
        var under = GetMissingFrom(place.X);
        if (under <= 0)
            return null;

        // It doesn't leave the pile that it is making there for one that is only a bit better.
        var least = under - (lane.Snow.IsPacked(lane.Snow.GetColumn(place.X)) ? 14 : 6);
        (float X, float Missing)? best = null;
        for (var ahead = -FarthestLeap; ahead <= FarthestLeap; ahead += 2)
        {
            var x = place.X + ahead * lane.PixelSize;
            if (x < LeastMargin * lane.PixelSize || x > _scene.Width - LeastMargin * lane.PixelSize || !lane.Snow.IsPacked(lane.Snow.GetColumn(x)) || !CanBeSeen(hill, x))
                continue;
            var missing = GetMissingFrom(x);
            if (missing < (best?.Missing ?? least))
                best = (x, missing);
        }
        return best;
    }

    /// <summary>The pile to leap from, or null for the place right under the mouse. All cats at the same mouse work on the same one.</summary>
    private float? ChoosePile(Vector2 place)
    {
        if (Neighbours.FirstOrDefault(p => p._workplace != null && p.IsVisiting(place)) is { } other)
            return other._beside;
        var found = FindPile(place, _cat.LaneIndex)?.X;
        // Not a few steps from where it was already.
        return MathF.Abs((found - _beside) ?? float.MaxValue) < 16 * _cat.Pixel ? _beside : found;
    }

    /// <summary>Where the snow has to be high to reach something: right under it, or at the pile from where it leaps.</summary>
    private float GetSite(Vector2 place) => _beside ?? place.X;

    /// <summary>Where to jump from, and which way to look there.</summary>
    private (float X, int Side) GetJumpingPlace(Vector2 place) =>
        _beside is { } pile ? (pile, place.X < pile ? -1 : 1) : GetStand(place, HighPawAhead);

    /// <summary>How high it can jump to something this far ahead of its paws, in cat pixels. Too far for the highest point, it gets there on the way down.</summary>
    private static float GetHighestJump(float ahead)
    {
        var late = MathF.Max(0, ahead / (FarthestLeap / 2) - 1);
        return HighestJump * (1 - late * late);
    }

    /// <summary>Whether it can't reach something with its highest jump.</summary>
    private bool IsTooHigh(Vector2 place) => GetMissing(place) > 0;

    /// <summary>How much higher the snow must be to reach something with the highest jump, in cat pixels.</summary>
    private float GetMissing(Vector2 place)
    {
        var x = GetJumpingPlace(place).X;
        return GetRise(place, x) - HighPaw - GetHighestJump(MathF.Abs(place.X - x) / _cat.Pixel - HighPawAhead);
    }

    /// <summary>Whether not even its highest pile would help. With a good part of it done, it doesn't give up that soon.</summary>
    private bool IsOutOfReach(Vector2 place)
    {
        var (missing, height) = (GetMissing(place), GetPileHeight(GetSite(place)));
        return missing > 0 && missing / 2 + height > HighestPile + MathF.Min(height / 2, 8);
    }

    /// <summary>Goes to something that hangs still, and gets careful when it is close.</summary>
    private IEnumerator<object?> ComeCloser(Vector2 place, Func<bool> goOn)
    {
        yield return StandUp();
        var distance = MathF.Abs(place.X - _cat.Position.X) / _cat.Pixel;
        if (distance < 45)
            yield break;
        yield return GoTo(place.X - 34 * MathF.Sign(place.X - _cat.Position.X) * _cat.Pixel, distance > 90 ? Trot : Stroll, () => !goOn());
        if (goOn() && Chance(0.6f))
            yield return LookAt(place, Between(0.4f, 1.2f));
    }

    private IEnumerator<object?> PlayWith(Func<bool> goOn)
    {
        for (var until = _now + Between(5, 10); _now < until && goOn() && !IsTooHigh(GetMouse());)
        {
            yield return GetAt(GetMouse());
            if (_cat.Move == CatMove.Tap)
                _cat.Pose(CatMove.LieDown, 4);
            else if (!IsLying)
                _cat.Do(CatMove.Idle, 9);
            yield return Wait(Between(0.3f, 1));
        }
    }

    /// <summary>Sniffs at something, bats at it, jumps up to it or digs for it: whatever suits its height.</summary>
    private IEnumerator<object?> GetAt(Vector2 place)
    {
        if (_beside != null)
        {
            var (top, way) = GetJumpingPlace(place);
            yield return StepTo(top, way);
            yield return StandUp();
            yield return LeapAt(place);
            yield break;
        }

        // On a slope what is ahead of it is higher or lower.
        float GetLow(float ahead, float x, int side) => GetRise(place, x) + _cat.GetGround(x).Slope * side * ahead;

        var (x, side) = GetStand(place, LowPawAhead);
        var low = GetLow(LowPawAhead, x, side);
        if (low < 1)
        {
            yield return StepTo(GetStand(place, 8).X, side);
            if (Chance(0.3f))
                yield return Sniff();
            else
                yield return Dig(Between(1, 2.5f), () => AtSnow(_cat.Position.X - _cat.Facing * 11 * _cat.Lane.Spacing));
        }
        else if (low <= LowPaw && Chance(0.4f))
        {
            (x, side) = GetStand(place, 10.5f);
            yield return StepTo(x, side);
            yield return StandUp();
            // With its nose.
            low = GetLow(10.5f, x, side);
            if (low > 8.5f)
                _cat.Do(CatMove.Idle, 8);
            else
                _cat.Pose(low > 5 ? CatMove.Alert : CatMove.Crouch, 0);
            yield return Wait(Between(0.6f, 1.5f));
        }
        else if (low <= LowPaw)
        {
            yield return StepTo(x, side);
            for (var i = _cat.Move is CatMove.LieDown or CatMove.Tap ? 5 : 0; i < 5; i++)
            {
                _cat.Pose(CatMove.LieDown, i);
                yield return Wait(0.06f);
            }
            yield return Keep(CatMove.Tap, 9, Between(0.8f, 2.2f));
        }
        else
        {
            // Not with its face in it.
            (x, side) = GetStand(place, GetRise(place, x) < 19 ? 8 : HighPawAhead);
            yield return StepTo(x, side);
            yield return StandUp();
            var high = GetRise(place, _cat.Position.X);
            yield return high < HighPaw + 2 ? Keep(CatMove.Bat, 8, Between(1, 2.5f)) : JumpUp(high - HighPaw, place.X);
        }
    }

    /// <summary>It hangs higher than a cat can ever get, but it can't leave it at that.</summary>
    private IEnumerator<object?> LongFor(Vector2 place, Func<bool> goOn)
    {
        yield return GoTo(GetJumpingPlace(place).X, Stroll, () => !goOn());
        yield return LookAt(place, Between(1.5f, 3));
        for (var i = _random.Next(1, 3); i > 0 && goOn(); i--)
        {
            yield return JumpUp(Between(18, HighestJump), place.X);
            yield return LookAt(place, Between(0.6f, 1.5f));
        }
        if (goOn())
            yield return CallOut();
        yield return SitDown();
        for (var until = _now + Between(4, 10); _now < until && goOn();)
        {
            _cat.Pose(CatMove.Sit, 4);
            yield return Wait(Between(1, 3));
            _cat.Pose(CatMove.Sit, 1);
            yield return Wait(0.12f);
        }
        _cat.Pose(CatMove.Sit, 0);
        if (goOn() && Chance(0.6f))
            yield return CallOut();
    }

    /// <summary>Climbs up to see how much is missing, and piles up more snow under it.</summary>
    private IEnumerator<object?> BuildTowards(Vector2 place, Func<bool> goOn)
    {
        var site = GetSite(place);
        AskForRoom(site, 2 * GetPileHeight(site) + 32);
        _unfinishedPile = (place, _cat.LaneIndex, _beside, _now + Between(60, 180));
        yield return StandUp();
        yield return GoTo(GetJumpingPlace(place).X, Stroll, () => !goOn());
        yield return LookAt(place, Between(0.7f, 1.5f));
        if (goOn() && Chance(0.35f))
            yield return JumpUp(HighestJump, place.X);
        // A bit too high, because it gets trampled down.
        yield return Pile(site, Between(12, 30), () => goOn() && GetMissing(place) > -5);
        if (goOn() && Chance(0.35f))
            yield return Rest(Between(4, 14), goOn);
    }

    /// <summary>Whether the mouse left before a pile was high enough, not long ago, and there is still room for this cat at it.</summary>
    private bool HasUnfinishedPile => _unfinishedPile is { } pile && _now < pile.Until && _cat.LaneIndex == pile.Hill && !IsBoredWith(pile.Place)
        && (pile.Beside ?? pile.Place.X) is var site && (IsSideFree(site, -1) || IsSideFree(site, 1));

    /// <summary>The mouse is gone, but maybe it comes back. The cat goes on with the pile for a while, unless something else comes up.</summary>
    private IEnumerator<object?> FinishPile()
    {
        var (place, _, beside, until) = _unfinishedPile!.Value;
        _beside = beside;
        if (!IsTooHigh(place) || IsOutOfReach(place))
        {
            _unfinishedPile = null;
            yield break;
        }
        var site = GetSite(place);
        _workplace = site;
        yield return StandUp();
        yield return Pile(site, Between(12, 30), () => _now < until && GetMissing(place) > -5);
        yield return Keep(CatMove.Idle, 8, Between(1, 4));
    }

    /// <summary>Sits by the mouse, and keeps an eye on it.</summary>
    private IEnumerator<object?> Rest(float seconds, Func<bool> goOn)
    {
        var until = _now + seconds;
        yield return SitDown();
        while (_now < until && goOn())
        {
            var way = GetMouse() - _cat.Position;
            if (Chance(0.2f))
                yield return Keep(CatMove.Wash, 6, Between(1.5f, 4));
            else if (Chance(0.4f))
                yield return GlanceAround();
            else
                _cat.Pose(CatMove.Sit, MathF.Abs(way.X) < 0.5f * -way.Y ? 4 : way.X * _cat.Facing > 0 ? 3 : 2);
            yield return Wait(Between(0.5f, 2));
        }
    }

    #endregion

    #region Shifting snow

    private IEnumerator<object?> LookDown()
    {
        yield return StandUp();
        _cat.Pose(CatMove.Alert, 0);
        yield return Wait(Between(0.8f, 2));
        if (Chance(0.3f))
            yield return Keep(CatMove.Dig, 11, 0.6f);
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 2));
    }

    /// <summary>The snow under it is suddenly a lot lower, and it comes down with it.</summary>
    private IEnumerator<object?> SlideDown()
    {
        _cat.Pose(CatMove.Alert, 2);
        yield return Wait(0.12f);
        var side = _cat.GetGround(_cat.Position.X).Slope < 0 ? -1 : 1;
        for (var speed = Between(25, 45); speed > 6; speed *= MathF.Exp(-_frame / 0.35f))
        {
            _cat.Slide(side * _cat.Facing * speed);
            if (Chance(20 * _frame))
                _cat.Kick(side * _cat.Facing * 7, new Vector2(side * 30, -50), 1);
            yield return null;
        }
        _cat.Stop();
        _cat.Pose(CatMove.Alert, 0);
        yield return Wait(Between(0.8f, 1.8f));
        yield return ShakeSnow();
        // A moment to notice the mouse again.
        yield return Wait(0.2f);
    }

    private IEnumerator<object?> Startle()
    {
        yield return StandUp(true);
        _cat.Pose(CatMove.Alert, 2);
        yield return Wait(0.15f);
        yield return Leap(_cat.Position.X - _cat.Facing * Between(6, 16) * _cat.Pixel, Between(10, 18));
        _cat.Pose(CatMove.Alert, 0);
        yield return Wait(Between(0.8f, 1.5f));
        if (!Chance(0.5f))
            yield break;
        Turn();
        yield return GoTo(_cat.Position.X + _cat.Facing * Between(60, 120) * _cat.Pixel, Dash);
        yield return Wait(0.2f);
    }

    #endregion

    #region Moves

    private IEnumerator<object?> Wait(float seconds)
    {
        for (var until = _now + seconds; _now < until;)
            yield return null;
    }

    private IEnumerator<object?> Keep(CatMove move, float rate, float seconds)
    {
        _cat.Do(move, rate);
        return Wait(seconds);
    }

    /// <summary>Turns towards something, but not back and forth all the time.</summary>
    private void Face(float x)
    {
        if (_now < _turnAgain || (x - _cat.Position.X) * _cat.Facing > -3 * _cat.Pixel)
            return;
        Turn();
    }

    private void Turn()
    {
        _cat.Facing = -_cat.Facing;
        _turnAgain = _now + 0.5f;
    }

    /// <summary>Turns its back, and stands there for a moment. Not right after another turn.</summary>
    private IEnumerator<object?> TurnRound(float seconds)
    {
        yield return Wait(_turnAgain - _now);
        Turn();
        yield return Keep(CatMove.Idle, 8, seconds);
    }

    private IEnumerator<object?> TurnTo(float x)
    {
        if ((x - _cat.Position.X) * _cat.Facing > -3 * _cat.Pixel)
            yield break;
        _cat.Stop();
        yield return Wait(_turnAgain - _now);
        Face(x);
        yield return Keep(CatMove.Idle, 8, 0.17f);
    }

    /// <summary>Gets up from sitting or lying, and shakes off the snow if there is much of it.</summary>
    private IEnumerator<object?> StandUp(bool quickly = false)
    {
        var from = _cat.Move switch
        {
            CatMove.Sit or CatMove.Wash or CatMove.Itch => 5,
            CatMove.Loaf or CatMove.Sleep or CatMove.Roll or CatMove.WashBelly => 7,
            CatMove.LieDown => _cat.Frame,
            CatMove.Tap => 4,
            _ => 0
        };
        for (; from > 0; from--)
        {
            _cat.Pose(CatMove.LieDown, from);
            yield return Wait(quickly ? 0.025f : 0.08f);
        }
        if (_cat.Move != CatMove.Idle)
            _cat.Do(CatMove.Idle, 8);
        if (!quickly && _cat.SnowOnBack > 8)
            yield return ShakeSnow();
    }

    private IEnumerator<object?> SitDown() => IsSitting ? Wait(0) : LowerTo(5, CatMove.Sit);

    private IEnumerator<object?> LieDown() => _cat.Move is CatMove.Loaf or CatMove.Sleep ? Wait(0) : LowerTo(7, CatMove.Loaf);

    private IEnumerator<object?> LowerTo(int frame, CatMove move)
    {
        if (_against == null)
            yield return MakeRoom();
        for (var i = _cat.Move switch { CatMove.Sit => 5, CatMove.Tap => 4, _ => 0 }; i <= frame; i++)
        {
            _cat.Pose(CatMove.LieDown, i);
            yield return Wait(0.09f);
        }
        if (move == CatMove.Sit)
            _cat.Pose(move, 0);
        else
            _cat.Do(move, 0.9f);
    }

    private IEnumerator<object?> GlanceAround()
    {
        // Ahead and up at the snow most of the time.
        _cat.Pose(CatMove.Sit, _random.Next(8) switch { 0 or 1 => 2, 2 or 3 => 3, 4 => 4, 5 => 5, _ => 0 });
        yield return Wait(Between(0.6f, 2.8f));
        _cat.Pose(CatMove.Sit, 1);
        yield return Wait(0.12f);
        _cat.Pose(CatMove.Sit, 0);
    }

    private IEnumerator<object?> LookAt(Vector2 place, float seconds)
    {
        if (_cat.Move is CatMove.Sit or CatMove.Wash)
        {
            _cat.Pose(CatMove.Sit, 4);
        }
        else
        {
            yield return StandUp();
            yield return TurnTo(place.X);
            if (GetHeight(place) > 20)
                _cat.Pose(CatMove.Alert, 1);
        }
        yield return Wait(seconds);
    }

    private IEnumerator<object?> Sniff()
    {
        _cat.Pose(CatMove.Alert, 0);
        yield return Wait(Between(0.5f, 1.6f));
    }

    /// <param name="ahead">How likely it is to go on in the same direction.</param>
    /// <param name="room">How far away from other cats.</param>
    private float PickPlace(float nearest, float farthest, float ahead = 0.6f, float room = 0)
    {
        var (left, right) = _cat.GetWalkingRoom();
        var place = _cat.Position.X;
        for (var i = 0; i < 8; i++)
        {
            place = _cat.Position.X + Between(nearest, farthest) * _cat.Pixel * (Chance(ahead - 0.1f * i) ? _cat.Facing : -_cat.Facing);
            if (place > left && place < right && CanBeSeen(_cat.LaneIndex, place) && IsFree(place, room))
                return place;
        }
        place = Math.Clamp(place, left, right);
        return IsFree(place, room) ? place : FindRoom(place, room);
    }

    private bool CanBeSeen(int lane, float x) =>
        _scene.GetNearerCover(lane, x) > _scene.Lanes[lane].Snow.GetCover(x) + 4 * _scene.Lanes[lane].PixelSize;

    /// <summary>The average depth of the snow between two places, in flakes.</summary>
    private float CountLayers(float from, float to)
    {
        var snow = _cat.Lane.Snow;
        var (first, last) = (snow.GetColumn(MathF.Min(from, to)), snow.GetColumn(MathF.Max(from, to)));
        return (float)Enumerable.Range(first, last - first + 1).Average(snow.GetLayers);
    }

    private Vector2 AtSnow(float x) => new(x, _cat.Lane.Snow.GetCover(x));

    private IEnumerator<object?> GoTo(float place, float speed, Func<bool>? isEnough = null)
    {
        var (left, right) = _cat.GetWalkingRoom();
        place = Math.Clamp(place, left, right);
        // Less than a step.
        if (MathF.Abs(place - _cat.Position.X) < 3 * _cat.Pixel)
            yield break;
        yield return TurnTo(place);
        yield return KeepGoing(place, speed, isEnough);
        _cat.Stop();
        _cat.Do(CatMove.Idle, 8);
    }

    private IEnumerator<object?> KeepGoing(float place, float speed, Func<bool>? isEnough = null)
    {
        var until = _now + 3 + 2.5f * MathF.Abs(place - _cat.Position.X) / _cat.Pixel / speed;
        // Not less than a step, or it would only twitch.
        var least = _now + 0.2f;
        _goal = place;
        while (_now < until && (place - _cat.Position.X) * _cat.Facing > 0 && (_now < least || isEnough?.Invoke() != true))
        {
            _cat.Go(speed);
            yield return null;
        }
        _goal = null;
    }

    /// <summary>The last few steps to an exact place. If it went too far, it backs up a bit.</summary>
    /// <param name="side">Which way to look there.</param>
    private IEnumerator<object?> StepTo(float place, int side)
    {
        if (MathF.Abs(place - _cat.Position.X) < _cat.Pixel && _cat.Facing == side)
            yield break;
        yield return StandUp();
        // What it goes to can lie at the edge of the picture.
        var (left, right) = _cat.GetWalkingRoom();
        place = Math.Clamp(place, left, right);
        if ((place - _cat.Position.X) * side < -8 * _cat.Pixel)
            yield return GoTo(place, Stroll);
        yield return TurnTo(_cat.Position.X + 10 * side * _cat.Pixel);
        var way = MathF.Sign(place - _cat.Position.X);
        // Less than a step takes a moment as well.
        var slowest = MathF.Abs(place - _cat.Position.X) / _cat.Pixel / 0.2f;
        for (var until = _now + 5; _now < until && (place - _cat.Position.X) * way > 0;)
        {
            _cat.Go(way * side < 0 ? -MathF.Min(8, slowest) : (place - _cat.Position.X) * way > 20 * _cat.Pixel ? Stroll : MathF.Min(Creep, slowest));
            yield return null;
        }
        _cat.Stop();
        _cat.Do(CatMove.Idle, 8);
    }

    private bool HasRoomAhead()
    {
        var (left, right) = _cat.GetWalkingRoom();
        return _cat.Facing > 0 ? _cat.Position.X < right - 2 * _cat.Pixel : _cat.Position.X > left + 2 * _cat.Pixel;
    }

    /// <summary>As fast as it can, and it doesn't stop at the end.</summary>
    private IEnumerator<object?> RunTo(float place)
    {
        yield return TurnTo(place);
        yield return KeepGoing(place, Dash);
    }

    /// <summary>Comes to a stop with all paws in the snow.</summary>
    private IEnumerator<object?> Brake()
    {
        _cat.Pose(CatMove.Stretch, 3);
        for (var speed = _cat.Speed; speed > 8; speed *= MathF.Exp(-_frame / 0.12f))
        {
            _cat.Slide(speed);
            if (Chance(30 * _frame))
                _cat.Kick(_cat.Facing * 8, new Vector2(_cat.Facing * (20 + 0.5f * speed), -55), 1);
            yield return null;
        }
        _cat.Stop();
        yield return Wait(0.08f);
    }

    /// <summary>Walks out of the picture at the nearest edge.</summary>
    /// <param name="goOn">Whether it still wants to.</param>
    /// <param name="side">Which edge if it isn't the nearest one: -1 for the left one, 1 for the right one.</param>
    private IEnumerator<object?> WalkOut(float speed, Func<bool> goOn, int side = 0)
    {
        // Unless it is running already.
        if (_cat.Speed == 0)
            yield return StandUp();
        _isGoingOut = true;
        _cat.MayLeave();
        var (left, right) = _cat.GetWalkingRoom();
        var edge = (side == 0 ? _cat.Position.X < _scene.Width / 2f : side < 0) ? left + 0.5f * _cat.Pixel : right - 0.5f * _cat.Pixel;
        yield return TurnFast(edge);
        yield return KeepGoing(edge, speed, () => !goOn());
        _cat.Stop();
        _cat.Do(CatMove.Idle, 8);
        _cat.Margin = UsualMargin;
        _isGoingOut = _cat.IsAway;
    }

    /// <summary>
    /// The only way to another hill: it walks out of the picture at the nearest edge, and comes
    /// back some time later from another one.
    /// </summary>
    /// <param name="side">The edge where it comes back: -1 for the left one, 1 for the right one.</param>
    /// <param name="goOn">Whether it still wants to. Once it is gone it always comes back.</param>
    private IEnumerator<object?> GoRound(int hill, int side, float speed, float seconds, Func<bool> goOn)
    {
        yield return WalkOut(speed, goOn);
        if (!_cat.IsAway)
            yield break;
        yield return Wait(seconds);
        _cat.ComeBack(hill, side);
        _isGoingOut = false;
    }

    private IEnumerator<object?> Leap(float x, float rise, bool isDive = false)
    {
        var (left, right) = _cat.GetWalkingRoom();
        x = Math.Clamp(x, left, right);
        _cat.Kick(0, new Vector2(-_cat.Facing * 20, -40), 2);
        _cat.Jump(_cat.Lane.Flying.AimAt(_cat.Position, new Vector2(x, _cat.GetGround(x).Y), rise * _cat.Pixel));
        yield return isDive ? Fly() : Land();
    }

    /// <summary>Stretched out, until it is down.</summary>
    private IEnumerator<object?> Fly()
    {
        var start = _now;
        while (_cat.IsInAir)
        {
            _cat.Pose(CatMove.Leap, _now - start < 0.08f ? 0 : _cat.Velocity.Y < 60 * _cat.Pixel ? 1 : 2);
            yield return null;
        }
    }

    /// <summary>The rest of a leap: front paws first, and the hind ones follow.</summary>
    private IEnumerator<object?> Land()
    {
        yield return Fly();
        _cat.Kick(5, new Vector2(35, -45), 2);
        _cat.Kick(-5, new Vector2(-35, -45), 2);
        _cat.Pose(CatMove.Run, 5);
        yield return Wait(0.07f);
        _cat.Pose(CatMove.Run, 6);
        yield return Wait(0.07f);
        _cat.Do(CatMove.Idle, 8);
    }

    /// <summary>Up, with its paws in the air. Straight up, or a bit towards something.</summary>
    private IEnumerator<object?> JumpUp(float rise, float? towards = null)
    {
        yield return Keep(CatMove.Crouch, 10, Between(0.25f, 0.6f));
        var gravity = _cat.Lane.Flying.Gravity;
        var up = MathF.Sqrt(2 * gravity * MathF.Max(rise, 3) * _cat.Pixel);
        // With its paws, a bit in front of it, where the flake is at the highest point.
        var aside = towards is { } x ? Math.Clamp(x - _cat.Position.X - HighPawAhead * _cat.Facing * _cat.Pixel, -12 * _cat.Pixel, 12 * _cat.Pixel) : 0;
        // Step by step, because a cat with a hat has to let go of it on the way.
        for (var flight = FlyUp(new Vector2(aside * gravity / up, -up), up / gravity); flight.MoveNext();)
            yield return flight.Current;
    }

    /// <summary>From the top of a pile at something that hangs next to it. Its paws get there on the way down, or at the highest point if it hangs that high.</summary>
    private IEnumerator<object?> LeapAt(Vector2 place)
    {
        yield return Keep(CatMove.Crouch, 10, Between(0.5f, 1));
        var gravity = _cat.Lane.Flying.Gravity;
        var up = MathF.Sqrt(2 * gravity * HighestJump * _cat.Pixel);
        var rise = Math.Clamp((GetRise(place, _cat.Position.X) - HighPaw) / HighestJump, 0, 1);
        var seconds = up / gravity * (1 + MathF.Sqrt(1 - rise));
        var fastest = FarthestLeap / 2 * _cat.Pixel * gravity / up;
        yield return FlyUp(new Vector2(Math.Clamp((place.X - _cat.Position.X - HighPawAhead * _cat.Facing * _cat.Pixel) / seconds, -fastest, fastest), -up), seconds);
    }

    /// <summary>Through the air with its paws up.</summary>
    /// <param name="seconds">When it gets at what it jumps for.</param>
    private IEnumerator<object?> FlyUp(Vector2 velocity, float seconds)
    {
        _cat.Jump(velocity);
        _cat.Kick(0, new Vector2(0, -40), 2);
        var top = _now + seconds;
        while (_cat.IsInAir)
        {
            // One paw high up when it matters, and then the other.
            _cat.Pose(CatMove.Bat, (_now - top) switch { < -0.12f => 2, < 0.05f => 1, < 0.16f => 3, _ => 0 });
            _scene.HitFlakes(_cat.LaneIndex, _cat.Position + new Vector2(HighPawAhead * _cat.Facing, -HighPaw) * _cat.Pixel, 6 * _cat.Pixel, new Vector2(110 * _cat.Facing, -110) * _cat.Pixel);
            yield return null;
        }
        _cat.Kick(4, new Vector2(30, -40), 2);
        _cat.Kick(-4, new Vector2(-30, -40), 2);
        // Sinks through its legs.
        _cat.Pose(CatMove.Crouch, 0);
        yield return Wait(0.09f);
        _cat.Do(CatMove.Idle, 8);
    }

    /// <summary>Head first into the snow, and up again with snow on its back.</summary>
    private IEnumerator<object?> Dive(float x)
    {
        if (!IsFree(x))
            yield break;
        yield return TurnTo(x);
        // Unless it has been lying in wait already.
        if (_cat.Move != CatMove.Crouch)
            yield return Keep(CatMove.Crouch, 10, Between(0.6f, 1.5f));
        yield return Leap(x, Between(18, 28), true);

        // Part of it comes down right around its neck.
        _cat.Kick(4 * _cat.Facing, new Vector2(_cat.Facing * 19, -80), 9);
        _cat.Kick(8 * _cat.Facing, new Vector2(_cat.Facing * 55, -65), 7);
        _cat.Kick(0, new Vector2(-_cat.Facing * 40, -75), 7);
        _cat.Do(CatMove.Burrow, 7);
        for (var until = _now + Between(0.9f, 2); _now < until;)
        {
            // Only the head is in the snow. The rest wriggles, with the rump up, also on a slope.
            _cat.Lean = MathF.Max(0.1f, 0.25f - _cat.GetGround(_cat.Position.X).Slope * _cat.Facing) + 0.12f * MathF.Sin(16 * _now);
            if (Chance(8 * _frame))
                _cat.Kick(7 * _cat.Facing, new Vector2(_cat.Facing * 15, -45), 1);
            yield return null;
        }
        _cat.TakeOnBack(9);
        _cat.Lean = 0;
        yield return Keep(CatMove.Idle, 8, Between(0.4f, 0.9f));
        yield return ShakeSnow();
    }

    private IEnumerator<object?> ShakeSnow()
    {
        _cat.Do(CatMove.Shake, 16);
        for (var until = _now + 0.8f; _now < until;)
        {
            _cat.ShakeOff(5 * _frame, 60);
            yield return null;
        }
        _cat.ShakeOff(1, 40);
        _cat.Do(CatMove.Idle, 8);
    }

    /// <summary>On its back, with the paws in the air. The snow under it goes aside.</summary>
    /// <param name="speed">How fast it rolls ahead, and back again.</param>
    private IEnumerator<object?> Roll(float speed = 0)
    {
        // Down, paddling for a while, and round again.
        var paddling = 6 * _random.Next(1, 4);
        for (var i = 0; i < 4 + paddling; i++)
        {
            var frame = i < 2 ? i : i < 2 + paddling ? 2 + (i - 2) % 6 : i - paddling + 6;
            _cat.Pose(CatMove.Roll, frame);
            _cat.Slide(frame is 0 or 9 ? 0 : i % 10 < 5 ? speed : -speed);
            var side = Chance(0.5f) ? 1 : -1;
            if (frame is > 1 and < 8)
                _cat.Kick(side * Between(3, 10), new Vector2(side * 32, -50), 2);
            yield return Wait(0.15f);
        }
        _cat.Stop();
        _cat.TakeOnBack(3);
        _cat.Do(CatMove.Loaf, 0.9f);
    }

    /// <summary>Scrapes snow away under its nose and throws it backwards, until there is none left.</summary>
    private IEnumerator<object?> Dig(float seconds, Func<Vector2> target)
    {
        _cat.Do(CatMove.Dig, 11);
        var missed = 0;
        var next = _now + 0.1f;
        for (var until = _now + seconds; _now < until && missed < 4;)
        {
            if (_now > next)
            {
                next = _now + 0.18f;
                missed = _cat.Scrape(target(), 2) ? 0 : missed + 1;
            }
            yield return null;
        }
        _cat.Do(CatMove.Idle, 8);
    }

    /// <summary>Pushes the snow in front of its chest along, down to a number of layers, until there is too much of it.</summary>
    private IEnumerator<object?> Push(float target, int layers, Func<bool> goOn)
    {
        // Not into another cat. And not for a moment only, that would be a twitch.
        bool HasRoom() => IsWayFree(_cat.Position.X, _cat.Position.X + 20 * _cat.Facing * _cat.Pixel);
        if (!HasRoom())
            yield break;
        _cat.Lean = 0.2f;
        var least = _now + 0.2f;
        for (var until = _now + 12; _now < until && (target - _cat.Position.X) * _cat.Facing > 0 && goOn() && (_now < least || HasRoom());)
        {
            _cat.Go(13);
            if (!_cat.PushAhead(layers) && _now > least)
                break;
            yield return null;
        }
        _cat.Lean = 0;
        _cat.Stop();
    }

    /// <summary>
    /// Digs with its back towards a place, so that the snow lands there. When there is none left
    /// close to the pile, it pushes some up to it from farther away.
    /// </summary>
    private IEnumerator<object?> Pile(float place, float seconds, Func<bool> goOn)
    {
        var side = _cat.Position.X < place ? -1 : 1;
        if (!IsSideFree(place, side))
            side = -side;
        for (var until = _now + seconds; _now < until && goOn();)
        {
            _workSide = side;
            if (FindSnow(place, side) is not { } spot)
            {
                if (IsSideFree(place, -side))
                    _workSide = side = -side;
                if (FindSnow(place, side) is not { } other)
                {
                    yield return Fetch(place, side, goOn);
                    continue;
                }
                spot = other;
            }
            // Not back and forth for a single step.
            var ahead = (spot - _cat.Position.X) * side / _cat.Pixel;
            if (ahead is > 0 or < -8)
                yield return GoTo(spot, Stroll, () => !goOn());
            if (_cat.Facing != side)
                yield return TurnRound(0.2f);
            // Over all of the pile, most in the middle: a high top doesn't hold on loose sides.
            var half = GetPileHeight(place) + 6;
            yield return Dig(Between(2, 4.5f), () => AtSnow(place + half * (_random.NextSingle() - _random.NextSingle()) * _cat.Lane.Spacing));
            if (Chance(0.25f))
                yield return TurnRound(Between(0.5f, 1.3f));
            if (Chance(0.2f) && IsSideFree(place, -side))
                side = -side;
        }
    }

    /// <summary>Pushes snow from farther away up to the foot of a pile.</summary>
    private IEnumerator<object?> Fetch(float place, int side, Func<bool> goOn)
    {
        var (left, right) = _cat.GetWalkingRoom();
        var foot = place + side * (GetPileHeight(place) + 14) * _cat.Lane.Spacing;
        var start = Math.Clamp(foot + side * Between(30, 60) * _cat.Lane.Spacing, left, right);
        if ((start - foot) * side < 10 * _cat.Lane.Spacing)
        {
            // No room on this side.
            if (!IsSideFree(place, -side))
            {
                yield return Keep(CatMove.Idle, 8, Between(1, 3));
                yield break;
            }
            _workSide = side = -side;
            foot = place + side * (GetPileHeight(place) + 14) * _cat.Lane.Spacing;
            start = Math.Clamp(foot + side * Between(30, 60) * _cat.Lane.Spacing, left, right);
        }
        // Not under another cat.
        while (!IsWayFree(start, foot) && (start - foot) * side > 0)
            start -= side * 4 * _cat.Lane.Spacing;
        if ((start - foot) * side <= 0)
        {
            yield return Keep(CatMove.Idle, 8, Between(1, 3));
            yield break;
        }
        yield return GoTo(start, Trot, () => !goOn());
        yield return TurnTo(place);
        var from = _cat.Position.X;
        yield return Push(foot, Math.Max(1, (int)CountLayers(start, foot) - 3), goOn);
        // It thinks a bit longer when that didn't work.
        yield return Keep(CatMove.Idle, 8, Between(0.3f, 0.8f) * (MathF.Abs(_cat.Position.X - from) < 8 * _cat.Pixel ? 4 : 1));
    }

    /// <summary>How many flakes a pile sticks out above the snow around it.</summary>
    private float GetPileHeight(float place)
    {
        var snow = _cat.Lane.Snow;
        var middle = snow.GetColumn(place);
        return MathF.Max(0, snow.GetLayers(middle) - UsualLayers);
    }

    /// <summary>Where to stand to dig up snow for a pile, on one side of it. Null if there is none left within reach.</summary>
    private float? FindSnow(float place, int side)
    {
        var snow = _cat.Lane.Snow;
        var (left, right) = _cat.GetWalkingRoom();
        var foot = (int)GetPileHeight(place) + 12;
        for (var distance = foot; distance < foot + 24; distance += 2)
        {
            var stand = place + side * (distance - 4) * _cat.Lane.Spacing;
            if (stand < left || stand > right)
                return null;
            var layers = 0f;
            for (var i = 0; i < 4; i++)
                layers += snow.GetLayers(snow.GetColumn(place + side * (distance + i) * _cat.Lane.Spacing)) / 4f;
            if (layers > 3.5f && IsFree(stand))
                return stand;
        }
        return null;
    }

    #endregion
}
