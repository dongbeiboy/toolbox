using System.Text;

namespace TOfont.Core.Parsing;

/// <summary>
/// PTL 文件读取器 — 解析 PCtoLCD 的字符列表文件。
/// 支持 ASC.PTL（单字节原始码表）、Gb2312.PTL（双字节 GB2312 编码）和纯文本字符列表。
/// </summary>
public class PtlReader
{
    static PtlReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// 读取 PTL 文件并返回字符列表。
    /// 自动识别格式：CRLF 分段且双字节 GB2312/GBK 码表 → 二进制码表；
    /// 含原始控制字节 → 单字节码表；否则按 UTF-8/GB18030 文本行解析。
    /// </summary>
    public string[] Read(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        if (TryReadGb2312(bytes, out var table))
            return table;
        if (LooksLikeByteTable(bytes))
            return ReadByteTable(bytes);
        return ParseLines(SplitLines(DecodeText(bytes)));
    }

    private static bool ContainsCrLf(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length - 1; i++)
        {
            if (bytes[i] == 0x0D && bytes[i + 1] == 0x0A)
                return true;
        }
        return false;
    }

    /// <summary>含 \t \r \n 之外的原始控制字节 → 单字节码表（如 ASC.PTL）</summary>
    private static bool LooksLikeByteTable(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0D))
                return true;
        }
        return false;
    }

    /// <summary>单字节码表：每个字节原样对应一个字符条目，不做分拆/Trim/注释过滤</summary>
    private static string[] ReadByteTable(byte[] bytes)
    {
        var result = new string[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
            result[i] = ((char)bytes[i]).ToString();
        return result;
    }

    /// <summary>按 BOM 或严格 UTF-8 / GB18030 解码文本列表</summary>
    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        var utf8 = new UTF8Encoding(false, true);
        try
        {
            return utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 不是 UTF-8，继续尝试 GB18030
        }

        var gb18030 = Encoding.GetEncoding("GB18030",
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try
        {
            return gb18030.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("PTL 文本列表既不是有效的 UTF-8，也不是有效的 GB18030 编码。");
        }
    }

    private static string[] SplitLines(string text) =>
        text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);

    /// <summary>
    /// 尝试按 GB2312 双字节码表解析：CRLF 分段、每段偶数长度、每对字节严格解码为单字符，
    /// 且文件不是合法 UTF-8 文本、含非 ASCII 字节。不满足则返回 false 交给文本分支。
    /// CP936 会把未定义码位映射到私用区（PUA），这类码位直接跳过。
    /// </summary>
    private static bool TryReadGb2312(byte[] bytes, out string[] result)
    {
        result = [];
        if (!ContainsCrLf(bytes)) return false;

        // 合法 UTF-8 文本（含 CRLF）一律按文本处理
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return false;
        }
        catch (DecoderFallbackException)
        {
        }

        var codec = Encoding.GetEncoding(936,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var entries = new List<string>();
        var hasNonAscii = false;
        var start = 0;
        var i = 0;

        while (i <= bytes.Length)
        {
            var atEnd = i == bytes.Length;
            var atSeparator = i + 1 < bytes.Length && bytes[i] == 0x0D && bytes[i + 1] == 0x0A;
            if (!atEnd && !atSeparator)
            {
                i++;
                continue;
            }

            if ((i - start) % 2 != 0)
                return false;

            for (var pos = start; pos < i; pos += 2)
            {
                string decoded;
                try
                {
                    decoded = codec.GetString(bytes, pos, 2);
                }
                catch (DecoderFallbackException)
                {
                    return false;
                }

                if (decoded.Length != 1)
                    return false;
                if (bytes[pos] >= 0x80 || bytes[pos + 1] >= 0x80)
                    hasNonAscii = true;

                var ch = decoded[0];
                if (char.IsWhiteSpace(ch) || ch == '\uFFFD' || ch is >= '\uE000' and <= '\uF8FF')
                    continue;
                entries.Add(decoded);
            }

            if (!atSeparator) break;
            i += 2;
            start = i;
        }

        if (!hasNonAscii)
            return false;

        result = entries.ToArray();
        return true;
    }

    /// <summary>
    /// 解析纯文本 PTL 内容行
    /// </summary>
    public string[] ParseLines(string[] lines)
    {
        var result = new List<string>();

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                continue;

            result.Add(trimmed);
        }

        return result.ToArray();
    }
}
