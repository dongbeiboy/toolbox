using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TOfont.Core.Extraction;
using TOfont.Core.Formatting;
using TOfont.Core.Models;
using TOfont.Core.Parsing;

namespace TOfont.Cli;

public static class ExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
}

public sealed class CliUsageException : Exception
{
    public CliUsageException(string message) : base(message)
    {
    }
}

/// <summary>
/// CLI 主逻辑 — 与 Console 解耦，便于单元测试。
/// </summary>
public static partial class CliApp
{
    private const int MinFontSize = 4;
    private const int MaxFontSize = 256;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    // true = 选项需要取值，false = 开关
    private static readonly Dictionary<string, bool> OutputSpec = new(StringComparer.Ordinal)
    {
        ["--output"] = true,
        ["--json"] = false,
        ["--hex"] = false,
        ["--decimal"] = false,
        ["--bytes-per-line"] = true,
        ["--prefix"] = true,
        ["--suffix"] = true,
        ["--comment"] = true,
        ["--line-template"] = true,
        ["--verbose"] = false
    };

    private static readonly Dictionary<string, bool> ScanSpec = new(StringComparer.Ordinal)
    {
        ["--mode"] = true,
        ["--bit-order"] = true,
        ["--polarity"] = true
    };

    private static readonly Dictionary<string, bool> FontSpec = Merge(OutputSpec, ScanSpec,
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--text"] = true,
            ["--text-file"] = true,
            ["--font"] = true,
            ["--size"] = true,
            ["--bold"] = false,
            ["--italic"] = false,
            ["--strict"] = false
        });

    private static readonly Dictionary<string, bool> ImageSpec = Merge(OutputSpec, ScanSpec,
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--input"] = true,
            ["--threshold"] = true,
            ["--crop"] = true,
            ["--scale"] = true
        });

    private static readonly Dictionary<string, bool> BatchSpec = Merge(OutputSpec, ScanSpec,
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--ptl"] = true,
            ["--font"] = true,
            ["--size"] = true,
            ["--bold"] = false,
            ["--italic"] = false,
            ["--strict"] = false
        });

    public static int Execute(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        try
        {
            return Run(args, stdout, stderr, stdin);
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            if (args.Contains("--verbose"))
                stderr.WriteLine(ex);
            return ExitCodes.Usage;
        }
        catch (Exception ex)
        {
            var root = Unwrap(ex);
            stderr.WriteLine($"error: {root.Message}");
            if (args.Contains("--verbose"))
                stderr.WriteLine(root);
            return root is ArgumentException ? ExitCodes.Usage : ExitCodes.Failure;
        }
    }

    private static int Run(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (args.Length == 0)
        {
            PrintUsage(stderr);
            return ExitCodes.Usage;
        }

        var command = args[0].ToLowerInvariant();
        if (command is "help" or "--help" or "-h" ||
            (args.Length >= 2 && args[1] is "--help" or "-h"))
        {
            PrintUsage(stdout);
            return ExitCodes.Success;
        }

        return command switch
        {
            "font" => RunFont(ParseOptions(args[1..], FontSpec), stdout, stderr, stdin),
            "image" => RunImage(ParseOptions(args[1..], ImageSpec), stdout, stderr),
            "batch" => RunBatch(ParseOptions(args[1..], BatchSpec), stdout, stderr),
            "crc" => RunCrc(args[1..], stdout, stderr, stdin),
            "data" => RunData(args[1..], stdout, stderr, stdin),
            "firmware" => RunFirmware(args[1..], stdout, stderr, stdin),
            "svd" => RunSvd(args[1..], stdout, stderr, stdin),
            "mcp" => RunMcp(args[1..], stdout, stderr, stdin),
            _ => UnknownCommand(args[0], stderr)
        };
    }

    /// <summary>异步入口：mcp 命令按行异步读写 stdio，其余命令复用同步实现。</summary>
    public static async Task<int> ExecuteAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin,
        CancellationToken ct = default)
    {
        if (args.Length > 0 && string.Equals(args[0], "mcp", StringComparison.OrdinalIgnoreCase) &&
            !(args.Length >= 2 && args[1] is "--help" or "-h"))
        {
            try
            {
                return await RunMcpAsync(args[1..], stdout, stderr, stdin, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return ExitCodes.Success;
            }
            catch (CliUsageException ex)
            {
                stderr.WriteLine($"error: {ex.Message}");
                if (args.Contains("--verbose"))
                    stderr.WriteLine(ex);
                return ExitCodes.Usage;
            }
            catch (Exception ex)
            {
                var root = Unwrap(ex);
                stderr.WriteLine($"error: {root.Message}");
                if (args.Contains("--verbose"))
                    stderr.WriteLine(root);
                return root is ArgumentException ? ExitCodes.Usage : ExitCodes.Failure;
            }
        }
        return Execute(args, stdout, stderr, stdin);
    }

    private static int UnknownCommand(string command, TextWriter stderr)
    {
        stderr.WriteLine($"error: Unknown command: {command}");
        PrintUsage(stderr);
        return ExitCodes.Usage;
    }

    private static int RunFont(Dictionary<string, string> opts, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        var hasText = opts.ContainsKey("--text");
        var hasTextFile = opts.ContainsKey("--text-file");
        if (hasText && hasTextFile)
            throw new CliUsageException("--text 与 --text-file 不能同时使用。");
        if (!hasText && !hasTextFile)
            throw new CliUsageException("缺少必填选项: --text（或 --text - 读取 stdin，或 --text-file <文件>）");

        string text;
        if (hasTextFile)
        {
            var path = opts["--text-file"];
            if (string.IsNullOrWhiteSpace(path))
                throw new CliUsageException("--text-file 不能为空。");
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        else
        {
            var raw = opts["--text"];
            text = raw == "-" ? stdin.ReadToEnd() : raw;
        }

        var font = GetRequired(opts, "--font");
        var size = GetInt(opts, "--size", 16, MinFontSize, MaxFontSize);
        var scan = ParseScan(opts);

        var extractor = new FontExtractor
        {
            FontSize = size,
            Bold = opts.ContainsKey("--bold"),
            Italic = opts.ContainsKey("--italic")
        };

        var chars = text.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray();
        var rawGlyphs = chars.Length == 0
            ? new List<GlyphInfo>()
            : extractor.ExtractRange(new string(chars), font);

        var glyphs = new List<GlyphInfo>(rawGlyphs.Count);
        var missing = new List<char>();
        foreach (var glyph in rawGlyphs)
        {
            if (IsEmpty(glyph)) missing.Add(glyph.Character);
            glyphs.Add(ConvertGlyph(glyph, scan));
        }

        ReportMissing(missing, stderr);

        var output = ParseOutputOptions(opts);
        var result = output.Json
            ? BuildJson("font", font, size, scan, glyphs)
            : new OutputFormatter(BuildFormat(output)).FormatGlyphs(glyphs);
        WriteOutput(result, output.OutputPath, stdout);

        return opts.ContainsKey("--strict") && missing.Count > 0 ? ExitCodes.Failure : ExitCodes.Success;
    }

    private static int RunImage(Dictionary<string, string> opts, TextWriter stdout, TextWriter stderr)
    {
        var input = GetRequired(opts, "--input");
        var threshold = GetInt(opts, "--threshold", 128, 0, 255);
        var scan = ParseScan(opts);
        var extractor = new ImageExtractor { Threshold = threshold };

        if (opts.TryGetValue("--crop", out var cropRaw))
            ParseCrop(cropRaw, extractor);
        if (opts.TryGetValue("--scale", out var scaleRaw))
            ParseScale(scaleRaw, extractor);

        var matrix = extractor.Extract(input);
        if (matrix.Width == 0 || matrix.Height == 0)
        {
            stderr.WriteLine("error: 图像为空（裁剪区域可能无效）。");
            return ExitCodes.Failure;
        }

        var glyph = new GlyphInfo
        {
            Character = ' ',
            Width = matrix.Width,
            Height = matrix.Height,
            DotData = DotMatrixConverter.Convert(matrix.Data, matrix.Width, matrix.Height,
                scan.Mode, scan.MsbFirst, scan.LitIs1)
        };

        var output = ParseOutputOptions(opts);
        var result = output.Json
            ? BuildJson("image", null, null, scan, [glyph])
            : new OutputFormatter(BuildFormat(output)).FormatGlyph(glyph, "image");
        WriteOutput(result, output.OutputPath, stdout);
        return ExitCodes.Success;
    }

    private static int RunBatch(Dictionary<string, string> opts, TextWriter stdout, TextWriter stderr)
    {
        var ptl = GetRequired(opts, "--ptl");
        var font = GetRequired(opts, "--font");
        var size = GetInt(opts, "--size", 16, MinFontSize, MaxFontSize);
        var scan = ParseScan(opts);

        var reader = new PtlReader();
        var chars = reader.Read(ptl).SelectMany(c => c)
            .Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c))
            .ToList();

        // 去重后并行提取一次，再按原顺序（保留重复字符）映射回结果
        var unique = chars.Distinct().ToList();
        var extractor = new FontExtractor
        {
            FontSize = size,
            Bold = opts.ContainsKey("--bold"),
            Italic = opts.ContainsKey("--italic")
        };
        var extracted = unique.Count == 0
            ? new List<GlyphInfo>()
            : extractor.ExtractRange(new string(unique.ToArray()), font);
        var byChar = new Dictionary<char, GlyphInfo>(unique.Count);
        for (var i = 0; i < unique.Count; i++)
            byChar[unique[i]] = extracted[i];

        var glyphs = new List<GlyphInfo>(chars.Count);
        var missing = new List<char>();
        foreach (var ch in chars)
        {
            var glyph = byChar[ch];
            if (IsEmpty(glyph)) missing.Add(ch);
            glyphs.Add(ConvertGlyph(glyph, scan));
        }

        ReportMissing(missing, stderr);

        var output = ParseOutputOptions(opts);
        var result = output.Json
            ? BuildJson("batch", font, size, scan, glyphs)
            : new OutputFormatter(BuildFormat(output)).FormatGlyphs(glyphs);
        WriteOutput(result, output.OutputPath, stdout);

        return opts.ContainsKey("--strict") && missing.Count > 0 ? ExitCodes.Failure : ExitCodes.Success;
    }

    // ---------- 选项解析 ----------

    private static Dictionary<string, string> ParseOptions(string[] args, IReadOnlyDictionary<string, bool> spec)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token == "--")
            {
                if (i + 1 < args.Length)
                    throw new CliUsageException($"Unexpected argument: {args[i + 1]}");
                break;
            }
            if (!token.StartsWith("--", StringComparison.Ordinal))
                throw new CliUsageException($"Unexpected argument: {token}");

            var eq = token.IndexOf('=');
            var name = eq > 0 ? token[..eq] : token;
            if (!spec.TryGetValue(name, out var requiresValue))
                throw new CliUsageException($"Unknown option: {name}");
            if (values.ContainsKey(name))
                throw new CliUsageException($"Duplicate option: {name}");

            if (!requiresValue)
            {
                if (eq > 0)
                    throw new CliUsageException($"Option {name} does not take a value.");
                values[name] = "true";
                continue;
            }

            string value;
            if (eq > 0)
            {
                value = token[(eq + 1)..];
            }
            else
            {
                if (i + 1 >= args.Length)
                    throw new CliUsageException($"Option {name} requires a value.");
                value = args[++i];
            }
            values[name] = value;
        }
        return values;
    }

    private static string GetRequired(Dictionary<string, string> opts, string key)
    {
        if (!opts.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            throw new CliUsageException($"缺少必填选项: {key}");
        return value;
    }

    private static string GetString(Dictionary<string, string> opts, string key, string def) =>
        opts.TryGetValue(key, out var value) ? value : def;

    private static int GetInt(Dictionary<string, string> opts, string key, int def, int min, int max)
    {
        if (!opts.TryGetValue(key, out var raw)) return def;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new CliUsageException($"选项 {key} 需要整数，收到: {raw}");
        if (value < min || value > max)
            throw new CliUsageException($"选项 {key} 超出范围 {min}~{max}: {raw}");
        return value;
    }

    private static ScanOptions ParseScan(Dictionary<string, string> opts) => new(
        ParseMode(GetString(opts, "--mode", "row")),
        ParseBitOrder(GetString(opts, "--bit-order", "msb")),
        ParsePolarity(GetString(opts, "--polarity", "positive")));

    private static ScanMode ParseMode(string raw) => raw.ToLowerInvariant() switch
    {
        "row" or "row-major" => ScanMode.RowMajor,
        "column" or "col" or "column-major" => ScanMode.ColumnMajor,
        "row-progressive" or "row-prog" => ScanMode.RowProgressive,
        "column-progressive" or "col-progressive" or "column-prog" => ScanMode.ColumnProgressive,
        _ => throw new CliUsageException(
            $"无效的 --mode: {raw}。可选: row(row-major)、column(col/column-major)、row-progressive、column-progressive(col-progressive)")
    };

    private static bool ParseBitOrder(string raw) => raw.ToLowerInvariant() switch
    {
        "msb" or "msb-first" or "high" => true,
        "lsb" or "lsb-first" or "low" => false,
        _ => throw new CliUsageException($"无效的 --bit-order: {raw}。可选: msb、lsb")
    };

    private static bool ParsePolarity(string raw) => raw.ToLowerInvariant() switch
    {
        "positive" or "pos" or "high" => true,
        "negative" or "neg" or "low" => false,
        _ => throw new CliUsageException($"无效的 --polarity: {raw}。可选: positive、negative")
    };

    private static void ParseCrop(string raw, ImageExtractor extractor)
    {
        var parts = raw.Split(',');
        if (parts.Length != 4 ||
            !TryParseInt(parts[0], out var x) ||
            !TryParseInt(parts[1], out var y) ||
            !TryParseInt(parts[2], out var w) ||
            !TryParseInt(parts[3], out var h))
            throw new CliUsageException($"无效的 --crop: {raw}。格式: x,y,w,h（整数）");
        if (x < 0 || y < 0 || w < 1 || h < 1)
            throw new CliUsageException($"无效的 --crop: {raw}。要求 x,y >= 0 且 w,h >= 1");
        extractor.CropX = x;
        extractor.CropY = y;
        extractor.CropWidth = w;
        extractor.CropHeight = h;
    }

    private static void ParseScale(string raw, ImageExtractor extractor)
    {
        var parts = raw.Split(',');
        if (parts.Length != 2 ||
            !TryParseInt(parts[0], out var w) ||
            !TryParseInt(parts[1], out var h))
            throw new CliUsageException($"无效的 --scale: {raw}。格式: w,h（整数）");
        if (w < 1 || h < 1 || w > 8192 || h > 8192)
            throw new CliUsageException($"无效的 --scale: {raw}。要求 1~8192 之间");
        extractor.TargetWidth = w;
        extractor.TargetHeight = h;
    }

    private static bool TryParseInt(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    // ---------- 输出 ----------

    private static OutputOptions ParseOutputOptions(Dictionary<string, string> opts)
    {
        if (opts.ContainsKey("--hex") && opts.ContainsKey("--decimal"))
            throw new CliUsageException("--hex 与 --decimal 不能同时使用。");

        return new OutputOptions
        {
            Json = opts.ContainsKey("--json"),
            UseHex = !opts.ContainsKey("--decimal"),
            BytesPerLine = GetInt(opts, "--bytes-per-line", 16, 1, 4096),
            Prefix = opts.GetValueOrDefault("--prefix"),
            Suffix = opts.GetValueOrDefault("--suffix"),
            Comment = opts.GetValueOrDefault("--comment"),
            LineTemplate = opts.GetValueOrDefault("--line-template"),
            OutputPath = opts.GetValueOrDefault("--output")
        };
    }

    private static OutputFormat BuildFormat(OutputOptions output)
    {
        var format = new OutputFormat
        {
            UseHex = output.UseHex,
            BytesPerLine = output.BytesPerLine
        };
        if (output.Prefix != null) format.Prefix = output.Prefix;
        if (output.Suffix != null) format.Suffix = output.Suffix;
        if (output.Comment != null) format.Comment = output.Comment;
        if (output.LineTemplate != null) format.LineTemplate = output.LineTemplate;
        return format;
    }

    private static string BuildJson(string command, string? font, int? size, ScanOptions scan,
        IEnumerable<GlyphInfo> glyphs)
    {
        var dto = new OutputJson
        {
            Command = command,
            Font = font,
            Size = size,
            Mode = ModeName(scan.Mode),
            BitOrder = scan.MsbFirst ? "msb" : "lsb",
            Polarity = scan.LitIs1 ? "positive" : "negative",
            Glyphs = glyphs.Select(g => new GlyphJson
            {
                Char = g.Character.ToString(),
                Codepoint = g.Character,
                Width = g.Width,
                Height = g.Height,
                Bytes = g.DotData.Select(b => (int)b).ToArray()
            }).ToList()
        };
        return JsonSerializer.Serialize(dto, JsonOptions) + Environment.NewLine;
    }

    private static string ModeName(ScanMode mode) => mode switch
    {
        ScanMode.RowMajor => "row",
        ScanMode.ColumnMajor => "column",
        ScanMode.RowProgressive => "row-progressive",
        ScanMode.ColumnProgressive => "column-progressive",
        _ => mode.ToString()
    };

    private static GlyphInfo ConvertGlyph(GlyphInfo glyph, ScanOptions scan) => new()
    {
        Character = glyph.Character,
        Width = glyph.Width,
        Height = glyph.Height,
        DotData = DotMatrixConverter.Convert(glyph.DotData, glyph.Width, glyph.Height,
            scan.Mode, scan.MsbFirst, scan.LitIs1)
    };

    private static bool IsEmpty(GlyphInfo glyph) =>
        glyph.Width == 0 || glyph.Height == 0 || glyph.DotData.Length == 0;

    private static void ReportMissing(IReadOnlyList<char> missing, TextWriter stderr)
    {
        if (missing.Count == 0) return;
        var shown = missing.Take(20).Select(c => $"'{c}' (U+{(int)c:X4})");
        var list = string.Join(" ", shown);
        var suffix = missing.Count > 20 ? $" …共 {missing.Count} 个" : "";
        stderr.WriteLine($"warning: {missing.Count} 个字符渲染为空（缺字或字体不支持）: {list}{suffix}");
    }

    private static void WriteOutput(string text, string? outputPath, TextWriter stdout)
    {
        if (string.IsNullOrEmpty(outputPath) || outputPath == "-")
        {
            stdout.Write(text);
            return;
        }
        File.WriteAllText(outputPath, text, Utf8NoBom);
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: TOfont.Cli <command> [options]");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("  font   文字取模  --text <文本> | --text - | --text-file <文件>  --font <字体名>");
        writer.WriteLine("  image  图片取模  --input <图片路径>");
        writer.WriteLine("  batch  字体库批量取模  --ptl <PTL 文件>  --font <字体名>");
        writer.WriteLine("  crc    CRC 计算/附加/校验与预设列表（--action compute|append|verify|list）");
        writer.WriteLine("  data   数据工具子命令 checksum|transform|radix|bitfield|hexdump|carray");
        writer.WriteLine("  firmware  固件镜像子命令 info|convert|merge|shift|crop|fill|pad|diff");
        writer.WriteLine("  svd    SVD 子命令 info|search|decode|codegen");
        writer.WriteLine("  mcp    stdio MCP Server（按行 JSON-RPC，stdout 仅输出协议 JSON，日志写 stderr）");
        writer.WriteLine("  help   显示本帮助（或 --help / -h）");
        writer.WriteLine();
        writer.WriteLine("Common options:");
        writer.WriteLine("  --output <文件|->          输出目标，默认 stdout；- 表示 stdout");
        writer.WriteLine("  --json                     JSON 输出（font / image / batch 及新增命令）");
        writer.WriteLine("  --hex | --decimal          字节十六进制（默认）或十进制输出");
        writer.WriteLine("  --bytes-per-line <n>       每行字节数，默认 16（1~4096）");
        writer.WriteLine("  --prefix/--suffix/--comment/--line-template  自定义 C 输出模板");
        writer.WriteLine("  --verbose                  出错时输出完整堆栈（mcp 模式下日志写 stderr）");
        writer.WriteLine();
        writer.WriteLine("Scan options (font / image / batch):");
        writer.WriteLine("  --mode <row|column|row-progressive|column-progressive>  默认 row（别名 row-major/col/column-major 等）");
        writer.WriteLine("  --bit-order <msb|lsb>      高位在前（默认）/ 低位在前");
        writer.WriteLine("  --polarity <positive|negative>  阳码（默认）/ 阴码");
        writer.WriteLine();
        writer.WriteLine("Font / batch options:");
        writer.WriteLine("  --size <4-256>             字号，默认 16");
        writer.WriteLine("  --bold  --italic           粗体 / 斜体");
        writer.WriteLine("  --strict                   有渲染为空的字符时返回退出码 1");
        writer.WriteLine();
        writer.WriteLine("Image options:");
        writer.WriteLine("  --threshold <0-255>        二值化阈值，默认 128");
        writer.WriteLine("  --crop <x,y,w,h>           先裁剪");
        writer.WriteLine("  --scale <w,h>              缩放到指定尺寸");
        writer.WriteLine();
        writer.WriteLine("Data input options (crc / data):");
        writer.WriteLine("  --data <hex|text|->        数据字符串；- 表示从 stdin 读取");
        writer.WriteLine("  --data-file <文件>         从文件读取原始字节（与 --data 二选一）");
        writer.WriteLine("  --data-format <hex|text>   --data 的格式，默认 hex");
        writer.WriteLine("  --encoding <utf-8|ascii|utf-16le|utf-16be>  text 模式编码，默认 utf-8");
        writer.WriteLine();
        writer.WriteLine("crc:");
        writer.WriteLine("  --action <compute|append|verify|list>  默认 compute；verify 不匹配时退出码 1");
        writer.WriteLine("  --preset <id|名称>         使用内置预设（--action list 查看全部；如 crc16-modbus、crc32）");
        writer.WriteLine("  --width <1-64> --poly <值> --init <值> --xor-out <值> --reflect-in --reflect-out  自定义参数");
        writer.WriteLine("  --byte-order <big|little>  append/verify 的 CRC 字节序，默认 big");
        writer.WriteLine();
        writer.WriteLine("data:");
        writer.WriteLine("  data checksum [--algorithm sum|xor|lrc] [--width 8|16|32] <数据选项> [--json]");
        writer.WriteLine("  data transform --op <reverse-bytes|reverse-bits|bitwise-not|negate> [--group <n>] [--byte-order big|little] <数据选项>");
        writer.WriteLine("  data radix --value <整数> [--bit-width <1-64>] [--json]");
        writer.WriteLine("  data bitfield --action <extract|write|mask> --width <1-64> [--offset <0-63>] --value <值> [--field-value <值>]");
        writer.WriteLine("  data hexdump <数据选项> [--bytes-per-line 16] [--start-address 0] [--no-ascii]");
        writer.WriteLine("  data carray <数据选项> [--name data] [--bytes-per-line 12] [--no-length]");
        writer.WriteLine();
        writer.WriteLine("firmware (输出文件默认不覆盖，需 --overwrite；地址与数值支持 0x 十六进制):");
        writer.WriteLine("  firmware info --input <文件> [--from auto|bin|hex|s19] [--base-address 0] [--json]");
        writer.WriteLine("  firmware convert --input <文件> --output <文件> --to <bin|hex|s19> [--from ...] [--base-address 0]");
        writer.WriteLine("                   [--hole-fill 0] [--bytes-per-record 16] [--address-size auto|s19|s28|s37] [--entry <地址>] [--overwrite]");
        writer.WriteLine("  firmware merge --input <文件> [--base-address <基址>] [--offset <偏移>] [--format <输入格式>] ...");
        writer.WriteLine("                 --output <文件> --to <bin|hex|s19> [--overlap error|overwrite|keep-existing] [--hole-fill 0] [--overwrite]");
        writer.WriteLine("  firmware shift --input <文件> --offset <±偏移> --output <文件> --to <bin|hex|s19> [--overwrite]");
        writer.WriteLine("  firmware crop  --input <文件> --start <地址> --end <地址> --output <文件> --to <bin|hex|s19> [--overwrite]");
        writer.WriteLine("  firmware fill  --input <文件> [--fill 0] --output <文件> --to <bin|hex|s19> [--overwrite]   填补空洞");
        writer.WriteLine("  firmware pad   --input <文件> (--length <长度> | --end-address <地址>) [--fill 0] --output <文件> --to <bin|hex|s19> [--overwrite]");
        writer.WriteLine("  firmware diff  (--left <文件> | --left-hex <hex> | --left-base64 <b64>) (--right ... 同上) [--fill 0]");
        writer.WriteLine("                 [--max-ranges 256] [--max-rows 64] [--bytes-per-row 16] [--json]   完全一致退出码 0，有差异退出码 1");
        writer.WriteLine();
        writer.WriteLine("svd:");
        writer.WriteLine("  svd info    --input <svd文件> [--json]");
        writer.WriteLine("  svd search  --input <svd文件> --query <关键字> [--kind all|peripheral|register|field] [--limit 200] [--json]");
        writer.WriteLine("  svd decode  --input <svd文件> --peripheral <外设> --register <寄存器> --value <值> [--json]");
        writer.WriteLine("  svd codegen --input <svd文件> --peripheral <外设> --register <寄存器> [--kind reset-macros|value-macros|init|rmw] [--value <值>]");
        writer.WriteLine();
        writer.WriteLine("mcp:");
        writer.WriteLine("  mcp                       启动 stdio MCP Server（一行一条 JSON-RPC 消息，含 initialize/tools/list/tools/call 等）");
        writer.WriteLine("                            可被外部 MCP 客户端通过命令 \"TOfont.Cli mcp\" 启动；同一进程内维护独立串口会话");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 成功，1 运行失败（含 --strict 缺字、crc verify 失败、firmware diff 有差异），2 用法错误");
    }

    private static Exception Unwrap(Exception ex)
    {
        while (ex is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
            ex = aggregate.InnerExceptions[0];
        return ex;
    }

    private static Dictionary<string, bool> Merge(params Dictionary<string, bool>[] maps)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var map in maps)
        foreach (var pair in map)
            result[pair.Key] = pair.Value;
        return result;
    }

    private sealed record ScanOptions(ScanMode Mode, bool MsbFirst, bool LitIs1);

    private sealed class OutputOptions
    {
        public bool Json { get; init; }
        public bool UseHex { get; init; }
        public int BytesPerLine { get; init; }
        public string? Prefix { get; init; }
        public string? Suffix { get; init; }
        public string? Comment { get; init; }
        public string? LineTemplate { get; init; }
        public string? OutputPath { get; init; }
    }

    private sealed class OutputJson
    {
        public string Command { get; init; } = "";
        public string? Font { get; init; }
        public int? Size { get; init; }
        public string Mode { get; init; } = "";
        public string BitOrder { get; init; } = "";
        public string Polarity { get; init; } = "";
        public IReadOnlyList<GlyphJson> Glyphs { get; init; } = [];
    }

    private sealed class GlyphJson
    {
        public string Char { get; init; } = "";
        public int Codepoint { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int[] Bytes { get; init; } = [];
    }
}
