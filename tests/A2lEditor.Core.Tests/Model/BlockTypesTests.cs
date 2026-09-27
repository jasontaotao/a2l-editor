using A2lEditor.Core.Model;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Model;

/// <summary>
/// P1-1 注册表守卫：BlockTypes 是关键词/集合选择器/地址编辑入口的唯一事实源。
/// 这里同时钉住"解析分派 case 字面量 ↔ 注册表 Keyword"的同步（case 标签是 const
/// 进不了注册表，两者的漂移只能靠往返测试暴露）。
/// </summary>
public class BlockTypesTests
{
    [Fact]
    public void All_CoversThreeAddressableKinds_InDocumentOrder()
    {
        BlockTypes.All.Select(k => k.Keyword).Should().Equal(
            "MEASUREMENT", "CHARACTERISTIC", "AXIS_PTS");
        BlockTypes.All.Select(k => k.Category).Should().Equal(
            A2lObjectCategory.Measurement, A2lObjectCategory.Characteristic, A2lObjectCategory.AxisPts);
    }

    [Fact]
    public void NamesInAndCountIn_ReflectParsedModule()
    {
        var doc = Parse(ThreeKindsText);
        var module = doc.Modules.Single();

        BlockTypes.Measurement.NamesIn(module).Should().Equal("V", "I");
        BlockTypes.Characteristic.NamesIn(module).Should().Equal("C1");
        BlockTypes.AxisPts.NamesIn(module).Should().Equal("A1");
        BlockTypes.All.Sum(k => k.CountIn(module)).Should().Be(4);
    }

    [Fact]
    public void WithAddress_GoesThroughExplicitEditEntry_ClearsSourceText()
    {
        var doc = Parse(ThreeKindsText);
        var module = doc.Modules.Single();
        var meas = BlockTypes.Measurement.ItemsOf(module)[0];

        meas.SourceText.Should().NotBeEmpty();
        var edited = BlockTypes.Measurement.WithAddress(meas, 0xABCDUL);
        edited.EcuAddress.Should().Be(0xABCDUL);
        edited.SourceText.Should().BeNull("编辑必须走显式入口清 SourceText（P1-5 口径）");
        // 原 record 不可变——注册表不得原地改写。
        meas.EcuAddress.Should().Be(0x1000UL);
    }

    [Fact]
    public void AddressOf_MapsEcuAddress_ForAllKinds()
    {
        var doc = Parse(ThreeKindsText);
        var module = doc.Modules.Single();

        BlockTypes.Measurement.AddressOf(BlockTypes.Measurement.ItemsOf(module)[0])
            .Should().Be(0x1000UL);
        BlockTypes.Characteristic.AddressOf(BlockTypes.Characteristic.ItemsOf(module)[0])
            .Should().Be(0x2000UL);
        BlockTypes.AxisPts.AddressOf(BlockTypes.AxisPts.ItemsOf(module)[0])
            .Should().Be(0x3000UL);
    }

    private static A2lDocument Parse(string text) => Asap131Parser.ParseText(text).Value!;

    private const string ThreeKindsText = """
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
          /begin CHARACTERISTIC C1 "c" VALUE 0x2000 Scalar_UBYTE CM1 0 100
          /end CHARACTERISTIC
          /begin AXIS_PTS A1 "a" 0x3000 NO_INPUT_QUANTITY Scalar_UBYTE CM1 5 0 100
          /end AXIS_PTS
          /begin COMPU_METHOD CM1 "cm" RAT_FUNC "%.1" "V"
           COEFFS_LINEAR 1 0
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;
}
