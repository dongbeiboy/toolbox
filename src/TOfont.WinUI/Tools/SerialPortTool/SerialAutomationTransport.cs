using System.IO.Ports;
using System.Threading.Channels;
using TOfont.Core.Serial;

namespace TOfont.WinUI.Tools.SerialPortTool;

/// <summary>
/// 把页面已有的 SerialPort 适配为自动化脚本的传输层：
///   - RX 字节由页面 DataReceived 回调调用 <see cref="FeedRx"/> 推入队列；
///   - TX 在写锁保护下写入串口，并回调页面用于 TX 录制/帧解析。
/// </summary>
internal sealed class SerialAutomationTransport : IAutomationTransport
{
    private readonly Channel<byte[]> _rx = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false
    });

    private readonly SerialPort _port;
    private readonly object _writeLock;
    private readonly Action<byte[]>? _onTx;
    private byte[]? _pending;

    public SerialAutomationTransport(SerialPort port, object writeLock, Action<byte[]>? onTx = null)
    {
        _port = port;
        _writeLock = writeLock;
        _onTx = onTx;
    }

    public bool IsOpen => _port.IsOpen;

    /// <summary>由接收线程喂入原始字节（可跨任意切分）。</summary>
    public void FeedRx(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        _rx.Writer.TryWrite(data.ToArray());
    }

    /// <summary>串口关闭/页面卸载时终止接收等待，避免 ReadAsync 永久挂起。</summary>
    public void Complete(Exception? error = null) => _rx.Writer.TryComplete(error);

    private const int SendChunkBytes = 256;

    public ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = data.ToArray();
        var sent = 0;
        try
        {
            lock (_writeLock)
            {
                if (!_port.IsOpen) throw new InvalidOperationException("串口未打开");
                while (sent < bytes.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = Math.Min(SendChunkBytes, bytes.Length - sent);
                    _port.Write(bytes, sent, count);
                    sent += count;
                }
            }
        }
        finally
        {
            if (sent > 0)
                _onTx?.Invoke(sent == bytes.Length ? bytes : bytes[..sent]);
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (true)
        {
            byte[]? chunk;
            if (_pending != null)
            {
                chunk = _pending;
                _pending = null;
            }
            else if (!_rx.Reader.TryRead(out chunk))
            {
                if (!await _rx.Reader.WaitToReadAsync(cancellationToken))
                {
                    // 通道已正常结束：抛出可读错误，让 runner 报告失败而不是空转
                    throw new IOException("串口接收通道已关闭");
                }
                if (!_rx.Reader.TryRead(out chunk)) continue;
            }

            if (chunk.Length == 0) continue;
            var n = Math.Min(chunk.Length, buffer.Length);
            chunk.AsSpan(0, n).CopyTo(buffer.Span);
            if (n < chunk.Length) _pending = chunk[n..];
            return n;
        }
    }
}
