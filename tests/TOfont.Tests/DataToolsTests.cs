using System.Text;
using System.Text.RegularExpressions;
using TOfont.Core.DataTools;
using Xunit;

namespace TOfont.Tests;

public class DataInputTests
{
    [Fact]
    public void ParseHex_SupportsSeparatorsAndPrefixes()
    {
        Assert.Equal([0xAA, 0x55, 0x01, 0xFF], DataInput.ParseHex("AA 55 01 FF"));
        Assert.Equal([0xDE, 0xAD, 0xBE, 0xEF], DataInput.ParseHex("0xDE,0xAD, 0xBE\r\n0xEF"));
        Assert.Equal([0x01, 0x02, 0x03, 0x04, 0x05, 0x06], DataInput.ParseHex("01;02:03|04-05_06"));
        Assert.Equal([0x0A, 0xBC], DataInput.ParseHex("0a,bC"));
        Assert.Empty(DataInput.ParseHex(""));
        Assert.Empty(DataInput.ParseHex("   \t\n "));
        Assert.Empty(DataInput.ParseHex(null));
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("0x1")]
    [InlineData("AA B")]
    public void ParseHex_OddDigits_ThrowsClearError(string text)
    {
        var ex = Assert.Throws<FormatException>(() => DataInput.ParseHex(text));
        Assert.Contains("奇数位", ex.Message);
    }

    [Theory]
    [InlineData("GG")]
    [InlineData("0x12 0xZZ")]
    [InlineData("12-3G")]
    [InlineData("0x")]
    public void ParseHex_InvalidContent_ThrowsClearError(string text)
    {
        var ex = Assert.Throws<FormatException>(() => DataInput.ParseHex(text));
        Assert.True(ex.Message.Contains("非法字符") || ex.Message.Contains("缺少字节内容"), ex.Message);
    }

    [Fact]
    public void ParseText_Utf8AndAscii()
    {
        Assert.Equal(Encoding.UTF8.GetBytes("Hello 你好"), DataInput.ParseText("Hello 你好", TextEncodingKind.Utf8));
        Assert.Equal(new byte[] { 0x41, 0x42, 0x30 }, DataInput.ParseText("AB0", TextEncodingKind.Ascii));
        var ex = Assert.Throws<FormatException>(() => DataInput.ParseText("你好", TextEncodingKind.Ascii));
        Assert.Contains("ASCII", ex.Message);
    }

    [Fact]
    public void ParseText_Utf16Endianness()
    {
        Assert.Equal(new byte[] { 0x41, 0x00, 0x42, 0x00 }, DataInput.ParseText("AB", TextEncodingKind.Utf16Le));
        Assert.Equal(new byte[] { 0x00, 0x41, 0x00, 0x42 }, DataInput.ParseText("AB", TextEncodingKind.Utf16Be));
    }

    [Fact]
    public void Parse_DispatchesByKind()
    {
        Assert.Equal([0x12], DataInput.Parse("12", DataInputKind.Hex));
        Assert.Equal([0x31, 0x32], DataInput.Parse("12", DataInputKind.Text, TextEncodingKind.Ascii));
    }

    [Fact]
    public void Summarize_AndFormatHex()
    {
        Assert.Equal("0 字节", DataInput.Summarize([]));
        Assert.Equal("2 字节 | AA 55", DataInput.Summarize([0xAA, 0x55]));
        var many = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        var summary = DataInput.Summarize(many);
        Assert.Contains("20 字节", summary);
        Assert.Contains("共 20 字节", summary);
        Assert.Contains("…", summary);
        Assert.Equal("0x01 0xAB", DataInput.FormatHex([0x01, 0xAB], withPrefix: true));
        Assert.Equal("", DataInput.FormatHex([]));
    }
}

public class CrcTests
{
    private static readonly byte[] CheckData = Encoding.ASCII.GetBytes("123456789");

