using System.Text;
using TOfont.Core.Serial;
using Xunit;

namespace TOfont.Tests;

public class SerialHexTests
{
    [Fact]
    public void Parse_IgnoresSeparatorsAndHandlesOddDigits()
    {
        Assert.Equal([0xAA, 0x55, 0x01, 0xFF], SerialHex.Parse("AA 55 01 FF"));
        Assert.Equal([0x1A, 0x03], SerialHex.Parse("1A3"));
        Assert.Equal([0xDE, 0xAD], SerialHex.Parse("0xDE,0xAD"));
        Assert.Empty(SerialHex.Parse(""));
        Assert.Empty(SerialHex.Parse("zz"));
    }

    [Fact]
    public void Format_JoinsWithSpaces()
    {
        Assert.Equal("AA 05 FF", SerialHex.Format([0xAA, 0x05, 0xFF]));
        Assert.Equal("05", SerialHex.Format([0xAA, 0x05, 0xFF], 1, 1));
        Assert.Equal("", SerialHex.Format(null));
    }
}

public class SerialTextCodecTests
{
    [Fact]
    public void Resolve_SupportsDocumentedEncodingNames()
    {
        Assert.Equal(936, SerialTextCodec.Resolve(null)!.CodePage);
        Assert.Equal(936, SerialTextCodec.Resolve("gbk")!.CodePage);
        Assert.Equal(936, SerialTextCodec.Resolve("gb2312")!.CodePage);
        Assert.Equal(65001, SerialTextCodec.Resolve("utf-8")!.CodePage);
        Assert.Equal(20127, SerialTextCodec.Resolve("ascii")!.CodePage);
        Assert.Equal(1200, SerialTextCodec.Resolve("unicode")!.CodePage);
        Assert.Equal(1201, SerialTextCodec.Resolve("big-endian-unicode")!.CodePage);
        Assert.Equal(950, SerialTextCodec.Resolve("big5")!.CodePage);
        Assert.Null(SerialTextCodec.Resolve("klingon"));
    }

    [Fact]
    public void Decode_MergesSplitGbkCharacterAcrossChunks()
    {
        var bytes = SerialTextCodec.Resolve("gbk")!.GetBytes("中");
        Assert.Equal(2, bytes.Length);

        var codec = new SerialTextCodec(SerialTextCodec.Resolve("gbk")!);
        Assert.Equal("", codec.Decode(bytes[..1]));
        Assert.Equal("中", codec.Decode(bytes[1..]));
    }

    [Fact]
    public void Decode_MergesSplitUtf8AndUtf16Characters()
    {
        var utf8 = new SerialTextCodec(SerialTextCodec.Resolve("utf-8")!);
        var u8 = Encoding.UTF8.GetBytes("中");
        Assert.Equal("", utf8.Decode(u8[..2]));
        Assert.Equal("中", utf8.Decode(u8[2..]));

        var utf16 = new SerialTextCodec(SerialTextCodec.Resolve("unicode")!);
        var u16 = Encoding.Unicode.GetBytes("中");
        Assert.Equal("", utf16.Decode(u16[..1]));
        Assert.Equal("中", utf16.Decode(u16[1..]));
    }

    [Fact]
    public void Encode_RoundTripsChineseForGbkAndBig5()
    {
        var gbk = new SerialTextCodec(SerialTextCodec.Resolve("gbk")!);
        var gbkBytes = gbk.Encode("你好");
        Assert.Equal(4, gbkBytes.Length);
        Assert.Equal("你好", Encoding.GetEncoding(936).GetString(gbkBytes));

        var big5 = new SerialTextCodec(SerialTextCodec.Resolve("big5")!);
        var big5Bytes = big5.Encode("測試");
        Assert.Equal(4, big5Bytes.Length);
        Assert.Equal("測試", Encoding.GetEncoding(950).GetString(big5Bytes));
    }
}

public class TerminalEmulatorTests
{
    [Fact]
    public void CarriageReturn_OverwritesCurrentLine()
    {
        var emulator = new TerminalEmulator();
        var dirty = emulator.Feed("5\r4\r3");
        Assert.True(dirty);
        Assert.Equal("3", emulator.Text);
    }

    [Fact]
    public void CarriageReturn_OverwriteShorterLeavesTail()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("59\r4");
        Assert.Equal("49", emulator.Text);
    }

    [Fact]
    public void CarriageReturn_ResetsCursorForSubsequentOverwrite()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("abcd\r");
        emulator.Feed("XY");
        Assert.Equal("XYcd", emulator.Text);
    }

    [Fact]
    public void CrLfAcrossPackets_IsTreatedAsNewLine()
    {
        var emulator = new TerminalEmulator();
        Assert.False(emulator.Feed("5\r"));
        Assert.Equal("5", emulator.Text);
        emulator.Feed("\n4");
        Assert.Equal("5\n4", emulator.Text);
    }

    [Fact]
    public void CrLfWithinOnePacket_IsNewLine()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("ab\r\ncd");
        Assert.Equal("ab\ncd", emulator.Text);
    }

    [Fact]
    public void Backspace_DeletesPreviousCharacterAndDoesNotCrossLines()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("abc\b");
        Assert.Equal("ab", emulator.Text);

        emulator.Clear();
        emulator.Feed("abc\b\b12");
        Assert.Equal("a12", emulator.Text);

        emulator.Clear();
        emulator.Feed("ab\n\b");
        Assert.Equal("ab\n", emulator.Text);
    }

    [Fact]
    public void AnsiSequences_AreParsedIncludingAcrossPackets()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("\x1b[2J");
        Assert.Equal("", emulator.Text);

        emulator.Feed("abc\x1b[2D");
        Assert.Equal("abc", emulator.Text);

        emulator.Clear();
        Assert.False(emulator.Feed("ab\x1b["));
        Assert.True(emulator.Feed("2Jx"));
        Assert.Equal("x", emulator.Text);
    }

    [Fact]
    public void EraseToEndOfLine_RemovesFromCursorToLineEnd()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("abcdef\r\x1b[K");
        Assert.Equal("", emulator.Text);

        emulator.Clear();
        emulator.Feed("abcdef\rXY\x1b[K");
        Assert.Equal("XY", emulator.Text);
    }

    [Fact]
    public void IncrementalProtocol_ReturnsFalseForAppendOnly()
    {
        var emulator = new TerminalEmulator();
        Assert.False(emulator.Feed("hello"));
        Assert.Equal("hello", emulator.TakeAppend());
        Assert.Equal("", emulator.TakeAppend());

        Assert.True(emulator.Feed("\b"));
        Assert.Equal("hell", emulator.Text);
        Assert.False(emulator.Feed("o!"));
        Assert.Equal("o!", emulator.TakeAppend());

        emulator.Clear();
        emulator.Feed("59");
        Assert.True(emulator.Feed("\r4"));
        Assert.Equal("49", emulator.Text);
    }

    [Fact]
    public void Tab_ExpandsToFourSpaces()
    {
        var emulator = new TerminalEmulator();
        emulator.Feed("a\tb");
        Assert.Equal("a    b", emulator.Text);
    }
}
