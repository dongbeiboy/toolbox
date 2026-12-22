using System.Text;
using TOfont.Core.Svd;
using Xunit;

namespace TOfont.Tests;

public class SvdParserTests
{
    internal const string SampleSvd = """
        <?xml version="1.0" encoding="utf-8"?>
        <device xmlns="http://www.keil.com/pack/Schema/CMSIS-SVD/1.3" schemaVersion="1.3">
          <!-- 示例设备：带命名空间与注释 -->
          <name>STUB32</name>
          <description>Test device</description>
          <addressUnitBits>8</addressUnitBits>
          <width>32</width>
          <peripherals>
            <peripheral>
              <name>TIM0</name>
              <description>Advanced timer</description>
              <baseAddress>0x40000000</baseAddress>
              <access>read-write</access>
              <interrupt><name>TIM0_IRQ</name><value>10</value></interrupt>
              <registers>
                <register>
                  <name>CR</name>
                  <description>Control register</description>
                  <addressOffset>0x00</addressOffset>
                  <size>32</size>
                  <access>read-write</access>
                  <resetValue>0x00000001</resetValue>
                  <fields>
                    <field>
                      <name>EN</name>
                      <description>Enable timer</description>
                      <bitOffset>0</bitOffset>
                      <bitWidth>1</bitWidth>
                      <access>read-write</access>
                      <enumeratedValues>
                        <enumeratedValue>
                          <name>Disabled</name>
                          <description>Timer off</description>
                          <value>0</value>
                        </enumeratedValue>
                        <enumeratedValue>
                          <name>Enabled</name>
                          <description>Timer on</description>
                          <value>0x1</value>
                        </enumeratedValue>
                      </enumeratedValues>
                    </field>
                    <field>
                      <name>MODE</name>
                      <description>Operating mode</description>
                      <lsb>1</lsb>
                      <msb>2</msb>
                      <enumeratedValues>
                        <enumeratedValue><name>ONE_SHOT</name><value>#01</value></enumeratedValue>
                        <enumeratedValue>
                          <name>PERIODIC</name>
                          <description>Auto reload</description>
                          <value>0b10</value>
                        </enumeratedValue>
                        <enumeratedValue><name>RESERVED</name><isDefault>true</isDefault></enumeratedValue>
                      </enumeratedValues>
                    </field>
                    <field>
                      <name>PRE</name>
                      <description><![CDATA[Prescaler <divider>]]></description>
                      <bitRange>[7:4]</bitRange>
                    </field>
                  </fields>
                </register>
                <register>
                  <name>SR</name>
                  <addressOffset>0x04</addressOffset>
                  <resetValue>0x000000x1</resetValue>
                  <fields>
                    <field>
                      <name>IF</name>
                      <bitOffset>0</bitOffset>
                      <bitWidth>1</bitWidth>
                    </field>
                  </fields>
                </register>
                <register derivedFrom="CR">
                  <name>CR2</name>
                  <addressOffset>0x08</addressOffset>
                </register>
                <register>
                  <name>CR3</name>
                  <addressOffset>0x0C</addressOffset>
                  <size>16</size>
                  <resetValue>0x1234</resetValue>
                </register>
              </registers>
            </peripheral>
            <peripheral derivedFrom="TIM0">
              <name>TIM1</name>
              <baseAddress>0x40001000</baseAddress>
            </peripheral>
            <peripheral>
              <name>UART0</name>
              <baseAddress>0x40010000</baseAddress>
              <registers>
                <register>
                  <name>DATA</name>
                  <description>Data register</description>
                  <addressOffset>0x10</addressOffset>
                  <size>8</size>
                  <access>write-only</access>
                  <resetValue>0</resetValue>
                  <fields>
                    <field>
                      <name>TX</name>
                      <description>Transmit byte</description>
                      <bitOffset>0</bitOffset>
                      <bitWidth>8</bitWidth>
                    </field>
                  </fields>
                </register>
              </registers>
            </peripheral>
          </peripherals>
        </device>
        """;

    internal const string Reg64Svd = """
        <device>
          <name>WIDE64</name>
          <width>64</width>
          <peripherals>
            <peripheral>
              <name>TIM0</name>
              <baseAddress>0x50000000</baseAddress>
              <registers>
                <register>
                  <name>REG64</name>
                  <addressOffset>0x20</addressOffset>
                  <size>64</size>
                  <resetValue>0xFFFFFFFFFFFFFFFF</resetValue>
                  <fields>
                    <field>
                      <name>FULL</name>
                      <bitOffset>0</bitOffset>
                      <bitWidth>64</bitWidth>
                    </field>
                    <field>
                      <name>HI</name>
                      <lsb>56</lsb>
                      <msb>63</msb>
                      <enumeratedValues>
                        <enumeratedValue><name>ALL_ONES</name><value>0xFF</value></enumeratedValue>
                      </enumeratedValues>
                    </field>
                  </fields>
                </register>
              </registers>
            </peripheral>
          </peripherals>
        </device>
        """;

