namespace TOfont.Core.Animation;

/// <summary>一次撤销/重做恢复出的工程快照与当前帧索引。</summary>
public sealed record AnimationHistoryState(AnimationProject Project, int CurrentIndex, string Description);

/// <summary>
/// 动画工程撤销/重做历史 — 保存完整工程快照（深拷贝）。
/// 以“操作后的状态”入栈：初始状态始终为栈底，Undo 需至少一次可撤销操作。
/// 同时限制步数与估算位图内存，超出时从最旧的快照开始丢弃（可能包含初始状态），
/// 因此可连续撤销最近若干步，但不保证始终能回到最初状态。
/// </summary>
public sealed class AnimationHistory
{
    public const int DefaultCapacity = 50;
    public const long DefaultMaxBytes = 64L * 1024 * 1024;

    private sealed record Entry(AnimationProject Project, int CurrentIndex, string Description, long Bytes);

    private readonly List<Entry> _undo = new();
    private readonly List<Entry> _redo = new();
    private long _undoBytes;
    private long _redoBytes;

    /// <summary>最多保留的历史状态数（含初始状态；超出时丢弃最旧状态）。</summary>
    public int Capacity { get; }

    /// <summary>历史位图数据估算上限（字节）。超过时丢弃最旧状态，至少保留当前状态。</summary>
    public long MaxBytes { get; }

    public bool CanUndo => _undo.Count > 1;
    public bool CanRedo => _redo.Count > 0;
    public int UndoDepth => Math.Max(0, _undo.Count - 1);
    public int RedoDepth => _redo.Count;

    /// <summary>当前可撤销操作（即 Undo 将回退的那次操作描述），无则为 null。</summary>
    public string? UndoDescription => CanUndo ? _undo[^1].Description : null;

    /// <summary>当前可重做操作描述，无则为 null。</summary>
    public string? RedoDescription => CanRedo ? _redo[^1].Description : null;

    public AnimationHistory(int capacity = DefaultCapacity, long maxBytes = DefaultMaxBytes)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "历史容量至少为 1。");
        if (maxBytes < 1)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "历史内存上限至少为 1 字节。");
        Capacity = capacity;
        MaxBytes = maxBytes;
    }

    /// <summary>重置历史并以当前工程状态作为初始状态（清空撤销/重做）。</summary>
    public void Reset(AnimationProject project, int currentIndex, string description = "初始状态")
    {
        ArgumentNullException.ThrowIfNull(project);
        _undo.Clear();
        _redo.Clear();
        _undoBytes = 0;
        _redoBytes = 0;
        AddEntry(_undo, ref _undoBytes, project, currentIndex, description);
    }

    /// <summary>
    /// 记录一次操作后的工程状态并清空重做栈。
    /// 必须在状态变更完成后调用；未初始化历史时会自动把此前状态视为不可撤销的起点。
    /// </summary>
    public void Record(AnimationProject project, int currentIndex, string description)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (_undo.Count == 0)
        {
            Reset(project, currentIndex, description);
            return;
        }

        _redo.Clear();
        _redoBytes = 0;
        AddEntry(_undo, ref _undoBytes, project, currentIndex, description);
        TrimUndo();
    }

    /// <summary>
    /// 撤销一步并返回恢复后的工程快照（独立副本）。没有可撤销操作时返回 null。
    /// 调用方可通过 <see cref="UndoDescription"/> 获取被撤销操作的描述。
    /// </summary>
    public AnimationHistoryState? Undo()
    {
        if (!CanUndo) return null;
        var current = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _undoBytes -= current.Bytes;
        _redo.Add(current);
        _redoBytes += current.Bytes;

        var restored = _undo[^1];
        return new AnimationHistoryState(restored.Project.Clone(), restored.CurrentIndex, restored.Description);
    }

    /// <summary>
    /// 重做一步并返回恢复后的工程快照（独立副本）。没有可重做操作时返回 null。
    /// </summary>
    public AnimationHistoryState? Redo()
    {
        if (_redo.Count == 0) return null;
        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _redoBytes -= entry.Bytes;
        _undo.Add(entry);
        _undoBytes += entry.Bytes;
        TrimUndo();

        return new AnimationHistoryState(entry.Project.Clone(), entry.CurrentIndex, entry.Description);
    }

    private static void AddEntry(List<Entry> list, ref long bytes, AnimationProject project,
        int currentIndex, string? description)
    {
        var snapshot = project.Clone();
        var index = Math.Clamp(currentIndex, 0, snapshot.FrameCount - 1);
        var estimated = EstimateBytes(snapshot.Width, snapshot.Height, snapshot.FrameCount);
        list.Add(new Entry(snapshot, index, description ?? "", estimated));
        bytes += estimated;
    }

    private void TrimUndo()
    {
        while (_undo.Count > 1 && (_undo.Count > Capacity || _undoBytes > MaxBytes))
        {
            _undoBytes -= _undo[0].Bytes;
            _undo.RemoveAt(0);
        }
    }

    private static long EstimateBytes(int width, int height, int frameCount)
    {
        var frameBytes = (long)FramePacking.GetFrameByteCount(width, height);
        return frameBytes * Math.Max(1, frameCount) + 256;
    }
}
