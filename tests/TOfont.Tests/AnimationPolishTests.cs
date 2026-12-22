using System.Drawing;
using System.Drawing.Imaging;
using TOfont.Core.Animation;
using Xunit;

namespace TOfont.Tests;

public class AnimationHistoryTests
{
    [Fact]
    public void Reset_IsUndoBaseline_AndRecordEnablesUndo()
    {
        var project = new AnimationProject(8, 8);
        project.Frames[0].SetPixel(0, 0, true);
        var history = new AnimationHistory(10);

        history.Reset(project, 0);
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Null(history.UndoDescription);

        project.Frames[0].SetPixel(1, 1, true);
        history.Record(project, 0, "绘制");

        Assert.True(history.CanUndo);
        Assert.Equal("绘制", history.UndoDescription);
        Assert.Equal(1, history.UndoDepth);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void UndoAndRedo_RestoreIndependentSnapshots()
    {
        var project = new AnimationProject(8, 8);
        var history = new AnimationHistory(10);
        history.Reset(project, 0);

        project.Frames[0].SetPixel(2, 3, true);
        history.Record(project, 0, "画点");
        project.Frames[0].DurationMs = 250;
        history.Record(project, 0, "修改时长");

        var undone = history.Undo();
        Assert.NotNull(undone);
        Assert.Equal(100, undone!.Project.Frames[0].DurationMs);
        Assert.True(undone.Project.Frames[0].GetPixel(2, 3));
        Assert.True(history.CanUndo);
        Assert.True(history.CanRedo);
        Assert.Equal("修改时长", history.RedoDescription);

        // 修改恢复出的快照不应影响历史内部状态
        undone.Project.Frames[0].SetPixel(7, 7, true);
        var redone = history.Redo();
        Assert.NotNull(redone);
        Assert.Equal(250, redone!.Project.Frames[0].DurationMs);
        Assert.False(redone.Project.Frames[0].GetPixel(7, 7));
        Assert.False(history.CanRedo);

        var afterUndo = history.Undo();
        Assert.NotNull(afterUndo);
        Assert.Equal(100, afterUndo!.Project.Frames[0].DurationMs);
        Assert.True(afterUndo.Project.Frames[0].GetPixel(2, 3));
        Assert.False(afterUndo.Project.Frames[0].GetPixel(7, 7));

        var baseline = history.Undo();
        Assert.NotNull(baseline);
        Assert.Equal(100, baseline!.Project.Frames[0].DurationMs);
        Assert.False(baseline.Project.Frames[0].GetPixel(2, 3));
        Assert.False(baseline.Project.Frames[0].GetPixel(7, 7));
    }

    [Fact]
    public void UndoToInitial_ReturnsNullAtBottom()
    {
        var project = new AnimationProject(8, 8);
        var history = new AnimationHistory(10);
        history.Reset(project, 0, "初始状态");
        project.Frames[0].SetPixel(0, 0, true);
        history.Record(project, 0, "画点");

        var first = history.Undo();
        Assert.NotNull(first);
        Assert.False(first!.Project.Frames[0].GetPixel(0, 0));
        Assert.False(history.CanUndo);
        Assert.Null(history.Undo());
        Assert.True(history.CanRedo);
    }

    [Fact]
    public void Record_ClearsRedoStack()
    {
        var project = new AnimationProject(8, 8);
        var history = new AnimationHistory(10);
        history.Reset(project, 0);
        project.Frames[0].SetPixel(0, 0, true);
        history.Record(project, 0, "A");

        history.Undo();
        Assert.True(history.CanRedo);

        project.Frames[0].SetPixel(1, 0, true);
        history.Record(project, 0, "B");
        Assert.False(history.CanRedo);
        Assert.Null(history.Redo());
        Assert.Equal("B", history.UndoDescription);
    }

    [Fact]
    public void CapacityAndMaxBytes_TrimOldestStatesButKeepOne()
    {
        var project = new AnimationProject(8, 8);
        var byCapacity = new AnimationHistory(capacity: 3);
        byCapacity.Reset(project, 0);
        for (var i = 0; i < 4; i++)
        {
            project.Frames[0].SetPixel(i, 0, true);
            byCapacity.Record(project, 0, $"op{i}");
        }
        Assert.Equal(2, byCapacity.UndoDepth);

        // 8x8 帧占用约 264 字节（8 字节位图 + 256 估算开销）
        var byBytes = new AnimationHistory(capacity: 10, maxBytes: 600);
        byBytes.Reset(project, 0);
        project.Frames[0].SetPixel(5, 5, true);
        byBytes.Record(project, 0, "op1");
        project.Frames[0].SetPixel(6, 5, true);
        byBytes.Record(project, 0, "op2");

        Assert.Equal(1, byBytes.UndoDepth);
        Assert.Equal("op2", byBytes.UndoDescription);
        Assert.NotNull(byBytes.Undo());
        Assert.False(byBytes.CanUndo);
    }

    [Fact]
    public void CurrentIndex_IsClampedToFrameCount()
    {
        var project = new AnimationProject(8, 8);
        var history = new AnimationHistory(10);
        history.Reset(project, 99, "初始状态");
        project.AddFrame(60);
        project.Frames[1].SetPixel(0, 0, true);
        history.Record(project, 99, "第二帧");

        var undone = history.Undo();
        Assert.NotNull(undone);
        Assert.Equal(0, undone!.CurrentIndex);

        var redone = history.Redo();
        Assert.NotNull(redone);
        Assert.Equal(1, redone!.CurrentIndex);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationHistory(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationHistory(10, 0));
    }

    [Fact]
    public void DefaultFrameDurationMs_ValidatesRangeAndUsedByAddFrame()
    {
        var project = new AnimationProject(8, 8);
        project.DefaultFrameDurationMs = 250;
        Assert.Equal(250, project.AddFrame().DurationMs);

        Assert.Throws<ArgumentOutOfRangeException>(() => project.DefaultFrameDurationMs = 5);
        Assert.Throws<ArgumentOutOfRangeException>(() => project.DefaultFrameDurationMs = 60001);
        Assert.Equal(250, project.DefaultFrameDurationMs);
    }
}

public class AnimationRendererOnionSkinTests
{
    private static byte GrayAt(BgraImage image, int x, int y)
    {
        var offset = (y * image.Width + x) * 4;
        return image.Pixels[offset]; // BGRA 各通道相同
    }

