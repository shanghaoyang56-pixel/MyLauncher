using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>调用兼容 OpenAI 的对话接口，只用来起草计划。用完就释放，不常驻。</summary>
public static class ChatClient
{
    public static async Task<string> AskAsync(AiProvider provider, string? key, string prompt, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(provider.BaseUrl.TrimEnd('/') + "/chat/completions", UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            throw new InvalidOperationException("接口地址要以 https:// 开头（本机模型可以用 http://localhost）");
        if (string.IsNullOrWhiteSpace(key) && !url.IsLoopback) throw new InvalidOperationException("还没有填 API 密钥，在设置的“起草计划用的 AI”里填");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(2) }; // 不跟随跳转，密钥不会被带到别处
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
        var body = new JsonObject
        {
            ["model"] = provider.Model, ["stream"] = false,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
        };
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        string text;
        int status;
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            status = (int)response.StatusCode;
            text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) { throw new InvalidOperationException("连不上 AI 接口：" + ex.Message, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new InvalidOperationException("AI 接口 2 分钟没有返回", ex); }

        JsonNode? json = null;
        try { json = JsonNode.Parse(text); } catch (JsonException) { }
        if (status != 200)
        {
            var reason = status switch { 401 => "密钥不对", 402 => "余额不足", 404 => "地址或模型名不对", 429 => "请求太频繁，稍后再试", _ => $"返回 {status}" };
            string? detail = null;
            try { detail = json?["error"]?["message"]?.ToString(); } catch (InvalidOperationException) { }
            throw new InvalidOperationException($"AI 接口{reason}{(detail is null ? "" : "：" + (detail.Length > 160 ? detail[..160] : detail))}");
        }
        string? answer = null;
        try { answer = json?["choices"]?[0]?["message"]?["content"]?.ToString(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException) { }
        return !string.IsNullOrWhiteSpace(answer) ? answer : throw new InvalidOperationException("AI 接口没有返回内容");
    }
}
