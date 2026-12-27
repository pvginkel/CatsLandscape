using System.Runtime.InteropServices;
using CatsLandscape.Desktop;
using CatsLandscape.Scene;
using Microsoft.Win32;

namespace CatsLandscape;

/// <summary>The tray icon with its menu.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const string AutostartKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutostartName = "CatsLandscape";

    private readonly Settings _settings = Settings.Load();
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly SnowDesktop _desktop;
    private readonly SystemWatcher _system = new();
    private readonly System.Windows.Forms.Timer _checkDesktop = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _checkCoverage = new() { Interval = 400 };
    private readonly Updater? _updater;
    private bool _paused;
    private bool _locked;
    private bool _reportedProblem;

    public TrayApp()
    {
        _menu.Opening += (_, e) =>
        {
            FillMenu();
            e.Cancel = false;
        };
        _tray = new NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "CatsLandscape",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _desktop = new SnowDesktop(_settings.Snowfall);
        _desktop.Failed += ReportProblem;
        _checkDesktop.Tick += (_, _) => _desktop.Update(IsTicked);
        _checkCoverage.Tick += (_, _) => _desktop.UpdatePauses();
        _system.ScreenSwitched += UpdatePaused;
        _system.CloseRequested += ExitThread;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _desktop.Update(IsTicked);
        _checkDesktop.Start();
        _checkCoverage.Start();

        // After an update the program wouldn't know that it was paused, or that the PC is locked.
        if (Installation.IsInstalled)
            _updater = new Updater(() => !_paused && !_locked, ExitThread);
    }

    /// <summary>From here on, an update that gets ready must not start the program again.</summary>
    protected override void ExitThreadCore()
    {
        _updater?.Dispose();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _updater?.Dispose();
            _checkDesktop.Dispose();
            _checkCoverage.Dispose();
            _system.Dispose();
            _desktop.Dispose();
            _tray.Dispose();
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            _locked = e.Reason == SessionSwitchReason.SessionLock;
        UpdatePaused();
    }

    private void UpdatePaused() => _desktop.Paused = _paused || _locked || !_system.IsScreenOn;

    private bool IsTicked(MonitorInfo monitor) => _settings.Monitors?.Contains(monitor.Id) ?? monitor.IsPrimary;

    private void FillMenu()
    {
        _menu.Items.Clear();

        var monitors = MonitorInfo.GetAll();
        foreach (var monitor in monitors)
            AddItem(_menu.Items, monitor.Label, IsTicked(monitor), () => ToggleMonitor(monitors, monitor));
        _menu.Items.Add(new ToolStripSeparator());

        var snowfall = new ToolStripMenuItem("Snowfall");
        foreach (var value in Enum.GetValues<Snowfall>())
            AddItem(snowfall.DropDownItems, value.ToString(), _settings.Snowfall == value, () => SetSnowfall(value));
        _menu.Items.Add(snowfall);
        AddItem(_menu.Items, "Pause", _paused, () =>
        {
            _paused = !_paused;
            UpdatePaused();
        });
        _menu.Items.Add(new ToolStripSeparator());

        AddItem(_menu.Items, "Start with Windows", StartsWithWindows, () => StartsWithWindows = !StartsWithWindows);
        AddItem(_menu.Items, "Exit", false, ExitThread);
    }

    private static void AddItem(ToolStripItemCollection items, string text, bool isChecked, Action onClick) =>
        items.Add(new ToolStripMenuItem(text, null, (_, _) => onClick()) { Checked = isChecked });

    private void ToggleMonitor(List<MonitorInfo> connected, MonitorInfo monitor)
    {
        // Ids of monitors that aren't connected right now stay in the list.
        _settings.Monitors ??= connected.Where(IsTicked).Select(p => p.Id).ToList();
        if (!_settings.Monitors.Remove(monitor.Id))
            _settings.Monitors.Add(monitor.Id);
        _settings.Save();
        _desktop.Update(IsTicked);
    }

    private void SetSnowfall(Snowfall value)
    {
        _settings.Snowfall = value;
        _settings.Save();
        _desktop.Snowfall = value;
    }

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutostartKey);
            return key?.GetValue(AutostartName) is string command && command == AutostartCommand;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(AutostartKey);
            if (value)
                key.SetValue(AutostartName, AutostartCommand);
            else
                key.DeleteValue(AutostartName, false);
        }
    }

    /// <summary>For uninstalling. Another copy of the program keeps its entry.</summary>
    public static void RemoveAutostart()
    {
        if (StartsWithWindows)
            StartsWithWindows = false;
    }

    private static string AutostartCommand => $"\"{Environment.ProcessPath}\"";

    /// <summary>Once is enough: the timer keeps trying, and the normal wallpaper is still there.</summary>
    private void ReportProblem(string reason)
    {
        if (_reportedProblem)
            return;
        _reportedProblem = true;
        _tray.ShowBalloonTip(10000, "The snow can't be shown right now", $"{reason} Your normal wallpaper stays in place.", ToolTipIcon.Warning);
    }

    private static Icon CreateIcon()
    {
        var size = SystemInformation.SmallIconSize.Width * 2;
        using var bitmap = new Bitmap(size, size);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var pen = new Pen(Color.White, size / 13f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.TranslateTransform(size / 2f, size / 2f);
            for (var arm = 0; arm < 6; arm++)
            {
                graphics.DrawLine(pen, 0, 0, 0, size * 0.43f);
                graphics.DrawLine(pen, 0, size * 0.25f, size * 0.13f, size * 0.37f);
                graphics.DrawLine(pen, 0, size * 0.25f, -size * 0.13f, size * 0.37f);
                graphics.RotateTransform(60);
            }
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    /// <summary>Hears from Windows when the screens go off and on, and when we are asked to close.</summary>
    private sealed class SystemWatcher : NativeWindow, IDisposable
    {
        private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
        private readonly IntPtr _registration;

        public SystemWatcher()
        {
            CreateHandle(new CreateParams { Caption = "CatsLandscape control" });
            _registration = Native.RegisterPowerSettingNotification(Handle, ConsoleDisplayState, 0);
        }

        public event Action? ScreenSwitched;
        public event Action? CloseRequested;
        public bool IsScreenOn { get; private set; } = true;

        public void Dispose()
        {
            Native.UnregisterPowerSettingNotification(_registration);
            DestroyHandle();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WmPowerBroadcast && m.WParam == Native.PbtPowerSettingChange
                && Marshal.PtrToStructure<Native.PowerSetting>(m.LParam) is var setting && setting.Setting == ConsoleDisplayState)
            {
                IsScreenOn = setting.Data != 0;
                ScreenSwitched?.Invoke();
            }
            if (m.Msg == Native.WmClose)
            {
                CloseRequested?.Invoke();
                return;
            }
            base.WndProc(ref m);
        }
    }
}
