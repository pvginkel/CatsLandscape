using System.Numerics;
using System.Runtime.InteropServices;

namespace CatsLandscape.Scene;

/// <summary>A ball as it is saved, with its place counted in columns, and per flake its place in the ball.</summary>
/// <param name="Age">For how many seconds it has been loose.</param>
/// <param name="Sunk">How much deeper than on top of the snow it lies, in cat pixels.</param>
/// <param name="OnTop">The snow that fell on it, per flake its column on the ball. What lies on something else comes after it.</param>
public sealed record SavedBall(float Column, float Angle, float Age, float Sunk, IReadOnlyList<(int Place, int Size)> Flakes, IReadOnlyList<(int Column, int Size)> OnTop);

/// <summary>
/// A ball as the graphics card receives it: a disc of the same pixels as the cats of its lane, that hides what is
/// behind it. What it looks like is decided in Shaders.hlsl.
/// </summary>
/// <param name="Radius">Half a whole number of cat pixels. The edges have to be at whole pixels of the screen.</param>
/// <param name="Brightness">From 0, the colour of the background, to 1 for white where the light falls on it.</param>
/// <param name="Angle">How far it has turned to the right.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct DrawnBall(float X, float Y, float Radius, float Brightness, float Angle);

/// <summary>
/// A solid ball of real flakes on top of the snow of one hill. They are packed twice as close as in
/// the snow, in rings around the middle. When the ball rolls the flakes move along their ring by
/// whole places. None of that shows: it is drawn as one white ball in the same pixels as the cats.
/// Snow that falls on it doesn't become a part of it. It lies on top until the ball moves.
/// </summary>
public sealed class Snowball
{
    /// <summary>In flakes: about 3 and 9 grid cells across.</summary>
    public const int Smallest = 14;
    public const int Largest = 127;

    private const int NoFlake = -1;
    private const float RingWidth = 1.414f;
    // The snow under it isn't level. It sinks this far into the highest part of it, in cat pixels.
    private const float DeepestSink = 2.5f;
    // On less of a slope than this it lies still. On more it rolls down, slowly when it isn't steep.
    private const float Level = 0.04f;
    // One that lies still needs a bit more of a slope to start. Or it would never rest in a valley, because the snow around it always changes.
    private const float Start = 0.08f;
    // A snowman can stand on a bit more.
    private const float LevelEnough = 0.22f;
    // Part of the gravity that makes it roll. The rest turns it round.
    private const float Pull = 0.7f;
    // How much of its speed the snow takes away, per second. With this it goes about as fast as it can at a slope of 0.4.
    private const float Drag = 1.05f;
    // To both sides, in cat pixels. A flake more or less doesn't matter for where it rolls.
    private const float SlopeReach = 12;
    // In cat pixels per second.
    private const float Fastest = 75;
    private const float FastestPush = 130;
    private const float FastestRelease = 45;
    // Once its middle is out of the picture it rolls on at least this fast.
    private const float Leaving = 15;
    // In columns past the edge. A ball that is saved there comes in from outside the picture.
    private const float Outside = 20;
    // Fallen snow rolls under it from the sides, but that doesn't lift a ball that lies still: it only gets deeper in the snow. For
    // this many seconds after a shift the snow under it does push it up. Then, or when it rolls, it gets out again in about GetOutSeconds.
    private const float LiftSeconds = 2;
    private const float GetOutSeconds = 0.3f;
    // How often it pushes a flake aside for every column that it rolls on, for a ball without any flakes and for the largest one,
    // and how fast, in cat pixels per second. Its lower part is this part of its radius to both sides.
    private const float LeastPushChance = 0.25f;
    private const float MostPushChance = 0.5f;
    private const float PushSpeed = 25;
    private const float LowerPart = 0.6f;
    // Seconds between two flakes of a ball that nobody wants any more.
    private const float SinkSeconds = 0.15f;
    // Snow on it is in columns of two cat pixels, like the snow on a cat and on the ground. They are counted from its middle, and
    // on the largest ball this is the last one to both sides.
    private const int LastColumn = 4;
    private const int MostLayers = 2;
    // In cat pixels. Half of what it is on the ground: against the solid ball flakes with air between them seem to float.
    private const float LayerHeight = 1;
    // Up to this part of its radius it is flat enough for snow to stay on it. Beside the ball on top of it snow also stays on a steeper part.
    private const float FlatPart = 0.72f;
    private const float ShoulderPart = 0.9f;
    // The top of a hat is flat over six cat pixels: room for the middle column and one to both sides. The next one would hang half over the edge.
    private const int LastOnHat = 1;
    // About as fast as snow falls, in cat pixels per second.
    private const float SlipSpeed = 15;
    // This far next to it a flake no longer touches it, in cat pixels.
    private const float Beside = 0.5f;

    // Every other cat pixel around the middle, per ring in the direction in which the ball turns when it rolls to the right.
    private static readonly (int X, int Y)[][] Rings = MakeRings(10);

    private struct Held
    {
        public int Size;
        /// <summary>How far it still is from its place.</summary>
        public Vector2 Offset;
    }

