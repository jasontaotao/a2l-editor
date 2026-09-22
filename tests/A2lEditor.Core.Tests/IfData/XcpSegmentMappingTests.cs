using A2lEditor.Core;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

// S1-T18：MEMORY_SEGMENT 内嵌 IF_DATA XCP 的 SEGMENT/ADDRESS_MAPPING 结构化
// + 逻辑→物理地址翻译入口（spec §4.6/§4.7-c）。
public class XcpSegmentMappingTests
{
    [Fact]
    public void RealSample_CALROM_Mapping_Triples_And_Page_Conflict()
    {
        var seg = SampleFiles.LoadReal().Modules.SelectMany(m => m.MemorySegmentList)
            .Single(s => s.Name == "CALROM");
        var xcp = seg.IfDataXcp!;
        var sm = xcp.Segments.Single();
        sm.Number.Should().Be(0);
        sm.NumberOfPages.Should().Be(2);   // 与 PAG.MAX_SEGMENTS=1 矛盾（§4.7-c）
        sm.AddressExtension.Should().Be(0);
        sm.Compression.Should().Be(0);
        sm.Encryption.Should().Be(0);
        var map = sm.Mappings.Single();
        (map.LogicalAddress, map.PhysicalAddress, map.Length)
            .Should().Be((0x20015F00UL, 0x20015F00UL, 0x8000UL));

        // 本 ECU 映射前后同地址（不分页），但翻译路径必须存在且被测试覆盖。
        XcpAddressMap.TryTranslate(SampleFiles.LoadReal(), 0x20019CB2, out var phys)
            .Should().BeTrue();
        phys.Should().Be(0x20019CB2UL);

        var note = Asap2PackageApi.CollectCrossChecks(SampleFiles.LoadReal())
            .Single(n => n.Kind == CrossCheckKind.SegmentPageMismatch);
        note.Message.Should().Contain("2").And.Contain("MAX_SEGMENTS");
        note.Severity.Should().Be(ErrorSeverity.Warning);
        note.Lines.Should().HaveCount(2);   // NUMBER_OF_PAGES 与 MAX_SEGMENTS 两处 token 行
    }

    [Fact]
    public void Address_Outside_Every_Segment_Is_Not_Silently_Passed_Through()
    {
        XcpAddressMap.TryTranslate(SampleFiles.LoadReal(), 0x7FFF_FFFF, out _).Should().BeFalse(
            "覆盖不到的地址要说不知道，不能假装映射成立（§4.8）");
    }

    [Fact]
    public void SegmentsCovering_Reports_Only_Real_Coverage()
    {
        var doc = SampleFiles.LoadReal();
        XcpAddressMap.SegmentsCovering(doc, 0x20019CB2)
            .Select(s => s.Name).Should().Equal("CALROM");
        XcpAddressMap.SegmentsCovering(doc, 0x7FFF_FFFF).Should().BeEmpty();
    }
}
