using System.Text;
using System.Text.Json;
using TOfont.Cli;
using TOfont.Core.Animation;
using TOfont.Core.DataTools;
using TOfont.Core.Firmware;
using TOfont.Core.Mcp;
using TOfont.Core.Svd;
using Xunit;

namespace TOfont.Tests;

// ============================================================================
// 公共测试辅助
// ============================================================================

internal sealed class TempWorkspace : IDisposable
{
    public string Dir { get; }

    public TempWorkspace(string prefix = "tofont-mcp-")
    {
        Dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
    }

    public string PathOf(string name) => Path.Combine(Dir, name);

    public string WriteBytes(string name, byte[] bytes)
    {
        var path = PathOf(name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public string WriteText(string name, string text)
    {
        var path = PathOf(name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); } catch { }
    }
}

internal sealed class FakeSerialSession : ISerialSession
{
    public List<string> Calls { get; } = [];
    public Queue<byte> ReceiveQueue { get; } = new();
    public string[] Ports { get; set; } = ["COM1", "COM2"];
    public string? OpenError { get; set; }
    public long DroppedBytes { get; set; }
    public byte[]? LastSent { get; private set; }

    public bool IsAvailable { get; set; } = true;
    public bool IsOpen { get; private set; }
    public string? PortName { get; private set; }
    public int BaudRate { get; private set; }
    public int DataBits { get; private set; }
    public string StopBits { get; private set; } = "1";
    public string Parity { get; private set; } = "None";

    public string[] ListPorts() => Ports;

    public string Open(string port, int baud, int dataBits, string stopBits, string parity)
    {
        Calls.Add($"open:{port}:{baud}:{dataBits}:{stopBits}:{parity}");
        if (!string.IsNullOrEmpty(OpenError)) return OpenError!;
        IsOpen = true;
        PortName = port;
        BaudRate = baud;
        DataBits = dataBits;
        StopBits = stopBits;
        Parity = parity;
        return "";
    }

    public string Close()
    {
        Calls.Add("close");
        IsOpen = false;
        return "";
    }

    public string Send(byte[] data)
    {
        Calls.Add($"send:{data.Length}");
        if (!IsOpen) return "串口未打开";
        LastSent = [.. data];
        return "";
    }

    public SerialSessionReadResult DrainReceived(int maxBytes)
    {
        Calls.Add($"drain:{maxBytes}");
        var take = Math.Min(maxBytes, ReceiveQueue.Count);
        var data = new byte[take];
        for (var i = 0; i < take; i++) data[i] = ReceiveQueue.Dequeue();
        var dropped = DroppedBytes;
        DroppedBytes = 0;
        return new SerialSessionReadResult(data, dropped, ReceiveQueue.Count);
    }

    public void Dispose()
    {
        IsOpen = false;
    }
}

internal static class McpTestHelper
{
    public static McpJsonRpcHandler CreateHandler(ISerialSession? session = null) =>
        new(McpToolRegistry.CreateDefault(session));

    public static string? Send(McpJsonRpcHandler handler, string json) =>
        handler.HandleJsonAsync(json).GetAwaiter().GetResult();

    public static JsonDocument SendDoc(McpJsonRpcHandler handler, string json)
    {
        var response = Send(handler, json);
        Assert.NotNull(response);
        return JsonDocument.Parse(response!);
    }

    public static (bool IsError, string Text) CallTool(McpJsonRpcHandler handler, string tool, string argumentsJson = "{}")
    {
        var request = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" +
                      tool + "\",\"arguments\":" + argumentsJson + "}}";
        using var doc = SendDoc(handler, request);
        var root = doc.RootElement;
        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        var result = root.GetProperty("result");
        var content = result.GetProperty("content");
        Assert.Equal(JsonValueKind.Array, content.ValueKind);
        var text = content[0].GetProperty("text").GetString() ?? "";
        var isError = result.TryGetProperty("isError", out var errorFlag) && errorFlag.GetBoolean();
        return (isError, text);
    }

    public static JsonDocument CallToolJson(McpJsonRpcHandler handler, string tool, string argumentsJson = "{}")
    {
        var (isError, text) = CallTool(handler, tool, argumentsJson);
        Assert.False(isError, text);
        return JsonDocument.Parse(text);
    }

