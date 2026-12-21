using TOfont.Core.Formatting;
using TOfont.Core.Models;
using TOfont.Core.Rendering;
using Xunit;

namespace TOfont.Tests;

public class DotPreviewRendererTests
{
    private static (byte b, byte g, byte r, byte a) Pixel(DotPreviewResult result, int x, int y)
    {
        var offset = (y * result.PixelWidth + x) * 4;
        return (result.Pixels[offset], result.Pixels[offset + 1], result.Pixels[offset + 2], result.Pixels[offset + 3]);
    }

    private static GlyphInfo MakeGlyph(char ch, int width, int height, params (int x, int y)[] dots)
    {
        var matrix = new DotMatrix(width, height);
        foreach (var (x, y) in dots)
            matrix.SetPixel(x, y, true);
        return new GlyphInfo { Character = ch, Width = width, Height = height, DotData = matrix.Data };
    }

    [Fact]
    public void RenderEmptyGrid_DrawsBackgroundAndBorders()
    {
        var result = DotPreviewRenderer.RenderEmptyGrid(2, 2, new DotPreviewOptions
        {
            Zoom = 4,
            Background = 255,
            Border = 140
        });

        Assert.Equal(8, result.PixelWidth);
        Assert.Equal(8, result.PixelHeight);
        Assert.Equal(4, result.EffectiveZoom);
        Assert.False(result.ZoomClamped);
        Assert.Equal(8 * 8 * 4, result.Pixels.Length);

        Assert.Equal((255, 255, 255, 255), Pixel(result, 1, 1));
        Assert.Equal((255, 255, 255, 255), Pixel(result, 4, 4));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 0, 1));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 3, 1));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 7, 4));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 4, 3));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 4, 7));
    }

    [Fact]
    public void RenderMatrix_FillsDotsThenBordersOverwriteEdges()
    {
        var matrix = new DotMatrix(1, 1);
        matrix.SetPixel(0, 0, true);

        var result = DotPreviewRenderer.RenderMatrix(matrix, new DotPreviewOptions
        {
            Zoom = 4,
            PresetCols = 2,
            PresetRows = 1,
            Background = 255,
            Dot = 0,
            Border = 140
        });

        Assert.Equal(8, result.PixelWidth);
        Assert.Equal(4, result.PixelHeight);

        // 字形点亮格：内部像素为前景色，边缘被网格线覆盖
        Assert.Equal((0, 0, 0, 255), Pixel(result, 1, 1));
        Assert.Equal((0, 0, 0, 255), Pixel(result, 2, 2));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 0, 1));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 3, 1));
        Assert.Equal((140, 140, 140, 255), Pixel(result, 1, 3));

        // 第二个单元格没有点阵数据
        Assert.Equal((255, 255, 255, 255), Pixel(result, 5, 1));
    }

    [Fact]
    public void RenderGlyphs_LayoutsLinesWithGapAndSkipsNewline()
    {
        var glyphs = new[]
        {
            MakeGlyph('A', 2, 2, (0, 0)),
            new GlyphInfo { Character = '\n', Width = 0, Height = 0, DotData = [] },
            MakeGlyph('B', 2, 2, (1, 0))
        };

        var result = DotPreviewRenderer.RenderGlyphs(glyphs, new DotPreviewOptions
        {
            Zoom = 4,
            Background = 255,
            Dot = 0,
            Border = 140
        });

        // 两行两列：行高 2 + 间隔 2 + 行高 2 = 6 格，宽 2 格
        Assert.Equal(8, result.PixelWidth);
        Assert.Equal(24, result.PixelHeight);
        Assert.Equal(2, result.Cols);
        Assert.Equal(6, result.Rows);

        // A 在 (0,0) 单元：(0,0) 像素 → 内部 (1,1) 为前景色
        Assert.Equal((0, 0, 0, 255), Pixel(result, 1, 1));
        // B 在 (0,4) 单元，点亮 (1,0) 像素 → 单元 (1,4) 内部 (5,17) 为前景色
        Assert.Equal((0, 0, 0, 255), Pixel(result, 5, 17));
        // 间隔行（第 2 行）为空背景
        Assert.Equal((255, 255, 255, 255), Pixel(result, 1, 9));
        // 未点亮的单元格
        Assert.Equal((255, 255, 255, 255), Pixel(result, 5, 1));
    }

    [Fact]
    public void RenderEmptyGrid_ClampsZoomWithinPixelBudget()
    {
        var result = DotPreviewRenderer.RenderEmptyGrid(100, 100, new DotPreviewOptions
        {
            Zoom = 16,
            MaxPixels = 100_000
        });

        Assert.True(result.ZoomClamped);
        Assert.Equal(2, result.EffectiveZoom);
        Assert.Equal(200, result.PixelWidth);
        Assert.Equal(200, result.PixelHeight);
        Assert.Equal(200 * 200 * 4, result.Pixels.Length);
    }

    [Fact]
    public void RenderEmptyGrid_ShrinksGridIfMinimumZoomStillExceedsBudget()
    {
        var result = DotPreviewRenderer.RenderEmptyGrid(100, 100, new DotPreviewOptions
        {
            Zoom = 1,
            MaxPixels = 100
        });

        Assert.True(result.ZoomClamped);
        Assert.Equal(1, result.EffectiveZoom);
        Assert.Equal(10, result.Cols);
        Assert.Equal(10, result.Rows);
        Assert.Equal(10 * 10 * 4, result.Pixels.Length);
    }
}

