using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using Launcher.App.Interop;
using Launcher.App.ViewModels;
using Launcher.Core.Models;
using Launcher.Core.Services;
using Forms = System.Windows.Forms;

namespace Launcher.App.Views;

/// <summary>Alt+Q 呼出的分区面板。窗口常驻，只在显示和隐藏之间切换。</summary>
public partial class MainPanel : Window
{
    private readonly MainViewModel _vm;
    private readonly LaunchService _launcher;
    private bool _allowClose;

    public MainPanel(MainViewModel vm, LaunchService launcher)
    {
        InitializeComponent();
        _vm = vm;
        _launcher = launcher;
        DataContext = vm;

        vm.Items.CollectionChanged += (_, _) => UpdateEmptyHint();
        UpdateEmptyHint();

        // 提前创建窗口句柄，第一次呼出时不用等
        new WindowInteropHelper(this).EnsureHandle();
    }

    public bool IsShown => IsVisible;

    public void Toggle()
    {
        if (IsVisible && IsActive) HidePanel();
        else ShowPanel();
    }

    /// <summary>在鼠标所在的显示器上呼出面板。</summary>
    public void ShowPanel(int? groupIndex = null)
    {
        if (groupIndex is int index) _vm.SelectGroupByIndex(index);

        var hwnd = new WindowInteropHelper(this).Handle;
        var bounds = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;

        if (!IsVisible)
        {
            PanelBorder.Opacity = 0;
            Show();
        }

        // 用物理像素铺满当前显示器，多屏和不同缩放比例下都对得上
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, NativeMethods.SWP_SHOWWINDOW);

        Activate();
        NativeMethods.SetForegroundWindow(hwnd);
        PlayShowAnimation();
        FocusFirstTile();
    }

    public void HidePanel()
    {
        if (!IsVisible) return;
        Hide();
        _vm.ClearStatus();
    }

    /// <summary>退出程序时调用，允许真正关闭窗口。</summary>
    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true; // Alt+F4 只是收起
            HidePanel();
        }
        base.OnClosing(e);
    }

    private void PlayShowAnimation()
    {
        // 呼出动画：150 毫秒淡入加轻微放大
        var duration = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PanelBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        PanelScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, duration) { EasingFunction = ease });
        PanelScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, duration) { EasingFunction = ease });
    }

    private void FocusFirstTile()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (TileList.ItemContainerGenerator.ContainerFromIndex(0) is DependencyObject container &&
                FindChild<Button>(container) is Button button)
            {
                button.Focus();
                return;
            }
            GroupList.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is T nested) return nested;
        }
        return null;
    }

    private void UpdateEmptyHint() =>
        EmptyHint.Visibility = _vm.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void LaunchTile(ItemTileViewModel? tile, bool asAdmin = false)
    {
        if (tile is null) return;
        var result = _launcher.Launch(tile.Model, asAdmin);
        if (result.Ok)
            HidePanel();
        else
            _vm.ShowStatus(result.Message ?? "启动失败", isError: result.Error != "cancelled");
    }

    private static ItemTileViewModel? TileOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as ItemTileViewModel;

    private void Tile_Click(object sender, RoutedEventArgs e) => LaunchTile(TileOf(sender));

    private void Menu_Launch_Click(object sender, RoutedEventArgs e) => LaunchTile(TileOf(sender));

    private void Menu_LaunchAdmin_Click(object sender, RoutedEventArgs e)
    {
        var tile = TileOf(sender);
        if (tile is null) return;
        if (tile.Model.Type != ItemTypes.App)
        {
            _vm.ShowStatus("只有程序类条目能以管理员身份运行。", isError: true);
            return;
        }
        LaunchTile(tile, asAdmin: true);
    }

    private void Menu_OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        var tile = TileOf(sender);
        if (tile is null) return;
        var result = _launcher.OpenLocation(tile.Model);
        if (result.Ok) HidePanel();
        else _vm.ShowStatus(result.Message ?? "打不开所在位置", isError: true);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HidePanel();
            e.Handled = true;
            return;
        }

        // Ctrl+1 到 Ctrl+9 切换分区
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            var index = e.Key switch
            {
                >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
                >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
                _ => -1,
            };
            if (index >= 0)
            {
                _vm.SelectGroupByIndex(index);
                FocusFirstTile();
                e.Handled = true;
            }
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        // 失去焦点自动收起（右键菜单打开时不算）
        if (_vm.Config.Settings.HideOnBlur && IsVisible && !IsAnyContextMenuOpen())
            HidePanel();
    }

    private bool IsAnyContextMenuOpen() =>
        Mouse.Captured is ContextMenu || Mouse.Captured is MenuItem;

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点到面板外面（遮罩上）就收起
        HidePanel();
        e.Handled = true;
    }

    private void Panel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 面板内部的点击不要冒泡到遮罩
        e.Handled = true;
    }
}
