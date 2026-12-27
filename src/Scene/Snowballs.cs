using System.Numerics;

namespace SnowLandscape.Scene;

/// <summary>The snowballs on one hill. They never leave it.</summary>
public sealed class Snowballs(Lane lane, Random random)
{
    /// <summary>On one hill, and on all of them together.</summary>
    public const int Most = 2;
    public const int MostTogether = 3;

    // A track is not deeper than this many flakes, and the bare ground never shows.
    private const int DeepestTrack = 2;
    private const int LeastLayers = 2;
    // After this many seconds a flake that was taken no longer counts.
    private const float TrackSeconds = 150;

    private readonly List<Snowball> _balls = [];
    private readonly float[] _taken = new float[lane.Snow.Columns];

    public IReadOnlyList<Snowball> All => _balls;

    /// <summary>A new one without any flakes yet.</summary>
    public Snowball Make(float x)
    {
        var ball = new Snowball(lane, x, random);
        _balls.Add(ball);
        return ball;
    }

    /// <summary>Takes the top flake of a column for a ball, unless too many were taken there already.</summary>
    public bool TryTake(int column, out Vector2 position, out int size)
    {
        (position, size) = (default, 0);
        if (_taken[column] > DeepestTrack - 1 || lane.Snow.GetLayers(column) <= LeastLayers || !lane.Snow.TryTake(column, out position, out size))
            return false;
        _taken[column]++;
        return true;
    }

    public void Update(float dt)
    {
        for (var i = 0; i < _taken.Length; i++)
            _taken[i] = MathF.Max(0, _taken[i] - dt / TrackSeconds);
        _balls.RemoveAll(p => p.IsGone);
        foreach (var ball in _balls)
            ball.Update(dt);
    }

    public bool TryCatch(Vector2 position, int size)
    {
        // This is asked for every flake.
        foreach (var ball in _balls)
        {
            if (ball.TryCatch(position, size))
                return true;
        }
        return false;
    }

    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        var count = 0;
        foreach (var ball in _balls)
            count += ball.WriteDots(target[count..], toDot);
        return count;
    }

    public void Restore(SavedBall saved)
    {
        if (_balls.Count < Most && Snowball.Restore(lane, saved, random) is { Count: > 0 } ball)
            _balls.Add(ball);
    }
}
