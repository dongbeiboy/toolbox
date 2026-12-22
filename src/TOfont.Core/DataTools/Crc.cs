namespace TOfont.Core.DataTools;

/// <summary>CRC 算法参数（宽度 1~64 位，常规表示的多项式）。</summary>
public readonly record struct CrcParameters(
    int Width,
    ulong Polynomial,
    ulong InitialValue,
    ulong XorOutput,
    bool ReflectInput,
    bool ReflectOutput)
{
    /// <summary>当前宽度对应的位掩码。</summary>
    public ulong Mask => Width switch
    {
        <= 0 => 0,
        >= 64 => ulong.MaxValue,
        _ => (1UL << Width) - 1,
    };

    /// <summary>校验参数范围，不合法时抛出带说明的参数异常。</summary>
    public void Validate()
    {
        if (Width < 1 || Width > 64)
            throw new ArgumentOutOfRangeException(nameof(Width), $"CRC 宽度必须在 1~64 位之间（当前 {Width}）");
        var mask = Mask;
        if ((Polynomial & ~mask) != 0)
            throw new ArgumentOutOfRangeException(nameof(Polynomial), $"多项式 0x{Polynomial:X} 超出 {Width} 位范围");
        if ((InitialValue & ~mask) != 0)
            throw new ArgumentOutOfRangeException(nameof(InitialValue), $"初值 0x{InitialValue:X} 超出 {Width} 位范围");
        if ((XorOutput & ~mask) != 0)
            throw new ArgumentOutOfRangeException(nameof(XorOutput), $"结果异或 0x{XorOutput:X} 超出 {Width} 位范围");
    }
}

/// <summary>常见 CRC 预设。</summary>
public sealed class CrcPreset
{
    public CrcPreset(string id, string name, CrcParameters parameters, ulong check)
    {
        Id = id;
        Name = name;
        Parameters = parameters;
        Check = check;
    }

    public string Id { get; }
    public string Name { get; }
    public CrcParameters Parameters { get; }

    /// <summary>标准校验值：ASCII "123456789" 的 CRC 结果。</summary>
    public ulong Check { get; }

    public string CheckHex => CrcCalculator.FormatHex(Check, Parameters.Width);
}

/// <summary>CRC 预设目录。</summary>
public static class CrcPresets
{
    public static IReadOnlyList<CrcPreset> All { get; } =
    [
        new("crc8", "CRC-8", new CrcParameters(8, 0x07, 0x00, 0x00, false, false), 0xF4),
        new("crc8-maxim", "CRC-8/MAXIM", new CrcParameters(8, 0x31, 0x00, 0x00, true, true), 0xA1),
        new("crc16-modbus", "CRC-16/MODBUS", new CrcParameters(16, 0x8005, 0xFFFF, 0x0000, true, true), 0x4B37),
        new("crc16-ccitt-false", "CRC-16/CCITT-FALSE", new CrcParameters(16, 0x1021, 0xFFFF, 0x0000, false, false), 0x29B1),
        new("crc16-xmodem", "CRC-16/XMODEM", new CrcParameters(16, 0x1021, 0x0000, 0x0000, false, false), 0x31C3),
        new("crc32", "CRC-32", new CrcParameters(32, 0x04C11DB7, 0xFFFFFFFF, 0xFFFFFFFF, true, true), 0xCBF43926),
        new("crc32c", "CRC-32C", new CrcParameters(32, 0x1EDC6F41, 0xFFFFFFFF, 0xFFFFFFFF, true, true), 0xE3069283),
    ];

