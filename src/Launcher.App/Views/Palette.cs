namespace Launcher.App.Views;

/// <summary>全部颜色和字体。都是冻结的共享对象，整个程序只有一份。</summary>
public static class Palette
{
    public static readonly Brush Glass = Brush("#80181A1E");        // 壁纸上的面板：偏深，白字在任何图片上都看得清
    public static readonly Brush GlassEdge = Brush("#1FFFFFFF");        // 夜晚背景很暗，靠这道边把面板分出来
    public static readonly Brush GlassHover = Brush("#24FFFFFF");
    public static readonly Brush GlassInput = Brush("#1FFFFFFF");
    public static readonly Brush Text = Brush("#FFFFFF");
    public static readonly Brush TextDim = Brush("#C7FFFFFF");
    public static readonly Brush Active = Brush("#F0FFFFFF");
    public static readonly Brush Ink = Brush("#1D1F23");
    public static readonly Brush InkDim = Brush("#99242830");
    public static readonly Brush Line = Brush("#1F242830");
    public static readonly Brush Paper = Brush("#FFFFFF");
    public static readonly Brush Nav = Brush("#F5F6F8");
    public static readonly Brush PaperHover = Brush("#0D242830");
    public static readonly Brush Search = Brush("#E6FFFFFF");
    public static readonly Brush Accent = Brush("#2E7CF6");
    public static readonly Brush AccentHover = Brush("#4A8FFA");
    public static readonly Brush AccentSoft = Brush("#1A2E7CF6");
    public static readonly Brush Danger = Brush("#C13B34");
    public static readonly Brush Late = Brush("#FFB4A0");           // 深色底上的逾期
    public static readonly Brush[] Priority = [Brush("#BFFFFFFF"), Brush("#9CCBEA"), Brush("#FFD08A"), Brush("#FF9A86")];
    public static readonly Brush[] PriorityOnPaper = [Brush("#6617293A"), Brush("#3C82B0"), Brush("#B87A1E"), Brush("#C13B34")];

    public static readonly FontFamily Ui = new("Microsoft YaHei UI, Segoe UI");
    public static readonly FontFamily Digits = new("Bahnschrift, Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    public static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    // 名字算出一个稳定的色相，没有图标的条目用它：实色底、白字
    private static readonly double[] Hues = [212, 232, 262, 330, 352, 18, 36, 152, 176, 194];
    public static (Brush Back, Brush Fore) ForName(string name)
    {
        uint h = 0;
        foreach (var r in name.EnumerateRunes()) h = h * 31 + (uint)r.Value;
        var hue = Hues[h % Hues.Length];
        return (Hsl(hue, 0.48, 0.47), Text);
    }

    private static Brush Hsl(double h, double s, double l)
    {
        double F(double n)
        {
            var k = (n + h / 30) % 12;
            return l - s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1));
        }
        var b = new SolidColorBrush(Color.FromRgb((byte)(F(0) * 255), (byte)(F(8) * 255), (byte)(F(4) * 255)));
        b.Freeze();
        return b;
    }
}

