using System.IO;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Model;

/// S1-T20：COMPU_METHOD 从 CoeffA..F 槽位换成 CompuConversion 多态代数。
/// 公式口径（brief 公式与其自带测试互相矛盾、且与真机恒等系数冲突，已裁决按
/// ASAP2 标准 phys = (A·x²+B·x+C)/(D·x²+E·x+F)）：恒等 `COEFFS 0 1 0 0 0 1`
/// 必须得 phys=x，x/10 = `COEFFS 0 1 0 0 0 10`。
public class CompuConversionTests
{
    private const string TabVerbBare =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_St \"Q = V\"\n  TAB_VERB \"%d\" \"-\"\n" +
        "  3 0 \"idle\" 1 \"charge\" 2 \"discharge\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private const string TabVerbPrefixed =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_P \"Q = V\"\n  TAB_VERB \"%d\" \"-\"\n" +
        "  COEFFS 3 0 \"idle\" 1 \"charge\" 2 \"discharge\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private const string TabNoIntpBody =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_N \"Q = V\"\n  TAB_NOINTP \"%d\" \"-\"\n" +
        "  2 5 \"off\" 9 \"on\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private const string TabInhBody =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_I \"Q = V\"\n  TAB_INH \"%d\" \"-\"\n" +
        "  2 1 \"a\" 2 \"b\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private const string FormBody =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_F \"Q = V\"\n  FORM \"%6.3\" \"degC\"\n" +
        "  FORM \"%f * 0.1 + 32\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private static string CompuMethodWith(string type, string bodyLine) =>
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        $"/begin COMPU_METHOD CM_X \"Q = V\"\n  {type} \"%6.3\" \"x\"\n" +
        $"  {bodyLine}\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    // ------------------------------------------------------------------
    // RatFuncConversion：双向换算（brief 骨架测试，系数按 ASAP2 标准序修正）
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(10.0, 1.0)]
    [InlineData(255.0, 25.5)]      // phys = x/10 ⇔ COEFFS 0 1 0 0 0 10
    public void RatFunc_NonIdentity_ConvertsBothWays(double raw, double phys)
    {
        var c = new RatFuncConversion(a: 0, b: 1, c: 0, d: 0, e: 0, f: 10);
        CompuFormula.RatFunc(raw, c).Should().BeApproximately(phys, 1e-9);
        CompuFormula.InverseRatFunc(phys, c).Should().BeApproximately(raw, 1e-9);
    }

    [Fact]
    public void RatFunc_IdentityCoeffs_MeanIdentity()
    {
        var c = new RatFuncConversion(0, 1, 0, 0, 0, 1);
        CompuFormula.RatFunc(123.4, c).Should().BeApproximately(123.4, 1e-9);
        CompuFormula.InverseRatFunc(123.4, c).Should().BeApproximately(123.4, 1e-9);
    }

    // ------------------------------------------------------------------
    // §4.8 不说谎：退化换算必须报，不得静默返回 0
    // ------------------------------------------------------------------

    [Fact]
    public void Zero_Coeffs_From_A_Broken_File_Is_Unsupported_Not_Silent_Zero()
    {
        // 真机 Task 8 之前那种全 0 情形：分子分母全 0 ⇒ 不可换算，必须报，不得返回 0
        var r = Asap131Parser.ParseText(CompuMethodWith("RAT_FUNC", "COEFFS 0 0 0 0 0 0"));
        r.Errors.Should().Contain(e => e.Message.Contains("degenerate"));
        r.Value!.Modules[0].CompuMethods[0].Conversion
            .Should().BeOfType<UnsupportedConversion>("§4.8：退化换算不得伪装成可用换算");
    }

    [Fact]
    public void Denominator_Identically_Zero_Is_Degenerate()
    {
        // D=E=F=0 ⇒ 分母恒 0（除零），无论分子取值
        var r = Asap131Parser.ParseText(CompuMethodWith("RAT_FUNC", "COEFFS 1 2 3 0 0 0"));
        r.Errors.Should().Contain(e => e.Message.Contains("degenerate"));
    }

    [Fact]
    public void Numerator_Identically_Zero_Is_Degenerate()
    {
        // A=B=C=0 ⇒ phys ≡ 0——正是"静默返 0"病灶本身，按退化报
        var r = Asap131Parser.ParseText(CompuMethodWith("RAT_FUNC", "COEFFS 0 0 0 0 0 5"));
        r.Errors.Should().Contain(e => e.Message.Contains("degenerate"));
    }

    // ------------------------------------------------------------------
    // F1 fix：COEFFS_LINEAR 残缺/超量的 §4.8 防线
    // ------------------------------------------------------------------

    [Fact]
    public void CoeffsLinear_NoNumbers_Is_Degenerate_Not_Silent_Zero()
    {
        var r = Asap131Parser.ParseText(CompuMethodWith("LINEAR", "COEFFS_LINEAR"));
        r.Errors.Should().Contain(e => e.Message.Contains("degenerate"));
        r.Value!.Modules[0].CompuMethods[0].Conversion.Should().BeOfType<UnsupportedConversion>();
    }

    [Fact]
    public void CoeffsLinear_OneNumber_Is_Degenerate_Not_FakeZeroB()
    {
        var r = Asap131Parser.ParseText(CompuMethodWith("LINEAR", "COEFFS_LINEAR 2.5"));
        r.Errors.Should().Contain(e => e.Message.Contains("degenerate"),
            "残缺 COEFFS_LINEAR 静默补 (2.5, 0) 就是伪造换算（§4.8）");
        r.Value!.Modules[0].CompuMethods[0].Conversion.Should().BeOfType<UnsupportedConversion>();
    }

    [Fact]
    public void CoeffsLinear_ExcessNumbers_Go_To_Tail_Not_Silently_Dropped()
    {
        // 只消费 2 个，剩余 4 个数字必须进"未消费尾"，绝不静默丢（评审 F1.2）
        var r = Asap131Parser.ParseText(CompuMethodWith("LINEAR", "COEFFS_LINEAR 1 2 3 4 5 6"));
        var cm = r.Value!.Modules[0].CompuMethods[0];
        cm.Conversion.Should().Be(new CoeffsLinearConversion(1, 2));
        cm.UnsupportedBody.Should().NotBeNull();
        cm.UnsupportedBody.Should().Contain("3 4 5 6");
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("not modelled"));
    }

    // ------------------------------------------------------------------
    // F2 fix：InverseRatFunc 二次分支行为钉死（双根歧义按量程裁剪 parked S5）
    // ------------------------------------------------------------------

    [Fact]
    public void InverseRatFunc_Quadratic_TieBreak_TakesStableRoot()
    {
        // phys = x²（COEFFS 1 0 0 0 0 1）：phys=4 ⇒ 双根 ±2，|r1|==|r2| 平手
        // 取先算的数值稳定根 −2——用测试钉死，消歧按量程裁剪留给 S5。
        var c = new RatFuncConversion(1, 0, 0, 0, 0, 1);
        CompuFormula.InverseRatFunc(4, c).Should().BeApproximately(-2, 1e-9);
    }

    // ------------------------------------------------------------------
    // TAB_VERB / TAB_NOINTP：表体入模 + 写回往返
    // ------------------------------------------------------------------

    [Fact]
    public void TabVerb_Table_Is_Modelled_And_Survives_Round_Trip()
    {
        var doc = Asap131Parser.ParseText(TabVerbBare).Value!;
        var cm = doc.Modules[0].CompuMethods[0];
        var table = cm.Conversion.Should().BeOfType<TabVerbConversion>().Subject;
        table.NoInterpolation.Should().BeFalse();
        table.Points.Should().Equal(
            new CompuAxisPoint(0, "idle"), new CompuAxisPoint(1, "charge"), new CompuAxisPoint(2, "discharge"));
        cm.UnsupportedBody.Should().BeNull("表体已入模，Task 10 报警必须消失");

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc with { RawText = "", HasSemanticEdits = true }, sw);
        sw.ToString().Should().Contain("\"charge\"");
    }

    [Fact]
    public void TabVerb_CoeffsPrefixedCount_Also_Parsed()
    {
        var doc = Asap131Parser.ParseText(TabVerbPrefixed).Value!;
        var table = doc.Modules[0].CompuMethods[0].Conversion.Should().BeOfType<TabVerbConversion>().Subject;
        table.Points.Should().Equal(
            new CompuAxisPoint(0, "idle"), new CompuAxisPoint(1, "charge"), new CompuAxisPoint(2, "discharge"));
    }

    [Fact]
    public void TabNoIntp_Is_TabVerb_With_NoInterpolation_True()
    {
        var doc = Asap131Parser.ParseText(TabNoIntpBody).Value!;
        var table = doc.Modules[0].CompuMethods[0].Conversion.Should().BeOfType<TabVerbConversion>().Subject;
        table.NoInterpolation.Should().BeTrue();
        table.Points.Should().Equal(new CompuAxisPoint(5, "off"), new CompuAxisPoint(9, "on"));
    }

    [Fact]
    public void TabVerb_Structured_Emit_Survives_Reparse()
    {
        var doc = Asap131Parser.ParseText(TabVerbBare).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var reread = Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0];
        reread.Conversion.Should().Be(doc.Modules[0].CompuMethods[0].Conversion,
            "结构化写回后重解析必须得到相等的表（record 结构相等，含逐点内容）");
        reread.UnsupportedBody.Should().BeNull();
    }

    // ------------------------------------------------------------------
    // TAB_INH：本轮不建语义（spec §5.3-3/§5.5-3）——UnsupportedConversion 承载 +
    // 原样保真 + 报提醒，绝不静默丢表体
    // ------------------------------------------------------------------

    [Fact]
    public void TabInh_Is_Unsupported_Preserved_And_Warned()
    {
        var r = Asap131Parser.ParseText(TabInhBody);
        var cm = r.Value!.Modules[0].CompuMethods[0];
        var unsup = cm.Conversion.Should().BeOfType<UnsupportedConversion>().Subject;
        unsup.Keyword.Should().Be("TAB_INH");
        unsup.RawBody.Should().Contain("\"a\"");
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("TAB_INH"), "spec §5.3-3：未支持的方法要报提醒");

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(r.Value! with { RawText = "", HasSemanticEdits = true }, sw);
        var reread = Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0];
        reread.Conversion.Should().Be(cm.Conversion, "TAB_INH 表体原样保真");
    }

    // ------------------------------------------------------------------
    // FORM：公式串入模 + 写回往返
    // ------------------------------------------------------------------

    [Fact]
    public void Form_Conversion_Is_Modelled_And_Survives_Round_Trip()
    {
        var doc = Asap131Parser.ParseText(FormBody).Value!;
        var cm = doc.Modules[0].CompuMethods[0];
        var form = cm.Conversion.Should().BeOfType<FormConversion>().Subject;
        form.Formula.Should().Be("%f * 0.1 + 32");

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc with { RawText = "", HasSemanticEdits = true }, sw);
        var reread = Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0];
        reread.Conversion.Should().Be(cm.Conversion);
    }

    // ------------------------------------------------------------------
    // 真机硬计数：195 个 COMPU_METHOD 全是恒等 RatFuncConversion
    // ------------------------------------------------------------------

    [Fact]
    public void RealSample_AllCompuMethods_Are_Identity_RatFuncConversion()
    {
        var all = SampleFiles.LoadReal().Modules.SelectMany(m => m.CompuMethods).ToList();
        all.Should().HaveCount(195);
        all.Count(c => c.Conversion is RatFuncConversion r &&
                       r == new RatFuncConversion(0, 1, 0, 0, 0, 1)).Should().Be(195,
            "spec §5.4：真机 195 个全是 RAT_FUNC 恒等系数");
    }

    // ------------------------------------------------------------------
    // JSON 多态往返（kind 判别符）
    // ------------------------------------------------------------------

    [Fact]
    public void JsonRoundTrip_Conversion_Polymorphic_PreservesKind()
    {
        var serializer = new A2lDocumentSerializer();
        var doc = Asap131Parser.ParseText(TabVerbBare).Value!;
        var json = serializer.SerializeToJson(doc);
        json.Should().Contain("\"kind\"", "§5.5-3：快照契约从 S1 起用 kind 判别符");
        var back = serializer.DeserializeFromJson(json);
        back.Modules[0].CompuMethods[0].Conversion.Should().Be(doc.Modules[0].CompuMethods[0].Conversion);
    }
}


