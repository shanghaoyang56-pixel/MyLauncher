using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Launcher.App.Interop;

namespace Launcher.App.Services;

/// <summary>
/// 给每个条目准备一张真实图标，统一缩到 128px 以内存成 PNG，放在 %APPDATA%\MyLauncher\cache\icons\。
/// - 程序 / 快捷方式 / 文件 / 文件夹：从系统取高清图标（exe 取 256px，取不到退回 48px）
/// - 网址：下载网站图标（apple-touch-icon 优先，最后 /favicon.ico）
/// - 条目自己写了 icon：用那张图（本机路径或 https 网址）
/// 拿不到时返回 null，界面显示首字。后台线程和网络组件只在需要时才创建。
/// </summary>
public sealed class IconService : IDisposable
{
    private static readonly TimeSpan RetryFailedAfter = TimeSpan.FromDays(3);
    private const int MaxIconBytes = 1024 * 1024;
    private const int MaxHtmlBytes = 512 * 1024;
    private const int StoredSize = 128;

    private readonly string _iconDir;
    private readonly string _iconsSourceDir;
    private readonly ConcurrentDictionary<string, byte> _inFlight = new();
    private readonly Queue<Action> _shellQueue = new();
    private bool _shellRunning;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _downloads = new(4);
    private HttpClient? _client;
    private HttpClient _http => _client ??= CreateClient();

    /// <summary>某个条目的图标准备好了（条目 id）。在后台线程触发。</summary>
    public event Action<string>? IconReady;

