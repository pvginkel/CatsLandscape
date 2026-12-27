using System.Numerics;
using System.Runtime.InteropServices;

namespace SnowLandscape.Scene;

/// <summary>A ball as it is saved, with its place counted in columns, and per flake its place in the ball.</summary>
public sealed record SavedBall(float Column, float Angle, float Untouched, IReadOnlyList<(int Place, int Size)> Flakes);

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
    // Seconds between two flakes of a ball that nobody wants any more.
    private const float SinkSeconds = 0.15f;

    // Every other cat pixel around the middle, per ring in the direction in which the ball turns when it rolls to the right.
    private static readonly (int X, int Y)[][] Rings = MakeRings(10);

    private struct Held
    {
        public int Size;
        /// <summary>How far it still is from its place.</summary>
        public Vector2 Offset;
    }

    private readonly Lane _lane;
    private readonly Random _random;
    private readonly Held[][] _held;
    private float _angle;
    private float _drawnAngle;
    private float _fallSpeed;
    private int _column = -1;
    private int _shiftsSeen;
    private float _untilSinks;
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
    }

    /// <summary>The middle, on the screen.</summary>
    public Vector2 Position { get; private set; }
    /// <summary>In cat pixels per second, to the right.</summary>
    public float Speed { get; private set; }
    /// <summary>The number of flakes in it.</summary>
    public int Count { get; private set; }
    /// <summary>On the screen.</summary>
    public float Radius => MathF.Max(1, MathF.Sqrt(2 * Count / MathF.PI)) * _lane.PixelSize;
    /// <summary>With this many flakes it doesn't take up any more.</summary>
    public int MostFlakes { get; set; } = Largest;
    /// <summary>For how many seconds nobody has touched it.</summary>
    public float Untouched { get; private set; }
    /// <summary>When nobody touches it for this long, it sinks away into the snow.</summary>
    public float KeepSeconds { get; set; }
    /// <summary>Whether it has fallen apart or rolled out of the picture.</summary>
    public bool IsGone { get; private set; }
    /// <summary>Whether it has rolled out of the picture.</summary>
    public bool HasLeft { get; private set; }
    /// <summary>The one that it is a part of, or on its way up to. That moves it, and nobody can push it or make it roll.</summary>
    public Snowman? Snowman { get; set; }
    /// <summary>Whether it lies about still, on snow that is level enough for a snowman.</summary>
    public bool IsAtRest => MathF.Abs(Speed) < 10 && _push == null && MathF.Abs(GetSlope()) < LevelEnough;

    /// <summary>The ball that lies on the snow under it.</summary>
    private Snowball Foot => Snowman?.Base ?? this;
    private bool IsSinking => Untouched > KeepSeconds;

    public void Update(float dt)
    {
        Untouched += dt;
        var part = MathF.Exp(-dt / 0.07f);
        foreach (var ring in _held)
        {
            for (var i = 0; i < ring.Length; i++)
                ring[i].Offset = ring[i].Offset.LengthSquared() < 0.25f ? default : ring[i].Offset * part;
        }

        if (Snowman != null)
            return;
        FeelShift();
        Move(dt);
        Fall(dt);
        // One that a cat has hardly begun doesn't stay either.
        if (IsSinking || Count < Smallest && Untouched > 6)
            SinkIn(dt);
    }

    /// <summary>Pushes it to a place, as fast as it can get there. It has to be called for every step.</summary>
    /// <param name="side">1 for a push to the right, -1 to the left. It never pulls.</param>
    public void Push(float x, int side)
    {
        if ((x - Position.X) * side <= 0 || Snowman != null)
            return;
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
    }

    /// <summary>Lets it know that somebody is busy with it.</summary>
    public void Touch() => Untouched = 0;

    /// <summary>
    /// A flake that comes down on the ball sticks to it, and makes one at the bottom stay behind in the
    /// snow. So the ball stays as large as it is, and the snow under it gets higher just like the snow around it.
    /// </summary>
    public bool TryCatch(Vector2 position, int size)
    {
        if (Count == 0 || Vector2.Distance(position, Position) > Radius)
            return false;
        var old = Swap(FindFlake(position), new Held { Size = size });
        Foot.LeaveBehind(old.Size, 0);
        return true;
    }

    /// <summary>Lets go of all flakes. They fly off, fall down and lie in the snow again.</summary>
    /// <param name="velocity">Of all of them, in cat pixels per second.</param>
    /// <param name="spread">How fast they fly apart, in cat pixels per second.</param>
    public void FallApart(Vector2 velocity, float spread)
    {
        ForAll((ring, place) =>
        {
            var from = GetPlace(ring, place) + _held[ring][place].Offset;
            var outward = (from - Position) / Radius * (0.4f + 0.9f * _random.NextSingle());
            _lane.Flying.Throw(from, (velocity * (0.6f + 0.8f * _random.NextSingle()) + spread * outward) * _lane.PixelSize, _held[ring][place].Size);
            _held[ring][place].Size = NoFlake;
        });
        Count = 0;
        IsGone = true;
    }

    /// <summary>The flakes that are still on their way to it. Those that are in it don't show.</summary>
    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        if (target.Length < Count)
            return 0;
        var (middle, radius) = GetDrawnDisc();
        var count = 0;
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
        return new SavedBall((Position.X - _lane.Left) / _lane.Spacing, _angle, Untouched, flakes);
    }

    /// <summary>Makes a saved ball again. Skips flakes whose place doesn't exist or is taken.</summary>
    public static Snowball Restore(Lane lane, SavedBall saved, Random random)
    {
        var ball = new Snowball(lane, lane.Left + saved.Column * lane.Spacing, random) { _angle = MathF.Abs(saved.Angle) % MathF.Tau, Untouched = MathF.Max(0, saved.Untouched) };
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
        var (left, right) = ball.GetEdges();
        var x = Math.Clamp(ball.Position.X, left + ball.Radius, right - ball.Radius);
        ball.Position = new Vector2(x, ball.GetRest(x));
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
            if (MathF.Abs(aside) <= 0.6f * radius)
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
        if (column >= snow.LastShift.From && column <= snow.LastShift.To && GetSlope() is var slope && MathF.Abs(slope) > 0.1f)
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
        if (Position.X < left)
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
        if (step != 0 && !Roll(step))
            Speed = 0;
        HasLeft = Position.X + Radius < left || Position.X - Radius > right;
        IsGone |= HasLeft;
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
            other.Untouched = 0;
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
        return true;
    }

    private void Turn(float turn)
    {
        _angle = (_angle + turn + MathF.Tau) % MathF.Tau;
        // In the picture it turns by a whole cat pixel at a time, like the frames of pixel art. It has to roll that far back
        // before it goes back to the step before, so it doesn't flicker when it hardly moves.
        if (MathF.Abs(MathF.IEEERemainder(_angle - _drawnAngle, MathF.Tau)) * Radius >= _lane.PixelSize)
            _drawnAngle = _angle;
    }

    private void Fall(float dt)
    {
        var (y, rest) = (Position.Y, GetRest(Position.X));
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
