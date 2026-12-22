namespace TOfont.Core.DataTools;

/// <summary>无符号 64 位值上的位域提取与写入。</summary>
public static class BitField
{
    /// <summary>提取位域：从 offset 开始的 width 位（低位对齐）。</summary>
    public static ulong Extract(ulong value, int offset, int width)
    {
        Validate(offset, width);
        return (value >> offset) & Mask(width);
    }

    /// <summary>写入位域：用 fieldValue 替换 offset 开始的 width 位，其余位保持不变。</summary>
    public static ulong Write(ulong value, int offset, int width, ulong fieldValue)
    {
        Validate(offset, width);
        var mask = Mask(width);
        if ((fieldValue & ~mask) != 0)
            throw new ArgumentOutOfRangeException(
                nameof(fieldValue),
                $"写入值 0x{fieldValue:X} 超出 {width} 位位域范围（最大值 0x{mask:X}）");
        var cleared = value & ~(mask << offset);
        return cleared | ((fieldValue & mask) << offset);
    }

    /// <summary>width 位全 1 掩码（width=64 时为 ulong.MaxValue）。</summary>
    public static ulong Mask(int width)
    {
        if (width < 1 || width > 64)
            throw new ArgumentOutOfRangeException(nameof(width), "位域宽度必须在 1~64 位之间");
        return width == 64 ? ulong.MaxValue : (1UL << width) - 1;
    }

    /// <summary>格式化为固定 width 位的二进制串（左侧补 0）。</summary>
    public static string FormatBinary(ulong value, int width)
    {
        if (width < 1 || width > 64)
            throw new ArgumentOutOfRangeException(nameof(width), "位域宽度必须在 1~64 位之间");
        return RadixConverter.ToBinary(value & Mask(width), width);
    }

    private static void Validate(int offset, int width)
    {
        if (width < 1 || width > 64)
            throw new ArgumentOutOfRangeException(nameof(width), "位域宽度必须在 1~64 位之间");
        if (offset < 0 || offset > 63)
            throw new ArgumentOutOfRangeException(nameof(offset), "位域偏移必须在 0~63 之间");
        if (offset + width > 64)
            throw new ArgumentOutOfRangeException(
                nameof(width),
                $"位域超出 64 位范围（偏移 {offset} + 宽度 {width} = {offset + width} > 64）");
    }
}
