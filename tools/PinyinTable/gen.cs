#:package ToolGood.Words.Pinyin@3.1.0.4
using ToolGood.Words.Pinyin;
using System.IO.Compression;
// 生成 src/Launcher.Core/Resources/pinyin.bin：音节表 + 每个汉字的读音编号（第一个是最常用的读音）。
// 只在开发时运行一次：dotnet run tools/PinyinTable/gen.cs -- src/Launcher.Core/Resources/pinyin.bin
// 数据来自 ToolGood.Words.Pinyin（MIT License，https://github.com/toolgood/ToolGood.Words.Pinyin）
var syl = new List<string>(); var index = new Dictionary<string, int>();
const int From = 0x3400, To = 0x9FFF;
var per = new List<int>[To - From + 1];
int multi = 0, covered = 0;
for (int c = From; c <= To; c++)
{
    var reads = WordsHelper.GetAllPinyin((char)c).Select(r => r.ToLowerInvariant()).Where(r => r.Length > 0 && r.All(char.IsAsciiLetterLower)).Distinct().Take(6).ToList();
    var ids = new List<int>();
    foreach (var r in reads) { if (!index.TryGetValue(r, out var i)) { i = syl.Count; syl.Add(r); index[r] = i; } ids.Add(i); }
    per[c - From] = ids; if (ids.Count > 1) multi++; if (ids.Count > 0) covered++;
}
using var ms = new MemoryStream();
using (var z = new DeflateStream(ms, CompressionLevel.SmallestSize, true))
using (var w = new BinaryWriter(z))
{
    w.Write((ushort)syl.Count);
    foreach (var s in syl) { w.Write((byte)s.Length); w.Write(System.Text.Encoding.ASCII.GetBytes(s)); }
    w.Write((ushort)From); w.Write((ushort)To);
    foreach (var ids in per) { w.Write((byte)ids.Count); foreach (var i in ids) w.Write((ushort)i); }
}
File.WriteAllBytes(args[0], ms.ToArray());
Console.WriteLine($"syllables={syl.Count} covered={covered} multi={multi} bytes={ms.Length}");
