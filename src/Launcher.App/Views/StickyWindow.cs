using System.Globalization;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.App.Views;

/// <summary>
/// 桌面上的每日计划便利贴：几点做什么，可以勾掉、改、加，下面一段备注。
/// AI 通过本机接口也能改；AI 改的条目右边标着“AI”，顶上一条提示“AI 改了几处”，你点“保留”或“撤回”。
/// 不用 Theme.xaml 里的样式，托盘进程里单独开也不用加载整套界面资源。
/// </summary>
public sealed class StickyWindow : Window
{
    private static readonly Brush PaperBrush = Palette.Brush("#FFF8DC");    // 便利贴的淡黄
    private static readonly Brush HeadBrush = Palette.Brush("#F8EDBE");
    private static readonly Brush EdgeBrush = Palette.Brush("#E8D88E");
    private static readonly Brush DoneBrush = Palette.Brush("#A69F88");
    private static readonly Brush HoverBrush = Palette.Brush("#14000000");
    private static readonly Brush NowBrush = Palette.Brush("#14C96442");
    private static readonly Brush AiBarBrush = Palette.Brush("#F6E2D6");
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly LauncherHub _hub;
    private readonly Action _openWorkbench;
    private readonly Action<string>? _openWriting;
    private readonly Action? _shrink;
    private readonly Action<Action<StickySettings>> _save;
    private readonly DispatcherTimer _minute = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _saveBounds = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateOnly _day;
    private bool _loading = true;

    private readonly TextBlock _title = new() { FontFamily = Palette.Serif, FontSize = 14.5, Foreground = Palette.Ink, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { FontSize = 11.5, Foreground = Palette.Caption, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
    private readonly StackPanel _list = new() { Margin = new Thickness(6, 4, 6, 4) };
    private readonly Border _aiBar = new() { Background = AiBarBrush, Padding = new Thickness(12, 6, 8, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock _aiText = new() { Foreground = Palette.Accent, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _addBox = new() { Margin = new Thickness(10, 2, 10, 4) };
    private readonly TextBox _add = new();
    private readonly Border _noteBox = new() { Margin = new Thickness(10, 0, 10, 10), Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), Cursor = Cursors.IBeam };
    private readonly DockPanel _body = new();
    private readonly Button _pin, _fold;

    public StickyWindow(LauncherHub hub, Action openWorkbench, Action<Action<StickySettings>> save, Action<string>? openWriting = null, Action? shrink = null)
    {
        _hub = hub;
        _shrink = shrink;
        _openWriting = openWriting;
        _openWorkbench = openWorkbench;
        _save = save;
        _day = hub.Daily.Today;

        Title = "今日计划";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = PaperBrush;
        BorderBrush = EdgeBrush;
        BorderThickness = new Thickness(1);
        FontFamily = Palette.Ui;
        FontSize = 13;
        Foreground = Palette.Ink;
        UseLayoutRounding = true;
        MinWidth = 220;
        MinHeight = 40;
        WindowStartupLocation = WindowStartupLocation.Manual;

        // 顶上一行：标题、几件做完了，右边是打开工作台、置顶、折叠
        var open = Glyph("\uE8A7", "打开工作台", () => _openWorkbench());
        _pin = Glyph("\uE718", "总在最前", () => _save(s => s.Topmost = !s.Topmost));
        _fold = Glyph("\uE70E", "折起来", () => _save(s => s.Collapsed = !s.Collapsed));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { open, _pin, _fold } };
        if (_shrink is not null) buttons.Children.Add(Glyph("\uE921", "缩成悬浮球（点球再展开）", () => _shrink()));
        var head = new Border
        {
            Background = HeadBrush, Height = 38, Padding = new Thickness(12, 0, 4, 0), Cursor = Cursors.SizeAll,
            Child = new DockPanel { Children = { buttons.Dock(Dock.Right), new StackPanel { Orientation = Orientation.Horizontal, Children = { _title, _count } } } },
        };
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { _save(s => s.Collapsed = !s.Collapsed); return; }
            try { DragMove(); } catch (InvalidOperationException) { }
        };

        // AI 改过时的提示条
        var keep = TextButton("保留", () => _hub.Daily.AcceptAi(_day), Palette.Accent);
        var undo = TextButton("撤回", () => { if (!_hub.Daily.UndoAi(_day)) Render(); }, Palette.Ink);
        _aiBar.Child = new DockPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { keep, undo } }.Dock(Dock.Right), _aiText } };
        _aiBar.ToolTip = "保留：AI 的改动都留下；撤回：退回 AI 上一次改之前的样子";

