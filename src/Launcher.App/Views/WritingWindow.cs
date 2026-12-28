using System.Windows.Documents;
using System.Threading;
using System.Diagnostics;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Launcher.App.Services;
using Launcher.Core.Models;
using Launcher.Core.Services;
using Microsoft.Win32;
using System.Windows.Interop;
using System.Windows.Shell;
using Launcher.App.Interop;
using Agent = Launcher.Core.Services.WritingDesk.Agent;

namespace Launcher.App.Views;

/// <summary>
/// 写作台：和 AI 一起写一段文字。
/// 1 对齐理解（问题和验收标准你自己写，AI 复述、追问，你确认它理解对了）→ 2 起稿 → 3 几个 AI 审稿 → 4 逐条采纳、只按采纳的改 → 5 存进风格卡。
/// 写久了会提醒你停一下，用一句话写下现在写到哪、为什么这样写。
/// </summary>
public sealed class WritingWindow : Window
{
    private const string TabUnderstand = "understand", TabWrite = "write";

    private readonly App _app;
    private readonly LauncherHub _hub;
    private WritingDesk W => _hub.Writing;

    private string? _docId;
    private string _tab = TabUnderstand;
    private DateTime _shownUpdated;

    private readonly Grid _layers = new();
    private readonly DockPanel _shell = new();
    private readonly StackPanel _list = new();
    private readonly Border _main = new();
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    private readonly Border _toast = new();
    private readonly TextBlock _toastText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Palette.OnDark, FontSize = 13 };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _focusClock = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _draftSave = new() { Interval = TimeSpan.FromSeconds(1.2) };

    private TextBox? _draftBox;
    private string? _draftDocId;   // 正文框是哪篇的
    private bool _draftDirty;      // 你在正文框里打过字、还没存
    private CancellationTokenSource? _busy;
    private string? _busyText;
    private readonly Queue<(Agent Agent, int Role)> _webQueue = new();
    private (string Kind, string Who, int Role)? _waitWeb;
    private static string _copiedPrompt = "";
    private int _activeMinutes;
    private DateTime _lastInput = DateTime.Now;

    public WritingWindow(App app)
    {
        _app = app;
        _hub = app.Hub;
        Title = "写作台 · MyLauncher";
        Width = Math.Min(1180, SystemParameters.WorkArea.Width - 80);
        Height = Math.Min(780, SystemParameters.WorkArea.Height - 60);
        MinWidth = 820;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Background;
        FontFamily = Palette.Ui;
        FontSize = 13;
        Foreground = Palette.Ink;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        // 和工作台、便利贴一套：不用 Windows 的白色标题栏，自己画一条和左栏同色的
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = TitleHeight, ResizeBorderThickness = new Thickness(6), CornerRadius = default,
            GlassFrameThickness = new Thickness(0, 0, 0, 1), // 留一像素给系统画阴影
            UseAeroCaptionButtons = false,
        });
        SourceInitialized += (_, _) =>
        {
            var round = NativeMethods.DWMWCP_ROUND;
            try { _ = NativeMethods.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int)); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        };

        _list.Margin = new Thickness(10, 6, 10, 10);
        var side = new DockPanel { Width = 236, Background = Palette.Nav };
        var bottom = new StackPanel { Margin = new Thickness(10, 6, 10, 12) };
        bottom.Children.Add(SideButton(Icons.Spark, "写作风格卡", ShowStyle));
        bottom.Children.Add(SideButton(Icons.Gear, "写作台设置", ShowSettings));
        side.Children.Add(bottom.Dock(Dock.Bottom));
        side.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        _shell.Children.Add(side.Dock(Dock.Left));
        _shell.Children.Add(new Border { Width = 1, Background = Palette.Line }.Dock(Dock.Left));
        _main.Padding = new Thickness(22, 16, 22, 16);
        _shell.Children.Add(_main);

        _toast.Background = Palette.Brush("#E6302E2A");
        _toast.CornerRadius = new CornerRadius(10);
        _toast.Padding = new Thickness(16, 10, 16, 10);
        _toast.MaxWidth = 520;
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(0, 0, 0, 24);
        _toast.Visibility = Visibility.Collapsed;
        _toast.Child = _toastText;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.Visibility = Visibility.Collapsed; };

        _overlay.Background = Palette.Brush("#661F1E1C");
        _layers.Children.Add(_shell);
        _layers.Children.Add(_overlay);
        _layers.Children.Add(_toast);
        var frame = new DockPanel { Background = Palette.Background };
        frame.Children.Add(TitleBar().Dock(Dock.Top));
        frame.Children.Add(_layers);
        Content = frame;
        // 最大化时窗口会比屏幕大一圈（那一圈是看不见的拉伸边），往里收一点，内容才不会被切掉
        StateChanged += (_, _) => { frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : default; RefreshMaxButton(); };

        PreviewKeyDown += (_, e) =>
        {
            _lastInput = DateTime.Now;
            if (e.Key == Key.Escape && _overlay.Visibility == Visibility.Visible && _overlay.Tag as string != "break") { CloseOverlay(); e.Handled = true; }
        };
        PreviewMouseDown += (_, _) => _lastInput = DateTime.Now;

        // 别的地方（AI 接口、托盘进程、你在 Obsidian 里）改了文稿，跟着刷新
        _poll.Tick += (_, _) => CheckOutside();
        Activated += (_, _) => CheckOutside();
        _focusClock.Tick += (_, _) => CountFocus();
        _draftSave.Tick += (_, _) => { _draftSave.Stop(); SaveDraftBox(); };
        Closing += (_, _) => { SaveDraftBox(); _busy?.Cancel(); };
        Closed += (_, _) => { _poll.Stop(); _focusClock.Stop(); _draftSave.Stop(); _toastTimer.Stop(); };
        _poll.Start();
        _focusClock.Start();
    }

    /// <summary>打开某篇；给了 text 就用这段新建一篇（Alt+W 选中的一段送来审稿）。</summary>
    public void Open(string? docId, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            var first = text.Trim().ReplaceLineEndings(" ");
            var d = W.Create(first.Length > 18 ? first[..18] + "…" : first, text);
            docId = d.Id;
            _tab = TabWrite;
            Toast("这段已经放进写作台。选好审稿人，点“开始审稿”；想先对齐理解也可以去第 1 步。");
        }
        if (docId is not null && W.Get(docId) is { } doc)
        {
            SaveDraftBox();
            _docId = doc.Id;
            _tab = doc.Stage == WritingStages.Understand ? TabUnderstand : TabWrite;
            W.PullFromFile(doc.Id);
        }
        else if (_docId is null) _docId = W.List().FirstOrDefault(d => d.Stage != WritingStages.Done)?.Id;
        Render();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private WritingDoc? Doc => W.Get(_docId);

    // ---------- 画 ----------

    private void Render()
    {
        SaveDraftBox(); // 重画之前先把打了还没存的字存上
        _draftBox = null;
        _draftDocId = null;
        RenderList();
        var doc = Doc;
        if (doc is null) { _docId = null; _main.Child = Welcome(); return; }
        _shownUpdated = doc.Updated;
        var page = new DockPanel();
        page.Children.Add(Header(doc).Dock(Dock.Top));
        page.Children.Add(Steps(doc).Dock(Dock.Top));
        if (_busyText is not null || _waitWeb is not null) page.Children.Add(BusyBar().Dock(Dock.Top));
        page.Children.Add(_tab == TabUnderstand ? UnderstandPage(doc) : WritePage(doc));
        _main.Child = page;
    }

    private void RenderList()
    {
        _list.Children.Clear();
        var docs = W.List();
        if (docs.Count == 0) _list.Children.Add(Wrap("还没有文稿。点右上角的 + 新建一篇。", 12.5, Palette.Caption).Margin(6, 6));
        foreach (var d in docs)
        {
            var active = d.Id == _docId;
            var meta = WritingStages.Name(d.Stage) + (d.PendingComments > 0 ? $" · {d.PendingComments} 条意见待定" : "");
            var row = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand,
                Background = active ? Palette.Active : Brushes.Transparent,
                Child = new StackPanel
                {
                    Children =
                    {
                        Ui.Text(d.Title, 13.5, active ? Palette.Accent : Palette.Ink, bold: active),
                        Ui.Text(meta, 11.5, d.PendingComments > 0 ? Palette.Accent : Palette.Caption).Margin(0, 2),
                    },
                },
            };
            if (!active)
            {
                row.MouseEnter += (_, _) => row.Background = Palette.PaperHover;
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            }
            var id = d.Id;
            row.MouseLeftButtonUp += (_, _) => Open(id, null);
            var menu = new ContextMenu();
            menu.Items.Add(Ui.MenuItem("改标题", () => Rename(id)));
            menu.Items.Add(Ui.MenuItem("从写作台移除（Markdown 文件留着）", () =>
            {
                if (MessageBox.Show(this, $"把“{d.Title}”从写作台移除吗？理解、审稿意见会删掉，Markdown 文件留着。", "写作台", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                W.Delete(id);
                if (_docId == id) _docId = null;
                Render();
            }, danger: true));
            row.ContextMenu = menu;
            _list.Children.Add(row);
        }
    }

    private UIElement Welcome()
    {
        var box = new StackPanel { MaxWidth = 560, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        box.Children.Add(new TextBlock { Text = "和 AI 一起写，方向盘在你手里", FontFamily = Palette.Serif, FontSize = 24, Foreground = Palette.Ink, Margin = new Thickness(0, 0, 0, 14) });
        foreach (var (n, t) in new[]
        {
            ("1", "对齐理解：这一段要解决什么、写成什么样算合格，由你自己写。AI 复述一遍、再追问你，你确认它理解对了才开始写。"),
            ("2", "起稿：AI 照你的写作风格卡起草，你直接改。"),
            ("3", "审稿：同时请几个 AI 当审稿人，从不同角度提意见。"),
            ("4", "逐条采纳：每条意见你来定，AI 只按你采纳的改，改了哪里标出来。"),
            ("5", "沉淀：认可的写法存进风格卡，以后每次都会带上。"),
        })
        {
            box.Children.Add(new DockPanel
            {
                Margin = new Thickness(0, 0, 0, 10),
                Children = { Ui.Text(n, 15, Palette.Accent, bold: true).Margin(0, 0, 12).Dock(Dock.Left), Wrap(t, 13.5, Palette.Ink) },
            });
        }
        box.Children.Add(Ui.Button("PrimaryButton", "新建文稿", () => NewDoc()).Margin(0, 12).Left());
        return box;
    }

    private UIElement Header(WritingDoc doc)
    {
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var writer = W.FindAgent(_hub.Config.Settings.Writing.Writer) ?? W.Agents()[0];
        var pick = Ui.Button("PaperButton", $"执笔：{writer.Name}", () => { });
        pick.ToolTip = "复述、起稿、修改用哪个 AI。接口和命令行 AI 自动运行；网页 AI 要复制提示词过去、再把回答粘贴回来";
        pick.Click += (_, _) => Menu(pick, W.Agents().Select(a => (AgentLabel(a), (Action)(() =>
        {
            Save(s => s.Writing.Writer = a.Id);
            Render();
        }))));
        right.Children.Add(pick.Margin(0, 0, 8));
        var today = doc.TaskId is { } tid && _hub.Daily.Get(_hub.Daily.Today).Items.Any(i => i.TaskId == tid);
        if (!today && doc.Stage != WritingStages.Done)
            right.Children.Add(Ui.Button("PaperButton", "放进今日计划", () => Try(() => { W.AddToToday(doc.Id); Toast("已放进今天的计划，便利贴上能看到"); Render(); })).Margin(0, 0, 8));
        var file = Ui.Button("PaperButton", "Markdown", () => { });
        file.ToolTip = doc.File;
        file.Click += (_, _) => Menu(file,
        [
            ("用默认程序打开", () => OpenPath(doc.File)),
            ("在文件夹里显示", () => { if (doc.File is { } f && File.Exists(f)) Start("explorer.exe", $"/select,\"{f}\""); else OpenPath(W.Folder); }),
            ("复制正文", () => { try { Clipboard.SetText(doc.Draft); Toast("正文已复制"); } catch (System.Runtime.InteropServices.ExternalException) { Toast("剪贴板正被占用，再试一次", true); } }),
        ]);
        right.Children.Add(file.Margin(0, 0, 8));
        right.Children.Add(doc.Stage == WritingStages.Done
            ? Ui.Button("PaperButton", "重新打开", () => Try(() => { W.Finish(doc.Id, false); Render(); }))
            : Ui.Button("PrimaryButton", "写完了", () => Try(() =>
            {
                SaveDraftBox();
                if (Doc is { PendingComments: > 0 } d2 &&
                    MessageBox.Show(this, $"还有 {d2.PendingComments} 条意见没定，就这样写完吗？", "写作台", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                W.Finish(doc.Id);
                Toast("写完了。今天计划里的这一条也勾上了");
                Render();
            })));
        var shrink = Ui.IconButton("GhostButton", Icons.Down, 32, 15, "缩成悬浮球：窗口先收起来，点屏幕边上的小球再展开", ShrinkToBall);
        right.Children.Insert(0, shrink.Margin(0, 0, 8));
        bar.Children.Add(right.Dock(Dock.Right));
        var title = new TextBlock
        {
            Text = doc.Title, FontFamily = Palette.Serif, FontSize = 21, Foreground = Palette.Ink, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.IBeam, ToolTip = "双击改标题",
        };
        title.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Rename(doc.Id); };
        bar.Children.Add(title);
        return bar;
    }

    /// <summary>五步的进度条：点前两段切换页面，后面三步都在“正文和审稿”里。</summary>
    private UIElement Steps(WritingDoc doc)
    {
        var done = new[]
        {
            doc.UnderstandingConfirmed,
            doc.Draft.Length > 0,
            doc.Comments.Count > 0,
            doc.Comments.Count > 0 && doc.PendingComments == 0 && WritingDesk.ToApply(doc).Count == 0,
            doc.Stage == WritingStages.Done,
        };
        var names = new[] { "对齐理解", "起稿", "审稿", "逐条采纳", "沉淀" };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        for (var i = 0; i < names.Length; i++)
        {
            var onUnderstand = i == 0;
            var current = onUnderstand ? _tab == TabUnderstand : _tab == TabWrite && i is 1 or 2 or 3;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 5), Cursor = Cursors.Hand,
                Background = current ? Palette.Active : Palette.Fill,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        done[i] ? Icons.Draw(Icons.Check, 13, Palette.Accent, 2.2).Margin(0, 0, 5) : Ui.Text($"{i + 1}", 12.5, current ? Palette.Accent : Palette.Caption, bold: true).Margin(0, 0, 6),
                        Ui.Text(names[i], 12.5, current ? Palette.Accent : Palette.Ink, bold: current),
                    },
                },
            };
            var index = i;
            chip.MouseLeftButtonUp += (_, _) =>
            {
                if (index == 4) { ShowStyle(); return; }
                SaveDraftBox();
                _tab = index == 0 ? TabUnderstand : TabWrite;
                Render();
            };
            row.Children.Add(chip);
            if (i < names.Length - 1) row.Children.Add(new Border { Width = 14, Height = 1, Background = Palette.Dash, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) });
        }
        return row;
    }

    private UIElement BusyBar()
    {
        var bar = new Border { Background = Palette.Active, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 8, 8, 8), Margin = new Thickness(0, 0, 0, 12) };
        var dock = new DockPanel();
        if (_waitWeb is { } w)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(Ui.Button("PrimaryButton", "粘贴它的回答", PasteWebAnswer));
            buttons.Children.Add(Ui.Button("GhostButton", "不等了", () => { _waitWeb = null; _webQueue.Clear(); Render(); }).Margin(6));
            dock.Children.Add(buttons.Dock(Dock.Right));
            dock.Children.Add(Wrap($"提示词已复制，粘贴给 {w.Who}。拿到回答后复制它，回来点“粘贴它的回答”。", 13, Palette.Accent));
        }
        else
        {
            dock.Children.Add(Ui.Button("GhostButton", "停止", () => _busy?.Cancel()).Dock(Dock.Right));
            dock.Children.Add(Wrap(_busyText ?? "", 13, Palette.Accent));
        }
        bar.Child = dock;
        return bar;
    }

    // ---------- 第 1 步：对齐理解 ----------

    private UIElement UnderstandPage(WritingDoc doc)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

        // 左：你来写
        var purpose = Area("比如：说明为什么 BNN 适合放进 SRAM 存内计算，以及它要解决的问题", doc.Purpose, 96, allowPaste: false);
        var criteria = Area("比如：读者看完知道内存墙是什么、为什么二值化能省面积和能耗；不展开电路细节", doc.Criteria, 96, allowPaste: false);
        var material = Area("笔记、要引用的结论、参考段落，可以粘贴", doc.Material, 140, allowPaste: true);
        void SaveBrief()
        {
            if (Doc is not { } d) return;
            if (purpose.Text.Trim() == (d.Purpose ?? "") && criteria.Text.Trim() == (d.Criteria ?? "") && material.Text.Trim() == (d.Material ?? "")) return;
            var wasConfirmed = d.UnderstandingConfirmed;
            var after = W.SetBrief(d.Id, purpose.Text, criteria.Text, material.Text);
            if (wasConfirmed && !after.UnderstandingConfirmed) { Toast("问题或验收标准改了，之前确认的理解不算数了，要重新对齐"); Render(); }
        }
        foreach (var b in new[] { purpose, criteria, material }) b.LostKeyboardFocus += (_, _) => SaveBrief();
        var mine = new StackPanel();
        mine.Children.Add(Ui.Text("你来定方向", 15, Palette.Ink, bold: true).Margin(0, 0, 0, 4));
        mine.Children.Add(Wrap("前两项只能自己打字，不能粘贴：自己写出来，才能确认是你想清楚的，而不是 AI 说得顺。", 12, Palette.Caption).Margin(0, 0, 0, 12));
        mine.Children.Add(Ui.Field("这一段要解决什么问题、要说清什么", purpose));
        mine.Children.Add(Ui.Field("写成什么样算合格（验收标准）", criteria));
        mine.Children.Add(Ui.Field("素材", material));
        var left = Card(new ScrollViewer { Content = mine, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

        // 右：AI 的复述和追问
        var writer = Writer();
        var theirs = new StackPanel();
        var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (doc.UnderstandingConfirmed)
            titleRow.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Icons.Draw(Icons.Check, 14, Palette.Accent, 2.2).Margin(0, 0, 4), Ui.Text("你确认过", 12.5, Palette.Accent) } }.Dock(Dock.Right));
        else if (doc.Understanding is not null)
            titleRow.Children.Add(Ui.Text($"第 {doc.UnderstandRounds} 轮 · 还没确认", 12.5, Palette.Caption).Dock(Dock.Right));
        titleRow.Children.Add(Ui.Text($"{writer.Name} 的理解", 15, Palette.Ink, bold: true));
        theirs.Children.Add(titleRow);
        if (doc.Understanding is null)
            theirs.Children.Add(Wrap("写好左边，让 AI 用它自己的话复述一遍，再从几个角度追问你。一旦它理解错了，后面会越写越偏，所以这一步不要省。", 13, Palette.Caption));
        else
        {
            theirs.Children.Add(new Border
            {
                Background = Palette.Group, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12),
                Child = Selectable(doc.Understanding, 13.5),
            });
        }
        var open = doc.Questions.Where(q => q.Answer is null).ToList();
        if (doc.Questions.Count > 0)
        {
            theirs.Children.Add(Ui.Text(open.Count > 0 ? $"它想问你（还有 {open.Count} 个没回答）" : "它问过你的", 12.5, Palette.InkDim, bold: true).Margin(0, 0, 0, 6));
            foreach (var q in doc.Questions.OrderBy(q => q.Answer is null ? 0 : 1).ThenByDescending(q => q.Round))
            {
                var answer = Area("你的回答，打字回答最好", q.Answer, 52, allowPaste: true);
                var qid = q.Id;
                answer.LostKeyboardFocus += (_, _) =>
                {
                    if (Doc is { } d && d.Questions.FirstOrDefault(x => x.Id == qid) is { } cur && (cur.Answer ?? "") != answer.Text.Trim())
                        W.Answer(d.Id, qid, answer.Text);
                };
                var drop = Ui.Button("GhostButton", "不用问", () => Try(() => { W.DropQuestion(doc.Id, qid); Render(); }));
                drop.Padding = new Thickness(6, 2, 6, 2);
                drop.VerticalAlignment = VerticalAlignment.Top;
                theirs.Children.Add(new StackPanel
                {
                    Margin = new Thickness(0, 0, 0, 10),
                    Children = { new DockPanel { Children = { drop.Dock(Dock.Right), Wrap(q.Text, 13.5, Palette.Ink) } }, answer.Margin(0, 5) },
                });
            }
        }
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var ask = Ui.Button(doc.Understanding is null ? "PrimaryButton" : "PaperButton",
            doc.Understanding is null ? $"让 {writer.Name} 复述和追问" : open.Count < doc.Questions.Count ? "答好了，再复述一遍" : "再复述一遍",
            () => { SaveBrief(); _ = RunUnderstand(); });
        ask.IsEnabled = !Busy;
        actions.Children.Add(ask.Margin(0, 0, 8, 4));
        if (doc.Understanding is not null && !doc.UnderstandingConfirmed)
        {
            var ok = Ui.Button("PrimaryButton", "它理解对了，开始写", () => Try(() =>
            {
                SaveBrief();
                W.ConfirmUnderstanding(doc.Id);
                _tab = TabWrite;
                Toast("理解对齐了。可以让 AI 起稿，也可以自己先写");
                Render();
            }));
            ok.IsEnabled = !Busy;
            actions.Children.Add(ok.Margin(0, 0, 8, 4));
        }
        else if (doc.UnderstandingConfirmed)
            actions.Children.Add(Ui.Button("PrimaryButton", "去写正文", () => { _tab = TabWrite; Render(); }).Margin(0, 0, 8, 4));
        theirs.Children.Add(actions);
        var right = Card(new ScrollViewer { Content = theirs, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    // ---------- 第 2~4 步：正文和审稿 ----------

    private UIElement WritePage(WritingDoc doc)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star), MinWidth = 360 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });

        // 左：正文
        var writer = Writer();
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (doc.UnderstandingConfirmed)
        {
            var draft = Ui.Button(doc.Draft.Length == 0 ? "PrimaryButton" : "PaperButton", doc.Draft.Length == 0 ? $"让 {writer.Name} 起稿" : $"让 {writer.Name} 接着写", () => _ = RunDraft());
            draft.IsEnabled = !Busy;
            draft.ToolTip = "照确认过的理解和你的风格卡写。已经有正文就在这个基础上补全，原来的会存一个版本";
            tools.Children.Add(draft.Margin(0, 0, 8, 4));
        }
        else tools.Children.Add(Ui.Button("PaperButton", "先对齐理解，再让 AI 起稿", () => { SaveDraftBox(); _tab = TabUnderstand; Render(); }).Margin(0, 0, 8, 4));
        if (doc.Versions.Count > 0)
        {
            tools.Children.Add(Ui.Button("GhostButton", "和上一版对比", () => { SaveDraftBox(); if (Doc is { Versions.Count: > 0 } d) ShowDiff(d.Versions[^1].Text, d.Draft, d.Versions[^1].Reason, false); }).Margin(0, 0, 4, 4));
            tools.Children.Add(Ui.Button("GhostButton", $"退回上一版（{doc.Versions.Count}）", () => Try(() =>
            {
                SaveDraftBox();
                if (W.UndoDraft(doc.Id) is not null) { Toast("已退回上一版"); Render(); }
            })).Margin(0, 0, 4, 4));
        }
        var count = Ui.Text($"{CountChars(doc.Draft)} 字", 12, Palette.Caption);
        var top = new DockPanel { Children = { count.Dock(Dock.Right), tools } };

        _draftBox = new TextBox
        {
            Text = doc.Draft, AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.Wrap, FontSize = 15, FontFamily = Palette.Ui,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(4, 4, 4, 4), CaretBrush = Palette.Accent, SelectionBrush = Palette.Accent,
            IsReadOnly = Busy,
        };
        TextBlock.SetLineHeight(_draftBox, 26);
        _draftDocId = doc.Id;
        _draftDirty = false;
        var box = _draftBox;
        box.TextChanged += (_, _) => { _draftDirty = true; count.Text = $"{CountChars(box.Text)} 字"; _draftSave.Stop(); _draftSave.Start(); };
        box.LostKeyboardFocus += (_, _) => SaveDraftBox();
        var editor = new DockPanel();
        editor.Children.Add(top.Dock(Dock.Top));
        if (!doc.UnderstandingConfirmed && doc.Draft.Length > 0)
            editor.Children.Add(Note("这段还没对齐理解，审稿人只能看文字本身。想让意见更准，可以先去第 1 步写清问题和验收标准。").Dock(Dock.Top));
        if (doc.Breaks.Count > 0)
            editor.Children.Add(Wrap($"你上次停下来时写的：{doc.Breaks[^1].Note}", 12, Palette.Caption).Margin(2, 0, 0, 8).Dock(Dock.Top));
        editor.Children.Add(new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Child = box });
        if (doc.Draft.Length == 0)
        {
            var hint = Wrap(doc.UnderstandingConfirmed ? "可以自己先写几句，也可以让 AI 起稿。" : "在这里写正文，或者把已有的段落粘贴进来，直接请 AI 审稿。", 14, Palette.Caption);
            hint.IsHitTestVisible = false;
            hint.Margin = new Thickness(6, 14, 0, 0);
            hint.VerticalAlignment = VerticalAlignment.Top;
            box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            editor.Children.Add(hint); // DockPanel 最后一个填满，和正文框叠在一起不行，换成 Grid
            editor.Children.Remove(hint);
            var g = (Border)editor.Children[^1];
            editor.Children.Remove(g);
            var stack = new Grid { Children = { g, hint } };
            editor.Children.Add(stack);
        }
        var left = Card(editor);

        // 右：审稿
        var right = Card(ReviewPanel(doc));
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private UIElement ReviewPanel(WritingDoc doc)
    {
        var panel = new DockPanel();
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new DockPanel
        {
            Children =
            {
                Ui.Text(doc.ReviewRound > 0 ? $"第 {doc.ReviewRound} 轮" : "", 12.5, Palette.Caption).Dock(Dock.Right),
                Ui.Text("审稿", 15, Palette.Ink, bold: true),
            },
        });
        head.Children.Add(Wrap("勾上请谁审。几个审稿人会从不同角度看：严格的审稿人、第一次读的读者、对照验收标准检查。", 12, Palette.Caption).Margin(0, 3, 0, 6));
        var chosen = _hub.Config.Settings.Writing.Reviewers.ToHashSet();
        var picks = new WrapPanel();
        var agents = W.Agents();
        var order = agents.Where(a => chosen.Contains(a.Id)).OrderBy(a => a.Automatic ? 0 : 1).ToList();
        foreach (var a in agents)
        {
            var role = order.IndexOf(a);
            var c = new CheckBox
            {
                Style = Ui.Style("PaperCheck"), IsChecked = chosen.Contains(a.Id), Margin = new Thickness(0, 0, 12, 6),
                Content = role >= 0 ? $"{a.Name} · {WritingPrompts.RoleAt(role).Name}" : a.Name,
                ToolTip = a.Kind switch { Agent.Api => "用设置里填的接口，自动运行", Agent.Cli => "在后台只读运行，不会改文件", _ => "网页 AI：复制提示词过去，再把回答粘贴回来" },
            };
            var id = a.Id;
            c.Checked += (_, _) => { Save(s => { if (!s.Writing.Reviewers.Contains(id)) s.Writing.Reviewers.Add(id); }); Render(); };
            c.Unchecked += (_, _) => { Save(s => s.Writing.Reviewers.Remove(id)); Render(); };
            picks.Children.Add(c);
        }
        head.Children.Add(picks);
        var start = Ui.Button(doc.PendingComments == 0 && WritingDesk.ToApply(doc).Count == 0 ? "PrimaryButton" : "PaperButton",
            doc.ReviewRound == 0 ? "开始审稿" : $"开始第 {doc.ReviewRound + 1} 轮审稿", () => _ = RunReview());
        start.IsEnabled = !Busy && order.Count > 0 && doc.Draft.Length > 0;
        head.Children.Add(start.Margin(0, 4, 0, 0).Left());
        panel.Children.Add(head.Dock(Dock.Top));

        // 底部：按采纳的改
        var apply = WritingDesk.ToApply(doc);
        if (apply.Count > 0)
        {
            var revise = Ui.Button("PrimaryButton", $"按采纳的 {apply.Count} 条修改", () => _ = RunRevise());
            revise.IsEnabled = !Busy;
            revise.ToolTip = $"{Writer().Name} 只改这几条涉及的句子，别的地方不动。改完给你看对比";
            panel.Children.Add(new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 10, 0, 0), Child = revise.Left() }.Dock(Dock.Bottom));
        }

        var list = new StackPanel();
        if (doc.Comments.Count == 0)
            list.Children.Add(Wrap(doc.Draft.Length == 0 ? "先写好正文再审。" : "还没有意见。审稿人的意见会列在这里，每一条由你决定采纳还是不采纳。", 13, Palette.Caption).Margin(0, 8));
        var current = doc.Comments.Where(c => c.Round == doc.ReviewRound || c.Decision is null || c.Decision == ReviewComment.Accept && !c.Applied)
            .OrderBy(c => c.Decision is null ? 0 : 1).ThenBy(c => c.Severity switch { "high" => 0, "medium" => 1, _ => 2 }).ToList();
        foreach (var c in current) list.Children.Add(CommentCard(doc, c));
        var older = doc.Comments.Except(current).ToList();
        if (older.Count > 0)
        {
            var more = new Expander { Header = Ui.Text($"前几轮的 {older.Count} 条", 12.5, Palette.Caption), Margin = new Thickness(0, 6, 0, 0) };
            var olderList = new StackPanel();
            foreach (var c in older.OrderByDescending(c => c.Round)) olderList.Children.Add(CommentCard(doc, c));
            more.Content = olderList;
            list.Children.Add(more);
        }
        panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        return panel;
    }

    private Border CommentCard(WritingDoc doc, ReviewComment c)
    {
        var (sevText, sevColor) = c.Severity switch
        {
            "high" => ("重要", Palette.Danger), "low" => ("小问题", Palette.Caption), _ => ("一般", Palette.Priority[2]),
        };
        var body = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var state = c.Applied ? "已按这条改过" : c.Decision == ReviewComment.Accept ? "采纳" : c.Decision == ReviewComment.Reject ? "没采纳" : "";
        if (state.Length > 0) head.Children.Add(Ui.Text(state, 12, c.Decision == ReviewComment.Accept ? Palette.Accent : Palette.Caption, bold: true).Dock(Dock.Right));
        head.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Ui.Text(sevText, 11.5, sevColor, bold: true).Margin(0, 0, 8), Ui.Text(c.Reviewer, 11.5, Palette.Caption) },
        });
        body.Children.Add(head);
        if (c.Quote is not null)
        {
            var quote = Wrap($"“{c.Quote}”", 12.5, Palette.InkDim);
            quote.FontStyle = FontStyles.Italic;
            quote.Cursor = Cursors.Hand;
            quote.ToolTip = "点一下，在正文里选中这一句";
            quote.MouseLeftButtonUp += (_, _) => SelectInDraft(c.Quote);
            body.Children.Add(quote.Margin(0, 0, 0, 4));
        }
        body.Children.Add(Wrap(c.Problem, 13.5, Palette.Ink));
        if (c.Suggestion is not null) body.Children.Add(Wrap("建议：" + c.Suggestion, 12.5, Palette.InkDim).Margin(0, 3));
        if (c.Note is not null) body.Children.Add(Wrap((c.Decision == ReviewComment.Reject ? "你的理由：" : "你补充的：") + c.Note, 12.5, Palette.Accent).Margin(0, 3));

        var id = c.Id;
        if (c.Decision is null)
        {
            var note = Ui.Input("PaperInput", "补一句怎么改，或者不采纳的理由（可以不写）");
            body.Children.Add(note.Margin(0, 8, 0, 6));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Button("PrimaryButton", "采纳", () => Try(() => { W.Decide(doc.Id, id, ReviewComment.Accept, note.Text); Render(); })).Margin(0, 0, 8));
            row.Children.Add(Ui.Button("PaperButton", "不采纳", () => Try(() => { W.Decide(doc.Id, id, ReviewComment.Reject, note.Text); Render(); })));
            body.Children.Add(row);
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 6, 0, 0) };
            if (!c.Applied) row.Children.Add(Small("改主意", () => Try(() => { W.Decide(doc.Id, id, null); Render(); })));
            if (c.Decision == ReviewComment.Accept)
                row.Children.Add(Small("存进风格卡", () => AddRuleFrom(c)));
            body.Children.Add(row);
        }
        return new Border
        {
            Background = c.Decision is null ? Brushes.White : Palette.Group, BorderBrush = c.Decision is null && c.Severity == "high" ? Palette.Accent : Palette.Line,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), Child = body,
            Opacity = c.Decision == ReviewComment.Reject ? 0.75 : 1,
        };
    }

    private void SelectInDraft(string quote)
    {
        if (_draftBox is null) return;
        var i = _draftBox.Text.IndexOf(quote, StringComparison.Ordinal);
        if (i < 0) i = _draftBox.Text.IndexOf(quote.Trim('。', '，', ' '), StringComparison.Ordinal);
        if (i < 0) { Toast("正文里找不到这一句，可能已经改过了"); return; }
        _draftBox.Focus();
        _draftBox.Select(i, quote.Length);
        var line = _draftBox.GetLineIndexFromCharacterIndex(i);
        if (line >= 0) _draftBox.ScrollToLine(line);
    }

    // ---------- 和 AI 之间 ----------

    private bool Busy => _busy is not null || _waitWeb is not null;

    private Agent Writer() => W.FindAgent(_hub.Config.Settings.Writing.Writer) ?? W.Agents()[0];

    private static string AgentLabel(Agent a) => a.Kind switch
    {
        Agent.Api => a.Name + "（自动）", Agent.Cli => a.Name + "（后台只读）", _ => a.Name + "（复制粘贴）",
    };

    private string? LoadKey(string secretRef) => Secrets.Load(_hub.ConfigFile.DataDirectory, secretRef);

    private bool CheckKey(Agent a)
    {
        if (a.Kind != Agent.Api || a.Provider is null) return true;
        if (a.Provider.BaseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || LoadKey(a.Provider.SecretRef) is not null) return true;
        Toast($"{a.Name} 还没填 API 密钥。去启动器的设置 → AI 起草里填，或者换一个执笔的 AI（网页 AI 不用密钥）", true);
        return false;
    }

    /// <summary>
    /// 请一个 AI 做一件事。接口和命令行 AI 自动运行；网页 AI 复制提示词、打开网页，等你把回答粘贴回来。
    /// kind：understand / draft / review / revise / style。
    /// </summary>
    private async Task Run(string kind, Agent agent, string prompt, string doing, int role = 0, Func<string, Task>? handle = null)
    {
        if (!agent.Automatic)
        {
            _copiedPrompt = prompt;
            try { Clipboard.SetText(prompt); }
            catch (System.Runtime.InteropServices.ExternalException) { Toast("剪贴板正被占用，再试一次", true); return; }
            _waitWeb = (kind, agent.Name, role);
            if (agent.Assistant?.Url is { } url) _hub.Launch(new Item { Id = agent.Id, Name = agent.Name, Type = ItemTypes.Url, Target = url });
            Render();
            return;
        }
        if (!CheckKey(agent)) return;
        _busy = new CancellationTokenSource();
        _busyText = doing;
        Render();
        try
        {
            var answer = await W.AskAsync(agent, prompt, LoadKey, _busy.Token);
            await Handle(kind, answer, agent.Name, role);
        }
        catch (OperationCanceledException) { Toast("已停止"); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or IOException) { Toast($"{agent.Name}：{ex.Message}", true); }
        finally
        {
            _busy?.Dispose();
            _busy = null;
            _busyText = null;
            if (IsLoaded) Render();
        }
    }

    private Func<string, Task>? _styleHandler;

    private Task Handle(string kind, string answer, string who, int role)
    {
        var id = _docId;
        switch (kind)
        {
            case "understand":
            {
                var (u, qs) = WritingPrompts.ParseUnderstanding(answer);
                var d = W.SubmitUnderstanding(id!, u, qs);
                Toast(d.Questions.Any(q => q.Answer is null) ? "它复述好了，还有几个问题想问你" : "它复述好了，看看对不对");
                break;
            }
            case "draft":
                W.SetDraft(id!, WritingPrompts.CleanDraft(answer), byAi: true, "AI 起稿之前");
                Toast("草稿好了，直接改就行。满意了就请人审稿");
                break;
            case "review":
            {
                var d = W.AddComments(id!, $"{who} · {WritingPrompts.RoleAt(role).Name}", WritingPrompts.ParseComments(answer));
                Toast($"{who} 提了意见，现在有 {d.PendingComments} 条等你决定");
                break;
            }
            case "revise":
            {
                var before = Doc?.Draft ?? "";
                var ids = _reviseIds;
                var after = W.ApplyRevision(id!, WritingPrompts.CleanDraft(answer), ids);
                ShowDiff(before, after.Draft, $"按 {ids.Count} 条意见改的", true);
                break;
            }
            case "style":
                return _styleHandler?.Invoke(answer) ?? Task.CompletedTask;
        }
        return Task.CompletedTask;
    }

    private void PasteWebAnswer()
    {
        if (_waitWeb is not { } w) return;
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.ExternalException) { Toast("剪贴板正被占用，再试一次", true); return; }
        if (string.IsNullOrWhiteSpace(text)) { Toast("剪贴板里没有文字，先复制它的回答", true); return; }
        if (text.ReplaceLineEndings("\n").Trim() == _copiedPrompt.ReplaceLineEndings("\n").Trim()) { Toast("剪贴板里还是提示词，先复制它的回答", true); return; }
        try
        {
            _waitWeb = null;
            Handle(w.Kind, text, w.Who, w.Role);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            _waitWeb = w; // 粘错了可以再粘一次
            Toast(ex.Message, true);
        }
        if (_waitWeb is null && _webQueue.Count > 0)
        {
            var (agent, role) = _webQueue.Dequeue();
            if (Doc is { } d) { _ = Run("review", agent, WritingPrompts.Review(d, W.Style(), role), "", role); return; }
        }
        Render();
    }

    private async Task RunUnderstand()
    {
        if (Doc is not { } d) return;
        if (string.IsNullOrWhiteSpace(d.Purpose)) { Toast("先在左边写清楚这一段要解决什么问题", true); return; }
        var writer = Writer();
        await Run("understand", writer, WritingPrompts.Understand(d, W.Style()), $"{writer.Name} 正在复述和想问题…");
    }

    private async Task RunDraft()
    {
        SaveDraftBox();
        if (Doc is not { } d) return;
        var writer = Writer();
        await Run("draft", writer, WritingPrompts.Draft(d, W.Style()), $"{writer.Name} 正在起稿…");
    }

    private async Task RunReview()
    {
        SaveDraftBox();
        if (Doc is not { } d) return;
        if (d.Draft.Length == 0) { Toast("还没有正文", true); return; }
        var chosen = _hub.Config.Settings.Writing.Reviewers.ToHashSet();
        var order = W.Agents().Where(a => chosen.Contains(a.Id)).OrderBy(a => a.Automatic ? 0 : 1).ToList();
        if (order.Count == 0) { Toast("先勾上至少一个审稿人", true); return; }
        var auto = order.Where(a => a.Automatic && CheckKey(a)).ToList();
        try { d = W.StartReviewRound(d.Id); }
        catch (InvalidOperationException ex) { Toast(ex.Message, true); return; }
        var style = W.Style();
        _webQueue.Clear();
        for (var i = 0; i < order.Count; i++) if (!order[i].Automatic) _webQueue.Enqueue((order[i], i));

        if (auto.Count > 0)
        {
            _busy = new CancellationTokenSource();
            _busyText = $"{string.Join("、", auto.Select(a => a.Name))} 正在审稿…";
            Render();
            var token = _busy.Token;
            var doc = d;
            var jobs = auto.Select(async a =>
            {
                var role = order.IndexOf(a);
                try
                {
                    var answer = await W.AskAsync(a, WritingPrompts.Review(doc, style, role), LoadKey, token);
                    var comments = WritingPrompts.ParseComments(answer);
                    if (comments.Count == 0) return $"{a.Name} 觉得没有要改的";
                    W.AddComments(doc.Id, $"{a.Name} · {WritingPrompts.RoleAt(role).Name}", comments);
                    return null;
                }
                catch (OperationCanceledException) { return null; }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException or IOException) { return $"{a.Name}：{ex.Message}"; }
            }).ToList();
            var problems = (await Task.WhenAll(jobs)).OfType<string>().ToList();
            _busy.Dispose();
            _busy = null;
            _busyText = null;
            var after = Doc;
            Toast(problems.Count > 0 ? string.Join("\n", problems) : $"审完了，{after?.PendingComments ?? 0} 条意见等你决定", problems.Count > 0);
        }
        if (_webQueue.Count > 0 && Doc is { } now)
        {
            var (agent, role) = _webQueue.Dequeue();
            await Run("review", agent, WritingPrompts.Review(now, style, role), "", role);
            return;
        }
        if (IsLoaded) Render();
    }

    private List<string> _reviseIds = [];

    private async Task RunRevise()
    {
        SaveDraftBox();
        if (Doc is not { } d) return;
        var apply = WritingDesk.ToApply(d);
        if (apply.Count == 0) { Toast("没有采纳了、还没改的意见", true); return; }
        _reviseIds = apply.Select(c => c.Id).ToList();
        var writer = Writer();
        await Run("revise", writer, WritingPrompts.Revise(d, W.Style(), apply), $"{writer.Name} 正在按 {apply.Count} 条意见修改…");
    }

    // ---------- 对比 ----------

    private void ShowDiff(string before, string after, string what, bool fresh)
    {
        var flow = new FlowDocument { PagePadding = new Thickness(4), FontFamily = Palette.Ui, FontSize = 14.5, LineHeight = 25 };
        var p = new Paragraph();
        var changed = 0;
        foreach (var (kind, text) in WritingPrompts.Diff(before, after))
        {
            var run = new Run(text);
            if (kind == WritingPrompts.DiffKind.Added) { run.Background = Palette.Brush("#33C96442"); run.Foreground = Palette.Ink; changed++; }
            else if (kind == WritingPrompts.DiffKind.Removed) { run.TextDecorations = TextDecorations.Strikethrough; run.Foreground = Palette.Danger; changed++; }
            if (text.Contains('\n'))
            {
                var parts = text.Split('\n');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) { flow.Blocks.Add(p); p = new Paragraph(); }
                    var r = new Run(parts[i]) { Background = run.Background, Foreground = run.Foreground, TextDecorations = run.TextDecorations };
                    p.Inlines.Add(r);
                }
            }
            else p.Inlines.Add(run);
        }
        flow.Blocks.Add(p);
        var viewer = new FlowDocumentScrollViewer { Document = flow, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = Math.Max(260, ActualHeight - 300) };
        var footer = new DockPanel { LastChildFill = false };
        if (fresh)
        {
            footer.Children.Add(Ui.Button("PrimaryButton", "保留", () => { CloseOverlay(); Render(); }).Dock(Dock.Right));
            footer.Children.Add(Ui.Button("PaperButton", "退回改之前", () => Try(() => { W.UndoDraft(_docId!); CloseOverlay(); Toast("已退回改之前的版本"); Render(); })).Margin(0, 0, 8).Dock(Dock.Right));
        }
        else footer.Children.Add(Ui.Button("PaperButton", "关闭", CloseOverlay).Dock(Dock.Right));
        footer.Children.Add(Ui.Text(changed == 0 ? "两版一样" : "红色删掉线是删掉的，陶土色底是新加的", 12, Palette.Caption).Dock(Dock.Left));
        ShowOverlay(fresh ? $"改好了：{what}" : $"和上一版对比（{what}）", viewer, footer, 760);
    }

    // ---------- 风格卡 ----------

    private void ShowStyle()
    {
        var body = new StackPanel();
        var card = W.Style();
        body.Children.Add(Wrap("你认可的写法。起稿、审稿、修改时都会带上，让 AI 写得越来越像你。不是越多越好：用不上的、和别的重复的，删掉。", 12.5, Palette.Caption).Margin(0, 0, 0, 12));
        var stale = W.StaleRules();
        if (stale.Count > 0)
        {
            var review = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            review.Children.Add(Ui.Text($"复盘：这 {stale.Count} 条 {WritingDesk.StaleDays} 天没确认过，还要吗？", 13, Palette.Accent, bold: true).Margin(0, 0, 0, 6));
            foreach (var r in stale)
            {
                var id = r.Id;
                review.Children.Add(new DockPanel
                {
                    Margin = new Thickness(0, 0, 0, 4),
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Children = { Small("还要", () => { W.KeepRule(id); ShowStyle(); }), Small("删掉", () => { W.RemoveRule(id); ShowStyle(); }) } }.Dock(Dock.Right),
                        Wrap(r.Text, 13, Palette.Ink),
                    },
                });
            }
            body.Children.Add(new Border { Background = Palette.Active, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 8), Margin = new Thickness(0, 0, 0, 12), Child = review });
        }
        if (card.Rules.Count == 0) body.Children.Add(Wrap("还没有。可以自己加，也可以在审稿意见上点“存进风格卡”，或者让 AI 从写得好的论文里总结。", 13, Palette.Caption).Margin(0, 0, 0, 10));
        foreach (var r in card.Rules)
        {
            var id = r.Id;
            var text = Ui.Input("PaperInput", "", r.Text);
            text.TextWrapping = TextWrapping.Wrap;
            text.LostKeyboardFocus += (_, _) => { if (text.Text.Trim() != r.Text && text.Text.Trim().Length > 0) W.EditRule(id, text.Text); };
            var source = r.Source switch { "review" => "来自审稿", "reference" => "来自参考论文", _ => "" };
            var del = Ui.IconButton("GhostButton", Icons.Close, 28, 13, "删掉这条", () => { W.RemoveRule(id); ShowStyle(); });
            body.Children.Add(new DockPanel
            {
                Margin = new Thickness(0, 0, 0, 6),
                Children = { del.Margin(6).Dock(Dock.Right), Ui.Text(source, 11.5, Palette.Caption).Margin(8, 0, 0).Dock(Dock.Right), text },
            });
        }
        var add = Ui.Input("PaperInput", "加一条，比如：每段第一句就是这段的结论");
        void Add()
        {
            if (add.Text.Trim().Length == 0) return;
            W.AddRules([add.Text]);
            ShowStyle();
        }
        add.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Add(); } };
        body.Children.Add(new DockPanel { Margin = new Thickness(0, 4, 0, 16), Children = { Ui.Button("PaperButton", "添加", Add).Margin(8).Dock(Dock.Right), add } });

        body.Children.Add(Ui.Text("从写得好的论文里学", 13, Palette.Ink, bold: true).Margin(0, 0, 0, 4));
        body.Children.Add(Wrap("看到读起来特别舒服的段落，粘贴进来，让 AI 总结它的写法，你挑认可的存进来。", 12, Palette.Caption).Margin(0, 0, 0, 6));
        var reference = Area("粘贴一段你觉得写得好的文字", null, 110, allowPaste: true);
        body.Children.Add(reference);
        var writer = Writer();
        var learn = Ui.Button("PaperButton", $"让 {writer.Name} 总结写法", () =>
        {
            if (reference.Text.Trim().Length < 40) { Toast("参考段落太短了，多贴一些", true); return; }
            _styleHandler = answer =>
            {
                var rules = WritingPrompts.ParseRules(answer);
                if (rules.Count == 0) throw new FormatException("它没有总结出写法");
                PickRules(rules);
                return Task.CompletedTask;
            };
            CloseOverlay();
            _ = Run("style", writer, WritingPrompts.LearnStyle(reference.Text, W.Style()), $"{writer.Name} 正在总结写法…");
        });
        learn.IsEnabled = !Busy;
        body.Children.Add(learn.Margin(0, 8).Left());
        ShowOverlay("写作风格卡", new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(300, ActualHeight - 220), Focusable = false },
            new DockPanel { LastChildFill = false, Children = { Ui.Button("PrimaryButton", "好了", () => { CloseOverlay(); Render(); }).Dock(Dock.Right) } }, 620);
    }

    private void PickRules(List<string> rules)
    {
        var body = new StackPanel();
        body.Children.Add(Wrap("勾上你认可的，可以先改一改再存。", 12.5, Palette.Caption).Margin(0, 0, 0, 10));
        var rows = new List<(CheckBox Check, TextBox Text)>();
        foreach (var r in rules)
        {
            var check = new CheckBox { Style = Ui.Style("PaperCheck"), IsChecked = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 8, 0) };
            var text = Ui.Input("PaperInput", "", r);
            text.TextWrapping = TextWrapping.Wrap;
            rows.Add((check, text));
            body.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { check.Dock(Dock.Left), text } });
        }
        ShowOverlay("它总结的写法", body, new DockPanel
        {
            LastChildFill = false,
            Children =
            {
                Ui.Button("PrimaryButton", "存进风格卡", () =>
                {
                    W.AddRules(rows.Where(r => r.Check.IsChecked == true).Select(r => r.Text.Text), "reference");
                    CloseOverlay();
                    Toast("存好了，以后起稿、审稿都会带上");
                }).Dock(Dock.Right),
                Ui.Button("PaperButton", "都不要", CloseOverlay).Margin(0, 0, 8).Dock(Dock.Right),
            },
        }, 600);
    }

    private void AddRuleFrom(ReviewComment c)
    {
        var text = Ui.Input("PaperInput", "写成一条以后都适用的写法", c.Suggestion ?? c.Problem);
        text.TextWrapping = TextWrapping.Wrap;
        text.MinHeight = 60;
        ShowOverlay("存进风格卡", new StackPanel
        {
            Children =
            {
                Wrap("把这条意见改写成一条以后都适用的写法，比如“术语第一次出现时先解释”。", 12.5, Palette.Caption).Margin(0, 0, 0, 10),
                text,
            },
        }, new DockPanel
        {
            LastChildFill = false,
            Children =
            {
                Ui.Button("PrimaryButton", "存进去", () =>
                {
                    if (text.Text.Trim().Length == 0) return;
                    W.AddRules([text.Text], "review");
                    CloseOverlay();
                    Toast("存进风格卡了");
                }).Dock(Dock.Right),
                Ui.Button("PaperButton", "算了", CloseOverlay).Margin(0, 0, 8).Dock(Dock.Right),
            },
        }, 520);
        text.Focus();
        text.SelectAll();
    }

    // ---------- 设置、新建、改名 ----------

    private void ShowSettings()
    {
        var s = _hub.Config.Settings.Writing;
        var folder = Ui.Input("PaperInput", W.Folder, s.Folder ?? "");
        var browse = Ui.Button("PaperButton", "浏览", () =>
        {
            var d = new OpenFolderDialog { Title = "Markdown 文稿放在哪个文件夹" };
            if (d.ShowDialog(this) == true) folder.Text = d.FolderName;
        }).Margin(8);
        var minutes = s.BreakMinutes;
        var breaks = Ui.Chips("PaperChip", new[] { (0, "不提醒"), (30, "30 分钟"), (45, "45 分钟"), (60, "1 小时"), (90, "1.5 小时") }, minutes, v => minutes = v);
        ShowOverlay("写作台设置", new StackPanel
        {
            Children =
            {
                Ui.Field("Markdown 文稿放在哪", new StackPanel
                {
                    Children =
                    {
                        new DockPanel { Children = { browse.Dock(Dock.Right), folder } },
                        Wrap("可以选你 Obsidian 库里的一个文件夹。在 Obsidian 里改了，回到写作台会用改过的版本。空着就是“文档\\写作台”。", 11.5, Palette.Caption).Margin(0, 6),
                    },
                }),
                Ui.Field("连续写多久提醒停一下", new StackPanel
                {
                    Children =
                    {
                        breaks,
                        Wrap("到点会请你站起来走一走，再用一句话写下现在写到哪、为什么这样写。", 11.5, Palette.Caption).Margin(0, 6),
                    },
                }),
            },
        }, new DockPanel
        {
            LastChildFill = false,
            Children =
            {
                Ui.Button("PrimaryButton", "保存", () =>
                {
                    Save(x => { x.Writing.Folder = string.IsNullOrWhiteSpace(folder.Text) ? null : folder.Text.Trim(); x.Writing.BreakMinutes = minutes; });
                    CloseOverlay();
                    Toast("保存好了。之后改过的文稿会写到新文件夹");
                }).Dock(Dock.Right),
                Ui.Button("PaperButton", "取消", CloseOverlay).Margin(0, 0, 8).Dock(Dock.Right),
            },
        }, 560);
    }

    private void NewDoc()
    {
        var title = Ui.Input("PaperInput", "比如：第一章 背景 第二部分");
        var plan = new CheckBox { Style = Ui.Style("PaperCheck"), Content = "放进今天的计划（便利贴上能看到）", IsChecked = true };
        void Create()
        {
            if (title.Text.Trim().Length == 0) { title.Focus(); return; }
            SaveDraftBox();
            var d = W.Create(title.Text, null, plan.IsChecked == true);
            CloseOverlay();
            _docId = d.Id;
            _tab = TabUnderstand;
            Render();
        }
        title.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Create(); } };
        ShowOverlay("新建文稿", new StackPanel { Children = { Ui.Field("标题", title), plan } }, new DockPanel
        {
            LastChildFill = false,
            Children = { Ui.Button("PrimaryButton", "新建", Create).Dock(Dock.Right), Ui.Button("PaperButton", "取消", CloseOverlay).Margin(0, 0, 8).Dock(Dock.Right) },
        }, 460);
        title.Focus();
    }

    private void Rename(string id)
    {
        if (W.Get(id) is not { } d) return;
        var title = Ui.Input("PaperInput", "标题", d.Title);
        void Done()
        {
            Try(() => { W.Rename(id, title.Text); CloseOverlay(); Render(); });
        }
        title.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Done(); } };
        ShowOverlay("改标题", Ui.Field("标题", title), new DockPanel
        {
            LastChildFill = false,
            Children = { Ui.Button("PrimaryButton", "保存", Done).Dock(Dock.Right), Ui.Button("PaperButton", "取消", CloseOverlay).Margin(0, 0, 8).Dock(Dock.Right) },
        }, 460);
        title.Focus();
        title.SelectAll();
    }

    /// <summary>一键缩成悬浮球：存好正文，窗口藏起来（不关），点球再展开。</summary>
    private void ShrinkToBall()
    {
        SaveDraftBox();
        CloseOverlay();
        Hide();
        _app.ShrinkToBall("writing");
    }

    // ---------- 停一下 ----------

    private void CountFocus()
    {
        var limit = _hub.Config.Settings.Writing.BreakMinutes;
        if (DateTime.Now - _lastInput > TimeSpan.FromMinutes(15)) { _activeMinutes = 0; return; } // 已经离开过一阵，算休息过了
        if (!IsActive || _docId is null || DateTime.Now - _lastInput > TimeSpan.FromMinutes(3)) return;
        _activeMinutes++;
        if (limit > 0 && _activeMinutes >= limit && _overlay.Visibility != Visibility.Visible) ShowBreak();
    }

    private void ShowBreak()
    {
        SaveDraftBox();
        var note = Area("比如：写到第二点，打算先讲代价再讲方案，因为读者还不知道内存墙", null, 70, allowPaste: false);
        void Back()
        {
            if (_docId is null) { CloseOverlay(); return; }
            if (note.Text.Trim().Length < 4) { Toast("写一句话再继续，自己打字", true); note.Focus(); return; }
            Try(() => { W.AddBreak(_docId, note.Text); _activeMinutes = 0; CloseOverlay(); Render(); });
        }
        ShowOverlay("停一下", new StackPanel
        {
            Children =
            {
                Wrap($"你已经连续写了 {_activeMinutes} 分钟。站起来走一走，喝口水，让脑子重启一下。", 14, Palette.Ink).Margin(0, 0, 0, 8),
                Wrap("回来以后用一句话写下：现在写到哪了？为什么这样写？如果要给别人汇报进展，你会怎么说？", 13, Palette.InkDim).Margin(0, 0, 0, 12),
                note,
            },
        }, new DockPanel
        {
            LastChildFill = false,
            Children =
            {
                Ui.Button("PrimaryButton", "写好了，继续", Back).Dock(Dock.Right),
                Ui.Button("PaperButton", "现在不方便，10 分钟后再提醒", () => { _activeMinutes = Math.Max(0, _hub.Config.Settings.Writing.BreakMinutes - 10); CloseOverlay(); }).Margin(0, 0, 8).Dock(Dock.Right),
            },
        }, 540, "break");
        note.Focus();
    }

    // ---------- 存正文、看外面的改动 ----------

    private void SaveDraftBox()
    {
        _draftSave.Stop();
        if (_draftBox is null || _draftDocId is null || _draftBox.IsReadOnly || !_draftDirty) return;
        _draftDirty = false;
        if (W.Get(_draftDocId) is not { } d || d.Draft == _draftBox.Text.Trim()) return;
        try
        {
            var after = W.SetDraft(d.Id, _draftBox.Text, byAi: false);
            if (d.Id == _docId) _shownUpdated = after.Updated;
        }
        catch (InvalidOperationException ex) { Toast(ex.Message, true); }
    }

    private void CheckOutside()
    {
        if (_docId is null || Busy || _overlay.Visibility == Visibility.Visible) return;
        if (_draftDirty) return; // 正在打字，等存完再看
        var pulled = W.PullFromFile(_docId);
        if (Doc is { } d && (pulled || d.Updated != _shownUpdated))
        {
            if (FocusManager.GetFocusedElement(this) is TextBox { IsKeyboardFocusWithin: true } t && !ReferenceEquals(t, _draftBox)) return; // 在填别的框，等会儿再刷
            var caret = _draftBox?.CaretIndex ?? 0;
            Render();
            if (_draftBox is not null) _draftBox.CaretIndex = Math.Min(caret, _draftBox.Text.Length);
            if (pulled) Toast("用了你在外面改过的 Markdown，原来的存了一个版本");
        }
        else if (_shownUpdated == default) RenderList();
    }

    // ---------- 小工具 ----------

    private void Save(Action<LauncherSettings> change)
    {
        try { _hub.UpdateConfig(c => change(c.Settings)); }
        catch (Exception ex) when (ex is IOException or ConfigException or UnauthorizedAccessException) { Toast("设置没存上：" + ex.Message, true); }
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException) { Toast(ex.Message, true); }
    }

    private void Toast(string message, bool error = false)
    {
        _toastText.Text = message;
        _toastText.Foreground = error ? Palette.LateOnDark : Palette.OnDark;
        _toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 6 : 4);
        _toastTimer.Start();
    }

    private void ShowOverlay(string title, UIElement body, UIElement? footer, double width, string? tag = null)
    {
        var panel = new DockPanel();
        panel.Children.Add(new TextBlock { Text = title, FontFamily = Palette.Serif, FontSize = 18, Foreground = Palette.Ink, Margin = new Thickness(0, 0, 0, 14) }.Dock(Dock.Top));
        if (footer is not null) panel.Children.Add(new Border { Margin = new Thickness(0, 16, 0, 0), Child = footer }.Dock(Dock.Bottom));
        panel.Children.Add(body);
        _overlay.Children.Clear();
        _overlay.Tag = tag;
        _overlay.Children.Add(new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(24, 20, 24, 20), Width = Math.Min(width, Math.Max(360, ActualWidth - 60)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = panel,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.18 },
        });
        _overlay.Visibility = Visibility.Visible;
    }

    private void CloseOverlay()
    {
        _overlay.Visibility = Visibility.Collapsed;
        _overlay.Children.Clear();
        _overlay.Tag = null;
    }

    private static Border Card(UIElement child) => new()
    {
        Background = Brushes.White, BorderBrush = Palette.GlassEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Padding = new Thickness(18, 14, 18, 14), Child = child,
    };

    private static Border Note(string text) => new()
    {
        Background = Palette.Active, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 8),
        Child = Wrap(text, 12.5, Palette.Accent),
    };

    private static TextBlock Wrap(string text, double size, Brush color)
    {
        var t = Ui.Text(text, size, color);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.LineHeight = size * 1.55;
        return t;
    }

    private static TextBox Selectable(string text, double size)
    {
        var t = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontSize = size, Foreground = Palette.Ink, Padding = default,
        };
        TextBlock.SetLineHeight(t, size * 1.6);
        return t;
    }

    private TextBox Area(string hint, string? text, double height, bool allowPaste)
    {
        var b = Ui.Input("PaperInput", hint, text ?? "");
        b.MinHeight = height;
        b.AcceptsReturn = true;
        b.TextWrapping = TextWrapping.Wrap;
        b.VerticalContentAlignment = VerticalAlignment.Top;
        b.Padding = new Thickness(8, 7, 8, 7);
        b.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        if (!allowPaste)
        {
            DataObject.AddPastingHandler(b, (_, e) =>
            {
                e.CancelCommand();
                Toast("这一项要自己打字，不能粘贴：自己写出来，才能确认是你想清楚的");
            });
            b.AllowDrop = false;
            b.PreviewDragOver += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
            b.PreviewDrop += (_, e) => e.Handled = true;
        }
        return b;
    }

    private static Button Small(string text, Action click)
    {
        var b = Ui.Button("GhostButton", text, click);
        b.Padding = new Thickness(6, 2, 6, 2);
        b.Foreground = Palette.Accent;
        return b;
    }

    private const double TitleHeight = 40;
    private static readonly FontFamily CaptionGlyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Brush CloseHover = Palette.Brush("#C42B1C"), CaptionHover = Palette.Brush("#14000000");
    private Button? _maxButton;

    /// <summary>标题栏：左边和左栏同色，写着“写作台”和新建；右边是最小化、最大化、关闭。整条能拖，双击最大化。</summary>
    private FrameworkElement TitleBar()
    {
        var bar = new DockPanel { Height = TitleHeight };
        var left = new DockPanel { Width = 236, Background = Palette.Nav };
        var plus = Ui.IconButton("GhostButton", Icons.Plus, 28, 15, "新建文稿", () => NewDoc());
        plus.Margin = new Thickness(0, 0, 10, 0);
        plus.VerticalAlignment = VerticalAlignment.Center;
        WindowChrome.SetIsHitTestVisibleInChrome(plus, true);
        left.Children.Add(plus.Dock(Dock.Right));
        var mark = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(Icons.Spark), Fill = Palette.Accent, Stretch = Stretch.Uniform, Width = 15, Height = 15,
            Margin = new Thickness(16, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        left.Children.Add(mark.Dock(Dock.Left));
        left.Children.Add(new TextBlock { Text = "写作台", FontFamily = Palette.Serif, FontSize = 16, Foreground = Palette.Ink, VerticalAlignment = VerticalAlignment.Center });
        bar.Children.Add(left.Dock(Dock.Left));
        bar.Children.Add(new Border { Width = 1, Background = Palette.Line }.Dock(Dock.Left));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(CaptionButton("\uE921", "最小化", () => WindowState = WindowState.Minimized, CaptionHover));
        _maxButton = CaptionButton("\uE922", "最大化", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, CaptionHover);
        buttons.Children.Add(_maxButton);
        buttons.Children.Add(CaptionButton("\uE8BB", "关闭", Close, CloseHover, white: true));
        bar.Children.Add(buttons.Dock(Dock.Right));
        bar.Children.Add(new Border()); // 中间空着，拖动用
        return bar;
    }

    private void RefreshMaxButton()
    {
        if (_maxButton is null) return;
        var max = WindowState == WindowState.Maximized;
        _maxButton.Content = max ? "\uE923" : "\uE922";
        _maxButton.ToolTip = max ? "还原" : "最大化";
    }

    private static Button CaptionButton(string glyph, string tip, Action click, Brush hover, bool white = false)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var b = new Button
        {
            Content = glyph, FontFamily = CaptionGlyphs, FontSize = 10, Width = 46, Height = TitleHeight, ToolTip = tip, Foreground = Palette.Ink,
            Background = Brushes.Transparent, BorderThickness = default, Focusable = false, Template = new ControlTemplate(typeof(Button)) { VisualTree = border },
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        b.MouseEnter += (_, _) => { b.Background = hover; if (white) b.Foreground = Brushes.White; };
        b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; b.Foreground = Palette.Ink; };
        b.Click += (_, _) => click();
        return b;
    }

    private Button SideButton(string icon, string text, Action click)
    {
        var b = Ui.Button("GhostButton", new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Icons.Draw(icon, 15, Palette.InkDim).Margin(0, 0, 8), Ui.Text(text, 13, Palette.Ink) },
        }, click);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.Padding = new Thickness(10, 7, 10, 7);
        b.Margin = new Thickness(0, 0, 0, 2);
        return b;
    }

    private static void Menu(UIElement target, IEnumerable<(string Text, Action Run)> items)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        foreach (var (text, run) in items) menu.Items.Add(Ui.MenuItem(text, run));
        menu.IsOpen = true;
    }

    private void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !(File.Exists(path) || Directory.Exists(path))) { Toast("文件还不在，写点正文就会生成", true); return; }
        Start(path, null);
    }

    private void Start(string file, string? args)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, Arguments = args ?? "" })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Toast("打不开：" + ex.Message, true); }
    }

    private static int CountChars(string text) => text.Count(c => !char.IsWhiteSpace(c));
}

internal static class WritingUiExtensions
{
    public static T Left<T>(this T e) where T : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Left; return e; }
}
