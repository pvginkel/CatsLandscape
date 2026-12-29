using System.Numerics;

namespace CatsLandscape.Scene;

/// <param name="Balls">From the bottom up.</param>
public sealed record SavedSnowman(float Untouched, bool HasFace, bool HasHat, IReadOnlyList<SavedBall> Balls);

/// <summary>
/// Up to three snowballs of one hill on top of each other, with a face and a hat. The balls keep
/// their own flakes. The lowest one lies on the snow, and the others go up and down with it.
/// </summary>
public sealed class Snowman
{
    // From the bottom up: the number of flakes, and how far a ball sinks into the one below it, in cat pixels.
    private static readonly (int Least, int Most)[] Sizes = [(110, Snowball.Largest), (60, 70), (30, 35)];
    private static readonly int[] Sunk = [0, 2, 1];
    // How many shoves it takes to get one up there.
    private static readonly int[] Shoves = [0, 3, 4];

    // After a shove the ball slides back over this part of it.
    private const float SlideBack = 0.25f;
    private const float ShoveSeconds = 0.4f;
    private const float SlideSeconds = 0.6f;
    // If the next shove doesn't come within this time after the last one, the ball rolls down again.
    private const float HoldSeconds = 5;
    // In cat pixels per second, per second.
    private const float RollBack = 60;
    // An unfinished one that nobody works on doesn't stay for long.
    private const float KeepUnfinished = 10 * 60;
    // With less flakes the head is too small for a face.
    private const int LeastForFace = 20;

    private readonly Lane _lane;
    private readonly List<Snowball> _balls = [];
    private readonly float _keepFinished;
    private bool _hasFace;

    private Snowball? _lifted;
    // From where it lay to where it has to go, seen from the middle of the lowest ball.
    private Vector2[] _way = [];
    private float _wayLength;
    private float _progress;
    private (float From, float To) _shove;
    private float _sinceShove;

    private Vector2? _breaksWith;
    private float _untilBreaks;

    /// <param name="ball">Becomes the lowest one. It stays where it is.</param>
    public Snowman(Lane lane, Snowball ball, Random random)
    {
        _lane = lane;
        _keepFinished = (30 + 30 * random.NextSingle()) * 60;
        // At a whole pixel, so that all balls are rounded in the same way.
        ball.Place(ball.Position with { X = MathF.Round(ball.Position.X) });
        Stack(ball);
    }

    /// <summary>What stands already, from the bottom up. A ball that is on its way up doesn't belong to it yet.</summary>
    public IReadOnlyList<Snowball> Balls => _balls;
    public Snowball Base => _balls[0];
    /// <summary>The ball that is on its way up.</summary>
    public Snowball? Lifted => _lifted;
    /// <summary>How far that one is, from 0 to 1.</summary>
    public float Progress => _lifted == null ? 0 : _progress;
    /// <summary>Whether the last shove is over, so that the next one can come.</summary>
    public bool IsReadyForShove => _breaksWith == null && (_lifted == null || _sinceShove >= ShoveSeconds + SlideSeconds);
    public Hat? Hat { get; private set; }
    public bool HasFace => _hasFace && _balls.Count == Sizes.Length;
    public bool IsFinished => HasFace && Hat != null && _breaksWith == null;
    /// <summary>For how many seconds nobody has worked on it. For a finished one: how long it has stood.</summary>
    public float Untouched { get; private set; }
    public bool IsGone => _balls.Count == 0;

    /// <summary>How many flakes the next ball must have, or null when all three are there.</summary>
    public (int Least, int Most)? NextSize => GetSize(_balls.Count);

    /// <summary>The ball that lies on top of this one, or null for the highest one and for the one that is on its way up.</summary>
    public Snowball? GetBallOn(Snowball ball)
    {
        for (var i = 1; i < _balls.Count; i++)
        {
            if (_balls[i - 1] == ball)
                return _balls[i];
        }
        return null;
    }

