using System.Windows.Interop;
using System.Windows.Media.Animation;

namespace Launcher.App.Views;

/// <summary>
/// 像手机桌面那样左右翻分区：
/// - 触控板两指左右滑；
/// - 在图标之间的空白处按住鼠标左右拖（上下拖还是挪窗口）；
/// - 图标一屏放得下时直接滚滚轮，放不下时按住 Shift 滚；
/// - Ctrl+Tab / Ctrl+Shift+Tab，或者点下面的小圆点。
/// 只在分区页翻，任务页不翻；到头了轻轻弹一下，不绕回去。
/// </summary>
public partial class MainWindow
{
    private const int WM_MOUSEHWHEEL = 0x020E;
    private readonly TranslateTransform _slide = new();
    private double _swipeSum;
    private DateTime _swipeLast, _swipeLock;
    private Point? _dragFrom;
    private bool _dragPaging;

    private void SetUpPaging()
    {
        GridScroll.RenderTransform = _slide;
        GridScroll.Background = Brushes.Transparent; // 图标之间、最后一行下面的空白也要能接到鼠标
        Tiles.Background = Brushes.Transparent;

        GridScroll.MouseLeftButtonDown += (_, e) =>
        {
            if (!CanPage || e.ClickCount > 1 || OnTile(e.OriginalSource as DependencyObject)) return; // 双击空白还是回到正中
            _dragFrom = e.GetPosition(this);
            _dragPaging = false;
            GridScroll.CaptureMouse();
            e.Handled = true;
        };
        GridScroll.MouseMove += (_, e) =>
        {
            if (_dragFrom is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            double dx = p.X - from.X, dy = p.Y - from.Y;
            if (!_dragPaging)
            {
                if (Math.Abs(dy) > 8 && Math.Abs(dy) > Math.Abs(dx))
                {
                    // 上下拖：还是挪窗口
                    _dragFrom = null;
                    GridScroll.ReleaseMouseCapture();
                    try { DragMove(); } catch (InvalidOperationException) { }
                    return;
                }
                if (Math.Abs(dx) < 8) return;
                _dragPaging = true;
            }
            var i = PageIndex;
            var atEdge = dx > 0 && i <= 0 || dx < 0 && i >= _hub.Config.Groups.Count - 1;
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            GridScroll.BeginAnimation(OpacityProperty, null);
            _slide.X = atEdge ? dx * 0.25 : dx * 0.7; // 到头了拉起来有阻力
            GridScroll.Opacity = 1 - Math.Min(0.45, Math.Abs(_slide.X) / 500);
        };
        GridScroll.MouseLeftButtonUp += (_, e) =>
        {
            if (_dragFrom is not { } from) return;
            _dragFrom = null;
            GridScroll.ReleaseMouseCapture();
            var dx = e.GetPosition(this).X - from.X;
            if (_dragPaging && Math.Abs(dx) > 70 && Step(dx < 0 ? 1 : -1)) return;
            SlideBack();
        };
        GridScroll.LostMouseCapture += (_, _) => { if (_dragFrom is null) return; _dragFrom = null; SlideBack(); };

        GridScroll.PreviewMouseWheel += (_, e) =>
        {
            if (!CanPage) return;
            if (Keyboard.Modifiers != ModifierKeys.Shift && GridScroll.ScrollableHeight > 0.5) return; // 放不下时滚轮照常上下滚
            e.Handled = true;
            Swipe(-e.Delta);
        };
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(PagingHook);
    }

    /// <summary>按在某个图标或卡片上（Tiles 的子元素里），而不是空白处。</summary>
    private bool OnTile(DependencyObject? d)
    {
        while (d is not null && !ReferenceEquals(d, GridScroll))
        {
            var parent = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            if (ReferenceEquals(parent, Tiles)) return true;
            d = parent;
        }
        return false;
    }

    /// <summary>触控板左右滑、鼠标的左右滚轮。</summary>
    private IntPtr PagingHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEHWHEEL && CanPage)
        {
            Swipe((short)((wParam.ToInt64() >> 16) & 0xFFFF));
            handled = true;
        }
        return IntPtr.Zero;
    }

    private bool CanPage => _page != TasksPage && _hub.Config.Groups.Count > 1
        && SheetLayer.Visibility != Visibility.Visible && Results.Visibility != Visibility.Visible;

    private int PageIndex => _hub.Config.Groups.FindIndex(g => g.Id == _page);

    /// <summary>滚轮和触控板：攒够一格才翻；一次滑动（包括松手后的惯性）只翻一页。大于 0 往后翻。</summary>
    private void Swipe(double delta)
    {
        var now = DateTime.Now;
        if (now < _swipeLock) { _swipeLock = now.AddMilliseconds(220); return; } // 还在同一次滑动里
        if (now - _swipeLast > TimeSpan.FromMilliseconds(300)) _swipeSum = 0;
        _swipeLast = now;
        _swipeSum += delta;
        if (Math.Abs(_swipeSum) < 100) return;
        var dir = _swipeSum > 0 ? 1 : -1;
        _swipeSum = 0;
        _swipeLock = now.AddMilliseconds(450);
        if (!Step(dir)) Bump(dir);
    }

    /// <summary>往前或往后翻一页；到头了返回 false。</summary>
    private bool Step(int dir)
    {
        var groups = _hub.Config.Groups;
        var j = PageIndex + dir;
        if (PageIndex < 0 || j < 0 || j >= groups.Count) return false;
        GoTo(groups[j].Id);
        SlideIn(dir);
        return true;
    }

    private void PageTo(int index)
    {
        var groups = _hub.Config.Groups;
        if (index < 0 || index >= groups.Count || index == PageIndex) return;
        var dir = PageIndex < 0 || index > PageIndex ? 1 : -1;
        GoTo(groups[index].Id);
        SlideIn(dir);
    }

    private static bool Animate => SystemParameters.ClientAreaAnimation; // 跟随系统的“减少动画”

    private void SlideIn(int dir)
    {
        var from = _slide.X + dir * 90; // 拖着翻页时从手指的位置接着滑进来
        if (_dragPaging) from = dir * 90 + _slide.X * 0.5;
        _dragPaging = false;
        SlideTo(from, 0, 240, GridScroll.Opacity * 0.6);
    }

    private void SlideBack()
    {
        _dragPaging = false;
        if (Math.Abs(_slide.X) < 0.5) { _slide.X = 0; GridScroll.Opacity = 1; return; }
        SlideTo(_slide.X, 0, 200, GridScroll.Opacity);
    }

    /// <summary>到头了：往那边弹一下再回来。</summary>
    private void Bump(int dir)
    {
        if (!Animate) return;
        var a = new DoubleAnimation(0, -dir * 22, TimeSpan.FromMilliseconds(110)) { AutoReverse = true, EasingFunction = new QuadraticEase(), FillBehavior = FillBehavior.Stop };
        _slide.BeginAnimation(TranslateTransform.XProperty, a);
    }

    private void SlideTo(double from, double to, int ms, double opacityFrom)
    {
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        GridScroll.BeginAnimation(OpacityProperty, null);
        _slide.X = to;
        GridScroll.Opacity = 1;
        if (!Animate) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        GridScroll.BeginAnimation(OpacityProperty, new DoubleAnimation(Math.Clamp(opacityFrom, 0.3, 1), 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    // ---------- 底部的小圆点 ----------

    private static readonly Brush DotOnPaper = Palette.Brush("#40584A36"), DotOnPhoto = Palette.Brush("#B3FFFFFF");

    private void RefreshDots()
    {
        PageDots.Children.Clear();
        var groups = _hub.Config.Groups;
        var show = _page != TasksPage && groups.Count > 1;
        PageDots.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        PageDots.Effect = _onPhoto ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.5, Color = Colors.Black } : null;
        for (var i = 0; i < groups.Count; i++)
        {
            var index = i;
            var active = groups[i].Id == _page;
            var dot = new Border
            {
                Width = active ? 18 : 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = active ? Palette.Accent : _onPhoto ? DotOnPhoto : DotOnPaper,
            };
            var hit = new Border { Background = Brushes.Transparent, Padding = new Thickness(4, 6, 4, 6), Cursor = Cursors.Hand, Child = dot, ToolTip = groups[i].Name };
            hit.MouseLeftButtonDown += (_, e) => { e.Handled = true; PageTo(index); };
            PageDots.Children.Add(hit);
        }
    }
}
