namespace Launcher.App.Views;

/// <summary>左边的“待办”卡片和右边的任务页。</summary>
public partial class MainWindow
{
    private string _taskView = "today";
    private string? _taskProject;
    private StackPanel? _taskList;
    private readonly Frost _todayCard = new() { Tint = Palette.Paper, BorderBrush = Palette.GlassEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Padding = new Thickness(14, 12, 14, 0) };
    private StackPanel? _todayList;
    private TextBlock? _todayCount;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>任务有变化时刷新。输入框保持不动，不会打断正在输入的内容。</summary>
    public void RefreshTasks()
    {
        RefreshTodayCard();
        if (_page != TasksPage) return;
        if (_planId is null) BuildTaskPage(); else BuildPlanPage();
    }

    // ---------- 左边卡片：逾期、今天、进行中，然后是没定日期的 ----------

    private void RefreshTodayCard()
    {
        if (_todayList is null)
        {
            _todayCount = Ui.Text("", 12, Palette.Caption);
            var heading = Ui.Text("今天", 17);
            heading.FontFamily = Palette.Serif;
            var head = Ui.Button("RowButton", new DockPanel { Children = { _todayCount.Dock(Dock.Right), heading } }, GoToTasks, "打开任务页");
            head.Padding = new Thickness(6, 2, 6, 3);
            _todayList = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
            // 最下面一行是添加：没有底色，只有一道细线和一个加号，像 Claude 里的输入行
            var input = QuickInput("添加待办，回车保存");
            input.Height = 38;
            input.Background = Brushes.Transparent;
            input.Padding = new Thickness(6, 0, 0, 0);
            var add = new Border
            {
                BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(6, 4, 6, 0),
                Child = new DockPanel { Children = { Icons.Draw(Icons.Plus, 15, Palette.Caption, 1.8).Dock(Dock.Left), input } },
            };
            _todayCard.Child = new DockPanel
            {
                Children = { head.Dock(Dock.Top), add.Dock(Dock.Bottom), new ScrollViewer { Content = _todayList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false } },
            };
        }
        var tasks = _hub.Tasks.Query("today").Concat(_hub.Tasks.Query("open").Where(t => t.Due is null && t.Status != TaskStatuses.Doing)).ToList();
        var mine = tasks.Count(Plans.NeedsUser);
        _todayCount!.Inlines.Clear();
        if (tasks.Count > 0) _todayCount.Inlines.Add(new System.Windows.Documents.Run($"{tasks.Count} 件"));
        if (mine > 0) _todayCount.Inlines.Add(new System.Windows.Documents.Run($" · {mine} 件等你决定") { Foreground = Palette.Priority[2] });
        _todayList.Children.Clear();
        foreach (var t in tasks.Take(50)) _todayList.Children.Add(TaskRow(t, compact: true));
        if (tasks.Count == 0) {
            var none = Ui.Text("今天都做完了", 12.5, Palette.TextDim).Margin(0, 6);
            none.HorizontalAlignment = HorizontalAlignment.Center;
            _todayList.Children.Add(new StackPanel { Margin = new Thickness(0, 6, 0, 0), Children = { Icons.Draw("M3.5 12a8.5 8.5 0 1 0 17 0a8.5 8.5 0 1 0 -17 0z M8.3 12.3l2.6 2.6 5-5.2", 26, Palette.TextDim, 1.4), none } });
        }
    }

