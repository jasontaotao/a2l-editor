using A2lEditor.App.Diff;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests.Diff;

/// <summary>
/// P1-4：DiffReportDialog 的纯逻辑部分——报告展开成条目行 + 源文档行号反查 +
/// 过滤谓词 + 跳转倾向侧。
/// </summary>
public class DiffEntryBuilderTests
{
    [Fact]
    public void Build_FlattensChangedBlocks_WithResolvedLines()
    {
        var (baseline, compared, report) = DiffPair();

        var rows = DiffEntryBuilder.Build(report, baseline, compared);

        rows.Should().Contain(r => r.BlockType == "MEASUREMENT" && r.BlockName == "V" && r.Kind == "Modified");
        var v = rows.First(r => r.BlockName == "V");
        v.BaselineLine.Should().BePositive();
        v.ComparedLine.Should().Be(v.BaselineLine, "V 在两份文档同一位置");

        // 新增块在 baseline 侧无对象——行号回退模块首行（设计口径），跳转仍走 compared。
        var added = rows.FirstOrDefault(r => r.Kind == "Added");
        added.Should().NotBeNull();
        added!.BaselineLine.Should().Be(baseline.Modules[0].SourceLines.Start);
        added.ComparedLine.Should().BePositive();

        // 删除块在 compared 侧无对象——同口径回退。
        var removed = rows.FirstOrDefault(r => r.Kind == "Removed");
        removed.Should().NotBeNull();
        removed!.ComparedLine.Should().Be(compared.Modules[0].SourceLines.Start);
        removed.BaselineLine.Should().BePositive();
    }

    [Fact]
    public void PreferJump_AddedGoesCompared_RemovedGoesBaseline()
    {
        var (baseline, compared, report) = DiffPair();
        var rows = DiffEntryBuilder.Build(report, baseline, compared);

        rows.First(r => r.Kind == "Added").PreferJump("base.a2l", "comp.a2l")
            .Should().Be(("comp.a2l", rows.First(r => r.Kind == "Added").ComparedLine));
        rows.First(r => r.Kind == "Removed").PreferJump("base.a2l", "comp.a2l")
            .Should().Be(("base.a2l", rows.First(r => r.Kind == "Removed").BaselineLine));
        rows.First(r => r.Kind == "Modified").PreferJump("base.a2l", "comp.a2l")
            .Path.Should().Be("base.a2l", "Modified 优先跳 baseline");
    }

    [Fact]
    public void Matches_FiltersAcrossAllColumns_CaseInsensitive()
    {
        var (baseline, compared, report) = DiffPair();
        var row = DiffEntryBuilder.Build(report, baseline, compared).First();

        row.Matches(null).Should().BeTrue();
        row.Matches("").Should().BeTrue();
        row.Matches(row.BlockName).Should().BeTrue("名称整串命中");
        row.Matches(row.BlockType.ToLowerInvariant()).Should().BeTrue("block type 忽略大小写");
        row.Matches("Kind-" + row.Kind).Should().BeFalse();
    }

    [Fact]
    public void KindDisplay_IsChinese_AndFilterable()
    {
        var (baseline, compared, report) = DiffPair();
        var rows = DiffEntryBuilder.Build(report, baseline, compared);

        rows.First(r => r.Kind == "Added").KindDisplay.Should().Be("新增");
        rows.First(r => r.Kind == "Removed").KindDisplay.Should().Be("删除");
        rows.First(r => r.Kind == "Modified").KindDisplay.Should().Be("修改");
        rows.Any(r => r.Matches("新增")).Should().BeTrue("中文变更类型也可过滤");
    }

    [Fact]
    public void ResolveLine_UnknownModule_ReturnsZero()
    {
        var doc = Parse(SingleDoc);
        DiffEntryBuilder.ResolveLine(doc, "Nope", "MEASUREMENT", "V").Should().Be(0);
        DiffEntryBuilder.ResolveLine(doc, "M", "IF_DATA", "XCP").Should()
            .Be(doc.Modules[0].SourceLines.Start, "IF_DATA 无对象可查，回退模块首行");
    }

