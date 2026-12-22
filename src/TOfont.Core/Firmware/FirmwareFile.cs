using System.Text;

namespace TOfont.Core.Firmware;

/// <summary>支持的固件文件格式</summary>
public enum FirmwareFormat
{
    /// <summary>原始二进制，可指定基地址</summary>
    Binary,
    /// <summary>Intel HEX（.hex/.ihx/.ihex）</summary>
    IntelHex,
    /// <summary>Motorola S-record（.s19/.srec/.s28/.s37/.mot）</summary>
    SRecord
}

/// <summary>固件文件读写与格式识别辅助。</summary>
public static class FirmwareFile
{
    public static string GetFormatName(FirmwareFormat format) => format switch
    {
        FirmwareFormat.Binary => "BIN",
        FirmwareFormat.IntelHex => "Intel HEX",
        FirmwareFormat.SRecord => "S19",
        _ => format.ToString()
    };

    /// <summary>根据扩展名与内容识别格式：已知扩展名优先，未知扩展名按内容嗅探，否则视为 BIN。</summary>
    public static FirmwareFormat DetectFormat(string path, ReadOnlySpan<byte> data)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".hex":
            case ".ihx":
            case ".ihex":
                return FirmwareFormat.IntelHex;
            case ".s19":
            case ".srec":
            case ".s28":
            case ".s37":
            case ".mot":
                return FirmwareFormat.SRecord;
            case ".bin":
            case ".rom":
            case ".img":
            case ".fw":
                return FirmwareFormat.Binary;
        }
        return DetectFormat(data);
    }

    /// <summary>根据文件内容嗅探格式：以 ':' 开头视为 Intel HEX，以 'S' + 类型数字开头视为 S-record，否则为 BIN。</summary>
    public static FirmwareFormat DetectFormat(ReadOnlySpan<byte> data)
    {
        var i = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            i = 3;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i < data.Length)
        {
            if (data[i] == (byte)':') return FirmwareFormat.IntelHex;
            if ((data[i] == (byte)'S' || data[i] == (byte)'s') &&
                i + 1 < data.Length && data[i + 1] is >= (byte)'0' and <= (byte)'9')
                return FirmwareFormat.SRecord;
        }
        return FirmwareFormat.Binary;
    }

    /// <summary>从字节内容解析镜像（HEX/S19 会忽略 <paramref name="baseAddress"/>；BIN 以其作为基地址）。</summary>
    public static FirmwareImage Parse(byte[] data, FirmwareFormat format, ulong baseAddress = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        return format switch
        {
            FirmwareFormat.IntelHex => IntelHex.Parse(DecodeText(data)),
            FirmwareFormat.SRecord => SRecord.Parse(DecodeText(data)),
            _ => FirmwareImage.FromBytes(data, baseAddress)
        };
    }

    /// <summary>读取文件并解析为镜像。未指定格式时自动识别。</summary>
    public static FirmwareImage Load(string path, ulong baseAddress = 0, FirmwareFormat? format = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var data = File.ReadAllBytes(path);
        var actual = format ?? DetectFormat(path, data);
        return Parse(data, actual, baseAddress);
    }

    /// <summary>
    /// 保存镜像到文件。BIN 按 [最小地址, 结束地址) 展开并用 <paramref name="holeFill"/> 填补空洞；
    /// HEX/S19 保留稀疏地址信息。
    /// </summary>
    public static void Save(
        string path,
        FirmwareImage image,
        FirmwareFormat format,
        int bytesPerRecord = 16,
        byte holeFill = 0x00,
        SRecordAddressSize addressSize = SRecordAddressSize.Auto,
        ulong? startAddress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(image);
        switch (format)
        {
            case FirmwareFormat.IntelHex:
                File.WriteAllText(path, IntelHex.Write(image, bytesPerRecord, startAddress), new UTF8Encoding(false));
                break;
            case FirmwareFormat.SRecord:
                File.WriteAllText(path, SRecord.Write(image, bytesPerRecord, addressSize, startAddress), new UTF8Encoding(false));
                break;
            default:
                File.WriteAllBytes(path, image.ToDenseBytes(holeFill));
                break;
        }
    }

    private static string DecodeText(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }
}
