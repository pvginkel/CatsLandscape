using System.Numerics;
using System.Runtime.InteropServices;

namespace CatsLandscape.Scene;

public enum Snowfall
{
    Light,
    Normal,
    Heavy
}

/// <summary>A round dot as the graphics card receives it.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Dot(float X, float Y, float Radius, float Opacity);

/// <summary>
/// Everything that moves: flakes falling at several distances, the hills they land on, the wind
/// a fast mouse stirs up, the snow a slow one pushes, and the cats. Knows nothing about windows
/// or drawing.
/// </summary>
public sealed class SnowScene
{
    public const int LaneCount = 4;
    /// <summary>One of each in the sheet. Not all of them are in the picture at the same time.</summary>
    public const int CatCount = 6;

    // 0 is the same everywhere. At 1 the thickest snowfall can be 7 times the thinnest, at 2 already 50 times.
    private const float Unevenness = 2.2f;

    private struct Flake
    {
        public Vector2 Position;
        public Vector2 Velocity;
        public float FallSpeed;
        public float Sway;
        public float SwayRate;
        public int Size;
    }

    private readonly float _height;
    private readonly float _scale;
    private readonly Random _random;
    private readonly WindField _wind;
    private readonly List<Flake>[] _flakes = new List<Flake>[LaneCount];
    private readonly List<Cat> _cats = [];
    // The same cats, in the order in which they are drawn.
    private readonly List<Cat> _drawn = [];
    private readonly float[] _spawnDebt = new float[LaneCount];
    // Kept per lane, because making them again for every step costs memory all day.
    private readonly Func<Vector2, int, int, bool>[] _tryCatch;
    private readonly Func<Vector2, int, Dot>[] _toDot;
    // A float would stop counting after a few days.
    private double _clock;
    private float _time => (float)_clock;

    private Vector2? _mouse;
    private Vector2 _mouseVelocity;
    private Vector2 _restPlace;
    private float _firmness;
    private Lane? _touchedLane;
    private Snowball? _pushedBall;
    private int _pushedTo;

    /// <param name="groundBottom">Where the visible ground ends: the top of the taskbar, if there is one.</param>
    /// <param name="saved">Snow from an earlier run, or null to start with bare hills.</param>
    public SnowScene(int width, int height, int groundBottom, Snowfall snowfall, SavedSnow? saved = null, int? seed = null, int cats = CatCount)
    {
        Width = width;
        _height = height;
        _scale = height / 2160f;
        _random = seed is { } value ? new Random(value) : new Random();
        _wind = new WindField(width, height, 32 * _scale);
        Snowfall = snowfall;
        _tryCatch = [.. Enumerable.Range(0, LaneCount).Select(MakeTryCatch)];
        _toDot = [.. Enumerable.Range(0, LaneCount).Select(MakeToDot)];

        Lanes = new Lane[LaneCount];
        for (var i = 0; i < LaneCount; i++)
        {
            var before = saved?.Lanes[i];
            var lane = Lanes[i] = new Lane(i, LaneCount, width, height, groundBottom, before?.Shape ?? _random.NextSingle(), _random);
            if (before != null)
            {
                foreach (var flake in before.Flakes)
                    lane.Snow.Restore(flake);
                lane.Snow.RestoreFirmness(before.Firmness);
                if (before.Snowman is { } snowman && !Lanes.Take(i).Any(p => p.Balls.Snowman != null))
                    lane.Balls.Restore(snowman);
                foreach (var ball in before.Balls)
                    lane.Balls.Restore(ball);
            }

            _flakes[i] = [];
            for (var j = 0; j < TargetCount(i); j++)
            {
                var flake = NewFlake(lane);
                // The snow can be higher than the hill was meant to be.
                flake.Position.Y = _random.NextSingle() * MathF.Min(lane.Level, lane.Snow.GetCover(flake.Position.X));
                _flakes[i].Add(flake);
            }
        }

        // They come walking in from the side, one by one. A single cat begins on the nearest hill.
        for (var i = 0; i < cats; i++)
            _cats.Add(new Cat(this, i, LaneCount - 1 - i % LaneCount, cats > 1, new Random(_random.Next())));
        SortCats();
        Group = new CatGroup(this, _cats, seed is { } other ? new Random(other) : new Random());
    }

