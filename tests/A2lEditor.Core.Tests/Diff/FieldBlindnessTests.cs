using System;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Diff;

/// <summary>
/// 2026-09-27 评审三轮 ②回归："字段比对器漏一个属性 → 整块降级成零差异"这一类。
/// 上一轮补了 CHARACTERISTIC 却漏了 MEASUREMENT/AXIS_PTS/AXIS_DESCR 尾巴，同一形状
/// 又活了三轮；现在除了把字段列全，CompareBlockCollection 还带反射兜底
/// （簿记字段以外任何属性不同都必进 Modified），本文件两头都钉住。
/// </summary>
public class FieldBlindnessTests
{
    private static A2lDocument Parse(string text) =>
        Asap131Parser.ParseText(text).Value ?? throw new InvalidOperationException("fixture must parse");

    private static A2lDiffReport Diff(string left, string right) =>
        new A2lDiffService().DiffDocuments(Parse(left), Parse(right), "left", "right");

    private const string Head = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE M "m"

        """;

    private const string Tail = """
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private static string Doc(string body) => Head + body + Tail;

    // ---- 三个"只差一个字段"的实测样本（上一轮全部 exit 0 报零差异）----

    [Fact]
    public void Diff_MeasurementFormatOnly_ReportsModified()
    {
        var report = Diff(
            Doc("  /begin MEASUREMENT V \"v\" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000\n   FORMAT \"%8.2\"\n  /end MEASUREMENT\n"),
            Doc("  /begin MEASUREMENT V \"v\" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000\n   FORMAT \"%6.1\"\n  /end MEASUREMENT\n"));

        report.HasChanges.Should().BeTrue("FORMAT 只差一行也是真实变更");
        report.TotalModified.Should().Be(1);
        report.ModuleDiffs[0].MeasurementDiffs[0].FieldChanges
            .Should().Contain(fc => fc.FieldName == "Format");
    }

    [Fact]
    public void Diff_AxisPtsMaxDiffOnly_ReportsModified()
    {
        var report = Diff(
            Doc("  /begin AXIS_PTS AX 0x3000 INQ RL 0.5 CM 9 -100 100\n  /end AXIS_PTS\n"),
            Doc("  /begin AXIS_PTS AX 0x3000 INQ RL 0.9 CM 9 -100 100\n  /end AXIS_PTS\n"));

        report.HasChanges.Should().BeTrue("MAX_DIFF 这轮刚建模，diff 不能再看不见");
        report.ModuleDiffs[0].AxisPtsDiffs[0].Kind.Should().Be(DiffKind.Modified);
        report.ModuleDiffs[0].AxisPtsDiffs[0].FieldChanges
            .Should().Contain(fc => fc.FieldName == "MaxDiff");
    }

    [Fact]
    public void Diff_AxisDescrExtendedLimitsOnly_ReportsModified()
    {
        // AXIS_DESCR 的 EXTENDED_LIMITS 未建强类型，住在 BodyTail 里——
        // FormatAxisDescr 不列尾巴时它就是隐身的。
        var report = Diff(
            Doc(AxisWithLimits("-10000 10000")),
            Doc(AxisWithLimits("-20000 20000")));

        report.HasChanges.Should().BeTrue("轴内 EXTENDED_LIMITS 改动必须可见");
        report.ModuleDiffs[0].CharacteristicDiffs[0].Kind.Should().Be(DiffKind.Modified);
    }

    private static string AxisWithLimits(string extLimits) => """
          /begin CHARACTERISTIC BBC "x" CURVE 0x200186D4 RL 0 CM_HEAD -10000 10000
            /begin AXIS_DESCR
              COM_NODE X_IN CM_AXIS 9 -10000 10000
              EXTENDED_LIMITS 
        """ + extLimits + "\n            /end AXIS_DESCR\n  /end CHARACTERISTIC\n";

    // ---- 原文级变更：回显路径按原文落盘，所以原文不同就是真不同 ----

    [Fact]
    public void Diff_CommentInsideBlockOnly_ReportsModified()
    {
        var report = Diff(
            Doc("  /begin MEASUREMENT V \"v\" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000\n   ; 旧标定说明\n  /end MEASUREMENT\n"),
            Doc("  /begin MEASUREMENT V \"v\" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000\n   ; 新标定说明\n  /end MEASUREMENT\n"));

        report.HasChanges.Should().BeTrue("块内注释按原文回显落盘，不是簿记差异");
    }

    [Fact]
    public void Diff_OnlyBlockPositionDiffers_StaysUnchanged()
    {
        // 块前插一行空行：SourceLines 变了、块原文一字未动 → 仍算未变更
        // （兜底反射判据把 SourceLines 当簿记排除，别把它升级成 Modified）。
        var report = Diff(
            Doc("  /begin MEASUREMENT V \"v\" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000\n  /end MEASUREMENT\n"),
            Doc("\n\n  /begin MEASUREMENT V \"v\" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000\n  /end MEASUREMENT\n"));

        report.ModuleDiffs[0].MeasurementDiffs.Should().HaveCount(1);
        report.ModuleDiffs[0].MeasurementDiffs[0].Kind.Should().Be(DiffKind.Unchanged,
            "只有行号不同不算变更");
    }

    // ---- 截断只留给显示，不得当判据 ----

    [Fact]
    public void Diff_ProjectUnknownBlockChangesBeyondTruncation_ReportsModified()
    {
        // 前 300 字符完全一致、差异在尾部：拿 Truncate(120) 之后的串比就等于看不见。
        var prefix = new string('x', 300);
        var report = Diff(
            Doc("  /begin FUNCTION FN \"f\"\n   DEF_FUNCTION " + prefix + " TAIL-OLD\n  /end FUNCTION\n"),
            Doc("  /begin FUNCTION FN \"f\"\n   DEF_FUNCTION " + prefix + " TAIL-NEW\n  /end FUNCTION\n"));

        report.HasChanges.Should().BeTrue("长未知块尾部的改动也必须报出来");
        report.ModuleDiffs[0].UnknownBlockDiffList.Should().ContainSingle()
            .Which.Kind.Should().Be(DiffKind.Modified);
        report.ModuleDiffs[0].UnknownBlockDiffList[0].FieldChanges[0].NewValue!
            .Length.Should().BeLessThanOrEqualTo(140, "显示值仍然截断，报告不会被整块原文撑爆");
    }
}
