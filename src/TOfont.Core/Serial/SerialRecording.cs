using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TOfont.Core.Serial;

/// <summary>串口数据方向：RX=接收（设备→主机），TX=发送（主机→设备）。</summary>
public enum SerialDirection
{
    Rx,
    Tx
}

/// <summary>录制中的一个数据块（带相对时间戳与方向）。</summary>
public sealed class SerialRecordChunk
{
    /// <summary>相对录制开始的毫秒数（非负）。</summary>
    public double TimeMs { get; init; }

    /// <summary>采集时的 UTC 时间戳。</summary>
    public DateTimeOffset Timestamp { get; init; }

    public SerialDirection Direction { get; init; }

    public byte[] Data { get; init; } = [];
}

/// <summary>加载或录制完成后的会话轨迹。</summary>
public sealed class SerialRecording
{
    public string Format { get; set; } = SerialRecordingFormat.FormatName;
    public int Version { get; set; } = SerialRecordingFormat.CurrentVersion;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int MaxSegmentBytes { get; set; } = SerialRecordingFormat.DefaultMaxSegmentBytes;
    public List<SerialRecordChunk> Chunks { get; } = [];

    /// <summary>加载时跳过/无法解析的行数（崩溃落盘的尾行等）。</summary>
    public int SkippedLines { get; set; }

    /// <summary>参与本次加载的文件（主文件 + 自动分卷）。</summary>
    public IReadOnlyList<string> Files { get; set; } = [];

    public double DurationMs => Chunks.Count == 0 ? 0 : Math.Max(0, Chunks[^1].TimeMs);

    public int RxChunkCount => Chunks.Count(c => c.Direction == SerialDirection.Rx);

    public int TxChunkCount => Chunks.Count(c => c.Direction == SerialDirection.Tx);

    public long TotalDataBytes
    {
        get
        {
            long total = 0;
            foreach (var chunk in Chunks) total += chunk.Data.Length;
            return total;
        }
    }
}

/// <summary>
/// 会话录制文件格式（自描述 JSONL，UTF-8，每行一个 JSON 对象）：
///   首行：{"type":"header","format":"TOfont.SerialRecording","version":1,"startedAt":"ISO-8601","maxSegmentBytes":N,"segment":0}
///   数据：{"type":"chunk","t":相对毫秒,"time":"ISO-8601","dir":"rx"|"tx","hex":"AABB"}
///   尾行：{"type":"footer","endedAt":"ISO-8601","chunks":N}
/// 自动分卷文件命名为 &lt;base&gt;.part001.jsonl、&lt;base&gt;.part002.jsonl ...，共享同一录制起始时间。
/// </summary>
public static class SerialRecordingFormat
{
    public const string FormatName = "TOfont.SerialRecording";
    public const int CurrentVersion = 1;
    public const int DefaultMaxSegmentBytes = 1024 * 1024;

