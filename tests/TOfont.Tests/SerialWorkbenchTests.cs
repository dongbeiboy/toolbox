using System.Globalization;
using System.Text;
using System.Text.Json;
using SkiaSharp;
using TOfont.Core.Serial;
using Xunit;

namespace TOfont.Tests;

#region 录制 / 回放

public class SerialRecordingTests : IDisposable
{
    private readonly string _tempDir;

    public SerialRecordingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tofont-serial-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Recorder_RollsSegments_AndLoadMergesThem()
    {
        var basePath = Path.Combine(_tempDir, "session.jsonl");
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        using (var recorder = new SerialRecorder())
        {
            recorder.Start(basePath, maxSegmentBytes: 600, startedAt: start);
            Assert.True(recorder.IsRecording);

            var payload = new byte[40];
            for (var i = 0; i < payload.Length; i++) payload[i] = (byte)i;
            for (var i = 0; i < 12; i++)
            {
                var dir = i % 2 == 0 ? SerialDirection.Rx : SerialDirection.Tx;
                Assert.True(recorder.Record(dir, payload, 0, payload.Length,
                    start.AddMilliseconds(i * 25)));
            }

            Assert.Equal(12, recorder.RecordedChunks);
            Assert.Equal(12L * 40, recorder.RecordedDataBytes);
            Assert.True(recorder.SegmentFiles.Count > 1, "应自动分卷");
            Assert.Equal("session.jsonl", Path.GetFileName(recorder.SegmentFiles[0]));
            Assert.Equal("session.part001.jsonl", Path.GetFileName(recorder.SegmentFiles[1]));
            recorder.Stop();
            Assert.False(recorder.IsRecording);
            Assert.False(recorder.Record(SerialDirection.Rx, payload, 0, payload.Length));
        }

        var lines = File.ReadAllLines(basePath, Encoding.UTF8);
        Assert.Contains("\"type\":\"header\"", lines[0]);
        Assert.Contains("\"format\":\"TOfont.SerialRecording\"", lines[0]);
        Assert.Contains("\"version\":1", lines[0]);

        var loaded = SerialRecordingFormat.Load(basePath);
        Assert.Equal(SerialRecordingFormat.FormatName, loaded.Format);
        Assert.Equal(1, loaded.Version);
        Assert.Equal(start, loaded.StartedAt);
        Assert.NotNull(loaded.EndedAt);
        Assert.Equal(12, loaded.Chunks.Count);
        Assert.Equal(6, loaded.RxChunkCount);
        Assert.Equal(6, loaded.TxChunkCount);
        Assert.Equal(12L * 40, loaded.TotalDataBytes);
        Assert.True(loaded.Files.Count > 1);
        Assert.Equal(0, loaded.SkippedLines);
        Assert.Equal(0, loaded.Chunks[0].TimeMs, 3);
        Assert.Equal(275, loaded.Chunks[^1].TimeMs, 3);
        Assert.Equal(SerialDirection.Tx, loaded.Chunks[1].Direction);
        Assert.Equal(40, loaded.Chunks[5].Data.Length);
        Assert.Equal((byte)39, loaded.Chunks[5].Data[39]);
    }

    [Fact]
    public void Recorder_TimestampsAreRelativeToStart_AndCanLoadSingleSegment()
    {
        var basePath = Path.Combine(_tempDir, "single");
        var baseTime = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
        using (var recorder = new SerialRecorder())
        {
            recorder.Start(basePath, 1024, startedAt: baseTime);
            Assert.True(recorder.Record(SerialDirection.Rx, [0xAA, 0x55], 0, 2, baseTime.AddMilliseconds(12.5)));
            Assert.True(recorder.Record(SerialDirection.Tx, [0x01, 0x02, 0x03], 0, 3, baseTime.AddMilliseconds(100)));
            recorder.Stop();
        }

        var actualFile = basePath + ".jsonl";
        Assert.True(File.Exists(actualFile));
        var loaded = SerialRecordingFormat.Load(actualFile);
        Assert.Equal(2, loaded.Chunks.Count);
        Assert.Equal(12.5, loaded.Chunks[0].TimeMs, 3);
        Assert.Equal(100, loaded.Chunks[1].TimeMs, 3);
        Assert.Equal([0xAA, 0x55], loaded.Chunks[0].Data);
        Assert.Equal(SerialDirection.Tx, loaded.Chunks[1].Direction);
    }

