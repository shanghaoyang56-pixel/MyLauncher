using System;
using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Launcher.App.Interop;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.App.Services;

/// <summary>
/// 取条目图标：exe、.lnk、文件夹、文件用系统 Shell 图标；
/// config 里 icon 字段写了图片路径（绝对路径或 %APPDATA%\MyLauncher\icons\ 下的文件名）就用那张图。
/// 网址类条目第一版没有图标，界面上显示首字母。网站图标下载放到第二步。
/// </summary>
public sealed class IconProvider(string dataDirectory)
{
    private readonly ConcurrentDictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ImageSource? GetIcon(Item item)
    {
        var custom = ResolveCustomIcon(item.Icon);
        if (custom is not null)
            return _cache.GetOrAdd("custom:" + custom, _ => LoadImage(custom));

        var target = LaunchService.Expand(item.Target);
        if (string.IsNullOrWhiteSpace(target)) return null;

        switch (item.Type)
        {
            case ItemTypes.App:
            case ItemTypes.File:
            case ItemTypes.Folder:
                if (!Path.IsPathRooted(target))
                    target = ResolveFromPath(target) ?? target;
                if (!File.Exists(target) && !Directory.Exists(target)) return null;
                return _cache.GetOrAdd("shell:" + target, ShellIcon);
            default:
                return null;
        }
    }

    public void Clear() => _cache.Clear();

    private string? ResolveCustomIcon(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        var expanded = LaunchService.Expand(icon)!;
        if (Path.IsPathRooted(expanded)) return File.Exists(expanded) ? expanded : null;
        var inIcons = Path.Combine(dataDirectory, "icons", expanded);
        return File.Exists(inIcons) ? inIcons : null;
    }

    private static string? ResolveFromPath(string fileName)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var candidate = Path.Combine(system, fileName);
        if (File.Exists(candidate)) return candidate;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                candidate = Path.Combine(dir.Trim(), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    private static ImageSource? ShellIcon(string path)
    {
        var info = new NativeMethods.SHFILEINFO();
        var result = NativeMethods.SHGetFileInfo(path, 0, ref info,
            (uint)System.Runtime.InteropServices.Marshal.SizeOf(info),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }

    private static ImageSource? LoadImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // 读完就释放文件
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
