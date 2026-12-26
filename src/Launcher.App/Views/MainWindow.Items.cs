using Launcher.App.Services;

namespace Launcher.App.Views;

/// <summary>图标网格、搜索框、拖放添加。</summary>
public partial class MainWindow
{
    private static readonly (string Id, string Name)[] Engines = [("bing", "必应"), ("baidu", "百度"), ("google", "Google")];
    private readonly List<Action<bool>> _resultActions = []; // 参数：是否按着 Ctrl
    private int _selected;

    private int IconSize => Math.Clamp(_hub.Config.Settings.IconSize, 40, 72);

    private void SetUpItems()
    {
        SearchBox.TextChanged += (_, _) => RefreshResults();
        SearchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && _resultActions.Count > 0) { Select(_selected + (e.Key == Key.Down ? 1 : -1)); e.Handled = true; }
            else if (e.Key == Key.Enter && _resultActions.Count > 0) { _resultActions[_selected](Keyboard.Modifiers == ModifierKeys.Control); e.Handled = true; }
        };
        EngineButton.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = EngineButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (id, name) in Engines) menu.Items.Add(Ui.MenuItem(name, () => SaveSettings(s => s.SearchEngine = id)));
            menu.IsOpen = true;
        };
        DragOver += (_, e) => { e.Effects = DragDropEffects.Copy | DragDropEffects.Link; DropHint.Visibility = Visibility.Visible; e.Handled = true; };
        DragLeave += (_, _) => DropHint.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
    }

    private void SaveSettings(Action<LauncherSettings> change)
    {
        try { _hub.UpdateConfig(c => change(c.Settings)); }
        catch (Exception ex) when (ex is IOException or ConfigException or UnauthorizedAccessException) { ShowToast(ex.Message, true); }
    }

    private void TryConfig(Action change, string? done = null)
    {
        try { change(); if (done is not null) ShowToast(done); }
        catch (Exception ex) when (ex is IOException or ConfigException or ArgumentException or UnauthorizedAccessException) { ShowToast(ex.Message, true); }
    }

    // ---------- 图标 ----------

    private void RefreshTiles()
    {
        Tiles.CellWidth = IconSize + 26;
        Tiles.CellHeight = IconSize + 26;
        Tiles.Children.Clear();
        if (_page == _hub.Config.Groups[0].Id)
        {
            if (_hub.Config.Settings.ShowAnniversary) Tiles.Children.Add(Widget(ref _anniversaryTile, _anniversary, "纪念日", 4, 2));
            if (_hub.Config.Settings.ShowTodo) Tiles.Children.Add(Widget(ref _todoTile, _todayCard, "待办", 3, 2));
        }
        foreach (var item in ConfigService.ItemsForGroup(_hub.Config, _page)) Tiles.Children.Add(Tile(item));

        var add = new Border
        {
            Width = IconSize, Height = IconSize, CornerRadius = new CornerRadius(IconSize * 0.25), Background = Palette.Tint,
            BorderBrush = Palette.GlassEdge, BorderThickness = new Thickness(1), Child = Icons.Draw(Icons.Plus, 22, Palette.TextDim),
        };
        Tiles.Children.Add(TileButton(add, "添加", "添加网址、程序、文件夹或脚本", () => OpenItemSheet(null)));
    }

    private Grid? _anniversaryTile, _todoTile;

    /// <summary>小组件：上面是卡片，左右边缘和图标对齐，下面和图标一样带名字。</summary>
    private Grid Widget(ref Grid? tile, FrameworkElement card, string name, int cols, int rows)
    {
        if (tile is null)
        {
            var label = Label(name);
            Grid.SetRow(label, 1);
            tile = new Grid { RowDefinitions = { new(), new() { Height = GridLength.Auto } }, Children = { card, label } };
            TilePanel.SetSpan(tile, new Size(cols, rows));
        }
        card.Margin = new Thickness((Tiles.CellWidth - IconSize) / 2, 0, (Tiles.CellWidth - IconSize) / 2, 0);
        return tile;
    }

    /// <summary>
    /// 纸色背景上直接用深色字。照片或远山背景上用白字，下面垫一层偏移 1px 的深色，浅色壁纸上也看得清，比阴影特效省得多。
    /// </summary>
    private Grid Label(string name)
    {
        TextBlock Text(Brush color)
        {
            var t = Ui.Text(name, 12, color);
            t.MaxWidth = IconSize + 26;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            return t;
        }
        var grid = new Grid { Height = 16, Margin = new Thickness(0, 7, 0, 3) };
        if (_onPhoto) { grid.Children.Add(Text(ShadeBrush).Margin(0, 1.2)); grid.Children.Add(Text(Brushes.White)); }
        else grid.Children.Add(Text(Palette.Text));
        return grid;
    }

    private Button Tile(Item item)
    {
        var b = TileButton(IconFor(item, IconSize), item.Name, $"{item.Name}\n{item.Target}", () => Open(item));
        b.Tag = item.Id;
        b.ContextMenuOpening += (_, _) => b.ContextMenu = ItemMenu(item); // 右键时才建菜单
        b.ContextMenu = new ContextMenu();
        EnableDrag(b);
        return b;
    }

    private Button TileButton(UIElement icon, string name, string tip, Action click)
    {
        var b = Ui.Button("TileButton", new StackPanel { Children = { icon, Label(name) } }, click);
        b.ToolTip = tip;
        ToolTipService.SetInitialShowDelay(b, 700);
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    private static readonly Brush ShadeBrush = Palette.Brush("#A6000000");

    private FrameworkElement IconFor(Item item, double size)
    {
        var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.25), HorizontalAlignment = HorizontalAlignment.Center };
        var cached = _icons.GetOrQueue(item);
        if (cached is { } c)
        {
            var part = c.Full ? 1 : item.Type is ItemTypes.App or ItemTypes.File or ItemTypes.Folder ? 0.76 : 0.64;
            var image = IconService.Load(c.Path, (int)Math.Ceiling(size * part * VisualTreeHelper.GetDpi(this).DpiScaleX));
            if (image is not null)
            {
                box.Background = Brushes.White;
                box.BorderBrush = Palette.Line;
                box.BorderThickness = new Thickness(1); // 白色图标在米白底上靠这道细边分出来
                if (c.Full && FillsEdge(image)) // 白底上再铺图，图标四角透明也不会漏出壁纸
                    box.Child = new Border { CornerRadius = box.CornerRadius, Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill } };
                else if (c.Full) box.Child = new Image { Source = image, Width = size * 0.72, Height = size * 0.72 }; // 镂空的标志留出白边
                else box.Child = new Image { Source = image, Width = size * part, Height = size * part };
                return box;
            }
        }
        box.Background = Palette.ForName(item.Name);
        if (item.Type == ItemTypes.Script) box.Child = Icons.Draw(Icons.Script, size * 0.5, Brushes.White, 1.9);
        else
        {
            var first = item.Name.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(item.Name).ToUpperInvariant() : "?";
            var t = Ui.Text(first, size * 0.4, Brushes.White, bold: true);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            box.Child = t;
        }
        return box;
    }

    /// <summary>图片上边缘中间不透明，说明它本身就是一整块图标。</summary>
    private static bool FillsEdge(System.Windows.Media.Imaging.BitmapSource image)
    {
        var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        bgra.CopyPixels(new Int32Rect(bgra.PixelWidth / 2, Math.Min(2, bgra.PixelHeight - 1), 1, 1), pixel, 4, 0);
        return pixel[3] > 200;
    }

    // ---------- 拖动排序 ----------

    private void EnableDrag(Button tile)
    {
        Point start = default;
        var dragging = false;
        tile.PreviewMouseLeftButtonDown += (_, e) => { start = e.GetPosition(Tiles); dragging = false; };
        tile.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || start == default) return;
            var at = e.GetPosition(Tiles);
            if (!dragging)
            {
                if ((at - start).Length < 6) return;
                dragging = true;
                Tiles.Order = Tiles.Children.Cast<UIElement>().ToList();
                Panel.SetZIndex(tile, 1);
                tile.Opacity = 0.9;
                tile.ToolTip = null;
                tile.CaptureMouse();
            }
            // 移到哪个图标上，就排到它的位置；小组件和“添加”不参与
            var order = Tiles.Order!;
            var over = order.OfType<Button>().FirstOrDefault(b => b != tile && b.Tag is string && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(b).Contains(at));
            if (over is not null)
            {
                var to = order.IndexOf(over);
                order.Remove(tile);
                order.Insert(to, tile);
                Tiles.InvalidateMeasure();
                Tiles.UpdateLayout();
            }
            var slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(tile);
            tile.RenderTransform = new TranslateTransform(at.X - slot.X - slot.Width / 2, at.Y - slot.Y - IconSize / 2.0);
            e.Handled = true;
        };
        void End(bool save)
        {
            start = default;
            if (!dragging) return;
            dragging = false;
            var ids = Tiles.Order!.OfType<Button>().Select(b => b.Tag).OfType<string>().ToList();
            Tiles.Order = null;
            tile.ReleaseMouseCapture();
            Panel.SetZIndex(tile, 0);
            // 保存后会按新顺序重画
            if (save) TryConfig(() => _hub.UpdateConfig(c => { if (c.Groups.Find(g => g.Id == _page) is { } g) g.PinnedItems = ids; }));
            else RefreshTiles();
        }
        tile.PreviewMouseLeftButtonUp += (_, e) => { if (dragging) { e.Handled = true; End(true); } else start = default; };
        tile.LostMouseCapture += (_, _) => { if (dragging) End(false); };
    }

    /// <summary>后台取到图标后，只换那一个格子。</summary>
    public void OnIconReady(string itemId)
    {
        var item = _hub.FindItem(itemId);
        if (item is null) return;
        foreach (var b in Tiles.Children.OfType<Button>())
            if (b.Tag as string == itemId && b.Content is StackPanel p) { p.Children.RemoveAt(0); p.Children.Insert(0, IconFor(item, IconSize)); }
    }

    private void Open(Item item, bool admin = false)
    {
        if (item.Type == ItemTypes.Script)
        {
            OpenRunSheet(_hub.Scripts.Start(item));
            return;
        }
        var r = _hub.Launch(item, admin);
        if (r.Ok) _app.HidePanel();
        else ShowToast(r.Message ?? "启动失败", r.Error != "cancelled");
    }

    private ContextMenu ItemMenu(Item item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.MenuItem(item.Type == ItemTypes.Script ? "运行" : "打开", () => Open(item)));
        if (item.Type == ItemTypes.App) menu.Items.Add(Ui.MenuItem("以管理员身份运行", () => Open(item, admin: true)));
        if (item.Type is ItemTypes.App or ItemTypes.File or ItemTypes.Folder)
            menu.Items.Add(Ui.MenuItem("打开所在位置", () =>
            {
                var r = _hub.Launcher.OpenLocation(item);
                if (r.Ok) _app.HidePanel(); else ShowToast(r.Message ?? "打不开", true);
            }));
        menu.Items.Add(Ui.MenuItem("编辑", () => OpenItemSheet(item)));

        var home = _hub.Config.Groups.FirstOrDefault();
        if (home is not null && item.Group != home.Id)
        {
            var pinned = home.PinnedItems?.Contains(item.Id) == true;
            menu.Items.Add(Ui.MenuItem(pinned ? $"从{home.Name}移走" : $"放到{home.Name}", () => TryConfig(() => _hub.UpdateConfig(c =>
            {
                var pins = c.Groups[0].PinnedItems ??= [];
                if (!pins.Remove(item.Id)) pins.Add(item.Id);
            }))));
        }
        menu.Items.Add(Ui.MenuItem("移到最前", () => TryConfig(() => _hub.UpdateConfig(c =>
        {
            var pins = c.Groups.First(g => g.Id == _page).PinnedItems ??= [];
            pins.Remove(item.Id);
            pins.Insert(0, item.Id);
        }))));
        menu.Items.Add(Ui.MenuItem("删除", () => TryConfig(() =>
        {
            _hub.DeleteItem(item.Id);
            ShowToast($"已删除 {item.Name}", action: ("撤销", () => TryConfig(() => _hub.UpdateConfig(c => c.Items.Add(item)))));
        }), danger: true));
        return menu;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        var group = _page == TasksPage ? _hub.Config.Groups[0].Id : _page;
        var targets = e.Data.GetDataPresent(DataFormats.FileDrop) ? (e.Data.GetData(DataFormats.FileDrop) as string[] ?? []).Take(20).ToList()
            : e.Data.GetData(DataFormats.UnicodeText) is string text && text.Trim() is var url && (url.StartsWith("http://") || url.StartsWith("https://")) ? [url.Split('\n')[0].Trim()]
            : [];
        if (targets.Count == 0) return;
        TryConfig(() =>
        {
            var names = targets.Select(t => _hub.AddItem(t, null, group).Name).ToList();
            ShowToast("已添加 " + string.Join("、", names));
        });
    }

    // ---------- 搜索 ----------

    private void RefreshSearchBar()
    {
        var engine = Engines.FirstOrDefault(e => e.Id == _hub.Config.Settings.SearchEngine, Engines[0]);
        EngineButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Icons.Draw(Icons.Search, 18, Palette.TextDim, 1.9), Icons.Draw(Icons.Chevron, 12, Palette.TextDim, 2.2).Margin(3) } };
        EngineButton.ToolTip = $"现在用{engine.Name}，点击切换";
        SearchBox.Tag = "搜索，或用 + 开头记任务";
    }

    private static int Score(Item item, string q)
    {
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;
        if (item.Name.Equals(q, ic)) return 100;
        if (item.Name.StartsWith(q, ic)) return 80;
        if (item.Id.StartsWith(q, ic)) return 70;
        if (item.Name.Contains(q, ic)) return 60;
        if (item.Id.Contains(q, ic)) return 40;
        return Uri.TryCreate(item.Target, UriKind.Absolute, out var u) && u.Scheme.StartsWith("http") && u.Host.Contains(q, ic) ? 40 : 0;
    }

    private void RefreshResults()
    {
        ResultList.Children.Clear();
        _resultActions.Clear();
        var q = SearchBox.Text.Trim();
        Results.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (q.Length == 0) return;

        if (q[0] is '+' or '＋')
        {
            var rest = q[1..].Trim();
            if (rest.Length == 0) { AddResult(Badge(Icons.Tasks), "继续输入任务，例如 明天15:00 交周报 #工作 !高", "", _ => { }); Select(0); return; }
            var draft = QuickAddParser.Parse(rest, DateTime.Now);
            AddResult(Badge(Icons.Plus), "记任务：" + draft.Title, Meta(draft), _ =>
            {
                var t = _hub.Tasks.Add(draft);
                SearchBox.Clear();
                ShowToast($"已记下 {t.Title}", action: ("撤销", () => _hub.Tasks.Delete(t.Id)));
            });
            Select(0);
            return;
        }

        foreach (var item in _hub.Config.Items.Select(i => (i, s: Score(i, q))).Where(x => x.s > 0).OrderByDescending(x => x.s).Take(6).Select(x => x.i))
            AddResult(IconFor(item, 28), item.Name, _hub.Config.Groups.FirstOrDefault(g => g.Id == item.Group)?.Name ?? "", ctrl => Open(item, ctrl && item.Type == ItemTypes.App));
        foreach (var task in _hub.Tasks.Query("open", text: q).Take(3))
            AddResult(Badge(Icons.Tasks), task.Title, Meta(task), _ => { if (task.Plan is null) OpenTaskSheet(task); else OpenPlan(task.Id); });
        var url = SearchUrlBuilder.Build(q, _hub.Config.Settings.SearchEngine)!;
        var isUrl = !url.EndsWith(Uri.EscapeDataString(q), StringComparison.Ordinal);
        var engine = Engines.FirstOrDefault(e => e.Id == _hub.Config.Settings.SearchEngine, Engines[0]).Name;
        AddResult(Badge(Icons.Search), isUrl ? $"打开 {url}" : $"用{engine}搜索“{q}”", "", _ =>
        {
            var r = _hub.Launch(new Item { Id = "search", Name = "网页", Type = ItemTypes.Url, Target = url });
            if (r.Ok) _app.HidePanel(); else ShowToast(r.Message ?? "打不开浏览器", true);
        });
        Select(0);
    }

    private static FrameworkElement Badge(string icon) => new Border
    {
        Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = Palette.GlassHover, Child = Icons.Draw(icon, 16, Palette.Text, 2),
    };

    private void AddResult(FrameworkElement icon, string text, string meta, Action<bool> run)
    {
        var index = _resultActions.Count;
        _resultActions.Add(run);
        var row = new DockPanel();
        row.Children.Add(icon.Dock(Dock.Left));
        row.Children.Add(Ui.Text(meta, 11.5, Palette.TextDim).Margin(12).Dock(Dock.Right));
        row.Children.Add(Ui.Text(text, 13).Margin(10));
        var box = new Border { Child = row, Padding = new Thickness(8, 5, 12, 5), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        box.MouseEnter += (_, _) => Select(index);
        box.MouseLeftButtonUp += (_, _) => run(false);
        ResultList.Children.Add(box);
    }

    private void Select(int index)
    {
        var n = ResultList.Children.Count;
        if (n == 0) return;
        _selected = (index % n + n) % n;
        for (var i = 0; i < n; i++) ((Border)ResultList.Children[i]).Background = i == _selected ? Palette.GlassHover : Brushes.Transparent;
    }
}
