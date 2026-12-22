using System;
using System.Collections.Generic;
using System.Windows.Input;
using System.Windows.Interop;
using Launcher.App.Interop;
using Launcher.Core.Services;

namespace Launcher.App.Hotkeys;

/// <summary>
/// RegisterHotKey 的封装。用一个不可见的消息窗口接收 WM_HOTKEY，
/// 所以面板窗口隐藏时热键照样有效。
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _handlers = new();
    private int _nextId = 0x1000;

    public HotkeyManager()
    {
        var parameters = new HwndSourceParameters("MyLauncher.Hotkeys")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE：只收消息，不显示
            WindowStyle = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    /// <summary>注册热键。失败时返回 false 和原因（最常见的是被别的程序占用了）。</summary>
    public bool Register(string text, Action handler, out string? error)
    {
        if (!HotkeyParser.TryParse(text, out var gesture, out error))
            return false;

        if (!Enum.TryParse<Key>(gesture!.Key, out var key))
        {
            error = $"不认识的键：{gesture.Key}";
            return false;
        }

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var id = _nextId++;
        if (!NativeMethods.RegisterHotKey(_source.Handle, id, (uint)gesture.Modifiers | NativeMethods.MOD_NOREPEAT, vk))
        {
            error = $"{gesture} 注册失败，可能已被其他程序占用";
            return false;
        }

        _handlers[id] = handler;
        error = null;
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _handlers.Keys)
            NativeMethods.UnregisterHotKey(_source.Handle, id);
        _handlers.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && _handlers.TryGetValue(wParam.ToInt32(), out var handler))
        {
            handler();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
