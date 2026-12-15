using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace CoreSweep.App;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private IpcBridge? _bridge;
    private bool _closing, _waiting, _closed, _exitExplicitly;
    private readonly bool _trayAvailable;
    private readonly EventWaitHandle _showRequest = new(false, EventResetMode.AutoReset,
        $@"Local\CoreSweep.Show.{Environment.ProcessId}");
    private readonly EventWaitHandle _exitRequest = new(false, EventResetMode.AutoReset,
        $@"Local\CoreSweep.DesktopStop.{Environment.ProcessId}");

    private readonly bool _scheduleUpdates;
    private readonly string? _testProfile;

    public MainWindow() : this(true) { }

    public MainWindow(bool scheduleUpdates, string? testProfile = null, bool trayAvailable = false)
    {
        _scheduleUpdates = scheduleUpdates;
        _trayAvailable = trayAvailable;
        _testProfile = testProfile;
        Closing += (_, e) =>
        {
            if (_closing) return;
            if (!_exitExplicitly && _trayAvailable && !Core.StartupOptions.Read(AppContext.BaseDirectory).KeepInTray)
                TrayIntegration.Stop();
            if (_bridge?.Busy == true)
            {
                e.Cancel = true;
                if (!_waiting)
                {
                    _waiting = true;
                    _bridge.CloseWhenIdle(() => { _closing = true; Close(); });
                }
            }
        };
        InitializeComponent();
        // A dialog can disable the main HWND. Dispatch the same normal close path for Setup.
        var listener = ThreadPool.RegisterWaitForSingleObject(_exitRequest, (_, _) =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => { if (!_closed) ExitDesktop(); });
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        var show = ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() =>
            {
                if (_closed) return;
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            });
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        Closed += (_, _) =>
        {
            _closed = true;
            listener.Unregister(null);
            show.Unregister(null);
            _showRequest.Dispose();
            _exitRequest.Dispose();
            _bridge?.Dispose();
            WebView.Dispose();
        };
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    internal void ExitDesktop()
    {
        _exitExplicitly = true;
        Close();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int useDark = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

        // COLORREF is 0x00BBGGRR -> #0B0E14 => 0x00140E0B
        int captionColor = 0x00140E0B;
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));

        int textColor = 0x00F7F2ED;
        DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string userDataFolder = Path.Combine(_testProfile ?? Core.Workspace.Local, "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            if (_closed) return;
            await WebView.EnsureCoreWebView2Async(env);
            if (_closed) return;

            var settings = WebView.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
#if DEBUG
            settings.AreDevToolsEnabled = true;
#else
            settings.AreDevToolsEnabled = false;
#endif

            WebView.CoreWebView2.NavigationStarting += (_, args) =>
                args.Cancel = args.Uri != "https://coresweep.local/index.html";
            WebView.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            _bridge = new IpcBridge(WebView.CoreWebView2, Dispatcher, _scheduleUpdates,
                Path.Combine(_testProfile ?? Path.GetDirectoryName(userDataFolder)!, "Snapshots"), _trayAvailable);
            WebView.CoreWebView2.WebMessageReceived += _bridge.OnWebMessageReceived;

            string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (Directory.Exists(wwwroot) && File.Exists(Path.Combine(wwwroot, "index.html")))
            {
                WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "coresweep.local",
                    wwwroot,
                    CoreWebView2HostResourceAccessKind.DenyCors);
                WebView.CoreWebView2.Navigate("https://coresweep.local/index.html");
            }
            else
            {
                throw new FileNotFoundException("The local interface is missing. Run Setup to repair CoreSweep.");
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            WebView.Visibility = Visibility.Collapsed;
            StartupDetails.Text = ex.Message;
            ErrorPanel.Visibility = Visibility.Visible;
        }
    }
}
