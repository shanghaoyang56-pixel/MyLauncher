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
[JsonSerializable(typeof(List<ClipboardHistory.Clip>))]
public sealed partial class LauncherJson : JsonSerializerContext;
