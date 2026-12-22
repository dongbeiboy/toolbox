namespace TOfont.Core.Firmware;

/// <summary>
/// 稀疏固件镜像：由若干有序、互不重叠、互不相邻的连续地址段组成。
/// 空洞（段之间的地址缺口）会被保留，不会在内存中展开。
/// </summary>
public sealed class FirmwareImage
{
    /// <summary>展开连续数据时允许的最大字节数（512 MiB），防止超大跨度耗尽内存。</summary>
    public const long MaxDenseBytes = 512L * 1024 * 1024;

    private readonly FirmwareSegment[] _segments;
    private readonly ulong _dataBytes;

    /// <summary>空镜像（0 个段，0 字节数据）</summary>
    public static FirmwareImage Empty { get; } = new([], null);

    /// <summary>按地址升序排列的连续数据段</summary>
    public IReadOnlyList<FirmwareSegment> Segments => _segments;

    /// <summary>可选入口/起始执行地址（Intel HEX 03/05 或 S-record S7/S8/S9 记录）</summary>
    public ulong? EntryPoint { get; }

    public bool IsEmpty => _segments.Length == 0;
    public int SegmentCount => _segments.Length;

    /// <summary>最小数据地址；空镜像为 0</summary>
    public ulong MinAddress => IsEmpty ? 0 : _segments[0].Address;

    /// <summary>结束地址（不含）；空镜像为 0</summary>
    public ulong EndAddress => IsEmpty ? 0 : _segments[^1].EndAddress;

    /// <summary>最后一个数据字节的地址；空镜像为 0</summary>
    public ulong LastAddress => IsEmpty ? 0 : EndAddress - 1;

    /// <summary>所有段的数据字节总数</summary>
    public ulong DataBytes => _dataBytes;

    /// <summary>从最小地址到结束地址的总跨度（含空洞）</summary>
    public ulong SpanBytes => IsEmpty ? 0 : EndAddress - MinAddress;

    /// <summary>空洞字节数 = 跨度 - 数据字节数</summary>
    public ulong HoleBytes => SpanBytes - _dataBytes;

    private FirmwareImage(FirmwareSegment[] segments, ulong? entryPoint)
    {
        _segments = segments;
        EntryPoint = entryPoint;
        ulong total = 0;
        foreach (var segment in segments) total += (ulong)segment.Length;
        _dataBytes = total;
    }

