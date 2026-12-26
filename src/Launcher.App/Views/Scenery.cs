namespace Launcher.App.Views;

/// <summary>内置背景：默认是纸色（仿 Claude）；也可以选矢量远山，配色随时段变化。几条折线直接画，不占图片内存。</summary>
public sealed class Scenery : FrameworkElement
{
    private const double W = 1600, H = 1000;

    private static readonly Geometry[] Ridges = new[]
    {
        "M0 1000V691L40 698L80 693L120 712L160 729L200 741L240 719L280 712L320 693L360 706L400 709L440 703L480 735L520 736L560 724L600 721L640 713L680 717L720 733L760 712L800 695L840 672L880 648L920 652L960 650L1000 659L1040 645L1080 641L1120 636L1160 649L1200 661L1240 673L1280 700L1320 697L1360 684L1400 675L1440 667L1480 672L1520 679L1560 673L1600 687V1000Z",
        "M0 1000V762L32 750L64 759L96 775L128 761L160 766L192 748L224 740L256 758L288 774L320 776L352 784L384 796L416 813L448 808L480 795L512 802L544 805L576 808L608 823L640 802L672 797L704 778L736 759L768 762L800 747L832 759L864 749L896 754L928 746L960 741L992 754L1024 751L1056 745L1088 765L1120 755L1152 758L1184 761L1216 745L1248 722L1280 734L1312 715L1344 719L1376 735L1408 728L1440 728L1472 723L1504 724L1536 742L1568 747L1600 771V1000Z",
        "M0 1000V825L32 832L64 825L96 832L128 855L160 864L192 862L224 863L256 869L288 866L320 849L352 858L384 859L416 859L448 860L480 856L512 854L544 867L576 855L608 865L640 864L672 881L704 884L736 881L768 875L800 874L832 853L864 847L896 846L928 847L960 840L992 830L1024 832L1056 812L1088 801L1120 802L1152 807L1184 808L1216 819L1248 829L1280 835L1312 827L1344 828L1376 835L1408 837L1440 835L1472 839L1504 839L1536 830L1568 824L1600 818V1000Z",
        "M0 1000V948L20 942L40 942L60 933L80 939L100 926L120 930L140 931L160 932L180 928L200 925L220 922L240 919L260 907L280 906L300 904L320 901L340 894L360 899L380 902L400 901L420 905L440 906L460 911L480 913L500 908L520 915L540 919L560 917L580 915L600 912L620 917L640 918L660 919L680 926L700 919L720 928L740 918L760 924L780 920L800 914L820 916L840 912L860 913L880 918L900 912L920 913L940 920L960 929L980 927L1000 930L1020 941L1040 940L1060 938L1080 944L1100 938L1120 944L1140 941L1160 947L1180 955L1200 960L1220 962L1240 957L1260 959L1280 953L1300 947L1320 947L1340 946L1360 941L1380 935L1400 935L1420 925L1440 923L1460 926L1480 924L1500 923L1520 924L1540 925L1560 921L1580 916L1600 920V1000Z",
    }.Select(d => { var g = Geometry.Parse(d); g.Freeze(); return g; }).ToArray();

    // x, y, 半径 ×10
    private static readonly short[] Stars =
    [
        1359,483,13, 232,52,13, 1324,62,18, 1531,307,18, 805,336,18, 1235,39,18, 358,434,13, 468,45,13, 566,164,10, 1368,138,13, 303,397,10, 1481,222,10, 1053,282,10, 1542,31,13, 1175,57,10, 543,298,13, 1185,552,18, 1338,183,13, 1513,249,10, 920,417,10, 1002,484,10, 1361,26,13, 1206,534,13, 1029,354,18, 499,121,18, 1394,146,10, 576,419,10, 714,348,13, 1551,36,13, 1113,104,10, 982,370,18, 943,301,13, 138,243,10, 958,55,10, 1171,363,18, 367,501,10, 1137,550,18, 1491,470,13, 1265,108,10, 979,559,18, 674,188,18, 1133,282,13, 1454,410,18, 506,331,10, 1195,556,13, 1253,529,10
    ];