    public int Width { get; }
    /// <summary>Size of everything relative to a 4K screen.</summary>
    public float Scale => _scale;
    public Lane[] Lanes { get; }
    public IReadOnlyList<Cat> Cats => _cats;
    public CatGroup Group { get; }
    /// <summary>There is never more than one, also counting one that isn't finished.</summary>
    public Snowman? Snowman
    {
        get
        {
            foreach (var lane in Lanes)
            {
                if (lane.Balls.Snowman is { } snowman)
                    return snowman;
            }
            return null;
        }
    }

    /// <summary>Where the mouse is, or null while it is not over the bare desktop.</summary>
    public Vector2? Mouse => _mouse;
    /// <summary>In pixels of a 4K screen per second.</summary>
    public float MouseSpeed => _mouse == null ? 0 : _mouseVelocity.Length() / _scale;
    /// <summary>In pixels per second.</summary>
    public Vector2 MouseVelocity => _mouseVelocity;
    /// <summary>For how many seconds the mouse has been hanging still.</summary>
    public float MouseRest { get; private set; }

    public Snowfall Snowfall { get; set; }
    public int FallingCount => _flakes.Sum(p => p.Count);

    public SavedSnow GetSnow() =>
        new(Lanes.Select((p, i) => new SavedLane(p.Shape, p.Snow.GetLying().ToList(), p.Snow.GetFirmness(), GetLooseBalls(i), p.Balls.Snowman?.ToSaved())).ToList());

    /// <summary>With the one that is on its way to this hill, and without one that is on its way to another hill.</summary>
    private IReadOnlyList<SavedBall> GetLooseBalls(int lane)
    {
        var balls = Lanes[lane].Balls;
        if (Group.Plan.GetInBetween() is not var (ball, hill, saved))
            return balls.GetLoose();
        return hill == lane ? [.. balls.GetLoose(ball), saved] : balls.GetLoose(ball);
    }

    /// <param name="mouse">The mouse position in the scene, or null while it is not over the bare desktop.</param>
    public void Update(float dt, Vector2? mouse)
    {
        _clock += dt;
        MoveMouse(dt, mouse);
        _wind.Update(dt);

        for (var i = 0; i < LaneCount; i++)
        {
            AddFlakes(i, dt);
            MoveFlakes(i, dt);
            Lanes[i].Flying.Update(dt, _tryCatch[i]);
            Lanes[i].Snow.Update(dt);
            Lanes[i].Balls.Update(dt);
            if (Lanes[i].Balls.HasLostOne && !Group.Plan.TakeOut(Lanes[i]))
                Group.MissBall();
            foreach (var hat in Lanes[i].Hats)
                hat.Update(dt);
            Lanes[i].Hats.RemoveAll(p => p.IsGone);
        }
        Group.Update(dt, MouseRest);
        foreach (var cat in _cats)
            cat.Update(dt);
        SortCats();
        foreach (var cat in _drawn)
            cat.StayOnTop();
    }

    /// <summary>A cat on top of another one is drawn right after it, so that nobody who walks by gets in between.</summary>
    private void SortCats()
    {
        _drawn.Clear();
        foreach (var cat in _cats)
        {
            if (cat.Backdrop == null)
                AddToDrawn(cat);
        }
    }

    private void AddToDrawn(Cat cat)
    {
        _drawn.Add(cat);
        foreach (var other in _cats)
        {
            if (other.Backdrop == cat)
                AddToDrawn(other);
        }
    }

