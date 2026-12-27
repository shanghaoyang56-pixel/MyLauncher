using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Launcher.App.Views;

/// <summary>
/// 毛玻璃底的边框。壁纸只在更换时模糊一次，存成一张 320 像素宽的小图（约 250 KB），
/// 每块玻璃画出自己位置对应的那一部分，不用实时模糊。
/// </summary>
public sealed class Frost : Border
{
    private static BitmapSource? _backdrop;
    private static Size _window;
    private static double _dim;
    private static event Action? Changed;

    /// <summary>玻璃上盖的颜色。</summary>
    public Brush Tint { get; set; } = Palette.Tint;

    private Point _at;

    public Frost()
    {
        SnapsToDevicePixels = false;
        Loaded += (_, _) => { Changed += InvalidateVisual; LayoutUpdated += Follow; Follow(null, EventArgs.Empty); };
        Unloaded += (_, _) => { Changed -= InvalidateVisual; LayoutUpdated -= Follow; };
    }

    /// <summary>窗口关掉时丢掉模糊底图（约 250 KB），下次打开窗口会重新生成。</summary>
    public static void Clear() => _backdrop = null;

    public static bool HasBackdrop => _backdrop is not null;

    /// <summary>用当前壁纸重新生成模糊底图。</summary>
    public static void Update(Action<DrawingContext, Rect> draw, Size window, double dim)
    {
        const int width = 320;
        const double blur = 16;
        var height = Math.Max(1, (int)(width * window.Height / window.Width));
        var visual = new DrawingVisual { Effect = new BlurEffect { Radius = blur, RenderingBias = RenderingBias.Quality } };
        // 往外多画一圈，边缘才不会因为模糊变透明
        using (var dc = visual.RenderOpen()) draw(dc, new Rect(-blur, -blur, width + blur * 2, height + blur * 2));
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        (_backdrop, _window, _dim) = (target, window, dim);
        Changed?.Invoke();
    }

    /// <summary>滚动或排版后位置变了，要重画成新位置的背景。</summary>
    private void Follow(object? sender, EventArgs e)
    {
        if (!IsVisible || Window.GetWindow(this) is not { } w || !w.IsAncestorOf(this)) return;
        Point at;
        // 排版中途（比如卡片刚从一个格子挪到另一个格子）可能暂时找不到上级，这一下先跳过，下次排版再算
        try { at = TransformToAncestor(w).Transform(default); }
        catch (InvalidOperationException) { return; }
        if (at == _at) return;
        _at = at;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = CornerRadius.TopLeft;
        if (w <= 0 || h <= 0) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), r, r));
        if (_backdrop is not null)
        {
            dc.DrawImage(_backdrop, new Rect(-_at.X, -_at.Y, _window.Width, _window.Height));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(_dim * 255), 0, 0, 0)), null, new Rect(0, 0, w, h));
        }
        dc.DrawRectangle(Tint, null, new Rect(0, 0, w, h));
        dc.Pop();
        if (BorderThickness.Left > 0 && BorderBrush is not null)
            dc.DrawRoundedRectangle(null, new Pen(BorderBrush, BorderThickness.Left), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)), r, r);
    }
}
