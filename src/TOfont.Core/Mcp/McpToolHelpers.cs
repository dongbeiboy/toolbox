using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TOfont.Core.DataTools;
using TOfont.Core.Formatting;
using TOfont.Core.Models;

namespace TOfont.Core.Mcp;

internal sealed record McpScanSettings(ScanMode Mode, bool MsbFirst, bool LitIs1);

internal static class McpToolHelpers
{
    public const long MaxFirmwareFileBytes = 64L * 1024 * 1024;
    public const long MaxImageFileBytes = 32L * 1024 * 1024;
    public const long MaxXmlFileBytes = 32L * 1024 * 1024;
    public const long MaxAnimationFileBytes = 8L * 1024 * 1024;
    public const int MaxInlineDataBytes = 256 * 1024;
    public const int MaxCrcFileBytes = 64 * 1024 * 1024;

    public static readonly string[] EncodingNames = ["utf-8", "ascii", "utf-16le", "utf-16be"];
    public static readonly string[] ModeNames = ["row", "column", "row-progressive", "column-progressive"];
    public static readonly string[] BitOrderNames = ["msb", "lsb"];
    public static readonly string[] PolarityNames = ["positive", "negative"];
    public static readonly string[] OutputFormatNames = ["c", "json"];

    public static string RequireExistingFile(string path, long maxBytes, string label = "输入文件")
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new McpToolException($"{label}路径不能为空。");
        if (path.IndexOf('\0') >= 0)
            throw new McpToolException($"{label}路径包含非法字符。");
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new McpToolException($"{label}路径无效：{ex.Message}");
        }
        if (!File.Exists(full))
            throw new McpToolException($"{label}不存在: {path}");
        var length = new FileInfo(full).Length;
        if (length > maxBytes)
            throw new McpToolException($"{label}过大：{length} 字节，上限 {maxBytes} 字节。");
        return full;
    }

    public static string RequireOutputPath(string path, bool overwrite, params string?[] inputPaths)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new McpToolException("输出文件路径不能为空。");
        if (path.IndexOf('\0') >= 0)
            throw new McpToolException("输出文件路径包含非法字符。");
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new McpToolException($"输出文件路径无效：{ex.Message}");
        }
        if (Directory.Exists(full))
            throw new McpToolException($"输出路径是目录: {path}");
        var directory = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new McpToolException($"输出目录不存在: {directory}");
        foreach (var input in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(input)) continue;
            string inputFull;
            try { inputFull = Path.GetFullPath(input); }
            catch { continue; }
            if (string.Equals(inputFull, full, StringComparison.OrdinalIgnoreCase))
                throw new McpToolException("输出文件不能与输入文件相同。");
        }
        if (!overwrite && File.Exists(full))
            throw new McpToolException($"输出文件已存在: {path}（如需覆盖请设置 overwrite=true）。");
        return full;
    }

    public static void WriteAllText(string path, string text) =>
        File.WriteAllText(path, text, new UTF8Encoding(false));

    /// <summary>读取 data（HEX/文本字符串）或 file（原始字节文件）二者之一。</summary>
    public static byte[] ReadDataBytes(McpArguments args,
        long maxFileBytes = MaxFirmwareFileBytes,
        int maxInlineBytes = MaxInlineDataBytes,
        string dataField = "data",
        string fileField = "file",
        string formatField = "dataFormat",
        string encodingField = "encoding")
    {
        var hasData = args.TryGet(dataField, out var dataElement) && dataElement.ValueKind != JsonValueKind.Null;
        var hasFile = args.TryGet(fileField, out var fileElement) && fileElement.ValueKind != JsonValueKind.Null;
        if (hasData && hasFile)
            throw new McpToolException($"参数 {dataField} 与 {fileField} 不能同时使用。");
        if (!hasData && !hasFile)
            throw new McpToolException($"缺少数据输入：需要 {dataField}（数据字符串）或 {fileField}（文件路径）。");

        if (hasFile)
        {
            var path = args.RequireString(fileField, 1, 4096);
            var full = RequireExistingFile(path, maxFileBytes, "数据文件");
            return File.ReadAllBytes(full);
        }

        var text = args.RequireString(dataField, 0, (int)Math.Min(int.MaxValue, (long)maxInlineBytes * 4 + 4096));
        var format = args.GetEnum(formatField, ["hex", "text"], "hex");
        byte[] bytes;
        if (format == "text")
        {
            var encodingName = args.GetOptionalEnum(encodingField, EncodingNames) ?? "utf-8";
            bytes = DataInput.ParseText(text, ParseEncoding(encodingName));
        }
        else
        {
            bytes = DataInput.ParseHex(text);
        }
        if (bytes.Length > maxInlineBytes)
            throw new McpToolException($"内联数据过大：{bytes.Length} 字节，上限 {maxInlineBytes} 字节（更大的数据请使用 {fileField} 文件输入）。");
        return bytes;
    }

    public static TextEncodingKind ParseEncoding(string name) => name switch
    {
        "utf-8" => TextEncodingKind.Utf8,
        "ascii" => TextEncodingKind.Ascii,
        "utf-16le" => TextEncodingKind.Utf16Le,
        "utf-16be" => TextEncodingKind.Utf16Be,
        _ => throw new McpToolException($"未知编码: {name}")
    };

    public static McpScanSettings ReadScan(McpArguments args)
    {
        var mode = ParseScanMode(args.GetEnum("mode", ModeNames, "row"));
        var msb = args.GetEnum("bitOrder", BitOrderNames, "msb") == "msb";
        var lit = args.GetEnum("polarity", PolarityNames, "positive") == "positive";
        return new McpScanSettings(mode, msb, lit);
    }

    public static ScanMode ParseScanMode(string value) => value switch
    {
        "row" => ScanMode.RowMajor,
        "column" => ScanMode.ColumnMajor,
        "row-progressive" => ScanMode.RowProgressive,
        "column-progressive" => ScanMode.ColumnProgressive,
        _ => throw new McpToolException($"无效的扫描模式: {value}")
    };

    public static string ModeName(ScanMode mode) => mode switch
    {
        ScanMode.RowMajor => "row",
        ScanMode.ColumnMajor => "column",
        ScanMode.RowProgressive => "row-progressive",
        ScanMode.ColumnProgressive => "column-progressive",
        _ => mode.ToString()
    };

    public static string FormatGlyphOutput(McpArguments args, string command, string? font, int? size,
        McpScanSettings scan, IReadOnlyList<GlyphInfo> glyphs, IReadOnlyList<char> missing, bool singleImageGlyph = false)
    {
        var format = args.GetEnum("format", OutputFormatNames, "c");
        if (format == "json")
        {
            var glyphArray = new JsonArray();
            foreach (var glyph in glyphs)
            {
                var bytes = new JsonArray();
                foreach (var b in glyph.DotData) bytes.Add((int)b);
                glyphArray.Add(new JsonObject
                {
                    ["char"] = glyph.Character.ToString(),
                    ["codepoint"] = (int)glyph.Character,
                    ["width"] = glyph.Width,
                    ["height"] = glyph.Height,
                    ["bytes"] = bytes
                });
            }
            var root = new JsonObject
            {
                ["command"] = command,
                ["font"] = font,
                ["size"] = size,
                ["mode"] = ModeName(scan.Mode),
                ["bitOrder"] = scan.MsbFirst ? "msb" : "lsb",
                ["polarity"] = scan.LitIs1 ? "positive" : "negative",
                ["glyphs"] = glyphArray
            };
            if (missing.Count > 0)
            {
                var missingArray = new JsonArray();
                foreach (var ch in missing) missingArray.Add(ch.ToString());
                root["missing"] = missingArray;
            }
            return McpJson.Serialize(root);
        }

        var bytesPerLine = args.GetInt("bytesPerLine", 16, 1, 4096);
        var outputFormat = new OutputFormat
        {
            UseHex = true,
            BytesPerLine = bytesPerLine
        };
        var prefix = args.GetOptionalString("prefix", 256);
        var suffix = args.GetOptionalString("suffix", 256);
        var comment = args.GetOptionalString("comment", 256);
        var lineTemplate = args.GetOptionalString("lineTemplate", 512);
        if (prefix != null) outputFormat.Prefix = prefix;
        if (suffix != null) outputFormat.Suffix = suffix;
        if (comment != null) outputFormat.Comment = comment;
        if (lineTemplate != null) outputFormat.LineTemplate = lineTemplate;

        var formatter = new OutputFormatter(outputFormat);
        if (singleImageGlyph)
            return formatter.FormatGlyph(glyphs[0], "image");
        return formatter.FormatGlyphs(glyphs);
    }

    public static GlyphInfo ConvertGlyph(GlyphInfo glyph, McpScanSettings scan) => new()
    {
        Character = glyph.Character,
        Width = glyph.Width,
        Height = glyph.Height,
        DotData = Extraction.DotMatrixConverter.Convert(glyph.DotData, glyph.Width, glyph.Height,
            scan.Mode, scan.MsbFirst, scan.LitIs1)
    };

    public static bool IsEmptyGlyph(GlyphInfo glyph) =>
        glyph.Width == 0 || glyph.Height == 0 || glyph.DotData.Length == 0;

    public static string DescribeMissing(IReadOnlyList<char> missing)
    {
        var shown = missing.Take(20).Select(c => $"'{c}' (U+{(int)c:X4})");
        var suffix = missing.Count > 20 ? $" …共 {missing.Count} 个" : "";
        return string.Join(" ", shown) + suffix;
    }

    public static JsonObject BuildImageStats(Firmware.FirmwareImage image)
    {
        var stats = Firmware.FirmwareOperations.GetStatistics(image);
        return new JsonObject
        {
            ["segmentCount"] = stats.SegmentCount,
            ["minAddress"] = McpJson.Hex(stats.MinAddress),
            ["endAddress"] = McpJson.Hex(stats.EndAddress),
            ["dataBytes"] = stats.DataBytes,
            ["spanBytes"] = stats.SpanBytes,
            ["holeBytes"] = stats.HoleBytes,
            ["longestSegment"] = stats.LongestSegment,
            ["entryPoint"] = stats.EntryPoint.HasValue ? McpJson.Hex(stats.EntryPoint.Value) : null
        };
    }
}