    [Fact]
    public void Recorder_StartValidatesArguments()
    {
        using var recorder = new SerialRecorder();
        Assert.Throws<ArgumentException>(() => recorder.Start(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => recorder.Start(Path.Combine(_tempDir, "x"), 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => recorder.Record(SerialDirection.Rx, new byte[2], 1, 5));
    }

    [Fact]
    public void Format_SaveAndLoad_RoundTripsAndSkipsCorruptLines()
    {
        var recording = new SerialRecording
        {
            StartedAt = new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.Zero),
            EndedAt = new DateTimeOffset(2026, 2, 3, 4, 5, 7, TimeSpan.Zero),
            MaxSegmentBytes = 2048
        };
        recording.Chunks.Add(new SerialRecordChunk
        {
            TimeMs = 10, Timestamp = recording.StartedAt.AddMilliseconds(10),
            Direction = SerialDirection.Rx, Data = [0x11, 0x22]
        });
        recording.Chunks.Add(new SerialRecordChunk
        {
            TimeMs = 20, Timestamp = recording.StartedAt.AddMilliseconds(20),
            Direction = SerialDirection.Tx, Data = [0x33]
        });

        var path = Path.Combine(_tempDir, "saved.jsonl");
        SerialRecordingFormat.Save(recording, path);
        var loaded = SerialRecordingFormat.Load(path);
        Assert.Equal(2, loaded.Chunks.Count);
        Assert.Equal([0x11, 0x22], loaded.Chunks[0].Data);
        Assert.Equal(SerialDirection.Tx, loaded.Chunks[1].Direction);
        Assert.Equal(recording.StartedAt, loaded.StartedAt);
        Assert.Equal(recording.EndedAt, loaded.EndedAt);

        // 追加一行损坏数据，加载时应跳过而不是崩溃
        File.AppendAllText(path, "{not-json\n");
        File.AppendAllText(path, "{\"type\":\"chunk\",\"t\":30,\"dir\":\"rx\",\"hex\":\"ZZ\"}\n");
        File.AppendAllText(path, "{\"type\":\"chunk\",\"t\":1e300,\"dir\":\"rx\",\"hex\":\"AA\"}\n");
        File.AppendAllText(path, "{\"type\":\"chunk\",\"t\":-5,\"dir\":\"rx\",\"hex\":\"BB\"}\n");
        var tolerant = SerialRecordingFormat.Load(path);
        Assert.Equal(2, tolerant.Chunks.Count);
        Assert.Equal(4, tolerant.SkippedLines);
    }

    [Fact]
    public void Recorder_FooterCountsChunksInEachSegment()
    {
        var basePath = Path.Combine(_tempDir, "footer.jsonl");
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using (var recorder = new SerialRecorder())
        {
            recorder.Start(basePath, maxSegmentBytes: 600, startedAt: start);
            var payload = new byte[40];
            for (var i = 0; i < 12; i++)
                Assert.True(recorder.Record(SerialDirection.Rx, payload, 0, payload.Length,
                    start.AddMilliseconds(i * 10)));
            recorder.Stop();

            foreach (var file in recorder.SegmentFiles)
            {
                var lines = File.ReadAllLines(file, Encoding.UTF8);
                var chunkCount = lines.Count(l => l.Contains("\"type\":\"chunk\""));
                var footer = lines.Last(l => l.Contains("\"type\":\"footer\""));
                using var doc = JsonDocument.Parse(footer);
                Assert.Equal(chunkCount, doc.RootElement.GetProperty("chunks").GetInt32());
            }
        }
    }

    [Fact]
    public void Format_Load_RejectsMissingOrForeignHeader()
    {
        var missing = Path.Combine(_tempDir, "missing.jsonl");
        Assert.Throws<FileNotFoundException>(() => SerialRecordingFormat.Load(missing));

        var bad = Path.Combine(_tempDir, "bad.jsonl");
        File.WriteAllText(bad, "{\"type\":\"chunk\",\"t\":1,\"dir\":\"rx\",\"hex\":\"AA\"}\n");
        Assert.Throws<InvalidDataException>(() => SerialRecordingFormat.Load(bad));

        var foreign = Path.Combine(_tempDir, "foreign.jsonl");
        File.WriteAllText(foreign,
            "{\"type\":\"header\",\"format\":\"Other\",\"version\":1,\"startedAt\":\"2026-01-01T00:00:00Z\"}\n");
        Assert.Throws<InvalidDataException>(() => SerialRecordingFormat.Load(foreign));
    }

    [Fact]
    public void Replayer_SupportsAdvanceSpeedPauseStepAndReset()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var chunks = new[]
        {
            new SerialRecordChunk { TimeMs = 300, Timestamp = t0.AddMilliseconds(300), Direction = SerialDirection.Tx, Data = [3] },
            new SerialRecordChunk { TimeMs = 0, Timestamp = t0, Direction = SerialDirection.Rx, Data = [0] },
            new SerialRecordChunk { TimeMs = 100, Timestamp = t0.AddMilliseconds(100), Direction = SerialDirection.Rx, Data = [1] },
            new SerialRecordChunk { TimeMs = 100, Timestamp = t0.AddMilliseconds(100), Direction = SerialDirection.Tx, Data = [2] }
        };
        var replayer = new RecordingReplayer(chunks);
        Assert.Equal(300, replayer.DurationMs, 3);
        Assert.Equal(0, replayer.PositionMs, 3);

        var first = replayer.Advance(50);
        Assert.Single(first);
        Assert.Equal([0], first[0].Data);
        Assert.Equal(1, replayer.NextIndex);

        var second = replayer.Advance(60);
        Assert.Equal(2, second.Count);
        Assert.Equal([1], second[0].Data);
        Assert.Equal([2], second[1].Data);
        Assert.Equal(110, replayer.PositionMs, 3);

        replayer.IsPaused = true;
        Assert.Empty(replayer.Advance(1000));
        Assert.Equal(110, replayer.PositionMs, 3);

        replayer.IsPaused = false;
        replayer.Speed = 2.0;
        Assert.Empty(replayer.Advance(50)); // 110 + 100 = 210
        Assert.Equal(210, replayer.PositionMs, 3);

        var last = replayer.Advance(45); // 210 + 90 = 300
        Assert.Single(last);
        Assert.Equal([3], last[0].Data);
        Assert.True(replayer.IsFinished);
        Assert.Equal(1.0, replayer.Progress, 3);
        Assert.Empty(replayer.Advance(100));
        Assert.Throws<ArgumentOutOfRangeException>(() => replayer.Speed = 0);

        replayer.Reset();
        Assert.False(replayer.IsFinished);
        Assert.Equal(0, replayer.PositionMs, 3);
        replayer.IsPaused = true;
        var stepped = replayer.StepNext();
        Assert.NotNull(stepped);
        Assert.Equal([0], stepped!.Data);
        Assert.Equal(0, replayer.PositionMs, 3);
        Assert.Equal([1], replayer.StepNext()!.Data);
        Assert.Equal(100, replayer.PositionMs, 3);
    }
}

