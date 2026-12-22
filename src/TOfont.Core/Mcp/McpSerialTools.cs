using System.Text.Json.Nodes;
using TOfont.Core.DataTools;
using TOfont.Core.Serial;

namespace TOfont.Core.Mcp;

/// <summary>串口工具：列表、打开、关闭、状态、发送、读取。通过 <see cref="ISerialSession"/> 注入真实/假后端。</summary>
internal static class McpSerialTools
{
    private const string EncodingDescription = "text 模式编码：utf-8（默认）/ gbk / ascii / utf-16le / utf-16be / big5。";
    private static readonly string[] EncodingChoices = ["utf-8", "gbk", "ascii", "utf-16le", "utf-16be", "big5"];
    private const int MaxSendBytes = 64 * 1024;
    private const int MaxReadBytes = 256 * 1024;

    public static IEnumerable<McpTool> CreateTools()
    {
        var readState = new SerialReadDecoderState();
        yield return CreateListPortsTool();
        yield return CreateOpenTool(readState);
        yield return CreateCloseTool(readState);
        yield return CreateStatusTool();
        yield return CreateSendTool();
        yield return CreateReadTool(readState);
    }

    /// <summary>跨 serial_read 调用的增量解码状态：保留被截断的多字节字符尾部字节。</summary>
    private sealed class SerialReadDecoderState
    {
        private readonly object _gate = new();
        private SerialTextCodec? _codec;
        private string? _encodingName;

        public string Decode(string encodingName, byte[] data)
        {
            lock (_gate)
            {
                if (_codec is null || !string.Equals(_encodingName, encodingName, StringComparison.OrdinalIgnoreCase))
                {
                    var encoding = SerialTextCodec.Resolve(encodingName)
                                   ?? throw new McpToolException($"未知编码: {encodingName}");
                    _codec = new SerialTextCodec(encoding);
                    _encodingName = encodingName;
                }
                return _codec.Decode(data);
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _codec?.Reset();
                _codec = null;
                _encodingName = null;
            }
        }
    }

    private static ISerialSession RequireSerial(McpToolContext context)
    {
        if (!context.Serial.IsAvailable)
            throw new McpToolException("串口后端不可用：当前宿主未配置串口会话。");
        return context.Serial;
    }

    private static JsonObject BuildStatus(ISerialSession session, string tool)
    {
        var open = session.IsOpen;
        return new JsonObject
        {
            ["tool"] = tool,
            ["available"] = session.IsAvailable,
            ["open"] = open,
            ["port"] = open ? session.PortName : null,
            ["baud"] = open ? session.BaudRate : 0,
            ["dataBits"] = open ? session.DataBits : 0,
            ["stopBits"] = open ? session.StopBits : "1",
            ["parity"] = open ? session.Parity : "None"
        };
    }

    private static McpTool CreateListPortsTool()
    {
        var schema = McpSchema.Object([]);
        return McpTool.Sync("serial_list_ports",
            "枚举当前系统可用串口名称（如 COM3）。",
            schema, (_, ctx) =>
            {
                var session = RequireSerial(ctx);
                var ports = session.ListPorts();
                var array = new JsonArray();
                foreach (var port in ports) array.Add(port);
                return McpJson.Serialize(new JsonObject
                {
                    ["tool"] = "serial_list_ports",
                    ["ports"] = array
                });
            });
    }

    private static McpTool CreateOpenTool(SerialReadDecoderState readState)
    {
        var schema = McpSchema.Object(["port"],
            ("port", McpSchema.String("串口名称，例如 COM3。", minLength: 1, maxLength: 128)),
            ("baud", McpSchema.Integer(1, 4_000_000, "波特率，默认 115200。")),
            ("dataBits", McpSchema.Integer(5, 8, "数据位 5~8，默认 8。")),
            ("stopBits", McpSchema.String("停止位：1（默认）/ 1.5 / 2。", enumValues: ["1", "1.5", "2"])),
            ("parity", McpSchema.String("校验位：none（默认）/ odd / even / mark / space。", enumValues: ["none", "odd", "even", "mark", "space"])));

        return McpTool.Sync("serial_open",
            "打开串口（使用宿主独立的串口会话，不影响 GUI 串口页与 CLI HTTP 服务；端口被占用时返回清晰错误）。",
            schema, (args, ctx) =>
            {
                var session = RequireSerial(ctx);
                var port = args.RequireString("port", 1, 128);
                var baud = args.GetInt("baud", 115200, 1, 4_000_000);
                var dataBits = args.GetInt("dataBits", 8, 5, 8);
                var stopBits = args.GetEnum("stopBits", ["1", "1.5", "2"], "1");
                var parityName = args.GetEnum("parity", ["none", "odd", "even", "mark", "space"], "none");
                var parity = parityName switch
                {
                    "odd" => "Odd",
                    "even" => "Even",
                    "mark" => "Mark",
                    "space" => "Space",
                    _ => "None"
                };

                var error = session.Open(port, baud, dataBits, stopBits, parity);
                if (!string.IsNullOrEmpty(error))
                    throw new McpToolException($"打开串口失败: {error}");
                readState.Reset();
                return McpJson.Serialize(BuildStatus(session, "serial_open"));
            });
    }

