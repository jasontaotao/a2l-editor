using System.Linq;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// <summary>
/// S1-T11b：卡片要用的四个对象属性建强类型（FORMAT / EXTENDED_LIMITS / READONLY /
/// CAL_ACCESS，补 spec §5.6 查出的三条断链：ExtLowerLimit/ExtUpperLimit、Format、
/// AccessSource.Declared）。
/// 规矩（spec §8.3）：同一段文本不能既进强类型字段又留在 BodyTail——
/// Task 12 的等价守卫会因此重复计数。
/// </summary>
public class ObjectAttributeTypedFieldsTests
{
    private const string WithAttrs =
        "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
        "/begin MEASUREMENT m1 \"c\" UWORD CM1 0 0 0 100 " +
        "EXTENDED_LIMITS -5 120 FORMAT \"%8.2\" READONLY /end MEASUREMENT " +
        "/begin CHARACTERISTIC c1 \"c\" VALUE RL1 0x8000 0 10 " +
        "CAL_ACCESS CAL_RDWR ECU_CALCULATION_NAME ECU_DEVICE_NAME /end CHARACTERISTIC " +
        "/end MODULE /end PROJECT\n";

    // ---- Step 1：普查（期望值来自 2026-09-22 首次普查实测，方法见
    // brief Step 1：计数用 Task 11 的 BodyTail 解析结果，不是 grep）----

    [Fact]
    public void Census_WhichObjectTypesCarryFormatAndExtendedLimits()
    {
        var doc = SampleFiles.LoadReal();
        var ms = doc.Modules.SelectMany(x => x.Measurements).ToList();
        var cs = doc.Modules.SelectMany(x => x.Characteristics).ToList();
        var ap = doc.Modules.SelectMany(x => x.AxisPts).ToList();
        var axes = cs.SelectMany(x => x.AxisDescrs).ToList();

        ms.Count.Should().Be(965, "MEASUREMENT 总数基线（Task 1 已锁）");
        // FORMAT 对象级 2504 处的分布：965 + 1377 + 49 = 2391 在对象上，
        // 其余 112 在 AXIS_DESCR（T9b 已建强类型）。
        ms.Count(x => x.Format is { Length: > 0 }).Should().Be(965);
        cs.Count(x => x.Format is not null).Should().Be(1377);
        ap.Count(x => x.Format is { Length: > 0 }).Should().Be(49);
        // EXTENDED_LIMITS 1538 处的分布（T11 ledger：本任务钉死这个数）：
        // 1377 (CHARACTERISTIC) + 49 (AXIS_PTS) + 112 (AXIS_DESCR，仍在轴尾巴)。
        ms.Count(x => x.ExtUpperLimit is not null).Should().Be(0,
            "真机 MEASUREMENT 上没有 EXTENDED_LIMITS，字段只为合成样本与 wild 文件服务");
        cs.Count(x => x.ExtUpperLimit is not null).Should().Be(1377);
        ap.Count(x => x.ExtUpperLimit is not null).Should().Be(49);
        axes.Count(a => a.BodyTail.Any(t => t == "EXTENDED_LIMITS")).Should().Be(112);
        (cs.Count(x => x.ExtUpperLimit is not null) +
         ap.Count(x => x.ExtUpperLimit is not null) +
         axes.Count(a => a.BodyTail.Any(t => t == "EXTENDED_LIMITS")))
            .Should().Be(1538, "真机 EXTENDED_LIMITS 总数（brief/ledger 口径）");
        // READONLY / CAL_ACCESS 真机 0 处——Declared 分支只能用合成样本测。
        ms.Count(x => x.IsReadOnly == true).Should().Be(0);
        cs.Count(x => x.CalAccessKind is not null).Should().Be(0);
    }

    // ---- Step 2：人造最小样本 ----

    [Fact]
    public void Measurement_TypesFormatLimitsAndReadonly()
    {
        var m = Asap131Parser.ParseText(WithAttrs).Value!.Modules[0].Measurements.Single();
        m.ExtLowerLimit.Should().Be(-5);
        m.ExtUpperLimit.Should().Be(120);
        m.Format.Should().Be("%8.2");
        m.IsReadOnly.Should().BeTrue();
        m.BodyTail.Should().NotContain("FORMAT", "已建强类型的属性不得同时留在尾巴里");
    }

    [Fact]
    public void Characteristic_KeepsCalAccessVerbatimWithoutGuessingSemantics()
    {
        var c = Asap131Parser.ParseText(WithAttrs).Value!.Modules[0].Characteristics.Single();
        c.CalAccessKind.Should().Be("CAL_RDWR");
        c.CalAccessFlags.Should().Contain(new[] { "ECU_CALCULATION_NAME", "ECU_DEVICE_NAME" });
    }

