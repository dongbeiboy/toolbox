using System.Text;
using System.Text.Json;
using TOfont.Cli;
using Xunit;

namespace TOfont.Tests;

public class CliAppTests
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

    private static (int Code, string StdOut, string StdErr) Run(string[] args, string input = "")
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Execute(args, stdout, stderr, new StringReader(input));
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Help_WritesUsageToStdoutAndReturnsZero()
    {
        var (code, stdout, stderr) = Run(["help"]);
        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Usage: TOfont.Cli", stdout);
        Assert.Equal("", stderr);

        var (code2, stdout2, _) = Run(["font", "--help"]);
        Assert.Equal(ExitCodes.Success, code2);
        Assert.Contains("Usage: TOfont.Cli", stdout2);
    }

    [Fact]
    public void NoArguments_WritesUsageToStderrAndReturnsUsage()
    {
        var (code, stdout, stderr) = Run([]);
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Equal("", stdout);
        Assert.Contains("Usage: TOfont.Cli", stderr);
    }

    [Fact]
    public void UnknownCommandOrOption_ReturnsUsage()
    {
        var (code, _, stderr) = Run(["nope"]);
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("Unknown command", stderr);

        var font = ResolveFont();
        var (code2, _, stderr2) = Run(["font", "--text", "A", "--font", font, "--md", "column"]);
        Assert.Equal(ExitCodes.Usage, code2);
        Assert.Contains("Unknown option: --md", stderr2);
    }

    [Fact]
    public void DuplicateOption_ReturnsUsage()
    {
        var font = ResolveFont();
        var (code, _, stderr) = Run(["font", "--text", "A", "--font", font, "--size", "16", "--size", "20"]);
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("Duplicate option: --size", stderr);
    }

    [Fact]
    public void MissingValue_ReturnsUsage()
    {
        var (code, _, stderr) = Run(["font", "--text", "A", "--font"]);
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("requires a value", stderr);
    }

    [Fact]
    public void EqualsForm_SupportsBitOrderPolarityRadixAndLineWidth()
    {
        var font = ResolveFont();
        var (code, stdout, _) = Run([
            "font", $"--text=AB", $"--font={font}", "--size=16",
            "--mode=column", "--bit-order=lsb", "--polarity=negative",
            "--decimal", "--bytes-per-line=2", "--output=-"
        ]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("unsigned char char_0041[] = {", stdout);
        Assert.Contains("unsigned char char_0042[] = {", stdout);
        Assert.DoesNotContain("0x", stdout);
    }

    [Fact]
    public void TextValueStartingWithDashes_IsAccepted()
    {
        var font = ResolveFont();
        var (code, stdout, stderr) = Run(["font", "--text", "--weird", "--font", font]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("char_002D[]", stdout);
        Assert.DoesNotContain("Missing", stderr);
    }

    [Fact]
    public void InvalidValues_ReturnUsage()
    {
        var font = ResolveFont();
        foreach (var args in new[]
                 {
                     new[] { "font", "--text", "A", "--font", font, "--mode", "diagonal" },
                     new[] { "font", "--text", "A", "--font", font, "--size", "3" },
                     new[] { "font", "--text", "A", "--font", font, "--size", "abc" },
                     new[] { "font", "--text", "A", "--font", font, "--bit-order", "middle" },
                     new[] { "font", "--text", "A", "--font", font, "--polarity", "sideways" },
                     new[] { "font", "--text", "A", "--font", font, "--hex", "--decimal" },
                     new[] { "font", "--text", "A", "--font", font, "--bytes-per-line", "0" },
                     new[] { "image", "--input", "x.png", "--threshold", "300" },
                     new[] { "image", "--input", "x.png", "--scale", "0,10" },
                     new[] { "image", "--input", "x.png", "--crop", "1,2,3" },
                 })
        {
            var (code, _, _) = Run(args);
            Assert.Equal(ExitCodes.Usage, code);
        }
    }

    [Fact]
    public void UnknownFont_ReturnsUsageWithClearMessage()
    {
        var (code, _, stderr) = Run(["font", "--text", "A", "--font", "NoSuchFont_TOfont_123"]);
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("字体未安装", stderr);
    }

    [Fact]
    public void Whitespace_IsSkipped_AndDuplicatesGetUniqueNames()
    {
        var font = ResolveFont();
        var (code, stdout, _) = Run(["font", "--text", "A A", "--font", font]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("char_0041[]", stdout);
        Assert.Contains("char_0041_2[]", stdout);
        Assert.DoesNotContain("char_0020", stdout);
    }

    [Fact]
    public void StdinAndTextFile_AreSupported()
    {
        var font = ResolveFont();

        var (code, stdout, _) = Run(["font", "--text", "-", "--font", font], input: "A");
        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("char_0041[]", stdout);

        var path = Path.Combine(Path.GetTempPath(), $"tofont-text-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(path, "B", new UTF8Encoding(false));
            var (code2, stdout2, _) = Run(["font", "--text-file", path, "--font", font]);
            Assert.Equal(ExitCodes.Success, code2);
            Assert.Contains("char_0042[]", stdout2);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OutputFile_WritesUtf8WithoutBom()
    {
        var font = ResolveFont();
        var path = Path.Combine(Path.GetTempPath(), $"tofont-out-{Guid.NewGuid():N}.h");
        try
        {
            var (code, stdout, _) = Run(["font", "--text", "A", "--font", font, "--output", path]);
            Assert.Equal(ExitCodes.Success, code);
            Assert.Equal("", stdout);
            var bytes = File.ReadAllBytes(path);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.Contains("char_0041[]", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void JsonOutput_HasStableShape()
    {
        var font = ResolveFont();
        var (code, stdout, _) = Run([
            "font", "--text", "A", "--font", font,
            "--json", "--mode=column", "--bit-order=lsb", "--polarity=negative"
        ]);

        Assert.Equal(ExitCodes.Success, code);
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.Equal("font", root.GetProperty("command").GetString());
        Assert.Equal(font, root.GetProperty("font").GetString());
        Assert.Equal(16, root.GetProperty("size").GetInt32());
        Assert.Equal("column", root.GetProperty("mode").GetString());
        Assert.Equal("lsb", root.GetProperty("bitOrder").GetString());
        Assert.Equal("negative", root.GetProperty("polarity").GetString());

        var glyph = root.GetProperty("glyphs")[0];
        Assert.Equal("A", glyph.GetProperty("char").GetString());
        Assert.Equal(0x41, glyph.GetProperty("codepoint").GetInt32());
        Assert.True(glyph.GetProperty("width").GetInt32() > 0);
        Assert.True(glyph.GetProperty("bytes").GetArrayLength() > 0);
    }

    [Fact]
    public void ImageCommand_LoadsPngAndOutputsGlyph()
    {
        var png = Path.Combine(Path.GetTempPath(), $"tofont-cli-img-{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(
                       4, 4, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul)))
            {
                bitmap.Erase(SkiaSharp.SKColors.White);
                bitmap.SetPixel(0, 0, SkiaSharp.SKColors.Black);
                using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                using var fs = File.Create(png);
                data.SaveTo(fs);
            }

            var (code, stdout, _) = Run(["image", "--input", png, "--mode", "row"]);
            Assert.Equal(ExitCodes.Success, code);
            Assert.Contains("unsigned char image[] = {", stdout);

            var (code2, _, _) = Run(["image", "--input", png, "--crop", "10,10,5,5"]);
            Assert.Equal(ExitCodes.Failure, code2);
        }
        finally
        {
            File.Delete(png);
        }
    }

    [Fact]
    public void MissingImageFile_ReturnsFailure()
    {
        var (code, _, stderr) = Run(["image", "--input", "no-such-image-file.png"]);
        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains("error:", stderr);
    }

    [Fact]
    public void BatchCommand_DeduplicatesExtractionButKeepsOrder()
    {
        var font = ResolveFont();
        var ptl = Path.Combine(Path.GetTempPath(), $"tofont-batch-{Guid.NewGuid():N}.ptl");
        try
        {
            File.WriteAllText(ptl, "AB\nA", new UTF8Encoding(false));
            var (code, stdout, _) = Run(["batch", "--ptl", ptl, "--font", font, "--mode", "row"]);

            Assert.Equal(ExitCodes.Success, code);
            Assert.Contains("char_0041[]", stdout);
            Assert.Contains("char_0042[]", stdout);
            Assert.Contains("char_0041_2[]", stdout);
            Assert.True(stdout.IndexOf("char_0041[]", StringComparison.Ordinal) <
                        stdout.IndexOf("char_0042[]", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(ptl);
        }
    }
}
