using System.Text.Json;
using TOfont.Core.Animation;
using TOfont.Core.Models;
using Xunit;

namespace TOfont.Tests;

public class AnimationProjectTests
{
    [Fact]
    public void NewProject_HasSingleBlankFrameWithCanvasSize()
    {
        var project = new AnimationProject(128, 64);

        Assert.Equal(128, project.Width);
        Assert.Equal(64, project.Height);
        Assert.Single(project.Frames);
        Assert.Equal(128, project.Frames[0].Width);
        Assert.Equal(64, project.Frames[0].Height);
        Assert.Equal(AnimationFrame.DefaultDurationMs, project.Frames[0].DurationMs);
        Assert.Equal(0, project.Frames[0].CountLitPixels());
        Assert.Equal(AnimationFrame.DefaultDurationMs, project.TotalDurationMs);
    }

    [Fact]
    public void AddFrame_AppendsBlankFrameUsingRequestedDuration()
    {
        var project = new AnimationProject(16, 8);
        var added = project.AddFrame(250);

        Assert.Equal(2, project.FrameCount);
        Assert.Same(added, project.Frames[1]);
        Assert.Equal(250, added.DurationMs);
        Assert.Equal(0, added.CountLitPixels());
        Assert.Equal(350, project.TotalDurationMs);
    }

    [Fact]
    public void DuplicateFrame_CopiesPixelsAndDurationWithIndependentBitmap()
    {
        var project = new AnimationProject(16, 8);
        project.Frames[0].SetPixel(3, 4, true);
        project.Frames[0].DurationMs = 180;

        var copy = project.DuplicateFrame(0);

        Assert.Equal(2, project.FrameCount);
        Assert.Same(copy, project.Frames[1]);
        Assert.Equal(180, copy.DurationMs);
        Assert.True(copy.GetPixel(3, 4));
        Assert.Equal(1, copy.CountLitPixels());

        // 修改副本不影响原帧，反之亦然
        copy.SetPixel(3, 4, false);
        copy.SetPixel(1, 1, true);
        copy.DurationMs = 40;
        Assert.True(project.Frames[0].GetPixel(3, 4));
        Assert.False(project.Frames[0].GetPixel(1, 1));
        Assert.Equal(180, project.Frames[0].DurationMs);
        Assert.False(project.Frames[0].Bitmap.Data.Length == 0);
        Assert.NotSame(project.Frames[0].Bitmap, copy.Bitmap);
    }

