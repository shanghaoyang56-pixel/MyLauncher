using System.Globalization;
using System.Text;

namespace Launcher.Core.Services;

/// <summary>快捷方式里读出来的东西：指向哪里、参数、图标在哪个文件的第几个。</summary>
public sealed record LnkInfo(string? Target, string? Arguments, string? IconPath, int IconIndex);

/// <summary>
/// 直接按微软公开的格式（MS-SHLLINK）读 .lnk 文件，不经过系统脚本组件（WScript.Shell）。
/// 只读，不解析的部分跳过；文件坏了或格式不认识就返回 null。
/// 以前每读一个快捷方式都要建一个 COM 对象，开始菜单几百个快捷方式一扫就要加载一整套互操作代码。
/// </summary>
public static class LnkReader
{
    private const uint HasIdList = 0x1, HasLinkInfo = 0x2, HasName = 0x4, HasRelativePath = 0x8, HasWorkingDir = 0x10,
        HasArguments = 0x20, HasIconLocation = 0x40, IsUnicode = 0x80;
    private const uint EnvBlock = 0xA0000001, IconEnvBlock = 0xA0000007;
    private const int MaxBytes = 1 << 20;

    public static LnkInfo? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 0x4C || info.Length > MaxBytes) return null;
            return Parse(File.ReadAllBytes(path), Path.GetDirectoryName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static LnkInfo? Parse(byte[] b, string? folder = null)
    {
        try
        {
            if (b.Length < 0x4C || U32(b, 0) != 0x4C) return null;
            var flags = U32(b, 0x14);
            var iconIndex = (int)U32(b, 0x38);
            var p = 0x4C;
            if ((flags & HasIdList) != 0) p += 2 + U16(b, p);

            string? local = null;
            if ((flags & HasLinkInfo) != 0)
            {
                var start = p;
                var size = (int)U32(b, p);
                var headerSize = (int)U32(b, p + 4);
                var infoFlags = U32(b, p + 8);
                if ((infoFlags & 1) != 0) // 本机路径
                {
                    if (headerSize >= 0x24 && U32(b, p + 0x1C) is var uniBase and > 0)
                        local = Utf16Z(b, start + (int)uniBase) + Utf16Z(b, start + (int)U32(b, p + 0x20));
                    else
                        local = AnsiZ(b, start + (int)U32(b, p + 0x10)) + AnsiZ(b, start + (int)U32(b, p + 0x18));
                }
                p = start + size;
            }

            var unicode = (flags & IsUnicode) != 0;
            string? Next(uint flag)
            {
                if ((flags & flag) == 0) return null;
                var count = U16(b, p);
                var bytes = unicode ? count * 2 : count;
                if (p + 2 + bytes > b.Length) throw new FormatException();
                var s = unicode ? Encoding.Unicode.GetString(b, p + 2, bytes) : AnsiZ(b, p + 2, bytes);
                p += 2 + bytes;
                return s;
            }
            Next(HasName);
            var relative = Next(HasRelativePath);
            Next(HasWorkingDir);
            var args = Next(HasArguments);
            var icon = Next(HasIconLocation);

            // 附加数据：带环境变量的目标和图标（比如 %ProgramFiles%\…）
            string? envTarget = null, envIcon = null;
            while (p + 8 <= b.Length)
            {
                var size = (int)U32(b, p);
                if (size < 8 || p + size > b.Length) break;
                var sig = U32(b, p + 4);
                if ((sig == EnvBlock || sig == IconEnvBlock) && size >= 8 + 260 + 520)
                {
                    var value = Utf16Z(b, p + 8 + 260, 520);
                    if (value.Length == 0) value = AnsiZ(b, p + 8, 260);
                    if (sig == EnvBlock) envTarget = value; else envIcon = value;
                }
                p += size;
            }

            var target = !string.IsNullOrWhiteSpace(envTarget) ? Environment.ExpandEnvironmentVariables(envTarget)
                : !string.IsNullOrWhiteSpace(local) ? local
                : !string.IsNullOrWhiteSpace(relative) && folder is not null ? Path.GetFullPath(Path.Combine(folder, relative))
                : null;
            var iconPath = !string.IsNullOrWhiteSpace(envIcon) ? envIcon : string.IsNullOrWhiteSpace(icon) ? null : icon;
            return new LnkInfo(target, string.IsNullOrWhiteSpace(args) ? null : args, iconPath, iconIndex);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    // 老的快捷方式里路径是本机代码页（中文系统是 GBK），要注册一下才认得；用到才建
    private static readonly Lazy<Encoding> AnsiEncoding = new(MakeAnsi);
    private static Encoding Ansi => AnsiEncoding.Value;

    private static Encoding MakeAnsi()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var cp = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            return cp > 0 ? Encoding.GetEncoding(cp) : Encoding.Latin1;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return Encoding.Latin1; }
    }

    private static uint U32(byte[] b, int at) => at >= 0 && at + 4 <= b.Length ? BitConverter.ToUInt32(b, at) : throw new FormatException();
    private static int U16(byte[] b, int at) => at >= 0 && at + 2 <= b.Length ? BitConverter.ToUInt16(b, at) : throw new FormatException();

    private static string AnsiZ(byte[] b, int at, int max = int.MaxValue)
    {
        if (at < 0 || at >= b.Length) return "";
        var end = at;
        while (end < b.Length && end - at < max && b[end] != 0) end++;
        if (end == at) return "";
        // 纯英文路径不用去建代码页
        for (var i = at; i < end; i++) if (b[i] >= 0x80) return Ansi.GetString(b, at, end - at);
        return Encoding.ASCII.GetString(b, at, end - at);
    }

    private static string Utf16Z(byte[] b, int at, int max = int.MaxValue)
    {
        if (at < 0 || at >= b.Length) return "";
        var end = at;
        while (end + 1 < b.Length && end - at < max && (b[end] != 0 || b[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(b, at, end - at);
    }
}
