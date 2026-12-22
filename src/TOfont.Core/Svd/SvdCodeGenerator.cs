using System.Text;

namespace TOfont.Core.Svd;

public enum SvdCodeKind
{
    /// <summary>复位值 C 宏定义（寄存器值 + 位域位置/掩码/枚举）。</summary>
    ResetValueMacros,
    /// <summary>当前值 C 宏定义。</summary>
    ValueMacros,
    /// <summary>初始化整寄存器赋值代码。</summary>
    Initialize,
    /// <summary>读改写（RMW）寄存器字段代码。</summary>
    ReadModifyWrite,
}

/// <summary>
/// 根据寄存器与值生成 C 代码片段（宏定义 / 初始化赋值 / 读改写字段）。
/// 全部使用 ulong 无符号计算与 U/UL/ULL 后缀，32/64 位字段掩码与移位不会溢出或符号错误。
/// </summary>
public static class SvdCodeGenerator
{
    public static string Generate(
        SvdPeripheral peripheral,
        SvdRegister register,
        SvdCodeKind kind,
        ulong currentValue)
    {
        return kind switch
        {
            SvdCodeKind.ResetValueMacros => GenerateResetValueMacros(peripheral, register),
            SvdCodeKind.ValueMacros => GenerateValueMacros(peripheral, register, currentValue),
            SvdCodeKind.Initialize => GenerateInitializeCode(peripheral, register, currentValue),
            SvdCodeKind.ReadModifyWrite => GenerateReadModifyWriteCode(peripheral, register, currentValue),
            _ => "",
        };
    }

    public static string GenerateResetValueMacros(SvdPeripheral peripheral, SvdRegister register) =>
        GenerateValueMacros(peripheral, register, register.EffectiveResetValue, isReset: true);

    public static string GenerateValueMacros(SvdPeripheral peripheral, SvdRegister register, ulong value) =>
        GenerateValueMacros(peripheral, register, value, isReset: false);

    public static string GenerateInitializeCode(SvdPeripheral peripheral, SvdRegister register, ulong value)
    {
        var width = Math.Clamp(register.Size, 1, 64);
        var masked = value & SvdNumeric.MaskForWidth(width);
        var p = CIdentifier(peripheral.Name);
        var r = CIdentifier(register.Name);
        var sb = new StringBuilder();
        sb.AppendLine($"/* 初始化 {p}->{r}（{width} 位，地址 {AddressText(register)}，目标值 {SvdNumeric.ToHex(masked, width)}） */");
        sb.AppendLine($"{p}->{r} = {FormatValueLiteral(masked, width)};");
        return sb.ToString();
    }

    public static string GenerateReadModifyWriteCode(SvdPeripheral peripheral, SvdRegister register, ulong value)
    {
        var width = Math.Clamp(register.Size, 1, 64);
        var masked = value & SvdNumeric.MaskForWidth(width);
        var p = CIdentifier(peripheral.Name);
        var r = CIdentifier(register.Name);
        var regExpr = $"{p}->{r}";
        var sb = new StringBuilder();
        sb.AppendLine($"/* 读改写 {regExpr}（{width} 位，地址 {AddressText(register)}，目标值 {SvdNumeric.ToHex(masked, width)}） */");

        if (register.Fields.Count == 0)
        {
            sb.AppendLine($"{regExpr} = {FormatValueLiteral(masked, width)};");
            return sb.ToString();
        }

        var covered = 0UL;
        foreach (var field in register.Fields)
        {
            var fMask = SvdNumeric.FieldMask(field.BitOffset, field.BitWidth);
            covered |= fMask;
            var raw = SvdNumeric.ExtractField(masked, field.BitOffset, field.BitWidth);
            var fieldPrefix = $"{p}_{r}_{CIdentifier(field.Name).ToUpperInvariant()}";
            var note = $"{field.Name}";

            if (raw == 0UL)
            {
                sb.AppendLine($"{regExpr} &= ~{fieldPrefix}_Msk; /* {note} = 0 */");
            }
            else if (raw == SvdNumeric.MaskForWidth(field.BitWidth))
            {
                sb.AppendLine($"{regExpr} |= {fieldPrefix}_Msk; /* {note} = 全 1 */");
            }
            else
            {
                sb.AppendLine(
                    $"{regExpr} = ({regExpr} & ~{fieldPrefix}_Msk) | " +
                    $"(({FormatCompactLiteral(raw, width)} << {fieldPrefix}_Pos) & {fieldPrefix}_Msk); /* {note} = {SvdNumeric.ToHex(raw, field.BitWidth)} */");
            }
        }

        var leftover = masked & ~covered;
        if (leftover != 0UL)
        {
            sb.AppendLine($"/* 注意：数值还包含未映射到字段的置位位 {SvdNumeric.ToHex(leftover, width)}，请按需直接写寄存器。 */");
        }
        return sb.ToString();
    }

