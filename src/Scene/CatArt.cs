using System.Drawing.Imaging;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SnowLandscape.Scene;

/// <summary>What a cat can be seen doing, in the order of the rows in cats.png.</summary>
public enum CatMove
{
    Idle,
    Walk,
    Run,
    Meow,
    /// <summary>Poses: ahead, blinking, looking left, right and up, tip of the tail up.</summary>
    Sit,
    /// <summary>From standing over sitting (frame 5) to lying (frame 7).</summary>
    LieDown,
    Wash,
    WashBelly,
    Itch,
    Stretch,
    Loaf,
    Sleep,
    Crouch,
    /// <summary>Poses: pushing off, stretched out, reaching for the ground.</summary>
    Leap,
    Bat,
    Roll,
    Shake,
    Dig,
    /// <summary>Poses: looking at the snow below, looking up, ears flat.</summary>
    Alert,
    /// <summary>Seen from the front, halfway a turn to the other side.</summary>
    Turn,
    /// <summary>With its head in the snow, so that isn't drawn: the neck ends at the ground.</summary>
    Burrow,
    /// <summary>Sitting, with one front paw off the ground, up, ahead and down.</summary>
    Tap
}

/// <summary>One cat, or another drawing in the sheet, as the graphics card receives it. Column and row choose the drawing in the sheet.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Sprite(float X, float Y, float PixelSize, float Slope, float Column, float Row, float Facing, float Brightness);

/// <summary>
/// The sheet with cat drawings that art/make_cats.py makes. Every frame faces right, stands on
/// its bottom row and turns around its middle.
/// </summary>
public static class CatArt
{
    public const int Width = 40;
    public const int Height = 28;

    public const int HatWidth = 10;
    public const int HatHeight = 6;
    /// <summary>The frame with the eyes and the nose of a snowman, and how far its bottom is below the middle of the head.</summary>
    public const int Face = 9;
    public const int FaceDepth = 3;

    private static readonly int[] FrameCounts = [10, 8, 8, 4, 6, 8, 5, 5, 2, 13, 2, 2, 4, 3, 4, 10, 4, 4, 3, 1, 2, 4];
    private static readonly int[] Heights;
    // Per row of the sheet a bit for every two columns.
    private static readonly uint[] LevelBacks;
    // Per frame of the sheet a bit for every column.
    private static readonly ulong[] Landings;

    static CatArt()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("cats.png")!;
        using var bitmap = new Bitmap(stream);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        (SheetWidth, SheetHeight) = (bitmap.Width, bitmap.Height);
        Pixels = new byte[SheetWidth * SheetHeight * 4];
        Marshal.Copy(data.Scan0, Pixels, 0, Pixels.Length);
        bitmap.UnlockBits(data);

        Heights = new int[SheetWidth * (SheetHeight / Height)];
        for (var y = SheetHeight - 1; y >= 0; y--)
        {
            for (var x = 0; x < SheetWidth; x++)
            {
                if (Pixels[(y * SheetWidth + x) * 4 + 3] != 0)
                    Heights[y / Height * SheetWidth + x] = Height - y % Height;
            }
        }