    /// <summary>How many flakes a ball must have to be the lowest one.</summary>
    public static (int Least, int Most) BaseSize => Sizes[0];

    public void Update(float dt)
    {
        Untouched += dt;
        if (_breaksWith is { } velocity)
            Break(dt, velocity);
        else if (Untouched > (IsFinished ? _keepFinished : KeepUnfinished))
            SinkIn(dt);
        if (IsGone)
            return;

        Base.Rest(dt);
        for (var i = 1; i < _balls.Count; i++)
            _balls[i].Place(Base.Position + GetOffset(i, _balls[i]));
        if (_lifted != null && _breaksWith == null)
            MoveUp(_lifted, dt);
        if (_balls.Count == Sizes.Length)
            Hat?.Wear(_balls[^1].Position - new Vector2(0, MathF.Round(_balls[^1].Radius / _lane.PixelSize - 1) * _lane.PixelSize));
    }

    #region Building

    /// <summary>Lets it know that somebody is busy with it. A finished one starts to count again how long it has stood.</summary>
    public void Touch() => Untouched = 0;

    /// <summary>Whether this ball is the right one for the next place, and lies against the lowest one.</summary>
    public bool CanLift(Snowball ball) =>
        _breaksWith == null && _lifted == null && !ball.IsGone && ball.Snowman == null && _lane.Balls.All.Contains(ball)
        && NextSize is var (least, most) && ball.Count >= least && ball.Count <= most
        && MathF.Abs(ball.Position.X - Base.Position.X) < Base.Radius + ball.Radius + 2 * _lane.PixelSize;

    /// <summary>
    /// Gives a ball one shove, up along the side of what stands there. It slides back a bit, and
    /// then the next one can come. After the last one it lies on top.
    /// </summary>
    /// <returns>Whether it moves.</returns>
    public bool Shove(Snowball ball)
    {
        if (ball != _lifted)
        {
            if (!CanLift(ball))
                return false;
            _way = FindWayUp(ball);
            _wayLength = _way.Skip(1).Zip(_way, Vector2.Distance).Sum();
            _progress = 0;
            _lifted = ball;
            ball.Snowman = this;
            _lane.Balls.BringToFront(ball);
        }
        else if (!IsReadyForShove)
        {
            return false;
        }

        var count = Shoves[_balls.Count];
        _shove = (_progress, MathF.Min(1, _progress + 1.001f / (count - (count - 1) * SlideBack)));
        _sinceShove = 0;
        Touch();
        return true;
    }

    /// <summary>The X of the middle of a cat that gives a ball its next shove, with its nose against it or right below it.</summary>
    public float GetPlaceToShove(Snowball ball)
    {
        var side = ball.Position.X < Base.Position.X ? -1 : 1;
        var reach = 0.95f * Base.Radius;
        // As long as it is low the ball itself is in the way.
        if (Base.Position.Y + Base.Radius - ball.Position.Y - ball.Radius < 8 * _lane.PixelSize)
            reach = MathF.Max(reach, MathF.Abs(ball.Position.X - Base.Position.X) + 0.95f * ball.Radius);
        return Base.Position.X + side * (reach + 8.5f * _lane.PixelSize);
    }

    /// <summary>Two eyes and a nose. Only when the head is there.</summary>
    public bool MakeFace()
    {
        if (_balls.Count < Sizes.Length || _breaksWith != null)
            return false;
        _hasFace = true;
        Touch();
        return true;
    }

    /// <summary>Takes over a hat that somebody holds or that lies around. Only when the head is there.</summary>
    public bool PutOn(Hat hat)
    {
        if (_balls.Count < Sizes.Length || Hat != null || _breaksWith != null)
            return false;
        _lane.Hats.Remove(hat);
        _balls[^1].LoseSnow();
        Hat = hat;
        Touch();
        return true;
    }