    /// <summary>由一段连续数据构造镜像。</summary>
    public static FirmwareImage FromBytes(byte[] data, ulong baseAddress = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0) return Empty;
        return new FirmwareImage([FirmwareSegment.Owned(baseAddress, (byte[])data.Clone())], null);
    }

    /// <summary>由若干段构造镜像，重叠时抛出 <see cref="FirmwareOverlapException"/>；相邻段自动合并。</summary>
    public static FirmwareImage FromSegments(IEnumerable<FirmwareSegment> segments, ulong? entryPoint = null)
        => FromSegments(segments, OverlapPolicy.Error, entryPoint);

    /// <summary>由若干段按指定重叠策略构造镜像；相邻段自动合并。</summary>
    public static FirmwareImage FromSegments(IEnumerable<FirmwareSegment> segments, OverlapPolicy policy, ulong? entryPoint = null)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var normalized = FirmwareNormalizer.Normalize(segments, policy);
        return normalized.Length == 0 && entryPoint == null ? Empty : new FirmwareImage(normalized, entryPoint);
    }

    /// <summary>返回带指定入口地址的副本。</summary>
    public FirmwareImage WithEntryPoint(ulong? entryPoint) => new(_segments, entryPoint);

    /// <summary>查找覆盖指定地址的段；无数据时返回 null。</summary>
    public FirmwareSegment? FindSegment(ulong address)
    {
        int lo = 0, hi = _segments.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var segment = _segments[mid];
            if (address < segment.Address)
                hi = mid - 1;
            else if (address >= segment.EndAddress)
                lo = mid + 1;
            else
                return segment;
        }
        return null;
    }

    /// <summary>读取指定地址的字节；该地址位于空洞时返回 null。</summary>
    public byte? TryGetByte(ulong address)
    {
        var segment = FindSegment(address);
        return segment == null ? null : segment.Data[checked((int)(address - segment.Address))];
    }

    /// <summary>读取指定地址的字节；该地址位于空洞时返回 <paramref name="fill"/>。</summary>
    public byte GetByte(ulong address, byte fill = 0x00) => TryGetByte(address) ?? fill;

    /// <summary>
    /// 按偏移量重定位整个镜像（含入口地址）。
    /// 负偏移不得使任何地址小于 0。
    /// </summary>
    public FirmwareImage Shift(long delta)
    {
        if (delta == 0) return this;
        if (IsEmpty && EntryPoint == null) return this;

        var shifted = new FirmwareSegment[_segments.Length];
        for (var i = 0; i < _segments.Length; i++)
        {
            var segment = _segments[i];
            var address = ShiftAddress(segment.Address, delta);
            shifted[i] = FirmwareSegment.Owned(address, segment.Data);
        }
        ulong? entry = EntryPoint.HasValue ? ShiftAddress(EntryPoint.Value, delta) : null;
        return new FirmwareImage(shifted, entry);
    }

    private static ulong ShiftAddress(ulong address, long delta)
    {
        if (delta >= 0)
        {
            var d = (ulong)delta;
            if (address > ulong.MaxValue - d)
                throw new OverflowException($"地址 0x{address:X} 偏移 0x{d:X} 后溢出。");
            return address + d;
        }

        var magnitude = (ulong)(-(delta + 1)) + 1UL;
        if (address < magnitude)
            throw new ArgumentOutOfRangeException(nameof(delta), $"偏移 {delta} 会使地址 0x{address:X} 变为负数。");
        return address - magnitude;
    }

    /// <summary>读取 [start, endExclusive) 内与数据相交的部分，生成新镜像；保留空洞。</summary>
    public FirmwareImage Crop(ulong start, ulong endExclusive)
    {
        if (endExclusive <= start)
            throw new ArgumentException("范围结束地址必须大于起始地址。", nameof(endExclusive));
        if (IsEmpty) return Empty;

        var pieces = new List<FirmwareSegment>();
        foreach (var segment in _segments)
        {
            if (segment.EndAddress <= start) continue;
            if (segment.Address >= endExclusive) break;
            var s = Math.Max(segment.Address, start);
            var e = Math.Min(segment.EndAddress, endExclusive);
            if (e <= s) continue;
            var length = checked((int)(e - s));
            var buffer = new byte[length];
            Buffer.BlockCopy(segment.Data, checked((int)(s - segment.Address)), buffer, 0, length);
            pieces.Add(FirmwareSegment.Owned(s, buffer));
        }
        if (pieces.Count == 0) return Empty;
        ulong? entry = EntryPoint is { } ep && ep >= start && ep < endExclusive ? ep : null;
        // 原段已经有序且互不相邻，裁剪后仍保持该性质。
        return new FirmwareImage([.. pieces], entry);
    }

    /// <summary>用指定字节填补段之间的空洞，合并为单个连续段。</summary>
    public FirmwareImage FillHoles(byte fill)
    {
        if (IsEmpty || _segments.Length == 1) return this;
        EnsureDenseSize(SpanBytes);
        var buffer = new byte[checked((int)SpanBytes)];
        Array.Fill(buffer, fill);
        var start = MinAddress;
        foreach (var segment in _segments)
        {
            Buffer.BlockCopy(segment.Data, 0, buffer, checked((int)(segment.Address - start)), segment.Length);
        }
        return new FirmwareImage([FirmwareSegment.Owned(start, buffer)], EntryPoint);
    }

    /// <summary>从最小地址起补齐为指定长度（总跨度）的连续镜像，空洞与新增区域用 <paramref name="fill"/> 填充。</summary>
    public FirmwareImage PadToLength(ulong length, byte fill)
    {
        if (IsEmpty)
            throw new InvalidOperationException("空镜像无法补齐长度。");
        if (length == 0)
            throw new ArgumentException("目标长度必须大于 0。", nameof(length));
        if (length < SpanBytes)
            throw new ArgumentException($"目标长度 0x{length:X} 小于当前跨度 0x{SpanBytes:X}。", nameof(length));
        EnsureDenseSize(length);
        var buffer = new byte[checked((int)length)];
        Array.Fill(buffer, fill);
        var start = MinAddress;
        foreach (var segment in _segments)
        {
            Buffer.BlockCopy(segment.Data, 0, buffer, checked((int)(segment.Address - start)), segment.Length);
        }
        return new FirmwareImage([FirmwareSegment.Owned(start, buffer)], EntryPoint);
    }

    /// <summary>从最小地址起补齐到指定结束地址（不含），等价于按目标跨度补齐。</summary>
    public FirmwareImage PadToEndAddress(ulong endExclusive, byte fill)
    {
        if (IsEmpty)
            throw new InvalidOperationException("空镜像无法补齐地址。");
        if (endExclusive <= MinAddress)
            throw new ArgumentException($"结束地址 0x{endExclusive:X} 必须大于镜像最小地址 0x{MinAddress:X}。", nameof(endExclusive));
        return PadToLength(endExclusive - MinAddress, fill);
    }

    /// <summary>把稀疏镜像展开为连续字节数组（从最小地址开始，空洞用 <paramref name="fill"/> 填充）。</summary>
    public byte[] ToDenseBytes(byte fill = 0x00)
    {
        if (IsEmpty) return [];
        EnsureDenseSize(SpanBytes);
        var buffer = new byte[checked((int)SpanBytes)];
        Array.Fill(buffer, fill);
        var start = MinAddress;
        foreach (var segment in _segments)
        {
            Buffer.BlockCopy(segment.Data, 0, buffer, checked((int)(segment.Address - start)), segment.Length);
        }
        return buffer;
    }

    /// <summary>读取指定地址范围 [startAddress, startAddress + length) 的连续字节，空洞用 <paramref name="fill"/> 填充。</summary>
    public byte[] ToDenseBytes(ulong startAddress, int length, byte fill = 0x00)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        var buffer = new byte[length];
        Array.Fill(buffer, fill);
        if (length == 0 || IsEmpty) return buffer;
        UInt128 start = startAddress;
        UInt128 end = start + (ulong)length;
        if (end > (UInt128)ulong.MaxValue + 1)
            throw new ArgumentOutOfRangeException(nameof(startAddress), "地址范围溢出。");
        foreach (var segment in _segments)
        {
            UInt128 segmentStart = segment.Address;
            UInt128 segmentEnd = segment.EndAddress;
            if (segmentEnd <= start) continue;
            if (segmentStart >= end) break;
            var s = segmentStart > start ? segmentStart : start;
            var e = segmentEnd < end ? segmentEnd : end;
            var sourceOffset = checked((int)(s - segmentStart));
            var destOffset = checked((int)(s - start));
            var count = checked((int)(e - s));
            Buffer.BlockCopy(segment.Data, sourceOffset, buffer, destOffset, count);
        }
        return buffer;
    }

    private static void EnsureDenseSize(ulong span)
    {
        if (span > (ulong)MaxDenseBytes)
            throw new InvalidOperationException(
                $"镜像跨度 {span} 字节过大，无法展开为连续数据（上限 {MaxDenseBytes} 字节）。");
    }
}

