using System.Text;

namespace TOfont.Core.DataTools;

/// <summary>经典 HEX dump 文本格式化。</summary>
public static class HexDumpFormatter
{
    /// <summary>生成 HEX dump 文本。startAddress 为第一行显示的起始地址。</summary>
    public static string Format(
        ReadOnlySpan<byte> data,
        int bytesPerLine = 16,
        ulong startAddress = 0,
        bool showAscii = true)
    {
        if (bytesPerLine < 1 || bytesPerLine > 256)
            throw new ArgumentOutOfRangeException(nameof(bytesPerLine), "每行字节数必须在 1~256 之间");
        if (data.Length == 0) return "";

        var addressDigits = 8;
        if (startAddress > uint.MaxValue || (ulong)(data.Length - 1) > uint.MaxValue - startAddress)
            addressDigits = 16;

        var middleGap = bytesPerLine >= 8 && bytesPerLine % 2 == 0 ? bytesPerLine / 2 : -1;
        var sb = new StringBuilder(data.Length * 4 + 128);

        for (var offset = 0; offset < data.Length; offset += bytesPerLine)
        {
            if (offset > 0) sb.AppendLine();
            var count = Math.Min(bytesPerLine, data.Length - offset);
            var address = startAddress + (ulong)offset;
            sb.Append(address.ToString("X" + addressDigits));
            sb.Append("  ");

            for (var i = 0; i < bytesPerLine; i++)
            {
                if (i < count)
                    sb.Append(data[offset + i].ToString("X2"));
                else
                    sb.Append("  ");
                sb.Append(' ');
                if (i == middleGap - 1)
                    sb.Append(' ');
            }

            if (showAscii)
            {
                sb.Append(" |");
                for (var i = 0; i < count; i++)
                {
                    var b = data[offset + i];
                    sb.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
                }
                sb.Append('|');
            }
        }

        return sb.ToString();
    }
}

/// <summary>ANSI C 字节数组格式化。</summary>
public static class CArrayFormatter
{
    /// <summary>生成 const unsigned char 数组定义，可选附带长度常量。</summary>
    public static string Format(
        ReadOnlySpan<byte> data,
        string name = "data",
        int bytesPerLine = 12,
        bool includeLength = true)
    {
        ValidateIdentifier(name);
        if (bytesPerLine < 1 || bytesPerLine > 64)
            throw new ArgumentOutOfRangeException(nameof(bytesPerLine), "C 数组每行元素数必须在 1~64 之间");

        var sb = new StringBuilder(data.Length * 6 + 96);
        sb.Append("const unsigned char ").Append(name).Append("[] = {");
        if (data.Length == 0)
        {
            sb.Append("};");
        }
        else
        {
            sb.AppendLine();
            for (var i = 0; i < data.Length; i++)
            {
                if (i % bytesPerLine == 0)
                    sb.Append("    ");
                sb.Append("0x").Append(data[i].ToString("X2"));
                if (i < data.Length - 1)
                {
                    sb.Append(',');
                    if ((i + 1) % bytesPerLine == 0)
                    {
                        sb.AppendLine();
                    }
                    else
                    {
                        sb.Append(' ');
                    }
                }
                else
                {
                    sb.AppendLine();
                }
            }
            sb.Append("};");
        }

        if (includeLength)
        {
            sb.AppendLine();
            sb.Append("const unsigned int ").Append(name).Append("_len = ").Append(data.Length).Append(';');
        }
        return sb.ToString();
    }

    /// <summary>校验 C 标识符是否合法。</summary>
    public static void ValidateIdentifier(string? name)
    {
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("C 数组名称不能为空", nameof(name));
        if (!(char.IsAsciiLetter(name[0]) || name[0] == '_'))
            throw new ArgumentException($"C 数组名称 '{name}' 非法：首字符必须是字母或下划线", nameof(name));
        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new ArgumentException($"C 数组名称 '{name}' 非法：第 {i + 1} 个字符 '{c}' 只能是字母、数字或下划线", nameof(name));
        }
    }
}
