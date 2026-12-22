using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Launcher.App.Interop;
using Launcher.App.Services;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;

namespace Launcher.App.Views;

/// <summary>
/// 工作台窗口：鼠标所在显示器正中的小窗（默认 960×600），里面只有一个 WebView2。
/// 网页和这里通过 postMessage 传 JSON，具体消息见 <see cref="WorkbenchBridge"/>。
/// </summary>
public partial class Workbench : Window
{
    public const string AppHost = "app.mylauncher.local";

    private readonly WorkbenchBridge _bridge;
    private bool _allowClose;
    private bool _ready;
    private int _modalDepth;

    public Workbench(WorkbenchBridge bridge)
    {
        InitializeComponent();
        _bridge = bridge;
        _bridge.Attach(this);
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 90, 102, 201); // 和默认背景同色，避免加载时闪白
        SourceInitialized += (_, _) =>
        {
            // Windows 11 上让无边框窗口也有系统圆角（Windows 10 不支持，会是直角）
            var hwnd = new WindowInteropHelper(this).Handle;
            var round = NativeMethods.DWMWCP_ROUND;
            try { NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        };
    }

    /// <summary>程序启动时调用：先在屏幕外显示一次，让 WebView2 加载好页面，之后呼出就是瞬间的。</summary>
    public async Task PreloadAsync(string dataDirectory)
    {
        Show();
        try
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyLauncher", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await Web.EnsureCoreWebView2Async(env);

            var core = Web.CoreWebView2;
            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            core.SetVirtualHostNameToFolderMapping(AppHost, webRoot, CoreWebView2HostResourceAccessKind.Deny);
            var publicData = Path.Combine(dataDirectory, "web");
            Directory.CreateDirectory(publicData);
            // 只开放 web 子目录（图标缓存、壁纸），config.json 不在里面
            core.SetVirtualHostNameToFolderMapping(IconService.WebHost, publicData, CoreWebView2HostResourceAccessKind.Allow);

            core.Settings.AreDefaultContextMenusEnabled = false; // 右键菜单由网页自己画
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
#if DEBUG
            core.Settings.AreDevToolsEnabled = true;  // Debug 版按 F12 调样式
#else
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false; // 屏蔽 F5 刷新、Ctrl+P 打印等浏览器快捷键
#endif
            core.NavigationStarting += (_, e) =>
            {
                // 只允许加载自己的页面，网页里的链接一律交给系统浏览器
                if (!e.Uri.StartsWith($"https://{AppHost}/", StringComparison.OrdinalIgnoreCase))
                    e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += OnWebMessage;

            core.Navigate($"https://{AppHost}/index.html");
            _ready = true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowError("没有找到 Microsoft Edge WebView2 运行时。\nWindows 11 一般自带；Windows 10 请到微软官网下载安装 “WebView2 Runtime”，装好后重新打开 MyLauncher。");
        }
        catch (Exception ex)
        {
            ShowError("工作台界面加载失败：" + ex.Message);
        }
        finally
        {
            Hide();
        }
    }

    private void ShowError(string message)
    {
        Web.Visibility = Visibility.Collapsed;
        ErrorText.Text = message + "\n\n按 Esc 或点任意位置收起。";
        ErrorText.Visibility = Visibility.Visible;
        MouseLeftButtonDown += (_, _) => HidePanel();
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) HidePanel(); };
    }

    public void Toggle()
    {
        if (IsVisible && IsActive) HidePanel();
        else ShowPanel();
    }

    /// <summary>在鼠标所在的显示器正中呼出。</summary>
    public void ShowPanel(string? groupId = null)
    {
        if (!IsVisible) Show();
        ApplyGeometry();
        var hwnd = new WindowInteropHelper(this).Handle;
        Activate();
        NativeMethods.SetForegroundWindow(hwnd);

        if (_ready)
        {
            Web.Focus();
            Post(new JsonObject { ["type"] = "shown", ["group"] = groupId });
        }
        else
        {
            Focus();
        }
    }

    /// <summary>按设置里的宽高，把窗口放到鼠标所在显示器的工作区正中（略偏上）。</summary>
    public void ApplyGeometry()
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var cursor = Forms.Cursor.Position;
        var area = Forms.Screen.FromPoint(cursor).WorkingArea; // 物理像素，已去掉任务栏

        var scale = 1.0;
        try
        {
            var monitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = cursor.X, Y = cursor.Y }, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
                scale = dpiX / 96.0;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }

        var width = (int)Math.Min(_bridge.WindowWidth * scale, area.Width - 32);
        var height = (int)Math.Min(_bridge.WindowHeight * scale, area.Height - 32);
        var x = area.X + (area.Width - width) / 2;
        var y = area.Y + (int)((area.Height - height) * 0.42);

        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, width, height, NativeMethods.SWP_SHOWWINDOW);
    }

    public void HidePanel()
    {
        if (!IsVisible) return;
        Hide();
        if (_ready) Post(new JsonObject { ["type"] = "hidden" });
    }

    /// <summary>弹出系统对话框（选壁纸、选程序）期间不要因为失去焦点就收起。</summary>
    public T RunModal<T>(Func<T> show)
    {
        _modalDepth++;
        try { return show(); }
        finally
        {
            _modalDepth--;
            Activate();
            if (_ready) Web.Focus();
        }
    }

    public void Post(JsonNode message)
    {
        if (!_ready || Web.CoreWebView2 is null) return;
        Web.CoreWebView2.PostWebMessageAsJson(message.ToJsonString());
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // 只接受自己页面发来的消息
        if (!e.Source.StartsWith($"https://{AppHost}/", StringComparison.OrdinalIgnoreCase)) return;
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(e.WebMessageAsJson);
        }
        catch (JsonException)
        {
            return;
        }
        if (message is not JsonObject obj) return;

        if ((string?)obj["type"] == "dropFiles")
        {
            // 拖进来的文件：网页拿不到真实路径，路径在 AdditionalObjects 里
            var paths = new System.Collections.Generic.List<string>();
            var objects = e.AdditionalObjects;
            if (objects is not null)
                for (var i = 0; i < objects.Count; i++)
                    if (objects[i] is CoreWebView2File file && !string.IsNullOrEmpty(file.Path))
                        paths.Add(file.Path);
            _bridge.AddDropped(paths, (string?)obj["group"]);
            return;
        }
        _bridge.Handle(obj);
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_modalDepth == 0 && _bridge.HideOnBlur && IsVisible)
            HidePanel();
    }

    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true; // Alt+F4 只是收起
            HidePanel();
        }
        base.OnClosing(e);
    }
}
