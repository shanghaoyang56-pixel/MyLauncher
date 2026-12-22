using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Launcher.Core.Services;

/// <summary>
/// 本机接口：REST（/api/...）和 MCP（/mcp）。
/// 只监听 127.0.0.1，每个请求都要带令牌，并拒绝网页发来的请求。
/// 用系统自带的 HttpListener，不引入 ASP.NET，几乎不占内存。
/// </summary>
public sealed class ApiServer(LauncherHub hub) : IDisposable
{
    private const int MaxBody = 256 * 1024;
    private static readonly JsonSerializerOptions Out = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = LauncherJson.Default,
    };

    private readonly ApiTools _tools = new(hub);
    private HttpListener? _listener;
    private string _token = "";

    public int Port { get; private set; }
    public bool Running => _listener is { IsListening: true };
    public string? Error { get; private set; }
    public string TokenPath => Path.Combine(hub.ConfigFile.DataDirectory, "api-token.txt");
    public string Token => _token.Length > 0 ? _token : _token = LoadToken();

    /// <summary>按设置启动、停止或换端口；没变化时什么也不做。</summary>
    public void Apply(bool enabled, int port)
    {
        if (enabled && Running && port == Port) return;
        Stop();
        Error = null;
        if (!enabled) return;
        try
        {
            _token = LoadToken();
            var l = new HttpListener { IgnoreWriteExceptions = true };
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            l.Prefixes.Add($"http://localhost:{port}/");
            l.Start();
            _listener = l;
            Port = port;
            _ = LoopAsync(l);
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            Error = $"端口 {port} 打不开：{ex.Message}";
        }
    }

    private void Stop()
    {
        try { _listener?.Close(); } catch (ObjectDisposedException) { }
        _listener = null;
    }

    public void ResetToken()
    {
        File.Delete(TokenPath);
        _token = LoadToken();
    }

    private string LoadToken()
    {
        if (File.Exists(TokenPath) && File.ReadAllText(TokenPath).Trim() is { Length: >= 32 } saved) return saved;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        ConfigService.WriteAtomic(TokenPath, token);
        return token;
    }

    private async Task LoopAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            JsonNode? result;
            var status = 200;
            try
            {
                Check(ctx.Request);
                var path = ctx.Request.Url!.AbsolutePath.TrimEnd('/');
                result = path == "/mcp" ? await McpAsync(ctx.Request).ConfigureAwait(false) : await RestAsync(ctx.Request, path).ConfigureAwait(false);
                if (result is null) status = 202; // MCP 通知不需要内容
            }
            catch (ApiException ex) { status = ex.Status; result = Error1(ex.Message); }
            catch (ArgumentException ex) { status = 400; result = Error1(ex.Message); }
            catch (JsonException) { status = 400; result = Error1("请求内容不是有效的 JSON"); }
            catch (Exception ex) { status = 500; result = Error1(ex.Message); }

            var resp = ctx.Response;
            resp.StatusCode = status;
            if (status == 401) resp.AddHeader("WWW-Authenticate", "Bearer");
            if (status == 405) resp.AddHeader("Allow", "POST");
            if (result is not null)
            {
                var bytes = Encoding.UTF8.GetBytes(result.ToJsonString(Out));
                resp.ContentType = "application/json; charset=utf-8";
                resp.ContentLength64 = bytes.Length;
                await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            }
            resp.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private static JsonObject Error1(string message) => new() { ["error"] = message };

    private void Check(HttpListenerRequest r)
    {
        // 浏览器里的网页发请求会带 Origin；Host 不是本机说明域名被指到了 127.0.0.1
        if (r.Headers["Origin"] is not null) throw new ApiException(403, "不接受网页发来的请求");
        if (r.UserHostName is not { } host || host.Split(':')[0] is not ("127.0.0.1" or "localhost")) throw new ApiException(403, "只接受本机请求");
        var given = r.Headers["Authorization"] is { } h && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : "";
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(Token)))
            throw new ApiException(401, "令牌不对。请求头要带 Authorization: Bearer <令牌>，令牌在启动器的设置里复制。");
    }

    private static async Task<JsonNode?> BodyAsync(HttpListenerRequest r)
    {
        if (!r.HasEntityBody) return null;
        if (r.ContentLength64 > MaxBody) throw new ApiException(413, "请求内容太大");
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await r.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > MaxBody) throw new ApiException(413, "请求内容太大");
        }
        return ms.Length == 0 ? null : JsonNode.Parse(ms.ToArray()); // 固定按 UTF-8
    }

    // ---------- REST ----------

    private async Task<JsonNode> RestAsync(HttpListenerRequest r, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (parts.Length == 0 || parts[0] != "api") throw new ApiException(404, "没有这个地址，看 /api");
        var body = r.HttpMethod == "GET" ? null : await BodyAsync(r).ConfigureAwait(false);
        var args = body switch { null => new JsonObject(), JsonObject o => o, _ => throw new ApiException(400, "请求内容要是 JSON 对象") };
        foreach (var key in r.QueryString.AllKeys)
            if (key is not null) args[key] = r.QueryString[key];

        var id = parts.Length > 2 ? parts[2] : null;
        if (id is not null) args["id"] = id;
        var route = $"{r.HttpMethod} {string.Join('/', parts.Select((p, i) => i == 2 ? "{id}" : p))}";
        var tool = route switch
        {
            "GET api" => null,
            "GET api/summary" => "get_summary",
            "GET api/tasks" => "list_tasks",
            "POST api/tasks" => "add_task",
            "PATCH api/tasks/{id}" => "update_task",
            "DELETE api/tasks/{id}" => "delete_task",
            "POST api/tasks/{id}/complete" => "complete_task",
            "POST api/tasks/{id}/restore" => "restore_task",
            "GET api/items" => "list_items",
            "POST api/items" => "add_url",
            "POST api/items/{id}/launch" => "launch_item",
            "POST api/items/{id}/run" => "run_script",
            "GET api/runs/{id}" => "get_run",
            "POST api/notify" => "notify",
            _ => throw new ApiException(404, $"没有这个接口：{r.HttpMethod} {path}，看 GET /api"),
        };
        return tool is null ? Index() : await _tools.CallAsync(tool, args).ConfigureAwait(false);
    }

    private static JsonObject Index() => new()
    {
        ["name"] = "MyLauncher",
        ["mcp"] = "/mcp",
        ["endpoints"] = new JsonArray(
            "GET /api/summary", "GET /api/tasks?view=today|upcoming|open|done|all|deleted&project=&q=", "POST /api/tasks {quick} 或 {title,due,time,...}",
            "PATCH /api/tasks/{id}", "DELETE /api/tasks/{id}", "POST /api/tasks/{id}/complete", "POST /api/tasks/{id}/restore",
            "GET /api/items?q=", "POST /api/items {url,name,group}", "POST /api/items/{id}/launch",
            "POST /api/items/{id}/run?wait=20", "GET /api/runs/{id}", "POST /api/notify {title,text}"),
    };

    // ---------- MCP（Streamable HTTP，无会话） ----------

    private async Task<JsonNode?> McpAsync(HttpListenerRequest r)
    {
        if (r.HttpMethod != "POST") throw new ApiException(405, "MCP 只支持 POST");
        var body = await BodyAsync(r).ConfigureAwait(false);
        if (body is JsonArray batch)
        {
            var replies = new JsonArray();
            foreach (var one in batch)
                if (await RpcAsync(one as JsonObject).ConfigureAwait(false) is { } reply) replies.Add(reply);
            return replies.Count > 0 ? replies : null;
        }
        return await RpcAsync(body as JsonObject).ConfigureAwait(false);
    }

    private async Task<JsonNode?> RpcAsync(JsonObject? req)
    {
        if (req?["method"]?.ToString() is not { } method) return Rpc(null, null, -32600, "不是有效的 JSON-RPC 请求");
        if (!req.TryGetPropertyValue("id", out var id) || id is null) return null; // 通知
        var p = req["params"] as JsonObject ?? new JsonObject();
        switch (method)
        {
            case "initialize":
                var asked = p["protocolVersion"]?.ToString();
                return Rpc(id, new JsonObject
                {
                    ["protocolVersion"] = asked is "2024-11-05" or "2025-03-26" or "2025-06-18" ? asked : "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "mylauncher", ["version"] = "0.2.0" },
                    ["instructions"] = "用户的 Windows 个人工作台：管理任务、打开快捷方式、运行用户允许的脚本。任务标题用中文，日期按用户本机时间。",
                });
            case "ping": return Rpc(id, new JsonObject());
            case "tools/list":
                var list = new JsonArray();
                foreach (var t in ApiTools.All)
                    list.Add((JsonNode)new JsonObject
                    {
                        ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = JsonNode.Parse(t.Schema),
                        ["annotations"] = new JsonObject { ["readOnlyHint"] = t.ReadOnly },
                    });
                return Rpc(id, new JsonObject { ["tools"] = list });
            case "tools/call":
                var name = p["name"]?.ToString() ?? "";
                if (ApiTools.All.All(t => t.Name != name)) return Rpc(id, null, -32602, $"没有这个工具：{name}");
                try
                {
                    var result = await _tools.CallAsync(name, p["arguments"] as JsonObject ?? new JsonObject()).ConfigureAwait(false);
                    return Rpc(id, Content(result.ToJsonString(Out), false));
                }
                catch (Exception ex) { return Rpc(id, Content(ex.Message, true)); } // 让 AI 看到原因，自己改正
            default: return Rpc(id, null, -32601, $"不支持的方法：{method}");
        }
    }

    private static JsonObject Content(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static JsonObject Rpc(JsonNode? id, JsonNode? result, int code = 0, string? error = null)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone() };
        if (error is null) o["result"] = result;
        else o["error"] = new JsonObject { ["code"] = code, ["message"] = error };
        return o;
    }

    public void Dispose() => Stop();
}