    private static McpTool CreateCloseTool(SerialReadDecoderState readState)
    {
        var schema = McpSchema.Object([]);
        return McpTool.Sync("serial_close",
            "关闭当前串口会话（未打开时视为成功）。",
            schema, (_, ctx) =>
            {
                var session = RequireSerial(ctx);
                var error = session.Close();
                if (!string.IsNullOrEmpty(error))
                    throw new McpToolException($"关闭串口失败: {error}");
                readState.Reset();
                return McpJson.Serialize(BuildStatus(session, "serial_close"));
            });
    }

    private static McpTool CreateStatusTool()
    {
        var schema = McpSchema.Object([]);
        return McpTool.Sync("serial_status",
            "查询当前串口会话状态（是否打开、端口、波特率、数据位、停止位、校验位）。",
            schema, (_, ctx) =>
            {
                var session = RequireSerial(ctx);
                return McpJson.Serialize(BuildStatus(session, "serial_status"));
            });
    }

    private static McpTool CreateSendTool()
    {
        var schema = McpSchema.Object(["data"],
            ("data", McpSchema.String("要发送的数据：mode=hex 时为十六进制字节串；mode=text 时为文本。单次最多 64 KiB。", minLength: 1, maxLength: 131_072)),
            ("mode", McpSchema.String("数据格式：hex（默认）/ text。", enumValues: ["hex", "text"])),
            ("encoding", McpSchema.String(EncodingDescription, enumValues: EncodingChoices)));

        return McpTool.Sync("serial_send",
            "向已打开的串口发送数据（HEX 或文本，文本支持多种编码），返回发送字节数。",
            schema, (args, ctx) =>
            {
                var session = RequireSerial(ctx);
                var dataText = args.RequireString("data", 1, 131_072);
                var mode = args.GetEnum("mode", ["hex", "text"], "hex");

                byte[] bytes;
                if (mode == "text")
                {
                    var encodingName = args.GetOptionalEnum("encoding", EncodingChoices) ?? "utf-8";
                    var encoding = SerialTextCodec.Resolve(encodingName)
                                   ?? throw new McpToolException($"未知编码: {encodingName}");
                    bytes = encoding.GetBytes(dataText);
                }
                else
                {
                    bytes = DataInput.ParseHex(dataText);
                }
                if (bytes.Length == 0)
                    throw new McpToolException("没有可发送的字节。");
                if (bytes.Length > MaxSendBytes)
                    throw new McpToolException($"发送数据过大：{bytes.Length} 字节，单次上限 {MaxSendBytes} 字节。");

                var error = session.Send(bytes);
                if (!string.IsNullOrEmpty(error))
                    throw new McpToolException($"发送失败: {error}");

                return McpJson.Serialize(new JsonObject
                {
                    ["tool"] = "serial_send",
                    ["sent"] = bytes.Length,
                    ["mode"] = mode,
                    ["hex"] = DataInput.FormatHex(bytes)
                });
            });
    }

    private static McpTool CreateReadTool(SerialReadDecoderState readState)
    {
        var schema = McpSchema.Object([],
            ("format", McpSchema.String("返回数据格式：hex（默认，空格分隔大写十六进制）/ text。", enumValues: ["hex", "text"])),
            ("encoding", McpSchema.String(EncodingDescription, enumValues: EncodingChoices)),
            ("maxBytes", McpSchema.Integer(1, MaxReadBytes, $"本次最多取出的字节数，默认 65536（最大 {MaxReadBytes}）。")));

        return McpTool.Sync("serial_read",
            "读取并取出串口接收缓冲中的数据（至多 maxBytes 字节），返回 HEX 或文本、丢弃计数与剩余字节数。",
            schema, (args, ctx) =>
            {
                var session = RequireSerial(ctx);
                if (!session.IsOpen)
                    throw new McpToolException("串口未打开，请先调用 serial_open。");
                var format = args.GetEnum("format", ["hex", "text"], "hex");
                var maxBytes = args.GetInt("maxBytes", 65536, 1, MaxReadBytes);

                string? encodingName = null;
                if (format == "text")
                {
                    encodingName = args.GetOptionalEnum("encoding", EncodingChoices) ?? "utf-8";
                    if (SerialTextCodec.Resolve(encodingName) is null)
                        throw new McpToolException($"未知编码: {encodingName}");
                }

                var received = session.DrainReceived(maxBytes);
                string data;
                if (format == "text")
                {
                    data = readState.Decode(encodingName!, received.Data);
                }
                else
                {
                    readState.Reset();
                    data = DataInput.FormatHex(received.Data);
                }

                return McpJson.Serialize(new JsonObject
                {
                    ["tool"] = "serial_read",
                    ["format"] = format,
                    ["bytes"] = received.Data.Length,
                    ["dropped"] = received.DroppedBytes,
                    ["remaining"] = received.RemainingBytes,
                    ["data"] = data
                });
            });
    }
}
