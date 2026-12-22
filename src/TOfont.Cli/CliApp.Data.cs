using System.Text;
using TOfont.Core.DataTools;

namespace TOfont.Cli;

public static partial class CliApp
{
    private static readonly Dictionary<string, bool> CrcSpec = new(StringComparer.Ordinal)
    {
        ["--data"] = true,
        ["--data-file"] = true,
        ["--data-format"] = true,
        ["--encoding"] = true,
        ["--json"] = false,
        ["--output"] = true,
        ["--verbose"] = false,
        ["--action"] = true,
        ["--preset"] = true,
        ["--width"] = true,
        ["--poly"] = true,
        ["--init"] = true,
        ["--xor-out"] = true,
        ["--reflect-in"] = false,
        ["--reflect-out"] = false,
        ["--byte-order"] = true,
        ["--list"] = false
    };

    // ========== crc ==========

    private static int RunCrc(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (IsHelpRequest(args))
        {
            PrintUsage(stdout);
            return ExitCodes.Success;
        }

        var opts = ParseCliOptions(args, CrcSpec);
        var action = opts.GetEnum("--action", ["compute", "append", "verify", "list"], "compute");
        if (opts.Has("--list"))
        {
            if (opts.Has("--action") && action != "list")
                throw new CliUsageException("--list 与 --action 不能同时使用。");
            action = "list";
        }

        if (action == "list")
        {
            if (opts.Has("--json"))
            {
                var list = CrcPresets.All.Select(p => new
                {
                    id = p.Id,
                    name = p.Name,
                    width = p.Parameters.Width,
                    polynomial = CrcCalculator.FormatHex(p.Parameters.Polynomial, p.Parameters.Width),
                    initial = CrcCalculator.FormatHex(p.Parameters.InitialValue, p.Parameters.Width),
                    xorOut = CrcCalculator.FormatHex(p.Parameters.XorOutput, p.Parameters.Width),
                    reflectIn = p.Parameters.ReflectInput,
                    reflectOut = p.Parameters.ReflectOutput,
                    check = p.CheckHex
                }).ToArray();
                return EmitCliOutput(FormatCliJson(new { command = "crc", action = "list", presets = list }), opts, stdout);
            }

            var sb = new StringBuilder();
            foreach (var preset in CrcPresets.All)
            {
                var p = preset.Parameters;
                sb.Append(preset.Id.PadRight(20));
                sb.Append(' ');
                sb.Append(preset.Name.PadRight(20));
                sb.Append(' ');
                sb.Append(p.Width.ToString().PadLeft(2));
                sb.Append("  poly=").Append(CrcCalculator.FormatHex(p.Polynomial, p.Width));
                sb.Append(" init=").Append(CrcCalculator.FormatHex(p.InitialValue, p.Width));
                sb.Append(" xorOut=").Append(CrcCalculator.FormatHex(p.XorOutput, p.Width));
                sb.Append(" reflectIn=").Append(p.ReflectInput ? "true" : "false");
                sb.Append(" reflectOut=").Append(p.ReflectOutput ? "true" : "false");
                sb.Append(" check=").Append(preset.CheckHex);
                sb.AppendLine();
            }
            return EmitCliOutput(sb.ToString(), opts, stdout);
        }

        var presetName = opts.Get("--preset");
        var hasCustom = opts.Has("--width") || opts.Has("--poly") || opts.Has("--init") ||
                        opts.Has("--xor-out") || opts.Has("--reflect-in") || opts.Has("--reflect-out");
        if (!string.IsNullOrWhiteSpace(presetName) && hasCustom)
            throw new CliUsageException("--preset 与自定义参数（--width/--poly/--init/--xor-out/--reflect-*）不能同时使用。");

        CrcParameters parameters;
        string algorithmName;
        if (!string.IsNullOrWhiteSpace(presetName))
        {
            var preset = FindCrcPresetCli(presetName)
                ?? throw new CliUsageException(
                    $"未知 CRC 预设: {presetName}。可用: {string.Join(", ", CrcPresets.All.Select(p => p.Id))}（--action list 查看全部）");
            parameters = preset.Parameters;
            algorithmName = preset.Name;
        }
        else if (hasCustom)
        {
            var width = opts.RequireInt("--width", 1, 64);
            var polynomial = opts.RequireUlong("--poly");
            var initial = opts.GetUlong("--init", 0);
            var xorOut = opts.GetUlong("--xor-out", 0);
            parameters = new CrcParameters(width, polynomial, initial, xorOut,
                opts.Has("--reflect-in"), opts.Has("--reflect-out"));
            try
            {
                parameters.Validate();
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new CliUsageException(ex.Message);
            }
            algorithmName = "custom";
        }
        else
        {
            throw new CliUsageException("需要 --preset <预设> 或自定义参数（--width 与 --poly 等），或使用 --action list 查看预设。");
        }

        var data = ReadCliData(opts, stdin);
        var byteOrder = opts.GetEnum("--byte-order", ["big", "little"], "big");
        var bigEndian = byteOrder == "big";

        switch (action)
        {
            case "append":
            {
                var crc = CrcCalculator.Compute(data, parameters);
                var appended = CrcCalculator.Append(data, parameters, bigEndian);
                if (opts.Has("--json"))
                {
                    return EmitCliOutput(FormatCliJson(new
                    {
                        command = "crc",
                        action = "append",
                        algorithm = algorithmName,
                        width = parameters.Width,
                        byteOrder,
                        inputBytes = data.Length,
                        crc,
                        hex = CrcCalculator.FormatHex(crc, parameters.Width),
                        appendedBytes = appended.Length - data.Length,
                        outputLength = appended.Length,
                        outputHex = DataInput.FormatHex(appended)
                    }), opts, stdout);
                }
                var text = new StringBuilder();
                text.AppendLine($"算法: {algorithmName}");
                text.AppendLine($"CRC: {CrcCalculator.FormatHex(crc, parameters.Width)} ({crc})");
                text.AppendLine($"字节序: {byteOrder}");
                text.AppendLine($"附加后数据 ({appended.Length} 字节): {DataInput.FormatHex(appended)}");
                return EmitCliOutput(text.ToString(), opts, stdout);
            }
            case "verify":
            {
                bool valid;
                ulong expected, computed;
                try
                {
                    valid = CrcCalculator.Verify(data, parameters, bigEndian, out expected, out computed);
                }
                catch (ArgumentException ex)
                {
                    throw new CliUsageException(ex.Message);
                }
                var exitCode = valid ? ExitCodes.Success : ExitCodes.Failure;
                if (opts.Has("--json"))
                {
                    return EmitCliOutput(FormatCliJson(new
                    {
                        command = "crc",
                        action = "verify",
                        algorithm = algorithmName,
                        width = parameters.Width,
                        byteOrder,
                        valid,
                        expected = CrcCalculator.FormatHex(expected, parameters.Width),
                        computed = CrcCalculator.FormatHex(computed, parameters.Width),
                        expectedValue = expected,
                        computedValue = computed,
                        payloadBytes = Math.Max(0, data.Length - CrcCalculator.WidthBytes(parameters.Width))
                    }), opts, stdout, exitCode);
                }
                var text = new StringBuilder();
                text.AppendLine($"算法: {algorithmName}");
                text.AppendLine($"校验: {(valid ? "PASS" : "FAIL")}");
                text.AppendLine($"期望 CRC: {CrcCalculator.FormatHex(expected, parameters.Width)}");
                text.AppendLine($"计算 CRC: {CrcCalculator.FormatHex(computed, parameters.Width)}");
                text.AppendLine($"数据字节（不含 CRC）: {Math.Max(0, data.Length - CrcCalculator.WidthBytes(parameters.Width))}");
                return EmitCliOutput(text.ToString(), opts, stdout, exitCode);
            }
            default:
            {
                var crc = CrcCalculator.Compute(data, parameters);
                var big = CrcCalculator.GetCrcBytes(crc, parameters.Width, bigEndian: true);
                var little = CrcCalculator.GetCrcBytes(crc, parameters.Width, bigEndian: false);
                if (opts.Has("--json"))
                {
                    return EmitCliOutput(FormatCliJson(new
                    {
                        command = "crc",
                        action = "compute",
                        algorithm = algorithmName,
                        width = parameters.Width,
                        inputBytes = data.Length,
                        crc,
                        hex = CrcCalculator.FormatHex(crc, parameters.Width),
                        bytesBigEndian = DataInput.FormatHex(big),
                        bytesLittleEndian = DataInput.FormatHex(little)
                    }), opts, stdout);
                }
                var text = new StringBuilder();
                text.AppendLine($"算法: {algorithmName}");
                text.AppendLine($"CRC: {CrcCalculator.FormatHex(crc, parameters.Width)} ({crc})");
                text.AppendLine($"大端字节: {DataInput.FormatHex(big)}");
                text.AppendLine($"小端字节: {DataInput.FormatHex(little)}");
                text.AppendLine($"输入字节: {data.Length}");
                return EmitCliOutput(text.ToString(), opts, stdout);
            }
        }
    }