    [Fact]
    public void RemoveFrame_RefusesRemovingLastFrame()
    {
        var project = new AnimationProject(8, 8);
        Assert.False(project.RemoveFrame(0));
        Assert.Equal(1, project.FrameCount);

        var second = project.AddFrame(120);
        second.SetPixel(0, 0, true);
        Assert.True(project.RemoveFrame(1));
        Assert.Equal(1, project.FrameCount);
        Assert.False(project.Frames[0].GetPixel(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => project.RemoveFrame(1));
    }

    [Fact]
    public void MoveFrameUpDown_ReordersFramesAndReportsBoundaries()
    {
        var project = new AnimationProject(8, 8);
        project.Frames[0].SetPixel(0, 0, true);
        project.AddFrame().SetPixel(1, 0, true);
        project.AddFrame().SetPixel(2, 0, true);

        Assert.False(project.MoveFrameUp(0));
        Assert.False(project.MoveFrameDown(2));

        Assert.True(project.MoveFrameDown(0));
        Assert.Equal(new[] { 1, 0, 2 }, LitColumnOrder(project));

        Assert.True(project.MoveFrameUp(2));
        Assert.Equal(new[] { 1, 2, 0 }, LitColumnOrder(project));

        Assert.True(project.MoveFrame(0, 2));
        Assert.Equal(new[] { 2, 0, 1 }, LitColumnOrder(project));
        Assert.False(project.MoveFrame(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => project.MoveFrame(0, 3));
    }

    [Fact]
    public void ResetFrames_LeavesSingleBlankFrameAndKeepsCanvas()
    {
        var project = new AnimationProject(24, 12);
        project.Frames[0].SetPixel(5, 5, true);
        project.AddFrame(300).SetPixel(2, 2, true);
        project.AddFrame(400);

        project.ResetFrames();

        Assert.Equal(1, project.FrameCount);
        Assert.Equal(24, project.Width);
        Assert.Equal(12, project.Height);
        Assert.Equal(AnimationFrame.DefaultDurationMs, project.Frames[0].DurationMs);
        Assert.Equal(0, project.Frames[0].CountLitPixels());
    }

    [Fact]
    public void Resize_PreservesOverlapPixelsAndFrameDurations()
    {
        var project = new AnimationProject(8, 8);
        project.Frames[0].SetPixel(1, 1, true);
        project.Frames[0].SetPixel(6, 6, true);
        project.Frames[0].DurationMs = 240;
        project.AddFrame(50).SetPixel(0, 7, true);

        project.Resize(4, 4);
        Assert.Equal(4, project.Width);
        Assert.Equal(4, project.Height);
        Assert.Equal(2, project.FrameCount);
        Assert.All(project.Frames, f => Assert.Equal(4, f.Width));
        Assert.True(project.Frames[0].GetPixel(1, 1));
        Assert.Equal(1, project.Frames[0].CountLitPixels());
        Assert.Equal(240, project.Frames[0].DurationMs);
        Assert.Equal(0, project.Frames[1].CountLitPixels());
        Assert.Equal(50, project.Frames[1].DurationMs);

        project.Resize(8, 8);
        Assert.True(project.Frames[0].GetPixel(1, 1));
        Assert.Equal(1, project.Frames[0].CountLitPixels());
        Assert.Equal(8, project.Frames[1].Width);
        Assert.Equal(8, project.Frames[1].Height);
        // 缩小画布时被裁掉的像素不会恢复
        Assert.Equal(0, project.Frames[1].CountLitPixels());
    }

    [Fact]
    public void InvalidDimensionsAndDurations_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationProject(0, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationProject(8, 513));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationFrame(8, 8, AnimationFrame.MinDurationMs - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationFrame(8, 8, AnimationFrame.MaxDurationMs + 1));

        var project = new AnimationProject(8, 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => project.Frames[0].DurationMs = 5);
        Assert.Throws<ArgumentOutOfRangeException>(() => project.AddFrame(70000));
        Assert.Throws<ArgumentOutOfRangeException>(() => project.Resize(0, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => project.GetFrame(1));
    }

    [Fact]
    public void AddFrame_RespectsMaxFrameLimit()
    {
        var project = new AnimationProject(1, 1);
        for (var i = 1; i < AnimationProject.MaxFrames; i++)
            project.AddFrame();
        Assert.Equal(AnimationProject.MaxFrames, project.FrameCount);
        Assert.Throws<InvalidOperationException>(() => project.AddFrame());
        Assert.Throws<InvalidOperationException>(() => project.DuplicateFrame(0));
    }

    [Fact]
    public void Clone_IsDeepCopy()
    {
        var project = new AnimationProject(8, 4);
        project.Frames[0].SetPixel(2, 2, true);
        project.AddFrame(222).SetPixel(7, 3, true);

        var clone = project.Clone();
        clone.Frames[0].SetPixel(2, 2, false);
        clone.Frames[1].DurationMs = 99;

        Assert.True(project.Frames[0].GetPixel(2, 2));
        Assert.Equal(222, project.Frames[1].DurationMs);
        Assert.True(clone.Frames[1].GetPixel(7, 3));
        Assert.Equal(project.Width, clone.Width);
        Assert.Equal(project.Height, clone.Height);
    }

    internal static int[] LitColumnOrder(AnimationProject project)
    {
        var result = new int[project.FrameCount];
        for (var i = 0; i < project.FrameCount; i++)
        {
            var frame = project.Frames[i];
            for (var x = 0; x < frame.Width; x++)
            {
                if (frame.GetPixel(x, 0))
                    result[i] = x;
            }
        }
        return result;
    }
}

public class FrameEditorTests
{
    [Fact]
    public void SetPixel_IgnoresOutOfBoundsCoordinates()
    {
        var frame = new AnimationFrame(4, 3);
        Assert.True(FrameEditor.SetPixel(frame, 0, 0, true));
        Assert.True(FrameEditor.SetPixel(frame, 3, 2, true));
        Assert.False(FrameEditor.SetPixel(frame, -1, 0, true));
        Assert.False(FrameEditor.SetPixel(frame, 4, 0, true));
        Assert.False(FrameEditor.SetPixel(frame, 0, 3, true));
        Assert.False(FrameEditor.SetPixel(frame, int.MinValue, int.MaxValue, true));

        Assert.Equal(2, frame.CountLitPixels());
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.Bitmap.GetPixel(4, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.SetPixel(-1, 0, true));
    }

    [Fact]
    public void DrawLine_SamePoint_SetsSinglePixel()
    {
        var frame = new AnimationFrame(8, 8);
        Assert.Equal(1, FrameEditor.DrawLine(frame, 3, 5, 3, 5, true));
        Assert.True(frame.GetPixel(3, 5));
        Assert.Equal(1, frame.CountLitPixels());
    }

    [Theory]
    [InlineData(0, 0, 20, 0)]
    [InlineData(0, 0, 0, 20)]
    [InlineData(1, 1, 19, 13)]
    [InlineData(19, 3, 2, 18)]
    [InlineData(5, 20, 5, 4)]
    public void DrawLine_Bresenham_CoversAdjacentPixelsWithoutGaps(int x0, int y0, int x1, int y1)
    {
        var width = 32;
        var height = 32;
        var frame = new AnimationFrame(width, height);
        var expected = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) + 1;

        var count = FrameEditor.DrawLine(frame, x0, y0, x1, y1, true);

        Assert.Equal(expected, count);
        Assert.True(frame.GetPixel(x0, y0));
        Assert.True(frame.GetPixel(x1, y1));
        Assert.Equal(expected, frame.CountLitPixels());

        // 按 8 邻域做连通性检查：所有点亮像素必须从起点可达（无断点/跳点）
        var start = TraceLitPixels(frame).Min();
        var path = TraceConnected(frame, start);
        Assert.Equal(expected, path.Count);
    }

    [Fact]
    public void DrawLine_Erase_RemovesContinuousPixels()
    {
        var frame = new AnimationFrame(16, 16);
        FrameEditor.DrawLine(frame, 2, 2, 12, 2, true);
        Assert.Equal(11, frame.CountLitPixels());

        var count = FrameEditor.DrawLine(frame, 4, 2, 8, 2, false);

        Assert.Equal(5, count);
        Assert.Equal(6, frame.CountLitPixels());
        Assert.False(frame.GetPixel(5, 2));
        Assert.True(frame.GetPixel(3, 2));
        Assert.True(frame.GetPixel(9, 2));
    }

    [Fact]
    public void DrawLine_ClipsToCanvas()
    {
        var frame = new AnimationFrame(8, 8);
        var count = FrameEditor.DrawLine(frame, -10, 5, 10, 5, true);

        Assert.Equal(8, count);
        Assert.Equal(8, frame.CountLitPixels());
        for (var x = 0; x < 8; x++)
            Assert.True(frame.GetPixel(x, 5));
    }

    [Fact]
    public void FloodFill_OnlyTouchesConnectedRegion()
    {
        var frame = new AnimationFrame(16, 16);
        for (var y = 0; y < 16; y++)
            frame.SetPixel(8, y, true);

        var changed = FrameEditor.FloodFill(frame, 0, 0, true);

        Assert.Equal(8 * 16, changed);
        Assert.True(frame.GetPixel(0, 0));
        Assert.True(frame.GetPixel(7, 15));
        Assert.False(frame.GetPixel(9, 0));
        Assert.False(frame.GetPixel(15, 15));
        Assert.Equal(8 * 16 + 16, frame.CountLitPixels());

        // 再次填充相同值不产生变化
        Assert.Equal(0, FrameEditor.FloodFill(frame, 0, 0, true));
        // 填充右侧未点亮区域
        Assert.Equal(7 * 16, FrameEditor.FloodFill(frame, 9, 0, true));
        Assert.True(frame.GetPixel(15, 15));
        // 越界安全返回 0
        Assert.Equal(0, FrameEditor.FloodFill(frame, -1, 0, false));
        Assert.Equal(0, FrameEditor.FloodFill(frame, 16, 0, false));
    }

    [Fact]
    public void Invert_FlipsOnlyValidBitsAndLeavesPaddingZero()
    {
        var frame = new AnimationFrame(5, 3);
        frame.SetPixel(0, 0, true);

        FrameEditor.Invert(frame);

        Assert.False(frame.GetPixel(0, 0));
        Assert.True(frame.GetPixel(4, 2));
        Assert.Equal(14, frame.CountLitPixels());
        // 15 个有效位中 bit0（最后一个字节的最低位）为填充位，必须保持 0
        Assert.Equal(0, frame.Bitmap.Data[1] & 0x01);

        var onceInverted = (byte[])frame.Bitmap.Data.Clone();
        FrameEditor.Invert(frame);
        Assert.True(frame.GetPixel(0, 0));
        Assert.Equal(1, frame.CountLitPixels());
        // 二次反色恢复原状（填充位在两次反色中均未变动）
        Assert.Equal(0x80, frame.Bitmap.Data[0]);
        Assert.Equal(0x00, frame.Bitmap.Data[1]);
        Assert.NotEqual(onceInverted[0], frame.Bitmap.Data[0]);
    }

    [Fact]
    public void Clear_RemovesAllPixels()
    {
        var frame = new AnimationFrame(32, 16);
        FrameEditor.DrawLine(frame, 0, 0, 31, 15, true);
        Assert.True(frame.CountLitPixels() > 0);

        FrameEditor.Clear(frame);

        Assert.Equal(0, frame.CountLitPixels());
        Assert.All(frame.Bitmap.Data, b => Assert.Equal(0, b));
    }

    private static List<(int X, int Y)> TraceLitPixels(AnimationFrame frame)
    {
        var lit = new List<(int X, int Y)>();
        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
            if (frame.GetPixel(x, y))
                lit.Add((x, y));
        return lit;
    }

    private static List<(int X, int Y)> TraceConnected(AnimationFrame frame, (int X, int Y) start)
    {
        // 8 邻域 BFS：统计从起点可达的点亮像素
        var visited = new HashSet<(int X, int Y)>();
        var queue = new Queue<(int X, int Y)>();
        if (!frame.GetPixel(start.X, start.Y))
            return new List<(int X, int Y)>();
        visited.Add(start);
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var nx = cx + dx;
                var ny = cy + dy;
                if (nx < 0 || ny < 0 || nx >= frame.Width || ny >= frame.Height) continue;
                if (!frame.GetPixel(nx, ny) || !visited.Add((nx, ny))) continue;
                queue.Enqueue((nx, ny));
            }
        }
        return visited.ToList();
    }
}

