using System.Globalization;
using System.Text;

namespace TOfont.Core.Firmware;

/// <summary>
/// Intel HEX 格式解析与输出。
/// 支持记录类型 00(数据)、01(结束)、02(扩展段地址)、03(起始段地址)、04(扩展线性地址)、05(起始线性地址)。
/// </summary>
public static class IntelHex
{
    public static FirmwareImage ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    public static FirmwareImage Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var segments = new List<FirmwareSegment>();
        ulong baseAddress = 0;
        ulong? entryPoint = null;
        var reachedEof = false;

        using var reader = new StringReader(text);
        string? rawLine;
        var lineNumber = 0;
        while ((rawLine = reader.ReadLine()) != null)
        {
            lineNumber++;
            if (reachedEof) continue;

            var line = rawLine.Trim();
            if (line.Length > 0 && line[0] == '\uFEFF')
                line = line[1..].Trim();
            if (line.Length == 0) continue;

            if (line[0] != ':')
                throw new FirmwareFormatException("记录必须以 ':' 开头。", lineNumber, rawLine);

            var hex = line.AsSpan(1);
            if (hex.Length < 10 || (hex.Length & 1) != 0)
                throw new FirmwareFormatException("记录长度非法（应为至少 5 字节的偶数个十六进制字符）。", lineNumber, rawLine);

            var bytes = ParseHexBytes(hex, lineNumber, rawLine);
            var byteCount = bytes[0];
            if (bytes.Length != byteCount + 5)
                throw new FirmwareFormatException(
                    $"记录长度不匹配：声明 {byteCount} 个数据字节，实际 {bytes.Length - 5} 个。", lineNumber, rawLine);

            var sum = 0;
            for (var i = 0; i < bytes.Length - 1; i++) sum += bytes[i];
            var expected = (byte)((0x100 - (sum & 0xFF)) & 0xFF);
            if (bytes[^1] != expected)
                throw new FirmwareFormatException(
                    $"校验和错误：期望 0x{expected:X2}，实际 0x{bytes[^1]:X2}。", lineNumber, rawLine);

            var offset = (bytes[1] << 8) | bytes[2];
            var type = bytes[3];
            var dataLength = byteCount;
            switch (type)
            {
                case 0x00:
                    if (dataLength > 0)
                    {
                        if (baseAddress > ulong.MaxValue - (ulong)offset)
                            throw new FirmwareFormatException("数据记录地址溢出。", lineNumber, rawLine);
                        var data = new byte[dataLength];
                        Array.Copy(bytes, 4, data, 0, dataLength);
                        segments.Add(new FirmwareSegment(baseAddress + (ulong)offset, data));
                    }
                    break;

                case 0x01:
                    if (dataLength != 0)
                        throw new FirmwareFormatException("结束记录 (01) 不应包含数据。", lineNumber, rawLine);
                    reachedEof = true;
                    break;

                case 0x02:
                    if (dataLength != 2)
                        throw new FirmwareFormatException("扩展段地址记录 (02) 必须包含 2 个数据字节。", lineNumber, rawLine);
                    baseAddress = ((ulong)((bytes[4] << 8) | bytes[5])) << 4;
                    break;

                case 0x03:
                    if (dataLength != 4)
                        throw new FirmwareFormatException("起始段地址记录 (03) 必须包含 4 个数据字节。", lineNumber, rawLine);
                    var cs = (ulong)((bytes[4] << 8) | bytes[5]);
                    var ip = (ulong)((bytes[6] << 8) | bytes[7]);
                    entryPoint = (cs << 4) + ip;
                    break;

                case 0x04:
                    if (dataLength != 2)
                        throw new FirmwareFormatException("扩展线性地址记录 (04) 必须包含 2 个数据字节。", lineNumber, rawLine);
                    baseAddress = ((ulong)((bytes[4] << 8) | bytes[5])) << 16;
                    break;

                case 0x05:
                    if (dataLength != 4)
                        throw new FirmwareFormatException("起始线性地址记录 (05) 必须包含 4 个数据字节。", lineNumber, rawLine);
                    entryPoint = ((ulong)bytes[4] << 24) | ((ulong)bytes[5] << 16) | ((ulong)bytes[6] << 8) | bytes[7];
                    break;

                default:
                    throw new FirmwareFormatException($"不支持的记录类型 0x{type:X2}。", lineNumber, rawLine);
            }
        }

