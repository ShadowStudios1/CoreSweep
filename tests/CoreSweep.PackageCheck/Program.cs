using System.Reflection;
using System.Security.Cryptography;
using CoreSweep.Setup;

// Apply the real embedded archive as a standard user, without changing Windows
// registration, launching executables, creating shortcuts or touching an installation.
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
    foreach (string required in new[] { "CoreSweep.exe", "CoreSweep.dll", "CoreSweep.Core.dll", @"wwwroot\index.html" })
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
    Console.WriteLine($"Verified a staged update, all {count} embedded files and the uninstaller.");
}
finally
{
    scratch.Delete(true);
}
