using System;
using System.Linq;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Merge;

/// <summary>
/// 2026-09-27 评审三轮 ①回归：重名块（同模块两个 MEASUREMENT V、两个同型未知块）
/// 在 diff 侧带出现序后缀（"V#1"），merge 侧过去仍按原始名查表、按首现取对象——
/// 第二个出现的改动被静默丢掉（Applied 不含它、exit 0），而 GUI 勾选框给出的键
/// 是 "M:MEASUREMENT:V#1"，与 merge 找的 "M:MEASUREMENT:V" 永远对不上。
/// </summary>
public class DuplicateKeyMergeTests
{
    private static A2lDocument Parse(string text) =>
        Asap131Parser.ParseText(text).Value ?? throw new InvalidOperationException("fixture must parse");

    private static string TwoVDoc(string secondAddress) => $$"""
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE M "m"
          /begin MEASUREMENT V "first" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin MEASUREMENT V "second" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS {{secondAddress}}
          /end MEASUREMENT
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private static string TwoFunctionDoc(string secondLongId) => $$"""
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE M "m"
          /begin FUNCTION F1 "one"
           DEF_FUNCTION
          /end FUNCTION
          /begin FUNCTION F1 "{{secondLongId}}"
           DEF_FUNCTION
          /end FUNCTION
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    [Fact]
    public void Merge_SecondDuplicateBlock_IsApplied()
    {
        var baseline = Parse(TwoVDoc("0x2000"));
        var modified = Parse(TwoVDoc("0x9999"));

        var result = new A2lMergeService(new A2lDiffService())
            .Merge(baseline, modified);

        result.AppliedCount.Should().Be(1, "只有第 2 次出现的 V 变了（旧实现报 0）");
        result.Messages.Should().Contain(m => m.Contains("V#1"));
        var merged = result.MergedDocument!;
        merged.Modules[0].Measurements.Should().HaveCount(2);
        merged.Modules[0].Measurements[0].EcuAddress.Should().Be(0x1000, "首现没变，保持 baseline");
        merged.Modules[0].Measurements[1].EcuAddress.Should().Be(0x9999);
    }

    [Fact]
    public void Merge_AcceptedChangesGate_ReadsDisplayKey()
    {
        var baseline = Parse(TwoVDoc("0x2000"));
        var modified = Parse(TwoVDoc("0x9999"));
        var service = new A2lMergeService(new A2lDiffService());

        // 勾选框（MergeConflictDialog）发出的键就是 "{module}:{type}:{BlockDiff.BlockName}"
        var accepted = new HashSet<string> { "M:MEASUREMENT:V#1" };
        service.Merge(baseline, modified, acceptedChanges: accepted)
            .MergedDocument!.Modules[0].Measurements[1].EcuAddress
            .Should().Be(0x9999, "用户勾了第 2 次出现就必须生效");

        service.Merge(baseline, modified, acceptedChanges: new HashSet<string>())
            .AppliedCount.Should().Be(0, "一个都没勾时不应用（跳过项保 baseline）");
    }

    [Fact]
    public void Merge_DuplicateUnknownBlockType_SecondIsApplied()
    {
        var baseline = Parse(TwoFunctionDoc("two"));
        var modified = Parse(TwoFunctionDoc("two-changed"));

        var result = new A2lMergeService(new A2lDiffService()).Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        result.Messages.Should().Contain(m => m.Contains("FUNCTION#1"));
        var merged = result.MergedDocument!;
        string.Concat(merged.Modules[0].UnknownBlockList.Select(u => u.RawText))
            .Should().Contain("two-changed", "同型未知块按出现序配对，不能只认第一个");
    }

    [Fact]
    public void Merge_ExtraDuplicateInModified_IsAppended()
    {
        // baseline 一个 V，modified 两个 V：第 2 个是 Added（旧实现按"名字已在 baseline"
        // 判重，直接把它丢了）。
        var baseline = Parse("""
            ASAP2_VERSION  1 31
            /begin PROJECT P "p"
             /begin HEADER "h"
             /end HEADER
             /begin MODULE M "m"
              /begin MEASUREMENT V "first" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
              /end MEASUREMENT
              /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
              /end COMPU_METHOD
             /end MODULE
            /end PROJECT
            """);
        var modified = Parse(TwoVDoc("0x2000"));

        var result = new A2lMergeService(new A2lDiffService()).Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        result.Messages.Should().Contain(m => m.Contains("[ADD]") && m.Contains("V#1"));
        result.MergedDocument!.Modules[0].Measurements.Should().HaveCount(2);
    }

    [Fact]
    public void ThreeWay_DuplicateBlocks_KeepsEveryOccurrence()
    {
        // 三路过去按"每键首现"分组：同名第二个块从合并产物里整个消失。
        var ancestor = Parse(TwoVDoc("0x2000"));
        var ours = Parse(TwoVDoc("0x2000"));
        var theirs = Parse(TwoVDoc("0x7000"));

        var result = new A2lMergeService(new A2lDiffService())
            .MergeThreeWay(ancestor, ours, theirs);

        var measurements = result.MergedDocument.Modules[0].Measurements;
        measurements.Should().HaveCount(2, "两个同名 V 都要活着");
        measurements[0].EcuAddress.Should().Be(0x1000);
        measurements[1].EcuAddress.Should().Be(0x7000, "theirs 改了第 2 次出现 → 采纳");
    }

    [Fact]
    public void ThreeWay_DuplicateModules_KeepsEveryOccurrence()
    {
        string Doc(string secondModuleAddress) => $$"""
            ASAP2_VERSION  1 31
            /begin PROJECT P "p"
             /begin HEADER "h"
             /end HEADER
             /begin MODULE Dup "m"
              /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
              /end MEASUREMENT
              /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
              /end COMPU_METHOD
             /end MODULE
             /begin MODULE Dup "m"
              /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS {{secondModuleAddress}}
              /end MEASUREMENT
             /end MODULE
            /end PROJECT
            """;

        var result = new A2lMergeService(new A2lDiffService())
            .MergeThreeWay(Parse(Doc("0x2000")), Parse(Doc("0x2000")), Parse(Doc("0x8000")));

        result.MergedDocument.Modules.Should().HaveCount(2, "重名模块不能被首现吃掉一个");
        result.MergedDocument.Modules[1].Measurements[0].EcuAddress.Should().Be(0x8000);
    }
}
