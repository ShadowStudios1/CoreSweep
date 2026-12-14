using System.ComponentModel;
using System.Diagnostics;
using CoreSweep.Core.Scanning;
using Microsoft.Win32;

namespace CoreSweep.Core.Updates;

public sealed record UpdateStatus(string Phase, bool Enabled, long? CheckedAt = null, string? Version = null,
    int Percent = 0, string? Message = null);

public sealed class UpdateService : IDisposable
{
    private const string Preferences = @"Software\Shadow Studios\CoreSweep";
    private static readonly HttpClient Http = GitHubUpdates.CreateClient();
    private readonly GitHubUpdates _source;
    private readonly Version _current;
    private readonly string _cache;
    private readonly SemaphoreSlim _activity;
    private readonly Action<string> _launch;
    private readonly Action<bool> _save;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private CancellationTokenSource? _active;
    private Version? _offered;
    private UpdateStatus _status;
    public UpdateStatus Status { get { lock (_sync) return _status; } }
    public event Action<UpdateStatus>? Changed;
    public event Action? InstallerStarted;

    public UpdateService(SemaphoreSlim activity) : this(Http, typeof(UpdateService).Assembly.GetName().Version!,
        Path.Combine(Environment.GetFolderPath(ScanService.IsProcessElevated()
            ? Environment.SpecialFolder.ProgramFiles : Environment.SpecialFolder.LocalApplicationData),
            "CoreSweep Updates"), activity, ReadPreference(), SavePreference, Launch) { }

    internal UpdateService(HttpClient client, Version current, string cache, SemaphoreSlim activity, bool enabled,
        Action<bool> save, Action<string> launch)
    {
        _source = new(client);
        _current = new(current.Major, current.Minor, current.Build);
        _cache = cache;
        _activity = activity;
        _save = save;
        _launch = launch;
        _status = new("idle", enabled);
    }

    private static bool ReadPreference()
    {
        try
        {
            if (Workspace.Portable) return File.Exists(Path.Combine(Workspace.Local, "updates.enabled"));
            using var key = Registry.CurrentUser.OpenSubKey(Preferences);
            return key?.GetValue("AutomaticUpdates") is not 0;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { return false; }
    }

    private static void SavePreference(bool enabled)
    {
        if (Workspace.Portable)
        {
            string path = Path.Combine(Workspace.Local, "updates.enabled");
            if (enabled) Workspace.Write(path, "yes");
            else File.Delete(path);
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(Preferences);
        key.SetValue("AutomaticUpdates", enabled ? 1 : 0, RegistryValueKind.DWord);
    }

    private static void Launch(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)!
        }) ?? throw new IOException("Could not open Setup.");
    }

    public UpdateStatus SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            _save(enabled);
            _status = _status with { Enabled = enabled };
            if (!enabled) _active?.Cancel();
            Changed?.Invoke(_status);
            return _status;
        }
    }

    private void Report(string phase, Version? version = null, int percent = 0, string? message = null,
        bool checkedNow = false)
    {
        lock (_sync)
        {
            var time = checkedNow ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : _status.CheckedAt;
            _status = new(phase, _status.Enabled, time, version?.ToString(), percent, message);
            Changed?.Invoke(_status);
        }
    }

    public Task RunAsync() => ScheduleAsync(TimeSpan.FromSeconds(30), TimeSpan.FromHours(6));

    internal async Task ScheduleAsync(TimeSpan initial, TimeSpan interval)
    {
        try
        {
            await Task.Delay(initial, _stop.Token);
            while (!_stop.IsCancellationRequested)
            {
                await CheckAsync(automatic: true);
                await Task.Delay(interval, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private static void CheckPath(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked update directory.");
    }

    private static async Task<FileStream> OpenVerifiedAsync(string path, SetupRelease release, CancellationToken ct)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked installer.");
        var file = File.OpenRead(path);
        try
        {
            await GitHubUpdates.VerifyAsync(file, release, ct);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private async Task<FileStream> PrepareAsync(string path, SetupRelease release, CancellationToken ct)
    {
        if (File.Exists(path))
        {
            Report("verifying", release.Version);
            try { return await OpenVerifiedAsync(path, release, ct); }
            catch (InvalidDataException) { File.Delete(path); }
        }

        string partial = path + ".part";
        File.Delete(partial);
        try
        {
            await _source.DownloadAsync(release, partial, p => Report("downloading", release.Version, p), ct);
            Report("verifying", release.Version);
            using (await OpenVerifiedAsync(partial, release, ct)) { }
            File.Move(partial, path);
            // Keep the verified executable read-locked through ShellExecute, including any UAC prompt.
            return await OpenVerifiedAsync(path, release, ct);
        }
        finally { File.Delete(partial); }
    }

    public async Task CheckAsync(bool automatic = false)
    {
        CancellationTokenSource operation;
        lock (_sync)
        {
            if (_stop.IsCancellationRequested || _active != null || automatic && !_status.Enabled) return;
            _active = operation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        }
        var ct = operation.Token;
        Version? available = null;
        try
        {
            Report("checking");
            var release = await _source.LatestAsync(_current, ct);
            if (release == null)
            {
                Report("current", checkedNow: true);
                return;
            }
            available = release.Version;
            if (automatic && _offered == available)
            {
                Report("available", available, checkedNow: true);
                return;
            }

            Report("downloading", available, checkedNow: true);
            CheckPath(_cache);
            Directory.CreateDirectory(_cache);
            CheckPath(_cache);
            // Serialize downloads across windows. Only one verified setup is cached for retries.
            using var lease = new FileStream(Path.Combine(_cache, "download.lock"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            var path = Path.Combine(_cache, GitHubUpdates.Installer);
            using var file = await PrepareAsync(path, release, ct);
            Report("waiting", available);
            await _activity.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                _offered = available;
                Report("opening", available);
                _launch(path);
                Report("opened", available);
                InstallerStarted?.Invoke();
            }
            finally { _activity.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Report("idle"); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { Report("available", available); }
        catch (Exception e)
        {
            var message = e switch
            {
                HttpRequestException or OperationCanceledException => "GitHub is unavailable or the request timed out. Try again later.",
                IOException or UnauthorizedAccessException => "Unable to save or open Setup. Check disk space and close any other updater.",
                Win32Exception => "Windows could not open Setup. Check your permissions and try again.",
                _ => "The release or installer failed verification. Setup was not opened."
            };
            Report("error", available, message: message);
        }
        finally
        {
            lock (_sync) { _active = null; operation.Dispose(); }
        }
    }

    public void Dispose() => _stop.Cancel();
}
