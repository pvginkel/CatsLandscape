using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>The snowballs on one hill, also those of a snowman. They can only leave it by rolling out of the picture.</summary>
public sealed class Snowballs(Lane lane, Random random)
{
    /// <summary>On one hill, and on all of them together. The balls of a snowman don't count.</summary>
    public const int Most = 2;
    public const int MostTogether = 3;

    // A track is not deeper than this many flakes, and the bare ground never shows.
    private const int DeepestTrack = 2;
    private const int LeastLayers = 2;
    // After this many seconds a flake that was taken no longer counts.
    private const float TrackSeconds = 150;

    private readonly List<Snowball> _balls = [];
    private readonly float[] _taken = new float[lane.Snow.Columns];

    /// <summary>The balls of a snowman are the last ones, from the bottom up.</summary>
    public IReadOnlyList<Snowball> All => _balls;
    /// <summary>The snowman on this hill, also one that isn't finished.</summary>
    public Snowman? Snowman { get; private set; }
    /// <summary>How many balls don't belong to a snowman. One that is on its way up still counts.</summary>
    public int LooseCount => _balls.Count - (Snowman?.Balls.Count ?? 0);

    /// <summary>Whether one rolled out of the picture in this step.</summary>
    public bool HasLostOne
    {
        get
        {
            foreach (var ball in _balls)
            {
                if (ball.HasLeft)
                    return true;
            }
            return false;
        }
    }

    /// <summary>A new one without any flakes yet.</summary>
    public Snowball Make(float x)
    {
        var ball = new Snowball(lane, x, random);
        _balls.Add(ball);
        return ball;
    }

    public void Add(Snowball ball) => _balls.Add(ball);
    public void Remove(Snowball ball) => _balls.Remove(ball);

    /// <summary>Draws a ball in front of the others.</summary>
    public void BringToFront(Snowball ball)
    {
        _balls.Remove(ball);
        _balls.Add(ball);
    }

    /// <summary>Makes a ball the lowest one of a snowman. Use <see cref="SnowScene.StartSnowman"/>, because there is only one in the scene.</summary>
    public Snowman StartSnowman(Snowball ball) => Snowman = new Snowman(lane, ball, random);

    /// <summary>Takes the top flake of a column for a ball, unless too many were taken there already.</summary>
    public bool TryTake(int column, out Vector2 position, out int size)
    {
        (position, size) = (default, 0);
        if (_taken[column] > DeepestTrack - 1 || lane.Snow.GetLayers(column) <= LeastLayers || !lane.Snow.TryTake(column, out position, out size))
            return false;
        _taken[column]++;
        return true;
    }

    /// <summary>In how many columns between two places a ball can still take up a flake.</summary>
    public int CountToTake(float from, float to)
    {
        var count = 0;
        var last = lane.Snow.GetColumn(MathF.Max(from, to));
        for (var i = lane.Snow.GetColumn(MathF.Min(from, to)); i <= last; i++)
        {
            if (_taken[i] <= DeepestTrack - 1 && lane.Snow.GetLayers(i) > LeastLayers)
                count++;
        }
        return count;
    }

    public void Update(float dt)
    {
        for (var i = 0; i < _taken.Length; i++)
            _taken[i] = MathF.Max(0, _taken[i] - dt / TrackSeconds);
        _balls.RemoveAll(p => p.IsGone);
        foreach (var ball in _balls)
            ball.Update(dt);
        Snowman?.Update(dt);
        if (Snowman is { IsGone: true })
            Snowman = null;
    }

    public bool TryCatch(Vector2 position, int size, int side)
    {
        // This is asked for every flake.
        foreach (var ball in _balls)
        {
            if (ball.TryCatch(position, size, side))
                return true;
        }
        return false;
    }

    /// <summary>Writes the flakes on the balls and those that are on their way to them, and returns how many there are.</summary>
    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        var count = 0;
        foreach (var ball in _balls)
            count += ball.WriteDots(target[count..], toDot);
        return count;
    }

    /// <summary>Writes the balls themselves, and returns how many there are. Those of a snowman go from the bottom up, so that each lies in front of the one below it.</summary>
    public int WriteDrawnBalls(Span<DrawnBall> target)
    {
        var count = 0;
        foreach (var ball in _balls)
        {
            if (ball.Count > 0 && count < target.Length)
                target[count++] = ball.ToDrawn();
        }
        return count;
    }

    /// <summary>All but those that stand in a snowman.</summary>
    /// <param name="except">One that is on its way to another hill.</param>
    public IReadOnlyList<SavedBall> GetLoose(Snowball? except = null)
    {
        var loose = _balls.Where(p => p.Snowman == null && p != except).Select(p => p.ToSaved());
        return Snowman?.GetSavedLifted() is { } lifted ? [.. loose, lifted] : [.. loose];
    }

    public void Restore(SavedSnowman saved) => Snowman = Snowman.Restore(lane, saved, random);

    public void Restore(SavedBall saved)
    {
        if (LooseCount < Most && Snowball.Restore(lane, saved, random) is { Count: > 0 } ball)
            _balls.Add(ball);
    }
}