public class FontLibCodeGeneratorTests
{
    [Fact]
    public void Generate_UsesUint32OffsetTableBeyondUint16Range()
    {
        var data = new byte[32];
        var glyphs = Enumerable.Range(0, 2500)
            .Select(i => new FontLibGlyph((char)(0x4E00 + i), 16, 16, data))
            .ToList();

        var code = FontLibCodeGenerator.Generate("Microsoft YaHei", 16, glyphs, useHex: true);

        Assert.Contains("static const uint32_t font_Microsoft_YaHei_index[2500][3]", code);
        Assert.DoesNotContain("uint16_t", code);
        // 第 2500 个字形偏移 2499×32 = 79968，超过 uint16 范围
        Assert.Contains("{79968, 16, 16}, // [2499]", code);
        Assert.Contains("总字节: 80000", code);
        Assert.Contains("U+4E00", code);
        Assert.Contains($"U+{(0x4E00 + 2499):X4}", code);
        Assert.Contains("0x00", code);
    }

    [Fact]
    public void Generate_CodepointCommentAlwaysHex_WhenOutputBytesAreDecimal()
    {
        var glyphs = new[] { new FontLibGlyph('你', 16, 16, [1, 255]) };

        var code = FontLibCodeGenerator.Generate("SimSun", 16, glyphs, useHex: false);

        Assert.Contains("'你' = U+4F60", code);
        Assert.Contains("{0, 16, 16}", code);
        Assert.Contains("1, 255", code);
        Assert.DoesNotContain("0x", code);
        Assert.DoesNotContain("U+20320", code);
    }

    [Fact]
    public void Generate_WrapsDataArrayEverySixteenBytes()
    {
        var data = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        var glyphs = new[] { new FontLibGlyph('A', 8, 8, data) };

        var code = FontLibCodeGenerator.Generate("f", 8, glyphs, useHex: true);
        var lines = code.Replace("\r\n", "\n").Split('\n');

        var firstLine = lines.First(line => line.StartsWith("    0x00, 0x01"));
        Assert.Contains("0x0F", firstLine);
        Assert.DoesNotContain("0x10", firstLine);

        var secondLine = lines.First(line => line.StartsWith("    0x10"));
        Assert.Equal("    0x10, 0x11, 0x12, 0x13", secondLine);
    }
}