    [Fact]
    public void Parse_Sample_ReadsDevicePeripheralRegisterFieldAndEnums()
    {
        var device = SvdParser.Parse(SampleSvd);

        Assert.Equal("STUB32", device.Name);
        Assert.Equal("Test device", device.Description);
        Assert.Equal(8, device.AddressUnitBits);
        Assert.Equal(32, device.Width);
        Assert.Equal(3, device.Peripherals.Count);

        var tim0 = device.Peripherals[0];
        Assert.Equal("TIM0", tim0.Name);
        Assert.Equal("Advanced timer", tim0.Description);
        Assert.Equal(0x40000000UL, tim0.BaseAddress);
        Assert.Equal("read-write", tim0.Access);
        Assert.Equal(4, tim0.Registers.Count);

        var cr = tim0.Registers[0];
        Assert.Equal("CR", cr.Name);
        Assert.Equal("Control register", cr.Description);
        Assert.Equal(0x40000000UL, cr.AbsoluteAddress);
    }

    [Fact]
    public void Parse_Sample_FieldDetailsAndAbsoluteAddress()
    {
        var device = SvdParser.Parse(SampleSvd);
        var tim0 = device.Peripherals[0];
        var cr = tim0.Registers[0];

        Assert.Equal(0x40000000UL, cr.AbsoluteAddress);
        Assert.Equal(32, cr.Size);
        Assert.Equal("read-write", cr.Access);
        Assert.Equal(0x1UL, cr.ResetValue);
        Assert.Equal(3, cr.Fields.Count);

        var en = cr.Fields[0];
        Assert.Equal("EN", en.Name);
        Assert.Equal(0, en.BitOffset);
        Assert.Equal(1, en.BitWidth);
        Assert.Equal(0x1UL, en.Mask);
        Assert.Equal(2, en.EnumeratedValues.Count);
        Assert.Equal("Disabled", en.EnumeratedValues[0].Name);
        Assert.Equal("Timer off", en.EnumeratedValues[0].Description);
        Assert.Equal(0UL, en.EnumeratedValues[0].Value);
        Assert.Equal("Enabled", en.EnumeratedValues[1].Name);
        Assert.Equal(1UL, en.EnumeratedValues[1].Value);

        // lsb/msb 与 # 二进制、0b 二进制
        var mode = cr.Fields[1];
        Assert.Equal("MODE", mode.Name);
        Assert.Equal(1, mode.BitOffset);
        Assert.Equal(2, mode.BitWidth);
        Assert.Equal(0x6UL, mode.Mask);
        Assert.Equal("2..1", mode.BitRangeText);
        Assert.Equal("ONE_SHOT", mode.EnumeratedValues[0].Name);
        Assert.Equal(1UL, mode.EnumeratedValues[0].Value);
        Assert.Equal("PERIODIC", mode.EnumeratedValues[1].Name);
        Assert.Equal(2UL, mode.EnumeratedValues[1].Value);
        Assert.Equal("Auto reload", mode.EnumeratedValues[1].Description);
        Assert.True(mode.EnumeratedValues[2].IsDefault);
        Assert.Equal("RESERVED", mode.EnumeratedValues[2].Name);

        // bitRange [msb:lsb] 与 CDATA 描述
        var pre = cr.Fields[2];
        Assert.Equal("PRE", pre.Name);
        Assert.Equal(4, pre.BitOffset);
        Assert.Equal(4, pre.BitWidth);
        Assert.Equal(0xF0UL, pre.Mask);
        Assert.Equal("Prescaler <divider>", pre.Description);
        Assert.Equal("read-write", pre.Access); // 字段缺省 access 继承寄存器

        // 字段缺省 access 继承寄存器 write-only
        var tx = device.Peripherals[2].Registers[0].Fields[0];
        Assert.Equal("write-only", tx.Access);
        // 外设缺省 description 允许为空
        Assert.Null(device.Peripherals[2].Description);
    }

    [Fact]
    public void Parse_Sample_ResetValueWithDontCareBitsAndWidths()
    {
        var device = SvdParser.Parse(SampleSvd);
        var tim0 = device.Peripherals[0];

        var sr = tim0.Registers[1];
        Assert.Equal(0x40000004UL, sr.AbsoluteAddress);
        Assert.Equal(0x1UL, sr.ResetValue);
        Assert.Equal(0xFFFFFF0FUL, sr.ResetMask);
        Assert.Equal(32, sr.Size); // 缺省 size 按 32
        Assert.Equal("read-write", sr.Access); // 缺省 access 继承外设

        var cr3 = tim0.Registers[3];
        Assert.Equal(16, cr3.Size);
        Assert.Equal(0x1234UL, cr3.ResetValue);
        Assert.Equal(0xFFFFUL, cr3.ResetMask);
        Assert.Equal(0x4000000CUL, cr3.AbsoluteAddress);

        var uartData = device.Peripherals[2].Registers[0];
        Assert.Equal(8, uartData.Size);
        Assert.Equal(0xFFUL, uartData.ResetMask);
        Assert.Equal(0x40010010UL, uartData.AbsoluteAddress);
    }

