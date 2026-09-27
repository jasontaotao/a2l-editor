using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Services;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Services;

/// <summary>
/// P1-3 反向索引：按地址（段包含口径）/ 按单位 / 按 COMPU_METHOD 名反查对象。
/// </summary>
public class A2lReverseIndexTests
{
    [Fact]
    public void ByAddress_StartAddress_HitsOwningObject()
    {
        var doc = Parse(IndexText);
        var hits = A2lReverseIndex.ByAddress(doc, 0x1000);

        hits.Should().ContainSingle();
        var h = hits[0];
        h.Keyword.Should().Be("MEASUREMENT");
        h.Name.Should().Be("V");
        h.Address.Should().Be(0x1000UL);
        h.Unit.Should().Be("V");
        h.Conversion.Should().Be("CM1");
        h.Line.Should().BePositive();
        h.Detail.Should().BeNull();
    }

    [Fact]
    public void ByAddress_InsideSegment_ReportsContainingObject_WithOffset()
    {
        // AXIS_PTS A1：NUMBER_OF_AXIS_POINTS 5 × UBYTE → 段 [0x3000, 0x3005)。
        var doc = Parse(IndexText);
        var hits = A2lReverseIndex.ByAddress(doc, 0x3002);

        hits.Should().ContainSingle();
        var h = hits[0];
        h.Keyword.Should().Be("AXIS_PTS");
        h.Name.Should().Be("A1");
        h.Detail.Should().Contain("offset 2").And.Contain("5B");
    }

    [Fact]
    public void ByAddress_UnknownAddress_ReturnsEmpty()
    {
        var doc = Parse(IndexText);
        A2lReverseIndex.ByAddress(doc, 0xDEAD0000).Should().BeEmpty();
    }

    [Fact]
    public void ByUnit_MatchesReferencedCompuMethodUnit_CaseInsensitive()
    {
        var doc = Parse(IndexText);
        var hits = A2lReverseIndex.ByUnit(doc, "v");

        // 四个对象（V/I/M1/A1）都引用 CM1，其 UNIT 是 "V"。
        hits.Select(h => h.Name).Should().BeEquivalentTo("V", "I", "M1", "A1");
        hits.Should().OnlyContain(h => h.Unit == "V");
    }

    [Fact]
    public void ByConversion_IncludesAxisDescrReferences_WithAnnotation()
    {
        var doc = Parse(IndexText);
        var m1 = doc.Modules[0].Characteristics.Single();
        var hits = A2lReverseIndex.ByConversion(doc, "CM2");

        hits.Should().ContainSingle();
        var h = hits[0];
        h.Keyword.Should().Be("CHARACTERISTIC");
        h.Name.Should().Be("M1");
        h.Detail.Should().Be("AXIS_DESCR[1]", "CM2 只被 M1 的第二根轴引用");
        h.Conversion.Should().Be("CM1", "对象自身槽位引用仍是 CM1");
    }

    [Fact]
    public void ByConversion_DirectSlotReferences_AcrossKinds()
    {
        var doc = Parse(IndexText);
        var hits = A2lReverseIndex.ByConversion(doc, "CM1");

        hits.Where(h => h.Detail is null).Select(h => h.Name).Should().BeEquivalentTo(
            "V", "I", "M1", "A1");
    }

    [Fact]
    public void UnitOf_FallsBackToOtherModules()
    {
        // CM 定义在第二个模块——对象在第一个模块，单位查找走全文档兜底。
        var doc = Parse(CrossModuleText);
        var hits = A2lReverseIndex.ByUnit(doc, "km/h");

        hits.Should().ContainSingle();
        hits[0].Name.Should().Be("Speed");
    }

    // ------------------------------------------------------------------

    private static A2lDocument Parse(string text) => Asap131Parser.ParseText(text).Value!;

    private const string IndexText = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "c"
         /begin MODULE M "m"
          /begin RECORD_LAYOUT Scalar_UBYTE
           FNC_VALUES 1 UBYTE COLUMN_DIR DIRECT
          /end RECORD_LAYOUT
          /begin MEASUREMENT V "v" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin MEASUREMENT I "i" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1004
          /end MEASUREMENT
          /begin CHARACTERISTIC M1 "m" MAP 0x4000 Scalar_UBYTE CM1 0 100
           /begin AXIS_DESCR
            COM_AXIS NO_INPUT_QUANTITY CM1 5 0 100
            DEPOSIT ABSOLUTE
           /end AXIS_DESCR
           /begin AXIS_DESCR
            COM_AXIS NO_INPUT_QUANTITY CM2 5 0 100
            DEPOSIT ABSOLUTE
           /end AXIS_DESCR
          /end CHARACTERISTIC
          /begin AXIS_PTS A1 "a" 0x3000 NO_INPUT_QUANTITY Scalar_UBYTE CM1 5 0 100
          /end AXIS_PTS
          /begin COMPU_METHOD CM1 "cm" RAT_FUNC "%.1" "V"
           COEFFS_LINEAR 1 0
          /end COMPU_METHOD
          /begin COMPU_METHOD CM2 "cm" RAT_FUNC "%.1" "km/h"
           COEFFS_LINEAR 2 0
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private const string CrossModuleText = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "c"
         /begin MODULE M1 "m"
          /begin RECORD_LAYOUT Scalar_UBYTE
           FNC_VALUES 1 UBYTE COLUMN_DIR DIRECT
          /end RECORD_LAYOUT
          /begin MEASUREMENT Speed "s" UBYTE CMSHARED 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
         /end MODULE
         /begin MODULE M2 "m"
          /begin COMPU_METHOD CMSHARED "cm" RAT_FUNC "%.1" "km/h"
           COEFFS_LINEAR 1 0
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;
}