public class FramePackingTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 5)]
    [InlineData(8, 4)]
    [InlineData(9, 3)]
    [InlineData(13, 9)]
    [InlineData(37, 23)]
    [InlineData(64, 48)]
    [InlineData(128, 64)]
    public void PackUnpack_RoundTripsPixels(int width, int height)
    {
        var frame = new AnimationFrame(width, height);
        var rng = new Random(width * 1000 + height);
        var expected = new bool[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var on = rng.Next(3) == 0;
                expected[y * width + x] = on;
                if (on) frame.SetPixel(x, y, true);
            }
        }

        var packed = FramePacking.Pack(frame);
        Assert.Equal(FramePacking.GetFrameByteCount(width, height), packed.Length);
        Assert.Equal((width + 7) / 8 * height, packed.Length);

        // 行尾填充位必须为 0
        var rowStride = (width + 7) / 8;
        var tailBits = rowStride * 8 - width;
        if (tailBits > 0)
        {
            var tailMask = (byte)((1 << tailBits) - 1);
            for (var y = 0; y < height; y++)
                Assert.Equal(0, packed[y * rowStride + rowStride - 1] & tailMask);
        }

        var unpacked = FramePacking.Unpack(packed, width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            Assert.Equal(expected[y * width + x], unpacked.GetPixel(x, y));
    }

    [Fact]
    public void Pack_IsRowAlignedMsbFirst()
    {
        // 13×3：每行 2 字节（末字节 3 个填充位）
        var frame = new AnimationFrame(13, 3);
        frame.SetPixel(0, 0, true);   // 行0 bit7
        frame.SetPixel(7, 0, true);   // 行0 bit0
        frame.SetPixel(8, 0, true);   // 行0 第2字节 bit7
        frame.SetPixel(12, 1, true);  // 行1 第2字节 bit3 (0x80 >> 4 = 0x08)
        frame.SetPixel(0, 2, true);   // 行2 第1字节 bit7

        var packed = FramePacking.Pack(frame);

        Assert.Equal(new byte[] { 0x81, 0x80, 0x00, 0x08, 0x80, 0x00 }, packed);
    }

    [Fact]
    public void Pack_8x2_PacksEachRowIntoOneByte()
    {
        var frame = new AnimationFrame(8, 2);
        frame.SetPixel(0, 0, true);
        frame.SetPixel(2, 0, true);
        frame.SetPixel(7, 0, true);
        frame.SetPixel(1, 1, true);

        var packed = FramePacking.Pack(frame);

        Assert.Equal(new byte[] { 0xA1, 0x40 }, packed);
    }

    [Fact]
    public void PackUnpack_InvalidArguments_Throw()
    {
        var frame = new AnimationFrame(13, 3);
        var packed = FramePacking.Pack(frame);
        Assert.Throws<ArgumentException>(() => FramePacking.Unpack(packed.AsSpan(0, packed.Length - 1), 13, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => FramePacking.GetRowStride(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => FramePacking.GetRowStride(513));
        Assert.Throws<ArgumentOutOfRangeException>(() => FramePacking.GetFrameByteCount(8, 0));
        var small = new byte[packed.Length - 1];
        Assert.Throws<ArgumentException>(() => FramePacking.PackInto(frame.Bitmap, small));
    }

    [Fact]
    public void UnpackInto_ReplacesPreviousPixels()
    {
        var source = new AnimationFrame(11, 7);
        source.SetPixel(10, 6, true);
        source.SetPixel(0, 0, true);
        var packed = FramePacking.Pack(source);

        var target = new AnimationFrame(11, 7);
        target.SetPixel(5, 5, true);
        FramePacking.UnpackInto(packed, target.Bitmap);

        Assert.True(target.GetPixel(10, 6));
        Assert.True(target.GetPixel(0, 0));
        Assert.False(target.GetPixel(5, 5));
    }
}

public class DotMatrixRleTests
{
    [Fact]
    public void CompressEmpty_ProducesEmpty_AndRoundTrips()
    {
        var compressed = DotMatrixRle.Compress([]);
        Assert.Empty(compressed);
        Assert.Empty(DotMatrixRle.Decompress(compressed, 0));
        // 仅空操作字节也能解压为空
        Assert.Empty(DotMatrixRle.Decompress(new byte[] { 0x80, 0x80 }, 0));
        Assert.Equal(0, DotMatrixRle.CompressionRatio(0, 0));
    }

    [Fact]
    public void Compress_SolidFrame_IsHighlyCompressedAndLossless()
    {
        var frame = new AnimationFrame(128, 64);
        var raw = FramePacking.Pack(frame);
        Assert.Equal(1024, raw.Length);

        var compressed = DotMatrixRle.CompressFrame(frame);

        // 1024 个 0x00 = 8 组 × (0x81, 0x00) = 16 字节
        Assert.Equal(16, compressed.Length);
        Assert.Equal(0x81, compressed[0]); // 257 - 0x81 = 128 次重复
        Assert.Equal(0x00, compressed[1]);
        Assert.Equal(0x81, compressed[14]);
        Assert.Equal(0x00, compressed[15]);

        var restored = DotMatrixRle.DecompressFrame(compressed, 128, 64);
        Assert.False(restored.GetPixel(0, 0));
        Assert.False(restored.GetPixel(127, 63));
        Assert.Equal(raw, FramePacking.Pack(restored));
        Assert.True(DotMatrixRle.CompressionRatio(raw.Length, compressed.Length) < 0.05);
    }

    [Fact]
    public void Compress_AlternatingBytes_UsesLiteralsAndRoundTrips()
    {
        var data = new byte[300];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 2 == 0 ? 0xAA : 0x55);

        var compressed = DotMatrixRle.Compress(data);

        // 300 字节拆成 128 + 128 + 44 三段字面量，每段多 1 个控制字节
        Assert.Equal(303, compressed.Length);
        Assert.Equal(0x7F, compressed[0]);
        Assert.Equal(data, DotMatrixRle.Decompress(compressed, data.Length));
    }

    [Fact]
    public void Compress_MixedRuns_UsesRepeatOnlyForRunsOfAtLeastThree()
    {
        byte[] data = [1, 1, 2, 2, 2, 2, 3];

        var compressed = DotMatrixRle.Compress(data);

        // [字面量 1,1] -> 0x01 0x01 0x01；[重复 2 ×4] -> (257-4)=0xFD 0x02；[字面量 3] -> 0x00 0x03
        Assert.Equal(new byte[] { 0x01, 0x01, 0x01, 0xFD, 0x02, 0x00, 0x03 }, compressed);
        Assert.Equal(data, DotMatrixRle.Decompress(compressed, data.Length));
    }

    [Fact]
    public void Compress_LongRepeatSplitsIntoMax128Chunks()
    {
        var data = new byte[257];
        Array.Fill(data, (byte)0x5A);

        var compressed = DotMatrixRle.Compress(data);

        // 128 + 128 + 1 → 两个重复块 + 一个字面量
        Assert.Equal(new byte[] { 0x81, 0x5A, 0x81, 0x5A, 0x00, 0x5A }, compressed);
        Assert.Equal(data, DotMatrixRle.Decompress(compressed, data.Length));
    }

    [Fact]
    public void RoundTrip_DeterministicRandomData_AcrossPatterns()
    {
        var rng = new Random(12345);
        for (var round = 0; round < 12; round++)
        {
            var length = 1 + rng.Next(500);
            var data = new byte[length];
            var mode = round % 4;
            for (var i = 0; i < length; i++)
            {
                data[i] = mode switch
                {
                    0 => (byte)rng.Next(256),                         // 随机
                    1 => (byte)(rng.Next(4) == 0 ? 1 : 0),            // 稀疏
                    2 => (byte)(i / 17 % 2 == 0 ? 0xFF : 0x00),       // 块状
                    _ => (byte)(rng.Next(8) == 0 ? rng.Next(256) : 0x80) // 带噪声
                };
            }

            var compressed = DotMatrixRle.Compress(data);
            var restored = DotMatrixRle.Decompress(compressed, data.Length);
            Assert.Equal(data, restored);
            if (mode == 2)
                Assert.True(compressed.Length < data.Length);
        }
    }

    [Fact]
    public void RoundTrip_FrameWithSparsePixels_CompressesAndRestoresExactly()
    {
        var frame = new AnimationFrame(96, 32);
        FrameEditor.DrawLine(frame, 4, 4, 80, 20, true);
        for (var x = 10; x < 60; x += 3)
            frame.SetPixel(x, 10, true);
        frame.DurationMs = 175;

        var compressed = DotMatrixRle.CompressFrame(frame);
        var raw = FramePacking.Pack(frame);
        Assert.True(compressed.Length < raw.Length);

        var restored = DotMatrixRle.DecompressFrame(compressed, 96, 32);
        for (var y = 0; y < 32; y++)
        for (var x = 0; x < 96; x++)
            Assert.Equal(frame.GetPixel(x, y), restored.GetPixel(x, y));
    }

    [Fact]
    public void Decompress_SkipsNoOpControlBytes()
    {
        byte[] compressed = [0x80, 0x01, 0xAB, 0xCD, 0x80];
        Assert.Equal(new byte[] { 0xAB, 0xCD }, DotMatrixRle.Decompress(compressed, 2));
        Assert.Equal(new byte[] { 0x7F }, DotMatrixRle.Decompress(new byte[] { 0x80, 0x00, 0x7F }, 1));
    }

    [Fact]
    public void Decompress_InvalidInput_ThrowsInvalidDataException()
    {
        // 字面量被截断
        Assert.Throws<InvalidDataException>(() => DotMatrixRle.Decompress(new byte[] { 0x05, 0x01, 0x02 }, 6));
        // 重复块缺少值字节
        Assert.Throws<InvalidDataException>(() => DotMatrixRle.Decompress(new byte[] { 0xFF }, 2));
        // 重复块超出预期长度（0xFE → 重复 3 次）
        Assert.Throws<InvalidDataException>(() => DotMatrixRle.Decompress(new byte[] { 0xFE, 0x11 }, 2));
        // 字面量超出预期长度
        Assert.Throws<InvalidDataException>(() => DotMatrixRle.Decompress(new byte[] { 0x01, 0x11, 0x22 }, 1));
        // 解压结果不足预期长度
        Assert.Throws<InvalidDataException>(() => DotMatrixRle.Decompress(new byte[] { 0x00, 0x11 }, 2));
        // 全为空操作但预期非空
        Assert.Throws<InvalidDataException>(() => DotMatrixRle.Decompress(new byte[] { 0x80 }, 1));
        // 负长度
        Assert.Throws<ArgumentOutOfRangeException>(() => DotMatrixRle.Decompress([0x00, 0x01], -1));
    }
}

