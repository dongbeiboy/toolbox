using System.Globalization;
using System.Text;

namespace TOfont.Core.Firmware;

/// <summary>S-record 数据记录地址宽度选择</summary>
public enum SRecordAddressSize
{
    /// <summary>根据最大地址自动选择 16/24/32 位</summary>
    Auto,
    Bits16,
    Bits24,
    Bits32
}

/// <summary>
/// Motorola S-record（S19/S28/S37）解析与输出。
/// 支持 S0(头)、S1/S2/S3(数据)、S5/S6(记录数)、S7/S8/S9(终止/入口地址)。
/// </summary>
public static class SRecord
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
        ulong? entryPoint = null;
        var dataRecordCount = 0;
        var terminated = false;

        using var reader = new StringReader(text);
        string? rawLine;
        var lineNumber = 0;
        while ((rawLine = reader.ReadLine()) != null)
        {
            lineNumber++;
            if (terminated) continue;

            var line = rawLine.Trim();
            if (line.Length > 0 && line[0] == '\uFEFF')
                line = line[1..].Trim();
            if (line.Length == 0) continue;

            if (line[0] != 'S' && line[0] != 's')
                throw new FirmwareFormatException("S-record 记录必须以 'S' 开头。", lineNumber, rawLine);
            if (line.Length < 4)
                throw new FirmwareFormatException("S-record 记录过短。", lineNumber, rawLine);

            var kind = char.ToUpperInvariant(line[1]);
            int addressLength;
            switch (kind)
            {
                case '0':
                case '1':
                case '5':
                case '9':
                    addressLength = 2;
                    break;
                case '2':
                case '6':
                case '8':
                    addressLength = 3;
                    break;
                case '3':
                case '7':
                    addressLength = 4;
                    break;
                default:
                    throw new FirmwareFormatException($"不支持的 S-record 类型 'S{line[1]}'。", lineNumber, rawLine);
            }

            var hex = line.AsSpan(2);
            if (hex.Length < 2 || (hex.Length & 1) != 0)
                throw new FirmwareFormatException("记录十六进制长度非法。", lineNumber, rawLine);

            var bytes = IntelHex.ParseHexBytes(hex, lineNumber, rawLine);
            if (bytes.Length < 2)
                throw new FirmwareFormatException("S-record 记录缺少计数字段。", lineNumber, rawLine);

            var count = bytes[0];
            if (bytes.Length != count + 1)
                throw new FirmwareFormatException(
                    $"记录长度不匹配：声明 {count} 字节，实际 {bytes.Length - 1} 字节。", lineNumber, rawLine);

            var sum = 0;
            for (var i = 0; i < bytes.Length - 1; i++) sum += bytes[i];
            var expected = (byte)(0xFF - (sum & 0xFF));
            if (bytes[^1] != expected)
                throw new FirmwareFormatException(
                    $"校验和错误：期望 0x{expected:X2}，实际 0x{bytes[^1]:X2}。", lineNumber, rawLine);

            if (count < addressLength + 1)
                throw new FirmwareFormatException(
                    $"记录长度不足以容纳 {addressLength} 字节地址与校验和。", lineNumber, rawLine);

            ulong address = 0;
            for (var i = 0; i < addressLength; i++)
                address = (address << 8) | bytes[1 + i];

            var dataCount = count - addressLength - 1;
            var data = new byte[dataCount];
            if (dataCount > 0)
                Array.Copy(bytes, 1 + addressLength, data, 0, dataCount);

            switch (kind)
            {
                case '0':
                    // S0 头仅做长度与校验和验证，内容忽略。
                    break;
                case '1':
                case '2':
                case '3':
                    dataRecordCount++;
                    if (dataCount > 0)
                        segments.Add(new FirmwareSegment(address, data));
                    break;
                case '5':
                case '6':
                    if (dataCount != 0)
                        throw new FirmwareFormatException($"记录数记录 (S{kind}) 不应包含数据。", lineNumber, rawLine);
                    if (address != (ulong)dataRecordCount)
                        throw new FirmwareFormatException(
                            $"记录数不匹配：声明 {address} 条数据记录，实际 {dataRecordCount} 条。", lineNumber, rawLine);
                    break;
                case '7':
                case '8':
                case '9':
                    if (dataCount != 0)
                        throw new FirmwareFormatException($"终止记录 (S{kind}) 不应包含数据。", lineNumber, rawLine);
                    entryPoint = address;
                    terminated = true;
                    break;
            }
        }

        if (!terminated)
            throw new FirmwareFormatException("缺少终止记录 (S7/S8/S9)。", lineNumber);

        return FirmwareImage.FromSegments(segments, OverlapPolicy.Overwrite, entryPoint);
    }

    /// <summary>
    /// 输出 S-record 文本（大写十六进制、CRLF 换行）。
    /// 生成 S0 头记录、S1/S2/S3 数据记录、S5/S6 记录数记录、S7/S8/S9 终止记录。
    /// </summary>
    public static string Write(
        FirmwareImage image,
        int bytesPerRecord = 16,
        SRecordAddressSize addressSize = SRecordAddressSize.Auto,
        ulong? startAddress = null,
        string? header = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (bytesPerRecord is <= 0 or > 250)
            throw new ArgumentOutOfRangeException(nameof(bytesPerRecord), "每条记录字节数必须在 1..250 之间。");

        var maxAddress = image.IsEmpty ? 0 : image.EndAddress - 1;
        var entry = startAddress ?? image.EntryPoint ?? 0;
        var maxValue = Math.Max(maxAddress, entry);

        var width = addressSize switch
        {
            SRecordAddressSize.Bits16 => 2,
            SRecordAddressSize.Bits24 => 3,
            SRecordAddressSize.Bits32 => 4,
            _ => maxValue <= 0xFFFFFFUL ? (maxValue <= 0xFFFFUL ? 2 : 3) : 4
        };
        if (addressSize == SRecordAddressSize.Auto && maxValue > 0xFFFFFFFFUL)
            throw new InvalidOperationException("S-record 仅支持 32 位地址（最大 0xFFFFFFFF）。");

        var limit = width == 2 ? 0xFFFFUL : width == 3 ? 0xFFFFFFUL : 0xFFFFFFFFUL;
        if (maxAddress > limit)
            throw new InvalidOperationException($"地址 0x{maxAddress:X} 超出所选 S-record 地址宽度（{width * 8} 位）。");
        if (entry > limit)
            throw new InvalidOperationException($"入口地址 0x{entry:X} 超出所选 S-record 地址宽度（{width * 8} 位）。");

        var dataKind = width == 2 ? '1' : width == 3 ? '2' : '3';
        var terminatorKind = width == 2 ? '9' : width == 3 ? '8' : '7';

        var builder = new StringBuilder();
        var headerBytes = Encoding.ASCII.GetBytes(header ?? "");
        if (headerBytes.Length > 250)
            throw new ArgumentException("S0 头内容不能超过 250 字节。", nameof(header));
        EmitRecord(builder, '0', 0, 2, headerBytes);

        var recordCount = 0;
        foreach (var segment in image.Segments)
        {
            if (segment.EndAddress - 1 > limit)
                throw new InvalidOperationException($"段地址 0x{segment.Address:X} 超出所选 S-record 地址宽度（{width * 8} 位）。");

            var offset = 0;
            while (offset < segment.Length)
            {
                var address = segment.Address + (ulong)offset;
                var chunk = Math.Min(bytesPerRecord, segment.Length - offset);
                EmitRecord(builder, dataKind, address, width, segment.Data.AsSpan(offset, chunk));
                recordCount++;
                offset += chunk;
            }
        }

        if (recordCount <= 0xFFFF)
            EmitRecord(builder, '5', (ulong)recordCount, 2, []);
        else if (recordCount <= 0xFFFFFF)
            EmitRecord(builder, '6', (ulong)recordCount, 3, []);
        else
            throw new InvalidOperationException("数据记录数量超出 S-record 记录数记录可表示的上限。");

        EmitRecord(builder, terminatorKind, entry, width, []);
        return builder.ToString();
    }

    private static void EmitRecord(StringBuilder builder, char kind, ulong address, int addressLength, ReadOnlySpan<byte> data)
    {
        var count = addressLength + data.Length + 1;
        if (count > 255)
            throw new ArgumentException("S-record 单条记录过长。", nameof(data));

        builder.Append('S').Append(kind);
        builder.Append(count.ToString("X2", CultureInfo.InvariantCulture));
        var sum = count;
        for (var i = addressLength - 1; i >= 0; i--)
        {
            var b = (byte)(address >> (8 * i));
            builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            sum += b;
        }
        foreach (var b in data)
        {
            builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            sum += b;
        }
        var checksum = (byte)(0xFF - (sum & 0xFF));
        builder.Append(checksum.ToString("X2", CultureInfo.InvariantCulture));
        builder.Append("\r\n");
    }
}
