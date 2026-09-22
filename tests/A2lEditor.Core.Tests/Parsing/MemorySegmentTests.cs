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
        seg.IfDataBlocks.Should().NotBeEmpty("/begin SEGMENT 就住在它的 IF_DATA XCP 里");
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
        seg.IfDataBlocks.Should().NotBeEmpty();
        seg.IfDataBlocks![0].RawText.Should().Contain("/begin SEGMENT").And.Contain("/end IF_DATA");
    }}
