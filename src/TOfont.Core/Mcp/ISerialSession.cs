namespace TOfont.Core.Mcp;

/// <summary>串口读取结果：本次取出的字节、缓冲溢出丢弃计数、队列中剩余字节数。</summary>
public sealed record SerialSessionReadResult(byte[] Data, long DroppedBytes, int RemainingBytes = 0);

/// <summary>
/// MCP 串口工具使用的会话抽象。Core 不直接依赖 WinUI / System.IO.Ports，
/// 真实实现由 WinUI（复用 SerialPortCliService）与 CLI（独立 SerialPort 实例）提供，
/// 单元测试可注入假实现。
/// </summary>
public interface ISerialSession : IDisposable
{
    /// <summary>当前宿主是否提供可用串口后端（默认 true）。</summary>
    bool IsAvailable => true;

    bool IsOpen { get; }
    string? PortName { get; }
    int BaudRate { get; }
    int DataBits { get; }

    /// <summary>停止位字符串："1" / "1.5" / "2"。</summary>
    string StopBits { get; }

    /// <summary>校验位字符串："None" / "Odd" / "Even" / "Mark" / "Space"。</summary>
    string Parity { get; }

    string[] ListPorts();

    /// <summary>打开串口。返回空串表示成功，否则返回错误信息。</summary>
    string Open(string port, int baud, int dataBits, string stopBits, string parity);

    /// <summary>关闭串口。返回空串表示成功，否则返回错误信息。</summary>
    string Close();

    /// <summary>发送字节。返回空串表示成功，否则返回错误信息。</summary>
    string Send(byte[] data);

    /// <summary>取出至多 maxBytes 个接收字节（其余保留在队列中），同时返回丢弃计数与剩余字节数。</summary>
    SerialSessionReadResult DrainReceived(int maxBytes);
}

/// <summary>未配置串口后端时的占位会话：所有操作返回清晰错误。</summary>
public sealed class UnavailableSerialSession : ISerialSession
{
    public static UnavailableSerialSession Instance { get; } = new();

    private const string Message = "串口后端不可用：当前宿主未配置串口会话。";

    private UnavailableSerialSession()
    {
    }

    public bool IsAvailable => false;
    public bool IsOpen => false;
    public string? PortName => null;
    public int BaudRate => 0;
    public int DataBits => 0;
    public string StopBits => "1";
    public string Parity => "None";

    public string[] ListPorts() => [];

    public string Open(string port, int baud, int dataBits, string stopBits, string parity) => Message;
    public string Close() => Message;
    public string Send(byte[] data) => Message;
    public SerialSessionReadResult DrainReceived(int maxBytes) => new([], 0, 0);
    public void Dispose() { }
}