/// <summary>线条图标，24×24 网格。</summary>
public static class Icons
{
    private const string Plugin = "M4 6a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z M13 6a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z M4 15a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z M13 15a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z";
    public const string Plus = "M12 5v14 M5 12h14";
    public const string Check = "M5 12.5l4.5 4.5 9.5-9.5";
    public const string Close = "M6 6l12 12 M18 6l-12 12";
    public const string Search = "M4 11a7 7 0 1 0 14 0a7 7 0 1 0 -14 0z M16.2 16.2l4.3 4.3";
    public const string Tasks = "M4 6.5l1.5 1.5 3-3 M4 16.5l1.5 1.5 3-3 M12 7h8 M12 17h8";
    public const string Settings = "M4 7h9 M17 7h3 M13 7a2 2 0 1 0 4 0a2 2 0 1 0 -4 0z M4 17h3 M11 17h9 M7 17a2 2 0 1 0 4 0a2 2 0 1 0 -4 0z";
    public const string Image = "M4 7a2.5 2.5 0 0 1 2.5-2.5h11a2.5 2.5 0 0 1 2.5 2.5v10a2.5 2.5 0 0 1-2.5 2.5h-11a2.5 2.5 0 0 1-2.5-2.5z M4.5 17l4.5-5 3.5 3.5 2.5-2.5 4.5 4.5 M14 8.8a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0 -2.4 0z";
    public const string Grid = "M4.5 4.5h6v6h-6z M13.5 4.5h6v6h-6z M4.5 13.5h6v6h-6z M13.5 13.5h6v6h-6z";
    public const string Plug = "M9 3.5v5 M15 3.5v5 M6.5 8.5h11v3a5.5 5.5 0 0 1-11 0z M12 17v3.5";
    public const string Power = "M12 3.5v8 M7 6.5a7.5 7.5 0 1 0 10 0";
    public const string Folder = "M3.5 7a2 2 0 0 1 2-2h4l2 2.5h7a2 2 0 0 1 2 2v7.5a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z";
    public const string Info = "M3.5 12a8.5 8.5 0 1 0 17 0a8.5 8.5 0 1 0 -17 0z M12 11v5 M12 7.8v.1";
    public const string Gear = "M8.8 12a3.2 3.2 0 1 0 6.4 0a3.2 3.2 0 1 0 -6.4 0z M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.6 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.6-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1Z";
    public const string Back = "M15 5l-7 7 7 7";
    public const string Up = "M6 14.5l6-6 6 6";
    public const string Down = "M6 9.5l6 6 6-6";
    public const string Edit = "M4.5 19.5l1-4.5 10-10 3.5 3.5-10 10z M13.5 7l3.5 3.5";
    public const string Script = "M5 7l5 5-5 5 M12.5 17.5h6.5";

    public static string ForGroup(string id) => id.ToLowerInvariant() switch
    {
        "home" => "M3 10.5l9-7.5 9 7.5 M5 9.5v10.5h14v-10.5 M10 20v-6h4v6",
        "ai" => "M12 3l1.8 4.7 4.7 1.8-4.7 1.8-1.8 4.7-1.8-4.7-4.7-1.8 4.7-1.8z M18.5 15l.8 2 2 .8-2 .8-.8 2-.8-2-2-.8 2-.8z",
        "work" => "M3 9.5a2.5 2.5 0 0 1 2.5-2.5h13a2.5 2.5 0 0 1 2.5 2.5v8a2.5 2.5 0 0 1-2.5 2.5h-13a2.5 2.5 0 0 1-2.5-2.5z M9 7v-1.5a1.5 1.5 0 0 1 1.5-1.5h3a1.5 1.5 0 0 1 1.5 1.5v1.5 M3 12.5h18",
        "web" => "M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0z M3 12h18 M12 3c2.6 2.6 3.8 5.6 3.8 9s-1.2 6.4-3.8 9c-2.6-2.6-3.8-5.6-3.8-9s1.2-6.4 3.8-9z",
        "tools" => "M14.7 6.3a4 4 0 0 0-5.4 5.2l-5.8 5.8a1.8 1.8 0 0 0 2.6 2.6l5.8-5.8a4 4 0 0 0 5.2-5.4l-2.6 2.6-2.4-.4-.4-2.4z",
        "custom" => "M12 3.5l2.6 5.3 5.9.9-4.3 4.1 1 5.8-5.2-2.7-5.2 2.7 1-5.8-4.3-4.1 5.9-.9z",
        _ => Plugin,
    };

    private static readonly Dictionary<string, Geometry> Cache = [];

    public static FrameworkElement Draw(string data, double size, Brush? stroke = null, double thickness = 1.7)
    {
        if (!Cache.TryGetValue(data, out var g))
        {
            g = Geometry.Parse(data);
            g.Freeze();
            Cache[data] = g;
        }
        var path = new System.Windows.Shapes.Path
        {
            Data = g, StrokeThickness = thickness, Width = 24, Height = 24, IsHitTestVisible = false,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        if (stroke is not null) path.Stroke = stroke;
        else path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, // 跟随按钮文字颜色
            new System.Windows.Data.Binding("Foreground") { RelativeSource = new(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
        return new Viewbox { Width = size, Height = size, Child = path, IsHitTestVisible = false };
    }
}