    public static CrcPreset? Find(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>CRC 计算、附加与校验。</summary>
public static class CrcCalculator
{
    /// <summary>计算 CRC（MSB 优先与 LSB 优先统一由输入/输出反射控制）。</summary>
    public static ulong Compute(ReadOnlySpan<byte> data, CrcParameters parameters)
    {
        parameters.Validate();
        var width = parameters.Width;
        var mask = parameters.Mask;
        var topBit = 1UL << (width - 1);
        var polynomial = parameters.Polynomial & mask;
        var register = parameters.InitialValue & mask;

        foreach (var raw in data)
        {
            var b = parameters.ReflectInput ? ReflectByte(raw) : raw;
            for (var bitIndex = 7; bitIndex >= 0; bitIndex--)
            {
                var inputBit = ((b >> bitIndex) & 1) != 0;
                var top = (register & topBit) != 0;
                register = (register << 1) & mask;
                if (top ^ inputBit)
                    register ^= polynomial;
            }
        }

        if (parameters.ReflectOutput)
            register = ReflectBits(register, width);
        return (register ^ parameters.XorOutput) & mask;
    }

    /// <summary>CRC 宽度占用的字节数（向上取整）。</summary>
    public static int WidthBytes(int width)
    {
        if (width < 1 || width > 64)
            throw new ArgumentOutOfRangeException(nameof(width), "CRC 宽度必须在 1~64 位之间");
        return (width + 7) / 8;
    }

    /// <summary>按宽度格式化 CRC 十六进制值。</summary>
    public static string FormatHex(ulong value, int width)
    {
        if (width < 1 || width > 64)
            throw new ArgumentOutOfRangeException(nameof(width), "CRC 宽度必须在 1~64 位之间");
        var digits = (width + 3) / 4;
        return "0x" + value.ToString("X" + digits);
    }

    /// <summary>把 CRC 值按大端或小端编码为字节（非整字节宽度在字节内按数值右对齐）。</summary>
    public static byte[] GetCrcBytes(ulong crc, int width, bool bigEndian)
    {
        var count = WidthBytes(width);
        var bytes = new byte[count];
        for (var i = 0; i < count; i++)
        {
            var b = (byte)(crc >> (8 * i));
            if (bigEndian) bytes[count - 1 - i] = b;
            else bytes[i] = b;
        }
        return bytes;
    }

    /// <summary>返回在数据末尾附加 CRC 后的新字节数组。</summary>
    public static byte[] Append(ReadOnlySpan<byte> data, CrcParameters parameters, bool bigEndian)
    {
        var crc = Compute(data, parameters);
        var crcBytes = GetCrcBytes(crc, parameters.Width, bigEndian);
        var result = new byte[data.Length + crcBytes.Length];
        data.CopyTo(result);
        crcBytes.CopyTo(result, data.Length);
        return result;
    }

    /// <summary>校验数据末尾附带的 CRC。数据长度不足时抛出 <see cref="ArgumentException"/>。</summary>
    public static bool Verify(
        ReadOnlySpan<byte> dataWithCrc,
        CrcParameters parameters,
        bool bigEndian,
        out ulong expected,
        out ulong computed)
    {
        parameters.Validate();
        var count = WidthBytes(parameters.Width);
        if (dataWithCrc.Length < count)
            throw new ArgumentException(
                $"数据长度 {dataWithCrc.Length} 字节不足以包含 {parameters.Width} 位 CRC（需要末尾 {count} 字节）",
                nameof(dataWithCrc));

        var payload = dataWithCrc[..^count];
        var tail = dataWithCrc[^count..];
        computed = Compute(payload, parameters);

        expected = 0;
        if (bigEndian)
        {
            foreach (var b in tail)
                expected = (expected << 8) | b;
        }
        else
        {
            for (var i = tail.Length - 1; i >= 0; i--)
                expected = (expected << 8) | tail[i];
        }
        expected &= parameters.Mask;
        return expected == computed;
    }

    internal static byte ReflectByte(byte value)
    {
        value = (byte)(((value & 0xF0) >> 4) | ((value & 0x0F) << 4));
        value = (byte)(((value & 0xCC) >> 2) | ((value & 0x33) << 2));
        value = (byte)(((value & 0xAA) >> 1) | ((value & 0x55) << 1));
        return value;
    }

    internal static ulong ReflectBits(ulong value, int width)
    {
        ulong result = 0;
        for (var i = 0; i < width; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }
        return result;
    }
}