public class AnimationCodeExporterTests
{
    private static AnimationProject BuildSmallProject()
    {
        var project = new AnimationProject(8, 2);
        var frame0 = project.Frames[0];
        frame0.DurationMs = 100;
        frame0.SetPixel(0, 0, true);
        frame0.SetPixel(2, 0, true);
        frame0.SetPixel(7, 0, true); // 行0 = 0xA1
        var frame1 = project.AddFrame(250);
        frame1.SetPixel(1, 1, true); // 行0 = 0x00, 行1 = 0x40
        return project;
    }

    [Fact]
    public void ExportHeader_Raw_ContainsSizeFrameCountDurationsAndPackedBytes()
    {
        var header = AnimationCodeExporter.ExportHeader(BuildSmallProject(),
            new AnimationCodeExportOptions { Format = AnimationCodeFormat.Raw, SymbolPrefix = "anim" });

        Assert.StartsWith("/*", header);
        Assert.Contains("#ifndef TOFONT_ANIMATION_ANIM_H", header);
        Assert.Contains("#define TOFONT_ANIMATION_ANIM_H", header);
        Assert.Contains("#define ANIM_WIDTH 8\n", header);
        Assert.Contains("#define ANIM_HEIGHT 2\n", header);
        Assert.Contains("#define ANIM_FRAME_COUNT 2\n", header);
        Assert.Contains("#define ANIM_ROW_STRIDE 1\n", header);
        Assert.Contains("#define ANIM_FRAME_BYTES 2\n", header);
        Assert.Contains("#define ANIM_TOTAL_DURATION_MS 350\n", header);
        Assert.Contains("static const uint16_t anim_frame_durations_ms[ANIM_FRAME_COUNT]", header);
        Assert.Contains("100, 250", header);
        Assert.Contains("static const uint8_t anim_frame_0[ANIM_FRAME_BYTES] = {", header);
        Assert.Contains("0xA1, 0x00", header);
        Assert.Contains("static const uint8_t anim_frame_1[ANIM_FRAME_BYTES] = {", header);
        Assert.Contains("0x00, 0x40", header);
        Assert.Contains("static const uint8_t *const anim_frames[ANIM_FRAME_COUNT]", header);
        Assert.Contains("anim_frame_0,", header);
        Assert.Contains("anim_frame_1\n", header);
        Assert.Contains("MSB-first", header);
        Assert.DoesNotContain("_rle", header);
        Assert.DoesNotContain("rle_decode", header);
        Assert.EndsWith("#endif /* TOFONT_ANIMATION_ANIM_H */\n", header);
    }