    [Fact]
    public void Render_OnionPixelsBehindCurrentAndAboveBackground()
    {
        var current = new AnimationFrame(4, 2);
        current.SetPixel(0, 0, true);
        current.SetPixel(1, 0, true);
        var previous = new AnimationFrame(4, 2);
        previous.SetPixel(0, 0, true);
        previous.SetPixel(2, 0, true);

        var image = AnimationFrameRenderer.Render(current, new FrameRenderOptions
        {
            Scale = 2,
            Background = 18,
            Foreground = 250,
            OnionFrame = previous,
            OnionSkin = 80,
            ShowGrid = false
        });

        // 2x 放大：格 (0,0) 当前帧覆盖洋葱皮；格 (2,0) 仅洋葱皮；格 (3,1) 背景
        Assert.Equal(250, GrayAt(image, 0, 0));
        Assert.Equal(80, GrayAt(image, 4, 0));
        Assert.Equal(18, GrayAt(image, 6, 2));
    }

    [Fact]
    public void Render_InvertDoesNotSwapOnionGray()
    {
        var current = new AnimationFrame(2, 2);
        var previous = new AnimationFrame(2, 2);
        previous.SetPixel(1, 1, true);

        var image = AnimationFrameRenderer.Render(current, new FrameRenderOptions
        {
            Scale = 1,
            Invert = true,
            Background = 10,
            Foreground = 240,
            OnionFrame = previous,
            OnionSkin = 90
        });

        Assert.Equal(240, GrayAt(image, 0, 0)); // 反色背景
        Assert.Equal(90, GrayAt(image, 1, 1));  // 洋葱皮保持指定灰度
    }

    [Fact]
    public void Render_MismatchedOnionFrameSize_Throws()
    {
        var current = new AnimationFrame(4, 4);
        var wrong = new AnimationFrame(2, 2);
        var ex = Assert.Throws<ArgumentException>(() => AnimationFrameRenderer.Render(current,
            new FrameRenderOptions { OnionFrame = wrong }));
        Assert.Contains("洋葱皮", ex.Message);
    }
}

public class AnimationTextStamperCenteredTests
{
    private static (int MinX, int MinY, int MaxX, int MaxY) LitBounds(AnimationFrame frame)
    {
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;
        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
        {
            if (!frame.GetPixel(x, y)) continue;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }
        return (minX, minY, maxX, maxY);
    }

