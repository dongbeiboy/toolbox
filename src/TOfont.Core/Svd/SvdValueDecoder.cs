namespace TOfont.Core.Svd;

/// <summary>单个位域的拆解结果。</summary>
public sealed class SvdFieldDecode
{
    public SvdField Field { get; init; } = null!;

    /// <summary>从寄存器值中提取出的字段原始值（未校验，已掩码）。</summary>
    public ulong RawValue { get; init; }

    /// <summary>字段在寄存器中的掩码。</summary>
    public ulong Mask => Field.Mask;

    /// <summary>字段位宽对应的二进制位段（高位在前）。</summary>
    public string Binary { get; init; } = "";

    /// <summary>精确匹配或默认匹配到的枚举值。</summary>
    public SvdEnumeratedValue? MatchedEnum { get; init; }

    /// <summary>是否通过 isDefault 匹配。</summary>
    public bool MatchedByDefault { get; init; }
}

/// <summary>寄存器值解码结果。</summary>
public sealed class SvdDecodeResult
{
    public int Width { get; init; }
    public ulong Value { get; init; }
    public string Binary { get; init; } = "";
    public IReadOnlyList<SvdFieldDecode> Fields { get; init; } = [];
}

/// <summary>寄存器值输入解析与位域拆分。</summary>
public static class SvdValueDecoder
{
    /// <summary>
    /// 解析用户输入的寄存器值：支持 0x 十六进制、0b 或 # 二进制、十进制；
    /// 按寄存器宽度校验范围（超出掩码时报错）。
    /// </summary>
    public static bool TryParseValue(string? text, int registerWidth, out ulong value, out string error)
    {
        value = 0UL;
        error = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "请输入寄存器值（HEX 如 0x1A，或 DEC 如 26）。";
            return false;
        }

        if (registerWidth < 1 || registerWidth > 64)
        {
            error = $"不支持的寄存器宽度：{registerWidth} 位。";
            return false;
        }

        if (!SvdNumeric.TryParseNumber(text, allowDontCare: false, out var parsed, out _))
        {
            error = LooksLikeValidNumber(text.Trim())
                ? $"数值 \"{text.Trim()}\" 超出 64 位范围（最大 0xFFFFFFFFFFFFFFFF）。"
                : $"无法解析数值 \"{text.Trim()}\"：支持 0x 十六进制、0b 二进制或十进制非负整数。";
            return false;
        }

        var mask = SvdNumeric.MaskForWidth(registerWidth);
        if (parsed > mask)
        {
            error = $"数值 {SvdNumeric.ToHex(parsed, 64)} 超出 {registerWidth} 位寄存器范围（最大 {SvdNumeric.ToHex(mask, registerWidth)}）。";
            return false;
        }

        value = parsed;
        return true;
    }

    /// <summary>按位域拆分寄存器值。</summary>
    public static SvdDecodeResult Decode(SvdRegister register, ulong value)
    {
        var width = Math.Clamp(register.Size, 1, 64);
        var masked = value & SvdNumeric.MaskForWidth(width);
        var list = new List<SvdFieldDecode>(register.Fields.Count);

        foreach (var field in register.Fields)
        {
            var raw = SvdNumeric.ExtractField(masked, field.BitOffset, field.BitWidth);
            var matched = MatchEnum(field, raw, out var byDefault);
            list.Add(new SvdFieldDecode
            {
                Field = field,
                RawValue = raw,
                Binary = SvdNumeric.ToBinary(raw, field.BitWidth),
                MatchedEnum = matched,
                MatchedByDefault = byDefault,
            });
        }

        return new SvdDecodeResult
        {
            Width = width,
            Value = masked,
            Binary = SvdNumeric.ToBinary(masked, width),
            Fields = list,
        };
    }

    public static SvdDecodeResult? TryDecode(SvdRegister register, string? text, out string error)
    {
        if (!TryParseValue(text, register.Size, out var value, out error))
            return null;
        return Decode(register, value);
    }

    private static bool LooksLikeValidNumber(string s)
    {
        var radix = 10;
        var start = 0;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { radix = 16; start = 2; }
        else if (s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) { radix = 2; start = 2; }
        else if (s.StartsWith('#')) { radix = 2; start = 1; }
        if (start >= s.Length) return false;
        for (var i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '_') continue;
            var d = c >= '0' && c <= '9' ? c - '0'
                : c >= 'a' && c <= 'f' ? c - 'a' + 10
                : c >= 'A' && c <= 'F' ? c - 'A' + 10
                : -1;
            if (d < 0 || d >= radix) return false;
        }
        return true;
    }

    private static SvdEnumeratedValue? MatchEnum(SvdField field, ulong raw, out bool byDefault)
    {
        byDefault = false;
        SvdEnumeratedValue? defaultValue = null;
        foreach (var ev in field.EnumeratedValues)
        {
            if (ev.IsDefault)
            {
                defaultValue ??= ev;
                continue;
            }
            if (ev.Value == raw)
                return ev;
        }

        if (defaultValue is not null)
        {
            byDefault = true;
            return defaultValue;
        }
        return null;
    }
}
