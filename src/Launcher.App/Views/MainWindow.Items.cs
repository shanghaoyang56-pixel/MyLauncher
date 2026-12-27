using Launcher.App.Services;

namespace Launcher.App.Views;

/// <summary>图标网格、搜索框、拖放添加。</summary>
public partial class MainWindow
{
    private static readonly (string Id, string Name)[] Engines = [("bing", "必应"), ("baidu", "百度"), ("google", "Google")];

    /// <summary>收起后界面保留多久：越长再呼出越快，越短越省内存。</summary>
    private static readonly (int Value, string Text)[] KeepAliveChoices = [(1, "马上"), (20, "20 秒"), (120, "2 分钟"), (600, "10 分钟")];

    private static string KeepAliveText(int seconds) => seconds <= 1 ? "后马上" : seconds < 60 ? $" {seconds} 秒后" : $" {seconds / 60} 分钟后";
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
            var menu = new ContextMenu { PlacementTarget = EngineButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, HorizontalOffset = -20 };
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
            // 两张卡片正好排满第一行：一共几列按窗口宽度算，纪念日占一半（单数时多一列）
            var s = _hub.Config.Settings;
            var cols = TilePanel.ColumnsFor(s.WindowWidth - 2 * 56 + 26, Tiles.CellWidth);
            int left = s.ShowTodo ? (cols + 1) / 2 : Math.Min(cols, 5), right = s.ShowAnniversary ? cols - left : Math.Min(cols, 5);
            if (s.ShowAnniversary) Tiles.Children.Add(Widget(ref _anniversaryTile, _anniversary, left));
            if (s.ShowTodo) Tiles.Children.Add(Widget(ref _todoTile, _todayCard, Math.Max(1, right)));
        }
        // 倒计时占两列两行，放在图标区的最前面，图标从它右边排起
        if (_page == _hub.Config.Groups[0].Id && _hub.Config.Settings.ShowCountdown)
        {
            RefreshCountdown();
            Tiles.Children.Add(Widget(ref _countdownTile, _countdownCard, 2));
        }
        var shown = ConfigService.ItemsForGroup(_hub.Config, _page);
        foreach (var item in shown) Tiles.Children.Add(Tile(item));
        if (_page == _hub.Config.Groups[0].Id && _hub.Config.Settings.ShowFrequent) AddFrequentTiles(shown);

        // “添加”画成虚线框，和真的图标分开
        var add = new Grid
        {
            Width = IconSize, Height = IconSize,
            Children =
            {
                new System.Windows.Shapes.Rectangle { RadiusX = IconSize * 0.27, RadiusY = IconSize * 0.27, Stroke = _onPhoto ? DashOnPhoto : Palette.Dash, StrokeThickness = 1.5, StrokeDashArray = [3, 2.5], Fill = _onPhoto ? FillOnPhoto : Brushes.Transparent },
                Icons.Draw(Icons.Plus, 20, _onPhoto ? Brushes.White : Palette.Caption, 1.8),
            },
        };
        Tiles.Children.Add(TileButton(add, "添加", "添加网址、程序、文件夹或脚本", () => OpenItemSheet(null)));
    }

    /// <summary>
    /// 首页摆好的图标后面，补上常用但没摆上来的（别的分区的条目、开始菜单里的程序），最多 6 个。
    /// 这些图标不能拖动排序，右键可以放到首页，放上来以后就和其他图标一样了。
    /// </summary>
    private void AddFrequentTiles(IReadOnlyList<Item> shown)
    {
        var have = new HashSet<string>(shown.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
        var startMenu = _hub.Config.Settings.IndexStartMenu ? _app.StartMenu.NotIn(_hub.Config) : [];
        var added = 0;
        foreach (var id in _hub.Usage.Frequent().Where(id => !have.Contains(id)).Take(20))
        {
            var item = _hub.FindItem(id) ?? startMenu.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is null) continue;
            var fromStartMenu = item.Id.StartsWith(LauncherHub.StartMenuPrefix, StringComparison.Ordinal);
            var b = TileButton(IconFor(item, IconSize), item.Name, $"常用，打开过 {_hub.Usage.Count(id)} 次\n{item.Target}", () => Open(item));
            b.Tag = item.Id;
            b.ContextMenuOpening += (_, _) => b.ContextMenu = fromStartMenu ? StartMenuMenu(item) : ItemMenu(item);
            b.ContextMenu = new ContextMenu();
            b.Opacity = 0.92;
            Tiles.Children.Add(b);
            if (++added >= 6) break;
        }
    }

    private Grid? _anniversaryTile, _todoTile, _countdownTile;

    /// <summary>小组件：占两行高，左右边缘和图标对齐；下面留出一点空，和图标那一行分开。</summary>
    private Grid Widget(ref Grid? tile, FrameworkElement card, int cols)
    {
        tile ??= new Grid { Children = { card } };
        TilePanel.SetSpan(tile, new Size(cols, 2));
        var inset = (Tiles.CellWidth - IconSize) / 2;
        card.Margin = new Thickness(inset, 0, inset, 16);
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
        var grid = new Grid { Height = 16, Margin = new Thickness(0, 8, 0, 2) };
        if (_onPhoto) { grid.Children.Add(Text(ShadeBrush).Margin(0, 1.2)); grid.Children.Add(Text(Brushes.White)); }
        else grid.Children.Add(Text(Palette.Label));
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
    private static readonly Brush DashOnPhoto = Palette.Brush("#B3FFFFFF"), FillOnPhoto = Palette.Brush("#26FFFFFF"); // 照片上的“添加”：白色虚线加一层很淡的白

    private FrameworkElement IconFor(Item item, double size)
    {
        var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.27), HorizontalAlignment = HorizontalAlignment.Center };
        if (item.Type == ItemTypes.Workspace) return WorkspaceIcon(item, box, size);
        var cached = _icons.GetOrQueue(item);
        if (cached is { } c)
        {
            var part = c.Full ? 1 : item.Type is ItemTypes.App or ItemTypes.File or ItemTypes.Folder ? 0.76 : 0.64;
            var image = IconService.Load(c.Path, (int)Math.Ceiling(size * part * VisualTreeHelper.GetDpi(this).DpiScaleX));
            if (image is not null)
            {
                box.Background = Brushes.White;
                box.BorderBrush = Palette.GlassEdge;
                box.BorderThickness = new Thickness(1); // 白色图标在米白底上靠这道细边分出来
                if (c.Full && FillsEdge(image)) // 白底上再铺图，图标四角透明也不会漏出壁纸
                    box.Child = new Border { CornerRadius = box.CornerRadius, Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill } };
                else if (c.Full) box.Child = new Image { Source = image, Width = size * 0.72, Height = size * 0.72 }; // 镂空的标志留出白边
                else box.Child = new Image { Source = image, Width = size * part, Height = size * part };
                return box;
            }
        }
        // 没有图标：浅色底上写首字（衬线体），脚本画一个命令行符号
        var (back, fore) = Palette.ForName(item.Name);
        box.Background = back;
        if (item.Type == ItemTypes.Script) box.Child = Icons.Draw(Icons.Script, size * 0.46, fore, 2);
        else
        {
            var first = item.Name.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(item.Name).ToUpperInvariant() : "?";
            var t = Ui.Text(first, size * 0.42, fore);
            t.FontFamily = Palette.Serif;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, 0, 0, size * 0.03);
            box.Child = t;
        }
        return box;
    }

    /// <summary>工作区的图标：像手机上的文件夹，浅色底上排着里面前四个条目的小图标。</summary>
    private FrameworkElement WorkspaceIcon(Item item, Border box, double size)
    {
        box.Background = Palette.WorkspaceBack;
        box.BorderBrush = Palette.GlassEdge;
        box.BorderThickness = new Thickness(1);
        var members = _hub.MembersOf(item).Take(4).ToList();
        if (members.Count == 0) { box.Child = Icons.Draw(Icons.Grid, size * 0.45, Palette.Caption, 1.8); return box; }
        var mini = Math.Floor(size * 0.34);
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2, Width = mini * 2 + size * 0.08, Height = mini * 2 + size * 0.08, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var m in members)
        {
            var icon = IconFor(m, mini);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(icon);
        }
        box.Child = grid;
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
        var item = _hub.FindItem(itemId) ?? _app.StartMenu.Find(itemId);
        if (item is null) return;
        foreach (var b in Tiles.Children.OfType<Button>())
            if (b.Tag as string == itemId && b.Content is StackPanel p) { p.Children.RemoveAt(0); p.Children.Insert(0, IconFor(item, IconSize)); }
    }

    private void Open(Item item, bool admin = false)
    {
        if (item.Type == ItemTypes.AiPrompt) { AskWithClipboard(item); _hub.Usage.Record(item.Id); return; }
        if (item.Type == ItemTypes.Workspace)
        {
            var w = _hub.LaunchWorkspace(item);
            if (w.Opened == 0) { ShowToast(w.Failed.Count > 0 ? "都没打开：" + string.Join("、", w.Failed) : "这个工作区是空的，右键编辑加几个", true); return; }
            if (w.Failed.Count > 0) _hub.Notify($"{item.Name}：有 {w.Failed.Count} 个没打开", string.Join("、", w.Failed));
            _app.HidePanel();
            return;
        }
        if (item.Type == ItemTypes.Script)
        {
            OpenRunSheet(_hub.Scripts.Start(item));
            _hub.Usage.Record(item.Id);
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
        SearchIcon.Content = Icons.Draw(Icons.Search, 18, Palette.Caption, 1.9);
        EngineButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Text(engine.Name, 12.5), Icons.Draw(Icons.Chevron, 12, Palette.Caption, 2.2).Margin(4) } };
        EngineButton.ToolTip = $"网页搜索现在用{engine.Name}，点击切换";
        SearchBox.Tag = "搜索程序、文件和网页，+ 记任务，? 问 AI";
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
            SetFooter("可以写日期、时间、#项目、!高", "回车 记下", "Esc 清空");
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

        if (q[0] is '?' or '？')
        {
            SetFooter("选中文字按 " + (_hub.Config.Settings.Hotkeys.QuickAsk is { Length: > 0 } k ? k : "Alt+W") + " 会自动填进来", "回车 发送", "Ctrl+回车 只复制问题");
            ShowAsk(AskQuestion());
            return;
        }

        var raw = SearchBox.Text.TrimStart();
        if (raw.StartsWith("w ", StringComparison.OrdinalIgnoreCase))
        {
            SetFooter("打字筛选标题或程序名", "回车 切过去", "Esc 清空");
            var rest = raw[2..].Trim();
            var all = rest.Length == 0 ? WindowList.Get().Take(12).ToList() : Windows(rest, 12);
            foreach (var w in all) AddWindow(w);
            if (all.Count == 0) AddResult(Badge(Icons.Grid), rest.Length == 0 ? "没有开着的窗口" : $"没有标题里带“{rest}”的窗口", "", _ => { });
            Select(0);
            return;
        }
        if (raw.StartsWith("v ", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("jt ", StringComparison.OrdinalIgnoreCase))
        {
            SetFooter("右键可以删掉一条", "回车 粘贴", "Ctrl+回车 只复制");
            ShowClips(raw[(raw.IndexOf(' ') + 1)..].Trim());
            return;
        }

        SetFooter("w 加空格 看所有窗口，v 加空格 看剪贴板", "↑↓ 选择", "回车 打开", "Ctrl+回车 管理员");
        if (Calculator.LooksLikeMath(q) && Calculator.TryEvaluate(q, out var value))
        {
            var answer = Calculator.Format(value);
            AddResult(TextBadge("="), "= " + answer, "回车复制", _ => { CopyText(answer); ShowToast("已复制 " + answer); });
        }

        var extra = _hub.Config.Settings.IndexStartMenu ? _app.StartMenu.NotIn(_hub.Config) : null;
        foreach (var item in _hub.Search(q, 6, extra))
        {
            var fromStartMenu = item.Id.StartsWith(LauncherHub.StartMenuPrefix, StringComparison.Ordinal);
            var meta = fromStartMenu ? "开始菜单" : _hub.Config.Groups.FirstOrDefault(g => g.Id == item.Group)?.Name ?? "";
            AddResult(IconFor(item, 28), item.Name, meta, ctrl => Open(item, ctrl && item.Type == ItemTypes.App), fromStartMenu ? StartMenuMenu(item) : null);
        }
        // 开着的窗口：回车切过去
        foreach (var w in Windows(q, 3)) AddWindow(w);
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
        if (q.Length >= 2 && !isUrl && !Calculator.LooksLikeMath(q))
            AddResult(Badge(Icons.Folder), FileSearch.Everything is null ? $"在此电脑里找文件“{q}”" : $"用 Everything 找文件“{q}”", "", _ =>
            {
                if (FileSearch.Open(q, out var error)) _app.HidePanel(); else ShowToast(error!, true);
            });
        Select(0);
    }

    // ---------- 问 AI ----------

    private string? _askText;    // Alt+W 拿到的完整文字；搜索框里只放得下一行预览
    private string? _askPreview;

    /// <summary>进入提问：搜索框里是“? 选中的文字”，下面列出预设提示词和各个 AI 网站。</summary>
    public void StartAsk(string? selected)
    {
        var text = selected?.Trim() ?? "";
        _askText = text.Length > 0 ? text : null;
        _askPreview = text.Length > 0 ? ClipboardHistory.Preview(text, 120) : null;
        SearchBox.Text = "? " + (_askPreview ?? "");
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    /// <summary>搜索框没改过就用完整的选中文字，改过就用框里写的。</summary>
    private string AskQuestion()
    {
        var typed = SearchBox.Text.TrimStart()[1..].Trim();
        if (_askText is not null && typed == _askPreview) return _askText;
        _askText = _askPreview = null;
        return typed;
    }

    private void ShowAsk(string question)
    {
        var sites = AskLinks.Sites(_hub.Config, _hub.Usage.Boost);
        if (sites.Count == 0)
        {
            AddResult(Badge(Icons.Plus), "还没有 AI 网站，先添加一个（比如 https://claude.ai）", "", _ => OpenItemSheet(null));
            Select(0);
            return;
        }
        // 预设提示词（比如“翻译选中文字”）在前，然后是直接问每个网站
        if (question.Length > 0)
            foreach (var prompt in _hub.Config.Items.Where(i => i.Type == ItemTypes.AiPrompt))
                if (AskLinks.SiteFor(prompt, sites) is { } site)
                    AddResult(Badge(Icons.ForGroup("ai")), prompt.Name, site.Name, ctrl => Ask(site, AskLinks.Fill(prompt.Prompt, question), ctrl));
        foreach (var site in sites.Take(8))
        {
            var target = AskLinks.For(site, question);
            var meta = question.Length == 0 ? "打开" : target.NeedsPaste ? "复制后打开" : "直接提问";
            AddResult(IconFor(site, 30), question.Length == 0 ? $"打开 {site.Name}" : $"问 {site.Name}", meta, ctrl => Ask(site, question, ctrl));
        }
        Select(0);
    }

    /// <summary>能带问题的网站直接打开就是问题；其他的先复制，打开后弹一条通知提醒粘贴。</summary>
    private void Ask(Item site, string question, bool copyOnly)
    {
        if (copyOnly) { if (question.Length > 0 && CopyText(question)) ShowToast("问题已复制"); return; }
        var target = AskLinks.For(site, question);
        if (target.NeedsPaste && question.Length > 0 && !CopyText(question)) return;
        var r = _hub.Launch(new Item { Id = site.Id, Name = site.Name, Type = ItemTypes.Url, Target = target.Url });
        if (!r.Ok) { ShowToast(r.Message ?? "打不开浏览器", true); return; }
        _askText = _askPreview = null;
        SearchBox.Clear();
        _app.HidePanel();
        if (target.NeedsPaste && question.Length > 0) _hub.Notify("问题已复制", $"在 {site.Name} 里按 Ctrl+V 发送");
    }

    /// <summary>点预设提示词的图标：用剪贴板里的文字。</summary>
    private void AskWithClipboard(Item prompt)
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); } catch (System.Runtime.InteropServices.ExternalException) { }
        var site = AskLinks.SiteFor(prompt, AskLinks.Sites(_hub.Config, _hub.Usage.Boost));
        if (site is null) { ShowToast("还没有 AI 网站，先添加一个", true); return; }
        if (text.Length == 0) { ShowToast("先复制要处理的文字，或者选中文字按 Alt+W", true); return; }
        Ask(site, AskLinks.Fill(prompt.Prompt, text), false);
    }

    /// <summary>搜索框打 v 加空格：剪贴板历史。回车粘贴到呼出前的窗口，Ctrl+回车只复制。</summary>
    private void ShowClips(string filter)
    {
        if (!_hub.Config.Settings.ClipboardHistory)
        {
            AddResult(Badge(Icons.Settings), "剪贴板历史没有打开，点这里去设置里打开", "", _ => OpenSettingsSheet("搜索"));
            Select(0);
            return;
        }
        _app.SyncClipboard(); // 界面单独一个进程时，剪贴板历史在托盘进程里
        var clips = _hub.Clipboard.Search(filter, 12);
        if (clips.Count == 0)
            AddResult(Badge(Icons.Search), filter.Length == 0 ? "还没有记下复制过的文字，复制点什么再来看" : $"剪贴板历史里没有“{filter}”", "", _ => { });
        foreach (var clip in clips)
        {
            var text = clip.Text;
            var menu = new ContextMenu();
            menu.Items.Add(Ui.MenuItem("粘贴", () => PasteClip(text, paste: true)));
            menu.Items.Add(Ui.MenuItem("只复制", () => PasteClip(text, paste: false)));
            menu.Items.Add(Ui.MenuItem("从历史里删掉", () => { _hub.Clipboard.Remove(text); RefreshResults(); }));
            AddResult(Badge(Icons.Tasks), ClipboardHistory.Preview(text), Ago(clip.At), ctrl => PasteClip(text, paste: !ctrl), menu);
        }
        Select(0);
    }

    private void PasteClip(string text, bool paste)
    {
        if (!CopyText(text)) return;
        SearchBox.Clear();
        if (paste) { if (!_app.PasteToPrevious()) ShowToast("已复制，按 Ctrl+V 粘贴"); }
        else ShowToast("已复制");
    }

    private bool CopyText(string text)
    {
        try { Clipboard.SetDataObject(text, copy: true); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { ShowToast("剪贴板被别的程序占着，再试一次", true); return false; }
    }

    private static string Ago(DateTime at)
    {
        var d = DateTime.Now - at;
        return d.TotalMinutes < 1 ? "刚刚" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} 分钟前" : d.TotalDays < 1 ? $"{(int)d.TotalHours} 小时前" : at.ToString("M月d日");
    }

    private static List<OpenWindow> Windows(string q, int limit) =>
        WindowList.Get().Select(w => (w, s: Math.Max(SearchMatcher.Score(w.Title, q), SearchMatcher.Score(w.App, q))))
            .Where(x => x.s > 0).OrderByDescending(x => x.s).Take(limit).Select(x => x.w).ToList();

    private void AddWindow(OpenWindow w)
    {
        FrameworkElement icon = w.ExePath is { } exe ? IconFor(new Item { Id = "win:" + exe, Name = w.App, Type = ItemTypes.App, Target = exe }, 30) : Badge(Icons.Grid);
        var title = w.Title.Length > 60 ? w.Title[..60] + "…" : w.Title;
        AddResult(icon, title, "切到 " + (w.App.Length > 0 ? w.App : "窗口"), _ =>
        {
            if (!WindowList.Activate(w.Handle)) { WindowList.Invalidate(); ShowToast("这个窗口已经关了", true); RefreshResults(); return; }
            SearchBox.Clear();
            _app.HidePanel();
        });
    }

    /// <summary>开始菜单里的程序：右键可以放到首页，或者打开所在位置。</summary>
    private ContextMenu StartMenuMenu(Item item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.MenuItem("打开", () => Open(item)));
        menu.Items.Add(Ui.MenuItem("以管理员身份运行", () => Open(item, admin: true)));
        var home = _hub.Config.Groups.FirstOrDefault();
        if (home is not null)
            menu.Items.Add(Ui.MenuItem($"放到{home.Name}", () => TryConfig(() =>
            {
                _hub.AddItem(item.Target!, item.Name, home.Id, ItemTypes.App);
                SearchBox.Clear();
            }, $"已把 {item.Name} 放到{home.Name}")));
        menu.Items.Add(Ui.MenuItem("打开所在位置", () =>
        {
            var r = _hub.Launcher.OpenLocation(item);
            if (r.Ok) _app.HidePanel(); else ShowToast(r.Message ?? "打不开", true);
        }));
        return menu;
    }

    private static FrameworkElement Badge(string icon) => new Border
    {
        Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = Palette.Selected, Child = Icons.Draw(icon, 16, Palette.TextDim, 1.9),
    };

    private static FrameworkElement TextBadge(string text)
    {
        var t = Ui.Text(text, 17, Palette.Accent);
        t.FontFamily = Palette.Serif;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        return new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = Palette.AccentSoft, Child = t };
    }

    /// <summary>结果下面一行浅色的按键提示，左边是常用按键，右边一条小技巧。</summary>
    private void SetFooter(string right, params string[] keys)
    {
        var row = new DockPanel();
        row.Children.Add(Ui.Text(right, 11.5, Palette.Caption).Dock(Dock.Right));
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var k in keys) left.Children.Add(Ui.Text(k, 11.5, Palette.Caption).Margin(0, 0, 16));
        row.Children.Add(left);
        ResultFooter.Child = row;
    }

    private void AddResult(FrameworkElement icon, string text, string meta, Action<bool> run, ContextMenu? menu = null)
    {
        var index = _resultActions.Count;
        _resultActions.Add(run);
        var row = new DockPanel();
        row.Children.Add(icon.Dock(Dock.Left));
        row.Children.Add(Ui.Text(meta, 12, Palette.Caption).Margin(12).Dock(Dock.Right));
        row.Children.Add(Ui.Text(text, 13.5).Margin(12));
        var box = new Border { Child = row, Height = 44, Padding = new Thickness(8, 0, 12, 0), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        box.MouseEnter += (_, _) => Select(index);
        box.MouseLeftButtonUp += (_, _) => run(false);
        if (menu is not null) box.ContextMenu = menu;
        ResultList.Children.Add(box);
    }

    private void Select(int index)
    {
        var n = ResultList.Children.Count;
        if (n == 0) return;
        _selected = (index % n + n) % n;
        for (var i = 0; i < n; i++) ((Border)ResultList.Children[i]).Background = i == _selected ? Palette.Selected : Brushes.Transparent;
    }
}
