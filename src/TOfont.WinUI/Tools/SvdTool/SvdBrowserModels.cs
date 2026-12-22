using TOfont.Core.Svd;

namespace TOfont.WinUI.Tools.SvdTool;

/// <summary>外设列表项（供 ListView 绑定）。</summary>
public sealed class PeripheralListItem
{
    public PeripheralListItem(SvdPeripheral peripheral)
    {
        Peripheral = peripheral;
        Name = peripheral.Name;
        AddressText = $"基址 {SvdNumeric.FormatAddress(peripheral.BaseAddress)}";
        CountText = $"{peripheral.Registers.Count} 寄存器";
    }

    public SvdPeripheral Peripheral { get; }
    public string Name { get; }
    public string AddressText { get; }
    public string CountText { get; }
}

/// <summary>寄存器列表项（供 ListView 绑定）。</summary>
public sealed class RegisterListItem
{
    public RegisterListItem(SvdPeripheral peripheral, SvdRegister register)
    {
        Peripheral = peripheral;
        Register = register;
        Name = register.Name;
        AddressText = $"{SvdNumeric.FormatAddress(register.AbsoluteAddress)} (+{SvdNumeric.FormatAddress(register.AddressOffset)})";
        var access = string.IsNullOrWhiteSpace(register.Access) ? "—" : register.Access!;
        SubText = $"{register.Size} 位 · {access} · {register.Fields.Count} 位域";
    }

    public SvdPeripheral Peripheral { get; }
    public SvdRegister Register { get; }
    public string Name { get; }
    public string AddressText { get; }
    public string SubText { get; }
}

/// <summary>全局搜索结果项（供 ListView 绑定）。</summary>
public sealed class SearchListItem
{
    public SearchListItem(SvdSearchResult result)
    {
        Result = result;
        KindText = result.KindText;
        Name = result.Name;
        Subtitle = result.Kind switch
        {
            SvdSearchKind.Peripheral => $"基址 {SvdNumeric.FormatAddress(result.Peripheral.BaseAddress)}",
            SvdSearchKind.Register => $"{result.Peripheral.Name} · {SvdNumeric.FormatAddress(result.Register!.AbsoluteAddress)}",
            _ => $"{result.Peripheral.Name} / {result.Register!.Name} [{result.Field!.BitRangeText}] · {SvdNumeric.FormatAddress(result.Register.AbsoluteAddress)}",
        };
        Description = Clean(result.Description);
    }

    public SvdSearchResult Result { get; }
    public string KindText { get; }
    public string Name { get; }
    public string Subtitle { get; }
    public string Description { get; }

    private static string Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : text.Replace("\r", " ").Replace("\n", " ").Trim();
}

/// <summary>位域表行（供 ListView 绑定）。</summary>
public sealed class FieldRowItem
{
    public FieldRowItem(SvdField field)
    {
        RangeText = field.BitRangeText;
        Name = field.Name;
        AccessText = string.IsNullOrWhiteSpace(field.Access) ? "—" : field.Access!;
        Description = string.IsNullOrWhiteSpace(field.Description) ? "—" : field.Description!;
        EnumText = field.EnumeratedValues.Count == 0
            ? "—"
            : string.Join(", ", field.EnumeratedValues.Select(e =>
                e.IsDefault ? $"{e.Name}=默认" : $"{e.Name}={SvdNumeric.ToHex(e.Value, field.BitWidth)}"));
    }

    public string RangeText { get; }
    public string Name { get; }
    public string AccessText { get; }
    public string EnumText { get; }
    public string Description { get; }
}

/// <summary>值解码结果行（供 ListView 绑定）。</summary>
public sealed class DecodeRowItem
{
    public DecodeRowItem(SvdFieldDecode decode, int registerWidth)
    {
        FieldName = decode.Field.Name;
        RangeText = decode.Field.BitRangeText;
        RawText = $"{SvdNumeric.ToHex(decode.RawValue, decode.Field.BitWidth)} ({decode.RawValue})";
        MaskText = SvdNumeric.ToHex(decode.Mask, registerWidth);
        BinaryText = decode.Binary;
        if (decode.MatchedEnum is null)
        {
            EnumText = "—";
            EnumDescription = "";
        }
        else if (decode.MatchedByDefault)
        {
            EnumText = $"{decode.MatchedEnum.Name}（默认匹配）";
            EnumDescription = decode.MatchedEnum.Description ?? "";
        }
        else
        {
            EnumText = decode.MatchedEnum.Name;
            EnumDescription = decode.MatchedEnum.Description ?? "";
        }
    }

    public string FieldName { get; }
    public string RangeText { get; }
    public string RawText { get; }
    public string MaskText { get; }
    public string BinaryText { get; }
    public string EnumText { get; }
    public string EnumDescription { get; }
}
