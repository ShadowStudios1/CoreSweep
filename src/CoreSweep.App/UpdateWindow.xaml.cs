using System.Windows;
using CoreSweep.Core.Updates;

namespace CoreSweep.App;

public partial class UpdateWindow : Window
{
    public UpdateWindow() => InitializeComponent();

    private void Later(object sender, RoutedEventArgs e) => Close();

    internal void Display(UpdateStatus status)
    {
        Status.Text = status.Phase switch
        {
            "checking" => "Checking for updates…",
            "downloading" when status.Percent > 0 => $"Downloading version {status.Version} · {status.Percent}%",
            "verifying" => "Checking the downloaded file…",
            _ => $"Getting version {status.Version} ready…"
        };
        Bar.IsIndeterminate = status.Phase != "downloading" || status.Percent == 0;
        Bar.Value = status.Percent;
    }
}
