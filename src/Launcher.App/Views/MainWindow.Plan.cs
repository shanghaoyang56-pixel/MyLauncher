using Launcher.App.Services;
using Microsoft.Win32;

namespace Launcher.App.Views;

/// <summary>
/// 人机协作计划页：用户定边界、改计划、确认、审每一步的结果；AI 只起草和执行。
/// </summary>
public partial class MainWindow
{
    private const string PlanPrefix = "\0plan:";
    private string? _planId;
    private bool _drafting;
    private static string _copiedPrompt = ""; // 窗口收起后会重建，所以放在静态字段里
    private double _planScroll;

    public void OpenPlan(string taskId)
    {
        if (_hub.Tasks.Get(taskId) is null) return;
        CloseSheet();
        SearchBox.Clear();
        _planId = taskId;
        _planScroll = -1; // 第一次显示时定位到当前步骤
        _page = TasksPage;
        RefreshRail();
        RefreshPage();
    }

    private void StartPlan(TaskItem t)
    {
        _hub.Tasks.Update(t.Id, x => x.Plan = Plans.Draft);
        OpenPlan(t.Id);
        if (t.Rules is null) OpenGoalSheet(_hub.Tasks.Get(t.Id)!);
    }

    /// <summary>计划操作失败（跳步、没选文件夹、任务被删等）时把原因告诉用户。</summary>
    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or FormatException or ArgumentException) { ShowToast(ex.Message, true); }
    }

    // ---------- 页面 ----------

    private void BuildPlanPage()
    {
        if (TaskPage.Children.OfType<ScrollViewer>().FirstOrDefault() is { } old && _planScroll >= 0) _planScroll = old.VerticalOffset;
        TaskPage.Children.Clear();
        _taskList = null;
        if (_planId is null || _hub.Tasks.Get(_planId) is not { } t) { _planId = null; BuildTaskPage(); return; }

        var draft = t.Plan != Plans.Active;
        var current = Plans.Current(t);
        var done = t.Steps.Count(s => s.Done);

        // 标题行
        var back = Ui.IconButton("GlassButton", Icons.Back, 32, 18, "回到任务", () => { _planId = null; RefreshPage(); });
        var state = Ui.Text(t.IsDone ? "已完成" : draft ? "草稿，等你确认" : $"{done} / {t.Steps.Count} 步", 12.5, draft && !t.IsDone ? Palette.Priority[2] : Palette.TextDim);
        var head = new Border
        {
            Background = Palette.Glass, BorderBrush = Palette.GlassEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 3, 14, 3),
            Child = new DockPanel { Children = { back.Dock(Dock.Left), state.Margin(12).Dock(Dock.Right), Ui.Text(t.Title, 15, bold: true).Margin(6) } },
        };
        TaskPage.Children.Add(head.Dock(Dock.Top));

        // 底部操作
        var bar = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
        if (t.IsDone) { }
        else if (draft)
        {
            var ok = Ui.Button("GlassPrimary", "确认计划", () => Try(() => { _hub.Plans.Approve(t.Id); ShowToast("计划已确认，可以开始了"); }));
            ok.IsEnabled = current is not null && !_drafting;
            bar.Children.Add(ok.Dock(Dock.Right));
            var ai = Ui.Button("GlassAction", _drafting ? "正在起草…" : "让 AI 起草", () => _ = DraftAsync(t));
            ai.IsEnabled = !_drafting;
            bar.Children.Add(ai.Margin(0, 0, 8).Dock(Dock.Left));
            var web = Ui.Button("GlassAction", "用网页 AI 起草", () => { });
            web.Click += (_, _) => ShowMenu(web,
                _hub.Plans.Assistants.Where(a => !a.IsCli).Select(a => ($"复制提示词，打开 {a.Name}", (Action)(() => CopyAndOpen(_hub.Plans.BuildPlannerPrompt(t), a))))
                    .Append(("把回答粘贴成计划", () => Try(() => PastePlan(t)))));
            bar.Children.Add(web.Margin(0, 0, 8).Dock(Dock.Left));
            bar.Children.Add(Ui.Button("GlassAction", "加一步", () => OpenStepSheet(t, null)).Dock(Dock.Left));
        }
        else
        {
            if (current is null) bar.Children.Add(Ui.Button("GlassPrimary", "完成任务", () => SetDone(t, true)).Dock(Dock.Right));
            bar.Children.Add(Ui.Button("GlassAction", "改计划", () => Try(() =>
            {
                if (_hub.Plans.Running is { } r && r.ItemId.StartsWith(PlanService.RunId(t.Id, ""))) throw new InvalidOperationException("AI 正在做这一步，先停止再改计划");
                _hub.Tasks.Update(t.Id, x => x.Plan = Plans.Draft);
            })).Dock(Dock.Left));
        }
        TaskPage.Children.Add(bar.Dock(Dock.Bottom));

        // 中间：边界、待定问题、步骤
        var list = new StackPanel();
        list.Children.Add(GoalCard(t));
        if (draft && t.Questions is { Count: > 0 })
        {
            var q = new StackPanel { Children = { Ui.Text("这几件事先由你定，想好后写进边界或步骤里", 12.5, Palette.Priority[2], bold: true) } };
            foreach (var text in t.Questions) q.Children.Add(Wrap("· " + text, 13, Palette.Text).Margin(0, 5));
            list.Children.Add(Card(q));
        }
        Border? currentCard = null;
        for (var i = 0; i < t.Steps.Count; i++)
        {
            var card = StepCard(t, i, draft, current);
            if (!draft && t.Steps[i].Id == current?.Id) currentCard = card;
            list.Children.Add(card);
        }
        if (t.Steps.Count == 0)
            list.Children.Add(Card(Wrap("还没有步骤。先写清楚边界，再让 AI 起草，或者自己一步步加。", 13, Palette.TextDim)));
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 10, 0, 0) };
        TaskPage.Children.Add(scroll);
        if (_planScroll < 0 && currentCard is not null)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => currentCard.BringIntoView());
        scroll.ScrollToVerticalOffset(Math.Max(0, _planScroll));
        _planScroll = Math.Max(0, _planScroll);
    }

    private static TextBlock Wrap(string text, double size, Brush color)
    {
        var t = Ui.Text(text, size, color);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.LineHeight = size * 1.5;
        return t;
    }

    private static Border Card(UIElement child, bool strong = false) => new()
    {
        Background = Palette.Glass, BorderBrush = strong ? Palette.Priority[2] : Palette.GlassEdge, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), Child = child,
    };

    private Border GoalCard(TaskItem t)
    {
        var text = new StackPanel { Children = { Ui.Text("边界", 12.5, Palette.TextDim, bold: true) } };
        text.Children.Add(Wrap(t.Rules ?? "还没写。写清楚不能碰什么、做到什么程度停，每一步都会发给 AI。", 13, t.Rules is null ? Palette.TextDim : Palette.Text).Margin(0, 3));
        if (t.Folder is not null) text.Children.Add(Ui.Text(t.Folder, 12, Palette.TextDim).Margin(0, 4));
        var edit = Ui.Button("GlassAction", "编辑", () => OpenGoalSheet(t)).Margin(12);
        edit.VerticalAlignment = VerticalAlignment.Top;
        return Card(new DockPanel { Children = { edit.Dock(Dock.Right), text } });
    }

    private string WhoName(string? by) => by is null ? "我" : _hub.Plans.Find(by)?.Name ?? by;

    private Border StepCard(TaskItem t, int index, bool draft, TaskStep? current)
    {
        var s = t.Steps[index];
        var isCurrent = !draft && !t.IsDone && s.Id == current?.Id;
        var ai = _hub.Plans.Find(s.By);
        var run = isCurrent ? _hub.Plans.LastRun(t.Id, s.Id) : null;
        var review = isCurrent && s.WaitingForUser && run is not { Running: true };

        var number = Ui.Text($"{index + 1}", 13, s.Done || !isCurrent && !draft ? Palette.TextDim : Palette.Text, bold: true);
        number.Width = 22;
        number.VerticalAlignment = VerticalAlignment.Top;
        var who = Ui.Text(WhoName(s.By) + (s.CanEdit ? "，可改文件" : ""), 12, s.By is null ? Palette.Priority[2] : Palette.TextDim).Margin(10, 1);
        who.VerticalAlignment = VerticalAlignment.Top;

        var body = new StackPanel();
        body.Children.Add(Wrap(s.Text, 13.5, s.Done ? Palette.TextDim : Palette.Text));
        if (s.Ask is not null && !s.Done && (draft || isCurrent)) body.Children.Add(Wrap(s.Ask, 12.5, Palette.TextDim).Margin(0, 2));
        if (isCurrent && s.Feedback is not null) body.Children.Add(Wrap("你的退回意见：" + s.Feedback, 12.5, Palette.Priority[2]).Margin(0, 4));

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { who } };
        if (s.Done)
        {
            if (draft || s.Result is null) right.Children.Add(Ui.Text("已完成", 12, Palette.TextDim).Margin(10, 1));
            else
            {
                var view = Ui.Button("GlassButton", "看结果", () => OpenResultSheet(t, s)).Margin(6, -3, -4, -3);
                view.Padding = new Thickness(8, 3, 8, 3);
                right.Children.Add(view);
            }
        }
        else if (draft)
        {
            Button Small(string icon, string tip, Action run2, bool on = true)
            {
                var b = Ui.IconButton("GlassButton", icon, 24, 14, tip, run2);
                b.IsEnabled = on;
                return b;
            }
            void Move(int by) => _hub.Tasks.Update(t.Id, x =>
            {
                var i = x.Steps.FindIndex(o => o.Id == s.Id);
                if (i < 0 || i + by < 0 || i + by >= x.Steps.Count || x.Steps[i + by].Done) return;
                (x.Steps[i], x.Steps[i + by]) = (x.Steps[i + by], x.Steps[i]);
            });
            right.Children.Add(Small(Icons.Up, "上移", () => Move(-1), index > 0 && !t.Steps[index - 1].Done).Margin(8));
            right.Children.Add(Small(Icons.Down, "下移", () => Move(1), index < t.Steps.Count - 1));
            right.Children.Add(Small(Icons.Edit, "修改这一步", () => OpenStepSheet(t, s)));
            right.Children.Add(Small(Icons.Close, "删除这一步", () => _hub.Tasks.Update(t.Id, x => x.Steps.RemoveAll(o => o.Id == s.Id))));
        }
        else if (isCurrent) body.Children.Add(StepActions(t, s, ai, run, review));

        return Card(new DockPanel { Children = { number.Dock(Dock.Left), right.Dock(Dock.Right), body } }, strong: isCurrent);
    }

    private static WrapPanel Actions(params (string Text, Action Run, bool Primary)[] actions)
    {
        var p = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (text, run, primary) in actions) p.Children.Add(Ui.Button(primary ? "GlassPrimary" : "GlassAction", text, run).Margin(0, 0, 8, 2));
        return p;
    }

    /// <summary>当前步骤能做什么，取决于谁来做、做到哪了。</summary>
    private UIElement StepActions(TaskItem t, TaskStep s, Assistant? ai, ScriptRun? run, bool review)
    {
        if (run is { Running: true })
            return Actions(("看进度", () => OpenRunSheet(run), true), ("停止", () => ScriptRunner.Stop(run), false));
        if (review)
            return Actions(("看结果，由你决定", () => OpenResultSheet(t, s), true));
        if (ai is null)
            return Actions(("我做完了", () => OpenResultSheet(t, s), true));

        var prompt = PlanService.BuildPrompt(t, s);
        var paste = ("粘贴它的回答", (Action)(() => Try(() => PasteAnswer(t, s))), false);
        if (!ai.IsCli) return Actions(($"复制提示词，打开 {ai.Name}", () => CopyAndOpen(prompt, ai), true), paste, ("自己写结果", () => OpenResultSheet(t, s), false));

        var panel = Actions(
            ($"让 {ai.Name} 运行" + (s.CanEdit ? "（可改文件）" : "（只读）"), () => Try(() => { _hub.Plans.Run(t.Id, s.Id!); BuildPlanPage(); }), true),
            ("在终端里做", () => OpenTerminal(t, ai, prompt), false), paste);
        if (run is null) return panel;
        // 上次没跑成
        var why = run.TimedOut ? "上次运行超过 30 分钟，已停止" : run.Stopped ? "上次运行被你停止了" : run.ExitCode != 0 ? $"上次运行失败，退出码 {run.ExitCode}" : "";
        if (why.Length == 0) return panel;
        panel.Children.Add(Ui.Button("GlassAction", "看上次输出", () => OpenRunSheet(run)));
        return new StackPanel { Children = { Ui.Text(why, 12.5, Palette.Late).Margin(0, 6), panel } };
    }

    private static void ShowMenu(UIElement target, IEnumerable<(string Text, Action Run)> items)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var (text, run) in items) menu.Items.Add(Ui.MenuItem(text, run));
        menu.IsOpen = true;
    }

    // ---------- 起草 ----------

    private async Task DraftAsync(TaskItem t)
    {
        var provider = _hub.Config.AiProviders.FirstOrDefault() ?? new AiProvider();
        var key = Secrets.Load(_hub.ConfigFile.DataDirectory, provider.SecretRef);
        if (key is null && !provider.BaseUrl.StartsWith("http://", StringComparison.Ordinal))
        {
            ShowToast("还没有填 API 密钥。可以去设置里填，也可以用网页 AI 起草", true, ("去设置", () => OpenSettingsSheet(3)));
            return;
        }
        _drafting = true;
        BuildPlanPage();
        try
        {
            var answer = await ChatClient.AskAsync(provider, key, _hub.Plans.BuildPlannerPrompt(t));
            var (steps, questions) = _hub.Plans.ParsePlan(answer);
            _drafting = false;
            _hub.Plans.SetDraft(t.Id, steps, questions);
            ShowToast("草稿好了，改到满意再确认");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { ShowToast(ex.Message, true); }
        finally
        {
            _drafting = false;
            if (_planId is not null) BuildPlanPage();
        }
    }

    private void PastePlan(TaskItem t)
    {
        var (steps, questions) = _hub.Plans.ParsePlan(ReadClipboard());
        _hub.Plans.SetDraft(t.Id, steps, questions);
        ShowToast("已放进草稿，改到满意再确认");
    }

    // ---------- 和 AI 之间传话 ----------

    private void CopyAndOpen(string prompt, Assistant ai)
    {
        _copiedPrompt = prompt;
        Copy(prompt);
        var r = _hub.Launch(new Item { Id = ai.Id, Name = ai.Name, Type = ItemTypes.Url, Target = ai.Url });
        if (!r.Ok) { ShowToast(r.Message ?? "打不开网页", true); return; }
        _app.HidePanel();
        _app.Balloon($"提示词已复制，粘贴到 {ai.Name}", "拿到回答后复制它，再回到这里点粘贴。");
    }

    private void OpenTerminal(TaskItem t, Assistant ai, string prompt)
    {
        var folder = LaunchService.Expand(t.Folder);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) { ShowToast("先在边界里选好项目文件夹", true); return; }
        _copiedPrompt = prompt;
        Copy(prompt);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/k {ai.Terminal ?? ai.Id}") { UseShellExecute = true, WorkingDirectory = folder })?.Dispose();
            _app.HidePanel();
            _app.Balloon($"提示词已复制，粘贴到 {ai.Name}", "在终端里由你全程把关，做完后把结论粘贴回来。");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowToast("终端打不开：" + ex.Message, true); }
    }

    private string ReadClipboard()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.COMException) { throw new InvalidOperationException("剪贴板正被别的程序占用，再试一次"); }
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("剪贴板里没有文字，先复制 AI 的回答");
        if (text.ReplaceLineEndings("\n").Trim() == _copiedPrompt.ReplaceLineEndings("\n").Trim()) throw new InvalidOperationException("剪贴板里还是提示词，先复制 AI 的回答");
        return text;
    }

    private void PasteAnswer(TaskItem t, TaskStep s)
    {
        var updated = _hub.Plans.Submit(t.Id, s.Id!, ReadClipboard());
        OpenResultSheet(updated, updated.Steps.First(x => x.Id == s.Id));
    }

    // ---------- 面板 ----------

    private void OpenGoalSheet(TaskItem t)
    {
        TextBox Area(string hint, string? text, double height)
        {
            var b = Ui.Input("PaperInput", hint, text ?? "");
            b.Height = height; b.AcceptsReturn = true; b.TextWrapping = TextWrapping.Wrap;
            b.VerticalContentAlignment = VerticalAlignment.Top; b.Padding = new Thickness(8, 7, 8, 7);
            b.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            return b;
        }
        var title = Ui.Input("PaperInput", "要做成什么", t.Title);
        var rules = Area("不能碰什么，做到什么程度停，哪些事必须问你", t.Rules, 120);
        var notes = Area("AI 需要知道的情况", t.Notes, 110);
        var folder = Ui.Input("PaperInput", "只有命令行 AI 需要", t.Folder ?? "");
        var browse = Ui.Button("PaperButton", "浏览", () =>
        {
            var d = new OpenFolderDialog { Title = "选择项目文件夹" };
            if (RunModal(() => d.ShowDialog(this)) == true) folder.Text = d.FolderName;
        }).Margin(8);
        var examples = new WrapPanel { Margin = new Thickness(-7, 5, 0, 0) };
        foreach (var x in new[] { "不加新依赖", "不改公开接口", "不删文件", "不提交、不推送代码", "不确定就问我" })
        {
            var b = Ui.Button("GhostButton", x, () => rules.Text = rules.Text.Contains(x) ? rules.Text : (rules.Text.TrimEnd() + "\n" + x).TrimStart());
            b.Foreground = Palette.Accent;
            b.Padding = new Thickness(7, 3, 7, 3);
            examples.Children.Add(b);
        }
        void Save() => Try(() =>
        {
            _hub.Tasks.Update(t.Id, x => { x.Title = title.Text; x.Rules = rules.Text; x.Notes = notes.Text; x.Folder = folder.Text; });
            CloseSheet();
        });
        OpenSheet("目标和边界", 400, Scroll(new StackPanel
        {
            Children =
            {
                Ui.Field("目标", title), Ui.Field("边界，每一步都会发给 AI", new StackPanel { Children = { rules, examples } }),
                Ui.Field("背景", notes), Ui.Field("项目文件夹", new DockPanel { Children = { browse.Dock(Dock.Right), folder } }),
            },
        }), Footer("保存", Save, null));
        FocusLater(rules);
    }

    private void OpenStepSheet(TaskItem t, TaskStep? step)
    {
        var by = step?.By ?? "";
        var text = Ui.Input("PaperInput", "这一步要得到什么", step?.Text ?? "");
        var ask = Ui.Input("PaperInput", "具体要求，可以不写", step?.Ask ?? "");
        ask.Height = 110; ask.AcceptsReturn = true; ask.TextWrapping = TextWrapping.Wrap;
        ask.VerticalContentAlignment = VerticalAlignment.Top; ask.Padding = new Thickness(8, 7, 8, 7);
        var edit = new CheckBox { Style = Ui.Style("PaperCheck"), Content = "这一步允许它改文件", IsChecked = step?.CanEdit == true };
        var editNote = Wrap("关着时用只读方式运行。打开后它能改项目文件夹里的文件，建议先提交一次代码，方便对比和撤回。", 11.5, Palette.InkDim).Margin(0, 6);
        var editBox = new StackPanel { Children = { edit, editNote } };
        void Update() => editBox.Visibility = _hub.Plans.Find(by) is { IsCli: true, EditCommand.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        var who = Ui.Chips("PaperChip", _hub.Plans.Assistants.Select(a => (a.Id, a.Name)).Prepend(("", "我")), by, v => { by = v; Update(); });
        Update();
        void Save()
        {
            if (string.IsNullOrWhiteSpace(text.Text)) { text.Focus(); return; }
            Try(() =>
            {
                _hub.Tasks.Update(t.Id, x =>
                {
                    var s = x.Steps.Find(o => o.Id == step?.Id && step is not null);
                    if (s is null) x.Steps.Add(s = new TaskStep());
                    s.Text = text.Text; s.Ask = ask.Text; s.By = by.Length == 0 ? null : by;
                    s.CanEdit = edit.IsChecked == true && editBox.Visibility == Visibility.Visible;
                });
                CloseSheet();
            });
        }
        text.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        OpenSheet(step is null ? "加一步" : "修改这一步", 380, Scroll(new StackPanel
        {
            Children = { Ui.Field("做什么", text), Ui.Field("谁来做", who), editBox.Margin(0, 0, 0, 14), Ui.Field("具体要求", ask) },
        }), Footer(step is null ? "添加" : "保存", Save, null));
        FocusLater(text);
    }

    /// <summary>审结果：可以直接改，采用后才会传给后面的步骤。</summary>
    private void OpenResultSheet(TaskItem t, TaskStep s)
    {
        var mine = s.By is null;
        var result = Ui.Input("PaperInput", mine ? "写下结论，后面的步骤会用到。没有可以不写" : "结果", s.Result ?? "");
        result.Height = double.NaN; result.AcceptsReturn = true; result.TextWrapping = TextWrapping.Wrap; result.IsReadOnly = s.Done;
        result.VerticalContentAlignment = VerticalAlignment.Stretch; result.Padding = new Thickness(10, 9, 6, 9);
        result.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

        var bottom = new StackPanel();
        var buttons = new DockPanel { LastChildFill = false };
        if (s.Done)
            buttons.Children.Add(Ui.Button("PaperButton", "重新打开这一步", () => Try(() =>
            {
                _hub.Plans.Reopen(t.Id, s.Id!);
                CloseSheet();
                ShowToast("已重新打开，后面的步骤也要重新过一遍");
            })).Dock(Dock.Left));
        else
        {
            buttons.Children.Add(Ui.Button("PrimaryButton", mine ? "完成这一步" : "采用", () => Try(() =>
            {
                if (!mine && string.IsNullOrWhiteSpace(result.Text)) throw new InvalidOperationException("结果是空的");
                var after = _hub.Plans.Accept(t.Id, s.Id!, result.Text);
                CloseSheet();
                ShowToast(Plans.Current(after) is { } next ? $"下一步：{next.Text}" : "所有步骤都做完了，确认没问题就点完成任务");
            })).Dock(Dock.Right));
            if (!mine && s.Result is not null)
            {
                var feedback = Ui.Input("PaperInput", "要重做的话，写清楚哪里不对", "");
                bottom.Children.Add(feedback.Margin(0, 0, 0, 10));
                buttons.Children.Add(Ui.Button("PaperButton", "退回重做", () => Try(() =>
                {
                    _hub.Plans.Reject(t.Id, s.Id!, feedback.Text);
                    CloseSheet();
                })).Margin(0, 0, 8).Dock(Dock.Right));
            }
            if (s.CanEdit && Directory.Exists(LaunchService.Expand(t.Folder)))
                buttons.Children.Add(Ui.Button("GhostButton", "看文件改动", () => OpenRunSheet(_hub.Scripts.Start(new Item
                    { Id = "changes:" + t.Id, Name = "文件改动", Type = ItemTypes.Script, Target = "git status --short && git diff", WorkDir = t.Folder }))).Dock(Dock.Left));
        }
        bottom.Children.Add(buttons);
        OpenSheet($"{WhoName(s.By)}：{s.Text}", Math.Min(600, ActualWidth - 90), result.Margin(20, 0, 20), bottom, fill: true);
        FocusLater(result);
    }
}
