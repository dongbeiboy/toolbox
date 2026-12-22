using System.Text.Json.Nodes;
using TOfont.Core.Extraction;
using TOfont.Core.Models;
using TOfont.Core.Parsing;

namespace TOfont.Core.Mcp;

/// <summary>字模 / 图片 / PTL 批量取模工具。</summary>
internal static class McpExtractionTools
{
    private const int MaxFontTextChars = 256;
    private const int MaxBatchChars = 2000;
    private const long MaxScalePixels = 8_000_000;

    public static IEnumerable<McpTool> CreateTools()
    {
        yield return CreateFontTool();
        yield return CreateImageTool();
        yield return CreateBatchTool();
    }

    private static void AddScanAndOutputProps(List<(string, JsonObject)> list, bool includeStrict)
    {
        list.Add(("mode", McpSchema.String(
            "扫描模式：row 逐行（默认）、column 逐列、row-progressive 逐行进位、column-progressive 逐列进位。",
            enumValues: McpToolHelpers.ModeNames)));
        list.Add(("bitOrder", McpSchema.String("位序：msb 高位在前（默认）、lsb 低位在前。", enumValues: McpToolHelpers.BitOrderNames)));
        list.Add(("polarity", McpSchema.String("极性：positive 阳码（点亮为 1，默认）、negative 阴码（点亮为 0）。", enumValues: McpToolHelpers.PolarityNames)));
        list.Add(("format", McpSchema.String("输出形式：c 为 C 字节数组（默认），json 为结构化 JSON。", enumValues: McpToolHelpers.OutputFormatNames)));
        list.Add(("bytesPerLine", McpSchema.Integer(1, 4096, "C 输出每行字节数，默认 16。")));
        list.Add(("prefix", McpSchema.String("C 输出行前缀模板变量 {prefix} 的替换值，默认 unsigned char。", maxLength: 256)));
        list.Add(("suffix", McpSchema.String("C 输出行后缀模板变量 {suffix} 的替换值，默认 ;。", maxLength: 256)));
        list.Add(("comment", McpSchema.String("C 输出注释前缀，默认 //；传空字符串可关闭注释。", maxLength: 256)));
        list.Add(("lineTemplate", McpSchema.String(
            "C 输出行模板，变量 {prefix} {name} {data} {suffix} {comment}；默认 \"{prefix} {name}[] = {{data}}{suffix}\"。", maxLength: 512)));
        if (includeStrict)
            list.Add(("strict", McpSchema.Boolean("为 true 时，若有字符渲染为空（缺字/字体不支持）则返回 isError。")));
    }

    private static McpTool CreateFontTool()
    {
        var props = new List<(string, JsonObject)>
        {
            ("text", McpSchema.String("要取模的文本（空白与控制字符会被忽略），最长 256 字符。", minLength: 1, maxLength: MaxFontTextChars)),
            ("font", McpSchema.String("已安装的字体名称，例如 Arial / Consolas / 宋体。", minLength: 1, maxLength: 128)),
            ("size", McpSchema.Integer(4, 256, "字号（像素），4~256，默认 16。")),
            ("bold", McpSchema.Boolean("是否粗体，默认 false。")),
            ("italic", McpSchema.Boolean("是否斜体，默认 false。"))
        };
        AddScanAndOutputProps(props, includeStrict: true);
        var schema = McpSchema.Object(["text", "font"], [.. props]);

        return McpTool.Sync("font_extract",
            "文本取模：使用系统字体渲染文本并按扫描模式/位序/极性生成点阵字节（C 数组或 JSON）。依赖 Windows GDI+。",
            schema, (args, _) =>
            {
                if (!OperatingSystem.IsWindows())
                    throw new McpToolException("font_extract 依赖 Windows GDI+ 字体渲染，当前平台不支持。");

                var text = args.RequireString("text", 1, MaxFontTextChars);
                var font = args.RequireString("font", 1, 128);
                var size = args.GetInt("size", 16, 4, 256);
                var bold = args.GetBool("bold");
                var italic = args.GetBool("italic");
                var scan = McpToolHelpers.ReadScan(args);
                var strict = args.GetBool("strict");

                var chars = text.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray();
                if (chars.Length == 0)
                    throw new McpToolException("text 中没有可提取的字符（空白与控制字符会被忽略）。");

                var extractor = new FontExtractor { FontSize = size, Bold = bold, Italic = italic };
                var rawGlyphs = extractor.ExtractRange(new string(chars), font);

                var glyphs = new List<GlyphInfo>(rawGlyphs.Count);
                var missing = new List<char>();
                foreach (var glyph in rawGlyphs)
                {
                    if (McpToolHelpers.IsEmptyGlyph(glyph) && !missing.Contains(glyph.Character))
                        missing.Add(glyph.Character);
                    glyphs.Add(McpToolHelpers.ConvertGlyph(glyph, scan));
                }

                if (strict && missing.Count > 0)
                    throw new McpToolException($"有 {missing.Count} 个字符渲染为空（缺字或字体不支持）: {McpToolHelpers.DescribeMissing(missing)}");

                return McpToolHelpers.FormatGlyphOutput(args, "font", font, size, scan, glyphs, missing);
            });
    }

