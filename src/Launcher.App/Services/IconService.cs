using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Launcher.App.Interop;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.App.Services;

/// <summary>
/// 给每个条目准备一张真实图标，缓存成文件放在 %APPDATA%\MyLauncher\web\icons\，
/// 界面通过 https://data.mylauncher.local/icons/xxx 读取。
/// - 程序 / 快捷方式 / 文件 / 文件夹：从系统取高清图标（exe 取 256px，取不到退回 48px）
/// - 网址：下载网站图标（apple-touch-icon 优先，最后 /favicon.ico）
/// - 条目自己写了 icon：用那张图（本机路径或 https 网址）
/// 拿不到时返回 null，界面显示带颜色的首字母。
/// </summary>
public sealed class IconService : IDisposable
{
    public const string WebHost = "data.mylauncher.local";

    private static readonly TimeSpan RetryFailedAfter = TimeSpan.FromDays(3);
    private const int MaxIconBytes = 1024 * 1024;
    private const int MaxHtmlBytes = 512 * 1024;

    private readonly string _iconDir;
    private readonly string _iconsSourceDir;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, byte> _inFlight = new();
    private readonly BlockingCollection<Action> _shellQueue = new();
    private readonly Thread _shellThread;
    private readonly CancellationTokenSource _cts = new();

    /// <summary>图标准备好时回调（条目 id，图标网址）。在后台线程触发。</summary>
    public event Action<string, string>? IconReady;

    public IconService(string dataDirectory)
    {
        _iconDir = Path.Combine(dataDirectory, "web", "icons");
        _iconsSourceDir = Path.Combine(dataDirectory, "icons");
        Directory.CreateDirectory(_iconDir);

        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
        {
            Timeout = TimeSpan.FromSeconds(8),
        };
        // 很多网站对没有浏览器标识的请求不返回正常页面
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,image/*;q=0.9,*/*;q=0.8");

        // Shell 图标接口要求 STA 线程
        _shellThread = new Thread(() =>
        {
            foreach (var work in _shellQueue.GetConsumingEnumerable())
            {
                try { work(); } catch { /* 单个图标失败不影响别的 */ }
            }
        })
        { IsBackground = true, Name = "MyLauncher.ShellIcons" };
        _shellThread.SetApartmentState(ApartmentState.STA);
        _shellThread.Start();
    }

    /// <summary>已缓存就直接返回网址；没缓存返回 null 并在后台准备，好了触发 <see cref="IconReady"/>。</summary>
    public string? GetOrQueue(Item item)
    {
        var key = CacheKey(item);
        if (key is null) return null;

        var existing = FindCached(key);
        if (existing is not null) return existing;
        if (RecentlyFailed(key)) return null;

        if (_inFlight.TryAdd(key, 0))
            Queue(item, key);
        return null;
    }

    /// <summary>手动换了图标或改了目标后，清掉这个条目的缓存。</summary>
    public void Forget(Item item)
    {
        var key = CacheKey(item);
        if (key is null) return;
        foreach (var f in Directory.EnumerateFiles(_iconDir, key + ".*"))
            TryDelete(f);
    }

