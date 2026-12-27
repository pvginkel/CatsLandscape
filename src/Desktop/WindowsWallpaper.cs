using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CatsLandscape.Desktop;

/// <summary>
/// The normal wallpaper of one monitor, as chosen in Windows. While the icons are split from
/// the wallpaper, Windows draws one picture across all monitors, whatever the settings say.
/// So monitors without snow get their own wallpaper from us.
/// </summary>
/// <param name="File">The picture, or empty for a plain colour.</param>
internal sealed record WindowsWallpaper(string File, DateTime Modified, WallpaperFit Fit, Color Colour)
{
    private const int ExifOrientation = 0x112;

    public static WindowsWallpaper Get(MonitorInfo monitor)
    {
        var desktop = (IDesktopWallpaper)new DesktopWallpaper();
        try
        {
            var file = desktop.GetWallpaper(monitor.Id) ?? "";
            return new WindowsWallpaper(file, file == "" ? default : System.IO.File.GetLastWriteTimeUtc(file),
                desktop.GetPosition(), ColorTranslator.FromWin32((int)desktop.GetBackgroundColor()));
        }
        finally
        {
            Marshal.ReleaseComObject(desktop);
        }
    }

    /// <summary>Draws the part of the wallpaper that belongs on this monitor.</summary>
    public void Draw(Graphics graphics, Rectangle monitor, Rectangle allMonitors)
    {
        graphics.Clear(Colour);
        if (File == "")
            return;

        using var picture = Image.FromFile(File);
        Straighten(picture);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var screen = new Rectangle(Point.Empty, monitor.Size);
        if (Fit == WallpaperFit.Tile)
        {
            for (var y = 0; y < screen.Height; y += picture.Height)
            for (var x = 0; x < screen.Width; x += picture.Width)
                graphics.DrawImage(picture, new Rectangle(x, y, picture.Width, picture.Height));
            return;
        }

        var area = Fit == WallpaperFit.Span
            ? new Rectangle(allMonitors.X - monitor.X, allMonitors.Y - monitor.Y, allMonitors.Width, allMonitors.Height)
            : screen;
        graphics.DrawImage(picture, Place(picture.Size, area));
    }

    private Rectangle Place(Size picture, Rectangle area)
    {
        if (Fit == WallpaperFit.Stretch)
            return area;

        var horizontal = area.Width / (double)picture.Width;
        var vertical = area.Height / (double)picture.Height;
        var scale = Fit switch
        {
            WallpaperFit.Center => 1,
            WallpaperFit.Fit => Math.Min(horizontal, vertical),
            _ => Math.Max(horizontal, vertical)
        };
        var width = (int)Math.Round(picture.Width * scale);
        var height = (int)Math.Round(picture.Height * scale);
        return new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    /// <summary>Phone photos are often stored sideways, with a note on how to turn them.</summary>
    private static void Straighten(Image picture)
    {
        if (!picture.PropertyIdList.Contains(ExifOrientation))
            return;
        var turn = picture.GetPropertyItem(ExifOrientation)!.Value![0] switch
        {
            3 => RotateFlipType.Rotate180FlipNone,
            6 => RotateFlipType.Rotate90FlipNone,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };
        if (turn != RotateFlipType.RotateNoneFlipNone)
            picture.RotateFlip(turn);
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaper;

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string? GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        void GetMonitorRect([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Native.Rect rect);
        void SetBackgroundColor(uint colour);
        uint GetBackgroundColor();
        void SetPosition(WallpaperFit position);
        WallpaperFit GetPosition();
    }
}

/// <summary>Windows' own numbering of the "Choose a fit" setting.</summary>
internal enum WallpaperFit
{
    Center,
    Tile,
    Stretch,
    Fit,
    Fill,
    Span
}
