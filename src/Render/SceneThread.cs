using System.Diagnostics;
using System.Numerics;
using SnowLandscape.Desktop;
using SnowLandscape.Scene;

namespace SnowLandscape.Render;

/// <summary>
/// Runs and draws one scene on its own thread. The thread that owns the window has to stay
/// responsive: Windows ties it to Explorer's, so a stall there would freeze the desktop.
/// </summary>
internal sealed class SceneThread : IDisposable
{
    private const float LongestStep = 1 / 20f;
    private const double ShortestFrameSeconds = 1 / 75.0;
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(3);

    private readonly IntPtr _window;
    private readonly Rectangle _screen;
    private readonly int _groundBottom;
    private readonly string _snowPath;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _running = new(true);
    private volatile bool _stop;
    private volatile Snowfall _snowfall;
    private long _frames;

    /// <param name="snowPath">The file that keeps the snow on the hills between two runs.</param>
    public SceneThread(IntPtr window, Rectangle screen, int groundBottom, Snowfall snowfall, string snowPath)
    {
        _window = window;
        _screen = screen;
        _groundBottom = groundBottom;
        _snowPath = snowPath;
        _snowfall = snowfall;
        _thread = new Thread(Run) { Name = "Scene", IsBackground = true };
        _thread.Start();
    }

    /// <summary>Set when drawing failed, for example because the graphics driver restarted.</summary>
    public Exception? Error { get; private set; }

    public bool HasStopped => !_thread.IsAlive;
    public long Frames => Interlocked.Read(ref _frames);

    public Snowfall Snowfall
    {
        set => _snowfall = value;
    }

    public bool Paused
    {
        get => !_running.IsSet;
        set
        {
            if (value)
                _running.Reset();
            else
                _running.Set();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _running.Set();
        _thread.Join();
        _running.Dispose();
    }

    private void Run()
    {
        SnowScene? scene = null;
        try
        {
            scene = new SnowScene(_screen.Width, _screen.Height, _groundBottom, _snowfall, SavedSnow.Load(_snowPath));
            using var renderer = new Renderer(_window, _screen.Width, _screen.Height, scene);

            var last = Stopwatch.GetTimestamp();
            var saved = last;
            while (!_stop)
            {
                // A pause can end with Windows shutting down, so that is a moment to save as well.
                if (!_running.IsSet || Stopwatch.GetElapsedTime(saved) > SaveInterval)
                {
                    Save(scene);
                    saved = Stopwatch.GetTimestamp();
                }
                var wasPaused = !_running.IsSet;
                _running.Wait();

                var now = Stopwatch.GetTimestamp();
                var step = MathF.Min((float)Stopwatch.GetElapsedTime(last, now).TotalSeconds, LongestStep);
                last = now;

                scene.Snowfall = _snowfall;
                // Where the mouse went during a pause is a jump, not a gust.
                scene.Update(step, wasPaused ? null : GetMouse());
                renderer.Draw(scene);
                var visible = renderer.Present();
                Interlocked.Increment(ref _frames);

                // Presenting normally waits for the screen. When it doesn't, don't spin.
                if (!visible)
                    Thread.Sleep(100);
                else if (Stopwatch.GetElapsedTime(now).TotalSeconds is var spent && spent < ShortestFrameSeconds)
                    Thread.Sleep(TimeSpan.FromSeconds(ShortestFrameSeconds - spent));
            }
        }
        catch (Exception e)
        {
            Error = e;
        }
        if (scene != null)
            Save(scene);
    }

    private void Save(SnowScene scene)
    {
        try
        {
            scene.GetSnow().Save(_snowPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then the next start has older snow, or bare hills.
        }
    }

    private Vector2? GetMouse()
    {
        // A window behind the icons gets no mouse messages, so ask where the mouse is.
        if (!Native.GetCursorPos(out var point) || !_screen.Contains(point) || !DesktopLayer.IsBareDesktopAt(point))
            return null;
        return new Vector2(point.X - _screen.X, point.Y - _screen.Y);
    }
}