#endregion

#region 帧解析

public class FrameParserTests
{
    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    [Fact]
    public void Delimiter_HandlesSplitAndMultipleFrames()
    {
        var parser = new FrameParser(FrameParserConfig.CreateDelimiter("\\r\\n"));
        Assert.Empty(parser.Feed(Ascii("hel"), 0));
        Assert.Empty(parser.Feed(Ascii("lo\r"), 1));

        var frames = parser.Feed(Ascii("\nworld\r\n"), 2);
        Assert.Equal(2, frames.Count);
        Assert.Equal(Ascii("hello\r\n"), frames[0].Raw);
        Assert.Equal(Ascii("hello"), frames[0].Payload);
        Assert.True(frames[0].Valid);
        Assert.Equal(Ascii("world\r\n"), frames[1].Raw);
        Assert.Equal(Ascii("world"), frames[1].Payload);
        Assert.Equal(0, parser.BufferedBytes);

        // 只剩不完整帧
        Assert.Empty(parser.Feed(Ascii("tail\r"), 3));
        Assert.Equal(5, parser.BufferedBytes);
    }

    [Fact]
    public void Delimiter_EscapesAndOverflow()
    {
        Assert.Equal([0x0D, 0x0A], FrameParserConfig.ParseDelimiterText("\\r\\n"));
        Assert.Equal([0xAA, 0x55], FrameParserConfig.ParseDelimiterText("\\xAA\\x55"));
        Assert.Equal(Ascii("AB"), FrameParserConfig.ParseDelimiterText("AB"));
        Assert.Equal([0x00, 0x5C], FrameParserConfig.ParseDelimiterText("\\0\\\\"));

        var config = FrameParserConfig.CreateDelimiter("\\n");
        config.MaxFrameLength = 8;
        var parser = new FrameParser(config);
        var frames = parser.Feed(Ascii("123456789"), 0);
        Assert.Single(frames);
        Assert.False(frames[0].Valid);
        Assert.Contains("分隔符", frames[0].Error);
        Assert.Equal(0, parser.BufferedBytes);
        Assert.Equal(9, parser.DiscardedBytes);
    }

    [Fact]
    public void FixedLength_EmitsFramesAcrossChunks()
    {
        var parser = new FrameParser(FrameParserConfig.CreateFixedLength(3));
        Assert.Empty(parser.Feed([1, 2], 0));
        var frames = parser.Feed([3, 4, 5, 6, 7], 1);
        Assert.Equal(2, frames.Count);
        Assert.Equal([1, 2, 3], frames[0].Raw);
        Assert.Equal([4, 5, 6], frames[1].Raw);
        Assert.Equal(1, parser.BufferedBytes);
        var tail = parser.Feed([8, 9], 2);
        Assert.Single(tail);
        Assert.Equal([7, 8, 9], tail[0].Raw);
    }

    [Fact]
    public void LengthField_BigEndianIncludingHeader()
    {
        var parser = new FrameParser(FrameParserConfig.CreateLengthField(0, 2, littleEndian: false, includesHeader: true));
        Assert.Empty(parser.Feed([0x00], 0));
        Assert.Empty(parser.Feed([0x04, 0xAA], 1));
        var frames = parser.Feed([0xBB], 2);
        Assert.Single(frames);
        Assert.Equal([0x00, 0x04, 0xAA, 0xBB], frames[0].Raw);
        Assert.Equal([0xAA, 0xBB], frames[0].Payload);
        Assert.Equal(4, frames[0].LengthFieldValue);
        Assert.True(frames[0].Valid);
    }

    [Fact]
    public void LengthField_LittleEndianWithOffsetAndAdjustment()
    {
        var config = FrameParserConfig.CreateLengthField(1, 2, littleEndian: true,
            includesHeader: false, adjustment: -1);
        var parser = new FrameParser(config);
        // 头 3 字节：AA 03 00 => value=3；总长 = 3 + 3 - 1 = 5；载荷 2 字节
        var frames = parser.Feed([0xAA, 0x03, 0x00, 0x11, 0x22], 0);
        Assert.Single(frames);
        Assert.Equal(5, frames[0].Raw.Length);
        Assert.Equal([0x11, 0x22], frames[0].Payload);
        Assert.Equal(3, frames[0].LengthFieldValue);
    }