    [Fact]
    public void StampCentered_CentersVisibleGlyphBounds()
    {
        var reference = new AnimationFrame(128, 64);
        var countRef = AnimationTextStamper.Stamp(reference, "A", "Arial", 16, clearFrame: true);
        var referenceBounds = LitBounds(reference);
        var referenceWidth = referenceBounds.MaxX - referenceBounds.MinX + 1;
        var referenceHeight = referenceBounds.MaxY - referenceBounds.MinY + 1;

        var frame = new AnimationFrame(128, 64);
        var count = AnimationTextStamper.StampCentered(frame, "A", "Arial", 16);
        var bounds = LitBounds(frame);
        var width = bounds.MaxX - bounds.MinX + 1;
        var height = bounds.MaxY - bounds.MinY + 1;

        Assert.Equal(countRef, count);
        Assert.Equal(referenceWidth, width);
        Assert.Equal(referenceHeight, height);
        var centerX = (bounds.MinX + bounds.MaxX) / 2.0;
        var centerY = (bounds.MinY + bounds.MaxY) / 2.0;
        Assert.InRange(centerX, 128 / 2.0 - 1, 128 / 2.0 + 1);
        Assert.InRange(centerY, 64 / 2.0 - 1, 64 / 2.0 + 1);
    }

    [Fact]
    public void StampCentered_OffsetShiftsPixelsAndClearFrameFalseKeepsContent()
    {
        var baseFrame = new AnimationFrame(128, 64);
        AnimationTextStamper.StampCentered(baseFrame, "Hi", "Arial", 16);
        var baseBounds = LitBounds(baseFrame);

        var shifted = new AnimationFrame(128, 64);
        AnimationTextStamper.StampCentered(shifted, "Hi", "Arial", 16, offsetX: 7, offsetY: -4);
        var shiftedBounds = LitBounds(shifted);
        Assert.Equal(baseBounds.MinX + 7, shiftedBounds.MinX);
        Assert.Equal(baseBounds.MinY - 4, shiftedBounds.MinY);
        Assert.Equal(baseBounds.MaxX + 7, shiftedBounds.MaxX);
        Assert.Equal(baseBounds.MaxY - 4, shiftedBounds.MaxY);

        var keep = new AnimationFrame(128, 64);
        keep.SetPixel(0, 63, true);
        AnimationTextStamper.StampCentered(keep, "A", "Arial", 16, clearFrame: false);
        Assert.True(keep.GetPixel(0, 63));
        Assert.True(keep.CountLitPixels() > 1);
    }

    [Fact]
    public void StampCentered_EmptyTextAndInvalidInputs()
    {
        var frame = new AnimationFrame(32, 16);
        frame.SetPixel(1, 1, true);
        Assert.Equal(0, AnimationTextStamper.StampCentered(frame, "", "Arial", 16, clearFrame: true));
        Assert.Equal(0, frame.CountLitPixels());

        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTextStamper.StampCentered(frame, "A", "Arial", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationTextStamper.StampCentered(frame, "A", "Arial", 300));
        Assert.Throws<ArgumentException>(() => AnimationTextStamper.StampCentered(frame, "A", " ", 16));
        Assert.Throws<ArgumentException>(() => AnimationTextStamper.StampCentered(frame, "A", "DefinitelyNotInstalledFont_XYZ", 16));
    }
}

public class AnimationImageExporterTests
{
    [Fact]
    public void EncodePng_RespectsScaleInvertAndPixels()
    {
        var frame = new AnimationFrame(8, 4);
        frame.SetPixel(1, 2, true);

        var normal = AnimationImageExporter.EncodePng(frame, scale: 2);
        using (var ms = new MemoryStream(normal))
        using (var img = new Bitmap(ms))
        {
            Assert.Equal(16, img.Width);
            Assert.Equal(8, img.Height);
            Assert.Equal(Color.Black.ToArgb(), img.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.White.ToArgb(), img.GetPixel(2, 4).ToArgb());
            Assert.Equal(Color.White.ToArgb(), img.GetPixel(3, 5).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), img.GetPixel(4, 4).ToArgb());
        }

