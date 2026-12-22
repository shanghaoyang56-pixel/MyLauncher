using System.Text.Json;
using System.Text.Json.Nodes;

namespace Launcher.Core.Services;

/// <summary>
/// 小组件数据（纪念日、待办）存在 %APPDATA%\MyLauncher\widgets.json。
/// 内容由界面决定，这里只负责原样读写，并限制大小防止写坏。
/// </summary>
public sealed class WidgetStore(string dataDirectory)
{
    public const int MaxBytes = 1024 * 1024;

    public string FilePath => Path.Combine(dataDirectory, "widgets.json");

    public const string DefaultJson = """
    {
      "anniversary": { "title": "纪念日", "date": "" },
      "todos": [
        { "id": "t1", "text": "按 Alt+Q 呼出工作台", "done": true },
        { "id": "t2", "text": "右键快捷方式可以删除，点 + 添加", "done": false }
      ]
    }
    """;

    public JsonNode Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var node = JsonNode.Parse(File.ReadAllText(FilePath));
                if (node is JsonObject) return node;
            }
        }
        catch (JsonException)
        {
            // 文件坏了：备份一份再用默认值
            try { File.Copy(FilePath, FilePath + ".bad", overwrite: true); } catch (IOException) { }
        }
        return JsonNode.Parse(DefaultJson)!;
    }

    /// <summary>保存界面传来的数据。必须是 JSON 对象，且不超过 1 MB。</summary>
    public bool TrySave(JsonNode? data, out string? error)
    {
        error = null;
        if (data is not JsonObject)
        {
            error = "小组件数据必须是 JSON 对象";
            return false;
        }
        var json = data.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        if (json.Length > MaxBytes)
        {
            error = "小组件数据太大";
            return false;
        }
        ConfigService.WriteAtomic(FilePath, json);
        return true;
    }
}
