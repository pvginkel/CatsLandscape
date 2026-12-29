using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>
/// The body of a cat: where it is, how it moves over the snow and what it does to the snow with
/// its paws. What it wants is up to <see cref="CatMind"/>. All its distances are in cat pixels,
/// so that a cat on a far hill does the same as one nearby, only smaller.
/// </summary>
public sealed class Cat
{
    // From the top of a grid cell to the top of the flake in it.
    private const float Sink = 0.75f;
    // Middle of the body to the paws.
    private const float HalfBody = 6;
    // Any steeper and the drawing looks torn.
    private const float Steepest = 0.5f;
    private const float TurnSeconds = 0.1f;
    // How far past the edge of the picture nothing of it can be seen.
    public const float Unseen = CatArt.Width / 2 + 2;
    // Snow on its back is on the same grid as the snow on the ground: two pixels per flake.
    private const int BackColumns = CatArt.Width / 2;
    // About as fast as snow falls, in cat pixels per second.
    private const float SlipSpeed = 25;
    // Cats are drawn this many pixels of the screen higher than they stand, so that their paws stay clear of the flakes.
    private const int Raised = 2;
    // How often the top flake of a column moves to the next one when a paw comes down on it, and how fast, in cat pixels per second.
    private const float PawChance = 0.25f;
    private const float PushSpeed = 25;
    // While it stands still, in cat pixels per second.
    private const float FastestRise = 15;
    // How far below the top of the snow it can get in the step in which it lands, in cat pixels.
    private const float DeepestLanding = 3;
    // How deep a cat that lies on another one sinks into its back, so that there is no gap between them.
    private const int SinkInBack = 1;

    /// <summary>A flake that found no room on its back and slides off.</summary>
    private struct Slipping
    {
        public Vector2 Position;
        public float FallSpeed;
        public int Side;
        public int Size;
    }

    private readonly SnowScene _scene;
    private readonly Random _random;
    private readonly int _look;
    private readonly List<(int Column, int Size)> _onBack = [];
    private readonly List<Slipping> _slipping = [];
    private float _moveTime;
    private float _rate;
    private int _pose = -1;
    private float _walked;
    private float _untilFlatten;
    private int _pushed = -1;
    private int _facing = 1;
    private float _untilTurned;
    private float _wantedSlope;
    private float _shownSlope;
    private int _stepped = -1;
    // The cat that it jumps at, to land on its back.
    private Cat? _onto;
    // Where it is on the back of another cat, from the place of that one: in whole pixels, so that they are on one grid.
    private (int Across, int Up) _seat;

