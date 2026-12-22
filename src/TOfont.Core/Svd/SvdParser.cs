using System.Text;
using System.Xml;

namespace TOfont.Core.Svd;

/// <summary>
/// CMSIS-SVD 流式解析器（XmlReader，后台线程友好，支持 CancellationToken）。
/// 特性：忽略 XML 命名空间/注释/未知元素；支持 peripheral/register 的 derivedFrom 继承；
/// 支持 bitOffset/bitWidth、lsb/msb、bitRange[msb:lsb] 三种位域写法；非法数字与损坏 XML 给出清晰中文错误。
/// </summary>
public static class SvdParser
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        CloseInput = false,
    };

    /// <summary>解析 SVD XML 字符串。</summary>
    public static SvdDevice Parse(string xml, CancellationToken ct = default)
    {
        if (xml is null) throw new SvdParseException("SVD 内容为空。");
        if (string.IsNullOrWhiteSpace(xml)) throw new SvdParseException("SVD 内容为空。");
        try
        {
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, ReaderSettings);
            return ParseReader(reader, ct);
        }
        catch (XmlException ex)
        {
            throw WrapXmlError(ex);
        }
    }

    /// <summary>解析 SVD 文件（使用 FileShare.Read 以便其他程序同时读取）。</summary>
    public static SvdDevice ParseFile(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new SvdParseException("未指定 SVD 文件路径。");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Parse(stream, ct);
        }
        catch (SvdParseException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new SvdParseException($"无法读取 SVD 文件“{path}”：{ex.Message}", ex);
        }
    }

    /// <summary>从流解析 SVD。</summary>
    public static SvdDevice Parse(Stream stream, CancellationToken ct = default)
    {
        if (stream is null) throw new SvdParseException("SVD 内容为空。");
        try
        {
            using var reader = XmlReader.Create(stream, ReaderSettings);
            return ParseReader(reader, ct);
        }
        catch (XmlException ex)
        {
            throw WrapXmlError(ex);
        }
    }

    private static SvdParseException WrapXmlError(XmlException ex) =>
        new($"SVD XML 格式错误（第 {ex.LineNumber} 行，第 {ex.LinePosition} 列）：{ex.Message}", ex);

    private static SvdDevice ParseReader(XmlReader r, CancellationToken ct)
    {
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType != XmlNodeType.Element) continue;
            if (r.LocalName != "device")
                throw Error($"根元素必须是 <device>，实际为 <{r.Name}>", r);
            var device = ParseDevice(r, ct);
            SvdResolver.Resolve(device);
            return device;
        }

        throw new SvdParseException("SVD 内容为空或缺少 <device> 根元素。");
    }

    private static SvdDevice ParseDevice(XmlReader r, CancellationToken ct)
    {
        var device = new SvdDevice();
        if (r.IsEmptyElement) return device;

        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return device;
            if (r.NodeType != XmlNodeType.Element) continue;

            switch (r.LocalName)
            {
                case "name":
                    device.Name = ReadElementText(r);
                    break;
                case "description":
                    device.Description = ReadElementText(r);
                    break;
                case "addressUnitBits":
                    device.AddressUnitBits = ParseInt(ReadElementText(r), "device.addressUnitBits", r, min: 1);
                    break;
                case "width":
                    device.Width = ParseInt(ReadElementText(r), "device.width", r, min: 1, max: 64);
                    break;
                case "peripherals":
                    ParsePeripherals(r, device, ct);
                    break;
                case "peripheral":
                    device.Peripherals.Add(ParsePeripheral(r, ct));
                    break;
                default:
                    SkipElement(r);
                    break;
            }
        }
        return device;
    }

    private static void ParsePeripherals(XmlReader r, SvdDevice device, CancellationToken ct)
    {
        if (r.IsEmptyElement) return;
        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return;
            if (r.NodeType != XmlNodeType.Element) continue;

            if (r.LocalName == "peripheral")
                device.Peripherals.Add(ParsePeripheral(r, ct));
            else
                SkipElement(r);
        }
    }

    private static SvdPeripheral ParsePeripheral(XmlReader r, CancellationToken ct)
    {
        var p = new SvdPeripheral
        {
            DerivedFrom = GetAttribute(r, "derivedFrom"),
        };
        if (r.IsEmptyElement) return p;

        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return p;
            if (r.NodeType != XmlNodeType.Element) continue;

            switch (r.LocalName)
            {
                case "name":
                    p.Name = ReadElementText(r);
                    break;
                case "description":
                    p.Description = ReadElementText(r);
                    break;
                case "baseAddress":
                {
                    var text = ReadElementText(r);
                    p.BaseAddress = ParseNumber(text, $"外设 {PeripheralLabel(p)} 的 baseAddress", r, out _, allowDontCare: false);
                    p.HasBaseAddress = true;
                    break;
                }
                case "access":
                    p.Access = NullIfEmpty(ReadElementText(r));
                    break;
                case "registers":
                    ParseRegisters(r, p, ct);
                    break;
                case "register":
                    p.Registers.Add(ParseRegister(r, ct));
                    break;
                default:
                    SkipElement(r);
                    break;
            }
        }
        return p;
    }

    private static void ParseRegisters(XmlReader r, SvdPeripheral p, CancellationToken ct)
    {
        if (r.IsEmptyElement) return;
        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return;
            if (r.NodeType != XmlNodeType.Element) continue;

            if (r.LocalName == "register")
                p.Registers.Add(ParseRegister(r, ct));
            else
                SkipElement(r);
        }
    }

    private static SvdRegister ParseRegister(XmlReader r, CancellationToken ct)
    {
        var reg = new SvdRegister
        {
            DerivedFrom = GetAttribute(r, "derivedFrom"),
        };
        if (r.IsEmptyElement) return reg;

        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return reg;
            if (r.NodeType != XmlNodeType.Element) continue;

            switch (r.LocalName)
            {
                case "name":
                    reg.Name = ReadElementText(r);
                    break;
                case "description":
                    reg.Description = ReadElementText(r);
                    break;
                case "addressOffset":
                    reg.AddressOffset = ParseNumber(ReadElementText(r), $"寄存器 {RegisterLabel(reg)} 的 addressOffset", r, out _, allowDontCare: false);
                    reg.HasAddressOffset = true;
                    break;
                case "size":
                    reg.Size = ParseInt(ReadElementText(r), $"寄存器 {RegisterLabel(reg)} 的 size", r, min: 1, max: 64);
                    reg.HasSize = true;
                    break;
                case "access":
                    reg.Access = NullIfEmpty(ReadElementText(r));
                    break;
                case "resetValue":
                {
                    var text = ReadElementText(r);
                    reg.ResetValue = ParseNumber(text, $"寄存器 {RegisterLabel(reg)} 的 resetValue", r, out var definedMask,
                        allowDontCare: true, out var hasDontCare);
                    if (reg.ResetMask is null && hasDontCare)
                        reg.ResetMask = definedMask;
                    reg.HasResetValue = true;
                    break;
                }
                case "resetMask":
                {
                    var text = ReadElementText(r);
                    reg.ResetMask = ParseNumber(text, $"寄存器 {RegisterLabel(reg)} 的 resetMask", r, out _, allowDontCare: false);
                    break;
                }
                case "fields":
                    ParseFields(r, reg, ct);
                    break;
                case "field":
                    reg.Fields.Add(ParseField(r, reg, ct));
                    break;
                default:
                    SkipElement(r);
                    break;
            }
        }
        return reg;
    }

    private static void ParseFields(XmlReader r, SvdRegister reg, CancellationToken ct)
    {
        if (r.IsEmptyElement) return;
        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return;
            if (r.NodeType != XmlNodeType.Element) continue;

            if (r.LocalName == "field")
                reg.Fields.Add(ParseField(r, reg, ct));
            else
                SkipElement(r);
        }
    }

    private static SvdField ParseField(XmlReader r, SvdRegister reg, CancellationToken ct)
    {
        var field = new SvdField();
        string? bitOffsetText = null;
        string? bitWidthText = null;
        string? lsbText = null;
        string? msbText = null;
        string? bitRangeText = null;

        if (!r.IsEmptyElement)
        {
            var depth = r.Depth;
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) break;
                if (r.NodeType != XmlNodeType.Element) continue;

                switch (r.LocalName)
                {
                    case "name":
                        field.Name = ReadElementText(r);
                        break;
                    case "description":
                        field.Description = ReadElementText(r);
                        break;
                    case "access":
                        field.Access = NullIfEmpty(ReadElementText(r));
                        break;
                    case "bitOffset":
                        bitOffsetText = ReadElementText(r);
                        break;
                    case "bitWidth":
                        bitWidthText = ReadElementText(r);
                        break;
                    case "lsb":
                        lsbText = ReadElementText(r);
                        break;
                    case "msb":
                        msbText = ReadElementText(r);
                        break;
                    case "bitRange":
                        bitRangeText = ReadElementText(r);
                        break;
                    case "enumeratedValues":
                        ParseEnumeratedValues(r, field, ct);
                        break;
                    case "enumeratedValue":
                        field.EnumeratedValues.Add(ParseEnumeratedValue(r, field, r));
                        break;
                    default:
                        SkipElement(r);
                        break;
                }
            }
        }

        ResolveFieldBitRange(field, reg, r, bitOffsetText, bitWidthText, lsbText, msbText, bitRangeText);

        // 枚举值必须落在字段位宽内
        var fieldMax = SvdNumeric.MaskForWidth(field.BitWidth);
        foreach (var ev in field.EnumeratedValues)
        {
            if (!ev.IsDefault && ev.Value > fieldMax)
                throw Error($"位域 {FieldLabel(field)} 的枚举值 {ev.Name} = {ev.Value} 超出字段位宽（最大 0x{fieldMax:X}）。", r);
        }

        return field;
    }

    private static void ResolveFieldBitRange(
        SvdField field,
        SvdRegister reg,
        XmlReader r,
        string? bitOffsetText,
        string? bitWidthText,
        string? lsbText,
        string? msbText,
        string? bitRangeText)
    {
        var label = $"寄存器 {RegisterLabel(reg)} 的位域 {FieldLabel(field)}";

        int? offset = bitOffsetText is null ? null : ParseInt(bitOffsetText, $"{label} bitOffset", r, min: 0, max: 63);
        int? width = bitWidthText is null ? null : ParseInt(bitWidthText, $"{label} bitWidth", r, min: 1, max: 64);

        if (lsbText is not null)
        {
            var lsb = ParseInt(lsbText, $"{label} lsb", r, min: 0, max: 63);
            offset ??= lsb;
            if (width is null && msbText is not null)
            {
                var msb = ParseInt(msbText, $"{label} msb", r, min: 0, max: 63);
                if (msb < lsb)
                    throw Error($"{label} 的 msb ({msb}) 小于 lsb ({lsb})。", r);
                width ??= msb - lsb + 1;
            }
        }
        else if (msbText is not null)
        {
            var msb = ParseInt(msbText, $"{label} msb", r, min: 0, max: 63);
            offset ??= 0;
            width ??= msb - offset.Value + 1;
        }

        if (bitRangeText is not null)
        {
            var (msb, lsb) = ParseBitRange(bitRangeText, label, r);
            offset ??= lsb;
            width ??= msb - lsb + 1;
        }

        offset ??= 0;
        width ??= 1;

        if (offset.Value < 0 || offset.Value >= 64)
            throw Error($"{label} 的位偏移 {offset.Value} 超出范围（0-63）。", r);
        if (width.Value < 1 || width.Value > 64)
            throw Error($"{label} 的位宽 {width.Value} 超出范围（1-64）。", r);
        if (offset.Value + width.Value > 64)
            throw Error($"{label} 的位范围 [{offset.Value + width.Value - 1}:{offset.Value}] 超出 64 位。", r);

        field.BitOffset = offset.Value;
        field.BitWidth = width.Value;
    }

    private static (int Msb, int Lsb) ParseBitRange(string text, string label, XmlReader r)
    {
        var s = text.Trim();
        if (s.StartsWith('[') && s.EndsWith(']'))
            s = s[1..^1].Trim();
        var parts = s.Split(':');
        if (parts.Length == 1)
        {
            var bit = ParseInt(parts[0], $"{label} bitRange", r, min: 0, max: 63);
            return (bit, bit);
        }
        if (parts.Length == 2)
        {
            var msb = ParseInt(parts[0].Trim(), $"{label} bitRange msb", r, min: 0, max: 63);
            var lsb = ParseInt(parts[1].Trim(), $"{label} bitRange lsb", r, min: 0, max: 63);
            if (msb < lsb)
                throw Error($"{label} 的 bitRange \"{text}\" 中 msb ({msb}) 小于 lsb ({lsb})。", r);
            return (msb, lsb);
        }
        throw Error($"{label} 的 bitRange \"{text}\" 格式非法（应为 [msb:lsb]）。", r);
    }

    private static void ParseEnumeratedValues(XmlReader r, SvdField field, CancellationToken ct)
    {
        // 允许 `<enumeratedValues derivedFrom="...">`：此处只解析内嵌枚举值
        if (r.IsEmptyElement) return;
        var depth = r.Depth;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return;
            if (r.NodeType != XmlNodeType.Element) continue;

            if (r.LocalName == "enumeratedValue")
                field.EnumeratedValues.Add(ParseEnumeratedValue(r, field, r));
            else
                SkipElement(r);
        }
    }

    private static SvdEnumeratedValue ParseEnumeratedValue(XmlReader r, SvdField field, XmlReader errorAt)
    {
        var ev = new SvdEnumeratedValue
        {
            Name = GetAttribute(r, "name") ?? "",
        };
        string? valueText = null;
        string? isDefaultText = null;

        if (!r.IsEmptyElement)
        {
            var depth = r.Depth;
            while (r.Read())
            {
                if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) break;
                if (r.NodeType != XmlNodeType.Element) continue;

                switch (r.LocalName)
                {
                    case "name":
                        ev.Name = ReadElementText(r);
                        break;
                    case "description":
                        ev.Description = ReadElementText(r);
                        break;
                    case "value":
                        valueText = ReadElementText(r);
                        break;
                    case "isDefault":
                        isDefaultText = ReadElementText(r);
                        break;
                    default:
                        SkipElement(r);
                        break;
                }
            }
        }

        if (isDefaultText is not null &&
            (isDefaultText.Equals("true", StringComparison.OrdinalIgnoreCase) || isDefaultText == "1"))
            ev.IsDefault = true;

        if (valueText is not null)
        {
            ev.Value = ParseNumber(valueText, $"位域 {FieldLabel(field)} 的枚举值 {EnumLabel(ev)}", errorAt, out _, allowDontCare: false);
        }
        else if (!ev.IsDefault)
        {
            throw Error($"位域 {FieldLabel(field)} 的枚举值 {EnumLabel(ev)} 缺少 <value>（也未标记 isDefault）。", errorAt);
        }

        return ev;
    }

    // ===== 读取辅助 =====

    private static string ReadElementText(XmlReader r)
    {
        if (r.IsEmptyElement) return "";
        var sb = new StringBuilder();
        var depth = r.Depth;
        while (r.Read())
        {
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) break;
            if (r.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                sb.Append(r.Value);
        }
        return sb.ToString().Trim();
    }

    /// <summary>跳过当前元素的整个子树，读取器停在对应结束标签（空元素则原地不动）。</summary>
    private static void SkipElement(XmlReader r)
    {
        if (r.IsEmptyElement) return;
        var depth = r.Depth;
        while (r.Read())
        {
            if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth) return;
        }
    }

    private static string? GetAttribute(XmlReader r, string localName)
    {
        if (!r.HasAttributes) return null;
        string? result = null;
        for (var i = 0; i < r.AttributeCount; i++)
        {
            r.MoveToAttribute(i);
            if (result is null && r.LocalName == localName)
                result = r.Value;
        }
        r.MoveToElement();
        return result;
    }

    private static ulong ParseNumber(string text, string what, XmlReader r, out ulong definedMask, bool allowDontCare)
        => ParseNumber(text, what, r, out definedMask, allowDontCare, out _);

    private static ulong ParseNumber(string text, string what, XmlReader r, out ulong definedMask, bool allowDontCare,
        out bool hasDontCare)
    {
        if (!SvdNumeric.TryParseNumber(text, allowDontCare, out var value, out definedMask, out hasDontCare))
        {
            var kind = allowDontCare
                ? "合法数值（十进制、0x 十六进制、#/0b 二进制，resetValue 允许 x 无关位）"
                : "合法数值（十进制、0x 十六进制、#/0b 二进制）";
            throw Error($"无法解析 {what}：\"{text}\" 不是{kind}。", r);
        }
        return value;
    }

    private static int ParseInt(string text, string what, XmlReader r, int min = int.MinValue, int max = int.MaxValue)
    {
        var v = ParseNumber(text, what, r, out _, allowDontCare: false);
        if (v > int.MaxValue)
            throw Error($"{what} 数值过大：\"{text}\"。", r);
        var i = (int)v;
        if (i < min || i > max)
            throw Error($"{what} 数值 {i} 超出范围（{min}-{max}）。", r);
        return i;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static SvdParseException Error(string message, XmlReader r)
    {
        var line = (r as IXmlLineInfo)?.HasLineInfo() == true ? ((IXmlLineInfo)r).LineNumber : 0;
        return line > 0
            ? new SvdParseException($"{message}（第 {line} 行）")
            : new SvdParseException(message);
    }

    private static string PeripheralLabel(SvdPeripheral p) => string.IsNullOrWhiteSpace(p.Name) ? "(未命名)" : p.Name;
    private static string RegisterLabel(SvdRegister r) => string.IsNullOrWhiteSpace(r.Name) ? "(未命名)" : r.Name;
    private static string FieldLabel(SvdField f) => string.IsNullOrWhiteSpace(f.Name) ? "(未命名)" : f.Name;
    private static string EnumLabel(SvdEnumeratedValue e) => string.IsNullOrWhiteSpace(e.Name) ? "(未命名)" : e.Name;
}

