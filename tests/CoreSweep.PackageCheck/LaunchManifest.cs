using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Xml.Linq;

internal static class LaunchManifest
{
    // Load the final PE as a resource file. Never execute installer code to read its manifest.
    private const uint LoadLibraryAsDatafile = 0x02;
    private const int RtManifest = 24;
    private const int ApplicationManifestId = 1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint FindResourceW(nint module, nint name, nint type);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(nint module, nint resource);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LoadResource(nint module, nint resource);
    [DllImport("kernel32.dll")]
    private static extern nint LockResource(nint resource);
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(nint module);

    public static void Verify(string path)
    {
        nint module = LoadLibraryExW(Path.GetFullPath(path), 0, LoadLibraryAsDatafile);
        if (module == 0) throw new Win32Exception();
        try
        {
            nint manifest = FindResourceW(module, ApplicationManifestId, RtManifest);
            if (manifest == 0) throw new Win32Exception();
            int length = checked((int)SizeofResource(module, manifest));
            nint resource = LoadResource(module, manifest);
            if (resource == 0) throw new Win32Exception();
            nint address = LockResource(resource);
            if (address == 0 || length == 0) throw new InvalidDataException($"Missing manifest in {path}");
            var bytes = new byte[length];
            Marshal.Copy(address, bytes, 0, length);
            var document = XDocument.Load(new MemoryStream(bytes));
            XNamespace ns = "urn:schemas-microsoft-com:asm.v3";
            var execution = document.Descendants(ns + "requestedExecutionLevel").Single();
            if ((string?)execution.Attribute("level") != "requireAdministrator" ||
                (string?)execution.Attribute("uiAccess") != "false")
                throw new InvalidDataException($"Incorrect Windows elevation policy in {path}.");
            Console.WriteLine($"Verified {Path.GetFileName(path)} requires administrator access.");
        }
        finally { FreeLibrary(module); }
    }
}
