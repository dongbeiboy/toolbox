using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace TOfont.Core.Serial;

public enum FrameParserMode
{
    /// <summary>按分隔符（如 \r\n）切分。</summary>
    Delimiter,
    /// <summary>按固定字节长度切分。</summary>
    FixedLength,
    /// <summary>按帧内长度字段切分。</summary>
    LengthField,
    /// <summary>按字节流空闲间隔切分。</summary>
    IdleGap,
    /// <summary>Modbus RTU：空闲间隔分帧 + CRC16 校验。</summary>
    ModbusRtu
}

/// <summary>
/// 帧解析配置（可克隆，解析器构造时会快照并校验）。
/// 长度字段语义：value 为字段值；若 <see cref="LengthIncludesHeader"/> 为 false，
/// 总帧长 = 字段偏移 + 字段字节数 + value + LengthAdjustment；否则总帧长 = value + LengthAdjustment。
/// </summary>
public sealed class FrameParserConfig
{
    public const int DefaultMaxFrameLength = 4096;

    public FrameParserMode Mode { get; set; } = FrameParserMode.Delimiter;
    public byte[] Delimiter { get; set; } = [(byte)'\n'];
    public int FixedLength { get; set; } = 8;
    public int LengthFieldOffset { get; set; }
    public int LengthFieldSize { get; set; } = 2;
    public bool LengthFieldLittleEndian { get; set; }
    public bool LengthIncludesHeader { get; set; }
    public int LengthAdjustment { get; set; }
    public double IdleGapMs { get; set; } = 20;
    public int MaxFrameLength { get; set; } = DefaultMaxFrameLength;

    public FrameParserConfig Clone() => new()
    {
        Mode = Mode,
        Delimiter = Delimiter?.ToArray() ?? [],
        FixedLength = FixedLength,
        LengthFieldOffset = LengthFieldOffset,
        LengthFieldSize = LengthFieldSize,
        LengthFieldLittleEndian = LengthFieldLittleEndian,
        LengthIncludesHeader = LengthIncludesHeader,
        LengthAdjustment = LengthAdjustment,
        IdleGapMs = IdleGapMs,
        MaxFrameLength = MaxFrameLength
    };

    public void Validate()
    {
        if (MaxFrameLength < 1 || MaxFrameLength > 1024 * 1024)
            throw new ArgumentException("最大帧长必须在 1 ~ 1048576 字节之间");

        switch (Mode)
        {
            case FrameParserMode.Delimiter:
                if (Delimiter == null || Delimiter.Length == 0)
                    throw new ArgumentException("分隔符不能为空");
                if (Delimiter.Length > MaxFrameLength)
                    throw new ArgumentException("分隔符长度不能超过最大帧长");
                break;
            case FrameParserMode.FixedLength:
                if (FixedLength < 1 || FixedLength > MaxFrameLength)
                    throw new ArgumentException($"固定长度必须在 1 ~ {MaxFrameLength} 字节之间");
                break;
            case FrameParserMode.LengthField:
                if (LengthFieldOffset < 0)
                    throw new ArgumentException("长度字段偏移不能为负数");
                if (LengthFieldSize is not (1 or 2 or 4))
                    throw new ArgumentException("长度字段字节数只能是 1、2 或 4");
                if ((long)LengthFieldOffset + LengthFieldSize > MaxFrameLength)
                    throw new ArgumentException("长度字段超出最大帧长范围");
                if (Math.Abs((long)LengthAdjustment) > 1_000_000)
                    throw new ArgumentException("长度修正值超出合理范围（±1000000）");
                break;
            case FrameParserMode.IdleGap:
            case FrameParserMode.ModbusRtu:
                if (double.IsNaN(IdleGapMs) || double.IsInfinity(IdleGapMs) || IdleGapMs <= 0 || IdleGapMs > 600_000)
                    throw new ArgumentException("空闲间隔必须在 0 ~ 600000 ms 之间");
                break;
            default:
                throw new ArgumentException($"未知的帧解析模式: {Mode}");
        }
    }

