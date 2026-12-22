namespace Launcher.Core.Services;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,      // 和 Win32 MOD_ALT 等值
    Control = 0x2,  // MOD_CONTROL
    Shift = 0x4,    // MOD_SHIFT
    Win = 0x8,      // MOD_WIN
}

/// <summary>解析后的热键。Key 用 WPF Key 枚举的名字（A、D1、F5、Space……）。</summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, string Key)
{
    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(Key.StartsWith('D') && Key.Length == 2 && char.IsDigit(Key[1]) ? Key[1..] : Key);
        return string.Join('+', parts);
    }
}

/// <summary>把 "Alt+Q"、"Ctrl+Alt+C"、"Win+Shift+1" 这样的字符串解析成热键。</summary>
public static class HotkeyParser
{
    public static bool TryParse(string? text, out HotkeyGesture? gesture, out string? error)
    {
        gesture = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "热键是空的"; return false; }

        var mods = HotkeyModifiers.None;
        string? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "ctrl" or "control": mods |= HotkeyModifiers.Control; continue;
                case "shift": mods |= HotkeyModifiers.Shift; continue;
                case "win" or "windows" or "meta": mods |= HotkeyModifiers.Win; continue;
            }
            if (key is not null) { error = $"“{text}” 里有不止一个普通键"; return false; }
            key = NormalizeKey(raw);
            if (key is null) { error = $"不认识的键：{raw}"; return false; }
        }

        if (key is null) { error = $"“{text}” 缺少普通键"; return false; }
        if (mods == HotkeyModifiers.None && !(key.StartsWith('F') && key.Length > 1 && char.IsDigit(key[1])))
        {
            error = $"“{text}” 至少要带一个 Ctrl/Alt/Shift/Win（F1-F24 除外）";
            return false;
        }

        gesture = new HotkeyGesture(mods, key);
        return true;
    }

    private static string? NormalizeKey(string raw)
    {
        if (raw.Length == 1)
        {
            var c = char.ToUpperInvariant(raw[0]);
            if (c is >= 'A' and <= 'Z') return c.ToString();
            if (c is >= '0' and <= '9') return "D" + c;
            return c switch
            {
                '`' => "OemTilde",
                '-' => "OemMinus",
                '=' => "OemPlus",
                ',' => "OemComma",
                '.' => "OemPeriod",
                '/' => "OemQuestion",
                ';' => "OemSemicolon",
                _ => null,
            };
        }

        var lower = raw.ToLowerInvariant();
        if (lower[0] == 'f' && int.TryParse(lower[1..], out var f) && f is >= 1 and <= 24) return "F" + f;
        return lower switch
        {
            "space" => "Space",
            "enter" or "return" => "Return",
            "tab" => "Tab",
            "esc" or "escape" => "Escape",
            "backquote" or "tilde" => "OemTilde",
            "home" => "Home",
            "end" => "End",
            "insert" or "ins" => "Insert",
            "delete" or "del" => "Delete",
            "pageup" => "PageUp",
            "pagedown" => "PageDown",
            "up" => "Up",
            "down" => "Down",
            "left" => "Left",
            "right" => "Right",
            _ => null,
        };
    }
}
