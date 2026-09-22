using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// 换算类型是词法器关键字（RAT_FUNC/IDENTICAL/TAB_VERB/…），不是标识符。
/// 旧代码只认标识符 ⇒ 类型/格式/单位/系数全空且不报警（spec §5.1 的实情）。
public class CompuMethodHeaderTests
{
    private const string Forms =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_Bool \"Q = V\"\n  RAT_FUNC \"%1.0\" \"-\"\n  COEFFS 0 1 0 0 0 1\n/end COMPU_METHOD\n" +
        "/begin COMPU_METHOD CM_Id\n  IDENTICAL \"%d\" \"rad\"\n/end COMPU_METHOD\n" +
        "/begin COMPU_METHOD\n  CM_Tab \"Q = V\"\n  TAB_VERB \"%x\" \"-\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    [Theory]
    [InlineData("CM_Bool", "RAT_FUNC", "%1.0", "-")]
    [InlineData("CM_Id", "IDENTICAL", "%d", "rad")]
    [InlineData("CM_Tab", "TAB_VERB", "%x", "-")]
    public void Header_Fills_WhateverTheLineBreaks(string name, string type, string fmt, string unit)
    {
        var cm = Asap131Parser.ParseText(Forms).Value!.Modules[0].CompuMethods.Single(c => c.Name == name);
        cm.ConversionType.Should().Be(type);
        cm.Format.Should().Be(fmt);
        cm.Unit.Should().Be(unit);
    }

    [Fact]
    public void Coeffs_RatFunc_ReadAllSix()
    {
        var cm = Asap131Parser.ParseText(Forms).Value!.Modules[0].CompuMethods.Single(c => c.Name == "CM_Bool");
        cm.Conversion.Should().Be(new RatFuncConversion(0, 1, 0, 0, 0, 1),
            "S1-T20：COEFFS 0 1 0 0 0 1 按 ASAP2 标准序入模为恒等 RatFuncConversion");
    }

    [Fact]
    public void RealSample_AllCompuMethods_HaveRealHeader()
    {
        var all = SampleFiles.LoadReal().Modules.SelectMany(m => m.CompuMethods).ToList();
        all.Should().HaveCount(195);
        all.Count(c => c.ConversionType == "RAT_FUNC").Should().Be(195,
            "spec §5.4：本样本 195 个全是 RAT_FUNC + 恒等系数");
        all.Count(c => c.Format.Length == 0).Should().Be(0);
        all.Count(c => c.Conversion is not RatFuncConversion).Should().Be(0,
            "spec §5.4：本样本 195 个全是 RAT_FUNC");
        all.Count(c => !(c.Conversion is RatFuncConversion r && r == new RatFuncConversion(0, 1, 0, 0, 0, 1))).Should().Be(0,
            "恒等 ⇒ 换算必为 RatFuncConversion(0,1,0,0,0,1)；退化值就是 Task 8 之前的病");
    }

    [Fact]
    public void MalformedHead_DoesNotSwallowBlockBoundary()
    {
        // /end-guard：畸形头部（type 缺失）绝不能把 /end 吃进 type 槽，
        // 否则 body 循环吞掉外层块边界，后随块整块消失且零警告。
        var text =
            "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin COMPU_METHOD CM \"d\"\n/end COMPU_METHOD\n" +
            "/begin COMPU_METHOD CM2 \"d2\"\n  IDENTICAL \"%d\" \"-\"\n/end COMPU_METHOD\n" +
            "/end MODULE\n/end PROJECT\n";
        var cms = Asap131Parser.ParseText(text).Value!.Modules[0].CompuMethods;
        cms.Single(c => c.Name == "CM").ConversionType.Should().Be("");
        var cm2 = cms.Single(c => c.Name == "CM2");
        cm2.ConversionType.Should().Be("IDENTICAL");
        cm2.Format.Should().Be("%d");
    }

    [Fact]
    public void BmsModelSample_CompuMethods_AlsoFilled()
    {
        var all = A2lDocument.LoadFromFile("samples/BmsModel.a2l")
            .Modules.SelectMany(m => m.CompuMethods).ToList();
        all.Should().NotBeEmpty();
        all.Count(c => string.IsNullOrEmpty(c.ConversionType)).Should().Be(0);
    }
}