    [Fact]
    public void Parse_RejectsEnumValueOutsideFieldWidthAndFieldOutsideRegisterWidth()
    {
        const string overflowEnum = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress>
            <registers><register><name>R</name><addressOffset>0</addressOffset>
            <fields><field><name>F</name><bitOffset>4</bitOffset><bitWidth>4</bitWidth>
            <enumeratedValues><enumeratedValue><name>E</name><value>0x20</value></enumeratedValue></enumeratedValues>
            </field></fields></register></registers></peripheral></peripherals></device>
            """;
        var ex = Assert.Throws<SvdParseException>(() => SvdParser.Parse(overflowEnum));
        Assert.Contains("超出字段位宽", ex.Message);

        const string fieldTooWide = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress>
            <registers><register><name>R</name><addressOffset>0</addressOffset><size>8</size>
            <fields><field><name>F</name><bitOffset>8</bitOffset><bitWidth>1</bitWidth></field></fields>
            </register></registers></peripheral></peripherals></device>
            """;
        var ex2 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(fieldTooWide));
        Assert.Contains("超出寄存器位宽", ex2.Message);
    }

    [Fact]
    public void Parse_DerivedFrom_InheritsPeripheralAndRegister()
    {
        var device = SvdParser.Parse(SampleSvd);
        var tim0 = device.Peripherals[0];
        var tim1 = device.Peripherals[1];

        // 派生外设：自身 baseAddress；继承 description/access/registers
        Assert.Equal(0x40001000UL, tim1.BaseAddress);
        Assert.Equal("Advanced timer", tim1.Description);
        Assert.Equal("read-write", tim1.Access);
        Assert.Equal(4, tim1.Registers.Count);
        Assert.Equal(0x40001000UL, tim1.Registers[0].AbsoluteAddress);
        Assert.Equal(0x4000100CUL, tim1.Registers[3].AbsoluteAddress);
        // 克隆寄存器不能与原外设共享引用
        Assert.NotSame(tim0.Registers[0], tim1.Registers[0]);
        Assert.NotSame(tim0.Registers[0].Fields[0], tim1.Registers[0].Fields[0]);

        // 派生寄存器：覆盖 name/addressOffset，继承描述/size/access/resetValue/字段
        var cr2 = tim0.Registers[2];
        Assert.Equal("CR2", cr2.Name);
        Assert.Equal(0x08UL, cr2.AddressOffset);
        Assert.Equal(0x40000008UL, cr2.AbsoluteAddress);
        Assert.Equal("Control register", cr2.Description);
        Assert.Equal(32, cr2.Size);
        Assert.Equal("read-write", cr2.Access);
        Assert.Equal(0x1UL, cr2.ResetValue);
        Assert.Equal(3, cr2.Fields.Count);
        Assert.Equal("EN", cr2.Fields[0].Name);
        Assert.NotSame(tim0.Registers[0].Fields[0], cr2.Fields[0]);
    }

    [Fact]
    public void Parse_MissingOptionalFields_AreTolerated()
    {
        const string xml = """
            <device>
              <peripherals>
                <peripheral>
                  <name>MIN</name>
                  <baseAddress>#10000000000000000000000000000000</baseAddress>
                  <registers>
                    <register>
                      <name>R0</name>
                      <addressOffset>0</addressOffset>
                      <fields>
                        <field>
                          <name>F</name>
                        </field>
                      </fields>
                    </register>
                  </registers>
                </peripheral>
              </peripherals>
            </device>
            """;

        var device = SvdParser.Parse(xml);
        Assert.Equal("", device.Name);
        Assert.Equal(32, device.Width);
        var p = Assert.Single(device.Peripherals);
        Assert.Equal(0x80000000UL, p.BaseAddress);
        Assert.Null(p.Description);
        Assert.Null(p.Access);
        var r = Assert.Single(p.Registers);
        Assert.Equal(32, r.Size);
        Assert.Null(r.Access);
        Assert.Null(r.ResetValue);
        var f = Assert.Single(r.Fields);
        Assert.Equal(0, f.BitOffset);
        Assert.Equal(1, f.BitWidth);
        Assert.Equal(0x1UL, f.Mask);
        Assert.Equal(0x80000000UL, r.AbsoluteAddress);
    }

    [Fact]
    public void Parse_MalformedXml_ThrowsClearError()
    {
        var ex = Assert.Throws<SvdParseException>(() => SvdParser.Parse("<device><name>X</name>"));
        Assert.Contains("XML 格式错误", ex.Message);
        Assert.Contains("行", ex.Message);
    }

    [Fact]
    public void Parse_WrongRootOrEmpty_ThrowsClearError()
    {
        var ex1 = Assert.Throws<SvdParseException>(() => SvdParser.Parse("<foo><name>x</name></foo>"));
        Assert.Contains("device", ex1.Message);

        var ex2 = Assert.Throws<SvdParseException>(() => SvdParser.Parse("   "));
        Assert.Contains("为空", ex2.Message);

        var ex3 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(""));
        Assert.Contains("为空", ex3.Message);
    }

    [Fact]
    public void Parse_IllegalNumbers_ReportFieldAndValue()
    {
        const string badAddr = """
            <device><peripherals><peripheral><name>P</name>
            <baseAddress>0xZZ</baseAddress></peripheral></peripherals></device>
            """;
        var ex = Assert.Throws<SvdParseException>(() => SvdParser.Parse(badAddr));
        Assert.Contains("baseAddress", ex.Message);
        Assert.Contains("0xZZ", ex.Message);
        Assert.Contains("P", ex.Message);

        const string badWidth = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress>
            <registers><register><name>R</name><addressOffset>0x0</addressOffset>
            <fields><field><name>F</name><bitOffset>0</bitOffset><bitWidth>abc</bitWidth></field></fields>
            </register></registers></peripheral></peripherals></device>
            """;
        var ex2 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(badWidth));
        Assert.Contains("bitWidth", ex2.Message);
        Assert.Contains("abc", ex2.Message);

        const string overflowEnum = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress>
            <registers><register><name>R</name><addressOffset>0</addressOffset>
            <fields><field><name>F</name><bitOffset>0</bitOffset><bitWidth>1</bitWidth>
            <enumeratedValues><enumeratedValue><name>E</name><value>2</value></enumeratedValue></enumeratedValues>
            </field></fields></register></registers></peripheral></peripherals></device>
            """;
        var ex3 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(overflowEnum));
        Assert.Contains("枚举值", ex3.Message);
        Assert.Contains("超出字段位宽", ex3.Message);

        const string badMsb = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress>
            <registers><register><name>R</name><addressOffset>0</addressOffset>
            <fields><field><name>F</name><lsb>5</lsb><msb>2</msb></field></fields>
            </register></registers></peripheral></peripherals></device>
            """;
        var ex4 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(badMsb));
        Assert.Contains("msb", ex4.Message);
        Assert.Contains("lsb", ex4.Message);
    }

    [Fact]
    public void Parse_UnresolvedAndCyclicDerivedFrom_ThrowClearError()
    {
        const string missingBase = """
            <device><peripherals>
              <peripheral derivedFrom="NOPE"><name>P1</name><baseAddress>0</baseAddress></peripheral>
            </peripherals></device>
            """;
        var ex = Assert.Throws<SvdParseException>(() => SvdParser.Parse(missingBase));
        Assert.Contains("derivedFrom", ex.Message);
        Assert.Contains("NOPE", ex.Message);

        const string peripheralCycle = """
            <device><peripherals>
              <peripheral derivedFrom="B"><name>A</name><baseAddress>0</baseAddress></peripheral>
              <peripheral derivedFrom="A"><name>B</name><baseAddress>4</baseAddress></peripheral>
            </peripherals></device>
            """;
        var ex2 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(peripheralCycle));
        Assert.Contains("循环引用", ex2.Message);

        const string registerCycle = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress><registers>
              <register derivedFrom="R2"><name>R1</name><addressOffset>0</addressOffset></register>
              <register derivedFrom="R1"><name>R2</name><addressOffset>4</addressOffset></register>
            </registers></peripheral></peripherals></device>
            """;
        var ex3 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(registerCycle));
        Assert.Contains("循环引用", ex3.Message);

        const string missingReg = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0</baseAddress><registers>
              <register derivedFrom="NOPE"><name>R1</name><addressOffset>0</addressOffset></register>
            </registers></peripheral></peripherals></device>
            """;
        var ex4 = Assert.Throws<SvdParseException>(() => SvdParser.Parse(missingReg));
        Assert.Contains("derivedFrom", ex4.Message);
        Assert.Contains("NOPE", ex4.Message);
    }

    [Fact]
    public void Parse_DerivedPeripheral_InheritsBaseAddressWhenNotOverridden()
    {
        const string xml = """
            <device><peripherals>
              <peripheral><name>BASE</name><baseAddress>0x40000000</baseAddress><registers>
                <register><name>R</name><addressOffset>0x10</addressOffset></register>
              </registers></peripheral>
              <peripheral derivedFrom="BASE"><name>COPY</name></peripheral>
            </peripherals></device>
            """;
        var device = SvdParser.Parse(xml);
        var copy = device.Peripherals[1];
        Assert.Equal(0x40000000UL, copy.BaseAddress);
        Assert.Equal(0x40000010UL, Assert.Single(copy.Registers).AbsoluteAddress);
    }

    [Fact]
    public void Parse_LargeDevice_PerformanceFriendlyAndCancellable()
    {
        var sb = new StringBuilder();
        sb.Append("<device><name>BIG</name><peripherals>");
        for (var p = 0; p < 200; p++)
        {
            sb.Append($"<peripheral><name>P{p}</name><baseAddress>0x{p * 0x1000:X8}</baseAddress><registers>");
            for (var r = 0; r < 4; r++)
            {
                sb.Append($"<register><name>R{r}</name><addressOffset>0x{r * 4:X}</addressOffset><fields>");
                for (var f = 0; f < 4; f++)
                    sb.Append($"<field><name>F{f}</name><bitOffset>{f * 8}</bitOffset><bitWidth>8</bitWidth></field>");
                sb.Append("</fields></register>");
            }
            sb.Append("</registers></peripheral>");
        }
        sb.Append("</peripherals></device>");

        var device = SvdParser.Parse(sb.ToString());
        Assert.Equal(200, device.Peripherals.Count);
        Assert.Equal(800, device.Peripherals.Sum(p => p.Registers.Count));
        Assert.Equal(3200, device.Peripherals.Sum(p => p.Registers.Sum(r => r.Fields.Count)));
        Assert.Equal(199 * 0x1000UL + 0x0CUL, device.Peripherals[199].Registers[3].AbsoluteAddress);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => SvdParser.Parse(sb.ToString(), cts.Token));
    }
}

public class SvdSearchTests
{
    private static readonly SvdDevice Device = SvdParser.Parse(SvdParserTests.SampleSvd);

    [Fact]
    public void Search_IsCaseInsensitiveAcrossNameDescriptionAndAddress()
    {
        // 外设描述 "Advanced timer" → TIM0 与继承描述的 TIM1；位域 EN 描述 "Enable timer"
        var res = SvdSearch.Search(Device, "TIMER");
        Assert.Contains(res.Items, i => i.Kind == SvdSearchKind.Peripheral && i.Name == "TIM0");
        Assert.Contains(res.Items, i => i.Kind == SvdSearchKind.Peripheral && i.Name == "TIM1");
        Assert.Contains(res.Items, i => i.Kind == SvdSearchKind.Field && i.Name == "EN");

        // 名称匹配，不区分大小写
        var regRes = SvdSearch.Search(Device, "cr2");
        Assert.Contains(regRes.Items, i => i.Kind == SvdSearchKind.Register && i.Name == "CR2" && i.Address == 0x40000008UL);
        // 注册表名称匹配；继承的描述同样可搜到派生寄存器
        var descRes = SvdSearch.Search(Device, "control register");
        Assert.Contains(descRes.Items, i => i.Kind == SvdSearchKind.Register && i.Name == "CR");
        Assert.Contains(descRes.Items, i => i.Kind == SvdSearchKind.Register && i.Name == "CR2");

        // 位域描述匹配
        var fieldRes = SvdSearch.Search(Device, "ENABLE TIMER");
        Assert.Contains(fieldRes.Items, i => i.Kind == SvdSearchKind.Field && i.Name == "EN");
    }

    [Fact]
    public void Search_MatchesAddressOfPeripheralRegisterAndField()
    {
        var res = SvdSearch.Search(Device, "0x40001008");
        Assert.True(res.TotalCount >= 4);
        Assert.Contains(res.Items, i => i.Kind == SvdSearchKind.Register && i.Name == "CR2" && i.Peripheral.Name == "TIM1");
        Assert.Contains(res.Items, i => i.Kind == SvdSearchKind.Field && i.Name == "EN" && i.Peripheral.Name == "TIM1");
        Assert.Contains(res.Items, i => i.Kind == SvdSearchKind.Field && i.Name == "PRE" && i.Peripheral.Name == "TIM1");

        var baseRes = SvdSearch.Search(Device, "40010000");
        Assert.Contains(baseRes.Items, i => i.Kind == SvdSearchKind.Peripheral && i.Name == "UART0");

        // 过短的十六进制片段不应误命中地址（0x40000000 含 "000"）
        var shortText = SvdSearch.Search(Device, "000");
        Assert.Equal(0, shortText.TotalCount);
    }

    [Fact]
    public void Search_LimitTruncatesItemsButKeepsTotalCount()
    {
        var all = SvdSearch.Search(Device, "0x4000");
        Assert.True(all.TotalCount > 2);

        var limited = SvdSearch.Search(Device, "0x4000", limit: 2);
        Assert.Equal(2, limited.Items.Count);
        Assert.Equal(all.TotalCount, limited.TotalCount);
        Assert.True(limited.IsTruncated);
        Assert.Equal(2, limited.Limit);

        var unlimited = SvdSearch.Search(Device, "0x4000", limit: 10000);
        Assert.False(unlimited.IsTruncated);
        Assert.Equal(all.TotalCount, unlimited.Items.Count);
    }

    [Fact]
    public void Search_EmptyQueryOrNullDevice_ReturnsEmpty()
    {
        var empty = SvdSearch.Search(Device, "   ");
        Assert.Equal(0, empty.TotalCount);
        Assert.Empty(empty.Items);
        Assert.False(empty.IsTruncated);

        var nullDevice = SvdSearch.Search(null, "TIM0");
        Assert.Equal(0, nullDevice.TotalCount);
        Assert.Empty(nullDevice.Items);
    }
}

public class SvdValueDecoderTests
{
    private static readonly SvdDevice Device = SvdParser.Parse(SvdParserTests.SampleSvd);
    private static readonly SvdDevice Wide = SvdParser.Parse(SvdParserTests.Reg64Svd);

    [Fact]
    public void Decode_HexAndDecInput_SplitsFieldsWithEnums()
    {
        var cr = Device.Peripherals[0].Registers[0];

        // 0x7 = 0111b: EN=1, MODE=3(默认枚举 RESERVED), PRE=0
        var r1 = SvdValueDecoder.TryDecode(cr, "0x7", out var err1);
        Assert.NotNull(r1);
        Assert.Equal("", err1);
        Assert.Equal(0x7UL, r1!.Value);
        Assert.Equal(32, r1.Width);
        Assert.Equal(3, r1.Fields.Count);

        var en = r1.Fields[0];
        Assert.Equal(1UL, en.RawValue);
        Assert.Equal(0x1UL, en.Mask);
        Assert.Equal("1", en.Binary);
        Assert.Equal("Enabled", en.MatchedEnum?.Name);
        Assert.Equal("Timer on", en.MatchedEnum?.Description);
        Assert.False(en.MatchedByDefault);

        var mode = r1.Fields[1];
        Assert.Equal(3UL, mode.RawValue); // bits1..2 = 11
        Assert.Equal(0x6UL, mode.Mask);
        Assert.Equal("11", mode.Binary);
        Assert.Equal("RESERVED", mode.MatchedEnum?.Name);
        Assert.True(mode.MatchedByDefault);

        var pre = r1.Fields[2];
        Assert.Equal(0UL, pre.RawValue);
        Assert.Equal(0xF0UL, pre.Mask);
        Assert.Equal("0000", pre.Binary);
        Assert.Null(pre.MatchedEnum);

        // DEC 5 = 0101b: MODE=2 → PERIODIC，精确匹配而非默认
        var r2 = SvdValueDecoder.TryDecode(cr, "5", out _);
        Assert.NotNull(r2);
        Assert.Equal(1UL, r2!.Fields[0].RawValue);
        Assert.Equal(2UL, r2.Fields[1].RawValue);
        Assert.Equal("PERIODIC", r2.Fields[1].MatchedEnum?.Name);
        Assert.Equal("Auto reload", r2.Fields[1].MatchedEnum?.Description);
        Assert.False(r2.Fields[1].MatchedByDefault);

        // 0b 二进制与 # 前缀
        var r3 = SvdValueDecoder.TryDecode(cr, "0b101", out _);
        Assert.Equal(5UL, r3!.Value);
    }

    [Fact]
    public void Decode_8BitRegister_ValidatesRangeAndBinary()
    {
        var data = Device.Peripherals[2].Registers[0];

        var ok = SvdValueDecoder.TryDecode(data, "0x5A", out _);
        Assert.NotNull(ok);
        Assert.Equal(8, ok!.Width);
        Assert.Equal(0x5AUL, ok.Value);
        Assert.Equal("01011010", ok.Fields[0].Binary);
        Assert.Equal("01011010", ok.Binary);

        // 边界 0xFF OK，0x100 超范围
        Assert.NotNull(SvdValueDecoder.TryDecode(data, "0xFF", out _));
        Assert.Null(SvdValueDecoder.TryDecode(data, "0x100", out var err));
        Assert.Contains("8 位", err);
        Assert.Contains("超出", err);
        Assert.Null(SvdValueDecoder.TryDecode(data, "256", out var errDec));
        Assert.Contains("8 位", errDec);
    }

    [Fact]
    public void TryParseValue_InvalidInputs_ReturnUsefulErrors()
    {
        Assert.False(SvdValueDecoder.TryParseValue("", 32, out _, out var e1));
        Assert.Contains("请输入", e1);
        Assert.False(SvdValueDecoder.TryParseValue("0xZZ", 32, out _, out var e2));
        Assert.Contains("无法解析", e2);
        Assert.False(SvdValueDecoder.TryParseValue("-1", 32, out _, out var e3));
        Assert.Contains("无法解析", e3);
        Assert.False(SvdValueDecoder.TryParseValue("0x100000000", 32, out _, out var e4));
        Assert.Contains("32 位", e4);

        Assert.True(SvdValueDecoder.TryParseValue("0xFFFFFFFF", 32, out var max32, out _));
        Assert.Equal(uint.MaxValue, max32);
        Assert.True(SvdValueDecoder.TryParseValue("4294967295", 32, out var max32Dec, out _));
        Assert.Equal(max32, max32Dec);
        Assert.True(SvdValueDecoder.TryParseValue("0xFFFFFFFFFFFFFFFF", 64, out var max64, out _));
        Assert.Equal(ulong.MaxValue, max64);
        Assert.False(SvdValueDecoder.TryParseValue("0x10000000000000000", 64, out _, out var e5));
        Assert.Contains("64 位", e5);
    }

    [Fact]
    public void Decode_64BitRegister_UnsignedMasksAndFieldShift()
    {
        var reg = Wide.Peripherals[0].Registers[0];
        var result = SvdValueDecoder.TryDecode(reg, "0xFFFFFFFFFFFFFFFF", out var err);
        Assert.NotNull(result);
        Assert.Equal("", err);
        Assert.Equal(64, result!.Width);
        Assert.Equal(ulong.MaxValue, result.Value);
        Assert.Equal(new string('1', 64), result.Binary);

        var full = result.Fields[0];
        Assert.Equal(ulong.MaxValue, full.RawValue);
        Assert.Equal(ulong.MaxValue, full.Mask);
        Assert.Equal("ALL_ONES", result.Fields[1].MatchedEnum?.Name);
        Assert.Equal(0xFFUL, result.Fields[1].RawValue);
        Assert.Equal(0xFF00000000000000UL, result.Fields[1].Mask);

        var low = SvdValueDecoder.TryDecode(reg, "0x8000000000000005", out _);
        Assert.Equal(0xFF00000000000000UL, low!.Fields[1].Mask);
        Assert.Equal(0x80UL, low.Fields[1].RawValue);
        Assert.Equal(0x8000000000000005UL, low.Fields[0].RawValue);
        Assert.Null(low.Fields[1].MatchedEnum);

        Assert.Equal(ulong.MaxValue, SvdNumeric.MaskForWidth(64));
        Assert.Equal(0xFFUL, SvdNumeric.MaskForWidth(8));
        Assert.Equal(0UL, SvdNumeric.MaskForWidth(0));
        Assert.Equal(0xF000000000000000UL, SvdNumeric.FieldMask(60, 4));
        Assert.Equal(ulong.MaxValue, SvdNumeric.FieldMask(0, 64));
        Assert.Equal(0UL, SvdNumeric.FieldMask(4, 64));
        Assert.Equal("0x40000000", SvdNumeric.FormatAddress(0x40000000));
        Assert.Equal("0x200000000", SvdNumeric.FormatAddress(0x200000000));
    }
}

public class SvdCodeGeneratorTests
{
    private static readonly SvdDevice Device = SvdParser.Parse(SvdParserTests.SampleSvd);
    private static readonly SvdDevice Wide = SvdParser.Parse(SvdParserTests.Reg64Svd);

    [Fact]
    public void Generate_ResetValueMacros_ContainsCorrectValuePosMaskAndEnums()
    {
        var tim0 = Device.Peripherals[0];
        var cr = tim0.Registers[0];

        var code = SvdCodeGenerator.GenerateResetValueMacros(tim0, cr);

        Assert.Contains("#define TIM0_CR_RESET_VALUE (0x00000001UL)", code);
        Assert.Contains("#define TIM0_CR_EN_Pos (0U)", code);
        Assert.Contains("#define TIM0_CR_EN_Msk (0x00000001UL)", code);
        Assert.Contains("#define TIM0_CR_MODE_Pos (1U)", code);
        Assert.Contains("#define TIM0_CR_MODE_Msk (0x00000006UL)", code);
        Assert.Contains("#define TIM0_CR_PRE_Pos (4U)", code);
        Assert.Contains("#define TIM0_CR_PRE_Msk (0x000000F0UL)", code);
        Assert.Contains("#define TIM0_CR_EN_ENABLED (0x1UL << TIM0_CR_EN_Pos)", code);
        Assert.Contains("#define TIM0_CR_EN_DISABLED (0x0UL << TIM0_CR_EN_Pos)", code);
        Assert.DoesNotContain("RESERVED", code); // isDefault 枚举不生成宏
        Assert.Contains("0x40000000", code);
    }

    [Fact]
    public void Generate_ValueMacros_UsesCurrentValueInsteadOfReset()
    {
        var tim0 = Device.Peripherals[0];
        var cr = tim0.Registers[0];

        var code = SvdCodeGenerator.Generate(tim0, cr, SvdCodeKind.ValueMacros, 0x000000F5UL);
        Assert.Contains("#define TIM0_CR_VALUE (0x000000F5UL)", code);
        Assert.DoesNotContain("RESET_VALUE", code);
    }

    [Fact]
    public void Generate_InitializeCode_WritesWholeRegister()
    {
        var tim0 = Device.Peripherals[0];
        var cr = tim0.Registers[0];

        var code = SvdCodeGenerator.GenerateInitializeCode(tim0, cr, 0x5UL);
        Assert.Contains("TIM0->CR = 0x00000005UL;", code);
        Assert.Contains("0x40000000", code);

        // 16 位寄存器与 8 位寄存器字面量后缀
        var cr3 = tim0.Registers[3];
        Assert.Contains("TIM0->CR3 = 0x1234U;", SvdCodeGenerator.GenerateInitializeCode(tim0, cr3, 0x1234));
        var data = Device.Peripherals[2].Registers[0];
        Assert.Contains("UART0->DATA = 0x5AU;", SvdCodeGenerator.GenerateInitializeCode(Device.Peripherals[2], data, 0x5A));
    }

    [Fact]
    public void Generate_ReadModifyWriteCode_CorrectPerFieldStatements()
    {
        var tim0 = Device.Peripherals[0];
        var cr = tim0.Registers[0];

        // 0xF5: EN=1(全1), MODE=2(部分), PRE=0xF(全1)
        var code = SvdCodeGenerator.GenerateReadModifyWriteCode(tim0, cr, 0xF5UL);
        Assert.Contains("TIM0->CR |= TIM0_CR_EN_Msk;", code);
        Assert.Contains("TIM0->CR = (TIM0->CR & ~TIM0_CR_MODE_Msk) | ((0x2UL << TIM0_CR_MODE_Pos) & TIM0_CR_MODE_Msk);", code);
        Assert.Contains("TIM0->CR |= TIM0_CR_PRE_Msk;", code);

        // 0: 全部字段清零 → 逐字段 &= ~Msk
        var zeroCode = SvdCodeGenerator.GenerateReadModifyWriteCode(tim0, cr, 0UL);
        Assert.Contains("TIM0->CR &= ~TIM0_CR_EN_Msk;", zeroCode);
        Assert.Contains("TIM0->CR &= ~TIM0_CR_MODE_Msk;", zeroCode);
        Assert.Contains("TIM0->CR &= ~TIM0_CR_PRE_Msk;", zeroCode);

        // bit3 不属于任何字段 → 提示未映射位
        var leftover = SvdCodeGenerator.GenerateReadModifyWriteCode(tim0, cr, 0x8UL);
        Assert.Contains("未映射到字段", leftover);
        Assert.Contains("0x00000008", leftover);

        // 无字段寄存器回退为整寄存器赋值
        var cr3 = tim0.Registers[3];
        Assert.Contains("TIM0->CR3 = 0x0007U;", SvdCodeGenerator.GenerateReadModifyWriteCode(tim0, cr3, 7));

        // 派生外设 TIM1 使用自己的名字
        var tim1 = Device.Peripherals[1];
        Assert.Contains("TIM1->CR2", SvdCodeGenerator.GenerateInitializeCode(tim1, tim1.Registers[2], 1));
    }

    [Fact]
    public void Generate_64BitCode_UsesUnsigned64LiteralsWithoutOverflow()
    {
        var p = Wide.Peripherals[0];
        var reg = p.Registers[0];

        Assert.Equal(0xFFFFFFFFFFFFFFFFUL, ulong.MaxValue);
        Assert.Equal("0xFFFFFFFFFFFFFFFFULL", SvdCodeGenerator.FormatValueLiteral(ulong.MaxValue, 64));
        Assert.Equal("0xFFFFFFFFUL", SvdCodeGenerator.FormatValueLiteral(uint.MaxValue, 32));

        var macros = SvdCodeGenerator.GenerateResetValueMacros(p, reg);
        Assert.Contains("#define TIM0_REG64_RESET_VALUE (0xFFFFFFFFFFFFFFFFULL)", macros);
        Assert.Contains("#define TIM0_REG64_FULL_Pos (0U)", macros);
        Assert.Contains("#define TIM0_REG64_FULL_Msk (0xFFFFFFFFFFFFFFFFULL)", macros);
        Assert.Contains("#define TIM0_REG64_HI_Pos (56U)", macros);
        Assert.Contains("#define TIM0_REG64_HI_Msk (0xFF00000000000000ULL)", macros);
        Assert.Contains("#define TIM0_REG64_HI_ALL_ONES (0xFFULL << TIM0_REG64_HI_Pos)", macros);

        // 全 1：FULL 走 |=；0x8000... 部分值走移位表达式，值为 64 位无符号常量
        var allOnes = SvdCodeGenerator.GenerateReadModifyWriteCode(p, reg, ulong.MaxValue);
        Assert.Contains("TIM0->REG64 |= TIM0_REG64_FULL_Msk;", allOnes);
        Assert.Contains("TIM0->REG64 |= TIM0_REG64_HI_Msk;", allOnes);

        var partial = SvdCodeGenerator.GenerateReadModifyWriteCode(p, reg, 0x8000000000000000UL);
        Assert.Contains("(0x8000000000000000ULL << TIM0_REG64_FULL_Pos)", partial);
        Assert.Contains("(0x80ULL << TIM0_REG64_HI_Pos)", partial);

        var init = SvdCodeGenerator.GenerateInitializeCode(p, reg, 0x8000000000000005UL);
        Assert.Contains("TIM0->REG64 = 0x8000000000000005ULL;", init);
        Assert.Contains("0x50000020", init);
    }

    [Fact]
    public void Generate_UsesResetValueWhenResetMissing_FallsBackToZero()
    {
        const string xml = """
            <device><peripherals><peripheral><name>P</name><baseAddress>0x1000</baseAddress>
            <registers><register><name>R</name><addressOffset>0x4</addressOffset></register></registers>
            </peripheral></peripherals></device>
            """;
        var d = SvdParser.Parse(xml);
        var p = d.Peripherals[0];
        var r = p.Registers[0];
        var code = SvdCodeGenerator.GenerateResetValueMacros(p, r);
        Assert.Contains("#define P_R_RESET_VALUE (0x00000000UL)", code);
        Assert.Contains("0x00001004", code);
    }
}
