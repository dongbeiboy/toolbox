using System.IO.Ports;
using TOfont.Core.Mcp;

namespace TOfont.Cli;

/// <summary>
/// CLI `mcp` 命令使用的独立串口会话。
/// 每个进程独享一个 SerialPort 实例，不影响 WinUI 页面或其他 CLI 进程。
/// 接收数据放入有界队列（上限 1 MiB，超出丢弃最旧数据并计数）。
/// </summary>
internal sealed class CliSerialSession : ISerialSession
{
    private const int MaxBufferedBytes = 1024 * 1024;

    private readonly SerialPort _port = new();
    private readonly object _rxLock = new();
    private readonly Queue<byte> _rxQueue = new();
    private long _droppedBytes;
    private bool _disposed;

    public CliSerialSession()
    {
        _port.DataReceived += OnDataReceived;
    }

    public bool IsAvailable => true;
    public bool IsOpen => !_disposed && _port.IsOpen;
    public string? PortName => IsOpen ? _port.PortName : null;
    public int BaudRate => IsOpen ? _port.BaudRate : 0;
    public int DataBits => IsOpen ? _port.DataBits : 0;

    public string StopBits => IsOpen ? FormatStopBits(_port.StopBits) : "1";
    public string Parity => IsOpen ? _port.Parity.ToString() : "None";

    private static string FormatStopBits(StopBits stopBits) => stopBits switch
    {
        System.IO.Ports.StopBits.Two => "2",
        System.IO.Ports.StopBits.OnePointFive => "1.5",
        _ => "1"
    };

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        if (!IsOpen) return;
        try
        {
            var count = _port.BytesToRead;
            if (count <= 0) return;
            var buffer = new byte[count];
            var read = _port.Read(buffer, 0, count);
            if (read <= 0) return;
            lock (_rxLock)
            {
                for (var i = 0; i < read; i++)
                    _rxQueue.Enqueue(buffer[i]);
                if (_rxQueue.Count > MaxBufferedBytes)
                {
                    var excess = _rxQueue.Count - MaxBufferedBytes;
                    for (var i = 0; i < excess; i++)
                        _rxQueue.Dequeue();
                    _droppedBytes += excess;
                }
            }
        }
        catch
        {
            // 端口关闭竞态，忽略
        }
    }

    public string[] ListPorts()
    {
        try { return SerialPort.GetPortNames(); }
        catch { return []; }
    }

    public string Open(string port, int baud, int dataBits, string stopBits, string parity)
    {
        try
        {
            if (_disposed) return "串口会话已释放";
            if (_port.IsOpen) return $"串口 {_port.PortName} 已打开";
            _port.PortName = port.Trim();
            _port.BaudRate = baud;
            _port.DataBits = dataBits;
            _port.StopBits = stopBits.ToLowerInvariant() switch
            {
                "1.5" or "onepointfive" => System.IO.Ports.StopBits.OnePointFive,
                "2" or "two" => System.IO.Ports.StopBits.Two,
                _ => System.IO.Ports.StopBits.One
            };
            _port.Parity = parity.ToLowerInvariant() switch
            {
                "odd" => System.IO.Ports.Parity.Odd,
                "even" => System.IO.Ports.Parity.Even,
                "mark" => System.IO.Ports.Parity.Mark,
                "space" => System.IO.Ports.Parity.Space,
                _ => System.IO.Ports.Parity.None
            };
            lock (_rxLock)
            {
                _rxQueue.Clear();
                _droppedBytes = 0;
            }
            _port.Open();
            return "";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string Close()
    {
        try
        {
            if (_port.IsOpen) _port.Close();
            lock (_rxLock)
            {
                _rxQueue.Clear();
                _droppedBytes = 0;
            }
            return "";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string Send(byte[] data)
    {
        if (_disposed || !_port.IsOpen) return "串口未打开";
        try
        {
            _port.Write(data, 0, data.Length);
            return "";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public SerialSessionReadResult DrainReceived(int maxBytes)
    {
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "maxBytes 必须大于 0");
        lock (_rxLock)
        {
            var take = Math.Min(maxBytes, _rxQueue.Count);
            var data = new byte[take];
            for (var i = 0; i < take; i++)
                data[i] = _rxQueue.Dequeue();
            var dropped = _droppedBytes;
            _droppedBytes = 0;
            return new SerialSessionReadResult(data, dropped, _rxQueue.Count);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Close(); } catch { }
        _port.DataReceived -= OnDataReceived;
        try { _port.Dispose(); } catch { }
    }
}
