using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Samples;

/// S1 的地基：真机文件的现状数字在此钉死。后续任务改好一项就回来收紧一项，
/// 收紧的动作本身就是"确实修好了"的证据。
public class RealSampleBaselineTests
{
    [Fact]
    public void RealSample_Parses_Without_FatalErrors()
    {
        var result = Asap131Parser.ParseFile(SampleFiles.RealPath);
        result.Value.Should().NotBeNull("真机文件必须可解析");
        result.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Fatal);
    }

    [Fact]
    public void RealSample_BlockAndObjectCounts_MatchSpec()
    {
        var doc = SampleFiles.LoadReal();
        doc.TotalMeasurementCount.Should().Be(965);
        doc.TotalCharacteristicCount.Should().Be(1377);
        doc.Modules.Sum(m => m.CompuMethods.Count).Should().Be(195);
        doc.Modules.Sum(m => m.RecordLayouts.Count).Should().Be(69);
        doc.Modules.Sum(m => m.AxisDescr.Count).Should().Be(112);
        doc.Modules.Sum(m => m.AxisPts.Count).Should().Be(49);
    }

    [Fact]
    public void RealSample_A2mlBlockSurvivesVerbatim()
    {
        var doc = SampleFiles.LoadReal();
        var a2ml = doc.UnknownBlockList.Concat(
            doc.Modules.SelectMany(m => m.UnknownBlockList))
            .Single(u => u.BlockType == "A2ML");
        a2ml.RawText.Should().StartWith("/begin A2ML").And.Contain("PROTOCOL_LAYER")
            .And.Contain("/end A2ML");
    }

    [Fact]
    public void RealSample_CurrentWarningCensus_IsTheKnownDefectList()
    {
        // Task 8 把 REF_* 归零；Task 9 把 MEMORY_SEGMENT 归零；Task 11/13/14/15 把 IF_DATA 归零。
        var census = SampleFiles.WarningCensus(Asap131Parser.ParseFile(SampleFiles.RealPath));
        census.Should().ContainKey("REF_MEASUREMENT").WhoseValue.Should().Be(23);
        census.Should().ContainKey("REF_CHARACTERISTIC").WhoseValue.Should().Be(6);
        census.Should().ContainKey("IF_DATA").WhoseValue.Should().Be(2);
        census.Should().ContainKey("MEMORY_SEGMENT").WhoseValue.Should().Be(1);
        census.Should().ContainKey("A2ML").WhoseValue.Should().Be(1);
        census.Values.Sum().Should().Be(33);
    }
}