/// <summary>段规范化：排序、重叠处理、相邻合并。</summary>
internal static class FirmwareNormalizer
{
    public static FirmwareSegment[] Normalize(IEnumerable<FirmwareSegment> segments, OverlapPolicy policy)
    {
        var input = segments.ToArray();
        if (input.Length == 0) return [];
        if (input.Any(s => s == null))
            throw new ArgumentException("段列表包含 null。", nameof(segments));

        return policy == OverlapPolicy.Error
            ? NormalizeStrict(input)
            : NormalizeWithPolicy(input, policy);
    }

    private static FirmwareSegment[] NormalizeStrict(FirmwareSegment[] input)
    {
        var sorted = input.OrderBy(s => s.Address).ThenBy(s => s.EndAddress).ToArray();
        for (var i = 1; i < sorted.Length; i++)
        {
            var prev = sorted[i - 1];
            var cur = sorted[i];
            if (cur.Address < prev.EndAddress)
            {
                var overlapEnd = Math.Min(prev.EndAddress, cur.EndAddress);
                throw new FirmwareOverlapException(cur.Address, overlapEnd - cur.Address);
            }
        }

        var builder = new RunBuilder();
        foreach (var segment in sorted)
            builder.AddPiece(segment.Address, segment.Data, 0, segment.Length);
        return builder.Finish();
    }

