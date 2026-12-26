using System.Text;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class LnkReaderTests
{
    /// <summary>按 MS-SHLLINK 拼一个最小的快捷方式：本机路径 + 参数 + 图标，可选环境变量目标。</summary>
    private static byte[] Build(string basePath, string? args, string? icon, int iconIndex, string? envTarget = null, bool unicodePath = false)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        uint flags = 0x2 | 0x80;
        if (args is not null) flags |= 0x20;
        if (icon is not null) flags |= 0x40;
        if (envTarget is not null) flags |= 0x200;
        w.Write(0x4C); w.Write(new byte[16]); w.Write(flags); w.Write(0u); w.Write(new byte[24]); w.Write(0u); w.Write(iconIndex); w.Write(1u); w.Write((ushort)0); w.Write(new byte[10]);

        // LinkInfo
        var volume = new byte[0x10]; BitConverter.GetBytes(0x10).CopyTo(volume, 0);
        var header = unicodePath ? 0x24 : 0x1C;
        var ansi = Encoding.ASCII.GetBytes(unicodePath ? "\0" : basePath + "\0");
        var suffix = new byte[] { 0 };
        var uni = unicodePath ? Encoding.Unicode.GetBytes(basePath + "\0") : [];
        var uniSuffix = unicodePath ? new byte[] { 0, 0 } : [];
        var volumeAt = header;
        var baseAt = volumeAt + volume.Length;
        var suffixAt = baseAt + ansi.Length;
        var uniAt = suffixAt + suffix.Length;
        var uniSuffixAt = uniAt + uni.Length;
        var total = uniSuffixAt + uniSuffix.Length;
        w.Write(total); w.Write(header); w.Write(1u); w.Write(volumeAt); w.Write(baseAt); w.Write(0); w.Write(suffixAt);
        if (unicodePath) { w.Write(uniAt); w.Write(uniSuffixAt); }
        w.Write(volume); w.Write(ansi); w.Write(suffix); w.Write(uni); w.Write(uniSuffix);

        void Str(string s) { w.Write((ushort)s.Length); w.Write(Encoding.Unicode.GetBytes(s)); }
        if (args is not null) Str(args);
        if (icon is not null) Str(icon);

        if (envTarget is not null)
        {
            w.Write(8 + 260 + 520); w.Write(0xA0000001);
            var a = new byte[260]; Encoding.ASCII.GetBytes(envTarget).CopyTo(a, 0); w.Write(a);
            var u = new byte[520]; Encoding.Unicode.GetBytes(envTarget).CopyTo(u, 0); w.Write(u);
        }
        w.Write(0); // 结束
        return ms.ToArray();
    }

    [Fact]
    public void ReadsTargetArgumentsAndIcon()
    {
        var info = LnkReader.Parse(Build(@"C:\Apps\Code.exe", "--new-window", @"C:\Apps\code.ico", 2))!;
        Assert.Equal(@"C:\Apps\Code.exe", info.Target);
        Assert.Equal("--new-window", info.Arguments);
        Assert.Equal(@"C:\Apps\code.ico", info.IconPath);
        Assert.Equal(2, info.IconIndex);
    }

    [Fact]
    public void ReadsUnicodePathsAndPrefersEnvironmentTarget()
    {
        Assert.Equal(@"D:\软件\微信\WeChat.exe", LnkReader.Parse(Build(@"D:\软件\微信\WeChat.exe", null, null, 0, unicodePath: true))!.Target);
        Environment.SetEnvironmentVariable("MYL_LNK_TEST", "/opt/apps");
        Assert.Equal("/opt/apps/x.exe", LnkReader.Parse(Build(@"C:\old\x.exe", null, null, 0, envTarget: "%MYL_LNK_TEST%/x.exe"))!.Target);
    }

    [Fact]
    public void BrokenFilesGiveNull()
    {
        Assert.Null(LnkReader.Parse([]));
        Assert.Null(LnkReader.Parse(new byte[0x4C]));
        var good = Build(@"C:\a.exe", "x", null, 0);
        Assert.Null(LnkReader.Parse(good[..90])); // 截断
        Assert.Null(LnkReader.Read("/nope/missing.lnk"));
    }
}
