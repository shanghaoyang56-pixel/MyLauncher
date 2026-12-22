using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Launcher.App.Hotkeys;
using Launcher.App.Services;
using Launcher.App.Views;
using Launcher.Core.Services;

namespace Launcher.App;

/// <summary>
/// 程序入口：单实例、托盘、全局热键、读取配置并在文件被修改后自动重新加载。
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\MyLauncher.SingleInstance";
    private const string ShowEventName = @"Local\MyLauncher.ShowPanel";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;

    private ConfigService _configService = null!;
    private IconService _icons = null!;
    private WorkbenchBridge _bridge = null!;
    private Workbench _panel = null!;
    private TrayIcon _tray = null!;
    private HotkeyManager _hotkeys = null!;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _reloadTimer;
    private string? _registeredToggleHotkey;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 单实例：已经在运行时，通知它呼出面板，然后自己退出
        _mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ShowEventName);
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(() => _panel.ShowPanel()), null, Timeout.Infinite, executeOnlyOnce: false);

        DispatcherUnhandledException += (_, args) =>
        {
            _tray?.ShowBalloon("MyLauncher 出错了", args.Exception.Message, isError: true);
            args.Handled = true;
        };

        _configService = new ConfigService();
        Directory.CreateDirectory(_configService.DataDirectory);
        _icons = new IconService(_configService.DataDirectory);
        _bridge = new WorkbenchBridge(_configService, new LaunchService(), _icons, new WidgetStore(_configService.DataDirectory));
        _bridge.OpenConfigRequested += OpenConfigFile;
        _panel = new Workbench(_bridge);

        _tray = new TrayIcon();
        _tray.ShowPanelRequested += () => _panel.ShowPanel();
        _tray.TogglePanelRequested += () => _panel.ShowPanel(); // 点托盘时面板已因失去焦点收起，所以这里只呼出
        _tray.OpenConfigRequested += OpenConfigFile;
        _tray.OpenDataFolderRequested += () => ShellOpen(_configService.DataDirectory);
        _tray.ReloadRequested += () => ReloadConfig(showSuccess: true);
        _tray.ExitRequested += () => Shutdown();

        _hotkeys = new HotkeyManager();

        ReloadConfig(showSuccess: false, isStartup: true);
        WatchConfigFile();
        _ = _panel.PreloadAsync(_configService.DataDirectory);
    }

    /// <summary>读取 config.json 并刷新界面和热键。JSON 写错时保留上一次能用的配置。</summary>
    private void ReloadConfig(bool showSuccess, bool isStartup = false)
    {
        ConfigLoadResult result;
        try
        {
            result = _configService.Load();
        }
        catch (ConfigException ex)
        {
            _tray.ShowBalloon("配置文件有错误", ex.Message, isError: true);
            if (isStartup)
            {
                // 启动时就读不了：先用默认配置跑起来，面板底部提示错误
                var fallback = ConfigService.Parse(DefaultConfig.Json);
                _bridge.ApplyConfig(fallback.Config, [ex.Message + "（现在显示的是默认配置，改好保存后会自动重新加载）"]);
                RegisterToggleHotkey(fallback.Config.Settings.Hotkeys.TogglePanel, notify: true);
            }
            return;
        }

        _bridge.ApplyConfig(result.Config, result.Warnings);
        RegisterToggleHotkey(result.Config.Settings.Hotkeys.TogglePanel, notify: isStartup || showSuccess);

        if (result.CreatedDefault)
            _tray.ShowBalloon("已生成默认配置", $"配置文件在 {_configService.ConfigPath}，右键托盘图标可以打开它。");
        else if (isStartup && _registeredToggleHotkey is not null)
            _tray.ShowBalloon("MyLauncher 已在托盘运行", $"按 {_registeredToggleHotkey} 呼出面板。");
        else if (showSuccess)
            _tray.ShowBalloon("配置已重新加载", result.Warnings.Count > 0 ? string.Join("；", result.Warnings) : "没有发现问题。",
                isError: result.Warnings.Count > 0);
    }

    private void RegisterToggleHotkey(string hotkey, bool notify)
    {
        if (string.Equals(hotkey, _registeredToggleHotkey, StringComparison.OrdinalIgnoreCase))
            return;

        _hotkeys.UnregisterAll();
        _registeredToggleHotkey = null;

        if (_hotkeys.Register(hotkey, () => _panel.Toggle(), out var error))
        {
            _registeredToggleHotkey = hotkey;
            _tray.SetTooltip($"MyLauncher（{hotkey} 呼出）");
        }
        else
        {
            _tray.SetTooltip("MyLauncher（热键未生效，点击图标呼出）");
            if (notify)
                _tray.ShowBalloon("全局热键没有生效", $"{error}。可以在 config.json 的 settings.hotkeys.togglePanel 换一个，或者先点托盘图标呼出。", isError: true);
        }
    }

    /// <summary>监视 config.json，手动改完保存后 400 毫秒自动重新加载。</summary>
    private void WatchConfigFile()
    {
        _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            ReloadConfig(showSuccess: false);
        };

        _watcher = new FileSystemWatcher(_configService.DataDirectory, "config.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler onChange = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _reloadTimer.Stop();
            _reloadTimer.Start();
        });
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Renamed += (s, e) => onChange(s, e);
    }

    private void OpenConfigFile()
    {
        if (!ShellOpen(_configService.ConfigPath))
        {
            // 没有关联 .json 的程序时用记事本打开
            try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_configService.ConfigPath}\"") { UseShellExecute = true }); }
            catch (Exception ex) { _tray.ShowBalloon("打不开配置文件", ex.Message, isError: true); }
        }
    }

    private static bool ShellOpen(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch
        {
            return false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watcher?.Dispose();
        _hotkeys?.Dispose();
        _icons?.Dispose();
        _tray?.Dispose();
        _panel?.CloseForExit();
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
