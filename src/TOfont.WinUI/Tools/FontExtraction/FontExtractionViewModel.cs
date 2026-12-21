using System.Text;
using TOfont.Core.Extraction;
using TOfont.Core.Formatting;
using TOfont.Core.Models;
using TOfont.Core.Parsing;

namespace TOfont.WinUI.Tools.FontExtraction;

public enum ExtractionMode
{
    Text,
    Image,
    FontLib,
    Import
}

/// <summary>取模结果 — 仅在成功时更新 ViewModel 内的当前点阵状态。</summary>
public sealed class ExtractionResult
{
    public bool Success { get; init; }
    public string OutputText { get; init; } = "";
    public string StatusBarText { get; init; } = "";
}

/// <summary>
/// 字模提取业务逻辑（从 FontExtractionPage 代码后置抽离）：
/// 维护输入参数/PTL 字符/当前点阵结果，提供文字、图片、字体库、字库导入四种模式的提取。
/// 不依赖 WinUI 控件；提取可在后台线程调用。
/// </summary>
public sealed class FontExtractionViewModel
{
    public ExtractionMode Mode { get; set; } = ExtractionMode.Text;

    // 文字 / 字体库共用
    public string Text { get; set; } = "";
    public string FontName { get; set; } = "Microsoft YaHei";
    public int FontSize { get; set; } = 16;
    public bool Bold { get; set; }
    public bool Italic { get; set; }

    // 图片模式
    public string ImagePath { get; set; } = "";
    public int Threshold { get; set; } = 128;
    public int CropX { get; set; }
    public int CropY { get; set; }
    public int? CropWidth { get; set; }
    public int? CropHeight { get; set; }
    public int? ScaleWidth { get; set; }
    public int? ScaleHeight { get; set; }

    // 字库导入
    public string FontFilePath { get; set; } = "";
    public int ImportWidth { get; set; } = 16;
    public int ImportHeight { get; set; } = 16;
    public int ImportOffset { get; set; }

    // 全局取模设置快照
    public ScanMode ScanMode { get; set; }
    public bool MsbFirst { get; set; } = true;
    public bool LitIs1 { get; set; } = true;
    public bool UseHex { get; set; } = true;

    /// <summary>已加载的 PTL 字符列表</summary>
    public string[] PtlChars { get; private set; } = [];

    public int CurrentWidth { get; private set; }
    public int CurrentHeight { get; private set; }
    public byte[]? CurrentDotData { get; private set; }
    public IReadOnlyList<GlyphInfo>? LastGlyphs { get; private set; }
    public DotMatrix? LastMatrix { get; private set; }
    public bool HasOutput { get; private set; }
    public string OutputText { get; private set; } = "";

    public void ResetForMode(ExtractionMode mode)
    {
        Mode = mode;
        ResetCurrent();
    }

    public void ResetCurrent()
    {
        CurrentWidth = 0;
        CurrentHeight = 0;
        CurrentDotData = null;
        LastGlyphs = null;
        LastMatrix = null;
        HasOutput = false;
        OutputText = "";
    }

    /// <summary>读取 PTL 字符列表文件并保存，返回状态摘要。</summary>
    public string LoadPtl(string path)
    {
        var reader = new PtlReader();
        PtlChars = reader.Read(path);
        var summary = $"已加载 {PtlChars.Length} 个字符";
        if (PtlChars.Length > 0)
        {
            var sample = string.Join(", ", PtlChars.Take(10)
                .Select(c => string.IsNullOrWhiteSpace(c) ? $"0x{(int)c[0]:X2}" : c));
            summary += $" (例: {sample}...)";
        }
        return summary;
    }

    public Task<ExtractionResult> ExtractAsync(CancellationToken ct = default) =>
        Task.Run(() => Extract(ct), ct);

    public ExtractionResult Extract(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Mode switch
        {
            ExtractionMode.FontLib => ExtractFontLib(ct),
            ExtractionMode.Import => ImportFont(ct),
            ExtractionMode.Text => ExtractText(ct),
            _ => ExtractImage(ct)
        };
    }

    private ExtractionResult ExtractText(CancellationToken ct)
    {
        var text = Text ?? "";
        if (text.Length == 0)
            return Fail("请输入要取模的文字");

        // 统一换行符为 \n
        text = text.Replace("\r\n", "\n").Replace("\r", "\n");

        var extractor = new FontExtractor
        {
            FontSize = FontSize,
            Bold = Bold,
            Italic = Italic
        };
        var glyphs = extractor.ExtractRange(text, FontName);
        ct.ThrowIfCancellationRequested();

        var convertedGlyphs = new List<GlyphInfo>();
        foreach (var glyph in glyphs)
        {
            ct.ThrowIfCancellationRequested();
            if (glyph.Character == '\n') continue;
            var converted = DotMatrixConverter.Convert(glyph.DotData, glyph.Width, glyph.Height,
                ScanMode, MsbFirst, LitIs1);
            convertedGlyphs.Add(new GlyphInfo
            {
                Character = glyph.Character,
                Width = glyph.Width,
                Height = glyph.Height,
                DotData = converted
            });
        }

        CurrentDotData = convertedGlyphs.SelectMany(g => g.DotData).ToArray();
        CurrentWidth = convertedGlyphs.FirstOrDefault()?.Width ?? 0;
        CurrentHeight = convertedGlyphs.FirstOrDefault()?.Height ?? 0;

        var formatter = new OutputFormatter(new OutputFormat
        {
            UseHex = UseHex,
            Prefix = "unsigned char",
            Comment = "//"
        });
        var sb = new StringBuilder();
        foreach (var g in convertedGlyphs)
            sb.Append(formatter.FormatGlyph(g));
        OutputText = sb.ToString();
        HasOutput = true;

        if (glyphs.Count > 0)
        {
            LastGlyphs = glyphs;
            LastMatrix = null;
        }
        else
        {
            LastGlyphs = null;
            LastMatrix = null;
        }
        return Success();
    }