    [Theory]
    [InlineData("crc8", 0xF4)]
    [InlineData("crc8-maxim", 0xA1)]
    [InlineData("crc16-modbus", 0x4B37)]
    [InlineData("crc16-ccitt-false", 0x29B1)]
    [InlineData("crc16-xmodem", 0x31C3)]
    [InlineData("crc32", 0xCBF43926)]
    [InlineData("crc32c", 0xE3069283)]
    public void Presets_MatchStandardCheckVectors(string id, ulong expected)
    {
        var preset = CrcPresets.Find(id);
        Assert.NotNull(preset);
        Assert.Equal(expected, preset!.Check);
        Assert.Equal(expected, CrcCalculator.Compute(CheckData, preset.Parameters));
    }

    [Fact]
    public void Presets_CatalogIsConsistent()
    {
        Assert.True(CrcPresets.All.Count >= 7);
        Assert.Equal(CrcPresets.All.Count, CrcPresets.All.Select(p => p.Id).Distinct().Count());
        foreach (var preset in CrcPresets.All)
        {
            preset.Parameters.Validate();
            Assert.Equal(preset.Check, CrcCalculator.Compute(CheckData, preset.Parameters));
            Assert.Equal(preset.CheckHex, CrcCalculator.FormatHex(preset.Check, preset.Parameters.Width));
        }
        Assert.Equal("0xF4", CrcCalculator.FormatHex(0xF4, 8));
        Assert.Equal("0x4B37", CrcCalculator.FormatHex(0x4B37, 16));
        Assert.Equal("0x04B37", CrcCalculator.FormatHex(0x4B37, 17));
        Assert.Null(CrcPresets.Find("nope"));
        Assert.Equal("crc32", CrcPresets.Find("CRC32")!.Id);
    }

    [Fact]
    public void CustomParameters_ReflectedAndNonReflected()
    {
        // CRC-16/ARC：poly 0x8005，init 0，反射
        var arc = new CrcParameters(16, 0x8005, 0x0000, 0x0000, true, true);
        Assert.Equal(0xBB3DUL, CrcCalculator.Compute(CheckData, arc));

        // CRC-16/UMTS（非反射）：poly 0x8005，init 0
        var umts = new CrcParameters(16, 0x8005, 0x0000, 0x0000, false, false);
        Assert.Equal(0xFEE8UL, CrcCalculator.Compute(CheckData, umts));

        // CRC-16/KERMIT：poly 0x1021，init 0，反射
        var kermit = new CrcParameters(16, 0x1021, 0x0000, 0x0000, true, true);
        Assert.Equal(0x2189UL, CrcCalculator.Compute(CheckData, kermit));

        // CRC-32/BZIP2：poly 0x04C11DB7，init/xorout 全 1，非反射
        var bzip2 = new CrcParameters(32, 0x04C11DB7, 0xFFFFFFFF, 0xFFFFFFFF, false, false);
        Assert.Equal(0xFC891918UL, CrcCalculator.Compute(CheckData, bzip2));
    }

    [Fact]
    public void CustomWidth_NonByteAligned()
    {
        // CRC-5/USB：width 5，poly 0x05，init 0x1F，refin/refout，xorout 0x1F → check 0x19
        var usb = new CrcParameters(5, 0x05, 0x1F, 0x1F, true, true);
        Assert.Equal(0x19UL, CrcCalculator.Compute(CheckData, usb));
        Assert.Equal("0x19", CrcCalculator.FormatHex(0x19, 5));
        Assert.Equal(1, CrcCalculator.WidthBytes(5));
        Assert.Equal(2, CrcCalculator.WidthBytes(16));
        Assert.Equal(4, CrcCalculator.WidthBytes(32));
    }