        // 加一条
        _add.Background = Brushes.Transparent;
        _add.BorderThickness = new Thickness(0, 0, 0, 1);
        _add.BorderBrush = EdgeBrush;
        _add.Padding = new Thickness(2, 5, 2, 5);
        _add.FontSize = 13;
        _add.CaretBrush = Palette.Accent;
        var hint = new TextBlock { Text = "加一条，回车保存（可以写 9:00-10:30 开头）", Foreground = Palette.Caption, FontSize = 12.5, Margin = new Thickness(4, 6, 0, 0), IsHitTestVisible = false };
        _add.TextChanged += (_, _) => hint.Visibility = _add.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _add.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || _add.Text.Trim().Length == 0) return;
            var (start, end, text) = DailyPlans.ParseLine(_add.Text);
            _hub.Daily.Change(_day, false, p => p.Items.Add(new PlanItem { Text = text, Start = start, End = end }));
            _add.Clear();
            e.Handled = true;
        };
        _addBox.Children.Add(_add);
        _addBox.Children.Add(hint);

        _noteBox.MouseLeftButtonUp += (_, _) => EditNote();

        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _body.Children.Add(_aiBar.Dock(Dock.Top));
        _body.Children.Add(_noteBox.Dock(Dock.Bottom));
        _body.Children.Add(_addBox.Dock(Dock.Bottom));
        _body.Children.Add(scroll);
        var root = new DockPanel();
        root.Children.Add(head.Dock(Dock.Top));
        root.Children.Add(_body);
        Content = root;

        // 别的地方（AI 接口、另一个进程）改了今天的计划，跟着刷新
        _hub.Daily.Changed += key => Dispatcher.BeginInvoke(() => { if (key == DailyPlans.Key(_day)) Render(); });
        _hub.Tasks.Changed += () => Dispatcher.BeginInvoke(Render);
        // 每半分钟看一眼：过了零点换成新的一天，“正在做”的那条也跟着时间走
        _minute.Tick += (_, _) =>
        {
            var today = _hub.Daily.Today;
            if (today != _day) { _day = today; _hub.Daily.Refresh(_day); }
            Render();
        };
        _saveBounds.Tick += (_, _) => { _saveBounds.Stop(); SaveBounds(); };
        LocationChanged += (_, _) => { if (!_loading) { _saveBounds.Stop(); _saveBounds.Start(); } };
        SizeChanged += (_, _) => { if (!_loading) { _saveBounds.Stop(); _saveBounds.Start(); } };
        Loaded += (_, _) => _loading = false;
        Closed += (_, _) => { _minute.Stop(); _saveBounds.Stop(); };

        ApplySettings();
        Render();
        _minute.Start();
    }

    /// <summary>设置变了（置顶、折叠、位置）：跟着变。</summary>
    public void ApplySettings()
    {
        var s = _hub.Config.Settings.Sticky;
        _loading = true;
        Topmost = s.Topmost;
        _pin.Content = s.Topmost ? "\uE77A" : "\uE718";
        _pin.ToolTip = s.Topmost ? "不再总在最前" : "总在最前";
        _pin.Foreground = s.Topmost ? Palette.Accent : Palette.Caption;
        _fold.Content = s.Collapsed ? "\uE70D" : "\uE70E";
        _fold.ToolTip = s.Collapsed ? "展开" : "折起来";
        Width = s.Width;
        _body.Visibility = s.Collapsed ? Visibility.Collapsed : Visibility.Visible;
        ResizeMode = s.Collapsed ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;
        Height = s.Collapsed ? 40 : s.Height;
        var area = SystemParameters.WorkArea;
        // 没放过就放在右上角；存的位置跑出屏幕了（换了显示器）也拉回来
        var left = s.X ?? area.Right - Width - 24;
        var top = s.Y ?? area.Top + 24;
        Left = Math.Clamp(left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80);
        Top = Math.Clamp(top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _loading = false);
    }

    private void SaveBounds()
    {
        var collapsed = _hub.Config.Settings.Sticky.Collapsed;
        var (x, y, w, h) = (Math.Round(Left), Math.Round(Top), Math.Round(ActualWidth), Math.Round(ActualHeight));
        var s = _hub.Config.Settings.Sticky;
        if (s.X == x && s.Y == y && s.Width == w && (collapsed || s.Height == h)) return;
        _save(st => { st.X = x; st.Y = y; st.Width = w; if (!collapsed) st.Height = h; });
    }

    // ---------- 画内容 ----------

    private void Render()
    {
        var plan = _hub.Daily.Get(_day);
        var zh = CultureInfo.GetCultureInfo("zh-CN");
        _title.Text = $"今日计划 · {_day.ToString("M月d日 ddd", zh)}";
        var done = plan.Items.Count(i => i.Done);
        _count.Text = plan.Items.Count == 0 ? "" : $"{done}/{plan.Items.Count}";

        var pending = plan.PendingAi;
        _aiBar.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
        _aiText.Text = $"AI 改了 {pending} 处" + (plan.RemovedByAi > 0 ? $"（删了 {plan.RemovedByAi} 条）" : "");

        _list.Children.Clear();
        var now = _hub.Daily.Now;
        foreach (var item in plan.Items) _list.Children.Add(Row(item, now));
        if (plan.Items.Count == 0) _list.Children.Add(Empty());

        _noteBox.Background = plan.NoteByAi ? AiBarBrush : HoverBrush;
        _noteBox.Child = plan.Note is { Length: > 0 } note
            ? new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Palette.Ink, ToolTip = plan.NoteByAi ? "AI 写的备注，点一下可以改" : "点一下改备注" }
            : new TextBlock { Text = "备注：今天的重点、要记住的事", FontSize = 12.5, Foreground = Palette.Caption };
    }

    private UIElement Empty()
    {
        var box = new StackPanel { Margin = new Thickness(8, 14, 8, 6) };
        box.Children.Add(new TextBlock { Text = "今天还没有计划。在下面写一条，或者让 AI 帮你排。", TextWrapping = TextWrapping.Wrap, Foreground = Palette.Caption, FontSize = 12.5 });
        var yesterday = _day.AddDays(-1);
        var left = _hub.Daily.Get(yesterday).Items.Count(i => !i.Done);
        if (left > 0) box.Children.Add(TextButton($"把昨天没做完的 {left} 条搬过来", () => _hub.Daily.CarryOver(yesterday, _day), Palette.Accent).Margin(0, 8));
        return box;
    }

    private FrameworkElement Row(PlanItem item, DateTime now)
    {
        var isNow = !item.Done && item.Start is { } s && TimeOnly.TryParse(s, out var st)
                    && _day == DateOnly.FromDateTime(now) && TimeOnly.FromDateTime(now) >= st
                    && TimeOnly.FromDateTime(now) < (item.End is { } e && TimeOnly.TryParse(e, out var en) ? en : st.AddHours(1));

        // 勾选圈
        var check = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.4), Margin = new Thickness(0, 2, 8, 0),
            BorderBrush = item.Done ? Palette.Accent : Palette.Caption, Background = item.Done ? Palette.Accent : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand, ToolTip = item.Done ? "改回没做完" : "做完了",
            Child = item.Done ? Icons.Draw(Icons.Check, 11, Brushes.White, 2.6) : null,
        };
        check.MouseLeftButtonUp += (_, e) => { e.Handled = true; _hub.SetPlanDone(_day, item.Id, !item.Done, byAi: false); };

        var time = new TextBlock
        {
            Text = DailyPlans.TimeLabel(item), FontFamily = Palette.Digits, FontSize = 12, Margin = new Thickness(0, 1, 8, 0),
            Foreground = item.Done ? DoneBrush : isNow ? Palette.Accent : Palette.Caption, VerticalAlignment = VerticalAlignment.Top,
        };
        var text = new TextBlock
        {
            Text = item.Text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = item.Done ? DoneBrush : Palette.Ink,
            FontWeight = isNow ? FontWeights.SemiBold : FontWeights.Normal,
            TextDecorations = item.Done ? TextDecorations.Strikethrough : null,
            ToolTip = item.TaskId is null ? "双击修改" : "双击修改；连着一条任务，勾掉时任务也会完成",
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(time, 1);
        Grid.SetColumn(text, 2);
        grid.Children.Add(check);
        grid.Children.Add(time);
        grid.Children.Add(text);
        if (item.Ai)
        {
            var badge = new Border
            {
                Background = Palette.AccentSoft, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(6, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Top, ToolTip = "AI 加的或改的，你还没确认",
                Child = new TextBlock { Text = "AI", FontSize = 10.5, Foreground = Palette.Accent, FontWeight = FontWeights.SemiBold },
            };
            Grid.SetColumn(badge, 3);
            grid.Children.Add(badge);
        }

        var row = new Border
        {
            Child = grid, Padding = new Thickness(6, 5, 6, 5), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 1, 0, 1),
            Background = isNow ? NowBrush : Brushes.Transparent,
            BorderBrush = isNow ? Palette.Accent : null, BorderThickness = isNow ? new Thickness(2, 0, 0, 0) : new Thickness(0),
        };
        if (!isNow)
        {
            row.MouseEnter += (_, _) => row.Background = HoverBrush;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        }
        row.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { e.Handled = true; EditItem(row, item); } };

        var menu = new ContextMenu();
        // 连着写作台里的一篇：右键可以直接打开（打开菜单时才去找，平时不读文稿）
        if (item.TaskId is { } taskId && _openWriting is not null)
            menu.Opened += (_, _) =>
            {
                if (menu.Items.OfType<MenuItem>().Any(m => m.Tag as string == "writing")) return;
                if (_hub.Writing.List().FirstOrDefault(d => d.TaskId == taskId) is not { } doc) return;
                var open = Ui.MenuItem("在写作台打开", () => _openWriting(doc.Id));
                open.Tag = "writing";
                menu.Items.Insert(0, open);
            };
        menu.Items.Add(Ui.MenuItem("修改", () => EditItem(row, item)));
        menu.Items.Add(Ui.MenuItem("移到明天", () =>
        {
            _hub.Daily.Change(_day.AddDays(1), false, p => p.Items.Add(new PlanItem { Text = item.Text, Start = item.Start, End = item.End, TaskId = item.TaskId }));
            _hub.Daily.Change(_day, false, p => p.Items.RemoveAll(i => i.Id == item.Id));
        }));
        menu.Items.Add(Ui.MenuItem("删掉", () => _hub.Daily.Change(_day, false, p => p.Items.RemoveAll(i => i.Id == item.Id)), danger: true));
        row.ContextMenu = menu;
        return row;
    }

    // ---------- 改 ----------

    private void EditItem(Border row, PlanItem item)
    {
        var time = DailyPlans.TimeLabel(item).Replace('–', '-');
        var box = new TextBox
        {
            Text = time.Length == 0 ? item.Text : $"{time} {item.Text}", FontSize = 13, Padding = new Thickness(4, 3, 4, 3),
            BorderBrush = Palette.Accent, BorderThickness = new Thickness(1), Background = Palette.Paper, CaretBrush = Palette.Accent,
            ToolTip = "回车保存，Esc 取消，删空就是删掉这条",
        };
        var saved = false;
        void Save()
        {
            if (saved) return;
            saved = true;
            var line = box.Text.Trim();
            if (line.Length == 0) { _hub.Daily.Change(_day, false, p => p.Items.RemoveAll(i => i.Id == item.Id)); return; }
            var (start, end, text) = DailyPlans.ParseLine(line);
            _hub.Daily.Change(_day, false, p =>
            {
                if (p.Items.FirstOrDefault(i => i.Id == item.Id) is not { } i) return;
                i.Text = text;
                i.Start = start;
                i.End = end;
            });
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Save(); }
            else if (e.Key == Key.Escape) { e.Handled = true; saved = true; Render(); }
        };
        box.LostKeyboardFocus += (_, _) => Save();
        row.Child = box;
        Activate();
        box.Focus();
        box.SelectAll();
    }

    private void EditNote()
    {
        if (_noteBox.Child is TextBox) return;
        var plan = _hub.Daily.Get(_day);
        var box = new TextBox
        {
            Text = plan.Note ?? "", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 44, FontSize = 12.5,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, CaretBrush = Palette.Accent,
            ToolTip = "点到别处就保存，Esc 取消",
        };
        var cancelled = false;
        box.KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; cancelled = true; Render(); } };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (cancelled) return;
            var note = box.Text;
            if ((note.Trim().Length == 0 ? null : note.Trim()) == plan.Note) { Render(); return; }
            _hub.Daily.Change(_day, false, p => p.Note = note);
        };
        _noteBox.Child = box;
        Activate();
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    // ---------- 小控件 ----------

    private static Button Glyph(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = glyph, FontFamily = Glyphs, FontSize = 12, Width = 30, Height = 30, ToolTip = tip, Foreground = Palette.Caption,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Focusable = false,
            Template = FlatTemplate(),
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static Button TextButton(string text, Action click, Brush color)
    {
        var b = new Button
        {
            Content = text, FontSize = 12.5, Foreground = color, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 3, 8, 3), Cursor = Cursors.Hand, Focusable = false, Template = FlatTemplate(), HorizontalAlignment = HorizontalAlignment.Left,
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>没有边框的按钮，悬停时有一层很淡的底。</summary>
    private static ControlTemplate FlatTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "b");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBrush, "b"));
        t.Triggers.Add(hover);
        return t;
    }
}