    // 2026-09-27 评审三轮 ①：diff 对重名条目给的是 DisplayKey（"V#1"/"Dup#1"），
    // 行号反查必须拆后缀按出现序取数，否则双击跳转只能退回模块首行。
    [Fact]
    public void ResolveLine_DuplicateBlockName_ResolvesNthOccurrence()
    {
        var doc = Parse(DupNamesDoc);
        var measurements = doc.Modules[0].Measurements;
        measurements.Should().HaveCount(2, "fixture 里两个同名 V");

        var first = DiffEntryBuilder.ResolveLine(doc, "M", "MEASUREMENT", "V");
        var second = DiffEntryBuilder.ResolveLine(doc, "M", "MEASUREMENT", "V#1");

        first.Should().Be(measurements[0].SourceLines.Start);
        second.Should().Be(measurements[1].SourceLines.Start,
            "第 2 次出现的 V 必须跳到它自己那一行，而不是退回模块头");
        second.Should().BeGreaterThan(first);
    }

    [Fact]
    public void ResolveLine_DuplicateModuleName_ResolvesNthModule()
    {
        var doc = Parse(DupModuleDoc);
        doc.Modules.Should().HaveCount(2);

        var first = DiffEntryBuilder.ResolveLine(doc, "Dup", "MEASUREMENT", "V");
        var second = DiffEntryBuilder.ResolveLine(doc, "Dup#1", "MEASUREMENT", "V");

        first.Should().Be(doc.Modules[0].Measurements[0].SourceLines.Start);
        second.Should().Be(doc.Modules[1].Measurements[0].SourceLines.Start,
            "重名模块的条目要落到第二个模块里");
    }

    // ------------------------------------------------------------------

    private static (A2lDocument Baseline, A2lDocument Compared, A2lDiffReport Report) DiffPair()
    {
        var baseline = Parse(SingleDoc);
        var compared = Parse(ModifiedDoc);
        var report = new A2lDiffService().DiffDocuments(baseline, compared);
        return (baseline, compared, report);
    }

    private static A2lDocument Parse(string text) => Asap131Parser.ParseText(text).Value!;

    // 同模块两个同名 MEASUREMENT V（ASAP2 非法但野外有，A2lValidator 专门有条查重名）。
    private const string DupNamesDoc = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "c"
         /begin MODULE M "m"
          /begin MEASUREMENT V "first" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin MEASUREMENT V "second" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x2000
          /end MEASUREMENT
          /begin COMPU_METHOD CM1 "cm" RAT_FUNC "%.1" "V"
           COEFFS_LINEAR 1 0
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private const string DupModuleDoc = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "c"
         /begin MODULE Dup "m"
          /begin MEASUREMENT V "first" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
         /end MODULE
         /begin MODULE Dup "m"
          /begin MEASUREMENT V "second" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x2000
          /end MEASUREMENT
         /end MODULE
        /end PROJECT
        """;

    private const string SingleDoc = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "c"
         /begin MODULE M "m"
          /begin RECORD_LAYOUT Scalar_UBYTE
           FNC_VALUES 1 UBYTE COLUMN_DIR DIRECT
          /end RECORD_LAYOUT
          /begin MEASUREMENT V "v" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin MEASUREMENT I "i" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1004
          /end MEASUREMENT
          /begin COMPU_METHOD CM1 "cm" RAT_FUNC "%.1" "V"
           COEFFS_LINEAR 1 0
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    // 相对 SingleDoc：V 的 UpperLimit 改 200（Modified）、I 删除（Removed）、
    // 新增 MEASUREMENT T（Added）。
    private const string ModifiedDoc = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "c"
         /begin MODULE M "m"
          /begin RECORD_LAYOUT Scalar_UBYTE
           FNC_VALUES 1 UBYTE COLUMN_DIR DIRECT
          /end RECORD_LAYOUT
          /begin MEASUREMENT V "v" UBYTE CM1 0.1 1.0 0 200 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin MEASUREMENT T "t" UBYTE CM1 0.1 1.0 0 100 ECU_ADDRESS 0x1008
          /end MEASUREMENT
          /begin COMPU_METHOD CM1 "cm" RAT_FUNC "%.1" "V"
           COEFFS_LINEAR 1 0
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;
}