    [Fact]
    public void Validation_RejectsOutOfRangeParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrcParameters(0, 0, 0, 0, false, false).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrcParameters(65, 0, 0, 0, false, false).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrcParameters(8, 0x107, 0, 0, false, false).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrcParameters(8, 0x07, 0x100, 0, false, false).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrcParameters(8, 0x07, 0, 0x100, false, false).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => CrcCalculator.WidthBytes(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CrcCalculator.FormatHex(1, 65));
    }

    [Fact]
    public void Compute_EmptyData_ReturnsInitXorOut()
    {
        var crc8 = CrcPresets.Find("crc8")!.Parameters;
        Assert.Equal(0UL, CrcCalculator.Compute([], crc8));
        var crc32 = CrcPresets.Find("crc32")!.Parameters;
        Assert.Equal(0UL, CrcCalculator.Compute([], crc32));
        var modbus = CrcPresets.Find("crc16-modbus")!.Parameters;
        Assert.Equal(0xFFFFUL, CrcCalculator.Compute([], modbus));
    }

    [Fact]
    public void AppendAndVerify_BigAndLittleEndian()
    {
        var modbus = CrcPresets.Find("crc16-modbus")!.Parameters;
        var appendedBe = CrcCalculator.Append(CheckData, modbus, bigEndian: true);
        Assert.Equal(CheckData.Length + 2, appendedBe.Length);
        Assert.Equal(new byte[] { 0x4B, 0x37 }, appendedBe[^2..]);
        Assert.True(CrcCalculator.Verify(appendedBe, modbus, true, out var expectedBe, out var computedBe));
        Assert.Equal(0x4B37UL, expectedBe);
        Assert.Equal(0x4B37UL, computedBe);

        var appendedLe = CrcCalculator.Append(CheckData, modbus, bigEndian: false);
        Assert.Equal(new byte[] { 0x37, 0x4B }, appendedLe[^2..]);
        Assert.True(CrcCalculator.Verify(appendedLe, modbus, false, out var expectedLe, out var computedLe));
        Assert.Equal(0x4B37UL, expectedLe);
        Assert.Equal(0x4B37UL, computedLe);

        // 字节序不匹配时应校验失败
        Assert.False(CrcCalculator.Verify(appendedBe, modbus, false, out var wrongEndian, out _));
        Assert.NotEqual(CrcCalculator.Compute(CheckData, modbus), wrongEndian);

        // 篡改内容后校验失败
        var tampered = appendedBe.ToArray();
        tampered[0] ^= 0x01;
        Assert.False(CrcCalculator.Verify(tampered, modbus, true, out var expectedTampered, out var computedTampered));
        Assert.Equal(0x4B37UL, expectedTampered);
        Assert.NotEqual(expectedTampered, computedTampered);
    }

    [Fact]
    public void AppendAndVerify_Crc32AndErrors()
    {
        var crc32 = CrcPresets.Find("crc32")!.Parameters;
        var appended = CrcCalculator.Append(CheckData, crc32, bigEndian: true);
        Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, appended[^4..]);
        Assert.True(CrcCalculator.Verify(appended, crc32, true, out var expected, out var computed));
        Assert.Equal(0xCBF43926UL, expected);
        Assert.Equal(0xCBF43926UL, computed);

        Assert.Throws<ArgumentException>(() => CrcCalculator.Verify([1, 2, 3], crc32, true, out _, out _));
    }

    [Fact]
    public void GetCrcBytes_OrdersCorrectly()
    {
        Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, CrcCalculator.GetCrcBytes(0xCBF43926, 32, true));
        Assert.Equal(new byte[] { 0x26, 0x39, 0xF4, 0xCB }, CrcCalculator.GetCrcBytes(0xCBF43926, 32, false));
        Assert.Equal(new byte[] { 0x4B, 0x37 }, CrcCalculator.GetCrcBytes(0x4B37, 16, true));
        Assert.Equal(new byte[] { 0x37, 0x4B }, CrcCalculator.GetCrcBytes(0x4B37, 16, false));
    }
}

