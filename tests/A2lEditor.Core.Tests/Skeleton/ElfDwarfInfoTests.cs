using A2lEditor.Core.Skeleton;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class ElfDwarfInfoTests
{
    [Fact]
    public void ReadDebugInfo_ParsesUnitAndBaseTypeDie()
    {
        // abbrev: code 1 = tag 0x24(base_type) children 0, attrs name(str) + byte_size(data1)
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x03, 0x08, 0x0b, 0x0b, 0x00, 0x00, 0x00 };
        // info: unit header len, ver=4, abbrev=0, addr=4; DIE code=1 name="u16" byte_size=2; end marker 0
        var body = new List<byte>();
        body.Add(0x01); body.Add((byte)'u'); body.Add((byte)'1'); body.Add((byte)'6'); body.Add(0);
        body.Add(0x02);
        body.Add(0x00);
        var header = new List<byte>();
        header.AddRange(BitConverter.GetBytes((uint)(7 + body.Count)));
        header.AddRange(BitConverter.GetBytes((ushort)4));
        header.AddRange(BitConverter.GetBytes((uint)0));
        header.Add(4);
        var info = header.Concat(body).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(1);
        units[0].Dies.Should().Contain(d => d.Tag == 0x24);
    }

    [Fact]
    public void ReadDebugInfo_UnsupportedForm_SkipsUnitWithoutThrow()
    {
        var abbrev = new byte[] { 0x01, 0x01, 0x00, 0x13, 0x49, 0x00, 0x00, 0x00 };
        var body = new byte[] { 0x01, 0x02, 0x00 };
        var header = new List<byte>();
        header.AddRange(BitConverter.GetBytes((uint)(7 + body.Length)));
        header.AddRange(BitConverter.GetBytes((ushort)4));
        header.AddRange(BitConverter.GetBytes((uint)0));
        header.Add(4);
        var info = header.Concat(body).ToArray();

        FluentActions.Invoking(() => ElfDwarfReader.ReadDebugInfo(info, abbrev))
            .Should().NotThrow();
        ElfDwarfReader.ReadDebugInfo(info, abbrev).Should().BeEmpty();
    }

    [Fact]
    public void ReadDebugInfo_ExposesUnitHeaderAndAttrValues()
    {
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x03, 0x08, 0x0b, 0x0b, 0x00, 0x00, 0x00 };
        var body = new byte[] { 0x01, (byte)'u', (byte)'1', (byte)'6', 0x00, 0x02, 0x00 };
        var info = BuildUnit(body);

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        var unit = units[0];
        unit.Offset.Should().Be(0);
        unit.End.Should().Be(info.Length);
        unit.AbbrevOffset.Should().Be(0);
        unit.AddrSize.Should().Be(4);
        unit.Dies.Should().HaveCount(1);
        var die = unit.Dies[0];
        die.Code.Should().Be(1u);
        die.Tag.Should().Be(0x24u);
        die.Depth.Should().Be(0);
        die.Abbrev.Tag.Should().Be(0x24u);
        die.Attrs.Should().HaveCount(2);
        die.Attrs[0].Attr.Should().Be(0x03u);
        die.Attrs[0].Form.Should().Be(0x08u);
        // form 0x08 的 Value 约定为字符串在 info 内的绝对字节偏移
        var nameOffset = checked((int)die.Attrs[0].Value);
        info[nameOffset].Should().Be((byte)'u');
        info[nameOffset + 1].Should().Be((byte)'1');
        info[nameOffset + 2].Should().Be((byte)'6');
        info[nameOffset + 3].Should().Be(0);
        die.Attrs[1].Attr.Should().Be(0x0bu);
        die.Attrs[1].Form.Should().Be(0x0bu);
        die.Attrs[1].Value.Should().Be(2);
    }

    [Fact]
    public void ReadDebugInfo_TracksDepthAcrossChildren()
    {
        // code 1 = compile_unit(0x11) 有子节点；code 2 = base_type(0x24) 无子节点 + byte_size(data1)
        var abbrev = new byte[]
        {
            0x01, 0x11, 0x01, 0x00,
            0x02, 0x24, 0x00, 0x0b, 0x0b, 0x00,
            0x00,
        };
        // 根 DIE(1) -> 子 DIE(2, byte_size=4) -> 子列表结束(0)
        var body = new byte[] { 0x01, 0x02, 0x04, 0x00 };
        var info = BuildUnit(body);

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        var dies = units[0].Dies;
        dies.Should().HaveCount(2);
        dies[0].Tag.Should().Be(0x11u);
        dies[0].Depth.Should().Be(0);
        dies[1].Tag.Should().Be(0x24u);
        dies[1].Depth.Should().Be(1);
        dies[1].Attrs.Single().Value.Should().Be(4);
    }

    [Fact]
    public void ReadDebugInfo_ImplicitConst_UsesAbbrevValueWithoutConsumingBytes()
    {
        // attr 0x0b 使用 DW_FORM_implicit_const(0x21)，常量值 5 存在 abbrev 表里
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x0b, 0x21, 0x05, 0x00, 0x00 };
        var body = new byte[] { 0x01, 0x00 };
        var info = BuildUnit(body);

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        var attr = units[0].Dies[0].Attrs.Single();
        attr.Attr.Should().Be(0x0bu);
        attr.Form.Should().Be(0x21u);
        attr.Value.Should().Be(5);
    }

    [Fact]
    public void ReadDebugInfo_DecodesNumericFormValues()
    {
        // data1(0x0b) + ref4(0x13) + udata(0x0f) + sdata(0x0d)
        var abbrev = new byte[]
        {
            0x01, 0x24, 0x00,
            0x0b, 0x0b,
            0x49, 0x13,
            0x37, 0x0f,
            0x2f, 0x0d,
            0x00, 0x00,
        };
        var body = new byte[]
        {
            0x01,
            0x07,                   // data1 = 7
            0x2a, 0x00, 0x00, 0x00, // ref4 = 42
            0xac, 0x02,             // udata ULEB = 300
            0x7b,                   // sdata SLEB = -5
            0x00,                   // children 结束
        };
        var info = BuildUnit(body);

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        var attrs = units[0].Dies[0].Attrs;
        attrs.Should().HaveCount(4);
        attrs[0].Attr.Should().Be(0x0bu);
        attrs[0].Value.Should().Be(7);
        attrs[1].Attr.Should().Be(0x49u);
        attrs[1].Value.Should().Be(42);
        attrs[2].Attr.Should().Be(0x37u);
        attrs[2].Value.Should().Be(300);
        attrs[3].Attr.Should().Be(0x2fu);
        attrs[3].Value.Should().Be(-5);
    }

    [Fact]
    public void ReadDebugInfo_Decodes64BitUdataValue()
    {
        // 真实 IAR 9.30 用 10 字节 ULEB 编码 DW_FORM_udata 的 0xFFFFFFFFFFFFFFFF（upper_bound=-1）；
        // 32 位 ULEB 读取会误判溢出并丢弃整个 CU，这里必须按 64 位解码为 -1。
        var abbrev = new byte[]
        {
            0x01, 0x21, 0x00,
            0x2f, 0x0f,
            0x00, 0x00,
        };
        var body = new byte[]
        {
            0x01,
            0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x01,
        };
        var info = BuildUnit(body);

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        units[0].Dies.Should().ContainSingle();
        var attr = units[0].Dies[0].Attrs.Should().ContainSingle().Subject;
        attr.Attr.Should().Be(0x2fu);
        attr.Form.Should().Be(0x0fu);
        attr.Value.Should().Be(-1);
    }

    [Fact]
    public void ReadDebugInfo_SkipsUnsupportedVersion_KeepsFollowingUnit()
    {
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x0b, 0x0b, 0x00, 0x00 };
        var unitV3 = BuildUnit(new byte[] { 0x01, 0x02 }, version: 3);
        var unitV4 = BuildUnit(new byte[] { 0x01, 0x08, 0x00 });
        var info = unitV3.Concat(unitV4).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        units[0].Offset.Should().Be(unitV3.Length);
        units[0].End.Should().Be(info.Length);
        units[0].Dies.Should().HaveCount(1);
        units[0].Dies[0].Tag.Should().Be(0x24u);
        units[0].Dies[0].Attrs.Single().Value.Should().Be(8);
    }

    [Fact]
    public void ReadDebugInfo_Dwarf64UnitIsSkipped()
    {
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x0b, 0x0b, 0x00, 0x00 };
        // DWARF64: 4-byte 0xFFFFFFFF 标记 + 8-byte 长度 + 该长度的负载（首版不支持，整段跳过）
        var dwarf64 = new List<byte>();
        dwarf64.AddRange(BitConverter.GetBytes(0xFFFFFFFFu));
        dwarf64.AddRange(BitConverter.GetBytes((ulong)11));
        dwarf64.AddRange(new byte[11]);
        var valid = BuildUnit(new byte[] { 0x01, 0x04, 0x00 });
        var info = dwarf64.Concat(valid).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        units[0].Offset.Should().Be(23);
        units[0].Dies.Should().HaveCount(1);
        units[0].Dies[0].Attrs.Single().Value.Should().Be(4);
    }

    [Fact]
    public void ReadDebugInfo_MalformedBlockForm_SkipsUnitButKeepsNextUnit()
    {
        // code 1 用 block2(0x03)（截断会触发 AdvanceForm 越界），code 2 用正常 data1(0x0b)
        var abbrev = new byte[]
        {
            0x01, 0x24, 0x00, 0x0b, 0x03, 0x00,
            0x02, 0x24, 0x00, 0x0b, 0x0b, 0x00,
            0x00,
        };
        var malformed = BuildUnit(new byte[] { 0x01, 0x05 }); // block2 头只剩 1 字节
        var valid = BuildUnit(new byte[] { 0x02, 0x08, 0x00 });
        var info = malformed.Concat(valid).ToArray();

        IReadOnlyList<DwarfUnit> units = Array.Empty<DwarfUnit>();
        FluentActions.Invoking(() => units = ElfDwarfReader.ReadDebugInfo(info, abbrev))
            .Should().NotThrow();

        units.Should().HaveCount(1);
        units[0].Offset.Should().Be(malformed.Length);
        units[0].Dies.Should().HaveCount(1);
        units[0].Dies[0].Tag.Should().Be(0x24u);
        units[0].Dies[0].Attrs.Single().Value.Should().Be(8);
    }

    [Fact]
    public void ReadDebugInfo_Block4LengthOverflow_SkipsUnitWithoutThrow()
    {
        // code 1：block4(0x04) 后跟 data1(0x0b)。body 里 block4 长度是 0xFFFFFFFF：
        // 若不做长度上界校验，AdvanceForm 的 pos+4+(int)n 会前进 3 字节落进长度字段本身，
        // 随后 data1 读 0xFF、结尾 0x00 当结束标记，整个 CU 会被错误地解析成功。
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x0b, 0x04, 0x0c, 0x0b, 0x00, 0x00 };
        var body = new byte[] { 0x01, 0xff, 0xff, 0xff, 0xff, 0x00 };
        var info = BuildUnit(body);

        IReadOnlyList<DwarfUnit> units = Array.Empty<DwarfUnit>();
        FluentActions.Invoking(() => units = ElfDwarfReader.ReadDebugInfo(info, abbrev))
            .Should().NotThrow();
        units.Should().BeEmpty();
    }

    [Fact]
    public void ReadDebugInfo_StringWithoutNulWithinUnit_SkipsUnit()
    {
        var abbrev = new byte[] { 0x01, 0x24, 0x00, 0x03, 0x08, 0x00, 0x00 };
        // 第一个 CU 的 string 在本 CU 内没有 NUL；不能扫进下一个 CU
        var unterminated = BuildUnit(new byte[] { 0x01, (byte)'a', (byte)'b', (byte)'c' });
        var valid = BuildUnit(new byte[] { 0x01, (byte)'z', 0x00, 0x00 });
        var info = unterminated.Concat(valid).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(1);
        units[0].Offset.Should().Be(unterminated.Length);
    }

    [Fact]
    public void ReadDebugInfo_AbbrevTablesDoNotBleedAcrossUnits()
    {
        // 两个标准单零终止的 abbrev 表（code 都从 1 开始）拼在一起；按 CU 的 abbrev_off 切片后应互不污染
        var table1 = new byte[]
        {
            0x01, 0x24, 0x00, 0x03, 0x08, 0x0b, 0x0b, 0x00, 0x00,
        };
        var table2 = new byte[]
        {
            0x01, 0x24, 0x00, 0x03, 0x08, 0x00, 0x00,
        };
        var abbrev = table1.Concat(table2).ToArray();
        var unit1 = BuildUnit(new byte[] { 0x01, (byte)'x', 0x00, 0x07, 0x00 }, abbrevOffset: 0);
        var unit2 = BuildUnit(new byte[] { 0x01, (byte)'y', 0x00, 0x00 }, abbrevOffset: (uint)table1.Length);
        var info = unit1.Concat(unit2).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);

        units.Should().HaveCount(2);
        units[0].AbbrevOffset.Should().Be(0);
        units[0].Dies.Should().HaveCount(1);
        units[0].Dies[0].Attrs.Should().HaveCount(2);
        units[0].Dies[0].Attrs[1].Attr.Should().Be(0x0bu);
        units[0].Dies[0].Attrs[1].Value.Should().Be(7);
        units[1].AbbrevOffset.Should().Be(table1.Length);
        units[1].Dies.Should().HaveCount(1);
        units[1].Dies[0].Attrs.Should().HaveCount(1);
        units[1].Dies[0].Attrs[0].Form.Should().Be(0x08u);
    }

    [Fact]
    public void ReadDebugInfo_TruncatedOrOutOfRangeHeader_ReturnsEmptyWithoutThrow()
    {
        ElfDwarfReader.ReadDebugInfo(Array.Empty<byte>(), Array.Empty<byte>()).Should().BeEmpty();
        ElfDwarfReader.ReadDebugInfo(new byte[10], new byte[] { 0x00 }).Should().BeEmpty();
        // 长度字段声称 32 字节，但缓冲只剩 7 字节
        var truncatedLen = new byte[] { 0x20, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04 };
        ElfDwarfReader.ReadDebugInfo(truncatedLen, new byte[] { 0x00 }).Should().BeEmpty();
        // abbrev_off 超出 abbrev 节范围
        var badAbbrevOff = BuildUnit(new byte[] { 0x00 }, abbrevOffset: 99);
        ElfDwarfReader.ReadDebugInfo(badAbbrevOff, new byte[] { 0x00 }).Should().BeEmpty();
    }

    private static byte[] BuildUnit(byte[] body, ushort version = 4, uint abbrevOffset = 0, byte addrSize = 4)
    {
        var header = new List<byte>();
        header.AddRange(BitConverter.GetBytes((uint)(7 + body.Length)));
        header.AddRange(BitConverter.GetBytes(version));
        header.AddRange(BitConverter.GetBytes(abbrevOffset));
        header.Add(addrSize);
        return header.Concat(body).ToArray();
    }
}
