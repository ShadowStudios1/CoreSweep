using System.Reflection;
using System.Security.Cryptography;
using CoreSweep.Setup;
using CoreSweep.Core.Scanning;

UninstallerWindowCheck.Verify();
if (args is ["--uninstall-ui-test"]) return;

// Exercise the embedded payload in a disposable directory without modifying an installation.
if (args is not [var assemblyPath, var directory, var setup])
    throw new ArgumentException("Provide the packaged assembly, portable folder and setup executable.");

var assembly = Assembly.LoadFile(Path.GetFullPath(assemblyPath));
using var payload = assembly.GetManifestResourceStream("CoreSweep.Payload.zip") ?? throw new IOException("No ZIP resource.");
var scratch = Directory.CreateTempSubdirectory("CoreSweep-UpdateTest-");
try
{
    string destination = Path.Combine(scratch.FullName, "CoreSweep");
    string assets = Path.Combine(destination, "wwwroot", "assets");
    Directory.CreateDirectory(assets);
    File.WriteAllText(Path.Combine(destination, "CoreSweep.exe"), "previous build");
    File.WriteAllText(Path.Combine(destination, PayloadUpdate.Uninstaller), "previous setup");
    string outdated = Path.Combine(assets, "index-oldEntry.js");
    File.WriteAllText(outdated, "previous interface");
    File.WriteAllText(Path.Combine(destination, "wwwroot", "index.html"), "assets/index-oldEntry.js");
    string unrelated = Path.Combine(destination, "notes.txt");
    File.WriteAllText(unrelated, "keep");

    PayloadUpdate.Apply(payload, destination, setup, _ => { });
    if (File.Exists(outdated) || File.ReadAllText(unrelated) != "keep") throw new IOException("Unsafe file replacement.");
    var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(directory, f), StringComparer.OrdinalIgnoreCase);
    foreach (string required in new[] { "CoreSweep.exe", "CoreSweep.Tray.exe", "CoreSweep.dll", "CoreSweep.Core.dll", @"wwwroot\index.html" })
        if (!files.ContainsKey(required)) throw new IOException("Missing " + required);
    if (!files.Keys.Any(f => Path.GetFileName(f) == "WebView2Loader.dll")) throw new IOException("Missing WebView2 loader.");
    int count = files.Count;
    files.Add(PayloadUpdate.Uninstaller, setup);
    foreach (var file in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
    {
        if (file == unrelated) continue;
        string relative = Path.GetRelativePath(destination, file);
        if (!files.Remove(relative, out var original)) throw new IOException("Unexpected file " + relative);
        using var installed = File.OpenRead(file);
        using var release = File.OpenRead(original);
        if (!SHA256.HashData(installed).SequenceEqual(SHA256.HashData(release)))
            throw new IOException("File mismatch " + relative);
    }
    if (files.Count > 0) throw new IOException("Incomplete setup archive.");
    LaunchManifest.Verify(Path.Combine(destination, "CoreSweep.exe"));
    LaunchManifest.Verify(setup);
    WindowsIconCheck.Verify(destination, setup);
    if (Environment.GetEnvironmentVariable("CORESWEEP_TEST_NTFS") == "1")
    {
        // Only probe the build runner's temporary volume. Stop as soon as the native
        // scanner has opened the device and queried its NTFS layout, before indexing.
        if (!ScanService.IsProcessElevated()) throw new InvalidOperationException("Elevated runner required.");
        string drive = Path.GetPathRoot(scratch.FullName)!;
        bool opened = false;
        try
        {
            new NtfsMftScanner().ScanVolume(drive, "access-check", progress =>
            {
                opened = progress.Engine == "NTFS MFT" && progress.TotalEstimatedRecords > 0;
                throw new OperationCanceledException();
            }, CancellationToken.None);
        }
        catch (OperationCanceledException) when (opened) { }
        if (!opened) throw new IOException("Could not verify direct NTFS access.");
        Console.WriteLine("Verified elevated direct NTFS volume access and layout query.");
    }
    if (Environment.GetEnvironmentVariable("CORESWEEP_TEST_HANDOFF") == "1")
    {
        // Start an isolated copy from the verified archive. This never touches an installed profile.
        File.WriteAllText(Path.Combine(destination, "portable.flag"), "");
        string profile = Directory.CreateDirectory(Path.Combine(destination, "UserData")).FullName;
        File.WriteAllText(Path.Combine(profile, "monitor.json"), """{"usage":false,"folder":null,"minutes":30}""");
        using var app = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(destination, "CoreSweep.exe")) { UseShellExecute = false })!;
        if (!SpinWait.SpinUntil(() => { app.Refresh(); return app.MainWindowHandle != IntPtr.Zero; }, 15000))
            throw new IOException("No desktop window.");
        Thread.Sleep(3000);
        InstallerEngine.StopRunningApp(destination);
        if (!app.HasExited || app.ExitCode != 0) throw new IOException("Desktop handoff failed.");
        File.WriteAllText(Path.Combine(profile, "monitor.json"),
            System.Text.Json.JsonSerializer.Serialize(new { usage = false, folder = profile, minutes = 30 }));
        using var observer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(destination, "CoreSweep.exe"), "--observe") { UseShellExecute = false, CreateNoWindow = true })!;
        if (!SpinWait.SpinUntil(() => File.Exists(Path.Combine(profile,"observer.pid")), 15000))
            throw new IOException("No background monitor.");
        InstallerEngine.StopRunningApp(destination);
        if (!observer.HasExited || observer.ExitCode != 0) throw new IOException("Observer handoff failed.");
        using var nextPackage = assembly.GetManifestResourceStream("CoreSweep.Payload.zip")!;
        PayloadUpdate.Apply(nextPackage, destination, setup, _ => { });
        if (!File.Exists(Path.Combine(profile,"monitor.json"))) throw new IOException("Portable settings lost.");
        using var tray = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(destination, "CoreSweep.Tray.exe")) { UseShellExecute = false })!;
        if (!SpinWait.SpinUntil(() => File.Exists(Path.Combine(profile, "observer.pid")) || tray.HasExited, 15000) || tray.HasExited)
            throw new IOException("The notification-area app did not start its background monitor.");
        InstallerEngine.StopRunningApp(destination);
        if (!tray.HasExited || tray.ExitCode != 0) throw new IOException("Setup could not close the notification-area app.");
        Console.WriteLine("Verified the notification-area app starts the monitor and exits for Setup.");
        Console.WriteLine("Setup closed the packaged desktop window and monitor, then replaced the application files.");
    }
    Console.WriteLine($"Verified a staged update, all {count} embedded files and the uninstaller.");
}
finally
{
    // WebView2's separate browser can still be releasing its lock on the isolated test profile.
    for (int retry = 0; ; retry++)
    {
        try { scratch.Delete(true); break; }
        catch (IOException) when (retry < 50) { Thread.Sleep(200); }
    }
}