    [Fact]
    public void LengthField_InvalidLengthIsReportedAndDoesNotStall()
    {
        var parser = new FrameParser(FrameParserConfig.CreateLengthField(0, 2, littleEndian: false, includesHeader: true));
        var frames = parser.Feed([0x00, 0x01, 0x00, 0x04, 0x12, 0x34], 0);
        // 第一帧长度字段=1 < 头部 2 → 无效帧；随后 00 04 12 34 是合法帧
        Assert.Equal(2, frames.Count);
        Assert.False(frames[0].Valid);
        Assert.Contains("非法", frames[0].Error);
        Assert.Equal([0x00, 0x01], frames[0].Raw);
        Assert.True(frames[1].Valid);
        Assert.Equal([0x00, 0x04, 0x12, 0x34], frames[1].Raw);
        Assert.Equal([0x12, 0x34], frames[1].Payload);
    }

    [Fact]
    public void IdleGap_SplitsOnTimestampGapAndTick()
    {
        var parser = new FrameParser(FrameParserConfig.CreateIdleGap(20));
        Assert.Empty(parser.Feed([1, 2, 3], 0));
        Assert.Empty(parser.Tick(10));
        var frames = parser.Tick(25);
        Assert.Single(frames);
        Assert.Equal([1, 2, 3], frames[0].Raw);

        // 新数据到来时与上次间隔超时，也会先吐出旧帧
        Assert.Empty(parser.Feed([4, 5], 100));
        var flushed = parser.Feed([6], 130);
        Assert.Single(flushed);
        Assert.Equal([4, 5], flushed[0].Raw);
        Assert.Equal(1, parser.BufferedBytes);
        var final = parser.Tick(150);
        Assert.Single(final);
        Assert.Equal([6], final[0].Raw);
    }

    [Fact]
    public void ModbusRtu_CrcKnownValueAndIdleDetection()
    {
        // 01 03 00 00 00 0A 的 CRC 为 0xCDC5（低字节先发 C5 CD）
        var request = new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD };
        Assert.Equal(0xCDC5, ModbusCrc16.Compute(request.AsSpan(0, 6)));

        var parser = new FrameParser(FrameParserConfig.CreateModbusRtu(10));
        Assert.Empty(parser.Feed(request, 0));
        Assert.Empty(parser.Tick(5));
        var frames = parser.Tick(11);
        Assert.Single(frames);
        Assert.True(frames[0].Valid);
        Assert.True(frames[0].ChecksumValid);
        Assert.Equal(request, frames[0].Raw);
        Assert.Contains("0xCDC5", frames[0].Detail);
    }

    [Fact]
    public void ModbusRtu_BadCrcAndShortFramesAreInvalid()
    {
        var bad = new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0x00, 0x00 };
        var parser = new FrameParser(FrameParserConfig.CreateModbusRtu(10));
        Assert.Empty(parser.Feed(bad, 0));
        var frames = parser.Tick(20);
        Assert.Single(frames);
        Assert.False(frames[0].Valid);
        Assert.False(frames[0].ChecksumValid);
        Assert.Contains("CRC", frames[0].Error);

        var shortFrames = parser.Feed([0x01, 0x03], 30);
        Assert.Empty(shortFrames);
        var shortResult = parser.Tick(50);
        Assert.Single(shortResult);
        Assert.False(shortResult[0].Valid);
        Assert.False(shortResult[0].ChecksumValid);
        Assert.Contains("过短", shortResult[0].Error);
    }

    [Fact]
    public void Config_ValidationRejectsInvalidValues()
    {
        Assert.Throws<ArgumentException>(() => new FrameParser(FrameParserConfig.CreateDelimiter("")));
        Assert.Throws<ArgumentException>(() => new FrameParser(FrameParserConfig.CreateFixedLength(0)));
        Assert.Throws<ArgumentException>(() => new FrameParser(FrameParserConfig.CreateLengthField(-1, 2, false)));
        Assert.Throws<ArgumentException>(() => new FrameParser(FrameParserConfig.CreateLengthField(0, 3, false)));
        Assert.Throws<ArgumentException>(() => new FrameParser(FrameParserConfig.CreateIdleGap(0)));
        Assert.Throws<ArgumentException>(() => new FrameParser(FrameParserConfig.CreateModbusRtu(-5)));
    }
}

#endregion

#region 遥测 / 绘图

