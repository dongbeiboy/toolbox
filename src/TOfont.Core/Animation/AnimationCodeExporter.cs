using System.Text;

namespace TOfont.Core.Animation;

public enum AnimationCodeFormat
{
    /// <summary>未压缩：每帧输出行对齐原始位图数组。</summary>
    Raw,
    /// <summary>无损 RLE（PackBits 变体）压缩：每帧输出压缩数组与长度表。</summary>
    Rle
}

public sealed class AnimationCodeExportOptions
{
    /// <summary>符号前缀（如 anim → anim_frame_0、ANIM_WIDTH）。非法字符会被规整为下划线。</summary>
    public string SymbolPrefix { get; init; } = "anim";

    public AnimationCodeFormat Format { get; init; } = AnimationCodeFormat.Raw;

    /// <summary>RLE 格式下是否在头文件中附带 static inline 解码函数（默认包含）。</summary>
    public bool IncludeDecoder { get; init; } = true;
}

/// <summary>
/// 把字模动画导出为单文件 C 头文件：
/// 包含画布尺寸/帧数/每帧时长/帧数据（未压缩或 RLE 压缩）以及位图格式与解码说明。
/// </summary>
public static class AnimationCodeExporter
{
    /// <summary>把任意前缀规整为合法 C 标识符（仅保留字母/数字/下划线，数字开头前补下划线）。</summary>
    public static string SanitizeIdentifier(string? prefix, string fallback = "anim")
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return fallback;
        var sb = new StringBuilder(prefix.Length);
        foreach (var raw in prefix.Trim())
        {
            if (raw is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
                sb.Append(raw);
            else if (sb.Length > 0 && sb[^1] != '_')
                sb.Append('_');
        }
        while (sb.Length > 0 && sb[^1] == '_')
            sb.Length--;
        if (sb.Length == 0)
            return fallback;
        if (sb[0] is >= '0' and <= '9')
            sb.Insert(0, '_');
        return sb.ToString();
    }

    public static string GetHeaderGuard(string? symbolPrefix)
    {
        var prefix = SanitizeIdentifier(symbolPrefix);
        return $"TOFONT_ANIMATION_{prefix.ToUpperInvariant()}_H";
    }

    public static string ExportHeader(AnimationProject project, AnimationCodeExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        options ??= new AnimationCodeExportOptions();

        var prefix = SanitizeIdentifier(options.SymbolPrefix);
        var upper = prefix.ToUpperInvariant();
        var guard = $"TOFONT_ANIMATION_{upper}_H";
        var frameCount = project.FrameCount;
        var stride = FramePacking.GetRowStride(project.Width);
        var frameBytes = FramePacking.GetFrameByteCount(project.Width, project.Height);
        var useRle = options.Format == AnimationCodeFormat.Rle;
        var sb = new StringBuilder(4096);

        sb.Append("/*\n");
        sb.Append(" * 字模动画数据 — 由 TOfont 自动生成\n");
        sb.Append(" *\n");
        sb.Append($" * 画布: {project.Width} x {project.Height} px, 帧数: {frameCount}, 总时长: {project.TotalDurationMs} ms\n");
        sb.Append(" * 帧位图格式: 行优先(row-major)，每行独立按字节对齐，每行字节数 = ceil(width / 8)\n");
        sb.Append($" *   = {upper}_ROW_STRIDE；每帧字节数 = {upper}_ROW_STRIDE * {upper}_HEIGHT = {upper}_FRAME_BYTES = {frameBytes}。\n");
        sb.Append(" * 每个字节高位在前(MSB-first): bit7 对应本行最左侧像素，bit0 对应最右侧像素；\n");
        sb.Append(" *   像素位为 1 表示点亮，为 0 表示熄灭；行尾不足 8 像素的填充位恒为 0。\n");
        if (useRle)
        {
            sb.Append(" * 帧数据使用无损 PackBits 变体 RLE 压缩，解码规则:\n");
            sb.Append(" *   控制字节 c = 0x00..0x7F: 紧随其后 (c + 1) 个字节为字面量，原样输出；\n");
            sb.Append(" *   控制字节 c = 0x80      : 空操作，跳过该字节；\n");
            sb.Append(" *   控制字节 c = 0x81..0xFF: 紧随其后的 1 个字节重复输出 (257 - c) 次 (2..128 次)。\n");
            sb.Append($" *   每帧解压后长度必须恰好为 {upper}_FRAME_BYTES = {frameBytes} 字节。\n");
        }
        else
        {
            sb.Append(" * 帧数据为未压缩的原始行对齐字节，每帧长度恒为 ");
            sb.Append($"{upper}_FRAME_BYTES = {frameBytes} 字节。\n");
        }
        sb.Append(" */\n");
        sb.Append($"#ifndef {guard}\n");
        sb.Append($"#define {guard}\n\n");
        sb.Append("#include <stdint.h>\n\n");
        sb.Append($"#define {upper}_WIDTH {project.Width}\n");
        sb.Append($"#define {upper}_HEIGHT {project.Height}\n");
        sb.Append($"#define {upper}_FRAME_COUNT {frameCount}\n");
        sb.Append($"#define {upper}_ROW_STRIDE {stride}\n");
        sb.Append($"#define {upper}_FRAME_BYTES {frameBytes}\n");
        sb.Append($"#define {upper}_TOTAL_DURATION_MS {project.TotalDurationMs}\n\n");

        sb.Append("/* 每帧显示时长(毫秒)，按帧顺序 */\n");
        sb.Append($"static const uint16_t {prefix}_frame_durations_ms[{upper}_FRAME_COUNT] = {{\n");
        AppendUInt16Array(sb, project.Frames.Select(f => (ushort)f.DurationMs).ToArray());
        sb.Append("};\n\n");

        if (!useRle)
        {
            for (var i = 0; i < frameCount; i++)
            {
                var packed = FramePacking.Pack(project.Frames[i]);
                sb.Append($"/* 帧 {i}，未压缩位图 {packed.Length} 字节 */\n");
                sb.Append($"static const uint8_t {prefix}_frame_{i}[{upper}_FRAME_BYTES] = {{\n");
                AppendByteArray(sb, packed);
                sb.Append("};\n\n");
            }
            sb.Append("/* 各帧原始位图指针表 */\n");
            sb.Append($"static const uint8_t *const {prefix}_frames[{upper}_FRAME_COUNT] = {{\n");
            for (var i = 0; i < frameCount; i++)
                sb.Append($"    {prefix}_frame_{i}{(i + 1 < frameCount ? "," : "")}\n");
            sb.Append("};\n");
        }
        else
        {
            var compressedFrames = new byte[frameCount][];
            for (var i = 0; i < frameCount; i++)
            {
                var compressed = DotMatrixRle.CompressFrame(project.Frames[i]);
                compressedFrames[i] = compressed;
                sb.Append($"/* 帧 {i}，RLE 压缩后 {compressed.Length} 字节 */\n");
                sb.Append($"static const uint8_t {prefix}_frame_{i}_rle[{compressed.Length}] = {{\n");
                if (compressed.Length > 0)
                    AppendByteArray(sb, compressed);
                sb.Append("};\n\n");
            }
            sb.Append("/* 各帧 RLE 压缩数据指针表 */\n");
            sb.Append($"static const uint8_t *const {prefix}_frames_rle[{upper}_FRAME_COUNT] = {{\n");
            for (var i = 0; i < frameCount; i++)
                sb.Append($"    {prefix}_frame_{i}_rle{(i + 1 < frameCount ? "," : "")}\n");
            sb.Append("};\n\n");
            sb.Append("/* 各帧 RLE 压缩数据字节数 */\n");
            sb.Append($"static const uint16_t {prefix}_frame_rle_sizes[{upper}_FRAME_COUNT] = {{\n");
            AppendUInt16Array(sb, compressedFrames.Select(c => (ushort)c.Length).ToArray());
            sb.Append("};\n");

            if (options.IncludeDecoder)
            {
                sb.Append('\n');
                AppendDecoder(sb, prefix, upper);
            }
        }

        sb.Append('\n');
        sb.Append($"#endif /* {guard} */\n");
        return sb.ToString();
    }

