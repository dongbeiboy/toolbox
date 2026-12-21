using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// DLA-16 单通道采集统计 — 供通道条形图绑定。
/// 实现 INotifyPropertyChanged 以支持原地刷新（自动刷新时不重建列表项）。
/// </summary>
public class Dla16Channel : INotifyPropertyChanged
{
    private int _channel;
    private long _highSamples;
    private long _lowSamples;

    /// <summary>通道号（0~15）</summary>
    public int Channel
    {
        get => _channel;
        set
        {
            if (_channel == value) return;
            _channel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Label));
        }
    }

    /// <summary>高电平采样数</summary>
    public long HighSamples
    {
        get => _highSamples;
        set
        {
            if (_highSamples == value) return;
            _highSamples = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HighPercent));
            OnPropertyChanged(nameof(LowPercent));
            OnPropertyChanged(nameof(Total));
        }
    }

    /// <summary>低电平采样数</summary>
    public long LowSamples
    {
        get => _lowSamples;
        set
        {
            if (_lowSamples == value) return;
            _lowSamples = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HighPercent));
            OnPropertyChanged(nameof(LowPercent));
            OnPropertyChanged(nameof(Total));
        }
    }

    /// <summary>高电平占比（0~100，供条形图宽度绑定）</summary>
    public double HighPercent => Total > 0 ? HighSamples * 100.0 / Total : 0;

    /// <summary>低电平占比（0~100）</summary>
    public double LowPercent => Total > 0 ? LowSamples * 100.0 / Total : 0;

    /// <summary>总采样数</summary>
    public long Total => HighSamples + LowSamples;

    /// <summary>通道显示名（如 CH0）</summary>
    public string Label => $"CH{Channel}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// DLA-16 capture 返回结果模型。
/// </summary>
public class Dla16CaptureResult
{
    public bool Ok { get; set; }

    /// <summary>失败原因（ok=false 时服务器返回的错误信息，可能为空）</summary>
    public string Error { get; set; } = "";

    public int Samples { get; set; }
    public long Bytes { get; set; }
    public long NonzeroBytes { get; set; }
    public string Type { get; set; } = "";

    /// <summary>实际采样率（MCP 增强后可返回，缺失时默认 0）</summary>
    public long ActualSampleRateHz { get; set; }

    /// <summary>实际采集时长 µs（MCP 增强后可返回，缺失时默认 0）</summary>
    public long DurationUs { get; set; }

    /// <summary>返回的通道统计（仅包含服务器实际返回的通道）</summary>
    public List<Dla16Channel> Channels { get; set; } = new();
}
