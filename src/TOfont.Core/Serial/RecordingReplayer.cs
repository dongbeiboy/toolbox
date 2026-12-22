namespace TOfont.Core.Serial;

/// <summary>
/// 录制回放时间线控制器：按录制时间戳顺序推进，支持调速、暂停与单步。
/// 不直接操作 UI/串口，由调用方把返回的数据块渲染到接收区或写入发送通道。
/// </summary>
public sealed class RecordingReplayer
{
    private readonly List<SerialRecordChunk> _chunks;
    private double _speed = 1.0;

    public RecordingReplayer(IEnumerable<SerialRecordChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        // OrderBy 是稳定排序，同一时间戳保持原始顺序
        _chunks = chunks.OrderBy(c => c.TimeMs).ToList();
    }

    public IReadOnlyList<SerialRecordChunk> Chunks => _chunks;

    public double DurationMs => _chunks.Count == 0 ? 0 : Math.Max(0, _chunks[^1].TimeMs);

    /// <summary>回放速度倍率（0.05x ~ 100x）。</summary>
    public double Speed
    {
        get => _speed;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "回放速度必须为正数");
            _speed = Math.Clamp(value, 0.05, 100.0);
        }
    }

    /// <summary>当前回放位置（毫秒，相对录制起点）。</summary>
    public double PositionMs { get; private set; }

    public int NextIndex { get; private set; }

    public bool IsPaused { get; set; }

    public bool IsFinished => NextIndex >= _chunks.Count;

    public double Progress => DurationMs <= 0
        ? (IsFinished ? 1 : 0)
        : Math.Clamp(PositionMs / DurationMs, 0, 1);

    public void Reset()
    {
        PositionMs = 0;
        NextIndex = 0;
        IsPaused = false;
    }

    /// <summary>
    /// 按经过的真实时间（毫秒）推进时间线，返回所有到期应回放的数据块。
    /// 暂停或无新到期数据时返回空列表。
    /// </summary>
    public IReadOnlyList<SerialRecordChunk> Advance(double elapsedWallMs)
    {
        if (IsPaused || elapsedWallMs <= 0 || IsFinished) return [];
        PositionMs = Math.Min(DurationMs, PositionMs + elapsedWallMs * Speed);
        return CollectDue();
    }

    /// <summary>单步：无论当前时间位置，取出并回放下一个数据块。</summary>
    public SerialRecordChunk? StepNext()
    {
        if (IsFinished) return null;
        var chunk = _chunks[NextIndex++];
        if (chunk.TimeMs > PositionMs)
            PositionMs = Math.Min(DurationMs, chunk.TimeMs);
        return chunk;
    }

    private List<SerialRecordChunk> CollectDue()
    {
        var due = new List<SerialRecordChunk>();
        while (NextIndex < _chunks.Count && _chunks[NextIndex].TimeMs <= PositionMs + 1e-6)
            due.Add(_chunks[NextIndex++]);
        return due;
    }
}