    /// <summary>A flake that found no room on top of it and slides off.</summary>
    private struct Slipping
    {
        /// <summary>In cat pixels from its middle.</summary>
        public Vector2 Place;
        public float FallSpeed;
        public int Side;
        public int Size;
    }

    private readonly Lane _lane;
    private readonly Random _random;
    private readonly Held[][] _held;
    private readonly List<(int Column, int Size)> _onTop = [];
    private readonly List<Slipping> _slipping = [];
    private float _angle;
    private float _drawnAngle;
    private float _fallSpeed;
    private float _untilHeld = LiftSeconds;
    // How much deeper it lies than it would on top of the snow that rolled under it. On the screen.
    private float _sunk;
    private int _column = -1;
    private float _pushedAt;
    private int _shiftsSeen;
    private float _untilSinks;
    // For how many seconds it has been there, since it was made or was a part of a snowman.
    private float _age;
    private (float X, int Side)? _push;

    /// <param name="x">Where its middle is.</param>
    public Snowball(Lane lane, float x, Random random)
    {
        _lane = lane;
        _random = random;
        _held = Rings.Select(p => Enumerable.Repeat(new Held { Size = NoFlake }, p.Length).ToArray()).ToArray();
        _shiftsSeen = lane.Snow.ShiftCount;
        KeepSeconds = (10 + 10 * random.NextSingle()) * 60;
        Position = new Vector2(x, GetRest(x));
        _pushedAt = x;
    }

    /// <summary>The middle, on the screen.</summary>
    public Vector2 Position { get; private set; }
    /// <summary>In cat pixels per second, to the right.</summary>
    public float Speed { get; private set; }
    /// <summary>The number of flakes in it, without the snow on top of it.</summary>
    public int Count { get; private set; }
    public int SnowOnTop => _onTop.Count;
    public int SnowSlipping => _slipping.Count;
    /// <summary>On the screen.</summary>
    public float Radius => MathF.Max(1, MathF.Sqrt(2 * Count / MathF.PI)) * _lane.PixelSize;
    /// <summary>With this many flakes it doesn't take up any more.</summary>
    public int MostFlakes { get; set; } = Largest;
    /// <summary>For how many seconds nobody has touched it.</summary>
    public float Untouched { get; private set; }
    /// <summary>After this long it sinks away into the snow, whatever happens to it in the meantime. That starts again when it becomes a part of a snowman.</summary>
    public float KeepSeconds { get; set; }
    /// <summary>How many of those are left.</summary>
    public float SecondsLeft => KeepSeconds - _age;
    /// <summary>Whether it has fallen apart or rolled out of the picture.</summary>
    public bool IsGone { get; private set; }
    /// <summary>Whether it has rolled out of the picture.</summary>
    public bool HasLeft { get; private set; }
    /// <summary>
    /// Whether it came from another hill. It rolls in until all of it is in the picture, and then not out again by itself,
    /// also not down a slope: a cat took a lot of trouble for it. Only the mouse can still push it out.
    /// </summary>
    public bool StaysIn { get; private set; }
    /// <summary>The one that it is a part of, or on its way up to. That moves it, and nobody can push it or make it roll.</summary>
    public Snowman? Snowman { get; set; }
    /// <summary>Whether it lies about still, on snow that is level enough for a snowman.</summary>
    public bool IsAtRest => MathF.Abs(Speed) < 10 && _push == null && MathF.Abs(GetSlope()) < LevelEnough;

    /// <summary>The ball that lies on the snow under it.</summary>
    private Snowball Foot => Snowman?.Base ?? this;
    private bool IsSinking => _age > KeepSeconds;

    public void Update(float dt)
    {
        Untouched += dt;
        var part = MathF.Exp(-dt / 0.07f);
        foreach (var ring in _held)
        {
            for (var i = 0; i < ring.Length; i++)
                ring[i].Offset = ring[i].Offset.LengthSquared() < 0.25f ? default : ring[i].Offset * part;
        }
        DropLooseSnow();
        MoveSlipping(dt);

        FeelShift();
        _age = Snowman == null ? _age + dt : 0;
        if (Snowman != null)
            return;
        Move(dt);
        Fall(dt);
        // One that a cat has hardly begun doesn't stay either.
        if (IsSinking || Count < Smallest && Untouched > 6)
            SinkIn(dt);
    }

    /// <summary>Pushes it to a place, as fast as it can get there. It has to be called for every step.</summary>
    /// <param name="side">1 for a push to the right, -1 to the left. It never pulls.</param>
    /// <param name="isMouse">The mouse can push any ball out of the picture.</param>
    public void Push(float x, int side, bool isMouse = false)
    {
        if ((x - Position.X) * side <= 0 || Snowman != null)
            return;
        var (left, right) = GetEdges();
        if (isMouse && (side < 0 ? x - Radius < left : x + Radius > right))
            StaysIn = false;
        _push = (x, side);
        Untouched = 0;
    }

    /// <summary>Gives it a knock, so that it rolls on by itself for a bit.</summary>
    /// <param name="speed">In cat pixels per second, to the right.</param>
    public void Hit(float speed)
    {
        if (Snowman != null)
            return;
        Speed = speed;
        Untouched = 0;
    }

