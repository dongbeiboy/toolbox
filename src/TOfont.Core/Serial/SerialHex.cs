using System.Globalization;
using System.Text;

namespace TOfont.Core.Serial;

/// <summary>
/// 串口 HEX 编解码 — GUI 与 CLI 服务共用同一套规则。
/// </summary>
public static class SerialHex
{
    /// <summary>
    /// 解析 HEX 字符串：忽略所有非十六进制字符；从左到右每两位一字节，
    /// 奇数位时最后一位单独按一个字节解析（如 "1A3" → 1A 03）。
    /// </summary>
    public static byte[] Parse(string? hex)
    {
        if (string.IsNullOrEmpty(hex)) return [];

        var digits = new StringBuilder(hex.Length);
        for (var i = 0; i < hex.Length; i++)
        {
            var c = hex[i];
            // 跳过 0x / 0X 前缀
            if (c == '0' && i + 1 < hex.Length && (hex[i + 1] == 'x' || hex[i + 1] == 'X'))
            {
                i++;
                continue;
            }
            if (Uri.IsHexDigit(c))
                digits.Append(c);
        }

        var s = digits.ToString();
        if (s.Length == 0) return [];

        var count = (s.Length + 1) / 2;
        var bytes = new byte[count];
        for (var i = 0; i < count; i++)
        {
            var chunk = i * 2 + 1 < s.Length
                ? s.Substring(i * 2, 2)
                : s.Substring(i * 2, 1);
            bytes[i] = byte.Parse(chunk, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return bytes;
    }

    /// <summary>把字节数组格式化为空格分隔的大写十六进制（"AA 55 01"）</summary>
    public static string Format(byte[]? data) =>
        Format(data, 0, data?.Length ?? 0);

    /// <summary>格式化指定区段为空格分隔的大写十六进制</summary>
    public static string Format(byte[]? data, int offset, int count)
    {
        if (data == null || count <= 0) return "";
        var sb = new StringBuilder(count * 3);
        for (var i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[offset + i].ToString("X2"));
        }
        return sb.ToString();
    }
}
