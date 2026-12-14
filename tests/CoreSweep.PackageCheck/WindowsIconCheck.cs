using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CoreSweep.Setup;

internal static class WindowsIconCheck
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDefExtractIconW(string path, int index, uint flags, out IntPtr icon, IntPtr small, uint size);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    internal static void Verify(string installDir, string setup)
    {
        string app = Path.Combine(installDir, "CoreSweep.exe");
        string icon = Path.Combine(installDir, InstallerEngine.WindowsIconFile);
        if (!File.Exists(icon)) throw new IOException("Windows shortcut icon is missing from the installer.");

        foreach (uint size in new uint[] { 16, 32, 48, 256 })
        {
            byte[] expected = ReadPixels(icon, size);
            if (!ReadPixels(app, size).SequenceEqual(expected) || !ReadPixels(setup, size).SequenceEqual(expected))
                throw new IOException($"Embedded and shortcut icons differ at {size} pixels.");
        }

        string path = Path.Combine(Path.GetDirectoryName(installDir)!, "CoreSweep icon test.lnk");
        InstallerEngine.CreateShortcut(path, app, installDir, "CoreSweep", icon);
        // Read the actual .lnk written by Setup, without using Windows' icon cache.
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError:true)!)!;
        try
        {
            var shortcut = ((dynamic)shell).CreateShortcut(path);
            try
            {
                string target = shortcut.TargetPath;
                string iconLocation = shortcut.IconLocation;
                if (!string.Equals(target, app, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(iconLocation, icon + ",0", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Windows shortcut does not use its dedicated icon file.");
            }
            finally { Marshal.ReleaseComObject((object)shortcut); }
        }
        finally { Marshal.ReleaseComObject(shell); }
        Console.WriteLine("Verified Windows executable icons from 16 to 256 pixels and the installed shortcut icon path.");
    }

    private static byte[] ReadPixels(string path, uint size)
    {
        int result = SHDefExtractIconW(path, 0, 0, out var icon, IntPtr.Zero, size);
        try
        {
            if (result != 0 || icon == IntPtr.Zero) throw new IOException("No Windows icon in " + Path.GetFileName(path));
            var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (source.PixelWidth != size || source.PixelHeight != size) throw new IOException("Wrong Windows icon size.");
            var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = (int)size * 4;
            var pixels = new byte[stride * (int)size];
            bitmap.CopyPixels(pixels, stride, 0);
            return pixels;
        }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }
}
