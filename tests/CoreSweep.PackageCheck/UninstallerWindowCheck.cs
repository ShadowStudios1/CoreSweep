using System.Windows;
using System.Windows.Controls;

internal static class UninstallerWindowCheck
{
    internal static void Verify()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new CoreSweep.Setup.App();
                app.InitializeComponent();
                var window = new CoreSweep.Setup.MainWindow(uninstallMode: true);
                if (window.FindName("UninstallPanel") is not Border { Visibility: Visibility.Visible } ||
                    window.FindName("ConfigurePanel") is not Border { Visibility: Visibility.Collapsed } ||
                    window.FindName("ActionBtn") is not Button { Content: "Remove CoreSweep" })
                    throw new InvalidOperationException("Uninstall mode opened the wrong view.");
                foreach (var name in new[] { "RemoveSnapshots", "RemovePreferences", "RemoveHistory", "RemoveDownloads" })
                    if (window.FindName(name) is not CheckBox { IsChecked: false })
                        throw new InvalidOperationException(name + " must default to keeping data.");
                window.Close();
                app.Shutdown();
            }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Uninstall UI check failed.", failure);
        Console.WriteLine("Uninstall screen loaded with all four data removal options turned off.");
    }
}
