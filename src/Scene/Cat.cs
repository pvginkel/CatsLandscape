using System.Numerics;

namespace SnowLandscape.Scene;

/// <summary>
/// The body of a cat: where it is, how it moves over the snow and what it does to the snow with
/// its paws. What it wants is up to <see cref="CatMind"/>. All its distances are in cat pixels,
/// so that a cat on a far hill does the same as one nearby, only smaller.
/// </summary>
public sealed class Cat
{
    // The paws are a bit in the snow.
    private const float Sink = 1.5f;
    // Middle of the body to the paws.
    private const float HalfBody = 6;
    private const float Steepest = 0.9f;
    // Snow on its back is on the same grid as the snow on the ground: two pixels per flake.
    private const int BackColumns = CatArt.Width / 2;

    private readonly SnowScene _scene;
    private readonly Random _random;
    private readonly int _look;
    private readonly List<(int Column, int Size)> _onBack = [];
    private float _moveTime;
    private float _rate;
    private int _pose = -1;
    private float _walked;
    private float _untilFlatten;
    private int _pushed = -1;

    /// <param name="look">Which of the cats in the sheet it is.</param>
    public Cat(SnowScene scene, int look, int lane, float x, Random random)
    {
        _scene = scene;
        _look = look;
        _random = random;
        LaneIndex = lane;
        Position = new Vector2(x, GetGround(x).Y);
        Mind = new CatMind(this, scene, random);
    }

    public CatMind Mind { get; }

    public int LaneIndex { get; private set; }
    public Lane Lane => _scene.Lanes[LaneIndex];
    /// <summary>The size of a cat pixel on the screen.</summary>
    public float Pixel => Lane.PixelSize;

    /// <summary>The ground between its paws, on the screen.</summary>
    public Vector2 Position { get; private set; }
    public Vector2 Velocity { get; private set; }
    /// <summary>1 to the right, -1 to the left.</summary>
    public int Facing { get; set; } = 1;
    /// <summary>In cat pixels per second.</summary>
    public float Speed { get; private set; }
    public float Slope { get; private set; }
    public bool IsInAir { get; private set; }
    /// <summary>How deep it is in the snow, in cat pixels, and how far its nose points down.</summary>
    public float Depth { get; set; }
    public float Lean { get; set; }
    /// <summary>On its way to another hill, so not on the snow.</summary>
    public bool IsCrossing { get; private set; }
    /// <summary>On the slope that faces us, instead of on top of the hill.</summary>
    public bool IsInFront { get; set; }

    public CatMove Move { get; private set; }
    public int Frame => _pose >= 0 ? _pose : (int)_moveTime % CatArt.CountFrames(Move);
    /// <summary>How many times the current move has been completed.</summary>
    public float Rounds => _moveTime / CatArt.CountFrames(Move);
    public int SnowOnBack => _onBack.Count;

    /// <summary>Does a move over and over, or keeps doing it.</summary>
    /// <param name="rate">Frames per second.</param>
    public void Do(CatMove move, float rate)
    {
        if (Move != move || _pose >= 0)
            _moveTime = 0;
        (Move, _rate, _pose) = (move, rate, -1);
    }

    /// <summary>Holds one frame of a move.</summary>
    public void Pose(CatMove move, int frame) => (Move, _pose) = (move, frame);

    public void Go(float speed)
    {
        Speed = speed;
        if (speed > 60)
            Do(CatMove.Run, speed / 5.6f);
        else
            Do(CatMove.Walk, speed / 2.6f);
    }

    public void Stop() => Speed = 0;

    public void Jump(Vector2 velocity)
    {
        Stop();
        Velocity = velocity;
        IsInAir = true;
    }

    /// <summary>Leaves the snow on top of the hill, on the way to another one. Until it arrives it goes where it is told.</summary>
    public void LeaveHill()
    {
        Stop();
        IsCrossing = true;
    }

    public void MoveTo(int lane, Vector2 position, float slope) => (LaneIndex, Position, Slope) = (lane, position, slope);

    public void ArriveOnHill() => (IsCrossing, IsInFront) = (false, false);

    /// <summary>Where the cat would stand at this X on its own hill, and how much the snow slopes there.</summary>
    public (float Y, float Slope) GetGround(float x)
    {
        float Cover(float at) => (Lane.Snow.GetCover(at - 2 * Pixel) + Lane.Snow.GetCover(at) + Lane.Snow.GetCover(at + 2 * Pixel)) / 3;
        var (left, right) = (Cover(x - HalfBody * Pixel), Cover(x + HalfBody * Pixel));
        // On top of a narrow pile it stands on the pile, not around it.
        var y = MathF.Min((left + right) / 2, Cover(x) + 2 * Pixel);
        return (y + Sink * Pixel, Math.Clamp((right - left) / (2 * HalfBody * Pixel), -Steepest, Steepest));
    }

