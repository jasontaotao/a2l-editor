using A2lEditor.Core.Skeleton;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class ElfDwarfReaderTests
{
    [Fact]
    public void ReadAbbrevTable_StandardSingleZeroTerminator()
    {
        // code=1 tag=0x11(compile_unit) children=1, attr(0x03=name, form 0x08 string), terminator 0, end-of-table 0
        var bytes = new byte[] { 0x01, 0x11, 0x01, 0x03, 0x08, 0x00, 0x00 };
        var ab = ElfDwarfReader.ReadAbbrevTable(bytes, 0);
        ab.Should().ContainKey(1u);
        ab[1].Tag.Should().Be(0x11u);
        ab[1].HasChildren.Should().BeTrue();
        ab[1].Attrs.Should().ContainSingle(a => a.Attr == 0x03 && a.Form == 0x08);
    }

    [Fact]
    public void ReadAbbrevTable_IarDoubleZeroTerminator()
    {
        // 两个 abbrev，每条 attr 以 00 00 结束（IAR 9.30 实测）
        var bytes = new byte[]
        {
            0x16, 0x01, 0x01, 0x13, 0x49, 0x13, 0x00, 0x00, // code=22 tag=1 ch=1 attrs [(0x13,0x49),(0x13,?)]
            0x18, 0x01, 0x01, 0x13, 0x49, 0x15, 0x00, 0x00, // code=24
            0x00                                              // table end
        };
        var ab = ElfDwarfReader.ReadAbbrevTable(bytes, 0);
        ab.Should().ContainKey(0x16u);
        ab.Should().ContainKey(0x18u);
        ab[0x16u].Attrs.Should().NotBeEmpty();
        ab[0x18u].Attrs.Should().NotBeEmpty();
    }

    [Fact]
    public void ReadAbbrevTable_IarDoubleZeroTerminator_KeepsFollowingEntry()
    {
        // 每条 attr 列表以 00 00 结束；去掉双零多消费一个 0 的逻辑后，第二条 abbrev 会被漏读
        var bytes = new byte[]
        {
            0x16, 0x01, 0x01, 0x13, 0x49, 0x00, 0x00, // code=22 tag=1 children=1 attr(0x13, 0x49)
            0x18, 0x01, 0x01, 0x13, 0x49, 0x00, 0x00, // code=24 tag=1 children=1 attr(0x13, 0x49)
            0x00                                      // table end
        };
        var ab = ElfDwarfReader.ReadAbbrevTable(bytes, 0);
        ab.Should().ContainKey(0x16u);
        ab.Should().ContainKey(0x18u);
        ab[0x16u].Attrs.Should().ContainSingle(a => a.Attr == 0x13 && a.Form == 0x49);
        ab[0x18u].Attrs.Should().ContainSingle(a => a.Attr == 0x13 && a.Form == 0x49);
    }

    [Fact]
    public void ReadAbbrevTable_StandardSingleZero_MultipleEntries()
    {
        // 标准单零终止时，单零后面的非零字节是下一条 abbrev 的 code，不能被双零逻辑吞掉
        var bytes = new byte[]
        {
            0x01, 0x11, 0x01, 0x03, 0x08, 0x00,        // code=1 tag=0x11 children=1 attr(0x03, 0x08)
            0x02, 0x24, 0x00, 0x0b, 0x0b, 0x00, 0x00,  // code=2 tag=0x24 children=0 attr(0x0b, 0x0b), table end
        };
        var ab = ElfDwarfReader.ReadAbbrevTable(bytes, 0);
        ab.Should().ContainKey(1u);
        ab.Should().ContainKey(2u);
        ab[1u].Attrs.Should().ContainSingle();
        ab[2u].HasChildren.Should().BeFalse();
        ab[2u].Attrs.Should().ContainSingle(a => a.Attr == 0x0b && a.Form == 0x0b);
    }

    [Fact]
    public void AdvanceForm_Form0x13_Ref4_Is4Bytes()
    {
        var buf = new byte[8];
        var next = ElfDwarfReader.AdvanceForm(buf, 0, 0x13, 4, out var unsupported);
        unsupported.Should().BeFalse();
        next.Should().Be(4);
    }

    [Fact]
    public void AdvanceForm_UnknownForm_ReportsUnsupportedAndKeepsOffset()
    {
        var buf = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var next = ElfDwarfReader.AdvanceForm(buf, 3, 0x49, 4, out var unsupported);
        unsupported.Should().BeTrue();
        next.Should().Be(3);
    }
}
