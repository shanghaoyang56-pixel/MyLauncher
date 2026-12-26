using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Launcher.App.Interop;

namespace Launcher.App.Services;

/// <summary>
/// 用系统的剪贴板通知（AddClipboardFormatListener）记下复制过的文字，不轮询。
/// 密码管理器会给密码打上“别记录”的标记（KeePass、1Password、Bitwarden 等都这么做），带标记的直接跳过。
/// </summary>
public sealed class ClipboardWatcher : IDisposable
{
    private static readonly uint[] Ignore =
    [
        NativeMethods.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
        NativeMethods.RegisterClipboardFormat("Clipboard Viewer Ignore"),
    ];
    private static readonly uint NoHistory = NativeMethods.RegisterClipboardFormat("CanIncludeInClipboardHistory");

    private readonly HwndSource _source;
    private readonly Action<string> _onText;
    private bool _listening;

    public ClipboardWatcher(Action<string> onText)
    {
        _onText = onText;
        _source = new HwndSource(new HwndSourceParameters("MyLauncher.Clipboard") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    public bool Enabled
    {
        get => _listening;
        set
        {
            if (value == _listening) return;
            _listening = value && NativeMethods.AddClipboardFormatListener(_source.Handle);
            if (!value) NativeMethods.RemoveClipboardFormatListener(_source.Handle);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE && _listening)
        {
            if (!Ignore.Any(f => f != 0 && NativeMethods.IsClipboardFormatAvailable(f)))
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, Read); // 等复制的程序把剪贴板放开
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Read()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (NoHistory != 0 && NativeMethods.IsClipboardFormatAvailable(NoHistory) &&
                    Clipboard.GetData("CanIncludeInClipboardHistory") is System.IO.MemoryStream m && m.Length >= 4 && BitConverter.ToInt32(m.ToArray(), 0) == 0)
                    return; // 复制的程序说了不进历史
                if (!Clipboard.ContainsText()) return;
                _onText(Clipboard.GetText());
                return;
            }
            catch (COMException) { Thread.Sleep(40); } // 别的程序正占着剪贴板
            catch (ExternalException) { Thread.Sleep(40); }
        }
    }

    public void Dispose()
    {
        Enabled = false;
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