    /// <summary>How many flakes a ball must have to be this many balls up, or null when there is no such ball.</summary>
    public static (int Least, int Most)? GetSize(int number) => number < Sizes.Length ? Sizes[number] : null;

    private void Stack(Snowball ball)
    {
        ball.Snowman = this;
        _balls.Add(ball);
        _lane.Balls.BringToFront(ball);
    }

    /// <summary>Where the middle of a ball belongs that is this many balls up, in whole cat pixels from the lowest one.</summary>
    private Vector2 GetOffset(int number, Snowball ball)
    {
        var height = 0f;
        for (var i = 1; i <= number; i++)
            height += MathF.Round((_balls[i - 1].Radius + (i == number ? ball : _balls[i]).Radius) / _lane.PixelSize - Sunk[i]);
        return new Vector2(0, -height * _lane.PixelSize);
    }

    /// <summary>Along the outline of what stands there, for the middle of a ball that touches it.</summary>
    private Vector2[] FindWayUp(Snowball ball)
    {
        var start = ball.Position - Base.Position;
        var side = start.X < 0 ? -1 : 1;
        // Plain loops, because LINQ with numbers can't be compiled early and made this step a slow one.
        var way = new List<Vector2> { start };
        for (var i = 0; i < _balls.Count; i++)
        {
            for (var angle = -20; angle < 30; angle++)
            {
                var (sin, cos) = MathF.SinCos(angle * MathF.PI / 60);
                var point = new Vector2(side * cos * GetRadius(i), GetY(i) - sin * GetRadius(i));
                if (point.Y >= start.Y || IsInside(point))
                    continue;
                // From the bottom up.
                var place = way.Count;
                while (way[place - 1].Y < point.Y)
                    place--;
                way.Insert(place, point);
            }
        }
        way.Add(GetOffset(_balls.Count, ball));
        return [.. way];

        float GetY(int number) => GetOffset(number, _balls[number]).Y;
        float GetRadius(int number) => _balls[number].Radius + ball.Radius - Sunk[number + 1] * _lane.PixelSize;
        // What is inside another circle isn't part of the outline.
        bool IsInside(Vector2 point)
        {
            for (var i = 0; i < _balls.Count; i++)
            {
                if (Vector2.Distance(point, new Vector2(0, GetY(i))) <= GetRadius(i) - 0.1f)
                    return true;
            }
            return false;
        }
    }

    private Vector2 GetPlaceOnWay(float progress)
    {
        var left = progress * _wayLength;
        for (var i = 1; i < _way.Length; i++)
        {
            var length = Vector2.Distance(_way[i - 1], _way[i]);
            if (left < length)
                return Vector2.Lerp(_way[i - 1], _way[i], left / length);
            left -= length;
        }
        return _way[^1];
    }

    private void MoveUp(Snowball ball, float dt)
    {
        _sinceShove += dt;
        var before = _progress;
        var top = _shove.To;
        // How far it is after sliding back.
        var rest = top - SlideBack * (top - _shove.From);
        if (_sinceShove < ShoveSeconds)
        {
            // It is heavy: the speed is gone soon.
            var left = 1 - _sinceShove / ShoveSeconds;
            _progress = top - (top - _shove.From) * left * left;
        }
        else if (top >= 1)
        {
            _progress = 1;
        }
        else if (_sinceShove < HoldSeconds)
        {
            var part = MathF.Min(1, (_sinceShove - ShoveSeconds) / SlideSeconds);
            _progress = top + (rest - top) * part * part * (3 - 2 * part);
        }
        else
        {
            var seconds = _sinceShove - HoldSeconds;
            _progress = MathF.Max(0, rest - 0.5f * RollBack * _lane.PixelSize / _wayLength * seconds * seconds);
        }

        var side = _way[0].X < 0 ? -1 : 1;
        ball.Place(Base.Position + GetPlaceOnWay(_progress), -side * (_progress - before) * _wayLength / ball.Radius);
        if (_progress >= 1)
        {
            _lifted = null;
            Stack(ball);
        }
        else if (_progress <= 0)
        {
            LetGo(side * 15);
        }
    }

