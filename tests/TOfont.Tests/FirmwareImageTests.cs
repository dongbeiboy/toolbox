using System.Text;
using TOfont.Core.Firmware;
using Xunit;

namespace TOfont.Tests;

public class FirmwareImageTests
{
    // ---------- 测试辅助 ----------

    private static string HexRecord(byte type, ushort address, params byte[] data)
    {
        var sum = data.Length + (address >> 8) + (address & 0xFF) + type;
        var sb = new StringBuilder();
        sb.Append(':').Append(data.Length.ToString("X2")).Append(address.ToString("X4")).Append(type.ToString("X2"));
        foreach (var b in data)
        {
            sb.Append(b.ToString("X2"));
            sum += b;
        }
        sb.Append(((byte)((0x100 - (sum & 0xFF)) & 0xFF)).ToString("X2"));
        return sb.ToString();
    }

    private static string SRec(char kind, ulong address, int addressLength, params byte[] data)
    {
        var count = addressLength + data.Length + 1;
        var sb = new StringBuilder();
        sb.Append('S').Append(kind).Append(count.ToString("X2"));
        var sum = count;
        for (var i = addressLength - 1; i >= 0; i--)
        {
            var b = (byte)(address >> (8 * i));
            sb.Append(b.ToString("X2"));
            sum += b;
        }
        foreach (var b in data)
        {
            sb.Append(b.ToString("X2"));
            sum += b;
        }
        sb.Append(((byte)(0xFF - (sum & 0xFF))).ToString("X2"));
        return sb.ToString();
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tofont-fw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void AssertImageEqual(FirmwareImage expected, FirmwareImage actual)
    {
        Assert.Equal(expected.SegmentCount, actual.SegmentCount);
        for (var i = 0; i < expected.SegmentCount; i++)
        {
            Assert.Equal(expected.Segments[i].Address, actual.Segments[i].Address);
            Assert.Equal(expected.Segments[i].Data, actual.Segments[i].Data);
        }
        Assert.Equal(expected.EntryPoint, actual.EntryPoint);
    }

    // ---------- Intel HEX 解析 ----------

    [Fact]
    public void IntelHex_Parse_DataRecords_CoalescesAdjacentAndValidatesOffset()
    {
        var text = string.Join("\r\n",
        [
            HexRecord(0x00, 0x0010, 0xAA, 0xBB, 0xCC),
            "",
            HexRecord(0x00, 0x0013, 0xDD),
            HexRecord(0x00, 0x0020, 0xEE),
            HexRecord(0x01, 0)
        ]);

        var image = IntelHex.Parse(text);

        Assert.Equal(2, image.SegmentCount);
        Assert.Equal(0x10UL, image.MinAddress);
        Assert.Equal(0x21UL, image.EndAddress);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, image.Segments[0].Data);
        Assert.Equal(new byte[] { 0xEE }, image.Segments[1].Data);
        Assert.Equal(5UL, image.DataBytes);
        Assert.Equal(12UL, image.HoleBytes);
        Assert.Null(image.EntryPoint);
    }

