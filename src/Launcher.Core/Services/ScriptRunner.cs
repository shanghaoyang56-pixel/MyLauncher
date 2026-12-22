using System.Diagnostics;
using System.Globalization;
using System.Text;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>一次脚本运行。输出只留最后 64 KB，长时间运行也不会越占越多内存。</summary>
public sealed class ScriptRun
{
    public const int MaxOutputBytes = 64 * 1024;

    private readonly Tail _all = new();
    private readonly Tail? _answer;
    internal Process? Process;
    internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public required string Id { get; init; }
    public required string ItemId { get; init; }
    public required string Name { get; init; }
    public DateTime Started { get; init; } = DateTime.Now;
    public DateTime? Finished { get; internal set; }
    public int? ExitCode { get; internal set; }
    public bool Stopped { get; internal set; }
    public bool Running => Finished is null;
    public Task Completion => Done.Task;
    public bool TimedOut { get; internal set; }
    public long Version => _all.Written;

    /// <param name="keepAnswer">另外单独保存标准输出：命令行 AI 的进度走标准错误，回答走标准输出。</param>
    public ScriptRun(bool keepAnswer = false) => _answer = keepAnswer ? new Tail() : null;

    internal void Append(ReadOnlySpan<byte> data, bool isError = false)
    {
        _all.Append(data);
        if (!isError) _answer?.Append(data);
    }

    public string Output() => _all.Text();

    /// <summary>只有标准输出的内容。</summary>
    public string Answer() => (_answer ?? _all).Text();

    private sealed class Tail
    {
        private readonly byte[] _ring = new byte[MaxOutputBytes];
        private long _written;
        public long Written => Interlocked.Read(ref _written);

        public void Append(ReadOnlySpan<byte> data)
        {
            lock (_ring)
            {
                foreach (var b in data) _ring[_written++ % MaxOutputBytes] = b;
            }
        }

        public string Text()
        {
            byte[] bytes;
            bool cut;
            lock (_ring)
            {
                cut = _written > MaxOutputBytes;
                var n = (int)Math.Min(_written, MaxOutputBytes);
                bytes = new byte[n];
                for (var i = 0; i < n; i++) bytes[i] = _ring[(_written - n + i) % MaxOutputBytes];
            }
            var start = 0;
            if (cut) start = Math.Max(0, Array.IndexOf(bytes, (byte)'\n') + 1); // 从完整的一行开始
            return (cut ? "……（前面的输出已省略）\n" : "") + Decode(bytes.AsSpan(start));
        }
    }

    /// <summary>先按 UTF-8 解，解不了就按系统的本地编码（中文 Windows 是 GBK）。</summary>
    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { }
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage).GetString(bytes); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return Encoding.UTF8.GetString(bytes); }
    }
}

/// <summary>在后台运行脚本条目（ps1 / bat / cmd / py / js，或一行命令）并收集输出。</summary>
public sealed class ScriptRunner
{
    private const int KeepRuns = 8;
    private readonly List<ScriptRun> _runs = [];
    private int _next;

    static ScriptRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>运行开始或结束时触发，在后台线程。</summary>
    public event Action<ScriptRun>? Changed;

    public IReadOnlyList<ScriptRun> Runs
    {
        get { lock (_runs) return _runs.ToArray(); }
    }

    public ScriptRun? Get(string? id) => Runs.FirstOrDefault(r => r.Id == id);

