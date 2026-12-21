using System.Runtime.InteropServices;
using TOfont.Core.Models;

namespace TOfont.Core.Rendering;

/// <summary>点阵预览渲染参数（颜色为 0~255 灰度，BGRA 输出）。</summary>
public sealed class DotPreviewOptions
{
    public int Zoom { get; init; } = 8;
    public int? PresetCols { get; init; }
    public int? PresetRows { get; init; }
    public byte Background { get; init; } = 255;
    public byte Dot { get; init; } = 0;
    public byte Border { get; init; } = DotPreviewRenderer.BorderGray;
    public long MaxPixels { get; init; } = DotPreviewRenderer.DefaultMaxPixels;
}

/// <summary>渲染后的 BGRA 像素缓冲区及实际尺寸（缩放可能因像素预算被钳制）。</summary>
public sealed class DotPreviewResult
{
    public byte[] Pixels { get; init; } = [];
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public int EffectiveZoom { get; init; }
    public int Cols { get; init; }
    public int Rows { get; init; }
    public bool ZoomClamped { get; init; }
}

/// <summary>
/// 点阵预览像素渲染器（纯逻辑，可在后台线程调用）。
/// 输出 BGRA 32 位像素，直接供 WriteableBitmap 使用；画布总像素受 MaxPixels 限制防止 OOM。
/// </summary>
public static class DotPreviewRenderer
{
    public const long DefaultMaxPixels = 8_000_000;
    public const byte BorderGray = 140;

    public static DotPreviewResult RenderEmptyGrid(int cols, int rows, DotPreviewOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var layout = CreateCanvas(cols, rows, options);
        DrawGridBorders(layout.Buffer, layout.PixelWidth, layout.PixelHeight, layout.Zoom, ToColor(options.Border));
        return layout.ToResult();
    }

    public static DotPreviewResult RenderMatrix(DotMatrix matrix, DotPreviewOptions options)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        ArgumentNullException.ThrowIfNull(options);
        var cols = options.PresetCols ?? matrix.Width;
        var rows = options.PresetRows ?? matrix.Height;
        var layout = CreateCanvas(cols, rows, options);

