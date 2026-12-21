using System.Globalization;
using System.Text;

namespace TOfont.Core.Formatting;

/// <summary>生成字体库 C 代码所需的单个字形数据。</summary>
public sealed record FontLibGlyph(char Character, int Width, int Height, byte[] Data);

/// <summary>
/// 字体库 C 代码生成器 — 输出 uint32_t 偏移索引表与扁平数据数组。
/// </summary>
public static class FontLibCodeGenerator
{
    public static string Generate(string fontName, int fontSize, IReadOnlyList<FontLibGlyph> glyphs, bool useHex)
    {
        ArgumentNullException.ThrowIfNull(glyphs);

        var sb = new StringBuilder();
        var safeName = string.IsNullOrEmpty(fontName) ? "data" : fontName.Replace(" ", "_");
        var varName = "font_" + safeName;

        var totalBytes = 0;
        foreach (var glyph in glyphs)
            totalBytes += glyph.Data.Length;

        sb.AppendLine($"// 字体库: {fontName} @ {fontSize}px");
        sb.AppendLine($"// 字符数: {glyphs.Count}, 总字节: {totalBytes}");
        sb.AppendLine();
        sb.AppendLine("// 索引表: {偏移, 宽, 高}");
        sb.AppendLine($"static const uint32_t {varName}_index[{glyphs.Count}][3] = {{");
        var offset = 0;
        for (var i = 0; i < glyphs.Count; i++)
        {
            var glyph = glyphs[i];
            var codePoint = ((int)glyph.Character).ToString("X4", CultureInfo.InvariantCulture);
            sb.AppendLine($"    {{{offset}, {glyph.Width}, {glyph.Height}}}, // [{i}] '{glyph.Character}' = U+{codePoint}");
            offset += glyph.Data.Length;
        }
        sb.AppendLine("};");
        sb.AppendLine();

        sb.AppendLine($"static const unsigned char {varName}_data[] = {{");
        var index = 0;
        foreach (var glyph in glyphs)
        {
            foreach (var value in glyph.Data)
            {
                if (index % 16 == 0) sb.Append("    ");
                sb.Append(useHex ? $"0x{value:X2}" : value.ToString(CultureInfo.InvariantCulture));
                if (index < totalBytes - 1) sb.Append(", ");
                if (index % 16 == 15) sb.AppendLine();
                index++;
            }
        }
        sb.AppendLine();
        sb.AppendLine("};");
        return sb.ToString();
    }
}
