namespace TOfont.Core.Firmware;

/// <summary>
/// 固件镜像中的一个连续数据段：起始地址 + 字节数据。
/// 数据在构造时复制，实例视为不可变。
/// </summary>
public sealed class FirmwareSegment
{
    /// <summary>段起始绝对地址</summary>
    public ulong Address { get; }

    /// <summary>段数据（调用方不要修改返回的数组）</summary>
    public byte[] Data { get; }

    /// <summary>段长度（字节）</summary>
    public int Length => Data.Length;

    /// <summary>段结束地址（不含）</summary>
    public ulong EndAddress => Address + (ulong)Data.Length;

    public FirmwareSegment(ulong address, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
            throw new ArgumentException("段长度不能为零。", nameof(data));
        ValidateRange(address, data.Length);
        Address = address;
        Data = (byte[])data.Clone();
    }

    private FirmwareSegment(ulong address, byte[] data, bool takeOwnership)
    {
        if (data.Length == 0)
            throw new ArgumentException("段长度不能为零。", nameof(data));
        ValidateRange(address, data.Length);
        Address = address;
        Data = takeOwnership ? data : (byte[])data.Clone();
    }

    /// <summary>内部使用：接管已分配数据数组的所有权，避免额外复制。</summary>
    internal static FirmwareSegment Owned(ulong address, byte[] data) => new(address, data, takeOwnership: true);

    internal static void ValidateRange(ulong address, int length)
    {
        if (address > ulong.MaxValue - (ulong)length)
            throw new ArgumentOutOfRangeException(nameof(address), "段地址范围溢出。");
    }
}
