using System.Globalization;
using CatsLandscape.Render;
using CatsLandscape.Scene;
using Velopack;

namespace CatsLandscape;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Setup and updates start the program as well, only to run one of these hooks. Then it ends in Run,
        // so this comes before everything else. The updater installs updates itself, not the next start.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => TrayApp.StartsWithWindows = true)
            .OnBeforeUninstallFastCallback(_ => TrayApp.RemoveAutostart())
            .OnRestarted(_ => Updater.WasJustRestarted = true)
            .Run();

        ApplicationConfiguration.Initialize();

        // --snapshot <file.png> <seconds> [light|normal|heavy] [stir|push]
        if (args is ["--snapshot", var path, var seconds, .. var options])
        {
            var snowfall = options.Select(p => Enum.TryParse<Snowfall>(p, true, out var value) ? value : (Snowfall?)null).FirstOrDefault(p => p != null);
            Snapshot.Save(path, float.Parse(seconds, CultureInfo.InvariantCulture), snowfall ?? Snowfall.Normal,
                options.Contains("stir") ? MouseMove.Stir : options.Contains("push") ? MouseMove.Push : MouseMove.None);
            return;
        }

        using var single = new Mutex(true, "CatsLandscape", out var isFirst);
        if (!isFirst)
            return;

        new Thread(EarlyCompiler.Run) { IsBackground = true }.Start();
        using var app = new TrayApp();
        Application.Run(app);
    }
}
