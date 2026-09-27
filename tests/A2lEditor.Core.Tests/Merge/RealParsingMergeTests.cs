using System;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Merge;

/// <summary>
/// 2026-09-27 评审 P0-3 回归（实验 5 + §10.3-1）：从真实 A2L 文本解析出的文档做 merge。
/// 实验 5：重名 MODULE 此前 ToDictionary 撞键崩溃（exit 2）；文档级未知块此前被
/// merge 静默丢弃。
/// </summary>
public class RealParsingMergeTests
{
    private static A2lDocument Parse(string text) =>
        Asap131Parser.ParseText(text).Value ?? throw new InvalidOperationException("fixture must parse");

    private const string DupBase = """
        ASAP2_VERSION  1 31
        /begin PROJECT DupProj "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE Dup "m"
          /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
         /begin MODULE Dup "m"
          /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x2000
          /end MEASUREMENT
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    // 实验 5 钉约：重名 MODULE 的 merge 不得崩溃，且按出现序配对应用变更
    //（此前 "An item with the same key has already been added. Key: Dup"，exit 2）。
    [Fact]
    public void Merge_DuplicateModuleNames_PairsByOccurrence_NoCrash()
    {
        var baseline = Parse(DupBase);
        var modified = Parse(DupBase.Replace("ECU_ADDRESS 0x2000", "ECU_ADDRESS 0x9000"));

        var service = new A2lMergeService(new A2lDiffService());
        var act = () => service.Merge(baseline, modified);
        act.Should().NotThrow("重名模块按出现序配对，不再 ToDictionary 撞键");

        var result = service.Merge(baseline, modified);
        var merged = result.MergedDocument!;
        merged.Should().NotBeNull();
        result.AppliedCount.Should().BeGreaterThan(0);
        merged.Modules.Should().HaveCount(2);
        merged.Modules[1].Measurements[0].EcuAddress.Should().Be(0x9000,
            "第二个出现序的 V 地址必须被更新");
        merged.Modules[0].Measurements[0].EcuAddress.Should().Be(0x1000,
            "第一个出现序不受影响");
    }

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

    // MEMORY_SEGMENT 地址变化（实验 3 的 merge 侧）：diff 补了这路，merge 必须跟上。
    [Fact]
    public void Merge_AppliesMemorySegmentAddressChange()
    {
        var baseline = Parse(SegFixture);
        var modified = Parse(SegFixture.Replace("0x20015F00", "0x20016F00"));

        var result = new A2lMergeService(new A2lDiffService()).Merge(baseline, modified);

        result.MergedDocument!.Modules[0].MemorySegmentList[0].Address.Should().Be(0x20016F00);
    }

    // 模块级未知块（IF_DATA）内容变化要能被合并。
    [Fact]
    public void Merge_AppliesUnknownBlockContentChange()
    {
        var baseline = Parse(SegFixture);
        var modified = Parse(SegFixture.Replace("0x1111 \"old-tag\"", "0x9999 \"new-tag\""));

        var result = new A2lMergeService(new A2lDiffService()).Merge(baseline, modified);

        result.MergedDocument!.Modules[0].UnknownBlockList[0].RawText.Should().Contain("new-tag");
    }

    // §10.3-1：PROJECT 级未知块不得被两路 merge 丢弃（此前 mergedDoc 构造不传
    // UnknownBlocks，含未建模块的文件 merge 落盘后这些块直接消失）。
    [Fact]
    public void Merge_KeepsProjectLevelUnknownBlocks()
    {
        const string text = """
            ASAP2_VERSION  1 31
            /begin PROJECT P "p"
             /begin MODULE M "m"
              /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
              /end MEASUREMENT
             /end MODULE
             /begin IF_DATA CANAPE
              0x1 "tag"
             /end IF_DATA
            /end PROJECT
            """;
        var baseline = Parse(text);
        var modified = Parse(text.Replace("0x1000", "0x2000"));

        var result = new A2lMergeService(new A2lDiffService()).Merge(baseline, modified);

        result.MergedDocument!.UnknownBlockList.Should().HaveCount(1,
            "PROJECT 级未知块不得被 merge 丢弃（评审 §10.3-1）");
    }

    // 三路：ours 未动、theirs 改了未知块 → theirs 采纳（此前被静默 ours 覆盖丢失）。
    [Fact]
    public void MergeThreeWay_TheirsUnknownBlockChange_IsAdopted_WhenOursUntouched()
    {
        var ancestor = Parse(SegFixture);
        var ours = Parse(SegFixture);
        var theirs = Parse(SegFixture.Replace("0x1111 \"old-tag\"", "0x9999 \"new-tag\""));

        var result = new A2lMergeService(new A2lDiffService()).MergeThreeWay(ancestor, ours, theirs);

        result.MergedDocument!.Modules[0].UnknownBlockList[0].RawText.Should().Contain("new-tag",
            "theirs 对未知块的改动必须被采纳，不得静默丢失（评审 §10.3-1）");
    }
}
