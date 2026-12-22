using System.Globalization;
using System.Security.Cryptography;

namespace TOfont.Core.Firmware;

/// <summary>镜像摘要辅助：SHA-256 与 CRC32（IEEE 802.3，多项式 0xEDB88320）。</summary>
public static class FirmwareDigest
{
    private static readonly uint[] Crc32Table = CreateCrc32Table();

    /// <summary>计算字节数据的 SHA-256（小写十六进制）。</summary>
    public static string ComputeSha256(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>计算镜像从最小地址到结束地址展开后的 SHA-256（空洞用 <paramref name="holeFill"/> 填充）。</summary>
    public static string ComputeSha256(FirmwareImage image, byte holeFill = 0x00)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.IsEmpty) return ComputeSha256(ReadOnlySpan<byte>.Empty);
        return ComputeSha256(image.ToDenseBytes(holeFill));
    }

    /// <summary>计算字节数据的 CRC32。</summary>
    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    /// <summary>计算镜像从最小地址到结束地址展开后的 CRC32（空洞用 <paramref name="holeFill"/> 填充）。</summary>
    public static uint ComputeCrc32(FirmwareImage image, byte holeFill = 0x00)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.IsEmpty) return ComputeCrc32(ReadOnlySpan<byte>.Empty);
        return ComputeCrc32(image.ToDenseBytes(holeFill));
    }

    /// <summary>CRC32 的 0x 前缀大写十六进制文本。</summary>
    public static string FormatCrc32(uint crc) => "0x" + crc.ToString("X8", CultureInfo.InvariantCulture);

    private static uint[] CreateCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