    private static McpTool CreateImageTool()
    {
        var cropSchema = McpSchema.Object(["x", "y", "width", "height"],
            ("x", McpSchema.Integer(0, 1_000_000, "裁剪起点 X（像素）。")),
            ("y", McpSchema.Integer(0, 1_000_000, "裁剪起点 Y（像素）。")),
            ("width", McpSchema.Integer(1, 8192, "裁剪宽度。")),
            ("height", McpSchema.Integer(1, 8192, "裁剪高度。")));
        var scaleSchema = McpSchema.Object(["width", "height"],
            ("width", McpSchema.Integer(1, 8192, "缩放目标宽度。")),
            ("height", McpSchema.Integer(1, 8192, "缩放目标高度。")));

        var props = new List<(string, JsonObject)>
        {
            ("input", McpSchema.String("图片文件路径（PNG/JPG/BMP 等 SkiaSharp 支持的格式，最大 32 MiB）。", minLength: 1, maxLength: 4096)),
            ("threshold", McpSchema.Integer(0, 255, "二值化阈值 0~255，默认 128（亮度低于阈值视为点亮）。")),
            ("crop", cropSchema),
            ("scale", scaleSchema)
        };
        AddScanAndOutputProps(props, includeStrict: false);
        var schema = McpSchema.Object(["input"], [.. props]);

        return McpTool.Sync("image_extract",
            "图片取模：加载图片，按需裁剪/缩放并二值化，再按扫描模式/位序/极性生成点阵字节（C 数组或 JSON）。",
            schema, (args, _) =>
            {
                var input = args.RequireString("input", 1, 4096);
                var fullPath = McpToolHelpers.RequireExistingFile(input, McpToolHelpers.MaxImageFileBytes, "图片文件");
                var threshold = args.GetInt("threshold", 128, 0, 255);
                var scan = McpToolHelpers.ReadScan(args);

                var extractor = new ImageExtractor { Threshold = threshold };
                if (args.GetOptionalObject("crop") is { } cropElement)
                {
                    var crop = McpArguments.ForNested(cropElement, "crop", "x", "y", "width", "height");
                    extractor.CropX = crop.RequireInt("x", 0, 1_000_000);
                    extractor.CropY = crop.RequireInt("y", 0, 1_000_000);
                    extractor.CropWidth = crop.RequireInt("width", 1, 8192);
                    extractor.CropHeight = crop.RequireInt("height", 1, 8192);
                }
                if (args.GetOptionalObject("scale") is { } scaleElement)
                {
                    var scale = McpArguments.ForNested(scaleElement, "scale", "width", "height");
                    var width = scale.RequireInt("width", 1, 8192);
                    var height = scale.RequireInt("height", 1, 8192);
                    if ((long)width * height > MaxScalePixels)
                        throw new McpToolException($"缩放后像素数 {width}×{height} 超过上限 {MaxScalePixels}。");
                    extractor.TargetWidth = width;
                    extractor.TargetHeight = height;
                }

                var matrix = extractor.Extract(fullPath);
                if (matrix.Width == 0 || matrix.Height == 0)
                    throw new McpToolException("图像为空（裁剪区域可能无效或超出图像范围）。");

                var glyph = new GlyphInfo
                {
                    Character = ' ',
                    Width = matrix.Width,
                    Height = matrix.Height,
                    DotData = DotMatrixConverter.Convert(matrix.Data, matrix.Width, matrix.Height,
                        scan.Mode, scan.MsbFirst, scan.LitIs1)
                };
                return McpToolHelpers.FormatGlyphOutput(args, "image", null, null, scan, [glyph], [], singleImageGlyph: true);
            });
    }

