using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using CoreSweep.Core;
using CoreSweep.Core.Apps;
using CoreSweep.Core.Updates;

namespace CoreSweep.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var instance = new Mutex(true, @"Local\CoreSweep.Tray." + identity.User!.Value, out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        using var tray = new TrayContext();
        Application.Run(tray);
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private readonly CancellationTokenSource _stop = new();
    private readonly EventWaitHandle _exit = new(false, EventResetMode.ManualReset, $@"Local\CoreSweep.TrayStop.{Environment.ProcessId}");
    private readonly UpdateService _updates = new(new SemaphoreSlim(1, 1));
    private readonly ActivityMonitor _monitor = new(Workspace.Local);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1500 };
    private readonly Icon _icon;
    private readonly NotifyIcon _notification;
    private readonly ContextMenuStrip _menu = new();
    private Task? _observer;
    private bool _quitting, _disposed;

    internal TrayContext()
    {
        _icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();
        _menu.Items.Add("Open CoreSweep", null, (_, _) => Open());
        _menu.Items.Add("Quit CoreSweep", null, (_, _) => Quit());
        _notification = new NotifyIcon { Icon = _icon, Text = "CoreSweep", ContextMenuStrip = _menu, Visible = true };
        _notification.DoubleClick += (_, _) => Open();
        _ = Task.Run(_updates.RunAsync);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        if (_exit.WaitOne(0)) { Quit(closeDesktop:false); return; }
        _updates.SyncPreference();
        if (_observer is { IsCompleted: false }) return;
        var options = _monitor.Options();
        if (!options.Usage && options.Folder == null) return;
        _observer = Task.Run(() =>
        {
            try { _monitor.Observe(_stop.Token); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
    }

    private static void Open()
    {
        bool found = false;
        foreach (var process in Process.GetProcessesByName("CoreSweep"))
        using (process)
        {
            try
            {
                if (!EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.Show.{process.Id}", out var show)) continue;
                using (show) show.Set();
                found = true;
            }
            catch (UnauthorizedAccessException) { }
        }
        if (found) return;
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "CoreSweep.exe");
            using var process = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e) when (e is Win32Exception or IOException)
        { MessageBox.Show("CoreSweep couldn’t open. Try opening it from the Start menu.", "CoreSweep"); }
    }

    private void Quit(bool closeDesktop = true)
    {
        if (_quitting || _disposed) return;
        _quitting = true;
        _timer.Stop();
        _notification.Visible = false;
        _updates.Dispose();
        _stop.Cancel();
        try { _observer?.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
        if (closeDesktop)
        {
            foreach (var process in Process.GetProcessesByName("CoreSweep"))
            using (process)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.DesktopStop.{process.Id}", out var exit))
                        using (exit) exit.Set();
                }
                catch (UnauthorizedAccessException) { }
            }
        }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _updates.Dispose();
            _stop.Cancel();
            _timer.Dispose();
            _notification.Dispose();
            _menu.Dispose();
            _icon.Dispose();
            _exit.Dispose();
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