    public IconService(string dataDirectory)
    {
        _iconDir = Path.Combine(dataDirectory, "cache", "icons");
        _iconsSourceDir = Path.Combine(dataDirectory, "icons");
        Directory.CreateDirectory(_iconDir);
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromSeconds(8) };
        // 很多网站对没有浏览器标识的请求不返回正常页面
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/html,image/*;q=0.9,*/*;q=0.8");
        return http;
    }

    /// <summary>Shell 图标接口要求 STA 线程；队列空了线程就退出，不常驻。</summary>
    private void OnShellThread(Action work)
    {
        lock (_shellQueue)
        {
            _shellQueue.Enqueue(work);
            if (_shellRunning) return;
            _shellRunning = true;
        }
        var t = new Thread(() =>
        {
            while (true)
            {
                Action next;
                lock (_shellQueue)
                {
                    if (_shellQueue.Count == 0) { _shellRunning = false; return; }
                    next = _shellQueue.Dequeue();
                }
                try { next(); } catch { /* 单个图标失败不影响别的 */ }
            }
        }) { IsBackground = true, Name = "MyLauncher.ShellIcons" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>图标文件的路径，以及它是不是铺满整块的大图标。没缓存返回 null，并在后台准备。</summary>
    public (string Path, bool Full)? GetOrQueue(Item item)
    {
        var key = CacheKey(item);
        if (key is null) return null;
        var file = Path.Combine(_iconDir, key + ".png");
        if (File.Exists(file)) return (file, false);
        file = Path.Combine(_iconDir, key + ".full.png");
        if (File.Exists(file)) return (file, true);
        if (!RecentlyFailed(key) && _inFlight.TryAdd(key, 0)) Queue(item, key);
        return null;
    }

    /// <summary>按实际显示的像素大小解码，不把整张图放进内存。</summary>
    public static BitmapSource? Load(string file, int pixels)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            b.DecodePixelWidth = pixels;
            b.UriSource = new Uri(file);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>改了图标或目标后，清掉这个条目的缓存。</summary>
    public void Forget(Item item)
    {
        if (CacheKey(item) is not { } key) return;
        foreach (var f in Directory.EnumerateFiles(_iconDir, key + ".*")) TryDelete(f);
    }

    private void Queue(Item item, string key)
    {
        var custom = item.Icon?.Trim();
        if (!string.IsNullOrEmpty(custom))
        {
            if (custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                custom.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                _ = Task.Run(() => LimitedAsync(async () => Finish(item, key, await DownloadImageAsync(new Uri(custom), _cts.Token))));
            else
                OnShellThread(() => Finish(item, key, CopyCustomIcon(custom)));
            return;
        }

        switch (item.Type)
        {
            case ItemTypes.Url:
            case ItemTypes.AiWeb:
                if (Uri.TryCreate(LaunchService.Expand(item.Target), UriKind.Absolute, out var uri))
                    _ = Task.Run(() => LimitedAsync(async () => Finish(item, key, await FetchFaviconAsync(uri, _cts.Token))));
                else
                    _inFlight.TryRemove(key, out _);
                break;

            case ItemTypes.App:
            case ItemTypes.File:
            case ItemTypes.Folder:
                OnShellThread(() => Finish(item, key, ExtractLocalIcon(LaunchService.Expand(item.Target)!)));
                break;

            default:
                _inFlight.TryRemove(key, out _);
                break;
        }
    }

    /// <summary>同时最多下 4 个网站的图标，避免一次占太多内存和网络。</summary>
    private async Task LimitedAsync(Func<Task> work)
    {
        await _downloads.WaitAsync();
        try { await work(); }
        finally { _downloads.Release(); }
    }

    private void Finish(Item item, string key, BitmapSource? image)
    {
        try
        {
            if (image is not null)
            {
                // apple-touch-icon 这类大图本身就是完整的方图标，铺满显示；小图标留白边
                var isSite = item.Type is ItemTypes.Url or ItemTypes.AiWeb;
                var full = isSite && Math.Min(image.PixelWidth, image.PixelHeight) >= 120;
                var max = Math.Max(image.PixelWidth, image.PixelHeight);
                if (image.Format != PixelFormats.Pbgra32) image = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0); // 调色板图片直接缩放会有杂点
                if (max > StoredSize)
                    image = new TransformedBitmap(image, new ScaleTransform((double)StoredSize / max, (double)StoredSize / max));
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var ms = new MemoryStream();
                png.Save(ms);
                ConfigService.WriteAtomicBytes(Path.Combine(_iconDir, key + (full ? ".full.png" : ".png")), ms.ToArray());
                TryDelete(Path.Combine(_iconDir, key + ".none"));
                IconReady?.Invoke(item.Id);
            }
            else
            {
                // 记下失败，几天内不再重复尝试
                File.WriteAllText(Path.Combine(_iconDir, key + ".none"), DateTime.UtcNow.ToString("O"));
            }
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException) { }
        finally { _inFlight.TryRemove(key, out _); }
    }

    /// <summary>解码下载到的图片；ico 里有多个尺寸时取最大的。SVG 等系统不认识的格式返回 null，换下一个候选。</summary>
    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            var d = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var best = d.Frames.OrderByDescending(f => f.PixelWidth).ThenByDescending(f => f.Format.BitsPerPixel).FirstOrDefault();
            best?.Freeze();
            return best;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or IOException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }

    // ---------- 网站图标 ----------

    private async Task<BitmapSource?> FetchFaviconAsync(Uri page, CancellationToken ct)
    {
        string? html = null;
        Uri baseUri = page;
        try
        {
            using var resp = await _http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, ct);
            baseUri = resp.RequestMessage?.RequestUri ?? page; // 跟随跳转后的真实地址
            if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentType?.MediaType?.Contains("html") != false)
                html = await ReadLimitedStringAsync(resp, MaxHtmlBytes, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { }

        var candidates = FaviconResolver.FindCandidates(html, baseUri).ToList();
        // 跳转到别的域名时，原域名的 /favicon.ico 也试一下
        var originalFallback = new Uri(page, "/favicon.ico");
        if (!candidates.Contains(originalFallback)) candidates.Add(originalFallback);

        foreach (var candidate in candidates.Take(5))
        {
            var image = await DownloadImageAsync(candidate, ct);
            if (image is not null) return image;
        }
        return null;
    }

    private async Task<BitmapSource?> DownloadImageAsync(Uri uri, CancellationToken ct)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        try
        {
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await ReadLimitedBytesAsync(resp, MaxIconBytes, ct);
            return Decode(bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static async Task<byte[]> ReadLimitedBytesAsync(HttpResponseMessage resp, int limit, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > limit) throw new IOException("图标文件过大");
        }
        return ms.ToArray();
    }

    private static async Task<string> ReadLimitedStringAsync(HttpResponseMessage resp, int limit, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[limit];
        var total = 0;
        int read;
        while (total < limit && (read = await stream.ReadAsync(buffer.AsMemory(total, limit - total), ct)) > 0)
            total += read;
        return Encoding.UTF8.GetString(buffer, 0, total); // 图标链接都是 ASCII，编码不对也不影响
    }

    // ---------- 本机图标（在 STA 线程上调用） ----------

    private BitmapSource? CopyCustomIcon(string icon)
    {
        var path = LaunchService.Expand(icon)!;
        if (!Path.IsPathRooted(path)) path = Path.Combine(_iconsSourceDir, path);
        if (!File.Exists(path)) return null;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".exe" or ".dll" or ".lnk") return ExtractLocalIcon(path);
        return Decode(File.ReadAllBytes(path));
    }

    private static BitmapSource? ExtractLocalIcon(string target)
    {
        var path = ResolvePath(target);
        if (path is null) return null;

        string iconPath = path;
        var iconIndex = 0;

        // 快捷方式：优先用它自己指定的图标，其次用它指向的程序
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ShortcutReader.TryRead(path, out var lnkTarget, out var lnkIcon, out var lnkIndex))
        {
            if (!string.IsNullOrEmpty(lnkIcon) && File.Exists(Environment.ExpandEnvironmentVariables(lnkIcon)))
            {
                iconPath = Environment.ExpandEnvironmentVariables(lnkIcon);
                iconIndex = lnkIndex;
            }
            else if (!string.IsNullOrEmpty(lnkTarget) && File.Exists(lnkTarget))
            {
                iconPath = lnkTarget;
            }
        }

        if (Path.GetExtension(iconPath).ToLowerInvariant() is ".exe" or ".dll" or ".ico" &&
            NativeMethods.PrivateExtractIcons(iconPath, iconIndex, 256, 256, out var icon, out _, 1, 0) == 1 && icon != IntPtr.Zero)
            return FromHandle(icon);
        return FromSystemImageList(iconPath);
    }

    private static BitmapSource FromHandle(IntPtr icon)
    {
        try
        {
            var b = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            b.Freeze();
            return b;
        }
        finally { NativeMethods.DestroyIcon(icon); }
    }

    /// <summary>文件夹和其他文件：从系统图标列表取 48px 的图标。</summary>
    private static BitmapSource? FromSystemImageList(string path)
    {
        var info = new NativeMethods.SHFILEINFO();
        if (NativeMethods.SHGetFileInfo(path, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info),
                ShellImageList.SHGFI_SYSICONINDEX) == IntPtr.Zero) return null;
        var iid = ShellImageList.IID_IImageList;
        if (ShellImageList.SHGetImageList(ShellImageList.SHIL_EXTRALARGE, ref iid, out var list) != 0 || list is null) return null;
        try
        {
            var icon = IntPtr.Zero;
            return list.GetIcon(info.iIcon, ShellImageList.ILD_TRANSPARENT, ref icon) == 0 && icon != IntPtr.Zero ? FromHandle(icon) : null;
        }
        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(list); }
    }

    private static string? ResolvePath(string target)
    {
        if (Path.IsPathRooted(target))
            return File.Exists(target) || Directory.Exists(target) ? target : null;

        // notepad.exe 这类：去系统目录和 PATH 里找
        var candidates = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.System) };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var dir in candidates)
        {
            try
            {
                var p = Path.Combine(dir.Trim(), target);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    // ---------- 缓存 ----------

    private bool RecentlyFailed(string key)
    {
        var marker = Path.Combine(_iconDir, key + ".none");
        return File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < RetryFailedAfter;
    }

    /// <summary>缓存文件名由条目的类型、目标和自定义图标决定，改了其中任何一个都会重新取。</summary>
    private static string? CacheKey(Item item)
    {
        if (string.IsNullOrWhiteSpace(item.Icon) && (string.IsNullOrWhiteSpace(item.Target) || item.Type is ItemTypes.Script or ItemTypes.AiPrompt)) return null;
        var raw = $"{item.Type}|{item.Target?.Trim()}|{item.Icon?.Trim()}";
        if (item.Type is ItemTypes.Url or ItemTypes.AiWeb && string.IsNullOrWhiteSpace(item.Icon) &&
            Uri.TryCreate(item.Target, UriKind.Absolute, out var u))
            raw = "site|" + u.Host.ToLowerInvariant(); // 同一个网站的不同页面共用一个图标
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(raw.ToLowerInvariant()));
        return Convert.ToHexString(hash, 0, 10).ToLowerInvariant();
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _client?.Dispose();
    }
}

/// <summary>读 .lnk 快捷方式的目标和图标（通过 WScript.Shell COM 对象，系统自带）。</summary>
internal static class ShortcutReader
{
    public static bool TryRead(string lnkPath, out string? target, out string? iconPath, out int iconIndex)
    {
        target = null;
        iconPath = null;
        iconIndex = 0;
        object? shell = null;
        object? shortcut = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return false;
            shell = Activator.CreateInstance(type);
            if (shell is null) return false;
            shortcut = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [lnkPath]);
            if (shortcut is null) return false;
            var st = shortcut.GetType();
            target = st.InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string;
            var location = st.InvokeMember("IconLocation", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string;
            if (!string.IsNullOrEmpty(location))
            {
                var comma = location.LastIndexOf(',');
                iconPath = comma > 0 ? location[..comma] : location;
                if (comma > 0) int.TryParse(location[(comma + 1)..], out iconIndex);
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (shortcut is not null && System.Runtime.InteropServices.Marshal.IsComObject(shortcut))
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
            if (shell is not null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
        }
    }
}
