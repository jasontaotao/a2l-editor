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
        // S1-T9b: 112 个 AXIS_DESCR 全部内嵌进所属 CHARACTERISTIC（见
        // AxisMatrixDimensionTests.Census_AxisAndMatrixShapes），模块级归零。
        doc.Modules.Sum(m => m.AxisDescr.Count).Should().Be(0);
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
        // S1-T9 修好 SkipToMatchingEnd 不吃 Identifier 块名 + GROUP/SUB_GROUP 递归归属后，
        // REF_* 外泄归零（refs 挂到所属 GROUP 上，见 GroupAttributionTests）；
        // S1-T5 已把 MEMORY_SEGMENT 归零；Task 11/13/14/15 把 IF_DATA 归零；
        // A2ML 按设计保留原样保真。剩余 3 条 = IF_DATA 2 + A2ML 1（实测，brief 预估的 4 不含 MEMORY_SEGMENT 已清）。
        var census = SampleFiles.WarningCensus(Asap131Parser.ParseFile(SampleFiles.RealPath));
        census.Should().NotContainKey("REF_MEASUREMENT");
        census.Should().NotContainKey("REF_CHARACTERISTIC");
        census.Should().ContainKey("IF_DATA").WhoseValue.Should().Be(2);
        census.Should().ContainKey("A2ML").WhoseValue.Should().Be(1);
        census.Values.Sum().Should().Be(3);
    }
}
