using System.Numerics;

namespace SnowLandscape.Scene;

/// <summary>
/// What a cat wants. Everything it does is a routine that runs for a while, one step per frame,
/// and can use other routines on the way. Something interesting ends the current one early.
/// </summary>
public sealed class CatMind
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

    // What it can reach from the ground, and with a jump on top of that. In cat pixels.
    private const float Reach = 25;
    private const float HighestJump = 28;
    // A pile higher than this many flakes is too much for one cat.
    private const int HighestPile = 32;

    private readonly Cat _cat;
    private readonly SnowScene _scene;
    private readonly Random _random;
    private readonly Stack<IEnumerator<object?>> _doing = new();
    private Urgency _urgency;
    private Func<IEnumerator<object?>>? _last;
    private float _now;
    private float _frame;
    private float _energy = 0.8f;
    private float _playFrom = 30;
    private int _playsLeft;

    private float _slowFor;
    private float _playAgain;
    private float _curiousAgain;
    private float _patience = 5;
    private float _feelAgain;
    private int _shiftsSeen;
    private Lane? _shiftLane;

    public CatMind(Cat cat, SnowScene scene, Random random)
    {
        _cat = cat;
        _scene = scene;
        _random = random;
    }

    /// <summary>The name of what it is doing, for checking.</summary>
    public string Activity { get; private set; } = "";

    private bool IsAsleep => _cat.Move == CatMove.Sleep;

    public void Update(float dt)
    {
        _now += dt;
        _frame = dt;
        _energy = Math.Clamp(_energy + dt * _cat.Move switch
        {
            CatMove.Sleep => 0.012f,
            CatMove.Loaf or CatMove.Sit or CatMove.Wash or CatMove.WashBelly => 0.004f,
            CatMove.Run or CatMove.Leap or CatMove.Bat => -0.03f,
            CatMove.Dig => -0.012f,
            _ => -0.002f
        }, 0.05f, 1);

        if (!_cat.IsInAir && !_cat.IsCrossing)
            Notice(dt);

        // Routines that turn out to have nothing to do must not keep us here.
        for (var turns = 0; turns < 40; turns++)
        {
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
        _cat.Depth = 0;
        _cat.Lean = 0;
        _doing.Clear();
        _doing.Push(routine());
        _urgency = urgency;
        Activity = routine.Method.Name;
    }

    private float Between(float least, float most) => least + (most - least) * _random.NextSingle();
    private bool Chance(float chance) => _random.NextSingle() < chance;

    #region Noticing things

    private void Notice(float dt)
    {
        FeelSnow();

        if (_scene.Mouse is not { } mouse)
        {
            _slowFor = 0;
            return;
        }

        var way = (mouse - _cat.Position) / _cat.Pixel;
        var speed = _scene.MouseSpeed;
        _slowFor = speed is > 25 and < 700 ? _slowFor + dt : 0;
        // A cat that sleeps only wakes up for something right in front of it.
        var isNear = IsAsleep ? way.Length() < 45 : MathF.Abs(way.X) < 170 && way.Y is > -110 and < 40;

        if (isNear && _urgency < Urgency.Playful && _now > _playAgain && _energy > 0.2f)
        {
            if (speed > 1300 && MathF.Abs(way.X) < 130)
            {
                Begin(Chase, Urgency.Playful);
                return;
            }
            if (_slowFor > 0.4f && GetHeight(mouse) is < Reach + HighestJump and > -40 && IsOnThisHill(mouse))
            {
                Begin(Stalk, Urgency.Playful);
                return;
            }
        }
        if (_urgency != Urgency.None)
            return;
        if (_scene.MouseRest > (IsAsleep ? 5 * _patience : _patience) && _now > _curiousAgain)
        {
            _patience = Between(3, 9);
            Begin(Investigate, Urgency.Curious);
        }
        else if (isNear && !IsAsleep && _slowFor > 0.6f)
        {
            Begin(Watch, Urgency.Curious);
        }
    }

    /// <summary>Feels it when the snow under its feet shifts.</summary>
    private void FeelSnow()
    {
        var snow = _cat.Lane.Snow;
        var isNew = _shiftLane == _cat.Lane && _shiftsSeen != snow.ShiftCount;
        (_shiftLane, _shiftsSeen) = (_cat.Lane, snow.ShiftCount);
        var column = snow.GetColumn(_cat.Position.X);
        if (!isNew || column < snow.LastShift.From || column > snow.LastShift.To || _now < _feelAgain || _urgency == Urgency.Alarmed || IsAsleep && Chance(0.8f))
            return;
        _feelAgain = _now + Between(40, 120);
        Begin(Chance(0.3f) ? Startle : LookDown, Urgency.Alarmed);
    }

    /// <summary>How high something hangs above the snow on this hill, in cat pixels. Below 0 it is in the snow.</summary>
    private float GetHeight(Vector2 place) => (_cat.Lane.Snow.GetCover(place.X) - place.Y) / _cat.Pixel;

    /// <summary>Whether a place isn't in front of a nearer hill.</summary>
    private bool IsOnThisHill(Vector2 place) => place.Y < _scene.GetNearerCover(_cat.LaneIndex, place.X);

    #endregion

    #region Choosing something to do

    /// <summary>Quiet most of the time, and now and then a few games in a row.</summary>
    private Func<IEnumerator<object?>> Choose()
    {
        if (_cat.Position.X < _cat.GetWalkingRoom().Left)
            return ComeIn;

        if (_playsLeft == 0 && _now > _playFrom && _energy > 0.35f)
            _playsLeft = _random.Next(2, 5);
        else if (_playsLeft > 0 && --_playsLeft == 0)
            _playFrom = _now + Between(70, 210) * (1.5f - _energy);

        (Func<IEnumerator<object?>> Routine, float Weight)[] options = _playsLeft > 0
            ?
            [
                (DigHole, 2),
                (HeapUp, 1.6f),
                (Plough, 1.5f),
                (RollAbout, 1.3f),
                (DiveIn, 1.8f),
                (SnapAtFlakes, 1.2f),
                (RaceAbout, 0.9f)
            ]
            :
            [
                (Wander, 3),
                (SitAndWatch, 3),
                (Nap, 4 * (1.1f - _energy)),
                (StretchOut, 0.4f),
                (CallOut, 0.3f),
                (CrossOver, 1.6f),
                (SitOnTop, 1.4f)
            ];

        var left = _random.NextSingle() * options.Where(p => p.Routine != _last).Sum(p => p.Weight);
        foreach (var (routine, weight) in options)
        {
            if (routine == _last)
                continue;
            left -= weight;
            if (left <= 0)
                return _last = routine;
        }
        return _last = Wander;
    }

    /// <summary>From outside the picture.</summary>
    private IEnumerator<object?> ComeIn() => GoTo(_cat.GetWalkingRoom().Left + Between(20, 120) * _cat.Pixel, Stroll);

    private IEnumerator<object?> Wander()
    {
        yield return StandUp();
        yield return GoTo(PickPlace(50, 220), _energy > 0.6f && Chance(0.3f) ? Trot : Stroll);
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
        if (_energy < 0.75f)
            yield return Keep(CatMove.Sleep, 0.7f, Between(40, 140));
        yield return Keep(CatMove.Loaf, 0.9f, Between(1, 3));
        yield return StandUp();
        yield return StretchOut();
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

    private IEnumerator<object?> CrossOver()
    {
        var next = _cat.LaneIndex + (Chance(0.5f) ? 1 : -1);
        if (next is < 0 or >= SnowScene.LaneCount)
            next = 2 * _cat.LaneIndex - next;
        yield return CrossTo(next);
        yield return GoTo(PickPlace(20, 80, 1), Stroll);
    }

    /// <summary>Goes to the highest pile around and sits on it.</summary>
    private IEnumerator<object?> SitOnTop()
    {
        var (snow, best) = (_cat.Lane.Snow, 0f);
        var top = _cat.Position.X;
        var (left, right) = _cat.GetWalkingRoom();
        for (var x = left; x < right; x += 2 * _cat.Lane.Spacing)
        {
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
            _cat.Facing = -_cat.Facing;
            yield return Keep(CatMove.Idle, 8, Between(1, 2.5f));
        }
        else if (Chance(0.3f))
        {
            yield return Dive(_cat.Position.X + _cat.Facing * 14 * _cat.Pixel);
        }
    }

    /// <summary>Builds a pile for the fun of it.</summary>
    private IEnumerator<object?> HeapUp()
    {
        var place = PickPlace(15, 60);
        yield return StandUp();
        yield return Pile(place, Between(14, 38), () => true);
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
        var target = Enumerable.Range(0, 5).Select(_ => PickPlace(35, 75)).MaxBy(p => CountLayers(_cat.Position.X, p));
        yield return TurnTo(target);
        yield return Sniff();
        var layers = (int)CountLayers(_cat.Position.X, target) - _random.Next(2, 5);
        _cat.Lean = 0.2f;
        var until = _now + 12;
        while (_now < until && (target - _cat.Position.X) * _cat.Facing > 0)
        {
            _cat.Go(13);
            if (!_cat.PushAhead(layers))
                break;
            yield return null;
        }
        _cat.Lean = 0;
        _cat.Stop();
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
        yield return Dive(_cat.Position.X + _cat.Facing * Between(18, 34) * _cat.Pixel);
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
            yield return JumpUp(Math.Clamp(GetHeight(prey) - Reach - 8, 6, HighestJump), prey.X);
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

    private float GetMouseX() => _scene.Mouse?.X ?? _cat.Position.X;

    /// <summary>The mouse moves about nearby, but too high up.</summary>
    private IEnumerator<object?> Watch()
    {
        var isSitting = _cat.Move is CatMove.Sit or CatMove.Wash;
        if (!isSitting)
            yield return StandUp();
        for (var until = _now + Between(3, 8); _now < until && _scene.Mouse is { } mouse && _scene.MouseRest < 2.5f;)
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
            yield return null;
        }
    }

    private IEnumerator<object?> Chase()
    {
        yield return StandUp(true);
        var until = _now + Between(2, 4.5f);
        while (_now < until && _scene.Mouse is { } mouse && MathF.Abs(mouse.X - _cat.Position.X) > 22 * _cat.Pixel)
        {
            Face(mouse.X);
            _cat.Go(Dash);
            yield return null;
        }
        _cat.Stop();
        if (_scene.Mouse is { } prey && MathF.Abs(prey.X - _cat.Position.X) < 45 * _cat.Pixel && GetHeight(prey) < 75)
            yield return LeapAt(prey);
        else
            _cat.Kick(_cat.Facing * 7, new Vector2(_cat.Facing * 60, -55), 5);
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
        yield return StandUp(true);
        var leaps = _random.Next(1, 4);
        for (var until = _now + 15; _now < until && _scene.Mouse is { } mouse && GetHeight(mouse) < 70;)
        {
            var distance = MathF.Abs(mouse.X - _cat.Position.X) / _cat.Pixel;
            Face(mouse.X);
            if (distance > 32)
            {
                _cat.Go(distance > 80 ? Stroll : Creep);
                yield return null;
                continue;
            }
            _cat.Stop();
            _cat.Do(CatMove.Crouch, 10);
            for (var wait = _now + Between(0.7f, 1.7f); _now < wait;)
            {
                Face(GetMouseX());
                yield return null;
            }
            if (_scene.Mouse is not { } prey || MathF.Abs(prey.X - _cat.Position.X) > 60 * _cat.Pixel)
                continue;
            yield return GetHeight(prey) < 3 ? Dive(prey.X) : LeapAt(prey);
            if (--leaps <= 0)
                break;
        }
        _playAgain = _now + Between(5, 16);
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.5f));
    }

    /// <summary>
    /// The mouse hangs still somewhere. The cat goes there, also from another hill, and plays with
    /// it. If it hangs too high, the cat piles up snow to reach it.
    /// </summary>
    private IEnumerator<object?> Investigate()
    {
        var place = GetMouse();
        bool Stays() => _scene.Mouse is { } mouse && Vector2.Distance(mouse, place) < 30 * _scene.Scale;

        yield return LookAt(place, Between(1, 2));
        var hill = ChooseHill(place);
        while (_cat.LaneIndex != hill && Stays())
            yield return CrossTo(_cat.LaneIndex + Math.Sign(hill - _cat.LaneIndex), place.X);

        var rounds = _random.Next(3, 6);
        while (Stays())
        {
            yield return StandUp();
            yield return GoTo(place.X - _cat.Facing * 5 * _cat.Pixel, Trot, () => !Stays());
            if (!Stays())
                break;

            var height = GetHeight(place);
            var isTooHigh = height > Reach + HighestJump;
            if (isTooHigh && (height - Reach - HighestJump) / 2 + GetPileHeight(place.X) > HighestPile || height < -30)
            {
                // Hopeless.
                yield return LookAt(place, Between(2, 4));
                yield return CallOut();
                break;
            }
            if (!isTooHigh)
            {
                yield return PlayWith(place, Stays);
                if (--rounds <= 0)
                    break;
                yield return Rest(Between(3, 9), Stays);
                continue;
            }

            yield return LookAt(place, Between(0.7f, 1.5f));
            if (Chance(0.3f))
                yield return JumpUp(HighestJump);
            yield return Pile(place.X, Between(12, 30), Stays);
            if (Chance(0.4f))
                yield return Rest(Between(4, 14), Stays);
        }

        if (Stays())
        {
            // Bored with it for now.
            _curiousAgain = _now + Between(90, 240);
            yield return Rest(Between(10, 30), Stays);
            yield break;
        }
        _curiousAgain = _now + Between(5, 15);
        // It got away. The cat takes that personally.
        _cat.Pose(CatMove.Alert, 2);
        yield return Wait(Between(0.6f, 1.2f));
        if (Chance(0.5f))
        {
            yield return SitDown();
            yield return Keep(CatMove.Wash, 6, Between(2, 5));
        }
    }

    private Vector2 GetMouse() => _scene.Mouse ?? _cat.Position;

    /// <summary>The hill from where a place is easiest to reach. Hills the cat has to walk to count as harder.</summary>
    private int ChooseHill(Vector2 place)
    {
        var (best, least) = (_cat.LaneIndex, float.MaxValue);
        for (var i = 0; i < SnowScene.LaneCount; i++)
        {
            var lane = _scene.Lanes[i];
            var cover = lane.Snow.GetCover(place.X);
            // Hidden there behind a nearer hill, or the mouse is in front of that hill.
            if (_scene.GetNearerCover(i, place.X) < MathF.Max(cover, place.Y))
                continue;
            var effort = MathF.Abs((cover - place.Y) / lane.PixelSize - Reach) / 2 + 5 * Math.Abs(i - _cat.LaneIndex);
            if (effort < least)
                (best, least) = (i, effort);
        }
        return best;
    }

    private IEnumerator<object?> PlayWith(Vector2 place, Func<bool> goOn)
    {
        Face(place.X);
        for (var until = _now + Between(3, 7); _now < until && goOn();)
        {
            var height = GetHeight(place);
            if (height < 0)
                yield return Dig(Between(1, 2.5f), () => AtSnow(_cat.Position.X - _cat.Facing * 11 * _cat.Lane.Spacing));
            else if (height < 12)
                yield return LeapAt(place);
            else if (height <= Reach + 3)
                yield return Keep(CatMove.Bat, 8, Between(1, 2.5f));
            else
                yield return JumpUp(height - Reach + 2);
            yield return Keep(CatMove.Idle, 9, Between(0.2f, 0.8f));
        }
    }

    private IEnumerator<object?> Rest(float seconds, Func<bool> goOn)
    {
        var until = _now + seconds;
        yield return SitDown();
        while (_now < until && goOn())
            yield return Chance(0.2f) ? Keep(CatMove.Wash, 6, Between(1.5f, 4)) : GlanceAround();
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
        _cat.Facing = -_cat.Facing;
        yield return GoTo(_cat.Position.X + _cat.Facing * Between(60, 120) * _cat.Pixel, Dash);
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

    private void Face(float x)
    {
        if (MathF.Abs(x - _cat.Position.X) > 3 * _cat.Pixel)
            _cat.Facing = x > _cat.Position.X ? 1 : -1;
    }

    private IEnumerator<object?> TurnTo(float x)
    {
        var before = _cat.Facing;
        Face(x);
        if (_cat.Facing != before)
            yield return Keep(CatMove.Idle, 8, 0.14f);
    }

    /// <summary>Gets up from sitting or lying, and shakes off the snow if there is much of it.</summary>
    private IEnumerator<object?> StandUp(bool quickly = false)
    {
        var from = _cat.Move switch
        {
            CatMove.Sit or CatMove.Wash or CatMove.Itch => 5,
            CatMove.Loaf or CatMove.Sleep or CatMove.Roll or CatMove.WashBelly => 7,
            CatMove.LieDown => _cat.Frame,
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

    private IEnumerator<object?> SitDown() => _cat.Move is CatMove.Sit or CatMove.Wash or CatMove.Itch ? Wait(0) : LowerTo(5, CatMove.Sit);

    private IEnumerator<object?> LieDown() => _cat.Move is CatMove.Loaf or CatMove.Sleep ? Wait(0) : LowerTo(7, CatMove.Loaf);

    private IEnumerator<object?> LowerTo(int frame, CatMove move)
    {
        for (var i = _cat.Move == CatMove.Sit ? 5 : 0; i <= frame; i++)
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
    private float PickPlace(float nearest, float farthest, float ahead = 0.6f)
    {
        var (left, right) = _cat.GetWalkingRoom();
        var place = _cat.Position.X;
        for (var i = 0; i < 8; i++)
        {
            place = _cat.Position.X + Between(nearest, farthest) * _cat.Pixel * (Chance(ahead - 0.1f * i) ? _cat.Facing : -_cat.Facing);
            if (place > left && place < right && CanBeSeen(_cat.LaneIndex, place))
                return place;
        }
        return Math.Clamp(place, left, right);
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
        while (_now < until && (place - _cat.Position.X) * _cat.Facing > 0 && isEnough?.Invoke() != true)
        {
            _cat.Go(speed);
            yield return null;
        }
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

    /// <summary>
    /// Goes to the next hill, nearer or farther. In between it walks over the slope we look at,
    /// and disappears for a moment behind the top of the nearer hill.
    /// </summary>
    private IEnumerator<object?> CrossTo(int next, float? towards = null)
    {
        yield return StandUp();
        var (left, right) = _cat.GetWalkingRoom();
        // Enough room to walk down diagonally.
        var x = _cat.Position.X;
        var side = towards is { } place && MathF.Abs(place - x) > 40 * _cat.Pixel ? Math.Sign(place - x) : _cat.Facing;
        if (side > 0 ? x > right - 90 * _cat.Pixel : x < left + 90 * _cat.Pixel)
            side = -side;
        yield return TurnTo(x + side * 100 * _cat.Pixel);

        var isNearer = next > _cat.LaneIndex;
        var (far, near) = isNearer ? (_cat.LaneIndex, next) : (next, _cat.LaneIndex);
        float HiddenAt(int lane, float at) => _scene.Lanes[near].Snow.GetCover(at) + 24 * _scene.Lanes[lane].PixelSize;

        _cat.LeaveHill();
        _cat.IsInFront = isNearer;
        var pace = new Vector2(19, 12);
        _cat.Do(CatMove.Walk, pace.Length() / Cat.GetStride(pace.Length()));
        // Down until it can't be seen any more, and up again on the other hill.
        while (_cat.Position.Y < HiddenAt(_cat.LaneIndex, _cat.Position.X))
        {
            Descend(1);
            yield return null;
        }
        _cat.IsInFront = !isNearer;
        _cat.MoveTo(next, new Vector2(_cat.Position.X, HiddenAt(next, _cat.Position.X)), -0.35f * _cat.Facing);
        while (_cat.Position.Y > _cat.GetGround(_cat.Position.X).Y)
        {
            Descend(-1);
            yield return null;
        }
        _cat.ArriveOnHill();

        void Descend(int direction)
        {
            var step = new Vector2(_cat.Facing * pace.X, direction * pace.Y) * _cat.Pixel * _frame;
            var at = _cat.Position + step;
            at.X = Math.Clamp(at.X, left, right);
            _cat.MoveTo(_cat.LaneIndex, at, direction * 0.35f * _cat.Facing);
        }
    }

    private IEnumerator<object?> Leap(float x, float rise, bool isDive = false)
    {
        var (left, right) = _cat.GetWalkingRoom();
        x = Math.Clamp(x, left, right);
        _cat.Jump(_cat.Lane.Flying.AimAt(_cat.Position, new Vector2(x, _cat.GetGround(x).Y), rise * _cat.Pixel));
        _cat.Kick(0, new Vector2(-_cat.Facing * 20, -40), 2);
        var start = _now;
        while (_cat.IsInAir)
        {
            _cat.Pose(CatMove.Leap, _now - start < 0.08f ? 0 : _cat.Velocity.Y < 60 * _cat.Pixel ? 1 : 2);
            yield return null;
        }
        if (isDive)
            yield break;
        _cat.Kick(5, new Vector2(35, -45), 2);
        _cat.Kick(-5, new Vector2(-35, -45), 2);
        // Front paws first, and the hind ones follow.
        _cat.Pose(CatMove.Run, 5);
        yield return Wait(0.07f);
        _cat.Pose(CatMove.Run, 6);
        yield return Wait(0.07f);
        _cat.Do(CatMove.Idle, 8);
    }

    private IEnumerator<object?> LeapAt(Vector2 prey)
    {
        Face(prey.X);
        if (MathF.Abs(prey.X - _cat.Position.X) < 12 * _cat.Pixel && GetHeight(prey) > 12)
            return JumpUp(Math.Clamp(GetHeight(prey) - Reach + 4, 5, HighestJump));
        return Leap(prey.X, Math.Clamp(GetHeight(prey) - 8, 9, HighestJump));
    }

    /// <summary>Up, with its paws in the air. Straight up, or a bit towards something.</summary>
    private IEnumerator<object?> JumpUp(float rise, float? towards = null)
    {
        yield return Keep(CatMove.Crouch, 10, Between(0.25f, 0.6f));
        var gravity = _cat.Lane.Flying.Gravity;
        var up = MathF.Sqrt(2 * gravity * MathF.Max(rise, 3) * _cat.Pixel);
        // With its paws, a bit in front of it, where the flake is at the highest point.
        var aside = towards is { } x ? Math.Clamp(x - _cat.Position.X - 6 * _cat.Facing * _cat.Pixel, -12 * _cat.Pixel, 12 * _cat.Pixel) : 0;
        _cat.Jump(new Vector2(aside * gravity / up, -up));
        _cat.Kick(0, new Vector2(0, -40), 2);
        _cat.Do(CatMove.Bat, 10);
        while (_cat.IsInAir)
        {
            _scene.HitFlakes(_cat.LaneIndex, _cat.Position + new Vector2(6 * _cat.Facing, 2 - Reach) * _cat.Pixel, 6 * _cat.Pixel, new Vector2(110 * _cat.Facing, -110) * _cat.Pixel);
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
        yield return TurnTo(x);
        yield return Keep(CatMove.Crouch, 10, Between(0.6f, 1.5f));
        yield return Leap(x, Between(18, 28), true);

        _cat.Kick(4 * _cat.Facing, new Vector2(_cat.Facing * 30, -80), 9);
        _cat.Kick(8 * _cat.Facing, new Vector2(_cat.Facing * 55, -65), 7);
        _cat.Kick(0, new Vector2(-_cat.Facing * 40, -75), 7);
        _cat.Lean = 0.5f;
        _cat.Do(CatMove.Burrow, 7);
        for (var until = _now + Between(0.9f, 2); _now < until;)
        {
            // Only the rump sticks out, wriggling.
            _cat.Depth = 9 + 1.5f * MathF.Sin(16 * _now);
            if (Chance(8 * _frame))
                _cat.Kick(9 * _cat.Facing, new Vector2(_cat.Facing * 15, -45), 1);
            yield return null;
        }
        _cat.TakeOnBack(9);
        _cat.Lean = 0;
        _cat.Depth = 0;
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
    private IEnumerator<object?> Roll()
    {
        // Down, paddling for a while, and round again.
        var paddling = 6 * _random.Next(1, 4);
        for (var i = 0; i < 4 + paddling; i++)
        {
            var frame = i < 2 ? i : i < 2 + paddling ? 2 + (i - 2) % 6 : i - paddling + 6;
            _cat.Pose(CatMove.Roll, frame);
            var side = Chance(0.5f) ? 1 : -1;
            if (frame is > 1 and < 8)
                _cat.Kick(side * Between(3, 10), new Vector2(side * 32, -50), 2);
            yield return Wait(0.15f);
        }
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

    /// <summary>
    /// Digs with its back towards a place, so that the snow lands there. It fetches the snow from
    /// farther away as the pile gets wider and the holes around it get deeper.
    /// </summary>
    private IEnumerator<object?> Pile(float place, float seconds, Func<bool> goOn)
    {
        var side = _cat.Position.X < place ? -1 : 1;
        for (var until = _now + seconds; _now < until && goOn();)
        {
            if (FindSnow(place, side) is not { } spot)
            {
                side = -side;
                if (FindSnow(place, side) is not { } other)
                    yield break;
                spot = other;
            }
            // Not back and forth for a single step.
            var ahead = (spot - _cat.Position.X) * side / _cat.Pixel;
            if (ahead is > 0 or < -8)
                yield return GoTo(spot, Stroll, () => !goOn());
            if (_cat.Facing != side)
            {
                _cat.Facing = side;
                yield return Keep(CatMove.Idle, 8, 0.2f);
            }
            yield return Dig(Between(2, 4.5f), () => AtSnow(place + Between(-5, 5) * _cat.Lane.Spacing));
            if (Chance(0.25f))
            {
                _cat.Facing = -side;
                yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.3f));
            }
            if (Chance(0.2f))
                side = -side;
        }
    }

    /// <summary>How many flakes a pile sticks out above the snow around it.</summary>
    private float GetPileHeight(float place)
    {
        var snow = _cat.Lane.Snow;
        var middle = snow.GetColumn(place);
        return MathF.Max(0, snow.GetLayers(middle) - 7);
    }

    /// <summary>Where to stand to dig up snow for a pile, on one side of it. Null if there is none left within reach.</summary>
    private float? FindSnow(float place, int side)
    {
        var snow = _cat.Lane.Snow;
        var (left, right) = _cat.GetWalkingRoom();
        var foot = (int)GetPileHeight(place) + 12;
        for (var distance = foot; distance < foot + 45; distance += 2)
        {
            var stand = place + side * (distance - 4) * _cat.Lane.Spacing;
            if (stand < left || stand > right)
                return null;
            var layers = 0f;
            for (var i = 0; i < 4; i++)
                layers += snow.GetLayers(snow.GetColumn(place + side * (distance + i) * _cat.Lane.Spacing)) / 4f;
            if (layers > 3.5f)
                return stand;
        }
        return null;
    }

    #endregion
}
