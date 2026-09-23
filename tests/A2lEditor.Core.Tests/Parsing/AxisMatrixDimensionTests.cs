using System.IO;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// <summary>
/// S1-T9b: AXIS_DESCR 归属 + MATRIX_DIM——145 个标定对象（82 CURVE + 48 VAL_BLK
/// + 15 MAP）的解码长度来源（spec §5.6 第 5、6 条）。
/// 普查结论（2026-09-22，真机 App_merge_INCA.a2l，已回写 spec §15）：
///   - 112 个 /begin AXIS_DESCR 全部内嵌（97 个对象：CURVE 82x1、MAP 15x2），
///     attribute 112/112 都是 COM_AXIS，每个都带 EXTENDED_LIMITS/DEPOSIT/FORMAT/AXIS_PTS_REF；
///   - MATRIX_DIM 148 处 = CHARACTERISTIC 内 48（全部 VAL_BLK）+ MEASUREMENT 内 100；
///     MAP 没有 MATRIX_DIM（brief 预估"VAL_BLK/MAP 人人有"与实测不符，期望值已按
///     实测对齐——MAP 元素数由两轴点数相乘而来）；维度全部 n 1 1。
/// </summary>
public class AxisMatrixDimensionTests
{
    private const string CurveWithAxis =
        "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
        "/begin COMPU_METHOD cm \"\" RAT_FUNC \"%10.4\" \"degC\" COEFFS 0 1 0 0 0 1 /end COMPU_METHOD " +
        "/begin RECORD_LAYOUT rl FNC_VALUES 1 FLOAT32_IEEE ROW_DIR DIRECT /end RECORD_LAYOUT " +
        "/begin CHARACTERISTIC c1 \"c\" CURVE rl 0x100 0 -40 150 " +
        "  MATRIX_DIM 9 1 1 FORMAT \"%8.6\" " +
        "  /begin AXIS_DESCR COM_AXIS NO_INPUT_QUANTITY cm 9 -40 150 " +
        "    EXTENDED_LIMITS -40 150 DEPOSIT ABSOLUTE FORMAT \"%8.6\" AXIS_PTS_REF ax1 " +
        "  /end AXIS_DESCR " +
        "/end CHARACTERISTIC /end MODULE /end PROJECT\n";

    [Fact]
    public void AxisDescr_BelongsToItsCharacteristic_NotTheModule()
    {
        var doc = Asap131Parser.ParseText(CurveWithAxis).Value!;
        var m = doc.Modules[0];
        m.AxisDescr.Should().BeEmpty("模块级不该捡到轴");
        var c = m.Characteristics.Single();
        c.AxisDescrs.Should().HaveCount(1);
        var a = c.AxisDescrs[0];
        a.Attribute.Should().Be("COM_AXIS");
        a.MaxNumberOfAxisPoints.Should().Be(9);          // 长度来源：9 × 4 字节 = 36
        a.AxisPtsRef.Should().Be("ax1");
        a.Deposit.Should().Be("ABSOLUTE");
        a.Format.Should().Be("%8.6");
        c.MatrixDim.Should().Equal(9u, 1u, 1u);
        c.Format.Should().Be("%8.6");                     // Task 11b 的属性口子，本任务先保证不被吃丢
    }

    [Fact]
    public void Census_AxisAndMatrixShapes()
    {
        var doc = SampleFiles.LoadReal();
        var cs = doc.Modules.SelectMany(m => m.Characteristics).ToList();
        cs.Count(c => c.Type == "CURVE").Should().Be(82);
        cs.Count(c => c.Type == "MAP").Should().Be(15);
        cs.Count(c => c.Type == "VAL_BLK").Should().Be(48);
        cs.Where(c => c.Type == "MAP").All(c => c.AxisDescrs.Count == 2).Should().BeTrue();
        cs.Where(c => c.Type == "CURVE").All(c => c.AxisDescrs.Count == 1).Should().BeTrue();
        cs.Sum(c => c.AxisDescrs.Count).Should().Be(112);
        cs.SelectMany(c => c.AxisDescrs).All(a => a.Attribute == "COM_AXIS")
            .Should().BeTrue("普查实测：112/112 都是 COM_AXIS");
        cs.Where(c => c.Type == "VAL_BLK").All(c => c.MatrixDim is { Length: > 0 })
            .Should().BeTrue("VAL_BLK 的元素数唯一来源");
        cs.Where(c => c.Type == "MAP").All(c => c.MatrixDim is null)
            .Should().BeTrue("普查实测修正：真机 MAP 没有 MATRIX_DIM，元素数由两轴点数相乘");
        cs.Count(c => c.MatrixDim is { Length: > 0 }).Should().Be(48,
            "MATRIX_DIM 148 处中 48 在 CHARACTERISTIC（全 VAL_BLK）、100 在 MEASUREMENT（Task 11b 口）");
        cs.Where(c => c.MatrixDim is { } d && d.Length > 1).All(c => c.MatrixDim![1..].All(x => x == 1))
            .Should().BeTrue("真机最多 2 维（实测全部 n 1 1）");
        doc.Modules.Sum(m => m.AxisDescr.Count).Should().Be(0, "轴不该挂在模块上");

        // 轴三字段都进了模型——Task 21/23 的解码与快照来源。
        var axes = cs.SelectMany(c => c.AxisDescrs).ToList();
        axes.All(a => a.Deposit == "ABSOLUTE").Should().BeTrue();
        axes.All(a => !string.IsNullOrEmpty(a.AxisPtsRef)).Should().BeTrue();
        axes.All(a => !string.IsNullOrEmpty(a.Format)).Should().BeTrue();
    }