    /// <param name="look">Which of the cats in the sheet it is.</param>
    /// <param name="lane">The hill where it comes walking in.</param>
    /// <param name="isGone">Whether it isn't in the picture yet, and waits for its turn to come in.</param>
    public Cat(SnowScene scene, int look, int lane, bool isGone, Random random)
    {
        _scene = scene;
        _look = look;
        _random = random;
        Mind = new CatMind(this, scene, Character.Of(look), isGone, random);
        ComeBack(lane, -1);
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
    public int Facing
    {
        get => _facing;
        set
        {
            if (value != _facing && !IsInAir && Move is CatMove.Idle or CatMove.Walk or CatMove.Run or CatMove.Alert or CatMove.Dig or CatMove.Stretch)
                _untilTurned = TurnSeconds;
            _facing = value;
        }
    }
    /// <summary>In cat pixels per second.</summary>
    public float Speed { get; private set; }
    public float Slope { get; private set; }
    public bool IsInAir { get; private set; }
    /// <summary>The cat that it stands or lies on. Null on the snow.</summary>
    public Cat? Below { get; private set; }
    /// <summary>The cat that stands or lies on this one.</summary>
    public Cat? Above { get; private set; }
    /// <summary>The cat that it is drawn in front of: the one below it, and also on the way there and down again.</summary>
    public Cat? Backdrop { get; private set; }
    /// <summary>How far its nose points down.</summary>
    public float Lean { get; set; }
    /// <summary>How far it stays away from the edges of the picture, in cat pixels.</summary>
    public float Margin { get; set; }
    /// <summary>Out of the picture, so that nothing of it can be seen.</summary>
    public bool IsAway => MathF.Abs(Position.X - _scene.Width / 2f) >= _scene.Width / 2f + (Unseen - 1) * Pixel;

    public CatMove Move { get; private set; }
    public int Frame => _pose >= 0 ? _pose : (int)_moveTime % CatArt.CountFrames(Move);
    /// <summary>How many times the current move has been completed.</summary>
    public float Rounds => _moveTime / CatArt.CountFrames(Move);
    /// <summary>For how long it has been doing the current move.</summary>
    public float MoveSeconds { get; private set; }
    public int SnowOnBack => _onBack.Count;
    public int SnowSlipping => _slipping.Count;
    /// <summary>Sitting or lying still, right on the snow. Nothing can fall on the ground under it then.</summary>
    public bool IsResting => !IsInAir && Speed == 0
        && Move is (CatMove.LieDown or CatMove.Loaf or CatMove.Sleep or CatMove.WashBelly or CatMove.Sit or CatMove.Wash or CatMove.Itch or CatMove.Tap);

    /// <summary>What can be seen of it: during a turn, it from the front.</summary>
    private (CatMove Move, int Frame) Drawing => _untilTurned > 0 ? (CatMove.Turn, 0) : (Move, Frame);

    /// <summary>Does a move over and over, or keeps doing it.</summary>
    /// <param name="rate">Frames per second.</param>
    public void Do(CatMove move, float rate)
    {
        if (Move != move || _pose >= 0)
            _moveTime = 0;
        Change(move);
        (_rate, _pose) = (rate, -1);
    }

    /// <summary>Holds one frame of a move.</summary>
    public void Pose(CatMove move, int frame)
    {
        Change(move);
        _pose = frame;
    }

    private void Change(CatMove move)
    {
        if (move != Move)
            MoveSeconds = 0;
        Move = move;
    }

    public void Go(float speed)
    {
        Speed = speed;
        // The legs move along with the distance it covers.
        Do(speed > 60 ? CatMove.Run : CatMove.Walk, 0);
    }

    /// <summary>Moves on in the pose it is in.</summary>
    public void Slide(float speed) => Speed = speed;

    public void Stop() => Speed = 0;

    /// <summary>How far it gets per frame, so that its paws stay in place on the snow. Faster steps are a bit longer.</summary>
    public static float GetStride(float speed) => speed > 60 ? 4.6f : 1.1f + 0.015f * speed;

    /// <param name="onto">The cat that it wants to land on, if that one keeps still. Otherwise it lands on the snow.</param>
    /// <param name="across">How far to the right of the middle of that cat, in cat pixels.</param>
    public void Jump(Vector2 velocity, Cat? onto = null, int across = 0)
    {
        Stop();
        LetGo();
        _onto = onto;
        if (onto != null)
            (Backdrop, _seat) = (onto, (across, onto.GetSeatHeight()));
        Velocity = velocity;
        IsInAir = true;
    }

    /// <summary>Where another cat gets when it lands on the back of this one.</summary>
    /// <param name="across">How far to the right of its middle, in cat pixels.</param>
    public Vector2 GetSeat(int across) => GetPlaceOn((across, GetSeatHeight()));

    /// <summary>Keeps it at its place on the cat below, that moves along with the snow. When that one doesn't lie or stand still any more, it falls.</summary>
    public void StayOnTop()
    {
        if (Below is not { } below)
            return;
        if (Speed != 0 || below.Speed != 0 || below.IsInAir || below.LaneIndex != LaneIndex)
        {
            Jump(Vector2.Zero);
            Mind.FeelFall();
            return;
        }
        // Both on the same slope, or there would be gaps between them.
        (Slope, _shownSlope) = (below.Slope, below._shownSlope);
        Position = below.GetPlaceOn(_seat);
    }

    // On a slope rather a bit too deep than too high.
    private Vector2 GetPlaceOn((int Across, int Up) seat) => Position + GetOffset(seat);

    private Vector2 GetOffset((int Across, int Up) seat) => new Vector2(seat.Across, MathF.Ceiling(_shownSlope * seat.Across) - seat.Up) * Pixel;

    /// <summary>How high its back is for another cat, not counting how that moves up and down with its breath.</summary>
    private int GetSeatHeight()
    {
        var (frame, height) = (Move == CatMove.Sleep ? 0 : Frame, 0);
        for (var i = -2; i < 2; i++)
            height = Math.Max(height, CatArt.GetHeight(_look, Move, frame, CatArt.Width / 2 + i));
        return Math.Max(0, height - SinkInBack);
    }

    /// <summary>Whether it landed on the back of the cat that it jumped at.</summary>
    private bool TryLandOnCat()
    {
        if (_onto is not { Speed: 0, IsInAir: false, Above: null } other || other.LaneIndex != LaneIndex)
            return false;
        var place = other.GetPlaceOn(_seat);
        var aside = (Position.X - place.X) / Pixel;
        if (Position.Y < place.Y || MathF.Abs(aside) > 6)
            return false;
        // That one came up with the snow meanwhile. It stays where it comes down, or it would be there in a single step.
        if (MathF.Abs(aside) > 2)
            _seat.Across += (int)aside;
        (Below, other.Above, _onto) = (other, this, null);
        return true;
    }

    private void LetGo()
    {
        if (Below != null)
            Below.Above = null;
        Below = null;
    }

    /// <summary>Lets it walk on until it is out of the picture.</summary>
    public void MayLeave() => Margin = -Unseen;

    /// <summary>Puts a cat that is out of the picture next to another edge, maybe of another hill.</summary>
    /// <param name="side">-1 for the left edge, 1 for the right one.</param>
    /// <param name="place">The X, if it has to be farther out than usual.</param>
    public void ComeBack(int lane, int side, float? place = null)
    {
        LetGo();
        _onto = Backdrop = null;
        LaneIndex = lane;
        var x = place ?? (side < 0 ? -Unseen * Pixel : _scene.Width + Unseen * Pixel);
        Position = new Vector2(x, GetGround(x).Y);
        _facing = -side;
        _wantedSlope = Slope = _shownSlope = 0;
    }

    /// <summary>Where the cat would stand at this X on its own hill, and how much the snow slopes there.</summary>
    public (float Y, float Slope) GetGround(float x)
    {
        float Cover(float at) => (Lane.Snow.GetCover(at - 2 * Pixel) + Lane.Snow.GetCover(at) + Lane.Snow.GetCover(at + 2 * Pixel)) / 3;
        var (left, right) = (Cover(x - HalfBody * Pixel), Cover(x + HalfBody * Pixel));
        // On top of a narrow pile it stands on the pile, not around it.
        var y = MathF.Min((left + right) / 2, Cover(x) + 2 * Pixel);
        // The snow next to a cat that lies for long gets higher than the snow under it. It doesn't hang between the two.
        if (IsResting)
            y = MathF.Max(y, (y + Cover(x)) / 2);
        // On snow that is steeper than the cat it stands a bit deeper, so that no paw hangs in the air.
        var slope = (right - left) / (2 * HalfBody * Pixel);
        var sink = Sink + 0.5f * HalfBody * MathF.Max(0, MathF.Abs(slope) - Steepest);
        return (y + sink * Pixel, Math.Clamp(slope, -Steepest, Steepest));
    }

    public void Update(float dt)
    {
        _moveTime += _rate * dt;
        MoveSeconds += dt;
        _untilTurned -= dt;
        Mind.Update(dt);

        if (IsInAir)
        {
            Velocity += new Vector2(0, Lane.Flying.Gravity * dt);
            var (left, right) = GetWalkingRoom();
            var x = Math.Clamp(Position.X + Velocity.X * dt, MathF.Min(left, Position.X), MathF.Max(right, Position.X));
            Position = new Vector2(x, Position.Y + Velocity.Y * dt);
            _wantedSlope = Velocity.Y / MathF.Max(MathF.Abs(Velocity.X), 60 * Pixel) * Facing;
            var ground = GetGround(Position.X).Y;
            if (Velocity.Y > 0 && TryLandOnCat())
            {
                IsInAir = false;
            }
            else if (Velocity.Y > 0 && Position.Y >= ground)
            {
                // Deeper than that it is in snow that came up there meanwhile. That doesn't throw it up either: it works its way out.
                if (Position.Y - ground < DeepestLanding * Pixel)
                    Position = Position with { Y = ground };
                IsInAir = false;
                _onto = Backdrop = null;
            }
        }
        else if (Below == null)
        {
            Walk(dt);
        }
        if (Below == null)
            Tilt(dt);
        StepOnSnow();
        LoseSnow(dt);
        MoveSlipping(dt);
        Mind.CarryHat();
    }

    private void Tilt(float dt)
    {
        // Upright it can't lean along with the snow.
        var steepest = Move switch
        {
            CatMove.Bat => 0,
            CatMove.Sit or CatMove.Wash or CatMove.WashBelly or CatMove.Itch or CatMove.Roll => 0.15f,
            _ => Steepest
        };
        Slope += (Math.Clamp(_wantedSlope, -steepest, steepest) - Slope) * (1 - MathF.Exp(-dt / (IsInAir ? 0.07f : 0.13f)));
        // In steps, or the columns of the drawing would keep moving up and down one by one. A cat that rests
        // doesn't move for a single flake that comes or goes under it.
        if (MathF.Abs(Slope - _shownSlope) > (IsResting ? 0.12f : 0.07f))
            _shownSlope = MathF.Round(10 * Slope) / 10;
    }

    /// <summary>The first and last X where it can go.</summary>
    public (float Left, float Right) GetWalkingRoom() => (Margin * Pixel, _scene.Width - Margin * Pixel);

    private void Walk(float dt)
    {
        var (left, right) = GetWalkingRoom();
        // Uphill is slower.
        var step = Facing * Speed * Pixel * dt * (1 - 0.4f * MathF.Max(0, -Slope * Facing));
        // Right up to the edge, or it would never get to a place there.
        var x = Math.Clamp(Position.X + step, MathF.Min(left, Position.X), MathF.Max(right, Position.X));
        var (y, slope) = GetGround(x);
        // It keeps up with the ground when that goes by fast, or is suddenly a lot lower.
        var isFast = Speed > 60 || y - Position.Y > 4 * Pixel;
        var fall = (y - Position.Y) * (1 - MathF.Exp(-dt / (isFast ? 0.04f : 0.07f)));
        // A lot of snow that lands under it at once doesn't throw it up. It works its way out of that.
        if (Speed == 0)
            fall = MathF.Max(fall, -FastestRise * Pixel * dt);
        Position = new Vector2(x, Position.Y + fall);
        _wantedSlope = slope + Lean * Facing;
        if (Move is CatMove.Walk or CatMove.Run)
            _moveTime += MathF.Abs(step) / Pixel / GetStride(Speed);

        _untilFlatten -= dt;
        if (_untilFlatten < 0 && !IsAway)
        {
            _untilFlatten = 0.12f;
            var (from, to) = (Lane.Snow.GetColumn(x - 8 * Pixel), Lane.Snow.GetColumn(x + 8 * Pixel));
            // Of a group only the ones that work on a pile, or the snow would hardly ever shift where they all walk about.
            if (Mind.IsBuilding || _scene.Cats.Count == 1)
                Lane.Snow.Trample(from, to);
            // A cat that lies down evens out the snow under all of it, so that its head doesn't stick out over an edge.
            if (IsResting)
                (from, to) = GetCovered();
            Lane.Snow.Flatten(from, to, 60 * Pixel);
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

    /// <summary>Now and then a flake that sticks out moves aside where a paw comes down. A small mountain gets a bit flatter that way.</summary>
    private void StepOnSnow()
    {
        var isStepping = Move is CatMove.Walk or CatMove.Run && Speed != 0 && !IsInAir && _untilTurned <= 0;
        var (before, frame) = (_stepped, isStepping ? Frame : -1);
        _stepped = frame;
        // The paws of a cat that only now begins to walk were already on the snow.
        if (frame < 0 || before < 0 || frame == before || IsAway || Below != null)
            return;
        var landings = CatArt.GetLandings(_look, Move, frame);
        var last = -1;
        for (var i = 0; landings != 0 && i < CatArt.Width; i++)
        {
            if ((landings >> i & 1) == 0)
                continue;
            var offset = Facing * (i + 0.5f - CatArt.Width / 2);
            var (x, foot) = (Position.X + offset * Pixel, Position.Y + MathF.Round(_shownSlope * offset) * Pixel);
            var column = Lane.Snow.GetColumn(x);
            // Not where the paw is above a hole or in front of a pile.
            if (column == last || x < Lane.Left || x > Lane.Right || MathF.Abs(Lane.Snow.GetCover(x) - foot) > 3 * Pixel)
                continue;
            last = column;
            if (_random.NextSingle() < PawChance)
                Lane.Snow.PushAside(column, PushSpeed * Pixel);
        }
    }

    /// <summary>Throws up a few flakes from the snow next to a paw.</summary>
    /// <param name="offset">From the middle of the cat, in cat pixels.</param>
    /// <param name="velocity">In cat pixels per second.</param>
    public void Kick(float offset, Vector2 velocity, int count)
    {
        // On another cat it doesn't touch the snow.
        if (Below != null)
            return;
        for (var i = 0; i < count; i++)
        {
            var x = Position.X + (offset + 3 * (_random.NextSingle() - 0.5f)) * Pixel;
            var column = Lane.Snow.GetColumn(x);
            if (x < Lane.Left || x > Lane.Right || !Lane.Snow.TryTake(column, out var from, out var size))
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
            if (!Lane.Snow.TryTake(column, out var from, out var size))
                continue;
            found = true;
            // Past its body, in a low arc.
            var rise = (6 + 10 * _random.NextSingle()) * Pixel;
            Lane.Flying.Throw(from, Lane.Flying.AimAt(from, target with { X = target.X + 5 * (_random.NextSingle() - 0.5f) * Lane.Spacing }, rise), size, true);
        }
        return found;
    }

    /// <summary>Pushes the snow in front of its nose along, down to a number of layers.</summary>
    /// <returns>False once there is too much of it.</returns>
    public bool PushAhead(int layers)
    {
        var column = Lane.Snow.GetColumn(Position.X + Facing * 13 * Pixel);
        if (column == _pushed)
            return true;
        _pushed = column;
        // Also what has fallen back since the last step.
        for (var i = 0; i < 3; i++)
        {
            var place = Math.Clamp(column - i * Facing, 0, Lane.Snow.Columns - 1);
            while (Lane.Snow.GetLayers(place) > Math.Max(layers, 1) && Lane.Snow.TryTake(place, out var from, out var size))
                Lane.Flying.Throw(from, new Vector2(Facing * (30 + 35 * _random.NextSingle()), -25 - 30 * _random.NextSingle()) * Pixel, size, true);
        }
        // About as high as its head.
        return Enumerable.Range(2, 6).All(p => Lane.Snow.GetLayers(Math.Clamp(column + p * Facing, 0, Lane.Snow.Columns - 1)) < layers + 9);
    }

    /// <summary>
    /// A flake lands on the back of a cat that keeps still or walks. Without room for more, it slides off.
    /// While the cat sits or lies, that goes for every flake that comes down where it is.
    /// </summary>
    /// <param name="side">-1 or 1 for a flake that already goes to that side, or 0.</param>
    public bool TryCatch(Vector2 position, int size, int side = 0)
    {
        if (IsInAir || MathF.Abs(position.X - Position.X) > (CatArt.Width / 2 + 2) * Pixel)
            return false;
        // What comes in under it is for the cat that it lies on, or for the snow.
        if (Below != null && position.Y > Position.Y + _shownSlope * (position.X - Position.X))
            return false;
        if (Speed != 0)
            return TryCatchWalking(position, size);
        if (!IsResting && Move != CatMove.Idle)
            return false;
        var column = GetBackColumn(position.X);
        var isCovered = IsResting && Covers(position.X);
        if (!isCovered && !HasBack(column))
            return false;
        var top = GetTop(column);
        var isOnTop = position.Y >= top && position.Y <= top + 4 * Pixel;
        // The snow next to it can be higher than its tail.
        if (!isOnTop && !(isCovered && (position.Y > top || Lane.Snow.IsLanding(position))))
            return false;

        if (isOnTop && HasBack(column) && Move is (CatMove.Idle or CatMove.Sit or CatMove.Loaf or CatMove.Sleep)
            && TryPutOnBack(column, size, Move switch { CatMove.Sleep => 4, CatMove.Loaf => 3, _ => 2 }))
            return true;
        if (isCovered)
            Slip(position, size, side);
        else
            Lane.Flying.Throw(position, new Vector2(position.X < Position.X ? -45 : 45, -15) * Pixel, size);
        return true;
    }

    /// <summary>A cat that walks lets a flake that finds no room fall past it. When it races or turns around, it lets all of them pass.</summary>
    private bool TryCatchWalking(Vector2 position, int size)
    {
        if (Move != CatMove.Walk || Speed > 60 || _untilTurned > 0)
            return false;
        var column = GetBackColumn(position.X);
        if (!HasBack(column))
            return false;
        // What it walks into from the side is already lower, and would have to jump up.
        var depth = position.Y - GetTop(column);
        return depth >= 0 && depth <= 1.5f * Pixel && TryPutOnBack(column, size, 2, 2.5f * Pixel);
    }

    /// <summary>Puts a flake on its back, or next to that place where the snow is lower. It gets thinner towards both ends.</summary>
    /// <param name="mostStep">How much higher or lower than on this column it may end up next to it.</param>
    private bool TryPutOnBack(int column, int size, int mostLayers, float mostStep = float.MaxValue)
    {
        var (best, least) = (-1, int.MaxValue);
        var top = GetTop(column);
        foreach (var place in (ReadOnlySpan<int>)[column, column - 1, column + 1])
        {
            var fromEdge = 0;
            while (fromEdge < mostLayers && CanHoldSnow(place - fromEdge) && CanHoldSnow(place + fromEdge))
                fromEdge++;
            var layers = CountOnBack(place);
            if (layers < fromEdge && layers < least && MathF.Abs(GetTop(place) - top) <= mostStep)
                (best, least) = (place, layers);
        }
        if (best < 0)
            return false;
        _onBack.Add((best, size));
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
            var place = Lane.Snow.GetColumn(Position.X + (column * 2 - CatArt.Width / 2) * Facing * Pixel);
            if (Lane.Snow.GetLayers(place) > 1 && Lane.Snow.TryTake(place, out var from, out var size) && !TryPutOnBack(column, size, 2))
                Lane.Flying.Throw(from, new Vector2(0, -40) * Pixel, size);
        }
    }

    /// <summary>Its place in whole pixels of the screen. A cat on another one is drawn at whole cat pixels from that one.</summary>
    private Vector2 DrawnAt => Below is { } below ? below.DrawnAt + below.GetOffset(_seat) : new Vector2(MathF.Round(Position.X), MathF.Round(Position.Y));

    public Sprite ToSprite() =>
        new(DrawnAt.X, DrawnAt.Y - Raised, Pixel, _shownSlope, Drawing.Frame, CatArt.GetRow(_look, Drawing.Move), Facing, Lane.Mix(0.72f, 1));

    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        Span<int> layers = stackalloc int[BackColumns];
        var count = 0;
        foreach (var (column, size) in _onBack)
        {
            if (count == target.Length)
                break;
            target[count++] = toDot(GetPlaceOnBack(column, layers[column]++) - new Vector2(0, Raised), size);
        }
        // What slides from one cat to the next one in a heap passes behind it.
        var isHeaped = _slipping.Count > 0 && Mind.IsHeaped;
        foreach (var flake in _slipping)
        {
            if (count == target.Length)
                break;
            target[count++] = isHeaped && Hides(flake.Position) ? default : toDot(flake.Position, flake.Size);
        }
        return count;
    }

    /// <summary>Whether a place on the screen is behind it.</summary>
    public bool Hides(Vector2 place)
    {
        var column = (place.X - Position.X) / Pixel;
        return MathF.Abs(column) < CatArt.Width / 2
            && Position.Y - Raised + _shownSlope * column * Pixel - place.Y is var height && height > 0
            && height < CatArt.GetHeight(_look, Drawing.Move, Drawing.Frame, (int)MathF.Floor(column * Facing + CatArt.Width / 2)) * Pixel;
    }

    private int GetBack(int column) => Math.Max(CatArt.GetHeight(_look, Move, Frame, 2 * column), CatArt.GetHeight(_look, Move, Frame, 2 * column + 1));

    private bool HasBack(int column) => GetBack(column) >= 3;

    /// <summary>The tail and the legs of a cat that walks go up and down too much, and so does the head of one that washes.</summary>
    private bool CanHoldSnow(int column) => HasBack(column) && !IsUnderAnother(column)
        && (Move is not (CatMove.Walk or CatMove.Wash or CatMove.WashBelly or CatMove.Itch or CatMove.Bat) || CatArt.IsLevel(_look, Move, column));

    /// <summary>Whether another cat lies or stands on this part of its back. The snow that was there gets pushed off.</summary>
    private bool IsUnderAnother(int column) => Above?.Covers(Position.X + Facing * (2 * column + 1 - CatArt.Width / 2) * Pixel) == true;

    private int CountOnBack(int column)
    {
        var count = 0;
        foreach (var flake in _onBack)
            count += flake.Column == column ? 1 : 0;
        return count;
    }

    /// <summary>The column of the drawing at this X on the screen.</summary>
    private int GetBackColumn(float x) => (int)MathF.Floor(((x - Position.X) / Pixel * Facing + CatArt.Width / 2) / 2);

    /// <summary>Where the next flake on this column of its back would lie.</summary>
    private float GetTop(int column) => GetPlaceOnBack(column, CountOnBack(column)).Y;

    /// <summary>The first and last column of the snow on the ground that it is in front of.</summary>
    private (int From, int To) GetCovered()
    {
        var (first, last) = (0, CatArt.Width - 1);
        while (first < last && CatArt.GetHeight(_look, Move, Frame, first) == 0)
            first++;
        while (last > first && CatArt.GetHeight(_look, Move, Frame, last) == 0)
            last--;
        var (left, right) = Facing > 0 ? (first, last + 1) : (CatArt.Width - 1 - last, CatArt.Width - first);
        return (Lane.Snow.GetColumn(Position.X + (left - CatArt.Width / 2 + 0.1f) * Pixel), Lane.Snow.GetColumn(Position.X + (right - CatArt.Width / 2 - 0.1f) * Pixel));
    }

    private bool Covers(float x)
    {
        var (column, (from, to)) = (Lane.Snow.GetColumn(x), GetCovered());
        return column >= from && column <= to;
    }

    private Vector2 GetPlaceOnBack(int column, int layer)
    {
        var x = Facing * (2 * column + 1 - CatArt.Width / 2);
        var y = MathF.Round(_shownSlope * x) - GetBack(column) - 2 * layer - 0.5f;
        // From the front a cat is a lot narrower.
        return Position + new Vector2(_untilTurned > 0 ? 0.35f * x : x, y) * Pixel;
    }

    private void LoseSnow(float dt)
    {
        var part = IsAway ? 1 : IsInAir || Speed > 60 ? 3 * dt : Speed > 0 ? 0.3f * dt : 0;
        for (var i = _onBack.Count - 1; i >= 0; i--)
        {
            // It also drops where the cat isn't any more, now that it sits or lies differently, or keeps moving. When it walks, that goes bit by bit.
            if ((Move == CatMove.Walk ? HasBack(_onBack[i].Column) : CanHoldSnow(_onBack[i].Column)) && _random.NextSingle() >= part)
                continue;
            var (place, size) = (GetPlaceOnBack(_onBack[i].Column, 0), _onBack[i].Size);
            _onBack.RemoveAt(i);
            if (IsResting && Covers(place.X))
                Slip(place, size, 0);
            else
                Lane.Flying.Throw(place, new Vector2(Velocity.X * (IsInAir ? 0.4f : 0), 0), size);
        }
    }

    /// <summary>Lets a flake slide off, to the side where the least is in its way, or else to the nearest one.</summary>
    private void Slip(Vector2 position, int size, int side)
    {
        var (from, to) = GetCovered();
        float Climb(int way) => (way < 0 ? from == 0 : to == Lane.Snow.Columns - 1) ? float.MaxValue : MathF.Max(0, position.Y - GetTopAhead(position.X, way));
        var (left, right) = (Climb(-1), Climb(1));
        if (side == 0 || (side < 0 ? left : right) == float.MaxValue)
            side = left < right || left == right && position.X < Position.X ? -1 : 1;
        _slipping.Add(new Slipping { Position = position, Side = side, Size = size });
    }

    /// <summary>Y of the highest point that a sliding flake still has to pass, up to the snow next to the cat.</summary>
    private float GetTopAhead(float x, int side)
    {
        var top = float.MaxValue;
        for (var isCovered = true; isCovered; x += side * 2 * Pixel)
        {
            isCovered = Covers(x) && x > Lane.Left && x < Lane.Right;
            top = MathF.Min(top, MathF.Min(isCovered ? GetTop(GetBackColumn(x)) : float.MaxValue, Lane.Snow.GetCover(x) - Pixel));
        }
        return top;
    }

    /// <summary>What slides off never goes up again, and falls down as soon as it is past the cat.</summary>
    private void MoveSlipping(float dt)
    {
        for (var i = _slipping.Count - 1; i >= 0; i--)
        {
            var flake = _slipping[i];
            flake.Position.X += flake.Side * SlipSpeed * Pixel * dt;
            if (!IsResting || !Covers(flake.Position.X))
            {
                Lane.Flying.Throw(flake.Position, new Vector2(flake.Side * SlipSpeed * Pixel, flake.FallSpeed), flake.Size);
                _slipping.RemoveAt(i);
                continue;
            }
            flake.FallSpeed += Lane.Flying.Gravity * dt;
            var (y, top) = (flake.Position.Y + flake.FallSpeed * dt, GetTopAhead(flake.Position.X, flake.Side));
            if (y >= top)
                (y, flake.FallSpeed) = (MathF.Max(flake.Position.Y, top), 0);
            flake.Position.Y = y;
            _slipping[i] = flake;
        }
    }
}
