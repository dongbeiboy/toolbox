using System.Text;
using SkiaSharp;

namespace TOfont.Core.Animation;

/// <summary>
/// 动画预览图导出：单帧 PNG（SkiaSharp）与多帧动画 GIF（内置 GIF89a + LZW 编码）。
/// 单色 OLED 输出默认黑底白点；<c>invert</c> 为 true 时交换背景/点亮色。
/// </summary>
public static class AnimationImageExporter
{
    public const int MinPngScale = 1;
    public const int MaxPngScale = 16;

    /// <summary>
    /// 将单帧编码为 PNG。倍率按帧内像素整数放大（最近邻），可选画网格。
    /// </summary>
    public static byte[] EncodePng(AnimationFrame frame, int scale = 1, bool invert = false, bool showGrid = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (scale is < MinPngScale or > MaxPngScale)
            throw new ArgumentOutOfRangeException(nameof(scale),
                $"PNG 放大倍率必须在 {MinPngScale}~{MaxPngScale} 之间。");
        var pixelWidth = checked(frame.Width * scale);
        var pixelHeight = checked(frame.Height * scale);
        if ((long)pixelWidth * pixelHeight > AnimationFrameRenderer.MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(scale),
                $"导出像素数超过上限 {AnimationFrameRenderer.MaxPixels}，请降低 PNG 倍率。");

        var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);

        var background = invert ? SKColors.White : SKColors.Black;
        var foreground = invert ? SKColors.Black : SKColors.White;
        canvas.Clear(background);

