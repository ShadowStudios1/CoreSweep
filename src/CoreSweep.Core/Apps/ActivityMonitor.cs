using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CoreSweep.Core.Scanning;
using Microsoft.Win32.SafeHandles;

namespace CoreSweep.Core.Apps;

public sealed record ActivityStat(long Last, int Sessions, long Seconds);
public sealed record MonitorOptions(bool Usage, string? Folder, int Minutes);
public sealed record MonitorState(MonitorOptions Options, bool Running, string? Error, long LastScan,
    Dictionary<string, ActivityStat> Stats, string[] Changes);

public sealed class ActivityMonitor(string folder)
{
    private string StatePath => Path.Combine(folder, "activity.json");
    private string OptionsPath => Path.Combine(folder, "monitor.json");
    private string LockPath => Path.Combine(folder, "observer.pid");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static T? Read<T>(string path)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return default; }
    }

    private int Pid => Read<int>(LockPath);
    public MonitorOptions Options() => Read<MonitorOptions>(OptionsPath) ?? new(true, null, 30);
    private static string StopName(int pid) => $@"Local\CoreSweep.Stop.{pid}";
    public MonitorState State()
    {
        var saved = Read<MonitorState>(StatePath) ?? new(new(true, null, 30), false, null, 0, [], []);
        var options = Options();
        using var handle = EventWaitHandle.TryOpenExisting(StopName(Pid), out var signal) ? signal : null;
        return saved with { Options = options, Running = handle != null };
    }

    public MonitorState Configure(bool usage, string? location, int minutes, bool clear = false, bool startObserver = true)
    {
        if (location != null)
        {
            if (!Path.IsPathFullyQualified(location)) throw new IOException("Choose an absolute local folder.");
            location = Path.GetFullPath(location);
            if (location.StartsWith(@"\\") || !Directory.Exists(location) || location.Length <= 3 ||
                new DriveInfo(location).DriveType != DriveType.Fixed) throw new IOException("Choose a folder on a fixed local drive.");
            FastWin32Scanner.CheckRoot(location);
        }
        int pid = Pid;
        if (EventWaitHandle.TryOpenExisting(StopName(pid), out var stop))
        {
            using (stop) stop.Set();
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.ProcessName == "CoreSweep.Tray")
                {
                    if (!SpinWait.SpinUntil(() => !State().Running, 10000))
                        throw new IOException("The monitor is still stopping. Try again in a moment.");
                }
                else if (!p.WaitForExit(10000)) throw new IOException("The monitor is still stopping. Try again in a moment.");
            }
            catch (ArgumentException) { }
        }
        if (clear) { File.Delete(StatePath); File.Delete(Path.Combine(folder, "catalog.json")); File.Delete(Path.Combine(folder, "journal.json")); }
        var options = new MonitorOptions(usage, location, Math.Clamp(minutes, 5, 1440));
        if (State().Options.Folder != location) File.Delete(Path.Combine(folder, "journal.json"));
        Workspace.Write(OptionsPath, JsonSerializer.Serialize(options, Json));
        if (startObserver) EnsureRunning();
        return State();
    }

    public void EnsureRunning()
    {
        var state = State();
        if (state.Running || (!state.Options.Usage && state.Options.Folder == null)) return;
        if (!string.Equals(Path.GetFileName(Environment.ProcessPath), "CoreSweep.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Start monitoring from the CoreSweep desktop app.");
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--observe")
            { UseShellExecute = false, CreateNoWindow = true });
        for (int i = 0; i < 40 && !State().Running; i++) Thread.Sleep(50);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref Input info);
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Size, Time; }
    private static bool Idle()
    {
        var info = new Input { Size = 8 };
        return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.Time) > 60000;
    }

    // A changed or missing journal checkpoint always requires an enumeration on restart.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle drive, uint code, IntPtr input, int size,
        [Out] byte[] data, int capacity, out int used, IntPtr overlapped);
    private static string? Checkpoint(string root)
    {
        using var drive = CreateFileW(@"\\.\" + root[..2], 0x80000000, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        byte[] data = new byte[128];
        if (drive.IsInvalid || !DeviceIoControl(drive, 0x000900f4, IntPtr.Zero, 0, data, data.Length, out int used, IntPtr.Zero)
            || used < 24) return null;
        return root + "|" + BitConverter.ToUInt64(data) + "|" + BitConverter.ToInt64(data, 16);
    }

    public void Observe(CancellationToken token = default)
    {
        Directory.CreateDirectory(folder);
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopName(Environment.ProcessId));
        using var lease = new FileStream(LockPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var initial = State();
        if (!initial.Options.Usage && initial.Options.Folder == null) return;
        Workspace.Write(LockPath, Environment.ProcessId.ToString());
        using var stopOnExit = token.Register(() => stop.Set());
        using var scan = new ScanService();
        try
        {
            var cancel = ThreadPool.RegisterWaitForSingleObject(stop, (_, _) => scan.CancelActiveScan(), null, Timeout.Infinite, true);
            var ledger = new StorageLedger(Path.Combine(folder, "Snapshots"));
            var state = initial;
            var next = DateTime.UtcNow;
            var apps = new List<InstalledApp>();
            var nextCatalog = DateTime.MinValue;
            int previous = 0;
            bool changed = false;
            int sample = 0;
            string checkpointFile = Path.Combine(folder, "journal.json");
            do
            {
                try
                {
                    bool idle = Idle();
                    if (state.Options.Usage)
                    {
                        if (DateTime.UtcNow >= nextCatalog)
                        {
                            var current = AppCatalog.Read();
                            var installed = current.Select(a => a.Name).ToArray();
                            var prior = Read<string[]>(Path.Combine(folder, "catalog.json"));
                            if (prior != null)
                            {
                                var changes = installed.Except(prior).Select(x => "Added · " + x)
                                    .Concat(prior.Except(installed).Select(x => "Removed · " + x));
                                state = state with { Changes = changes.Concat(state.Changes).Take(50).ToArray() };
                            }
                            Workspace.Write(Path.Combine(folder, "catalog.json"), JsonSerializer.Serialize(installed));
                            apps = current;
                            nextCatalog = DateTime.UtcNow.AddMinutes(5);
                            changed = true;
                        }
                        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
                        if (!idle && pid > 0)
                        {
                            using var p = Process.GetProcessById(pid);
                            using var module = p.MainModule;
                            if (module?.FileName is string exe)
                            {
                                var app = apps.Where(a => AppCatalog.Names.Equals(a.Icon, exe) ||
                                    a.Root.Length > 0 && exe.StartsWith(a.Root + "\\", StringComparison.OrdinalIgnoreCase))
                                    .OrderByDescending(a => a.Root.Length).FirstOrDefault();
                                if (app != null)
                                {
                                    var old = state.Stats.GetValueOrDefault(app.Id) ?? new(0, 0, 0);
                                    state.Stats[app.Id] = new(DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                                        old.Sessions + (pid == previous ? 0 : 1), old.Seconds + 10);
                                    changed = true;
                                }
                            }
                        }
                        previous = idle ? 0 : pid;
                    }
                    if (state.Options.Folder is string path && idle && DateTime.UtcNow >= next)
                    {
                        next = DateTime.UtcNow.AddMinutes(state.Options.Minutes);
                        var checkpoint = Checkpoint(path);
                        if (checkpoint == null || checkpoint != Read<string>(checkpointFile) || scan.CurrentTree != null)
                        {
                            var result = scan.ScanDriveOrFolder(path, "idle", false, refresh: true, saveTo: ledger);
                            if (result.Saved) Workspace.Write(checkpointFile, JsonSerializer.Serialize(checkpoint));
                            state = state with { LastScan = DateTimeOffset.Now.ToUnixTimeMilliseconds(), Error = result.StorageWarning };
                            changed = true;
                        }
                    }
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException) { previous = 0; }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { state = state with { Error = e.Message }; changed = true; }
                if (changed && sample++ % 6 == 0)
                {
                    Workspace.Write(StatePath, JsonSerializer.Serialize(state, Json));
                    changed = false;
                }
            } while (!stop.WaitOne(10000));
            cancel.Unregister(null);
            if (changed) Workspace.Write(StatePath, JsonSerializer.Serialize(state, Json));
        }
        finally
        {
            if (Pid == Environment.ProcessId) File.Delete(LockPath);
        }
    }
}
