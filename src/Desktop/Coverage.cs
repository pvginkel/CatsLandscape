namespace CatsLandscape.Desktop;

/// <summary>Finds out which monitors have their desktop completely hidden by one window.</summary>
internal static class Coverage
{
    /// <param name="areas">Per monitor, the part that has to be covered: everything except the taskbar.</param>
    public static bool[] GetCovered(IReadOnlyList<Rectangle> areas)
    {
        var covered = new bool[areas.Count];
        Native.EnumWindows((window, _) =>
        {
            if (!CanHideDesktop(window))
                return true;

            var bounds = GetBounds(window);
            for (var i = 0; i < areas.Count; i++)
                covered[i] |= bounds.Contains(areas[i]);
            return !covered.All(p => p);
        }, IntPtr.Zero);
        return covered;
    }

    private static bool CanHideDesktop(IntPtr window)
    {
        if (!Native.IsWindowVisible(window) || Native.IsIconic(window))
            return false;

        // Overlays are often full screen but see-through.
        if ((Native.GetWindowLongPtrW(window, Native.GwlExStyle) & (Native.WsExTransparent | Native.WsExLayered)) != 0)
            return false;

        // Cloaked windows count as visible but aren't: other virtual desktops, suspended apps.
        if (Native.DwmGetWindowAttribute(window, Native.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        return Native.ClassName(window) is not ("Progman" or "WorkerW");
    }

    private static unsafe Rectangle GetBounds(IntPtr window) =>
        Native.DwmGetWindowAttribute(window, Native.DwmwaExtendedFrameBounds, out Native.Rect bounds, sizeof(Native.Rect)) == 0
            ? bounds.ToRectangle()
            : Rectangle.Empty;
}
