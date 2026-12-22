using TOfont.Core.Models;

namespace TOfont.Core.Animation;

/// <summary>
/// 帧位图行对齐打包 — 导出与工程 JSON 共用的规范字节布局：
/// 行优先（row-major）；每行独立按字节对齐，行字节数 = ceil(width / 8)；
/// 每个字节高位在前（MSB-first），bit7 对应本行最左侧像素；行尾填充位恒为 0。
/// 注意：与 <see cref="DotMatrix"/> 内部连续位流（不按行补位）不同，跨行需要补齐到字节边界。
/// </summary>
public static class FramePacking
{
    public static int GetRowStride(int width)
    {
        if (width < AnimationProject.MinSize || width > AnimationProject.MaxSize)
            throw new ArgumentOutOfRangeException(nameof(width),
                $"画布宽度必须在 {AnimationProject.MinSize}~{AnimationProject.MaxSize} 像素之间。");
        return (width + 7) / 8;
    }

    public static int GetFrameByteCount(int width, int height)
    {
        var stride = GetRowStride(width);
        if (height < AnimationProject.MinSize || height > AnimationProject.MaxSize)
            throw new ArgumentOutOfRangeException(nameof(height),
                $"画布高度必须在 {AnimationProject.MinSize}~{AnimationProject.MaxSize} 像素之间。");
        return checked(stride * height);
    }

    /// <summary>把点阵按行对齐格式打包为字节数组。</summary>
    public static byte[] Pack(DotMatrix bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var result = new byte[GetFrameByteCount(bitmap.Width, bitmap.Height)];
        PackInto(bitmap, result);
        return result;
    }

    public static byte[] Pack(AnimationFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return Pack(frame.Bitmap);
    }

    /// <summary>把点阵打包写入目标缓冲区（长度至少为 GetFrameByteCount）。</summary>
    public static void PackInto(DotMatrix bitmap, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var stride = GetRowStride(bitmap.Width);
        var required = GetFrameByteCount(bitmap.Width, bitmap.Height);
        if (destination.Length < required)
            throw new ArgumentException($"目标缓冲区长度不足，至少需要 {required} 字节。", nameof(destination));
        destination[..required].Clear();
        for (var y = 0; y < bitmap.Height; y++)
        {
            var rowStart = y * stride;
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (!bitmap.GetPixel(x, y))
                    continue;
                destination[rowStart + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }
    }

    /// <summary>把行对齐字节解包为点阵。</summary>
    public static DotMatrix Unpack(ReadOnlySpan<byte> data, int width, int height)
    {
        var required = GetFrameByteCount(width, height);
        if (data.Length < required)
            throw new ArgumentException($"位图数据长度不足：需要 {required} 字节，实际 {data.Length} 字节。", nameof(data));
        var matrix = new DotMatrix(width, height);
        UnpackInto(data, matrix);
        return matrix;
    }

    /// <summary>把行对齐字节解包写入现有点阵（尺寸必须一致）。</summary>
    public static void UnpackInto(ReadOnlySpan<byte> data, DotMatrix target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var stride = GetRowStride(target.Width);
        var required = GetFrameByteCount(target.Width, target.Height);
        if (data.Length < required)
            throw new ArgumentException($"位图数据长度不足：需要 {required} 字节，实际 {data.Length} 字节。", nameof(data));
        Array.Clear(target.Data);
        for (var y = 0; y < target.Height; y++)
        {
            var rowStart = y * stride;
            for (var x = 0; x < target.Width; x++)
            {
                if ((data[rowStart + (x >> 3)] & (byte)(0x80 >> (x & 7))) != 0)
                    target.SetPixel(x, y, true);
            }
        }
    }
}
