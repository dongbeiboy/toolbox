namespace TOfont.Core.Svd;

/// <summary>SVD 解析/校验失败（消息面向用户，包含出错位置与原因）。</summary>
public sealed class SvdParseException : Exception
{
    public SvdParseException(string message) : base(message) { }

    public SvdParseException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>CMSIS-SVD 设备描述。</summary>
public sealed class SvdDevice
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int? AddressUnitBits { get; set; }
    public int Width { get; set; } = 32;
    public List<SvdPeripheral> Peripherals { get; } = new();
}

/// <summary>CMSIS-SVD 外设描述。</summary>
public sealed class SvdPeripheral
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public ulong BaseAddress { get; set; }
    public string? Access { get; set; }
    public string? DerivedFrom { get; set; }
    public List<SvdRegister> Registers { get; } = new();

    /// <summary>是否显式提供了 baseAddress（用于 derivedFrom 继承判断）。</summary>
    public bool HasBaseAddress { get; internal set; }
}

/// <summary>CMSIS-SVD 寄存器描述。</summary>
public sealed class SvdRegister
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public ulong AddressOffset { get; set; }
    public int Size { get; set; } = 32;
    public string? Access { get; set; }
    public ulong? ResetValue { get; set; }
    public ulong? ResetMask { get; set; }
    public string? DerivedFrom { get; set; }
    public List<SvdField> Fields { get; } = new();

    /// <summary>所属外设（解析完成后填充，用于计算绝对地址）。</summary>
    public SvdPeripheral? Peripheral { get; internal set; }

    public bool HasAddressOffset { get; internal set; }
    public bool HasSize { get; internal set; }
    public bool HasResetValue { get; internal set; }

    /// <summary>绝对地址 = 外设基址 + 寄存器偏移。</summary>
    public ulong AbsoluteAddress => (Peripheral?.BaseAddress ?? 0UL) + AddressOffset;

    /// <summary>寄存器宽度掩码（8/16/32/64 位或任意 1-64 位）。</summary>
    public ulong WidthMask => SvdNumeric.MaskForWidth(Size);

    /// <summary>实际生效的复位值（未提供时按 0 处理）。</summary>
    public ulong EffectiveResetValue => (ResetValue ?? 0UL) & WidthMask;
}

/// <summary>CMSIS-SVD 位域描述。</summary>
public sealed class SvdField
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int BitOffset { get; set; }
    public int BitWidth { get; set; } = 1;
    public string? Access { get; set; }
    public List<SvdEnumeratedValue> EnumeratedValues { get; } = new();

    public int BitEnd => BitOffset + BitWidth - 1;

    /// <summary>字段掩码（已按位宽左移，无符号计算，支持 64 位）。</summary>
    public ulong Mask => SvdNumeric.FieldMask(BitOffset, BitWidth);

    /// <summary>位区间文本，例如 "0..3" 或单比特 "5"。</summary>
    public string BitRangeText => BitWidth <= 1 ? $"{BitOffset}" : $"{BitEnd}..{BitOffset}";
}

/// <summary>CMSIS-SVD 枚举值描述。</summary>
public sealed class SvdEnumeratedValue
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public ulong Value { get; set; }
    public bool IsDefault { get; set; }
}
