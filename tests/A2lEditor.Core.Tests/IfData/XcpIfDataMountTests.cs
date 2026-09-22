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
    public void MemorySegment_Embedded_XcpIfData_Stays_Verbatim_This_Round()
    {
        // 真机 844+ 行：MEMORY_SEGMENT 内嵌 IF_DATA XCP 本轮不挂载（Task 18 的事），
        // 但必须原样保真在 A2lMemorySegment.IfData，且不能把模块层挂载搞成重复消费。
        var doc = SampleFiles.LoadReal();
        var embedded = doc.Modules.SelectMany(m => m.MemorySegmentList)
            .SelectMany(s => s.IfDataBlocks ?? System.Array.Empty<A2lEditor.Core.Model.A2lUnknownBlock>())
            .Single(u => u.BlockType == "IF_DATA");
        embedded.RawText.Should().StartWith("/begin IF_DATA XCP")
            .And.Contain("/begin SEGMENT")
            .And.Contain("ADDRESS_MAPPING")
            .And.EndWith("/end IF_DATA");
    }
}