    public static FrameParserConfig CreateDelimiter(byte[] delimiter)
    {
        ArgumentNullException.ThrowIfNull(delimiter);
        return new FrameParserConfig { Mode = FrameParserMode.Delimiter, Delimiter = delimiter.ToArray() };
    }

    public static FrameParserConfig CreateDelimiter(string delimiterText) =>
        CreateDelimiter(ParseDelimiterText(delimiterText));

    public static FrameParserConfig CreateFixedLength(int length) => new()
    {
        Mode = FrameParserMode.FixedLength,
        FixedLength = length
    };

    public static FrameParserConfig CreateLengthField(int offset, int fieldSize, bool littleEndian,
        bool includesHeader = false, int adjustment = 0) => new()
    {
        Mode = FrameParserMode.LengthField,
        LengthFieldOffset = offset,
        LengthFieldSize = fieldSize,
        LengthFieldLittleEndian = littleEndian,
        LengthIncludesHeader = includesHeader,
        LengthAdjustment = adjustment
    };

    public static FrameParserConfig CreateIdleGap(double idleGapMs) => new()
    {
        Mode = FrameParserMode.IdleGap,
        IdleGapMs = idleGapMs
    };

    public static FrameParserConfig CreateModbusRtu(double idleGapMs = 20) => new()
    {
        Mode = FrameParserMode.ModbusRtu,
        IdleGapMs = idleGapMs
    };

    /// <summary>
    /// 解析分隔符文本：支持 \r \n \t \0 \\ \xHH 转义，其余字符按 UTF-8 编码。
    /// 例如 "\\r\\n" → 0D 0A，"AA" → 41 41。
    /// </summary>
    public static byte[] ParseDelimiterText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                switch (next)
                {
                    case 'r': bytes.Add(0x0D); i++; continue;
                    case 'n': bytes.Add(0x0A); i++; continue;
                    case 't': bytes.Add(0x09); i++; continue;
                    case '0': bytes.Add(0x00); i++; continue;
                    case '\\': bytes.Add(0x5C); i++; continue;
                    case 'x':
                    case 'X':
                        if (i + 3 < text.Length &&
                            byte.TryParse(text.AsSpan(i + 2, 2), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out var hexByte))
                        {
                            bytes.Add(hexByte);
                            i += 3;
                            continue;
                        }
                        // 非法的 \x 转义按字面处理
                        bytes.Add((byte)'\\');
                        continue;
                    default:
                        // 未知转义：保留被转义字符（如 \a → a）
                        if (next < 0x80)
                        {
                            bytes.Add((byte)next);
                            i++;
                            continue;
                        }
                        break;
                }
            }

            if (c < 0x80)
            {
                bytes.Add((byte)c);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                foreach (var b in Encoding.UTF8.GetBytes(text.Substring(i, 2))) bytes.Add(b);
                i++;
            }
            else
            {
                foreach (var b in Encoding.UTF8.GetBytes(c.ToString())) bytes.Add(b);
            }
        }
        return bytes.ToArray();
    }

    public string Describe() => Mode switch
    {
        FrameParserMode.Delimiter =>
            $"分隔符 ({BitConverter.ToString(Delimiter ?? []).Replace("-", " ")})",
        FrameParserMode.FixedLength => $"固定长度 {FixedLength} 字节",
        FrameParserMode.LengthField =>
            $"长度字段 偏移={LengthFieldOffset} 宽度={LengthFieldSize} {(LengthFieldLittleEndian ? "小端" : "大端")}" +
            (LengthIncludesHeader ? " 含帧头" : "") + (LengthAdjustment != 0 ? $" 修正={LengthAdjustment}" : ""),
        FrameParserMode.IdleGap => $"空闲间隔 {IdleGapMs:0.###} ms",
        FrameParserMode.ModbusRtu => $"Modbus RTU（空闲 {IdleGapMs:0.###} ms + CRC16）",
        _ => Mode.ToString()
    };
}

