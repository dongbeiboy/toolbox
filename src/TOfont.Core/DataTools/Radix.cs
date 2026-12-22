using System.Text;

namespace TOfont.Core.DataTools;

/// <summary>进制显示格式。</summary>
public enum NumericBase
{
    Binary = 2,
    Octal = 8,
    Decimal = 10,
    Hexadecimal = 16,
}

/// <summary>无符号 64 位整数的进制解析与格式化。</summary>
public static class RadixConverter
{
    /// <summary>解析数值：支持 0x（十六进制）、0b（二进制）、0o（八进制）、0d 前缀，无前缀按十进制；允许下划线和首尾空白。</summary>
    /// <exception cref="FormatException">空输入、非法字符、负数或超出无符号 64 位范围时抛出。</exception>
    public static ulong Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("数值不能为空");

        var original = text.Trim();
        var s = original.Replace("_", "");
        var radix = 10;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { radix = 16; s = s[2..]; }
        else if (s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) { radix = 2; s = s[2..]; }
        else if (s.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) { radix = 8; s = s[2..]; }
        else if (s.StartsWith("0d", StringComparison.OrdinalIgnoreCase)) { radix = 10; s = s[2..]; }

        if (s.Length == 0)
            throw new FormatException($"数值 '{original}' 缺少数字部分");
        if (s[0] == '-')
            throw new FormatException("仅支持无符号 64 位整数，不能输入负数");
        if (s[0] == '+')
        {
            s = s[1..];
            if (s.Length == 0)
                throw new FormatException($"数值 '{original}' 缺少数字部分");
        }

        ulong value = 0;
        foreach (var c in s)
        {
            var digit = DigitValue(c);
            if (digit < 0 || digit >= radix)
                throw new FormatException(
                    $"数值 '{original}' 中的字符 '{c}' 不是合法的{BaseName(radix)}数字");
            if (value > (ulong.MaxValue - (ulong)digit) / (ulong)radix)
                throw new FormatException($"数值 '{original}' 超出无符号 64 位整数范围（最大值 0xFFFFFFFFFFFFFFFF）");
            value = value * (ulong)radix + (ulong)digit;
        }
        return value;
    }

    /// <summary>按键进制格式化数值，可带 0b/0o/0x 前缀。</summary>
    public static string Format(ulong value, NumericBase numericBase, bool withPrefix = false)
    {
        var radix = (int)numericBase;
        if (radix is not (2 or 8 or 10 or 16))
            throw new ArgumentOutOfRangeException(nameof(numericBase), "不支持的进制");
        var digits = ToDigits(value, radix);
        return withPrefix && radix != 10 ? Prefix(radix) + digits : digits;
    }

    /// <summary>格式化为至少 minWidth 位的二进制字符串（MSB 在左，左侧补 0）。</summary>
    public static string ToBinary(ulong value, int minWidth = 1)
    {
        if (minWidth < 1 || minWidth > 64)
            throw new ArgumentOutOfRangeException(nameof(minWidth), "二进制宽度必须在 1~64 位之间");
        var bits = ToDigits(value, 2);
        return bits.Length >= minWidth ? bits : bits.PadLeft(minWidth, '0');
    }

    /// <summary>格式化固定宽度（1~64 位）的十六进制值。</summary>
    public static string FormatFixedHex(ulong value, int widthBits)
    {
        if (widthBits < 1 || widthBits > 64)
            throw new ArgumentOutOfRangeException(nameof(widthBits), "宽度必须在 1~64 位之间");
        var digits = (widthBits + 3) / 4;
        return "0x" + value.ToString("X" + digits);
    }

    /// <summary>把二进制字符串按每 group 位插入空格分组（用于显示）。</summary>
    public static string GroupBinary(string bits, int group = 4)
    {
        if (group < 1) throw new ArgumentOutOfRangeException(nameof(group), "分组位数必须大于 0");
        if (bits.Length <= group) return bits;
        var sb = new StringBuilder(bits.Length + bits.Length / group);
        var first = bits.Length % group;
        if (first == 0) first = group;
        sb.Append(bits, 0, first);
        for (var i = first; i < bits.Length; i += group)
        {
            sb.Append(' ');
            sb.Append(bits, i, Math.Min(group, bits.Length - i));
        }
        return sb.ToString();
    }

    private static string ToDigits(ulong value, int radix)
    {
        if (value == 0) return "0";
        const string alphabet = "0123456789ABCDEF";
        var sb = new StringBuilder(64);
        while (value > 0)
        {
            sb.Append(alphabet[(int)(value % (ulong)radix)]);
            value /= (ulong)radix;
        }
        var chars = sb.ToString().ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }

    private static string Prefix(int radix) => radix switch
    {
        2 => "0b",
        8 => "0o",
        16 => "0x",
        _ => "",
    };

    private static string BaseName(int radix) => radix switch
    {
        2 => "二进制（0/1）",
        8 => "八进制（0-7）",
        10 => "十进制（0-9）",
        16 => "十六进制（0-9/A-F）",
        _ => "该进制",
    };

    private static int DigitValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
}