        var color = ToColor(options.Dot);
        var maxX = Math.Min(matrix.Width, layout.Cols);
        var maxY = Math.Min(matrix.Height, layout.Rows);
        for (var y = 0; y < maxY; y++)
        {
            for (var x = 0; x < maxX; x++)
            {
                if (matrix.GetPixel(x, y))
                    FillCell(layout.Buffer, layout.PixelWidth, x, y, layout.Zoom, color);
            }
        }
        DrawGridBorders(layout.Buffer, layout.PixelWidth, layout.PixelHeight, layout.Zoom, ToColor(options.Border));
        return layout.ToResult();
    }

    public static DotPreviewResult RenderGlyphs(IReadOnlyList<GlyphInfo> glyphs, DotPreviewOptions options)
    {
        ArgumentNullException.ThrowIfNull(glyphs);
        ArgumentNullException.ThrowIfNull(options);

        var maxFrameW = options.PresetCols ?? 64;
        var maxFrameH = options.PresetRows ?? 64;
        var maxGlyphW = 0;
        var maxGlyphH = 0;
        foreach (var g in glyphs)
        {
            if (g.Character == '\n') continue;
            if (g.Width > maxGlyphW) maxGlyphW = g.Width;
            if (g.Height > maxGlyphH) maxGlyphH = g.Height;
        }
        var hasNormal = false;
        foreach (var g in glyphs)
        {
            if (g.Character != '\n') { hasNormal = true; break; }
        }
        var frameW = hasNormal ? Math.Min(maxGlyphW, maxFrameW) : 16;
        var frameH = hasNormal ? Math.Min(maxGlyphH, maxFrameH) : 16;
        const int gap = 2;
        const int lineGap = 2;

        // 按换行符分行并记录每个字符的单元坐标
        var placements = new List<(GlyphInfo Glyph, DotMatrix Matrix, int Col, int Row)>(glyphs.Count);
        var lineX = 0;
        var lineY = 0;
        var maxLineW = 0;
        var lineCharCount = 0;

        void FinishLine()
        {
            var width = lineCharCount > 0 ? (lineCharCount - 1) * (frameW + gap) + frameW : 0;
            if (width > maxLineW) maxLineW = width;
            lineY += frameH + lineGap;
            lineX = 0;
            lineCharCount = 0;
        }

        foreach (var glyph in glyphs)
        {
            if (glyph.Character == '\n')
            {
                FinishLine();
                continue;
            }
            var matrix = new DotMatrix(glyph.Width, glyph.Height, glyph.DotData);
            placements.Add((glyph, matrix, lineX, lineY));
            lineX += frameW + gap;
            lineCharCount++;
        }
        if (lineCharCount > 0)
            FinishLine();

        var totalCols = options.PresetCols ?? Math.Max(maxLineW, 1);
        var totalRows = options.PresetRows ?? Math.Max(lineY - lineGap, frameH);
        var layout = CreateCanvas(totalCols, totalRows, options);

        var dotColor = ToColor(options.Dot);
        foreach (var (glyph, matrix, col, row) in placements)
        {
            if (glyph.Width <= 0 || glyph.Height <= 0) continue;
            // 居中显示字符，垂直方向偏下（保持原预览布局）
            var offsetX = (frameW - glyph.Width) / 2 - (frameW - glyph.Width) / 4;
            var offsetY = (frameH - glyph.Height) / 2 + (frameH - glyph.Height) / 2;
            var dx = col + offsetX;
            var dy = row + offsetY;
            var minX = Math.Max(col, 0);
            var maxX = Math.Min(col + frameW, layout.Cols);
            var minY = Math.Max(row, 0);
            var maxY = Math.Min(row + frameH, layout.Rows);
            if (minX >= maxX || minY >= maxY) continue;

            for (var py = 0; py < glyph.Height; py++)
            {
                var gy = dy + py;
                if (gy < row || gy >= row + frameH || gy < minY || gy >= maxY) continue;
                for (var px = 0; px < glyph.Width; px++)
                {
                    if (!matrix.GetPixel(px, py)) continue;
                    var gx = dx + px;
                    if (gx < col || gx >= col + frameW || gx < minX || gx >= maxX) continue;
                    FillCell(layout.Buffer, layout.PixelWidth, gx, gy, layout.Zoom, dotColor);
                }
            }
        }

        DrawGridBorders(layout.Buffer, layout.PixelWidth, layout.PixelHeight, layout.Zoom, ToColor(options.Border));
        return layout.ToResult();
    }

    private sealed class CanvasLayout
    {
        public byte[] Pixels = [];
        public Span<uint> Buffer => MemoryMarshal.Cast<byte, uint>(Pixels);
        public int PixelWidth;
        public int PixelHeight;
        public int Cols;
        public int Rows;
        public int Zoom;
        public bool ZoomClamped;

        public DotPreviewResult ToResult() => new()
        {
            Pixels = Pixels,
            PixelWidth = PixelWidth,
            PixelHeight = PixelHeight,
            EffectiveZoom = Zoom,
            Cols = Cols,
            Rows = Rows,
            ZoomClamped = ZoomClamped
        };
    }

    private static CanvasLayout CreateCanvas(int cols, int rows, DotPreviewOptions options)
    {
        var requestedCols = Math.Max(1, cols);
        var requestedRows = Math.Max(1, rows);
        var requestedZoom = Math.Max(1, options.Zoom);
        var maxPixels = options.MaxPixels > 0 ? options.MaxPixels : DefaultMaxPixels;
        var zoom = requestedZoom;
        var finalCols = requestedCols;
        var finalRows = requestedRows;

        while (zoom > 1 && (long)finalCols * finalRows * zoom * zoom > maxPixels)
            zoom /= 2;

        if ((long)finalCols * finalRows * zoom * zoom > maxPixels)
        {
            // 极端画布：在最小缩放下仍超限时按比例缩小网格
            var factor = Math.Sqrt((double)maxPixels / ((long)finalCols * finalRows * zoom * zoom));
            finalCols = Math.Max(1, (int)(finalCols * factor));
            finalRows = Math.Max(1, (int)(finalRows * factor));
            while ((long)finalCols * finalRows * zoom * zoom > maxPixels && (finalCols > 1 || finalRows > 1))
            {
                if (finalCols >= finalRows && finalCols > 1) finalCols--;
                else if (finalRows > 1) finalRows--;
                else break;
            }
        }

        var pixelWidth = checked(finalCols * zoom);
        var pixelHeight = checked(finalRows * zoom);
        var pixels = new byte[checked(pixelWidth * pixelHeight * 4)];
        var buffer = MemoryMarshal.Cast<byte, uint>(pixels);
        buffer.Fill(ToColor(options.Background));

        return new CanvasLayout
        {
            Pixels = pixels,
            PixelWidth = pixelWidth,
            PixelHeight = pixelHeight,
            Cols = finalCols,
            Rows = finalRows,
            Zoom = zoom,
            ZoomClamped = zoom != requestedZoom || finalCols != requestedCols || finalRows != requestedRows
        };
    }

    private static uint ToColor(byte gray) =>
        0xFF000000u | ((uint)gray << 16) | ((uint)gray << 8) | gray;

    private static void FillCell(Span<uint> buffer, int pixelWidth, int gx, int gy, int zoom, uint color)
    {
        var startX = gx * zoom;
        var startRow = gy * zoom;
        for (var row = 0; row < zoom; row++)
            buffer.Slice((startRow + row) * pixelWidth + startX, zoom).Fill(color);
    }

    private static void DrawGridBorders(Span<uint> buffer, int pixelWidth, int pixelHeight, int zoom, uint color)
    {
        // 垂直网格线：左边界 x=0 与每个单元格右边 x=(k+1)*zoom-1
        DrawVerticalLine(buffer, pixelWidth, pixelHeight, 0, color);
        for (var x = zoom - 1; x < pixelWidth; x += zoom)
            DrawVerticalLine(buffer, pixelWidth, pixelHeight, x, color);

        // 水平网格线：上边界 y=0 与每个单元格下边 y=(k+1)*zoom-1
        DrawHorizontalLine(buffer, pixelWidth, 0, color);
        for (var y = zoom - 1; y < pixelHeight; y += zoom)
            DrawHorizontalLine(buffer, pixelWidth, y, color);
    }

    private static void DrawVerticalLine(Span<uint> buffer, int pixelWidth, int pixelHeight, int x, uint color)
    {
        for (var y = 0; y < pixelHeight; y++)
            buffer[y * pixelWidth + x] = color;
    }

    private static void DrawHorizontalLine(Span<uint> buffer, int pixelWidth, int y, uint color)
    {
        buffer.Slice(y * pixelWidth, pixelWidth).Fill(color);
    }
}
