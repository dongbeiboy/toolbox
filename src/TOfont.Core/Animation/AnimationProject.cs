namespace TOfont.Core.Animation;

/// <summary>
/// 动画工程 — 维护画布尺寸（1~512 像素）与有序帧列表。
/// 所有帧的位图尺寸始终与工程尺寸一致。
/// </summary>
public sealed class AnimationProject
{
    public const int MinSize = 1;
    public const int MaxSize = 512;
    public const int MaxFrames = 512;

    private readonly List<AnimationFrame> _frames = new();

    public int Width { get; private set; }
    public int Height { get; private set; }

    private int _defaultFrameDurationMs = AnimationFrame.DefaultDurationMs;

    /// <summary>新增帧时使用的默认时长（毫秒），范围 10~60000。</summary>
    public int DefaultFrameDurationMs
    {
        get => _defaultFrameDurationMs;
        set
        {
            AnimationFrame.ValidateDuration(value);
            _defaultFrameDurationMs = value;
        }
    }

    public IReadOnlyList<AnimationFrame> Frames => _frames;

    public int FrameCount => _frames.Count;

    public long TotalDurationMs
    {
        get
        {
            long total = 0;
            foreach (var frame in _frames)
                total += frame.DurationMs;
            return total;
        }
    }

    /// <summary>创建指定画布尺寸的工程，并包含一帧空白帧。</summary>
    public AnimationProject(int width, int height)
    {
        AnimationFrame.ValidateSize(width, height);
        Width = width;
        Height = height;
        _frames.Add(new AnimationFrame(width, height, DefaultFrameDurationMs));
    }

    private AnimationProject(int width, int height, IEnumerable<AnimationFrame> frames, int defaultDurationMs)
    {
        AnimationFrame.ValidateSize(width, height);
        AnimationFrame.ValidateDuration(defaultDurationMs);
        DefaultFrameDurationMs = defaultDurationMs;
        Width = width;
        Height = height;
        foreach (var frame in frames)
        {
            if (frame.Width != width || frame.Height != height)
                throw new ArgumentException("帧尺寸必须与工程画布尺寸一致。", nameof(frames));
            _frames.Add(frame);
        }
        if (_frames.Count == 0)
            throw new ArgumentException("工程至少需要一帧。", nameof(frames));
        if (_frames.Count > MaxFrames)
            throw new ArgumentException($"帧数不能超过 {MaxFrames}。", nameof(frames));
    }

    /// <summary>从给定帧列表构造工程（供反序列化使用）。</summary>
    public static AnimationProject FromFrames(int width, int height, IEnumerable<AnimationFrame> frames,
        int defaultDurationMs = AnimationFrame.DefaultDurationMs)
    {
        ArgumentNullException.ThrowIfNull(frames);
        return new AnimationProject(width, height, frames, defaultDurationMs);
    }

    public AnimationFrame GetFrame(int index) => _frames[ValidateIndex(index)];

    /// <summary>在末尾追加一帧空白帧。</summary>
    public AnimationFrame AddFrame(int? durationMs = null)
    {
        EnsureCapacity();
        var frame = new AnimationFrame(Width, Height, durationMs ?? DefaultFrameDurationMs);
        _frames.Add(frame);
        return frame;
    }

    /// <summary>复制指定帧并插入到其后一帧位置。</summary>
    public AnimationFrame DuplicateFrame(int index)
    {
        var source = _frames[ValidateIndex(index)];
        EnsureCapacity();
        var copy = source.Clone();
        _frames.Insert(index + 1, copy);
        return copy;
    }

    /// <summary>删除指定帧；仅剩一帧时拒绝删除并返回 false。</summary>
    public bool RemoveFrame(int index)
    {
        ValidateIndex(index);
        if (_frames.Count <= 1)
            return false;
        _frames.RemoveAt(index);
        return true;
    }

    /// <summary>把指定帧移动到新位置；位置不变或越界返回 false / 抛异常。</summary>
    public bool MoveFrame(int index, int newIndex)
    {
        ValidateIndex(index);
        if ((uint)newIndex >= (uint)_frames.Count)
            throw new ArgumentOutOfRangeException(nameof(newIndex));
        if (index == newIndex)
            return false;
        var frame = _frames[index];
        _frames.RemoveAt(index);
        _frames.Insert(newIndex, frame);
        return true;
    }

    public bool MoveFrameUp(int index)
    {
        ValidateIndex(index);
        return index > 0 && MoveFrame(index, index - 1);
    }

    public bool MoveFrameDown(int index)
    {
        ValidateIndex(index);
        return index < _frames.Count - 1 && MoveFrame(index, index + 1);
    }

    /// <summary>清空帧列表并重置为一帧空白帧（画布尺寸不变）。</summary>
    public void ResetFrames()
    {
        _frames.Clear();
        _frames.Add(new AnimationFrame(Width, Height, DefaultFrameDurationMs));
    }

    /// <summary>
    /// 调整画布尺寸：所有帧重建为 newWidth×newHeight，保留左上角重叠区域像素与原帧时长。
    /// </summary>
    public void Resize(int width, int height)
    {
        AnimationFrame.ValidateSize(width, height);
        if (width == Width && height == Height)
            return;

        var resized = new List<AnimationFrame>(_frames.Count);
        var copyWidth = Math.Min(width, Width);
        var copyHeight = Math.Min(height, Height);
        foreach (var old in _frames)
        {
            var frame = new AnimationFrame(width, height, old.DurationMs);
            for (var y = 0; y < copyHeight; y++)
            {
                for (var x = 0; x < copyWidth; x++)
                {
                    if (old.Bitmap.GetPixel(x, y))
                        frame.Bitmap.SetPixel(x, y, true);
                }
            }
            resized.Add(frame);
        }
        _frames.Clear();
        _frames.AddRange(resized);
        Width = width;
        Height = height;
    }

    public AnimationTimeline CreateTimeline() => new(_frames);

    public AnimationProject Clone()
    {
        var frames = new List<AnimationFrame>(_frames.Count);
        foreach (var frame in _frames)
            frames.Add(frame.Clone());
        return new AnimationProject(Width, Height, frames, DefaultFrameDurationMs);
    }

    private void EnsureCapacity()
    {
        if (_frames.Count >= MaxFrames)
            throw new InvalidOperationException($"帧数已达上限 {MaxFrames}。");
    }

    private int ValidateIndex(int index)
    {
        if ((uint)index >= (uint)_frames.Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        return index;
    }
}
