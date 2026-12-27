using System.Text.Json;
using System.Text.Json.Serialization;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>编译时生成的 JSON 代码：不走反射，启动更快、占内存更少。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LauncherConfig))]
[JsonSerializable(typeof(TaskFile))]
[JsonSerializable(typeof(TaskItem))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonNode))]
[JsonSerializable(typeof(Dictionary<string, UsageStore.Entry>))]
[JsonSerializable(typeof(DayPlan))]
[JsonSerializable(typeof(WritingDoc))]
[JsonSerializable(typeof(StyleCard))]
public sealed partial class LauncherJson : JsonSerializerContext
{
    /// <summary>写文件用：中文不转成 \uXXXX，方便直接打开看。</summary>
    /// 用到时才建：静态字段的初始化顺序和生成的 Default 之间没有保证。
    public static LauncherJson Relaxed => _relaxed ??= new(new JsonSerializerOptions(Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
    private static LauncherJson? _relaxed;
}