    [Fact]
    public void AxisPts_TypesFormatAndExtendedLimits_PerCensus()
    {
        const string text =
            "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin AXIS_PTS ax1 \"c\" 0x900 IQ1 RL2 CM1 9 0 255 " +
            "EXTENDED_LIMITS -10 260 FORMAT \"%8.2\" /end AXIS_PTS " +
            "/end MODULE /end PROJECT\n";
        var a = Asap131Parser.ParseText(text).Value!.Modules[0].AxisPts.Single();
        a.ExtLowerLimit.Should().Be(-10);
        a.ExtUpperLimit.Should().Be(260);
        a.Format.Should().Be("%8.2");
        a.BodyTail.Should().NotContain("EXTENDED_LIMITS");
        a.BodyTail.Should().NotContain("FORMAT");
    }

    [Fact]
    public void Characteristic_TypesExtendedLimits_ReclaimingT9bTailSlot()
    {
        const string text =
            "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin CHARACTERISTIC c1 \"c\" VALUE RL1 0x8000 0 255 " +
            "EXTENDED_LIMITS -1 300 /end CHARACTERISTIC /end MODULE /end PROJECT\n";
        var c = Asap131Parser.ParseText(text).Value!.Modules[0].Characteristics.Single();
        c.ExtLowerLimit.Should().Be(-1);
        c.ExtUpperLimit.Should().Be(300);
        c.BodyTail.Should().NotContain("EXTENDED_LIMITS");
    }

    // ---- Step 4：writer 语义 emit（编辑路径）----

    [Fact]
    public void SemanticEmit_WritesTypedAttributes_InFrozenOrder()
    {
        var doc = Asap131Parser.ParseText(WithAttrs).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var text = sw.ToString();
        text.Should().Contain("EXTENDED_LIMITS -5 120 FORMAT \"%8.2\" READONLY");
        text.Should().Contain(" CAL_ACCESS CAL_RDWR ECU_CALCULATION_NAME ECU_DEVICE_NAME");
        // 重解析一致：语义 emit 不是单向转换。
        var again = Asap131Parser.ParseText(text).Value!;
        var m = again.Modules[0].Measurements.Single();
        m.Format.Should().Be("%8.2");
        m.ExtLowerLimit.Should().Be(-5);
        m.ExtUpperLimit.Should().Be(120);
        m.IsReadOnly.Should().BeTrue();
        var c = again.Modules[0].Characteristics.Single();
        c.CalAccessKind.Should().Be("CAL_RDWR");
    }

    // ---- Step 5：WithEditedAddress 之后 FORMAT/量程/READONLY 不再消失 ----