/// <summary>解析出的一帧结果。</summary>
public sealed class ParsedFrame
{
    /// <summary>完整原始帧字节（分隔符帧包含分隔符）。</summary>
    public byte[] Raw { get; init; } = [];

    /// <summary>净载荷（分隔符帧不含分隔符；长度字段帧不含帧头；其他模式同 Raw）。</summary>
    public byte[] Payload { get; init; } = [];

    public bool Valid { get; init; } = true;

    /// <summary>校验结果（仅 Modbus RTU 等带校验的模式有值）。</summary>
    public bool? ChecksumValid { get; init; }

    /// <summary>长度字段解析出的原始值（长度字段模式）。</summary>
    public double? LengthFieldValue { get; init; }

    public string? Error { get; init; }

    /// <summary>人类可读的校验/字段说明。</summary>
    public string Detail { get; init; } = "";

    /// <summary>帧完成/触发时的时间戳（毫秒，由调用方传入）。</summary>
    public double TimestampMs { get; init; }
}

/// <summary>Modbus RTU CRC16（多项式 0xA001，初值 0xFFFF）。</summary>
public static class ModbusCrc16
{
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                if ((crc & 1) != 0)
                    crc = (ushort)((crc >> 1) ^ 0xA001);
                else
                    crc >>= 1;
            }
        }
        return crc;
    }

    public static ushort Compute(byte[] data) => Compute(data.AsSpan());
}

/// <summary>
/// 增量帧解析器：可逐块喂入任意切分的字节流，返回完整帧。
/// 所有模式共用同一个内部缓冲区，支持跨块匹配（分隔符/长度字段/空闲间隔）。
/// </summary>
public sealed class FrameParser
{
    private readonly FrameParserConfig _config;
    private readonly byte[] _delimiter;
    private byte[] _buffer = new byte[256];
    private int _length;
    private bool _hasFeedTime;
    private double _lastFeedMs;

    public FrameParser(FrameParserConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config.Clone();
        _config.Validate();
        _delimiter = _config.Delimiter?.ToArray() ?? [];
    }

    public FrameParserConfig Config => _config.Clone();

    public int BufferedBytes => _length;

    /// <summary>因超过最大帧长被丢弃的字节数。</summary>
    public int DiscardedBytes { get; private set; }

    /// <summary>喂入数据块；timestampMs 为单调递增的毫秒时钟（用于空闲间隔/Modbus 分帧）。</summary>
    public IReadOnlyList<ParsedFrame> Feed(byte[] data, double timestampMs) =>
        data == null ? [] : Feed(data.AsSpan(), timestampMs);

    public IReadOnlyList<ParsedFrame> Feed(ReadOnlySpan<byte> data, double timestampMs)
    {
        var output = new List<ParsedFrame>();
        if (data.Length == 0) return output;

        if (IsGapMode && _hasFeedTime && _length > 0 &&
            timestampMs - _lastFeedMs >= _config.IdleGapMs)
        {
            EmitBufferedFrame(output, timestampMs);
        }

        EnsureCapacity(_length + data.Length);
        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
        _hasFeedTime = true;
        _lastFeedMs = timestampMs;

        switch (_config.Mode)
        {
            case FrameParserMode.Delimiter:
                ParseDelimiter(output, timestampMs);
                break;
            case FrameParserMode.FixedLength:
                ParseFixedLength(output, timestampMs);
                break;
            case FrameParserMode.LengthField:
                ParseLengthField(output, timestampMs);
                break;
            case FrameParserMode.IdleGap:
            case FrameParserMode.ModbusRtu:
                CheckOverflow(output, timestampMs);
                break;
        }
        return output;
    }

    /// <summary>
    /// 定时驱动：当空闲间隔模式/Modbus RTU 模式下距上次喂入已超过 IdleGapMs 时，输出缓冲中的帧。
    /// 其他模式返回空。
    /// </summary>
    public IReadOnlyList<ParsedFrame> Tick(double nowMs)
    {
        var output = new List<ParsedFrame>();
        if (!IsGapMode || _length == 0 || !_hasFeedTime) return output;
        if (nowMs - _lastFeedMs >= _config.IdleGapMs)
            EmitBufferedFrame(output, nowMs);
        return output;
    }