    private Func<Vector2, int, int, bool> MakeTryCatch(int lane) => (position, size, side) => IsCaught(lane, position, size, side, true);
    private Func<Vector2, int, Dot> MakeToDot(int lane) => (position, size) => ToDot(lane, position, size);

    /// <param name="onlyResting">Whether cats that stand or walk let it pass.</param>
    private bool IsCaught(int lane, Vector2 position, int size, int side = 0, bool onlyResting = false)
    {
        // This is asked for every flake.
        foreach (var cat in _cats)
        {
            if (cat.LaneIndex == lane && IsCaughtBy(cat, position, size, side, onlyResting))
                return true;
        }
        return Lanes[lane].Balls.TryCatch(position, size, side);
    }

    /// <summary>In a pile of cats the upper one catches it first.</summary>
    private static bool IsCaughtBy(Cat cat, Vector2 position, int size, int side, bool onlyResting) =>
        cat.Above is { } above && IsCaughtBy(above, position, size, side, onlyResting)
        || (!onlyResting || cat.IsResting) && cat.TryCatch(position, size, side);

    /// <summary>Whether there is room for another snowball on a hill. Always for the two that an unfinished snowman still needs.</summary>
    public bool MayMakeBall(Lane lane) => lane.Balls.LooseCount + (Group.Plan.IsExpectedOn(lane) ? 1 : 0) < Snowballs.Most
        && (lane.Balls.Snowman is { IsFinished: false } || Lanes.Sum(p => p.Balls.LooseCount) + (Group.Plan.Brought is { IsOutside: true } ? 1 : 0) < Snowballs.MostTogether);

    /// <summary>Makes a ball that lies still the lowest one of a snowman. Null if it is too small or too large, if the snow isn't level there, or if there is a snowman already.</summary>
    public Snowman? StartSnowman(Lane lane, Snowball ball) =>
        Snowman == null && !ball.IsGone && ball.IsAtRest && lane.Balls.All.Contains(ball) && ball.Count >= Snowman.BaseSize.Least && ball.Count <= Snowman.BaseSize.Most
            ? lane.Balls.StartSnowman(ball) : null;

    /// <summary>Writes the dots of the snow that lies on one lane and on its balls, and of what is on its way to a ball, and returns how many there are.</summary>
    public int WriteLyingDots(int lane, Span<Dot> target)
    {
        var count = 0;
        foreach (var column in Lanes[lane].OldSnow)
        {
            if (column.Length == 0)
                continue;
            var cover = GetNearerCover(lane, column[0].X);
            foreach (var dot in column)
            {
                if (count == target.Length || dot.Y + dot.Radius >= cover)
                    break;
                target[count++] = FadeOut(dot, cover);
            }
        }
        count += Lanes[lane].Snow.WriteDots(target[count..], _toDot[lane]);
        return count + Lanes[lane].Balls.WriteDots(target[count..], _toDot[lane]);
    }

    /// <summary>Writes the drawings that aren't cats, those behind the cats of a lane or those in front of them, and returns how many there are.</summary>
    public int WriteThings(int lane, Span<Sprite> target, bool isInFront)
    {
        var count = isInFront ? 0 : Lanes[lane].Balls.Snowman?.WriteSprites(target) ?? 0;
        foreach (var hat in Lanes[lane].Hats)
        {
            if (hat.IsCarried == isInFront && count < target.Length)
                target[count++] = hat.ToSprite();
        }
        return count;
    }

    /// <summary>The same for all other snow: what falls, what a cat throws up and what lies on its back.</summary>
    public int WriteFlyingDots(int lane, Span<Dot> target)
    {
        var count = 0;
        foreach (ref readonly var flake in CollectionsMarshal.AsSpan(_flakes[lane]))
        {
            if (count == target.Length)
                break;
            target[count++] = ToDot(lane, flake.Position, flake.Size);
        }
        count += Lanes[lane].Flying.WriteDots(target[count..], _toDot[lane]);
        for (var i = 0; i < _drawn.Count; i++)
        {
            if (_drawn[i].LaneIndex == lane)
                count += WriteDotsOnCat(i, target[count..]);
        }
        return count;
    }

