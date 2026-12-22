using TOfont.Core.Animation;

namespace TOfont.Core.Mcp;

/// <summary>字模动画导出工具（可选加分）：动画工程 JSON → Raw/RLE C 头文件。</summary>
internal static class McpAnimationTools
{
    private const int MaxInlineProjectChars = 4 * 1024 * 1024;
    private const int MaxOutputChars = 1_500_000;

    public static IEnumerable<McpTool> CreateTools()
    {
        yield return CreateExportTool();
    }

    private static McpTool CreateExportTool()
    {
        var schema = McpSchema.Object([],
            ("path", McpSchema.String("动画工程 JSON 文件路径（与 projectJson 二选一，最大 8 MiB）。", minLength: 1, maxLength: 4096)),
            ("projectJson", McpSchema.String("内联动画工程 JSON 文本（与 path 二选一，最长 4 MiB）。", minLength: 1, maxLength: MaxInlineProjectChars)),
            ("format", McpSchema.String("导出格式：raw 未压缩原始位图（默认）/ rle PackBits 变体压缩。", enumValues: ["raw", "rle"])),
            ("symbolPrefix", McpSchema.String("C 符号前缀，默认 anim（非法字符会被规整为下划线）。", minLength: 1, maxLength: 64)),
            ("includeDecoder", McpSchema.Boolean("RLE 格式下是否附带 static inline 解码函数，默认 true。")));

        return McpTool.Sync("animation_export",
            "把 TOfont 字模动画工程 JSON（format=tofont-animation）导出为单文件 C 头文件（Raw 或 RLE 帧数据 + 时长表）。",
            schema, (args, _) =>
            {
                var hasPath = args.TryGet("path", out var pathValue) && pathValue.ValueKind != System.Text.Json.JsonValueKind.Null;
                var hasProject = args.TryGet("projectJson", out var projectValue) && projectValue.ValueKind != System.Text.Json.JsonValueKind.Null;
                if (hasPath && hasProject)
                    throw new McpToolException("path 与 projectJson 不能同时使用。");
                if (!hasPath && !hasProject)
                    throw new McpToolException("缺少动画工程输入：需要 path（文件路径）或 projectJson（JSON 文本）。");

                AnimationProject project;
                if (hasPath)
                {
                    var path = args.RequireString("path", 1, 4096);
                    var full = McpToolHelpers.RequireExistingFile(path, McpToolHelpers.MaxAnimationFileBytes, "动画工程文件");
                    project = AnimationProjectSerializer.Load(full);
                }
                else
                {
                    var json = args.RequireString("projectJson", 1, MaxInlineProjectChars);
                    project = AnimationProjectSerializer.Deserialize(json);
                }

                var formatName = args.GetEnum("format", ["raw", "rle"], "raw");
                var prefix = args.GetString("symbolPrefix", "anim", 64);
                if (string.IsNullOrWhiteSpace(prefix))
                    throw new McpToolException("参数 symbolPrefix 不能为空。");

                var options = new AnimationCodeExportOptions
                {
                    Format = formatName == "rle" ? AnimationCodeFormat.Rle : AnimationCodeFormat.Raw,
                    SymbolPrefix = prefix,
                    IncludeDecoder = args.GetBool("includeDecoder", true)
                };
                var header = AnimationCodeExporter.ExportHeader(project, options);
                if (header.Length > MaxOutputChars)
                    throw new McpToolException(
                        $"生成的 C 头文件过大（{header.Length} 字符，上限 {MaxOutputChars}），请减少帧数/画布尺寸或改用 RLE 压缩。");
                return header;
            });
    }
}
