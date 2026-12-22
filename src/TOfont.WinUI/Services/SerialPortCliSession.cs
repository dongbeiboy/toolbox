using System.IO.Ports;
using TOfont.Core.Mcp;

namespace TOfont.WinUI.Services;

/// <summary>
/// 把 WinUI 的 <see cref="SerialPortCliService"/> 适配为 Core MCP 的 <see cref="ISerialSession"/>。
/// MCP 回环服务持有独立实例，与 GUI 串口页和现有 CLI HTTP 服务（8765）的串口互不干扰。
/// </summary>
public sealed class SerialPortCliSession : ISerialSession
{
    private const int GateTimeoutMs = 5000;
    private readonly SerialPortCliService _service = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public bool IsAvailable => !_disposed;
    public bool IsOpen => !_disposed && _service.IsOpen;
    public string? PortName => IsOpen ? _service.PortName : null;
    public int BaudRate => IsOpen ? _service.BaudRate : 0;
    public int DataBits => IsOpen ? _service.DataBits : 0;

    public string StopBits => IsOpen
        ? _service.StopBits switch
        {
            System.IO.Ports.StopBits.Two => "2",
            System.IO.Ports.StopBits.OnePointFive => "1.5",
            _ => "1"
        }
        : "1";

    public string Parity => IsOpen ? _service.Parity.ToString() : "None";

    public string[] ListPorts() => SerialPortCliService.ListPorts();

    public string Open(string port, int baud, int dataBits, string stopBits, string parity)
    {
        if (_disposed) return "串口会话已释放";
        if (!_gate.Wait(GateTimeoutMs)) return "串口会话繁忙（操作超时）";
        try
        {
            return _service.Open(port, baud, dataBits, stopBits, parity);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            _gate.Release();
        }
    }

    public string Close()
    {
        if (_disposed) return "";
        if (!_gate.Wait(GateTimeoutMs)) return "串口会话繁忙（关闭超时）";
        try
        {
            return _service.Close();
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>带超时的关闭，供服务停止流程使用；超时则放弃等待。</summary>
    public bool TryClose(TimeSpan timeout)
    {
        if (_disposed) return true;
        if (!_gate.Wait(timeout)) return false;
        try
        {
            _service.Close();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public string Send(byte[] data)
    {
        if (_disposed) return "串口未打开";
        if (!_gate.Wait(GateTimeoutMs)) return "串口会话繁忙（发送超时）";
        try
        {
            return _service.Send(data);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            _gate.Release();
        }
    }

    public SerialSessionReadResult DrainReceived(int maxBytes)
    {
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "maxBytes 必须大于 0");
        if (_disposed) return new SerialSessionReadResult([], 0, 0);
        if (!_gate.Wait(GateTimeoutMs)) return new SerialSessionReadResult([], 0, 0);
        try
        {
            var result = _service.DrainReceived(maxBytes);
            return new SerialSessionReadResult(result.Data, result.DroppedBytes, result.RemainingBytes);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // 超时后放弃等待，避免底层串口调用挂起导致退出/停服卡死
        if (_gate.Wait(500))
        {
            try
            {
                _service.Dispose();
            }
            catch
            {
            }
            finally
            {
                try { _gate.Release(); } catch { }
            }
        }
    }
}
