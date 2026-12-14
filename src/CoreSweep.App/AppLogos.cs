using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CoreSweep.App;

// Only resolve IDs from native inventories. Never execute a registered command or load a remote image.
internal static class AppLogos
{
    private const int IconPixels = 96;
    private const int CacheCapacity = 192;
    private static readonly Dictionary<(string Path, int Index, long Written, long Bytes), string> Cache = new();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDefExtractIconW(string file, int index, uint flags, out nint large, nint small, uint size);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    internal static Dictionary<string, string> Read(string[] ids, Func<string, IEnumerable<(string Path, int Index)>> resolve)
    {
        var result = new Dictionary<string, string>();
        foreach (var id in ids.Take(32).Distinct())
        {
            foreach (var (path, index) in resolve(id).Distinct().Take(28))
            {
                var image = ReadIcon(path, index);
                if (image == null) continue;
                result[id] = image;
                break;
            }
        }
        return result;
    }

    private static string? ReadIcon(string path, int index)
    {
        nint icon = 0;
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".ico" or ".dll" or ".exe" or ".png") ||
                !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed || !File.Exists(path))
                return null;
            for (string? part = path; part != null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    return null;

            var file = new FileInfo(path);
            var key = (path, index, file.LastWriteTimeUtc.Ticks, file.Length);
            if (Cache.TryGetValue(key, out var saved)) return saved;
            BitmapSource bitmap;
            if (extension == ".png")
            {
                if (file.Length > 4 * 1024 * 1024) return null;
                using var stream = file.OpenRead();
                var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnLoad).Frames[0];
                int edge = Math.Max(frame.PixelWidth, frame.PixelHeight);
                if (edge is <= 0 or > 1024) return null;
                bitmap = edge <= IconPixels ? frame : new TransformedBitmap(frame,
                    new ScaleTransform((double)IconPixels / edge, (double)IconPixels / edge));
                saved = Encode(bitmap);
            }
            else
            {
                if (SHDefExtractIconW(path, index, 0, out icon, 0, IconPixels) != 0 || icon == 0) return null;
                bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                saved = Encode(bitmap);
            }
            if (Cache.Count >= CacheCapacity) Cache.Remove(Cache.Keys.First());
            return Cache[key] = saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or COMException or InvalidOperationException or FormatException)
        { return null; }
        finally { if (icon != 0) DestroyIcon(icon); }
    }

    private static string Encode(BitmapSource bitmap)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var data = new MemoryStream();
        png.Save(data);
        return "data:image/png;base64," + Convert.ToBase64String(data.ToArray());
    }
}