public class TelemetryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parser_SupportsKeyValueCsvAndJson()
    {
        var parser = new TelemetryParser();

        var kv = parser.Parse("temp=23.5, hum=55; neg=-1.5e2 temp2 = 3.25", T0);
        Assert.Equal(4, kv.Count);
        Assert.Equal("temp", kv[0].Channel);
        Assert.Equal(23.5, kv[0].Value);
        Assert.Equal("hum", kv[1].Channel);
        Assert.Equal(55, kv[1].Value);
        Assert.Equal(-150, kv[2].Value);
        Assert.Equal("temp2", kv[3].Channel);
        Assert.Equal(3.25, kv[3].Value);

        var csv = parser.Parse("1, 2.5, -3", T0);
        Assert.Equal(3, csv.Count);
        Assert.Equal("ch1", csv[0].Channel);
        Assert.Equal(1, csv[0].Value);
        Assert.Equal("ch3", csv[2].Channel);
        Assert.Equal(-3, csv[2].Value);
        Assert.Empty(parser.Parse("temp,hum", T0));
        Assert.Empty(parser.Parse("1,oops,3", T0));

        var json = parser.Parse("{\"temp\":23.5,\"nested\":{\"x\":1},\"arr\":[1,2],\"label\":\"abc\"}", T0);
        Assert.Equal(4, json.Count);
        Assert.Contains(json, s => s.Channel == "temp" && s.Value == 23.5);
        Assert.Contains(json, s => s.Channel == "nested.x" && s.Value == 1);
        Assert.Contains(json, s => s.Channel == "arr[0]" && s.Value == 1);
        Assert.Contains(json, s => s.Channel == "arr[1]" && s.Value == 2);

        var jsonArray = parser.Parse("[10, 20, 30]", T0);
        Assert.Equal(3, jsonArray.Count);
        Assert.Equal("ch2", jsonArray[1].Channel);
        Assert.Equal(20, jsonArray[1].Value);

        Assert.Empty(parser.Parse("not a telemetry line", T0));
        Assert.Empty(parser.Parse("{broken json", T0));
        Assert.Empty(parser.Parse("# comment temp=1", T0));
    }

    [Fact]
    public void LineBuffer_SplitsCrlfAndDropsOverlongLines()
    {
        var buffer = new TelemetryLineBuffer { MaxLineLength = 16 };
        var first = buffer.Feed("a=1\r");
        Assert.Equal(["a=1"], first);
        var second = buffer.Feed("\nb=2\nc=3");
        Assert.Equal(["b=2"], second);
        Assert.Equal(3, buffer.PendingLength);
        var third = buffer.Feed("\n");
        Assert.Equal(["c=3"], third);

        var longLine = buffer.Feed("012345678901234567890123\nafter=1\n");
        Assert.Equal(["after=1"], longLine);
        Assert.Equal(0, buffer.PendingLength);
        buffer.Reset();
    }

    [Fact]
    public void SeriesBuffer_BoundsPointsAndTimeWindow()
    {
        var buffer = new TelemetrySeriesBuffer(maxPointsPerChannel: 3);
        for (var i = 1; i <= 5; i++)
            buffer.Add(new TelemetrySample("A", i, T0.AddMilliseconds(i)));
        Assert.Equal(1, buffer.ChannelCount);
        Assert.Equal(3, buffer.TotalPoints);
        var snap = buffer.Snapshot();
        Assert.Equal(["A"], snap.Channels.Select(c => c.Name));
        Assert.Equal([3.0, 4.0, 5.0], snap.Channels[0].Points.Select(p => p.Value));
        Assert.Equal(3, snap.Channels[0].Min);
        Assert.Equal(5, snap.Channels[0].Max);
        Assert.Equal(T0.AddMilliseconds(5), snap.LastTimestamp);

        // 时间窗口淘汰
        buffer.TimeWindow = TimeSpan.FromSeconds(1);
        buffer.Add(new TelemetrySample("A", 6, T0.AddSeconds(10)));
        snap = buffer.Snapshot();
        Assert.Equal([6.0], snap.Channels[0].Points.Select(p => p.Value));
        Assert.Equal(1, snap.TotalPoints);

        // 多通道与调小最大点数
        buffer.Add(new TelemetrySample("B", 1, T0.AddSeconds(10)));
        buffer.Add(new TelemetrySample("B", 2, T0.AddSeconds(10.1)));
        buffer.TimeWindow = TimeSpan.Zero;
        buffer.MaxPointsPerChannel = 1;
        snap = buffer.Snapshot();
        Assert.Equal(2, snap.Channels.Count);
        Assert.Equal(2, snap.TotalPoints);
        Assert.Equal(2, snap.Channels[1].LastValue);

        buffer.Clear();
        Assert.Equal(0, buffer.TotalPoints);
        Assert.Equal(0, buffer.ChannelCount);
    }

    [Fact]
    public void SeriesBuffer_ExportsCsvWithEscaping()
    {
        var buffer = new TelemetrySeriesBuffer(100);
        buffer.Add(new TelemetrySample("temp", 23.5, T0));
        buffer.Add(new TelemetrySample("a,b", 1.25, T0.AddMilliseconds(250)));
        buffer.Add(new TelemetrySample("temp", 24, T0.AddMilliseconds(500)));

        var csv = buffer.ExportCsv();
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("time_ms,channel,value", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Equal("0.000,temp,23.5", lines[1]);
        Assert.Equal("250.000,\"a,b\",1.25", lines[2]);
        Assert.Equal("500.000,temp,24", lines[3]);
        Assert.Equal("time_ms,channel,value\n", new TelemetrySeriesBuffer().ExportCsv());
    }

    [Fact]
    public void SeriesBuffer_ExportCsv_PreservesOrderForEqualTimestamp()
    {
        var buffer = new TelemetrySeriesBuffer(100);
        for (var i = 1; i <= 20; i++)
            buffer.Add(new TelemetrySample("temp", i, T0));

        var csv = buffer.ExportCsv();
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(21, lines.Length);
        for (var i = 1; i <= 20; i++)
            Assert.Equal($"0.000,temp,{i}", lines[i]);
    }

    [Fact]
    public void PlotRenderer_ExportsPngAndComputesYRange()
    {
        var buffer = new TelemetrySeriesBuffer(100);
        for (var i = 0; i < 20; i++)
        {
            buffer.Add(new TelemetrySample("temp", 20 + Math.Sin(i / 3.0) * 3, T0.AddMilliseconds(i * 100)));
            buffer.Add(new TelemetrySample("hum", 55 + Math.Cos(i / 4.0) * 5, T0.AddMilliseconds(i * 100)));
        }
        var snapshot = buffer.Snapshot();

        var (autoMin, autoMax) = TelemetryPlotRenderer.ComputeYRange(snapshot);
        Assert.True(autoMin < 17);
        Assert.True(autoMax > 60);
        var (manualMin, manualMax) = TelemetryPlotRenderer.ComputeYRange(snapshot, 0, 100);
        Assert.Equal(0, manualMin);
        Assert.Equal(100, manualMax);
        var (emptyMin, emptyMax) = TelemetryPlotRenderer.ComputeYRange(new TelemetrySeriesSnapshot([]));
        Assert.Equal(0, emptyMin);
        Assert.Equal(1, emptyMax);

        var png = TelemetryPlotRenderer.RenderPng(snapshot, new TelemetryPlotOptions
        {
            Width = 640, Height = 360, Title = "Test Plot"
        });
        Assert.True(png.Length > 1000);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        using var decoded = SKBitmap.Decode(png);
        Assert.NotNull(decoded);
        Assert.Equal(640, decoded.Width);
        Assert.Equal(360, decoded.Height);

        // 空数据也能生成合法 PNG
        var emptyPng = TelemetryPlotRenderer.RenderPng(new TelemetrySeriesSnapshot([]),
            new TelemetryPlotOptions { Width = 200, Height = 120 });
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], emptyPng[..4]);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TelemetryPlotRenderer.RenderPng(snapshot, new TelemetryPlotOptions { Width = 10 }));

        var single = new TelemetrySeriesBuffer(10);
        single.Add(new TelemetrySample("temp", 23, T0));
        var singlePng = TelemetryPlotRenderer.RenderPng(single.Snapshot(), new TelemetryPlotOptions
        {
            Width = 320, Height = 180, ShowLegend = false
        });
        using var singleBitmap = SKBitmap.Decode(singlePng);
        Assert.NotNull(singleBitmap);
        var expected = TelemetryPalette.SkColorAt(0);
        var foundPoint = false;
        for (var y = 0; y < singleBitmap.Height && !foundPoint; y++)
        {
            for (var x = 0; x < singleBitmap.Width; x++)
            {
                var px = singleBitmap.GetPixel(x, y);
                if (px.Red == expected.Red && px.Green == expected.Green && px.Blue == expected.Blue)
                {
                    foundPoint = true;
                    break;
                }
            }
        }
        Assert.True(foundPoint, "单点通道应在导出的 PNG 中绘制标记点");
    }
}

