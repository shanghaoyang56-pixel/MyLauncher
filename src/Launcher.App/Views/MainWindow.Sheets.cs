using System.Text.Json.Nodes;
using System.Windows.Shapes;
using Path = System.IO.Path;
using Launcher.App.Services;
using Microsoft.Win32;

namespace Launcher.App.Views;

/// <summary>右侧滑出的面板：编辑任务、编辑快捷方式、脚本输出、纪念日、设置。</summary>
public partial class MainWindow
{
    private ScriptRun? _shownRun;
    private TextBox? _runText;
    private TextBlock? _runStatus;
    private Button? _runButton;
    private long _runVersion;

    /// <param name="fill">撑满高度，给长文本用；否则按内容高度居中。</param>
    private void OpenSheet(string title, double width, UIElement body, UIElement? footer = null, bool fill = false)
    {
        _shownRun = null;
        Toast.Visibility = Visibility.Collapsed; // 旧提示不要盖住新面板
        var close = Ui.IconButton("GhostButton", Icons.Close, 30, 16, "关闭", CloseSheet);
        var name = Ui.Text(title, 17, Palette.Ink);
        name.FontFamily = Palette.Serif; // 标题用衬线体，和 Claude 一样
        var head = new DockPanel { Margin = new Thickness(20, 14, 12, 10), Children = { close.Dock(Dock.Right), name } };
        var panel = new DockPanel { Children = { head.Dock(Dock.Top) } };
        if (footer is FrameworkElement f) panel.Children.Add(f.Margin(20, 10, 20, 16).Dock(Dock.Bottom));
        panel.Children.Add(body);
        ShowSheet(panel, width);
        Sheet.VerticalAlignment = fill ? VerticalAlignment.Stretch : VerticalAlignment.Center;
    }

    private void ShowSheet(UIElement content, double width)
    {
        Sheet.HorizontalAlignment = HorizontalAlignment.Center;
        Sheet.Background = Palette.Paper;
        Sheet.Width = width;
        Sheet.Height = double.NaN;
        Sheet.Margin = new Thickness(24);
        Sheet.Child = content;
        if (SheetLayer.Visibility != Visibility.Visible) FadeIn(SheetLayer);
        SheetLayer.Visibility = Visibility.Visible;
        ShowRail(false);
        KeyboardNavigation.SetTabNavigation(Sheet, KeyboardNavigationMode.Cycle);
    }

