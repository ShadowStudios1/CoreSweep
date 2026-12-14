using System.Windows;
using CoreSweep.Core;
using CoreSweep.Core.Apps;

namespace CoreSweep.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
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
        new MainWindow().Show();
        _ = Task.Run(monitor.EnsureRunning);
    }
}
