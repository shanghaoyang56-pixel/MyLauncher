using System.Windows.Media.Imaging;

namespace Launcher.App.Services;

/// <summary>
/// 自定义背景图。选图时缩到最长边 2560 存一份；显示时再按窗口的实际像素解码，
/// 所以不管原图多大，背景只占“窗口宽 × 高 × 4 字节”左右（960×600 约 2.2 MB）。
/// </summary>
public static class Wallpapers
{
    private const int MaxStored = 2560;

    public static string? Resolve(string dataDirectory, string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return null;
        var path = LaunchService.Expand(setting)!;
        if (!Path.IsPathRooted(path)) path = Path.Combine(dataDirectory, path);
        return File.Exists(path) ? path : null;
    }

    public static BitmapSource? Load(string path, int width, int height)
    {
        try
        {
            int w, h;
            using (var fs = File.OpenRead(path))
            {
                var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                (w, h) = (frame.PixelWidth, frame.PixelHeight);
            }
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            // 铺满窗口：较短的方向刚好等于窗口；原图更小就不放大
            if ((double)w / h > (double)width / height) b.DecodePixelHeight = Math.Min(h, height);
            else b.DecodePixelWidth = Math.Min(w, width);
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception ex) when (IsBadImage(ex)) { return null; }
    }

    /// <summary>导入一张图片，返回写进配置的相对路径。旧的导入图片会删掉。</summary>
    public static string Import(string dataDirectory, string source, string prefix = "background", int size = MaxStored)
    {
        var image = Load(source, size, size * 10 / 16) ?? throw new IOException("这个文件不是能识别的图片");
        var dir = Path.Combine(dataDirectory, "wallpapers");
        Directory.CreateDirectory(dir);
        var name = $"{prefix}-{DateTime.Now:yyyyMMddHHmmss}.jpg";
        var jpg = new JpegBitmapEncoder { QualityLevel = 90 };
        jpg.Frames.Add(BitmapFrame.Create(image));
        using (var fs = File.Create(Path.Combine(dir, name))) jpg.Save(fs);
        foreach (var old in Directory.EnumerateFiles(dir, prefix + "-*.jpg"))
            if (Path.GetFileName(old) != name)
                try { File.Delete(old); } catch (IOException) { }
        return "wallpapers/" + name;
    }

    private static bool IsBadImage(Exception ex) => ex is IOException or NotSupportedException or FileFormatException or
        ArgumentException or OverflowException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException;
}
