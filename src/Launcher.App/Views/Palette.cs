namespace Launcher.App.Views;

/// <summary>全部颜色和字体。都是冻结的共享对象，整个程序只有一份。</summary>
public static class Palette
{
    // 仿 Claude 的暖色纸面风格：米白底、白色卡片、细暖灰边、陶土色点缀
    public static readonly Brush Glass = Brush("#FFFFFF");            // 卡片里的输入框底
    public static readonly Brush Tint = Brush("#F7FFFFFF");           // 卡片：几乎不透明的白，背景只透出一点点
    public static readonly Brush GlassEdge = Brush("#E6E2D6");        // 卡片的细边
    public static readonly Brush GlassHover = Brush("#0F4A3F2A");     // 悬停：很淡的暖灰
    public static readonly Brush GlassInput = Brush("#F3F1EA");
    public static readonly Brush Text = Brush("#1F1E1C");
    public static readonly Brush TextDim = Brush("#7A776F");
    public static readonly Brush Active = Brush("#F5E9E2");           // 选中的分区：淡陶土色底
    public static readonly Brush Ink = Brush("#1F1E1C");
    public static readonly Brush InkDim = Brush("#7A776F");
    public static readonly Brush Line = Brush("#E8E4D9");
    public static readonly Brush Paper = Brush("#FFFFFF");
    public static readonly Brush Nav = Brush("#F3F1EA");
    public static readonly Brush PaperHover = Brush("#0F4A3F2A");
    public static readonly Brush SearchTint = Brush("#FFFFFF");
    public static readonly Brush SearchEdge = Brush("#E3DED1");        // 搜索框和结果的边，比卡片稍深一点
    public static readonly Brush RailTint = Brush("#FBFAF7");
    public static readonly Brush Label = Brush("#3B3934");            // 图标下的名字，比正文浅一档
    public static readonly Brush Caption = Brush("#8A867D");          // 卡片里的小字
    public static readonly Brush Selected = Brush("#F3F0E8");         // 搜索结果选中的一行
    public static readonly Brush Spark = Brush("#D97757");
    public static readonly Brush Dash = Brush("#D3CEC1");
    public static readonly Brush WorkspaceBack = Brush("#F3F0E8");    // 工作区图标的底             // “添加”的虚线框
    public static readonly Brush PopupTint = Brush("#FFFFFF");
    public static readonly Brush Group = Brush("#F5F4EE");            // 设置窗口的底，白色分组浮在上面
    public static readonly Brush Fill = Brush("#F0EEE6");             // 输入框、灰色按钮
    public static readonly Brush FillHover = Brush("#E8E5DB");
    public static readonly Brush Accent = Brush("#C96442");           // 陶土色
    public static readonly Brush AccentHover = Brush("#B5583A");
    public static readonly Brush AccentSoft = Brush("#1AC96442");
    public static readonly Brush Danger = Brush("#C0453A");
    public static readonly Brush Late = Brush("#C0453A");             // 逾期
    public static readonly Brush OnDark = Brush("#FAF9F5");           // 深色提示条上的字
    public static readonly Brush LateOnDark = Brush("#F2A493");
    public static readonly Brush Background = Brush("#F5F4EE");       // 窗口底色
    public static readonly Brush[] Priority = [Brush("#B3AFA5"), Brush("#5E82B5"), Brush("#C98A2E"), Brush("#C9473A")];
    public static readonly Brush[] PriorityOnPaper = Priority;

    // 英文和数字用衬线体（Georgia），中文落到雅黑上
    public static readonly FontFamily Ui = new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
    public static readonly FontFamily Serif = new("Georgia, Cambria, Microsoft YaHei UI");
    public static readonly FontFamily Digits = Serif;
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    public static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    // 没有图标的条目按名字固定分到一组颜色：浅色底配同色系的深色字，像 Claude 里的头像，放在纸色底上很安静
    private static readonly (Brush Back, Brush Fore)[] Tiles = new[]
    {
        ("#F6E3DA", "#B5553A"), ("#F3EAD6", "#9A7434"), ("#E6EDDF", "#5F7A4E"), ("#E2E8EF", "#4E6886"), ("#EEE4EE", "#7E5A7B"),
        ("#DFEBEA", "#3F7672"), ("#F3E2E1", "#A1504C"), ("#ECE8DF", "#6E6450"), ("#E5E6F2", "#565B98"), ("#F1E6DA", "#8D6236"),
    }.Select(p => ((Brush)Brush(p.Item1), (Brush)Brush(p.Item2))).ToArray();

    public static (Brush Back, Brush Fore) ForName(string name)
    {
        uint h = 0;
        foreach (var r in name.EnumerateRunes()) h = h * 31 + (uint)r.Value;
        return Tiles[(h ^ h >> 7) % Tiles.Length];
    }
}

/// <summary>线条图标，24×24 网格。</summary>
public static class Icons
{
    private const string Plugin = "M4 6a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z M13 6a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z M4 15a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z M13 15a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3a2 2 0 0 1-2-2z";
    public const string Chevron = "M7 10l5 5 5-5";

    /// <summary>Claude 风格的星芒：8 道圆头的光，长短相间，中间一个圆。用填充画。</summary>
    public static readonly string Spark = MakeSpark();

    private static string MakeSpark()
    {
        var sb = new System.Text.StringBuilder();
        string F(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 0; i < 8; i++)
        {
            var a = i / 8.0 * Math.Tau + Math.PI / 8;
            double len = i % 2 == 1 ? 8.6 : 10.6, w = 1.7, tip = w * 0.6;
            double x = Math.Cos(a), y = Math.Sin(a), px = -y, py = x;
            double ax = 12 + x * 2, ay = 12 + y * 2, bx = 12 + x * len, by = 12 + y * len;
            sb.Append($"M{F(ax + px * w)} {F(ay + py * w)}L{F(bx + px * tip)} {F(by + py * tip)}A{F(tip)} {F(tip)} 0 0 0 {F(bx - px * tip)} {F(by - py * tip)}L{F(ax - px * w)} {F(ay - py * w)}Z ");
        }
        sb.Append("M9.6 12a2.4 2.4 0 1 0 4.8 0a2.4 2.4 0 1 0 -4.8 0z");
        return sb.ToString();
    }
    public const string Calendar = "M4 7a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2h-12a2 2 0 0 1-2-2z M4 10h16 M8 3v4 M16 3v4";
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
    public const string Write = "M5 19.5h14 M7 15.5l8.5-8.5 2.5 2.5-8.5 8.5-3.5 1z M13.5 9l2.5 2.5";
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