        if (!reachedEof)
            throw new FirmwareFormatException("缺少文件结束记录 (类型 01)。", lineNumber);

        return FirmwareImage.FromSegments(segments, OverlapPolicy.Overwrite, entryPoint);
    }

    /// <summary>
    /// 输出 Intel HEX 文本（大写十六进制、CRLF 换行）。
    /// 自动按 64 KiB 边界拆分记录并生成 04 扩展线性地址记录；若镜像/参数带入口地址则输出 05 记录。
    /// </summary>
    public static string Write(FirmwareImage image, int bytesPerRecord = 16, ulong? entryPoint = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (bytesPerRecord is <= 0 or > 255)
            throw new ArgumentOutOfRangeException(nameof(bytesPerRecord), "每条记录字节数必须在 1..255 之间。");

        var builder = new StringBuilder();
        ushort currentUpper = 0;

        foreach (var segment in image.Segments)
        {
            if (segment.EndAddress - 1 > 0xFFFFFFFFUL)
                throw new InvalidOperationException("Intel HEX 仅支持 32 位地址（最大 0xFFFFFFFF）。");

            var offset = 0;
            while (offset < segment.Length)
            {
                var address = segment.Address + (ulong)offset;
                var upper = (ushort)(address >> 16);
                if (upper != currentUpper)
                {
                    EmitRecord(builder, 0x04, 0, [(byte)(upper >> 8), (byte)upper]);
                    currentUpper = upper;
                }

                var low = (int)(address & 0xFFFF);
                var maxBytes = Math.Min(bytesPerRecord, segment.Length - offset);
                maxBytes = Math.Min(maxBytes, 0x10000 - low);
                EmitRecord(builder, 0x00, (ushort)low, segment.Data.AsSpan(offset, maxBytes));
                offset += maxBytes;
            }
        }

        var entry = entryPoint ?? image.EntryPoint;
        if (entry.HasValue)
        {
            if (entry.Value > 0xFFFFFFFFUL)
                throw new InvalidOperationException("入口地址超出 Intel HEX 可表示的 32 位范围。");
            EmitRecord(builder, 0x05, 0,
            [
                (byte)(entry.Value >> 24),
                (byte)(entry.Value >> 16),
                (byte)(entry.Value >> 8),
                (byte)entry.Value
            ]);
        }

        EmitRecord(builder, 0x01, 0, []);
        return builder.ToString();
    }

    private static void EmitRecord(StringBuilder builder, byte type, ushort address, ReadOnlySpan<byte> data)
    {
        var count = (byte)data.Length;
        var sum = count + (address >> 8) + (address & 0xFF) + type;
        builder.Append(':');
        builder.Append(count.ToString("X2", CultureInfo.InvariantCulture));
        builder.Append(address.ToString("X4", CultureInfo.InvariantCulture));
        builder.Append(type.ToString("X2", CultureInfo.InvariantCulture));
        foreach (var b in data)
        {
            builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            sum += b;
        }
        var checksum = (byte)((0x100 - (sum & 0xFF)) & 0xFF);
        builder.Append(checksum.ToString("X2", CultureInfo.InvariantCulture));
        builder.Append("\r\n");
    }

    internal static byte[] ParseHexBytes(ReadOnlySpan<char> hex, int lineNumber, string rawLine)
    {
        if ((hex.Length & 1) != 0)
            throw new FirmwareFormatException("十六进制字符数量必须为偶数。", lineNumber, rawLine);
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            var hi = HexValue(hex[i * 2]);
            var lo = HexValue(hex[i * 2 + 1]);
            if (hi < 0 || lo < 0)
            {
                var bad = hi < 0 ? hex[i * 2] : hex[i * 2 + 1];
                throw new FirmwareFormatException($"非法十六进制字符 '{bad}'。", lineNumber, rawLine);
            }
            bytes[i] = (byte)((hi << 4) | lo);
        }
        return bytes;
    }

    internal static int HexValue(char c)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (c is >= 'A' and <= 'F') return c - 'A' + 10;
        if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        return -1;
    }
}
