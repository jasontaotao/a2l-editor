using System.IO;
using A2lEditor.Core;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Layout;

/// <summary>
/// S1-T23：人造第二基线样本（samples/ConversionBaseline.a2l，spec §5.4 第二基线）。
/// 真机样本 195 个 COMPU_METHOD 全恒等，换算链路只有这份样本测得到；文件头注释
/// 写明人造身份。T11b 三分支（FORMAT/EXTENDED_LIMITS/READONLY/CAL_ACCESS）与
/// 0x0 地址对象也由它承载（真机对应分支 0 处）。
/// </summary>
public class RealSecondBaselineTests
{
    private const string SamplePath = "samples/ConversionBaseline.a2l";

    private static A2lDocument Doc() => A2lDocument.LoadFromFile(SamplePath);

    private static ValueContract ContractOf(A2lDocument doc, string name) =>
        Asap2PackageApi.Contracts(doc)[name];

    // ------------------------------------------------------------------
    // 样本健康：全量解析 + Writer 往返保真（brief Step 1 验收前提）
    // ------------------------------------------------------------------

    [Fact]
    public void SecondBaseline_Parses_AllObjects_WithoutWarnings()
    {
        var result = Asap2PackageApi.ParseFile(SamplePath);
        result.Value.Should().NotBeNull();
        result.Errors.Should().ContainSingle("唯一的预期告警是 TAB_INH 未建模（spec §5.3-3，T20 同口径）");
        result.Errors[0].Message.Should().Contain("TAB_INH");

        var doc = result.Value!;
        doc.Modules.Should().HaveCount(1);
        var mod = doc.Modules[0];
        mod.Measurements.Select(m => m.Name).Should().Equal("LiveMeas", "LiveF32", "RoMeas", "ZeroMeas");
        mod.Characteristics.Select(c => c.Name).Should().Equal("ScaledFloat", "TextDisplay", "TabInhObj", "ZeroChar");
        mod.AxisPts.Select(a => a.Name).Should().Equal("ZeroAxis");
        mod.CompuMethods.Should().HaveCount(5);
        doc.ModCommon!.BodyTail.Should().Contain("ALIGNMENT_FLOAT32_IEEE 4",
            "对齐项未建模但必须原样保真——有填充的反例不能丢");
    }

    [Fact]
    public void SecondBaseline_Writer_SemanticRoundTrip_KeepsEverything()
    {
        var doc = Doc() with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var reparsed = Asap131Parser.ParseText(sw.ToString()).Value!;

        var mod = doc.Modules[0];
        var back = reparsed.Modules[0];
        back.Measurements.Should().HaveCount(mod.Measurements.Count);
        back.Characteristics.Should().HaveCount(mod.Characteristics.Count);
        back.AxisPts.Should().HaveCount(mod.AxisPts.Count);
        back.CompuMethods.Select(c => c.Conversion)
            .Should().Equal(mod.CompuMethods.Select(c => c.Conversion), "换算代数逐块结构相等");
        back.Characteristics.Single(c => c.Name == "ScaledFloat").ExtUpperLimit.Should().Be(60.0);
        back.Characteristics.Single(c => c.Name == "ScaledFloat").Format.Should().Be("%8.2");
        back.Characteristics.Single(c => c.Name == "ScaledFloat").CalAccessKind.Should().Be("CAL_RDWR");
        back.Measurements.Single(m => m.Name == "RoMeas").IsReadOnly.Should().BeTrue();
    }

    // ------------------------------------------------------------------
    // 非恒等换算链（真机测不到的分支）
    // ------------------------------------------------------------------