    [Fact]
    public void Edited_Measurement_KeepsTypedAttributes_AfterSemanticEmit()
    {
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var target = module.Measurements.Single(x => x.Name == "B2V_ST1_ChgMode");
        var edited = target.WithEditedAddress(0x1234, "0x1234");
        var sem = doc with
        {
            RawText = "",
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Measurements = m.Measurements.Select(x => x == target ? edited : x).ToList() }
                : m).ToList()
        };
        var sw = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(sem, sw);
        var reparsed = Asap131Parser.ParseText(sw.ToString()).Value!;
        var after = reparsed.Modules[0].Measurements.Single(x => x.Name == "B2V_ST1_ChgMode");
        after.Format.Should().Be(target.Format, "Task 11 遗留的『FORMAT 会永久消失』正解：强类型 emit，不是尾巴兜底");
        after.ExtUpperLimit.Should().Be(target.ExtUpperLimit);
        after.ExtLowerLimit.Should().Be(target.ExtLowerLimit);
        after.IsReadOnly.Should().Be(target.IsReadOnly);
    }

    // ---- 序列化（JSON+XML）往返 ----

    [Theory]
    [InlineData("json")]
    [InlineData("xml")]
    public void Serializer_RoundTrip_KeepsTypedObjectAttributes(string format)
    {
        var doc = Asap131Parser.ParseText(WithAttrs).Value!;
        var serializer = new A2lDocumentSerializer();
        var roundTripped = format == "json"
            ? serializer.DeserializeFromJson(serializer.SerializeToJson(doc))
            : serializer.DeserializeFromXml(serializer.SerializeToXml(doc));

        var m = roundTripped.Modules[0].Measurements.Single();
        m.Format.Should().Be("%8.2");
        m.ExtLowerLimit.Should().Be(-5);
        m.ExtUpperLimit.Should().Be(120);
        m.IsReadOnly.Should().BeTrue();
        var c = roundTripped.Modules[0].Characteristics.Single();
        c.CalAccessKind.Should().Be("CAL_RDWR");
        c.CalAccessFlags.Should().Contain(new[] { "ECU_CALCULATION_NAME", "ECU_DEVICE_NAME" });
    }

    [Theory]
    [InlineData("json")]
    [InlineData("xml")]
    public void Serializer_RoundTrip_KeepsAxisPtsTypedAttributes(string format)
    {
        const string text =
            "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin AXIS_PTS ax1 \"c\" 0x900 IQ1 RL2 CM1 9 0 255 " +
            "EXTENDED_LIMITS -10 260 FORMAT \"%8.2\" /end AXIS_PTS " +
            "/end MODULE /end PROJECT\n";
        var doc = Asap131Parser.ParseText(text).Value!;
        var serializer = new A2lDocumentSerializer();
        var roundTripped = format == "json"
            ? serializer.DeserializeFromJson(serializer.SerializeToJson(doc))
            : serializer.DeserializeFromXml(serializer.SerializeToXml(doc));
        var a = roundTripped.Modules[0].AxisPts.Single();
        a.Format.Should().Be("%8.2");
        a.ExtLowerLimit.Should().Be(-10);
        a.ExtUpperLimit.Should().Be(260);
    }

    // ---- Fix round 1：review 三条（IMPORTANT-1 / MINOR-1）----

    [Fact]
    public void Measurement_CalAccess_IsPreservedVerbatim_NotSilentlyDropped()
    {
        const string text =
            "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin MEASUREMENT m1 \"c\" UWORD CM1 0 0 0 100 " +
            "CAL_ACCESS CAL_RDWR ECU_CALCULATION_NAME ECU_DEVICE_NAME /end MEASUREMENT " +
            "/end MODULE /end PROJECT\n";
        var doc = Asap131Parser.ParseText(text).Value!;
        var m = doc.Modules[0].Measurements.Single();
        // MEASUREMENT 没有 CAL_ACCESS 字段——必须进尾巴，不得凭空消失。
        m.BodyTail.Should().Contain("CAL_ACCESS CAL_RDWR ECU_CALCULATION_NAME ECU_DEVICE_NAME");

        // 语义 emit 原样带出，且重解析稳定（emit→parse→emit 二次一致）。
        var doc1 = doc with { RawText = "", HasSemanticEdits = true };
        var sw1 = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(doc1, sw1);
        sw1.ToString().Should().Contain("CAL_ACCESS CAL_RDWR ECU_CALCULATION_NAME ECU_DEVICE_NAME");

        var again = Asap131Parser.ParseText(sw1.ToString()).Value!;
        var sw2 = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(again with { RawText = "", HasSemanticEdits = true }, sw2);
        sw2.ToString().Should().Contain("CAL_ACCESS CAL_RDWR ECU_CALCULATION_NAME ECU_DEVICE_NAME");
    }

    [Fact]
    public void Measurement_ExtendedLimits_HalfParse_StaysVerbatim_NoFabricatedZero()
    {
        const string text =
            "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin MEASUREMENT m1 \"c\" UWORD CM1 0 0 0 100 " +
            "EXTENDED_LIMITS -5 INF /end MEASUREMENT /end MODULE /end PROJECT\n";
        var doc = Asap131Parser.ParseText(text).Value!;
        var m = doc.Modules[0].Measurements.Single();
        // 部分解析不上强类型，避免 emit 把 INF 重写成 "0"。
        m.ExtLowerLimit.Should().BeNull();
        m.ExtUpperLimit.Should().BeNull();
        m.BodyTail.Should().Contain("EXTENDED_LIMITS").And.Contain("-5").And.Contain("INF");

        var sw = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(doc with { RawText = "", HasSemanticEdits = true }, sw);
        sw.ToString().Should().Contain("EXTENDED_LIMITS -5 INF", "原文必须 verbatim 保真");
        sw.ToString().Should().NotContain("EXTENDED_LIMITS -5 0", "不许凭空补 0");
    }
    // ---- 真机抽查：MEASUREMENT 的 FORMAT 不再依赖 SourceText/BodyTail ----

    [Fact]
    public void RealSample_Measurement_FormatIsTyped_AndNotInTail()
    {
        var m = SampleFiles.LoadReal().Modules
            .SelectMany(x => x.Measurements).Single(x => x.Name == "B2V_ST1_ChgMode");
        m.Format.Should().Be("%3.0");
        m.BodyTail.Should().NotContain("FORMAT");
    }
}
