using System.Globalization;
using System.Text;

namespace TOfont.Core.Serial;

/// <summary>单个通道的快照数据（按时间顺序）。</summary>
public sealed class TelemetrySeriesChannel
{
    public TelemetrySeriesChannel(string name, IReadOnlyList<TelemetrySample> points)
    {
        Name = name;
        Points = points;
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        foreach (var p in points)
        {
            if (!double.IsFinite(p.Value)) continue;
            if (p.Value < min) min = p.Value;
            if (p.Value > max) max = p.Value;
        }
        Min = double.IsFinite(min) ? min : 0;
        Max = double.IsFinite(max) ? max : 0;
    }

    public string Name { get; }
    public IReadOnlyList<TelemetrySample> Points { get; }
    public double Min { get; }
    public double Max { get; }
    public int Count => Points.Count;
    public double LastValue => Points.Count > 0 ? Points[^1].Value : double.NaN;
}

/// <summary>某一时刻的遥测快照（通道顺序固定，便于配色）。</summary>
public sealed class TelemetrySeriesSnapshot
{
    public TelemetrySeriesSnapshot(IReadOnlyList<TelemetrySeriesChannel> channels)
    {
        Channels = channels;
        var total = 0;
        DateTimeOffset? first = null;
        DateTimeOffset? last = null;
        foreach (var channel in channels)
        {
            total += channel.Points.Count;
            foreach (var point in channel.Points)
            {
                if (!first.HasValue || point.Timestamp < first.Value) first = point.Timestamp;
                if (!last.HasValue || point.Timestamp > last.Value) last = point.Timestamp;
            }
        }
        TotalPoints = total;
        FirstTimestamp = first;
        LastTimestamp = last;
    }

    public IReadOnlyList<TelemetrySeriesChannel> Channels { get; }
    public int TotalPoints { get; }
    public DateTimeOffset? FirstTimestamp { get; }
    public DateTimeOffset? LastTimestamp { get; }
}

/// <summary>
/// 有界多通道时序缓冲：每个通道限制最大点数，并可选按时间窗口淘汰旧点。
/// 线程安全。支持导出长表 CSV（time_ms,channel,value）。
/// </summary>
public sealed class TelemetrySeriesBuffer
{
    public const int DefaultMaxPointsPerChannel = 2000;

    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<TelemetrySample>> _data = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private int _maxPointsPerChannel;
    private TimeSpan _timeWindow;
    private DateTimeOffset? _latestTimestamp;
    private int _totalPoints;

    public TelemetrySeriesBuffer(int maxPointsPerChannel = DefaultMaxPointsPerChannel, TimeSpan? timeWindow = null)
    {
        if (maxPointsPerChannel < 1 || maxPointsPerChannel > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(maxPointsPerChannel));
        _maxPointsPerChannel = maxPointsPerChannel;
        _timeWindow = timeWindow ?? TimeSpan.Zero;
        if (_timeWindow < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeWindow));
    }

    /// <summary>每个通道最多保留的点数；调小时立即裁剪。</summary>
    public int MaxPointsPerChannel
    {
        get { lock (_gate) return _maxPointsPerChannel; }
        set
        {
            if (value < 1 || value > 1_000_000) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate)
            {
                _maxPointsPerChannel = value;
                TrimAllLocked();
            }
        }
    }

    /// <summary>时间窗口；TimeSpan.Zero 表示不限（仅受最大点数限制）。</summary>
    public TimeSpan TimeWindow
    {
        get { lock (_gate) return _timeWindow; }
        set
        {
            if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate)
            {
                _timeWindow = value;
                TrimAllLocked();
            }
        }
    }

    public int ChannelCount
    {
        get { lock (_gate) return _data.Count; }
    }

    public int TotalPoints
    {
        get { lock (_gate) return _totalPoints; }
    }

    public IReadOnlyList<string> Channels
    {
        get { lock (_gate) return _order.ToArray(); }
    }

    public void Add(TelemetrySample sample) => AddRange([sample]);

    public void AddRange(IEnumerable<TelemetrySample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        lock (_gate)
        {
            var changed = false;
            foreach (var sample in samples)
            {
                if (string.IsNullOrWhiteSpace(sample.Channel) || !double.IsFinite(sample.Value))
                    continue;
                if (!_data.TryGetValue(sample.Channel, out var queue))
                {
                    queue = new Queue<TelemetrySample>();
                    _data[sample.Channel] = queue;
                    _order.Add(sample.Channel);
                }
                queue.Enqueue(sample);
                if (!_latestTimestamp.HasValue || sample.Timestamp > _latestTimestamp.Value)
                    _latestTimestamp = sample.Timestamp;
                changed = true;
            }
            if (changed) TrimAllLocked();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _data.Clear();
            _order.Clear();
            _latestTimestamp = null;
            _totalPoints = 0;
        }
    }

    public TelemetrySeriesSnapshot Snapshot()
    {
        lock (_gate)
        {
            var channels = new List<TelemetrySeriesChannel>(_order.Count);
            foreach (var name in _order)
                channels.Add(new TelemetrySeriesChannel(name, _data[name].ToArray()));
            return new TelemetrySeriesSnapshot(channels);
        }
    }

    /// <summary>导出 CSV 长表：time_ms（相对最早样本）,channel,value。</summary>
    public string ExportCsv()
    {
        var snapshot = Snapshot();
        var sb = new StringBuilder();
        sb.Append("time_ms,channel,value\n");
        var start = snapshot.FirstTimestamp;
        if (!start.HasValue) return sb.ToString();

        var rows = new List<(DateTimeOffset Timestamp, string Channel, int Sequence, double Value)>();
        var sequence = 0;
        foreach (var channel in snapshot.Channels)
        {
            foreach (var point in channel.Points)
                rows.Add((point.Timestamp, channel.Name, sequence++, point.Value));
        }
        rows.Sort((a, b) =>
        {
            var cmp = a.Timestamp.CompareTo(b.Timestamp);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(a.Channel, b.Channel);
            return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
        });

        foreach (var row in rows)
        {
            var ms = (row.Timestamp - start.Value).TotalMilliseconds;
            sb.Append(ms.ToString("F3", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsv(row.Channel));
            sb.Append(',');
            sb.Append(row.Value.ToString("R", CultureInfo.InvariantCulture));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\n', '\r']) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private void TrimAllLocked()
    {
        var cutoff = _timeWindow > TimeSpan.Zero && _latestTimestamp.HasValue
            ? _latestTimestamp.Value - _timeWindow
            : (DateTimeOffset?)null;

        var total = 0;
        foreach (var queue in _data.Values)
        {
            if (cutoff.HasValue)
            {
                while (queue.Count > 0 && queue.Peek().Timestamp < cutoff.Value)
                    queue.Dequeue();
            }
            while (queue.Count > _maxPointsPerChannel)
                queue.Dequeue();
            total += queue.Count;
        }
        _totalPoints = total;
    }
}