    /// <summary>Writes the cats on a lane from back to front, and returns how many there are.</summary>
    public int WriteCats(int lane, Span<Sprite> target)
    {
        var count = 0;
        foreach (var cat in _drawn)
        {
            if (cat.LaneIndex == lane && count < target.Length)
                target[count++] = cat.ToSprite();
        }
        return count;
    }

    private int WriteDotsOnCat(int index, Span<Dot> target)
    {
        var lane = _drawn[index].LaneIndex;
        return _drawn[index].WriteDots(target, (position, size) => IsHidden(position) ? default : ToDot(lane, position, size));

        // The snow on a cat is behind the cats that are drawn after it.
        bool IsHidden(Vector2 position)
        {
            for (var i = index + 1; i < _drawn.Count; i++)
            {
                if (_drawn[i].LaneIndex == lane && _drawn[i].Hides(position))
                    return true;
            }
            return false;
        }
    }

    private Dot ToDot(int lane, Vector2 position, int size) =>
        FadeOut(Lanes[lane].ToDot(position, size), GetNearerCover(lane, position.X));

    /// <summary>Fades a dot out before it disappears behind a nearer hill, because half dots spoil the grid.</summary>
    private Dot FadeOut(Dot dot, float cover) =>
        dot with { Opacity = dot.Opacity * Math.Clamp((cover - dot.Y - dot.Radius) / (5 * _scale), 0, 1) };

    /// <summary>Y of the highest snow in front of a lane, at this X.</summary>
    public float GetNearerCover(int lane, float x)
    {
        var cover = float.MaxValue;
        for (var i = lane + 1; i < LaneCount; i++)
            cover = MathF.Min(cover, Lanes[i].Snow.GetCover(x));
        return cover;
    }

    /// <summary>The falling flake closest to a place, no farther away than this. Null if there is none.</summary>
    public Vector2? FindFlake(int lane, Vector2 place, float reach)
    {
        Vector2? closest = null;
        foreach (ref readonly var flake in CollectionsMarshal.AsSpan(_flakes[lane]))
        {
            if (Vector2.Distance(flake.Position, place) is var distance && distance < reach)
                (closest, reach) = (flake.Position, distance);
        }
        return closest;
    }

    /// <summary>Hits the falling flakes around a place, so that they fly off.</summary>
    public void HitFlakes(int lane, Vector2 place, float reach, Vector2 velocity)
    {
        foreach (ref var flake in CollectionsMarshal.AsSpan(_flakes[lane]))
        {
            if (Vector2.Distance(flake.Position, place) < reach)
                flake.Velocity = velocity;
        }
    }

    private void MoveMouse(float dt, Vector2? mouse)
    {
        // Coming back from another window is a jump, not a gust.
        var velocity = mouse is { } to && _mouse is { } from && dt > 0 ? (to - from) / dt : Vector2.Zero;
        if (velocity != Vector2.Zero)
        {
            var gust = velocity * 0.095f;
            var limit = 410 * _scale;
            if (gust.Length() > limit)
                gust *= limit / gust.Length();
            _wind.Push(_mouse!.Value, mouse!.Value, gust, 52 * _scale);
        }
        _mouse = mouse;
        if (mouse is { } place && Vector2.Distance(place, _restPlace) < 14 * _scale)
            MouseRest += dt;
        else
            (MouseRest, _restPlace) = (0, mouse ?? default);
        _mouseVelocity += (velocity - _mouseVelocity) * (1 - MathF.Exp(-dt / 0.06f));
        TouchSnow(dt);
    }

