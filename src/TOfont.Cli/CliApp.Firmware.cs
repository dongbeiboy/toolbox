using System.Text;
using TOfont.Core.DataTools;
using TOfont.Core.Firmware;

namespace TOfont.Cli;

public static partial class CliApp
{
    private static readonly string[] CliOverlapNames = ["error", "overwrite", "keep-existing"];

    private static readonly Dictionary<string, bool> FirmwareCommonSpec = new(StringComparer.Ordinal)
    {
        ["--input"] = true,
        ["--output"] = true,
        ["--to"] = true,
        ["--from"] = true,
        ["--base-address"] = true,
        ["--hole-fill"] = true,
        ["--bytes-per-record"] = true,
        ["--address-size"] = true,
        ["--overwrite"] = false,
        ["--json"] = false,
        ["--verbose"] = false
    };

    private static FirmwareFormat? ParseFirmwareInputFormatCli(string raw) => raw switch
    {
        "auto" => null,
        "bin" => FirmwareFormat.Binary,
        "hex" => FirmwareFormat.IntelHex,
        "s19" => FirmwareFormat.SRecord,
        _ => throw new CliUsageException($"无效的输入格式: {raw}。可选: {string.Join("、", CliInputFormatNames)}")
    };

    private static FirmwareFormat ParseFirmwareOutputFormatCli(string raw) => raw switch
    {
        "bin" => FirmwareFormat.Binary,
        "hex" => FirmwareFormat.IntelHex,
        "s19" => FirmwareFormat.SRecord,
        _ => throw new CliUsageException($"无效的输出格式: {raw}。可选: {string.Join("、", CliOutputFormatNames)}")
    };

    private static SRecordAddressSize ParseCliAddressSize(string raw) => raw switch
    {
        "auto" => SRecordAddressSize.Auto,
        "s19" => SRecordAddressSize.Bits16,
        "s28" => SRecordAddressSize.Bits24,
        "s37" => SRecordAddressSize.Bits32,
        _ => throw new CliUsageException($"无效的 --address-size: {raw}。可选: {string.Join("、", CliAddressSizeNames)}")
    };

    private static OverlapPolicy ParseCliOverlap(string raw) => raw.ToLowerInvariant() switch
    {
        "error" => OverlapPolicy.Error,
        "overwrite" => OverlapPolicy.Overwrite,
        "keep-existing" or "keepexisting" => OverlapPolicy.KeepExisting,
        _ => throw new CliUsageException($"无效的 --overlap: {raw}。可选: {string.Join("、", CliOverlapNames)}")
    };

