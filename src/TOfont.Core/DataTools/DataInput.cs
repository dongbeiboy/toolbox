using System.Text;

namespace TOfont.Core.DataTools;

/// <summary>数据输入格式。</summary>
public enum DataInputKind
{
    /// <summary>十六进制字节串，支持空格/逗号等分隔与 0x 前缀。</summary>
    Hex,

    /// <summary>文本，按指定编码转换为字节。</summary>
    Text,
}

/// <summary>文本输入编码。</summary>
public enum TextEncodingKind
{
    Utf8,
    Ascii,
    Utf16Le,
    Utf16Be,
}

/// <summary>数据输入解析：HEX 字节串与文本编码。</summary>
public static class DataInput
{
    /// <summary>解析 HEX 字节串。允许空白、逗号、分号、冒号、竖线、连字符、下划线分隔，每个字节可带 0x 前缀。</summary>
    /// <exception cref="FormatException">空字节、奇数位或包含非法字符时抛出，消息可直接展示给用户。</exception>
    public static byte[] ParseHex(string? text)
    {
        text ??= "";
        var result = new List<byte>(text.Length / 2);
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && IsHexSeparator(text[i])) i++;
            if (i >= text.Length) break;

            var tokenStart = i;
            while (i < text.Length && !IsHexSeparator(text[i])) i++;
            var rawToken = text[tokenStart..i];
            var token = rawToken;
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                token = token[2..];

            if (token.Length == 0)
                throw new FormatException($"HEX 数据第 {tokenStart + 1} 个字符处的 '0x' 前缀后缺少字节内容");

            for (var k = 0; k < token.Length; k++)
            {
                if (HexValue(token[k]) < 0)
                    throw new FormatException(
                        $"HEX 数据 '{Shorten(rawToken)}' 中包含非法字符 '{token[k]}'（位置 {tokenStart + 1}），仅允许 0-9、A-F 以及 0x 前缀");
            }

            if (token.Length % 2 != 0)
                throw new FormatException(
                    $"HEX 数据 '{Shorten(rawToken)}' 含奇数位（{token.Length} 位十六进制），每个字节需要 2 位，请补齐前导 0");

            for (var k = 0; k < token.Length; k += 2)
                result.Add((byte)((HexValue(token[k]) << 4) | HexValue(token[k + 1])));
        }

        return result.ToArray();
    }

    /// <summary>按指定编码把文本转为字节。</summary>
    /// <exception cref="FormatException">文本包含所选编码不支持的字符时抛出。</exception>
    public static byte[] ParseText(string? text, TextEncodingKind encoding = TextEncodingKind.Utf8)
    {
        text ??= "";
        try
        {
            switch (encoding)
            {
                case TextEncodingKind.Utf8:
                    return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetBytes(text);
                case TextEncodingKind.Ascii:
                    foreach (var ch in text)
                    {
                        if (ch > 0x7F)
                            throw new FormatException(
                                $"ASCII 编码不支持字符 '{PrintChar(ch)}' (U+{(int)ch:X4})，请改用 UTF-8");
                    }
                    return Encoding.ASCII.GetBytes(text);
                case TextEncodingKind.Utf16Le:
                    return new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true).GetBytes(text);
                case TextEncodingKind.Utf16Be:
                    return new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true).GetBytes(text);
                default:
                    throw new ArgumentOutOfRangeException(nameof(encoding), "未知的文本编码");
            }
        }
        catch (EncoderFallbackException)
        {
            throw new FormatException("文本包含无法用所选编码表示的字符（例如不成对的代理项）");
        }
    }

    /// <summary>按输入类型解析字节。</summary>
    public static byte[] Parse(string? text, DataInputKind kind, TextEncodingKind encoding = TextEncodingKind.Utf8) =>
        kind == DataInputKind.Text ? ParseText(text, encoding) : ParseHex(text);

    /// <summary>生成输入摘要：字节数与 HEX 预览。</summary>
    public static string Summarize(ReadOnlySpan<byte> bytes, int previewBytes = 16)
    {
        if (bytes.Length == 0) return "0 字节";
        var previewCount = Math.Min(bytes.Length, previewBytes);
        var preview = FormatHex(bytes[..previewCount]);
        var suffix = bytes.Length > previewCount ? $" …（共 {bytes.Length} 字节）" : "";
        return $"{bytes.Length} 字节 | {preview}{suffix}";
    }

    /// <summary>把字节格式化为空格分隔的大写 HEX。</summary>
    public static string FormatHex(ReadOnlySpan<byte> bytes, bool withPrefix = false)
    {
        if (bytes.Length == 0) return "";
        var sb = new StringBuilder(bytes.Length * (withPrefix ? 5 : 3));
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            if (withPrefix) sb.Append("0x");
            sb.Append(bytes[i].ToString("X2"));
        }
        return sb.ToString();
    }

    private static bool IsHexSeparator(char c) =>
        char.IsWhiteSpace(c) || c is ',' or ';' or ':' or '|' or '-' or '_';

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    private static string Shorten(string token) =>
        token.Length <= 24 ? token : token[..24] + "…";

    private static string PrintChar(char c) =>
        char.IsControl(c) ? $"\\u{(int)c:X4}" : c.ToString();
}
