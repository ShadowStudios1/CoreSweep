using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace CoreSweep.Setup;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly InstallerEngine _engine = new();
    private readonly bool _uninstallMode;
    private bool _finished;
    private bool _busy;
    private readonly bool _updateMode;
    private string _installedDir = string.Empty;

    public MainWindow(bool uninstallMode = false)
    {
        InitializeComponent();
        _uninstallMode = uninstallMode;
        VersionText.Text = "v" + InstallerEngine.AppVersion;
        Closing += (_, args) => args.Cancel = _busy;
        SourceInitialized += OnSourceInitialized;

        _installedDir = InstallerEngine.DetectExistingInstallDir()
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CoreSweep");

        if (_uninstallMode)
        {
            Title = "Uninstall CoreSweep — Shadow Studios";
            SubtitleText.Text = "Remove CoreSweep from your computer";
            ConfigurePanel.Visibility = Visibility.Collapsed;
            UninstallPanel.Visibility = Visibility.Visible;
            Height = Math.Min(605, SystemParameters.WorkArea.Height);
            UninstallPathDesc.Text = $"CoreSweep will close and remove the app and its shortcuts for all users. Installed in {_installedDir}";
            ProfileNote.Text = $"Only checked data is erased. Profile data applies to {Environment.UserName}.";
            if (File.Exists(Path.Combine(_installedDir, "portable.flag")))
            {
                RemoveSnapshots.IsEnabled = RemovePreferences.IsEnabled = RemoveHistory.IsEnabled = false;
                ProfileNote.Text = "This installation uses portable data. Your UserData folder will stay in place.";
            }
            ActionBtn.Content = "Uninstall";
            ActionBtn.Style = (Style)FindResource("DangerBtn");
        }
        else
        {
            InstallPathBox.Text = _installedDir;
            _updateMode = File.Exists(Path.Combine(_installedDir, "CoreSweep.exe"));
            if (_updateMode)
            {
                Title = "Update CoreSweep";
                SubtitleText.Text = "CoreSweep closes automatically. Your exclusions and history are kept.";
                ActionBtn.Content = "Update CoreSweep";
                // Older clients stay open after launching the downloaded installer.
                if (Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) == "CoreSweep Updates" &&
                    InstallerEngine.HasEmbeddedPayload())
                    Loaded += async (_, _) =>
                    {
                        ActionBtn.IsEnabled = false;
                        SubtitleText.Text = "Waiting for CoreSweep to finish…";
                        try
                        {
                            await Task.Run(() => InstallerEngine.StopRunningApp(_installedDir));
                            SubtitleText.Text = "Ready to update. Your exclusions and history are kept.";
                        }
                        catch (Exception) { SubtitleText.Text = "Setup will retry closing CoreSweep when you select Update."; }
                        finally { ActionBtn.IsEnabled = true; }
                    };
                InstallPathBox.IsReadOnly = true;
                BrowseBtn.IsEnabled = false;
                DesktopShortcutCheck.IsChecked = File.Exists(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "CoreSweep.lnk"));
                StartMenuShortcutCheck.IsChecked = File.Exists(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "CoreSweep.lnk"));
            }
            if (!InstallerEngine.IsWebView2Available())
            {
                RuntimeBanner.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 31, 17));
                RuntimeBanner.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
                RuntimeBannerText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 211, 77));
                RuntimeBannerText.Text = "Notice: Microsoft Edge WebView2 Runtime was not detected (bundled in Windows 11). Install WebView2 if the UI fails to open.";
            }
            if (!InstallerEngine.HasEmbeddedPayload())
            {
                ActionBtn.IsEnabled = false;
                RuntimeBannerText.Text = "Payload not embedded in this debug binary. Build with ./scripts/build.ps1 -Installer to package CoreSweep-Setup.exe.";
            }
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int capColor = 0x00140E0B;
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref capColor, sizeof(int));
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose CoreSweep Installation Folder",
            InitialDirectory = Directory.Exists(InstallPathBox.Text)
                ? InstallPathBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };
        if (dlg.ShowDialog(this) == true)
        {
            string chosen = dlg.FolderName.TrimEnd('\\');
            if (!chosen.EndsWith("CoreSweep", StringComparison.OrdinalIgnoreCase))
                chosen = Path.Combine(chosen, "CoreSweep");
            InstallPathBox.Text = chosen;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            if (!_uninstallMode && LaunchAfterCheck.IsChecked == true)
            {
                string exe = Path.Combine(_installedDir, "CoreSweep.exe");
                if (File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = _installedDir });
                }
            }
            Close();
            return;
        }

        _busy = true;
        ActionBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;
        ConfigurePanel.Visibility = Visibility.Collapsed;
        UninstallPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;

        double maxBarWidth = Math.Max(460, ProgressPanel.ActualWidth > 44 ? ProgressPanel.ActualWidth - 44 : 482);

        var progress = new Progress<(int Pct, string Status)>(update =>
        {
            ProgressPercentText.Text = $"{update.Pct}%";
            ProgressStatusText.Text = update.Status;

            double targetW = maxBarWidth * Math.Clamp(update.Pct, 0, 100) / 100.0;
            var anim = new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            ProgressFill.BeginAnimation(WidthProperty, anim);
        });

        try
        {
            if (_uninstallMode)
            {
                ProgressHeading.Text = "Uninstalling CoreSweep...";
                var options = new RemovalOptions(RemoveSnapshots.IsChecked == true, RemovePreferences.IsChecked == true,
                    RemoveHistory.IsChecked == true, RemoveDownloads.IsChecked == true);
                await _engine.UninstallAsync(_installedDir, options, progress);
                ProgressPanel.Visibility = Visibility.Collapsed;
                CompletePanel.Visibility = Visibility.Visible;
                CompleteTitle.Text = "CoreSweep Uninstalled";
                CompleteDetail.Text = "CoreSweep was removed. Unchecked data and files in Recovery were preserved. The uninstaller may remain until restart.";
            }
            else
            {
                ProgressHeading.Text = _updateMode ? "Updating CoreSweep..." : "Installing CoreSweep...";
                _installedDir = InstallPathBox.Text.Trim();
                var opts = new InstallOptions(
                    _installedDir,
                    DesktopShortcutCheck.IsChecked == true,
                    StartMenuShortcutCheck.IsChecked == true);
                await _engine.InstallAsync(opts, progress);

                ProgressPanel.Visibility = Visibility.Collapsed;
                CompletePanel.Visibility = Visibility.Visible;
                CompleteTitle.Text = _updateMode ? "Update complete" : "Installation complete";
                CompleteDetail.Text = $"CoreSweep v{InstallerEngine.AppVersion} was installed to {_installedDir}.";
            }

            _finished = true;
            ActionBtn.Style = (Style)FindResource("PrimaryBtn");
            ActionBtn.Content = _uninstallMode ? "Close" : (LaunchAfterCheck.IsChecked == true ? "Finish & Launch" : "Finish");
            ActionBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Setup encountered an error:\n{ex.Message}", "CoreSweep Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            ProgressPanel.Visibility = Visibility.Collapsed;
            ConfigurePanel.Visibility = _uninstallMode ? Visibility.Collapsed : Visibility.Visible;
            UninstallPanel.Visibility = _uninstallMode ? Visibility.Visible : Visibility.Collapsed;
            CancelBtn.IsEnabled = true;
            ActionBtn.IsEnabled = true;
        }
        finally { _busy = false; }
    }
}
