using System.Runtime.InteropServices;

namespace TOfont.Core.Animation;

/// <summary>单帧 BGRA 位图渲染选项（颜色为 0~255 灰度，输出 BGRA 32 位像素）。</summary>
public sealed class FrameRenderOptions
{
    /// <summary>每像素放大倍数（整数），范围 1~16。</summary>
    public int Scale { get; init; } = 1;

    /// <summary>反色：交换背景色与点亮色。</summary>
    public bool Invert { get; init; }

    /// <summary>熄灭像素灰度（未反色时作为背景）。</summary>
    public byte Background { get; init; }

    /// <summary>点亮像素灰度（未反色时作为前景）。</summary>
    public byte Foreground { get; init; } = 255;

    /// <summary>网格线灰度。</summary>
    public byte Grid { get; init; } = 80;

    /// <summary>是否绘制单元格网格线（仅 Scale ≥ 2 时生效）。</summary>
    public bool ShowGrid { get; init; }

    /// <summary>可选洋葱皮帧：其点亮像素以 <see cref="OnionSkin"/> 灰度显示，当前帧像素会覆盖在其上。</summary>
    public AnimationFrame? OnionFrame { get; init; }

    /// <summary>洋葱皮灰度（0~255），默认 96；不受 Invert 交换影响。</summary>
    public byte OnionSkin { get; init; } = 96;
}

/// <summary>渲染后的 BGRA 像素缓冲区及实际像素尺寸。</summary>
public sealed class BgraImage
{
    public byte[] Pixels { get; init; } = [];
    public int Width { get; init; }
    public int Height { get; init; }
}

/// <summary>
/// 单帧位图渲染器（纯逻辑，可在任意线程调用）：
/// 用于 1:1 OLED 预览（Scale=1、无网格）、缩放编辑画板（Scale 1~16、可选网格与反色）以及帧缩略图。
/// </summary>
public static class AnimationFrameRenderer
{
    public const int MinScale = 1;
    public const int MaxScale = 16;
    public const long MaxPixels = 8_000_000;

    /// <summary>按缩放比例渲染完整帧（BGRA）。</summary>
    public static BgraImage Render(AnimationFrame frame, FrameRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Scale is < MinScale or > MaxScale)
            throw new ArgumentOutOfRangeException(nameof(options),
                $"缩放倍数必须在 {MinScale}~{MaxScale} 之间。");
        if (options.Invert && options.Background == options.Foreground)
            throw new ArgumentException("反色时背景色与前景色不能相同。", nameof(options));
        if (options.OnionFrame is { } onion &&
            (onion.Width != frame.Width || onion.Height != frame.Height))
        {
            throw new ArgumentException("洋葱皮帧尺寸必须与当前帧一致。", nameof(options));
        }

        var scale = options.Scale;
        var pixelWidth = checked(frame.Width * scale);
        var pixelHeight = checked(frame.Height * scale);
        if ((long)pixelWidth * pixelHeight > MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(options),
                $"渲染像素数超过上限 {MaxPixels}，请降低缩放倍数。");

        var pixels = new byte[checked(pixelWidth * pixelHeight * 4)];
        var buffer = MemoryMarshal.Cast<byte, uint>(pixels);
        var bg = ToBgra(options.Invert ? options.Foreground : options.Background);
        var fg = ToBgra(options.Invert ? options.Background : options.Foreground);
        buffer.Fill(bg);

        var width = frame.Width;
        var height = frame.Height;

        if (options.OnionFrame is { } onionFrame)
        {
            var onionColor = ToBgra(options.OnionSkin);
            for (var gy = 0; gy < height; gy++)
            {
                for (var gx = 0; gx < width; gx++)
                {
                    if (!onionFrame.Bitmap.GetPixel(gx, gy))
                        continue;
                    var startX = gx * scale;
                    var startRow = gy * scale;
                    for (var row = 0; row < scale; row++)
                        buffer.Slice((startRow + row) * pixelWidth + startX, scale).Fill(onionColor);
                }
            }
        }

        for (var gy = 0; gy < height; gy++)
        {
            for (var gx = 0; gx < width; gx++)
            {
                if (!frame.Bitmap.GetPixel(gx, gy))
                    continue;
                var startX = gx * scale;
                var startRow = gy * scale;
                for (var row = 0; row < scale; row++)
                    buffer.Slice((startRow + row) * pixelWidth + startX, scale).Fill(fg);
            }
        }

        if (options.ShowGrid && scale >= 2)
        {
            var grid = ToBgra(options.Grid);
            // 每个单元格的右边界列与下边界行
            for (var x = scale - 1; x < pixelWidth; x += scale)
            {
                for (var y = 0; y < pixelHeight; y++)
                    buffer[y * pixelWidth + x] = grid;
            }
            for (var y = scale - 1; y < pixelHeight; y += scale)
                buffer.Slice(y * pixelWidth, pixelWidth).Fill(grid);
        }

        return new BgraImage { Pixels = pixels, Width = pixelWidth, Height = pixelHeight };
    }

    /// <summary>
    /// 生成不超过 maxWidth×maxHeight 的缩略图（BGRA）：
    /// 能整数放大时整数放大，否则最近邻缩小。
    /// </summary>
    public static BgraImage RenderThumbnail(AnimationFrame frame, int maxWidth, int maxHeight, bool invert = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (maxWidth is < 1 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(maxWidth));
        if (maxHeight is < 1 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(maxHeight));

        var fit = Math.Min((double)maxWidth / frame.Width, (double)maxHeight / frame.Height);
        if (fit >= 1)
        {
            var scale = Math.Min(MaxScale, (int)Math.Floor(fit));
            return Render(frame, new FrameRenderOptions
            {
                Scale = scale,
                Invert = invert,
                Background = 0,
                Foreground = 255
            });
        }

        var tw = Math.Max(1, (int)Math.Floor(frame.Width * fit));
        var th = Math.Max(1, (int)Math.Floor(frame.Height * fit));
        var pixels = new byte[tw * th * 4];
        var buffer = MemoryMarshal.Cast<byte, uint>(pixels);
        var bg = ToBgra(invert ? (byte)255 : (byte)0);
        var fg = ToBgra(invert ? (byte)0 : (byte)255);
        for (var y = 0; y < th; y++)
        {
            var sy = (int)((long)y * frame.Height / th);
            for (var x = 0; x < tw; x++)
            {
                var sx = (int)((long)x * frame.Width / tw);
                buffer[y * tw + x] = frame.Bitmap.GetPixel(sx, sy) ? fg : bg;
            }
        }
        return new BgraImage { Pixels = pixels, Width = tw, Height = th };
    }

    private static uint ToBgra(byte gray) =>
        0xFF000000u | ((uint)gray << 16) | ((uint)gray << 8) | gray;
}