    internal static string BuildHeaderLine(DateTimeOffset startedAt, int maxSegmentBytes, int segmentIndex)
    {
        using var stream = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "header");
            writer.WriteString("format", FormatName);
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteString("startedAt", startedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("maxSegmentBytes", maxSegmentBytes);
            writer.WriteNumber("segment", segmentIndex);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string BuildChunkLine(SerialRecordChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        using var stream = new MemoryStream(Math.Max(128, chunk.Data.Length * 2 + 96));
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "chunk");
            writer.WriteNumber("t", Math.Round(chunk.TimeMs, 3));
            writer.WriteString("time", chunk.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("dir", chunk.Direction == SerialDirection.Rx ? "rx" : "tx");
            writer.WriteString("hex", Convert.ToHexString(chunk.Data));
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string BuildFooterLine(DateTimeOffset endedAt, int chunkCount)
    {
        using var stream = new MemoryStream(128);
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "footer");
            writer.WriteString("endedAt", endedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("chunks", chunkCount);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 把整个录制对象保存为单文件 JSONL（不自动分卷，主要用于离线导出/转换）。
    /// </summary>
    public static void Save(SerialRecording recording, string path)
    {
        ArgumentNullException.ThrowIfNull(recording);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("保存路径为空", nameof(path));

        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var startedAt = recording.StartedAt == default ? DateTimeOffset.UtcNow : recording.StartedAt;
        var endedAt = recording.EndedAt ?? DateTimeOffset.UtcNow;
        using var writer = new StreamWriter(fullPath, append: false, new UTF8Encoding(false));
        writer.NewLine = "\n";
        writer.WriteLine(BuildHeaderLine(startedAt, recording.MaxSegmentBytes, 0));
        foreach (var chunk in recording.Chunks)
            writer.WriteLine(BuildChunkLine(chunk));
        writer.WriteLine(BuildFooterLine(endedAt, recording.Chunks.Count));
    }

    /// <summary>
    /// 加载录制文件。若传入的是分卷的主文件，会自动把同目录下 &lt;base&gt;.partNNN.jsonl 分卷按序号一并加载。
    /// </summary>
    public static SerialRecording Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("录制文件路径为空", nameof(path));

        var resolved = path;
        if (!File.Exists(resolved) && !resolved.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(resolved + ".jsonl"))
        {
            resolved = resolved + ".jsonl";
        }
        if (!File.Exists(resolved))
            throw new FileNotFoundException("录制文件不存在", resolved);

        var files = DiscoverSegmentFiles(resolved);
        var recording = new SerialRecording { Files = files };
        var sawHeader = false;
        DateTimeOffset startedAt = default;
        int? headerMaxSegment = null;

        foreach (var file in files)
        {
            try
            {
                foreach (var line in File.ReadLines(file, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (!ParseLine(line, ref sawHeader, ref startedAt, ref headerMaxSegment, recording))
                        recording.SkippedLines++;
                }
            }
            catch (IOException ex)
            {
                throw new InvalidDataException($"读取录制文件失败: {file}: {ex.Message}", ex);
            }
        }

        if (!sawHeader)
            throw new InvalidDataException("不是有效的 TOfont 串口录制文件：缺少文件头");
        recording.StartedAt = startedAt;
        recording.MaxSegmentBytes = headerMaxSegment ?? DefaultMaxSegmentBytes;
        return recording;
    }

    private static bool ParseLine(string line, ref bool sawHeader, ref DateTimeOffset startedAt,
        ref int? headerMaxSegment, SerialRecording recording)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
                return false;

            var type = typeEl.GetString();
            switch (type)
            {
                case "header":
                {
                    if (!root.TryGetProperty("format", out var formatEl) ||
                        formatEl.ValueKind != JsonValueKind.String ||
                        formatEl.GetString() != FormatName)
                        throw new InvalidDataException("录制文件格式标识不匹配");
                    var version = root.TryGetProperty("version", out var verEl) && verEl.TryGetInt32(out var v)
                        ? v : 0;
                    if (version < 1 || version > CurrentVersion)
                        throw new InvalidDataException($"不支持的录制文件版本: {version}（当前支持 {CurrentVersion}）");
                    if (root.TryGetProperty("startedAt", out var startEl) &&
                        startEl.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(startEl.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var parsedStart))
                    {
                        if (!sawHeader) startedAt = parsedStart;
                    }
                    else
                    {
                        throw new InvalidDataException("录制文件头缺少 startedAt");
                    }
                    if (root.TryGetProperty("maxSegmentBytes", out var maxEl) && maxEl.TryGetInt32(out var maxBytes))
                        headerMaxSegment ??= maxBytes;
                    recording.Version = version;
                    recording.Format = FormatName;
                    sawHeader = true;
                    return true;
                }
                case "chunk":
                {
                    if (!sawHeader) return false;
                    if (!root.TryGetProperty("t", out var tEl) || !tEl.TryGetDouble(out var t) ||
                        !double.IsFinite(t) || t < 0 ||
                        t > (DateTimeOffset.MaxValue - startedAt).TotalMilliseconds)
                        return false;
                    if (!root.TryGetProperty("dir", out var dirEl) || dirEl.ValueKind != JsonValueKind.String)
                        return false;
                    var dirText = dirEl.GetString();
                    SerialDirection direction;
                    if (string.Equals(dirText, "rx", StringComparison.OrdinalIgnoreCase))
                        direction = SerialDirection.Rx;
                    else if (string.Equals(dirText, "tx", StringComparison.OrdinalIgnoreCase))
                        direction = SerialDirection.Tx;
                    else
                        return false;
                    if (!root.TryGetProperty("hex", out var hexEl) || hexEl.ValueKind != JsonValueKind.String)
                        return false;
                    byte[] data;
                    try
                    {
                        data = Convert.FromHexString(hexEl.GetString() ?? "");
                    }
                    catch (FormatException)
                    {
                        return false;
                    }
                    DateTimeOffset timestamp;
                    if (root.TryGetProperty("time", out var timeEl) && timeEl.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(timeEl.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var parsedTime))
                    {
                        timestamp = parsedTime;
                    }
                    else
                    {
                        try
                        {
                            timestamp = startedAt.AddMilliseconds(t);
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            return false;
                        }
                    }
                    recording.Chunks.Add(new SerialRecordChunk
                    {
                        TimeMs = t,
                        Timestamp = timestamp,
                        Direction = direction,
                        Data = data
                    });
                    return true;
                }
                case "footer":
                {
                    if (root.TryGetProperty("endedAt", out var endEl) &&
                        endEl.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(endEl.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var parsedEnd))
                    {
                        recording.EndedAt = parsedEnd;
                    }
                    return true;
                }
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static List<string> DiscoverSegmentFiles(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var files = new List<string> { fullPath };
        var fileName = Path.GetFileName(fullPath);
        // 如果传入的就是分卷（xxx.part001.jsonl），只加载它自身。
        if (IsSegmentName(fileName)) return files;

        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir)) return files;
        var stem = fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^".jsonl".Length]
            : fileName;
        var prefix = stem + ".part";
        try
        {
            var segments = new List<(int Index, string Path)>();
            foreach (var candidate in Directory.EnumerateFiles(dir, "*.jsonl"))
            {
                var name = Path.GetFileName(candidate);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                    continue;
                var middle = name[prefix.Length..^".jsonl".Length];
                if (int.TryParse(middle, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    segments.Add((index, candidate));
            }
            segments.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (var segment in segments)
            {
                if (!files.Contains(segment.Path, StringComparer.OrdinalIgnoreCase))
                    files.Add(segment.Path);
            }
        }
        catch (IOException)
        {
            // 枚举分卷失败时仍可加载主文件
        }
        catch (UnauthorizedAccessException)
        {
        }
        return files;
    }

    private static bool IsSegmentName(string fileName)
    {
        var marker = fileName.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
        if (marker <= 0 || !fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return false;
        var middle = fileName[(marker + ".part".Length)..^".jsonl".Length];
        return middle.Length > 0 && int.TryParse(middle, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }
}
