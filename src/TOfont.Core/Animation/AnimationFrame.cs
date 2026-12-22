using TOfont.Core.Models;

namespace TOfont.Core.Animation;

/// <summary>
/// 动画单帧 — 持有独立 1-bit 位图与显示时长（毫秒）。
/// 位图复用 <see cref="DotMatrix"/>（行优先、MSB 在前连续打包）。
/// </summary>
public sealed class AnimationFrame
{
    public const int DefaultDurationMs = 100;
    public const int MinDurationMs = 10;
    public const int MaxDurationMs = 60_000;

    private int _durationMs;

    public DotMatrix Bitmap { get; }

    public int Width => Bitmap.Width;
    public int Height => Bitmap.Height;

    /// <summary>该帧显示时长（毫秒），范围 <see cref="MinDurationMs"/>~<see cref="MaxDurationMs"/>。</summary>
    public int DurationMs
    {
        get => _durationMs;
        set
        {
            ValidateDuration(value);
            _durationMs = value;
        }
    }

    public AnimationFrame(int width, int height, int durationMs = DefaultDurationMs)
    {
        ValidateSize(width, height);
        ValidateDuration(durationMs);
        Bitmap = new DotMatrix(width, height);
        _durationMs = durationMs;
    }

    /// <summary>使用现有点阵构造帧（直接引用传入的位图，不复制）。</summary>
    public AnimationFrame(DotMatrix bitmap, int durationMs = DefaultDurationMs)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ValidateSize(bitmap.Width, bitmap.Height);
        ValidateDuration(durationMs);
        Bitmap = bitmap;
        _durationMs = durationMs;
    }

    /// <summary>深拷贝：位图数据独立，时长一致。</summary>
    public AnimationFrame Clone()
    {
        var copy = new DotMatrix(Width, Height);
        Buffer.BlockCopy(Bitmap.Data, 0, copy.Data, 0, Bitmap.Data.Length);
        return new AnimationFrame(copy, _durationMs);
    }

    public bool GetPixel(int x, int y) => Bitmap.GetPixel(x, y);

    public void SetPixel(int x, int y, bool value) => Bitmap.SetPixel(x, y, value);

    /// <summary>清空所有像素（置为 0）。</summary>
    public void Clear() => Array.Clear(Bitmap.Data);

    /// <summary>反色：仅翻转有效像素位，行尾填充位保持不变。</summary>
    public void Invert() => FrameEditor.Invert(this);

    /// <summary>统计点亮像素数量。</summary>
    public int CountLitPixels()
    {
        var data = Bitmap.Data;
        var totalBits = Width * Height;
        var fullBytes = totalBits / 8;
        var count = 0;
        for (var i = 0; i < fullBytes; i++)
            count += System.Numerics.BitOperations.PopCount(data[i]);
        var remaining = totalBits % 8;
        if (remaining > 0)
        {
            var mask = (byte)(0xFF << (8 - remaining));
            count += System.Numerics.BitOperations.PopCount((uint)(data[fullBytes] & mask));
        }
        return count;
    }

    internal static void ValidateSize(int width, int height)
    {
        if (width is < AnimationProject.MinSize or > AnimationProject.MaxSize)
            throw new ArgumentOutOfRangeException(nameof(width),
                $"画布宽度必须在 {AnimationProject.MinSize}~{AnimationProject.MaxSize} 像素之间。");
        if (height is < AnimationProject.MinSize or > AnimationProject.MaxSize)
            throw new ArgumentOutOfRangeException(nameof(height),
                $"画布高度必须在 {AnimationProject.MinSize}~{AnimationProject.MaxSize} 像素之间。");
    }

    internal static void ValidateDuration(int durationMs)
    {
        if (durationMs is < MinDurationMs or > MaxDurationMs)
            throw new ArgumentOutOfRangeException(nameof(durationMs),
                $"帧时长必须在 {MinDurationMs}~{MaxDurationMs} ms 之间。");
    }
}
