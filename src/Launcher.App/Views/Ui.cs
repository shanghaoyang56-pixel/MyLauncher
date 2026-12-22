namespace Launcher.App.Views;

/// <summary>用代码搭界面的小工具。列表都是现建现用，不走数据绑定，内存更省。</summary>
internal static class Ui
{
    public static TextBlock Text(string text, double size = 13, Brush? color = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    public static Button Button(string style, object content, Action click, string? tip = null)
    {
        var b = new Button { Style = Style(style), Content = content, ToolTip = tip };
        if (tip is not null) System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    public static Button IconButton(string style, string icon, double box, double size, string tip, Action click)
    {
        var b = Button(style, Icons.Draw(icon, size), click, tip);
        b.Width = b.Height = box;
        b.Padding = default;
        return b;
    }

    public static WrapPanel Chips<T>(string style, IEnumerable<(T Value, string Text)> options, T selected, Action<T> pick)
    {
        var panel = new WrapPanel();
        foreach (var (value, text) in options)
        {
            var r = new RadioButton { Style = Style(style), Content = text, IsChecked = EqualityComparer<T>.Default.Equals(value, selected) };
            r.Checked += (_, _) => pick(value);
            panel.Children.Add(r);
        }
        return panel;
    }

    public static TextBox Input(string style, string placeholder, string text = "") =>
        new() { Style = Style(style), Tag = placeholder, Text = text };

    /// <summary>浅色面板里带标签的一项。</summary>
    public static StackPanel Field(string label, UIElement control)
    {
        var t = Text(label, 12, Palette.InkDim);
        t.Margin = new Thickness(0, 0, 0, 5);
        return new StackPanel { Margin = new Thickness(0, 0, 0, 14), Children = { t, control } };
    }

    public static T Dock<T>(this T e, Dock dock) where T : UIElement { DockPanel.SetDock(e, dock); return e; }
    public static T Margin<T>(this T e, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }

    public static MenuItem MenuItem(string text, Action run, bool danger = false)
    {
        var m = new MenuItem { Header = text };
        if (danger) m.Foreground = Palette.Danger;
        m.Click += (_, _) => run();
        return m;
    }
}

/// <summary>
/// 桌面式网格：普通图标占一格，小组件占几格。按顺序放，小图标会自动填进大格子旁边的空位。
/// </summary>
public sealed class TilePanel : Panel
{
    public double CellWidth { get; set; } = 82;
    public double CellHeight { get; set; } = 90;
    public const double RowGap = 10;
    private const double MinGap = 18;

    public static readonly DependencyProperty SpanProperty =
        DependencyProperty.RegisterAttached("Span", typeof(Size), typeof(TilePanel), new FrameworkPropertyMetadata(new Size(1, 1), FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static void SetSpan(UIElement e, Size value) => e.SetValue(SpanProperty, value);
    public static Size GetSpan(UIElement e) => (Size)e.GetValue(SpanProperty);

    private (int Columns, double Step, Rect[] Cells, int Rows) Pack(double width)
    {
        var cols = Math.Max(1, (int)((width + MinGap) / (CellWidth + MinGap)));
        var used = new HashSet<(int, int)>();
        var cells = new Rect[InternalChildren.Count];
        var rows = 0;
        for (var i = 0; i < cells.Length; i++)
        {
            var span = GetSpan(InternalChildren[i]);
            int w = Math.Min((int)span.Width, cols), h = (int)span.Height;
            for (var at = 0; ; at++)
            {
                int x = at % cols, y = at / cols;
                if (x + w > cols) continue;
                var free = true;
                for (var dy = 0; dy < h && free; dy++)
                    for (var dx = 0; dx < w && free; dx++) free = !used.Contains((x + dx, y + dy));
                if (!free) continue;
                for (var dy = 0; dy < h; dy++) for (var dx = 0; dx < w; dx++) used.Add((x + dx, y + dy));
                cells[i] = new Rect(x, y, w, h);
                rows = Math.Max(rows, y + h);
                break;
            }
        }
        return (cols, cols > 1 ? (width - CellWidth) / (cols - 1) : 0, cells, rows);
    }

    private Size SizeOf(Rect cell, double step) => new(CellWidth + (cell.Width - 1) * step, cell.Height * (CellHeight + RowGap) - RowGap);

    protected override Size MeasureOverride(Size available)
    {
        var w = double.IsInfinity(available.Width) ? CellWidth : available.Width;
        var (_, step, cells, rows) = Pack(w);
        for (var i = 0; i < cells.Length; i++) InternalChildren[i].Measure(SizeOf(cells[i], step));
        return new Size(w, Math.Max(0, rows * (CellHeight + RowGap) - RowGap));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (_, step, cells, _) = Pack(size.Width);
        for (var i = 0; i < cells.Length; i++)
            InternalChildren[i].Arrange(new Rect(new Point(cells[i].X * step, cells[i].Y * (CellHeight + RowGap)), SizeOf(cells[i], step)));
        return size;
    }
}

/// <summary>纪念日卡片右边的表盘，每分钟才重画一次。</summary>
public sealed class ClockDial : FrameworkElement
{
    private DateTime _time;

    /// <summary>分钟变了返回 true。</summary>
    public bool Show(DateTime now)
    {
        var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
        if (minute == _time) return false;
        _time = minute;
        InvalidateVisual();
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = Math.Min(ActualWidth, ActualHeight) / 2 - 1;
        if (r <= 4) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        Point At(double turn, double length) => new(c.X + Math.Sin(turn * Math.Tau) * length * r, c.Y - Math.Cos(turn * Math.Tau) * length * r);
        Pen Line(double width, byte alpha) => new(new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawEllipse(Palette.Brush("#1A000000"), Line(1.6, 220), c, r, r);
        for (var i = 0; i < 60; i++) dc.DrawLine(Line(i % 5 == 0 ? 1.6 : 0.8, (byte)(i % 5 == 0 ? 230 : 130)), At(i / 60.0, i % 5 == 0 ? 0.86 : 0.9), At(i / 60.0, 0.94));
        var minute = _time.Minute / 60.0;
        dc.DrawLine(Line(3.4, 255), At((_time.Hour % 12 + minute) / 12 + 0.5, 0.1), At((_time.Hour % 12 + minute) / 12, 0.5));
        dc.DrawLine(Line(2.4, 255), At(minute + 0.5, 0.12), At(minute, 0.76));
        dc.DrawEllipse(Palette.Text, null, c, 3, 3);
    }
}