    public void Reset()
    {
        _length = 0;
        _hasFeedTime = false;
        _lastFeedMs = 0;
        DiscardedBytes = 0;
    }

    private bool IsGapMode => _config.Mode is FrameParserMode.IdleGap or FrameParserMode.ModbusRtu;

    private void ParseDelimiter(List<ParsedFrame> output, double timestampMs)
    {
        var delim = _delimiter;
        while (_length > 0)
        {
            var idx = IndexOf(_buffer.AsSpan(0, _length), delim);
            if (idx < 0)
            {
                if (_length > _config.MaxFrameLength)
                {
                    // 未找到分隔符且超过上限：按错误帧吐出以保持缓冲有界
                    var raw = _buffer.AsSpan(0, _length).ToArray();
                    Consume(_length);
                    DiscardedBytes += raw.Length;
                    output.Add(new ParsedFrame
                    {
                        Raw = raw,
                        Payload = raw,
                        Valid = false,
                        Error = $"未找到分隔符，缓冲超过最大帧长 {_config.MaxFrameLength}",
                        Detail = "未找到分隔符（超长）",
                        TimestampMs = timestampMs
                    });
                    continue;
                }
                break;
            }

            var rawLen = idx + delim.Length;
            var frameRaw = _buffer.AsSpan(0, rawLen).ToArray();
            var payload = _buffer.AsSpan(0, idx).ToArray();
            Consume(rawLen);
            if (rawLen > _config.MaxFrameLength)
            {
                output.Add(new ParsedFrame
                {
                    Raw = frameRaw,
                    Payload = payload,
                    Valid = false,
                    Error = $"帧长 {rawLen} 超过最大帧长 {_config.MaxFrameLength}",
                    Detail = "超过最大帧长",
                    TimestampMs = timestampMs
                });
            }
            else
            {
                output.Add(new ParsedFrame
                {
                    Raw = frameRaw,
                    Payload = payload,
                    Valid = true,
                    Detail = payload.Length == 0 ? "空帧" : $"分隔符分帧，载荷 {payload.Length} 字节",
                    TimestampMs = timestampMs
                });
            }
        }
    }

    private void ParseFixedLength(List<ParsedFrame> output, double timestampMs)
    {
        var n = _config.FixedLength;
        while (_length >= n)
        {
            var raw = _buffer.AsSpan(0, n).ToArray();
            Consume(n);
            output.Add(new ParsedFrame
            {
                Raw = raw,
                Payload = raw,
                Valid = true,
                Detail = $"固定长度 {n} 字节",
                TimestampMs = timestampMs
            });
        }
    }

    private void ParseLengthField(List<ParsedFrame> output, double timestampMs)
    {
        var offset = _config.LengthFieldOffset;
        var size = _config.LengthFieldSize;
        var headerSize = offset + size;
        while (_length >= headerSize)
        {
            var value = ReadLengthField(_buffer.AsSpan(0, _length), offset, size, _config.LengthFieldLittleEndian);
            var totalLong = _config.LengthIncludesHeader
                ? value + _config.LengthAdjustment
                : (long)headerSize + value + _config.LengthAdjustment;

            if (totalLong < headerSize || totalLong <= 0 || totalLong > _config.MaxFrameLength)
            {
                // 非法长度字段：吐出帧头作为错误帧并前移，避免死锁
                var raw = _buffer.AsSpan(0, headerSize).ToArray();
                Consume(headerSize);
                output.Add(new ParsedFrame
                {
                    Raw = raw,
                    Payload = [],
                    Valid = false,
                    LengthFieldValue = value,
                    Error = $"长度字段={value} 计算得到帧长 {totalLong}，非法",
                    Detail = $"长度字段={value} → 帧长非法",
                    TimestampMs = timestampMs
                });
                continue;
            }

            var total = (int)totalLong;
            if (_length < total) break;

            var rawFrame = _buffer.AsSpan(0, total).ToArray();
            var payload = _buffer.AsSpan(headerSize, total - headerSize).ToArray();
            Consume(total);
            output.Add(new ParsedFrame
            {
                Raw = rawFrame,
                Payload = payload,
                Valid = true,
                LengthFieldValue = value,
                Detail = $"长度字段={value}，帧长={total}",
                TimestampMs = timestampMs
            });
        }
    }

