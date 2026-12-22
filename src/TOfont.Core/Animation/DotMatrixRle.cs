using TOfont.Core.Models;

namespace TOfont.Core.Animation;

/// <summary>
/// 无损 RLE 压缩（PackBits 变体）— 对任意字节序列可逆：
/// <list type="bullet">
/// <item>控制字节 0x00..0x7F：后续 (c + 1) 个字节为字面量（1~128 字节）；</item>
/// <item>控制字节 0x80：空操作，解码时跳过；</item>
/// <item>控制字节 0x81..0xFF：后续 1 个字节重复 (257 - c) 次（2~128 次）。</item>
/// </list>
/// 常用于压缩 <see cref="FramePacking"/> 生成的行对齐帧数据。
/// </summary>
public static class DotMatrixRle
{
    public const byte NoOp = 0x80;
    public const int MaxRunLength = 128;

    /// <summary>压缩字节数组。</summary>
    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
            return [];
        var output = new List<byte>(data.Length + 1);
        var i = 0;
        while (i < data.Length)
        {
            // 先统计当前位置的重复游程
            var run = 1;
            while (run < MaxRunLength && i + run < data.Length && data[i + run] == data[i])
                run++;

            if (run >= 3)
            {
                output.Add((byte)(257 - run));
                output.Add(data[i]);
                i += run;
                continue;
            }

            // 字面量：尽量收集，遇到 >=3 的重复游程或长度达到 128 时截断
            var start = i;
            var literal = 0;
            while (i < data.Length && literal < MaxRunLength)
            {
                if (i + 2 < data.Length && data[i] == data[i + 1] && data[i] == data[i + 2])
                    break;
                i++;
                literal++;
            }
            output.Add((byte)(literal - 1));
            for (var k = 0; k < literal; k++)
                output.Add(data[start + k]);
        }
        return output.ToArray();
    }

    /// <summary>
    /// 解压字节数组；解压结果长度必须恰好等于 <paramref name="expectedLength"/>。
    /// 数据非法、截断或长度不符时抛出 <see cref="InvalidDataException"/>。
    /// </summary>
    public static byte[] Decompress(ReadOnlySpan<byte> compressed, int expectedLength)
    {
        if (expectedLength < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedLength));
        var result = new byte[expectedLength];
        var si = 0;
        var di = 0;
        while (si < compressed.Length)
        {
            var c = compressed[si++];
            if (c < 0x80)
            {
                var count = c + 1;
                if (si + count > compressed.Length)
                    throw new InvalidDataException("RLE 字面量数据被截断。");
                if (di + count > expectedLength)
                    throw new InvalidDataException("RLE 解压结果超出预期长度。");
                compressed.Slice(si, count).CopyTo(result.AsSpan(di, count));
                si += count;
                di += count;
            }
            else if (c == NoOp)
            {
                // 空操作
            }
            else
            {
                var count = 257 - c;
                if (si >= compressed.Length)
                    throw new InvalidDataException("RLE 重复数据缺少填充字节。");
                if (di + count > expectedLength)
                    throw new InvalidDataException("RLE 解压结果超出预期长度。");
                result.AsSpan(di, count).Fill(compressed[si++]);
                di += count;
            }
        }
        if (di != expectedLength)
            throw new InvalidDataException($"RLE 解压长度不符：预期 {expectedLength} 字节，实际 {di} 字节。");
        return result;
    }

    /// <summary>压缩单帧行对齐位图数据（<see cref="FramePacking.Pack(AnimationFrame)"/>）。</summary>
    public static byte[] CompressFrame(AnimationFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return Compress(FramePacking.Pack(frame));
    }

    /// <summary>解压单帧 RLE 数据并解包为点阵。</summary>
    public static DotMatrix DecompressFrame(ReadOnlySpan<byte> compressed, int width, int height)
    {
        var expected = FramePacking.GetFrameByteCount(width, height);
        var packed = Decompress(compressed, expected);
        return FramePacking.Unpack(packed, width, height);
    }

    /// <summary>压缩率 = 压缩后字节 / 原始字节（原始长度为 0 时返回 0）。</summary>
    public static double CompressionRatio(int rawLength, int compressedLength)
    {
        if (rawLength <= 0)
            return 0;
        return (double)compressedLength / rawLength;
    }
}
