using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

public class GroupAttributionTests
{
    private const string Doc =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin GROUP Root \"r\"\n" +
        "  /begin SUB_GROUP\n    Child_A \n  /end SUB_GROUP\n" +
        "  /begin REF_MEASUREMENT\n    m1 \n  /end REF_MEASUREMENT\n" +
        "  /begin SUB_GROUP Sub2 \"s2\"\n" +
        "    /begin REF_CHARACTERISTIC\n      c1 \n    /end REF_CHARACTERISTIC\n" +
        "  /end SUB_GROUP\n" +
        "/end GROUP\n/end MODULE\n/end PROJECT\n";

    [Fact]
    public void SubGroup_Then_RefBlock_Stays_Inside_Group()
    {
        var m = Asap131Parser.ParseText(Doc).Value!.Modules[0];
        m.Groups.Should().HaveCount(1);
        m.Groups[0].RefMeasurements.Should().Equal("m1");
        m.Groups[0].RefGroups.Should().Equal("Child_A");
        m.Groups[0].SubGroups.Should().ContainSingle().Which.RefCharacteristics.Should().Equal("c1");
        m.UnknownBlockList.Should().BeEmpty("SUB_GROUP/REF_* 都不该漏到模块层");
    }

    [Fact]
    public void RealSample_NoRefBlocksLeak()
    {
        var census = SampleFiles.WarningCensus(Asap131Parser.ParseFile(SampleFiles.RealPath));
        census.Should().NotContainKey("REF_MEASUREMENT");
        census.Should().NotContainKey("REF_CHARACTERISTIC");
    }

    [Fact]
    public void RealSample_Refs_AttributedToTheirGroup()
    {
        var all = SampleFiles.LoadReal().Modules.SelectMany(m => m.Groups).ToList();
        all.SelectMany(g => g.AllRefCharacteristics).Should().Contain("DEH_TiSample_P");
        all.SelectMany(g => g.AllRefMeasurements).Should().Contain("DEH_CMdulAgiFacMem");
        // S1-T9 fix1：RefGroups 改为可空尾参（?? Array.Empty 惯用法），这里补空集兜底。
        all.SelectMany(g => g.RefGroups ?? Array.Empty<string>()).Should().Contain("S2_100ms");
    }
}
