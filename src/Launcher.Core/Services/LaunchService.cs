using System.Diagnostics;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

public sealed record LaunchResult(bool Ok, string? Error = null, string? Message = null)
{
    public static readonly LaunchResult Success = new(true);
    public static LaunchResult Fail(string error, string message) => new(false, error, message);
}

/// <summary>真正启动进程的那一步，单独抽出来方便测试。</summary>
public interface IProcessStarter
{
    void Start(ProcessStartInfo startInfo);
}

public sealed class ShellProcessStarter : IProcessStarter
{
    public void Start(ProcessStartInfo startInfo) => Process.Start(startInfo)?.Dispose();
}

/// <summary>按条目的 type 决定怎么启动。第一版支持 app、folder、file、url；ai-web 先当网址在浏览器里打开。</summary>
public sealed class LaunchService(IProcessStarter starter)
{
    public LaunchService() : this(new ShellProcessStarter()) { }

    public LaunchResult Launch(Item item, bool forceAdmin = false)
    {
        var (startInfo, failure) = BuildStartInfo(item, forceAdmin);
        if (failure is not null) return failure;

        try
        {
            starter.Start(startInfo!);
            return LaunchResult.Success;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // 用户在 UAC 弹窗里点了“否”
            return LaunchResult.Fail("cancelled", $"已取消以管理员身份运行 {item.Name}。");
        }
        catch (Exception ex)
        {
            return LaunchResult.Fail("launch_failed", $"启动 {item.Name} 失败：{ex.Message}");
        }
    }

    /// <summary>只组装启动参数，不真正启动。目标缺失时返回失败原因。</summary>
    public static (ProcessStartInfo? StartInfo, LaunchResult? Failure) BuildStartInfo(Item item, bool forceAdmin = false)
    {
        var target = Expand(item.Target);
        if (string.IsNullOrWhiteSpace(target) && item.Type is not (ItemTypes.AiPrompt or ItemTypes.Workspace))
            return (null, LaunchResult.Fail("no_target", $"{item.Name} 没有填 target。"));

        switch (item.Type)
        {
            case ItemTypes.App:
            {
                // 只写了文件名（如 notepad.exe）时交给系统按 PATH 和 App Paths 去找
                if (Path.IsPathRooted(target) && !File.Exists(target))
                    return (null, LaunchResult.Fail("target_missing", $"找不到程序：{target}"));

                var psi = new ProcessStartInfo(target!)
                {
                    UseShellExecute = true,
                    Arguments = Expand(item.Args) ?? "",
                };
                // 快捷方式自己带“起始位置”，不要用快捷方式所在的文件夹盖掉
                if (Path.IsPathRooted(target) && Path.GetExtension(target).ToLowerInvariant() is not (".lnk" or ".url" or ".appref-ms"))
                    psi.WorkingDirectory = Path.GetDirectoryName(target) ?? "";
                if (item.RunAsAdmin || forceAdmin)
                    psi.Verb = "runas";
                return (psi, null);
            }

            case ItemTypes.Folder:
            {
                if (!Directory.Exists(target))
                    return (null, LaunchResult.Fail("target_missing", $"找不到文件夹：{target}"));
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                psi.ArgumentList.Add(target!);
                return (psi, null);
            }

            case ItemTypes.File:
            {
                if (!File.Exists(target))
                    return (null, LaunchResult.Fail("target_missing", $"找不到文件：{target}"));
                return (new ProcessStartInfo(target!) { UseShellExecute = true }, null);
            }

            case ItemTypes.Url:
            case ItemTypes.AiWeb: // 第一版：AI 网页先在默认浏览器里打开，第四步换成 WebView2 小窗
            {
                if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return (null, LaunchResult.Fail("bad_url", $"{item.Name} 的网址不是 http/https：{target}"));
                return (new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }, null);
            }

            case ItemTypes.Script:
                return (null, LaunchResult.Fail("is_script", $"{item.Name} 是脚本，要用 ScriptRunner 运行。"));

            case ItemTypes.Workspace:
                return (null, LaunchResult.Fail("is_workspace", $"{item.Name} 是工作区，要一个一个打开里面的条目。"));

            case ItemTypes.AiPrompt:
                return (null, LaunchResult.Fail("not_supported_yet", $"{item.Name} 是提示词条目，要在启动器里点它，或者选中文字按 Alt+W 使用。"));

            default:
                return (null, LaunchResult.Fail("unknown_type", $"{item.Name} 的类型 “{item.Type}” 不认识。"));
        }
    }

    /// <summary>打开条目所在位置（Shift+回车 / 右键菜单会用到）。</summary>
    public LaunchResult OpenLocation(Item item)
    {
        var target = Expand(item.Target);
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathRooted(target))
            return LaunchResult.Fail("no_location", $"{item.Name} 没有本地位置。");
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            if (File.Exists(target)) psi.Arguments = $"/select,\"{target}\"";
            else if (Directory.Exists(target)) psi.ArgumentList.Add(target);
            else return LaunchResult.Fail("target_missing", $"找不到：{target}");
            starter.Start(psi);
            return LaunchResult.Success;
        }
        catch (Exception ex)
        {
            return LaunchResult.Fail("launch_failed", ex.Message);
        }
    }

    public static string? Expand(string? value) =>
        string.IsNullOrWhiteSpace(value) ? value : Environment.ExpandEnvironmentVariables(value.Trim());
}
