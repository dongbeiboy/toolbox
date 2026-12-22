using System.Text;
using System.Text.Json;

namespace TOfont.Core.Animation;

/// <summary>
/// 字模动画工程 JSON 存取（版本 1）：
/// 保存画布尺寸、默认帧时长、每帧时长与行对齐位图数据（Base64）。
/// 字段：format="tofont-animation"、version=1、width、height、defaultFrameDurationMs、
/// frames[{ durationMs, data }]。
/// </summary>
public static class AnimationProjectSerializer
{
    public const string FormatName = "tofont-animation";
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private sealed class ProjectDto
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int DefaultFrameDurationMs { get; set; } = AnimationFrame.DefaultDurationMs;
        public List<FrameDto>? Frames { get; set; }
    }

    private sealed class FrameDto
    {
        public int DurationMs { get; set; } = AnimationFrame.DefaultDurationMs;
        public string? Data { get; set; }
    }

    public static string Serialize(AnimationProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var dto = new ProjectDto
        {
            Format = FormatName,
            Version = FormatVersion,
            Width = project.Width,
            Height = project.Height,
            DefaultFrameDurationMs = project.DefaultFrameDurationMs,
            Frames = new List<FrameDto>(project.FrameCount)
        };
        foreach (var frame in project.Frames)
        {
            dto.Frames.Add(new FrameDto
            {
                DurationMs = frame.DurationMs,
                Data = Convert.ToBase64String(FramePacking.Pack(frame))
            });
        }
        return JsonSerializer.Serialize(dto, SerializerOptions);
    }

    public static AnimationProject Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("工程文件为空。");

        ProjectDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ProjectDto>(json, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("工程文件不是有效的 JSON。", ex);
        }
        if (dto == null)
            throw new InvalidDataException("工程文件内容为空。");
        if (!string.Equals(dto.Format, FormatName, StringComparison.Ordinal))
            throw new InvalidDataException($"不支持的工程格式：{dto.Format ?? "(缺失)"}。");
        if (dto.Version != FormatVersion)
            throw new InvalidDataException($"不支持的工程版本：{dto.Version}。");
        if (dto.Width is < AnimationProject.MinSize or > AnimationProject.MaxSize ||
            dto.Height is < AnimationProject.MinSize or > AnimationProject.MaxSize)
            throw new InvalidDataException(
                $"画布尺寸无效：{dto.Width}×{dto.Height}（允许 {AnimationProject.MinSize}~{AnimationProject.MaxSize}）。");
        if (dto.DefaultFrameDurationMs is < AnimationFrame.MinDurationMs or > AnimationFrame.MaxDurationMs)
            throw new InvalidDataException($"默认帧时长无效：{dto.DefaultFrameDurationMs} ms。");
        if (dto.Frames == null || dto.Frames.Count == 0)
            throw new InvalidDataException("工程至少需要一帧。");
        if (dto.Frames.Count > AnimationProject.MaxFrames)
            throw new InvalidDataException($"帧数超过上限 {AnimationProject.MaxFrames}。");

        var expectedBytes = FramePacking.GetFrameByteCount(dto.Width, dto.Height);
        var frames = new List<AnimationFrame>(dto.Frames.Count);
        for (var i = 0; i < dto.Frames.Count; i++)
        {
            var frameDto = dto.Frames[i];
            if (frameDto == null)
                throw new InvalidDataException($"第 {i + 1} 帧数据缺失。");
            if (frameDto.DurationMs is < AnimationFrame.MinDurationMs or > AnimationFrame.MaxDurationMs)
                throw new InvalidDataException($"第 {i + 1} 帧时长无效：{frameDto.DurationMs} ms。");
            if (string.IsNullOrEmpty(frameDto.Data))
                throw new InvalidDataException($"第 {i + 1} 帧位图数据为空。");

            byte[] data;
            try
            {
                data = Convert.FromBase64String(frameDto.Data);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException($"第 {i + 1} 帧位图数据不是有效的 Base64。", ex);
            }
            if (data.Length != expectedBytes)
                throw new InvalidDataException(
                    $"第 {i + 1} 帧位图数据长度不符：预期 {expectedBytes} 字节，实际 {data.Length} 字节。");
            frames.Add(new AnimationFrame(FramePacking.Unpack(data, dto.Width, dto.Height), frameDto.DurationMs));
        }

        return AnimationProject.FromFrames(dto.Width, dto.Height, frames, dto.DefaultFrameDurationMs);
    }

    public static void Save(AnimationProject project, string path)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("保存路径不能为空。", nameof(path));
        File.WriteAllText(path, Serialize(project), new UTF8Encoding(false));
    }

    public static AnimationProject Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("加载路径不能为空。", nameof(path));
        return Deserialize(File.ReadAllText(path, Encoding.UTF8));
    }
}