        using var dotPaint = new SKPaint
        {
            Color = foreground,
            Style = SKPaintStyle.Fill,
            IsAntialias = false
        };
        for (var y = 0; y < frame.Height; y++)
        {
            var x = 0;
            while (x < frame.Width)
            {
                if (!frame.Bitmap.GetPixel(x, y))
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < frame.Width && frame.Bitmap.GetPixel(x, y))
                    x++;
                canvas.DrawRect(new SKRect(start * scale, y * scale, x * scale, (y + 1) * scale), dotPaint);
            }
        }

        if (showGrid && scale >= 2)
        {
            using var gridPaint = new SKPaint
            {
                Color = invert ? new SKColor(180, 180, 180) : new SKColor(64, 64, 64),
                Style = SKPaintStyle.Fill,
                IsAntialias = false
            };
            for (var x = scale - 1; x < pixelWidth; x += scale)
                canvas.DrawRect(x, 0, 1, pixelHeight, gridPaint);
            for (var y = scale - 1; y < pixelHeight; y += scale)
                canvas.DrawRect(0, y, pixelWidth, 1, gridPaint);
        }

        canvas.Flush();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data == null)
            throw new InvalidOperationException("PNG 编码失败。");
        return data.ToArray();
    }

    /// <summary>
    /// 将整个动画工程编码为 GIF89a 动画（全画布帧、二色全局调色板、内置 LZW）。
    /// 每帧时长换算为 GIF 的 10 ms 单位（四舍五入，至少 10 ms）；<paramref name="loop"/> 为 true 时无限循环。
    /// </summary>
    public static byte[] EncodeGif(AnimationProject project, bool invert = false, bool loop = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.FrameCount == 0)
            throw new ArgumentException("工程至少需要一帧。", nameof(project));

        var width = project.Width;
        var height = project.Height;
        if (width is < 1 or > ushort.MaxValue || height is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(project), "GIF 尺寸超出范围。");

        (byte R, byte G, byte B) background = invert ? ((byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0);
        (byte R, byte G, byte B) foreground = invert ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);

        using var ms = new MemoryStream();
        void U8(byte value) => ms.WriteByte(value);
        void U16(int value)
        {
            ms.WriteByte((byte)(value & 0xFF));
            ms.WriteByte((byte)((value >> 8) & 0xFF));
        }

        // Header + Logical Screen Descriptor（GCT 2 色：背景 0 / 点亮 1）
        ms.Write(Encoding.ASCII.GetBytes("GIF89a"));
        U16(width);
        U16(height);
        U8(0xF0); // GCT flag=1, color resolution=8, sort=0, GCT size=0 (2 entries)
        U8(0);    // background color index
        U8(0);    // pixel aspect ratio
        U8(background.R); U8(background.G); U8(background.B);
        U8(foreground.R); U8(foreground.G); U8(foreground.B);

        if (loop)
        {
            // NETSCAPE2.0 application extension: loop count 0 = infinite
            U8(0x21); U8(0xFF); U8(0x0B);
            ms.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            U8(0x03); U8(0x01); U16(0); U8(0x00);
        }

        const int minCodeSize = 2; // 2-color palette -> min code size = max(2, bits)
        var indices = new byte[width * height];
        foreach (var frame in project.Frames)
        {
            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                    indices[rowOffset + x] = frame.Bitmap.GetPixel(x, y) ? (byte)1 : (byte)0;
            }

            var delay = Math.Clamp((int)Math.Round(frame.DurationMs / 10.0, MidpointRounding.AwayFromZero),
                1, ushort.MaxValue);
            // Graphic Control Extension: disposal=1（不处置），无透明色、无用户输入
            U8(0x21); U8(0xF9); U8(0x04); U8(0x04);
            U16(delay);
            U8(0);
            U8(0);

            // Image Descriptor: 全画布帧、无局部色表、非隔行
            U8(0x2C);
            U16(0); U16(0); U16(width); U16(height);
            U8(0);

            var lzw = EncodeLzw(indices, minCodeSize);
            U8(minCodeSize);
            for (var offset = 0; offset < lzw.Length; offset += 255)
            {
                var len = Math.Min(255, lzw.Length - offset);
                U8((byte)len);
                ms.Write(lzw, offset, len);
            }
            U8(0x00);
        }

        U8(0x3B); // trailer
        return ms.ToArray();
    }

    /// <summary>GIF 变长 LZW 编码（LSB-first）。</summary>
    private static byte[] EncodeLzw(byte[] indices, int minCodeSize)
    {
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var codeSize = minCodeSize + 1;
        var nextCode = endCode + 1;
        const int maxCodeTable = 4096;

        var dictionary = new Dictionary<int, int>();
        var bytes = new List<byte>(indices.Length);
        var bitBuffer = 0;
        var bitCount = 0;

        void WriteRaw(int code, int bits)
        {
            bitBuffer |= (code & ((1 << bits) - 1)) << bitCount;
            bitCount += bits;
            while (bitCount >= 8)
            {
                bytes.Add((byte)(bitBuffer & 0xFF));
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        // 与经典 GIF 编码器一致：先按当前位宽写出码字，再根据字典计数为下一个码字增宽
        void WriteData(int code)
        {
            WriteRaw(code, codeSize);
            if (nextCode > (1 << codeSize) - 1 && codeSize < 12)
                codeSize++;
        }

        WriteRaw(clearCode, codeSize);
        if (indices.Length == 0)
        {
            WriteRaw(endCode, codeSize);
            if (bitCount > 0) bytes.Add((byte)(bitBuffer & 0xFF));
            return bytes.ToArray();
        }

        var prefix = (int)indices[0];
        for (var i = 1; i < indices.Length; i++)
        {
            var suffix = (int)indices[i];
            var key = (prefix << 8) | suffix;
            if (dictionary.TryGetValue(key, out var found))
            {
                prefix = found;
                continue;
            }

            WriteData(prefix);
            if (nextCode < maxCodeTable)
            {
                dictionary[key] = nextCode++;
            }
            else
            {
                WriteRaw(clearCode, codeSize);
                dictionary.Clear();
                codeSize = minCodeSize + 1;
                nextCode = endCode + 1;
            }
            prefix = suffix;
        }

        WriteData(prefix);
        WriteRaw(endCode, codeSize);
        if (bitCount > 0)
            bytes.Add((byte)(bitBuffer & 0xFF));
        return bytes.ToArray();
    }
}
