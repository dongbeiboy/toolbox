namespace TOfont.Core.Firmware;

/// <summary>固件镜像地址段重叠异常。</summary>
public sealed class FirmwareOverlapException : Exception
{
    /// <summary>重叠起始地址</summary>
    public ulong Address { get; }

    /// <summary>重叠字节数</summary>
    public ulong Length { get; }

    public FirmwareOverlapException(ulong address, ulong length)
        : base($"地址段在 0x{address:X} 处重叠（重叠 {length} 字节）。")
    {
        Address = address;
        Length = length;
    }
}