    private TextBox QuickInput(string hint)
    {
        var box = Ui.Input("GlassInput", hint);
        box.ToolTip = "可以写日期、时间和标记，例如：明天15:00 交周报 #工作 !高 每周";
        ToolTipService.SetInitialShowDelay(box, 600);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && box.Text.Length > 0) { box.Clear(); e.Handled = true; }
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(box.Text)) return;
            e.Handled = true;
            var draft = QuickAddParser.Parse(box.Text, DateTime.Now);
            if (_page == TasksPage && _taskProject is not null) draft.Project ??= _taskProject;
            box.Clear();
            var t = _hub.Tasks.Add(draft);
            if (t.Due > Today) ShowToast($"已记到{DayLabel(t.Due.Value)}：{t.Title}");
        };
        return box;
    }

    // ---------- 任务页 ----------

    private void BuildTaskPage()
    {
        if (_taskList is null || _taskFilter is null || TaskPage.Children.Count == 0)
        {
            TaskPage.Children.Clear();
            // 筛选、添加、列表放进同一张卡片，用细线分开，不再是三条一样粗的白框
            var input = QuickInput("添加任务，例如：明天15:00 交周报 #工作 !高 每周");
            input.Height = 40;
            input.Background = Brushes.Transparent;
            input.BorderThickness = default;
            input.Margin = new Thickness(4, 2, 4, 2);
            _taskList = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
            _taskFilter = new Grid { Margin = new Thickness(6, 6, 8, 6) };
            var body = new DockPanel();
            body.Children.Add(_taskFilter.Dock(Dock.Top));
            body.Children.Add(CardLine().Dock(Dock.Top));
            body.Children.Add(input.Dock(Dock.Top));
            body.Children.Add(CardLine().Dock(Dock.Top));
            body.Children.Add(new ScrollViewer { Content = _taskList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Padding = new Thickness(8, 0, 8, 6) });
            _taskCard = new Frost { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top, Child = body };
            TaskPage.Children.Add(_taskCard);
            ApplyGlass();
        }

        var projects = _hub.Tasks.Projects();
        if (_taskProject is not null && !projects.Contains(_taskProject)) _taskProject = null;
        BuildTaskFilter(_taskFilter, projects); // 可能会切换 _taskView，要在查询之前

        _taskList.Children.Clear();
        var tasks = _hub.Tasks.Query(_taskView, _taskProject);
        string? last = null;
        foreach (var t in tasks.Take(200))
        {
            var head = Heading(t);
            if (head != last)
            {
                _taskList.Children.Add(Ui.Text(head, 12, head == "逾期" ? Palette.Late : Palette.TextDim).Margin(8, last is null ? 2 : 12, 0, 4));
                last = head;
            }
            _taskList.Children.Add(TaskRow(t, compact: false));
        }
        if (tasks.Count > 200) _taskList.Children.Add(Ui.Text($"还有 {tasks.Count - 200} 条，用搜索框找", 12, Palette.TextDim).Margin(8, 8));
        if (tasks.Count == 0)
            _taskList.Children.Add(Ui.Text(_taskView switch
            {
                "today" => "今天没有任务，在上面写一条试试",
                "upcoming" => "没有定在以后的任务",
                "done" => "还没有完成的任务",
                _ => "没有未完成的任务",
            }, 13, Palette.TextDim).Margin(8, 10, 8, 10));
    }

    private void BuildTaskFilter(Grid bar, IReadOnlyList<string> projects)
    {
        bar.Children.Clear();
        int Count(string view) => _hub.Tasks.Query(view, _taskProject).Count;
        var waiting = Count("waiting");
        if (waiting == 0 && _taskView == "waiting") _taskView = "today";
        List<(string, string)> tabs = [("today", $"今天 {Count("today")}"), ("upcoming", $"接下来 {Count("upcoming")}"), ("open", $"全部 {Count("open")}"), ("done", "已完成")];
        if (waiting > 0) tabs.Insert(0, ("waiting", $"等我决定 {waiting}"));
        var views = Ui.Chips("GlassChip", tabs, _taskView, v => { _taskView = v; BuildTaskPage(); });
        var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        var week = Ui.Text($"本周完成 {_hub.Tasks.CompletedSince(monday)} 项", 12, Palette.TextDim);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (projects.Count > 0)
        {
            var pick = Ui.Button("GlassButton", Ui.Text(_taskProject is null ? "所有项目" : "#" + _taskProject, 12.5), () => { }, "按项目筛选");
            pick.Padding = new Thickness(10, 4, 10, 4);
            if (_taskProject is not null) pick.Background = Palette.GlassHover;
            pick.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = pick, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                menu.Items.Add(Ui.MenuItem("所有项目", () => { _taskProject = null; BuildTaskPage(); }));
                foreach (var p in projects) menu.Items.Add(Ui.MenuItem("#" + p, () => { _taskProject = p; BuildTaskPage(); }));
                menu.IsOpen = true;
            };
            right.Children.Add(pick);
        }
        right.Children.Add(week.Margin(10, 0, 4));
        right.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(views);
        bar.Children.Add(right);
    }

    private Frost? _taskCard;
    private Grid? _taskFilter;

    private Border CardLine() => new() { Height = 1, Background = _onPhoto ? CardLineOnPhoto : Palette.Line, Margin = new Thickness(12, 0, 12, 0) };
    private static readonly Brush CardLineOnPhoto = Palette.Brush("#1F000000");

    private string Heading(TaskItem t)
    {
        if (_taskView == "waiting") return "等我决定";
        if (_taskView == "done") return t.Completed is { } c ? DayLabel(DateOnly.FromDateTime(c)) + "完成" : "已完成";
        if (t.Due is not { } d) return _taskView == "today" ? "进行中" : "没定日期";
        return d < Today ? "逾期" : DayLabel(d);
    }

    private static string DayLabel(DateOnly d) => (d.DayNumber - Today.DayNumber) switch
    {
        0 => "今天", 1 => "明天", 2 => "后天", -1 => "昨天",
        > 0 and < 7 => d.ToString("M月d日 dddd", Zh),
        _ => d.Year == Today.Year ? d.ToString("M月d日", Zh) : d.ToString("yyyy年M月d日", Zh),
    };

    /// <summary>一行小字：时间、项目、标签、子任务进度、重复。</summary>
    private static string Meta(TaskItem t, bool withDay = true)
    {
        var parts = new List<string>();
        var mine = Plans.NeedsUser(t);
        if (mine) parts.Add(t.Plan == Plans.Draft ? "计划等你确认" : Plans.Current(t) switch { null => "等你验收", { WaitingForUser: true } => "结果等你决定", _ => "轮到你了" });
        if (withDay && t.Due is { } d) parts.Add(DayLabel(d));
        if (t.Time is { } time) parts.Add(time.ToString("HH:mm"));
        if (t.Status == TaskStatuses.Doing && !mine) parts.Add("进行中");
        if (t.Project is not null) parts.Add("#" + t.Project);
        parts.AddRange(t.Tags.Select(x => "@" + x));
        if (t.Steps.Count > 0) parts.Add($"{t.Steps.Count(s => s.Done)}/{t.Steps.Count} 步");
        if (t.Repeat is not null) parts.Add(TaskRepeats.Label(t.Repeat));
        if (t.Source == "api") parts.Add("AI 添加");
        return string.Join("  ", parts);
    }

    private FrameworkElement TaskRow(TaskItem t, bool compact)
    {
        var late = t.IsOverdue(DateTime.Now);
        var check = new CheckBox
        {
            Style = Ui.Style("TaskCheck"), IsChecked = t.IsDone, VerticalAlignment = VerticalAlignment.Top,
            BorderBrush = t.IsDone ? Palette.Accent : Palette.Priority[t.Priority], Foreground = t.IsDone ? Brushes.White : Palette.TextDim,
            Background = t.IsDone ? Palette.Accent : Brushes.Transparent, ToolTip = t.IsDone ? "改回未完成" : "完成",
        };
        System.Windows.Automation.AutomationProperties.SetName(check, t.Title);
        check.Click += (_, _) => SetDone(t, check.IsChecked == true);

        var title = Ui.Text(t.Title, 13.5, t.IsDone ? Palette.TextDim : Palette.Text);
        if (compact) title.FontSize = 13;
        if (t.IsDone) title.TextDecorations = TextDecorations.Strikethrough;
        if (compact)
        {
            // 小组件里一条一行，右边只写最要紧的一项
            var tag = Plans.NeedsUser(t) ? "等你决定" : t.Due is { } day && day != Today ? DayLabel(day) : t.Time?.ToString("HH:mm") ?? "";
            var line = Ui.Button("RowButton", new DockPanel { Children = { Ui.Text(tag, 12, late ? Palette.Late : Plans.NeedsUser(t) ? Palette.Priority[2] : Palette.Caption).Margin(8).Dock(Dock.Right), title } },
                () => { if (t.Plan is null) OpenTaskSheet(t); else OpenPlan(t.Id); }, Meta(t));
            line.Padding = new Thickness(6, 3, 6, 3);
            line.ContextMenu = new ContextMenu();
            line.ContextMenuOpening += (_, _) => line.ContextMenu = TaskMenu(t);
            return new DockPanel { Margin = new Thickness(2, 0, 0, 0), Children = { check.Dock(Dock.Left), line } };
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title } };
        // 逾期的写出是哪天；卡片里今天的不用再写“今天”
        var meta = Meta(t, withDay: late || _taskView == "done");
        if (meta.Length > 0) text.Children.Add(Ui.Text(meta, 11.5, late ? Palette.Late : Plans.NeedsUser(t) ? Palette.Priority[2] : Palette.TextDim).Margin(0, 1));

        var row = Ui.Button("RowButton", text, () => { if (t.Plan is null) OpenTaskSheet(t); else OpenPlan(t.Id); });
        row.Padding = new Thickness(4, 3, 8, 3);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.ContextMenu = new ContextMenu();
        row.ContextMenuOpening += (_, _) => row.ContextMenu = TaskMenu(t);
        return new DockPanel { Margin = new Thickness(2, 2, 0, 2), Children = { check.Dock(Dock.Left), row } };
    }

    private void SetDone(TaskItem t, bool done)
    {
        _hub.Tasks.Update(t.Id, x => x.Status = done ? TaskStatuses.Done : TaskStatuses.Todo);
        if (!done) return;
        var next = t.Repeat is null ? "" : "，下一次已经排好";
        ShowToast($"完成 {t.Title}{next}", action: t.Repeat is null ? ("撤销", () => _hub.Tasks.Update(t.Id, x => x.Status = t.Status)) : null);
    }

    private ContextMenu TaskMenu(TaskItem t)
    {
        var menu = new ContextMenu();
        if (t.Plan is not null) menu.Items.Add(Ui.MenuItem("打开协作计划", () => OpenPlan(t.Id)));
        else if (!t.IsDone && _hub.Config.Settings.AiPlans) menu.Items.Add(Ui.MenuItem("和 AI 一起做", () => StartPlan(t)));
        void Change(string text, Action<TaskItem> change) => menu.Items.Add(Ui.MenuItem(text, () => _hub.Tasks.Update(t.Id, change)));
        if (!t.IsDone)
        {
            if (t.Status == TaskStatuses.Doing) Change("暂停", x => x.Status = TaskStatuses.Todo);
            else Change("开始做", x => x.Status = TaskStatuses.Doing);
            if (t.Due != Today) Change("改到今天", x => x.Due = Today);
            if (t.Due != Today.AddDays(1)) Change("改到明天", x => x.Due = Today.AddDays(1));
            Change("改到下周一", x => x.Due = Today.AddDays(7 - ((int)Today.DayOfWeek + 6) % 7));
        }
        menu.Items.Add(Ui.MenuItem("编辑", () => OpenTaskSheet(t)));
        menu.Items.Add(Ui.MenuItem("删除", () => DeleteTask(t), danger: true));
        return menu;
    }

    private void DeleteTask(TaskItem t)
    {
        _hub.Tasks.Delete(t.Id);
        ShowToast($"已删除 {t.Title}", action: ("撤销", () => _hub.Tasks.Restore(t.Id)));
    }
}
