namespace TOfont.Core.Firmware;

/// <summary>差异比较选项</summary>
public sealed class FirmwareDiffOptions
{
    /// <summary>某一侧缺失数据（空洞）时用于比较的填充字节，默认 0x00</summary>
    public byte HoleFill { get; init; } = 0x00;

    /// <summary>最多记录的差异地址区间数量（0 表示不记录区间，仅统计）</summary>
    public int MaxRanges { get; init; } = 1000;

    /// <summary>最多记录的十六进制对照行数量（0 表示不记录对照行）</summary>
    public int MaxRows { get; init; } = 256;

    /// <summary>对照行每行字节数</summary>
    public int BytesPerRow { get; init; } = 16;
}

/// <summary>连续差异字节区间 [Address, Address + Length)</summary>
public sealed record FirmwareDiffRange(ulong Address, long Length)
{
    public ulong EndAddress => Address + (ulong)Length;
}

/// <summary>一行差异对照数据（按 BytesPerRow 对齐，空洞用填充字节补齐）</summary>
public sealed record FirmwareDiffRow(ulong Address, byte[] Left, byte[] Right);

/// <summary>镜像差异比较结果</summary>
public sealed class FirmwareDiffResult
{
    /// <summary>差异字节总数</summary>
    public long TotalDifferentBytes { get; init; }

    /// <summary>首个差异字节地址；完全一致时为 null</summary>
    public ulong? FirstDifferenceAddress { get; init; }

    /// <summary>差异地址区间列表（最多 MaxRanges 个）</summary>
    public IReadOnlyList<FirmwareDiffRange> Ranges { get; init; } = [];

    /// <summary>实际差异区间总数</summary>
    public int TotalRangeCount { get; init; }

    public bool RangesTruncated => TotalRangeCount > Ranges.Count;

    /// <summary>十六进制对照行（最多 MaxRows 行）</summary>
    public IReadOnlyList<FirmwareDiffRow> Rows { get; init; } = [];

    public bool RowsTruncated { get; init; }

    /// <summary>比较时空洞使用的填充字节</summary>
    public byte HoleFill { get; init; }

    public bool Identical => TotalDifferentBytes == 0;
}

/// <summary>
/// 按绝对地址比较两个稀疏镜像：段外地址视为空洞（用 HoleFill 参与比较）。
/// </summary>
public static class FirmwareDiff
{
    public static FirmwareDiffResult Compare(FirmwareImage left, FirmwareImage right, FirmwareDiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var opt = options ?? new FirmwareDiffOptions();
        if (opt.MaxRanges < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "差异区间上限不能为负数。");
        if (opt.MaxRows < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "对照行上限不能为负数。");
        if (opt.BytesPerRow is <= 0 or > 256)
            throw new ArgumentOutOfRangeException(nameof(options), "每行字节数必须在 1..256 之间。");

        var boundaries = new List<ulong>((left.SegmentCount + right.SegmentCount) * 2);
        foreach (var segment in left.Segments)
        {
            boundaries.Add(segment.Address);
            boundaries.Add(segment.EndAddress);
        }
        foreach (var segment in right.Segments)
        {
            boundaries.Add(segment.Address);
            boundaries.Add(segment.EndAddress);
        }
        boundaries.Sort();

        long totalDifferent = 0;
        ulong? firstDifference = null;
        var ranges = new List<FirmwareDiffRange>();
        var rangeCount = 0;
        ulong? runStart = null;
        long runLength = 0;
        var rows = new List<FirmwareDiffRow>();
        var rowsTruncated = false;
        ulong? lastRowAddress = null;

        void CloseRun()
        {
            if (!runStart.HasValue) return;
            rangeCount++;
            if (ranges.Count < opt.MaxRanges)
                ranges.Add(new FirmwareDiffRange(runStart.Value, runLength));
            runStart = null;
            runLength = 0;
        }

        for (var i = 0; i + 1 < boundaries.Count; i++)
        {
            var start = boundaries[i];
            var end = boundaries[i + 1];
            if (end <= start) continue;

            var leftSegment = left.FindSegment(start);
            var rightSegment = right.FindSegment(start);
            if (leftSegment == null && rightSegment == null)
            {
                CloseRun();
                continue;
            }

            var length = checked((int)(end - start));
            var leftSpan = leftSegment != null
                ? leftSegment.Data.AsSpan(checked((int)(start - leftSegment.Address)), length)
                : default;
            var rightSpan = rightSegment != null
                ? rightSegment.Data.AsSpan(checked((int)(start - rightSegment.Address)), length)
                : default;

            if (leftSegment != null && rightSegment != null && leftSpan.SequenceEqual(rightSpan))
            {
                CloseRun();
                continue;
            }

            for (var offset = 0; offset < length; offset++)
            {
                var leftByte = leftSegment != null ? leftSpan[offset] : opt.HoleFill;
                var rightByte = rightSegment != null ? rightSpan[offset] : opt.HoleFill;
                if (leftByte == rightByte)
                {
                    CloseRun();
                    continue;
                }

                var address = start + (ulong)offset;
                totalDifferent++;
                firstDifference ??= address;
                if (!runStart.HasValue) runStart = address;
                runLength++;

                var rowAddress = address - (address % (ulong)opt.BytesPerRow);
                if (lastRowAddress != rowAddress)
                {
                    if (rows.Count < opt.MaxRows)
                    {
                        rows.Add(new FirmwareDiffRow(
                            rowAddress,
                            left.ToDenseBytes(rowAddress, opt.BytesPerRow, opt.HoleFill),
                            right.ToDenseBytes(rowAddress, opt.BytesPerRow, opt.HoleFill)));
                        lastRowAddress = rowAddress;
                    }
                    else
                    {
                        rowsTruncated = true;
                    }
                }
            }
        }
        CloseRun();

        return new FirmwareDiffResult
        {
            TotalDifferentBytes = totalDifferent,
            FirstDifferenceAddress = firstDifference,
            Ranges = ranges,
            TotalRangeCount = rangeCount,
            Rows = rows,
            RowsTruncated = rowsTruncated,
            HoleFill = opt.HoleFill
        };
    }
}