    /// <summary>Only for its snowman: puts it at a place.</summary>
    /// <param name="turn">How much it turns, to the right.</param>
    public void Place(Vector2 position, float turn = 0)
    {
        Position = position;
        Turn(turn);
        (Speed, _fallSpeed, _push) = (0, 0, null);
    }

    /// <summary>Only for its snowman: it stays where it is, on top of the snow.</summary>
    public void Rest(float dt) => Fall(dt);

    /// <summary>Its snowman lets go of it.</summary>
    /// <param name="speed">In cat pixels per second, to the right.</param>
    public void Release(float speed)
    {
        Snowman = null;
        Hit(speed);
    }

    /// <summary>Takes up a flake, at a free place close to where it comes from.</summary>
    public void Add(Vector2 from, int size)
    {
        var first = Array.FindIndex(_held, p => p.Any(q => q.Size == NoFlake));
        if (first < 0)
            return;
        // What is still missing further in is filled once that side comes past.
        var reach = 1.4f * Radius + 2 * _lane.PixelSize;
        var (ring, place) = (first, FindRoom(first, from));
        if (first + 1 < _held.Length && Vector2.Distance(GetPlace(first, place), from) > reach && FindRoom(first + 1, from) is var next && next >= 0)
            (ring, place) = (first + 1, next);
        _held[ring][place] = new Held { Size = size, Offset = from - GetPlace(ring, place) };
        Count++;
        // It grows upwards, and its bottom stays on the snow.
        _untilHeld = LiftSeconds;
    }

    /// <summary>Lets it know that somebody is busy with it.</summary>
    public void Touch() => Untouched = 0;

    /// <summary>Lets go of all flakes. They fly off, fall down and lie in the snow again.</summary>
    /// <param name="velocity">Of all of them, in cat pixels per second.</param>
    /// <param name="spread">How fast they fly apart, in cat pixels per second.</param>
    public void FallApart(Vector2 velocity, float spread)
    {
        ForAll((ring, place) =>
        {
            Throw(GetPlace(ring, place) + _held[ring][place].Offset, _held[ring][place].Size);
            _held[ring][place].Size = NoFlake;
        });
        LoseSnow();
        foreach (var flake in _slipping)
            Throw(ToScreen(flake.Place), flake.Size);
        _slipping.Clear();
        Count = 0;
        IsGone = true;

        void Throw(Vector2 from, int size)
        {
            var outward = (from - Position) / Radius * (0.4f + 0.9f * _random.NextSingle());
            _lane.Flying.Throw(from, (velocity * (0.6f + 0.8f * _random.NextSingle()) + spread * outward) * _lane.PixelSize, size);
        }
    }

