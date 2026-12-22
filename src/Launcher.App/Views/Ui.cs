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

/// <summary>等宽格子，左右两端对齐，中间间距平均分。</summary>
public sealed class TilePanel : Panel
{
    public double CellWidth { get; set; } = 82;
    public double CellHeight { get; set; } = 90;
    private const double MinGap = 4, RowGap = 6;

    private int Columns(double width) => Math.Max(1, (int)((width + MinGap) / (CellWidth + MinGap)));

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement c in InternalChildren) c.Measure(new Size(CellWidth, CellHeight));
        var w = double.IsInfinity(available.Width) ? CellWidth : available.Width;
        var rows = (InternalChildren.Count + Columns(w) - 1) / Columns(w);
        return new Size(w, Math.Max(0, rows * (CellHeight + RowGap) - RowGap));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var cols = Columns(size.Width);
        var step = cols > 1 ? (size.Width - CellWidth) / (cols - 1) : 0;
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new Rect(i % cols * step, i / cols * (CellHeight + RowGap), CellWidth, CellHeight));
        return size;
    }
}
