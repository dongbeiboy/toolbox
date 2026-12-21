using TOfont.Core.Extraction;
using TOfont.Core.Formatting;
using TOfont.Core.Models;
using TOfont.Core.Parsing;
using System.Text;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

if (args.Length == 0)
{
    Console.WriteLine("Usage: TOfont.Cli <command> [options]");
    Console.WriteLine("  font   --text <text> --font <family> [--size 16] [--mode row] [--output <file>]");
    Console.WriteLine("  image  --input <path> [--threshold 128] [--output <file>]");
    Console.WriteLine("  batch  --ptl <path> --font <family> [--size 16] [--output <file>]");
    return 0;
}

try
{
    var command = args[0].ToLowerInvariant();
    var opts = ParseArgs(args[1..]);
    return command switch
    {
        "font" => RunFont(opts),
        "image" => RunImage(opts),
        "batch" => RunBatch(opts),
        _ => PrintError($"Unknown command: {command}")
    };
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
{
    return PrintError(ex.Message);
}

static int RunFont(Dictionary<string, string> opts)
{
    var text = GetRequired(opts, "--text");
    var font = GetRequired(opts, "--font");
    var size = GetInt(opts, "--size", 16);
    var mode = GetScanMode(opts);
    var output = GetString(opts, "--output", "");

    var extractor = new FontExtractor { FontSize = size };
    var glyphs = extractor.ExtractRange(text, font)
        .Where(g => g.Character != '\r' && g.Character != '\n')
        .Select(g => ConvertGlyph(g, mode))
        .ToList();
    var fmt = new OutputFormat();
    var formatter = new OutputFormatter(fmt);
    var result = formatter.FormatGlyphs(glyphs);

    if (!string.IsNullOrEmpty(output))
        File.WriteAllText(output, result);
    else
        Console.Write(result);

    return 0;
}

static int RunImage(Dictionary<string, string> opts)
{
    var input = GetRequired(opts, "--input");
    var threshold = GetInt(opts, "--threshold", 128);
    var mode = GetScanMode(opts);
    var output = GetString(opts, "--output", "");

    var extractor = new ImageExtractor { Threshold = threshold };
    var matrix = extractor.Extract(input);

    var glyph = new GlyphInfo
    {
        Character = ' ',
        Width = matrix.Width,
        Height = matrix.Height,
        DotData = DotMatrixConverter.Convert(matrix.Data, matrix.Width, matrix.Height,
            mode, msbFirst: true, litIs1: true)
    };

    var fmt = new OutputFormat();
    var formatter = new OutputFormatter(fmt);
    var result = formatter.FormatGlyph(glyph, "image");

    if (!string.IsNullOrEmpty(output))
        File.WriteAllText(output, result);
    else
        Console.Write(result);

    return 0;
}

static int RunBatch(Dictionary<string, string> opts)
{
    var ptl = GetRequired(opts, "--ptl");
    var font = GetRequired(opts, "--font");
    var size = GetInt(opts, "--size", 16);
    var output = GetString(opts, "--output", "");

    var reader = new PtlReader();
    var chars = reader.Read(ptl);

    var extractor = new FontExtractor { FontSize = size };
    var mode = GetScanMode(opts);
    var allGlyphs = new List<GlyphInfo>();

    foreach (var ch in chars.SelectMany(c => c))
    {
        allGlyphs.Add(ConvertGlyph(extractor.Extract(ch, font), mode));
    }

    var fmt = new OutputFormat();
    var formatter = new OutputFormatter(fmt);
    var result = formatter.FormatGlyphs(allGlyphs);

    if (!string.IsNullOrEmpty(output))
        File.WriteAllText(output, result);
    else
        Console.Write(result);

    return 0;
}

static int PrintError(string msg) { Console.Error.WriteLine(msg); return 1; }

static string GetRequired(Dictionary<string, string> opts, string key)
{
    if (opts.TryGetValue(key, out var val)) return val;
    throw new ArgumentException($"Missing required: {key}");
}

static string GetString(Dictionary<string, string> opts, string key, string def) =>
    opts.TryGetValue(key, out var val) ? val : def;

static int GetInt(Dictionary<string, string> opts, string key, int def)
{
    if (!opts.TryGetValue(key, out var val)) return def;
    if (int.TryParse(val, out var n)) return n;
    throw new ArgumentException($"Invalid integer for {key}: {val}");
}

static ScanMode GetScanMode(Dictionary<string, string> opts) =>
    GetString(opts, "--mode", "row").ToLowerInvariant() switch
    {
        "row" or "row-major" => ScanMode.RowMajor,
        "column" or "col" or "column-major" => ScanMode.ColumnMajor,
        "row-progressive" => ScanMode.RowProgressive,
        "column-progressive" or "col-progressive" => ScanMode.ColumnProgressive,
        var value => throw new ArgumentException(
            $"Invalid --mode: {value}. Expected row, column, row-progressive, or column-progressive.")
    };

static GlyphInfo ConvertGlyph(GlyphInfo glyph, ScanMode mode) => new()
{
    Character = glyph.Character,
    Width = glyph.Width,
    Height = glyph.Height,
    DotData = DotMatrixConverter.Convert(glyph.DotData, glyph.Width, glyph.Height,
        mode, msbFirst: true, litIs1: true)
};

static Dictionary<string, string> ParseArgs(string[] args)
{
    var dict = new Dictionary<string, string>();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--") && i + 1 < args.Length && !args[i + 1].StartsWith("--"))
            dict[args[i]] = args[++i];
        else if (args[i].StartsWith("--"))
            dict[args[i]] = "true";
    }
    return dict;
}
