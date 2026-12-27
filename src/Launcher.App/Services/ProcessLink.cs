using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Launcher.App.Services;

/// <summary>
/// 托盘进程和界面进程之间传话：本机命名管道，只有当前用户能连（PipeOptions.CurrentUserOnly）。
/// 一次连接一问一答，一行 JSON 进、一行 JSON 出。
/// </summary>
public static class ProcessLink
{
    private static readonly int Session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
    public static string TrayPipe => $"MyLauncher.Tray.{Session}";
    public static string UiPipe => $"MyLauncher.Ui.{Session}";

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>问一句，拿回答。连不上、超时或者对方没回都返回 null。可以在界面线程上调。</summary>
    public static JsonObject? Call(string pipe, JsonObject request, int timeoutMs = 1500)
    {
        var line = request.ToJsonString();
        // 已经在线程池上就直接做；在界面线程上就放到线程池上做，界面线程只是等
        if (Thread.CurrentThread.IsThreadPoolThread) return Send(pipe, line, timeoutMs);
        var work = Task.Run(() => Send(pipe, line, timeoutMs));
        return work.Wait(timeoutMs + 2000) ? work.Result : null;
    }

    private static JsonObject? Send(string pipe, string line, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                client.Connect((int)Math.Max(1, deadline - Environment.TickCount64));
                var bytes = Utf8.GetBytes(line + "\n");
                client.Write(bytes);
                client.Flush();
                using var reader = new StreamReader(client, Utf8, false, 4096, leaveOpen: true);
                return reader.ReadLine() is { } reply ? JsonNode.Parse(reply) as JsonObject : null;
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(15); // 对方正好在换下一个监听，稍等再连
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                return null;
            }
        }
    }

    /// <summary>只说一声，不等回答。</summary>
    public static void Post(string pipe, JsonObject request) => _ = Task.Run(() => Call(pipe, request));

    /// <summary>在后台线程上听。handler 在后台线程上被调，自己决定要不要切回界面线程。</summary>
    public sealed class Server : IDisposable
    {
        private readonly string _pipe;
        private readonly Func<JsonObject, JsonObject?> _handler;
        private readonly CancellationTokenSource _cts = new();

        public Server(string pipe, Func<JsonObject, JsonObject?> handler)
        {
            _pipe = pipe;
            _handler = handler;
            new Thread(Loop) { IsBackground = true, Name = "MyLauncher.Link" }.Start();
        }

        private void Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = new NamedPipeServerStream(_pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    server.WaitForConnectionAsync(_cts.Token).GetAwaiter().GetResult();
                    var connected = server;
                    server = null;
                    _ = Task.Run(() => Serve(connected)); // 马上开下一个监听，几个请求同时来也接得住
                }
                catch (OperationCanceledException) { server?.Dispose(); return; }
                catch (ObjectDisposedException) { server?.Dispose(); return; }
                catch (IOException) { server?.Dispose(); }
                catch (UnauthorizedAccessException) { server?.Dispose(); Thread.Sleep(500); } // 名字被别的实例占着，过会儿再试
            }
        }

        private void Serve(NamedPipeServerStream server)
        {
            using (server)
            {
                try
                {
                    using var reader = new StreamReader(server, Utf8, false, 4096, leaveOpen: true);
                    JsonObject? reply = null;
                    if (reader.ReadLine() is { } line && JsonNode.Parse(line) is JsonObject request)
                    {
                        try { reply = _handler(request); }
                        catch (Exception ex) { reply = new JsonObject { ["error"] = ex.Message }; }
                    }
                    var bytes = Utf8.GetBytes((reply ?? new JsonObject { ["ok"] = true }).ToJsonString() + "\n");
                    server.Write(bytes);
                    server.Flush();
                    if (OperatingSystem.IsWindows()) server.WaitForPipeDrain();
                }
                catch (Exception ex) when (ex is IOException or JsonException or ObjectDisposedException) { } // 对方中途断开
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
        }
    }
}
