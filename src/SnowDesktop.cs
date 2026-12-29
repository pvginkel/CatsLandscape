using System.Runtime.InteropServices;
using CatsLandscape.Desktop;
using CatsLandscape.Render;
using CatsLandscape.Scene;

namespace CatsLandscape;

/// <summary>
/// What is on the desktop: snow on the ticked monitors, and the normal wallpaper on the others.
/// </summary>
internal sealed class SnowDesktop : IDisposable
{
    private abstract record Item(MonitorInfo Monitor, WallpaperWindow Window) : IDisposable
    {
        public virtual bool IsHealthy => Window.IsAlive;
        public virtual void Dispose() => Window.Dispose();
    }

    private sealed record Snow(MonitorInfo Monitor, WallpaperWindow Window, SceneThread Thread) : Item(Monitor, Window)
    {
        public override bool IsHealthy => base.IsHealthy && !Thread.HasStopped;

        public override void Dispose()
        {
            Thread.Dispose();
            base.Dispose();
        }
    }

    private sealed record Picture(MonitorInfo Monitor, WallpaperWindow Window, WindowsWallpaper Wallpaper) : Item(Monitor, Window);

    private const string NoPlace = "Windows didn't offer a place behind the desktop icons.";

    private readonly List<Item> _items = [];
    private DesktopLayer? _layer;
    private Snowfall _snowfall;
    private bool _paused;

    public SnowDesktop(Snowfall snowfall)
    {
        _snowfall = snowfall;
    }

    /// <summary>Something went wrong; the text says what.</summary>
    public event Action<string>? Failed;

    public Snowfall Snowfall
    {
        set
        {
            _snowfall = value;
            foreach (var snow in _items.OfType<Snow>())
                snow.Thread.Snowfall = value;
        }
    }

    public bool Paused
    {
        set
        {
            _paused = value;
            UpdatePauses();
        }
    }

    /// <summary>
    /// Makes the desktop match the ticked monitors. Meant to run regularly as well, which
    /// covers Explorer restarting, monitors changing, a new wallpaper and driver resets.
    /// </summary>
    public void Update(Func<MonitorInfo, bool> isTicked)
    {
        var monitors = MonitorInfo.GetAll();
        if (!monitors.Any(isTicked))
        {
            Close();
            return;
        }

        if (_layer is { IsAlive: false })
        {
            Remove(_ => true);
            _layer = null;
        }
        Remove(p => !p.IsHealthy || !monitors.Contains(p.Monitor) || p is Snow != isTicked(p.Monitor)
                    || p is Picture picture && picture.Wallpaper != TryGetWallpaper(p.Monitor));

        var missing = monitors.Where(p => _items.All(q => q.Monitor != p)).ToList();
        if (missing.Count > 0)
        {
            _layer ??= DesktopLayer.TryOpen();
            if (_layer == null)
            {
                Failed?.Invoke(NoPlace);
                return;
            }
            foreach (var monitor in missing)
                Add(_layer, monitor, isTicked(monitor));
        }

        if (_layer?.KeepSplit() == false)
            Failed?.Invoke(NoPlace);
        _layer?.Arrange(_items.Select(p => p.Window).ToList());
        UpdatePauses();
    }

    /// <summary>Stops drawing where nobody can see it.</summary>
    public void UpdatePauses()
    {
        var snow = _items.OfType<Snow>().ToList();
        var covered = Coverage.GetCovered(snow.Select(p => p.Monitor.Bounds with { Height = p.Monitor.GroundBottom }).ToList());
        for (var i = 0; i < snow.Count; i++)
            snow[i].Thread.Paused = _paused || covered[i];
    }

    public void Dispose() => Close();

    private void Close()
    {
        Remove(_ => true);
        _layer?.Close();
        _layer = null;
    }

    private void Add(DesktopLayer layer, MonitorInfo monitor, bool withSnow)
    {
        var wallpaper = withSnow ? null : TryGetWallpaper(monitor);
        if (!withSnow && wallpaper == null)
            return;

        WallpaperWindow? window = null;
        try
        {
            window = new WallpaperWindow(layer, monitor.Bounds);
            if (wallpaper != null)
                window.Paint = graphics => wallpaper.Draw(graphics, monitor.Bounds, SystemInformation.VirtualScreen);
            layer.Arrange([.. _items.Select(p => p.Window), window]);
            window.Show();
            _items.Add(wallpaper != null
                ? new Picture(monitor, window, wallpaper)
                : new Snow(monitor, window, new SceneThread(window.Handle, monitor.Bounds, monitor.GroundBottom, _snowfall, GetSnowPath(monitor))));
        }
        catch (Exception e) when (e is ExternalException or IOException or OutOfMemoryException)
        {
            // GDI+ reports a picture it can't read as OutOfMemoryException.
            window?.Dispose();
            Failed?.Invoke(e.Message);
        }
    }

    /// <summary>A file per monitor and size, so another resolution for a while doesn't cost any snow.</summary>
    private static string GetSnowPath(MonitorInfo monitor)
    {
        var name = string.Concat(monitor.Id.Select(p => char.IsAsciiLetterOrDigit(p) ? p : '-')).Trim('-');
        return Path.Combine(Installation.DataFolder, "snow", $"{name} {monitor.Bounds.Width}x{monitor.Bounds.Height}.snow");
    }

    private static WindowsWallpaper? TryGetWallpaper(MonitorInfo monitor)
    {
        try
        {
            return WindowsWallpaper.Get(monitor);
        }
        catch (Exception e) when (e is ExternalException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Remove(Predicate<Item> match)
    {
        foreach (var item in _items.FindAll(match))
        {
            _items.Remove(item);
            item.Dispose();
            if (item is Snow { Thread.Error: { } error })
                Failed?.Invoke(error.Message);
        }
    }
}