    public void Update(float dt)
    {
        _moveTime += _rate * dt;
        Mind.Update(dt);

        if (IsInAir)
        {
            Velocity += new Vector2(0, Lane.Flying.Gravity * dt);
            var (left, right) = GetWalkingRoom();
            Position = Vector2.Clamp(Position + Velocity * dt, new Vector2(left, float.MinValue), new Vector2(right, float.MaxValue));
            var tilt = Math.Clamp(Velocity.Y / MathF.Max(MathF.Abs(Velocity.X), 60 * Pixel), -0.8f, 0.8f) * MathF.Sign(Facing);
            Slope += (tilt - Slope) * (1 - MathF.Exp(-dt / 0.06f));
            var ground = GetGround(Position.X).Y;
            if (Velocity.Y > 0 && Position.Y >= ground)
            {
                Position = Position with { Y = ground };
                IsInAir = false;
            }
        }
        else if (!IsCrossing)
        {
            Walk(dt);
        }
        LoseSnow(dt);
    }

    /// <summary>The first and last X where a cat stays in sight.</summary>
    public (float Left, float Right) GetWalkingRoom() => (16 * Pixel, _scene.Width - 16 * Pixel);

    private void Walk(float dt)
    {
        var (left, right) = GetWalkingRoom();
        // Uphill is slower.
        var step = Facing * Speed * Pixel * dt * (1 - 0.4f * MathF.Max(0, -Slope * Facing));
        var x = Position.X + step;
        // It comes in from outside the screen, and never leaves it again.
        if (x < left && step < 0 || x > right && step > 0)
            x = Position.X;
        var (y, slope) = GetGround(x);
        y += Depth * Pixel;
        slope += Lean * Facing;
        Position = new Vector2(x, Position.Y + (y - Position.Y) * (1 - MathF.Exp(-dt / 0.07f)));
        Slope += (slope - Slope) * (1 - MathF.Exp(-dt / 0.1f));

        _untilFlatten -= dt;
        if (_untilFlatten < 0 && Depth == 0)
        {
            _untilFlatten = 0.12f;
            Lane.Snow.Flatten(Lane.Snow.GetColumn(x - 8 * Pixel), Lane.Snow.GetColumn(x + 8 * Pixel), 60 * Pixel);
        }

        _walked += MathF.Abs(step) / Pixel;
        if (_walked < (Speed > 60 ? 14 : 10))
            return;
        _walked = 0;
        if (Speed > 60)
            Kick(-Facing * HalfBody, new Vector2(-Facing * 45, -70), _random.Next(1, 4));
        else if (_random.NextSingle() < 0.35f)
            Kick(-Facing * HalfBody, new Vector2(-Facing * 15, -45), 1);
    }