    [Fact]
    public void ExportHeader_Raw_Has16BytesPerDataLine()
    {
        var project = new AnimationProject(128, 2); // stride 16, 32 字节/帧
        project.Frames[0].SetPixel(127, 1, true);
        project.Frames[0].SetPixel(0, 0, true);

        var header = AnimationCodeExporter.ExportHeader(project);

        var start = header.IndexOf("static const uint8_t anim_frame_0[", StringComparison.Ordinal);
        var bodyStart = header.IndexOf("= {\n", start, StringComparison.Ordinal) + 4;
        var bodyEnd = header.IndexOf("};", bodyStart, StringComparison.Ordinal);
        var lines = header[bodyStart..bodyEnd].TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("    0x80, 0x00,", lines[0]);
        Assert.Equal(16, System.Text.RegularExpressions.Regex.Matches(lines[0], "0x[0-9A-F]{2}").Count);
        Assert.Equal(16, System.Text.RegularExpressions.Regex.Matches(lines[1], "0x[0-9A-F]{2}").Count);
        Assert.Contains("0x01", lines[1]); // x=127 → 行1 第16字节 bit0
    }

    [Fact]
    public void ExportHeader_Rle_ContainsCompressedArraysSizesAndDecoder()
    {
        var project = new AnimationProject(16, 2); // stride 2, 4 字节/帧
        project.Frames[0].SetPixel(0, 0, true);    // 行0 = 0x80,0x00 行1 = 0x00,0x00
        project.Frames[0].DurationMs = 80;
        project.AddFrame(120);

        var compressed0 = DotMatrixRle.CompressFrame(project.Frames[0]);
        Assert.Equal(new byte[] { 0x00, 0x80, 0xFE, 0x00 }, compressed0); // 字面量 0x80 + 3 个 0x00 重复
        var compressed1 = DotMatrixRle.CompressFrame(project.Frames[1]);
        Assert.Equal(new byte[] { 0xFD, 0x00 }, compressed1); // 4 个 0x00 → 一次重复

        var header = AnimationCodeExporter.ExportHeader(project, new AnimationCodeExportOptions
        {
            Format = AnimationCodeFormat.Rle,
            SymbolPrefix = "anim",
            IncludeDecoder = true
        });

        Assert.Contains("#define ANIM_FRAME_BYTES 4\n", header);
        Assert.Contains("#define ANIM_ROW_STRIDE 2\n", header);
        Assert.Contains("static const uint8_t anim_frame_0_rle[4] = {", header);
        Assert.Contains("0x00, 0x80, 0xFE, 0x00", header);
        Assert.Contains("static const uint8_t anim_frame_1_rle[2] = {", header);
        Assert.Contains("0xFD, 0x00", header); // 257 - 253 = 4 次重复
        Assert.Contains("static const uint8_t *const anim_frames_rle[ANIM_FRAME_COUNT]", header);
        Assert.Contains("anim_frame_0_rle,", header);
        Assert.Contains("static const uint16_t anim_frame_rle_sizes[ANIM_FRAME_COUNT]", header);
        Assert.Contains("4, 2", header);
        Assert.Contains("static inline int anim_rle_decode(const uint8_t *src, uint16_t src_len, uint8_t *dst, uint16_t dst_len)", header);
        Assert.Contains("257u - c", header);
        Assert.Contains("PackBits", header);
        Assert.EndsWith("#endif /* TOFONT_ANIMATION_ANIM_H */\n", header);

        var withoutDecoder = AnimationCodeExporter.ExportHeader(project, new AnimationCodeExportOptions
        {
            Format = AnimationCodeFormat.Rle,
            IncludeDecoder = false
        });
        Assert.DoesNotContain("anim_rle_decode", withoutDecoder);
        Assert.Contains("anim_frame_0_rle[4]", withoutDecoder);
    }

    [Fact]
    public void ExportHeader_CustomPrefix_IsSanitizedIntoValidIdentifiers()
    {
        var project = BuildSmallProject();
        project.AddFrame(75);
        var header = AnimationCodeExporter.ExportHeader(project, new AnimationCodeExportOptions
        {
            SymbolPrefix = " my-anim 2! ",
            Format = AnimationCodeFormat.Raw
        });

        Assert.Contains("#ifndef TOFONT_ANIMATION_MY_ANIM_2_H", header);
        Assert.Contains("#define MY_ANIM_2_WIDTH 8\n", header);
        Assert.Contains("#define MY_ANIM_2_FRAME_COUNT 3\n", header);
        Assert.Contains("my_anim_2_frame_durations_ms[MY_ANIM_2_FRAME_COUNT]", header);
        Assert.Contains("static const uint8_t my_anim_2_frame_2[MY_ANIM_2_FRAME_BYTES]", header);
        Assert.Contains("my_anim_2_frames[MY_ANIM_2_FRAME_COUNT]", header);
    }

    [Theory]
    [InlineData(null, "anim")]
    [InlineData("", "anim")]
    [InlineData("   ", "anim")]
    [InlineData("anim", "anim")]
    [InlineData("123abc", "_123abc")]
    [InlineData("a-b.c", "a_b_c")]
    [InlineData("字模", "anim")]
    [InlineData("_x_", "_x")]
    public void SanitizeIdentifier_ProducesValidCSymbol(string? input, string expected)
    {
        Assert.Equal(expected, AnimationCodeExporter.SanitizeIdentifier(input));
    }

