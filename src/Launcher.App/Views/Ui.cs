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

    /// <summary>分段选择：几个互斥的选项排成一条。</summary>
    public static Border Segments<T>(IEnumerable<(T Value, string Text)> options, T selected, Action<T> pick, double bottom = 0)
    {
        var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach (var (value, text) in options)
        {
            var r = new RadioButton { Style = Style("Segment"), Content = text, IsChecked = EqualityComparer<T>.Default.Equals(value, selected) };
            r.Checked += (_, _) => pick(value);
            row.Children.Add(r);
        }
        return new Border { Background = Palette.Fill, CornerRadius = new CornerRadius(9), Padding = new Thickness(2), Child = row, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, bottom) };
    }

    /// <summary>设置里的一组：白色圆角底，每行之间一条细线。</summary>
    public static StackPanel Group(string? title, string? note, params UIElement[] rows)
    {
        var list = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Palette.Line, Margin = new Thickness(14, 0, 0, 0) });
            list.Children.Add(new Border { MinHeight = 44, Padding = new Thickness(14, 6, 14, 6), Child = rows[i] });
        }
        var all = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        if (title is not null) all.Children.Add(Text(title, 12, Palette.InkDim, bold: true).Margin(14, 0, 14, 6));
        all.Children.Add(new Border { Background = Brushes.White, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = list });
        if (note is not null)
        {
            var n = Text(note, 11.5, Palette.InkDim).Margin(14, 6, 14);
            n.TextWrapping = TextWrapping.Wrap;
            all.Children.Add(n);
        }
        return all;
    }

    /// <summary>左边名字、右边控件的一行。</summary>
    public static DockPanel Row(string name, FrameworkElement control)
    {
        control.VerticalAlignment = VerticalAlignment.Center;
        var label = Text(name, 13, Palette.Ink).Margin(0, 0, 14);
        if (control is not (TextBox or PasswordBox or Slider)) control.HorizontalAlignment = HorizontalAlignment.Right;
        return new DockPanel { Children = { label.Dock(System.Windows.Controls.Dock.Left), control } };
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

    /// <summary>拖动排序时的临时顺序；平时为空，按 Children 的顺序排。</summary>
    public List<UIElement>? Order { get; set; }

    private readonly Dictionary<UIElement, Point> _last = [];

    private UIElement Child(int i) => Order is null ? InternalChildren[i] : Order[i];

    /// <summary>这么宽能排几列，和排版时的算法一样。</summary>
    public static int ColumnsFor(double width, double cellWidth) => Math.Max(1, (int)((width + MinGap) / (cellWidth + MinGap)));

    private (int Columns, double Step, Rect[] Cells, int Rows) Pack(double width)
    {
        var cols = ColumnsFor(width, CellWidth);
        var used = new HashSet<(int, int)>();
        var cells = new Rect[InternalChildren.Count];
        var rows = 0;
        for (var i = 0; i < cells.Length; i++)
        {
            var span = GetSpan(Child(i));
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
        for (var i = 0; i < cells.Length; i++) Child(i).Measure(SizeOf(cells[i], step));
        return new Size(w, Math.Max(0, rows * (CellHeight + RowGap) - RowGap));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (_, step, cells, _) = Pack(size.Width);
        for (var i = 0; i < cells.Length; i++)
        {
            var c = Child(i);
            var at = new Point(cells[i].X * step, cells[i].Y * (CellHeight + RowGap));
            c.Arrange(new Rect(at, SizeOf(cells[i], step)));
            // 拖动时其他图标滑到新位置，正在拖的那个由拖动代码控制
            if (Order is not null && _last.TryGetValue(c, out var from) && from != at && GetZIndex(c) == 0 && SystemParameters.ClientAreaAnimation)
            {
                var move = new TranslateTransform();
                c.RenderTransform = move;
                System.Windows.Media.Animation.DoubleAnimation Slide(double d) => new(d, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new System.Windows.Media.Animation.CubicEase() };
                move.BeginAnimation(TranslateTransform.XProperty, Slide(from.X - at.X));
                move.BeginAnimation(TranslateTransform.YProperty, Slide(from.Y - at.Y));
            }
            _last[c] = at;
        }
        if (_last.Count > cells.Length) foreach (var gone in _last.Keys.Where(k => !InternalChildren.Contains(k)).ToList()) _last.Remove(gone);
        return size;
    }
}

/// <summary>纪念日卡片右边的表盘，每分钟才重画一次。</summary>
public sealed class ClockDial : FrameworkElement
{
    private DateTime _time;

    /// <summary>刻度和时针分针的颜色：白色卡片上是深色，照片上是白色。</summary>
    public Color Ink { get; set; } = Colors.White;
    /// <summary>中心圆点和分针的强调色。</summary>
    public Color Hand { get; set; } = Colors.White;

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
        Pen Line(Color color, double width, byte alpha) => new(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var light = Ink.R > 200 && Ink.G > 200 && Ink.B > 200;
        // 表盘：很浅的底、细边，只画 12 个刻度（3、6、9、12 点粗一点），指针细长，中心一个陶土色圆点
        dc.DrawEllipse(new SolidColorBrush(light ? Color.FromArgb(26, 0, 0, 0) : Color.FromRgb(0xFA, 0xF9, 0xF5)),
            light ? Line(Ink, 1.2, 200) : new Pen(new SolidColorBrush(Color.FromRgb(0xE6, 0xE2, 0xD6)), 1.2), c, r, r);
        for (var i = 0; i < 12; i++)
        {
            var big = i % 3 == 0;
            dc.DrawLine(Line(Ink, big ? 2 : 1.4, (byte)(big ? (light ? 240 : 190) : (light ? 150 : 85))), At(i / 12.0, big ? 0.78 : 0.83), At(i / 12.0, 0.9));
        }
        var minute = _time.Minute / 60.0;
        var hour = (_time.Hour % 12 + minute) / 12;
        dc.DrawLine(Line(Ink, 3.6, 255), At(hour + 0.5, 0.09), At(hour, 0.47));
        dc.DrawLine(Line(Ink, 2.6, 255), At(minute + 0.5, 0.11), At(minute, 0.7));
        dc.DrawEllipse(new SolidColorBrush(Hand), null, c, 3.6, 3.6);
        dc.DrawEllipse(new SolidColorBrush(light ? Color.FromArgb(120, 0, 0, 0) : Colors.White), null, c, 1.3, 1.3);
    }
}