    private ExtractionResult ExtractFontLib(CancellationToken ct)
    {
        if (PtlChars.Length == 0)
            return Fail("请先加载 PTL 字符列表文件");

        var fontSize = FontSize;
        var extractor = new FontExtractor
        {
            FontSize = fontSize,
            Bold = Bold,
            Italic = Italic
        };
        var chars = new string(PtlChars.SelectMany(c => c.ToCharArray()).ToArray());
        var glyphs = extractor.ExtractRange(chars, FontName);
        ct.ThrowIfCancellationRequested();

        // 取首个非空字形尺寸，避免首字符是空格（宽 0）时状态栏显示错误
        var first = glyphs.FirstOrDefault(g => g.Width > 0);
        CurrentWidth = first?.Width ?? fontSize;
        CurrentHeight = first?.Height ?? fontSize;

        var allData = new List<byte>();
        var libGlyphs = new List<FontLibGlyph>(glyphs.Count);
        foreach (var glyph in glyphs)
        {
            ct.ThrowIfCancellationRequested();
            var converted = DotMatrixConverter.Convert(glyph.DotData, glyph.Width, glyph.Height,
                ScanMode, MsbFirst, LitIs1);
            libGlyphs.Add(new FontLibGlyph(glyph.Character, glyph.Width, glyph.Height, converted));
            allData.AddRange(converted);
        }

        CurrentDotData = allData.ToArray();
        OutputText = FontLibCodeGenerator.Generate(FontName, fontSize, libGlyphs, UseHex);
        HasOutput = true;

        var preview = glyphs.Take(Math.Min(glyphs.Count, 8)).ToList();
        LastGlyphs = preview.Count > 0 ? preview : null;
        LastMatrix = null;
        return Success();
    }

    private ExtractionResult ExtractImage(CancellationToken ct)
    {
        var path = ImagePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return Fail("请选择有效图片文件");

        var extractor = new ImageExtractor
        {
            Threshold = Threshold,
            CropX = CropX,
            CropY = CropY,
            CropWidth = CropWidth,
            CropHeight = CropHeight,
            TargetWidth = ScaleWidth,
            TargetHeight = ScaleHeight
        };
        var matrix = extractor.Extract(path);
        ct.ThrowIfCancellationRequested();

        var converted = DotMatrixConverter.Convert(matrix.Data, matrix.Width, matrix.Height,
            ScanMode, MsbFirst, LitIs1);
        CurrentDotData = converted;
        CurrentWidth = matrix.Width;
        CurrentHeight = matrix.Height;

        var formatter = new OutputFormatter(new OutputFormat { UseHex = UseHex });
        var glyph = new GlyphInfo
        {
            Character = ' ',
            Width = matrix.Width,
            Height = matrix.Height,
            DotData = converted
        };
        OutputText = formatter.FormatGlyph(glyph, "image");
        HasOutput = true;
        LastMatrix = matrix;
        LastGlyphs = null;
        return Success();
    }

    private ExtractionResult ImportFont(CancellationToken ct)
    {
        var path = FontFilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return Fail("请选择有效字库文件");

        var w = ImportWidth;
        var h = ImportHeight;
        var offset = ImportOffset;
        var glyphs = FontImporter.Import(path, w, h, offset);
        ct.ThrowIfCancellationRequested();

        var allData = new List<byte>();
        foreach (var g in glyphs)
            allData.AddRange(g.DotData);

        CurrentDotData = allData.ToArray();
        CurrentWidth = w;
        CurrentHeight = h;

        var formatter = new OutputFormatter(new OutputFormat { UseHex = UseHex });
        var sb = new StringBuilder();
        sb.AppendLine($"// 导入字库: {path}");
        sb.AppendLine($"// 字符数: {glyphs.Count}, 每字: {w}×{h}, 起始偏移: {offset}");
        sb.AppendLine();
        for (var i = 0; i < glyphs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            sb.Append(formatter.FormatGlyph(glyphs[i], $"char_{i:X4}"));
        }
        OutputText = sb.ToString();
        HasOutput = true;

        var preview = glyphs.Take(Math.Min(glyphs.Count, 16)).ToList();
        LastGlyphs = preview.Count > 0 ? preview : null;
        LastMatrix = null;
        return Success();
    }

    private ExtractionResult Success() => new()
    {
        Success = true,
        OutputText = OutputText,
        StatusBarText = BuildStatusText()
    };

    private static ExtractionResult Fail(string message) => new()
    {
        Success = false,
        OutputText = message,
        StatusBarText = "取模失败"
    };

    private string BuildStatusText()
    {
        var modeLabel = ScanMode switch
        {
            ScanMode.RowMajor => "逐行",
            ScanMode.ColumnMajor => "逐列",
            ScanMode.RowProgressive => "逐行进位",
            _ => "逐列进位"
        };
        return $"宽{CurrentWidth}×高{CurrentHeight} | {CurrentDotData?.Length ?? 0} 字节 | {modeLabel}";
    }
}
