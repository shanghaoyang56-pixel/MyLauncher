using System.Diagnostics;
using System.Runtime;
using System.Threading;
using System.Windows.Threading;
using Launcher.App.Hotkeys;
using Launcher.App.Interop;
using Launcher.App.Services;
using Launcher.App.Views;
using Launcher.Core.Services;

namespace Launcher.App;

/// <summary>
/// 程序入口：单实例、托盘、全局热键、本机接口、任务提醒、配置热重载。
/// 平时只留这些，窗口在呼出时才创建，收起 20 秒后关掉并把内存还给系统。
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\MyLauncher.SingleInstance";
    private const string ShowEventName = @"Local\MyLauncher.ShowPanel";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private TrayIcon _tray = null!;
    private HotkeyManager _hotkeys = null!;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer _reload = null!;
    private DispatcherTimer _release = null!;
    private DispatcherTimer _reminders = null!;
    private string? _hotkey;
    private string? _askHotkey;
    private MainWindow? _window;
    private string? _lastPage;
    private DateTime _hiddenAt;
    private Action? _onBalloon;

    public LauncherHub Hub { get; private set; } = null!;
    public IconService IconFiles { get; private set; } = null!;
    public ApiServer Api { get; private set; } = null!;
    public StartMenuIndex StartMenu { get; } = new();
    private ClipboardWatcher? _clipboard;
    private IntPtr _previous; // 呼出前在前台的窗口，剪贴板历史粘贴回这里

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 小窗几乎是静态画面，不用显卡渲染：省掉加载显卡驱动和显存缓冲的几十 MB
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        // 单实例：已经在运行时，通知它呼出面板，然后自己退出
        _mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst)
        {
            try { using var signal = EventWaitHandle.OpenExisting(ShowEventName); signal.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(() => ShowPanel()), null, Timeout.Infinite, executeOnlyOnce: false);

        _tray = new TrayIcon(
        [
            ("打开工作台", () => ShowPanel()), ("看任务", ShowTasks), ("", null),
            ("打开配置文件", OpenConfigFile), ("打开数据文件夹", OpenDataFolder), ("重新加载配置", () => ReloadConfig(showSuccess: true)), ("", null),
            ("退出", Shutdown),
        ]);
        _tray.Clicked += () => ShowPanel();
        _tray.BalloonClicked += () => _onBalloon?.Invoke();
        DispatcherUnhandledException += (_, args) =>
        {
            Balloon("MyLauncher 出错了", args.Exception.Message, isError: true);
            args.Handled = true;
        };

        Hub = new LauncherHub(new ConfigService());
        IconFiles = new IconService(Hub.ConfigFile.DataDirectory);
        Api = new ApiServer(Hub);
        // 这些事件可能来自接口线程，统一回到界面线程
        Hub.ConfigChanged += () => OnUi(() => _window?.Refresh());
        Hub.Tasks.Changed += () => OnUi(() => _window?.RefreshTasks());
        Hub.Scripts.Changed += run => OnUi(() => OnScriptChanged(run));
        Hub.NotifyRequested += (title, text) => OnUi(() => Balloon(title, text));
        IconFiles.IconReady += id => OnUi(() => _window?.OnIconReady(id));

        _hotkeys = new HotkeyManager();
        _clipboard = new ClipboardWatcher(text => Hub.Clipboard.Add(text, DateTime.Now));
        Hub.ConfigChanged += () => OnUi(ApplyFeatures);
        _release = Timer(20, () => { _release.Stop(); ReleaseWindow(); });
        // 提醒不再每 20 秒查一次：算好下一条的时间，到点再醒。任务变了、电脑醒来、改了系统时间都重算
        _reminders = Timer(60, Remind);
        Hub.Tasks.Changed += () => OnUi(ScheduleReminders);
        _tray.ClockChanged += () => OnUi(ScheduleReminders);

        ReloadConfig(showSuccess: false, isStartup: true);
        WatchConfigFile();
        ScheduleReminders();
        _release.Start(); // 启动用过的内存也收一次

        if (e.Args.Contains("--show")) ShowPanel();
    }

    private void OnUi(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    private static DispatcherTimer Timer(double seconds, Action tick)
    {
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => tick();
        return t;
    }

    // ---------- 窗口 ----------

    private void TogglePanel()
    {
        if (_window is { IsVisible: true, IsActive: true }) HidePanel();
        else ShowPanel();
    }

    public void ShowPanel(string? page = null)
    {
        // 点托盘图标时窗口会先因为失去焦点收起，这一下应该算“收起”，不再弹出来
        if (page is null && _window is { IsVisible: false } && DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(250)) return;
        _release.Stop();
        RememberPrevious();
        if (Hub.Config.Settings.IndexStartMenu) StartMenu.RefreshIfStale();
        if (_window is null)
        {
            if (Resources.MergedDictionaries.Count == 0)
                Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/MyLauncher;component/Views/Theme.xaml", UriKind.Relative) });
            _window = new MainWindow(this, _lastPage);
            var opened = _window;
            opened.Closing += (_, args) => { if (ReferenceEquals(_window, opened)) { args.Cancel = true; HidePanel(); } }; // Alt+F4 只是收起
        }
        _window.ShowPanel();
    }

    /// <summary>
    /// Alt+W：把当前窗口里选中的文字复制出来，呼出工作台进入提问。
    /// 做法是等热键松开后替用户按一下 Ctrl+C，看剪贴板有没有变；复制完把原来剪贴板里的文字放回去。
    /// 没选中文字时就是一个空的提问框。
    /// </summary>
    private async void QuickAsk()
    {
        if (_window is { IsVisible: true, IsActive: true }) { _window.StartAsk(null); return; }
        RememberPrevious();
        string? selected = null;
        try
        {
            for (var i = 0; i < 30 && (Down(NativeMethods.VK_MENU) || Down(NativeMethods.VK_SHIFT) || Down(NativeMethods.VK_LWIN)); i++) await Task.Delay(20);
            string? before = null;
            try { if (Clipboard.ContainsText()) before = Clipboard.GetText(); } catch (System.Runtime.InteropServices.ExternalException) { }
            var seq = NativeMethods.GetClipboardSequenceNumber();
            NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_C, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_C, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            for (var i = 0; i < 20 && NativeMethods.GetClipboardSequenceNumber() == seq; i++) await Task.Delay(20);
            if (NativeMethods.GetClipboardSequenceNumber() != seq)
            {
                await Task.Delay(30);
                try
                {
                    if (Clipboard.ContainsText()) selected = Clipboard.GetText();
                    if (before is not null && before != selected) Clipboard.SetDataObject(before, copy: true);
                }
                catch (System.Runtime.InteropServices.ExternalException) { }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        ShowPanel();
        _window?.StartAsk(selected);
    }

    private static bool Down(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    private void RememberPrevious()
    {
        var fg = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        if (fg != IntPtr.Zero && pid != Environment.ProcessId) _previous = fg;
    }

    /// <summary>收起工作台，回到呼出前的窗口，按一下 Ctrl+V。前一个窗口没了就只复制。</summary>
    public bool PasteToPrevious()
    {
        HidePanel();
        if (_previous == IntPtr.Zero || !NativeMethods.IsWindow(_previous)) return false;
        NativeMethods.SetForegroundWindow(_previous);
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_V, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_V, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        };
        t.Start();
        return true;
    }

    /// <summary>剪贴板历史开关、开始菜单收录，跟着设置变。</summary>
    private void ApplyFeatures()
    {
        var s = Hub.Config.Settings;
        if (_clipboard is not null) _clipboard.Enabled = s.ClipboardHistory;
        if (!s.ClipboardHistory && Hub.Clipboard.Items.Count > 0) Hub.Clipboard.Clear(); // 关掉记录就把记下的也清掉
        Hub.Clipboard.SetPersist(s.ClipboardHistory && s.KeepClipboardHistory);
        // 开始菜单不在启动时扫，第一次呼出时才扫，平时只在托盘里待着的时候不占这份内存
    }

    private void ShowTasks()
    {
        ShowPanel("tasks");
        _window?.GoToTasks();
    }

    public void HidePanel()
    {
        if (_window is not { IsVisible: true } w) return;
        w.Hide();
        w.OnHidden();
        _hiddenAt = DateTime.UtcNow;
        _release.Start();
    }

    /// <summary>关掉窗口，压缩托管堆，把用不到的内存还给系统。</summary>
    private void ReleaseWindow()
    {
        if (_window is { IsVisible: true }) return;
        if (_window is { } w)
        {
            _lastPage = w.CurrentPage;
            _window = null;
            w.Close();
        }
        // 等窗口销毁的消息处理完再回收
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (_window is not null) return;
            // 搜索时攒下的缓存也一起丢掉，下次呼出再算
            SearchMatcher.ClearCache();
            WindowList.Clear();
            Views.Frost.Clear();
            IconFiles.ReleaseIdle();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), -1, -1);
            // 刚压完工作集那一刻的数偏小（页面马上会被换回来），等它稳定 30 秒再量，才是平时待在托盘里的占用
            _idleProbe.Stop();
            _idleProbe.Start();
        });
    }

    private DispatcherTimer? _idleProbeTimer;
    private DispatcherTimer _idleProbe => _idleProbeTimer ??= Timer(30, () =>
    {
        _idleProbeTimer!.Stop();
        if (_window is null) IdleSample = Sample();
    });

    // ---------- 内存明细 ----------

    /// <summary>上一次窗口收起、回收完以后量的内存，常驻托盘时就是这个数。</summary>
    public MemorySample? IdleSample { get; private set; }

    private static MemorySample Sample()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var info = GC.GetGCMemoryInfo();
        // 强制回收后 GetTotalMemory 偶尔会读出负数（运行时的计数还没对齐），这时改用上次回收记下的堆大小
        var managed = GC.GetTotalMemory(false);
        if (managed <= 0) managed = Math.Max(0, info.HeapSizeBytes - info.FragmentedBytes);
        return new MemorySample(DateTime.Now, me.WorkingSet64, me.PrivateMemorySize64, managed, info.TotalCommittedBytes);
    }

    public MemoryReport MemoryNow()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var clips = Hub.Clipboard.Items;
        var (iconFiles, iconBytes) = IconFiles.CacheSize();
        return new MemoryReport
        {
            Now = Sample(),
            Idle = IdleSample,
            WindowOpen = _window is { IsVisible: true },
            Items = Hub.Config.Items.Count,
            StartMenuItems = StartMenu.Count,
            ClipboardItems = clips.Count,
            ClipboardChars = clips.Sum(c => (long)c.Text.Length),
            Tasks = Hub.Tasks.All().Count,
            IconFiles = iconFiles,
            IconBytes = iconBytes,
            Threads = me.Threads.Count,
            Handles = me.HandleCount,
            JitMethods = System.Runtime.JitInfo.GetCompiledMethodCount(),
            JitTime = System.Runtime.JitInfo.GetCompilationTime(),
            Precompiled = IsPrecompiled(),
            Uptime = DateTime.Now - me.StartTime,
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        };
    }

    /// <summary>本程序是不是用发布脚本预编译过（ReadyToRun）：看程序文件里有没有预编好的机器码。</summary>
    private static bool IsPrecompiled()
    {
        try
        {
            var path = typeof(App).Assembly.Location;
            if (string.IsNullOrEmpty(path)) return false;
            using var fs = File.OpenRead(path);
            using var pe = new System.Reflection.PortableExecutable.PEReader(fs);
            return pe.PEHeaders.CorHeader?.ManagedNativeHeaderDirectory.Size > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException) { return false; }
    }

    // ---------- 通知 ----------

    public void Balloon(string title, string text, bool isError = false, Action? click = null)
    {
        _onBalloon = click ?? (() => ShowPanel());
        _tray.ShowBalloon(title, text, isError);
    }

    /// <summary>最长隔多久醒一次兜底（计时器在睡眠里可能停表），平时按下一条提醒的时间醒。</summary>
    private static readonly TimeSpan ReminderCheckMax = TimeSpan.FromMinutes(30);

    private void ScheduleReminders()
    {
        _reminders.Stop();
        if (Hub.Tasks.NextReminderAt() is not { } next) return; // 没有要提醒的任务就不醒
        var wait = next - Hub.Tasks.Now;
        if (wait < TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
        if (wait > ReminderCheckMax) wait = ReminderCheckMax;
        _reminders.Interval = wait + TimeSpan.FromMilliseconds(500);
        _reminders.Start();
    }

    private void Remind()
    {
        _reminders.Stop();
        var due = Hub.Tasks.TakeReminders();
        ScheduleReminders(); // 取走的任务不会再算进去；TakeReminders 存盘不一定触发 Changed
        if (due.Count == 0) return;
        Balloon(due.Count == 1 ? "该做了：" + due[0].Title : $"有 {due.Count} 件事到点了",
            due.Count == 1 ? $"{due[0].Time:HH\\:mm}{(due[0].Project is { } p ? "  #" + p : "")}{(due[0].Notes is { } n ? "\n" + n : "")}" : string.Join("\n", due.Select(t => $"{t.Time:HH\\:mm} {t.Title}")),
            click: ShowTasks);
    }

    private void OnScriptChanged(ScriptRun run)
    {
        if (run.ItemId.StartsWith(PlanService.RunPrefix))
        {
            var taskId = run.ItemId[PlanService.RunPrefix.Length..].Split(':')[0];
            if (_window is { IsVisible: true } open) { open.RefreshRunSheet(); open.RefreshTasks(); }
            else if (!run.Running && !run.Stopped)
                Balloon(run.ExitCode == 0 ? "有一步等你决定" : "AI 运行失败", run.Name, run.ExitCode != 0, click: () => { ShowPanel("tasks"); _window?.OpenPlan(taskId); });
            return;
        }
        if (_window is { IsVisible: true } w) w.RefreshRunSheet();
        else if (!run.Running && !run.Stopped) // 面板收起后跑完的，弹通知告诉结果
            Balloon(run.ExitCode == 0 ? $"{run.Name} 跑完了" : $"{run.Name} 失败，退出码 {run.ExitCode}", LastLine(run.Output()), run.ExitCode != 0);
    }

    private static string LastLine(string output) =>
        output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "没有输出";

    // ---------- 配置 ----------

    /// <summary>读取 config.json 并刷新界面、热键和接口。JSON 写错时保留上一次能用的配置。</summary>
    private void ReloadConfig(bool showSuccess, bool isStartup = false)
    {
        ConfigLoadResult result;
        try { result = Hub.Reload(); }
        catch (ConfigException ex)
        {
            Balloon("配置文件有错误", ex.Message + (isStartup ? "（先用默认配置，改好保存后自动生效）" : ""), isError: true, click: OpenConfigFile);
            if (!isStartup) return;
            var fallback = ConfigService.Parse(DefaultConfig.Json).Config;
            fallback.Settings.Api.Enabled = false; // 配置读不出来时不打开接口
            Hub.UseFallback(fallback);
            RegisterHotkey(fallback.Settings.Hotkeys.TogglePanel, notify: true);
            return;
        }

        RegisterHotkey(result.Config.Settings.Hotkeys.TogglePanel, notify: isStartup || showSuccess);
        ApplyApi();
        ApplyFeatures();
        if (result.Warnings.Count > 0) Balloon("配置里有几处要留意", string.Join("；", result.Warnings), isError: true, click: OpenConfigFile);
        else if (result.CreatedDefault || showSuccess || isStartup && _hotkey is not null)
            Balloon(showSuccess ? "配置已重新加载" : "MyLauncher 已在托盘运行", $"按 {_hotkey ?? "托盘图标"} 打开工作台。");
    }

    public void ApplyApi()
    {
        var s = Hub.Config.Settings.Api;
        var before = Api.Error;
        Api.Apply(s.Enabled, s.Port);
        if (Api.Error is { } error && error != before) Balloon("AI 接口没有打开", error + "。可以在 config.json 里换 settings.api.port。", isError: true, click: OpenConfigFile);
    }

    private void RegisterHotkey(string hotkey, bool notify)
    {
        var ask = Hub.Config.Settings.Hotkeys.QuickAsk?.Trim() ?? "";
        if (string.Equals(hotkey, _hotkey, StringComparison.OrdinalIgnoreCase) && string.Equals(ask, _askHotkey, StringComparison.OrdinalIgnoreCase)) return;
        _hotkeys.UnregisterAll();
        _hotkey = null;
        _askHotkey = ask;
        // 快速提问的热键：没填就不注册；注册不上只在托盘提示里说一声，不弹通知
        if (ask.Length > 0 && !string.Equals(ask, hotkey, StringComparison.OrdinalIgnoreCase) && !_hotkeys.Register(ask, QuickAsk, out _)) _askHotkey = null;
        if (_hotkeys.Register(hotkey, TogglePanel, out var error))
        {
            _hotkey = hotkey;
            _tray.SetTooltip(_askHotkey is { Length: > 0 } a ? $"MyLauncher（{hotkey} 打开，{a} 问 AI）" : $"MyLauncher（{hotkey} 打开）");
        }
        else
        {
            _tray.SetTooltip("MyLauncher（热键未生效，点击图标打开）");
            if (notify) Balloon("全局热键没有生效", $"{error}。可以在 config.json 的 settings.hotkeys.togglePanel 换一个，或者先点托盘图标。", isError: true, click: OpenConfigFile);
        }
    }

    /// <summary>监视 config.json，手动改完保存后 400 毫秒自动重新加载。</summary>
    private void WatchConfigFile()
    {
        _reload = Timer(0.4, () => { _reload.Stop(); if (ChangedOutside()) ReloadConfig(showSuccess: false); });
        _watcher = new FileSystemWatcher(Hub.ConfigFile.DataDirectory, "config.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        void OnChange(object s, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() => { _reload.Stop(); _reload.Start(); });
        _watcher.Changed += OnChange;
        _watcher.Created += OnChange;
        _watcher.Renamed += OnChange;
    }

    /// <summary>程序自己保存的配置已经在内存里了，不用再读一遍、重画一遍。</summary>
    private bool ChangedOutside()
    {
        try { return File.ReadAllText(Hub.ConfigFile.ConfigPath) != ConfigService.ToJson(Hub.Config); }
        catch (IOException) { return true; }
    }

    public void OpenConfigFile()
    {
        if (ShellOpen(Hub.ConfigFile.ConfigPath)) return;
        // 没有关联 .json 的程序时用记事本打开
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Hub.ConfigFile.ConfigPath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Balloon("打不开配置文件", ex.Message, isError: true); }
    }

    public void OpenDataFolder() => ShellOpen(Hub.ConfigFile.DataDirectory);

    private static bool ShellOpen(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); return true; }
        catch { return false; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watcher?.Dispose();
        Api?.Dispose();
        Hub?.Scripts.StopAll();
        _hotkeys?.Dispose();
        _clipboard?.Dispose();
        IconFiles?.Dispose();
        _tray?.Dispose();
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        if (_mutex is not null)
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
        base.OnExit(e);
    }
}