    [Fact]
    public void SecondBaseline_Exercise_NonIdentity_Conversions()
    {
        var doc = Doc();
        var scaled = ContractOf(doc, "ScaledFloat");
        scaled.DataType.Should().Be(A2lDataType.UBYTE);
        scaled.BigEndian.Should().BeFalse("MOD_COMMON 是 MSB_LAST");
        scaled.Decode(new byte[] { 0x64, 0, 0, 0 }).Should().BeApproximately(42.0, 1e-6);
        scaled.Unit.Should().Be("V");
        scaled.Format.Should().Be("%8.2");
        scaled.ExtUpperLimit.Should().Be(60.0, "EXTENDED_LIMITS 与内嵌 LIMITS 不同值才算测到");
        scaled.ExtLowerLimit.Should().Be(5.0);
        scaled.UpperLimit.Should().Be(255.0);

        // RAT_FUNC phys = (x+320)/(10x+1)：有实根，双向可测（T20 标准序）
        var rat = ContractOf(doc, "LiveMeas");
        rat.Decode(new byte[] { 0 }).Should().BeApproximately(320.0, 1e-9);
        rat.Decode(new byte[] { 10 }).Should().BeApproximately(330.0 / 101.0, 1e-9);
        var buf = new byte[1];
        rat.Encode(330.0 / 101.0, buf);
        buf[0].Should().Be(10, "InverseRatFunc 反解回原 raw");

        // COEFFS_LINEAR 恰 2 数：T20 修复分支的独立锚点
        var lin = ContractOf(doc, "ZeroMeas");
        lin.Decode(new byte[] { 5 }).Should().BeApproximately(11.0, 1e-9);

        // TAB_VERB 文字表走 DecodeText
        ContractOf(doc, "TextDisplay").DecodeText(new byte[] { 1 }).Should().Be("charge");
    }

    [Fact]
    public void SecondBaseline_Form_Decodes_LittleEndian_Float32()
    {
        // MOD_COMMON MSB_LAST ⇔ 小端：100.0f 的小端字节是 {0,0,0xC8,0x42} → 100*0.1+32 = 42
        var c = ContractOf(Doc(), "LiveF32");
        c.DataType.Should().Be(A2lDataType.FLOAT32_IEEE);
        c.Decode(new byte[] { 0x00, 0x00, 0xC8, 0x42 }).Should().BeApproximately(42.0, 1e-6);
    }

    [Fact]
    public void SecondBaseline_TabInh_Reports_ConversionUnsupported_NeverIdentity()
    {
        // brief 测试把该断言挂在 ScaledFloat 上，但 TAB_INH 属于 TabInhObj 的换算——
        // 按对象归属落（报告已记录该裁决）。
        var c = ContractOf(Doc(), "TabInhObj");
        c.Conversion.Should().BeOfType<UnsupportedConversion>().Which.Keyword.Should().Be("TAB_INH");
        c.Notes.Should().Contain(n => n.Cause == MissingCause.ConversionUnsupported,
            "TAB_INH 本轮不建——必须报出来而不是当成恒等");
        var act = () => c.Decode(new byte[] { 0 });
        act.Should().Throw<DecodeException>().Which.Cause.Should().Be(MissingCause.ConversionUnsupported);
    }

    // ------------------------------------------------------------------
    // T11b 三分支：真机 0 处，只能在这里验
    // ------------------------------------------------------------------

    [Fact]
    public void SecondBaseline_Declared_Access_Both_Directions()
    {
        var doc = Doc();
        var ro = ContractOf(doc, "RoMeas");
        ro.AccessSource.Should().Be(AccessSource.Declared);
        ro.IsWritable.Should().BeFalse();

        var rw = ContractOf(doc, "ScaledFloat");
        rw.AccessSource.Should().Be(AccessSource.Declared, "CAL_ACCESS 是显式声明，不是类别推断");
        rw.IsWritable.Should().BeTrue("CAL_RDWR 即声明可读写");
    }

    // ------------------------------------------------------------------
    // 0x0 地址对象：不拿 0 当合法地址（spec §11.6）
    // ------------------------------------------------------------------

    [Fact]
    public void SecondBaseline_ZeroAddress_Objects_AreNotLocatable()
    {
        var doc = Doc();
        foreach (var name in new[] { "ZeroMeas", "ZeroChar", "ZeroAxis" })
        {
            var c = ContractOf(doc, name);
            c.Segments.Should().BeEmpty($"'{name}' 的 0x0 不是合法地址");
            c.Notes.Should().Contain(n => n.Cause == MissingCause.SegmentMissing);
        }
    }

    [Fact]
    public void Zero_Address_Objects_Are_Warned_Not_Filled()
    {
        // spec §11.6：真机恰有 5 个 0x0 地址对象（§4.6 普查实测，全在 CHARACTERISTIC 上）
        Asap2PackageApi.CollectCrossChecks(SampleFiles.LoadReal())
            .Count(n => n.Kind == CrossCheckKind.MissingAddress).Should().Be(5);
        // 人造基线里是 3 个（ZeroMeas/ZeroChar/ZeroAxis）
        Asap2PackageApi.CollectCrossChecks(Doc())
            .Count(n => n.Kind == CrossCheckKind.MissingAddress).Should().Be(3);
    }
}
