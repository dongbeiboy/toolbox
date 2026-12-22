using System.Runtime.Versioning;
using TOfont.Core.Extraction;

namespace TOfont.Core.Animation;

/// <summary>
/// 把文字用系统字体栅格化并贴入动画帧（利用 <see cref="FontExtractor"/> 提取字形点阵）。
/// 仅支持 Windows；多行文字按 '\n' 换行，按字形紧致包围盒依次排布。
/// </summary>
[SupportedOSPlatform("windows")]
public static class AnimationTextStamper
{
    public const int MinFontSize = 4;
    public const int MaxFontSize = 256;
    public const int MaxSpacing = 64;

    /// <summary>
    /// 将 <paramref name="text"/> 栅格化贴入 <paramref name="frame"/> 的 (originX, originY) 处（超出画布部分裁剪）。
    /// <paramref name="clearFrame"/> 为 true 时先清空整帧。
    /// </summary>
    /// <returns>成功提取并处理的字形数量（空白字符宽度为 0，不计入）。</returns>
    public static int Stamp(AnimationFrame frame, string text, string fontFamily, int fontSize,
        bool bold = false, bool italic = false, int originX = 0, int originY = 0,
        bool clearFrame = true, int spacing = 1)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(fontFamily);
        if (fontSize is < MinFontSize or > MaxFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize),
                $"字号必须在 {MinFontSize}~{MaxFontSize} 之间。");
        if (spacing is < 0 or > MaxSpacing)
            throw new ArgumentOutOfRangeException(nameof(spacing),
                $"字间距必须在 0~{MaxSpacing} 之间。");
        // 提前校验字体是否已安装，避免 Parallel.For 内部把 ArgumentException 包成 AggregateException
        try
        {
            using var family = new System.Drawing.FontFamily(fontFamily);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException($"字体未安装或名称无效: {fontFamily}", nameof(fontFamily));
        }
        if (clearFrame)
            frame.Clear();
        if (text.Length == 0)
            return 0;

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var extractor = new FontExtractor
        {
            FontSize = fontSize,
            Bold = bold,
            Italic = italic
        };

        var cursorY = originY;
        var stamped = 0;
        foreach (var line in lines)
        {
            List<TOfont.Core.Models.GlyphInfo> glyphs = line.Length > 0
                ? extractor.ExtractRange(line, fontFamily)
                : new List<TOfont.Core.Models.GlyphInfo>();
            var cursorX = originX;
            var lineHeight = 0;
            foreach (var glyph in glyphs)
            {
                if (glyph.Width <= 0 || glyph.Height <= 0)
                {
                    // 空格等无可视像素的字符：按半角宽度前进
                    cursorX += Math.Max(1, fontSize / 3) + spacing;
                    continue;
                }
                if (glyph.Height > lineHeight)
                    lineHeight = glyph.Height;
                var matrix = new TOfont.Core.Models.DotMatrix(glyph.Width, glyph.Height, glyph.DotData);
                for (var py = 0; py < glyph.Height; py++)
                {
                    var ty = cursorY + py;
                    if ((uint)ty >= (uint)frame.Height)
                        continue;
                    for (var px = 0; px < glyph.Width; px++)
                    {
                        if (!matrix.GetPixel(px, py))
                            continue;
                        var tx = cursorX + px;
                        if ((uint)tx < (uint)frame.Width)
                            frame.Bitmap.SetPixel(tx, ty, true);
                    }
                }
                stamped++;
                cursorX += glyph.Width + spacing;
            }
            cursorY += (lineHeight > 0 ? lineHeight : fontSize) + Math.Max(1, spacing);
        }
        return stamped;
    }

    /// <summary>
    /// 将文字栅格化后按可见像素包围盒居中贴入画布，再叠加 <paramref name="offsetX"/> / <paramref name="offsetY"/> 偏移。
    /// 超出画布部分裁剪；<paramref name="clearFrame"/> 为 true 时先清空整帧。
    /// </summary>
    /// <returns>成功提取并处理的字形数量（空白字符宽度为 0，不计入）。</returns>
    public static int StampCentered(AnimationFrame frame, string text, string fontFamily, int fontSize,
        bool bold = false, bool italic = false, int offsetX = 0, int offsetY = 0,
        bool clearFrame = true, int spacing = 1)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(fontFamily);
        if (fontSize is < MinFontSize or > MaxFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize),
                $"字号必须在 {MinFontSize}~{MaxFontSize} 之间。");
        if (spacing is < 0 or > MaxSpacing)
            throw new ArgumentOutOfRangeException(nameof(spacing),
                $"字间距必须在 0~{MaxSpacing} 之间。");
        try
        {
            using var family = new System.Drawing.FontFamily(fontFamily);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException($"字体未安装或名称无效: {fontFamily}", nameof(fontFamily));
        }

        if (clearFrame)
            frame.Clear();
        if (text.Length == 0)
            return 0;

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var extractor = new FontExtractor
        {
            FontSize = fontSize,
            Bold = bold,
            Italic = italic
        };

        // 先排布并测量所有可见字形，得到相对包围盒，再整体居中绘制
        var layouts = new List<(List<TOfont.Core.Models.GlyphInfo> Glyphs, int[] Positions, int Y)>();
        var cursorY = 0;
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;
        var stamped = 0;
        foreach (var line in lines)
        {
            var glyphs = line.Length > 0
                ? extractor.ExtractRange(line, fontFamily)
                : new List<TOfont.Core.Models.GlyphInfo>();
            var positions = new int[glyphs.Count];
            var cursorX = 0;
            var lineHeight = 0;
            for (var i = 0; i < glyphs.Count; i++)
            {
                var glyph = glyphs[i];
                if (glyph.Width <= 0 || glyph.Height <= 0)
                {
                    positions[i] = int.MinValue;
                    cursorX += Math.Max(1, fontSize / 3) + spacing;
                    continue;
                }
                positions[i] = cursorX;
                if (glyph.Height > lineHeight)
                    lineHeight = glyph.Height;
                if (cursorX < minX) minX = cursorX;
                if (cursorY < minY) minY = cursorY;
                if (cursorX + glyph.Width - 1 > maxX) maxX = cursorX + glyph.Width - 1;
                if (cursorY + glyph.Height - 1 > maxY) maxY = cursorY + glyph.Height - 1;
                stamped++;
                cursorX += glyph.Width + spacing;
            }
            layouts.Add((glyphs, positions, cursorY));
            cursorY += (lineHeight > 0 ? lineHeight : fontSize) + Math.Max(1, spacing);
        }

        if (stamped == 0)
            return 0;

        var blockWidth = maxX - minX + 1;
        var blockHeight = maxY - minY + 1;
        var baseX = (int)Math.Floor((frame.Width - blockWidth) / 2.0) - minX + offsetX;
        var baseY = (int)Math.Floor((frame.Height - blockHeight) / 2.0) - minY + offsetY;

        foreach (var (glyphs, positions, y) in layouts)
        {
            for (var i = 0; i < glyphs.Count; i++)
            {
                var glyph = glyphs[i];
                if (positions[i] == int.MinValue || glyph.Width <= 0 || glyph.Height <= 0)
                    continue;
                var matrix = new TOfont.Core.Models.DotMatrix(glyph.Width, glyph.Height, glyph.DotData);
                var left = baseX + positions[i];
                var top = baseY + y;
                for (var py = 0; py < glyph.Height; py++)
                {
                    var ty = top + py;
                    if ((uint)ty >= (uint)frame.Height)
                        continue;
                    for (var px = 0; px < glyph.Width; px++)
                    {
                        if (!matrix.GetPixel(px, py))
                            continue;
                        var tx = left + px;
                        if ((uint)tx < (uint)frame.Width)
                            frame.Bitmap.SetPixel(tx, ty, true);
                    }
                }
            }
        }
        return stamped;
    }
}