    private static (FirmwareImage Image, FirmwareFormat Format, string FullPath) LoadFirmwareInputCli(
        string path, string formatName, ulong baseAddress, string label = "固件文件")
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliUsageException($"{label}路径无效: {path}");
        }
        if (!File.Exists(full))
            throw new FileNotFoundException($"{label}不存在: {path}", full);
        var bytes = File.ReadAllBytes(full);
        var requested = ParseFirmwareInputFormatCli(formatName);
        var actual = requested ?? FirmwareFile.DetectFormat(full, bytes);
        return (FirmwareFile.Parse(bytes, actual, baseAddress), actual, full);
    }

    private static string ResolveCliOutput(string path, bool overwrite, params string?[] inputPaths)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new CliUsageException("缺少必填选项: --output");
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliUsageException($"--output 路径无效: {path}");
        }
        if (Directory.Exists(full))
            throw new CliUsageException($"--output 不能是目录: {path}");
        var directory = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new CliUsageException($"输出目录不存在: {directory}");
        foreach (var input in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(input)) continue;
            string inputFull;
            try { inputFull = Path.GetFullPath(input); }
            catch { continue; }
            if (string.Equals(inputFull, full, StringComparison.OrdinalIgnoreCase))
                throw new CliUsageException("--output 不能与输入文件相同。");
        }
        if (!overwrite && File.Exists(full))
            throw new CliUsageException($"输出文件已存在: {path}（如需覆盖请加 --overwrite）");
        return full;
    }

    private const long MaxFirmwareOutputBytes = 64L * 1024 * 1024;

    private static void EnsureFirmwareDenseLimit(ulong span, string operation)
    {
        if (span > (ulong)MaxFirmwareOutputBytes)
            throw new CliUsageException($"{operation} 输出跨度 {span} 字节，超过上限 {MaxFirmwareOutputBytes} 字节。");
    }

    private static long SaveFirmwareOutputCli(string outputFull, FirmwareImage image, FirmwareFormat format,
        int bytesPerRecord, byte holeFill, SRecordAddressSize addressSize, ulong? startAddress)
    {
        const long maxBytes = MaxFirmwareOutputBytes;
        if (format == FirmwareFormat.Binary && image.SpanBytes > (ulong)maxBytes)
            throw new InvalidOperationException($"BIN 输出需要展开跨度 {image.SpanBytes} 字节，超过上限 {maxBytes} 字节。");
        if (image.DataBytes > (ulong)maxBytes)
            throw new InvalidOperationException($"镜像数据 {image.DataBytes} 字节超过输出上限 {maxBytes} 字节。");
        FirmwareFile.Save(outputFull, image, format, bytesPerRecord, holeFill, addressSize, startAddress);
        return new FileInfo(outputFull).Length;
    }

    private static string HexAddr(ulong value) => "0x" + value.ToString("X");

    private static int WriteStandardOutput(string text, TextWriter stdout)
    {
        stdout.Write(text);
        if (!text.EndsWith('\n')) stdout.Write(Environment.NewLine);
        return ExitCodes.Success;
    }

    private static Dictionary<string, object?> BuildFirmwareSummaryJson(string command, FirmwareImage image,
        FirmwareFormat format, string outputFull, long outputBytes)
    {
        return new Dictionary<string, object?>
        {
            ["command"] = command,
            ["output"] = outputFull,
            ["outputFormat"] = FirmwareFile.GetFormatName(format),
            ["outputBytes"] = outputBytes,
            ["segmentCount"] = image.SegmentCount,
            ["minAddress"] = HexAddr(image.MinAddress),
            ["endAddress"] = HexAddr(image.EndAddress),
            ["dataBytes"] = image.DataBytes,
            ["spanBytes"] = image.SpanBytes,
            ["holeBytes"] = image.HoleBytes,
            ["entryPoint"] = image.EntryPoint.HasValue ? HexAddr(image.EntryPoint.Value) : null
        };
    }

    private static string BuildFirmwareSummaryText(FirmwareImage image, FirmwareFormat format,
        string outputFull, long outputBytes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"已写入: {outputFull}");
        sb.AppendLine($"格式: {FirmwareFile.GetFormatName(format)}，大小: {outputBytes} 字节");
        sb.AppendLine($"段数: {image.SegmentCount}，数据字节: {image.DataBytes}，地址范围: {HexAddr(image.MinAddress)} - {HexAddr(image.EndAddress)}，跨度: {image.SpanBytes}，空洞: {image.HoleBytes}");
        sb.AppendLine($"入口地址: {(image.EntryPoint.HasValue ? HexAddr(image.EntryPoint.Value) : "-")}");
        return sb.ToString();
    }

    private static int RunFirmware(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (IsHelpRequest(args))
        {
            PrintUsage(stdout);
            return ExitCodes.Success;
        }
        if (args.Length == 0)
            throw new CliUsageException("firmware 需要子命令: info、convert、merge、shift、crop、fill、pad、diff");

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "info" => RunFirmwareInfo(rest, stdout),
            "convert" => RunFirmwareConvert(rest, stdout),
            "merge" => RunFirmwareMerge(rest, stdout),
            "shift" => RunFirmwareTransform("shift", rest, stdout),
            "crop" => RunFirmwareTransform("crop", rest, stdout),
            "fill" or "fill-holes" => RunFirmwareTransform("fill", rest, stdout),
            "pad" => RunFirmwareTransform("pad", rest, stdout),
            "diff" => RunFirmwareDiff(rest, stdout),
            _ => throw new CliUsageException(
                $"未知 firmware 子命令: {args[0]}。可用: info、convert、merge、shift、crop、fill、pad、diff")
        };
    }

    private static int RunFirmwareInfo(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--input"] = true,
            ["--format"] = true,
            ["--from"] = true,
            ["--base-address"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        if (opts.Has("--format") && opts.Has("--from"))
            throw new CliUsageException("--format 与 --from 不能同时使用。");
        var input = opts.Require("--input");
        var formatName = opts.Has("--format")
            ? opts.GetEnum("--format", CliInputFormatNames, "auto")
            : opts.GetEnum("--from", CliInputFormatNames, "auto");
        var baseAddress = opts.GetUlong("--base-address", 0);

        var (image, actualFormat, fullPath) = LoadFirmwareInputCli(input, formatName, baseAddress);
        const int maxListedSegments = 256;

        if (opts.Has("--json"))
        {
            var segments = new List<object>();
            var truncated = false;
            for (var i = 0; i < image.SegmentCount; i++)
            {
                if (i >= maxListedSegments)
                {
                    truncated = true;
                    break;
                }
                var segment = image.Segments[i];
                segments.Add(new
                {
                    address = HexAddr(segment.Address),
                    length = segment.Length,
                    endAddress = HexAddr(segment.EndAddress)
                });
            }
            var json = new Dictionary<string, object?>
            {
                ["command"] = "info",
                ["input"] = fullPath,
                ["format"] = FirmwareFile.GetFormatName(actualFormat),
                ["segmentCount"] = image.SegmentCount,
                ["minAddress"] = HexAddr(image.MinAddress),
                ["endAddress"] = HexAddr(image.EndAddress),
                ["dataBytes"] = image.DataBytes,
                ["spanBytes"] = image.SpanBytes,
                ["holeBytes"] = image.HoleBytes,
                ["entryPoint"] = image.EntryPoint.HasValue ? HexAddr(image.EntryPoint.Value) : null,
                ["segments"] = segments,
                ["segmentsTruncated"] = truncated
            };
            if (image.SpanBytes <= 64UL * 1024 * 1024)
            {
                json["sha256"] = FirmwareDigest.ComputeSha256(image, 0);
                json["crc32"] = FirmwareDigest.FormatCrc32(FirmwareDigest.ComputeCrc32(image, 0));
            }
            else
            {
                json["digestSkipped"] = "镜像跨度超过 64 MiB，未计算摘要。";
            }
            return EmitCliOutput(FormatCliJson(json), opts, stdout);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"输入: {fullPath}");
        sb.AppendLine($"格式: {FirmwareFile.GetFormatName(actualFormat)}");
        sb.AppendLine($"段数: {image.SegmentCount}");
        sb.AppendLine($"数据字节: {image.DataBytes}");
        sb.AppendLine($"地址范围: {HexAddr(image.MinAddress)} - {HexAddr(image.EndAddress)}（跨度 {image.SpanBytes} 字节，空洞 {image.HoleBytes} 字节）");
        sb.AppendLine($"入口地址: {(image.EntryPoint.HasValue ? HexAddr(image.EntryPoint.Value) : "-")}");
        if (image.SegmentCount > 0)
        {
            sb.AppendLine("段列表:");
            for (var i = 0; i < image.SegmentCount && i < maxListedSegments; i++)
            {
                var segment = image.Segments[i];
                sb.AppendLine($"  {HexAddr(segment.Address)}  长度 {segment.Length}  结束 {HexAddr(segment.EndAddress)}");
            }
            if (image.SegmentCount > maxListedSegments)
                sb.AppendLine($"  … 其余 {image.SegmentCount - maxListedSegments} 段未显示");
        }
        if (image.SpanBytes <= 64UL * 1024 * 1024)
        {
            sb.AppendLine($"SHA-256: {FirmwareDigest.ComputeSha256(image, 0)}");
            sb.AppendLine($"CRC32: {FirmwareDigest.FormatCrc32(FirmwareDigest.ComputeCrc32(image, 0))}");
        }
        else
        {
            sb.AppendLine("摘要: 镜像跨度超过 64 MiB，已跳过。");
        }
        return EmitCliOutput(sb.ToString(), opts, stdout);
    }

    private static int RunFirmwareConvert(string[] args, TextWriter stdout)
    {
        var spec = Merge(FirmwareCommonSpec, new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--entry"] = true
        });
        var opts = ParseCliOptions(args, spec);
        var input = opts.Require("--input");
        var outputRaw = opts.Require("--output");
        var toName = opts.RequireEnum("--to", CliOutputFormatNames);
        var fromName = opts.GetEnum("--from", CliInputFormatNames, "auto");
        var baseAddress = opts.GetUlong("--base-address", 0);

        var (image, _, fullPath) = LoadFirmwareInputCli(input, fromName, baseAddress);
        var outputFull = ResolveCliOutput(outputRaw, opts.Has("--overwrite"), fullPath);
        var format = ParseFirmwareOutputFormatCli(toName);
        var holeFill = (byte)opts.GetUlong("--hole-fill", 0, 0, 255);
        var bytesPerRecord = opts.GetInt("--bytes-per-record", 16, 1, 250);
        var addressSize = ParseCliAddressSize(opts.GetEnum("--address-size", CliAddressSizeNames, "auto"));
        ulong? entry = opts.Has("--entry") ? opts.RequireUlong("--entry") : null;

        var written = SaveFirmwareOutputCli(outputFull, image, format, bytesPerRecord, holeFill, addressSize, entry);
        if (opts.Has("--json"))
            return WriteStandardOutput(FormatCliJson(BuildFirmwareSummaryJson("convert", image, format, outputFull, written)), stdout);
        return WriteStandardOutput(BuildFirmwareSummaryText(image, format, outputFull, written), stdout);
    }

    private static int RunFirmwareMerge(string[] args, TextWriter stdout)
    {
        var items = new List<(string Path, string Format, ulong Base, long Offset)>();
        string? currentPath = null;
        var currentFormat = "auto";
        ulong currentBase = 0;
        long currentOffset = 0;

        void Commit()
        {
            if (currentPath == null) return;
            items.Add((currentPath, currentFormat, currentBase, currentOffset));
            currentPath = null;
            currentFormat = "auto";
            currentBase = 0;
            currentOffset = 0;
        }

        var singles = new Dictionary<string, string>(StringComparer.Ordinal);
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
            var takesValue = name switch
            {
                "--input" or "--base-address" or "--offset" or "--format" or "--output" or "--to" or "--overlap"
                    or "--hole-fill" or "--bytes-per-record" or "--address-size" => true,
                "--overwrite" or "--json" or "--verbose" => false,
                _ => throw new CliUsageException($"Unknown option: {name}")
            };
            string value = "";
            if (takesValue)
            {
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
            }
            else if (eq > 0)
            {
                throw new CliUsageException($"Option {name} does not take a value.");
            }

            switch (name)
            {
                case "--input":
                    Commit();
                    currentPath = value;
                    break;
                case "--base-address":
                    if (currentPath == null)
                        throw new CliUsageException("--base-address 必须跟在 --input 之后。");
                    currentBase = ParseUlongOption("--base-address", value, null, null);
                    break;
                case "--offset":
                    if (currentPath == null)
                        throw new CliUsageException("--offset 必须跟在 --input 之后。");
                    currentOffset = ParseLongOption("--offset", value);
                    break;
                case "--format":
                    if (currentPath == null)
                        throw new CliUsageException("--format 必须跟在 --input 之后。");
                    currentFormat = MatchEnumOption("--format", value, CliInputFormatNames);
                    break;
                default:
                    if (singles.ContainsKey(name))
                        throw new CliUsageException($"Duplicate option: {name}");
                    singles[name] = takesValue ? value : "true";
                    break;
            }
        }
        Commit();
        if (items.Count == 0)
            throw new CliUsageException("缺少必填选项: --input");

        var opts = new CliOptionSet(singles.ToDictionary(
            kv => kv.Key, kv => new List<string> { kv.Value }, StringComparer.Ordinal));
        var outputRaw = opts.Require("--output");
        var toName = opts.RequireEnum("--to", CliOutputFormatNames);
        var overlap = ParseCliOverlap(opts.GetEnum("--overlap", CliOverlapNames, "error"));
        var holeFill = (byte)opts.GetUlong("--hole-fill", 0, 0, 255);
        var bytesPerRecord = opts.GetInt("--bytes-per-record", 16, 1, 250);
        var addressSize = ParseCliAddressSize(opts.GetEnum("--address-size", CliAddressSizeNames, "auto"));

        var mergeItems = new List<FirmwareMergeItem>();
        var fullPaths = new List<string>();
        foreach (var item in items)
        {
            var (image, _, fullPath) = LoadFirmwareInputCli(item.Path, item.Format, item.Base);
            fullPaths.Add(fullPath);
            mergeItems.Add(new FirmwareMergeItem(image, item.Offset));
        }

        FirmwareImage merged;
        try
        {
            merged = FirmwareOperations.Merge(mergeItems, overlap);
        }
        catch (FirmwareOverlapException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }
        var outputFull = ResolveCliOutput(outputRaw, opts.Has("--overwrite"), [.. fullPaths]);
        var format = ParseFirmwareOutputFormatCli(toName);
        var written = SaveFirmwareOutputCli(outputFull, merged, format, bytesPerRecord, holeFill, addressSize, null);
        if (opts.Has("--json"))
        {
            var json = BuildFirmwareSummaryJson("merge", merged, format, outputFull, written);
            json["mergedInputs"] = items.Count;
            return WriteStandardOutput(FormatCliJson(json), stdout);
        }
        var sb = new StringBuilder();
        sb.Append(BuildFirmwareSummaryText(merged, format, outputFull, written));
        sb.AppendLine($"合并输入数: {items.Count}");
        return WriteStandardOutput(sb.ToString(), stdout);
    }

    private static int RunFirmwareTransform(string operation, string[] args, TextWriter stdout)
    {
        var extras = new Dictionary<string, bool>(StringComparer.Ordinal);
        switch (operation)
        {
            case "shift":
                extras["--offset"] = true;
                break;
            case "crop":
                extras["--start"] = true;
                extras["--end"] = true;
                break;
            case "fill":
                extras["--fill"] = true;
                break;
            case "pad":
                extras["--fill"] = true;
                extras["--length"] = true;
                extras["--end-address"] = true;
                break;
        }
        var opts = ParseCliOptions(args, Merge(FirmwareCommonSpec, extras));
        var input = opts.Require("--input");
        var outputRaw = opts.Require("--output");
        var toName = opts.RequireEnum("--to", CliOutputFormatNames);
        var fromName = opts.GetEnum("--from", CliInputFormatNames, "auto");
        var baseAddress = opts.GetUlong("--base-address", 0);

        var (image, _, fullPath) = LoadFirmwareInputCli(input, fromName, baseAddress);
        FirmwareImage result;
        try
        {
            switch (operation)
            {
                case "shift":
                {
                    var offset = opts.RequireLong("--offset");
                    result = FirmwareOperations.Relocate(image, offset);
                    break;
                }
                case "crop":
                {
                    var start = opts.RequireUlong("--start");
                    var end = opts.RequireUlong("--end");
                    if (end <= start)
                        throw new CliUsageException("--end 必须大于 --start。");
                    result = image.Crop(start, end);
                    break;
                }
                case "fill":
                    EnsureFirmwareDenseLimit(image.SpanBytes, "fill_holes");
                    result = image.FillHoles((byte)opts.GetUlong("--fill", 0, 0, 255));
                    break;
                default:
                {
                    var fill = (byte)opts.GetUlong("--fill", 0, 0, 255);
                    var hasLength = opts.Has("--length");
                    var hasEnd = opts.Has("--end-address");
                    if (hasLength == hasEnd)
                        throw new CliUsageException("pad 需要且只能提供 --length 或 --end-address 之一。");
                    if (hasLength)
                    {
                        var length = opts.RequireUlong("--length", 1);
                        EnsureFirmwareDenseLimit(length, "pad");
                        result = image.PadToLength(length, fill);
                    }
                    else
                    {
                        var endAddress = opts.RequireUlong("--end-address");
                        if (endAddress > image.MinAddress)
                            EnsureFirmwareDenseLimit(endAddress - image.MinAddress, "pad");
                        result = image.PadToEndAddress(endAddress, fill);
                    }
                    break;
                }
            }
        }
        catch (CliUsageException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            throw new CliUsageException(ex.Message);
        }

        var outputFull = ResolveCliOutput(outputRaw, opts.Has("--overwrite"), fullPath);
        var format = ParseFirmwareOutputFormatCli(toName);
        var holeFill = (byte)opts.GetUlong("--hole-fill", 0, 0, 255);
        var bytesPerRecord = opts.GetInt("--bytes-per-record", 16, 1, 250);
        var addressSize = ParseCliAddressSize(opts.GetEnum("--address-size", CliAddressSizeNames, "auto"));
        var written = SaveFirmwareOutputCli(outputFull, result, format, bytesPerRecord, holeFill, addressSize, null);

        if (opts.Has("--json"))
        {
            var json = BuildFirmwareSummaryJson(operation, result, format, outputFull, written);
            json["operation"] = operation;
            return WriteStandardOutput(FormatCliJson(json), stdout);
        }
        return WriteStandardOutput(BuildFirmwareSummaryText(result, format, outputFull, written), stdout);
    }

    private static int RunFirmwareDiff(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--left"] = true,
            ["--right"] = true,
            ["--left-hex"] = true,
            ["--right-hex"] = true,
            ["--left-base64"] = true,
            ["--right-base64"] = true,
            ["--left-format"] = true,
            ["--right-format"] = true,
            ["--left-base-address"] = true,
            ["--right-base-address"] = true,
            ["--fill"] = true,
            ["--max-ranges"] = true,
            ["--max-rows"] = true,
            ["--bytes-per-row"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);

        var left = ResolveDiffSideCli(opts, "--left");
        var right = ResolveDiffSideCli(opts, "--right");
        var diff = FirmwareDiff.Compare(left.Image, right.Image, new FirmwareDiffOptions
        {
            HoleFill = (byte)opts.GetUlong("--fill", 0, 0, 255),
            MaxRanges = opts.GetInt("--max-ranges", 256, 0, 100_000),
            MaxRows = opts.GetInt("--max-rows", 64, 0, 1000),
            BytesPerRow = opts.GetInt("--bytes-per-row", 16, 1, 256)
        });

        var exitCode = diff.Identical ? ExitCodes.Success : ExitCodes.Failure;
        if (opts.Has("--json"))
        {
            var json = new Dictionary<string, object?>
            {
                ["command"] = "diff",
                ["identical"] = diff.Identical,
                ["totalDifferentBytes"] = diff.TotalDifferentBytes,
                ["firstDifferenceAddress"] = diff.FirstDifferenceAddress.HasValue ? HexAddr(diff.FirstDifferenceAddress.Value) : null,
                ["totalRangeCount"] = diff.TotalRangeCount,
                ["rangesTruncated"] = diff.RangesTruncated,
                ["ranges"] = diff.Ranges.Select(r => new
                {
                    address = HexAddr(r.Address),
                    length = r.Length,
                    endAddress = HexAddr(r.EndAddress)
                }).ToArray(),
                ["rowsTruncated"] = diff.RowsTruncated,
                ["rows"] = diff.Rows.Select(r => new
                {
                    address = HexAddr(r.Address),
                    left = DataInput.FormatHex(r.Left),
                    right = DataInput.FormatHex(r.Right)
                }).ToArray(),
                ["holeFill"] = diff.HoleFill,
                ["left"] = new { source = left.Source, minAddress = HexAddr(left.Image.MinAddress), dataBytes = left.Image.DataBytes, spanBytes = left.Image.SpanBytes },
                ["right"] = new { source = right.Source, minAddress = HexAddr(right.Image.MinAddress), dataBytes = right.Image.DataBytes, spanBytes = right.Image.SpanBytes }
            };
            return EmitCliOutput(FormatCliJson(json), opts, stdout, exitCode);
        }

        var sb = new StringBuilder();
        if (diff.Identical)
        {
            sb.AppendLine("比较结果: 完全一致 (0 字节不同)");
        }
        else
        {
            sb.AppendLine($"比较结果: 有差异，共 {diff.TotalDifferentBytes} 字节不同");
            if (diff.FirstDifferenceAddress.HasValue)
                sb.AppendLine($"首次差异地址: {HexAddr(diff.FirstDifferenceAddress.Value)}");
            sb.AppendLine($"差异区间（共 {diff.TotalRangeCount} 个，显示 {diff.Ranges.Count} 个）:");
            foreach (var range in diff.Ranges)
                sb.AppendLine($"  {HexAddr(range.Address)} - {HexAddr(range.EndAddress)} ({range.Length} 字节)");
            if (diff.RangesTruncated)
                sb.AppendLine($"  … 其余 {diff.TotalRangeCount - diff.Ranges.Count} 个区间未显示");
            if (diff.Rows.Count > 0)
            {
                sb.AppendLine($"差异对照（显示 {diff.Rows.Count} 行{(diff.RowsTruncated ? "，已截断" : "")}）:");
                foreach (var row in diff.Rows)
                    sb.AppendLine($"  {HexAddr(row.Address)}  {DataInput.FormatHex(row.Left)} | {DataInput.FormatHex(row.Right)}");
            }
        }
        return EmitCliOutput(sb.ToString(), opts, stdout, exitCode);
    }

    private static (FirmwareImage Image, string Source, string? FullPath) ResolveDiffSideCli(CliOptionSet opts, string prefix)
    {
        var path = opts.Get(prefix);
        var hex = opts.Get(prefix + "-hex");
        var base64 = opts.Get(prefix + "-base64");
        var count = (path != null ? 1 : 0) + (hex != null ? 1 : 0) + (base64 != null ? 1 : 0);
        if (count != 1)
            throw new CliUsageException($"{prefix} 必须且只能提供文件路径、{prefix}-hex 或 {prefix}-base64 之一。");

        var formatName = opts.GetEnum(prefix + "-format", CliInputFormatNames, "auto");
        var baseAddress = opts.GetUlong(prefix + "-base-address", 0);

        if (path != null)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new CliUsageException($"选项 {prefix} 不能为空。");
            var (image, _, fullPath) = LoadFirmwareInputCli(path, formatName, baseAddress, $"{prefix} 固件文件");
            return (image, fullPath, fullPath);
        }

        byte[] bytes;
        if (hex != null)
        {
            try
            {
                bytes = DataInput.ParseHex(hex);
            }
            catch (FormatException ex)
            {
                throw new CliUsageException($"{prefix}-hex 无效：{ex.Message}");
            }
        }
        else
        {
            try
            {
                bytes = Convert.FromBase64String(base64!);
            }
            catch (FormatException)
            {
                throw new CliUsageException($"{prefix}-base64 不是有效的 Base64 字符串。");
            }
        }
        if (bytes.Length > 1024 * 1024)
            throw new CliUsageException($"内联固件数据过大：{bytes.Length} 字节，上限 1 MiB，请改用文件路径。");
        var format = formatName == "auto" ? FirmwareFormat.Binary : ParseFirmwareOutputFormatCli(formatName);
        var parsed = FirmwareFile.Parse(bytes, format, baseAddress);
        return (parsed, hex != null ? "inline:hex" : "inline:base64", null);
    }
}
