using System.Text;
using TOfont.Core.Extraction;
using TOfont.Core.Formatting;
using TOfont.Core.Models;
using TOfont.Core.Parsing;
using Xunit;

namespace TOfont.Tests;

public class PtlReaderTests
{
    [Fact]
    public void Read_AscPtl_PreservesEveryByteEntry()
    {
        // 按 PCtoLCD ASC.PTL 格式在临时目录构造：单字节码表（含控制码）
        var bytes = new List<byte>(130) { 0x20 };
        for (var b = 0x01; b <= 0x09; b++) bytes.Add((byte)b);
        bytes.Add(0x20);
        bytes.Add(0x20);
        for (var b = 0x0A; b <= 0x7F; b++) bytes.Add((byte)b);

        var path = WriteTemp(bytes.ToArray());
        try
        {
            var entries = new PtlReader().Read(path);

            Assert.Equal(130, entries.Length);
            Assert.All(entries, e => Assert.Equal(1, e.Length));
            Assert.Equal(" ", entries[0]);
            Assert.Equal("\u0001", entries[1]);
            Assert.Equal("\n", entries[12]);
            Assert.Equal(" ", entries[10]);
            Assert.Equal(" ", entries[11]);
            Assert.Equal("\u007F", entries[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_Gb2312Ptl_SkipsUndefinedAndWhitespace()
    {
        // 用 CP936 生成双字节 CRLF 码表，覆盖 GBK 全部合法双字节序列（含全角空格与私用区）
        var codec = Encoding.GetEncoding(936,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var bytes = new List<byte>();
        var validCount = 0;
        for (var lead = 0x81; lead <= 0xFE; lead++)
        {
            for (var trail = 0x40; trail <= 0xFE; trail++)
            {
                if (trail == 0x7F) continue;
                var pair = new byte[] { (byte)lead, (byte)trail };
                string decoded;
                try
                {
                    decoded = codec.GetString(pair);
                }
                catch (DecoderFallbackException)
                {
                    continue;
                }
                if (decoded.Length != 1) continue;
                bytes.Add((byte)lead);
                bytes.Add((byte)trail);
                bytes.Add(0x0D);
                bytes.Add(0x0A);
                validCount++;
            }
        }
        Assert.True(validCount > 7000, $"生成的码表仅 {validCount} 个合法双字节序列");

        var path = WriteTemp(bytes.ToArray());
        try
        {
            var entries = new PtlReader().Read(path);

            Assert.True(entries.Length > 7000, $"仅解析出 {entries.Length} 个字符");
            Assert.All(entries, e =>
            {
                Assert.Equal(1, e.Length);
                var ch = e[0];
                Assert.False(char.IsWhiteSpace(ch));
                Assert.False(ch is >= '\uE000' and <= '\uF8FF', $"出现 PUA 字符 U+{(int)ch:X4}");
                Assert.NotEqual('\uFFFD', ch);
            });
            Assert.Contains("啊", entries);
            Assert.Contains("、", entries);
            Assert.DoesNotContain("　", entries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_Gb2312Ptl_ThrowsOnOddSegment()
    {
        var path = WriteTemp([0xB0, 0xA1, 0x0D, 0x0A, 0xB0, 0x0D, 0x0A]);
        try
        {
            Assert.Throws<InvalidDataException>(() => new PtlReader().Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_Utf8TextWithCrLf_IsNotTreatedAsGb2312Table()
    {
        var path = WriteTemp(Encoding.UTF8.GetBytes("你好\r\n世界"));
        try
        {
            var entries = new PtlReader().Read(path);
            Assert.Equal(["你好", "世界"], entries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_Utf8WithBom_SkipsCommentsAndBlankLines()
    {
        var payload = Encoding.UTF8.GetBytes("# 注释\nAB\n\n  CD  \r\nEF");
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. payload];
        var path = WriteTemp(withBom);
        try
        {
            var entries = new PtlReader().Read(path);
            Assert.Equal(["AB", "CD", "EF"], entries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_GbkTextWithoutCrLf_FallsBackToGb18030()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = WriteTemp(Encoding.GetEncoding(936).GetBytes("你好\n世界"));
        try
        {
            var entries = new PtlReader().Read(path);
            Assert.Equal(["你好", "世界"], entries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tofont-ptl-{Guid.NewGuid():N}.ptl");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}

public class DotMatrixConverterTests
{
    private static DotMatrix SolidMatrix(int width, int height)
    {
        var matrix = new DotMatrix(width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            matrix.SetPixel(x, y, true);
        return matrix;
    }

    [Fact]
    public void Convert_RowMajor_MatchesSourceWhenLsbLitMSB()
    {
        var matrix = new DotMatrix(8, 2);
        matrix.SetPixel(0, 0, true);
        matrix.SetPixel(7, 0, true);
        matrix.SetPixel(3, 1, true);

        var result = DotMatrixConverter.Convert(matrix.Data, 8, 2, ScanMode.RowMajor, true, true);

        Assert.Equal([0b1000_0001, 0b0001_0000], result);
    }

    [Fact]
    public void Convert_ColumnMajor_ReordersByColumn()
    {
        var matrix = new DotMatrix(4, 8);
        matrix.SetPixel(0, 0, true);
        matrix.SetPixel(1, 7, true);

        var result = DotMatrixConverter.Convert(matrix.Data, 4, 8, ScanMode.ColumnMajor, true, true);

        // 每列 8 位为一字节：第 1 列 bit7=1 → 0x80，第 2 列 bit0=1 → 0x01，其余列全 0
        Assert.Equal([0b1000_0000, 0b0000_0001, 0x00, 0x00], result);
    }

    [Fact]
    public void Convert_RowProgressive_PadsWithZeroForLitIs1()
    {
        var matrix = SolidMatrix(10, 2);

        var result = DotMatrixConverter.Convert(matrix.Data, 10, 2, ScanMode.RowProgressive, true, true);

        Assert.Equal([0xFF, 0xFF, 0xC0, 0xC0], result);
    }

    [Fact]
    public void Convert_RowProgressive_PadsWithBackgroundForNegativeCode()
    {
        var matrix = SolidMatrix(10, 2);

        var result = DotMatrixConverter.Convert(matrix.Data, 10, 2, ScanMode.RowProgressive, true, false);

        // 阴码（点亮=0）：真实像素输出 0，越界补位按背景 1 填充
        Assert.Equal([0x00, 0x00, 0x3F, 0x3F], result);
    }

    [Fact]
    public void Convert_RowMajor_FillsUnusedTailBitsWithBackground()
    {
        var matrix = SolidMatrix(10, 1);

        var result = DotMatrixConverter.Convert(matrix.Data, 10, 1, ScanMode.RowMajor, true, false);

        Assert.Equal([0x00, 0x3F], result);
    }

    [Fact]
    public void Convert_ColumnProgressive_PadsWithBackgroundForNegativeCode()
    {
        var matrix = SolidMatrix(2, 10);

        var result = DotMatrixConverter.Convert(matrix.Data, 2, 10, ScanMode.ColumnProgressive, true, false);

        Assert.Equal([0x00, 0x00, 0x3F, 0x3F], result);
    }

    [Fact]
    public void Convert_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentNullException>(() =>
            DotMatrixConverter.Convert(null!, 8, 8, ScanMode.RowMajor, true, true));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DotMatrixConverter.Convert(new byte[1], -1, 8, ScanMode.RowMajor, true, true));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DotMatrixConverter.Convert(new byte[1], 8, 8, (ScanMode)99, true, true));
        Assert.Throws<ArgumentException>(() =>
            DotMatrixConverter.Convert(new byte[1], 8, 8, ScanMode.RowMajor, true, true));
    }
}

public class OutputFormatterTests
{
    private static GlyphInfo Glyph(char c, params byte[] data) => new()
    {
        Character = c,
        Width = data.Length * 8,
        Height = 1,
        DotData = data
    };

    [Fact]
    public void FormatGlyphs_DuplicateCharacters_GetUniqueArrayNames()
    {
        var formatter = new OutputFormatter(new OutputFormat());
        var output = formatter.FormatGlyphs([Glyph('A', 0x01), Glyph('A', 0x02), Glyph('A', 0x03)]);

        Assert.Contains("char_0041[] = {0x01};", output);
        Assert.Contains("char_0041_2[] = {0x02};", output);
        Assert.Contains("char_0041_3[] = {0x03};", output);
    }

    [Fact]
    public void FormatGlyph_EmptyGlyph_EmitsValidPlaceholder()
    {
        var formatter = new OutputFormatter(new OutputFormat());
        var output = formatter.FormatGlyph(new GlyphInfo { Character = ' ', Width = 0, Height = 0, DotData = [] });

        Assert.Contains("char_0020[] = {0};", output);
        Assert.DoesNotContain("{}", output);
    }

    [Fact]
    public void FormatGlyph_HexAndDecimal_RespectBytesPerLine()
    {
        var hex = new OutputFormatter(new OutputFormat { BytesPerLine = 2 });
        var output = hex.FormatGlyph(Glyph('B', 0x0A, 0x0B, 0x0C));
        var nl = Environment.NewLine;
        Assert.Contains($"0x0A, 0x0B,{nl}0x0C", output);

        var dec = new OutputFormatter(new OutputFormat { UseHex = false, BytesPerLine = 0 });
        var decOutput = dec.FormatGlyph(Glyph('C', 1, 2, 3));
        Assert.Contains($"1,{nl}2,{nl}3", decOutput);
    }
}

public class FontImporterTests
{
    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tofont-font-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Import_ReadsWholeGlyphs()
    {
        var path = WriteTemp(new byte[16]);
        try
        {
            var glyphs = FontImporter.Import(path, 8, 8);
            Assert.Equal(2, glyphs.Count);
            Assert.Equal(' ', glyphs[0].Character);
            Assert.Equal('!', glyphs[1].Character);
            Assert.Equal(8, glyphs[0].DotData.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_TrailingBytes_ThrowUnlessAllowed()
    {
        var path = WriteTemp(new byte[19]);
        try
        {
            Assert.Throws<InvalidDataException>(() => FontImporter.Import(path, 8, 8));
            var glyphs = FontImporter.Import(path, 8, 8, allowTrailingBytes: true);
            Assert.Equal(2, glyphs.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_Offset_UsesRemainingLength()
    {
        var path = WriteTemp(new byte[20]);
        try
        {
            var glyphs = FontImporter.Import(path, 8, 8, offset: 4);
            Assert.Equal(2, glyphs.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_InvalidArguments_Throw()
    {
        var path = WriteTemp(new byte[16]);
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => FontImporter.Import(path, 0, 8));
            Assert.Throws<ArgumentOutOfRangeException>(() => FontImporter.Import(path, 8, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => FontImporter.Import(path, 8, 8, offset: -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => FontImporter.Import(path, 8, 8, offset: 17));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class ImageExtractorTests
{
    [Fact]
    public void Extract_TransparentBackground_IsNotForeground()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tofont-img-{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(
                       4, 4, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul)))
            {
                bitmap.Erase(SkiaSharp.SKColors.Transparent);
                bitmap.SetPixel(1, 1, new SkiaSharp.SKColor(0, 0, 0, 255));
                bitmap.SetPixel(2, 2, new SkiaSharp.SKColor(255, 255, 255, 255));
                using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                using var fs = File.Create(path);
                data.SaveTo(fs);
            }

            var matrix = new ImageExtractor().Extract(path);

            Assert.Equal(4, matrix.Width);
            Assert.Equal(4, matrix.Height);
            Assert.True(matrix.GetPixel(1, 1));
            for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
            {
                if (x == 1 && y == 1) continue;
                Assert.False(matrix.GetPixel(x, y), $"({x},{y}) 不应为前景");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class FontExtractorTests
{
    private static string ResolveFont()
    {
        foreach (var name in new[] { "Arial", "Segoe UI", "Microsoft Sans Serif", "Tahoma" })
        {
            try
            {
                using var family = new System.Drawing.FontFamily(name);
                return name;
            }
            catch (ArgumentException)
            {
            }
        }
        throw new InvalidOperationException("找不到可用于测试的已安装字体。");
    }

    [Fact]
    public void Extract_AndExtractRange_ProduceIdenticalGlyphs()
    {
        var font = ResolveFont();
        var extractor = new FontExtractor { FontSize = 16 };

        var singleA = extractor.Extract('A', font);
        var singleB = extractor.Extract('B', font);
        var range = extractor.ExtractRange("AB", font);

        Assert.Equal(2, range.Count);
        Assert.True(singleA.Width > 0 && singleA.Height > 0);
        Assert.Equal(singleA.Width, range[0].Width);
        Assert.Equal(singleA.Height, range[0].Height);
        Assert.Equal(singleA.DotData, range[0].DotData);
        Assert.Equal(singleB.Width, range[1].Width);
        Assert.Equal(singleB.Height, range[1].Height);
        Assert.Equal(singleB.DotData, range[1].DotData);
        Assert.Empty(extractor.ExtractRange("", font));
    }

    [Fact]
    public void Extract_Whitespace_ReturnsEmptyGlyph()
    {
        var glyph = new FontExtractor { FontSize = 16 }.Extract(' ', ResolveFont());
        Assert.Equal(0, glyph.Width);
        Assert.Equal(0, glyph.Height);
        Assert.Empty(glyph.DotData);
    }

    [Fact]
    public void Extract_UnknownFont_Throws()
    {
        var extractor = new FontExtractor { FontSize = 16 };
        Assert.Throws<ArgumentException>(() => extractor.Extract('A', "NoSuchFont_TOfont_123"));
    }

    [Fact]
    public void Extract_InvalidFontSize_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FontExtractor { FontSize = 0 }.Extract('A', ResolveFont()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FontExtractor { FontSize = FontExtractor.MaxFontSize + 1 }.Extract('A', ResolveFont()));
    }
}