    /// <summary>
    /// A slow mouse in the snow is like a flake that is dragged through it: it takes along a few
    /// others, and the snow closes behind it. Only going back and forth on purpose changes a pile.
    /// A fast mouse is only passing, and one that rests has the snow close around it.
    /// </summary>
    private void TouchSnow(float dt)
    {
        var speed = _mouse == null ? 0 : _mouseVelocity.Length() / _scale;
        var wanted = MathF.Min(speed / 40, 1) * (1 - Math.Clamp((speed - 700) / 700, 0, 1));
        // It gets firm in a moment, so that a mouse braking on its way to the taskbar leaves no marks.
        _firmness += (wanted - _firmness) * (1 - MathF.Exp(-dt / (wanted < _firmness ? 0.05f : 0.25f)));

        PushBall();
        var lane = _mouse is { } mouse && _firmness > 0.3f ? FindTouchedLane(mouse) : null;
        if (lane != _touchedLane)
            _touchedLane?.Snow.Drag(default, 0, default);
        _touchedLane = lane;
        lane?.Snow.Drag(_mouse!.Value, GetReach(lane) * _firmness, _mouseVelocity);
    }

    /// <summary>A slow mouse that runs into a ball from the side pushes it along.</summary>
    private void PushBall()
    {
        if (_mouse is not { } mouse || _firmness <= 0.3f)
        {
            _pushedBall = null;
            return;
        }

        if (_pushedBall is not { IsGone: false } || !IsTouching(_pushedBall, mouse))
        {
            // Nearer hills hide what is behind them.
            var lane = Array.FindLastIndex(Lanes, p => p.Balls.All.Any(q => q.Snowman == null && IsTouching(q, mouse)));
            _pushedBall = lane >= 0 && mouse.Y < GetNearerCover(lane, mouse.X) ? Lanes[lane].Balls.All.First(p => p.Snowman == null && IsTouching(p, mouse)) : null;
            _pushedTo = 0;
        }
        if (_pushedBall is not { } ball)
            return;
        // Once it is inside of it the mouse has to come from behind.
        if (_pushedTo == 0 && MathF.Abs(_mouseVelocity.X) > 20 * _scale && (ball.Position.X - mouse.X) * _mouseVelocity.X > 0)
            _pushedTo = MathF.Sign(_mouseVelocity.X);
        var aside = mouse.Y - ball.Position.Y;
        if (_pushedTo != 0)
            ball.Push(mouse.X + _pushedTo * MathF.Sqrt(MathF.Max(0, ball.Radius * ball.Radius - aside * aside)), _pushedTo, true);
    }

    private bool IsTouching(Snowball ball, Vector2 mouse) => Vector2.Distance(ball.Position, mouse) < ball.Radius + 3 * _scale;

    /// <summary>How far the mouse reaches into the snow around it: about one flake.</summary>
    private static float GetReach(Lane lane) => 0.9f * lane.Spacing;

    /// <summary>The mouse touches the hill you see under it, and stays with it until it leaves the snow.</summary>
    private Lane? FindTouchedLane(Vector2 mouse)
    {
        var seen = Lanes.LastOrDefault(p => p.Snow.IsReached(mouse, 0)) ?? Lanes.LastOrDefault(p => p.Snow.IsReached(mouse, GetReach(p)));
        if (_touchedLane is not { } current || seen == current || !current.Snow.IsReached(mouse, GetReach(current)))
            return seen;

        // A nearer hill takes over once the mouse is clearly in front of it, not when it only grazes the edge.
        return seen!.Nearness > current.Nearness && seen.Snow.IsReached(mouse, -GetReach(seen)) ? seen : current;
    }

    private int TargetCount(int lane)
    {
        var total = Snowfall switch
        {
            Snowfall.Light => 420,
            Snowfall.Heavy => 2600,
            _ => 1100
        };
        // Far away there is more air to look through, so more and smaller flakes.
        ReadOnlySpan<float> share = [0.34f, 0.28f, 0.22f, 0.16f];
        return (int)(total * share[lane]);
    }

