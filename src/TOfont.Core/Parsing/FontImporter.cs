using TOfont.Core.Models;

namespace TOfont.Core.Parsing;

public class FontImporter
{
    public static List<GlyphInfo> Import(string filePath, int width, int height, int offset = 0,
        bool allowTrailingBytes = false)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "字形宽度必须大于 0。");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "字形高度必须大于 0。");
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        var bytes = File.ReadAllBytes(filePath);
        if (offset > bytes.Length) throw new ArgumentOutOfRangeException(nameof(offset), "偏移超出文件长度。");
        var bytesPerChar = (checked(width * height) + 7) / 8;
        var remaining = bytes.Length - offset;
        if (!allowTrailingBytes && remaining % bytesPerChar != 0)
            throw new InvalidDataException(
                $"文件长度与字形尺寸不匹配：偏移 {offset} 后剩余 {remaining} 字节，不能被每字形 {bytesPerChar} 字节整除。");

        var result = new List<GlyphInfo>();
        var idx = 0;

        for (var pos = offset; pos + bytesPerChar <= bytes.Length; pos += bytesPerChar)
        {
            var charData = new byte[bytesPerChar];
            Array.Copy(bytes, pos, charData, 0, bytesPerChar);

            result.Add(new GlyphInfo
            {
                // ASCII 字库：索引 0..94 对应 ASCII 32..126（可见字符）
                // 非 ASCII 范围（如中文字库）字符码未知，用 '?' 占位，避免误导
                Character = idx < 95 ? (char)(idx + 32) : '?',
                Width = width,
                Height = height,
                DotData = charData
            });
            idx++;
        }

        return result;
    }
}
