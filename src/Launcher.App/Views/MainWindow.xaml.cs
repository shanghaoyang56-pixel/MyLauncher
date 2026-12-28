using System.Windows.Interop;
using System.Windows.Threading;
using Launcher.App.Interop;
using Launcher.App.Services;

namespace Launcher.App.Views;

/// <summary>
/// 工作台小窗。呼出时创建，收起一会儿后由 App 整个关掉释放内存，所以这里不保存任何重要状态。
/// 按内容拆成几个文件：Items（图标和搜索）、Tasks（任务）、Sheets（右侧面板）。
/// </summary>
public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly LauncherHub _hub;
    private readonly IconService _icons;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _toastTimer = new();
    private string _page = "";              // 当前分区 id，任务页是 TasksPage
    private string? _wallpaperShown;
    private int _modalDepth;
    private const string TasksPage = "\0tasks";

    public MainWindow(App app, string? page)
    {
        _app = app;
        _hub = app.Hub;
        _icons = app.IconFiles;
        InitializeComponent();
        _page = page ?? "";
        if (_page.StartsWith(PlanPrefix)) (_page, _planId) = (TasksPage, _page[PlanPrefix.Length..]);

        SourceInitialized += (_, _) =>
        {
            // Windows 11 上让无边框窗口也有系统圆角（Windows 10 不支持，会是直角）
            var round = NativeMethods.DWMWCP_ROUND;
            try { _ = NativeMethods.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int)); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        };
        _clock.Tick += (_, _) => Tick();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        Deactivated += (_, _) => { if (_modalDepth == 0 && _hub.Config.Settings.HideOnBlur && IsVisible) _app.HidePanel(); };
        Scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; CloseSheet(); };
        Results.MouseLeftButtonDown += (_, e) => e.Handled = true;
        GridScroll.ScrollChanged += (_, _) => FadeBottom();
        Tiles.SizeChanged += (_, _) => Recenter();
        SizeChanged += (_, _) => Recenter();
        // 鼠标靠近左边时显示分区栏
        PreviewMouseMove += (_, e) => ShowRail(e.GetPosition(this).X < (RailHost.IsVisible ? 76 : 48));
        MouseLeave += (_, _) => ShowRail(false);
        SetUpItems();
        SetUpPaging();
        Refresh();
    }

    public string CurrentPage => _planId is null || _page != TasksPage ? _page : PlanPrefix + _planId;

    // ---------- 显示和位置 ----------

    public void ShowPanel()
    {
        ApplyGeometry();
        Show();
        Activate();
        NativeMethods.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        Tick();
        _clock.Start();
        RefreshGreeting();
        RefreshAnniversary();  // 过了零点，月历、天数要换
        if (_hub.Config.Settings.ShowCountdown) RefreshCountdown();
        RefreshTasks(); // 日期可能变了
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public void OnHidden()
    {
        _clock.Stop();
        CloseSheet();
        SearchBox.Clear();
        Toast.Visibility = Visibility.Collapsed;
    }

    /// <summary>按设置里的宽高，放到鼠标所在显示器工作区正中（略偏上）。</summary>
    public void ApplyGeometry()
    {
        var s = _hub.Config.Settings;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.GetCursorPos(out var cursor);
        var monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return;
        var scale = 1.0;
        try { if (NativeMethods.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0) scale = dpi / 96.0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }

        // 拖动过就放到同样的相对位置，否则正中略偏上
        double px = Math.Clamp(s.WindowX ?? 0.5, 0, 1), py = Math.Clamp(s.WindowY ?? 0.42, 0, 1);
        var area = info.rcWork;
        int areaW = area.Right - area.Left, areaH = area.Bottom - area.Top;
        var w = (int)Math.Min(s.WindowWidth * scale, areaW - 32);
        var h = (int)Math.Min(s.WindowHeight * scale, areaH - 32);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, area.Left + (int)((areaW - w) * px), area.Top + (int)((areaH - h) * py), w, h, 0);
    }

    /// <summary>按住空白处拖动窗口，双击空白处回到正中。按钮、输入框会先处理掉鼠标，不会走到这里。</summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.Handled || e.ButtonState != MouseButtonState.Pressed) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            SaveSettings(x => x.WindowX = x.WindowY = null);
            ApplyGeometry();
            return;
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!NativeMethods.GetWindowRect(hwnd, out var before)) return;
        DragMove(); // 松开鼠标才返回
        if (!NativeMethods.GetWindowRect(hwnd, out var r) || r.Left == before.Left && r.Top == before.Top) return;

        var middle = new NativeMethods.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromPoint(middle, NativeMethods.MONITOR_DEFAULTTONEAREST), ref info)) return;
        var a = info.rcWork;
        static double Ratio(int at, int from, int free) => free <= 0 ? 0.5 : Math.Round(Math.Clamp((double)(at - from) / free, 0, 1), 4);
        SaveSettings(x =>
        {
            x.WindowX = Ratio(r.Left, a.Left, a.Right - a.Left - (r.Right - r.Left));
            x.WindowY = Ratio(r.Top, a.Top, a.Bottom - a.Top - (r.Bottom - r.Top));
        });
    }

    /// <summary>
    /// 图标不多、下面空出一大片时，把问候、搜索框和网格整块往下挪，放到窗口中间。
    /// 只按网格本身的高度算，挪动不会改变网格高度，不会来回跳。任务页不挪。
    /// </summary>
    private void Recenter()
    {
        double shift = 0;
        if (GridScroll.Visibility == Visibility.Visible && Tiles.ActualHeight > 0 && ActualHeight > 0)
            shift = Math.Clamp((ActualHeight - HeadRow.Height.Value - Tiles.ActualHeight - 40) / 2, 0, 120);
        shift = Math.Round(shift);
        var side = SideMargin;
        if (Math.Abs(Column.Margin.Top - shift) >= 1 || Column.Margin.Left != side) Column.Margin = new Thickness(side, shift, side, 0);
    }

    /// <summary>分区栏一直显示时，两边多留一点，图标不会被它挡住。</summary>
    private double SideMargin => _hub.Config.Settings.Sidebar == "always" ? 80 : 56;


    /// <summary>下面还有图标没显示完时，底部才淡出。按窗口高度算，和内容多少无关。</summary>
    private void FadeBottom()
    {
        var more = GridScroll.ScrollableHeight - GridScroll.VerticalOffset > 12;
        double h = GridScroll.ActualHeight;
        if (!more || h < 60) { GridScroll.OpacityMask = null; return; }
        if (GridScroll.OpacityMask is LinearGradientBrush b && b.EndPoint.Y == h) return;
        GridScroll.OpacityMask = new LinearGradientBrush(Colors.Black, Colors.Transparent, new Point(0, h - 56), new Point(0, h)) { MappingMode = BrushMappingMode.Absolute };
    }

    private double PixelScale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>打开系统对话框期间不要因为失去焦点就收起。</summary>
    private T RunModal<T>(Func<T> show)
    {
        _modalDepth++;
        try { return show(); }
        finally { _modalDepth--; Activate(); }
    }

    // ---------- 刷新 ----------

    /// <summary>配置变了，全部重画。</summary>
    public void Refresh()
    {
        var c = _hub.Config;
        if (_page != TasksPage && c.Groups.All(g => g.Id != _page)) _page = c.Groups.FirstOrDefault()?.Id ?? TasksPage;
        RefreshBackground();
        SearchBar.Width = Results.Width = Math.Clamp(c.Settings.WindowWidth * 0.58, 420, 640);
        RefreshRail();
        ShowRail(RailHost.IsVisible && RailHost.IsMouseOver);
        RefreshAnniversary();
        RefreshSearchBar();
        RefreshGreeting();
        RefreshPage();
        RefreshTasks();
        Tick();
    }

    /// <summary>
    /// 顶部的问候，像 Claude 首页那样一个星芒加一句话。窗口矮于 560 时省掉这一行，把地方留给图标。
    /// </summary>
    private void RefreshGreeting()
    {
        var s = _hub.Config.Settings;
        var compact = s.WindowHeight < 560;
        Greeting.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        HeadRow.Height = new GridLength(compact ? 96 : 150);
        SearchBar.Margin = new Thickness(0, compact ? 26 : 82, 0, 0);
        if (Spark.Data is null) Spark.Data = Geometry.Parse(Icons.Spark);
        var h = DateTime.Now.Hour;
        var hello = h switch { < 5 => "夜深了", < 11 => "早上好", < 13 => "中午好", < 18 => "下午好", < 23 => "晚上好", _ => "夜深了" };
        GreetingText.Text = string.IsNullOrWhiteSpace(s.Nickname) ? hello : $"{hello}，{s.Nickname.Trim()}";
        GreetingText.Foreground = _onPhoto ? Brushes.White : Palette.Text;
        GreetingText.Effect = _onPhoto ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 1, Opacity = 0.6, Color = Colors.Black } : null;
    }

    private void ShowRail(bool near)
    {
        var show = near && SheetLayer.Visibility != Visibility.Visible || _hub.Config.Settings.Sidebar == "always";
        if (show == RailHost.IsVisible) return;
        RailHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) FadeIn(RailHost);
        RailHint.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshPage()
    {
        var tasks = _page == TasksPage;
        GridScroll.Visibility = tasks ? Visibility.Collapsed : Visibility.Visible;
        TaskPage.Visibility = tasks ? Visibility.Visible : Visibility.Collapsed;
        if (tasks) { Tiles.Children.Clear(); if (_planId is null) BuildTaskPage(); else BuildPlanPage(); }
        else { TaskPage.Children.Clear(); RefreshTiles(); }
        Recenter();
    }

    public void GoTo(string page)
    {
        _page = page;
        _planId = null;
        RefreshRail();
        RefreshPage();
        GridScroll.ScrollToTop();
    }

    public void GoToTasks() => GoTo(TasksPage);

    private void RefreshRail()
    {
        Rail.Children.Clear();
        RailBottom.Children.Clear();
        var n = 0;
        foreach (var g in _hub.Config.Groups)
        {
            n++;
            Rail.Children.Add(RailButton(Icons.ForGroup(g.Id), n <= 9 ? $"{g.Name}  Ctrl+{n}" : g.Name, g.Id == _page, () => GoTo(g.Id)));
        }
        Rail.Children.Add(new System.Windows.Shapes.Rectangle { Height = 1, Fill = Palette.GlassEdge, Margin = new Thickness(8, 6, 8, 10) });
        Rail.Children.Add(RailButton(Icons.Tasks, "任务  Ctrl+0", _page == TasksPage, GoToTasks));
        Rail.Children.Add(RailButton(Icons.Write, "写作台：和 AI 一起写", false, () => _app.OpenWriting()));
        Rail.Children.Add(RailButton(Icons.Down, "缩成悬浮球：点屏幕边上的小球再打开", false, () => { _app.HidePanel(); _app.ShrinkToBall("panel"); }));
        var gear = RailButton(Icons.Gear, "设置", false, () => OpenSettingsSheet());
        gear.Margin = default;
        RailBottom.Children.Add(gear);
        ApplyGlass();
        RefreshDots();
    }

    private static Button RailButton(string icon, string tip, bool active, Action click)
    {
        var b = Ui.IconButton("RailButton", icon, 40, 20, tip, click);
        b.Margin = new Thickness(0, 0, 0, 4);
        ToolTipService.SetPlacement(b, System.Windows.Controls.Primitives.PlacementMode.Right);
        ToolTipService.SetInitialShowDelay(b, 150);
        if (active) { b.Background = Palette.Active; b.Foreground = Palette.Accent; } // 直接设的值优先于悬停样式
        return b;
    }

    /// <summary>背景是照片或远山（而不是纸色）时，图标名字用白字加阴影，否则看不清。</summary>
    private bool _onPhoto;

    private void RefreshBackground()
    {
        var s = _hub.Config.Settings;
        Scene.Phase = s.Scene == "auto" ? Scenery.PhaseAt(DateTime.Now) : s.Scene;

        var path = Wallpapers.Resolve(_hub.ConfigFile.DataDirectory, s.Wallpaper);
        var key = path is null ? null : $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{s.WindowWidth}x{s.WindowHeight}";
        UpdateFrost();
        if (key == _wallpaperShown) return;
        _wallpaperShown = key;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Wallpaper.Source = path is null ? null : Wallpapers.Load(path, (int)(s.WindowWidth * scale), (int)(s.WindowHeight * scale));
        var ok = Wallpaper.Source is not null;
        Wallpaper.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        Scene.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        UpdateFrost();
        if (!ok && !string.IsNullOrWhiteSpace(s.Wallpaper)) ShowToast("背景图片打不开，先用内置背景", true);
    }

    private (ImageSource?, string, double, Size)? _frostKey;

    private void UpdateFrost()
    {
        var s = _hub.Config.Settings;
        _onPhoto = Wallpaper.Source is not null || Scene.Phase != "paper";
        var dim = _onPhoto ? s.WallpaperDim : 0; // 纸色背景不压暗
        Dim.Opacity = dim;
        PhotoShade.Visibility = _onPhoto ? Visibility.Visible : Visibility.Collapsed;
        var size = new Size(s.WindowWidth, s.WindowHeight);
        // 背景、暗度、窗口大小都没变就不重新模糊一遍（每次要画一张图，改个设置也会走到这里）
        var key = (Wallpaper.Source, Scene.Phase, dim, size);
        if (Frost.HasBackdrop && key.Equals(_frostKey)) { ApplyGlass(); return; }
        _frostKey = key;
        if (Wallpaper.Source is System.Windows.Media.Imaging.BitmapSource image)
        {
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            Frost.Update((dc, r) => dc.DrawRectangle(brush, null, r), size, dim);
        }
        else Frost.Update((dc, r) => Scenery.Draw(dc, r, Scene.Phase), size, dim);
        ApplyGlass();
    }

    // 照片背景上：卡片和搜索框是毛玻璃（白色盖八成左右，透出一点模糊的照片），边是半透明的白；纸色背景上是实心白卡片
    private static readonly Brush GlassCard = Palette.Brush("#D6FFFFFF"), GlassSearch = Palette.Brush("#EBFFFFFF"), GlassLine = Palette.Brush("#66FFFFFF");
    private static readonly Brush HintOnPhoto = Palette.Brush("#D9FFFFFF"), HintOnPaper = Palette.Brush("#2E584A36");
    private static readonly System.Windows.Media.Effects.DropShadowEffect IconShadow = new() { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.55, Color = Colors.Black };

    private void ApplyGlass()
    {
        var photo = _onPhoto;
        void Set(Frost f, Brush paperTint, Brush paperEdge)
        {
            f.Tint = photo ? f == SearchBar ? GlassSearch : GlassCard : paperTint;
            f.BorderBrush = photo ? GlassLine : paperEdge;
            f.InvalidateVisual();
        }
        Set(SearchBar, Palette.SearchTint, Palette.SearchEdge);
        Set(_todayCard, Palette.Paper, Palette.GlassEdge);
        Set(_anniversaryGlass, Palette.Paper, Palette.GlassEdge);
        Set(_countdownCard, Palette.Paper, Palette.GlassEdge);
        if (_taskCard is not null) Set(_taskCard, Palette.Paper, Palette.GlassEdge);
        Set(RailHost, Palette.RailTint, Palette.GlassEdge);
        RailHint.Fill = photo ? HintOnPhoto : HintOnPaper;
        RailHint.Width = photo ? 4 : 3;
        RailHint.Effect = photo ? IconShadow : null;
        RailBottom.Effect = photo ? IconShadow : null;
        foreach (var b in RailBottom.Children.OfType<Button>())
            if (photo) b.Foreground = Brushes.White; else b.ClearValue(ForegroundProperty); // 左下角的齿轮在深色照片上也看得见
    }

    /// <summary>弹窗和分区栏出现时的淡入，时间很短，只是不突兀。</summary>
    private static void FadeIn(UIElement e, int ms = 130)
    {
        if (!SystemParameters.ClientAreaAnimation) return; // 跟随系统的“减少动画”
        e.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
    }

    private static readonly System.Globalization.CultureInfo Zh = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");

    private void Tick()
    {
        var now = DateTime.Now;
        if (_dial.Show(now))
        {
            if (_hub.Config.Settings.Scene == "auto") { Scene.Phase = Scenery.PhaseAt(now); UpdateFrost(); }
        }
        RefreshRunSheet();
    }

    // ---------- 提示 ----------

    public void ShowToast(string message, bool error = false, (string Text, Action Run)? action = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var t = Ui.Text(message, 12.5, error ? Palette.LateOnDark : Palette.OnDark);
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxWidth = Math.Max(200, Width - 220);
        row.Children.Add(t);
        if (action is { } a)
        {
            var b = Ui.Button("GlassButton", a.Text, () => { Toast.Visibility = Visibility.Collapsed; a.Run(); }).Margin(12);
            b.Padding = new Thickness(8, 2, 8, 2);
            b.Foreground = Palette.LateOnDark;
            row.Children.Add(b);
        }
        Toast.Child = row;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error || action is not null ? 6 : 2.5);
        _toastTimer.Start();
    }

    // ---------- 键盘 ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (SheetLayer.Visibility == Visibility.Visible) CloseSheet();
            else if (SearchBox.Text.Length > 0) SearchBox.Clear();
            else _app.HidePanel();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D0 and <= Key.D9)
        {
            var n = e.Key - Key.D0;
            if (n == 0) GoToTasks();
            else if (n <= _hub.Config.Groups.Count) GoTo(_hub.Config.Groups[n - 1].Id);
            e.Handled = true;
        }
        // Ctrl+Tab 往后翻一个分区，Ctrl+Shift+Tab 往前；Ctrl+PageDown / PageUp 也行
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key is Key.Tab or Key.PageDown or Key.PageUp && CanPage)
        {
            var back = e.Key == Key.PageUp || e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (!Step(back ? -1 : 1)) Bump(back ? -1 : 1);
            e.Handled = true;
        }
    }

    /// <summary>没在输入框里时直接打字就跳到搜索框。</summary>
    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is not TextBox && SheetLayer.Visibility != Visibility.Visible &&
            e.Text.Length > 0 && !char.IsControl(e.Text[0]) && e.Text != " ")
        {
            SearchBox.Focus();
            SearchBox.Text += e.Text;
            SearchBox.CaretIndex = SearchBox.Text.Length;
            e.Handled = true;
        }
        base.OnPreviewTextInput(e);
    }
}