    /// <summary>刚加进去的控件要等排版完才能拿到焦点。</summary>
    private void FocusLater(Control c) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
    {
        c.Focus();
        if (c is TextBox t) t.CaretIndex = t.Text.Length;
    });

    private static ScrollViewer Scroll(UIElement content) =>
        new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 0, 20, 0), Focusable = false };

    private void CloseSheet()
    {
        if (SheetLayer.Visibility != Visibility.Visible) return;
        SheetLayer.Visibility = Visibility.Collapsed;
        Sheet.Child = null;
        _shownRun = null;
        _runText = null;
        SearchBox.Focus();
    }

    private static DockPanel Footer(string saveText, Action save, Action? delete)
    {
        var ok = Ui.Button("PrimaryButton", saveText, save);
        var d = new DockPanel { LastChildFill = false, Children = { ok.Dock(Dock.Right) } };
        if (delete is not null)
        {
            var del = Ui.Button("GhostButton", "删除", delete);
            del.Foreground = Palette.Danger;
            d.Children.Add(del.Dock(Dock.Left));
        }
        return d;
    }

    // ---------- 任务 ----------

    private void OpenTaskSheet(TaskItem t)
    {
        SearchBox.Clear();
        var now = DateTime.Now;
        var title = Ui.Input("PaperInput", "要做什么", t.Title);
        var notes = Ui.Input("PaperInput", "备注", t.Notes ?? "");
        notes.Height = 74; notes.AcceptsReturn = true; notes.TextWrapping = TextWrapping.Wrap;
        notes.VerticalContentAlignment = VerticalAlignment.Top; notes.Padding = new Thickness(8, 7, 8, 7);
        notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

        var date = Ui.Input("PaperInput", "日期，如 12-25", t.Due?.ToString("yyyy-MM-dd") ?? "");
        var time = Ui.Input("PaperInput", "时间，到点提醒", t.Time?.ToString("HH:mm") ?? "");
        var when = new Grid { ColumnDefinitions = { new(), new() { Width = new GridLength(8) }, new() }, Children = { date, time } };
        Grid.SetColumn(time, 2);
        var quick = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        foreach (var (text, day) in new (string, DateOnly?)[] { ("今天", Today), ("明天", Today.AddDays(1)), ("下周一", Today.AddDays(7 - ((int)Today.DayOfWeek + 6) % 7)), ("不定日期", null) })
        {
            var b = Ui.Button("GhostButton", text, () => { date.Text = day?.ToString("yyyy-MM-dd") ?? ""; if (day is null) time.Clear(); });
            b.Foreground = Palette.Accent;
            b.Padding = new Thickness(7, 3, 7, 3);
            quick.Children.Add(b);
        }

        var status = t.Status;
        var priority = t.Priority;
        var repeat = t.Repeat ?? "";
        var project = Ui.Input("PaperInput", "例如 毕业论文", t.Project ?? "");
        var tags = Ui.Input("PaperInput", "用空格分开", string.Join(' ', t.Tags));

        // 子任务
        var steps = new StackPanel();
        TextBox AddStep(TaskStep s, bool focus = false)
        {
            var box = Ui.Input("PaperInput", "一个小步骤", s.Text);
            box.Height = 28;
            var check = new CheckBox { Style = Ui.Style("TaskCheck"), IsChecked = s.Done, BorderBrush = Palette.PriorityOnPaper[0], Foreground = Palette.Accent };
            var row = new DockPanel { Margin = new Thickness(-4, 0, 0, 5) };
            var del = Ui.IconButton("GhostButton", Icons.Close, 26, 12, "删除这一步", () => steps.Children.Remove(row));
            row.Children.Add(check.Dock(Dock.Left));
            row.Children.Add(del.Dock(Dock.Right));
            row.Children.Add(box.Margin(2, 0, 2));
            box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && box.Text.Length > 0) { e.Handled = true; AddStep(new TaskStep(), true); } };
            steps.Children.Add(row);
            if (focus) FocusLater(box);
            return box;
        }
        foreach (var s in t.Steps) AddStep(s);
        var more = Ui.Button("GhostButton", "加一步", () => AddStep(new TaskStep(), true));
        more.Foreground = Palette.Accent;
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Padding = new Thickness(7, 3, 7, 3);

        bool Save()
        {
            var due = QuickAddParser.ParseDate(date.Text, now);
            if (due is null && date.Text.Trim().Length > 0) { ShowToast("日期看不懂，可以写 2026-12-25、12-25 或 明天", true); date.Focus(); return false; }
            var at = QuickAddParser.ParseTime(time.Text);
            if (at is null && time.Text.Trim().Length > 0) { ShowToast("时间看不懂，可以写 15:00 或 下午3点", true); time.Focus(); return false; }
            if (string.IsNullOrWhiteSpace(title.Text)) { ShowToast("标题不能为空", true); title.Focus(); return false; }
            _hub.Tasks.Update(t.Id, x =>
            {
                x.Title = title.Text; x.Notes = notes.Text; x.Priority = priority; x.Status = status;
                x.Due = due ?? (at is null ? null : Today); x.Time = at; x.Repeat = repeat.Length == 0 ? null : repeat;
                x.Project = project.Text; x.Tags = tags.Text.Split([' ', ',', '，'], StringSplitOptions.RemoveEmptyEntries).ToList();
                if (t.Plan is null) x.Steps = steps.Children.OfType<DockPanel>().Select(r => new TaskStep
                    { Done = r.Children.OfType<CheckBox>().First().IsChecked == true, Text = r.Children.OfType<TextBox>().First().Text }).ToList();
            });
            CloseSheet();
            return true;
        }

        var together = Ui.Button("PaperButton", t.Plan is null ? "和 AI 一起做：拆成计划，每步由你把关" : "打开协作计划", () =>
        {
            if (!Save() || _hub.Tasks.Get(t.Id) is not { } saved) return;
            if (saved.Plan is null) StartPlan(saved); else OpenPlan(saved.Id);
        }).Margin(0, 0, 0, 14);
        together.Foreground = Palette.Accent;
        if (t.Plan is null && !_hub.Config.Settings.AiPlans) together.Visibility = Visibility.Collapsed; // 协作计划默认收起
        var body = new StackPanel
        {
            Children =
            {
                Ui.Field("标题", title),
                together,
                Ui.Field("状态", Ui.Segments([(TaskStatuses.Todo, "未开始"), (TaskStatuses.Doing, "进行中"), (TaskStatuses.Done, "已完成")], status, v => status = v)),
                Ui.Field("时间", new StackPanel { Children = { when, quick } }),
                Ui.Field("优先级", Ui.Segments([(0, "无"), (1, "低"), (2, "中"), (3, "高")], priority, v => priority = v)),
                Ui.Field("重复", Ui.Segments([("", "不重复"), ("daily", "每天"), ("workdays", "工作日"), ("weekly", "每周"), ("monthly", "每月")], repeat, v => repeat = v)),
                t.Plan is null ? Ui.Field("步骤", new StackPanel { Children = { steps, more } }) : new StackPanel(),
                Ui.Field("项目", project),
                Ui.Field("标签", tags),
                Ui.Field("备注", notes),
            },
        };
        title.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        OpenSheet("编辑任务", 360, Scroll(body), Footer("保存", () => Save(), () => { CloseSheet(); DeleteTask(t); }));
        FocusLater(title);
    }

    // ---------- 快捷方式 ----------

    private void OpenItemSheet(Item? item)
    {
        if (item?.Type == ItemTypes.Workspace) { OpenWorkspaceSheet(item); return; }
        var isScript = item?.Type == ItemTypes.Script;
        var group = item?.Group ?? (_page == TasksPage ? _hub.Config.Groups[0].Id : _page);
        var target = Ui.Input("PaperInput", "https://… 或 D:\\Apps\\xxx.exe", item?.Target ?? "");
        var name = Ui.Input("PaperInput", "不填就自动取名", item?.Name ?? "");
        var args = Ui.Input("PaperInput", "可以不填", item?.Args ?? "");
        var workDir = Ui.Input("PaperInput", "不填就用脚本所在文件夹", item?.WorkDir ?? "");
        var icon = Ui.Input("PaperInput", "图片路径或网址，不填就自动获取", item?.Icon ?? "");
        var allow = new CheckBox { Style = Ui.Style("PaperCheck"), Content = "允许 AI 运行", IsChecked = item?.AllowApi == true };
        var browse = Ui.Button("PaperButton", "浏览", () =>
        {
            var d = new OpenFileDialog { Title = "选择程序、脚本或文件", Filter = "程序和脚本|*.exe;*.lnk;*.bat;*.cmd;*.ps1;*.py;*.js|所有文件|*.*", DereferenceLinks = false };
            if (RunModal(() => d.ShowDialog(this)) == true) target.Text = d.FileName;
        }).Margin(8);

        var scriptOnly = new StackPanel { Children = { Ui.Field("工作目录", workDir), allow.Margin(0, 0, 0, 14) } };
        var runnable = new StackPanel { Children = { Ui.Field("参数", args), scriptOnly } };
        var hint = Ui.Text("", 11.5, Palette.InkDim);
        hint.TextWrapping = TextWrapping.Wrap;
        void Update()
        {
            var type = isScript ? ItemTypes.Script : ItemFactory.InferType(target.Text);
            runnable.Visibility = isScript || type == ItemTypes.App ? Visibility.Visible : Visibility.Collapsed;
            scriptOnly.Visibility = isScript ? Visibility.Visible : Visibility.Collapsed;
            target.Tag = isScript ? "D:\\scripts\\backup.ps1，或一行命令" : "https://… 或 D:\\Apps\\xxx.exe";
            hint.Text = isScript ? "在后台运行，可以看到输出。支持 ps1、bat、cmd、py、js，或者直接写一行命令。" : "用系统默认方式打开。";
        }
        var kind = Ui.Segments([(false, "快捷方式"), (true, "脚本或命令")], isScript, v => { isScript = v; Update(); }, 7);
        target.TextChanged += (_, _) =>
        {
            // 填了脚本文件就自动切到“脚本或命令”
            if (item is null && !isScript && ItemFactory.InferType(target.Text.Trim('"')) == ItemTypes.Script) ((RadioButton)((Panel)kind.Child).Children[1]).IsChecked = true;
            else Update();
        };
        Update();

        void Save()
        {
            if (string.IsNullOrWhiteSpace(target.Text)) { target.Focus(); return; }
            void Fill(Item i)
            {
                i.Args = string.IsNullOrWhiteSpace(args.Text) ? null : args.Text.Trim();
                i.Icon = string.IsNullOrWhiteSpace(icon.Text) ? null : icon.Text.Trim();
                i.WorkDir = isScript && !string.IsNullOrWhiteSpace(workDir.Text) ? workDir.Text.Trim() : null;
                i.AllowApi = isScript && allow.IsChecked == true;
            }
            TryConfig(() =>
            {
                var type = isScript ? ItemTypes.Script : null;
                if (item is null)
                {
                    var added = _hub.AddItem(target.Text, name.Text, group, type, Fill);
                    CloseSheet();
                    ShowToast($"已添加 {added.Name}");
                    return;
                }
                _icons.Forget(item);
                _hub.UpdateConfig(c =>
                {
                    var i = c.Items.First(x => x.Id == item.Id);
                    var changed = i.Target != target.Text.Trim() || isScript != (i.Type == ItemTypes.Script);
                    i.Target = isScript ? target.Text.Trim() : LauncherHub.NormalizeTarget(target.Text);
                    if (changed) i.Type = type ?? ItemFactory.InferType(i.Target);
                    i.Name = string.IsNullOrWhiteSpace(name.Text) ? ItemFactory.SuggestName(i.Target) : name.Text.Trim();
                    i.Group = group;
                    Fill(i);
                });
                CloseSheet();
            });
        }

        // 新加的时候可以直接从浏览器书签里挑
        var importBookmarks = Ui.Button("GhostButton", "从浏览器书签导入网站…", OpenBookmarkSheet).Margin(-8, -8, 0, 10);
        importBookmarks.HorizontalAlignment = HorizontalAlignment.Left;
        importBookmarks.Foreground = Palette.Accent;
        if (item is not null) importBookmarks.Visibility = Visibility.Collapsed;
        var newWorkspace = Ui.Button("GhostButton", "新建工作区：一次打开一组…", () => OpenWorkspaceSheet(null)).Margin(-8, -10, 0, 10);
        newWorkspace.HorizontalAlignment = HorizontalAlignment.Left;
        newWorkspace.Foreground = Palette.Accent;
        if (item is not null) newWorkspace.Visibility = Visibility.Collapsed;
        var body = new StackPanel
        {
            Children =
            {
                Ui.Field("类型", new StackPanel { Children = { kind, hint } }),
                Ui.Field("网址、路径或命令", new DockPanel { Children = { browse.Dock(Dock.Right), target } }),
                importBookmarks,
                newWorkspace,
                Ui.Field("名称", name),
                runnable,
                Ui.Field("放到分区", Ui.Chips("PaperChip", _hub.Config.Groups.Select(g => (g.Id, g.Name)), group, v => group = v)),
                Ui.Field("图标", icon),
            },
        };
        body.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && e.OriginalSource is TextBox) { e.Handled = true; Save(); } };
        OpenSheet(item is null ? "添加" : "编辑 " + item.Name, 360, Scroll(body), Footer(item is null ? "添加" : "保存", Save, null));
        FocusLater(target);
    }

    // ---------- 工作区 ----------

    /// <summary>
    /// 工作区：从已有的条目里按顺序勾几个，点一下就全部打开。比如“写论文”= Zotero + Obsidian + 论文文件夹。
    /// 勾选的先后就是打开的先后。
    /// </summary>
    private void OpenWorkspaceSheet(Item? ws)
    {
        var group = ws?.Group ?? (_page == TasksPage ? _hub.Config.Groups[0].Id : _page);
        var name = Ui.Input("PaperInput", "例如 写论文、投简历", ws?.Name ?? "");
        var picked = new List<string>(ws is null ? [] : _hub.MembersOf(ws).Select(i => i.Id));
        var candidates = _hub.Config.Items.Where(i => i.Type is not (ItemTypes.Workspace or ItemTypes.AiPrompt)).ToList();
        var filter = Ui.Input("PaperInput", "按名字或拼音筛选");
        var list = new StackPanel();
        var summary = Ui.Text("", 12, Palette.Caption);
        summary.TextWrapping = TextWrapping.Wrap;

        void Summary()
        {
            var names = picked.Select(id => candidates.FirstOrDefault(c => c.Id == id)?.Name).OfType<string>().ToList();
            summary.Text = names.Count == 0 ? "还没选。按打开的先后勾选。" : $"按这个顺序打开 {names.Count} 个：" + string.Join(" → ", names);
        }
        void Render()
        {
            list.Children.Clear();
            var f = filter.Text.Trim();
            foreach (var item in candidates.Where(i => f.Length == 0 || LauncherHub.ScoreItem(i, f) > 0))
            {
                var on = picked.Contains(item.Id);
                var check = new CheckBox { Style = Ui.Style("TaskCheck"), IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, IsHitTestVisible = false };
                check.Background = on ? Palette.Accent : Brushes.Transparent;
                check.BorderBrush = on ? Palette.Accent : Palette.Priority[0];
                var order = on ? Ui.Text((picked.IndexOf(item.Id) + 1).ToString(), 12, Palette.Accent).Dock(Dock.Right) : null;
                var row = new DockPanel { Height = 40, Background = Brushes.Transparent, Cursor = Cursors.Hand };
                row.Children.Add(check.Dock(Dock.Left));
                if (order is not null) row.Children.Add(order);
                row.Children.Add(IconFor(item, 26).Margin(8, 0, 10).Dock(Dock.Left));
                row.Children.Add(Ui.Text(item.Name, 13));
                row.MouseLeftButtonDown += (_, e) => e.Handled = true; // 不当成拖动窗口
                row.MouseLeftButtonUp += (_, _) => { if (!picked.Remove(item.Id)) picked.Add(item.Id); Render(); };
                list.Children.Add(row);
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text(candidates.Count == 0 ? "先添加几个程序或网站，再来建工作区" : "没有对得上的", 12.5, Palette.TextDim).Margin(0, 8));
            Summary();
        }
        filter.TextChanged += (_, _) => Render();

        void Save()
        {
            var n = name.Text.Trim();
            if (n.Length == 0) { ShowToast("给工作区起个名字", true); name.Focus(); return; }
            if (picked.Count == 0) { ShowToast("至少勾一个要打开的", true); return; }
            TryConfig(() =>
            {
                _hub.UpdateConfig(c =>
                {
                    var target = ws is null ? null : c.Items.FirstOrDefault(i => i.Id == ws.Id);
                    if (target is null)
                    {
                        target = ItemFactory.Create(c, "workspace", n, group, ItemTypes.Workspace);
                        target.Target = null;
                        c.Items.Add(target);
                    }
                    target.Name = n;
                    target.Group = group;
                    target.Members = [.. picked];
                });
                CloseSheet();
            }, ws is null ? $"已建好工作区 {n}" : null);
        }

        var top = new StackPanel
        {
            Children =
            {
                Ui.Field("名称", name),
                Ui.Field("放到分区", Ui.Chips("PaperChip", _hub.Config.Groups.Select(g => (g.Id, g.Name)), group, v => group = v)),
                Ui.Field("要打开的", new StackPanel { Children = { summary.Margin(0, 0, 0, 8), filter } }),
            },
        };
        var body = new DockPanel { Margin = new Thickness(20, 0, 20, 0), Children = { top.Dock(Dock.Top), new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } } };
        Render();
        OpenSheet(ws is null ? "新建工作区" : "编辑 " + ws.Name, 420, body, Footer(ws is null ? "建好" : "保存", Save, null), fill: true);
        FocusLater(name);
    }

    // ---------- 导入书签 ----------

    /// <summary>
    /// 从 Edge、Chrome、Brave 的书签里勾选网站，一次导入到某个分区。
    /// 只读书签文件，不改浏览器；已经添加过的网址灰掉。
    /// </summary>
    private void OpenBookmarkSheet()
    {
        var sources = BookmarkReader.Find();
        if (sources.Count == 0) { ShowToast("没找到 Edge、Chrome 或 Brave 的书签", true); return; }
        static string Key(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsoluteUri.TrimEnd('/') : url;
        var have = new HashSet<string>(_hub.Config.Items.Where(i => i.Target is not null).Select(i => Key(i.Target!)), StringComparer.OrdinalIgnoreCase);
        var group = _page == TasksPage ? _hub.Config.Groups[0].Id : _page;
        var all = new List<Bookmark>();
        var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new StackPanel();
        var filter = Ui.Input("PaperInput", "按名字、拼音或网址筛选");
        var import = Ui.Button("PrimaryButton", "导入", () => { });
        var selectShown = Ui.Button("GhostButton", "全选看到的", () => { });

        List<Bookmark> Shown()
        {
            var f = filter.Text.Trim();
            return all.Where(b => f.Length == 0 || SearchMatcher.Score(b.Name, f) > 0 || b.Url.Contains(f, StringComparison.OrdinalIgnoreCase) || b.Folder.Contains(f, StringComparison.OrdinalIgnoreCase))
                .Take(300).ToList();
        }
        void Count() { import.Content = picked.Count > 0 ? $"导入 {picked.Count} 个" : "导入"; import.IsEnabled = picked.Count > 0; }
        void Render()
        {
            list.Children.Clear();
            var shown = Shown();
            foreach (var b in shown)
            {
                var exists = have.Contains(Key(b.Url));
                var check = new CheckBox { Style = Ui.Style("TaskCheck"), IsChecked = picked.Contains(b.Url), IsEnabled = !exists, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White };
                void Paint() { var on = check.IsChecked == true; check.Background = on ? Palette.Accent : Brushes.Transparent; check.BorderBrush = on ? Palette.Accent : Palette.Priority[0]; }
                Paint();
                check.Click += (_, _) => { if (check.IsChecked == true) picked.Add(b.Url); else picked.Remove(b.Url); Paint(); Count(); };
                var host = Uri.TryCreate(b.Url, UriKind.Absolute, out var u) ? u.Host : b.Url;
                var sub = exists ? "已添加" : b.Folder.Length > 0 ? $"{host} · {b.Folder}" : host;
                var text = new StackPanel { Margin = new Thickness(8, 0, 0, 0), Children = { Ui.Text(b.Name, 13, exists ? Palette.TextDim : Palette.Text), Ui.Text(sub, 11.5, Palette.Caption) } };
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), Background = Brushes.Transparent, Cursor = exists ? null : Cursors.Hand, Children = { check.Dock(Dock.Left), text } };
                row.MouseLeftButtonDown += (_, e) => e.Handled = true; // 不当成拖动窗口
                row.MouseLeftButtonUp += (_, e) => { if (exists || e.OriginalSource is DependencyObject d && IsInside(d, check)) return; check.IsChecked = check.IsChecked != true; if (check.IsChecked == true) picked.Add(b.Url); else picked.Remove(b.Url); Paint(); Count(); };
                list.Children.Add(row);
            }
            if (shown.Count == 0) list.Children.Add(Ui.Text(all.Count == 0 ? "这个浏览器里没有书签" : "没有对得上的书签", 12.5, Palette.TextDim).Margin(0, 8));
            selectShown.Visibility = shown.Any(b => !have.Contains(Key(b.Url))) ? Visibility.Visible : Visibility.Collapsed;
            Count();
        }
        static bool IsInside(DependencyObject d, DependencyObject target)
        {
            for (var x = d; x is not null; x = VisualTreeHelper.GetParent(x)) if (x == target) return true;
            return false;
        }
        void Load(int i) { all = BookmarkReader.Read(sources[i].Path).ToList(); picked.Clear(); Render(); }

        filter.TextChanged += (_, _) => Render();
        selectShown.Click += (_, _) => { foreach (var b in Shown().Where(b => !have.Contains(Key(b.Url)))) picked.Add(b.Url); Render(); };
        import.Click += (_, _) =>
        {
            var chosen = all.Where(b => picked.Contains(b.Url)).ToList();
            if (chosen.Count == 0) return;
            TryConfig(() =>
            {
                _hub.UpdateConfig(c =>
                {
                    foreach (var b in chosen)
                    {
                        var name = b.Name.Length > 30 ? b.Name[..30] : b.Name;
                        c.Items.Add(ItemFactory.Create(c, b.Url, name, group, null));
                    }
                });
                CloseSheet();
            }, $"已导入 {chosen.Count} 个网站");
        };

        var names = sources.Select((x, i) => (i, sources.Count(y => y.Browser == x.Browser) > 1 ? $"{x.Browser} · {x.Profile}" : x.Browser));
        var top = new StackPanel
        {
            Children =
            {
                Ui.Field("从哪个浏览器", Ui.Chips("PaperChip", names, 0, Load)),
                Ui.Field("放到分区", Ui.Chips("PaperChip", _hub.Config.Groups.Select(g => (g.Id, g.Name)), group, v => group = v)),
                filter.Margin(0, 0, 0, 10),
            },
        };
        var body = new DockPanel { Margin = new Thickness(20, 0, 20, 0), Children = { top.Dock(Dock.Top), new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } } };
        var footer = new DockPanel { LastChildFill = false, Children = { import.Dock(Dock.Right), selectShown.Dock(Dock.Left) } };
        Load(0);
        OpenSheet("从浏览器导入", 440, body, footer, fill: true);
        FocusLater(filter);
    }

    // ---------- 脚本输出 ----------

    private void OpenRunSheet(ScriptRun run)
    {
        var text = new TextBox
        {
            MinHeight = 260, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Palette.Ink, Foreground = Palette.Brush("#E6EEF2"),
            FontFamily = Palette.Mono, FontSize = 12.5, Padding = new Thickness(14, 12, 6, 12), TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsUndoEnabled = false,
        };
        var status = Ui.Text("", 12.5, Palette.InkDim);
        var button = Ui.Button("PaperButton", "停止", () => { });
        button.Click += (_, _) =>
        {
            if (_shownRun is not { } r) return;
            if (r.Running) ScriptRunner.Stop(r);
            else if (r.ItemId.StartsWith(PlanService.RunPrefix)) CloseSheet(); // 重新运行在计划页里点
            else if (r.ItemId.StartsWith("changes:")) CloseSheet();
            else if (_hub.FindItem(r.ItemId) is { } item) OpenRunSheet(_hub.Scripts.Start(item));
        };
        var copy = Ui.Button("GhostButton", "复制输出", () => { Copy(text.Text); ShowToast("已复制"); });
        OpenSheet(run.Name, Math.Min(620, ActualWidth - 90), new Border { Margin = new Thickness(16, 0, 16, 0), CornerRadius = new CornerRadius(12), Background = Palette.Ink, Child = text },
            new DockPanel { LastChildFill = true, Children = { button.Dock(Dock.Right), copy.Margin(0, 0, 8).Dock(Dock.Right), status } }, fill: true);
        (_shownRun, _runText, _runStatus, _runButton, _runVersion) = (run, text, status, button, -1);
        RefreshRunSheet();
        FocusLater(button);
    }

    /// <summary>面板开着时每秒刷新一次，没有新输出就不动。</summary>
    public void RefreshRunSheet()
    {
        if (_shownRun is not { } r || _runText is null) return;
        var took = (r.Finished ?? DateTime.Now) - r.Started;
        _runStatus!.Text = r.Running ? $"运行中，{took.TotalSeconds:0} 秒"
            : r.Stopped ? "已停止"
            : r.ExitCode == 0 ? $"完成，用时 {took.TotalSeconds:0.0} 秒" : $"失败，退出码 {r.ExitCode}";
        _runStatus.Foreground = !r.Running && !r.Stopped && r.ExitCode != 0 ? Palette.Danger : Palette.InkDim;
        _runButton!.Content = r.Running ? "停止" : r.ItemId.StartsWith(PlanService.RunPrefix) ? "回到计划" : "再运行一次";
        if (r.Version == _runVersion) return;
        _runVersion = r.Version;
        _runText.Text = r.Output();
        _runText.ScrollToEnd();
    }

    private static void Copy(string text)
    {
        try { Clipboard.SetDataObject(text, copy: true); }
        catch (System.Runtime.InteropServices.COMException) { } // 剪贴板正被别的程序占着
    }

    // ---------- 纪念日 ----------

    private readonly Grid _anniversary = new() { Cursor = Cursors.Hand, ToolTip = "点击修改" };
    private readonly ClockDial _dial = new() { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 17, 20, 17) };
    private Rectangle? _anniversaryBack;
    private readonly Frost _anniversaryGlass = new() { CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private string? _anniversaryImage;

    private void RefreshAnniversary()
    {
        var a = _hub.Widgets.Load()["anniversary"] as JsonObject;
        var title = a?["title"]?.ToString() is { Length: > 0 } s ? s : "纪念日";
        var has = DateOnly.TryParseExact(a?["date"]?.ToString(), "yyyy-MM-dd", out var date);
        var days = Today.DayNumber - date.DayNumber;

        if (_anniversaryBack is null)
        {
            _anniversaryBack = new Rectangle { RadiusX = 20, RadiusY = 20 };
            _anniversary.MouseLeftButtonDown += (_, e) => e.Handled = true; // 不当成拖动窗口
            _anniversary.MouseLeftButtonUp += (_, _) => OpenAnniversarySheet();
            _anniversary.SizeChanged += (_, e) => _dial.Width = Math.Max(0, e.NewSize.Height - 34);
        }
        var path = Wallpapers.Resolve(_hub.ConfigFile.DataDirectory, a?["image"]?.ToString());
        var key = path is null ? "" : path + File.GetLastWriteTimeUtc(path).Ticks;
        if (_anniversaryBack.Fill is null || key != _anniversaryImage)
        {
            _anniversaryImage = key;
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var image = path is null ? null : Wallpapers.Load(path, (int)(400 * scale), (int)(170 * scale));
            _anniversaryBack.Fill = image is not null
                ? new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top }
                : Palette.Paper; // 没选图片时是一张白色卡片
            _anniversaryBack.Stroke = image is not null ? null : Palette.GlassEdge;
            _anniversaryBack.StrokeThickness = 1;
        }
        var onImage = _anniversaryBack.Fill is ImageBrush;
        Brush main = onImage ? Brushes.White : Palette.Text, dim = onImage ? Palette.Brush("#D9FFFFFF") : Palette.Caption;
        _dial.Ink = onImage ? Colors.White : ((SolidColorBrush)Palette.Text).Color;
        _dial.Hand = onImage ? Colors.White : ((SolidColorBrush)Palette.Accent).Color;

        // 还没设纪念日：左边今天几号，右边这个月的月历（有任务的日子下面一个小点）
        if (!has && !onImage)
        {
            _anniversary.Children.Clear();
            _anniversary.Children.Add(_anniversaryGlass);
            _anniversary.Children.Add(CalendarFace());
            ApplyGlass();
            return;
        }

        // 上面一行小字写是什么，中间一个大大的衬线数字，下面写从哪天开始
        var number = new TextBlock { Foreground = main, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-2, 4, 0, 0) };
        if (has)
        {
            number.Inlines.Add(new System.Windows.Documents.Run(Math.Abs(days).ToString("N0")) { FontFamily = Palette.Digits, FontSize = 52 });
            number.Inlines.Add(new System.Windows.Documents.Run(days >= 0 ? "  天" : "  天后") { FontSize = 14, Foreground = dim });
        }
        else // 还没设置纪念日时先当日历用
        {
            number.Inlines.Add(new System.Windows.Documents.Run(DateTime.Now.Day.ToString()) { FontFamily = Palette.Digits, FontSize = 52 });
            number.Inlines.Add(new System.Windows.Documents.Run("  " + DateTime.Now.ToString("dddd", Zh)) { FontSize = 14, Foreground = dim });
        }
        var top = Ui.Text(has ? title : DateTime.Now.ToString("yyyy年M月", Zh), 12.5, dim);
        top.VerticalAlignment = VerticalAlignment.Top;
        var bottom = Ui.Text(has ? (days >= 0 ? $"从 {date.ToString("yyyy年M月d日", Zh)} 开始" : $"在 {date.ToString("yyyy年M月d日", Zh)}") : "点击设置纪念日", 12, dim);
        bottom.VerticalAlignment = VerticalAlignment.Bottom;

        _anniversary.Children.Clear();
        _anniversary.Children.Add(onImage ? _anniversaryBack : _anniversaryGlass); // 没选卡片图时用和待办一样的卡片底（照片背景上是毛玻璃）
        ApplyGlass();
        // 有图片时左边压暗一点，任何图片上字都看得清
        if (onImage)
            _anniversary.Children.Add(new Rectangle { RadiusX = 20, RadiusY = 20, Fill = new LinearGradientBrush(Color.FromArgb(150, 0, 0, 0), Color.FromArgb(40, 0, 0, 0), 0) });
        _anniversary.Children.Add(new Grid { Margin = new Thickness(22, 19, 150, 19), Children = { top, number, bottom } });
        _anniversary.Children.Add(_dial);
        _dial.Show(DateTime.Now);
    }

    /// <summary>月历：周一在前，今天是陶土色圆点，有没做完任务的日子下面一个小点。</summary>
    private Grid CalendarFace()
    {
        var now = DateTime.Now;
        var today = Today;
        var busy = _hub.Tasks.Query("open").Where(t => t.Due is { } d && d.Year == now.Year && d.Month == now.Month).Select(t => t.Due!.Value).ToHashSet();

        var left = new Grid { Width = 104 };
        var month = Ui.Text(now.ToString("yyyy年M月", Zh), 12.5, Palette.Caption);
        month.VerticalAlignment = VerticalAlignment.Top;
        var day = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-2, 4, 0, 0) };
        day.Inlines.Add(new System.Windows.Documents.Run(now.Day.ToString()) { FontFamily = Palette.Digits, FontSize = 46, Foreground = Palette.Text });
        day.Inlines.Add(new System.Windows.Documents.LineBreak());
        day.Inlines.Add(new System.Windows.Documents.Run(now.ToString("dddd", Zh)) { FontSize = 13, Foreground = Palette.Caption });
        var hint = Ui.Text("点击设置纪念日", 11.5, Palette.Caption);
        hint.VerticalAlignment = VerticalAlignment.Bottom;
        left.Children.Add(month);
        left.Children.Add(day);
        left.Children.Add(hint);

        var weeks = MonthGrid.Build(now.Year, now.Month);
        var cal = new Grid { Margin = new Thickness(14, 0, 0, 0) };
        cal.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
        foreach (var _ in weeks) cal.RowDefinitions.Add(new RowDefinition());
        for (var c = 0; c < 7; c++) cal.ColumnDefinitions.Add(new ColumnDefinition());
        string[] names = ["一", "二", "三", "四", "五", "六", "日"];
        for (var c = 0; c < 7; c++)
        {
            var h = Ui.Text(names[c], 11, Palette.Caption);
            h.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(h, c);
            cal.Children.Add(h);
        }
        for (var r = 0; r < weeks.Count; r++)
            for (var c = 0; c < 7; c++)
            {
                if (weeks[r][c] is not { } d) continue;
                var isToday = d == today;
                var cell = new Grid();
                if (isToday) cell.Children.Add(new Ellipse { Width = 20, Height = 20, Fill = Palette.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                var t = Ui.Text(d.Day.ToString(), 11.5, isToday ? Brushes.White : d < today ? Palette.Caption : Palette.Text);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                if (isToday) t.FontWeight = FontWeights.SemiBold;
                cell.Children.Add(t);
                if (busy.Contains(d) && !isToday)
                    cell.Children.Add(new Ellipse { Width = 3.5, Height = 3.5, Fill = Palette.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 0.5) });
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                cal.Children.Add(cell);
            }
        var face = new DockPanel { Margin = new Thickness(22, 18, 18, 16), Children = { left.Dock(Dock.Left), cal } };
        return new Grid { Children = { face } };
    }

    // ---------- 倒计时 ----------

    private readonly Frost _countdownCard = new() { Tint = Palette.Paper, BorderBrush = Palette.GlassEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Padding = new Thickness(18, 14, 16, 12), Cursor = Cursors.Hand, ToolTip = "点击修改倒计时" };
    private bool _countdownWired;

    private void RefreshCountdown()
    {
        if (!_countdownWired)
        {
            _countdownWired = true;
            _countdownCard.MouseLeftButtonDown += (_, e) => e.Handled = true; // 不当成拖动窗口
            _countdownCard.MouseLeftButtonUp += (_, _) => OpenCountdownSheet();
        }
        var items = Countdowns.Sorted(Countdowns.Read(_hub.Widgets.Load()), Today);
        var heading = Ui.Text("倒计时", 15);
        heading.FontFamily = Palette.Serif;
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var c in items.Take(3))
        {
            var days = c.DaysFrom(Today);
            var right = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            if (days > 0)
            {
                right.Inlines.Add(new System.Windows.Documents.Run(days.ToString("N0")) { FontFamily = Palette.Digits, FontSize = 19, Foreground = days <= 7 ? Palette.Accent : Palette.Text });
                right.Inlines.Add(new System.Windows.Documents.Run(" 天") { FontSize = 11.5, Foreground = Palette.Caption });
            }
            else right.Inlines.Add(new System.Windows.Documents.Run(Countdowns.Label(days)) { FontSize = 12, Foreground = days == 0 ? Palette.Accent : Palette.Caption });
            var title = Ui.Text(c.Title, 13, days < 0 ? Palette.Caption : Palette.Text);
            list.Children.Add(new DockPanel { Height = 30, Children = { right.Dock(Dock.Right), title.Margin(0, 0, 8) } });
        }
        if (items.Count == 0)
        {
            var empty = Ui.Text("记下考试、生日这些日子，\n点这里添加", 12, Palette.Caption);
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(0, 10, 0, 0);
            list.Children.Add(empty);
        }
        else if (items.Count > 3) list.Children.Add(Ui.Text($"还有 {items.Count - 3} 个", 11.5, Palette.Caption).Margin(0, 2));
        _countdownCard.Child = new DockPanel { Children = { heading.Dock(Dock.Top), list } };
    }

    private void OpenCountdownSheet()
    {
        var rows = new StackPanel();
        void AddRow(string title, string date)
        {
            var t = Ui.Input("PaperInput", "例如 软考", title);
            var d = Ui.Input("PaperInput", "2027-05-23", date);
            d.Width = 128;
            DockPanel row = null!;
            var del = Ui.IconButton("GhostButton", Icons.Close, 30, 14, "删掉这一条", () => rows.Children.Remove(row));
            row = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { del.Margin(4).Dock(Dock.Right), d.Margin(8).Dock(Dock.Right), t } };
            rows.Children.Add(row);
        }
        foreach (var c in Countdowns.Sorted(Countdowns.Read(_hub.Widgets.Load()), Today)) AddRow(c.Title, c.Date.ToString("yyyy-MM-dd"));
        if (rows.Children.Count == 0) AddRow("", "");
        var add = Ui.Button("GhostButton", "＋ 再加一条", () => { if (rows.Children.Count < Countdowns.Max) AddRow("", ""); }).Margin(-8, 0, 0, 0);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Foreground = Palette.Accent;
        void Save()
        {
            var list = new List<Countdown>();
            foreach (var row in rows.Children.OfType<DockPanel>())
            {
                var boxes = row.Children.OfType<TextBox>().ToList();
                var date = boxes[0];
                var title = boxes[1];
                if (title.Text.Trim().Length == 0 && date.Text.Trim().Length == 0) continue;
                if (title.Text.Trim().Length == 0) { ShowToast("每一条都要写个名字", true); title.Focus(); return; }
                if (!Countdowns.TryParseDate(date.Text, out var d)) { ShowToast("日期要写成 2027-05-23 这样", true); date.Focus(); return; }
                list.Add(new Countdown(title.Text.Trim(), d));
            }
            var all = _hub.Widgets.Load().AsObject();
            all["countdowns"] = Countdowns.ToJson(list);
            if (!_hub.Widgets.TrySave(all, out var error)) { ShowToast(error!, true); return; }
            CloseSheet();
            RefreshCountdown();
        }
        var note = Ui.Text("日期写成 2027-05-23，到了以后会显示“已过几天”，可以删掉。", 11.5, Palette.InkDim);
        note.TextWrapping = TextWrapping.Wrap;
        var body = new StackPanel { Children = { rows, add, note.Margin(0, 6, 0, 0) } };
        body.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && e.OriginalSource is TextBox) { e.Handled = true; Save(); } };
        OpenSheet("倒计时", 400, Scroll(body), Footer("保存", Save, null));
    }

    private const string ImageFilter = "图片|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.heic|所有文件|*.*";

    private void OpenAnniversarySheet()
    {
        var all = _hub.Widgets.Load().AsObject();
        var a = all["anniversary"] as JsonObject;
        var title = Ui.Input("PaperInput", "例如 在一起", a?["title"]?.ToString() ?? "");
        var date = Ui.Input("PaperInput", "例如 2023-05-20", a?["date"]?.ToString() ?? "");
        var image = a?["image"]?.ToString() ?? "";
        var clear = Ui.Button("GhostButton", "不用图片", () => { }).Margin(6);
        var pick = Ui.Button("PaperButton", image.Length > 0 ? "换一张" : "选图片…", () =>
        {
            var d = new OpenFileDialog { Title = "选择卡片图片", Filter = ImageFilter };
            if (RunModal(() => d.ShowDialog(this)) == true) Try(() => { image = Wallpapers.Import(_hub.ConfigFile.DataDirectory, d.FileName, "card", 1000); clear.Visibility = Visibility.Visible; ShowToast("图片已选好，点保存生效"); });
        });
        clear.Visibility = image.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        clear.Click += (_, _) => { image = ""; clear.Visibility = Visibility.Collapsed; };
        void Save()
        {
            var ok = DateOnly.TryParseExact(date.Text.Trim(), ["yyyy-M-d", "yyyy/M/d", "yyyy年M月d日"], Zh, System.Globalization.DateTimeStyles.None, out var d);
            if (!ok && date.Text.Trim().Length > 0) { ShowToast("日期要写成 2023-05-20 这样", true); return; }
            all["anniversary"] = new JsonObject { ["title"] = title.Text.Trim(), ["date"] = ok ? d.ToString("yyyy-MM-dd") : "", ["image"] = image };
            if (!_hub.Widgets.TrySave(all, out var error)) { ShowToast(error!, true); return; }
            CloseSheet();
            RefreshAnniversary();
        }
        var body = new StackPanel { Children = { Ui.Field("标题", title), Ui.Field("日期", date), Ui.Field("卡片图片", new StackPanel { Orientation = Orientation.Horizontal, Children = { pick, clear } }) } };
        body.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        OpenSheet("纪念日", 340, Scroll(body), Footer("保存", Save, null));
        FocusLater(title);
    }

    // ---------- 设置 ----------

    /// <summary>左下角弹出，左边导航、右边内容。</summary>
    /// <param name="open">先打开哪一栏（按名字），空就是第一栏。</param>
    private void OpenSettingsSheet(string? open = null)
    {
        var s = _hub.Config.Settings;
        TextBlock Note(string text)
        {
            var t = Ui.Text(text, 12, Palette.InkDim);
            t.TextWrapping = TextWrapping.Wrap;
            return t;
        }
        CheckBox Toggle(string text, bool on, Action<bool> set)
        {
            var c = new CheckBox { Style = Ui.Style("PaperCheck"), Content = text, IsChecked = on };
            c.Click += (_, _) => set(c.IsChecked == true);
            return c;
        }

        // 窗口大小
        var size = Ui.Segments([((860, 540), "小"), ((960, 600), "中"), ((1120, 700), "大"), ((1280, 800), "特大")], (s.WindowWidth, s.WindowHeight),
            v => { SaveSettings(x => (x.WindowWidth, x.WindowHeight) = v); ApplyGeometry(); });
        var iconSize = Ui.Segments([(48, "小"), (56, "中"), (64, "大")], s.IconSize, v => SaveSettings(x => x.IconSize = v));

        // 背景
        var pick = Ui.Button("PaperButton", "选图片…", () =>
        {
            var d = new OpenFileDialog { Title = "选择背景图片", Filter = ImageFilter };
            if (RunModal(() => d.ShowDialog(this)) != true) return;
            TryConfig(() =>
            {
                var saved = Wallpapers.Import(_hub.ConfigFile.DataDirectory, d.FileName);
                SaveSettings(x => x.Wallpaper = saved);
            });
        });
        var reset = Ui.Button("PaperButton", "用内置背景", () => SaveSettings(x => x.Wallpaper = "")).Margin(8);
        var scene = Ui.Segments([("paper", "纸色"), ("auto", "远山·随时间"), ("dawn", "清晨"), ("day", "白天"), ("dusk", "黄昏"), ("night", "夜晚")], s.Scene,
            v => SaveSettings(x => { x.Scene = v; x.Wallpaper = ""; }));
        var dim = new Slider { Minimum = 0, Maximum = 0.8, Value = s.WallpaperDim, SmallChange = 0.05, LargeChange = 0.1, IsMoveToPointEnabled = true };
        dim.ValueChanged += (_, _) => Dim.Opacity = dim.Value; // 先预览
        void SaveDim() { if (Math.Abs(dim.Value - _hub.Config.Settings.WallpaperDim) > 0.001) SaveSettings(x => x.WallpaperDim = Math.Round(dim.Value, 2)); }
        dim.PreviewMouseUp += (_, _) => Dispatcher.BeginInvoke(SaveDim);
        dim.KeyUp += (_, _) => SaveDim();

        // AI 接口
        var api = _app.Api; // 令牌从文件读；开没开着问 ApiStatus（界面单独一个进程时接口在托盘进程里）
        TextBox Value() => new() { Style = Ui.Style("RowInput"), IsReadOnly = true, FontFamily = Palette.Mono, FontSize = 12 };
        TextBox apiUrl = Value(), mcpUrl = Value();
        void ApiState()
        {
            var (running, port, error) = _app.ApiStatus();
            apiUrl.Text = running ? $"http://127.0.0.1:{port}/api" : error ?? "已关闭";
            mcpUrl.Text = running ? $"http://127.0.0.1:{port}/mcp" : "已关闭";
        }
        var apiOn = Toggle("允许 AI 和其他程序调用", s.Api.Enabled, v => { SaveSettings(x => x.Api.Enabled = v); _app.ApplyApi(); ApiState(); });
        ApiState();
        var copyCommand = Ui.Button("PaperButton", "复制命令", () =>
        {
            Copy($"claude mcp add --scope user --transport http mylauncher http://127.0.0.1:{s.Api.Port}/mcp --header \"Authorization: Bearer {api.Token}\"");
            ShowToast("已复制，粘贴到终端运行一次就能用");
        });
        var copyToken = Ui.Button("PaperButton", "复制令牌", () => { Copy(api.Token); ShowToast("已复制"); });
        var newToken = Ui.Button("PaperButton", "更换", () => { _app.ResetApiToken(); ShowToast("已换新令牌，旧的不能再用，接入过的 AI 要重新配置"); }).Margin(8);

        // 规划用的 AI
        var dir = _hub.ConfigFile.DataDirectory;
        var provider = _hub.Config.AiProviders.FirstOrDefault() ?? new AiProvider();
        var hasKey = Secrets.Exists(dir, provider.SecretRef);
        var baseUrl = Ui.Input("RowInput", "https://api.deepseek.com", provider.BaseUrl);
        var model = Ui.Input("RowInput", "模型名", provider.Model);
        var secret = new PasswordBox { Height = 30, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Right, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Palette.Ink };
        var aiNote = Note(hasKey ? "密钥已保存，重新填写会覆盖。" : "没有密钥也能用：在计划页点“用网页 AI 起草”。");
        Button? test = null;
        test = Ui.Button("PaperButton", "保存并测试", async () =>
        {
            var p = new AiProvider { Id = provider.Id, BaseUrl = baseUrl.Text.Trim(), Model = model.Text.Trim(), SecretRef = provider.SecretRef };
            // 换了地址却没重新填密钥时不发送，避免把旧密钥交给别的服务
            if (hasKey && secret.Password.Length == 0 && p.BaseUrl != provider.BaseUrl) { aiNote.Text = "接口地址变了，请重新填写密钥。"; return; }
            test!.IsEnabled = false;
            aiNote.Text = "正在测试…";
            try
            {
                if (secret.Password.Length > 0) Secrets.Save(dir, p.SecretRef, secret.Password);
                _hub.UpdateConfig(c => { if (c.AiProviders.Count == 0) c.AiProviders.Add(p); else c.AiProviders[0] = p; });
                (provider, hasKey) = (p, Secrets.Exists(dir, p.SecretRef));
                await ChatClient.AskAsync(p, Secrets.Load(dir, p.SecretRef), "只回复：好");
                aiNote.Text = "可以用了。";
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ConfigException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException) { aiNote.Text = ex.Message; }
            finally { test.IsEnabled = true; }
        });
        aiNote.VerticalAlignment = VerticalAlignment.Center;

        // 问候里的称呼：离开输入框或按回车时保存
        var nick = Ui.Input("RowInput", "例如 shanghao", s.Nickname ?? "");
        void SaveNick() { var v = nick.Text.Trim(); if (v != (_hub.Config.Settings.Nickname ?? "")) SaveSettings(x => x.Nickname = v.Length == 0 ? null : v); }
        nick.LostKeyboardFocus += (_, _) => SaveNick();
        nick.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SaveNick(); } };

        // 其他
        var autostart = Toggle("开机自动启动", Autostart.Enabled, v => { if (!Autostart.Set(v)) ShowToast("没能写入开机启动项", true); });
        var center = Ui.Button("PaperButton", "回到正中", () => { SaveSettings(x => x.WindowX = x.WindowY = null); ApplyGeometry(); });
        var config = Ui.Button("PaperButton", "打开", _app.OpenConfigFile);
        var folder = Ui.Button("PaperButton", "打开", _app.OpenDataFolder);
        var engine = Ui.Segments(Engines, s.SearchEngine, v => SaveSettings(x => x.SearchEngine = v));
        // 内存明细：每一行一个数，最后一个按钮复制成整段文字
        var report = _app.MemoryNow();
        var memoryRows = report.Rows().Select(r => (UIElement)Ui.Row(r.Name, Ui.Text(r.Value, 13, Palette.InkDim))).ToList();
        var copyMemory = Ui.Button("PaperButton", "复制", () =>
        {
            var text = _app.MemoryNow().ToText();
            ShowToast(CopyText(text) ? "内存明细已复制，可以直接发给我" : "没能复制", false);
        });
        memoryRows.Add(Ui.Row("复制明细", copyMemory));
        static StackPanel Pair(params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var x in items) p.Children.Add(x);
            return p;
        }
        (string Name, string Icon, string Color, UIElement[] Items)[] pages =
        [
            ("常规", Icons.Settings, "#8E8E93",
            [
                Ui.Group("窗口", "按住窗口空白处可以拖动，双击空白处回到正中。", Ui.Row("窗口大小", size), Ui.Row("图标大小", iconSize), Ui.Row("窗口位置", center)),
                Ui.Group("问候", "顶部那句“晚上好”后面跟的称呼，空着就只写问候。窗口高度小于 560 时不显示问候。", Ui.Row("称呼", nick)),
                Ui.Group("首页", "分区栏关着时，鼠标移到窗口左边会出现。图标可以直接拖动排序。",
                    Toggle("一直显示分区栏", s.Sidebar == "always", v => { SaveSettings(x => x.Sidebar = v ? "always" : "auto"); ShowRail(false); }),
                    Toggle("纪念日（没设日期时显示月历）", s.ShowAnniversary, v => SaveSettings(x => x.ShowAnniversary = v)), Toggle("待办", s.ShowTodo, v => SaveSettings(x => x.ShowTodo = v)),
                    Toggle("倒计时", s.ShowCountdown, v => SaveSettings(x => x.ShowCountdown = v)),
                    Toggle("在后面补上常用的程序和网站", s.ShowFrequent, v => SaveSettings(x => x.ShowFrequent = v))),
                Ui.Group("更多功能", "把任务拆成几步，每步交给你、网页 AI 或命令行 AI 去做，结果由你把关。步骤比较多，默认收起；已经建好的计划不受影响。",
                    Toggle("显示“和 AI 一起做”", s.AiPlans, v => SaveSettings(x => x.AiPlans = v))),
            ]),
            ("壁纸", Icons.Image, "#32ADE6",
            [
                Ui.Group("图片", null, Ui.Row("自己的图片", Pair(pick, reset)), Ui.Row("暗度", dim.Margin(10))),
                Ui.Group("内置背景", "纸色是仿 Claude 的米白底；远山的配色可以跟着时间变，也可以固定一个时段。", Ui.Row("背景", scene)),
            ]),
            ("搜索", Icons.Search, "#FF9500",
            [
                Ui.Group(null, "直接打字就会搜索，名字可以打拼音或首字母（wx 找微信）。常用的排在前面。算式（1200*0.8）直接出结果。", Ui.Row("网页搜索", engine)),
                Ui.Group("搜索范围", "开始菜单里的程序不用添加也能搜到，右键可以放到首页。找文件时装了 Everything 就用它，没装就用资源管理器。",
                    Toggle("收录开始菜单里的程序", s.IndexStartMenu, v => { SaveSettings(x => x.IndexStartMenu = v); if (v) _app.StartMenu.RefreshIfStale(force: true); })),
                Ui.Group("剪贴板历史", "在搜索框里打 v 加空格查看，回车粘贴到刚才的窗口，Ctrl+回车只复制。最多记 50 条文字，密码管理器复制的密码不记。",
                    Toggle("记录复制过的文字", s.ClipboardHistory, v => SaveSettings(x => x.ClipboardHistory = v)),
                    Toggle("重启后还保留（存在本机 clipboard.json）", s.KeepClipboardHistory, v => SaveSettings(x => x.KeepClipboardHistory = v)),
                    Ui.Row("清空历史", Ui.Button("PaperButton", "清空", () => { _hub.Clipboard.Clear(); ShowToast("剪贴板历史已清空"); }))),
            ]),
            ("AI 起草", Icons.ForGroup("ai"), "#AF52DE",
            [
                Ui.Group("起草计划用的模型", "兼容 OpenAI 格式的接口都可以。密钥加密保存在本机。", Ui.Row("接口地址", baseUrl), Ui.Row("模型", model), Ui.Row("API 密钥", secret)),
                Ui.Group(null, null, new DockPanel { Children = { test.Dock(Dock.Right), aiNote.Margin(0, 0, 14) } }),
            ]),
            ("AI 接口", Icons.Plug, "#34C759",
            [
                Ui.Group(null, "只在本机可用，每次调用都要带令牌。", apiOn, Ui.Row("HTTP 地址", apiUrl), Ui.Row("MCP 地址", mcpUrl)),
                Ui.Group("接入", "命令粘贴到终端运行一次，Claude Code 就能使用启动器。", Ui.Row("接入 Claude Code", copyCommand), Ui.Row("令牌", Pair(copyToken, newToken))),
            ]),
            ("启动和收起", Icons.Power, "#FF3B30",
            [
                Ui.Group(null, "热键在 config.json 里改，保存后自动生效。", autostart, Toggle("点到别的窗口时自动收起", s.HideOnBlur, v => SaveSettings(x => x.HideOnBlur = v)),
                    Toggle("界面单独一个进程（更省内存，退出重开后生效）", s.SeparateUiProcess, v => { SaveSettings(x => x.SeparateUiProcess = v); ShowToast("在托盘图标上右键退出，再打开就生效"); }),
                    Ui.Row("收起后界面保留", Ui.Segments(KeepAliveChoices, s.UiKeepAliveSeconds, v => SaveSettings(x => x.UiKeepAliveSeconds = v))),
                    Ui.Row("呼出热键", Ui.Text(s.Hotkeys.TogglePanel, 13, Palette.InkDim))),
            ]),
            ("数据", Icons.Folder, "#007AFF",
            [
                Ui.Group(null, "出错时的详细记录在 error.log 里，遇到问题可以把它发给我。", Ui.Row("配置文件", config), Ui.Row("数据文件夹", folder),
                    Ui.Row("出错记录", Ui.Button("PaperButton", "打开", _app.OpenErrorLog))),
                Ui.Group("内存明细", _app.SeparateUi
                    ? $"托盘进程一直在后台；界面进程在窗口收起{KeepAliveText(s.UiKeepAliveSeconds)}退出，界面占的内存随它一起还给系统。"
                    : $"窗口收起{KeepAliveText(s.UiKeepAliveSeconds)}释放界面占用的内存，再等 30 秒量一次“收起后”，就是平时待在托盘里的数。", memoryRows.ToArray()),
            ]),
        ];
        // “和 AI 一起做”收起时，起草计划的设置也不显示
        if (!s.AiPlans) pages = pages.Where(p => p.Name != "AI 起草").ToArray();
        var openIndex = Math.Max(0, Array.FindIndex(pages, p => p.Name == open));

        var heading = Ui.Text("", 20, Palette.Ink);
        heading.FontFamily = Palette.Serif;
        var content = new StackPanel();
        void Show(int i)
        {
            heading.Text = pages[i].Name;
            content.Children.Clear();
            foreach (var x in pages[i].Items) content.Children.Add(x);
        }
        var nav = new StackPanel();
        for (var i = 0; i < pages.Length; i++)
        {
            var index = i;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var item = new RadioButton { Style = Ui.Style("NavChip"), Content = row, IsChecked = i == openIndex };
            var name = new TextBlock { Text = pages[i].Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            // 只画线条图标，跟着文字颜色走（选中时变白），不再用彩色方块
            row.Children.Add(Icons.Draw(pages[i].Icon, 17, null, 1.8));
            row.Children.Add(name);
            item.Checked += (_, _) => Show(index);
            nav.Children.Add(item);
        }
        Show(openIndex);
        var version = Ui.Text($"MyLauncher {typeof(App).Assembly.GetName().Version?.ToString(2)}", 11.5, Palette.InkDim).Margin(10, 0, 0, 2);
        var side = new Border
        {
            Width = 172, Background = Palette.Nav, CornerRadius = new CornerRadius(18, 0, 0, 18), Padding = new Thickness(12, 16, 12, 14),
            Child = new DockPanel { LastChildFill = false, Children = { nav.Dock(Dock.Top), version.Dock(Dock.Bottom) } },
        };
        var close = Ui.IconButton("GhostButton", Icons.Close, 30, 16, "关闭", CloseSheet);
        var top = new DockPanel { Margin = new Thickness(36, 16, 14, 14), Children = { close.Dock(Dock.Right), heading } };
        var main = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 0, 14), Focusable = false };
        _shownRun = null;
        Toast.Visibility = Visibility.Collapsed;
        ShowSheet(new DockPanel { Children = { side.Dock(Dock.Left), top.Dock(Dock.Top), main } }, Math.Min(690, Width - 60));
        Sheet.Background = Palette.Group;
        Sheet.VerticalAlignment = VerticalAlignment.Center;
        Sheet.Height = Math.Min(480, ActualHeight - 48);
    }
}
