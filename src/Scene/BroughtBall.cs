namespace CatsLandscape.Scene;

/// <summary>
/// A snowball that a cat brings from another hill, for the snowman. It rolls out of the picture on its own hill, and a bit
/// later in again on the other one. In between it is on no hill at all.
/// </summary>
/// <param name="number">For which place in the snowman, from the bottom up.</param>
/// <param name="side">The edge where it goes out: -1 for the left one, 1 for the right one.</param>
public sealed class BroughtBall(Snowball ball, int number, int from, int to, int side)
{
    public Snowball Ball { get; } = ball;
    public int Number { get; } = number;
    public int From { get; } = from;
    public int To { get; } = to;
    public int Side { get; } = side;
    /// <summary>Who brings it. That one can be busy with something else for a while.</summary>
    public CatMind? Cat { get; set; }
    /// <summary>Whether it has rolled out, and isn't in again yet.</summary>
    public bool IsOutside { get; set; }
    /// <summary>When a cat was last busy with it.</summary>
    public float LastTouched { get; set; }
    /// <summary>How many times a cat began to roll it.</summary>
    public int Tries { get; set; }
    public bool HasCat => Cat != null && Cat.IsRolling(Ball);
}
