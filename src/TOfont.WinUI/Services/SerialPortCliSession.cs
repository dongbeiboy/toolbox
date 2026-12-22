using System.IO.Ports;
using TOfont.Core.Mcp;

namespace TOfont.WinUI.Services;

/// <summary>
/// 把 WinUI 的 <see cref="SerialPortCliService"/> 适配为 Core MCP 的 <see cref="ISerialSession"/>。
/// MCP 回环服务持有独立实例，与 GUI 串口页和现有 CLI HTTP 服务（8765）的串口互不干扰。
/// </summary>
public sealed class SerialPortCliSession : ISerialSession
{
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
        _gate.Wait();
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
        _gate.Wait();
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

    public string Send(byte[] data)
    {
        if (_disposed) return "串口未打开";
        _gate.Wait();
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
        _gate.Wait();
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
        try
        {
            _gate.Wait();
            try
            {
                _service.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
        }
        try { _gate.Dispose(); } catch { }
    }
}
