using System.IO.Compression;

namespace Launcher.Core.Services;

/// <summary>
/// 汉字到拼音的小表，嵌在程序里（压缩后约 50 KB，展开后约 200 KB）。
/// 只有不带声调的拼音，多音字每种读法都有，第一个是最常用的。第一次搜索时才读进来。
/// 以前用的拼音库要占 40 MB 以上的内存，换成这张表省掉了。
/// </summary>
public static class PinyinTable
{
    private static string[] _syllables = [];
    private static int[] _start = [];
    private static ushort[] _ids = [];
    private static int _from, _to = -1;
    private static readonly Lazy<bool> Loaded = new(Load);

    public static bool IsHan(char c) => c >= 0x3400 && c <= 0x9FFF;

    /// <summary>这个字的所有读音，小写，常用的在前；不认识的字返回空。</summary>
    public static IReadOnlyList<string> Readings(char c)
    {
        if (!Loaded.Value || c < _from || c > _to) return [];
        var i = c - _from;
        var n = _start[i + 1] - _start[i];
        if (n == 0) return [];
        var result = new string[n];
        for (var k = 0; k < n; k++) result[k] = _syllables[_ids[_start[i] + k]];
        return result;
    }

    private static bool Load()
    {
        using var raw = typeof(PinyinTable).Assembly.GetManifestResourceStream("Launcher.Core.pinyin.bin");
        if (raw is null) return false;
        using var z = new DeflateStream(raw, CompressionMode.Decompress);
        using var r = new BinaryReader(z);
        var syllables = new string[r.ReadUInt16()];
        for (var i = 0; i < syllables.Length; i++) syllables[i] = System.Text.Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
        int from = r.ReadUInt16(), to = r.ReadUInt16();
        var start = new int[to - from + 2];
        var ids = new List<ushort>(40000);
        for (var c = 0; c <= to - from; c++)
        {
            start[c] = ids.Count;
            int n = r.ReadByte();
            for (var k = 0; k < n; k++) ids.Add(r.ReadUInt16());
        }
        start[^1] = ids.Count;
        (_syllables, _start, _ids, _from, _to) = (syllables, start, ids.ToArray(), from, to);
        return true;
    }
}