    public static ProcessStartInfo BuildStartInfo(Item item)
    {
        var target = LaunchService.Expand(item.Target) ?? "";
        var args = LaunchService.Expand(item.Args) ?? "";
        var isFile = File.Exists(target);
        var ext = Path.GetExtension(target).ToLowerInvariant();
        if (Path.IsPathRooted(target) && !isFile && ext is ".ps1" or ".py" or ".js" or ".bat" or ".cmd" && !target.Contains(' '))
            throw new FileNotFoundException($"找不到脚本：{target}");

        ProcessStartInfo psi;
        if (isFile && ext == ".ps1")
            psi = new("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{target}\" {args}");
        else if (isFile && ext == ".py")
            psi = new("python", $"\"{target}\" {args}");
        else if (isFile && ext == ".js")
            psi = new("node", $"\"{target}\" {args}");
        else if (OperatingSystem.IsWindows())
            // /s 只去掉最外层引号，里面的路径可以照常带引号
            psi = new("cmd.exe", $"/d /s /c \"{(isFile ? $"\"{target}\"" : target)} {args}\"");
        else
        {
            psi = new("/bin/sh");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add($"{(isFile ? $"'{target}'" : target)} {args}");
        }

        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = psi.RedirectStandardError = psi.RedirectStandardInput = true;
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        var dir = LaunchService.Expand(item.WorkDir);
        psi.WorkingDirectory = !string.IsNullOrEmpty(dir) ? dir
            : isFile ? Path.GetDirectoryName(Path.GetFullPath(target))!
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return psi;
    }

    /// <param name="input">写到标准输入的内容；给了就另外单独保存标准输出。</param>
    /// <param name="timeout">超过这个时间自动停止。</param>
    public ScriptRun Start(Item item, string? input = null, TimeSpan? timeout = null)
    {
        var running = Runs.FirstOrDefault(r => r.Running && r.ItemId == item.Id);
        if (running is not null) return running; // 同一个脚本不重复开

        var run = new ScriptRun(keepAnswer: input is not null) { Id = "r" + Interlocked.Increment(ref _next), ItemId = item.Id, Name = item.Name };
        lock (_runs)
        {
            _runs.Add(run);
            while (_runs.Count > KeepRuns && _runs.Find(r => !r.Running) is { } old) _runs.Remove(old);
        }

        try
        {
            var psi = BuildStartInfo(item);
            var p = Process.Start(psi) ?? throw new InvalidOperationException("进程没有启动");
            run.Process = p;
            _ = WatchAsync(run, p, input, timeout);
        }
        catch (Exception ex)
        {
            run.Append(Encoding.UTF8.GetBytes("启动失败：" + ex.Message));
            Finish(run, -1);
        }
        Changed?.Invoke(run);
        return run;
    }

    private async Task WatchAsync(ScriptRun run, Process p, string? input, TimeSpan? timeout)
    {
        using var timer = timeout is { } limit ? new Timer(_ => { if (run.Running) { run.TimedOut = true; Stop(run); } }, null, limit, Timeout.InfiniteTimeSpan) : null;
        try
        {
            var pumps = Task.WhenAll(Pump(p.StandardOutput.BaseStream, run, false), Pump(p.StandardError.BaseStream, run, true));
            try
            {
                if (input is not null) await p.StandardInput.BaseStream.WriteAsync(new UTF8Encoding(false).GetBytes(input)).ConfigureAwait(false);
                p.StandardInput.Close(); // 脚本等键盘输入时直接得到结束，不会一直卡住
            }
            catch (IOException) { } // 命令没读输入就退出了，看退出码和输出就知道原因
            await p.WaitForExitAsync().ConfigureAwait(false);
            // 脚本可能留下还占着输出的子进程，最多再等 2 秒
            await Task.WhenAny(pumps, Task.Delay(2000)).ConfigureAwait(false);
            Finish(run, p.ExitCode);
        }
        catch (Exception ex)
        {
            run.Append(Encoding.UTF8.GetBytes("\n" + ex.Message));
            Finish(run, -1);
        }
        finally { run.Process = null; p.Dispose(); }
    }

    private void Finish(ScriptRun run, int code)
    {
        run.ExitCode = code;
        run.Finished = DateTime.Now;
        run.Done.TrySetResult();
        Changed?.Invoke(run);
    }

    private static async Task Pump(Stream s, ScriptRun run, bool isError)
    {
        var buffer = new byte[4096];
        try
        {
            int n;
            while ((n = await s.ReadAsync(buffer).ConfigureAwait(false)) > 0) run.Append(buffer.AsSpan(0, n), isError);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    public static void Stop(ScriptRun run)
    {
        run.Stopped = true;
        try { run.Process?.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void StopAll()
    {
        foreach (var r in Runs.Where(r => r.Running)) Stop(r);
    }
}
