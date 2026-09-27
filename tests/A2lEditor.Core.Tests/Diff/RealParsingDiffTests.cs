using System;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Diff;

/// <summary>
/// 2026-09-27 评审 P0-3 回归（实验 3/4）：从真实 A2L 文本解析出的文档做 diff。
/// 此前 diff/merge 的测试全是手搓内存对象（引用相等短路），MEMORY_SEGMENT 地址
/// 变化、未知块（IF_DATA）内容变化、内嵌 AXIS_DESCR 换算改名全部报"零差异"——
/// 这三个假阴性一个都抓不到。用例文本取自评审实验夹具（.tmp/a2lrev/）的最小化版本。
/// </summary>
public class RealParsingDiffTests
{
    private static A2lDocument Parse(string text) =>
        Asap131Parser.ParseText(text).Value ?? throw new InvalidOperationException("fixture must parse");

    private const string SegFixture = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE M "m"
          /begin MOD_PAR "module parameters"
           /begin MEMORY_SEGMENT
             CALROM ""
             DATA FLASH INTERN 0x20015F00 0x8000 -1 -1 -1 -1 -1
           /end MEMORY_SEGMENT
          /end MOD_PAR
          /begin IF_DATA CANAPE_ADDRESS_UPDATE
           0x1111 "old-tag"
          /end IF_DATA
          /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    // 实验 3（其一）：MEMORY_SEGMENT 地址挪动——固件挪段是真实事故，此前 diff 报
    // "All blocks unchanged" + exit 0。
    [Fact]
    public void Diff_MemorySegmentAddressChange_IsReported()
    {
        var left = Parse(SegFixture);
        var right = Parse(SegFixture.Replace("0x20015F00", "0x20016F00"));

        var report = new A2lDiffService().DiffDocuments(left, right);

        report.HasChanges.Should().BeTrue("地址段挪动必须报出（评审实验 3）");
        var seg = report.ModuleDiffs[0].MemorySegmentDiffList.Should().ContainSingle().Subject;
        seg.Kind.Should().Be(DiffKind.Modified);
        seg.FieldChanges.Should().Contain(fc => fc.FieldName == "Address");
    }

    // 实验 3（其二）：未建模块（XCP/CANape 侧 IF_DATA）内容变化必须报出。
    [Fact]
    public void Diff_ModuleLevelUnknownBlockContentChange_IsReported()
    {
        var left = Parse(SegFixture);
        var right = Parse(SegFixture.Replace("0x1111 \"old-tag\"", "0x9999 \"new-tag\""));

        var report = new A2lDiffService().DiffDocuments(left, right);

        report.HasChanges.Should().BeTrue("未知块内容变化必须报出（评审实验 3）");
        var ub = report.ModuleDiffs[0].UnknownBlockDiffList.Should().ContainSingle().Subject;
        ub.Kind.Should().Be(DiffKind.Modified);
        ub.FieldChanges.Should().Contain(fc => fc.FieldName == "RawText");
    }

    // PROJECT 级未知块走 DocumentChanges。
    [Fact]
    public void Diff_ProjectLevelUnknownBlockContentChange_IsReported()
    {
        const string text = """
            ASAP2_VERSION  1 31
            /begin PROJECT P "p"
             /begin MODULE M "m"
              /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
              /end MEASUREMENT
             /end MODULE
             /begin IF_DATA CANAPE
              0x1 "tag-a"
             /end IF_DATA
            /end PROJECT
            """;
        var left = Parse(text);
        var right = Parse(text.Replace("tag-a", "tag-b"));

        var report = new A2lDiffService().DiffDocuments(left, right);

        report.HasChanges.Should().BeTrue("PROJECT 级未知块内容变化必须报出");
        report.DocumentChanges.Should().Contain(fc => fc.FieldName.Contains("UnknownBlocks"));
    }

    // 实验 4：CHARACTERISTIC 内嵌 AXIS_DESCR 的 conversion 改名（父块 9 个标量
    // 字段全不动）——此前报"零差异"。
    [Fact]
    public void Diff_CharacteristicEmbeddedAxisConversionChange_IsReported()
    {
        const string text = """
            ASAP2_VERSION  1 31
            /begin PROJECT P "p"
             /begin MODULE M "m"
              /begin CHARACTERISTIC BBC_M "allowed cells"
                  CURVE 0x200186D4 Lookup1D_FLOAT32_IEEE 0 CM_HEAD -10000 10000
                  EXTENDED_LIMITS -10000 10000
                  /begin AXIS_DESCR
                    COM_NODE X_IN CM_AXIS_OLD 9 -10000 10000
                    EXTENDED_LIMITS -10000 10000
                    DEPOSIT ABSOLUTE
                    FORMAT "%8.2"
                  /end AXIS_DESCR
              /end CHARACTERISTIC
             /end MODULE
            /end PROJECT
            """;
        var left = Parse(text);
        var right = Parse(text.Replace("CM_AXIS_OLD", "CM_AXIS_NEW"));

        var report = new A2lDiffService().DiffDocuments(left, right);

        report.HasChanges.Should().BeTrue("内嵌轴换算改名必须报出（评审实验 4）");
        var chr = report.ModuleDiffs[0].CharacteristicDiffs.Should().ContainSingle().Subject;
        chr.Kind.Should().Be(DiffKind.Modified);
        chr.FieldChanges.Should().Contain(fc => fc.FieldName.StartsWith("AxisDescr["));
    }

    // 模块注释变化此前 diff/merge 双双失明（§10.3-6）。
    [Fact]
    public void Diff_ModuleCommentChange_IsReported()
    {
        var left = Parse(SegFixture);
        var right = Parse(SegFixture.Replace("MODULE M \"m\"", "MODULE M \"changed\""));

        var report = new A2lDiffService().DiffDocuments(left, right);

        report.HasChanges.Should().BeTrue();
        report.ModuleDiffs[0].CommentChange.Should().NotBeNull();
    }
}
