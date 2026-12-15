using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CoreSweep.Core.Updates;
using CoreSweep.Setup;

namespace CoreSweep.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("CoreSweep-UpdateTests-");
    private readonly Server _server = new();
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _activity = new(1, 1);
    private readonly List<string> _opened = [];
    private bool _saved;

    public UpdateTests() => _client = new HttpClient(_server);
    public void Dispose()
    {
        _client.Dispose();
        _activity.Dispose();
        _dir.Delete(true);
    }

    private UpdateService Service(bool enabled = true, Action<string>? launch = null) =>
        new(_client, new Version(2, 1, 0, 0), _dir.FullName, _activity, enabled, value => _saved = value,
            launch ?? _opened.Add);

    // The build's Setup assembly provides real PE version resources. Never execute it.
    private sealed class Server : HttpMessageHandler
    {
        public string Tag = "v" + InstallerEngine.AppVersion;
        public bool Preview;
        public bool Draft;
        public bool Offline;
        public int Checks;
        public int Downloads;
        public string? Url;
        public string? Redirect;
        public byte[] Bytes = File.ReadAllBytes(typeof(InstallerEngine).Assembly.Location);
        public string? Digest;
        public long? Size;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsoluteUri == GitHubUpdates.Latest)
            {
                Interlocked.Increment(ref Checks);
                if (Offline) throw new HttpRequestException();
                var asset = new
                {
                    name = GitHubUpdates.Installer, state = "uploaded", size = Size ?? Bytes.Length,
                    browser_download_url = Url ?? GitHubUpdates.Releases + Tag + "/" + GitHubUpdates.Installer,
                    digest = Digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(Bytes))
                };
                var json = JsonSerializer.Serialize(new { draft = Draft, prerelease = Preview, tag_name = Tag, assets = new[] { asset } });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }
            Downloads++;
            if (Redirect != null && request.RequestUri.Host == "github.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri(Redirect);
                return Task.FromResult(redirect);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) });
        }
    }

    [Fact]
    public async Task BackgroundDownloadWaitsForRestartAndVerifiesAgain()
    {
        _server.Redirect = "https://release-assets.githubusercontent.com/example";
        using var service = Service();
        await _activity.WaitAsync();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += s => { if (s.Phase == "waiting") waiting.TrySetResult(); };
        await service.CheckAsync(automatic: true);
        Assert.Equal("ready", service.Status.Phase);
        Assert.Empty(_opened);
        Assert.True(service.HasPendingInstaller);
        var check = service.InstallLatestAsync();
        await Task.WhenAny(waiting.Task, check).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("waiting", service.Status.Phase);
        await service.CheckAsync();
        Assert.Empty(_opened);
        Assert.Equal(2, _server.Checks);
        _activity.Release();
        Assert.True(await check);
        Assert.Equal("opened", service.Status.Phase);
        Assert.Equal(_server.Bytes, File.ReadAllBytes(Assert.Single(_opened)));
        await service.CheckAsync(true);
        Assert.Single(_opened);
        await service.CheckAsync();
        Assert.Equal(2, _opened.Count);
        Assert.Equal(2, _server.Downloads); // GitHub and its CDN, then cache
        File.WriteAllText(_opened[0], "changed");
        await service.CheckAsync();
        Assert.Equal(4, _server.Downloads);
        Assert.Equal(_server.Bytes, File.ReadAllBytes(_opened[0]));
    }

    [Fact]
    public async Task VerifyPublishedSetupWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("CORESWEEP_TEST_RELEASE") is not { Length: > 0 } version) return;
        using var client = GitHubUpdates.CreateClient();
        using var service = new UpdateService(client, new Version(2, 1, 0), _dir.FullName, _activity,
            true, _ => { }, _opened.Add);
        // Exercise the real API, redirect, checksum and PE metadata without running Setup.
        Assert.True(await service.InstallLatestAsync(), service.Status.Message);
        Assert.Equal(version, service.Status.Version);
        Assert.Single(_opened);
    }

    [Fact]
    public async Task StartupJumpsDirectlyFromOldVersionWithoutCachedSetup()
    {
        using var service = Service();
        Assert.False(service.HasPendingInstaller);
        Assert.True(await service.InstallLatestAsync());
        Assert.Equal(1, _server.Checks);
        Assert.Equal(1, _server.Downloads);
        Assert.Equal(InstallerEngine.AppVersion, service.Status.Version);
        Assert.Equal(_server.Bytes, File.ReadAllBytes(Assert.Single(_opened)));
    }

    [Fact]
    public async Task StartupReplacesObsoleteCacheAndHonorsOptOut()
    {
        string path = Path.Combine(_dir.FullName, GitHubUpdates.Installer);
        File.WriteAllText(path, "obsolete setup");
        using var service = Service(false);
        Assert.False(await service.InstallLatestAsync());
        Assert.Equal(0, _server.Checks);
        service.SetEnabled(true);
        _server.Offline = true;
        Assert.False(await service.InstallLatestAsync());
        Assert.Empty(_opened);
        _server.Offline = false;
        Assert.True(await service.InstallLatestAsync());
        Assert.Equal(_server.Bytes, File.ReadAllBytes(Assert.Single(_opened)));
    }

    [Fact]
    public async Task LaterCancelsStartupAndLeavesBackgroundDownloadAlone()
    {
        using var service = Service();
        using var lease = new FileStream(Path.Combine(_dir.FullName, "download.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var launch = service.InstallLatestAsync();
        service.Dispose();
        Assert.False(await launch.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Empty(_opened);
        Assert.Equal(0, _server.Downloads);
    }

    [Fact]
    public async Task StartupUsesDownloadAlreadyInProgressInTray()
    {
        using var service = Service();
        Task<bool> launch;
        using (var lease = new FileStream(Path.Combine(_dir.FullName, "download.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
        {
            launch = service.InstallLatestAsync();
            Assert.False(launch.IsCompleted);
            File.WriteAllBytes(Path.Combine(_dir.FullName, GitHubUpdates.Installer), _server.Bytes);
        }
        Assert.True(await launch.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, _server.Downloads);
        Assert.Single(_opened);
    }

    [Theory]
    [InlineData("v2.1.0", false, false)]
    [InlineData("v2.0.10", false, false)]
    [InlineData("v2.1.2", true, false)]
    [InlineData("v2.1.2", false, true)]
    public async Task SkipsNonUpdates(string tag, bool preview, bool draft)
    {
        _server.Tag = tag;
        _server.Preview = preview;
        _server.Draft = draft;
        using var service = Service();
        await service.CheckAsync();
        Assert.Equal("current", service.Status.Phase);
        Assert.Equal(0, _server.Downloads);
        Assert.Empty(_opened);
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("oversize")]
    [InlineData("tag")]
    [InlineData("wrong-version")]
    [InlineData("asset")]
    [InlineData("redirect")]
    [InlineData("offline")]
    public async Task InvalidDownloadsNeverLaunch(string bad)
    {
        switch (bad)
        {
            case "digest": _server.Digest = "sha256:" + new string('0', 64); break;
            case "missing": _server.Digest = ""; break;
            case "truncated": _server.Size = _server.Bytes.Length + 1; break;
            case "oversize": _server.Size = long.MaxValue; break;
            case "tag": _server.Tag = "v2.1.3-beta"; break;
            case "wrong-version": _server.Tag = "v99.0.0"; break;
            case "asset": _server.Url = "https://github.com/Someone/Other/setup.exe"; break;
            case "redirect": _server.Redirect = "https://release-assets.githubusercontent.com.example.org/"; break;
            case "offline": _server.Offline = true; break;
        }
        using var service = Service();
        await service.CheckAsync();
        Assert.Equal("error", service.Status.Phase);
        Assert.Empty(_opened);
        Assert.Empty(_dir.GetFiles());
    }

    [Fact]
    public async Task DisableCancelsPendingLaunchAndManualCheckStillWorks()
    {
        using var service = Service();
        service.Changed += s => { if (s.Phase == "downloading" && s.Enabled) service.SetEnabled(false); };
        await service.CheckAsync(true);
        Assert.False(service.Status.Enabled);
        Assert.False(_saved);
        Assert.Empty(_opened);
        await service.CheckAsync(true);
        Assert.Equal(1, _server.Checks);
        await service.CheckAsync();
        Assert.Single(_opened);
        service.SetEnabled(true);
        Assert.True(_saved);
    }

    [Fact]
    public async Task OnlySuccessfulSetupLaunchRequestsShutdown()
    {
        int closed = 0;
        using var declined = Service(launch: _ => throw new System.ComponentModel.Win32Exception(1223));
        declined.InstallerStarted += () => closed++;
        await declined.CheckAsync();
        Assert.Equal(0, closed);
        using var accepted = Service();
        accepted.InstallerStarted += () => closed++;
        await accepted.CheckAsync();
        Assert.Single(_opened);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task ScheduledCheckRepeatsUntilClosed()
    {
        _server.Tag = "v2.1.0";
        using var service = Service();
        service.Changed += status => { if (status.Phase == "current" && _server.Checks == 2) service.Dispose(); };
        await service.ScheduleAsync(TimeSpan.Zero, TimeSpan.FromMilliseconds(15)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, _server.Checks);
    }
}
