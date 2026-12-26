using System.Globalization;

namespace Launcher.Core.Services;

/// <summary>
/// 搜索框里的算式：加减乘除、乘方、括号、百分号（80% = 0.8）。
/// 用 = 开头时一定按算式算；不带 = 时要有 + * / ^ % 或括号才算，免得把 2026-12-25 这种日期当成减法。
/// </summary>
public static class Calculator
{
    public static bool LooksLikeMath(string text)
    {
        var t = Normalize(text);
        if (t.StartsWith('=')) return t.Length > 1;
        return t.Any(char.IsAsciiDigit) && t.IndexOfAny(['+', '*', '/', '^', '%', '(']) >= 0 &&
               t.All(c => char.IsAsciiDigit(c) || "+-*/^%(). ".Contains(c));
    }

    public static bool TryEvaluate(string text, out double value)
    {
        value = 0;
        var t = Normalize(text).TrimStart('=').Replace(" ", "");
        if (t.Length == 0 || t.Length > 200) return false;
        try
        {
            var p = new Parser(t);
            value = p.Expression();
            return p.AtEnd && double.IsFinite(value);
        }
        catch (FormatException) { return false; }
    }

    /// <summary>最多 10 位小数，去掉末尾的 0；很大或很小的数用科学计数法。</summary>
    public static string Format(double value)
    {
        if (value == 0) return "0";
        var abs = Math.Abs(value);
        if (abs >= 1e15 || abs < 1e-9) return value.ToString("G12", CultureInfo.InvariantCulture);
        return Math.Round(value, 10).ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static string Normalize(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text.Trim())
            sb.Append(c switch
            {
                '×' or 'x' or 'X' or '＊' => '*',
                '÷' or '／' => '/',
                '＋' => '+',
                '－' or '−' => '-',
                '（' => '(',
                '）' => ')',
                '＝' => '=',
                '％' => '%',
                '。' => '.',
                >= '０' and <= '９' => (char)('0' + c - '０'),
                _ => c,
            });
        return sb.ToString().Replace("**", "^");
    }

    private sealed class Parser(string s)
    {
        private int _i;
        private int _depth;
        public bool AtEnd => _i == s.Length;

        // 加减 > 乘除 > 乘方（右结合）> 正负号 > 百分号 > 数字和括号
        public double Expression()
        {
            var v = Term();
            while (_i < s.Length && s[_i] is '+' or '-')
                v = s[_i++] == '+' ? v + Term() : v - Term();
            return v;
        }

        private double Term()
        {
            var v = Power();
            while (_i < s.Length && s[_i] is '*' or '/')
            {
                var op = s[_i++];
                var r = Power();
                if (op == '/' && r == 0) throw new FormatException("除以 0");
                v = op == '*' ? v * r : v / r;
            }
            return v;
        }

        private double Power()
        {
            var b = Unary();
            if (_i < s.Length && s[_i] == '^') { _i++; return Math.Pow(b, Power()); }
            return b;
        }

        private double Unary()
        {
            if (_i < s.Length && s[_i] == '-') { _i++; return -Unary(); }
            if (_i < s.Length && s[_i] == '+') { _i++; return Unary(); }
            var v = Primary();
            while (_i < s.Length && s[_i] == '%') { _i++; v /= 100; }
            return v;
        }

        private double Primary()
        {
            if (_i < s.Length && s[_i] == '(')
            {
                if (++_depth > 30) throw new FormatException("括号太多");
                _i++;
                var v = Expression();
                if (_i >= s.Length || s[_i] != ')') throw new FormatException("少了右括号");
                _i++;
                _depth--;
                return v;
            }
            var start = _i;
            while (_i < s.Length && (char.IsAsciiDigit(s[_i]) || s[_i] == '.')) _i++;
            if (start == _i || !double.TryParse(s.AsSpan(start, _i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                throw new FormatException("不是数字");
            return n;
        }
    }
}
