namespace CoreSweep.Core;

public static class Workspace
{
    public static bool Portable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    public static string Local { get; } = Portable ? Path.Combine(AppContext.BaseDirectory, "UserData") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoreSweep");
    public static string Roaming { get; } = Portable ? Local :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoreSweep");

    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, text); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}
