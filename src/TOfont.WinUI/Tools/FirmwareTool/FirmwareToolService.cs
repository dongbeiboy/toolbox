using System.Globalization;
using System.Text;
using TOfont.Core.Firmware;

namespace TOfont.WinUI.Tools.FirmwareTool;

public enum FirmwareOperation
{
    Inspect = 0,
    Merge = 1,
    Relocate = 2,
    Crop = 3,
    FillHoles = 4,
    PadToLength = 5,
    Diff = 6,
    SplitRanges = 7
}

/// <summary>已加载到工具中的固件文件（原始字节 + 格式 + 基址/偏移设置）。</summary>
public sealed class FirmwareInputFile
{
    public string Path { get; init; } = "";
    public byte[] Raw { get; init; } = [];
    public FirmwareFormat Format { get; init; }
    public ulong BaseAddress { get; set; }
    public long Offset { get; set; }

    public string FileName => string.IsNullOrEmpty(Path) ? "(未命名)" : System.IO.Path.GetFileName(Path);

    public FirmwareInputFile Clone() => new()
    {
        Path = Path,
        Raw = Raw,
        Format = Format,
        BaseAddress = BaseAddress,
        Offset = Offset
    };

    public string DisplayLine(int index) =>
        $"{index}. [{FirmwareFile.GetFormatName(Format)}] {FileName}  基址 0x{BaseAddress:X}  偏移 {FormatSignedHex(Offset)}";

    public static string FormatSignedHex(long value)
    {
        if (value >= 0) return $"+0x{value:X}";
        var magnitude = value == long.MinValue ? 0x8000_0000_0000_0000UL : (ulong)(-value);
        return $"-0x{magnitude:X}";
    }
}

/// <summary>后台执行镜像操作所需的请求快照（不引用任何 UI 控件）。</summary>
public sealed class FirmwareOperationRequest
{
    public FirmwareOperation Operation { get; init; }
    public IReadOnlyList<FirmwareInputFile> Files { get; init; } = [];
    public int SelectedIndex { get; init; } = -1;
    public OverlapPolicy OverlapPolicy { get; init; } = OverlapPolicy.Error;
    public long Delta { get; init; }
    public ulong RangeStart { get; init; }
    public ulong RangeEnd { get; init; }
    public byte FillByte { get; init; } = 0xFF;
    public ulong TargetLength { get; init; }
    public int DiffLeftIndex { get; init; }
    public int DiffRightIndex { get; init; }
    public byte DiffHoleFill { get; init; }
    public IReadOnlyList<FirmwareRange> Ranges { get; init; } = [];
}

/// <summary>可导出的结果镜像；Name 为不含扩展名的建议文件名。</summary>
public sealed record FirmwareExportTarget(string Name, FirmwareImage Image);

/// <summary>后台操作结果。</summary>
public sealed class FirmwareOperationOutcome
{
    public string ResultText { get; init; } = "";
    public string LogMessage { get; init; } = "";
    public string Notice { get; init; } = "";
    public bool IsWarning { get; init; }
    public string StatusText { get; init; } = "就绪";
    public IReadOnlyList<FirmwareExportTarget> Targets { get; init; } = [];
}

/// <summary>
/// 固件镜像工具的业务逻辑（无 UI 依赖）：解析输入文本、格式转换、镜像运算、差异/摘要/段信息报告。
/// </summary>
public static class FirmwareToolService
{
    private const int ReportMaxDiffRanges = 200;
    private const int ReportMaxDiffRows = 64;
    private const int ReportBytesPerRow = 16;

    // ---------- 输入解析辅助 ----------