    /// <summary>Throws up a few flakes from the snow next to a paw.</summary>
    /// <param name="offset">From the middle of the cat, in cat pixels.</param>
    /// <param name="velocity">In cat pixels per second.</param>
    public void Kick(float offset, Vector2 velocity, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var column = Lane.Snow.GetColumn(Position.X + (offset + 3 * (_random.NextSingle() - 0.5f)) * Pixel);
            if (!Lane.Snow.TryTake(column, out var from, out var size))
                continue;
            var spread = new Vector2(30 * (_random.NextSingle() - 0.5f), 30 * (_random.NextSingle() - 0.5f));
            Lane.Flying.Throw(from, (velocity + spread) * Pixel, size);
        }
    }

    /// <summary>One scrape with a paw: takes snow from under its nose and throws it backwards over a place.</summary>
    /// <returns>Whether there was any snow.</returns>
    public bool Scrape(Vector2 target, int count)
    {
        var found = false;
        for (var i = 0; i < count; i++)
        {
            var column = Lane.Snow.GetColumn(Position.X + Facing * (5 + 6 * _random.NextSingle()) * Pixel);
            if (!Lane.Snow.TryTake(column, out _, out var size))
                continue;
            found = true;
            // It comes out behind the cat, between the hind paws.
            var from = Position + new Vector2(-Facing * (4 + 3 * _random.NextSingle()), -3 - 3 * _random.NextSingle()) * Pixel;
            var rise = (8 + 14 * _random.NextSingle()) * Pixel;
            Lane.Flying.Throw(from, Lane.Flying.AimAt(from, target with { X = target.X + 5 * (_random.NextSingle() - 0.5f) * Lane.Spacing }, rise), size, true);
        }
        return found;
    }

    /// <summary>Pushes the snow in front of its chest along, down to a number of layers.</summary>
    public void PushAhead(int layers)
    {
        var column = Lane.Snow.GetColumn(Position.X + Facing * 9 * Pixel);
        if (column == _pushed)
            return;
        _pushed = column;
        while (Lane.Snow.GetLayers(column) > Math.Max(layers, 1) && Lane.Snow.TryTake(column, out var from, out var size))
            Lane.Flying.Throw(from, new Vector2(Facing * (30 + 40 * _random.NextSingle()), -30 - 30 * _random.NextSingle()) * Pixel, size, true);
    }

    /// <summary>A flake lands on the back of a cat that sits still.</summary>
    public bool TryCatch(Vector2 position, int size)
    {
        if (IsInAir || IsCrossing || Speed > 0 || Move is not (CatMove.Idle or CatMove.Sit or CatMove.Loaf or CatMove.Sleep))
            return false;
        var x = (position.X - Position.X) / Pixel * Facing + CatArt.Width / 2;
        if (x is < 0 or >= CatArt.Width)
            return false;
        var column = (int)x / 2;
        var layers = _onBack.Count(p => p.Column == column);
        if (GetBack(column) < 3 || layers >= (Move == CatMove.Sleep ? 4 : 2))
            return false;
        var top = GetPlaceOnBack(column, layers).Y;
        if (position.Y < top || position.Y > top + 4 * Pixel)
            return false;
        _onBack.Add((column, size));
        return true;
    }

    /// <summary>Throws off part of the snow on its back.</summary>
    /// <param name="speed">In cat pixels per second.</param>
    public void ShakeOff(float part, float speed)
    {
        for (var i = _onBack.Count - 1; i >= 0; i--)
        {
            if (_random.NextSingle() >= part)
                continue;
            var direction = 2 * _random.NextSingle() - 1;
            Lane.Flying.Throw(GetPlaceOnBack(_onBack[i].Column, 1), new Vector2(direction, -0.4f - 0.6f * _random.NextSingle()) * speed * Pixel, _onBack[i].Size);
            _onBack.RemoveAt(i);
        }
    }

    /// <summary>Puts snow on its back, for a cat that comes up from under it.</summary>
    public void TakeOnBack(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var column = _random.Next(7, 16);
            if (Lane.Snow.TryTake(Lane.Snow.GetColumn(Position.X + (column * 2 - CatArt.Width / 2) * Facing * Pixel), out _, out var size))
                _onBack.Add((column, size));
        }
    }

    public Sprite ToSprite() =>
        new(MathF.Round(Position.X), MathF.Round(Position.Y), Pixel, Slope, Frame, CatArt.GetRow(_look, Move), Facing, Lane.Mix(0.6f, 1));

    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        Span<int> layers = stackalloc int[BackColumns];
        var count = 0;
        foreach (var (column, size) in _onBack)
        {
            if (count == target.Length)
                break;
            target[count++] = toDot(GetPlaceOnBack(column, layers[column]++), size);
        }
        return count;
    }

    private int GetBack(int column) => Math.Max(CatArt.GetHeight(_look, Move, Frame, 2 * column), CatArt.GetHeight(_look, Move, Frame, 2 * column + 1));

    private Vector2 GetPlaceOnBack(int column, int layer)
    {
        var x = Facing * (2 * column + 1 - CatArt.Width / 2);
        return Position + new Vector2(x, Slope * x - GetBack(column) - 2 * layer - 0.5f) * Pixel;
    }

    private void LoseSnow(float dt)
    {
        var part = IsInAir || Speed > 60 ? 3 * dt : Speed > 0 ? 0.3f * dt : 0;
        for (var i = _onBack.Count - 1; i >= 0; i--)
        {
            // It also drops where the cat isn't any more, now that it sits or lies differently.
            if (GetBack(_onBack[i].Column) >= 3 && _random.NextSingle() >= part)
                continue;
            Lane.Flying.Throw(GetPlaceOnBack(_onBack[i].Column, 0), new Vector2(Velocity.X * (IsInAir ? 0.4f : 0), 0), _onBack[i].Size);
            _onBack.RemoveAt(i);
        }
    }
}