    private static FirmwareSegment[] NormalizeWithPolicy(FirmwareSegment[] input, OverlapPolicy policy)
    {
        var events = new List<(ulong Coord, int Kind, int Index)>(input.Length * 2);
        for (var i = 0; i < input.Length; i++)
        {
            events.Add((input[i].Address, 1, i));      // 开始
            events.Add((input[i].EndAddress, 0, i));   // 结束
        }
        events.Sort(static (a, b) =>
        {
            var c = a.Coord.CompareTo(b.Coord);
            return c != 0 ? c : a.Kind.CompareTo(b.Kind);
        });

        var active = new SortedSet<int>();
        var builder = new RunBuilder();
        var cursor = 0;
        while (cursor < events.Count)
        {
            var coord = events[cursor].Coord;
            var next = cursor;
            while (next < events.Count && events[next].Coord == coord)
            {
                if (events[next].Kind == 0) active.Remove(events[next].Index);
                else active.Add(events[next].Index);
                next++;
            }
            if (next >= events.Count) break;
            var nextCoord = events[next].Coord;
            if (active.Count == 0 || nextCoord <= coord)
            {
                cursor = next;
                continue;
            }

            var winnerIndex = policy == OverlapPolicy.Overwrite ? active.Max : active.Min;
            var source = input[winnerIndex];
            var sourceOffset = checked((int)(coord - source.Address));
            var length = checked((int)(nextCoord - coord));
            builder.AddPiece(coord, source.Data, sourceOffset, length);
            cursor = next;
        }
        return builder.Finish();
    }

    /// <summary>把相邻片段合并为一个段：先收集片段，连续的一批只分配一次内存。</summary>
    private sealed class RunBuilder
    {
        private readonly List<FirmwareSegment> _output = [];
        private readonly List<(byte[] Data, int Offset, int Length)> _pieces = [];
        private ulong _runStart;
        private long _runLength;

        public void AddPiece(ulong address, byte[] data, int offset, int length)
        {
            if (length <= 0) return;
            var contiguous = _pieces.Count > 0 && _runStart + (ulong)_runLength == address;
            var fits = _runLength + length <= int.MaxValue;
            if (!contiguous || !fits)
                Flush();
            if (_pieces.Count == 0)
            {
                _runStart = address;
                _runLength = 0;
            }
            _pieces.Add((data, offset, length));
            _runLength += length;
        }

        private void Flush()
        {
            if (_pieces.Count == 0) return;
            var buffer = new byte[checked((int)_runLength)];
            var position = 0;
            foreach (var piece in _pieces)
            {
                Buffer.BlockCopy(piece.Data, piece.Offset, buffer, position, piece.Length);
                position += piece.Length;
            }
            _output.Add(FirmwareSegment.Owned(_runStart, buffer));
            _pieces.Clear();
            _runLength = 0;
        }

        public FirmwareSegment[] Finish()
        {
            Flush();
            return [.. _output];
        }
    }
}
