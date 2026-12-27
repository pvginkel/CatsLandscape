using System.Runtime.InteropServices;

namespace SnowLandscape.Desktop;

/// <param name="Id">Stays the same when Windows renumbers the monitors.</param>
/// <param name="Bounds">The whole monitor, in real pixels.</param>
/// <param name="GroundBottom">Height at which the taskbar starts, or the monitor's height without one.</param>
internal sealed record MonitorInfo(string Id, string Label, bool IsPrimary, Rectangle Bounds, int GroundBottom)
{
    public static List<MonitorInfo> GetAll()
    {
        var screens = Screen.AllScreens;
        var primary = screens.First(p => p.Primary).Bounds;
        return screens
            .OrderByDescending(p => p.Primary)
            .ThenBy(p => p.Bounds.X)
            .Select(p => new MonitorInfo(GetId(p.DeviceName), GetLabel(p, primary), p.Primary, p.Bounds, p.WorkingArea.Bottom - p.Bounds.Top))
            .ToList();
    }

    private static string GetLabel(Screen screen, Rectangle primary)
    {
        var bounds = screen.Bounds;
        var place = screen.Primary ? "Main monitor"
            : bounds.Right <= primary.Left ? "Monitor on the left"
            : bounds.Left >= primary.Right ? "Monitor on the right"
            : bounds.Bottom <= primary.Top ? "Monitor above"
            : "Monitor below";
        return $"{place} ({bounds.Width} × {bounds.Height})";
    }

    private static string GetId(string deviceName)
    {
        const uint getInterfaceName = 1;
        var device = new Native.DisplayDevice { Size = Marshal.SizeOf<Native.DisplayDevice>() };
        return Native.EnumDisplayDevicesW(deviceName, 0, ref device, getInterfaceName) && device.DeviceId != "" ? device.DeviceId : deviceName;
    }
}
