namespace TOfont.Core.DataTools;

/// <summary>简单校验和：累加和、XOR、LRC（Modbus）。</summary>
public static class ChecksumCalculator
{
    /// <summary>字节累加和，按位宽截断（支持 8/16/32 位）。</summary>
    public static ulong Sum(ReadOnlySpan<byte> data, int widthBits)
    {
        if (widthBits is not (8 or 16 or 32))
            throw new ArgumentOutOfRangeException(nameof(widthBits), "求和校验位宽仅支持 8、16 或 32 位");
        ulong sum = 0;
        foreach (var b in data)
            sum += b;
        var mask = widthBits == 32 ? 0xFFFF_FFFFUL : (1UL << widthBits) - 1;
        return sum & mask;
    }

    /// <summary>逐字节异或校验。</summary>
    public static byte Xor(ReadOnlySpan<byte> data)
    {
        byte value = 0;
        foreach (var b in data)
            value ^= b;
        return value;
    }

    /// <summary>Modbus LRC：所有字节求和的二补码（取负）。</summary>
    public static byte Lrc(ReadOnlySpan<byte> data)
    {
        byte sum = 0;
        foreach (var b in data)
            sum += b;
        return unchecked((byte)(0 - sum));
    }
}

/// <summary>数据变换：字节序翻转、位反转、按位取反、二补码取负。</summary>
public static class DataTransforms
{
    /// <summary>按分组翻转字节序。分组大小可为 2/4/8 等任意正数，数据长度必须为分组大小的整数倍。</summary>
    public static byte[] ReverseByteOrder(ReadOnlySpan<byte> data, int groupSize)
    {
        if (groupSize < 1)
            throw new ArgumentOutOfRangeException(nameof(groupSize), "分组字节数必须大于 0");
        if (data.Length % groupSize != 0)
            throw new ArgumentException($"数据长度 {data.Length} 字节不是分组字节数 {groupSize} 的整数倍", nameof(data));

        var result = new byte[data.Length];
        for (var offset = 0; offset < data.Length; offset += groupSize)
        {
            for (var i = 0; i < groupSize; i++)
                result[offset + i] = data[offset + groupSize - 1 - i];
        }
        return result;
    }

    /// <summary>按字节做位反转（bit reverse）。</summary>
    public static byte[] ReverseBitsPerByte(ReadOnlySpan<byte> data)
    {
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
            result[i] = CrcCalculator.ReflectByte(data[i]);
        return result;
    }

    /// <summary>
    /// 按分组（字）做位反转：组内全部位按逆序排列，等价于逐字节位反转后再翻转组内字节顺序。
    /// 例如 2 字节组 0x12 0x34（大端字 0x1234）→ 0x2C 0x48（0x2C48）。
    /// </summary>
    public static byte[] ReverseBitsPerGroup(ReadOnlySpan<byte> data, int groupSize)
    {
        if (groupSize < 1)
            throw new ArgumentOutOfRangeException(nameof(groupSize), "分组字节数必须大于 0");
        if (data.Length % groupSize != 0)
            throw new ArgumentException($"数据长度 {data.Length} 字节不是分组字节数 {groupSize} 的整数倍", nameof(data));

        var reversedPerByte = ReverseBitsPerByte(data);
        if (groupSize == 1) return reversedPerByte;
        return ReverseByteOrder(reversedPerByte, groupSize);
    }

    /// <summary>按位取反（反码）。</summary>
    public static byte[] BitwiseNot(ReadOnlySpan<byte> data)
    {
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
            result[i] = (byte)~data[i];
        return result;
    }

    /// <summary>按整数二补码取负；bigEndian 指定数据的字节序（多字节整数的最高字节位置）。</summary>
    public static byte[] NegateTwosComplement(ReadOnlySpan<byte> data, bool bigEndian)
    {
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
            result[i] = (byte)~data[i];

        if (bigEndian)
        {
            for (var i = result.Length - 1; i >= 0; i--)
            {
                result[i]++;
                if (result[i] != 0) break;
            }
        }
        else
        {
            for (var i = 0; i < result.Length; i++)
            {
                result[i]++;
                if (result[i] != 0) break;
            }
        }
        return result;
    }
}