/// <summary>解析后处理：derivedFrom 继承解析、有效性校验、生效属性继承。</summary>
internal static class SvdResolver
{
    public static void Resolve(SvdDevice device)
    {
        var peripheralMap = new Dictionary<string, SvdPeripheral>(StringComparer.Ordinal);
        foreach (var p in device.Peripherals)
        {
            if (string.IsNullOrWhiteSpace(p.Name))
                throw new SvdParseException("存在缺少 <name> 的外设。");
            if (!peripheralMap.TryAdd(p.Name, p))
                throw new SvdParseException($"外设名称重复：{p.Name}。");
        }

        // 1) 外设 derivedFrom（含寄存器克隆）
        var pState = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in device.Peripherals)
            ResolvePeripheral(p, peripheralMap, pState);

        // 2) 寄存器 derivedFrom、生效属性与校验
        foreach (var p in device.Peripherals)
            ResolvePeripheralRegisters(p);
    }

    private static void ResolvePeripheral(
        SvdPeripheral p,
        Dictionary<string, SvdPeripheral> map,
        Dictionary<string, int> state)
    {
        if (state.TryGetValue(p.Name, out var st))
        {
            if (st == 2) return;
            if (st == 1)
                throw new SvdParseException($"外设 derivedFrom 存在循环引用：{p.Name}。");
        }

        state[p.Name] = 1;

        if (!string.IsNullOrWhiteSpace(p.DerivedFrom))
        {
            if (string.Equals(p.DerivedFrom, p.Name, StringComparison.Ordinal))
                throw new SvdParseException($"外设 {p.Name} 的 derivedFrom 不能指向自身。");
            if (!map.TryGetValue(p.DerivedFrom, out var basePeripheral))
                throw new SvdParseException($"外设 {p.Name} 的 derivedFrom=\"{p.DerivedFrom}\" 未找到对应外设。");

            ResolvePeripheral(basePeripheral, map, state);
            InheritPeripheral(p, basePeripheral);
        }

        state[p.Name] = 2;
    }

    private static void InheritPeripheral(SvdPeripheral p, SvdPeripheral basePeripheral)
    {
        if (string.IsNullOrWhiteSpace(p.Description))
            p.Description = basePeripheral.Description;
        if (!p.HasBaseAddress)
        {
            p.BaseAddress = basePeripheral.BaseAddress;
            p.HasBaseAddress = basePeripheral.HasBaseAddress;
        }
        if (string.IsNullOrWhiteSpace(p.Access))
            p.Access = basePeripheral.Access;

        if (basePeripheral.Registers.Count == 0) return;

        if (p.Registers.Count == 0)
        {
            foreach (var reg in basePeripheral.Registers)
                p.Registers.Add(CloneRegister(reg));
            return;
        }

        var existing = new HashSet<string>(p.Registers.Select(r => r.Name), StringComparer.Ordinal);
        foreach (var reg in basePeripheral.Registers)
        {
            if (!existing.Contains(reg.Name))
                p.Registers.Add(CloneRegister(reg));
        }
    }

    private static void ResolvePeripheralRegisters(SvdPeripheral p)
    {
        var map = new Dictionary<string, SvdRegister>(StringComparer.Ordinal);
        foreach (var reg in p.Registers)
        {
            if (string.IsNullOrWhiteSpace(reg.Name))
                throw new SvdParseException($"外设 {p.Name} 中存在缺少 <name> 的寄存器。");
            if (!map.TryAdd(reg.Name, reg))
                throw new SvdParseException($"外设 {p.Name} 中寄存器名称重复：{reg.Name}。");
        }

        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var reg in p.Registers)
            ResolveRegister(reg, p, map, state);

        foreach (var reg in p.Registers)
        {
            reg.Peripheral = p;
            if (reg.Size < 1 || reg.Size > 64)
                throw new SvdParseException($"外设 {p.Name} 的寄存器 {reg.Name} size={reg.Size} 超出支持范围（1-64）。");
            if (string.IsNullOrWhiteSpace(reg.Access))
                reg.Access = p.Access;
            if (reg.ResetValue is not null && reg.ResetMask is null)
                reg.ResetMask = SvdNumeric.MaskForWidth(reg.Size);
            if (reg.ResetMask is not null)
                reg.ResetMask &= SvdNumeric.MaskForWidth(reg.Size);
            if (reg.ResetValue is not null)
                reg.ResetValue &= SvdNumeric.MaskForWidth(reg.Size);

            foreach (var field in reg.Fields)
            {
                if (field.BitOffset < 0 || field.BitWidth < 1 || field.BitOffset + field.BitWidth > reg.Size)
                    throw new SvdParseException(
                        $"外设 {p.Name} 的寄存器 {reg.Name} 的位域 {field.Name} 位范围 [{field.BitOffset + field.BitWidth - 1}:{field.BitOffset}] 超出寄存器位宽 {reg.Size}。");
                if (string.IsNullOrWhiteSpace(field.Access))
                    field.Access = reg.Access;
            }
        }
    }

    private static void ResolveRegister(
        SvdRegister reg,
        SvdPeripheral p,
        Dictionary<string, SvdRegister> map,
        Dictionary<string, int> state)
    {
        if (state.TryGetValue(reg.Name, out var st))
        {
            if (st == 2) return;
            if (st == 1)
                throw new SvdParseException($"外设 {p.Name} 的寄存器 derivedFrom 存在循环引用：{reg.Name}。");
        }

        state[reg.Name] = 1;

        if (!string.IsNullOrWhiteSpace(reg.DerivedFrom))
        {
            if (string.Equals(reg.DerivedFrom, reg.Name, StringComparison.Ordinal))
                throw new SvdParseException($"外设 {p.Name} 的寄存器 {reg.Name} 的 derivedFrom 不能指向自身。");
            if (!map.TryGetValue(reg.DerivedFrom, out var baseReg))
                throw new SvdParseException($"外设 {p.Name} 的寄存器 {reg.Name} 的 derivedFrom=\"{reg.DerivedFrom}\" 未找到对应寄存器。");

            ResolveRegister(baseReg, p, map, state);
            InheritRegister(reg, baseReg);
        }

        if (reg.Size < 1 || reg.Size > 64)
            throw new SvdParseException($"外设 {p.Name} 的寄存器 {reg.Name} size={reg.Size} 超出支持范围（1-64）。");

        state[reg.Name] = 2;
    }

    private static void InheritRegister(SvdRegister reg, SvdRegister baseReg)
    {
        if (string.IsNullOrWhiteSpace(reg.Description))
            reg.Description = baseReg.Description;
        if (!reg.HasAddressOffset && baseReg.HasAddressOffset)
        {
            reg.AddressOffset = baseReg.AddressOffset;
            reg.HasAddressOffset = true;
        }
        if (!reg.HasSize && baseReg.HasSize)
        {
            reg.Size = baseReg.Size;
            reg.HasSize = true;
        }
        if (string.IsNullOrWhiteSpace(reg.Access))
            reg.Access = baseReg.Access;
        if (!reg.HasResetValue && baseReg.HasResetValue)
        {
            reg.ResetValue = baseReg.ResetValue;
            reg.HasResetValue = true;
        }
        if (reg.ResetMask is null && baseReg.ResetMask is not null)
            reg.ResetMask = baseReg.ResetMask;

        if (reg.Fields.Count == 0 && baseReg.Fields.Count > 0)
        {
            foreach (var f in baseReg.Fields)
                reg.Fields.Add(CloneField(f));
        }
    }

    private static SvdRegister CloneRegister(SvdRegister src)
    {
        var copy = new SvdRegister
        {
            Name = src.Name,
            Description = src.Description,
            AddressOffset = src.AddressOffset,
            HasAddressOffset = src.HasAddressOffset,
            Size = src.Size,
            HasSize = src.HasSize,
            Access = src.Access,
            ResetValue = src.ResetValue,
            ResetMask = src.ResetMask,
            HasResetValue = src.HasResetValue,
            DerivedFrom = src.DerivedFrom,
        };
        foreach (var f in src.Fields)
            copy.Fields.Add(CloneField(f));
        return copy;
    }

    private static SvdField CloneField(SvdField src)
    {
        var copy = new SvdField
        {
            Name = src.Name,
            Description = src.Description,
            BitOffset = src.BitOffset,
            BitWidth = src.BitWidth,
            Access = src.Access,
        };
        foreach (var e in src.EnumeratedValues)
        {
            copy.EnumeratedValues.Add(new SvdEnumeratedValue
            {
                Name = e.Name,
                Description = e.Description,
                Value = e.Value,
                IsDefault = e.IsDefault,
            });
        }
        return copy;
    }
}