    private static void AppendDecoder(StringBuilder sb, string prefix, string upper)
    {
        sb.Append("/*\n");
        sb.Append(" * 将一帧 RLE 数据解码为行对齐位图（行优先、MSB-first，见文件头说明）。\n");
        sb.Append(" * src/src_len: 压缩数据；dst/dst_len: 输出缓冲区及其容量。\n");
        sb.Append(" * 成功返回解压字节数（等于 dst_len）；数据截断、越界或长度不符时返回 -1。\n");
        sb.Append(" */\n");
        sb.Append($"static inline int {prefix}_rle_decode(const uint8_t *src, uint16_t src_len, uint8_t *dst, uint16_t dst_len)\n");
        sb.Append("{\n");
        sb.Append("    uint16_t si = 0, di = 0;\n");
        sb.Append("    while (si < src_len) {\n");
        sb.Append("        uint8_t c = src[si++];\n");
        sb.Append("        if (c < 0x80u) {\n");
        sb.Append("            uint16_t n = (uint16_t)(c + 1u);\n");
        sb.Append("            if ((uint32_t)si + n > src_len || (uint32_t)di + n > dst_len) return -1;\n");
        sb.Append("            while (n--) dst[di++] = src[si++];\n");
        sb.Append("        } else if (c == 0x80u) {\n");
        sb.Append("            continue;\n");
        sb.Append("        } else {\n");
        sb.Append("            uint16_t n = (uint16_t)(257u - c);\n");
        sb.Append("            if (si >= src_len || (uint32_t)di + n > dst_len) return -1;\n");
        sb.Append("            uint8_t v = src[si++];\n");
        sb.Append("            while (n--) dst[di++] = v;\n");
        sb.Append("        }\n");
        sb.Append("    }\n");
        sb.Append("    return di == dst_len ? (int)di : -1;\n");
        sb.Append("}\n");
        sb.Append($"/* 解码一帧示例: uint8_t buf[{upper}_FRAME_BYTES];\n");
        sb.Append($" *   if ({prefix}_rle_decode({prefix}_frames_rle[i], {prefix}_frame_rle_sizes[i], buf, {upper}_FRAME_BYTES) > 0) {{ ... }} */\n");
    }

    private static void AppendByteArray(StringBuilder sb, ReadOnlySpan<byte> data)
    {
        const int perLine = 16;
        for (var i = 0; i < data.Length; i++)
        {
            if (i % perLine == 0)
                sb.Append("    ");
            sb.Append("0x").Append(data[i].ToString("X2"));
            if (i + 1 < data.Length)
                sb.Append(',');
            if (i % perLine == perLine - 1 || i + 1 == data.Length)
                sb.Append('\n');
            else
                sb.Append(' ');
        }
    }

    private static void AppendUInt16Array(StringBuilder sb, ushort[] values)
    {
        const int perLine = 12;
        for (var i = 0; i < values.Length; i++)
        {
            if (i % perLine == 0)
                sb.Append("    ");
            sb.Append(values[i]);
            if (i + 1 < values.Length)
                sb.Append(',');
            if (i % perLine == perLine - 1 || i + 1 == values.Length)
                sb.Append('\n');
            else
                sb.Append(' ');
        }
    }
}