    private void LetGo(float speed)
    {
        _lifted?.Release(speed);
        _lifted = null;
    }

    #endregion

    #region The end

    /// <summary>Makes it fall apart, from the top down.</summary>
    /// <param name="velocity">Of what hits it, in cat pixels per second.</param>
    public void FallApart(Vector2 velocity)
    {
        if (_breaksWith != null)
            return;
        _breaksWith = velocity;
        _untilBreaks = 0;
        DropHat(velocity * 0.7f + new Vector2(0, -55));
    }

    private void Break(float dt, Vector2 velocity)
    {
        _untilBreaks -= dt;
        if (_untilBreaks > 0)
            return;
        _untilBreaks = 0.11f;
        _lifted?.FallApart(velocity, 30);
        _lifted = null;
        // The head flies off in one lump. The others burst, so that not all of the snow ends up in one place.
        var number = _balls.Count - 1;
        _balls[number].FallApart(velocity * (0.4f + 0.45f * number), 105 - 45 * number);
        _balls.RemoveAt(number);
    }

    /// <summary>Gets lower ball by ball, from the top.</summary>
    private void SinkIn(float dt)
    {
        LetGo(0);
        _balls[^1].SinkIn(dt);
        if (_balls[^1].IsGone)
        {
            _balls.RemoveAt(_balls.Count - 1);
            DropHat(new Vector2(12, -20));
        }
    }

    private void DropHat(Vector2 velocity)
    {
        if (Hat is not { } hat)
            return;
        // When the head has sunk away its snow is gone already.
        if (_balls.Count == Sizes.Length)
            _balls[^1].LoseSnow();
        Hat = null;
        _lane.Hats.Add(hat);
        hat.Throw(velocity);
    }

    #endregion

    #region Drawing and saving

    /// <summary>The face and the hat. The balls are drawn with the other snow.</summary>
    public int WriteSprites(Span<Sprite> target)
    {
        if (target.Length < 2)
            return 0;
        var count = 0;
        if (HasFace && _balls[^1] is { Count: >= LeastForFace } head)
            target[count++] = CatArt.ToSprite(_lane, head.Position + new Vector2(0, CatArt.FaceDepth * _lane.PixelSize), CatArt.Face);
        if (Hat != null)
            target[count++] = Hat.ToSprite();
        return count;
    }

    public SavedSnowman ToSaved() => new(Untouched, HasFace, Hat != null, _balls.Select(p => p.ToSaved()).ToList());

    /// <summary>A ball that is on its way up is saved where it lay.</summary>
    public SavedBall? GetSavedLifted() =>
        _lifted == null ? null : _lifted.ToSaved() with { Column = (Base.Position.X + _way[0].X - _lane.Left) / _lane.Spacing };

    /// <summary>Makes a saved one again, or as much of it as makes sense. Null if that is nothing.</summary>
    public static Snowman? Restore(Lane lane, SavedSnowman saved, Random random)
    {
        var balls = saved.Balls.Take(Sizes.Length).Select(p => Snowball.Restore(lane, p, random)).TakeWhile(p => p.Count >= Snowball.Smallest / 2).ToList();
        if (balls.Count == 0)
            return null;
        lane.Balls.Add(balls[0]);
        var snowman = new Snowman(lane, balls[0], random) { _hasFace = saved.HasFace, Untouched = MathF.Max(0, saved.Untouched) };
        foreach (var ball in balls.Skip(1))
        {
            lane.Balls.Add(ball);
            snowman.Stack(ball);
        }
        if (saved.HasHat && balls.Count == Sizes.Length)
            snowman.Hat = new Hat(lane, balls[^1].Position, random);
        snowman.Update(0);
        return snowman;
    }

    #endregion
}