        var inverted = AnimationImageExporter.EncodePng(frame, scale: 1, invert: true);
        using (var ms = new MemoryStream(inverted))
        using (var img = new Bitmap(ms))
        {
            Assert.Equal(Color.White.ToArgb(), img.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), img.GetPixel(1, 2).ToArgb());
        }
    }

    [Fact]
    public void EncodePng_InvalidScaleOrTooManyPixelsThrows()
    {
        var frame = new AnimationFrame(8, 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationImageExporter.EncodePng(frame, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationImageExporter.EncodePng(frame, 17));

        var big = new AnimationFrame(512, 512);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationImageExporter.EncodePng(big, 8));
    }

    [Fact]
    public void EncodeGif_TwoFrames_DecodesWithGdiPlus()
    {
        var project = new AnimationProject(8, 4);
        project.Frames[0].SetPixel(0, 0, true);
        project.Frames[0].DurationMs = 120;
        var second = project.AddFrame(250);
        second.SetPixel(7, 3, true);

        var bytes = AnimationImageExporter.EncodeGif(project);
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(bytes, 0, 6));
        Assert.Equal((byte)0x3B, bytes[^1]);

        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms);
        Assert.Equal(8, img.Width);
        Assert.Equal(4, img.Height);
        Assert.Equal(2, img.GetFrameCount(FrameDimension.Time));
        var delays = img.GetPropertyItem(0x5100)?.Value;
        Assert.NotNull(delays);
        Assert.Equal(12, BitConverter.ToInt32(delays!, 0));
        Assert.Equal(25, BitConverter.ToInt32(delays, 4));

        img.SelectActiveFrame(FrameDimension.Time, 0);
        using (var frame0 = new Bitmap(img))
        {
            Assert.Equal(Color.White.ToArgb(), frame0.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), frame0.GetPixel(7, 3).ToArgb());
        }
        img.SelectActiveFrame(FrameDimension.Time, 1);
        using (var frame1 = new Bitmap(img))
        {
            Assert.Equal(Color.Black.ToArgb(), frame1.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.White.ToArgb(), frame1.GetPixel(7, 3).ToArgb());
        }
    }

    [Fact]
    public void EncodeGif_InvertedPaletteAndNoLoop()
    {
        var project = new AnimationProject(4, 2);
        project.Frames[0].SetPixel(0, 0, true);

        var bytes = AnimationImageExporter.EncodeGif(project, invert: true, loop: false);
        var ascii = System.Text.Encoding.ASCII.GetString(bytes);
        Assert.DoesNotContain("NETSCAPE2.0", ascii);

        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms);
        img.SelectActiveFrame(FrameDimension.Time, 0);
        using var bmp = new Bitmap(img);
        Assert.Equal(Color.Black.ToArgb(), bmp.GetPixel(0, 0).ToArgb());
        Assert.Equal(Color.White.ToArgb(), bmp.GetPixel(3, 1).ToArgb());
    }

    [Fact]
    public void EncodeGif_LargePatternExercisesDictionaryGrowthAndClear()
    {
        const int width = 128;
        const int height = 64;
        var project = new AnimationProject(width, height);
        var frame = project.Frames[0];
        uint state = 0x12345678u;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            state = state * 1664525u + 1013904223u;
            if ((state & 0x7) < 4)
                frame.SetPixel(x, y, true);
        }

        var bytes = AnimationImageExporter.EncodeGif(project, loop: false);
        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms);
        Assert.Equal(1, img.GetFrameCount(FrameDimension.Time));
        img.SelectActiveFrame(FrameDimension.Time, 0);
        using var bmp = new Bitmap(img);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var expected = frame.GetPixel(x, y) ? Color.White.ToArgb() : Color.Black.ToArgb();
            Assert.Equal(expected, bmp.GetPixel(x, y).ToArgb());
        }
    }

    [Fact]
    public void EncodeGif_MidpointDelaysRoundAwayFromZero()
    {
        var project = new AnimationProject(4, 2);
        project.Frames[0].DurationMs = 25;
        project.AddFrame(45);

        var bytes = AnimationImageExporter.EncodeGif(project, loop: false);
        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms);
        var delays = img.GetPropertyItem(0x5100)?.Value;
        Assert.NotNull(delays);
        Assert.Equal(3, BitConverter.ToInt32(delays!, 0));
        Assert.Equal(5, BitConverter.ToInt32(delays, 4));
    }

    [Fact]
    public void EncodeGif_InvalidArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => AnimationImageExporter.EncodeGif(null!));
        Assert.Throws<ArgumentNullException>(() => AnimationImageExporter.EncodePng(null!));
    }
}
