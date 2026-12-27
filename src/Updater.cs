using Velopack;
using Velopack.Sources;

namespace CatsLandscape;

/// <summary>
/// Keeps an installed program up to date: downloads a new release from GitHub in the background,
/// and then closes the program, so that Velopack can replace it and start it again.
/// </summary>
internal sealed class Updater : IDisposable
{
    private const string Repository = "https://github.com/pvginkel/CatsLandscape";
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

    private readonly UpdateManager _manager = new(new GithubSource(Repository, null, false));
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60000 };
    private readonly Func<bool> _canClose;
    private readonly Action _close;
    private DateTime _nextCheck;
    private VelopackAsset? _ready;
    private bool _isStopped;

    /// <param name="canClose">Whether this is a good moment. If not, the update waits for one.</param>
    /// <param name="close">Closes the program the normal way.</param>
    public Updater(Func<bool> canClose, Action close)
    {
        _canClose = canClose;
        _close = close;
        // When an update fails, Velopack starts the old version again. That must not go round in circles.
        _nextCheck = DateTime.UtcNow + (WasJustRestarted ? CheckInterval : FirstCheck);
        _timer.Tick += (_, _) => Update();
        _timer.Start();
    }

    /// <summary>Velopack started the program, after an update.</summary>
    public static bool WasJustRestarted { get; set; }

    public void Dispose()
    {
        _isStopped = true;
        _timer.Dispose();
    }

    private async void Update()
    {
        if (_ready == null && DateTime.UtcNow >= _nextCheck)
        {
            _nextCheck = DateTime.UtcNow + CheckInterval;
            _ready = await Task.Run(DownloadAsync);
        }
        // The program may have been closed during the download. Then it has to stay closed.
        if (_ready == null || _isStopped || !_canClose())
            return;

        try
        {
            // This waits until the program has closed, so there is time to save the snow.
            _manager.WaitExitThenApplyUpdates(_ready, silent: true);
        }
        catch (Exception)
        {
            _ready = null;
            return;
        }
        _close();
    }

    private async Task<VelopackAsset?> DownloadAsync()
    {
        try
        {
            if (await _manager.CheckForUpdatesAsync() is not { } update)
                return null;
            await _manager.DownloadUpdatesAsync(update);
            return update.TargetFullRelease;
        }
        catch (Exception)
        {
            // No internet, GitHub is down, the disk is full: nobody needs to know, the next check tries again.
            return null;
        }
    }
}
