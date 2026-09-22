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
}
