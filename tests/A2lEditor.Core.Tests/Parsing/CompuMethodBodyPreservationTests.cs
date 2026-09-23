using System.IO;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// S1-T20 后口径：TAB_VERB/TAB_NOINTP 表体入模（Task 10 报警随之消失）；
/// RAT_FUNC 建模 + 尾巴保真的 fix1 与 TAB_INH 不伪造 COEFFS 的 fix2 保持不变。
public class CompuMethodBodyPreservationTests
{
    private const string TabVerb =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_St \"Q = V\"\n  TAB_VERB \"%d\" \"-\"\n" +
        "  3 0 \"idle\" 1 \"charge\" 2 \"discharge\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private const string TabInhEmptyBody =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_I \"Q = V\"\n  TAB_INH \"%d\" \"-\"\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    private const string RatFuncWithExtraBody =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin COMPU_METHOD CM_R \"R = V\"\n  RAT_FUNC \"%6.3\" \"x\"\n" +
        "  COEFFS 1 2 3 4 5 6\n  EXTENDED_LIMITS 0.1 0.9\n/end COMPU_METHOD\n" +
        "/end MODULE\n/end PROJECT\n";

    // S1-T20：TAB_VERB 已入模——Task 10 的"not modelled"报警消失，表体结构化。
    [Fact]
    public void TabVerb_IsModelled_NoWarning_NoUnsupportedBody()
    {
        var r = Asap131Parser.ParseText(TabVerb);
        r.Errors.Should().NotContain(e => e.Message.Contains("not modelled"),
            "S1-T20：TAB_VERB 表体已入模，Task 10 报警必须消失");
        r.Value!.Modules[0].CompuMethods[0].Conversion
            .Should().BeOfType<TabVerbConversion>();
        r.Value!.Modules[0].CompuMethods[0].UnsupportedBody.Should().BeNull();
    }

    [Fact]
    public void SemanticEmit_StructuredTable_SurvivesReparse()
    {
        var doc = Asap131Parser.ParseText(TabVerb).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        sw.ToString().Should().Contain("0 \"idle\" 1 \"charge\" 2 \"discharge\"");
        Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0].Conversion
            .Should().Be(doc.Modules[0].CompuMethods[0].Conversion);
    }

    // Fix1（Important）：COEFFS 建模族（RAT_FUNC）带未建模表体尾巴时，COEFFS 与尾巴都要
    // 保留——writer 先写 COEFFS 再贴 UnsupportedBody，二者不许互相挤掉。
    [Fact]
    public void RatFunc_WithExtraBodyTokens_KeepsCoeffs_AndBody_OnRoundTrip()
    {
        var cm = Asap131Parser.ParseText(RatFuncWithExtraBody).Value!.Modules[0].CompuMethods[0];
        cm.Conversion.Should().Be(new RatFuncConversion(1, 2, 3, 4, 5, 6));
        cm.UnsupportedBody.Should().NotBeNull();

        var doc = Asap131Parser.ParseText(RatFuncWithExtraBody).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var reread = Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0];
        reread.Conversion.Should().Be(new RatFuncConversion(1, 2, 3, 4, 5, 6));
        reread.UnsupportedBody.Should().Be(cm.UnsupportedBody);
    }

    // Fix2（Minor）：空表体的 TAB_INH 不许被 writer 伪造 `COEFFS 0 1 0 0 0 1`。
    [Fact]
    public void TabInh_EmptyBody_DoesNotGetFabricatedCoeffs()
    {
        var cm = Asap131Parser.ParseText(TabInhEmptyBody).Value!.Modules[0].CompuMethods[0];
        cm.Conversion.Should().BeOfType<UnsupportedConversion>();
        cm.UnsupportedBody.Should().BeNull();

        var doc = Asap131Parser.ParseText(TabInhEmptyBody).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        sw.ToString().Should().NotContain("COEFFS");
    }
}
