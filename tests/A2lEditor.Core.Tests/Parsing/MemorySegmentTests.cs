using System.IO;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

public class MemorySegmentTests
{
    [Fact]
    public void RealSample_CALROM_Segment_ParsedWithExactPositionalHead()
    {
        var doc = SampleFiles.LoadReal();
        var seg = doc.Modules.SelectMany(m => m.MemorySegmentList)
            .Single(s => s.Name == "CALROM");
        seg.MemoryType.Should().Be("DATA");
        seg.BankType.Should().Be("FLASH");
        seg.Distribution.Should().Be("INTERN");
        seg.Address.Should().Be(0x20015F00);
        seg.Size.Should().Be(0x8000);
        seg.TailFlags.Should().Equal("-1", "-1", "-1", "-1", "-1");
        seg.IfDataXcp.Should().NotBeNull("/begin SEGMENT 就住在它的 IF_DATA XCP 里（S1-T18 结构化）");
    }

    [Fact]
    public void MemorySegment_NoLongerLeaksToModuleLevel()
    {
        var result = Asap131Parser.ParseFile(SampleFiles.RealPath);
        result.Errors.Should().NotContain(e => e.Message.Contains("Unknown block MEMORY_SEGMENT"));
    }

    [Fact]
    public void SemanticEmit_KeepsMemorySegment_VerbatimEnoughToReparse()
    {
        var doc = SampleFiles.LoadReal() with { RawText = "", HasSemanticEdits = true };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);
        var again = Asap131Parser.ParseText(sw.ToString()).Value!;
        var seg = again.Modules.SelectMany(m => m.MemorySegmentList).Single(s => s.Name == "CALROM");
        seg.Address.Should().Be(0x20015F00);
        seg.TailFlags.Should().Equal("-1", "-1", "-1", "-1", "-1");
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SerializerRoundTrip_KeepsMemorySegments(bool useXml)
    {
        var doc = SampleFiles.LoadReal();
        var ser = new A2lDocumentSerializer();
        var roundTripped = useXml
            ? ser.DeserializeFromXml(ser.SerializeToXml(doc))
            : ser.DeserializeFromJson(ser.SerializeToJson(doc));
        var seg = roundTripped.Modules.SelectMany(m => m.MemorySegmentList)
            .Single(s => s.Name == "CALROM");
        seg.MemoryType.Should().Be("DATA");
        seg.Address.Should().Be(0x20015F00);
        seg.Size.Should().Be(0x8000);
        seg.TailFlags.Should().Equal("-1", "-1", "-1", "-1", "-1");
        // S1-T18: XCP 份结构化后，JSON 走 record 构造器自动往返（IfDataXcp 原样
        // 保留）；XML 与模块级 IfDataXcp 同口径不持久化——MemorySegment.SourceText
        // 已持久化兜住 emit 保真，语义重解析会重新挂载。非 XCP 兜底份仍为空。
        if (useXml) seg.IfDataXcp.Should().BeNull();
        else
        {
            seg.IfDataXcp.Should().NotBeNull();
            seg.IfDataXcp!.Segments.Single().Mappings.Should().ContainSingle();
        }
        seg.IfDataBlocks.Should().BeNullOrEmpty();
    }}