    /// <summary>The flakes on top of it, and those that are still on their way to it. Those that are in it don't show.</summary>
    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        if (target.Length < Count + _onTop.Count + _slipping.Count)
            return 0;
        var (middle, radius) = GetDrawnDisc();
        var count = 0;
        Span<int> layers = stackalloc int[2 * LastColumn + 1];
        foreach (var (column, size) in _onTop)
            target[count++] = toDot(ToScreen(GetPlaceOnTop(column, layers[column + LastColumn]++)), size);
        foreach (var flake in _slipping)
            target[count++] = toDot(ToScreen(flake.Place), flake.Size);
        for (var ring = 0; ring < _held.Length; ring++)
        {
            for (var place = 0; place < _held[ring].Length; place++)
            {
                if (_held[ring][place] is not { Size: not NoFlake } flake || flake.Offset == default)
                    continue;
                var position = GetPlace(ring, place) + flake.Offset;
                var dot = toDot(position, flake.Size);
                // Gone just before it touches the edge. Some places are a bit outside the disc, and a flake there would be a bump on it.
                if (Vector2.Distance(position, middle) > radius + _lane.PixelSize + dot.Radius)
                    target[count++] = dot;
            }
        }
        return count;
    }

    /// <summary>The ball itself.</summary>
    public DrawnBall ToDrawn()
    {
        var (middle, radius) = GetDrawnDisc();
        return new DrawnBall(middle.X, middle.Y, radius, _lane.ToDot(middle, FlakeSize.Smallest).Opacity, _drawnAngle);
    }

    /// <summary>The disc of whole cat pixels that comes closest to it. Like a cat it is at a whole pixel of the screen.</summary>
    private (Vector2 Middle, float Radius) GetDrawnDisc()
    {
        var pixel = _lane.PixelSize;
        // In a snowman always an even number of pixels across. Then the grid of every ball starts at its middle, just like that of
        // the face and the hat, and those are all at whole cat pixels from each other.
        if (Snowman != null)
            return (CatArt.ToWholePixels(Position), MathF.Round(Radius / pixel) * pixel);
        // While it grows the bottom stays on the snow. With an odd number across, the middle can be at half a pixel, but never the edges.
        var radius = MathF.Round(2 * Radius / pixel) * pixel / 2;
        return (CatArt.ToWholePixels(Position + new Vector2(-radius, Radius)) + new Vector2(radius, -radius), radius);
    }

    public SavedBall ToSaved()
    {
        var flakes = new List<(int Place, int Size)>();
        ForAll((ring, place) => flakes.Add((_held.Take(ring).Sum(p => p.Length) + place, _held[ring][place].Size)));
        var saved = new SavedBall((Position.X - _lane.Left) / _lane.Spacing, _angle, _age, _sunk / _lane.PixelSize, flakes, [.. _onTop]);
        if (!StaysIn)
            return saved;
        // One that isn't all the way in yet still comes from outside after a restart. So does one that would roll back to the
        // edge and out of the picture, because the cat that holds it isn't there any more.
        var (left, right) = GetEdges();
        var side = Position.X < (left + right) / 2 ? -1 : 1;
        var toEdge = side < 0 ? Position.X - left : right - Position.X;
        return toEdge < Radius + _lane.PixelSize || GetSlope() * side > Start ? saved with { Column = GetOutside(_lane, side) } : saved;
    }

    /// <summary>As it is saved when it is on its way to another hill.</summary>
    /// <param name="side">The edge where it comes in: -1 for the left one, 1 for the right one.</param>
    public SavedBall ToSaved(Lane lane, int side) => ToSaved() with { Column = GetOutside(lane, side), Sunk = 0, OnTop = [] };

    private static float GetOutside(Lane lane, int side) => side < 0 ? -Outside : lane.Snow.Columns + Outside;

    /// <summary>The same ball on another hill, still outside the picture. There is room next to it for a cat that pushes it and can't be seen yet.</summary>
    /// <param name="side">The edge where it comes in: -1 for the left one, 1 for the right one.</param>
    public Snowball MoveTo(Lane lane, int side, Random random)
    {
        var ball = Restore(lane, ToSaved(lane, side), random);
        (ball.KeepSeconds, ball.MostFlakes) = (KeepSeconds, MostFlakes);
        var (left, right) = ball.GetEdges();
        var aside = MathF.Max(ball.Radius + lane.PixelSize, Cat.Unseen * lane.PixelSize - CatMind.GetPushDistance(ball, lane.PixelSize));
        var x = side < 0 ? left - aside : right + aside;
        (ball.Position, ball._pushedAt, ball._sunk) = (new Vector2(x, ball.GetRest(x)), x, 0);
        return ball;
    }

    /// <summary>Makes a saved ball again. Skips flakes whose place doesn't exist or is taken.</summary>
    public static Snowball Restore(Lane lane, SavedBall saved, Random random)
    {
        var ball = new Snowball(lane, lane.Left + saved.Column * lane.Spacing, random) { _angle = MathF.Abs(saved.Angle) % MathF.Tau, _age = MathF.Max(0, saved.Age) };
        ball._drawnAngle = ball._angle;
        foreach (var (index, size) in saved.Flakes)
        {
            var (ring, place) = (0, index);
            while (ring < Rings.Length && place >= Rings[ring].Length)
                place -= Rings[ring++].Length;
            if (place < 0 || ring == Rings.Length || ball._held[ring][place].Size != NoFlake)
                continue;
            ball._held[ring][place].Size = Math.Clamp(size, FlakeSize.Smallest, FlakeSize.Largest);
            ball.Count++;
        }
        // What doesn't fit on it slides off by itself.
        foreach (var (column, size) in saved.OnTop)
        {
            if (Math.Abs(column) <= LastColumn)
                ball._onTop.Add((column, Math.Clamp(size, FlakeSize.Smallest, FlakeSize.Largest)));
        }
        var (left, right) = ball.GetEdges();
        var x = Math.Clamp(ball.Position.X, left + ball.Radius, right - ball.Radius);
        ball.StaysIn = saved.Column < -Outside / 2 || saved.Column > lane.Snow.Columns + Outside / 2;
        (ball._sunk, ball._untilHeld) = (Math.Clamp(saved.Sunk, 0, 2 * ball.Radius / lane.PixelSize) * lane.PixelSize, 0);
        ball.Position = new Vector2(x, ball.GetRest(x) + ball._sunk);
        return ball;
    }

    #region Moving

    /// <summary>The Y of its middle when it lies at this X: on the average of the snow under it, or a bit deeper in the highest part.</summary>
    private float GetRest(float x)
    {
        var (radius, touching, sum, count) = (Radius, float.MaxValue, 0f, 0);
        for (var aside = -radius; aside <= radius; aside += _lane.PixelSize)
        {
            var cover = _lane.Snow.GetCover(x + aside);
            touching = MathF.Min(touching, cover - MathF.Sqrt(radius * radius - aside * aside));
            if (MathF.Abs(aside) <= LowerPart * radius)
                (sum, count) = (sum + cover, count + 1);
        }
        return MathF.Min(sum / count - radius, touching + DeepestSink * _lane.PixelSize);
    }

    /// <summary>How much it goes down to the right: the straight line that fits best to the snow around it.</summary>
    private float GetSlope()
    {
        var (sum, weight) = (0f, 0f);
        for (var aside = _lane.Spacing; aside <= SlopeReach * _lane.PixelSize; aside += _lane.Spacing)
        {
            sum += aside * (_lane.Snow.GetCover(Position.X + aside) - _lane.Snow.GetCover(Position.X - aside));
            weight += 2 * aside * aside;
        }
        return sum / weight;
    }

    /// <summary>Snow that shifts takes it along.</summary>
    private void FeelShift()
    {
        var snow = _lane.Snow;
        if (_shiftsSeen == snow.ShiftCount)
            return;
        _shiftsSeen = snow.ShiftCount;
        var column = snow.GetColumn(Position.X);
        if (column < snow.LastShift.From || column > snow.LastShift.To)
            return;
        _untilHeld = LiftSeconds;
        if (Snowman == null && GetSlope() is var slope && MathF.Abs(slope) > 0.1f)
            Speed += 25 * MathF.Sign(slope);
    }

    private void Move(float dt)
    {
        var slope = GetSlope();
        // The snow that it leaves behind while it sinks away doesn't make it roll. And it stays with the cat that is still making it.
        if (Speed != 0 || MathF.Abs(slope) > Start && !IsSinking && Count >= Smallest)
        {
            var gravity = _lane.Flying.Gravity / _lane.PixelSize * Pull * dt;
            var speed = Speed + slope * gravity;
            speed = MathF.Sign(speed) * MathF.Max(0, MathF.Abs(speed) - Level * gravity) * MathF.Exp(-Drag * dt);
            Speed = Math.Clamp(speed, -Fastest, Fastest);
        }
        var (left, right) = GetEdges();
        if (StaysIn && Position.X < left + Radius)
            Speed = MathF.Max(Speed, Leaving);
        else if (StaysIn && Position.X > right - Radius)
            Speed = MathF.Min(Speed, -Leaving);
        else if (Position.X < left)
            Speed = MathF.Min(Speed, -Leaving);
        else if (Position.X > right)
            Speed = MathF.Max(Speed, Leaving);
        var step = Speed * _lane.PixelSize * dt;
        if (_push is var (x, side))
        {
            var most = FastestPush * _lane.PixelSize * dt;
            var pushed = Math.Clamp(x - Position.X, -most, most);
            if (pushed * side > step * side)
                (step, Speed) = (pushed, Math.Clamp(pushed / _lane.PixelSize / dt, -FastestRelease, FastestRelease));
            _push = null;
        }
        if (StaysIn && Math.Clamp(step, MathF.Min(0, left + Radius - Position.X), MathF.Max(0, right - Radius - Position.X)) is var least && least != step)
            (step, Speed) = (least, 0);
        if (step != 0 && !Roll(step))
            Speed = 0;
        HasLeft = !StaysIn && (Position.X + Radius < left || Position.X - Radius > right);
        IsGone |= HasLeft;
        if (!HasLeft)
            return;
        LoseSnow();
        foreach (var flake in _slipping)
            _lane.Flying.Throw(ToScreen(flake.Place), default, flake.Size);
        _slipping.Clear();
    }

    /// <summary>Of the picture.</summary>
    private (float Left, float Right) GetEdges() => (_lane.Left + 2 * _lane.Spacing, _lane.Right - 2 * _lane.Spacing);

    /// <summary>Rolls over the snow and takes up the top flake wherever it comes. It pushes another ball along.</summary>
    /// <returns>Whether it could move.</returns>
    private bool Roll(float distance)
    {
        var x = Position.X + distance;
        foreach (var other in _lane.Balls.All)
        {
            var room = 0.95f * (Radius + other.Radius);
            if (other == this || (other.Position.X - Position.X) * distance <= 0 || MathF.Abs(other.Position.X - x) >= room)
                continue;
            var place = x + MathF.Sign(distance) * room;
            if (other.Snowman != null || !other.Roll(place - other.Position.X))
                return false;
            x = other.Position.X - MathF.Sign(distance) * room;
        }
        if ((x - Position.X) * distance <= 0)
            return false;

        Turn((x - Position.X) / MathF.Max(Radius, 2 * _lane.PixelSize));
        Position = Position with { X = x };
        var column = _lane.Snow.GetColumn(x);
        if (column != _column && Count < MostFlakes && _lane.Balls.TryTake(column, out var from, out var size))
            Add(from, size);
        _column = column;
        // Two balls that push each other to and fro don't get this far.
        if (MathF.Abs(x - _pushedAt) >= _lane.Spacing)
        {
            PushSnowAside(MathF.Sign(_pushedAt - x));
            _pushedAt = x;
        }
        return true;
    }

    /// <summary>Now and then a flake that sticks out moves aside under it. Only under the back half, so that it never ends up in front of the ball.</summary>
    private void PushSnowAside(int back)
    {
        // Not while it falls.
        if (_fallSpeed > 0 || _random.NextSingle() >= float.Lerp(LeastPushChance, MostPushChance, Count / (float)Largest))
            return;
        var column = _lane.Snow.GetColumn(Position.X + back * LowerPart * Radius * _random.NextSingle());
        _lane.Snow.PushAside(column, PushSpeed * _lane.PixelSize);
    }

    private void Turn(float turn)
    {
        _angle = (_angle + turn + MathF.Tau) % MathF.Tau;
        // In the picture it turns by a whole cat pixel at a time, like the frames of pixel art. It has to roll that far back
        // before it goes back to the step before, so it doesn't flicker when it hardly moves.
        if (MathF.Abs(MathF.IEEERemainder(_angle - _drawnAngle, MathF.Tau)) * Radius < _lane.PixelSize)
            return;
        _drawnAngle = _angle;
        // Nothing stays on it once it can be seen turning.
        LoseSnow();
    }

    private void Fall(float dt)
    {
        var (y, rest) = (Position.Y, GetRest(Position.X));
        _untilHeld -= dt;
        _sunk = Speed == 0 && _untilHeld <= 0 ? MathF.Max(0, y - rest) : _sunk * MathF.Exp(-dt / GetOutSeconds);
        rest += _sunk;
        if (rest - y > 2 * _lane.PixelSize)
        {
            _fallSpeed += _lane.Flying.Gravity * dt;
            y = MathF.Min(rest, y + _fallSpeed * dt);
        }
        else
        {
            _fallSpeed = 0;
            y += (rest - y) * (1 - MathF.Exp(-dt / 0.03f));
        }
        Position = Position with { Y = y };
    }

    #endregion

    #region Snow on top

    /// <summary>
    /// A flake that comes down on a ball that lies still stays on top of it. Without room for more, or when the ball
    /// moves, it slides off along the outside. Nothing ever ends up under the ball, because that would lift it.
    /// </summary>
    /// <param name="side">-1 or 1 for a flake that already goes to that side, or 0.</param>
    public bool TryCatch(Vector2 position, int size, int side)
    {
        // This is asked for every flake, and nearly all of them are farther away than the largest ball or the hat reaches.
        var pixel = _lane.PixelSize;
        if (MathF.Abs(position.X - Position.X) > 10 * pixel || MathF.Abs(position.Y - Position.Y) > 15 * pixel || Count == 0 || IsGone)
            return false;
        var (middle, radius) = GetDrawnDisc();
        var place = (position - middle) / pixel;
        if (MathF.Abs(place.X) >= HalfWidth + Beside || place.Y > radius / pixel)
            return false;
        var hasLanded = place.Y >= GetTop(place.X);
        if (Speed == 0 && Snowman?.Lifted != this && TryPutOnTop(place, size, hasLanded))
            return true;
        if (hasLanded)
            Slip(place, size, side);
        return hasLanded;
    }

    /// <summary>Half of how wide it is with the hat that it may have on, in cat pixels.</summary>
    private float HalfWidth => MathF.Max(GetDrawnDisc().Radius / _lane.PixelSize, HasHat ? CatArt.HatWidth / 2 : 0);
    private bool HasHat => Snowman is { Hat: not null } snowman && snowman.Lifted != this && snowman.GetBallOn(this) == null;

    private Vector2 ToScreen(Vector2 place) => GetDrawnDisc().Middle + place * _lane.PixelSize;

    /// <summary>Puts a flake on top of it, or next to that place where the snow is lower.</summary>
    private bool TryPutOnTop(Vector2 place, int size, bool hasLanded)
    {
        var column = (int)MathF.Round(place.X / 2);
        var isTooSteep = GetMostLayers(column) == 0;
        var (best, least) = (0, int.MaxValue);
        foreach (var next in (ReadOnlySpan<int>)[column, column - 1, column + 1])
        {
            var layers = CountOnTop(next);
            if (layers >= least || layers >= GetMostLayers(next))
                continue;
            // Beside a steep part it stays where it comes past a free place. It never goes up to one, apart from what it fell too far in this step.
            // On a hat that is less, because what was in the air where a cat puts it on is inside it.
            var down = GetPlaceOnTop(next, layers).Y - place.Y;
            if ((hasLanded || (next == column || isTooSteep) && down <= 0) && down >= (next == column && !HasHat ? -4 : -1))
                (best, least) = (next, layers);
        }
        if (least == int.MaxValue)
            return false;
        _onTop.Add((best, size));
        return true;
    }

    /// <summary>How many flakes a column has room for. The snow gets thinner towards both sides, and there is none where another ball of a snowman is.</summary>
    private int GetMostLayers(int column)
    {
        var (above, lifted) = (Snowman?.GetBallOn(this), Snowman?.Lifted);
        var last = HasHat ? LastOnHat : (int)((above == null ? FlatPart : ShoulderPart) * HalfWidth / 2);
        // At most one cat pixel under the side of the ball on top of it.
        if (above != null && 2 * Math.Abs(column) < above.HalfWidth - 1)
            return 0;
        var most = Math.Min(MostLayers, last + 1 - Math.Abs(column));
        for (var layer = 0; layer < most; layer++)
        {
            var place = ToScreen(GetPlaceOnTop(column, layer));
            if (above != null && above.IsTouching(place) || lifted != null && lifted != this && lifted.IsTouching(place))
                return layer;
        }
        return Math.Max(0, most);
    }

    private bool IsTouching(Vector2 flake) => GetDrawnDisc() is var (middle, radius) && Vector2.Distance(flake, middle) < radius + Beside * _lane.PixelSize;

    private int CountOnTop(int column)
    {
        var count = 0;
        foreach (var flake in _onTop)
            count += flake.Column == column ? 1 : 0;
        return count;
    }

    /// <summary>In cat pixels from its middle. The first flake touches the outline of the ball as it is drawn.</summary>
    private Vector2 GetPlaceOnTop(int column, int layer) => new(2 * column, GetOutline(2 * column) - LayerHeight * layer - Beside);

    /// <summary>Y of a flake at this X that comes down on the ball or on the snow on it, in cat pixels from its middle.</summary>
    private float GetTop(float x) => GetOutline(x) - LayerHeight * CountOnTop((int)MathF.Round(x / 2)) - Beside;

    /// <summary>Y of the highest pixel under a flake at this X, or of the hat, in cat pixels from its middle. It is the same disc as BallPS in Shaders.hlsl draws.</summary>
    private float GetOutline(float x)
    {
        var radius = GetDrawnDisc().Radius / _lane.PixelSize;
        // A flake is about one pixel wide, so it can be above two of them.
        return MathF.Min(GetPixel(x - 0.49f), GetPixel(x + 0.49f));

        float GetPixel(float at)
        {
            var middle = MathF.Floor(at + radius) + 0.5f - radius;
            var high = radius - 0.04f;
            var top = MathF.Abs(middle) > high ? float.MaxValue : MathF.Ceiling(radius - 0.5f - MathF.Sqrt(high * high - middle * middle)) - radius;
            var hat = HasHat ? CatArt.GetHatHeight((int)MathF.Floor(at)) : 0;
            // It is pulled one pixel over the head.
            return hat == 0 ? top : MathF.Min(top, 1 - radius - hat);
        }
    }

    /// <summary>All snow on it comes off. Its snowman does this before it puts on or loses a hat, so that the snow starts from where it lies.</summary>
    public void LoseSnow()
    {
        for (var i = _onTop.Count - 1; i >= 0; i--)
        {
            var (column, size) = _onTop[i];
            _onTop.RemoveAt(i);
            Slip(GetPlaceOnTop(column, CountOnTop(column)), size, 0);
        }
    }

    /// <summary>Snow slides off where there is no room for it any more, because the ball gets smaller or another one comes in its place.</summary>
    private void DropLooseSnow()
    {
        Span<int> layers = stackalloc int[2 * LastColumn + 1];
        for (var i = 0; i < _onTop.Count; i++)
        {
            var (column, size) = _onTop[i];
            var layer = layers[column + LastColumn];
            if (layer < GetMostLayers(column))
            {
                layers[column + LastColumn]++;
                continue;
            }
            _onTop.RemoveAt(i--);
            Slip(GetPlaceOnTop(column, layer), size, 0);
        }
    }

    /// <summary>Lets a flake slide off: to the back of a ball that rolls, and else to the nearest side, unless another ball is in the way there.</summary>
    private void Slip(Vector2 place, int size, int side)
    {
        var (left, right) = (IsFree(-1), IsFree(1));
        if (Speed != 0)
            side = -MathF.Sign(Speed);
        else if (left != right)
            side = left ? -1 : 1;
        // Between two other balls it keeps going the same way, so that it doesn't go back and forth between them.
        else if (left || side == 0)
            side = place.X != 0 ? MathF.Sign(place.X) : _random.Next(2) * 2 - 1;
        _slipping.Add(new Slipping { Place = place, Side = side, Size = size });
    }

    /// <summary>Whether what slides off to this side ends up in the picture, and not in another ball.</summary>
    private bool IsFree(int side)
    {
        var x = Position.X + side * (HalfWidth + 1) * _lane.PixelSize;
        if (x < _lane.Left + _lane.PixelSize || x > _lane.Right - _lane.PixelSize)
            return false;
        var balls = _lane.Balls.All;
        for (var i = 0; i < balls.Count; i++)
        {
            var other = balls[i];
            // From the upper balls of a snowman it falls on the lower ones, and slides on from there.
            var isStacked = Snowman != null && other.Snowman == Snowman && other != Snowman.Lifted && this != Snowman.Lifted;
            if (other != this && !isStacked && MathF.Abs(other.Position.X - x) < other.Radius + _lane.PixelSize)
                return false;
        }
        return true;
    }

    /// <summary>What slides off never goes up again. It falls down as soon as it is past the ball.</summary>
    private void MoveSlipping(float dt)
    {
        var speed = MathF.Max(SlipSpeed, MathF.Abs(Speed));
        for (var i = _slipping.Count - 1; i >= 0; i--)
        {
            var flake = _slipping[i];
            flake.Place.X += flake.Side * speed * dt;
            if (flake.Place.X * flake.Side > HalfWidth + Beside + 0.1f)
            {
                // What comes off a ball that rolls fast falls straight down behind it.
                _lane.Flying.Throw(ToScreen(flake.Place), new Vector2(flake.Side * (speed - MathF.Abs(Speed)), flake.FallSpeed) * _lane.PixelSize, flake.Size);
                _slipping.RemoveAt(i);
                continue;
            }
            flake.FallSpeed += _lane.Flying.Gravity / _lane.PixelSize * dt;
            var (y, top) = (flake.Place.Y + flake.FallSpeed * dt, GetTopAhead(flake.Place.X, flake.Side));
            if (y >= top)
                (y, flake.FallSpeed) = (MathF.Max(flake.Place.Y, top), 0);
            flake.Place.Y = y;
            _slipping[i] = flake;
        }
    }

    /// <summary>Y of the highest point that a sliding flake still has to pass, in cat pixels from its middle. The snow next to a small ball can be higher than its side.</summary>
    private float GetTopAhead(float x, int side)
    {
        var (middle, _) = GetDrawnDisc();
        var top = float.MaxValue;
        for (var last = HalfWidth + Beside; x * side <= last; x += side)
            top = MathF.Min(top, MathF.Min(GetTop(x), (_lane.Snow.GetCover(middle.X + x * _lane.PixelSize) - middle.Y) / _lane.PixelSize - 1));
        return top;
    }

    #endregion

    #region Flakes

    private static (int X, int Y)[][] MakeRings(int count)
    {
        var rings = Enumerable.Range(0, count).Select(_ => new List<(int X, int Y)>()).ToArray();
        var most = (int)(count * RingWidth) + 1;
        for (var y = -most; y <= most; y++)
        {
            for (var x = -most; x <= most; x++)
            {
                var ring = (int)MathF.Round(MathF.Sqrt(x * x + y * y) / RingWidth);
                if ((x + y) % 2 == 0 && ring < count)
                    rings[ring].Add((x, y));
            }
        }
        return [.. rings.Select(p => p.OrderBy(q => MathF.Atan2(q.Y, q.X)).ToArray())];
    }

    private Vector2 GetPlace(int ring, int place)
    {
        var places = Rings[ring];
        var (x, y) = places[(place + (int)MathF.Round(_angle / MathF.Tau * places.Length)) % places.Length];
        return Position + new Vector2(x, y) * _lane.PixelSize;
    }

    /// <summary>The nearest free place in a ring, rather not next to another flake, or the ball would get thick on one side. -1 if it is full.</summary>
    private int FindRoom(int ring, Vector2 near)
    {
        var held = _held[ring];
        bool IsAlone(int place) => held[(place + 1) % held.Length].Size == NoFlake && held[(place + held.Length - 1) % held.Length].Size == NoFlake;
        return FindPlace(ring, p => p.Size == NoFlake, p => Vector2.Distance(GetPlace(ring, p), near) + (IsAlone(p) ? 0 : 3 * _lane.PixelSize));
    }

    private int FindFlakeIn(int ring, Vector2 near) => FindPlace(ring, p => p.Size != NoFlake, p => Vector2.Distance(GetPlace(ring, p), near));

    private int FindPlace(int ring, Func<Held, bool> isGood, Func<int, float> getDistance)
    {
        var (best, least) = (-1, float.MaxValue);
        for (var i = 0; i < _held[ring].Length; i++)
        {
            if (isGood(_held[ring][i]) && getDistance(i) is var distance && distance < least)
                (best, least) = (i, distance);
        }
        return best;
    }

    private (int Ring, int Place) FindFlake(Vector2 near) =>
        Enumerable.Range(0, _held.Length).Select(p => (Ring: p, Place: FindFlakeIn(p, near))).Where(p => p.Place >= 0)
            .MinBy(p => Vector2.DistanceSquared(GetPlace(p.Ring, p.Place), near));

    private void ForAll(Action<int, int> action)
    {
        for (var ring = 0; ring < _held.Length; ring++)
        {
            for (var place = 0; place < _held[ring].Length; place++)
            {
                if (_held[ring][place].Size != NoFlake)
                    action(ring, place);
            }
        }
    }

    private Held Swap((int Ring, int Place) at, Held flake)
    {
        var old = _held[at.Ring][at.Place];
        _held[at.Ring][at.Place] = flake;
        return old;
    }

    /// <summary>Gives a flake a place at the bottom, and puts the one that was there in the snow under the ball.</summary>
    /// <param name="aside">How far next to the ball it can end up, on the screen.</param>
    private void LeaveBehind(int size, float aside)
    {
        var bottom = Position + new Vector2(0, Radius);
        var place = FindFlake(bottom);
        var from = GetPlace(place.Ring, place.Place);
        var old = Swap(place, new Held { Size = size });
        _untilHeld = LiftSeconds;
        var snow = _lane.Snow;
        snow.PutUnder(snow.GetColumn(Position.X - Radius - aside), snow.GetColumn(Position.X + Radius + aside), from, old.Size);
    }

    /// <summary>Loses its flakes one by one, from the top. They end up in the snow under it, so that it slowly sinks away.</summary>
    public void SinkIn(float dt)
    {
        _untilSinks -= dt;
        if (_untilSinks > 0)
            return;
        _untilSinks = SinkSeconds;
        if (Count < Smallest / 2)
        {
            FallApart(default, 8);
            return;
        }
        var outer = Array.FindLastIndex(_held, p => p.Any(q => q.Size != NoFlake));
        var top = Swap((outer, FindFlakeIn(outer, Position - new Vector2(0, 2 * Radius))), new Held { Size = NoFlake });
        Count--;
        // A snowman is a lot of snow for one place.
        Foot.LeaveBehind(top.Size, (Snowman == null ? 8 : 20) * _lane.PixelSize);
    }

    #endregion
}