#endregion

#region 自动化脚本

public class AutomationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class MemoryTransport : IAutomationTransport
    {
        private readonly object _gate = new();
        private readonly Queue<byte[]> _rx = new();
        private readonly SemaphoreSlim _signal = new(0);
        private int _waiting;

        public bool IsOpen { get; set; } = true;
        public List<byte[]> Sent { get; } = [];
        public Func<byte[], IEnumerable<byte[]>>? Responder { get; set; }
        public Exception? SendError { get; set; }
        public Exception? ReadError { get; set; }
        public int BlockedReadCount => Volatile.Read(ref _waiting);

        public void Enqueue(byte[] chunk)
        {
            if (chunk.Length == 0) return;
            lock (_gate) _rx.Enqueue(chunk);
            _signal.Release();
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SendError != null) throw SendError;
            var bytes = data.ToArray();
            lock (_gate) Sent.Add(bytes);
            if (Responder != null)
            {
                foreach (var chunk in Responder(bytes))
                    Enqueue(chunk);
            }
            return ValueTask.CompletedTask;
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (ReadError != null) throw ReadError;
            while (true)
            {
                lock (_gate)
                {
                    if (_rx.Count > 0)
                    {
                        var chunk = _rx.Dequeue();
                        var n = Math.Min(chunk.Length, buffer.Length);
                        chunk.AsSpan(0, n).CopyTo(buffer.Span);
                        if (n < chunk.Length)
                        {
                            var rest = chunk[n..];
                            var pending = new List<byte[]>();
                            lock (_gate)
                            {
                                pending.AddRange(_rx);
                                _rx.Clear();
                                _rx.Enqueue(rest);
                                foreach (var p in pending) _rx.Enqueue(p);
                            }
                        }
                        return n;
                    }
                }
                Interlocked.Increment(ref _waiting);
                try
                {
                    await _signal.WaitAsync(cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _waiting);
                }
            }
        }
    }

    [Fact]
    public void ScriptCodec_ParsesSamplesAndRoundTrips()
    {
        var script = AutomationScriptCodec.Parse(AutomationScriptCodec.SampleJson);
        Assert.Equal("示例：请求并等待响应", script.Name);
        Assert.Equal("utf-8", script.EncodingName);
        Assert.Equal(1000, script.DefaultTimeoutMs);
        Assert.Equal(4, script.Steps.Count);
        Assert.Equal(AutomationStepKind.Delay, script.Steps[0].Kind);
        Assert.Equal(100, script.Steps[0].DelayMs);
        Assert.Equal(AutomationStepKind.Send, script.Steps[1].Kind);
        Assert.Equal("hex", script.Steps[1].Mode);
        Assert.Equal([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD],
            SerialHex.Parse(script.Steps[1].Data));
        Assert.Equal(AutomationStepKind.Expect, script.Steps[2].Kind);
        Assert.True(script.Steps[2].IgnoreCase);
        Assert.Equal(1500, script.Steps[2].TimeoutMs);
        Assert.Equal(AutomationStepKind.Loop, script.Steps[3].Kind);
        Assert.Equal(2, script.Steps[3].Count);
        Assert.Equal(2, script.Steps[3].Steps.Count);

        var json = AutomationScriptCodec.Serialize(script);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(4, doc.RootElement.GetProperty("steps").GetArrayLength());
        }
        var reparsed = AutomationScriptCodec.Parse(json);
        Assert.Equal(script.Steps.Count, reparsed.Steps.Count);
        Assert.Equal(script.Steps[3].Steps.Count, reparsed.Steps[3].Steps.Count);
        Assert.Equal("PING\r\n", reparsed.Steps[3].Steps[0].Data);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"name\":\"x\",\"steps\":[]}")]
    [InlineData("{\"version\":2,\"steps\":[]}")]
    [InlineData("{\"version\":1,\"steps\":[]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"bogus\"}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"send\",\"mode\":\"hex\",\"data\":\"zz\"}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"send\",\"mode\":\"text\",\"data\":\"\"}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"delay\"}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"delay\",\"ms\":-1}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"expect\",\"pattern\":\"[\"}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"expect\"}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"loop\",\"count\":0,\"steps\":[{\"type\":\"delay\",\"ms\":1}]}]}")]
    [InlineData("{\"version\":1,\"steps\":[{\"type\":\"loop\",\"count\":1,\"steps\":[]}]}")]
    [InlineData("{\"version\":1,\"encoding\":\"klingon\",\"steps\":[{\"type\":\"delay\",\"ms\":1}]}")]
    public void ScriptCodec_RejectsInvalidScripts(string json)
    {
        Assert.Throws<FormatException>(() => AutomationScriptCodec.Parse(json));
    }

    [Fact]
    public async Task Runner_SendsExpectsAcrossSplitChunksAndLoops()
    {
        var transport = new MemoryTransport
        {
            Responder = bytes =>
            {
                if (bytes[0] == 0xAA) // 请求 1 → 分三块到达
                    return [Encoding.ASCII.GetBytes("headO"), Encoding.ASCII.GetBytes("K-READ"), Encoding.ASCII.GetBytes("Y!")];
                if (bytes.Length > 0 && bytes[0] == (byte)'P')
                    return [Encoding.ASCII.GetBytes("PO"), Encoding.ASCII.GetBytes("NG")];
                return [];
            }
        };

        var script = new AutomationScript
        {
            Name = "split",
            DefaultTimeoutMs = 1000,
            Steps =
            {
                new AutomationStep { Kind = AutomationStepKind.Send, Mode = "hex", Data = "AA 55 01" },
                new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "OK" },
                new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "READY!" },
                new AutomationStep
                {
                    Kind = AutomationStepKind.Loop,
                    Count = 2,
                    Steps =
                    {
                        new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "PING" },
                        new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "PONG" }
                    }
                },
                new AutomationStep { Kind = AutomationStepKind.Delay, DelayMs = 5 }
            }
        };

        var progress = new List<AutomationStepResult>();
        var runner = new AutomationRunner(transport, script, r => progress.Add(r));
        var report = await runner.RunAsync();

        Assert.True(report.Success, report.Summary);
        Assert.False(report.Canceled);
        Assert.Null(report.Error);
        Assert.Equal(8, report.PassedSteps);
        Assert.Equal(0, report.FailedSteps);
        Assert.Equal(3, transport.Sent.Count);
        Assert.Equal([0xAA, 0x55, 0x01], transport.Sent[0]);
        Assert.Equal("PING", Encoding.ASCII.GetString(transport.Sent[1]));
        Assert.Equal(report.TotalSteps, progress.Count);
        Assert.Equal("OK", report.Results[1].MatchedText);
        Assert.Equal("READY!", report.Results[2].MatchedText);
        Assert.Equal("4[1].1", report.Results[3].Path);
        Assert.Equal("4[2].2", report.Results[6].Path);
    }

    [Fact]
    public async Task Runner_UsesScriptEncodingForTextSend()
    {
        var transport = new MemoryTransport();
        var script = new AutomationScript
        {
            EncodingName = "gbk",
            Steps = { new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "中" } }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.True(report.Success, report.Summary);
        Assert.Equal(new byte[] { 0xD6, 0xD0 }, transport.Sent[0]);
    }

    [Fact]
    public async Task Runner_DecodesMultibyteCharactersSplitAcrossReads()
    {
        var gbk = SerialTextCodec.Resolve("gbk")!.GetBytes("收到OK");
        var transport = new MemoryTransport
        {
            Responder = _ => gbk.Select(b => new[] { b }).ToArray()
        };
        var script = new AutomationScript
        {
            EncodingName = "gbk",
            DefaultTimeoutMs = 1000,
            Steps =
            {
                new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "中" },
                new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "收到OK" }
            }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.True(report.Success, report.Summary);
        Assert.Equal(new byte[] { 0xD6, 0xD0 }, transport.Sent[0]);
        Assert.Equal("收到OK", report.Results[1].MatchedText);
    }

    [Fact]
    public async Task Runner_ReportsPortClosedClearly()
    {
        var transport = new MemoryTransport { IsOpen = false };
        var script = new AutomationScript
        {
            Steps = { new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "x" } }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.False(report.Success);
        Assert.Contains("串口未打开", report.Error);
        Assert.Single(report.Results);
        Assert.Equal(AutomationStepStatus.Failed, report.Results[0].Status);
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task Runner_ExpectTimeoutFailsWithClearMessage()
    {
        var transport = new MemoryTransport
        {
            Responder = _ => [Encoding.ASCII.GetBytes("ERR")]
        };
        var script = new AutomationScript
        {
            DefaultTimeoutMs = 80,
            Steps =
            {
                new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "Q" },
                new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "OK" }
            }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.False(report.Success);
        Assert.Equal(1, report.PassedSteps);
        Assert.Equal(1, report.FailedSteps);
        var fail = report.Results[1];
        Assert.Equal(AutomationStepStatus.Failed, fail.Status);
        Assert.Contains("超时", fail.Message);
        Assert.Contains("ERR", fail.Message);
        Assert.Contains("80", fail.Message);
        Assert.True(report.DurationMs >= 60);
    }

    [Fact]
    public async Task Runner_SendFailureIsReported()
    {
        var transport = new MemoryTransport { SendError = new IOException("端口已断开") };
        var script = new AutomationScript
        {
            Steps = { new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "x" } }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.False(report.Success);
        Assert.Contains("端口已断开", report.Error);
    }

    [Fact]
    public async Task Runner_CancellationStopsPromptly()
    {
        var transport = new MemoryTransport();
        var script = new AutomationScript
        {
            DefaultTimeoutMs = 30_000,
            Steps = { new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "NEVER" } }
        };
        using var cts = new CancellationTokenSource();
        var task = new AutomationRunner(transport, script).RunAsync(cts.Token);
        var spin = Task.Run(async () =>
        {
            while (transport.BlockedReadCount == 0) await Task.Delay(5);
            cts.Cancel();
        });
        var report = await task;
        await spin;
        Assert.False(report.Success);
        Assert.True(report.Canceled);
        Assert.Single(report.Results);
        Assert.Equal(AutomationStepStatus.Canceled, report.Results[0].Status);
    }

    [Fact]
    public async Task Runner_CancelDuringDelayIsReported()
    {
        var transport = new MemoryTransport();
        var script = new AutomationScript
        {
            Steps = { new AutomationStep { Kind = AutomationStepKind.Delay, DelayMs = 20_000 } }
        };
        using var cts = new CancellationTokenSource(50);
        var report = await new AutomationRunner(transport, script).RunAsync(cts.Token);
        Assert.True(report.Canceled);
        Assert.Equal(AutomationStepStatus.Canceled, report.Results[0].Status);
        Assert.True(report.DurationMs < 5000);
    }

    [Fact]
    public async Task Runner_ConsumesMatchedPrefixAndMatchesRemainder()
    {
        var transport = new MemoryTransport
        {
            Responder = _ => [Encoding.ASCII.GetBytes("A1 OK B2 OK tail")]
        };
        var script = new AutomationScript
        {
            Steps =
            {
                new AutomationStep { Kind = AutomationStepKind.Send, Mode = "text", Data = "x" },
                new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "OK" },
                new AutomationStep { Kind = AutomationStepKind.Expect, Pattern = "B2 OK" }
            }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.True(report.Success, report.Summary);
        Assert.Equal("OK", report.Results[1].MatchedText);
        Assert.Equal("B2 OK", report.Results[2].MatchedText);
    }

    [Fact]
    public async Task Runner_RespectsStepLimit()
    {
        var transport = new MemoryTransport();
        var script = new AutomationScript
        {
            MaxTotalSteps = 3,
            Steps =
            {
                new AutomationStep
                {
                    Kind = AutomationStepKind.Loop,
                    Count = 10,
                    Steps = { new AutomationStep { Kind = AutomationStepKind.Delay, DelayMs = 0 } }
                }
            }
        };
        var report = await new AutomationRunner(transport, script).RunAsync();
        Assert.False(report.Success);
        Assert.Contains("上限", report.Error);
        Assert.Equal(3, report.PassedSteps);
        Assert.Equal(1, report.FailedSteps);
    }

    [Fact]
    public void Runner_FileSaveAndLoadRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tofont-auto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var script = AutomationScriptCodec.Parse(AutomationScriptCodec.SampleJson);
            var path = Path.Combine(dir, "script.json");
            AutomationScriptCodec.Save(script, path);
            var loaded = AutomationScriptCodec.Load(path);
            Assert.Equal(script.Name, loaded.Name);
            Assert.Equal(script.Steps.Count, loaded.Steps.Count);
            Assert.Equal(script.Steps[2].Pattern, loaded.Steps[2].Pattern);
            Assert.Throws<FormatException>(() => AutomationScriptCodec.Parse(
                "{\"version\":1,\"steps\":[{\"type\":\"expect\",\"pattern\":\"a\",\"ignoreCase\":\"yes\"}]}"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

#endregion
