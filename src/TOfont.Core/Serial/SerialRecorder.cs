using System.Text;

namespace TOfont.Core.Serial;

/// <summary>
/// 串口会话录制器：把每个 RX/TX 数据块写入自描述 JSONL 文件，支持按大小自动分卷。
/// 线程安全（串口 DataReceived 回调或后台发送线程均可调用 <see cref="Record(SerialDirection, ReadOnlySpan{byte}, DateTimeOffset?)"/>）。
/// </summary>
public sealed class SerialRecorder : IDisposable
{
    public const int MinSegmentBytes = 512;
    public const int MaxAllowedSegmentBytes = 256 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly List<string> _segments = new();

    private StreamWriter? _writer;
    private string? _basePath;
    private string? _currentPath;
    private long _currentFileBytes;
    private int _segmentIndex;
    private int _segmentChunkCount;
    private int _totalChunkCount;
    private long _totalDataBytes;
    private DateTimeOffset _startedAt;
    private bool _recording;

    /// <summary>是否正在录制。</summary>
    public bool IsRecording
    {
        get { lock (_gate) return _recording; }
    }

    /// <summary>当前正在写入的分卷文件路径。</summary>
    public string? CurrentFilePath
    {
        get { lock (_gate) return _currentPath; }
    }

    /// <summary>本次录制已创建的所有分卷文件（按创建顺序）。</summary>
    public IReadOnlyList<string> SegmentFiles
    {
        get { lock (_gate) return _segments.ToArray(); }
    }

    public int RecordedChunks
    {
        get { lock (_gate) return _totalChunkCount; }
    }

    public long RecordedDataBytes
    {
        get { lock (_gate) return _totalDataBytes; }
    }

    public int MaxSegmentBytes { get; private set; } = SerialRecordingFormat.DefaultMaxSegmentBytes;

    /// <summary>最近一次写入失败的错误信息（无错误为 null）。</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// 开始录制。basePath 若不以 .jsonl 结尾会自动补全；目录不存在会自动创建。
    /// 同名旧分卷（base.partNNN.jsonl）会在开始时清理，主文件被覆盖。
    /// </summary>
    public void Start(string basePath, int maxSegmentBytes = SerialRecordingFormat.DefaultMaxSegmentBytes,
        DateTimeOffset? startedAt = null)
    {
        if (string.IsNullOrWhiteSpace(basePath)) throw new ArgumentException("录制文件路径为空", nameof(basePath));
        if (maxSegmentBytes < MinSegmentBytes || maxSegmentBytes > MaxAllowedSegmentBytes)
            throw new ArgumentOutOfRangeException(nameof(maxSegmentBytes),
                $"分卷大小必须在 {MinSegmentBytes} ~ {MaxAllowedSegmentBytes} 字节之间");

        lock (_gate)
        {
            if (_recording) throw new InvalidOperationException("录制已在进行中");

            var full = Path.GetFullPath(basePath);
            if (!full.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                full += ".jsonl";
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            CleanupOldSegmentsLocked(full);

            _basePath = full;
            MaxSegmentBytes = maxSegmentBytes;
            _segmentIndex = 0;
            _segmentChunkCount = 0;
            _totalChunkCount = 0;
            _totalDataBytes = 0;
            _startedAt = startedAt ?? DateTimeOffset.UtcNow;
            _segments.Clear();
            LastError = null;

            try
            {
                OpenSegmentLocked(full);
                _recording = true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                CloseWriterLocked();
                throw;
            }
        }
    }

    /// <summary>写入一个数据块；未在录制或写入失败时返回 false（不会抛出 IO 异常）。</summary>
    public bool Record(SerialDirection direction, byte[] data, int offset, int count, DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (offset < 0 || count < 0 || offset > data.Length - count)
            throw new ArgumentOutOfRangeException(nameof(count), "offset/count 超出数据范围");
        return Record(direction, data.AsSpan(offset, count), timestamp);
    }

    /// <summary>写入一个数据块；未在录制或写入失败时返回 false（不会抛出 IO 异常）。</summary>
    public bool Record(SerialDirection direction, ReadOnlySpan<byte> data, DateTimeOffset? timestamp = null)
    {
        lock (_gate)
        {
            if (!_recording || _writer == null) return false;

            var ts = timestamp ?? DateTimeOffset.UtcNow;
            var timeMs = Math.Max(0, (ts - _startedAt).TotalMilliseconds);
            var line = SerialRecordingFormat.BuildChunkLine(new SerialRecordChunk
            {
                TimeMs = timeMs,
                Timestamp = ts,
                Direction = direction,
                Data = data.ToArray()
            });
            var lineBytes = Encoding.UTF8.GetByteCount(line) + 1;

            try
            {
                if (_segmentChunkCount > 0 && _currentFileBytes + lineBytes > MaxSegmentBytes)
                    RollSegmentLocked();

                _writer.WriteLine(line);
                _currentFileBytes += lineBytes;
                _segmentChunkCount++;
                _totalChunkCount++;
                _totalDataBytes += data.Length;
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
                CloseWriterLocked();
                _recording = false;
                return false;
            }
        }
    }

    /// <summary>停止录制并写入文件尾（即使写入尾行失败也会关闭文件）。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_recording && _writer == null) return;
            try
            {
                if (_writer != null)
                    _writer.WriteLine(SerialRecordingFormat.BuildFooterLine(DateTimeOffset.UtcNow, _segmentChunkCount));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
            }
            finally
            {
                CloseWriterLocked();
                _recording = false;
            }
        }
    }

    public void Dispose() => Stop();

    private void OpenSegmentLocked(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        _writer = writer;
        _currentPath = path;
        _segmentChunkCount = 0;
        _segments.Add(path);

        var header = SerialRecordingFormat.BuildHeaderLine(_startedAt, MaxSegmentBytes, _segmentIndex);
        writer.WriteLine(header);
        _currentFileBytes = Encoding.UTF8.GetByteCount(header) + 1;
    }

    private void RollSegmentLocked()
    {
        try
        {
            _writer?.WriteLine(SerialRecordingFormat.BuildFooterLine(DateTimeOffset.UtcNow, _segmentChunkCount));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            LastError = ex.Message;
        }
        CloseWriterLocked();

        _segmentIndex++;
        var dir = Path.GetDirectoryName(_basePath!)!;
        var stem = Path.GetFileNameWithoutExtension(_basePath!);
        var nextPath = Path.Combine(dir, $"{stem}.part{_segmentIndex:D3}.jsonl");
        OpenSegmentLocked(nextPath);
    }

    private void CloseWriterLocked()
    {
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            LastError ??= ex.Message;
        }
        finally
        {
            _writer = null;
        }
    }

    private static void CleanupOldSegmentsLocked(string baseFullPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(baseFullPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var stem = Path.GetFileNameWithoutExtension(baseFullPath);
            var prefix = stem + ".part";
            foreach (var candidate in Directory.EnumerateFiles(dir, "*.jsonl"))
            {
                var name = Path.GetFileName(candidate);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                    continue;
                var middle = name[prefix.Length..^".jsonl".Length];
                if (middle.Length > 0 && middle.All(char.IsDigit))
                {
                    try { File.Delete(candidate); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
