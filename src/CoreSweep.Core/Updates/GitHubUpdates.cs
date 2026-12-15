using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace CoreSweep.Core.Updates;

internal sealed record SetupRelease(Version Version, Uri Url, long Size, string Digest);

internal sealed class GitHubUpdates(HttpClient client)
{
    internal const string Latest = "https://api.github.com/repos/ShadowStudios1/CoreSweep/releases/latest";
    internal const string Releases = "https://github.com/ShadowStudios1/CoreSweep/releases/download/";
    internal const string Installer = "CoreSweep-Setup.exe";

    internal static HttpClient CreateClient()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 1024 * 1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CoreSweep-Updater");
        return http;
    }

    internal async Task<SetupRelease?> LatestAsync(Version current, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.CacheControl = new() { NoCache = true };
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("GitHub release check failed.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString();
        if (tag is not { Length: > 1 } || tag[0] != 'v' || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != "v" + version)
            throw new InvalidDataException("Unrecognized stable release tag.");
        if (version <= current) return null;

        var asset = release.GetProperty("assets").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == Installer);
        var url = $"{Releases}{tag}/{Installer}";
        var digest = asset.GetProperty("digest").GetString();
        long size = asset.GetProperty("size").GetInt64();
        if (asset.GetProperty("state").GetString() != "uploaded" ||
            asset.GetProperty("browser_download_url").GetString() != url ||
            size is <= 0 or > 512L * 1024 * 1024 ||
            digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !digest.Skip(7).All(char.IsAsciiHexDigit))
            throw new InvalidDataException("The release has no verifiable installer.");
        return new(version, new Uri(url), size, digest[7..]);
    }

    private async Task<HttpResponseMessage> GetAssetAsync(Uri url, CancellationToken ct)
    {
        var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.OK) return response;
        using (response)
        {
            // Follow only GitHub's release CDN redirect. Never take a host from the UI or release notes.
            var next = response.Headers.Location;
            if (response.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect)
                || next is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" }
                || next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new HttpRequestException("Unexpected download response.");
            return await client.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, ct);
        }
    }

    internal async Task DownloadAsync(SetupRelease release, string path, Action<int> progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        var token = timeout.Token;
        using var response = await GetAssetAsync(release.Url, token);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("Unexpected installer response.");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] buffer = new byte[65536];
        long count = 0;
        int previous = -1;
        int n;
        while ((n = await source.ReadAsync(buffer, token)) > 0)
        {
            count += n;
            if (count > release.Size) throw new InvalidDataException("Installer too large.");
            await output.WriteAsync(buffer.AsMemory(0, n), token);
            int percent = (int)(count * 100 / release.Size);
            if (previous != percent) progress(previous = percent);
        }
        if (count != release.Size) throw new InvalidDataException("Incomplete download.");
    }

    internal static async Task VerifyAsync(FileStream file, SetupRelease release, CancellationToken ct)
    {
        if (file.Length != release.Size ||
            !Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer checksum mismatch.");
        var info = FileVersionInfo.GetVersionInfo(file.Name);
        if (info.ProductName != "CoreSweep Setup" || info.CompanyName != "Shadow Studios" ||
            info.OriginalFilename != "CoreSweep-Setup.dll" || info.FileVersion != release.Version + ".0")
            throw new InvalidDataException("Installer identity or version mismatch.");
    }
}