    private static CrcPreset? FindCrcPresetCli(string name)
    {
        var trimmed = name.Trim();
        var normalized = NormalizeCrcKey(trimmed);
        foreach (var preset in CrcPresets.All)
        {
            if (string.Equals(preset.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preset.Name, trimmed, StringComparison.OrdinalIgnoreCase) ||
                NormalizeCrcKey(preset.Id) == normalized ||
                NormalizeCrcKey(preset.Name) == normalized)
                return preset;
        }
        return null;
    }

    private static string NormalizeCrcKey(string value) =>
        new(value.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // ========== data ==========

    private static int RunData(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (IsHelpRequest(args))
        {
            PrintUsage(stdout);
            return ExitCodes.Success;
        }
        if (args.Length == 0)
            throw new CliUsageException("data 需要子命令: checksum、transform、radix、bitfield、hexdump、carray");

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "checksum" => RunDataChecksum(rest, stdout, stdin),
            "transform" => RunDataTransform(rest, stdout, stdin),
            "radix" => RunDataRadix(rest, stdout),
            "bitfield" => RunDataBitfield(rest, stdout),
            "hexdump" => RunDataHexDump(rest, stdout, stdin),
            "carray" => RunDataCArray(rest, stdout, stdin),
            _ => throw new CliUsageException($"未知 data 子命令: {args[0]}。可用: checksum、transform、radix、bitfield、hexdump、carray")
        };
    }

