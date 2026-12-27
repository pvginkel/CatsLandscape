using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>Snow that a cat throws up on one hill. It flies in an arc and lands on that hill again.</summary>
public sealed class FlyingSnow(Lane lane)
{
    private struct Flake
    {
        public Vector2 Position;
        public Vector2 Velocity;
        public int Size;
        public bool IsPacked;
    }

    private readonly List<Flake> _flakes = [];

    /// <summary>In pixels per second, per second. Cats fall equally fast. In proportion to the size of a cat on this hill.</summary>
    public float Gravity { get; } = 300 * lane.PixelSize;

    public int Count => _flakes.Count;

    /// <param name="isPacked">Whether it makes the snow firmer where it lands.</param>
    public void Throw(Vector2 position, Vector2 velocity, int size, bool isPacked = false) =>
        _flakes.Add(new Flake { Position = position, Velocity = velocity, Size = size, IsPacked = isPacked });

    /// <summary>The velocity with which something gets from one place to another, over a point this much higher than both.</summary>
    public Vector2 AimAt(Vector2 from, Vector2 to, float rise)
    {
        var top = MathF.Min(from.Y, to.Y) - rise;
        var up = MathF.Sqrt(2 * Gravity * (from.Y - top));
        var time = up / Gravity + MathF.Sqrt(2 * (to.Y - top) / Gravity);
        return new Vector2((to.X - from.X) / time, -up);
    }

    /// <param name="tryCatch">Whether a cat catches a flake at this place, of this size, that goes to this side.</param>
    public void Update(float dt, Func<Vector2, int, int, bool> tryCatch)
    {
        for (var i = _flakes.Count - 1; i >= 0; i--)
        {
            var flake = _flakes[i];
            flake.Velocity.Y += Gravity * dt;
            flake.Position += flake.Velocity * dt;
            flake.Position.X = Math.Clamp(flake.Position.X, lane.Left + 1, lane.Right - 1);
            _flakes[i] = flake;

            // On its way up it is in front of the snow, not in it.
            if (flake.Velocity.Y < 0)
                continue;
            var isCaught = tryCatch(flake.Position, flake.Size, Math.Sign(flake.Velocity.X));
            if (!isCaught && !lane.Snow.TryLand(flake.Position, flake.Velocity.Length(), flake.Size))
                continue;
            if (flake.IsPacked && !isCaught)
                lane.Snow.MakeFirmer(lane.Snow.GetColumn(flake.Position.X));
            _flakes[i] = _flakes[^1];
            _flakes.RemoveAt(_flakes.Count - 1);
        }
    }

    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        var count = Math.Min(target.Length, _flakes.Count);
        for (var i = 0; i < count; i++)
            target[i] = toDot(_flakes[i].Position, _flakes[i].Size);
        return count;
    }
}
