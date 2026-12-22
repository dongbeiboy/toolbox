namespace TOfont.Core.Animation;

/// <summary>
/// 帧位图编辑操作 — 纯逻辑，不依赖 UI。
/// 所有操作对越界坐标安全裁剪（不抛异常），便于指针拖拽跨出画布时继续使用。
/// </summary>
public static class FrameEditor
{
    /// <summary>
    /// 写入单个像素；坐标越界时忽略并返回 false，写入成功（或在界内）返回 true。
    /// </summary>
    public static bool SetPixel(AnimationFrame frame, int x, int y, bool value)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if ((uint)x >= (uint)frame.Width || (uint)y >= (uint)frame.Height)
            return false;
        frame.Bitmap.SetPixel(x, y, value);
        return true;
    }

    /// <summary>
    /// 使用 Bresenham 直线算法在两点之间连续落点（不跳点），坐标越界的像素被裁剪。
    /// </summary>
    /// <returns>实际落在画布内的像素数量（含起止点，重复落点累计）。</returns>
    public static int DrawLine(AnimationFrame frame, int x0, int y0, int x1, int y1, bool value)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var dx = Math.Abs(x1 - x0);
        var dy = -Math.Abs(y1 - y0);
        var sx = x0 < x1 ? 1 : -1;
        var sy = y0 < y1 ? 1 : -1;
        var err = dx + dy;
        var x = x0;
        var y = y0;
        var count = 0;

        while (true)
        {
            if (SetPixel(frame, x, y, value))
                count++;
            if (x == x1 && y == y1)
                break;
            var e2 = 2 * err;
            if (e2 >= dy)
            {
                err += dy;
                x += sx;
            }
            if (e2 <= dx)
            {
                err += dx;
                y += sy;
            }
        }
        return count;
    }

    /// <summary>
    /// 四连通区域填充：从 (x, y) 开始把与其原值相同的连通区域全部设为 <paramref name="value"/>。
    /// 坐标越界或目标值与当前值相同则不做任何事。
    /// </summary>
    /// <returns>被改写的像素数量。</returns>
    public static int FloodFill(AnimationFrame frame, int x, int y, bool value)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if ((uint)x >= (uint)frame.Width || (uint)y >= (uint)frame.Height)
            return 0;
        var target = frame.Bitmap.GetPixel(x, y);
        if (target == value)
            return 0;

        var width = frame.Width;
        var height = frame.Height;
        var stack = new Stack<(int X, int Y)>();
        stack.Push((x, y));
        var changed = 0;
        while (stack.Count > 0)
        {
            var (cx, cy) = stack.Pop();
            if (frame.Bitmap.GetPixel(cx, cy) != target)
                continue;
            frame.Bitmap.SetPixel(cx, cy, value);
            changed++;
            if (cx > 0) stack.Push((cx - 1, cy));
            if (cx + 1 < width) stack.Push((cx + 1, cy));
            if (cy > 0) stack.Push((cx, cy - 1));
            if (cy + 1 < height) stack.Push((cx, cy + 1));
        }
        return changed;
    }

    /// <summary>反色：仅翻转有效像素位，行尾填充位保持不变。</summary>
    public static void Invert(AnimationFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var data = frame.Bitmap.Data;
        var totalBits = frame.Width * frame.Height;
        var fullBytes = totalBits / 8;
        for (var i = 0; i < fullBytes; i++)
            data[i] ^= 0xFF;
        var remaining = totalBits % 8;
        if (remaining > 0)
        {
            var mask = (byte)(0xFF << (8 - remaining));
            data[fullBytes] ^= mask;
        }
    }

    /// <summary>清空帧内全部像素。</summary>
    public static void Clear(AnimationFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        frame.Clear();
    }
}