    private static int RunDataChecksum(string[] args, TextWriter stdout, TextReader stdin)
    {
        var spec = Merge(DataInputSpec, new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--algorithm"] = true,
            ["--width"] = true
        });
        var opts = ParseCliOptions(args, spec);
        var algorithm = opts.GetEnum("--algorithm", ["sum", "xor", "lrc"], "sum");
        var hasWidth = opts.Has("--width");
        var width = opts.GetInt("--width", 8, 8, 32);
        var data = ReadCliData(opts, stdin);

        ulong value;
        int effectiveWidth;
        if (algorithm == "sum")
        {
            if (width is not (8 or 16 or 32))
                throw new CliUsageException($"--width 仅支持 8、16、32（sum），收到: {width}");
            value = ChecksumCalculator.Sum(data, width);
            effectiveWidth = width;
        }
        else
        {
            if (hasWidth && width != 8)
                throw new CliUsageException($"--width 仅适用于 sum（xor/lrc 固定 8 位），收到: {width}");
            value = algorithm == "xor" ? ChecksumCalculator.Xor(data) : ChecksumCalculator.Lrc(data);
            effectiveWidth = 8;
        }
        var hex = "0x" + value.ToString("X" + (effectiveWidth + 3) / 4);

        if (opts.Has("--json"))
        {
            return EmitCliOutput(FormatCliJson(new
            {
                command = "checksum",
                algorithm,
                width = effectiveWidth,
                inputBytes = data.Length,
                value,
                hex
            }), opts, stdout);
        }
        return EmitCliOutput($"{algorithm.ToUpperInvariant()}{effectiveWidth}: {hex} ({value})\n", opts, stdout);
    }

    private static int RunDataTransform(string[] args, TextWriter stdout, TextReader stdin)
    {
        var spec = Merge(DataInputSpec, new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--op"] = true,
            ["--group"] = true,
            ["--byte-order"] = true
        });
        var opts = ParseCliOptions(args, spec);
        var operation = opts.RequireEnum("--op", ["reverse-bytes", "reverse-bits", "bitwise-not", "negate"]);
        var group = opts.GetInt("--group", 1, 1, 64);
        var byteOrder = opts.GetEnum("--byte-order", ["big", "little"], "big");
        var data = ReadCliData(opts, stdin);

        byte[] output;
        try
        {
            output = operation switch
            {
                "reverse-bytes" => DataTransforms.ReverseByteOrder(data, group),
                "reverse-bits" => DataTransforms.ReverseBitsPerGroup(data, group),
                "bitwise-not" => DataTransforms.BitwiseNot(data),
                _ => DataTransforms.NegateTwosComplement(data, bigEndian: byteOrder == "big")
            };
        }
        catch (ArgumentException ex)
        {
            throw new CliUsageException(ex.Message);
        }

        if (opts.Has("--json"))
        {
            return EmitCliOutput(FormatCliJson(new
            {
                command = "transform",
                operation,
                inputBytes = data.Length,
                outputLength = output.Length,
                outputHex = DataInput.FormatHex(output)
            }), opts, stdout);
        }
        return EmitCliOutput(DataInput.FormatHex(output) + "\n", opts, stdout);
    }

    private static int RunDataRadix(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--value"] = true,
            ["--bit-width"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        var value = opts.RequireUlong("--value");
        int? bitWidth = null;
        if (opts.Has("--bit-width"))
        {
            bitWidth = opts.RequireInt("--bit-width", 1, 64);
            if (value > BitField.Mask(bitWidth.Value))
                throw new CliUsageException($"--value 超出 {bitWidth.Value} 位无符号范围（最大 0x{BitField.Mask(bitWidth.Value):X}）");
        }

        var binary = RadixConverter.ToBinary(value, bitWidth ?? 1);
        var hex = "0x" + RadixConverter.Format(value, NumericBase.Hexadecimal);
        var octal = "0o" + RadixConverter.Format(value, NumericBase.Octal);
        var bin = "0b" + binary;
        var grouped = RadixConverter.GroupBinary(binary, 4);

        if (opts.Has("--json"))
        {
            return EmitCliOutput(FormatCliJson(new
            {
                command = "radix",
                value,
                bitWidth,
                @decimal = value,
                hexadecimal = hex,
                octal,
                binary = bin,
                binaryGrouped = grouped
            }), opts, stdout);
        }
        var sb = new StringBuilder();
        sb.AppendLine($"DEC: {value}");
        sb.AppendLine($"HEX: {hex}");
        sb.AppendLine($"OCT: {octal}");
        sb.AppendLine($"BIN: {bin}");
        sb.AppendLine($"BIN(4): {grouped}");
        return EmitCliOutput(sb.ToString(), opts, stdout);
    }

    private static int RunDataBitfield(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--action"] = true,
            ["--value"] = true,
            ["--offset"] = true,
            ["--width"] = true,
            ["--field-value"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        var action = opts.GetEnum("--action", ["extract", "write", "mask"], "extract");
        var width = opts.RequireInt("--width", 1, 64);

        if (action == "mask")
        {
            var mask = BitField.Mask(width);
            if (opts.Has("--json"))
            {
                return EmitCliOutput(FormatCliJson(new
                {
                    command = "bitfield",
                    action = "mask",
                    width,
                    mask,
                    maskHex = "0x" + mask.ToString("X"),
                    binary = BitField.FormatBinary(mask, width)
                }), opts, stdout);
            }
            return EmitCliOutput(
                $"掩码 ({width} 位): 0x{mask:X}  BIN: {BitField.FormatBinary(mask, width)}\n", opts, stdout);
        }

        var value = opts.RequireUlong("--value");
        var offset = opts.RequireInt("--offset", 0, 63);
        try
        {
            if (action == "extract")
            {
                var extracted = BitField.Extract(value, offset, width);
                var binary = BitField.FormatBinary(extracted, width);
                if (opts.Has("--json"))
                {
                    return EmitCliOutput(FormatCliJson(new
                    {
                        command = "bitfield",
                        action = "extract",
                        value,
                        valueHex = "0x" + value.ToString("X"),
                        offset,
                        width,
                        extracted,
                        extractedHex = "0x" + extracted.ToString("X"),
                        binary
                    }), opts, stdout);
                }
                return EmitCliOutput($"提取结果: 0x{extracted:X} ({extracted})  BIN: {binary}\n", opts, stdout);
            }

            var fieldValue = opts.RequireUlong("--field-value");
            var written = BitField.Write(value, offset, width, fieldValue);
            var fieldBinary = BitField.FormatBinary(fieldValue, width);
            if (opts.Has("--json"))
            {
                return EmitCliOutput(FormatCliJson(new
                {
                    command = "bitfield",
                    action = "write",
                    inputHex = "0x" + value.ToString("X"),
                    fieldValue,
                    offset,
                    width,
                    result = written,
                    resultHex = "0x" + written.ToString("X"),
                    fieldBinary
                }), opts, stdout);
            }
            return EmitCliOutput($"写入结果: 0x{written:X} ({written})  BIN(字段): {fieldBinary}\n", opts, stdout);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new CliUsageException(ex.Message);
        }
    }

    private static int RunDataHexDump(string[] args, TextWriter stdout, TextReader stdin)
    {
        var spec = Merge(DataInputSpec, new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--bytes-per-line"] = true,
            ["--start-address"] = true,
            ["--no-ascii"] = false
        });
        var opts = ParseCliOptions(args, spec);
        var data = ReadCliData(opts, stdin);
        var bytesPerLine = opts.GetInt("--bytes-per-line", 16, 1, 256);
        var startAddress = opts.GetUlong("--start-address", 0);
        var showAscii = !opts.Has("--no-ascii");
        var text = HexDumpFormatter.Format(data, bytesPerLine, startAddress, showAscii);
        if (opts.Has("--json"))
        {
            return EmitCliOutput(FormatCliJson(new
            {
                command = "hexdump",
                format = "hexdump",
                inputBytes = data.Length,
                bytesPerLine,
                startAddress = "0x" + startAddress.ToString("X"),
                ascii = showAscii,
                dump = text
            }), opts, stdout);
        }
        return EmitCliOutput(text.Length == 0 ? "" : text + "\n", opts, stdout);
    }

    private static int RunDataCArray(string[] args, TextWriter stdout, TextReader stdin)
    {
        var spec = Merge(DataInputSpec, new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--name"] = true,
            ["--bytes-per-line"] = true,
            ["--no-length"] = false
        });
        var opts = ParseCliOptions(args, spec);
        var data = ReadCliData(opts, stdin);
        var name = opts.GetString("--name", "data");
        try
        {
            CArrayFormatter.ValidateIdentifier(name);
        }
        catch (ArgumentException ex)
        {
            throw new CliUsageException(ex.Message);
        }
        var bytesPerLine = opts.GetInt("--bytes-per-line", 12, 1, 64);
        var includeLength = !opts.Has("--no-length");
        var text = CArrayFormatter.Format(data, name, bytesPerLine, includeLength);
        if (opts.Has("--json"))
        {
            return EmitCliOutput(FormatCliJson(new
            {
                command = "carray",
                format = "c",
                inputBytes = data.Length,
                name,
                bytesPerLine,
                includeLength,
                code = text
            }), opts, stdout);
        }
        return EmitCliOutput(text + "\n", opts, stdout);
    }
}