    private void Queue(Item item, string key)
    {
        var custom = item.Icon?.Trim();
        if (!string.IsNullOrEmpty(custom))
        {
            if (custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                custom.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                _ = Task.Run(() => Finish(item, key, DownloadImageAsync(new Uri(custom), _cts.Token).GetAwaiter().GetResult()));
            else
                _shellQueue.Add(() => Finish(item, key, CopyCustomIcon(custom)));
            return;
        }

        switch (item.Type)
        {
            case ItemTypes.Url:
            case ItemTypes.AiWeb:
                if (Uri.TryCreate(LaunchService.Expand(item.Target), UriKind.Absolute, out var uri))
                    _ = Task.Run(async () => Finish(item, key, await FetchFaviconAsync(uri, _cts.Token)));
                else
                    _inFlight.TryRemove(key, out _);
                break;

            case ItemTypes.App:
            case ItemTypes.File:
            case ItemTypes.Folder:
                _shellQueue.Add(() => Finish(item, key, ExtractLocalIcon(LaunchService.Expand(item.Target)!)));
                break;

            default:
                _inFlight.TryRemove(key, out _);
                break;
        }
    }

    private void Finish(Item item, string key, (byte[] Bytes, string Ext)? image)
    {
        try
        {
            if (image is { } img && img.Bytes.Length > 0)
            {
                var file = Path.Combine(_iconDir, key + img.Ext);
                ConfigService.WriteAtomicBytes(file, img.Bytes);
                TryDelete(Path.Combine(_iconDir, key + ".none"));
                IconReady?.Invoke(item.Id, ToUrl(file));
            }
            else
            {
                // 记下失败，几天内不再重复尝试
                File.WriteAllText(Path.Combine(_iconDir, key + ".none"), DateTime.UtcNow.ToString("O"));
            }
        }
        catch (IOException) { }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    // ---------- 网站图标 ----------

    private async Task<(byte[], string)?> FetchFaviconAsync(Uri page, CancellationToken ct)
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

    private async Task<(byte[], string)?> DownloadImageAsync(Uri uri, CancellationToken ct)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        try
        {
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await ReadLimitedBytesAsync(resp, MaxIconBytes, ct);
            var ext = SniffImageExtension(bytes);
            return ext is null ? null : (bytes, ext);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>按文件头判断图片格式；不是图片（比如网站返回了一个 HTML 错误页）返回 null。</summary>
    public static string? SniffImageExtension(byte[] b)
    {
        if (b.Length < 4) return null;
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
        if (b[0] == 0x00 && b[1] == 0x00 && b[2] == 0x01 && b[3] == 0x00) return ".ico";
        if (b[0] == 0xFF && b[1] == 0xD8) return ".jpg";
        if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return ".gif";
        if (b.Length > 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
            b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return ".webp";
        var head = Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 512)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
            (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
            return ".svg";
        return null;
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

    private (byte[], string)? CopyCustomIcon(string icon)
    {
        var path = LaunchService.Expand(icon)!;
        if (!Path.IsPathRooted(path)) path = Path.Combine(_iconsSourceDir, path);
        if (!File.Exists(path)) return null;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".exe" or ".dll" or ".lnk") return ExtractLocalIcon(path);
        var bytes = File.ReadAllBytes(path);
        var sniffed = SniffImageExtension(bytes);
        return sniffed is null ? null : (bytes, sniffed);
    }

    private static (byte[], string)? ExtractLocalIcon(string target)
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

        var ext = Path.GetExtension(iconPath).ToLowerInvariant();
        Bitmap? bitmap = null;
        try
        {
            if (ext is ".exe" or ".dll" && File.Exists(iconPath))
                bitmap = ExtractFromResource(iconPath, iconIndex, 256);
            else if (ext == ".ico" && File.Exists(iconPath))
                bitmap = LoadIcoFile(iconPath);

            bitmap ??= FromSystemImageList(iconPath);
            if (bitmap is null && File.Exists(iconPath))
            {
                using var assoc = Icon.ExtractAssociatedIcon(iconPath); // 最后的办法：32px
                bitmap = assoc?.ToBitmap();
            }
            if (bitmap is null) return null;

            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return (ms.ToArray(), ".png");
        }
        catch
        {
            return null;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    private static Bitmap? ExtractFromResource(string file, int index, int size)
    {
        try
        {
            using var icon = Icon.ExtractIcon(file, index, size);
            return icon?.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static Bitmap? LoadIcoFile(string file)
    {
        try
        {
            using var icon = new Icon(file, 256, 256);
            return icon.ToBitmap();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>文件夹和其他文件：从系统图标列表取 48px 的图标。</summary>
    private static Bitmap? FromSystemImageList(string path)
    {
        var info = new NativeMethods.SHFILEINFO();
        var ok = NativeMethods.SHGetFileInfo(path, 0, ref info,
            (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), ShellImageList.SHGFI_SYSICONINDEX);
        if (ok == IntPtr.Zero) return null;

        var iid = ShellImageList.IID_IImageList;
        if (ShellImageList.SHGetImageList(ShellImageList.SHIL_EXTRALARGE, ref iid, out var list) != 0 || list is null)
            return null;

        var hIcon = IntPtr.Zero;
        try
        {
            if (list.GetIcon(info.iIcon, ShellImageList.ILD_TRANSPARENT, ref hIcon) != 0 || hIcon == IntPtr.Zero)
                return null;
            using var icon = Icon.FromHandle(hIcon);
            return icon.ToBitmap();
        }
        finally
        {
            if (hIcon != IntPtr.Zero) NativeMethods.DestroyIcon(hIcon);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(list);
        }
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

    private string? FindCached(string key)
    {
        foreach (var ext in new[] { ".png", ".svg", ".ico", ".jpg", ".webp", ".gif" })
        {
            var file = Path.Combine(_iconDir, key + ext);
            if (File.Exists(file)) return ToUrl(file);
        }
        return null;
    }

    private bool RecentlyFailed(string key)
    {
        var marker = Path.Combine(_iconDir, key + ".none");
        return File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < RetryFailedAfter;
    }

    /// <summary>缓存文件名由条目的类型、目标和自定义图标决定，改了其中任何一个都会重新取。</summary>
    private static string? CacheKey(Item item)
    {
        if (string.IsNullOrWhiteSpace(item.Target) && string.IsNullOrWhiteSpace(item.Icon)) return null;
        var raw = $"{item.Type}|{item.Target?.Trim()}|{item.Icon?.Trim()}";
        if (item.Type is ItemTypes.Url or ItemTypes.AiWeb && string.IsNullOrWhiteSpace(item.Icon) &&
            Uri.TryCreate(item.Target, UriKind.Absolute, out var u))
            raw = "site|" + u.Host.ToLowerInvariant(); // 同一个网站的不同页面共用一个图标
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(raw.ToLowerInvariant()));
        return Convert.ToHexString(hash, 0, 10).ToLowerInvariant();
    }

    private string ToUrl(string file)
    {
        var name = Path.GetFileName(file);
        var version = File.GetLastWriteTimeUtc(file).Ticks;
        return $"https://{WebHost}/icons/{Uri.EscapeDataString(name)}?v={version}";
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _shellQueue.CompleteAdding();
        _http.Dispose();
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
