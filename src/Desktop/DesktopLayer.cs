using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SnowLandscape.Desktop;

/// <summary>
/// The place between the desktop icons and the wallpaper, as laid out since Windows 11 24H2.
/// All of these are children of the Progman window, from front to back:
/// <code>
/// SHELLDLL_DefView   the icons, mostly transparent
/// WallpaperWindow    one of ours per monitor
/// WorkerW            the normal wallpaper
/// </code>
/// Normally the icons and the wallpaper are one window, and Explorer splits them on request.
/// None of this is documented by Microsoft, so every step is checked, and a failure means we
/// leave the desktop alone.
/// </summary>
internal sealed class DesktopLayer
{
    private const uint SplitWallpaperFromIcons = 0x052C;
    private const int Requester = 0xD;

    private DesktopLayer(IntPtr desktop, IntPtr icons)
    {
        Desktop = desktop;
        Icons = icons;
    }

    public IntPtr Desktop { get; }
    private IntPtr Icons { get; }
    private IntPtr Wallpaper => Native.FindWindowExW(Desktop, IntPtr.Zero, "WorkerW", null);

    public static DesktopLayer? TryOpen()
    {
        var desktop = Native.FindWindowW("Progman", null);
        if (desktop == IntPtr.Zero)
            return null;

        var style = Native.GetWindowLongPtrW(desktop, Native.GwlExStyle);
        if ((style & Native.WsExNoRedirectionBitmap) == 0)
            return null;

        var icons = Native.FindWindowExW(desktop, IntPtr.Zero, "SHELLDLL_DefView", null);
        var layer = new DesktopLayer(desktop, icons);

        // Explorer counts these requests. Asking again after a crash would make the split
        // outlive our next clean exit, so only ask when there is nothing yet.
        if (layer.Wallpaper == IntPtr.Zero)
            layer.RequestSplit(true);
        return icons != IntPtr.Zero && layer.Wallpaper != IntPtr.Zero ? layer : null;
    }

    /// <summary>Joins the icons and the wallpaper again, which brings back the desktop as it was.</summary>
    public void Close() => RequestSplit(false);

    private void RequestSplit(bool split) =>
        Native.SendMessageTimeoutW(Desktop, SplitWallpaperFromIcons, Requester, split ? 1 : 0, 0, 1000, out _);

    public bool IsAlive => Native.IsWindow(Desktop) && Native.GetParent(Icons) == Desktop;

    /// <summary>Puts our windows between the icons and the wallpaper, if they aren't there already.</summary>
    public void Arrange(IReadOnlyList<WallpaperWindow> windows)
    {
        const uint keepPlace = Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate;

        var above = Icons;
        foreach (var window in windows)
        {
            if (Native.GetWindow(window.Handle, Native.GwHwndPrev) != above)
                Native.SetWindowPos(window.Handle, above, 0, 0, 0, 0, keepPlace);
            above = window.Handle;
        }

        var wallpaper = Wallpaper;
        if (wallpaper != IntPtr.Zero && Native.GetWindow(wallpaper, Native.GwHwndNext) != IntPtr.Zero)
            Native.SetWindowPos(wallpaper, Native.HwndBottom, 0, 0, 0, 0, keepPlace);
    }

    /// <summary>Whether the bare desktop, and not some other window, is at this point of the screen.</summary>
    public static bool IsBareDesktopAt(Point point)
    {
        var root = Native.GetAncestor(Native.WindowFromPoint(point), Native.GaRoot);
        return root != IntPtr.Zero && Native.ClassName(root) is "Progman" or "WorkerW";
    }
}

/// <summary>A window of ours on the desktop, covering one monitor. Mouse clicks pass through it.</summary>
internal sealed class WallpaperWindow : NativeWindow, IDisposable
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmPaint = 0xF;
    private const int WmEraseBackground = 0x14;

    private readonly IntPtr _desktop;

    public WallpaperWindow(DesktopLayer layer, Rectangle screen)
    {
        _desktop = layer.Desktop;
        var origin = screen.Location;
        Native.ScreenToClient(layer.Desktop, ref origin);

        // Created hidden: a layered window has no content until its opacity is set.
        CreateHandle(new CreateParams
        {
            Caption = "SnowLandscape",
            Parent = layer.Desktop,
            Style = WsChild,
            ExStyle = (int)(Native.WsExLayered | Native.WsExTransparent) | WsExNoActivate,
            X = origin.X,
            Y = origin.Y,
            Width = screen.Width,
            Height = screen.Height
        });

        if (!Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LwaAlpha))
        {
            var error = new Win32Exception();
            Dispose();
            throw error;
        }
    }

    /// <summary>Draws a still picture. Leave empty when something else draws into the window.</summary>
    public Action<Graphics>? Paint { get; set; }

    public bool IsAlive => Handle != IntPtr.Zero && Native.IsWindow(Handle) && Native.GetParent(Handle) == _desktop;

    public void Show()
    {
        const uint show = 0x40;
        const uint keepOrder = 0x4;
        Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate | keepOrder | show);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
            DestroyHandle();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmEraseBackground)
        {
            m.Result = 1;
            return;
        }
        if (m.Msg == WmPaint && Paint != null)
        {
            var context = Native.BeginPaint(Handle, out var paint);
            try
            {
                using var graphics = Graphics.FromHdc(context);
                Paint(graphics);
            }
            catch (Exception e) when (e is ExternalException or IOException or OutOfMemoryException)
            {
                // An unreadable picture leaves a plain background, like Windows itself does.
            }
            finally
            {
                Native.EndPaint(Handle, paint);
            }
            return;
        }
        base.WndProc(ref m);
    }
}