        LevelBacks = [.. Enumerable.Range(0, SheetHeight / Height).Select(FindLevelBack)];
        Landings = new ulong[SheetWidth / Width * (SheetHeight / Height)];
        for (var look = 0; look < SheetHeight / Height / FrameCounts.Length; look++)
        {
            FindLandings(GetRow(look, CatMove.Walk), 1);
            FindLandings(GetRow(look, CatMove.Run), 4);
        }
    }

    public static int SheetWidth { get; }
    public static int SheetHeight { get; }
    /// <summary>Blue, green, red and opacity of every pixel.</summary>
    public static byte[] Pixels { get; }

    public static int CountFrames(CatMove move) => FrameCounts[(int)move];

    public static int GetRow(int look, CatMove move) => look * FrameCounts.Length + (int)move;

    /// <summary>The frame of a hat that is this many pixels deep in the snow.</summary>
    public static int GetSunkHat(int depth) => Math.Min(depth, HatHeight - 1);

    /// <summary>The frame of a hat after this many quarter turns.</summary>
    public static int GetTurnedHat(int quarters) => quarters % 4 is var turned && turned == 0 ? 0 : HatHeight - 1 + turned;

    /// <summary>How high a hat is that somebody wears, in pixels, this many pixels to the right of its middle. 0 where there is no hat.</summary>
    public static int GetHatHeight(int x) => MathF.Abs(x + 0.5f) > HatWidth / 2 ? 0 : Heights[(SheetHeight / Height - 1) * SheetWidth + Width / 2 + x];

    /// <summary>A drawing from the last row of the sheet, with the things that don't belong to a cat.</summary>
    /// <param name="position">The middle of its bottom.</param>
    public static Sprite ToSprite(Lane lane, Vector2 position, int frame, int facing = 1, float slope = 0)
    {
        var place = ToWholePixels(position);
        return new Sprite(place.X, place.Y, lane.PixelSize, slope, frame, SheetHeight / Height - 1, facing, lane.Mix(0.72f, 1));
    }

    /// <summary>The nearest place at whole pixels of the screen. Halves always go the same way, so that the parts of a snowman stay on one grid.</summary>
    public static Vector2 ToWholePixels(Vector2 position) => Vector2.Round(position, MidpointRounding.AwayFromZero);

    /// <summary>How high a cat is in one column of a drawing, in pixels above the ground. 0 where there is no cat.</summary>
    public static int GetHeight(int look, CatMove move, int frame, int x) =>
        x is < 0 or >= Width ? 0 : Heights[GetRow(look, move) * SheetWidth + frame * Width + x];

    /// <summary>Whether two columns of a drawing stay about equally high during a move, so that snow can lie there.</summary>
    /// <param name="pair">The number of the pair, from the left.</param>
    public static bool IsLevel(int look, CatMove move, int pair) => (LevelBacks[GetRow(look, move)] >> pair & 1) != 0;

    /// <summary>Where a paw comes down on the ground in this frame of walking or running: a bit for every column of the drawing.</summary>
    public static ulong GetLandings(int look, CatMove move, int frame) => Landings[GetRow(look, move) * (SheetWidth / Width) + frame];

    /// <param name="mostStep">How many columns a paw that stays on the ground can go backwards in the drawing from one frame to the next.</param>
    private static void FindLandings(int row, int mostStep)
    {
        var count = FrameCounts[row % FrameCounts.Length];
        for (var frame = 0; frame < count; frame++)
        {
            var landed = FindPaws(row, frame);
            var before = FindPaws(row, (frame + count - 1) % count);
            for (var step = 1; step <= mostStep; step++)
                landed &= ~(before >> step);
            Landings[row * (SheetWidth / Width) + frame] = landed;
        }
    }

    /// <summary>The columns of a frame with something in the bottom row.</summary>
    private static ulong FindPaws(int row, int frame)
    {
        var paws = 0ul;
        for (var x = 0; x < Width; x++)
        {
            if (Pixels[((row * Height + Height - 1) * SheetWidth + frame * Width + x) * 4 + 3] != 0)
                paws |= 1ul << x;
        }
        return paws;
    }

    private static uint FindLevelBack(int row)
    {
        var level = 0u;
        for (var pair = 0; pair < Width / 2; pair++)
        {
            var (lowest, highest) = (Height, 0);
            for (var frame = 0; frame < FrameCounts[row % FrameCounts.Length]; frame++)
            {
                var start = row * SheetWidth + frame * Width + 2 * pair;
                var height = Math.Max(Heights[start], Heights[start + 1]);
                (lowest, highest) = (Math.Min(lowest, height), Math.Max(highest, height));
            }
            // The whole body goes up and down by one pixel.
            if (highest - lowest <= 1)
                level |= 1u << pair;
        }
        return level;
    }
}