    private static McpTool CreateBatchTool()
    {
        var props = new List<(string, JsonObject)>
        {
            ("ptl", McpSchema.String("PTL 字符列表文件路径（ASC.PTL / Gb2312.PTL / 纯文本列表，最大 4 MiB）。", minLength: 1, maxLength: 4096)),
            ("font", McpSchema.String("已安装的字体名称。", minLength: 1, maxLength: 128)),
            ("size", McpSchema.Integer(4, 256, "字号（像素），4~256，默认 16。")),
            ("bold", McpSchema.Boolean("是否粗体，默认 false。")),
            ("italic", McpSchema.Boolean("是否斜体，默认 false。"))
        };
        AddScanAndOutputProps(props, includeStrict: true);
        var schema = McpSchema.Object(["ptl", "font"], [.. props]);

        return McpTool.Sync("batch_extract",
            "PTL 字体库批量取模：读取 PTL 字符列表，去重提取后按原顺序（保留重复字符）输出 C 数组或 JSON（最多 2000 个字符）。依赖 Windows GDI+。",
            schema, (args, _) =>
            {
                if (!OperatingSystem.IsWindows())
                    throw new McpToolException("batch_extract 依赖 Windows GDI+ 字体渲染，当前平台不支持。");

                var ptl = args.RequireString("ptl", 1, 4096);
                var fullPath = McpToolHelpers.RequireExistingFile(ptl, 4L * 1024 * 1024, "PTL 文件");
                var font = args.RequireString("font", 1, 128);
                var size = args.GetInt("size", 16, 4, 256);
                var bold = args.GetBool("bold");
                var italic = args.GetBool("italic");
                var scan = McpToolHelpers.ReadScan(args);
                var strict = args.GetBool("strict");

                var reader = new PtlReader();
                var chars = reader.Read(fullPath)
                    .SelectMany(c => c)
                    .Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c))
                    .ToList();
                if (chars.Count == 0)
                    throw new McpToolException("PTL 文件中没有可提取的字符。");
                if (chars.Count > MaxBatchChars)
                    throw new McpToolException($"PTL 字符数量 {chars.Count} 超过上限 {MaxBatchChars}，请拆分文件后分批提取。");

                var unique = chars.Distinct().ToList();
                var extractor = new FontExtractor { FontSize = size, Bold = bold, Italic = italic };
                var extracted = unique.Count == 0
                    ? new List<GlyphInfo>()
                    : extractor.ExtractRange(new string(unique.ToArray()), font);
                var byChar = new Dictionary<char, GlyphInfo>(unique.Count);
                for (var i = 0; i < unique.Count; i++)
                    byChar[unique[i]] = extracted[i];

                var glyphs = new List<GlyphInfo>(chars.Count);
                var missing = new List<char>();
                var missingSet = new HashSet<char>();
                foreach (var ch in chars)
                {
                    var glyph = byChar[ch];
                    if (McpToolHelpers.IsEmptyGlyph(glyph) && missingSet.Add(ch))
                        missing.Add(ch);
                    glyphs.Add(McpToolHelpers.ConvertGlyph(glyph, scan));
                }

                if (strict && missing.Count > 0)
                    throw new McpToolException($"有 {missing.Count} 个字符渲染为空（缺字或字体不支持）: {McpToolHelpers.DescribeMissing(missing)}");

                return McpToolHelpers.FormatGlyphOutput(args, "batch", font, size, scan, glyphs, missing);
            });
    }
}