    private float AverageFallSpeed(Lane lane) => lane.Mix(52, 128) * _scale;

    private Flake NewFlake(Lane lane)
    {
        // Large flakes fall faster. Not all of one size at the same speed, or they'd come down in sheets.
        var size = FlakeSize.Pick(_random);
        var speed = AverageFallSpeed(lane) * (0.65f + 0.3f * FlakeSize.GetRadius(size) + 0.15f * _random.NextSingle());
        return new Flake
        {
            Position = new Vector2(PickPlace(lane), -10 * _scale),
            Velocity = new Vector2(0, speed),
            FallSpeed = speed,
            Sway = _random.NextSingle() * MathF.Tau,
            SwayRate = 0.5f + _random.NextSingle(),
            Size = size
        };
    }

    /// <summary>
    /// Snow comes down thicker in some places than in others, and those places slowly move. That
    /// is what makes piles.
    /// </summary>
    private float PickPlace(Lane lane)
    {
        while (true)
        {
            var x = lane.Left + _random.NextSingle() * (lane.Right - lane.Left);
            // In columns, so that piles on all hills are about equally steep.
            var column = x / lane.Spacing;
            var start = 40 * lane.Shape;
            var thickness = 0.45f * MathF.Sin(column * 0.06f + _time * 0.003f + start)
                          + 0.35f * MathF.Sin(column * 0.11f - _time * 0.005f + 2.3f * start)
                          + 0.20f * MathF.Sin(column * 0.19f + _time * 0.008f + 4.1f * start);
            if (_random.NextSingle() < MathF.Exp(Unevenness * (thickness - 1)))
                return x;
        }
    }

    private void AddFlakes(int index, float dt)
    {
        var lane = Lanes[index];
        var missing = TargetCount(index) - _flakes[index].Count;
        if (missing <= 0)
        {
            _spawnDebt[index] = 0;
            return;
        }

        // Replace landed flakes at the rate they fall, so the sky never fills in visible waves.
        _spawnDebt[index] += TargetCount(index) * AverageFallSpeed(lane) / lane.Level * 1.15f * dt;
        for (; _spawnDebt[index] >= 1 && missing > 0; _spawnDebt[index]--, missing--)
            _flakes[index].Add(NewFlake(lane));
    }

    private void MoveFlakes(int index, float dt)
    {
        var lane = Lanes[index];
        var flakes = _flakes[index];
        var follow = lane.Mix(0.45f, 1f);
        var breeze = (16 * MathF.Sin(_time * 0.11f) + 10 * MathF.Sin(_time * 0.29f + 1.7f)) * lane.Mix(0.6f, 1.3f) * _scale;

        for (var i = flakes.Count - 1; i >= 0; i--)
        {
            var flake = flakes[i];
            var air = _wind.Sample(flake.Position.X, flake.Position.Y) * follow;
            flake.Sway += flake.SwayRate * dt;
            var wanted = air + new Vector2(breeze + 14 * _scale * MathF.Sin(flake.Sway), flake.FallSpeed);
            flake.Velocity += (wanted - flake.Velocity) * (1 - MathF.Exp(-dt / 0.16f));
            flake.Position += flake.Velocity * dt;

            if (flake.Position.X < lane.Left)
                flake.Position.X += lane.Right - lane.Left;
            else if (flake.Position.X >= lane.Right)
                flake.Position.X -= lane.Right - lane.Left;
            flake.Position.Y = MathF.Max(flake.Position.Y, -_height * 0.1f);

            if (IsCaught(index, flake.Position, flake.Size)
                || lane.Snow.TryLand(flake.Position, flake.Velocity.Length(), flake.Size))
            {
                flakes[i] = flakes[^1];
                flakes.RemoveAt(flakes.Count - 1);
                continue;
            }
            flakes[i] = flake;
        }
    }
}
