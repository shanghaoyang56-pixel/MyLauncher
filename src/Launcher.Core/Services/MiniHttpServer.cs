using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Launcher.Core.Services;

public sealed record HttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers, byte[] Body);

public sealed record HttpReply(int Status, byte[]? Json = null, params (string Name, string Value)[] Headers);

/// <summary>
/// 只监听 127.0.0.1 的极简 HTTP/1.1 服务，一次连接处理一个请求。
/// 不用 ASP.NET（占内存），也不用 HttpListener（依赖系统的 http.sys 和网址权限）。
/// </summary>
public sealed class MiniHttpServer : IDisposable
{
    private const int MaxHeader = 16 * 1024;
    public const int MaxBody = 256 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener;
    private readonly Func<HttpRequest, Task<HttpReply>> _handler;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(16);

    public MiniHttpServer(int port, Func<HttpRequest, Task<HttpReply>> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, port);
        if (OperatingSystem.IsWindows()) _listener.ExclusiveAddressUse = true; // 不让别的程序抢同一个端口
        _listener.Start(16);
        _ = LoopAsync();
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = Task.Run(async () =>
                {
                    try { using (client) await ServeAsync(client).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                    finally { _slots.Release(); }
                });
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { _slots.Release(); }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        client.NoDelay = true;
        var stream = client.GetStream();
        HttpReply reply;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            limit.CancelAfter(ReadTimeout);
            try
            {
                var request = await ReadAsync(stream, limit.Token).ConfigureAwait(false);
                if (request is null) return;
                reply = await _handler(request).ConfigureAwait(false);
            }
            catch (FormatException ex) { reply = new HttpReply(400, Encoding.UTF8.GetBytes($$"""{"error":"{{ex.Message}}"}""")); }
        }

        var head = new StringBuilder($"HTTP/1.1 {reply.Status} {(HttpStatusCode)reply.Status}\r\nConnection: close\r\nCache-Control: no-store\r\n");
        foreach (var (name, value) in reply.Headers) head.Append($"{name}: {value}\r\n");
        if (reply.Json is not null) head.Append("Content-Type: application/json; charset=utf-8\r\n");
        head.Append($"Content-Length: {reply.Json?.Length ?? 0}\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), _stop.Token).ConfigureAwait(false);
        if (reply.Json is not null) await stream.WriteAsync(reply.Json, _stop.Token).ConfigureAwait(false);
        await stream.FlushAsync(_stop.Token).ConfigureAwait(false);
        client.Client.Shutdown(SocketShutdown.Send);
    }

    private static async Task<HttpRequest?> ReadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var data = new MemoryStream();
        var headEnd = -1;
        while (headEnd < 0)
        {
            var n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n == 0) return data.Length == 0 ? null : throw new FormatException("请求不完整");
            data.Write(buffer, 0, n);
            headEnd = data.GetBuffer().AsSpan(0, (int)data.Length).IndexOf("\r\n\r\n"u8);
            if (headEnd < 0 && data.Length > MaxHeader) throw new FormatException("请求头太长");
        }

        var lines = Encoding.UTF8.GetString(data.GetBuffer(), 0, headEnd).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.")) throw new FormatException("不是 HTTP 请求");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) throw new FormatException("请求头格式不对");
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        if (headers.TryGetValue("Expect", out var expect) && expect.StartsWith("100", StringComparison.Ordinal))
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);

        var rest = new BodyReader(stream, data.GetBuffer().AsMemory(headEnd + 4, (int)data.Length - headEnd - 4).ToArray());
        byte[] body = [];
        if (headers.TryGetValue("Transfer-Encoding", out var te))
        {
            if (!te.Equals("chunked", StringComparison.OrdinalIgnoreCase)) throw new FormatException("不支持的传输方式");
            using var all = new MemoryStream();
            while (true)
            {
                var sizeText = (await rest.LineAsync(ct).ConfigureAwait(false)).Split(';')[0];
                if (!int.TryParse(sizeText, System.Globalization.NumberStyles.HexNumber, null, out var size) || size < 0 || all.Length + size > MaxBody)
                    throw new FormatException("请求内容太大或格式不对");
                if (size == 0) break;
                all.Write(await rest.TakeAsync(size, ct).ConfigureAwait(false));
                await rest.LineAsync(ct).ConfigureAwait(false);
            }
            body = all.ToArray();
        }
        else if (headers.TryGetValue("Content-Length", out var cl))
        {
            if (!int.TryParse(cl, out var length) || length is < 0 or > MaxBody) throw new FormatException("请求内容太大或格式不对");
            body = await rest.TakeAsync(length, ct).ConfigureAwait(false);
        }

        var target = first[1].Split('?', 2);
        var query = new Dictionary<string, string>();
        if (target.Length == 2)
            foreach (var pair in target[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                query[Uri.UnescapeDataString(kv[0])] = kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
            }
        return new HttpRequest(first[0], target[0], query, headers, body);
    }

    private sealed class BodyReader(NetworkStream stream, byte[] buffered)
    {
        private readonly MemoryStream _head = new(buffered);

        public async Task<byte[]> TakeAsync(int count, CancellationToken ct)
        {
            var result = new byte[count];
            var got = _head.Read(result);
            if (got < count) await stream.ReadExactlyAsync(result.AsMemory(got), ct).ConfigureAwait(false);
            return result;
        }

        public async Task<string> LineAsync(CancellationToken ct)
        {
            var line = new StringBuilder();
            while (line.Length < 200)
            {
                var c = (char)(await TakeAsync(1, ct).ConfigureAwait(false))[0];
                if (c == '\n') return line.ToString().TrimEnd('\r');
                line.Append(c);
            }
            throw new FormatException("请求内容格式不对");
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
