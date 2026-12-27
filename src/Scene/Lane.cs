using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>One hill at a fixed distance from the viewer: the shape of its bare ground and the snow on it.</summary>
public sealed class Lane
{
    // Columns past both edges of the screen, where flakes come and go unseen.
    private const int HiddenColumns = 2;

    private readonly float _scale;

    /// <param name="shape">Between 0 and 1. The same number always gives the same hill.</param>
    public Lane(int index, int laneCount, float width, float height, float groundBottom, float shape, Random random)
    {
        _scale = height / 2160f;
        Nearness = index / (float)(laneCount - 1);
        Shape = shape;

        // Cats are pixel art and only look clean at whole pixel sizes. A grid cell is two cat
        // pixels wide, so that cats and snow look like parts of the same picture.
        ReadOnlySpan<float> pixelSizes = [4, 5, 6, 8];
        PixelSize = (int)MathF.Max(1, MathF.Round(pixelSizes[index] * _scale, MidpointRounding.AwayFromZero));
        Spacing = 2 * PixelSize;

        var columns = (int)MathF.Ceiling(width / Spacing) + 2 * HiddenColumns;
        Left = MathF.Floor((width - columns * Spacing) / 2);
        Right = Left + columns * Spacing;

        var ground = new float[columns];
        var level = groundBottom - height * MathF.Pow(1 - Nearness, 1.15f) * 0.25f;
        // The nearest snow lies on the bottom of the screen itself.
        var swell = index == laneCount - 1 ? 0 : Mix(100, 46) * _scale;
        var phase = shape * MathF.Tau;
        for (var i = 0; i < columns; i++)
        {
            var x = (Left + (i + 0.5f) * Spacing) / width * MathF.Tau;
            var wave = 0.60f * MathF.Sin(x * Mix(1.7f, 0.9f) + phase)
                     + 0.28f * MathF.Sin(x * Mix(3.9f, 2.3f) + phase * 2.3f)
                     + 0.12f * MathF.Sin(x * Mix(8.3f, 5.1f) + phase * 4.1f);
            ground[i] = level - swell * (1 + wave);
        }
        Level = level - swell;
        Snow = new SnowPack(Left, groundBottom, Spacing, ground, _scale, random);
        Flying = new FlyingSnow(this);
        Balls = new Snowballs(this, random);
        // The same hill gets the same flakes again after a restart.
        var sizes = new Random(BitConverter.SingleToInt32Bits(shape));
        OldSnow = Enumerable.Range(0, columns).Select(p => GetOldSnow(p, ground[p], groundBottom, sizes)).ToArray();
    }

    /// <summary>0 for the farthest lane, 1 for the nearest.</summary>
    public float Nearness { get; }
    public float Shape { get; }
    /// <summary>The size at which pixel art is drawn on this lane.</summary>
    public int PixelSize { get; }
    /// <summary>Distance between two lying flakes.</summary>
    public float Spacing { get; }
    /// <summary>The first column starts and the last one ends a bit off the screen.</summary>
    public float Left { get; }
    public float Right { get; }
    /// <summary>Average Y of the bare ground.</summary>
    public float Level { get; }
    public SnowPack Snow { get; }
    /// <summary>What cats throw up.</summary>
    public FlyingSnow Flying { get; }
    public Snowballs Balls { get; }
    /// <summary>Hats that no snowman has on: a cat carries them, or they lie in the snow.</summary>
    public List<Hat> Hats { get; } = [];
    /// <summary>Per column, from the top down: snow from long ago that fills the hill under the bare ground. It never moves.</summary>
    public Dot[][] OldSnow { get; }

    public float Mix(float far, float near) => far + (near - far) * Nearness;

    /// <summary>Flakes are white. Only the distance makes them smaller and a bit fainter.</summary>
    public Dot ToDot(Vector2 position, int size) =>
        new(position.X, position.Y, Mix(1.35f, 3.0f) * FlakeSize.GetRadius(size) * _scale, Mix(0.5f, 0.95f));

    /// <summary>Starts out the same as the snow on top of it, and gradually gets more transparent further down the hill.</summary>
    private Dot[] GetOldSnow(int column, float ground, float bottom, Random random)
    {
        var dots = new Dot[Math.Max(0, (int)MathF.Ceiling((bottom - ground) / Spacing))];
        for (var i = 0; i < dots.Length; i++)
        {
            var y = bottom - (dots.Length - i - 0.5f) * Spacing;
            var dot = ToDot(new Vector2(Left + (column + 0.5f) * Spacing, y), FlakeSize.Pick(random));
            dots[i] = dot with { Opacity = dot.Opacity * (0.07f + 0.93f * MathF.Exp(-i * Spacing / (90 * _scale))) };
        }
        return dots;
    }
}
