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
            // Startup never downloads an installer. Only a cached, newly verified release can run here.
            using var pending = new UpdateService(new SemaphoreSlim(1, 1));
            if (e.Args is not ["--skip-update"] && !TrayIntegration.IsRunning() && SelfRemoval.Available && await pending.ApplyPendingAsync())
            {
                Shutdown();
                return;
            }
        }
        bool tray = TrayIntegration.TryStart();
        new MainWindow(scheduleUpdates: !tray, trayAvailable: tray).Show();
        if (!tray) _ = Task.Run(monitor.EnsureRunning);
    }
}
