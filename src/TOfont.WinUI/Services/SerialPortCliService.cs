using System.IO.Ports;

namespace TOfont.WinUI.Services;

/// <summary>
/// CLI 模式的串口服务 — 独立于界面页面的 SerialPort 实例。
/// GUI 与 CLI 各自管理自己的串口，同时占用同一端口会返回错误。
/// 接收数据放入有界线程安全队列（超出 1 MiB 丢弃最旧数据并计数），供 HTTP API 读取。
/// </summary>
public sealed class SerialPortCliService : IDisposable
{
    private const int MaxBufferedBytes = 1024 * 1024;

    private readonly SerialPort _port = new();
    private readonly object _rxLock = new();
    private readonly Queue<byte> _rxQueue = new();
    private long _droppedBytes;
    private bool _disposed;

    /// <summary>接收数据事件（整块字节），供 SSE 实时推送订阅。</summary>
    public event Action<byte[]>? DataReceivedBlock;

    public bool IsOpen => _port.IsOpen;

    public string? PortName => _port.PortName;
    public int BaudRate => _port.BaudRate;
    public int DataBits => _port.DataBits;
    public StopBits StopBits => _port.StopBits;
    public Parity Parity => _port.Parity;

    public SerialPortCliService()
    {
        _port.DataReceived += OnDataReceived;
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        if (!_port.IsOpen) return;
        try
        {
            var count = _port.BytesToRead;
            if (count <= 0) return;
            var data = new byte[count];
            var read = _port.Read(data, 0, count);
            if (read <= 0) return;

            lock (_rxLock)
            {
                for (var i = 0; i < read; i++)
                    _rxQueue.Enqueue(data[i]);
                if (_rxQueue.Count > MaxBufferedBytes)
                {
                    var excess = _rxQueue.Count - MaxBufferedBytes;
                    for (var i = 0; i < excess; i++)
                        _rxQueue.Dequeue();
                    _droppedBytes += excess;
                }
            }

            // 触发 SSE 推送（Channel.TryWrite 线程安全，不会影响串口线程）
            DataReceivedBlock?.Invoke(data[..read]);
        }
        catch { /* 端口关闭竞态，忽略 */ }
    }

    public static string[] ListPorts()
    {
        try { return SerialPort.GetPortNames(); }
        catch { return []; }
    }

    public string Open(string port, int baud, int dataBits, string stopBits, string parity)
    {
        if (string.IsNullOrWhiteSpace(port))
            return "端口名不能为空";

        try
        {
            if (_disposed) return "串口服务已释放";
            if (_port.IsOpen) return $"串口 {_port.PortName} 已打开";
            _port.PortName = port.Trim();
            _port.BaudRate = baud > 0 ? baud : 115200;
            _port.DataBits = dataBits is 5 or 6 or 7 or 8 ? dataBits : 8;
            _port.StopBits = stopBits?.ToLowerInvariant() switch
            {
                "1.5" or "onepointfive" => StopBits.OnePointFive,
                "2" or "two" => StopBits.Two,
                _ => StopBits.One
            };
            _port.Parity = parity?.ToLowerInvariant() switch
            {
                "odd" => Parity.Odd,
                "even" => Parity.Even,
                "mark" => Parity.Mark,
                "space" => Parity.Space,
                _ => Parity.None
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

    /// <summary>发送字节。返回空串表示成功，否则返回错误信息。</summary>
    public string Send(byte[] data)
    {
        if (!_port.IsOpen) return "串口未打开";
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

    /// <summary>取走并清空接收队列，同时返回自上次读取以来因缓冲溢出丢弃的字节数。</summary>
    public SerialReadResult DrainReceived() => DrainReceived(int.MaxValue);

    /// <summary>
    /// 取走至多 maxBytes 个字节（其余保留在队列中），同时返回丢弃计数与队列剩余字节数。
    /// 供 MCP 串口工具按上限分段读取，避免一次性返回超大结果。
    /// </summary>
    public SerialReadResult DrainReceived(int maxBytes)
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
            return new SerialReadResult(data, dropped, _rxQueue.Count);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Close(); } catch { }
        _port.DataReceived -= OnDataReceived;
        _port.Dispose();
    }
}

/// <summary>CLI /api/read 读取结果：数据 + 缓冲溢出丢弃字节数（MCP 分段读取时附带剩余字节数）</summary>
public sealed record SerialReadResult(byte[] Data, long DroppedBytes, int RemainingBytes = 0);
