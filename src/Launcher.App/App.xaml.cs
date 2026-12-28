using System.Diagnostics;
using System.Runtime;
using System.Text.Json.Nodes;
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
/// 默认分成两个进程（settings.separateUiProcess）：
/// - 托盘进程：常驻，只管托盘、热键、提醒和 AI 接口，不加载界面，按热键时拉起界面进程；
/// - 界面进程（带 --ui 启动）：只管窗口，收起后（默认 20 秒，设置里可选）整个退出，界面框架占的内存随进程一起还给系统。
/// 关掉这个设置就回到一个进程：窗口在呼出时才创建，收起后同样时间关掉并回收内存。
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\MyLauncher.SingleInstance";
    private const string ShowEventName = @"Local\MyLauncher.ShowPanel";
    private const string UiMutexName = @"Local\MyLauncher.UiProcess";

    /// <summary>这个进程在做什么。</summary>
    private enum Role { Single, Tray, Ui }
    private Role _role = Role.Single;
    /// <summary>界面在单独的进程里（这个进程是托盘或界面）。</summary>
    public bool SeparateUi => _role != Role.Single;
    private ProcessLink.Server? _link;
    private Mutex? _uiMutex;
    private Process? _uiProcess;
    private JsonObject? _pendingUi; // 托盘进程：界面进程还没起来时，先记下要它做什么

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private TrayIcon? _tray;
    private HotkeyManager? _hotkeys;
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
    private IntPtr _previous; // 呼出前在前台的窗口（托盘进程记下，随请求交给界面进程）

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 小窗几乎是静态画面，不用显卡渲染：省掉加载显卡驱动和显存缓冲的几十 MB
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception ex) LogError(ex); };
        TaskScheduler.UnobservedTaskException += (_, args) => { LogError(args.Exception); args.SetObserved(); };

        if (e.Args.Contains("--ui")) { StartUiProcess(); return; }

        // 单实例：已经在运行时，通知它呼出面板，然后自己退出
        _mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst)
        {
            // 这个新进程是用户刚点开的，有权把窗口放到前台；先把这个权转出去，常驻的那个才能把界面放到最前面
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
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
            ("打开工作台", () => ShowPanel()), ("打开写作台", () => OpenWriting()), ("看任务", ShowTasks), ("显示或隐藏今日计划", ToggleSticky), ("显示或隐藏悬浮球", ToggleBall), ("", null),
            ("打开配置文件", OpenConfigFile), ("打开数据文件夹", OpenDataFolder), ("重新加载配置", () => ReloadConfig(showSuccess: true)), ("", null),
            ("退出", Shutdown),
        ]);
        _tray.Clicked += () => ShowPanel();
        _tray.BalloonClicked += () => _onBalloon?.Invoke();
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            OnError(args.Exception);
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
        Api.RequestHandled += () => OnUi(NoteActivity);
        Hub.Tasks.Changed += () => OnUi(NoteActivity);
        _trim = Timer(30, () => { _trim.Stop(); if (_window is null) TrimMemory(); });
        _release = Timer(20, () => { _release.Stop(); ReleaseWindow(); });
        // 提醒不再每 20 秒查一次：算好下一条的时间，到点再醒。任务变了、电脑醒来、改了系统时间都重算
        _reminders = Timer(60, Remind);
        Hub.Tasks.Changed += () => OnUi(ScheduleReminders);
        _tray.ClockChanged += () => OnUi(ScheduleReminders);
        // 接口改了任务，告诉界面进程（开着的话）重新读
        Hub.Tasks.Changed += () => OnUi(() => { if (_role == Role.Tray && _uiReady) ProcessLink.Post(ProcessLink.UiPipe, new JsonObject { ["op"] = "tasks-changed" }); });

        ReloadConfig(showSuccess: false, isStartup: true);
        WatchConfigFile();
        ScheduleReminders();
        _role = Hub.Config.Settings.SeparateUiProcess ? Role.Tray : Role.Single;
        // 桌面便利贴常驻在这个进程里（界面进程会退出，便利贴要一直在）
        ApplySticky();
        ApplyBall();
        Hub.ConfigChanged += () => OnUi(() => { ApplySticky(); ApplyBall(); });
        Hub.Daily.Changed += _ => OnUi(NoteActivity);
        if (_role == Role.Tray)
            _link = new ProcessLink.Server(ProcessLink.TrayPipe,
                req => Dispatcher.Invoke(() => FromUi(req), DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(3)));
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
        if (_role == Role.Tray) { SendToUi(new JsonObject { ["op"] = "toggle" }); return; }
        if (_window is { IsVisible: true, IsActive: true }) HidePanel();
        else ShowPanel();
    }

    public void ShowPanel(string? page = null)
    {
        if (_role == Role.Tray) { SendToUi(new JsonObject { ["op"] = "show", ["page"] = page }); return; }
        // 点托盘图标时窗口会先因为失去焦点收起，这一下应该算“收起”，不再弹出来
        if (page is null && _window is { IsVisible: false } && DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(250)) return;
        _release.Stop();
        if (_role != Role.Ui) RememberPrevious(); // 界面进程里由托盘进程记下呼出前的窗口，跟着请求一起给过来
        if (_role == Role.Ui)
        {
            // 托盘进程那边可能改过任务、记过次数
            Hub.Tasks.Refresh();
            Hub.Usage.Refresh();
        }
        if (Hub.Config.Settings.IndexStartMenu) StartMenu.RefreshIfStale();
        if (_window is null)
        {
            EnsureTheme();
            _window = new MainWindow(this, _lastPage);
            var opened = _window;
            opened.Closing += (_, args) => { if (ReferenceEquals(_window, opened)) { args.Cancel = true; HidePanel(); } }; // Alt+F4 只是收起
        }
        _window.ShowPanel();
    }

    private void EnsureTheme()
    {
        if (Resources.MergedDictionaries.Count == 0)
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/MyLauncher;component/Views/Theme.xaml", UriKind.Relative) });
    }

    // ---------- 写作台 ----------

    private WritingWindow? _writing;

    /// <summary>打开写作台。给了 docId 就打开那篇；给了 text 就用这段新建一篇（选中的段落送去审稿）。</summary>
    public void OpenWriting(string? docId = null, string? text = null)
    {
        if (_role == Role.Tray) { SendToUi(new JsonObject { ["op"] = "writing", ["doc"] = docId, ["text"] = text }); return; }
        _release.Stop();
        EnsureTheme();
        if (_writing is null)
        {
            var w = new WritingWindow(this);
            w.Closed += (_, _) =>
            {
                if (!ReferenceEquals(_writing, w)) return;
                _writing = null;
                WritingClosed();
                // 工作台也收着的话，照常过一会儿就退出（或回收内存）
                if (_window is not { IsVisible: true }) { _release.Interval = KeepAlive; _release.Start(); }
            };
            _writing = w;
        }
        _writing.Open(docId, text);
        if (_window is { IsVisible: true }) HidePanel();
    }

    /// <summary>
    /// Alt+W：把当前窗口里选中的文字复制出来，呼出工作台进入提问。
    /// 做法是等热键松开后替用户按一下 Ctrl+C，看剪贴板有没有变；复制完把原来剪贴板里的文字放回去。
    /// 没选中文字时就是一个空的提问框。
    /// </summary>
    private async void QuickAsk()
    {
        if (_role == Role.Tray && _uiReady && _uiProcess is { HasExited: false } ui && ForegroundProcess() == ui.Id)
        {
            SendToUi(new JsonObject { ["op"] = "ask" }); // 界面已经在前台：直接进提问
            return;
        }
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
        if (_role == Role.Tray) { SendToUi(new JsonObject { ["op"] = "ask", ["text"] = selected }); return; }
        ShowPanel();
        _window?.StartAsk(selected);
    }

    private static int ForegroundProcess()
    {
        NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out var pid);
        return (int)pid;
    }

    private static bool Down(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    private void RememberPrevious()
    {
        var fg = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        if (fg != IntPtr.Zero && pid != Environment.ProcessId && (_uiProcess is not { HasExited: false } ui || pid != ui.Id)) _previous = fg;
    }

    private void ShowTasks()
    {
        ShowPanel("tasks");
        _window?.GoToTasks();
    }

    private void ShowPlan(string taskId)
    {
        if (_role == Role.Tray) { SendToUi(new JsonObject { ["op"] = "show", ["page"] = "tasks", ["plan"] = taskId }); return; }
        ShowPanel("tasks");
        _window?.OpenPlan(taskId);
    }

    public void HidePanel()
    {
        if (_window is not { IsVisible: true } w) return;
        w.Hide();
        w.OnHidden();
        _hiddenAt = DateTime.UtcNow;
        _release.Interval = KeepAlive;
        _release.Start();
    }

    /// <summary>关掉窗口，压缩托管堆，把用不到的内存还给系统。</summary>
    private void ReleaseWindow()
    {
        if (_window is { IsVisible: true }) return;
        if (_role == Role.Ui && _writing is not null) return;
        if (_role == Role.Ui) { ExitUiProcess(); return; }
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
            TrimMemory();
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

    // ---------- 桌面便利贴 ----------

    private StickyWindow? _sticky;

    /// <summary>按设置显示、隐藏便利贴；已经开着就让它跟上新的设置（置顶、折叠）。</summary>
    private void ApplySticky()
    {
        if (_role == Role.Ui) return;
        var on = Hub.Config.Settings.Sticky.Show && !Hub.Config.Settings.Sticky.InBall; // 缩成悬浮球时不显示
        if (on && _sticky is null)
        {
            try
            {
                _sticky = new StickyWindow(Hub, () => ShowPanel(), SaveSticky, id => OpenWriting(id), ShrinkSticky);
                _sticky.Show();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                _sticky = null;
                OnError(ex);
            }
        }
        else if (!on && _sticky is not null)
        {
            var old = _sticky;
            _sticky = null;
            old.Close();
        }
        else _sticky?.ApplySettings();
    }

    private void ToggleSticky() => SaveSticky(s =>
    {
        if (s.InBall) { s.InBall = false; s.Show = true; } // 缩在球里时，“显示”就是展开
        else s.Show = !s.Show;
    });

    // ---------- 悬浮球 ----------

    private FloatBall? _ball;
    /// <summary>缩进球里的东西，最近缩的在最后："sticky"（存在设置里）、"writing"、"panel"（只在这次运行里）。</summary>
    private readonly List<string> _inBall = [];

    /// <summary>有东西缩在球里，或者设置了一直显示，就显示悬浮球。球只在托盘进程（或单进程）里。</summary>
    private void ApplyBall()
    {
        if (_role == Role.Ui) return;
        var s = Hub.Config.Settings;
        if (s.Sticky.InBall && !_inBall.Contains("sticky")) _inBall.Add("sticky");
        if (!s.Sticky.InBall) _inBall.Remove("sticky");
        var on = s.Ball.AlwaysShow || _inBall.Count > 0;
        if (on && _ball is null)
        {
            try
            {
                _ball = new FloatBall(Hub, BallClick, BallMenu, (x, y) => SaveBall(b => { b.X = x; b.Y = y; }));
                _ball.Show();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                _ball = null;
                OnError(ex);
            }
        }
        else if (!on && _ball is not null)
        {
            var old = _ball;
            _ball = null;
            old.Close();
        }
        else _ball?.Refresh();
    }

    /// <summary>点球：最近缩进去的那个展开；什么都没缩，就打开工作台。</summary>
    private void BallClick()
    {
        if (_inBall.Count == 0) { ShowPanel(); return; }
        var last = _inBall[^1];
        _inBall.RemoveAt(_inBall.Count - 1);
        switch (last)
        {
            case "sticky": SaveSticky(s => s.InBall = false); break; // 设置变了会自动刷新球和便利贴
            case "writing": OpenWriting(); ApplyBall(); break;
            default: ShowPanel(); ApplyBall(); break;
        }
    }

    private IEnumerable<(string, Action)> BallMenu()
    {
        var s = Hub.Config.Settings;
        yield return ("打开工作台", () => { _inBall.Remove("panel"); ShowPanel(); ApplyBall(); });
        yield return (s.Sticky.InBall ? "展开今日计划" : s.Sticky.Show ? "今日计划缩进球里" : "显示今日计划",
            () => SaveSticky(x => { if (x.InBall) x.InBall = false; else if (x.Show) x.InBall = true; else x.Show = true; }));
        yield return ("打开写作台", () => { _inBall.Remove("writing"); OpenWriting(); ApplyBall(); });
        yield return ("", () => { });
        yield return (s.Ball.AlwaysShow ? "没东西缩着时不显示球" : "一直显示悬浮球", () => SaveBall(b => b.AlwaysShow = !b.AlwaysShow));
    }

    private void ToggleBall()
    {
        if (_ball is not null && _inBall.Count > 0) { BallClick(); return; } // 有东西缩着：先展开
        SaveBall(b => b.AlwaysShow = !(_ball is not null));
    }

    private void SaveBall(Action<Launcher.Core.Models.BallSettings> change)
    {
        try { Hub.UpdateConfig(c => change(c.Settings.Ball)); }
        catch (Exception ex) when (ex is IOException or ConfigException or UnauthorizedAccessException) { Balloon("悬浮球的设置没存上", ex.Message, isError: true); }
    }

    private void ShrinkSticky() => SaveSticky(s => s.InBall = true);

    /// <summary>某个窗口缩进球里。写作台和工作台在界面进程里，要告诉托盘进程。</summary>
    public void ShrinkToBall(string what)
    {
        if (_role == Role.Ui) { ProcessLink.Post(ProcessLink.TrayPipe, new JsonObject { ["op"] = "shrunk", ["what"] = what }); return; }
        _inBall.Remove(what);
        _inBall.Add(what);
        ApplyBall();
    }

    /// <summary>写作台关掉了，球里就不该再有它。</summary>
    public void WritingClosed()
    {
        if (_role == Role.Ui) { ProcessLink.Post(ProcessLink.TrayPipe, new JsonObject { ["op"] = "writing-closed" }); return; }
        if (_inBall.Remove("writing")) ApplyBall();
    }

    private void SaveSticky(Action<Launcher.Core.Models.StickySettings> change)
    {
        try { Hub.UpdateConfig(c => change(c.Settings.Sticky)); }
        catch (Exception ex) when (ex is IOException or ConfigException or UnauthorizedAccessException) { Balloon("便利贴的设置没存上", ex.Message, isError: true); }
    }

    // ---------- 收内存 ----------

    private DispatcherTimer _trim = null!;

    /// <summary>收起后界面保留多久（设置里选），到时候界面进程退出，或者一个进程时关掉窗口。</summary>
    private TimeSpan KeepAlive => TimeSpan.FromSeconds(Math.Clamp(Hub.Config.Settings.UiKeepAliveSeconds, 1, 3600));

    /// <summary>
    /// 没有窗口时（托盘进程，或者一个进程时窗口已经关了），复制了东西、接口来过请求、界面进程来问过话，
    /// 都会用掉一点内存。忙完 30 秒没再动，就回收一次，常驻时不会越用越大。
    /// </summary>
    private void NoteActivity()
    {
        if (_role == Role.Ui || _window is not null || _trim is null) return;
        _trim.Stop();
        _trim.Start();
    }

    /// <summary>丢掉缓存，压缩托管堆，把用不到的内存还给系统。</summary>
    private void TrimMemory()
    {
        // 搜索时攒下的缓存也一起丢掉，下次呼出再算
        SearchMatcher.ClearCache();
        Views.Frost.Clear();
        IconFiles.ReleaseIdle();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), -1, -1);
    }

    // ---------- 两个进程：托盘这边 ----------

    private bool _uiReady;       // 界面进程已经起来、打过招呼，现在能直接说话（说了再见就不算）
    private bool _uiGreeted;     // 这个界面进程打过招呼没有（说了再见也算打过）
    private int _uiQuickExits;   // 界面进程没打招呼就退了几次，太多就改回单进程

    /// <summary>托盘进程：让界面进程做事。界面进程没开就拉起来，开着就直接说。</summary>
    private void SendToUi(JsonObject request)
    {
        RememberPrevious();
        request["previous"] = _previous.ToInt64();
        // 托盘刚收到热键或点击，有权把窗口放到前台；把这个权转给界面进程
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        if (_uiProcess is { HasExited: false })
        {
            if (!_uiReady) { _pendingUi = request; return; } // 还在启动，打招呼时再给它
            var line = request.ToJsonString();
            _ = Task.Run(() =>
            {
                if (ProcessLink.Call(ProcessLink.UiPipe, request) is not null) return;
                // 没说上（界面进程正在退出）：记下来，等它退完再拉一个新的
                Dispatcher.BeginInvoke(() =>
                {
                    _pendingUi = JsonNode.Parse(line) as JsonObject;
                    if (_uiProcess is not { HasExited: false }) SpawnUi();
                });
            });
            return;
        }
        _pendingUi = request;
        SpawnUi();
    }

    private void SpawnUi()
    {
        if (_uiProcess is { HasExited: false }) return;
        try
        {
            var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--ui") { UseShellExecute = false })
                    ?? throw new InvalidOperationException("没能启动界面进程");
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => Dispatcher.BeginInvoke(() => OnUiExited(p));
            _uiProcess = p;
            _uiReady = false;
            _uiGreeted = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _pendingUi = null;
            FallBackToSingle("界面进程打不开：" + ex.Message);
        }
    }

    private void OnUiExited(Process p)
    {
        if (!ReferenceEquals(p, _uiProcess)) { p.Dispose(); return; }
        var greeted = _uiGreeted;
        _uiProcess = null;
        _uiReady = false;
        p.Dispose();
        if (!greeted && ++_uiQuickExits >= 3) { FallBackToSingle("界面进程连着几次没打开"); return; }
        if (_pendingUi is not null) SpawnUi();
        else NoteActivity();
    }

    /// <summary>界面进程起不来时，这次运行先改回一个进程，至少能用。</summary>
    private void FallBackToSingle(string why)
    {
        _role = Role.Single;
        _link?.Dispose();
        _link = null;
        var pending = _pendingUi;
        _pendingUi = null;
        Balloon("界面先在托盘进程里打开", why + "。这次先用一个进程，可以在设置的“启动和收起”里关掉“界面单独一个进程”。", isError: true);
        ShowPanel((string?)pending?["page"]);
    }

    /// <summary>托盘进程：界面进程问过来的事。在托盘的界面线程上执行。</summary>
    private JsonObject? FromUi(JsonObject req)
    {
        NoteActivity();
        switch ((string?)req["op"])
        {
            case "hello":
                _uiReady = true;
                _uiGreeted = true;
                _uiQuickExits = 0;
                var request = _pendingUi ?? new JsonObject { ["op"] = "show", ["previous"] = _previous.ToInt64() };
                _pendingUi = null;
                return new JsonObject { ["request"] = JsonNode.Parse(request.ToJsonString()), ["lastPage"] = _lastPage };
            case "bye":
                OnUi(() => { if (_inBall.Remove("writing") | _inBall.Remove("panel")) ApplyBall(); }); // 界面进程退了，写作台也就不在了
                _uiReady = false; // 它要退了，之后的请求先记着，等它退完再拉新的
                _lastPage = (string?)req["page"];
                return null;
            case "notify":
                Balloon((string?)req["title"] ?? "", (string?)req["text"] ?? "", req["error"]?.GetValue<bool>() == true,
                    page: (string?)req["page"], plan: (string?)req["plan"], errorLog: req["errorLog"]?.GetValue<bool>() == true);
                return null;
            case "tasks-changed":
                if (Hub.Tasks.Refresh() is false) ScheduleReminders(); // 读到了新的会通过 Changed 重排提醒
                return null;
            case "shrunk":
                var what = (string?)req["what"];
                if (what is "writing" or "panel") OnUi(() => ShrinkToBall(what));
                return null;
            case "writing-closed":
                OnUi(WritingClosed);
                return null;
            case "apply-api":
                if (ChangedOutside()) ReloadConfig(showSuccess: false); else ApplyApi();
                return ApiJson();
            case "api":
                return ApiJson();
            case "reset-token":
                Api.ResetToken();
                return ApiJson();
            case "memory":
                var m = Sample();
                using (var me = Process.GetCurrentProcess())
                    return new JsonObject
                    {
                        ["ws"] = m.WorkingSet, ["private"] = m.Private, ["managed"] = m.Managed, ["committed"] = m.Committed,
                        ["threads"] = me.Threads.Count, ["handles"] = me.HandleCount,
                        ["uptime"] = (DateTime.Now - me.StartTime).TotalSeconds,
                    };
            default:
                return new JsonObject { ["error"] = "不认识的请求" };
        }
    }

    private JsonObject ApiJson() => new() { ["running"] = Api.Running, ["port"] = Api.Port, ["error"] = Api.Error };

    // ---------- 两个进程：界面这边 ----------

    private void StartUiProcess()
    {
        _role = Role.Ui;
        _uiMutex = new Mutex(false, UiMutexName);
        bool owns;
        try { owns = _uiMutex.WaitOne(TimeSpan.FromSeconds(5)); } // 上一个界面进程可能还在退
        catch (AbandonedMutexException) { owns = true; }
        if (!owns) { _uiMutex.Dispose(); _uiMutex = null; Shutdown(); return; }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            OnError(args.Exception);
        };
        Hub = new LauncherHub(new ConfigService());
        IconFiles = new IconService(Hub.ConfigFile.DataDirectory);
        Api = new ApiServer(Hub); // 只用来读令牌，接口在托盘进程里开
        Hub.ConfigChanged += () => OnUi(() => _window?.Refresh());
        Hub.Tasks.Changed += () => OnUi(() => _window?.RefreshTasks());
        Hub.Tasks.Changed += () => ProcessLink.Post(ProcessLink.TrayPipe, new JsonObject { ["op"] = "tasks-changed" });
        Hub.Scripts.Changed += run => OnUi(() => OnScriptChanged(run));
        Hub.NotifyRequested += (title, text) => OnUi(() => Balloon(title, text));
        IconFiles.IconReady += id => OnUi(() => _window?.OnIconReady(id));
        _release = Timer(20, () => { _release.Stop(); ReleaseWindow(); });

        try { Hub.Reload(); }
        catch (ConfigException) { Hub.UseFallback(ConfigService.Parse(DefaultConfig.Json).Config); } // 配置出错由托盘进程提示
        WatchConfigFile();

        var hello = ProcessLink.Call(ProcessLink.TrayPipe, new JsonObject { ["op"] = "hello", ["pid"] = Environment.ProcessId }, 3000);
        _lastPage = (string?)hello?["lastPage"];
        // 打完招呼再开始听，免得同一个请求从两条路各来一次
        _link = new ProcessLink.Server(ProcessLink.UiPipe, FromTray);
        HandleUiRequest(hello?["request"] as JsonObject ?? new JsonObject { ["op"] = "show" });
        if (_window is not { IsVisible: true }) { _release.Interval = KeepAlive; _release.Start(); } // 万一什么都没显示，也按收起算
    }

    /// <summary>界面进程：托盘进程说过来的事。在管道线程上收到，回界面线程做。</summary>
    private JsonObject? FromTray(JsonObject req)
    {
        var copy = JsonNode.Parse(req.ToJsonString()) as JsonObject ?? new JsonObject();
        Dispatcher.BeginInvoke(() => HandleUiRequest(copy));
        return null;
    }

    private void HandleUiRequest(JsonObject req)
    {
        if (req["previous"] is JsonValue v && v.TryGetValue<long>(out var h) && h != 0) _previous = new IntPtr(h);
        switch ((string?)req["op"])
        {
            case "quit":
                Hub.Scripts.StopAll();
                Shutdown();
                break;
            case "toggle":
                TogglePanel();
                break;
            case "ask":
                var text = (string?)req["text"];
                if (text is null && _window is { IsVisible: true, IsActive: true }) { _window.StartAsk(null); break; }
                ShowPanel();
                _window?.StartAsk(text);
                break;
            case "tasks-changed":
                Hub.Tasks.Refresh();
                break;
            case "writing":
                OpenWriting((string?)req["doc"], (string?)req["text"]);
                break;
            default: // show
                var page = (string?)req["page"];
                ShowPanel(page);
                if ((string?)req["plan"] is { } plan) _window?.OpenPlan(plan);
                else if (page == "tasks") _window?.GoToTasks();
                break;
        }
    }

    /// <summary>界面进程收起后（默认 20 秒）整个退出；还有脚本在跑就等跑完。</summary>
    private void ExitUiProcess()
    {
        if (_writing is not null) return; // 写作台开着就不退，关掉写作台时会重新计时
        if (Hub.Scripts.Runs.Any(r => r.Running)) { _release.Interval = TimeSpan.FromSeconds(20); _release.Start(); return; }
        if (_window is { } w) _lastPage = w.CurrentPage;
        ProcessLink.Call(ProcessLink.TrayPipe, new JsonObject { ["op"] = "bye", ["page"] = _lastPage }, 1000);
        _link?.Dispose();
        _link = null;
        Shutdown();
    }

    /// <summary>AI 接口现在开着没有。界面进程去问托盘进程。</summary>
    public (bool Running, int Port, string? Error) ApiStatus()
    {
        if (_role != Role.Ui) return (Api.Running, Api.Port, Api.Error);
        var r = ProcessLink.Call(ProcessLink.TrayPipe, new JsonObject { ["op"] = "api" });
        if (r is null) return (false, 0, "托盘进程没有响应");
        return (r["running"]?.GetValue<bool>() == true, r["port"]?.GetValue<int>() ?? 0, (string?)r["error"]);
    }

    public void ResetApiToken()
    {
        if (_role == Role.Ui) { ProcessLink.Call(ProcessLink.TrayPipe, new JsonObject { ["op"] = "reset-token" }); Api.ForgetToken(); }
        else Api.ResetToken();
    }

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
        var (iconFiles, iconBytes) = IconFiles.CacheSize();
        MemorySample? tray = null;
        if (_role == Role.Ui && ProcessLink.Call(ProcessLink.TrayPipe, new JsonObject { ["op"] = "memory" }) is { } t && t["ws"] is not null)
        {
            static long L(JsonNode? n) => n?.GetValue<long>() ?? 0;
            tray = new MemorySample(DateTime.Now, L(t["ws"]), L(t["private"]), L(t["managed"]), L(t["committed"]));
        }
        return new MemoryReport
        {
            Now = Sample(),
            Idle = IdleSample,
            Tray = tray,
            WindowOpen = _window is { IsVisible: true },
            Items = Hub.Config.Items.Count,
            StartMenuItems = StartMenu.Count,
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

    public void Balloon(string title, string text, bool isError = false, Action? click = null, string? page = null, string? plan = null, bool errorLog = false)
    {
        if (_role == Role.Ui)
        {
            // 通知从托盘弹，点一下由托盘进程把界面叫回来
            ProcessLink.Post(ProcessLink.TrayPipe, new JsonObject { ["op"] = "notify", ["title"] = title, ["text"] = text, ["error"] = isError, ["page"] = page, ["plan"] = plan, ["errorLog"] = errorLog });
            return;
        }
        _onBalloon = click ?? (errorLog ? OpenErrorLog : plan is not null ? () => ShowPlan(plan) : page == "tasks" ? ShowTasks : () => ShowPanel());
        _tray?.ShowBalloon(title, text, isError);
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
        NoteActivity();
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
                Balloon(run.ExitCode == 0 ? "有一步等你决定" : "AI 运行失败", run.Name, run.ExitCode != 0, plan: taskId);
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
        if (_role == Role.Ui)
        {
            // 热键、接口和配置出错的提示都归托盘进程，界面进程只换成新配置
            try { Hub.Reload(); } catch (ConfigException) { }
            return;
        }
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
        if (result.Warnings.Count > 0) Balloon("配置里有几处要留意", string.Join("；", result.Warnings), isError: true, click: OpenConfigFile);
        else if (result.CreatedDefault || showSuccess || isStartup && _hotkey is not null)
            Balloon(showSuccess ? "配置已重新加载" : "MyLauncher 已在托盘运行", $"按 {_hotkey ?? "托盘图标"} 打开工作台。");
    }

    public void ApplyApi()
    {
        if (_role == Role.Ui) { ProcessLink.Call(ProcessLink.TrayPipe, new JsonObject { ["op"] = "apply-api" }); return; }
        var s = Hub.Config.Settings.Api;
        var before = Api.Error;
        Api.Apply(s.Enabled, s.Port);
        if (Api.Error is { } error && error != before) Balloon("AI 接口没有打开", error + "。可以在 config.json 里换 settings.api.port。", isError: true, click: OpenConfigFile);
    }

    private void RegisterHotkey(string hotkey, bool notify)
    {
        if (_hotkeys is null || _tray is null) return;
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

    // ---------- 出错 ----------

    private string ErrorLogPath => Path.Combine(Hub?.ConfigFile.DataDirectory
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyLauncher"), "error.log");

    public void OpenErrorLog()
    {
        if (File.Exists(ErrorLogPath) && ShellOpen(ErrorLogPath)) return;
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{ErrorLogPath}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { OpenDataFolder(); }
    }

    /// <summary>把出错的完整经过（哪一行代码）记到数据文件夹的 error.log，超过 200 KB 只留后一半。</summary>
    private void LogError(Exception ex)
    {
        try
        {
            var path = ErrorLogPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > 200_000)
            {
                var old = File.ReadAllText(path);
                File.WriteAllText(path, old[(old.Length / 2)..]);
            }
            var version = typeof(App).Assembly.GetName().Version?.ToString(3);
            File.AppendAllText(path, $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {(_role == Role.Ui ? "界面进程" : _role == Role.Tray ? "托盘进程" : "单进程")}  MyLauncher {version}  {Environment.OSVersion.VersionString}\n{ex}\n\n");
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 界面线程上没接住的错误。记下来、弹通知；如果是排版或绘制时出的错，窗口会画不出来（黑屏），
    /// 这时把窗口扔掉，下次按热键重新建一个干净的。
    /// </summary>
    private void OnError(Exception ex)
    {
        LogError(ex);
        var trace = ex.ToString();
        var broken = trace.Contains("ContextLayoutManager") || trace.Contains("UIElement.Measure") || trace.Contains("UIElement.Arrange")
                     || trace.Contains("OnRender") || trace.Contains("MediaContext.RenderMessageHandler");
        var tail = broken && _window is not null ? "窗口先关掉了，再按一次热键会重新打开。" : "";
        Balloon("MyLauncher 出错了", $"{ex.Message}{(tail.Length > 0 ? "\n" + tail : "")}\n点这里看 error.log（数据文件夹里），可以发给我。", isError: true, errorLog: true);
        if (!broken || _window is not { } w) return;
        _window = null;
        Dispatcher.BeginInvoke(() =>
        {
            try { w.Hide(); w.Close(); } catch (InvalidOperationException) { }
            if (_role == Role.Ui) ExitUiProcess();
        });
    }

    private static bool ShellOpen(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); return true; }
        catch { return false; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 托盘退出时让界面进程也退出
        if (_role == Role.Tray && _uiProcess is { HasExited: false }) ProcessLink.Call(ProcessLink.UiPipe, new JsonObject { ["op"] = "quit" }, 800);
        _link?.Dispose();
        if (_uiMutex is not null) { try { _uiMutex.ReleaseMutex(); } catch (ApplicationException) { } _uiMutex.Dispose(); }
        _sticky?.Close();
        _ball?.Close();
        _watcher?.Dispose();
        Api?.Dispose();
        Hub?.Scripts.StopAll();
        _hotkeys?.Dispose();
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