    [Fact]
    public void RealSample_CharFormat_IsCapturedForLaterContract()
    {
        var doc = SampleFiles.LoadReal();
        var cs = doc.Modules.SelectMany(m => m.Characteristics).ToList();
        cs.Count(c => c.Format is not null).Should().BeGreaterThan(0,
            "对象级 FORMAT 真机 2504 处，CHARACTERISTIC 口不能吃丢");
    }

    // ---- 往返与保真（语义 emit 路径，RawText 清空后 Writer 重写） ----

    [Fact]
    public void SemanticEmit_KeepsMatrixDimAxesAndFormat_RoundTrips()
    {
        var doc = Asap131Parser.ParseText(CurveWithAxis).Value! with { RawText = "" };

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var output = sw.ToString();

        output.Should().Contain("MATRIX_DIM 9 1 1");
        output.Should().Contain("DEPOSIT ABSOLUTE");
        output.Should().Contain("AXIS_PTS_REF ax1");
        output.Should().Contain("/end AXIS_DESCR");

        var reparsed = Asap131Parser.ParseText(output).Value!;
        var c = reparsed.Modules[0].Characteristics.Single();
        c.MatrixDim.Should().Equal(9u, 1u, 1u);
        c.Format.Should().Be("%8.6");
        var a = c.AxisDescrs.Single();
        a.Attribute.Should().Be("COM_AXIS");
        a.MaxNumberOfAxisPoints.Should().Be(9);
        a.AxisPtsRef.Should().Be("ax1");
        a.Deposit.Should().Be("ABSOLUTE");
        a.Format.Should().Be("%8.6");
    }

    [Fact]
    public void SemanticEmit_PreservesUnmodeledTailTokensAndBlocks()
    {
        const string text =
            "ASAP2_VERSION 1 31\n/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin CHARACTERISTIC c1 \"c\" VAL_BLK rl 0x100 0 255 " +
            "  EXTENDED_LIMITS 0 255 " +
            "  /begin IF_DATA 0x1234\n  DA_BLOCK \"XCP\" 1 2\n  /end IF_DATA " +
            "/end CHARACTERISTIC /end MODULE /end PROJECT\n";
        var result = Asap131Parser.ParseText(text);
        var doc = result.Value! with { RawText = "" };

        // 未建模 token/子块进尾巴 + 提醒，绝不静默吃。
        result.Errors.Should().Contain(e =>
            e.Severity == ErrorSeverity.Warning && e.Message.Contains("IF_DATA"));
        var c = doc.Modules[0].Characteristics.Single();
        // S1-T11b: EXTENDED_LIMITS 已建强类型——不再落尾巴，语义 emit 照常带出。
        c.ExtLowerLimit.Should().Be(0);
        c.ExtUpperLimit.Should().Be(255);
        c.BodyTail.Should().NotContain("EXTENDED_LIMITS");
        c.BodyTail.Should().Contain(t => t.StartsWith("/begin IF_DATA") && t.Contains("/end IF_DATA"));

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var output = sw.ToString();
        output.Should().Contain("EXTENDED_LIMITS 0 255");
        output.Should().Contain("/begin IF_DATA 0x1234");
        output.Should().Contain("DA_BLOCK \"XCP\" 1 2");
        output.Should().Contain("/end IF_DATA");
    }

    [Fact]
    public void Serializer_XmlAndJson_PreserveAxisAttributionAndMatrixDim()
    {
        var doc = Asap131Parser.ParseText(CurveWithAxis).Value!;
        var serializer = new A2lDocumentSerializer();

        var xml = serializer.SerializeToXml(doc);
        var fromXml = serializer.DeserializeFromXml(xml);
        var cXml = fromXml.Modules[0].Characteristics.Single();
        cXml.AxisDescrs.Should().HaveCount(1);
        cXml.AxisDescrs[0].AxisPtsRef.Should().Be("ax1");
        cXml.AxisDescrs[0].Deposit.Should().Be("ABSOLUTE");
        cXml.AxisDescrs[0].Format.Should().Be("%8.6");
        cXml.MatrixDim.Should().Equal(9u, 1u, 1u);
        cXml.Format.Should().Be("%8.6");

        var json = serializer.SerializeToJson(doc);
        var fromJson = serializer.DeserializeFromJson(json);
        var cJson = fromJson.Modules[0].Characteristics.Single();
        cJson.AxisDescrs.Should().HaveCount(1);
        cJson.AxisDescrs[0].AxisPtsRef.Should().Be("ax1");
        cJson.MatrixDim.Should().Equal(9u, 1u, 1u);
        cJson.Format.Should().Be("%8.6");
    }

    [Fact]
    public void Serializer_Xml_PreservesBodyTail()
    {
        const string text =
            "/begin PROJECT p \"\" /begin MODULE m \"\" " +
            "/begin CHARACTERISTIC c1 \"c\" VALUE rl 0x100 0 255 " +
            "  EXTENDED_LIMITS 0 255 " +
            "/end CHARACTERISTIC /end MODULE /end PROJECT\n";
        var doc = Asap131Parser.ParseText(text).Value!;
        var serializer = new A2lDocumentSerializer();

        var back = serializer.DeserializeFromXml(serializer.SerializeToXml(doc));
        var c = back.Modules[0].Characteristics.Single();
        // S1-T11b: EXTENDED_LIMITS 建强类型后随 XML 往返，不再进 BodyTail。
        c.ExtLowerLimit.Should().Be(0);
        c.ExtUpperLimit.Should().Be(255);
        c.BodyTail.Should().NotContain("EXTENDED_LIMITS");
    }
}
