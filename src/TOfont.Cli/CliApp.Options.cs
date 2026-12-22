using System.Globalization;
using System.Text.Json;
using TOfont.Core.DataTools;

namespace TOfont.Cli;

public static partial class CliApp
{
    private static readonly string[] CliEncodingNames = ["utf-8", "ascii", "utf-16le", "utf-16be"];
    private static readonly string[] CliInputFormatNames = ["auto", "bin", "hex", "s19"];
    private static readonly string[] CliOutputFormatNames = ["bin", "hex", "s19"];
    private static readonly string[] CliAddressSizeNames = ["auto", "s19", "s28", "s37"];

    private static readonly Dictionary<string, bool> DataInputSpec = new(StringComparer.Ordinal)
    {
        ["--data"] = true,
        ["--data-file"] = true,
        ["--data-format"] = true,
        ["--encoding"] = true,
        ["--json"] = false,
        ["--output"] = true,
        ["--verbose"] = false
    };

    /// <summary>支持重复选项的命令行选项集合（新命令使用；现有 font/image/batch 仍用旧 ParseOptions）。</summary>
    private sealed class CliOptionSet
    {
        private readonly Dictionary<string, List<string>> _values;

        public CliOptionSet(Dictionary<string, List<string>> values)
        {
            _values = values;
        }

        public bool Has(string name) => _values.ContainsKey(name);

        public string? Get(string name) => _values.TryGetValue(name, out var list) ? list[^1] : null;

        public IReadOnlyList<string> GetAll(string name) =>
            _values.TryGetValue(name, out var list) ? list : [];

        public string Require(string name)
        {
            var value = Get(name);
            if (string.IsNullOrWhiteSpace(value))
                throw new CliUsageException($"缺少必填选项: {name}");
            return value;
        }

        public string GetString(string name, string defaultValue) => Get(name) ?? defaultValue;

        public int GetInt(string name, int defaultValue, int min, int max)
        {
            var raw = Get(name);
            return raw == null ? defaultValue : ParseIntOption(name, raw, min, max);
        }

        public int RequireInt(string name, int min, int max)
        {
            var raw = Get(name);
            if (string.IsNullOrWhiteSpace(raw))
                throw new CliUsageException($"缺少必填选项: {name}");
            return ParseIntOption(name, raw, min, max);
        }

        public ulong GetUlong(string name, ulong defaultValue, ulong? min = null, ulong? max = null)
        {
            var raw = Get(name);
            return raw == null ? defaultValue : ParseUlongOption(name, raw, min, max);
        }

        public ulong RequireUlong(string name, ulong? min = null, ulong? max = null)
        {
            var raw = Get(name);
            if (string.IsNullOrWhiteSpace(raw))
                throw new CliUsageException($"缺少必填选项: {name}");
            return ParseUlongOption(name, raw, min, max);
        }

        public long GetLong(string name, long defaultValue)
        {
            var raw = Get(name);
            return raw == null ? defaultValue : ParseLongOption(name, raw);
        }

        public long RequireLong(string name)
        {
            var raw = Get(name);
            if (string.IsNullOrWhiteSpace(raw))
                throw new CliUsageException($"缺少必填选项: {name}");
            return ParseLongOption(name, raw);
        }

        public string GetEnum(string name, string[] allowed, string defaultValue)
        {
            var raw = Get(name);
            return raw == null ? defaultValue : MatchEnumOption(name, raw, allowed);
        }

        public string RequireEnum(string name, string[] allowed)
        {
            var raw = Get(name);
            if (string.IsNullOrWhiteSpace(raw))
                throw new CliUsageException($"缺少必填选项: {name}");
            return MatchEnumOption(name, raw, allowed);
        }
    }

    private static CliOptionSet ParseCliOptions(string[] args, IReadOnlyDictionary<string, bool> spec,
        params string[] multiAllowed)
    {
        var multi = new HashSet<string>(multiAllowed, StringComparer.Ordinal);
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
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
            if (values.ContainsKey(name) && !multi.Contains(name))
                throw new CliUsageException($"Duplicate option: {name}");

            if (!requiresValue)
            {
                if (eq > 0)
                    throw new CliUsageException($"Option {name} does not take a value.");
                values[name] = ["true"];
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
            if (!values.TryGetValue(name, out var list))
            {
                list = [];
                values[name] = list;
            }
            list.Add(value);
        }
        return new CliOptionSet(values);
    }

