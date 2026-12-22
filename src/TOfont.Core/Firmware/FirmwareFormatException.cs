namespace TOfont.Core.Firmware;

/// <summary>固件格式解析错误（带出错行号）。</summary>
public sealed class FirmwareFormatException : Exception
{
    /// <summary>出错行号（从 1 开始）；无行号时为 0</summary>
    public int LineNumber { get; }

    /// <summary>出错行原始文本（可能为 null）</summary>
    public string? LineText { get; }

    public FirmwareFormatException(string message, int lineNumber = 0, string? lineText = null)
        : base(lineNumber > 0 ? $"第 {lineNumber} 行：{message}" : message)
    {
        LineNumber = lineNumber;
        LineText = lineText;
    }
}
