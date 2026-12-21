using System.Text;

namespace TOfont.Core.Serial;

/// <summary>
/// 串口文本编解码器 — 统一 GUI / CLI 服务的 7 种编码名解析与跨包增量解码。
/// 支持名称：gbk（默认）、utf-8、ascii、gb2312、utf-16le(unicode)、utf-16be(big-endian-unicode)、big5。
/// </summary>
public sealed class SerialTextCodec
{
    private readonly Encoding _encoding;
    private readonly Decoder _decoder;
    private char[] _chars = new char[1024];

    static SerialTextCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public SerialTextCodec(Encoding encoding)
    {
        _encoding = encoding;
        _decoder = encoding.GetDecoder();
    }

    public Encoding Encoding => _encoding;

    /// <summary>
    /// 把编码名解析为 Encoding。空名默认 GBK；未知名称返回 null。
    /// </summary>
    public static Encoding? Resolve(string? name)
    {
        var key = string.IsNullOrWhiteSpace(name) ? "gbk" : name.Trim().ToLowerInvariant();
        return key switch
        {
            "gbk" or "gb2312" or "936" or "cp936" => Encoding.GetEncoding(936),
            "utf-8" or "utf8" => new UTF8Encoding(false),
            "ascii" or "us-ascii" => Encoding.ASCII,
            "unicode" or "utf-16le" or "utf16le" or "utf-16" or "utf16" => Encoding.Unicode,
            "big-endian-unicode" or "utf-16be" or "utf16be" => Encoding.BigEndianUnicode,
            "big5" or "big-5" or "950" or "cp950" => Encoding.GetEncoding(950),
            _ => null
        };
    }

    /// <summary>按当前编码把文本编码为字节</summary>
    public byte[] Encode(string text) => _encoding.GetBytes(text);

    /// <summary>增量解码：跨调用保留未完成的多字节序列，返回已解码文本</summary>
    public string Decode(byte[] data) => Decode(data, 0, data.Length);

    /// <summary>增量解码指定区段</summary>
    public string Decode(byte[] data, int offset, int count)
    {
        if (count <= 0) return "";
        if (_chars.Length < count + 16)
            _chars = new char[Math.Max(count + 16, count * 2)];

        var sb = new StringBuilder(count);
        var consumed = 0;
        while (consumed < count)
        {
            _decoder.Convert(data, offset + consumed, count - consumed,
                _chars, 0, _chars.Length, flush: false,
                out var bytesUsed, out var charsUsed, out _);
            if (charsUsed > 0)
                sb.Append(_chars, 0, charsUsed);
            if (bytesUsed <= 0 && charsUsed <= 0)
                break;
            consumed += bytesUsed;
        }
        return sb.ToString();
    }

    /// <summary>清空解码器内部暂存的不完整字节状态</summary>
    public void Reset() => _decoder.Reset();
}