    private static bool IsHelpRequest(string[] args) => args.Length > 0 && args[0] is "--help" or "-h";

    private static int ParseIntOption(string name, string raw, int min, int max)
    {
        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new CliUsageException($"选项 {name} 需要整数，收到: {raw}");
        if (value < min || value > max)
            throw new CliUsageException($"选项 {name} 超出范围 {min}~{max}: {raw}");
        return value;
    }

    private static ulong ParseUlongOption(string name, string raw, ulong? min, ulong? max)
    {
        ulong value;
        try
        {
            value = RadixConverter.Parse(raw);
        }
        catch (FormatException ex)
        {
            throw new CliUsageException($"选项 {name} 需要无符号整数，收到: {raw}（{ex.Message}）");
        }
        if (min.HasValue && value < min.Value)
            throw new CliUsageException($"选项 {name} 超出范围（最小 {min.Value} / 0x{min.Value:X}）: {raw}");
        if (max.HasValue && value > max.Value)
            throw new CliUsageException($"选项 {name} 超出范围（最大 {max.Value} / 0x{max.Value:X}）: {raw}");
        return value;
    }

    private static long ParseLongOption(string name, string raw)
    {
        var text = raw.Trim();
        var negative = false;
        if (text.StartsWith('-'))
        {
            negative = true;
            text = text[1..].TrimStart();
        }
        if (text.Length == 0)
            throw new CliUsageException($"选项 {name} 需要整数，收到: {raw}");

        ulong magnitude;
        try
        {
            magnitude = RadixConverter.Parse(text);
        }
        catch (FormatException ex)
        {
            throw new CliUsageException($"选项 {name} 需要整数，收到: {raw}（{ex.Message}）");
        }

        if (negative)
        {
            if (magnitude > (ulong)long.MaxValue + 1UL)
                throw new CliUsageException($"选项 {name} 超出 64 位有符号整数范围: {raw}");
            return magnitude == (ulong)long.MaxValue + 1UL ? long.MinValue : -(long)magnitude;
        }
        if (magnitude > long.MaxValue)
            throw new CliUsageException($"选项 {name} 超出 64 位有符号整数范围: {raw}");
        return (long)magnitude;
    }

    private static string MatchEnumOption(string name, string raw, string[] allowed)
    {
        var trimmed = raw.Trim();
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        throw new CliUsageException($"选项 {name} 的值无效: {raw}。可选: {string.Join("、", allowed)}");
    }

    private static TextEncodingKind ParseCliEncoding(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "utf-8" or "utf8" => TextEncodingKind.Utf8,
        "ascii" or "us-ascii" => TextEncodingKind.Ascii,
        "utf-16le" or "utf16le" or "unicode" => TextEncodingKind.Utf16Le,
        "utf-16be" or "utf16be" or "big-endian-unicode" => TextEncodingKind.Utf16Be,
        _ => throw new CliUsageException($"无效的 --encoding: {raw}。可选: {string.Join("、", CliEncodingNames)}")
    };

    private static byte[] ReadCliData(CliOptionSet opts, TextReader stdin)
    {
        var hasData = opts.Has("--data");
        var hasFile = opts.Has("--data-file");
        if (hasData && hasFile)
            throw new CliUsageException("--data 与 --data-file 不能同时使用。");
        if (!hasData && !hasFile)
            throw new CliUsageException("缺少数据输入: --data <hex|text|-> 或 --data-file <文件>");

        if (hasFile)
        {
            var path = opts.Require("--data-file");
            return File.ReadAllBytes(path);
        }

        var raw = opts.Get("--data") ?? "";
        if (raw == "-") raw = stdin.ReadToEnd();
        var format = opts.GetString("--data-format", "hex").ToLowerInvariant();
        try
        {
            return format switch
            {
                "hex" => DataInput.ParseHex(raw),
                "text" => DataInput.ParseText(raw, ParseCliEncoding(opts.GetString("--encoding", "utf-8"))),
                _ => throw new CliUsageException($"无效的 --data-format: {format}。可选: hex、text")
            };
        }
        catch (FormatException ex)
        {
            throw new CliUsageException(ex.Message);
        }
    }

    private static int EmitCliOutput(string text, CliOptionSet opts, TextWriter stdout,
        int exitCode = ExitCodes.Success)
    {
        WriteOutput(text, opts.Get("--output"), stdout);
        return exitCode;
    }

    private static string FormatCliJson(object value) => JsonSerializer.Serialize(value, JsonOptions);
}
