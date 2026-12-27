namespace SnowLandscape.Scene;

/// <summary>
/// What kind of cat it is. 1 is an average cat, and 2 has twice as much of it. All cats together are
/// about average, so that a group is as calm as a single cat.
/// </summary>
/// <param name="Reaction">How long it takes to feel that the snow shifts, in seconds.</param>
public readonly record struct Character(float Playful, float Lazy, float Curious, float Grumpy, float Reaction)
{
    private static readonly Character[] All =
    [
        // Ginger, a bit of everything.
        new(1, 1, 1, 1, 0),
        // Black, has to know what everything is.
        new(1.1f, 0.8f, 1.7f, 0.7f, 0.1f),
        // Siamese, busy and with a lot to say.
        new(1.6f, 0.7f, 1.1f, 1.4f, 0.06f),
        // With the big ears, still a kitten.
        new(2.4f, 0.5f, 1.3f, 0.5f, 0.03f),
        // White and fluffy, likes to lie down.
        new(0.5f, 1.9f, 0.6f, 0.8f, 0.35f),
        // Tabby, wants to be left alone.
        new(0.6f, 1.3f, 0.7f, 2, 0.2f)
    ];

    public static Character Of(int look) => All[look % All.Length];
}