    public static bool TryParseAddress(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace("_", "");
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return s.Length > 2 && ulong.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        return ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseSignedOffset(string? text, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace("_", "");
        var negative = false;
        if (s.StartsWith('+'))
            s = s[1..];
        else if (s.StartsWith('-'))
        {
            negative = true;
            s = s[1..];
        }
        if (s.Length == 0) return false;

        ulong magnitude;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (s.Length <= 2 || !ulong.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out magnitude))
                return false;
        }
        else if (!ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out magnitude))
        {
            return false;
        }

        if (!negative)
        {
            if (magnitude > long.MaxValue) return false;
            value = (long)magnitude;
            return true;
        }
        if (magnitude > (ulong)long.MaxValue + 1UL) return false;
        value = magnitude == (ulong)long.MaxValue + 1UL ? long.MinValue : -(long)magnitude;
        return true;
    }

    public static bool TryParseByteValue(string? text, out byte value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace("_", "");
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return s.Length > 2 && byte.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        return byte.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseRangeList(string? text, out IReadOnlyList<FirmwareRange> ranges, out string error)
    {
        ranges = [];
        error = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "请输入至少一个地址区间，例如 0x0000-0x0100。";
            return false;
        }

        var result = new List<FirmwareRange>();
        var tokens = text.Split([',', ';', '，', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in tokens)
        {
            var token = raw.Trim();
            if (token.Length == 0) continue;

            var separatorIndex = token.IndexOf("..", StringComparison.Ordinal);
            var separatorLength = 2;
            if (separatorIndex < 0)
            {
                separatorIndex = token.IndexOf('~');
                separatorLength = 1;
            }
            if (separatorIndex < 0)
            {
                separatorIndex = token.IndexOf('-');
                separatorLength = 1;
            }
            if (separatorIndex <= 0 || separatorIndex + separatorLength >= token.Length)
            {
                error = $"区间“{token}”格式无效，应为 起始-结束，例如 0x0000-0x0100。";
                return false;
            }

            var startText = token[..separatorIndex];
            var endText = token[(separatorIndex + separatorLength)..];
            if (!TryParseAddress(startText, out var start))
            {
                error = $"区间“{token}”的起始地址无效（支持十进制或 0x 十六进制）。";
                return false;
            }
            if (!TryParseAddress(endText, out var end))
            {
                error = $"区间“{token}”的结束地址无效（支持十进制或 0x 十六进制）。";
                return false;
            }
            if (end <= start)
            {
                error = $"区间“{token}”的结束地址必须大于起始地址（结束地址不含）。";
                return false;
            }
            result.Add(new FirmwareRange(start, end));
        }

        if (result.Count == 0)
        {
            error = "未解析到有效区间。";
            return false;
        }
        ranges = result;
        return true;
    }

    public static string PolicyDisplayName(OverlapPolicy policy) => policy switch
    {
        OverlapPolicy.Error => "重叠报错",
        OverlapPolicy.Overwrite => "后加载覆盖",
        OverlapPolicy.KeepExisting => "保留已有",
        _ => policy.ToString()
    };

    // ---------- 镜像装载 ----------

    /// <summary>
    /// 按文件的基址/偏移设置得到实际镜像：
    /// BIN 以基地址作为起始地址；HEX/S19 的非零基地址作为附加偏移；最后叠加地址偏移。
    /// </summary>
    public static FirmwareImage LoadEffectiveImage(FirmwareInputFile file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        cancellationToken.ThrowIfCancellationRequested();

        FirmwareImage image;
        if (file.Format == FirmwareFormat.Binary)
        {
            image = FirmwareImage.FromBytes(file.Raw, file.BaseAddress);
        }
        else
        {
            image = FirmwareFile.Parse(file.Raw, file.Format, 0);
            if (file.BaseAddress != 0)
            {
                if (file.BaseAddress > (ulong)long.MaxValue)
                    throw new InvalidOperationException($"文件 {file.FileName} 的基地址 0x{file.BaseAddress:X} 过大，无法叠加到 {FirmwareFile.GetFormatName(file.Format)}。");
                image = image.Shift((long)file.BaseAddress);
            }
        }

        if (file.Offset != 0)
            image = image.Shift(file.Offset);
        return image;
    }

    // ---------- 操作入口 ----------

    public static FirmwareOperationOutcome Run(FirmwareOperationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return request.Operation switch
        {
            FirmwareOperation.Inspect => Inspect(request, cancellationToken),
            FirmwareOperation.Merge => Merge(request, cancellationToken),
            FirmwareOperation.Relocate => Relocate(request, cancellationToken),
            FirmwareOperation.Crop => Crop(request, cancellationToken),
            FirmwareOperation.FillHoles => FillHoles(request, cancellationToken),
            FirmwareOperation.PadToLength => PadToLength(request, cancellationToken),
            FirmwareOperation.Diff => Diff(request, cancellationToken),
            FirmwareOperation.SplitRanges => SplitRanges(request, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(request), "未知操作。")
        };
    }

    private static (int Index, FirmwareInputFile File) RequireSelected(FirmwareOperationRequest request)
    {
        if (request.Files.Count == 0)
            throw new InvalidOperationException("尚未加载任何文件，请先点击“添加文件...”。");
        if (request.SelectedIndex < 0 || request.SelectedIndex >= request.Files.Count)
            throw new InvalidOperationException("请先在文件列表中选中一个文件。");
        return (request.SelectedIndex, request.Files[request.SelectedIndex]);
    }

    private static FirmwareOperationOutcome Inspect(FirmwareOperationRequest request, CancellationToken ct)
    {
        var (index, file) = RequireSelected(request);
        ct.ThrowIfCancellationRequested();
        var image = LoadEffectiveImage(file, ct);

        var sb = new StringBuilder();
        sb.AppendLine($"=== 解析信息 · 文件 {index + 1}/{request.Files.Count} ===");
        AppendSourceInfo(sb, file);
        sb.AppendLine();
        AppendImageReport(sb, image);

        IReadOnlyList<FirmwareExportTarget> targets = image.IsEmpty
            ? []
            : [new FirmwareExportTarget(BaseName(file), image)];
        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = $"解析 {file.FileName}：{image.SegmentCount} 个段，{image.DataBytes} 字节数据，跨度 {image.SpanBytes} 字节",
            Notice = image.IsEmpty ? "解析完成，但镜像不包含数据" : "解析完成",
            IsWarning = image.IsEmpty,
            StatusText = $"解析完成 | {file.FileName}",
            Targets = targets
        };
    }

    private static FirmwareOperationOutcome Merge(FirmwareOperationRequest request, CancellationToken ct)
    {
        if (request.Files.Count == 0)
            throw new InvalidOperationException("尚未加载任何文件，请先点击“添加文件...”。");

        var images = new List<FirmwareImage>(request.Files.Count);
        var loaded = new List<(FirmwareInputFile File, FirmwareImage Image)>(request.Files.Count);
        foreach (var file in request.Files)
        {
            ct.ThrowIfCancellationRequested();
            var image = LoadEffectiveImage(file, ct);
            images.Add(image);
            loaded.Add((file, image));
        }

        var merged = FirmwareOperations.Merge(images, request.OverlapPolicy);
        var policyName = PolicyDisplayName(request.OverlapPolicy);

        var sb = new StringBuilder();
        sb.AppendLine("=== 合并结果 ===");
        sb.AppendLine($"文件数: {request.Files.Count}    重叠策略: {policyName}");
        for (var i = 0; i < loaded.Count; i++)
        {
            var (file, image) = loaded[i];
            var rangeText = image.IsEmpty ? "空镜像" : $"0x{image.MinAddress:X8} - 0x{image.EndAddress:X8}";
            sb.AppendLine($"  [{i + 1}] {file.FileName} ({FirmwareFile.GetFormatName(file.Format)}, 基址 0x{file.BaseAddress:X}, 偏移 {FirmwareInputFile.FormatSignedHex(file.Offset)}): {image.SegmentCount} 个段, {image.DataBytes} 字节, {rangeText}");
        }
        sb.AppendLine();
        AppendImageReport(sb, merged);

        IReadOnlyList<FirmwareExportTarget> targets = merged.IsEmpty
            ? []
            : [new FirmwareExportTarget(BaseName(request.Files[0]) + "_merged", merged)];
        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = $"合并 {request.Files.Count} 个文件完成（{policyName}）：{merged.SegmentCount} 个段，{merged.DataBytes} 字节数据，空洞 {merged.HoleBytes} 字节",
            Notice = merged.IsEmpty ? "合并完成，但结果为空镜像" : "合并完成",
            IsWarning = merged.IsEmpty,
            StatusText = $"合并完成 | {merged.SegmentCount} 个段",
            Targets = targets
        };
    }

    private static FirmwareOperationOutcome Relocate(FirmwareOperationRequest request, CancellationToken ct)
    {
        var (_, file) = RequireSelected(request);
        ct.ThrowIfCancellationRequested();
        var image = LoadEffectiveImage(file, ct);
        var moved = image.Shift(request.Delta);

        var sb = new StringBuilder();
        sb.AppendLine("=== 偏移 / 重定位 ===");
        AppendSourceInfo(sb, file);
        sb.AppendLine($"偏移量: {FirmwareInputFile.FormatSignedHex(request.Delta)}");
        if (image.IsEmpty)
            sb.AppendLine("原镜像为空。");
        else
            sb.AppendLine($"原地址范围: 0x{image.MinAddress:X8} - 0x{image.EndAddress:X8}（不含）");
        if (!moved.IsEmpty)
            sb.AppendLine($"新地址范围: 0x{moved.MinAddress:X8} - 0x{moved.EndAddress:X8}（不含）");
        sb.AppendLine();
        AppendImageReport(sb, moved);

        IReadOnlyList<FirmwareExportTarget> targets = moved.IsEmpty
            ? []
            : [new FirmwareExportTarget(BaseName(file) + "_reloc", moved)];
        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = $"重定位 {file.FileName}：偏移 {FirmwareInputFile.FormatSignedHex(request.Delta)}，{moved.SegmentCount} 个段，{moved.DataBytes} 字节",
            Notice = moved.IsEmpty ? "重定位完成，但镜像为空" : "重定位完成",
            IsWarning = moved.IsEmpty,
            StatusText = $"重定位完成 | 偏移 {FirmwareInputFile.FormatSignedHex(request.Delta)}",
            Targets = targets
        };
    }

    private static FirmwareOperationOutcome Crop(FirmwareOperationRequest request, CancellationToken ct)
    {
        var (_, file) = RequireSelected(request);
        if (request.RangeEnd <= request.RangeStart)
            throw new InvalidOperationException("结束地址必须大于起始地址（结束地址不含）。");
        ct.ThrowIfCancellationRequested();
        var image = LoadEffectiveImage(file, ct);
        var cropped = image.Crop(request.RangeStart, request.RangeEnd);

        var sb = new StringBuilder();
        sb.AppendLine("=== 范围裁剪 ===");
        AppendSourceInfo(sb, file);
        sb.AppendLine($"裁剪范围: 0x{request.RangeStart:X8} - 0x{request.RangeEnd:X8}（不含，长度 0x{request.RangeEnd - request.RangeStart:X}）");
        sb.AppendLine();
        AppendImageReport(sb, cropped);

        IReadOnlyList<FirmwareExportTarget> targets = cropped.IsEmpty
            ? []
            : [new FirmwareExportTarget($"{BaseName(file)}_0x{request.RangeStart:X8}-0x{request.RangeEnd:X8}", cropped)];
        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = $"裁剪 0x{request.RangeStart:X} - 0x{request.RangeEnd:X}：{cropped.SegmentCount} 个段，{cropped.DataBytes} 字节数据",
            Notice = cropped.IsEmpty ? "裁剪范围内没有数据" : "裁剪完成",
            IsWarning = cropped.IsEmpty,
            StatusText = $"裁剪完成 | {cropped.DataBytes} 字节",
            Targets = targets
        };
    }

    private static FirmwareOperationOutcome FillHoles(FirmwareOperationRequest request, CancellationToken ct)
    {
        var (_, file) = RequireSelected(request);
        ct.ThrowIfCancellationRequested();
        var image = LoadEffectiveImage(file, ct);
        if (image.IsEmpty)
            throw new InvalidOperationException("镜像为空，无法填充空洞。");

        var filled = image.FillHoles(request.FillByte);
        var hadHoles = image.HoleBytes > 0;

        var sb = new StringBuilder();
        sb.AppendLine("=== 填充空洞 ===");
        AppendSourceInfo(sb, file);
        sb.AppendLine($"填充字节: 0x{request.FillByte:X2}    原空洞字节: {image.HoleBytes}");
        sb.AppendLine();
        AppendImageReport(sb, filled);

        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = hadHoles
                ? $"填充空洞完成：{image.HoleBytes} 字节空洞已用 0x{request.FillByte:X2} 填补"
                : "镜像没有空洞，结果与原镜像一致",
            Notice = hadHoles ? "空洞已填充" : "镜像没有空洞，结果与原镜像一致",
            StatusText = $"填充完成 | 数据 {filled.DataBytes} 字节",
            Targets = [new FirmwareExportTarget(BaseName(file) + "_filled", filled)]
        };
    }

    private static FirmwareOperationOutcome PadToLength(FirmwareOperationRequest request, CancellationToken ct)
    {
        var (_, file) = RequireSelected(request);
        if (request.TargetLength == 0)
            throw new InvalidOperationException("目标长度必须大于 0。");
        ct.ThrowIfCancellationRequested();
        var image = LoadEffectiveImage(file, ct);
        if (image.IsEmpty)
            throw new InvalidOperationException("镜像为空，无法补齐长度。");

        var padded = image.PadToLength(request.TargetLength, request.FillByte);

        var sb = new StringBuilder();
        sb.AppendLine("=== 补齐长度 ===");
        AppendSourceInfo(sb, file);
        sb.AppendLine($"原跨度: {image.SpanBytes} 字节 (0x{image.SpanBytes:X})    目标长度: {request.TargetLength} 字节 (0x{request.TargetLength:X})    填充字节: 0x{request.FillByte:X2}");
        sb.AppendLine();
        AppendImageReport(sb, padded);

        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = $"补齐到 {request.TargetLength} 字节（0x{request.TargetLength:X}），填充字节 0x{request.FillByte:X2}",
            Notice = "补齐完成",
            StatusText = $"补齐完成 | 跨度 {padded.SpanBytes} 字节",
            Targets = [new FirmwareExportTarget(BaseName(file) + "_padded", padded)]
        };
    }

    private static FirmwareOperationOutcome Diff(FirmwareOperationRequest request, CancellationToken ct)
    {
        if (request.Files.Count < 2)
            throw new InvalidOperationException("差异比较需要至少加载两个文件。");
        if (request.DiffLeftIndex < 0 || request.DiffLeftIndex >= request.Files.Count ||
            request.DiffRightIndex < 0 || request.DiffRightIndex >= request.Files.Count)
            throw new InvalidOperationException("请选择有效的文件 A 和文件 B。");

        ct.ThrowIfCancellationRequested();
        var leftFile = request.Files[request.DiffLeftIndex];
        var rightFile = request.Files[request.DiffRightIndex];
        var left = LoadEffectiveImage(leftFile, ct);
        ct.ThrowIfCancellationRequested();
        var right = LoadEffectiveImage(rightFile, ct);
        ct.ThrowIfCancellationRequested();

        var options = new FirmwareDiffOptions
        {
            HoleFill = request.DiffHoleFill,
            MaxRanges = ReportMaxDiffRanges,
            MaxRows = ReportMaxDiffRows,
            BytesPerRow = ReportBytesPerRow
        };
        var result = FirmwareDiff.Compare(left, right, options);

        var sb = new StringBuilder();
        sb.AppendLine("=== 差异比较（按绝对地址） ===");
        AppendImageBrief(sb, "文件 A", request.DiffLeftIndex, leftFile, left);
        AppendImageBrief(sb, "文件 B", request.DiffRightIndex, rightFile, right);
        sb.AppendLine($"空洞填充字节: 0x{result.HoleFill:X2}");
        sb.AppendLine();
        sb.AppendLine(result.Identical ? "结论: 完全一致" : "结论: 存在差异");
        sb.AppendLine($"差异字节数: {result.TotalDifferentBytes}");
        sb.AppendLine($"差异区间数: {result.TotalRangeCount}" + (result.RangesTruncated ? $"（仅显示前 {result.Ranges.Count} 个）" : ""));
        sb.AppendLine($"首个差异地址: {(result.FirstDifferenceAddress.HasValue ? $"0x{result.FirstDifferenceAddress.Value:X8}" : "无")}");

        if (!result.Identical)
        {
            sb.AppendLine();
            sb.AppendLine("--- 差异地址区间 ---");
            if (result.Ranges.Count == 0)
                sb.AppendLine("（未记录区间）");
            for (var i = 0; i < result.Ranges.Count; i++)
            {
                var range = result.Ranges[i];
                sb.AppendLine($"[{i + 1}] 0x{range.Address:X8} - 0x{range.EndAddress:X8}  长度 {range.Length} (0x{range.Length:X})");
            }
            if (result.RangesTruncated)
                sb.AppendLine($"... 其余 {result.TotalRangeCount - result.Ranges.Count} 个区间已省略（上限 {ReportMaxDiffRanges} 个）");

            sb.AppendLine();
            sb.AppendLine($"--- 十六进制对照（每行 {ReportBytesPerRow} 字节，A=左侧 B=右侧，^^ 标记差异字节） ---");
            if (result.Rows.Count == 0)
                sb.AppendLine("（未记录对照行）");
            foreach (var row in result.Rows)
            {
                var prefix = $"0x{row.Address:X8}  ";
                var indent = new string(' ', prefix.Length);
                sb.Append(prefix).Append("A: ");
                foreach (var b in row.Left) sb.Append(b.ToString("X2")).Append(' ');
                sb.AppendLine();
                sb.Append(indent).Append("B: ");
                foreach (var b in row.Right) sb.Append(b.ToString("X2")).Append(' ');
                sb.AppendLine();
                sb.Append(indent).Append("   ");
                var count = Math.Min(row.Left.Length, row.Right.Length);
                for (var i = 0; i < count; i++)
                    sb.Append(row.Left[i] != row.Right[i] ? "^^ " : "   ");
                sb.AppendLine();
            }
            if (result.RowsTruncated)
                sb.AppendLine($"... 其余差异行已省略（最多显示 {ReportMaxDiffRows} 行）");
        }

        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = result.Identical
                ? $"差异比较：{leftFile.FileName} 与 {rightFile.FileName} 完全一致"
                : $"差异比较：{result.TotalDifferentBytes} 个差异字节，{result.TotalRangeCount} 个区间，首个差异地址 0x{result.FirstDifferenceAddress:X}",
            Notice = result.Identical ? "两个镜像完全一致" : $"发现 {result.TotalDifferentBytes} 个差异字节",
            IsWarning = !result.Identical,
            StatusText = result.Identical ? "比较完成 | 完全一致" : $"比较完成 | 差异 {result.TotalDifferentBytes} 字节",
            Targets = []
        };
    }

    private static FirmwareOperationOutcome SplitRanges(FirmwareOperationRequest request, CancellationToken ct)
    {
        var (_, file) = RequireSelected(request);
        if (request.Ranges.Count == 0)
            throw new InvalidOperationException("请至少填写一个有效的地址区间，例如 0x0000-0x0100, 0x0200-0x0300。");
        ct.ThrowIfCancellationRequested();
        var image = LoadEffectiveImage(file, ct);
        var parts = FirmwareOperations.SplitIntoRanges(image, request.Ranges);

        var sb = new StringBuilder();
        sb.AppendLine("=== 按区间拆分 ===");
        AppendSourceInfo(sb, file);
        sb.AppendLine($"区间数量: {request.Ranges.Count}");
        sb.AppendLine();

        var targets = new List<FirmwareExportTarget>();
        for (var i = 0; i < parts.Count; i++)
        {
            var range = request.Ranges[i];
            var part = parts[i];
            sb.AppendLine($"--- 区间 [{i + 1}] 0x{range.Start:X8} - 0x{range.EndExclusive:X8}（长度 {range.Length} 字节 / 0x{range.Length:X}） ---");
            if (part.IsEmpty)
            {
                sb.AppendLine("  （该区间内没有数据）");
            }
            else
            {
                AppendImageReport(sb, part, includeDigest: false);
                targets.Add(new FirmwareExportTarget(
                    $"{BaseName(file)}_0x{range.Start:X8}-0x{range.EndExclusive:X8}", part));
            }
            sb.AppendLine();
        }

        return new FirmwareOperationOutcome
        {
            ResultText = sb.ToString().TrimEnd(),
            LogMessage = $"拆分 {parts.Count} 个区间：{targets.Count} 个非空结果",
            Notice = targets.Count == 0
                ? "所有区间内均无数据"
                : $"已生成 {targets.Count} 个区间镜像，导出时可选择文件夹一次保存多个文件",
            IsWarning = targets.Count == 0,
            StatusText = $"拆分完成 | {targets.Count} 个结果",
            Targets = targets
        };
    }

    // ---------- 报告格式化 ----------

    public static void AppendImageReport(StringBuilder sb, FirmwareImage image, string? title = null, bool includeDigest = true)
    {
        if (!string.IsNullOrEmpty(title))
            sb.AppendLine(title);
        if (image.IsEmpty)
        {
            sb.AppendLine("镜像为空（0 个段，0 字节数据）。");
            return;
        }

        var stats = FirmwareOperations.GetStatistics(image);
        sb.AppendLine($"段数: {stats.SegmentCount}");
        sb.AppendLine($"最小地址: 0x{stats.MinAddress:X8}    结束地址(不含): 0x{stats.EndAddress:X8}");
        sb.AppendLine($"数据字节: {stats.DataBytes} (0x{stats.DataBytes:X})    覆盖跨度: {stats.SpanBytes} (0x{stats.SpanBytes:X})    空洞字节: {stats.HoleBytes} (0x{stats.HoleBytes:X})");
        if (stats.EntryPoint is { } entry)
            sb.AppendLine($"入口地址: 0x{entry:X8}");
        sb.AppendLine($"段信息（最长段 {stats.LongestSegment} 字节）:");
        for (var i = 0; i < image.Segments.Count; i++)
        {
            var segment = image.Segments[i];
            var previewLength = Math.Min(segment.Length, 16);
            var preview = string.Join(" ", segment.Data.Take(previewLength).Select(b => b.ToString("X2")));
            var suffix = segment.Length > previewLength ? " ..." : "";
            sb.AppendLine($"  [{i}] 0x{segment.Address:X8} - 0x{segment.EndAddress:X8}  长度 {segment.Length} (0x{segment.Length:X})  首字节: {preview}{suffix}");
        }
        if (stats.HoleBytes > 0)
            sb.AppendLine($"提示: 存在 {stats.HoleBytes} 字节空洞，导出 BIN 时将用填充字节补齐。");
        if (!includeDigest) return;

        try
        {
            var dense = image.ToDenseBytes(0x00);
            sb.AppendLine($"SHA-256 (空洞按 0x00): {FirmwareDigest.ComputeSha256(dense)}");
            sb.AppendLine($"CRC32   (空洞按 0x00): {FirmwareDigest.FormatCrc32(FirmwareDigest.ComputeCrc32(dense))}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or OverflowException or OutOfMemoryException)
        {
            sb.AppendLine($"SHA-256 / CRC32: 跳过（{ex.Message}）");
        }
    }

    private static void AppendSourceInfo(StringBuilder sb, FirmwareInputFile file)
    {
        sb.AppendLine($"文件: {file.FileName}");
        sb.AppendLine($"格式: {FirmwareFile.GetFormatName(file.Format)}    原始大小: {file.Raw.Length} 字节");
        sb.AppendLine($"基地址: 0x{file.BaseAddress:X}    偏移: {FirmwareInputFile.FormatSignedHex(file.Offset)}");
    }

    private static void AppendImageBrief(StringBuilder sb, string label, int index, FirmwareInputFile file, FirmwareImage image)
    {
        sb.AppendLine($"{label}: [{index + 1}] {file.FileName} ({FirmwareFile.GetFormatName(file.Format)}, 基址 0x{file.BaseAddress:X}, 偏移 {FirmwareInputFile.FormatSignedHex(file.Offset)})");
        if (image.IsEmpty)
            sb.AppendLine("  空镜像");
        else
            sb.AppendLine($"  {image.SegmentCount} 个段，{image.DataBytes} 字节数据，地址范围 0x{image.MinAddress:X8} - 0x{image.EndAddress:X8}");
    }

    private static string BaseName(FirmwareInputFile file)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file.FileName);
        if (string.IsNullOrWhiteSpace(name)) return "firmware";
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        var result = sb.ToString().Trim();
        return result.Length == 0 ? "firmware" : result;
    }
}