    // 天空上 / 中 / 下、光晕、由远到近四层山
    private static string[] ColorsFor(string phase) => phase switch
    {
        "dawn" => ["#3D5F8C", "#8F9DBB", "#F0C9B8", "#FFE3BD", "#A99FB3", "#757F9E", "#485B7C", "#293B58"],
        "dusk" => ["#233A63", "#77638C", "#E79A7E", "#FFC98A", "#94688A", "#624F7A", "#3C3A60", "#212743"],
        "night" => ["#0D1C31", "#1D3A57", "#416A80", "#8FB6BD", "#335A70", "#234458", "#163042", "#0C1E2D"],
        _ => ["#2C6A94", "#5D9DBD", "#C3DDE0", "#F6F3DC", "#7FADBD", "#518A9F", "#2F6478", "#1A4153"],
    };

    private static readonly Brush PaperBase = Palette.Brush("#F5F4EE");
    private static readonly Brush PaperGlow = Frozen(new RadialGradientBrush(Color.FromArgb(120, 0xFB, 0xF0, 0xE6), Color.FromArgb(0, 0xFB, 0xF0, 0xE6)));
    private static readonly Brush PaperShade = Frozen(new RadialGradientBrush(Color.FromArgb(60, 0xE9, 0xE4, 0xD6), Color.FromArgb(0, 0xE9, 0xE4, 0xD6)));

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    /// <summary>纸色背景：米白底，右上一团暖光，左下略深一点，看着像纸而不是一整块平涂。</summary>
    private static void DrawPaper(DrawingContext dc, Rect area)
    {
        double w = area.Width, h = area.Height;
        dc.PushClip(new RectangleGeometry(area));
        dc.DrawRectangle(PaperBase, null, area);
        dc.DrawEllipse(PaperGlow, null, new Point(area.X + w * 0.82, area.Y + h * 0.05), w * 0.6, h * 0.7);
        dc.DrawEllipse(PaperShade, null, new Point(area.X + w * 0.1, area.Y + h * 1.0), w * 0.55, h * 0.55);
        dc.Pop();
    }

    public static string PhaseAt(DateTime now) => now.Hour switch
    {
        >= 5 and < 8 => "dawn",
        >= 8 and < 17 => "day",
        >= 17 and < 20 => "dusk",
        _ => "night",
    };

    private string _phase = "";
    public string Phase
    {
        get => _phase;
        set { if (_phase != value) { _phase = value; InvalidateVisual(); } }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth > 0 && ActualHeight > 0) Draw(dc, new Rect(0, 0, ActualWidth, ActualHeight), _phase);
    }

    public static void Draw(DrawingContext dc, Rect area, string phase)
    {
        if (phase == "paper") { DrawPaper(dc, area); return; }
        double w = area.Width, h = area.Height;
        var c = ColorsFor(phase).Select(s => (Color)ColorConverter.ConvertFromString(s)).ToArray();

        // 铺满窗口，左右居中、底边对齐
        var scale = Math.Max(w / W, h / H);
        dc.PushClip(new RectangleGeometry(area));
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, area.X + (w - W * scale) / 2, area.Y + h - H * scale));

        dc.DrawRectangle(new LinearGradientBrush([new(c[0], 0), new(c[1], 0.45), new(c[2], 0.78)], 90), null, new Rect(0, 0, W, H));
        if (phase == "night")
        {
            var star = Palette.Brush("#B3FFFFFF");
            for (var i = 0; i < Stars.Length; i += 3)
                dc.DrawEllipse(star, null, new Point(Stars[i], Stars[i + 1]), Stars[i + 2] / 10.0, Stars[i + 2] / 10.0);
        }
        Color Glow(byte a) => Color.FromArgb(a, c[3].R, c[3].G, c[3].B);
        dc.DrawEllipse(new RadialGradientBrush([new(Glow(217), 0), new(Glow(66), 0.4), new(Glow(0), 1)]), null, new Point(1240, 700), 620, 620);
        for (var i = 0; i < 4; i++) dc.DrawGeometry(new SolidColorBrush(c[4 + i]), null, Ridges[i]);

        dc.Pop();
        dc.Pop();
    }
}