    [Fact]
    public void ExportHeader_EmptyFrameSolidStillHasValidArray()
    {
        var project = new AnimationProject(24, 1); // stride 3, 3 字节
        var header = AnimationCodeExporter.ExportHeader(project, new AnimationCodeExportOptions { Format = AnimationCodeFormat.Rle });
        Assert.Contains("static const uint8_t anim_frame_0_rle[2] = {", header);
        Assert.Contains("0xFE, 0x00", header); // 257-254 = 3 次重复
        Assert.Contains("static const uint16_t anim_frame_durations_ms[ANIM_FRAME_COUNT]", header);
        Assert.Contains("100", header);
    }
}

public class AnimationProjectSerializerTests
{
    private static AnimationProject BuildProject()
    {
        var project = new AnimationProject(13, 9);
        project.DefaultFrameDurationMs = 90;
        project.Frames[0].DurationMs = 40;
        project.Frames[0].SetPixel(0, 0, true);
        project.Frames[0].SetPixel(12, 8, true);
        var f1 = project.AddFrame(250);
        f1.SetPixel(5, 4, true);
        f1.SetPixel(6, 4, true);
        var f2 = project.AddFrame(600);
        FrameEditor.DrawLine(f2, 0, 8, 12, 0, true);
        return project;
    }

