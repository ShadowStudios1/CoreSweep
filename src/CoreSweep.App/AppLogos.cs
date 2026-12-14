using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace CoreSweep.App;

// Only resolve IDs from native inventories. Never execute a registered command or load a remote image.
internal static class AppLogos
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, out nint large, nint small, uint count);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    internal static Dictionary<string,string> Read(string[] ids, Func<string,(string Path,int Index)?> resolve)
    {
        var result = new Dictionary<string,string>();
        foreach (var id in ids.Distinct().Take(32))
        {
            if (resolve(id) is not { } item || string.IsNullOrEmpty(item.Path)) continue;
            nint icon = 0;
            try
            {
                if (Path.GetExtension(item.Path).ToLowerInvariant() is not (".ico" or ".dll" or ".exe")
                    || new DriveInfo(item.Path).DriveType != DriveType.Fixed) continue;
                for (string? p = item.Path; p != null; p = Path.GetDirectoryName(p))
                    if ((File.GetAttributes(p) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        throw new IOException("Linked or offline image.");
                if (ExtractIconExW(item.Path, item.Index, out icon, 0, 1) != 1 || icon == 0) continue;
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32,32));
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var data = new MemoryStream();
                png.Save(data);
                result[id] = "data:image/png;base64," + Convert.ToBase64String(data.ToArray());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or COMException or InvalidOperationException or FormatException) { }
            finally { if (icon != 0) DestroyIcon(icon); }
        }
        return result;
    }
}
