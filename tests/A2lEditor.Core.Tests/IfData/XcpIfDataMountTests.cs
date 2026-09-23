using System.Linq;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>
/// S1-T13: IF_DATA XCP 顶层挂载与降级。真机断言的口径修正（对照 brief Step 2）：
/// 实测 App_merge_INCA.a2l 里 A2ML（11 行）与 IF_DATA XCP（746 行）、
/// IF_DATA CANAPE_ADDRESS_UPDATE（837 行）都在 MODULE 内（MODULE 9-35842 行），
/// 不是 brief 注释写的 "A2ML/CANAPE 在 PROJECT 层"。因此挂载 XCP 后模块层残留的
/// 未知块是 CANAPE 那份 IF_DATA + A2ML，各 1 条，而不是 0 条；census 的 IF_DATA
/// 2→1 与 brief 的收紧方向一致。
/// </summary>
public class XcpIfDataMountTests
{
    [Fact]
    public void RealSample_Module_Level_XcpIfData_Mounted_NoUnknownBlock()
    {
        var doc = SampleFiles.LoadReal();
        var xcp = doc.Modules.Single(m => m.IfDataXcp is not null).IfDataXcp!;
        xcp.Scope.Should().Be(XcpIfDataScope.ModuleLevel);
        xcp.ProtocolLayer.Should().NotBeNull();
        xcp.Daq.Should().NotBeNull();
        xcp.Pag.Should().NotBeNull();
        xcp.Pgm.Should().NotBeNull();
        xcp.Pgm!.SourceText.Should().Contain("SECTOR");
        xcp.OnCan.Should().ContainSingle();
        xcp.Segments.Should().BeEmpty("真机的 SEGMENT 在 MEMORY_SEGMENT 内嵌 IF_DATA 里，本轮仍原样保真");
        xcp.Unmodelled.Should().BeEmpty("PROTOCOL_LAYER/DAQ/PAG/PGM/XCP_ON_CAN 全部被 schema 自检放过");
        xcp.Missing.Should().BeEmpty();
        xcp.SourceText.Should().StartWith("/begin IF_DATA XCP").And.EndWith("/end IF_DATA");

        // 已核（MODULE 9-35842 行，实测结构）：A2ML 与两份 IF_DATA 都在模块层。
        // 挂载 XCP 后模块层残留 = CANAPE_ADDRESS_UPDATE 那份 IF_DATA + A2ML 各 1。
        var unknown = doc.Modules.SelectMany(m => m.UnknownBlockList).ToList();
        unknown.Count(u => u.BlockType == "IF_DATA").Should().Be(1,
            "CANAPE_ADDRESS_UPDATE 那份仍按未知块原样保真（本轮不建它）");
        unknown.Single(u => u.BlockType == "IF_DATA").RawText.Should().Contain("CANAPE_ADDRESS_UPDATE");
        unknown.Count(u => u.BlockType == "A2ML").Should().Be(1);
    }

    [Fact]
    public void Misplaced_Positional_Item_Degrades_The_Whole_Block_With_A_Line()
    {
        // MAX_CTO 位（第 9 位）写成关键字 → 整块不建模、原样保真、一条提醒指出缺在哪行（spec §9）
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin PROTOCOL_LAYER\n 0x0100 0x07D0 0x2710 0 0 0 0 0  NOT_A_NUMBER 8\n" +
            " BYTE_ORDER_MSB_FIRST ADDRESS_GRANULARITY_BYTE\n/end PROTOCOL_LAYER\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("PROTOCOL_LAYER") && e.Message.Contains("MAX_CTO"));
        var m = r.Value!.Modules[0];
        m.IfDataXcp!.ProtocolLayer.Should().BeNull();
        m.IfDataXcp.Missing.Should().ContainSingle(f => f.Field == "MAX_CTO");
        m.IfDataXcp.Unmodelled.Single().RawText.Should().Contain("BYTE_ORDER_MSB_FIRST",
            "整块降级 = 原样保真，不是丢掉");
    }

    [Fact]
    public void Synthetic_Module_Level_Segment_With_AddressMapping_Parses_Positonally()
    {
        // spec §7.4 parse-time schema 自检的合成覆盖：SEGMENT 5 位置项 +
        // ADDRESS_MAPPING 3 位置项走 schema 校验。占位 record 本轮只存
        // SourceText + Missing，"值入模"= 原文保真 + 零 Missing/Unmodelled；
        // 字段值断言（0/2/0x20015F00/0x8000…）等 T18 拆 record 时补。
        const string a2l = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin SEGMENT\n 0x00 0x02 0x00 0x00 0x00\n" +
            " /begin ADDRESS_MAPPING\n 0x20015F00 0x20015F00 0x8000\n /end ADDRESS_MAPPING\n" +
            "/end SEGMENT\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(a2l);
        r.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Error || e.Severity == ErrorSeverity.Fatal);
        var xcp = r.Value!.Modules[0].IfDataXcp!;
        xcp.Segments.Should().ContainSingle("SEGMENT 在模块级白名单内");
        xcp.Segments[0].Missing.Should().BeEmpty();
        xcp.Segments[0].SourceText.Should().Contain("0x20015F00").And.Contain("0x8000")
            .And.Contain("/begin ADDRESS_MAPPING").And.EndWith("/end SEGMENT");
        xcp.Unmodelled.Should().BeEmpty();
        xcp.Missing.Should().BeEmpty();
    }

    [Fact]
    public void Synthetic_Segment_Positional_Defect_Degrades_With_Missing()
    {
        // 第 2 位 NUMBER_OF_PAGES（uchar）写成关键字 → 整块降级 + Missing 指行（spec §9）。
        // 顺带覆盖 SEGMENT 降级路径（含嵌套 ADDRESS_MAPPING 一起原样保真）。
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin SEGMENT\n 0x00 NOT_A_NUMBER 0x00 0x00 0x00\n" +
            " /begin ADDRESS_MAPPING\n 0x20015F00 0x20015F00 0x8000\n /end ADDRESS_MAPPING\n" +
            "/end SEGMENT\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("SEGMENT") && e.Message.Contains("NUMBER_OF_PAGES"));
        var xcp = r.Value!.Modules[0].IfDataXcp!;
        xcp.Segments.Should().BeEmpty("整块降级 = 不建模");
        xcp.Missing.Should().ContainSingle(f => f.Field == "NUMBER_OF_PAGES");
        xcp.Unmodelled.Single().RawText.Should().Contain("/begin SEGMENT")
            .And.Contain("0x20015F00")
            .And.EndWith("/end SEGMENT");
    }

    [Fact]
    public void MemorySegment_Embedded_XcpIfData_Is_Structured_And_Verbatim()
    {
        // 真机 844+ 行：MEMORY_SEGMENT 内嵌 IF_DATA XCP 自 S1-T18 结构化挂载；
        // 整块 SourceText 仍逐字保真，且不能把模块层挂载搞成重复消费。
        var doc = SampleFiles.LoadReal();
        var embedded = doc.Modules.SelectMany(m => m.MemorySegmentList)
            .Single(s => s.IfDataXcp is not null).IfDataXcp!;
        embedded.Scope.Should().Be(XcpIfDataScope.MemorySegmentLevel);
        embedded.Segments.Should().ContainSingle("真机只有 /begin SEGMENT 一份");
        embedded.SourceText.Should().StartWith("/begin IF_DATA XCP")
            .And.Contain("/begin SEGMENT")
            .And.Contain("ADDRESS_MAPPING")
            .And.EndWith("/end IF_DATA");
    }
}
