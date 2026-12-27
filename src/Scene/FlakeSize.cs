namespace SnowLandscape.Scene;

/// <summary>The few sizes that flakes come in, numbered from small to large. A flake keeps its size for as long as it exists.</summary>
public static class FlakeSize
{
    // Add or remove one to change how many sizes there are. 1 is the average size on a hill.
    private static readonly float[] Radii = [0.65f, 0.9f, 1.15f, 1.4f];

    public static int Smallest => 0;
    public static int Largest => Radii.Length - 1;

    /// <summary>Picks a size. Small flakes are more common than large ones, and even more so with a higher preference for them.</summary>
    public static int Pick(Random random, float preference = 0) => (int)(Radii.Length * MathF.Pow(random.NextSingle(), 1.5f + preference));

    public static float GetRadius(int size) => Radii[size];
}