    [Fact]
    public void IntelHex_Parse_ExtendedLinearAddress_Type04_AndStartLinear_Type05()
    {
        var text = string.Join("\n",
        [
            HexRecord(0x04, 0x0000, 0x08, 0x00),
            HexRecord(0x00, 0x0010, 0xAA, 0xBB, 0xCC),
            HexRecord(0x04, 0x0000, 0x00, 0x01),
            HexRecord(0x00, 0x0000, 0x11),
            HexRecord(0x05, 0x0000, 0x08, 0x00, 0x01, 0x00),
            HexRecord(0x01, 0x0000)
        ]);

        var image = IntelHex.Parse(text);

        Assert.Equal(2, image.SegmentCount);
        Assert.Equal(0x00010000UL, image.Segments[0].Address);
        Assert.Equal(new byte[] { 0x11 }, image.Segments[0].Data);
        Assert.Equal(0x08000010UL, image.Segments[1].Address);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, image.Segments[1].Data);
        Assert.Equal(0x08000100UL, image.EntryPoint);
    }

    [Fact]
    public void IntelHex_Parse_ExtendedSegmentAddress_Type02_AndStartSegment_Type03()
    {
        var text = string.Join("\r\n",
        [
            HexRecord(0x02, 0x0000, 0x10, 0x00),
            HexRecord(0x00, 0x0020, 0x11, 0x22),
            HexRecord(0x03, 0x0000, 0x12, 0x34, 0x00, 0x10),
            HexRecord(0x01, 0x0000)
        ]);

        var image = IntelHex.Parse(text);

        Assert.Single(image.Segments);
        Assert.Equal(0x10020UL, image.MinAddress);
        Assert.Equal(new byte[] { 0x11, 0x22 }, image.Segments[0].Data);
        Assert.Equal(0x12350UL, image.EntryPoint);
    }

    [Fact]
    public void IntelHex_Parse_EmptyImage_OnlyEofRecord()
    {
        var image = IntelHex.Parse(":00000001FF\r\n");
        Assert.True(image.IsEmpty);
        Assert.Null(image.EntryPoint);
    }

    [Fact]
    public void IntelHex_Parse_ToleratesBomBlankLinesAndLfEndings()
    {
        var text = "\uFEFF\r\n" + HexRecord(0x00, 0x0000, 0x01) + "\n   \n" + HexRecord(0x01, 0x0000) + "\r\n";
        var image = IntelHex.Parse(text);
        Assert.Equal(new byte[] { 0x01 }, image.ToDenseBytes());
    }

    [Theory]
    [InlineData("00000001FF", "开头")]
    [InlineData(":0000000GFF", "非法十六进制")]
    [InlineData(":00000001F", "长度非法")]
    [InlineData(":0200000001FF", "长度不匹配")]
    [InlineData(":00000006FA", "不支持")]
    [InlineData(":03000004010203F3", "扩展线性地址")]
    [InlineData(":0100000100FE", "不应包含数据")]
    public void IntelHex_Parse_InvalidRecord_ReportsLine1(string line, string expectedMessagePart)
    {
        var ex = Assert.Throws<FirmwareFormatException>(() => IntelHex.Parse(line));
        Assert.Equal(1, ex.LineNumber);
        Assert.Contains(expectedMessagePart, ex.Message);
    }

    [Fact]
    public void IntelHex_Parse_ChecksumError_ReportsExactLineNumberAndText()
    {
        var good = HexRecord(0x00, 0x0000, 0x01, 0x02);
        var bad = good[..^2] + "00";
        var text = $"{good}\r\n{bad}\r\n{HexRecord(0x01, 0x0000)}";

        var ex = Assert.Throws<FirmwareFormatException>(() => IntelHex.Parse(text));

        Assert.Equal(2, ex.LineNumber);
        Assert.Equal(bad, ex.LineText);
        Assert.Contains("校验和", ex.Message);
    }

    [Fact]
    public void IntelHex_Parse_MissingEofRecord_Throws()
    {
        var ex = Assert.Throws<FirmwareFormatException>(() => IntelHex.Parse(HexRecord(0x00, 0x0000, 0x01)));
        Assert.Contains("结束记录", ex.Message);
        Assert.Throws<FirmwareFormatException>(() => IntelHex.Parse(""));
    }

    // ---------- Intel HEX 输出 ----------

    [Fact]
    public void IntelHex_Write_RoundTrip_PreservesSparseSegmentsAndEntryPoint()
    {
        var image = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x00000010, [0x01, 0x02, 0x03]),
            new FirmwareSegment(0x08000000, [0xDE, 0xAD, 0xBE, 0xEF])
        ], 0x08000000);

        var text = IntelHex.Write(image, bytesPerRecord: 4);

        Assert.Contains(":020000040800F2", text);
        Assert.EndsWith(":00000001FF\r\n", text);
        Assert.Contains(":0400000508000000EF", text);

        var parsed = IntelHex.Parse(text);
        AssertImageEqual(image, parsed);
    }

    [Fact]
    public void IntelHex_Write_SplitsRecordsAt64KBoundary_AndReparses()
    {
        var data = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var image = FirmwareImage.FromBytes(data, 0xFFF8);

        var text = IntelHex.Write(image, bytesPerRecord: 16);
        var lines = text.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains(lines, l => l == ":08FFF8000001020304050607E5");
        Assert.Contains(lines, l => l == ":020000040001F9");
        Assert.Contains(lines, l => l.StartsWith(":0800000008090A0B0C0D0E0F"));
        // 数据记录绝不能跨 64 KiB 边界（偏移 0xFFF8 起最多 8 字节）
        Assert.DoesNotContain(lines, l => l.StartsWith(":10FFF8"));
        Assert.Equal(data, IntelHex.Parse(text).ToDenseBytes());
    }

    [Fact]
    public void IntelHex_Write_EmptyImage_OnlyEof()
    {
        var text = IntelHex.Write(FirmwareImage.Empty);
        Assert.Equal(":00000001FF\r\n", text);
        Assert.True(IntelHex.Parse(text).IsEmpty);

        var withEntry = IntelHex.Write(FirmwareImage.Empty, entryPoint: 0x1234);
        Assert.Equal(":0400000500001234B1\r\n:00000001FF\r\n", withEntry);
        var parsed = IntelHex.Parse(withEntry);
        Assert.True(parsed.IsEmpty);
        Assert.Equal(0x1234UL, parsed.EntryPoint);
    }

    [Fact]
    public void IntelHex_Write_RejectsAddressesAbove32Bit()
    {
        var image = FirmwareImage.FromBytes([1], 0x1_0000_0000UL);
        Assert.Throws<InvalidOperationException>(() => IntelHex.Write(image));
    }

    // ---------- S-record 解析 ----------

    [Fact]
    public void SRecord_Parse_AllRecordKinds_WithCountAndEntry()
    {
        var text = string.Join("\r\n",
        [
            SRec('0', 0, 2, (byte)'h', (byte)'i'),
            SRec('1', 0x1000, 2, 0x01, 0x02, 0x03),
            SRec('2', 0x010020, 3, 0x04, 0x05),
            SRec('3', 0x08000010, 4, 0x06, 0x07, 0x08, 0x09),
            SRec('5', 3, 2),
            SRec('9', 0x1000, 2)
        ]);

        var image = SRecord.Parse(text);

        Assert.Equal(3, image.SegmentCount);
        Assert.Equal(0x1000UL, image.Segments[0].Address);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, image.Segments[0].Data);
        Assert.Equal(0x010020UL, image.Segments[1].Address);
        Assert.Equal(new byte[] { 0x04, 0x05 }, image.Segments[1].Data);
        Assert.Equal(0x08000010UL, image.Segments[2].Address);
        Assert.Equal(new byte[] { 0x06, 0x07, 0x08, 0x09 }, image.Segments[2].Data);
        Assert.Equal(0x1000UL, image.EntryPoint);
    }

    [Fact]
    public void SRecord_Parse_AcceptsS6CountRecord_AndLowercasePrefix()
    {
        var s1 = SRec('3', 0x12345678, 4, 0xAA);
        var s2 = SRec('6', 1, 3);
        var s3 = SRec('7', 0x12345678, 4).ToLowerInvariant();
        var image = SRecord.Parse(s1 + "\n" + s2 + "\n" + s3);

        Assert.Single(image.Segments);
        Assert.Equal(0x12345678UL, image.MinAddress);
        Assert.Equal(new byte[] { 0xAA }, image.Segments[0].Data);
        Assert.Equal(0x12345678UL, image.EntryPoint);
    }

    [Fact]
    public void SRecord_Parse_MinimalEmptyImage()
    {
        var image = SRecord.Parse("S0030000FC\r\nS9030000FC\r\n");
        Assert.True(image.IsEmpty);
        Assert.Equal(0UL, image.EntryPoint);
    }

    [Fact]
    public void SRecord_Parse_ChecksumError_ReportsLineNumber()
    {
        var good = SRec('1', 0x1000, 2, 0x01, 0x02);
        var bad = good[..^2] + "00";
        var text = $"{good}\r\n{bad}\r\n{SRec('9', 0x1000, 2)}";

        var ex = Assert.Throws<FirmwareFormatException>(() => SRecord.Parse(text));

        Assert.Equal(2, ex.LineNumber);
        Assert.Contains("校验和", ex.Message);
    }

    [Fact]
    public void SRecord_Parse_CountMismatch_Throws()
    {
        var text = string.Join("\r\n",
        [
            SRec('1', 0x1000, 2, 0x01),
            SRec('5', 2, 2),
            SRec('9', 0x1000, 2)
        ]);
        var ex = Assert.Throws<FirmwareFormatException>(() => SRecord.Parse(text));
        Assert.Equal(2, ex.LineNumber);
        Assert.Contains("记录数不匹配", ex.Message);
    }

    [Theory]
    [InlineData("X1000000", "必须以 'S' 开头")]
    [InlineData("S4000000FC", "不支持")]
    [InlineData("S1050000FF", "长度不匹配")]
    [InlineData("S504000100FA", "不应包含数据")]
    [InlineData("S1050", "长度非法")]
    public void SRecord_Parse_InvalidLine_ReportsError(string line, string expectedPart)
    {
        var ex = Assert.Throws<FirmwareFormatException>(() => SRecord.Parse(line));
        Assert.Equal(1, ex.LineNumber);
        Assert.Contains(expectedPart, ex.Message);
    }

    [Fact]
    public void SRecord_Parse_MissingTermination_Throws()
    {
        var ex = Assert.Throws<FirmwareFormatException>(() => SRecord.Parse(SRec('1', 0x1000, 2, 0x01)));
        Assert.Contains("终止记录", ex.Message);
    }

    // ---------- S-record 输出 ----------

    [Fact]
    public void SRecord_Write_AutoSelectsAddressWidth_AndRoundTrips()
    {
        var low = FirmwareImage.FromBytes([0x01, 0x02, 0x03], 0x0100);
        var lowText = SRecord.Write(low);
        var lowLines = lowText.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("S0", lowLines[0]);
        Assert.All(lowLines.Skip(1).SkipLast(2), l => Assert.StartsWith("S1", l));
        Assert.StartsWith("S5", lowLines[^2]);
        Assert.StartsWith("S9", lowLines[^1]);
        var lowBack = SRecord.Parse(lowText);
        Assert.Equal(low.ToDenseBytes(), lowBack.ToDenseBytes());
        Assert.Equal(0x0100UL, lowBack.MinAddress);

        var mid = FirmwareImage.FromBytes([0x10, 0x20], 0x010000);
        var midText = SRecord.Write(mid);
        Assert.Contains(midText.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries), l => l.StartsWith("S2"));
        Assert.EndsWith("\r\n", midText);
        Assert.Contains("\r\nS8", midText);
        Assert.Equal(mid.ToDenseBytes(), SRecord.Parse(midText).ToDenseBytes());

        var high = FirmwareImage.FromBytes([0xDE, 0xAD, 0xBE, 0xEF], 0x08000000).WithEntryPoint(0x08000000);
        var highText = SRecord.Write(high, bytesPerRecord: 2, header: "firmware");
        var highLines = highText.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("S0", highLines[0]);
        Assert.Equal(SRec('0', 0, 2, Encoding.ASCII.GetBytes("firmware")), highLines[0]);
        Assert.All(highLines.Skip(1).SkipLast(2), l => Assert.StartsWith("S3", l));
        Assert.StartsWith("S5", highLines[^2]);
        Assert.StartsWith("S7", highLines[^1]);
        AssertImageEqual(high, SRecord.Parse(highText));
    }

    [Fact]
    public void SRecord_Write_ForcedAddressWidths_RoundTrip()
    {
        var image = FirmwareImage.FromBytes([1, 2, 3], 0x0100).WithEntryPoint(0x0100);
        foreach (var (size, dataKind, termKind) in new[]
        {
            (SRecordAddressSize.Bits16, '1', '9'),
            (SRecordAddressSize.Bits24, '2', '8'),
            (SRecordAddressSize.Bits32, '3', '7')
        })
        {
            var text = SRecord.Write(image, addressSize: size);
            var lines = text.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains(lines, l => l.StartsWith($"S{dataKind}"));
            Assert.StartsWith($"S{termKind}", lines[^1]);
            AssertImageEqual(image, SRecord.Parse(text));
        }
    }

    [Fact]
    public void SRecord_Write_RejectsAddressOutsideForcedWidth()
    {
        var image = FirmwareImage.FromBytes([1], 0x10000);
        Assert.Throws<InvalidOperationException>(() => SRecord.Write(image, addressSize: SRecordAddressSize.Bits16));
    }

    [Fact]
    public void SRecord_Write_MoreThan65535Records_UsesS6CountRecord()
    {
        var data = new byte[65537];
        data[0] = 0x11;
        data[^1] = 0x22;
        var image = FirmwareImage.FromBytes(data, 0x1000);

        var text = SRecord.Write(image, bytesPerRecord: 1);

        Assert.Contains("\r\nS6", text);
        var parsed = SRecord.Parse(text);
        Assert.Equal(data, parsed.ToDenseBytes());
        Assert.Equal(0x1000UL, parsed.MinAddress);
    }

    // ---------- 格式互转与文件读写 ----------

    [Fact]
    public void Formats_ConvertBetweenHexBinAndS19_PreservingData()
    {
        var bytes = new byte[300];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 7 + 3);
        var image = FirmwareImage.FromBytes(bytes, 0x08000000).WithEntryPoint(0x08000000);

        var hexImage = IntelHex.Parse(IntelHex.Write(image));
        var s19Image = SRecord.Parse(SRecord.Write(hexImage));
        var binImage = FirmwareImage.FromBytes(s19Image.ToDenseBytes(), 0x08000000);

        Assert.Equal(bytes, binImage.ToDenseBytes());
        Assert.Equal(0x08000000UL, binImage.MinAddress);
        Assert.Equal(0x08000000UL, s19Image.EntryPoint);
    }

    [Fact]
    public void FirmwareFile_DetectFormat_UsesExtensionThenContent()
    {
        var bin = new byte[] { 0x00, 0x01, 0x02 };
        Assert.Equal(FirmwareFormat.IntelHex, FirmwareFile.DetectFormat("app.hex", bin));
        Assert.Equal(FirmwareFormat.IntelHex, FirmwareFile.DetectFormat("app.IHX", bin));
        Assert.Equal(FirmwareFormat.SRecord, FirmwareFile.DetectFormat("app.s19", bin));
        Assert.Equal(FirmwareFormat.SRecord, FirmwareFile.DetectFormat("app.srec", bin));
        Assert.Equal(FirmwareFormat.Binary, FirmwareFile.DetectFormat("app.bin", Encoding.ASCII.GetBytes(":00000001FF")));

        var bomPrefix = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("  \r\n:00000001FF")).ToArray();
        Assert.Equal(FirmwareFormat.IntelHex, FirmwareFile.DetectFormat(bomPrefix));
        Assert.Equal(FirmwareFormat.SRecord, FirmwareFile.DetectFormat(Encoding.ASCII.GetBytes("S0030000FC\r\n")));
        Assert.Equal(FirmwareFormat.Binary, FirmwareFile.DetectFormat(Encoding.ASCII.GetBytes("Sx not a record")));
        Assert.Equal(FirmwareFormat.Binary, FirmwareFile.DetectFormat(Array.Empty<byte>()));
    }

    [Fact]
    public void FirmwareFile_SaveAndLoad_RoundTripsAllFormats()
    {
        var dir = CreateTempDir();
        try
        {
            var image = FirmwareImage.FromSegments(
            [
                new FirmwareSegment(0x1000, [0x01, 0x02]),
                new FirmwareSegment(0x1005, [0x03])
            ], 0x1000);

            var hexPath = Path.Combine(dir, "fw.hex");
            FirmwareFile.Save(hexPath, image, FirmwareFormat.IntelHex);
            AssertImageEqual(image, FirmwareFile.Load(hexPath));

            var s19Path = Path.Combine(dir, "fw.s19");
            FirmwareFile.Save(s19Path, image, FirmwareFormat.SRecord);
            AssertImageEqual(image, FirmwareFile.Load(s19Path));

            var binPath = Path.Combine(dir, "fw.bin");
            FirmwareFile.Save(binPath, image, FirmwareFormat.Binary, holeFill: 0xFF);
            Assert.Equal(new byte[] { 0x01, 0x02, 0xFF, 0xFF, 0xFF, 0x03 }, File.ReadAllBytes(binPath));
            var loadedBin = FirmwareFile.Load(binPath, baseAddress: 0x1000);
            Assert.Equal(new byte[] { 0x01, 0x02, 0xFF, 0xFF, 0xFF, 0x03 }, loadedBin.ToDenseBytes());
            Assert.Equal(0x1000UL, loadedBin.MinAddress);

            var unknownPath = Path.Combine(dir, "fw.dat");
            File.WriteAllText(unknownPath, IntelHex.Write(image));
            Assert.Equal(FirmwareFormat.IntelHex, FirmwareFile.DetectFormat(unknownPath, File.ReadAllBytes(unknownPath)));
            AssertImageEqual(image, FirmwareFile.Load(unknownPath));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---------- 稀疏镜像与规范化 ----------

    [Fact]
    public void FirmwareImage_NormalizesSegments_SortsAndCoalescesAdjacent()
    {
        var image = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x20, [4, 5]),
            new FirmwareSegment(0x10, [1, 2]),
            new FirmwareSegment(0x12, [3])
        ]);

        Assert.Equal(2, image.SegmentCount);
        Assert.Equal(0x10UL, image.MinAddress);
        Assert.Equal(0x22UL, image.EndAddress);
        Assert.Equal(0x21UL, image.LastAddress);
        Assert.Equal(new byte[] { 1, 2, 3 }, image.Segments[0].Data);
        Assert.Equal(5UL, image.DataBytes);
        Assert.Equal(0x12UL, image.SpanBytes);
        Assert.Equal(13UL, image.HoleBytes);
        Assert.Equal((byte)2, image.TryGetByte(0x11));
        Assert.Null(image.TryGetByte(0x13));
        Assert.Equal((byte)0xEE, image.GetByte(0x13, 0xEE));
        Assert.Equal(0, image.GetByte(0x1000));

        var dense = image.ToDenseBytes(0xFF);
        Assert.Equal(0x12, dense.Length);
        Assert.Equal(new byte[] { 1, 2, 3 }, dense[..3]);
        Assert.All(dense[3..0x10], b => Assert.Equal(0xFF, b));
        Assert.Equal(new byte[] { 4, 5 }, dense[0x10..]);
    }

    [Fact]
    public void FirmwareImage_FromSegments_OverlapPolicies()
    {
        var a = new FirmwareSegment(0x10, [1, 2, 3, 4]);
        var b = new FirmwareSegment(0x12, [9, 9]);

        var ex = Assert.Throws<FirmwareOverlapException>(() => FirmwareImage.FromSegments([a, b]));
        Assert.Equal(0x12UL, ex.Address);
        Assert.Equal(2UL, ex.Length);

        Assert.Equal(new byte[] { 1, 2, 9, 9 }, FirmwareImage.FromSegments([a, b], OverlapPolicy.Overwrite).ToDenseBytes());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, FirmwareImage.FromSegments([a, b], OverlapPolicy.KeepExisting).ToDenseBytes());

        var c = new FirmwareSegment(0x13, [9, 9, 9]);
        var overwrite = FirmwareImage.FromSegments([a, c], OverlapPolicy.Overwrite);
        Assert.Single(overwrite.Segments);
        Assert.Equal(new byte[] { 1, 2, 3, 9, 9, 9 }, overwrite.ToDenseBytes());
        var keep = FirmwareImage.FromSegments([a, c], OverlapPolicy.KeepExisting);
        Assert.Single(keep.Segments);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 9, 9 }, keep.ToDenseBytes());
    }

    [Fact]
    public void FirmwareImage_FromBytes_AndEmpty()
    {
        Assert.True(FirmwareImage.Empty.IsEmpty);
        Assert.Equal(0, FirmwareImage.Empty.SegmentCount);
        Assert.Equal(0UL, FirmwareImage.Empty.MinAddress);
        Assert.Equal(0UL, FirmwareImage.Empty.EndAddress);
        Assert.Empty(FirmwareImage.Empty.ToDenseBytes());
        Assert.True(FirmwareImage.FromBytes([]).IsEmpty);

        var image = FirmwareImage.FromBytes([0xAA, 0xBB], 0x2000);
        Assert.Equal(0x2000UL, image.MinAddress);
        Assert.Equal(0x2002UL, image.EndAddress);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, image.ToDenseBytes());
        Assert.Equal(new byte[] { 0x00, 0xAA, 0xBB }, image.ToDenseBytes(0x1FFF, 3, 0x00));
    }

    // ---------- 合并、偏移、裁剪、填充、补齐 ----------

    [Fact]
    public void Merge_UsesOffsetsAndOverlapPolicies()
    {
        var a = FirmwareImage.FromBytes([1, 2], 0x100);
        var b = FirmwareImage.FromBytes([3, 4], 0x100);

        var merged = FirmwareOperations.Merge(a, b, secondOffset: 2);
        Assert.Single(merged.Segments);
        Assert.Equal(0x100UL, merged.MinAddress);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, merged.ToDenseBytes());

        var spaced = FirmwareOperations.Merge(
        [
            new FirmwareMergeItem(a),
            new FirmwareMergeItem(b, 0x10)
        ]);
        Assert.Equal(2, spaced.SegmentCount);
        Assert.Equal(0x110UL, spaced.Segments[1].Address);
        Assert.Equal(14UL, spaced.HoleBytes);

        Assert.Throws<FirmwareOverlapException>(() => FirmwareOperations.Merge(a, b));
        Assert.Equal(new byte[] { 3, 4 }, FirmwareOperations.Merge(a, b, 0, OverlapPolicy.Overwrite).ToDenseBytes());
        Assert.Equal(new byte[] { 1, 2 }, FirmwareOperations.Merge(a, b, 0, OverlapPolicy.KeepExisting).ToDenseBytes());

        var overlap = FirmwareImage.FromBytes([0x99], 0x101);
        Assert.Equal(new byte[] { 1, 0x99 }, FirmwareOperations.Merge(a, overlap, 0, OverlapPolicy.Overwrite).ToDenseBytes());
        Assert.Equal(new byte[] { 1, 2 }, FirmwareOperations.Merge(a, overlap, 0, OverlapPolicy.KeepExisting).ToDenseBytes());
    }

    [Fact]
    public void Shift_Relocate_MovesSegmentsAndEntryPoint_AndRejectsNegativeUnderflow()
    {
        var image = FirmwareImage.FromBytes([1, 2], 0x1000).WithEntryPoint(0x1000);

        var shifted = FirmwareOperations.Relocate(image, 0x100);
        Assert.Equal(0x1100UL, shifted.MinAddress);
        Assert.Equal(0x1100UL, shifted.EntryPoint);
        Assert.Equal(new byte[] { 1, 2 }, shifted.ToDenseBytes());

        var back = shifted.Shift(-0x100);
        Assert.Equal(0x1000UL, back.MinAddress);
        Assert.Equal(0x1000UL, back.EntryPoint);
        Assert.Same(image, image.Shift(0));

        Assert.Throws<ArgumentOutOfRangeException>(() => image.Shift(-0x1001));
        Assert.Equal(0UL, image.Shift(-0x1000).MinAddress);
    }

    [Fact]
    public void Crop_And_SplitIntoRanges_HandleHolesAndBoundaries()
    {
        var image = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x10, [1, 2, 3]),
            new FirmwareSegment(0x20, [4, 5])
        ], 0x11);

        var cropped = image.Crop(0x11, 0x22);
        Assert.Equal(2, cropped.SegmentCount);
        Assert.Equal(0x11UL, cropped.MinAddress);
        Assert.Equal(0x22UL, cropped.EndAddress);
        Assert.Equal(new byte[] { 2, 3 }, cropped.Segments[0].Data);
        Assert.Equal(new byte[] { 4, 5 }, cropped.Segments[1].Data);
        Assert.Equal(0x11UL, cropped.EntryPoint);
        Assert.Equal(4UL, cropped.DataBytes);
        Assert.Equal(17UL, cropped.SpanBytes);

        Assert.True(image.Crop(0x40, 0x50).IsEmpty);
        Assert.Throws<ArgumentException>(() => image.Crop(0x20, 0x20));
        Assert.Throws<ArgumentException>(() => image.Crop(0x21, 0x20));

        var parts = FirmwareOperations.SplitIntoRanges(image,
        [
            new FirmwareRange(0x10, 0x12),
            new FirmwareRange(0x30, 0x40),
            new FirmwareRange(0x1F, 0x21)
        ]);
        Assert.Equal(3, parts.Count);
        Assert.Equal(new byte[] { 1, 2 }, parts[0].ToDenseBytes());
        Assert.Equal(0x10UL, parts[0].MinAddress);
        Assert.True(parts[1].IsEmpty);
        Assert.Equal(0x20UL, parts[2].MinAddress);
        Assert.Equal(new byte[] { 4 }, parts[2].ToDenseBytes());
        Assert.Throws<ArgumentException>(() => FirmwareOperations.SplitIntoRanges(image, [new FirmwareRange(5, 5)]));
    }

    [Fact]
    public void FillHoles_And_PadToLength_And_PadToEndAddress()
    {
        var image = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x10, [1, 2]),
            new FirmwareSegment(0x14, [3])
        ]);

        var filled = image.FillHoles(0xAA);
        Assert.Single(filled.Segments);
        Assert.Equal(0x10UL, filled.MinAddress);
        Assert.Equal(new byte[] { 1, 2, 0xAA, 0xAA, 3 }, filled.ToDenseBytes());
        Assert.Equal(0UL, filled.HoleBytes);
        Assert.Same(filled, filled.FillHoles(0x00));

        var padded = image.PadToLength(8, 0xEE);
        Assert.Single(padded.Segments);
        Assert.Equal(0x10UL, padded.MinAddress);
        Assert.Equal(new byte[] { 1, 2, 0xEE, 0xEE, 3, 0xEE, 0xEE, 0xEE }, padded.ToDenseBytes());

        var paddedEnd = image.PadToEndAddress(0x18, 0xEE);
        Assert.Equal(padded.ToDenseBytes(), paddedEnd.ToDenseBytes());
        Assert.Equal(0x18UL, paddedEnd.EndAddress);

        Assert.Throws<ArgumentException>(() => image.PadToLength(4, 0x00));
        Assert.Throws<ArgumentException>(() => image.PadToLength(0, 0x00));
        Assert.Throws<ArgumentException>(() => image.PadToEndAddress(0x10, 0x00));
        Assert.Throws<InvalidOperationException>(() => FirmwareImage.Empty.PadToLength(4, 0x00));
        Assert.Throws<InvalidOperationException>(() => FirmwareImage.Empty.PadToEndAddress(0x100, 0x00));
    }

    [Fact]
    public void DenseOperations_RejectHugeSparseSpan()
    {
        var far = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x0, [0x01]),
            new FirmwareSegment(0x4000_0000, [0x02])
        ]);

        Assert.Throws<InvalidOperationException>(() => far.FillHoles(0x00));
        Assert.Throws<InvalidOperationException>(() => far.ToDenseBytes());
        Assert.Throws<InvalidOperationException>(() => far.PadToLength(0x4000_0001UL, 0x00));
        // 仍可按小范围读取
        Assert.Equal(new byte[] { 0x02 }, far.ToDenseBytes(0x4000_0000, 1));
    }

    [Fact]
    public void GetStatistics_ReportsCountsAndRanges()
    {
        var image = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x100, [1, 2, 3]),
            new FirmwareSegment(0x110, [4])
        ], 0x100);

        var stats = FirmwareOperations.GetStatistics(image);
        Assert.Equal(2, stats.SegmentCount);
        Assert.Equal(0x100UL, stats.MinAddress);
        Assert.Equal(0x111UL, stats.EndAddress);
        Assert.Equal(4UL, stats.DataBytes);
        Assert.Equal(0x11UL, stats.SpanBytes);
        Assert.Equal(13UL, stats.HoleBytes);
        Assert.Equal(3, stats.LongestSegment);
        Assert.Equal(0x100UL, stats.EntryPoint);
    }

    // ---------- 差异比较 ----------

    [Fact]
    public void Diff_IdenticalImages_ReportsNoDifference()
    {
        var a = FirmwareImage.FromBytes([1, 2, 3, 4], 0x1000);
        var b = FirmwareImage.FromBytes([1, 2, 3, 4], 0x1000);

        var result = FirmwareDiff.Compare(a, b);

        Assert.True(result.Identical);
        Assert.Equal(0, result.TotalDifferentBytes);
        Assert.Null(result.FirstDifferenceAddress);
        Assert.Empty(result.Ranges);
        Assert.Equal(0, result.TotalRangeCount);
        Assert.Empty(result.Rows);
        Assert.False(result.RangesTruncated);
        Assert.False(result.RowsTruncated);
    }

    [Fact]
    public void Diff_SameBase_ReportsCountsRangesFirstAddressAndRows()
    {
        var left = FirmwareImage.FromBytes([0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77], 0x1000);
        var right = FirmwareImage.FromBytes([0x00, 0xA1, 0xA2, 0x33, 0x44, 0xB5, 0x66, 0x77], 0x1000);

        var result = FirmwareDiff.Compare(left, right, new FirmwareDiffOptions { BytesPerRow = 8 });

        Assert.False(result.Identical);
        Assert.Equal(3, result.TotalDifferentBytes);
        Assert.Equal(0x1001UL, result.FirstDifferenceAddress);
        Assert.Equal(2, result.TotalRangeCount);
        Assert.False(result.RangesTruncated);
        Assert.Collection(result.Ranges,
            r => { Assert.Equal(0x1001UL, r.Address); Assert.Equal(2L, r.Length); Assert.Equal(0x1003UL, r.EndAddress); },
            r => { Assert.Equal(0x1005UL, r.Address); Assert.Equal(1L, r.Length); });

        var row = Assert.Single(result.Rows);
        Assert.Equal(0x1000UL, row.Address);
        Assert.Equal(new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77 }, row.Left);
        Assert.Equal(new byte[] { 0x00, 0xA1, 0xA2, 0x33, 0x44, 0xB5, 0x66, 0x77 }, row.Right);
    }

    [Fact]
    public void Diff_DifferentBases_ComparesByAbsoluteAddress()
    {
        var left = FirmwareImage.FromBytes([0x10, 0x20, 0x30, 0x40], 0x1000);
        var right = FirmwareImage.FromBytes([0x20, 0x30, 0x40, 0x50], 0x1001);

        var result = FirmwareDiff.Compare(left, right);

        Assert.Equal(2, result.TotalDifferentBytes);
        Assert.Equal(0x1000UL, result.FirstDifferenceAddress);
        Assert.Equal(2, result.TotalRangeCount);
        Assert.Collection(result.Ranges,
            r => { Assert.Equal(0x1000UL, r.Address); Assert.Equal(1L, r.Length); },
            r => { Assert.Equal(0x1004UL, r.Address); Assert.Equal(1L, r.Length); });
    }

    [Fact]
    public void Diff_HoleFill_ControlsComparisonAgainstMissingData()
    {
        var data = FirmwareImage.FromBytes([0x00, 0x00], 0x2000);
        var empty = FirmwareImage.Empty;

        Assert.True(FirmwareDiff.Compare(data, empty, new FirmwareDiffOptions { HoleFill = 0x00 }).Identical);

        var result = FirmwareDiff.Compare(data, empty, new FirmwareDiffOptions { HoleFill = 0x01 });
        Assert.Equal(2, result.TotalDifferentBytes);
        Assert.Equal(0x2000UL, result.FirstDifferenceAddress);
        Assert.Single(result.Ranges);
    }

    [Fact]
    public void Diff_RespectsRangeAndRowLimits()
    {
        var left = new byte[64];
        for (var i = 0; i < left.Length; i += 2) left[i] = 0x55;
        var a = FirmwareImage.FromBytes(left, 0x3000);
        var b = FirmwareImage.FromBytes(new byte[64], 0x3000);

        var result = FirmwareDiff.Compare(a, b, new FirmwareDiffOptions
        {
            MaxRanges = 4,
            MaxRows = 2,
            BytesPerRow = 8
        });

        Assert.Equal(32, result.TotalDifferentBytes);
        Assert.Equal(0x3000UL, result.FirstDifferenceAddress);
        Assert.Equal(32, result.TotalRangeCount);
        Assert.Equal(4, result.Ranges.Count);
        Assert.True(result.RangesTruncated);
        Assert.Equal(2, result.Rows.Count);
        Assert.True(result.RowsTruncated);
        Assert.Equal(0x3000UL, result.Rows[0].Address);
        Assert.Equal(0x3008UL, result.Rows[1].Address);
        Assert.All(result.Ranges, r => Assert.Equal(1L, r.Length));
    }

    [Fact]
    public void Diff_HandlesDifferentSegmentLayoutsAndAdjacentBoundaries()
    {
        var a = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x100, [1, 2]),
            new FirmwareSegment(0x102, [3, 4])
        ]); // 规范化后为连续段
        var b = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x100, [1, 2, 3]),
            new FirmwareSegment(0x103, [4])
        ]); // 规范化后数据相同

        Assert.True(FirmwareDiff.Compare(a, b).Identical);

        var c = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x100, [1, 2]),
            new FirmwareSegment(0x104, [9])
        ]);
        var result = FirmwareDiff.Compare(a, c);
        // 0x102: a=3 c=0; 0x103: a=4 c=0; 0x104: a=0 c=9
        Assert.Equal(3, result.TotalDifferentBytes);
        Assert.Single(result.Ranges);
        Assert.Equal(0x102UL, result.Ranges[0].Address);
        Assert.Equal(3L, result.Ranges[0].Length);
        Assert.Equal(0x102UL, result.FirstDifferenceAddress);
    }

    [Fact]
    public void Diff_TopOfAddressSpace_DoesNotOverflow()
    {
        var top = 0xFFFFFFFFFFFFFFF0UL;
        var a = FirmwareImage.FromBytes([0x11], top);
        var b = FirmwareImage.FromBytes([0x22], top);
        var result = FirmwareDiff.Compare(a, b, new FirmwareDiffOptions { BytesPerRow = 16 });
        Assert.Equal(1, result.TotalDifferentBytes);
        Assert.Equal(top, result.FirstDifferenceAddress);
        var row = Assert.Single(result.Rows);
        Assert.Equal(top, row.Address);
        Assert.Equal(16, row.Left.Length);
        Assert.Equal(16, row.Right.Length);
        Assert.Equal(0x11, row.Left[0]);
        Assert.Equal(0x22, row.Right[0]);

        var dense = a.ToDenseBytes(top, 16, 0xFF);
        Assert.Equal(0x11, dense[0]);
        Assert.All(dense[1..], v => Assert.Equal(0xFF, v));
    }

    // ---------- 校验/摘要 ----------

    [Fact]
    public void Digest_MatchesKnownVectors()
    {
        Assert.Equal(0xCBF43926u, FirmwareDigest.ComputeCrc32(Encoding.ASCII.GetBytes("123456789")));
        Assert.Equal(0u, FirmwareDigest.ComputeCrc32(ReadOnlySpan<byte>.Empty));
        Assert.Equal("0xCBF43926", FirmwareDigest.FormatCrc32(0xCBF43926u));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            FirmwareDigest.ComputeSha256("abc"u8.ToArray()));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            FirmwareDigest.ComputeSha256(FirmwareImage.Empty));
        Assert.Equal(0u, FirmwareDigest.ComputeCrc32(FirmwareImage.Empty));
    }

    [Fact]
    public void Digest_OnSparseImage_ExpandsWithHoleFill()
    {
        var image = FirmwareImage.FromSegments(
        [
            new FirmwareSegment(0x0, [1, 2]),
            new FirmwareSegment(0x4, [3])
        ]);

        var denseZero = new byte[] { 1, 2, 0, 0, 3 };
        Assert.Equal(FirmwareDigest.ComputeSha256(denseZero), FirmwareDigest.ComputeSha256(image));
        Assert.Equal(FirmwareDigest.ComputeCrc32(denseZero), FirmwareDigest.ComputeCrc32(image));

        var denseFill = new byte[] { 1, 2, 0xFF, 0xFF, 3 };
        Assert.Equal(FirmwareDigest.ComputeSha256(denseFill), FirmwareDigest.ComputeSha256(image, 0xFF));
        Assert.Equal(FirmwareDigest.ComputeCrc32(denseFill), FirmwareDigest.ComputeCrc32(image, 0xFF));
        Assert.NotEqual(FirmwareDigest.ComputeSha256(image), FirmwareDigest.ComputeSha256(image, 0xFF));
    }
}
