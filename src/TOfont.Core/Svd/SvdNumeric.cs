using System.Globalization;

namespace TOfont.Core.Svd;

/// <summary>
/// SVD 数值/位运算辅助 — 全部使用 ulong 无符号计算，覆盖 8/16/32/64 位寄存器，避免溢出与符号错误。
/// </summary>
public static class SvdNumeric
{
    /// <summary>返回指定位宽的掩码；bits &gt;= 64 返回 ulong.MaxValue，bits &lt;= 0 返回 0。</summary>
    public static ulong MaskForWidth(int bits)
    {
        if (bits <= 0) return 0UL;
        if (bits >= 64) return ulong.MaxValue;
        return (1UL << bits) - 1UL;
    }

    /// <summary>字段掩码：把字段位宽掩码左移 bitOffset 位。非法范围返回 0。</summary>
    public static ulong FieldMask(int bitOffset, int bitWidth)
    {
        if (bitWidth <= 0 || bitOffset < 0 || bitOffset >= 64) return 0UL;
        if (bitWidth >= 64) return bitOffset == 0 ? ulong.MaxValue : 0UL;
        return MaskForWidth(bitWidth) << bitOffset;
    }

    /// <summary>从寄存器值中提取字段原始值。</summary>
    public static ulong ExtractField(ulong value, int bitOffset, int bitWidth)
    {
        if (bitWidth <= 0 || bitOffset < 0 || bitOffset >= 64) return 0UL;
        if (bitWidth >= 64) return value;
        return (value >> bitOffset) & MaskForWidth(bitWidth);
    }

    /// <summary>把值格式化为固定位宽的二进制字符串（高位在前）。</summary>
    public static string ToBinary(ulong value, int bits)
    {
        if (bits <= 0) return "";
        bits = Math.Min(bits, 64);
        var chars = new char[bits];
        for (var i = 0; i < bits; i++)
            chars[bits - 1 - i] = ((value >> i) & 1UL) != 0 ? '1' : '0';
        return new string(chars);
    }

    /// <summary>按位宽输出十六进制文本（如 32 位 → 0x00000001）。</summary>
    public static string ToHex(ulong value, int bits, bool prefix = true)
    {
        var digits = Math.Clamp((bits + 3) / 4, 1, 16);
        var masked = value & MaskForWidth(bits);
        var text = masked.ToString("X" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return prefix ? "0x" + text : text;
    }

    /// <summary>格式化地址：32 位以内固定 8 位十六进制，超过 32 位时输出完整 64 位值。</summary>
    public static string FormatAddress(ulong value)
    {
        return value > uint.MaxValue
            ? "0x" + value.ToString("X", CultureInfo.InvariantCulture)
            : "0x" + value.ToString("X8", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 解析 CMSIS-SVD 数字：支持十进制、0x 十六进制、# 或 0b 二进制；忽略下划线。
    /// allowDontCare 为 true 时允许 x/X 作为"无关位"，definedMask 返回已定义位掩码。
    /// </summary>
    public static bool TryParseNumber(string? text, bool allowDontCare, out ulong value, out ulong definedMask) =>
        TryParseNumber(text, allowDontCare, out value, out definedMask, out _);

    /// <summary>
    /// 解析 CMSIS-SVD 数字；hasDontCare 指示字面量中是否实际出现 x/X 无关位。
    /// </summary>
    public static bool TryParseNumber(string? text, bool allowDontCare, out ulong value, out ulong definedMask,
        out bool hasDontCare)
    {
        value = 0UL;
        definedMask = 0UL;
        hasDontCare = false;
        if (text is null) return false;

        var s = text.Trim().Replace("_", "");
        if (s.Length == 0) return false;

        int radix;
        int start;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            radix = 16;
            start = 2;
        }
        else if (s.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            radix = 2;
            start = 2;
        }
        else if (s[0] == '#')
        {
            radix = 2;
            start = 1;
        }
        else
        {
            radix = 10;
            start = 0;
        }

        if (start >= s.Length) return false;

        if (radix == 10)
        {
            if (!ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                return false;
            definedMask = ulong.MaxValue;
            return true;
        }

        var len = s.Length - start;
        var maxDigits = radix == 16 ? 16 : 64;
        if (len > maxDigits) return false;

        var containsDontCare = allowDontCare && radix != 10 &&
                               (s.IndexOf('x', start) >= 0 || s.IndexOf('X', start) >= 0);
        hasDontCare = containsDontCare;

        ulong acc = 0;
        ulong mask = 0;
        for (var i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (containsDontCare && (c == 'x' || c == 'X'))
            {
                acc *= (ulong)radix;
                mask *= (ulong)radix; // 无关位不加入 definedMask
                continue;
            }

            var digit = DigitValue(c);
            if (digit < 0 || digit >= radix) return false;
            acc = acc * (ulong)radix + (ulong)digit;
            mask = mask * (ulong)radix + ((ulong)radix - 1UL);
        }

        value = acc;
        definedMask = mask;
        return true;
    }

    private static int DigitValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
}