    private void CheckOverflow(List<ParsedFrame> output, double timestampMs)
    {
        if (_length <= _config.MaxFrameLength) return;

        var raw = _buffer.AsSpan(0, _length).ToArray();
        Consume(_length);
        DiscardedBytes += raw.Length;
        output.Add(new ParsedFrame
        {
            Raw = raw,
            Payload = raw,
            Valid = false,
            ChecksumValid = _config.Mode == FrameParserMode.ModbusRtu ? false : null,
            Error = $"超过最大帧长 {_config.MaxFrameLength} 且未出现空闲间隔",
            Detail = "超过最大帧长",
            TimestampMs = timestampMs
        });
    }

    private void EmitBufferedFrame(List<ParsedFrame> output, double timestampMs)
    {
        if (_length == 0) return;
        var raw = _buffer.AsSpan(0, _length).ToArray();
        Consume(_length);

        if (_config.Mode == FrameParserMode.ModbusRtu)
        {
            if (raw.Length < 4)
            {
                output.Add(new ParsedFrame
                {
                    Raw = raw,
                    Payload = raw,
                    Valid = false,
                    ChecksumValid = false,
                    Error = "Modbus RTU 帧过短（至少 4 字节）",
                    Detail = $"Modbus 帧过短 ({raw.Length} 字节)",
                    TimestampMs = timestampMs
                });
                return;
            }

            var expected = ModbusCrc16.Compute(raw.AsSpan(0, raw.Length - 2));
            var actual = (ushort)(raw[^2] | (raw[^1] << 8));
            var ok = expected == actual;
            output.Add(new ParsedFrame
            {
                Raw = raw,
                Payload = raw,
                Valid = ok,
                ChecksumValid = ok,
                Error = ok ? null : $"Modbus CRC 校验失败：计算 0x{expected:X4}，帧内 0x{actual:X4}",
                Detail = $"功能码=0x{raw[1]:X2} CRC {(ok ? "通过" : "失败")} 计算=0x{expected:X4} 帧内=0x{actual:X4}",
                TimestampMs = timestampMs
            });
        }
        else
        {
            output.Add(new ParsedFrame
            {
                Raw = raw,
                Payload = raw,
                Valid = true,
                Detail = $"空闲 {_config.IdleGapMs:0.###} ms 分帧，长度 {raw.Length}",
                TimestampMs = timestampMs
            });
        }
    }

    private static long ReadLengthField(ReadOnlySpan<byte> data, int offset, int size, bool littleEndian)
    {
        var span = data.Slice(offset, size);
        return size switch
        {
            1 => span[0],
            2 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span),
            4 => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span),
            _ => 0
        };
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _buffer.Length) return;
        var size = _buffer.Length;
        while (size < required) size *= 2;
        Array.Resize(ref _buffer, size);
    }

    private void Consume(int count)
    {
        if (count <= 0) return;
        if (count >= _length)
        {
            _length = 0;
            return;
        }
        Buffer.BlockCopy(_buffer, count, _buffer, 0, _length - count);
        _length -= count;
    }

    private static int IndexOf(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
    {
        if (pattern.Length == 0 || data.Length < pattern.Length) return -1;
        var first = pattern[0];
        var limit = data.Length - pattern.Length;
        for (var i = 0; i <= limit; i++)
        {
            if (data[i] == first && data.Slice(i, pattern.Length).SequenceEqual(pattern))
                return i;
        }
        return -1;
    }
}
