namespace TOfont.Core.Models;

/// <summary>
/// 点阵数据 — 承载取模后的二维像素矩阵
/// </summary>
public class DotMatrix
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public DotMatrix(int width, int height)
    {
        ValidateDimensions(width, height);
        Width = width;
        Height = height;
        Data = new byte[GetDataLength(width, height)];
    }

    public DotMatrix(int width, int height, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ValidateDimensions(width, height);
        if (data.Length < GetDataLength(width, height))
            throw new ArgumentException("点阵数据长度不足。", nameof(data));
        Width = width;
        Height = height;
        Data = data;
    }

    public bool GetPixel(int x, int y)
    {
        ValidateCoordinates(x, y);
        var index = y * Width + x;
        return (Data[index / 8] & (1 << (7 - index % 8))) != 0;
    }

    public void SetPixel(int x, int y, bool value)
    {
        ValidateCoordinates(x, y);
        var index = y * Width + x;
        var byteIndex = index / 8;
        var bitMask = (byte)(1 << (7 - index % 8));
        // 无分支位运算：先清除目标位，再根据 value 决定是否置位
        Data[byteIndex] = (byte)((Data[byteIndex] & ~bitMask) | (value ? bitMask : 0));
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        _ = checked(width * height);
    }

    private static int GetDataLength(int width, int height) =>
        checked((checked(width * height) + 7) / 8);

    private void ValidateCoordinates(int x, int y)
    {
        if ((uint)x >= (uint)Width) throw new ArgumentOutOfRangeException(nameof(x));
        if ((uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(y));
    }
}