    [Fact]
    public void Serialize_ProducesVersionedJsonWithMetadata()
    {
        var project = BuildProject();
        var json = AnimationProjectSerializer.Serialize(project);

        Assert.Contains("\"format\": \"tofont-animation\"", json);
        Assert.Contains("\"version\": 1", json);
        Assert.Contains("\"width\": 13", json);
        Assert.Contains("\"height\": 9", json);
        Assert.Contains("\"defaultFrameDurationMs\": 90", json);
        Assert.Contains("\"durationMs\": 40", json);
        Assert.Contains("\"durationMs\": 250", json);
        Assert.Contains("\"durationMs\": 600", json);
        Assert.Contains("\"data\": \"", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(3, doc.RootElement.GetProperty("frames").GetArrayLength());
    }

    [Fact]
    public void Deserialize_RoundTripsDimensionsDurationsAndPixels()
    {
        var original = BuildProject();
        var json = AnimationProjectSerializer.Serialize(original);

        var loaded = AnimationProjectSerializer.Deserialize(json);

        Assert.Equal(original.Width, loaded.Width);
        Assert.Equal(original.Height, loaded.Height);
        Assert.Equal(original.FrameCount, loaded.FrameCount);
        Assert.Equal(original.DefaultFrameDurationMs, loaded.DefaultFrameDurationMs);
        Assert.Equal(original.TotalDurationMs, loaded.TotalDurationMs);
        for (var i = 0; i < original.FrameCount; i++)
        {
            Assert.Equal(original.Frames[i].DurationMs, loaded.Frames[i].DurationMs);
            Assert.Equal(FramePacking.Pack(original.Frames[i]), FramePacking.Pack(loaded.Frames[i]));
            for (var y = 0; y < original.Height; y++)
            for (var x = 0; x < original.Width; x++)
                Assert.Equal(original.Frames[i].GetPixel(x, y), loaded.Frames[i].GetPixel(x, y));
        }
    }

    [Fact]
    public void SaveAndLoad_FileRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tofont_anim_{Guid.NewGuid():N}.json");
        try
        {
            var original = BuildProject();
            AnimationProjectSerializer.Save(original, path);

            Assert.True(File.Exists(path));
            var loaded = AnimationProjectSerializer.Load(path);

            Assert.Equal(13, loaded.Width);
            Assert.Equal(9, loaded.Height);
            Assert.Equal(3, loaded.FrameCount);
            Assert.Equal(original.TotalDurationMs, loaded.TotalDurationMs);
            Assert.True(loaded.Frames[2].GetPixel(0, 8));
            Assert.True(loaded.Frames[2].GetPixel(12, 0));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Deserialize_InvalidJson_ThrowsInvalidDataException()
    {
        Assert.Throws<InvalidDataException>(() => AnimationProjectSerializer.Deserialize(""));
        Assert.Throws<InvalidDataException>(() => AnimationProjectSerializer.Deserialize("   "));
        Assert.Throws<InvalidDataException>(() => AnimationProjectSerializer.Deserialize("not json at all"));
        Assert.Throws<InvalidDataException>(() => AnimationProjectSerializer.Deserialize("null"));
        Assert.Throws<InvalidDataException>(() => AnimationProjectSerializer.Deserialize("{}"));
    }

    [Theory]
    [InlineData("""{"format":"other","version":1,"width":8,"height":8,"frames":[{"durationMs":100,"data":"AAAAAAAAAAA="}]}""")]
    [InlineData("""{"format":"tofont-animation","version":2,"width":8,"height":8,"frames":[{"durationMs":100,"data":"AAAAAAAAAAA="}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":0,"height":8,"frames":[{"durationMs":100,"data":"AAAAAAAAAAA="}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":513,"height":8,"frames":[{"durationMs":100,"data":"AAAAAAAAAAA="}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"defaultFrameDurationMs":5,"frames":[{"durationMs":100,"data":"AAAAAAAAAAA="}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"frames":[]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"frames":[{"durationMs":1,"data":"AAAAAAAAAAA="}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"frames":[{"durationMs":100,"data":"AAAA"}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"frames":[{"durationMs":100,"data":"!!!"}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"frames":[{"durationMs":100,"data":""}]}""")]
    [InlineData("""{"format":"tofont-animation","version":1,"width":8,"height":8,"frames":[{"durationMs":100,"data":"AAAAAAAAAAAA"}]}""")]
    public void Deserialize_InvalidContent_ThrowsInvalidDataException(string json)
    {
        Assert.Throws<InvalidDataException>(() => AnimationProjectSerializer.Deserialize(json));
    }
}

public class AnimationTimelineTests
{
    private static AnimationTimeline CreateTimeline() => new(new[] { 100, 200, 50 });

    [Fact]
    public void TotalsAndStarts_AreCumulative()
    {
        var timeline = CreateTimeline();

        Assert.Equal(3, timeline.FrameCount);
        Assert.Equal(350, timeline.TotalDurationMs);
        Assert.Equal(0, timeline.GetFrameStartMs(0));
        Assert.Equal(100, timeline.GetFrameStartMs(1));
        Assert.Equal(300, timeline.GetFrameStartMs(2));
        Assert.Equal(100, timeline.GetDurationMs(0));
        Assert.Equal(200, timeline.GetDurationMs(1));
        Assert.Equal(50, timeline.GetDurationMs(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.GetFrameStartMs(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.GetDurationMs(-1));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(99, 0)]
    [InlineData(100, 1)]
    [InlineData(299, 1)]
    [InlineData(300, 2)]
    [InlineData(349, 2)]
    [InlineData(350, 0)]   // 循环回绕
    [InlineData(449, 0)]
    [InlineData(450, 1)]
    [InlineData(699, 2)]   // 699 % 350 = 349 → 末帧
    [InlineData(700, 0)]
    [InlineData(-50, 0)]
    public void GetFrameIndexAt_LoopMode_WrapsAround(long elapsedMs, int expectedFrame)
    {
        Assert.Equal(expectedFrame, CreateTimeline().GetFrameIndexAt(elapsedMs, loop: true));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(99, 0)]
    [InlineData(100, 1)]
    [InlineData(299, 1)]
    [InlineData(300, 2)]
    [InlineData(349, 2)]
    [InlineData(350, 2)]   // 非循环：停在末帧
    [InlineData(10000, 2)]
    [InlineData(-10, 0)]
    public void GetFrameIndexAt_NonLoopMode_ClampsToLastFrame(long elapsedMs, int expectedFrame)
    {
        Assert.Equal(expectedFrame, CreateTimeline().GetFrameIndexAt(elapsedMs, loop: false));
    }

    [Fact]
    public void NormalizeElapsed_HandlesLoopAndClamp()
    {
        var timeline = CreateTimeline();
        Assert.Equal(0, timeline.NormalizeElapsed(-5, true));
        Assert.Equal(10, timeline.NormalizeElapsed(360, true));
        Assert.Equal(0, timeline.NormalizeElapsed(350, true));
        Assert.Equal(349, timeline.NormalizeElapsed(350, false));
        Assert.Equal(349, timeline.NormalizeElapsed(long.MaxValue, false));
    }

    [Fact]
    public void AdvanceFrame_WrapsWhenLoopingAndClampsOtherwise()
    {
        Assert.Equal(1, AnimationTimeline.AdvanceFrame(0, 3, 1, true));
        Assert.Equal(0, AnimationTimeline.AdvanceFrame(2, 3, 1, true));
        Assert.Equal(2, AnimationTimeline.AdvanceFrame(0, 3, -1, true));
        Assert.Equal(2, AnimationTimeline.AdvanceFrame(0, 5, 7, true));
        Assert.Equal(3, AnimationTimeline.AdvanceFrame(0, 5, -7, true));

        Assert.Equal(2, AnimationTimeline.AdvanceFrame(2, 3, 1, false));
        Assert.Equal(0, AnimationTimeline.AdvanceFrame(0, 3, -1, false));
        Assert.Equal(2, AnimationTimeline.AdvanceFrame(1, 3, 9, false));

        Assert.Equal(0, AnimationTimeline.AdvanceFrame(0, 1, 5, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTimeline.AdvanceFrame(0, 0, 1, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTimeline.AdvanceFrame(3, 3, 1, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTimeline.AdvanceFrame(-1, 3, 1, false));
    }

    [Fact]
    public void Constructor_RejectsEmptyOrInvalidDurations()
    {
        Assert.Throws<ArgumentException>(() => new AnimationTimeline(Array.Empty<int>()));
        Assert.Throws<ArgumentNullException>(() => new AnimationTimeline((IReadOnlyList<int>)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationTimeline(new[] { 100, 5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationTimeline(new[] { 100, 70000 }));
    }

    [Fact]
    public void ProjectCreateTimeline_TracksFrameDurations()
    {
        var project = new AnimationProject(8, 8);
        project.Frames[0].DurationMs = 30;
        project.AddFrame(70);
        project.AddFrame(500);

        var timeline = project.CreateTimeline();

        Assert.Equal(project.FrameCount, timeline.FrameCount);
        Assert.Equal(600, timeline.TotalDurationMs);
        Assert.Equal(0, timeline.GetFrameIndexAt(29, loop: true));
        Assert.Equal(1, timeline.GetFrameIndexAt(30, loop: true));
        Assert.Equal(1, timeline.GetFrameIndexAt(30, loop: false));
        Assert.Equal(2, timeline.GetFrameIndexAt(599, loop: false));
        Assert.Equal(0, timeline.GetFrameIndexAt(600, loop: true));
        Assert.Equal(2, timeline.GetNextFrameIndex(1, loop: false));
    }
}

public class AnimationFrameRendererTests
{
    [Fact]
    public void Render_1to1_ProducesBgraPixelsInOrder()
    {
        var frame = new AnimationFrame(3, 2);
        frame.SetPixel(1, 0, true);

        var img = AnimationFrameRenderer.Render(frame, new FrameRenderOptions
        {
            Scale = 1,
            Background = 0,
            Foreground = 200
        });

        Assert.Equal(3, img.Width);
        Assert.Equal(2, img.Height);
        Assert.Equal(24, img.Pixels.Length);
        // 点亮像素 (1,0)：BGRA = (200,200,200,255)
        var lit = 4 * 1;
        Assert.Equal(200, img.Pixels[lit]);
        Assert.Equal(200, img.Pixels[lit + 1]);
        Assert.Equal(200, img.Pixels[lit + 2]);
        Assert.Equal(255, img.Pixels[lit + 3]);
        // 熄灭像素 (0,0)：BGRA = (0,0,0,255)
        Assert.Equal(0, img.Pixels[0]);
        Assert.Equal(0, img.Pixels[1]);
        Assert.Equal(0, img.Pixels[2]);
        Assert.Equal(255, img.Pixels[3]);
    }

    [Fact]
    public void Render_InvertSwapsBackgroundAndForeground()
    {
        var frame = new AnimationFrame(2, 1);
        frame.SetPixel(0, 0, true);

        var normal = AnimationFrameRenderer.Render(frame, new FrameRenderOptions { Scale = 1, Background = 10, Foreground = 240 });
        var inverted = AnimationFrameRenderer.Render(frame, new FrameRenderOptions { Scale = 1, Background = 10, Foreground = 240, Invert = true });

        Assert.Equal(240, normal.Pixels[0]);
        Assert.Equal(10, normal.Pixels[4]);
        Assert.Equal(10, inverted.Pixels[0]);
        Assert.Equal(240, inverted.Pixels[4]);
    }

    [Fact]
    public void Render_ScaleAndGrid_DrawsCellsAndCellBoundaries()
    {
        var frame = new AnimationFrame(2, 2);
        frame.SetPixel(0, 0, true);

        var img = AnimationFrameRenderer.Render(frame, new FrameRenderOptions
        {
            Scale = 4,
            Background = 0,
            Foreground = 255,
            Grid = 100,
            ShowGrid = true
        });

        Assert.Equal(8, img.Width);
        Assert.Equal(8, img.Height);
        Assert.Equal(8 * 8 * 4, img.Pixels.Length);
        uint Pixel(int x, int y) => (uint)(img.Pixels[(y * 8 + x) * 4] | img.Pixels[(y * 8 + x) * 4 + 1] << 8 |
                                          img.Pixels[(y * 8 + x) * 4 + 2] << 16 | img.Pixels[(y * 8 + x) * 4 + 3] << 24);

        // 点亮单元格 (0,0) 内部
        Assert.Equal(255u, Pixel(0, 0) & 0xFF);
        Assert.Equal(255u, Pixel(2, 1) & 0xFF);
        // 单元格右边/下边网格线 (x=3 / y=3)
        Assert.Equal(100u, Pixel(3, 1) & 0xFF);
        Assert.Equal(100u, Pixel(1, 3) & 0xFF);
        Assert.Equal(100u, Pixel(7, 7) & 0xFF);
        // 熄灭单元格
        Assert.Equal(0u, Pixel(4, 4) & 0xFF);

        var noGrid = AnimationFrameRenderer.Render(frame, new FrameRenderOptions
        {
            Scale = 4, Background = 0, Foreground = 255, ShowGrid = false
        });
        uint NoGridPixel(int x, int y) => (uint)noGrid.Pixels[(y * 8 + x) * 4];
        Assert.Equal(255u, NoGridPixel(3, 1));
        Assert.Equal(0u, NoGridPixel(7, 7));
    }

    [Fact]
    public void Render_ShowGridAtScale1_DoesNotOverwritePixels()
    {
        var frame = new AnimationFrame(4, 4);
        frame.SetPixel(0, 0, true);
        frame.SetPixel(1, 0, true);

        var img = AnimationFrameRenderer.Render(frame, new FrameRenderOptions
        {
            Scale = 1, Background = 0, Foreground = 255, Grid = 90, ShowGrid = true
        });

        Assert.Equal(255, img.Pixels[0]); // (0,0) 点亮
        Assert.Equal(255, img.Pixels[4]); // (1,0) 点亮
        Assert.Equal(0, img.Pixels[8]);   // (2,0) 熄灭，未被网格色覆盖
        Assert.DoesNotContain((byte)90, img.Pixels);
    }

    [Fact]
    public void Render_InvalidOptions_Throw()
    {
        var frame = new AnimationFrame(8, 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationFrameRenderer.Render(frame, new FrameRenderOptions { Scale = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationFrameRenderer.Render(frame, new FrameRenderOptions { Scale = 17 }));
        Assert.Throws<ArgumentNullException>(() => AnimationFrameRenderer.Render(null!, new FrameRenderOptions()));

        // 512×512 在 Scale=6 时 3072×3072 = 9,437,184 > 8,000,000 像素
        var big = new AnimationFrame(512, 512);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationFrameRenderer.Render(big, new FrameRenderOptions { Scale = 6 }));
    }

    [Fact]
    public void RenderThumbnail_FitsBoundsWithNearestSampling()
    {
        var frame = new AnimationFrame(100, 50);
        frame.SetPixel(97, 47, true); // 缩略图右下角 (39,19) 最近邻采样自 (97,47)
        frame.SetPixel(0, 0, true);

        var downscaled = AnimationFrameRenderer.RenderThumbnail(frame, 40, 40);
        Assert.Equal(40, downscaled.Width);
        Assert.Equal(20, downscaled.Height);
        Assert.Equal(40 * 20 * 4, downscaled.Pixels.Length);
        // 右下角像素来自源 (99,49)
        var last = downscaled.Pixels.Length - 4;
        Assert.Equal(255, downscaled.Pixels[last]);
        Assert.Equal(255, downscaled.Pixels[last + 3]);
        // 左上角像素来自源 (0,0)
        Assert.Equal(255, downscaled.Pixels[0]);
    }

    [Fact]
    public void RenderThumbnail_UpscalesSmallFramesAndRespectsInvert()
    {
        var frame = new AnimationFrame(16, 8);
        frame.SetPixel(0, 0, true);

        var upscaled = AnimationFrameRenderer.RenderThumbnail(frame, 48, 48);
        Assert.Equal(48, upscaled.Width);
        Assert.Equal(24, upscaled.Height);

        var inverted = AnimationFrameRenderer.RenderThumbnail(frame, 16, 8, invert: true);
        Assert.Equal(16, inverted.Width);
        Assert.Equal(8, inverted.Height);
        Assert.Equal(0, inverted.Pixels[0]);           // 反色后点亮像素为 0
        Assert.Equal(255, inverted.Pixels[4]);         // 背景为 255

        var tiny = new AnimationFrame(1, 1);
        var clamped = AnimationFrameRenderer.RenderThumbnail(tiny, 64, 64);
        Assert.Equal(AnimationFrameRenderer.MaxScale, clamped.Width);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationFrameRenderer.RenderThumbnail(frame, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationFrameRenderer.RenderThumbnail(frame, 10, 2000));
    }
}

public class AnimationTextStamperTests
{
    [Fact]
    public void Stamp_RasterizesTextIntoFrame_WithOptionalClear()
    {
        if (!OperatingSystem.IsWindows()) return;
        var frame = new AnimationFrame(64, 32);
        frame.SetPixel(63, 31, true);

        var count = AnimationTextStamper.Stamp(frame, "A", "Arial", 16, clearFrame: true);

        Assert.True(count > 0);
        Assert.True(frame.CountLitPixels() > 5);
        Assert.False(frame.GetPixel(63, 31)); // clearFrame 清空了旧像素

        // 在不清空的情况下贴入第二个字符，像素数应增加
        var before = frame.CountLitPixels();
        var second = AnimationTextStamper.Stamp(frame, "B", "Arial", 16, originX: 30, clearFrame: false);
        Assert.True(second > 0);
        Assert.True(frame.CountLitPixels() > before);
    }

    [Fact]
    public void Stamp_ClipsToCanvasBounds()
    {
        if (!OperatingSystem.IsWindows()) return;
        var frame = new AnimationFrame(8, 8);

        var count = AnimationTextStamper.Stamp(frame, "A", "Arial", 16, originX: -4, originY: -4);

        Assert.True(count > 0);
        // 不越界抛异常即可
        Assert.True(frame.Width == 8 && frame.Height == 8);
    }

    [Fact]
    public void Stamp_InvalidInputs_Throw()
    {
        if (!OperatingSystem.IsWindows()) return;
        var frame = new AnimationFrame(32, 32);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTextStamper.Stamp(frame, "A", "Arial", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTextStamper.Stamp(frame, "A", "Arial", 300));
        Assert.Throws<ArgumentException>(() => AnimationTextStamper.Stamp(frame, "A", " ", 16));
        Assert.Throws<ArgumentException>(() => AnimationTextStamper.Stamp(frame, "A", "DefinitelyNotInstalledFont_XYZ", 16));
    }
}
