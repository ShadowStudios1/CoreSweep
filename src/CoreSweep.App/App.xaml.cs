using System.Diagnostics;
using System.Windows;
using CoreSweep.Core;
using CoreSweep.Core.Apps;
using CoreSweep.Core.Updates;

namespace CoreSweep.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var monitor = new ActivityMonitor(Workspace.Local);
        if (e.Args is ["--observe"])
        {
            try { monitor.Observe(); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
            Shutdown();
            return;
        }

        if (!Workspace.Portable)
        {
            foreach (var process in Process.GetProcessesByName("CoreSweep"))
            using (process)
            {
                if (process.Id == Environment.ProcessId ||
                    !EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.Show.{process.Id}", out var show)) continue;
                using (show) show.Set();
                Shutdown();
                return;
            }
            // Setup stops the tray itself. A running tray must not block a desktop upgrade.
            if (e.Args is not ["--skip-update"] && SelfRemoval.Available && await UpdateOnOpenAsync())
            {
                Shutdown();
                return;
            }
        }
        bool tray = TrayIntegration.TryStart();
        MainWindow = new MainWindow(scheduleUpdates: !tray, trayAvailable: tray);
        MainWindow.Show();
        if (!tray) _ = Task.Run(monitor.EnsureRunning);
    }

    private async Task<bool> UpdateOnOpenAsync()
    {
        using var activity = new SemaphoreSlim(1, 1);
        using var updates = new UpdateService(activity);
        if (!updates.Status.Enabled) return false;
        using var instance = new Mutex(false, @"Local\CoreSweep.DesktopUpdate", out bool first);
        if (!first) return true;

        var check = updates.InstallLatestAsync();
        await Task.WhenAny(check, Task.Delay(600));
        if (check.IsCompleted) return await check;

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var progress = new UpdateWindow();
        updates.Changed += progress.Display;
        progress.Closed += (_, _) => updates.Dispose();
        progress.Display(updates.Status);
        progress.Show();
        try { return await check; }
        finally
        {
            updates.Changed -= progress.Display;
            if (progress.IsVisible) progress.Close();
            ShutdownMode = ShutdownMode.OnLastWindowClose;
        }
    }
}
