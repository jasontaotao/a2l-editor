using System.IO;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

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

    [Fact]
    public void UnmodelledBody_IsPreserved_AndWarned()
    {
        var r = Asap131Parser.ParseText(TabVerb);
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("COMPU_METHOD") && e.Message.Contains("not modelled"),
            "spec §4.8/§6：未支持的换算方法要报出来，不许静默吃表体");
        r.Value!.Modules[0].CompuMethods[0].UnsupportedBody.Should().Contain("0 \"idle\"");
    }

    [Fact]
    public void SemanticEmit_KeepsTheBody_And_SurvivesReparse()
    {
        var doc = Asap131Parser.ParseText(TabVerb).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        sw.ToString().Should().Contain("0 \"idle\" 1 \"charge\" 2 \"discharge\"");
        Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0].UnsupportedBody
            .Should().Be(doc.Modules[0].CompuMethods[0].UnsupportedBody);
    }

    // Fix1（Important）：COEFFS 建模族（RAT_FUNC）带未建模表体尾巴时，COEFFS 与尾巴都要
    // 保留——writer 先写 COEFFS 再贴 UnsupportedBody，二者不许互相挤掉。
    [Fact]
    public void RatFunc_WithExtraBodyTokens_KeepsCoeffs_AndBody_OnRoundTrip()
    {
        var cm = Asap131Parser.ParseText(RatFuncWithExtraBody).Value!.Modules[0].CompuMethods[0];
        cm.CoeffA.Should().Be(1);
        cm.CoeffF.Should().Be(6);
        cm.UnsupportedBody.Should().NotBeNull();

        var doc = Asap131Parser.ParseText(RatFuncWithExtraBody).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var reread = Asap131Parser.ParseText(sw.ToString()).Value!.Modules[0].CompuMethods[0];
        reread.CoeffA.Should().Be(1);
        reread.CoeffF.Should().Be(6);
        reread.UnsupportedBody.Should().Be(cm.UnsupportedBody);
    }

    // Fix2（Minor）：空表体的 TAB_INH 不许被 writer 伪造 `COEFFS 0 1 0 0 0 1`。
    [Fact]
    public void TabInh_EmptyBody_DoesNotGetFabricatedCoeffs()
    {
        var cm = Asap131Parser.ParseText(TabInhEmptyBody).Value!.Modules[0].CompuMethods[0];
        cm.UnsupportedBody.Should().BeNull();

        var doc = Asap131Parser.ParseText(TabInhEmptyBody).Value! with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        sw.ToString().Should().NotContain("COEFFS");
    }
}
