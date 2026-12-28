using System.Windows.Threading;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.App.Views;

/// <summary>
/// 桌面悬浮球：便利贴、写作台、工作台一键缩成屏幕边上的一个小圆球，点一下再展开。
/// 球上显示今天的计划做完了几条；拖到哪就贴到哪边，位置记住；右键能打开别的。
/// 和便利贴一样不用 Theme.xaml，托盘进程里开也不用加载整套界面资源。
/// </summary>
public sealed class FloatBall : Window
{
    private const double Size = 50;
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly LauncherHub _hub;
    private readonly Action _click;
    private readonly Func<IEnumerable<(string Text, Action Run)>> _menu;
    private readonly Action<double, double> _savePosition;
    private readonly Border _ball;
    private readonly Border _badge;
    private readonly TextBlock _badgeText = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Palette.Accent, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DispatcherTimer _minute = new() { Interval = TimeSpan.FromMinutes(1) };
    private Point _downAt;
    private bool _dragged;

    public FloatBall(LauncherHub hub, Action click, Func<IEnumerable<(string Text, Action Run)>> menu, Action<double, double> savePosition)
    {
        _hub = hub;
        _click = click;
        _menu = menu;
        _savePosition = savePosition;

        Title = "MyLauncher 悬浮球";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Size + 12;
        Height = Size + 12;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = Palette.Ui;
        Opacity = 0.88;

        _ball = new Border
        {
            Width = Size, Height = Size, CornerRadius = new CornerRadius(Size / 2), Background = Palette.Accent,
            BorderBrush = Palette.Brush("#33FFFFFF"), BorderThickness = new Thickness(1.5), Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.28 },
            Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(Icons.Spark), Fill = Brushes.White, Stretch = Stretch.Uniform, Width = 24, Height = 24, IsHitTestVisible = false,
            }.Centered(),
        };
        // 计划进度：右下角一个小白片，写着 2/5
        _badge = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 1), MinWidth = 18,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 1, 2),
            BorderBrush = Palette.Brush("#22000000"), BorderThickness = new Thickness(0.5), Child = _badgeText, IsHitTestVisible = false,
        };
        Content = new Grid { Children = { _ball, _badge } };

        _ball.MouseEnter += (_, _) => Opacity = 1;
        _ball.MouseLeave += (_, _) => Opacity = 0.88;
        _ball.MouseLeftButtonDown += (_, e) =>
        {
            _downAt = PointToScreen(e.GetPosition(this));
            _dragged = false;
            var start = (Left, Top);
            try { DragMove(); } catch (InvalidOperationException) { }
            // DragMove 一直到松开才返回：挪过就算拖动，没挪就算点一下
            if (Math.Abs(Left - start.Left) > 3 || Math.Abs(Top - start.Top) > 3) { _dragged = true; SnapToEdge(); }
        };
        _ball.MouseLeftButtonUp += (_, _) => { if (!_dragged) _click(); };
        _ball.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = new ContextMenu { PlacementTarget = _ball };
            foreach (var (text, run) in _menu())
            {
                if (text.Length == 0) { menu.Items.Add(new Separator()); continue; }
                menu.Items.Add(Ui.MenuItem(text, run));
            }
            menu.IsOpen = true;
        };

        _hub.Daily.Changed += _ => Dispatcher.BeginInvoke(Refresh);
        _minute.Tick += (_, _) => Refresh();
        Closed += (_, _) => _minute.Stop();
        Place();
        Refresh();
        _minute.Start();
    }

    /// <summary>球上的进度和提示。</summary>
    public void Refresh()
    {
        var plan = _hub.Daily.Get(_hub.Daily.Today);
        var done = plan.Items.Count(i => i.Done);
        _badge.Visibility = plan.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _badgeText.Text = $"{done}/{plan.Items.Count}";
        var next = plan.Items.FirstOrDefault(i => !i.Done);
        _ball.ToolTip = (plan.Items.Count == 0 ? "今天还没有计划" : $"今日计划 {done}/{plan.Items.Count}" + (next is null ? "，都做完了" : $"，下一条：{DailyPlans.TimeLabel(next)} {next.Text}".TrimEnd()))
            + "\n点一下展开，右键看更多，按住可以拖";
        if (plan.PendingAi > 0) _ball.BorderBrush = Brushes.White; // AI 改了计划、你还没看：白边提醒一下
        else _ball.BorderBrush = Palette.Brush("#33FFFFFF");
    }

    private void Place()
    {
        var s = _hub.Config.Settings.Ball;
        var area = SystemParameters.WorkArea;
        var left = s.X ?? area.Right - Width - 8;
        var top = s.Y ?? area.Top + area.Height * 0.62;
        Left = Math.Clamp(left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width);
        Top = Math.Clamp(top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height);
    }

    /// <summary>拖完贴到离得近的左边或右边（在主屏幕上时），位置记住。</summary>
    private void SnapToEdge()
    {
        var area = SystemParameters.WorkArea;
        var centerX = Left + Width / 2;
        if (centerX >= area.Left && centerX <= area.Right && Top + Height / 2 >= area.Top && Top + Height / 2 <= area.Bottom)
        {
            Left = centerX < area.Left + area.Width / 2 ? area.Left + 4 : area.Right - Width - 4;
            Top = Math.Clamp(Top, area.Top + 4, area.Bottom - Height - 4);
        }
        _savePosition(Math.Round(Left), Math.Round(Top));
    }
}

internal static class FloatBallExtensions
{
    public static T Centered<T>(this T e) where T : FrameworkElement
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }
}