    public static string AssertToolError(McpJsonRpcHandler handler, string tool, string argumentsJson = "{}")
    {
        var (isError, text) = CallTool(handler, tool, argumentsJson);
        Assert.True(isError, $"预期工具调用失败，但得到成功结果：{text}");
        return text;
    }
}

// ============================================================================
// 协议层测试
// ============================================================================

public class McpProtocolTests
{
    [Theory]
    [InlineData("2024-11-05")]
    [InlineData("2025-03-26")]
    [InlineData("2025-06-18")]
    public void Initialize_NegotiatesSupportedProtocolVersions(string version)
    {
        var handler = McpTestHelper.CreateHandler();
        var json = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = version,
                capabilities = new { },
                clientInfo = new { name = "test", version = "1.0" }
            }
        });
        using var doc = McpTestHelper.SendDoc(handler, json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("id").GetInt32());
        var result = root.GetProperty("result");
        Assert.Equal(version, result.GetProperty("protocolVersion").GetString());

        var serverInfo = result.GetProperty("serverInfo");
        Assert.Equal("tofont", serverInfo.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(serverInfo.GetProperty("version").GetString()));
        Assert.True(result.GetProperty("capabilities").GetProperty("tools").ValueKind == JsonValueKind.Object);
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("instructions").GetString()));
    }

    [Fact]
    public void Initialize_UnknownProtocolVersion_FallsBackToLatestSupported()
    {
        var handler = McpTestHelper.CreateHandler();
        var json = """{"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":"2099-01-01"}}""";
        using var doc = McpTestHelper.SendDoc(handler, json);
        Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("id").ValueKind);
        Assert.Equal("init", doc.RootElement.GetProperty("id").GetString());
        Assert.Equal(McpJsonRpcHandler.DefaultProtocolVersion,
            doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public void Notifications_ReturnNoResponse()
    {
        var handler = McpTestHelper.CreateHandler();
        Assert.Null(McpTestHelper.Send(handler, """{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Null(McpTestHelper.Send(handler, """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}"""));
        Assert.Null(McpTestHelper.Send(handler, """{"jsonrpc":"2.0","method":"unknown/notification"}"""));
    }

    [Fact]
    public void Ping_ReturnsEmptyObject()
    {
        var handler = McpTestHelper.CreateHandler();
        using var doc = McpTestHelper.SendDoc(handler, """{"jsonrpc":"2.0","id":5,"method":"ping"}""");
        var result = doc.RootElement.GetProperty("result");
        Assert.Equal(JsonValueKind.Object, result.ValueKind);
        Assert.Empty(result.EnumerateObject());
    }

    [Fact]
    public void ToolsList_ContainsAllRequiredToolsWithSchemas()
    {
        var handler = McpTestHelper.CreateHandler();
        using var doc = McpTestHelper.SendDoc(handler, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(JsonValueKind.Array, tools.ValueKind);

        var names = new List<string>();
        foreach (var tool in tools.EnumerateArray())
        {
            var name = tool.GetProperty("name").GetString()!;
            names.Add(name);
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()));
            var schema = tool.GetProperty("inputSchema");
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Object, schema.GetProperty("properties").ValueKind);
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        }
        Assert.Equal(names.Count, names.Distinct().Count());

        string[] expected =
        [
            "font_extract", "image_extract", "batch_extract",
            "crc_presets", "crc_compute", "checksum_compute", "data_transform", "radix_convert", "bitfield_ops", "hex_format",
            "firmware_info", "firmware_convert", "firmware_merge", "firmware_transform", "firmware_diff",
            "svd_info", "svd_search", "svd_decode", "svd_codegen",
            "serial_list_ports", "serial_open", "serial_close", "serial_status", "serial_send", "serial_read",
            "animation_export"
        ];
        foreach (var required in expected)
            Assert.Contains(required, names);
    }

    [Fact]
    public void ProtocolErrors_UseStandardJsonRpcCodes()
    {
        var handler = McpTestHelper.CreateHandler();

        // 解析错误 -32700
        using (var doc = McpTestHelper.SendDoc(handler, "{not json"))
        {
            Assert.Equal(McpJsonRpcHandler.ParseErrorCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("id").ValueKind);
        }

        // 无效请求 -32600
        using (var doc = McpTestHelper.SendDoc(handler, "[]"))
        {
            Assert.Equal(McpJsonRpcHandler.InvalidRequestCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
        using (var doc = McpTestHelper.SendDoc(handler, "42"))
        {
            Assert.Equal(McpJsonRpcHandler.InvalidRequestCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
        using (var doc = McpTestHelper.SendDoc(handler, """{"jsonrpc":"1.0","id":1,"method":"ping"}"""))
        {
            Assert.Equal(McpJsonRpcHandler.InvalidRequestCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("id").GetInt32());
        }
        using (var doc = McpTestHelper.SendDoc(handler, """{"jsonrpc":"2.0","id":1}"""))
        {
            Assert.Equal(McpJsonRpcHandler.InvalidRequestCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
        using (var doc = McpTestHelper.SendDoc(handler, """{"jsonrpc":"2.0","id":{},"method":"ping"}"""))
        {
            Assert.Equal(McpJsonRpcHandler.InvalidRequestCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("id").ValueKind);
        }

        // 方法不存在 -32601
        using (var doc = McpTestHelper.SendDoc(handler, """{"jsonrpc":"2.0","id":7,"method":"resources/list"}"""))
        {
            Assert.Equal(McpJsonRpcHandler.MethodNotFoundCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(7, doc.RootElement.GetProperty("id").GetInt32());
        }

        // 参数错误 -32602
        foreach (var request in new[]
                 {
                     """{"jsonrpc":"2.0","id":1,"method":"tools/call"}""",
                     """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":[]}""",
                     """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{}}""",
                     """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":123}}""",
                     """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"ping"}}""",
                     """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"crc_presets","arguments":[]}}""",
                     """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":"x"}"""
                 })
        {
            using var doc = McpTestHelper.SendDoc(handler, request);
            Assert.Equal(McpJsonRpcHandler.InvalidParamsCode, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
    }

    [Fact]
    public void Batch_ReturnsArrayOfResponses_AndSkipsNotifications()
    {
        var handler = McpTestHelper.CreateHandler();
        var batch = """
            [
              {"jsonrpc":"2.0","id":1,"method":"ping"},
              {"jsonrpc":"2.0","method":"notifications/initialized"},
              {"jsonrpc":"2.0","id":"abc","method":"nope"}
            ]
            """;
        var response = McpTestHelper.Send(handler, batch);
        Assert.NotNull(response);
        using var doc = JsonDocument.Parse(response!);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal(1, doc.RootElement[0].GetProperty("id").GetInt32());
        Assert.Equal("abc", doc.RootElement[1].GetProperty("id").GetString());
        Assert.Equal(McpJsonRpcHandler.MethodNotFoundCode, doc.RootElement[1].GetProperty("error").GetProperty("code").GetInt32());

        // 仅通知的批量请求无响应
        Assert.Null(McpTestHelper.Send(handler,
            """[{"jsonrpc":"2.0","method":"notifications/initialized"},{"jsonrpc":"2.0","method":"notifications/progress"}]"""));
    }

    [Fact]
    public void ToolArgumentValidation_ReturnsIsErrorResult_NotProtocolError()
    {
        var handler = McpTestHelper.CreateHandler();

        var unknownArg = McpTestHelper.AssertToolError(handler, "radix_convert",
            """{"value":1,"bogus":true}""");
        Assert.Contains("未知参数", unknownArg);
        Assert.Contains("bogus", unknownArg);

        var wrongType = McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"crc32","data":123}""");
        Assert.Contains("字符串", wrongType);

        var outOfRange = McpTestHelper.AssertToolError(handler, "font_extract",
            """{"text":"A","font":"Arial","size":3}""");
        Assert.Contains("超出范围", outOfRange);

        // 工具参数错误时仍返回 JSON-RPC result（而非 error）
        using var doc = McpTestHelper.SendDoc(handler,
            """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"radix_convert","arguments":{"value":1,"bogus":1}}}""");
        Assert.True(doc.RootElement.TryGetProperty("result", out _));
        Assert.False(doc.RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public void ToolExecutionFailure_DoesNotLeakStackTrace()
    {
        var handler = McpTestHelper.CreateHandler();
        var text = McpTestHelper.AssertToolError(handler, "svd_info", """{"xml":"<device><broken"}""");
        Assert.DoesNotContain("   at ", text);
        Assert.DoesNotContain("   at ", text.Replace("\r", ""));
        Assert.DoesNotContain("StackTrace", text);
    }
}

// ============================================================================
// 工具实现测试
// ============================================================================

public class McpToolTests
{
    private static string ResolveFont()
    {
        foreach (var name in new[] { "Arial", "Segoe UI", "Microsoft Sans Serif", "Tahoma" })
        {
            try
            {
                using var family = new System.Drawing.FontFamily(name);
                return name;
            }
            catch (ArgumentException)
            {
            }
        }
        throw new InvalidOperationException("找不到可用于测试的已安装字体。");
    }

    // ---------- 字模 / 图片 / PTL ----------

    [Fact]
    public void FontExtract_ReturnsJsonAndCArray()
    {
        var handler = McpTestHelper.CreateHandler();
        var font = ResolveFont();

        var args = JsonSerializer.Serialize(new { text = "A", font, size = 16, mode = "row", bitOrder = "msb", polarity = "positive", format = "json" });
        using (var doc = McpTestHelper.CallToolJson(handler, "font_extract", args))
        {
            var root = doc.RootElement;
            Assert.Equal("font", root.GetProperty("command").GetString());
            Assert.Equal(font, root.GetProperty("font").GetString());
            Assert.Equal(16, root.GetProperty("size").GetInt32());
            var glyph = root.GetProperty("glyphs")[0];
            Assert.Equal("A", glyph.GetProperty("char").GetString());
            Assert.Equal(65, glyph.GetProperty("codepoint").GetInt32());
            Assert.True(glyph.GetProperty("width").GetInt32() > 0);
            Assert.True(glyph.GetProperty("bytes").GetArrayLength() > 0);
        }

        var cText = McpTestHelper.CallTool(handler, "font_extract", JsonSerializer.Serialize(new { text = "AB", font }));
        Assert.False(cText.IsError);
        Assert.Contains("unsigned char char_0041[] = {", cText.Text);
        Assert.Contains("unsigned char char_0042[] = {", cText.Text);

        // 不同扫描设置应产生不同字节
        using var rowDoc = McpTestHelper.CallToolJson(handler, "font_extract",
            JsonSerializer.Serialize(new { text = "F", font, mode = "row", bitOrder = "msb", polarity = "positive", format = "json" }));
        using var colDoc = McpTestHelper.CallToolJson(handler, "font_extract",
            JsonSerializer.Serialize(new { text = "F", font, mode = "column", bitOrder = "lsb", polarity = "negative", format = "json" }));
        var rowBytes = rowDoc.RootElement.GetProperty("glyphs")[0].GetProperty("bytes").GetRawText();
        var colBytes = colDoc.RootElement.GetProperty("glyphs")[0].GetProperty("bytes").GetRawText();
        Assert.NotEqual(rowBytes, colBytes);
    }

    [Fact]
    public void FontExtract_Errors_AreClear()
    {
        var handler = McpTestHelper.CreateHandler();
        var unknownFont = McpTestHelper.AssertToolError(handler, "font_extract",
            """{"text":"A","font":"NoSuchFont_TOfont_MCP_123"}""");
        Assert.Contains("字体未安装", unknownFont);

        var tooLong = McpTestHelper.AssertToolError(handler, "font_extract",
            JsonSerializer.Serialize(new { text = new string('A', 300), font = ResolveFont() }));
        Assert.Contains("过长", tooLong);

        var blank = McpTestHelper.AssertToolError(handler, "font_extract",
            JsonSerializer.Serialize(new { text = "   \t", font = ResolveFont() }));
        Assert.Contains("没有可提取的字符", blank);

        var badMode = McpTestHelper.AssertToolError(handler, "font_extract",
            JsonSerializer.Serialize(new { text = "A", font = ResolveFont(), mode = "diagonal" }));
        Assert.Contains("无效", badMode);
    }

    [Fact]
    public void ImageExtract_LoadsPngAndSupportsCropScale()
    {
        using var ws = new TempWorkspace();
        var png = ws.PathOf("dot.png");
        using (var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(
                   4, 4, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul)))
        {
            bitmap.Erase(SkiaSharp.SKColors.White);
            bitmap.SetPixel(0, 0, SkiaSharp.SKColors.Black);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(png);
            data.SaveTo(fs);
        }

        var handler = McpTestHelper.CreateHandler();
        using (var doc = McpTestHelper.CallToolJson(handler, "image_extract",
                   JsonSerializer.Serialize(new { input = png, format = "json" })))
        {
            var glyph = doc.RootElement.GetProperty("glyphs")[0];
            Assert.Equal(4, glyph.GetProperty("width").GetInt32());
            Assert.Equal(4, glyph.GetProperty("height").GetInt32());
            Assert.Equal(0x80, glyph.GetProperty("bytes")[0].GetInt32());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "image_extract",
                   JsonSerializer.Serialize(new { input = png, scale = new { width = 8, height = 8 }, format = "json" })))
        {
            var glyph = doc.RootElement.GetProperty("glyphs")[0];
            Assert.Equal(8, glyph.GetProperty("width").GetInt32());
            Assert.Equal(8, glyph.GetProperty("height").GetInt32());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "image_extract",
                   JsonSerializer.Serialize(new { input = png, crop = new { x = 0, y = 0, width = 2, height = 2 }, format = "json" })))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("glyphs")[0].GetProperty("width").GetInt32());
        }

        var emptyCrop = McpTestHelper.AssertToolError(handler, "image_extract",
            JsonSerializer.Serialize(new { input = png, crop = new { x = 10, y = 10, width = 2, height = 2 } }));
        Assert.Contains("图像为空", emptyCrop);

        var missing = McpTestHelper.AssertToolError(handler, "image_extract",
            JsonSerializer.Serialize(new { input = ws.PathOf("missing.png") }));
        Assert.Contains("不存在", missing);

        var badThreshold = McpTestHelper.AssertToolError(handler, "image_extract",
            JsonSerializer.Serialize(new { input = png, threshold = 300 }));
        Assert.Contains("超出范围", badThreshold);

        var badCropField = McpTestHelper.AssertToolError(handler, "image_extract",
            JsonSerializer.Serialize(new { input = png, crop = new { x = 0, y = 0, width = 2, height = 2, extra = 1 } }));
        Assert.Contains("未知参数", badCropField);
    }

    [Fact]
    public void BatchExtract_ReadsPtlAndKeepsOrderWithDuplicates()
    {
        using var ws = new TempWorkspace();
        var ptl = ws.WriteText("chars.ptl", "AB\nA");
        var font = ResolveFont();
        var handler = McpTestHelper.CreateHandler();

        using var doc = McpTestHelper.CallToolJson(handler, "batch_extract",
            JsonSerializer.Serialize(new { ptl, font, format = "json" }));
        var glyphs = doc.RootElement.GetProperty("glyphs");
        Assert.Equal(3, glyphs.GetArrayLength());
        Assert.Equal("A", glyphs[0].GetProperty("char").GetString());
        Assert.Equal("B", glyphs[1].GetProperty("char").GetString());
        Assert.Equal("A", glyphs[2].GetProperty("char").GetString());

        var cText = McpTestHelper.CallTool(handler, "batch_extract", JsonSerializer.Serialize(new { ptl, font }));
        Assert.False(cText.IsError);
        Assert.Contains("char_0041_2[]", cText.Text);

        var missingPtl = McpTestHelper.AssertToolError(handler, "batch_extract",
            JsonSerializer.Serialize(new { ptl = ws.PathOf("none.ptl"), font }));
        Assert.Contains("不存在", missingPtl);
    }

    // ---------- CRC / 数据工具 ----------

    [Fact]
    public void CrcPresets_ListsAllBuiltInPresets()
    {
        var handler = McpTestHelper.CreateHandler();
        using var doc = McpTestHelper.CallToolJson(handler, "crc_presets");
        var presets = doc.RootElement.GetProperty("presets");
        Assert.Equal(CrcPresets.All.Count, presets.GetArrayLength());
        var ids = presets.EnumerateArray().Select(p => p.GetProperty("id").GetString()).ToList();
        Assert.Contains("crc16-modbus", ids);
        Assert.Contains("crc32", ids);
        Assert.Equal("0x4B37",
            presets.EnumerateArray().First(p => p.GetProperty("id").GetString() == "crc16-modbus").GetProperty("check").GetString());
    }

    [Theory]
    [InlineData("crc16-modbus", "313233343536373839", "0x4B37")]
    [InlineData("CRC-16/MODBUS", "313233343536373839", "0x4B37")]
    [InlineData("crc32", "313233343536373839", "0xCBF43926")]
    [InlineData("crc16-ccitt-false", "313233343536373839", "0x29B1")]
    public void CrcCompute_Presets_ReturnStandardCheckValues(string preset, string data, string expectedHex)
    {
        var handler = McpTestHelper.CreateHandler();
        var args = JsonSerializer.Serialize(new { preset, data });
        using var doc = McpTestHelper.CallToolJson(handler, "crc_compute", args);
        Assert.Equal(expectedHex, doc.RootElement.GetProperty("hex").GetString());
    }

    [Fact]
    public void CrcCompute_TextAndFileInputs_AndCustomParameters()
    {
        var handler = McpTestHelper.CreateHandler();
        using (var doc = McpTestHelper.CallToolJson(handler, "crc_compute",
                   """{"preset":"crc16-modbus","data":"123456789","dataFormat":"text","encoding":"ascii"}"""))
        {
            Assert.Equal("0x4B37", doc.RootElement.GetProperty("hex").GetString());
        }

        using var ws = new TempWorkspace();
        var file = ws.WriteText("check.bin", "123456789");
        using (var doc = McpTestHelper.CallToolJson(handler, "crc_compute",
                   JsonSerializer.Serialize(new { preset = "crc16-modbus", file })))
        {
            Assert.Equal("0x4B37", doc.RootElement.GetProperty("hex").GetString());
            Assert.Equal(9, doc.RootElement.GetProperty("inputBytes").GetInt32());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "crc_compute",
                   """{"width":16,"polynomial":"0x1021","initial":"0xFFFF","xorOut":0,"reflectIn":false,"reflectOut":false,"data":"313233343536373839"}"""))
        {
            Assert.Equal("custom", doc.RootElement.GetProperty("algorithm").GetString());
            Assert.Equal("0x29B1", doc.RootElement.GetProperty("hex").GetString());
        }
    }

    [Fact]
    public void Tools_TreatExplicitNullOptionalArgumentsAsAbsent()
    {
        var handler = McpTestHelper.CreateHandler();
        using (var doc = McpTestHelper.CallToolJson(handler, "crc_compute",
                   """{"preset":"crc32","data":"313233343536373839","initial":null,"xorOut":null,"width":null}"""))
        {
            Assert.Equal("0xCBF43926", doc.RootElement.GetProperty("hex").GetString());
        }

        using var ws = new TempWorkspace();
        var bin = ws.WriteBytes("null-opt.bin", [0xAA, 0xBB, 0xCC, 0xDD]);
        var hex = ws.PathOf("null-opt.hex");
        using (McpTestHelper.CallToolJson(handler, "firmware_convert", JsonSerializer.Serialize(
                   new Dictionary<string, object?>
                   {
                       ["input"] = bin, ["output"] = hex, ["to"] = "hex", ["startAddress"] = null
                   })))
        {
        }
        Assert.True(File.Exists(hex));

        var padded = ws.PathOf("null-opt-pad.bin");
        using (McpTestHelper.CallToolJson(handler, "firmware_transform", JsonSerializer.Serialize(
                   new Dictionary<string, object?>
                   {
                       ["input"] = bin, ["output"] = padded, ["to"] = "bin",
                       ["operation"] = "pad", ["length"] = 6, ["endAddress"] = null, ["fill"] = 0xFF
                   })))
        {
        }
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xFF, 0xFF }, File.ReadAllBytes(padded));
    }

    [Fact]
    public void CrcCompute_AppendToOutputFile_AndRejectsOversizedInlineHex()
    {
        var handler = McpTestHelper.CreateHandler();
        using var ws = new TempWorkspace();
        var small = ws.PathOf("small-appended.bin");
        using (var doc = McpTestHelper.CallToolJson(handler, "crc_compute",
                   JsonSerializer.Serialize(new { preset = "crc16-modbus", data = "01 02 03", action = "append", output = small })))
        {
            var root = doc.RootElement;
            Assert.True(File.Exists(small));
            Assert.Equal("01 02 03", root.GetProperty("outputHex").GetString()![..8]);
            Assert.Equal(small, root.GetProperty("output").GetString());
            Assert.Equal(File.ReadAllBytes(small).Length, root.GetProperty("outputBytes").GetInt32());
        }
        Assert.Contains("已存在", McpTestHelper.AssertToolError(handler, "crc_compute",
            JsonSerializer.Serialize(new { preset = "crc16-modbus", data = "01 02 03", action = "append", output = small })));

        var largeBytes = new byte[700_000];
        var large = ws.WriteBytes("large.bin", largeBytes);
        var err = McpTestHelper.AssertToolError(handler, "crc_compute",
            JsonSerializer.Serialize(new { preset = "crc32", file = large, action = "append" }));
        Assert.Contains("output", err);
        var largeOut = ws.PathOf("large-appended.bin");
        using (var doc = McpTestHelper.CallToolJson(handler, "crc_compute",
                   JsonSerializer.Serialize(new { preset = "crc32", file = large, action = "append", output = largeOut })))
        {
            Assert.False(doc.RootElement.TryGetProperty("outputHex", out _));
            Assert.Contains("已写入", doc.RootElement.GetProperty("outputHexOmitted").GetString());
        }
        Assert.Equal(largeBytes.Length + 4, File.ReadAllBytes(largeOut).Length);
    }

    [Fact]
    public void CrcCompute_AppendAndVerify()
    {
        var handler = McpTestHelper.CreateHandler();
        using var appendDoc = McpTestHelper.CallToolJson(handler, "crc_compute",
            """{"preset":"crc16-modbus","data":"01 02 03","action":"append","byteOrder":"little"}""");
        var appendRoot = appendDoc.RootElement;
        var outputHex = appendRoot.GetProperty("outputHex").GetString()!;
        Assert.Equal("01 02 03", outputHex[..8]);
        Assert.Equal(5, appendRoot.GetProperty("outputLength").GetInt32());
        Assert.Equal(2, appendRoot.GetProperty("appendedBytes").GetInt32());

        using var verifyDoc = McpTestHelper.CallToolJson(handler, "crc_compute",
            JsonSerializer.Serialize(new { preset = "crc16-modbus", data = outputHex, action = "verify", byteOrder = "little" }));
        Assert.True(verifyDoc.RootElement.GetProperty("valid").GetBoolean());
        Assert.Equal(3, verifyDoc.RootElement.GetProperty("payloadBytes").GetInt32());

        var tampered = outputHex[..^2] + "FF";
        using var badDoc = McpTestHelper.CallToolJson(handler, "crc_compute",
            JsonSerializer.Serialize(new { preset = "crc16-modbus", data = tampered, action = "verify", byteOrder = "little" }));
        Assert.False(badDoc.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public void CrcCompute_InvalidArguments_ReturnIsError()
    {
        var handler = McpTestHelper.CreateHandler();
        Assert.Contains("未知 CRC 预设", McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"nope","data":"00"}"""));
        Assert.Contains("不能同时使用", McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"crc32","width":16,"polynomial":1,"data":"00"}"""));
        Assert.Contains("超出", McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"width":8,"polynomial":"0x1FF","data":"00"}"""));
        Assert.Contains("缺少数据输入", McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"crc32"}"""));
        Assert.Contains("不能同时使用", McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"crc32","data":"00","file":"a.bin"}"""));
        var badHex = McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"crc32","data":"GG"}""");
        Assert.Contains("非法字符", badHex);
        Assert.Contains("不足以包含", McpTestHelper.AssertToolError(handler, "crc_compute",
            """{"preset":"crc32","data":"00","action":"verify"}"""));
    }

    [Fact]
    public void ChecksumCompute_SumXorLrc()
    {
        var handler = McpTestHelper.CreateHandler();
        using (var doc = McpTestHelper.CallToolJson(handler, "checksum_compute",
                   """{"algorithm":"sum","width":16,"data":"AA 55 01 FF"}"""))
        {
            Assert.Equal(0x1FFUL, doc.RootElement.GetProperty("value").GetUInt64());
            Assert.Equal("0x01FF", doc.RootElement.GetProperty("hex").GetString());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "checksum_compute",
                   """{"algorithm":"xor","data":"01 02"}"""))
        {
            Assert.Equal(3UL, doc.RootElement.GetProperty("value").GetUInt64());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "checksum_compute",
                   """{"algorithm":"lrc","data":"01 02"}"""))
        {
            Assert.Equal(0xFDUL, doc.RootElement.GetProperty("value").GetUInt64());
        }
        Assert.Contains("仅支持", McpTestHelper.AssertToolError(handler, "checksum_compute",
            """{"algorithm":"sum","width":12,"data":"00"}"""));
        Assert.Contains("仅适用于 sum", McpTestHelper.AssertToolError(handler, "checksum_compute",
            """{"algorithm":"xor","width":16,"data":"00"}"""));
    }

    [Fact]
    public void DataTransform_AllOperations()
    {
        var handler = McpTestHelper.CreateHandler();
        using (var doc = McpTestHelper.CallToolJson(handler, "data_transform",
                   """{"operation":"reverse-bytes","groupSize":2,"data":"12 34 56 78"}"""))
        {
            Assert.Equal("34 12 78 56", doc.RootElement.GetProperty("outputHex").GetString());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "data_transform",
                   """{"operation":"reverse-bits","groupSize":2,"data":"12 34"}"""))
        {
            Assert.Equal("2C 48", doc.RootElement.GetProperty("outputHex").GetString());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "data_transform",
                   """{"operation":"bitwise-not","data":"00 FF"}"""))
        {
            Assert.Equal("FF 00", doc.RootElement.GetProperty("outputHex").GetString());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "data_transform",
                   """{"operation":"negate","byteOrder":"little","data":"00 01"}"""))
        {
            Assert.Equal("00 FF", doc.RootElement.GetProperty("outputHex").GetString());
        }
        Assert.Contains("整数倍", McpTestHelper.AssertToolError(handler, "data_transform",
            """{"operation":"reverse-bytes","groupSize":3,"data":"01 02 03 04"}"""));
    }

    [Fact]
    public void RadixConvert_AndBitFieldOps()
    {
        var handler = McpTestHelper.CreateHandler();
        using (var doc = McpTestHelper.CallToolJson(handler, "radix_convert",
                   """{"value":"0xFF","bitWidth":8}"""))
        {
            Assert.Equal(255UL, doc.RootElement.GetProperty("value").GetUInt64());
            Assert.Equal("0b11111111", doc.RootElement.GetProperty("binary").GetString());
            Assert.Equal("0xFF", doc.RootElement.GetProperty("hexadecimal").GetString());
            Assert.Equal("0o377", doc.RootElement.GetProperty("octal").GetString());
            Assert.Equal("1111 1111", doc.RootElement.GetProperty("binaryGrouped").GetString());
        }
        Assert.Contains("超出", McpTestHelper.AssertToolError(handler, "radix_convert",
            """{"value":255,"bitWidth":4}"""));
        Assert.Contains("负数", McpTestHelper.AssertToolError(handler, "radix_convert",
            """{"value":"-1"}"""));
        Assert.Contains("无符号", McpTestHelper.AssertToolError(handler, "radix_convert",
            """{"value":-1}"""));

        using (var doc = McpTestHelper.CallToolJson(handler, "bitfield_ops",
                   """{"action":"extract","value":"0x1234","offset":4,"width":8}"""))
        {
            Assert.Equal(0x23UL, doc.RootElement.GetProperty("extracted").GetUInt64());
            Assert.Equal("00100011", doc.RootElement.GetProperty("binary").GetString());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "bitfield_ops",
                   """{"action":"write","value":"0x1234","offset":8,"width":8,"fieldValue":"0xAB"}"""))
        {
            Assert.Equal(0xAB34UL, doc.RootElement.GetProperty("result").GetUInt64());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "bitfield_ops",
                   """{"action":"mask","width":4}"""))
        {
            Assert.Equal(0xFUL, doc.RootElement.GetProperty("mask").GetUInt64());
            Assert.Equal("1111", doc.RootElement.GetProperty("binary").GetString());
        }
        Assert.Contains("超出", McpTestHelper.AssertToolError(handler, "bitfield_ops",
            """{"action":"write","value":0,"offset":0,"width":8,"fieldValue":"0x1FF"}"""));
    }

    [Fact]
    public void HexFormat_HexDumpAndCArray()
    {
        var handler = McpTestHelper.CreateHandler();
        var dump = McpTestHelper.CallTool(handler, "hex_format", """{"data":"41 42 43","format":"hexdump"}""");
        Assert.False(dump.IsError);
        Assert.Contains("00000000  41 42 43", dump.Text);
        Assert.Contains("|ABC|", dump.Text);

        var array = McpTestHelper.CallTool(handler, "hex_format",
            """{"data":"AA 55","format":"c_array","name":"buf","includeLength":true}""");
        Assert.False(array.IsError);
        Assert.Contains("const unsigned char buf[] = {", array.Text);
        Assert.Contains("0xAA, 0x55", array.Text);
        Assert.Contains("const unsigned int buf_len = 2;", array.Text);

        Assert.Contains("非法", McpTestHelper.AssertToolError(handler, "hex_format",
            """{"data":"00","format":"c_array","name":"1bad"}"""));
        Assert.Contains("超出范围", McpTestHelper.AssertToolError(handler, "hex_format",
            """{"data":"00","format":"c_array","bytesPerLine":65}"""));
    }

    [Fact]
    public void AnimationExport_ProducesHeader()
    {
        var project = new AnimationProject(8, 8);
        var frame = project.AddFrame(100);
        frame.Bitmap.SetPixel(0, 0, true);
        var json = AnimationProjectSerializer.Serialize(project);
        var handler = McpTestHelper.CreateHandler();

        var (isError, text) = McpTestHelper.CallTool(handler, "animation_export",
            JsonSerializer.Serialize(new { projectJson = json, format = "raw", symbolPrefix = "anim" }));
        Assert.False(isError, text);
        Assert.Contains("TOFONT_ANIMATION_ANIM_H", text);
        Assert.Contains("anim_frame_0", text);

        var (rleError, rleText) = McpTestHelper.CallTool(handler, "animation_export",
            JsonSerializer.Serialize(new { projectJson = json, format = "rle", symbolPrefix = "logo", includeDecoder = true }));
        Assert.False(rleError, rleText);
        Assert.Contains("TOFONT_ANIMATION_LOGO_H", rleText);

        Assert.Contains("缺少动画工程输入", McpTestHelper.AssertToolError(handler, "animation_export", "{}"));
        Assert.Contains("不能同时使用", McpTestHelper.AssertToolError(handler, "animation_export",
            JsonSerializer.Serialize(new { path = "a.json", projectJson = json })));
    }

    // ---------- 固件 ----------

    [Fact]
    public void FirmwareInfo_ReportsFormatStatisticsAndDigest()
    {
        using var ws = new TempWorkspace();
        var bytes = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD };
        var bin = ws.WriteBytes("app.bin", bytes);
        var handler = McpTestHelper.CreateHandler();

        using var doc = McpTestHelper.CallToolJson(handler, "firmware_info",
            JsonSerializer.Serialize(new { input = bin, baseAddress = "0x08000000" }));
        var root = doc.RootElement;
        Assert.Equal("BIN", root.GetProperty("format").GetString());
        Assert.Equal(1, root.GetProperty("statistics").GetProperty("segmentCount").GetInt32());
        Assert.Equal(4, root.GetProperty("statistics").GetProperty("dataBytes").GetInt32());
        Assert.Equal("0x8000000", root.GetProperty("statistics").GetProperty("minAddress").GetString());
        Assert.Equal("0x8000004", root.GetProperty("statistics").GetProperty("endAddress").GetString());
        Assert.Equal(FirmwareDigest.ComputeSha256(bytes), root.GetProperty("sha256").GetString());
        Assert.Equal(FirmwareDigest.FormatCrc32(FirmwareDigest.ComputeCrc32(bytes)), root.GetProperty("crc32").GetString());
        var segment = root.GetProperty("segments")[0];
        Assert.Equal("0x8000000", segment.GetProperty("address").GetString());
        Assert.Equal(4, segment.GetProperty("length").GetInt32());
    }

    [Fact]
    public void FirmwareConvert_AndTransform_RoundTrip()
    {
        using var ws = new TempWorkspace();
        var original = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD };
        var bin = ws.WriteBytes("a.bin", original);
        var hex = ws.PathOf("a.hex");
        var s19 = ws.PathOf("a.s19");
        var back = ws.PathOf("back.bin");
        var handler = McpTestHelper.CreateHandler();

        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_convert",
                   JsonSerializer.Serialize(new { input = bin, output = hex, to = "hex", baseAddress = "0x08000000" })))
        {
            Assert.Equal("Intel HEX", doc.RootElement.GetProperty("outputFormat").GetString());
        }
        Assert.True(File.Exists(hex));
        Assert.StartsWith(":", File.ReadAllText(hex));

        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_convert",
                   JsonSerializer.Serialize(new { input = hex, output = s19, to = "s19" })))
        {
            Assert.Equal("S19", doc.RootElement.GetProperty("outputFormat").GetString());
        }
        Assert.StartsWith("S", File.ReadAllText(s19));

        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_convert",
                   JsonSerializer.Serialize(new { input = s19, output = back, to = "bin" })))
        {
            Assert.Equal("BIN", doc.RootElement.GetProperty("outputFormat").GetString());
        }
        Assert.Equal(original, File.ReadAllBytes(back));

        // 输出文件已存在且未 overwrite -> 报错
        Assert.Contains("已存在", McpTestHelper.AssertToolError(handler, "firmware_convert",
            JsonSerializer.Serialize(new { input = bin, output = hex, to = "hex" })));
        // 覆盖成功
        McpTestHelper.CallToolJson(handler, "firmware_convert",
            JsonSerializer.Serialize(new { input = bin, output = hex, to = "hex", overwrite = true }));
        // 输出与输入相同 -> 报错
        Assert.Contains("不能与输入文件相同", McpTestHelper.AssertToolError(handler, "firmware_convert",
            JsonSerializer.Serialize(new { input = bin, output = bin, to = "bin", overwrite = true })));
        // 输出目录不存在
        Assert.Contains("输出目录不存在", McpTestHelper.AssertToolError(handler, "firmware_convert",
            JsonSerializer.Serialize(new { input = bin, output = ws.PathOf("nope\\out.bin"), to = "bin" })));

        // shift（输出 HEX 以保留绝对地址）
        var shifted = ws.PathOf("shift.hex");
        McpTestHelper.CallToolJson(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = shifted, to = "hex", operation = "shift", offset = "0x10", baseAddress = "0x100", overwrite = true }));
        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_info",
                   JsonSerializer.Serialize(new { input = shifted })))
        {
            Assert.Equal(4, doc.RootElement.GetProperty("statistics").GetProperty("dataBytes").GetInt32());
            Assert.Equal("0x110", doc.RootElement.GetProperty("statistics").GetProperty("minAddress").GetString());
        }
        // crop
        var cropped = ws.PathOf("crop.bin");
        McpTestHelper.CallToolJson(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = cropped, to = "bin", operation = "crop", start = 1, end = 3 }));
        Assert.Equal(new byte[] { 0xBB, 0xCC }, File.ReadAllBytes(cropped));
        // pad
        var padded = ws.PathOf("pad.bin");
        McpTestHelper.CallToolJson(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = padded, to = "bin", operation = "pad", length = 6, fill = 0xFF }));
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xFF, 0xFF }, File.ReadAllBytes(padded));

        // 错误路径
        Assert.Contains("end > start", McpTestHelper.AssertToolError(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = cropped, to = "bin", operation = "crop", start = 5, end = 5, overwrite = true })));
        Assert.Contains("只能提供", McpTestHelper.AssertToolError(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = padded, to = "bin", operation = "pad", overwrite = true })));
        var oversized = ws.PathOf("oversized.bin");
        Assert.Contains("超过上限", McpTestHelper.AssertToolError(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = oversized, to = "bin", operation = "pad", length = 500_000_000UL })));
        Assert.False(File.Exists(oversized));
        Assert.Contains("负数", McpTestHelper.AssertToolError(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = bin, output = shifted, to = "hex", operation = "shift", offset = -1, baseAddress = 0, overwrite = true })));
    }

    [Fact]
    public void FirmwareMerge_OverlapPoliciesAndHoleFill()
    {
        using var ws = new TempWorkspace();
        var first = ws.WriteBytes("first.bin", [0xAA, 0xBB]);
        var second = ws.WriteBytes("second.bin", [0xCC, 0xDD]);
        var handler = McpTestHelper.CreateHandler();

        var out1 = ws.PathOf("merged1.bin");
        McpTestHelper.CallToolJson(handler, "firmware_merge",
            JsonSerializer.Serialize(new
            {
                inputs = new object[]
                {
                    new { path = first, baseAddress = 0 },
                    new { path = second, baseAddress = 4 }
                },
                output = out1,
                to = "bin",
                holeFill = 0xFF
            }));
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xFF, 0xFF, 0xCC, 0xDD }, File.ReadAllBytes(out1));

        // 重叠且策略 error -> isError
        var out2 = ws.PathOf("merged2.bin");
        Assert.Contains("重叠", McpTestHelper.AssertToolError(handler, "firmware_merge",
            JsonSerializer.Serialize(new
            {
                inputs = new object[]
                {
                    new { path = first, baseAddress = 0 },
                    new { path = second, baseAddress = 0 }
                },
                output = out2,
                to = "bin"
            })));

        // overwrite：后者覆盖
        McpTestHelper.CallToolJson(handler, "firmware_merge",
            JsonSerializer.Serialize(new
            {
                inputs = new object[]
                {
                    new { path = first, baseAddress = 0 },
                    new { path = second, baseAddress = 0 }
                },
                output = out2,
                to = "bin",
                overlapPolicy = "overwrite"
            }));
        Assert.Equal(new byte[] { 0xCC, 0xDD }, File.ReadAllBytes(out2));

        // keep-existing：保留已有
        var out3 = ws.PathOf("merged3.bin");
        McpTestHelper.CallToolJson(handler, "firmware_merge",
            JsonSerializer.Serialize(new
            {
                inputs = new object[]
                {
                    new { path = first, baseAddress = 0, offset = 0 },
                    new { path = second, baseAddress = 0, offset = 0 }
                },
                output = out3,
                to = "bin",
                overlapPolicy = "keep-existing"
            }));
        Assert.Equal(new byte[] { 0xAA, 0xBB }, File.ReadAllBytes(out3));

        // 稀疏 HEX + fill_holes
        var sparseImage = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0, [0x01, 0x02]),
            new FirmwareSegment(4, [0x03, 0x04])
        ]);
        var sparseHex = ws.PathOf("sparse.hex");
        FirmwareFile.Save(sparseHex, sparseImage, FirmwareFormat.IntelHex);
        var filled = ws.PathOf("filled.bin");
        McpTestHelper.CallToolJson(handler, "firmware_transform",
            JsonSerializer.Serialize(new { input = sparseHex, output = filled, to = "bin", operation = "fill_holes", fill = 0xEE }));
        Assert.Equal(new byte[] { 0x01, 0x02, 0xEE, 0xEE, 0x03, 0x04 }, File.ReadAllBytes(filled));
    }

    [Fact]
    public void FirmwareDiff_PathsInlineAndLimits()
    {
        using var ws = new TempWorkspace();
        var left = ws.WriteBytes("left.bin", [0xAA, 0xBB, 0xCC, 0xDD]);
        var right = ws.WriteBytes("right.bin", [0xAA, 0xBB, 0xCC, 0xEE]);
        var handler = McpTestHelper.CreateHandler();

        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_diff",
                   JsonSerializer.Serialize(new
                   {
                       left = new { path = left, baseAddress = "0x08000000" },
                       right = new { path = right, baseAddress = "0x08000000" }
                   })))
        {
            var root = doc.RootElement;
            Assert.False(root.GetProperty("identical").GetBoolean());
            Assert.Equal(1, root.GetProperty("totalDifferentBytes").GetInt64());
            Assert.Equal("0x8000003", root.GetProperty("firstDifferenceAddress").GetString());
            Assert.Equal(1, root.GetProperty("ranges").GetArrayLength());
            Assert.Equal("0x8000003", root.GetProperty("ranges")[0].GetProperty("address").GetString());
            var row = root.GetProperty("rows")[0];
            Assert.Equal("0x8000000", row.GetProperty("address").GetString());
            Assert.StartsWith("AA BB CC DD", row.GetProperty("left").GetString());
            Assert.StartsWith("AA BB CC EE", row.GetProperty("right").GetString());
            Assert.Equal(0x00, byte.Parse(row.GetProperty("left").GetString()![^2..], System.Globalization.NumberStyles.HexNumber));
        }

        // 相同内容 -> identical
        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_diff",
                   JsonSerializer.Serialize(new
                   {
                       left = new { path = left },
                       right = new { hex = "AA BB CC DD" }
                   })))
        {
            Assert.True(doc.RootElement.GetProperty("identical").GetBoolean());
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("firstDifferenceAddress").ValueKind);
        }

        // base64 输入 + 限制
        var base64 = Convert.ToBase64String(new byte[] { 0xAA, 0xBB, 0xCC, 0xEE });
        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_diff",
                   JsonSerializer.Serialize(new
                   {
                       left = new { hex = "AA BB CC DD" },
                       right = new { base64 },
                       maxRanges = 0,
                       maxRows = 0
                   })))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("ranges").GetArrayLength());
            Assert.Equal(0, doc.RootElement.GetProperty("rows").GetArrayLength());
            Assert.Equal(1, doc.RootElement.GetProperty("totalRangeCount").GetInt32());
        }

        // 写入报告文件
        var report = ws.PathOf("diff.json");
        using (var doc = McpTestHelper.CallToolJson(handler, "firmware_diff",
                   JsonSerializer.Serialize(new
                   {
                       left = new { path = left },
                       right = new { path = right },
                       output = report
                   })))
        {
            Assert.Equal(report, doc.RootElement.GetProperty("output").GetString());
        }
        Assert.True(File.Exists(report));
        using (var reportDoc = JsonDocument.Parse(File.ReadAllText(report)))
        {
            Assert.False(reportDoc.RootElement.GetProperty("identical").GetBoolean());
        }
        Assert.Contains("已存在", McpTestHelper.AssertToolError(handler, "firmware_diff",
            JsonSerializer.Serialize(new
            {
                left = new { path = left },
                right = new { path = right },
                output = report
            })));
        Assert.Contains("只能提供", McpTestHelper.AssertToolError(handler, "firmware_diff",
            """{"left":{"path":"a.bin","hex":"00"},"right":{"hex":"00"}}"""));
        Assert.Contains("Base64", McpTestHelper.AssertToolError(handler, "firmware_diff",
            """{"left":{"base64":"!!!"},"right":{"hex":"00"}}"""));
    }

    // ---------- SVD ----------

    [Fact]
    public void SvdTools_InfoSearchDecodeCodegen()
    {
        var handler = McpTestHelper.CreateHandler();
        var xml = JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd });

        using (var doc = McpTestHelper.CallToolJson(handler, "svd_info", xml))
        {
            var root = doc.RootElement;
            Assert.Equal("STUB32", root.GetProperty("name").GetString());
            Assert.Equal(3, root.GetProperty("peripheralCount").GetInt32());
            Assert.True(root.GetProperty("registerCount").GetInt32() >= 4);
            var tim0 = root.GetProperty("peripherals")[0];
            Assert.Equal("TIM0", tim0.GetProperty("name").GetString());
            Assert.Equal("0x40000000", tim0.GetProperty("baseAddress").GetString());
            Assert.Contains("CR", tim0.GetProperty("registers").EnumerateArray().Select(e => e.GetString()!));
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "svd_search",
                   JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, query = "timer", kind = "field", limit = 1 })))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("items").GetArrayLength());
            Assert.True(root.GetProperty("truncated").GetBoolean());
            Assert.True(root.GetProperty("totalCount").GetInt32() > 1);
            Assert.Equal("field", root.GetProperty("items")[0].GetProperty("kind").GetString());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "svd_decode",
                   JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "TIM0", register = "CR", value = "0x5" })))
        {
            var root = doc.RootElement;
            Assert.Equal("0x40000000", root.GetProperty("address").GetString());
            Assert.Equal(32, root.GetProperty("width").GetInt32());
            var fields = root.GetProperty("fields").EnumerateArray().ToList();
            var en = fields.First(f => f.GetProperty("name").GetString() == "EN");
            Assert.Equal("Enabled", en.GetProperty("enum").GetString());
            Assert.Equal(1UL, en.GetProperty("rawValue").GetUInt64());
            var mode = fields.First(f => f.GetProperty("name").GetString() == "MODE");
            Assert.Equal(2UL, mode.GetProperty("rawValue").GetUInt64());
            Assert.Equal("PERIODIC", mode.GetProperty("enum").GetString());
            Assert.Equal("10", mode.GetProperty("binary").GetString());
        }

        var resetMacros = McpTestHelper.CallTool(handler, "svd_codegen",
            JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "TIM0", register = "CR", kind = "reset-macros" }));
        Assert.False(resetMacros.IsError);
        Assert.Contains("#define TIM0_CR_RESET_VALUE", resetMacros.Text);
        Assert.Contains("TIM0_CR_EN_ENABLED", resetMacros.Text);

        var init = McpTestHelper.CallTool(handler, "svd_codegen",
            JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "TIM0", register = "CR", kind = "init", value = "0x5" }));
        Assert.False(init.IsError);
        Assert.Contains("TIM0->CR = 0x00000005UL;", init.Text);

        var rmw = McpTestHelper.CallTool(handler, "svd_codegen",
            JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "TIM0", register = "CR", kind = "rmw", value = "0x5" }));
        Assert.False(rmw.IsError);
        Assert.Contains("TIM0->CR", rmw.Text);
        Assert.Contains("TIM0_CR_EN_Msk", rmw.Text);
    }

    [Fact]
    public void SvdTools_ErrorsAndPathInput()
    {
        using var ws = new TempWorkspace();
        var svdPath = ws.WriteText("sample.svd", SvdParserTests.SampleSvd);
        var handler = McpTestHelper.CreateHandler();

        using (var doc = McpTestHelper.CallToolJson(handler, "svd_info", JsonSerializer.Serialize(new { path = svdPath })))
        {
            Assert.Equal("STUB32", doc.RootElement.GetProperty("name").GetString());
        }

        Assert.Contains("不能同时使用", McpTestHelper.AssertToolError(handler, "svd_info",
            JsonSerializer.Serialize(new { path = svdPath, xml = SvdParserTests.SampleSvd })));
        Assert.Contains("缺少 SVD 输入", McpTestHelper.AssertToolError(handler, "svd_info", "{}"));
        Assert.Contains("未找到外设", McpTestHelper.AssertToolError(handler, "svd_decode",
            JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "NOPE", register = "CR", value = 1 })));
        Assert.Contains("未找到寄存器", McpTestHelper.AssertToolError(handler, "svd_decode",
            JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "TIM0", register = "NOPE", value = 1 })));
        Assert.Contains("超出", McpTestHelper.AssertToolError(handler, "svd_decode",
            JsonSerializer.Serialize(new { xml = SvdParserTests.SampleSvd, peripheral = "TIM0", register = "CR", value = "0x100000000" })));
        Assert.Contains("根元素必须是", McpTestHelper.AssertToolError(handler, "svd_info", """{"xml":"<not-svd/>"}"""));
    }

    // ---------- 串口（fake session） ----------

    [Fact]
    public void SerialTools_WithFakeSession_OpenSendReadClose()
    {
        var fake = new FakeSerialSession();
        var handler = McpTestHelper.CreateHandler(fake);

        using (var doc = McpTestHelper.CallToolJson(handler, "serial_list_ports"))
        {
            var ports = doc.RootElement.GetProperty("ports").EnumerateArray().Select(p => p.GetString()).ToArray();
            Assert.Equal(new[] { "COM1", "COM2" }, ports);
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "serial_status"))
        {
            Assert.False(doc.RootElement.GetProperty("open").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("available").GetBoolean());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "serial_open",
                   """{"port":"COM3","baud":9600,"dataBits":7,"stopBits":"1.5","parity":"even"}"""))
        {
            Assert.True(doc.RootElement.GetProperty("open").GetBoolean());
            Assert.Equal("COM3", doc.RootElement.GetProperty("port").GetString());
            Assert.Equal(9600, doc.RootElement.GetProperty("baud").GetInt32());
            Assert.Equal(7, doc.RootElement.GetProperty("dataBits").GetInt32());
            Assert.Equal("1.5", doc.RootElement.GetProperty("stopBits").GetString());
            Assert.Equal("Even", doc.RootElement.GetProperty("parity").GetString());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "serial_send", """{"data":"AA 55 01"}"""))
        {
            Assert.Equal(3, doc.RootElement.GetProperty("sent").GetInt32());
            Assert.Equal(new byte[] { 0xAA, 0x55, 0x01 }, fake.LastSent);
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "serial_send",
                   """{"data":"你好","mode":"text","encoding":"gbk"}"""))
        {
            Assert.Equal(4, doc.RootElement.GetProperty("sent").GetInt32());
            Assert.Equal(new byte[] { 0xC4, 0xE3, 0xBA, 0xC3 }, fake.LastSent);
        }

        foreach (var b in new byte[] { 0x11, 0x22, 0x33 }) fake.ReceiveQueue.Enqueue(b);
        fake.DroppedBytes = 5;
        using (var doc = McpTestHelper.CallToolJson(handler, "serial_read", """{"format":"hex","maxBytes":2}"""))
        {
            Assert.Equal("11 22", doc.RootElement.GetProperty("data").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("bytes").GetInt32());
            Assert.Equal(5, doc.RootElement.GetProperty("dropped").GetInt64());
            Assert.Equal(1, doc.RootElement.GetProperty("remaining").GetInt32());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "serial_read", """{"format":"hex","maxBytes":8}"""))
        {
            Assert.Equal("33", doc.RootElement.GetProperty("data").GetString());
            Assert.Equal(0, doc.RootElement.GetProperty("remaining").GetInt32());
        }
        foreach (var b in Encoding.UTF8.GetBytes("你好")) fake.ReceiveQueue.Enqueue(b);
        using (var doc = McpTestHelper.CallToolJson(handler, "serial_read", """{"format":"text","encoding":"utf-8"}"""))
        {
            Assert.Equal("你好", doc.RootElement.GetProperty("data").GetString());
            Assert.Equal(6, doc.RootElement.GetProperty("bytes").GetInt32());
        }

        // 多字节字符被 maxBytes 截断时保留解码状态，下次读取继续
        foreach (var b in Encoding.UTF8.GetBytes("你好")) fake.ReceiveQueue.Enqueue(b);
        using (var doc = McpTestHelper.CallToolJson(handler, "serial_read",
                   """{"format":"text","encoding":"utf-8","maxBytes":4}"""))
        {
            Assert.Equal("你", doc.RootElement.GetProperty("data").GetString());
            Assert.Equal(4, doc.RootElement.GetProperty("bytes").GetInt32());
            Assert.Equal(2, doc.RootElement.GetProperty("remaining").GetInt32());
        }
        using (var doc = McpTestHelper.CallToolJson(handler, "serial_read",
                   """{"format":"text","encoding":"utf-8","maxBytes":4}"""))
        {
            Assert.Equal("好", doc.RootElement.GetProperty("data").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("bytes").GetInt32());
        }

        using (var doc = McpTestHelper.CallToolJson(handler, "serial_close"))
        {
            Assert.False(doc.RootElement.GetProperty("open").GetBoolean());
        }
        Assert.Contains("串口未打开", McpTestHelper.AssertToolError(handler, "serial_read", "{}"));

        // 参数校验 / 错误
        Assert.Contains("超出范围", McpTestHelper.AssertToolError(handler, "serial_open", """{"port":"COM3","baud":0}"""));
        Assert.Contains("超出范围", McpTestHelper.AssertToolError(handler, "serial_open", """{"port":"COM3","dataBits":9}"""));
        Assert.Contains("无效", McpTestHelper.AssertToolError(handler, "serial_open", """{"port":"COM3","parity":"weird"}"""));
        Assert.Contains("未打开", McpTestHelper.AssertToolError(handler, "serial_send", """{"data":"00"}"""));
        Assert.Contains("无效", McpTestHelper.AssertToolError(handler, "serial_send",
            """{"data":"hi","mode":"text","encoding":"nope"}"""));
        Assert.Contains("非法字符", McpTestHelper.AssertToolError(handler, "serial_send", """{"data":"GG"}"""));

        fake.OpenError = "端口被占用";
        Assert.Contains("端口被占用", McpTestHelper.AssertToolError(handler, "serial_open", """{"port":"COM9"}"""));
    }

    [Fact]
    public void SerialTools_WithoutBackend_ReturnClearError()
    {
        var handler = McpTestHelper.CreateHandler();
        foreach (var (tool, args) in new[]
                 {
                     ("serial_list_ports", "{}"),
                     ("serial_status", "{}"),
                     ("serial_open", """{"port":"COM1"}"""),
                     ("serial_close", "{}"),
                     ("serial_send", """{"data":"00"}"""),
                     ("serial_read", "{}")
                 })
        {
            var text = McpTestHelper.AssertToolError(handler, tool, args);
            Assert.Contains("串口后端不可用", text);
        }
    }
}

// ============================================================================
// CLI 新命令与 mcp stdio 测试
// ============================================================================

public class McpCliTests
{
    private static (int Code, string Out, string Err) RunCli(params string[] args) => RunCliWithInput("", args);

    private static (int Code, string Out, string Err) RunCliWithInput(string input, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Execute(args, stdout, stderr, new StringReader(input));
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Help_ListsNewCommands()
    {
        var (code, stdout, stderr) = RunCli("--help");
        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal("", stderr);
        Assert.Contains("Usage: TOfont.Cli", stdout);
        foreach (var command in new[] { "crc", "data", "firmware", "svd", "mcp", "checksum", "transform", "radix", "bitfield", "hexdump", "carray", "convert", "merge", "diff", "search", "decode", "codegen" })
            Assert.Contains(command, stdout);
    }

    [Fact]
    public void Crc_ComputePresetsCustomListAndErrors()
    {
        var (code, stdout, _) = RunCli("crc", "--preset", "crc16-modbus", "--data", "313233343536373839");
        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("0x4B37", stdout);

        var (jsonCode, jsonOut, _) = RunCli("crc", "--preset", "crc32", "--data", "313233343536373839", "--json");
        Assert.Equal(ExitCodes.Success, jsonCode);
        using (var doc = JsonDocument.Parse(jsonOut))
        {
            Assert.Equal("crc", doc.RootElement.GetProperty("command").GetString());
            Assert.Equal("0xCBF43926", doc.RootElement.GetProperty("hex").GetString());
            Assert.Equal(9, doc.RootElement.GetProperty("inputBytes").GetInt32());
        }

        var (customCode, customOut, _) = RunCli("crc", "--width", "16", "--poly", "0x1021", "--init", "0xFFFF",
            "--data", "313233343536373839", "--json");
        Assert.Equal(ExitCodes.Success, customCode);
        using (var doc = JsonDocument.Parse(customOut))
            Assert.Equal("0x29B1", doc.RootElement.GetProperty("hex").GetString());

        var (listCode, listOut, _) = RunCli("crc", "--action", "list", "--json");
        Assert.Equal(ExitCodes.Success, listCode);
        using (var doc = JsonDocument.Parse(listOut))
            Assert.Equal(CrcPresets.All.Count, doc.RootElement.GetProperty("presets").GetArrayLength());

        // 附加 + 校验
        var (appendCode, appendOut, _) = RunCli("crc", "--preset", "crc16-modbus", "--data", "01 02 03",
            "--action", "append", "--byte-order", "little", "--json");
        Assert.Equal(ExitCodes.Success, appendCode);
        string combined;
        using (var doc = JsonDocument.Parse(appendOut))
            combined = doc.RootElement.GetProperty("outputHex").GetString()!;
        var (verifyCode, verifyOut, _) = RunCli("crc", "--preset", "crc16-modbus", "--data", combined,
            "--action", "verify", "--byte-order", "little");
        Assert.Equal(ExitCodes.Success, verifyCode);
        Assert.Contains("PASS", verifyOut);

        var (badVerifyCode, badVerifyOut, _) = RunCli("crc", "--preset", "crc16-modbus", "--data", combined[..^2] + "FF",
            "--action", "verify", "--byte-order", "little");
        Assert.Equal(ExitCodes.Failure, badVerifyCode);
        Assert.Contains("FAIL", badVerifyOut);

        // 错误路径
        Assert.Equal(ExitCodes.Usage, RunCli("crc", "--preset", "nope", "--data", "00").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("crc", "--preset", "crc32", "--width", "16", "--poly", "1", "--data", "00").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("crc", "--preset", "crc32").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("crc", "--preset", "crc32", "--data", "GG").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("crc", "--preset", "crc32", "--data", "00", "--action", "verify").Code);
        Assert.Equal(ExitCodes.Failure, RunCli("crc", "--preset", "crc32", "--data-file", "no-such-file.bin").Code);
    }

    [Fact]
    public void Crc_ReadsStdinAndDataFile()
    {
        var (code, stdout, _) = RunCliWithInput("313233343536373839", "crc", "--preset", "crc16-modbus", "--data", "-");
        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("0x4B37", stdout);

        using var ws = new TempWorkspace();
        var file = ws.WriteBytes("data.bin", Encoding.ASCII.GetBytes("123456789"));
        var (fileCode, fileOut, _) = RunCli("crc", "--preset", "crc16-modbus", "--data-file", file);
        Assert.Equal(ExitCodes.Success, fileCode);
        Assert.Contains("0x4B37", fileOut);
    }

    [Fact]
    public void DataSubcommands_WorkAndValidate()
    {
        var (sumCode, sumOut, _) = RunCli("data", "checksum", "--algorithm", "sum", "--width", "16", "--data", "AA 55 01 FF", "--json");
        Assert.Equal(ExitCodes.Success, sumCode);
        using (var doc = JsonDocument.Parse(sumOut))
            Assert.Equal(0x1FFUL, doc.RootElement.GetProperty("value").GetUInt64());

        var (xorCode, xorOut, _) = RunCli("data", "checksum", "--algorithm", "xor", "--data", "01 02");
        Assert.Equal(ExitCodes.Success, xorCode);
        Assert.Contains("0x03", xorOut);
        var (lrcCode, lrcOut, _) = RunCli("data", "checksum", "--algorithm", "lrc", "--data", "01 02");
        Assert.Equal(ExitCodes.Success, lrcCode);
        Assert.Contains("0xFD", lrcOut);

        var (tCode, tOut, _) = RunCli("data", "transform", "--op", "reverse-bytes", "--group", "2", "--data", "12 34 56 78");
        Assert.Equal(ExitCodes.Success, tCode);
        Assert.Equal("34 12 78 56", tOut.Trim());
        var (rCode, rOut, _) = RunCli("data", "transform", "--op", "reverse-bits", "--group", "2", "--data", "12 34");
        Assert.Equal(ExitCodes.Success, rCode);
        Assert.Equal("2C 48", rOut.Trim());
        var (nCode, nOut, _) = RunCli("data", "transform", "--op", "negate", "--byte-order", "little", "--data", "00 01");
        Assert.Equal(ExitCodes.Success, nCode);
        Assert.Equal("00 FF", nOut.Trim());

        var (radixCode, radixOut, _) = RunCli("data", "radix", "--value", "0xFF", "--bit-width", "8", "--json");
        Assert.Equal(ExitCodes.Success, radixCode);
        using (var doc = JsonDocument.Parse(radixOut))
        {
            Assert.Equal("255", doc.RootElement.GetProperty("decimal").GetRawText());
            Assert.Equal("0b11111111", doc.RootElement.GetProperty("binary").GetString());
            Assert.Equal("0xFF", doc.RootElement.GetProperty("hexadecimal").GetString());
        }

        var (bfCode, bfOut, _) = RunCli("data", "bitfield", "--action", "extract", "--value", "0x1234", "--offset", "4", "--width", "8");
        Assert.Equal(ExitCodes.Success, bfCode);
        Assert.Contains("0x23", bfOut);
        var (bfWriteCode, bfWriteOut, _) = RunCli("data", "bitfield", "--action", "write", "--value", "0x1234", "--offset", "8", "--width", "8", "--field-value", "0xAB", "--json");
        Assert.Equal(ExitCodes.Success, bfWriteCode);
        using (var doc = JsonDocument.Parse(bfWriteOut))
            Assert.Equal(0xAB34UL, doc.RootElement.GetProperty("result").GetUInt64());

        var (dumpCode, dumpOut, _) = RunCli("data", "hexdump", "--data", "41 42 43");
        Assert.Equal(ExitCodes.Success, dumpCode);
        Assert.Contains("00000000  41 42 43", dumpOut);

        var (arrCode, arrOut, _) = RunCli("data", "carray", "--data", "AA 55", "--name", "buf");
        Assert.Equal(ExitCodes.Success, arrCode);
        Assert.Contains("unsigned char buf[] = {", arrOut);

        var (jsonDumpCode, jsonDumpOut, _) = RunCli("data", "hexdump", "--data", "41 42", "--json");
        Assert.Equal(ExitCodes.Success, jsonDumpCode);
        using (var doc = JsonDocument.Parse(jsonDumpOut))
        {
            Assert.Equal("hexdump", doc.RootElement.GetProperty("command").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("inputBytes").GetInt32());
            Assert.Contains("41 42", doc.RootElement.GetProperty("dump").GetString());
        }

        var (jsonArrCode, jsonArrOut, _) = RunCli("data", "carray", "--data", "AA 55", "--name", "buf", "--json");
        Assert.Equal(ExitCodes.Success, jsonArrCode);
        using (var doc = JsonDocument.Parse(jsonArrOut))
        {
            Assert.Equal("carray", doc.RootElement.GetProperty("command").GetString());
            Assert.Equal("buf", doc.RootElement.GetProperty("name").GetString());
            Assert.Contains("unsigned char buf[] = {", doc.RootElement.GetProperty("code").GetString());
        }

        // 选项值恰为 -h / --help 时不应被当作帮助劫持
        var (hijackCode, hijackOut, hijackErr) = RunCli("crc", "--preset", "crc32", "--data", "-h");
        Assert.Equal(ExitCodes.Usage, hijackCode);
        Assert.Equal("", hijackOut);
        Assert.Contains("error:", hijackErr);

        // --output 写入 UTF-8 无 BOM 文件
        using var ws = new TempWorkspace();
        var outFile = ws.PathOf("out.txt");
        var (outCode, outStdout, _) = RunCli("data", "hexdump", "--data", "41", "--output", outFile);
        Assert.Equal(ExitCodes.Success, outCode);
        Assert.Equal("", outStdout);
        var bytes = File.ReadAllBytes(outFile);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains("41", File.ReadAllText(outFile));

        // 错误路径
        Assert.Equal(ExitCodes.Usage, RunCli("data").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "nope").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "checksum", "--algorithm", "sum", "--width", "12", "--data", "00").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "transform", "--op", "nope", "--data", "00").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "transform", "--op", "reverse-bytes", "--group", "3", "--data", "01 02 03 04").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "radix", "--value", "0xFF", "--bit-width", "4").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "bitfield", "--action", "extract", "--value", "1", "--offset", "63", "--width", "8").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "carray", "--data", "00", "--name", "1bad").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("data", "hexdump").Code);
    }

    [Fact]
    public void FirmwareCli_RoundTripMergeTransformDiff()
    {
        using var ws = new TempWorkspace();
        var original = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD };
        var bin = ws.WriteBytes("a.bin", original);

        var (infoCode, infoOut, _) = RunCli("firmware", "info", "--input", bin, "--base-address", "0x08000000", "--json");
        Assert.Equal(ExitCodes.Success, infoCode);
        using (var doc = JsonDocument.Parse(infoOut))
        {
            Assert.Equal("BIN", doc.RootElement.GetProperty("format").GetString());
            Assert.Equal(4, doc.RootElement.GetProperty("dataBytes").GetInt32());
            Assert.Equal("0x8000000", doc.RootElement.GetProperty("minAddress").GetString());
            Assert.Equal(FirmwareDigest.ComputeSha256(original), doc.RootElement.GetProperty("sha256").GetString());
        }

        var hex = ws.PathOf("a.hex");
        var (convCode, convOut, _) = RunCli("firmware", "convert", "--input", bin, "--output", hex,
            "--to", "hex", "--base-address", "0x08000000");
        Assert.Equal(ExitCodes.Success, convCode);
        Assert.Contains("已写入", convOut);
        Assert.StartsWith(":", File.ReadAllText(hex));

        var bin2 = ws.PathOf("a2.bin");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "convert", "--input", hex, "--output", bin2, "--to", "bin").Code);
        Assert.Equal(original, File.ReadAllBytes(bin2));

        var s19 = ws.PathOf("a.s19");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "convert", "--input", bin, "--output", s19, "--to", "s19").Code);
        Assert.StartsWith("S", File.ReadAllText(s19));

        // 覆盖保护
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "convert", "--input", bin, "--output", hex, "--to", "hex").Code);
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "convert", "--input", bin, "--output", hex, "--to", "hex", "--overwrite").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "convert", "--input", bin, "--output", bin, "--to", "bin", "--overwrite").Code);

        // merge（含基址）
        var second = ws.WriteBytes("b.bin", [0x11, 0x22]);
        var merged = ws.PathOf("merged.bin");
        var (mergeCode, mergeOut, _) = RunCli("firmware", "merge",
            "--input", bin, "--base-address", "0", "--input", second, "--base-address", "6",
            "--output", merged, "--to", "bin", "--hole-fill", "0xFF");
        Assert.Equal(ExitCodes.Success, mergeCode);
        Assert.Contains("合并输入数: 2", mergeOut);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xFF, 0xFF, 0x11, 0x22 }, File.ReadAllBytes(merged));

        // merge 重叠报错
        var overlap = ws.PathOf("overlap.bin");
        Assert.Equal(ExitCodes.Failure, RunCli("firmware", "merge",
            "--input", bin, "--input", second, "--output", overlap, "--to", "bin").Code);
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "merge",
            "--input", bin, "--input", second, "--output", overlap, "--to", "bin", "--overlap", "overwrite").Code);
        Assert.Equal(new byte[] { 0x11, 0x22, 0xCC, 0xDD }, File.ReadAllBytes(overlap));

        // shift / crop / fill / pad
        var shifted = ws.PathOf("shifted.hex");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "shift", "--input", bin, "--offset", "0x10",
            "--base-address", "0x100", "--output", shifted, "--to", "hex").Code);
        var (shiftInfoCode, shiftInfo, _) = RunCli("firmware", "info", "--input", shifted, "--json");
        Assert.Equal(ExitCodes.Success, shiftInfoCode);
        using (var doc = JsonDocument.Parse(shiftInfo))
            Assert.Equal("0x110", doc.RootElement.GetProperty("minAddress").GetString());
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "shift", "--input", bin, "--offset", "-1",
            "--output", shifted, "--to", "hex", "--overwrite").Code);

        var cropped = ws.PathOf("cropped.bin");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "crop", "--input", bin, "--start", "1", "--end", "3",
            "--output", cropped, "--to", "bin").Code);
        Assert.Equal(new byte[] { 0xBB, 0xCC }, File.ReadAllBytes(cropped));
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "crop", "--input", bin, "--start", "3", "--end", "3",
            "--output", cropped, "--to", "bin", "--overwrite").Code);

        var jsonMerged = ws.PathOf("merged.json");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "merge",
            "--input", bin, "--base-address", "0", "--input", second, "--base-address", "4",
            "--output", jsonMerged, "--to", "hex").Code);

        var pad = ws.PathOf("pad.bin");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "pad", "--input", bin, "--length", "6", "--fill", "0",
            "--output", pad, "--to", "bin").Code);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0, 0 }, File.ReadAllBytes(pad));
        var oversizedOut = ws.PathOf("oversized.bin");
        var (oversizedCode, _, oversizedErr) = RunCli("firmware", "pad", "--input", bin, "--length", "500000000",
            "--output", oversizedOut, "--to", "bin");
        Assert.Equal(ExitCodes.Usage, oversizedCode);
        Assert.Contains("超过上限", oversizedErr);
        Assert.False(File.Exists(oversizedOut));
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "pad", "--input", bin, "--length", "6", "--end-address", "10",
            "--output", pad, "--to", "bin", "--overwrite").Code);

        var sparseImage = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0, [0x01, 0x02]),
            new FirmwareSegment(4, [0x03, 0x04])
        ]);
        var sparseHex = ws.PathOf("sparse.hex");
        FirmwareFile.Save(sparseHex, sparseImage, FirmwareFormat.IntelHex);
        var filled = ws.PathOf("filled.bin");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "fill", "--input", sparseHex, "--fill", "0xEE",
            "--output", filled, "--to", "bin").Code);
        Assert.Equal(new byte[] { 0x01, 0x02, 0xEE, 0xEE, 0x03, 0x04 }, File.ReadAllBytes(filled));
        var filled2 = ws.PathOf("filled2.bin");
        Assert.Equal(ExitCodes.Success, RunCli("firmware", "fill-holes", "--input", sparseHex, "--fill", "0xEE",
            "--output", filled2, "--to", "bin").Code);
        Assert.Equal(File.ReadAllBytes(filled), File.ReadAllBytes(filled2));

        // diff：一致退出 0，有差异退出 1
        var right = ws.WriteBytes("right.bin", [0xAA, 0xBB, 0xCC, 0xEE]);
        var (sameCode, sameOut, _) = RunCli("firmware", "diff", "--left", bin, "--right", bin);
        Assert.Equal(ExitCodes.Success, sameCode);
        Assert.Contains("完全一致", sameOut);

        var (diffCode, diffOut, _) = RunCli("firmware", "diff", "--left", bin, "--right", right, "--json");
        Assert.Equal(ExitCodes.Failure, diffCode);
        using (var doc = JsonDocument.Parse(diffOut))
        {
            Assert.False(doc.RootElement.GetProperty("identical").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("totalDifferentBytes").GetInt64());
            Assert.Equal("0x3", doc.RootElement.GetProperty("firstDifferenceAddress").GetString());
        }

        var (hexDiffCode, hexDiffOut, _) = RunCli("firmware", "diff", "--left", bin, "--right-hex", "AA BB CC EE");
        Assert.Equal(ExitCodes.Failure, hexDiffCode);
        Assert.Contains("首次差异地址: 0x3", hexDiffOut);

        var diffReport = ws.PathOf("report.txt");
        Assert.Equal(ExitCodes.Failure, RunCli("firmware", "diff", "--left", bin, "--right", right, "--output", diffReport).Code);
        Assert.Contains("有差异", File.ReadAllText(diffReport));

        // 错误路径
        Assert.Equal(ExitCodes.Usage, RunCli("firmware").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "nope").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "info", "--input", bin, "--format", "xyz").Code);
        Assert.Equal(ExitCodes.Failure, RunCli("firmware", "info", "--input", ws.PathOf("nope.bin")).Code);
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "diff", "--left", bin).Code);
        Assert.Equal(ExitCodes.Usage, RunCli("firmware", "diff", "--left", bin, "--left-hex", "00", "--right", bin).Code);
    }

    [Fact]
    public void SvdCli_InfoSearchDecodeCodegenAndErrors()
    {
        using var ws = new TempWorkspace();
        var svd = ws.WriteText("sample.svd", SvdParserTests.SampleSvd);

        var (infoCode, infoOut, _) = RunCli("svd", "info", "--input", svd, "--json");
        Assert.Equal(ExitCodes.Success, infoCode);
        using (var doc = JsonDocument.Parse(infoOut))
        {
            Assert.Equal("STUB32", doc.RootElement.GetProperty("name").GetString());
            Assert.Equal(3, doc.RootElement.GetProperty("peripheralCount").GetInt32());
        }

        var (searchCode, searchOut, _) = RunCli("svd", "search", "--input", svd, "--query", "timer",
            "--kind", "field", "--limit", "1", "--json");
        Assert.Equal(ExitCodes.Success, searchCode);
        using (var doc = JsonDocument.Parse(searchOut))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("items").GetArrayLength());
            Assert.True(doc.RootElement.GetProperty("truncated").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("totalCount").GetInt32() > 1);
        }

        var (decodeCode, decodeOut, _) = RunCli("svd", "decode", "--input", svd,
            "--peripheral", "TIM0", "--register", "CR", "--value", "0x5", "--json");
        Assert.Equal(ExitCodes.Success, decodeCode);
        using (var doc = JsonDocument.Parse(decodeOut))
        {
            Assert.Equal("0x40000000", doc.RootElement.GetProperty("address").GetString());
            var fields = doc.RootElement.GetProperty("fields").EnumerateArray().ToList();
            Assert.Equal("Enabled", fields.First(f => f.GetProperty("name").GetString() == "EN").GetProperty("enum").GetString());
            Assert.Equal("PERIODIC", fields.First(f => f.GetProperty("name").GetString() == "MODE").GetProperty("enum").GetString());
        }

        var (textDecodeCode, textDecodeOut, _) = RunCli("svd", "decode", "--input", svd,
            "--peripheral", "TIM0", "--register", "CR", "--value", "5");
        Assert.Equal(ExitCodes.Success, textDecodeCode);
        Assert.Contains("TIM0", textDecodeOut);
        Assert.Contains("Enabled", textDecodeOut);

        var (codegenCode, codegenOut, _) = RunCli("svd", "codegen", "--input", svd,
            "--peripheral", "TIM0", "--register", "CR", "--kind", "init", "--value", "0x5");
        Assert.Equal(ExitCodes.Success, codegenCode);
        Assert.Contains("TIM0->CR = 0x00000005UL;", codegenOut);

        var (jsonCodegenCode, jsonCodegenOut, _) = RunCli("svd", "codegen", "--input", svd,
            "--peripheral", "TIM0", "--register", "CR", "--json");
        Assert.Equal(ExitCodes.Success, jsonCodegenCode);
        using (var doc = JsonDocument.Parse(jsonCodegenOut))
            Assert.Contains("#define TIM0_CR_RESET_VALUE", doc.RootElement.GetProperty("code").GetString());

        // 错误路径
        Assert.Equal(ExitCodes.Usage, RunCli("svd").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("svd", "nope").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("svd", "info").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("svd", "decode", "--input", svd, "--peripheral", "NOPE",
            "--register", "CR", "--value", "1").Code);
        Assert.Equal(ExitCodes.Usage, RunCli("svd", "decode", "--input", svd, "--peripheral", "TIM0",
            "--register", "CR", "--value", "0x100000000").Code);
        Assert.Equal(ExitCodes.Failure, RunCli("svd", "info", "--input", ws.PathOf("missing.svd")).Code);
        var broken = ws.WriteText("broken.svd", "<device><broken");
        Assert.Equal(ExitCodes.Failure, RunCli("svd", "info", "--input", broken).Code);
    }

    [Fact]
    public void McpStdio_HandlesFramedJsonRpcAndKeepsStdoutPure()
    {
        var lines = new[]
        {
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":"list","method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"crc_compute","arguments":{"preset":"crc16-modbus","data":"313233343536373839"}}}""",
            """{bad json"""
        };
        var input = string.Join("\n", lines) + "\n";
        var (code, stdout, stderr) = RunCliWithInput(input, "mcp");
        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal("", stderr);

        var outLines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, outLines.Length);

        var parsed = new List<JsonDocument>();
        try
        {
            foreach (var line in outLines)
            {
                Assert.StartsWith("{", line.TrimStart());
                parsed.Add(JsonDocument.Parse(line));
            }

            Assert.Equal("2025-03-26", parsed[0].RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            Assert.Equal("tofont", parsed[0].RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
            Assert.Equal(2, parsed[1].RootElement.GetProperty("id").GetInt32());
            Assert.Equal(JsonValueKind.Object, parsed[1].RootElement.GetProperty("result").ValueKind);
            Assert.Equal("list", parsed[2].RootElement.GetProperty("id").GetString());
            Assert.True(parsed[2].RootElement.GetProperty("result").GetProperty("tools").GetArrayLength() >= 20);

            var callResult = parsed[3].RootElement.GetProperty("result");
            var text = callResult.GetProperty("content")[0].GetProperty("text").GetString()!;
            using var inner = JsonDocument.Parse(text);
            Assert.Equal("0x4B37", inner.RootElement.GetProperty("hex").GetString());

            Assert.Equal(McpJsonRpcHandler.ParseErrorCode,
                parsed[4].RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
        finally
        {
            foreach (var doc in parsed) doc.Dispose();
        }
    }

    [Fact]
    public async Task McpStdio_ExecuteAsync_AndVerboseLogsToStderrOnly()
    {
        var initLine = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""";
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await CliApp.ExecuteAsync(["mcp", "--verbose"], stdout, stderr, new StringReader(initLine + "\n"),
            CancellationToken.None);
        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("TOfont MCP", stderr.ToString());
        var outLines = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(outLines);
        using var doc = JsonDocument.Parse(outLines[0]);
        Assert.Equal("tofont", doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
    }

    [Fact]
    public void McpStdio_EmptyInputAndBadOption()
    {
        var (emptyCode, emptyOut, emptyErr) = RunCliWithInput("", "mcp");
        Assert.Equal(ExitCodes.Success, emptyCode);
        Assert.Equal("", emptyOut);
        Assert.Equal("", emptyErr);

        var (badCode, badOut, badErr) = RunCli("mcp", "--bogus");
        Assert.Equal(ExitCodes.Usage, badCode);
        Assert.Equal("", badOut);
        Assert.Contains("Unknown option", badErr);

        var (helpCode, helpOut, helpErr) = RunCli("mcp", "--help");
        Assert.Equal(ExitCodes.Success, helpCode);
        Assert.Contains("Usage: TOfont.Cli", helpOut);
        Assert.Equal("", helpErr);
    }

    [Fact]
    public void McpStdio_ToolErrorsAreReturnedAsIsErrorFrames()
    {
        var call = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"crc_compute","arguments":{"preset":"nope","data":"00"}}}""";
        var unknown = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"no_such_tool","arguments":{}}}""";
        var input = call + "\n" + unknown + "\n";
        var (code, stdout, stderr) = RunCliWithInput(input, "mcp");
        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal("", stderr);
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        var result = first.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains("未知 CRC 预设", result.GetProperty("content")[0].GetProperty("text").GetString());
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal(McpJsonRpcHandler.InvalidParamsCode,
            second.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }
}