    private static string GenerateValueMacros(SvdPeripheral peripheral, SvdRegister register, ulong value, bool isReset)
    {
        var width = Math.Clamp(register.Size, 1, 64);
        var masked = value & SvdNumeric.MaskForWidth(width);
        var prefix = $"{CIdentifier(peripheral.Name).ToUpperInvariant()}_{CIdentifier(register.Name).ToUpperInvariant()}";
        var valueName = isReset ? "RESET_VALUE" : "VALUE";
        var label = isReset ? "复位值" : "当前值";

        var sb = new StringBuilder();
        sb.AppendLine($"/* {CIdentifier(peripheral.Name)}->{CIdentifier(register.Name)} {label}（{width} 位，地址 {AddressText(register)}） */");
        sb.AppendLine($"#define {prefix}_{valueName} ({FormatValueLiteral(masked, width)})");

        if (register.Fields.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("/* 位域位置与掩码 */");
            foreach (var field in register.Fields)
            {
                var fieldPrefix = $"{prefix}_{CIdentifier(field.Name).ToUpperInvariant()}";
                var fieldMask = SvdNumeric.FieldMask(field.BitOffset, field.BitWidth);
                sb.AppendLine($"#define {fieldPrefix}_Pos ({field.BitOffset}U)");
                sb.AppendLine($"#define {fieldPrefix}_Msk ({FormatValueLiteral(fieldMask, width)} << {fieldPrefix}_Pos)");
                foreach (var ev in field.EnumeratedValues)
                {
                    if (ev.IsDefault) continue;
                    var evName = $"{fieldPrefix}_{CIdentifier(ev.Name).ToUpperInvariant()}";
                    sb.AppendLine($"#define {evName} ({FormatCompactLiteral(ev.Value, width)} << {fieldPrefix}_Pos)");
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>寄存器位宽的 C 无符号字面量（8/16 位 U，32 位 UL，64 位 ULL，定长补零）。</summary>
    public static string FormatValueLiteral(ulong value, int registerWidth)
    {
        if (registerWidth > 48)
            return $"0x{(value & SvdNumeric.MaskForWidth(registerWidth)):X16}ULL";
        if (registerWidth > 16)
            return $"0x{(value & SvdNumeric.MaskForWidth(registerWidth)):X8}UL";
        if (registerWidth > 8)
            return $"0x{(value & SvdNumeric.MaskForWidth(registerWidth)):X4}U";
        return $"0x{(value & SvdNumeric.MaskForWidth(registerWidth)):X2}U";
    }

    private static string FormatCompactLiteral(ulong value, int registerWidth)
    {
        var suffix = registerWidth > 32 ? "ULL" : "UL";
        return $"0x{value:X}{suffix}";
    }

    private static string AddressText(SvdRegister register)
    {
        var hex = register.AbsoluteAddress.ToString("X");
        if (hex.Length < 8) hex = hex.PadLeft(8, '0');
        return "0x" + hex;
    }

    private static string CIdentifier(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "_";
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
        if (sb.Length == 0) return "_";
        if (char.IsAsciiDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }
}
