namespace TOfont.Core.Firmware;

/// <summary>地址重叠时的合并策略</summary>
public enum OverlapPolicy
{
    /// <summary>存在重叠时抛出 <see cref="FirmwareOverlapException"/></summary>
    Error,
    /// <summary>后加入的数据覆盖已有数据</summary>
    Overwrite,
    /// <summary>保留已有数据，忽略后加入的重叠部分</summary>
    KeepExisting
}

/// <summary>可合并项：镜像 + 可选偏移量</summary>
public readonly record struct FirmwareMergeItem(FirmwareImage Image, long Offset = 0);

/// <summary>半开地址区间 [Start, EndExclusive)</summary>
public readonly record struct FirmwareRange(ulong Start, ulong EndExclusive)
{
    public ulong Length => EndExclusive > Start ? EndExclusive - Start : 0;
}

/// <summary>镜像统计信息</summary>
public sealed record FirmwareStatistics(
    int SegmentCount,
    ulong MinAddress,
    ulong EndAddress,
    ulong DataBytes,
    ulong SpanBytes,
    ulong HoleBytes,
    int LongestSegment,
    ulong? EntryPoint);

/// <summary>镜像级运算：合并、重定位、裁剪、拆分、统计、填充与补齐。</summary>
public static class FirmwareOperations
{
    /// <summary>合并两个镜像，第二个镜像可带偏移量。</summary>
    public static FirmwareImage Merge(FirmwareImage first, FirmwareImage second, long secondOffset = 0, OverlapPolicy policy = OverlapPolicy.Error)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return Merge(
        [
            new FirmwareMergeItem(first),
            new FirmwareMergeItem(second, secondOffset)
        ], policy);
    }

    /// <summary>按顺序合并多个镜像（各自保持已有地址）。</summary>
    public static FirmwareImage Merge(IEnumerable<FirmwareImage> images, OverlapPolicy policy = OverlapPolicy.Error)
    {
        ArgumentNullException.ThrowIfNull(images);
        return Merge(images.Select(image => new FirmwareMergeItem(image)), policy);
    }

    /// <summary>按顺序合并多个带偏移的镜像。</summary>
    public static FirmwareImage Merge(IEnumerable<FirmwareMergeItem> items, OverlapPolicy policy = OverlapPolicy.Error)
    {
        ArgumentNullException.ThrowIfNull(items);
        var segments = new List<FirmwareSegment>();
        foreach (var item in items)
        {
            if (item.Image == null)
                throw new ArgumentException("合并项包含空镜像。", nameof(items));
            var image = item.Offset == 0 ? item.Image : item.Image.Shift(item.Offset);
            segments.AddRange(image.Segments);
        }
        return FirmwareImage.FromSegments(segments, policy);
    }

    /// <summary>按偏移量重定位镜像（负偏移不得使地址小于 0）。</summary>
    public static FirmwareImage Relocate(FirmwareImage image, long delta)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Shift(delta);
    }

    /// <summary>把镜像按多个区间分别裁剪，返回与区间一一对应的镜像（区间内无数据时返回空镜像）。</summary>
    public static IReadOnlyList<FirmwareImage> SplitIntoRanges(FirmwareImage image, IEnumerable<FirmwareRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(ranges);
        var result = new List<FirmwareImage>();
        foreach (var range in ranges)
        {
            if (range.EndExclusive <= range.Start)
                throw new ArgumentException($"区间 0x{range.Start:X}-0x{range.EndExclusive:X} 无效：结束地址必须大于起始地址。", nameof(ranges));
            result.Add(image.Crop(range.Start, range.EndExclusive));
        }
        return result;
    }

    /// <summary>获取镜像统计信息。</summary>
    public static FirmwareStatistics GetStatistics(FirmwareImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ulong dataBytes = 0;
        var longest = 0;
        foreach (var segment in image.Segments)
        {
            dataBytes += (ulong)segment.Length;
            if (segment.Length > longest) longest = segment.Length;
        }
        return new FirmwareStatistics(
            image.SegmentCount,
            image.MinAddress,
            image.EndAddress,
            dataBytes,
            image.SpanBytes,
            image.HoleBytes,
            longest,
            image.EntryPoint);
    }
}
