namespace TOfont.Core.Animation;

/// <summary>
/// 动画播放时间轴 — 根据各帧时长计算总时长、任意时刻对应帧以及单帧步进。
/// 纯逻辑，不依赖 UI 定时器。
/// </summary>
public sealed class AnimationTimeline
{
    private readonly int[] _durations;
    private readonly long[] _starts;

    public AnimationTimeline(IReadOnlyList<int> frameDurationsMs)
    {
        ArgumentNullException.ThrowIfNull(frameDurationsMs);
        if (frameDurationsMs.Count == 0)
            throw new ArgumentException("时间轴至少需要一帧。", nameof(frameDurationsMs));
        _durations = new int[frameDurationsMs.Count];
        _starts = new long[frameDurationsMs.Count];
        long cursor = 0;
        for (var i = 0; i < frameDurationsMs.Count; i++)
        {
            var duration = frameDurationsMs[i];
            AnimationFrame.ValidateDuration(duration);
            _durations[i] = duration;
            _starts[i] = cursor;
            cursor += duration;
        }
        TotalDurationMs = cursor;
    }

    public AnimationTimeline(IEnumerable<AnimationFrame> frames)
        : this((frames ?? throw new ArgumentNullException(nameof(frames))).Select(f => f.DurationMs).ToArray())
    {
    }

    public int FrameCount => _durations.Length;

    public long TotalDurationMs { get; }

    public int GetDurationMs(int index) => _durations[ValidateIndex(index)];

    public long GetFrameStartMs(int index) => _starts[ValidateIndex(index)];

    /// <summary>
    /// 把经过的毫秒数归一化到当前播放区间：循环模式对总时长取模；非循环模式钳制到 [0, 总时长-1]。
    /// 负数按 0 处理。
    /// </summary>
    public long NormalizeElapsed(long elapsedMs, bool loop)
    {
        if (elapsedMs <= 0)
            return 0;
        if (loop)
            return elapsedMs % TotalDurationMs;
        return Math.Min(elapsedMs, TotalDurationMs - 1);
    }

    /// <summary>返回给定经过时间对应的帧索引。</summary>
    public int GetFrameIndexAt(long elapsedMs, bool loop = true)
    {
        var elapsed = NormalizeElapsed(elapsedMs, loop);
        for (var i = 0; i < _durations.Length; i++)
        {
            if (elapsed < _starts[i] + _durations[i])
                return i;
        }
        return _durations.Length - 1;
    }

    /// <summary>相对当前帧前进/后退 delta 帧；循环模式环绕，非循环模式钳制在首末帧。</summary>
    public static int AdvanceFrame(int currentIndex, int frameCount, int delta, bool loop)
    {
        if (frameCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        if ((uint)currentIndex >= (uint)frameCount)
            throw new ArgumentOutOfRangeException(nameof(currentIndex));
        long next = (long)currentIndex + delta;
        if (loop)
        {
            next %= frameCount;
            if (next < 0)
                next += frameCount;
            return (int)next;
        }
        return (int)Math.Clamp(next, 0, frameCount - 1);
    }

    public int GetNextFrameIndex(int currentIndex, bool loop = true) =>
        AdvanceFrame(currentIndex, FrameCount, 1, loop);

    private int ValidateIndex(int index)
    {
        if ((uint)index >= (uint)_durations.Length)
            throw new ArgumentOutOfRangeException(nameof(index));
        return index;
    }
}