public class ChecksumAndTransformTests
{
    [Fact]
    public void Sum_TruncatesByWidth()
    {
        byte[] data = [0x01, 0x02, 0xFE, 0xFF]; // 总和 512
        Assert.Equal(0x00UL, ChecksumCalculator.Sum(data, 8));
        Assert.Equal(0x0200UL, ChecksumCalculator.Sum(data, 16));
        Assert.Equal(512UL, ChecksumCalculator.Sum(data, 32));
        Assert.Equal(0x01UL, ChecksumCalculator.Sum([0xFF, 0x02], 8));
        Assert.Equal(0UL, ChecksumCalculator.Sum([], 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChecksumCalculator.Sum(data, 12));
    }

    [Fact]
    public void Xor_AndLrc()
    {
        Assert.Equal(0x70, ChecksumCalculator.Xor([0x12, 0x34, 0x56]));
        Assert.Equal(0x00, ChecksumCalculator.Xor([]));

        // Modbus 读保持寄存器请求: 01 03 00 00 00 0A → LRC 0xF2
        byte[] modbus = [0x01, 0x03, 0x00, 0x00, 0x00, 0x0A];
        Assert.Equal(0xF2, ChecksumCalculator.Lrc(modbus));
        Assert.Equal(0x00, ChecksumCalculator.Lrc([]));
        Assert.Equal(0x00, ChecksumCalculator.Lrc([0xFF, 0x01]));
        Assert.Equal(0xFF, ChecksumCalculator.Lrc([0x01]));
    }

    [Fact]
    public void ReverseByteOrder_GroupsAndErrors()
    {
        byte[] data = [0xDE, 0xAD, 0xBE, 0xEF];
        Assert.Equal([0xAD, 0xDE, 0xEF, 0xBE], DataTransforms.ReverseByteOrder(data, 2));
        Assert.Equal([0xEF, 0xBE, 0xAD, 0xDE], DataTransforms.ReverseByteOrder(data, 4));
        Assert.Equal([0xEF, 0xBE, 0xAD, 0xDE, 0xEF, 0xBE, 0xAD, 0xDE], DataTransforms.ReverseByteOrder(data.Concat(data).ToArray(), 8));
        Assert.Equal([0x01, 0x02, 0x03], DataTransforms.ReverseByteOrder([0x01, 0x02, 0x03], 1));
        Assert.Equal([0x03, 0x02, 0x01, 0x06, 0x05, 0x04], DataTransforms.ReverseByteOrder([1, 2, 3, 4, 5, 6], 3));
        Assert.Throws<ArgumentException>(() => DataTransforms.ReverseByteOrder([1, 2, 3], 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => DataTransforms.ReverseByteOrder([1, 2], 0));
        Assert.Empty(DataTransforms.ReverseByteOrder([], 4));
    }

    [Fact]
    public void ReverseBits_PerByteAndPerGroup()
    {
        Assert.Equal([0x80, 0x01, 0xAA, 0x0F], DataTransforms.ReverseBitsPerByte([0x01, 0x80, 0x55, 0xF0]));
        Assert.Equal([0x12, 0x34], DataTransforms.ReverseBitsPerByte([0x48, 0x2C]));

        // 16 位字 0x1234 → 0x2C48
        Assert.Equal([0x2C, 0x48], DataTransforms.ReverseBitsPerGroup([0x12, 0x34], 2));
        // 32 位 0x01020408 → 0x10204080
        Assert.Equal([0x10, 0x20, 0x40, 0x80], DataTransforms.ReverseBitsPerGroup([0x01, 0x02, 0x04, 0x08], 4));
        Assert.Equal(DataTransforms.ReverseBitsPerByte([0xAB, 0xCD]), DataTransforms.ReverseBitsPerGroup([0xAB, 0xCD], 1));
        Assert.Throws<ArgumentException>(() => DataTransforms.ReverseBitsPerGroup([1, 2, 3], 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => DataTransforms.ReverseBitsPerGroup([1, 2], 0));
    }

    [Fact]
    public void NotAndTwosComplementNegate()
    {
        Assert.Equal([0xFF, 0x00, 0xAA], DataTransforms.BitwiseNot([0x00, 0xFF, 0x55]));

        Assert.Equal([0xFF, 0xFF], DataTransforms.NegateTwosComplement([0x00, 0x01], bigEndian: true));
        Assert.Equal([0x00, 0x00], DataTransforms.NegateTwosComplement([0x00, 0x00], bigEndian: true));
        Assert.Equal([0xED, 0xCC], DataTransforms.NegateTwosComplement([0x12, 0x34], bigEndian: true));
        Assert.Equal([0xCC, 0xED], DataTransforms.NegateTwosComplement([0x34, 0x12], bigEndian: false));
        Assert.Equal([0xFF], DataTransforms.NegateTwosComplement([0x01], bigEndian: false));
    }
}

public class RadixTests
{
    [Theory]
    [InlineData("0", 0UL)]
    [InlineData("42", 42UL)]
    [InlineData("0d42", 42UL)]
    [InlineData("0xFF", 255UL)]
    [InlineData("0XfF", 255UL)]
    [InlineData("0b1010_0101", 0xA5UL)]
    [InlineData("0o17", 15UL)]
    [InlineData("0o777", 511UL)]
    [InlineData("1_000_000", 1_000_000UL)]
    [InlineData("  123  ", 123UL)]
    [InlineData("0xFFFFFFFFFFFFFFFF", ulong.MaxValue)]
    [InlineData("18446744073709551615", ulong.MaxValue)]
    [InlineData("000123", 123UL)]
    [InlineData("+42", 42UL)]
    public void Parse_ValidInputs(string text, ulong expected)
    {
        Assert.Equal(expected, RadixConverter.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0x")]
    [InlineData("0b")]
    [InlineData("0o")]
    [InlineData("0d")]
    [InlineData("-1")]
    [InlineData("-0x10")]
    [InlineData("0xG")]
    [InlineData("0b102")]
    [InlineData("0o8")]
    [InlineData("12a")]
    [InlineData("18446744073709551616")]
    [InlineData("0x10000000000000000")]
    public void Parse_InvalidInputs_ThrowClearError(string? text)
    {
        var ex = Assert.Throws<FormatException>(() => RadixConverter.Parse(text));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void Parse_ErrorMessagesAreSpecific()
    {
        Assert.Contains("不能为空", Assert.Throws<FormatException>(() => RadixConverter.Parse("  ")).Message);
        Assert.Contains("负数", Assert.Throws<FormatException>(() => RadixConverter.Parse("-5")).Message);
        Assert.Contains("超出", Assert.Throws<FormatException>(() => RadixConverter.Parse("18446744073709551616")).Message);
        Assert.Contains("二进制", Assert.Throws<FormatException>(() => RadixConverter.Parse("0b102")).Message);
        Assert.Contains("十六进制", Assert.Throws<FormatException>(() => RadixConverter.Parse("0xG")).Message);
    }

    [Fact]
    public void Format_AllBasesWithPrefix()
    {
        Assert.Equal("0", RadixConverter.Format(0, NumericBase.Binary));
        Assert.Equal("101010", RadixConverter.Format(42, NumericBase.Binary));
        Assert.Equal("0b101010", RadixConverter.Format(42, NumericBase.Binary, withPrefix: true));
        Assert.Equal("52", RadixConverter.Format(42, NumericBase.Octal));
        Assert.Equal("0o52", RadixConverter.Format(42, NumericBase.Octal, withPrefix: true));
        Assert.Equal("42", RadixConverter.Format(42, NumericBase.Decimal));
        Assert.Equal("42", RadixConverter.Format(42, NumericBase.Decimal, withPrefix: true));
        Assert.Equal("2A", RadixConverter.Format(42, NumericBase.Hexadecimal));
        Assert.Equal("0x2A", RadixConverter.Format(42, NumericBase.Hexadecimal, withPrefix: true));
        Assert.Equal("0xFFFFFFFFFFFFFFFF", RadixConverter.Format(ulong.MaxValue, NumericBase.Hexadecimal, withPrefix: true));
    }

    [Fact]
    public void RoundTrip_AllBases()
    {
        ulong[] values = [0, 1, 7, 42, 255, 4096, 0xDEADBEEFCAFEBABE, ulong.MaxValue];
        foreach (var value in values)
        {
            foreach (var b in new[] { NumericBase.Binary, NumericBase.Octal, NumericBase.Decimal, NumericBase.Hexadecimal })
            {
                var text = RadixConverter.Format(value, b, withPrefix: true);
                Assert.Equal(value, RadixConverter.Parse(text));
            }
        }
    }

    [Fact]
    public void BinaryPadded_AndFormattingHelpers()
    {
        Assert.Equal("00000101", RadixConverter.ToBinary(5, 8));
        Assert.Equal("101", RadixConverter.ToBinary(5, 3));
        Assert.Equal(64, RadixConverter.ToBinary(1, 64).Length);
        Assert.Equal("0x5A", RadixConverter.FormatFixedHex(0x5A, 8));
        Assert.Equal("0x005", RadixConverter.FormatFixedHex(5, 12));
        Assert.Equal("0xFFFFFFFF", RadixConverter.FormatFixedHex(0xFFFFFFFF, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => RadixConverter.ToBinary(1, 65));
        Assert.Throws<ArgumentOutOfRangeException>(() => RadixConverter.FormatFixedHex(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RadixConverter.Format(1, (NumericBase)3));
    }

    [Fact]
    public void GroupBinary_InsertsSpaces()
    {
        Assert.Equal("0000 0101", RadixConverter.GroupBinary("00000101", 4));
        Assert.Equal("00 0011", RadixConverter.GroupBinary("000011", 4));
        Assert.Equal("101", RadixConverter.GroupBinary("101", 4));
        Assert.Equal(15, RadixConverter.GroupBinary(RadixConverter.ToBinary(ulong.MaxValue, 64), 4).Count(c => c == ' '));
        Assert.Throws<ArgumentOutOfRangeException>(() => RadixConverter.GroupBinary("1010", 0));
    }

    [Fact]
    public void BitField_Extract()
    {
        Assert.Equal(0x23UL, BitField.Extract(0x1234, 4, 8));
        Assert.Equal(0x34UL, BitField.Extract(0x1234, 0, 8));
        Assert.Equal(0x1UL, BitField.Extract(0x1234, 12, 4));
        Assert.Equal(0x1234UL, BitField.Extract(0x1234, 0, 16));
        Assert.Equal(0xFFFFFFFFUL, BitField.Extract(ulong.MaxValue, 32, 32));
        Assert.Equal(1UL, BitField.Extract(1UL << 63, 63, 1));
        Assert.Equal(ulong.MaxValue, BitField.Extract(ulong.MaxValue, 0, 64));
        Assert.Equal(0UL, BitField.Extract(0x0F, 4, 4));
    }

    [Fact]
    public void BitField_Write()
    {
        Assert.Equal(0x15A4UL, BitField.Write(0x1234, 4, 8, 0x5A));
        Assert.Equal(0x1234UL, BitField.Write(0x1234, 4, 8, 0x23));
        Assert.Equal(0xFFUL, BitField.Write(0x00, 0, 8, 0xFF));
        Assert.Equal(ulong.MaxValue, BitField.Write(0UL, 0, 64, ulong.MaxValue));
        Assert.Equal(0UL, BitField.Write(ulong.MaxValue, 0, 64, 0));
        Assert.Equal(1UL << 63 | 0x2A, BitField.Write(0UL, 63, 1, 1) | BitField.Write(0UL, 0, 8, 0x2A));
        Assert.Equal(0x1234UL, BitField.Write(0x1234, 12, 4, 0x1));
    }

    [Fact]
    public void BitField_ValidationErrors()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Extract(0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Extract(0, 0, 65));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Extract(0, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Extract(0, 64, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Extract(0, 60, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Extract(0, 63, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Write(0, 0, 8, 0x100));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Write(0, 0, 16, 0x10000));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.Mask(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitField.FormatBinary(0, 65));
    }

    [Fact]
    public void BitField_FormatBinary()
    {
        Assert.Equal("00100011", BitField.FormatBinary(0x23, 8));
        Assert.Equal("11111111", BitField.FormatBinary(0xFF, 8));
        Assert.Equal("111", BitField.FormatBinary(0xFF, 3));
        Assert.Equal(64, BitField.FormatBinary(1, 64).Length);
    }
}

public class HexDumpAndCArrayTests
{
    [Fact]
    public void HexDump_ExactTwoByteLines()
    {
        byte[] data = [0x48, 0x69, 0x00, 0xFF];
        var expected =
            "00000000  48 69  |Hi|\n" +
            "00000002  00 FF  |..|";
        Assert.Equal(expected, HexDumpFormatter.Format(data, bytesPerLine: 2).Replace("\r\n", "\n"));
    }

    [Fact]
    public void HexDump_EightByteLineHasMiddleGap()
    {
        byte[] data = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07];
        var text = HexDumpFormatter.Format(data, bytesPerLine: 8);
        Assert.Equal("00000000  00 01 02 03  04 05 06 07  |........|", text);
    }

    [Fact]
    public void HexDump_StartAddressAndMultipleLines()
    {
        var data = Encoding.ASCII.GetBytes("Hello World!").Concat(new byte[] { 0x00, 0x01, 0xFF, 0x7E, 0x1F }).ToArray();
        Assert.Equal(17, data.Length);

        var text = HexDumpFormatter.Format(data, 16, startAddress: 0x1000);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Equal(
            "00001000  48 65 6C 6C 6F 20 57 6F  72 6C 64 21 00 01 FF 7E  |Hello World!...~|",
            lines[0]);
        Assert.StartsWith("00001010  1F  ", lines[1]);
        Assert.EndsWith(" |.|", lines[1]);

        var withoutAscii = HexDumpFormatter.Format(data, 16, 0x1000, showAscii: false);
        Assert.DoesNotContain("|", withoutAscii);
        Assert.DoesNotContain("Hello", withoutAscii);
    }

    [Fact]
    public void HexDump_AddressWidthAndErrors()
    {
        var text = HexDumpFormatter.Format([0xAA], 16, startAddress: 0x1_0000_0000);
        Assert.StartsWith("0000000100000000  AA", text);
        Assert.Equal("", HexDumpFormatter.Format([], 16));
        var wide = HexDumpFormatter.Format([0x00], 16, startAddress: 0xFFFF_FFFF);
        Assert.StartsWith("FFFFFFFF  ", wide); // 0xFFFFFFFF 仍为 8 位
        var overflow = HexDumpFormatter.Format([0x00, 0x01], 16, startAddress: 0xFFFF_FFFF);
        Assert.StartsWith("00000000FFFFFFFF  ", overflow); // 末字节地址超过 32 位时扩为 16 位
        Assert.Throws<ArgumentOutOfRangeException>(() => HexDumpFormatter.Format([1], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => HexDumpFormatter.Format([1], 257));
    }

    [Fact]
    public void CArray_ExactOutput()
    {
        byte[] data = [0x01, 0x02, 0xAB];
        var expected =
            "const unsigned char data[] = {\n" +
            "    0x01, 0x02,\n" +
            "    0xAB\n" +
            "};\n" +
            "const unsigned int data_len = 3;";
        Assert.Equal(expected, CArrayFormatter.Format(data, "data", bytesPerLine: 2).Replace("\r\n", "\n"));
        Assert.Equal(expected, CArrayFormatter.Format(data, "data", bytesPerLine: 2, includeLength: true).Replace("\r\n", "\n"));

        var noLen = CArrayFormatter.Format(data, "font_data", bytesPerLine: 12, includeLength: false);
        Assert.Contains("const unsigned char font_data[] = {", noLen);
        Assert.DoesNotContain("font_data_len", noLen);
        Assert.EndsWith("};", noLen);
    }

    [Fact]
    public void CArray_EmptyAndRoundTrip()
    {
        Assert.Equal("const unsigned char buf[] = {};\nconst unsigned int buf_len = 0;",
            CArrayFormatter.Format([], "buf").Replace("\r\n", "\n"));

        var data = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
        var text = CArrayFormatter.Format(data, "blob", bytesPerLine: 12);
        Assert.Contains("const unsigned int blob_len = 300;", text);
        var values = Regex.Matches(text, @"0x([0-9A-F]{2})").Select(m => Convert.ToByte(m.Groups[1].Value, 16)).ToArray();
        Assert.Equal(data, values);
    }

    [Fact]
    public void CArray_ValidationErrors()
    {
        Assert.Throws<ArgumentException>(() => CArrayFormatter.Format([1], ""));
        Assert.Throws<ArgumentException>(() => CArrayFormatter.Format([1], "1abc"));
        Assert.Throws<ArgumentException>(() => CArrayFormatter.Format([1], "a-b"));
        Assert.Throws<ArgumentException>(() => CArrayFormatter.Format([1], "a b"));
        Assert.Throws<ArgumentOutOfRangeException>(() => CArrayFormatter.Format([1], "data", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CArrayFormatter.Format([1], "data", 65));
    }
}
