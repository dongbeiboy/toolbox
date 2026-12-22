using System.Text;
using System.Text.Json;
using TOfont.Core.Svd;

namespace TOfont.Cli;

public static partial class CliApp
{
    private static readonly string[] SvdSearchKindNames = ["all", "peripheral", "register", "field"];
    private static readonly string[] SvdCodeKindNames = ["reset-macros", "value-macros", "init", "rmw"];

    private static int RunSvd(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (IsHelpRequest(args))
        {
            PrintUsage(stdout);
            return ExitCodes.Success;
        }
        if (args.Length == 0)
            throw new CliUsageException("svd 需要子命令: info、search、decode、codegen");

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "info" => RunSvdInfo(rest, stdout),
            "search" => RunSvdSearch(rest, stdout),
            "decode" => RunSvdDecode(rest, stdout),
            "codegen" => RunSvdCodegen(rest, stdout),
            _ => throw new CliUsageException($"未知 svd 子命令: {args[0]}。可用: info、search、decode、codegen")
        };
    }

    private static SvdDevice LoadSvdCli(CliOptionSet opts)
    {
        var input = opts.Require("--input");
        return SvdParser.ParseFile(input);
    }

    private static SvdPeripheral FindSvdPeripheralCli(SvdDevice device, string name)
    {
        var trimmed = name.Trim();
        var found = device.Peripherals.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.Ordinal))
                    ?? device.Peripherals.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (found != null) return found;
        var names = string.Join(", ", device.Peripherals.Take(20).Select(p => p.Name));
        if (device.Peripherals.Count > 20) names += " …";
        throw new CliUsageException($"未找到外设: {name}。可用: {(names.Length == 0 ? "(无)" : names)}");
    }

    private static SvdRegister FindSvdRegisterCli(SvdPeripheral peripheral, string name)
    {
        var trimmed = name.Trim();
        var found = peripheral.Registers.FirstOrDefault(r => string.Equals(r.Name, trimmed, StringComparison.Ordinal))
                    ?? peripheral.Registers.FirstOrDefault(r => string.Equals(r.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (found != null) return found;
        var names = string.Join(", ", peripheral.Registers.Take(20).Select(r => r.Name));
        if (peripheral.Registers.Count > 20) names += " …";
        throw new CliUsageException($"外设 {peripheral.Name} 中未找到寄存器: {name}。可用: {(names.Length == 0 ? "(无)" : names)}");
    }

    private static int RunSvdInfo(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--input"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        var device = LoadSvdCli(opts);

        int registerCount = 0, fieldCount = 0;
        const int maxListedRegisters = 128;

        if (opts.Has("--json"))
        {
            var peripherals = new List<object>();
            foreach (var peripheral in device.Peripherals)
            {
                var regNames = new List<string>();
                var truncated = false;
                for (var i = 0; i < peripheral.Registers.Count; i++)
                {
                    var reg = peripheral.Registers[i];
                    registerCount++;
                    fieldCount += reg.Fields.Count;
                    if (i < maxListedRegisters) regNames.Add(reg.Name);
                    else truncated = true;
                }
                peripherals.Add(new
                {
                    name = peripheral.Name,
                    description = peripheral.Description,
                    baseAddress = HexAddr(peripheral.BaseAddress),
                    registerCount = peripheral.Registers.Count,
                    registers = regNames,
                    registersTruncated = truncated
                });
            }
            var json = new Dictionary<string, object?>
            {
                ["command"] = "svd-info",
                ["name"] = device.Name,
                ["description"] = device.Description,
                ["width"] = device.Width,
                ["addressUnitBits"] = device.AddressUnitBits,
                ["peripheralCount"] = device.Peripherals.Count,
                ["registerCount"] = registerCount,
                ["fieldCount"] = fieldCount,
                ["peripherals"] = peripherals
            };
            return EmitCliOutput(FormatCliJson(json), opts, stdout);
        }

        foreach (var peripheral in device.Peripherals)
        {
            foreach (var reg in peripheral.Registers)
            {
                registerCount++;
                fieldCount += reg.Fields.Count;
            }
        }
        var sb = new StringBuilder();
        sb.AppendLine($"设备: {(string.IsNullOrWhiteSpace(device.Name) ? "(未命名)" : device.Name)}");
        if (!string.IsNullOrEmpty(device.Description))
            sb.AppendLine($"描述: {device.Description}");
        sb.AppendLine($"位宽: {device.Width}");
        if (device.AddressUnitBits.HasValue)
            sb.AppendLine($"地址单位位数: {device.AddressUnitBits.Value}");
        sb.AppendLine($"外设: {device.Peripherals.Count}，寄存器: {registerCount}，位域: {fieldCount}");
        if (device.Peripherals.Count > 0)
        {
            sb.AppendLine("外设列表:");
            foreach (var peripheral in device.Peripherals)
            {
                sb.Append($"  {peripheral.Name}  {HexAddr(peripheral.BaseAddress)}  {peripheral.Registers.Count} 个寄存器");
                if (!string.IsNullOrEmpty(peripheral.Description))
                    sb.Append($"  — {peripheral.Description}");
                sb.AppendLine();
            }
        }
        return EmitCliOutput(sb.ToString(), opts, stdout);
    }

    private static string SvdKindName(SvdSearchKind kind) => kind switch
    {
        SvdSearchKind.Peripheral => "peripheral",
        SvdSearchKind.Register => "register",
        _ => "field"
    };

    private static int RunSvdSearch(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--input"] = true,
            ["--query"] = true,
            ["--kind"] = true,
            ["--limit"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        var device = LoadSvdCli(opts);
        var query = opts.Require("--query");
        var kind = opts.GetEnum("--kind", SvdSearchKindNames, "all");
        var limit = opts.GetInt("--limit", 200, 1, 500);

        var response = SvdSearch.Search(device, query, int.MaxValue);
        var matched = response.Items.Where(item => kind == "all" || SvdKindName(item.Kind) == kind).ToList();
        var shown = matched.Take(limit).ToList();

        if (opts.Has("--json"))
        {
            var items = shown.Select(item => new
            {
                kind = SvdKindName(item.Kind),
                peripheral = item.Peripheral.Name,
                register = item.Register?.Name,
                field = item.Field?.Name,
                name = item.Name,
                description = item.Description,
                address = item.Address.HasValue ? HexAddr(item.Address.Value) : null,
                bitOffset = item.Field?.BitOffset,
                bitWidth = item.Field?.BitWidth,
                bitRange = item.Field?.BitRangeText
            }).ToArray();
            var json = new Dictionary<string, object?>
            {
                ["command"] = "svd-search",
                ["query"] = response.Query,
                ["kind"] = kind,
                ["limit"] = limit,
                ["totalCount"] = matched.Count,
                ["truncated"] = matched.Count > limit,
                ["items"] = items
            };
            return EmitCliOutput(FormatCliJson(json), opts, stdout);
        }

        var sb = new StringBuilder();
        if (matched.Count == 0)
        {
            sb.AppendLine($"未找到匹配 \"{response.Query}\" 的外设/寄存器/位域。");
        }
        else
        {
            sb.AppendLine($"共 {matched.Count} 条命中（显示 {shown.Count} 条）:");
            foreach (var item in shown)
            {
                var address = item.Address.HasValue ? HexAddr(item.Address.Value) : "-";
                var description = string.IsNullOrEmpty(item.Description) ? "" : $" — {item.Description}";
                switch (item.Kind)
                {
                    case SvdSearchKind.Peripheral:
                        sb.AppendLine($"  [外设] {item.Name} @ {address}{description}");
                        break;
                    case SvdSearchKind.Register:
                        sb.AppendLine($"  [寄存器] {item.Peripheral.Name}.{item.Name} @ {address}{description}");
                        break;
                    default:
                        sb.AppendLine($"  [位域] {item.Peripheral.Name}.{item.Register?.Name}.{item.Name} @ {address} [{item.Field?.BitRangeText}]{description}");
                        break;
                }
            }
        }
        return EmitCliOutput(sb.ToString(), opts, stdout);
    }

    private static int RunSvdDecode(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--input"] = true,
            ["--peripheral"] = true,
            ["--register"] = true,
            ["--value"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        var device = LoadSvdCli(opts);
        var peripheral = FindSvdPeripheralCli(device, opts.Require("--peripheral"));
        var register = FindSvdRegisterCli(peripheral, opts.Require("--register"));
        var valueText = opts.Require("--value");

        var result = SvdValueDecoder.TryDecode(register, valueText, out var error);
        if (result == null)
            throw new CliUsageException(error);

        if (opts.Has("--json"))
        {
            var fields = result.Fields.Select(fd => new
            {
                name = fd.Field.Name,
                description = fd.Field.Description,
                bitOffset = fd.Field.BitOffset,
                bitWidth = fd.Field.BitWidth,
                bitRange = fd.Field.BitRangeText,
                rawValue = fd.RawValue,
                rawHex = SvdNumeric.ToHex(fd.RawValue, fd.Field.BitWidth),
                binary = fd.Binary,
                @enum = fd.MatchedEnum?.Name,
                enumDescription = fd.MatchedEnum?.Description,
                matchedByDefault = fd.MatchedByDefault
            }).ToArray();
            var json = new Dictionary<string, object?>
            {
                ["command"] = "svd-decode",
                ["peripheral"] = peripheral.Name,
                ["register"] = register.Name,
                ["description"] = register.Description,
                ["address"] = HexAddr(register.AbsoluteAddress),
                ["width"] = result.Width,
                ["access"] = register.Access,
                ["resetValue"] = register.ResetValue.HasValue ? SvdNumeric.ToHex(register.EffectiveResetValue, result.Width) : null,
                ["value"] = SvdNumeric.ToHex(result.Value, result.Width),
                ["valueDecimal"] = result.Value,
                ["binary"] = result.Binary,
                ["fields"] = fields
            };
            return EmitCliOutput(FormatCliJson(json), opts, stdout);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"外设: {peripheral.Name}  寄存器: {register.Name}  地址: {HexAddr(register.AbsoluteAddress)}  宽度: {result.Width}");
        if (!string.IsNullOrEmpty(register.Description))
            sb.AppendLine($"描述: {register.Description}");
        sb.AppendLine($"值: {SvdNumeric.ToHex(result.Value, result.Width)} ({result.Value})  BIN: {result.Binary}");
        sb.AppendLine($"复位值: {(register.ResetValue.HasValue ? SvdNumeric.ToHex(register.EffectiveResetValue, result.Width) : "-")}");
        if (result.Fields.Count == 0)
        {
            sb.AppendLine("位域: (无)");
        }
        else
        {
            sb.AppendLine("位域:");
            foreach (var fd in result.Fields)
            {
                var field = fd.Field;
                sb.Append($"  {field.Name}[{field.BitRangeText}] ({field.BitWidth} 位) = 0x{fd.RawValue:X}  BIN: {fd.Binary}");
                if (fd.MatchedEnum != null)
                {
                    sb.Append($"  → {fd.MatchedEnum.Name}");
                    if (fd.MatchedByDefault) sb.Append(" (默认)");
                    if (!string.IsNullOrEmpty(fd.MatchedEnum.Description))
                        sb.Append($" ({fd.MatchedEnum.Description})");
                }
                else
                {
                    sb.Append("  → -");
                }
                sb.AppendLine();
            }
        }
        return EmitCliOutput(sb.ToString(), opts, stdout);
    }

    private static int RunSvdCodegen(string[] args, TextWriter stdout)
    {
        var spec = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["--input"] = true,
            ["--peripheral"] = true,
            ["--register"] = true,
            ["--kind"] = true,
            ["--value"] = true,
            ["--json"] = false,
            ["--output"] = true,
            ["--verbose"] = false
        };
        var opts = ParseCliOptions(args, spec);
        var device = LoadSvdCli(opts);
        var peripheral = FindSvdPeripheralCli(device, opts.Require("--peripheral"));
        var register = FindSvdRegisterCli(peripheral, opts.Require("--register"));
        var kindName = opts.GetEnum("--kind", SvdCodeKindNames, "reset-macros");

        var value = register.EffectiveResetValue;
        if (opts.Has("--value"))
        {
            var valueText = opts.Require("--value");
            if (!SvdValueDecoder.TryParseValue(valueText, register.Size, out value, out var error))
                throw new CliUsageException(error);
        }

        var kind = kindName switch
        {
            "value-macros" => SvdCodeKind.ValueMacros,
            "init" => SvdCodeKind.Initialize,
            "rmw" => SvdCodeKind.ReadModifyWrite,
            _ => SvdCodeKind.ResetValueMacros
        };
        var code = SvdCodeGenerator.Generate(peripheral, register, kind, value);
        if (opts.Has("--json"))
        {
            var json = new Dictionary<string, object?>
            {
                ["command"] = "svd-codegen",
                ["peripheral"] = peripheral.Name,
                ["register"] = register.Name,
                ["kind"] = kindName,
                ["value"] = SvdNumeric.ToHex(value, Math.Clamp(register.Size, 1, 64)),
                ["code"] = code
            };
            return EmitCliOutput(FormatCliJson(json), opts, stdout);
        }
        return EmitCliOutput(code, opts, stdout);
    }
}
