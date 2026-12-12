using System.Windows;

namespace CoreSweep.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool uninstallMode = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) ||
                                             a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        var win = new MainWindow(uninstallMode);
        win.Show();
    }
}
