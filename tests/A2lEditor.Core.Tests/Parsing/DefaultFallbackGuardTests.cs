using System;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// <summary>
/// S1-T12 Step 3: 常绿守卫 #3 —— 不拿默认值凑（spec §4.8 硬规矩）。
/// 真机必填项齐全 ⇒ 这些可空化只影响畸形输入；畸形输入必须"留空 + 警告"，
/// 绝不静默产出 0 值。
/// </summary>
public class DefaultFallbackGuardTests
{
    [Fact]
    public void Truncated_AXIS_DESCR_Warns_Instead_Of_FillingZero()
    {
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin AXIS_DESCR \"X\" EQP CM\n/end AXIS_DESCR\n/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Value!.Modules[0].AxisDescr[0].MaxNumberOfAxisPoints.Should().BeNull();
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("MAX_AXIS_POINTS"));
    }

    [Fact]
    public void Truncated_AXIS_PTS_LeftEmpty_NotZeroFilled()
    {
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin AXIS_PTS ax \"d\" RL\n/end AXIS_PTS\n/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        var axis = r.Value!.Modules[0].AxisPts[0];
        axis.EcuAddress.Should().BeNull("ECU_ADDRESS 缺失不许拿 0 凑");
        axis.NumberOfAxisPts.Should().BeNull("NUMBER_OF_AXIS_POINTS 缺失不许拿 0 凑");
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("ECU_ADDRESS"));
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("NUMBER_OF_AXIS_POINTS"));
    }

    [Fact]
    public void UnmodeledTail_OverSanityLimit_Warns_AboutBoundaryShift()
    {
        // T11 ledger：ConsumeUnmodeledTail 超过警戒线 ⇒ 很可能是畸形 /end 边界错位。
        var junk = string.Join(" ", Enumerable.Repeat("XYZZY", 80));
        var bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin MOD_COMMON \"c\" BYTE_ORDER MSB_LAST " + junk +
            "\n/end MOD_COMMON\n/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("malformed /end boundary shift"));
    }

    [Fact]
    public void Malformed_CAL_ACCESS_KindSlot_DoesNotSwallow_End()
    {
        // T11b ledger：kind 槽缺边界守卫时，`CAL_ACCESS /end` 会吞掉块边界，
        // 让后续块整体消失。加 IsObjectAttrBoundary 守卫后必须存活。
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin CHARACTERISTIC c \"d\" VALUE RL 0x10 0 255 CAL_ACCESS /end CHARACTERISTIC\n" +
            "/begin MEASUREMENT m2 \"d\" UBYTE CM 1 1 0 100 /end MEASUREMENT\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Value!.Modules[0].Characteristics.Should().ContainSingle();
        r.Value!.Modules[0].Measurements.Should().ContainSingle(
            "被 kind 槽吞掉的 /end 会让后续块整体丢失");
        r.Value!.Modules[0].Characteristics[0].CalAccessKind.Should().BeNull(
            "畸形 kind（/end）不得被收进模型");
    }
}