using System.IO;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Serialization;

/// <summary>
/// S1-T9 fix1：WriteGroup 的 SUB_GROUP 递归 emit 必须真的被走到 ——
/// 平时读→存走 RawText 短路，只有 HasSemanticEdits（语义编辑/merge 产物）
/// 才进语义 emit 路径。这里强制语义路径并验证两种 SUB_GROUP 形态都能往返。
/// </summary>
public class GroupRoundTripTests
{
    private const string Doc =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin GROUP Root \"r\"\n" +
        "  /begin SUB_GROUP\n    Child_A Child_B \n  /end SUB_GROUP\n" +
        "  /begin REF_MEASUREMENT\n    m1 \n  /end REF_MEASUREMENT\n" +
        "  /begin SUB_GROUP Sub2 \"s2\"\n" +
        "    /begin REF_CHARACTERISTIC\n      c1 \n    /end REF_CHARACTERISTIC\n" +
        "  /end SUB_GROUP\n" +
        "/end GROUP\n/end MODULE\n/end PROJECT\n";

    [Fact]
    public void Write_ForceSemanticPath_SubGroupFormsSurviveRoundTrip()
    {
        var parsed = Asap131Parser.ParseText(Doc).Value!;
        // 强制走语义 emit（等价于编辑器里做了一次语义修改 / merge 产物）
        var edited = parsed with { HasSemanticEdits = true };

        var output = new StringWriter();
        new A2lDocumentWriter().WriteToString(edited, output);

        var reparsed = Asap131Parser.ParseText(output.ToString()).Value!;
        var group = reparsed.Modules[0].Groups.Should().ContainSingle().Which;

        // 形态①：子组名序列
        group.RefGroups.Should().Equal("Child_A", "Child_B");
        // 形态②：命名子组及其 refs
        var sub = group.SubGroups.Should().ContainSingle().Which;
        sub.Name.Should().Be("Sub2");
        sub.LongIdentifier.Should().Be("s2");
        sub.RefCharacteristics.Should().Equal("c1");
        // 父组自身 refs
        group.RefMeasurements.Should().Equal("m1");
        // SUB_GROUP/REF_* 都不漏到模块层
        reparsed.Modules[0].UnknownBlockList.Should().BeEmpty();
    }

    [Fact]
    public void Write_ForceSemanticPath_RealSample_GroupsRoundTrip()
    {
        var parsed = Asap131Parser.ParseFile(SampleFiles.RealPath).Value!;
        var edited = parsed with { HasSemanticEdits = true };

        var output = new StringWriter();
        new A2lDocumentWriter().WriteToString(edited, output);

        var reparsed = Asap131Parser.ParseText(output.ToString()).Value!;
        var origGroups = parsed.Modules.SelectMany(m => m.Groups).ToList();
        var newGroups = reparsed.Modules.SelectMany(m => m.Groups).ToList();

        newGroups.Should().HaveCount(origGroups.Count);
        newGroups.SelectMany(g => g.RefGroups ?? System.Array.Empty<string>())
            .Should().Equal(origGroups.SelectMany(g => g.RefGroups ?? System.Array.Empty<string>()));
        newGroups.SelectMany(g => g.AllRefMeasurements)
            .Should().Equal(origGroups.SelectMany(g => g.AllRefMeasurements));
        newGroups.SelectMany(g => g.AllRefCharacteristics)
            .Should().Equal(origGroups.SelectMany(g => g.AllRefCharacteristics));
    }
}

