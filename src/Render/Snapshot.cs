using System.Diagnostics;
using System.Numerics;
using SnowLandscape.Scene;

namespace SnowLandscape.Render;

public enum MouseMove
{
    None,
    /// <summary>One fast sweep through the air and over the snow.</summary>
    Stir,
    /// <summary>Slowly through the snow on the nearest hill.</summary>
    Push
}

/// <summary>
/// Runs a scene without a window for a while and saves the last frame. For checking changes
/// to the look without waiting for the snow to pile up on a real desktop.
/// </summary>
public static class Snapshot
{
    private const int Width = 3840;
    private const int Height = 2160;
    private const int TaskbarHeight = 96;
    private const float Step = 1 / 60f;

    public static void Save(string path, float seconds, Snowfall snowfall, MouseMove move)
    {
        var scene = new SnowScene(Width, Height, Height - TaskbarHeight, snowfall, seed: 5);

        var clock = Stopwatch.StartNew();
        var steps = (int)(seconds / Step);
        for (var i = 0; i < steps; i++)
            scene.Update(Step, GetMouse(move, (steps - i) * Step));
        var perFrame = steps == 0 ? 0 : clock.Elapsed.TotalMilliseconds / steps;

        using var renderer = new Renderer(IntPtr.Zero, Width, Height, scene);
        renderer.Draw(scene);
        renderer.Save(path);

        File.WriteAllText(Path.ChangeExtension(path, ".txt"),
            $"simulation {perFrame:F3} ms per frame, {scene.FallingCount} falling\n" +
            $"lying: {string.Join(" ", scene.Lanes.Select(p => p.Snow.Count))}\n" +
            $"moving: {string.Join(" ", scene.Lanes.Select(p => p.Snow.AwakeCount))}\n" +
            $"layers: {string.Join(" ", scene.Lanes.Select(p => p.Snow.Depth.ToString("F1")))}\n");
    }

    private static Vector2? GetMouse(MouseMove move, float left) => move switch
    {
        MouseMove.Stir when left < 1.5f =>
            new Vector2(700 + 2300 * (1.5f - left) / 1.2f, 900 + 1000 * MathF.Sin((1.5f - left) / 1.5f * MathF.PI)),
        MouseMove.Push when left < 4 => new Vector2(1400 + 300 * (4 - left), Height - TaskbarHeight - 70),
        _ => null
    };
}
