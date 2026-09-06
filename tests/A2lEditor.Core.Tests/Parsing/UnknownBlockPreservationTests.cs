using System.IO;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// <summary>
/// v0.21 B1: 解析器不认识的块（IF_DATA/FUNCTION/COMPU_VTAB/…）必须原样保留，
/// 语义编辑（RawText 清空 → Writer 重写）后不得丢失。
/// </summary>
public class UnknownBlockPreservationTests
{
    private const string UnknownBlockDoc =
        "/begin PROJECT P \"c\"\n" +
        "/begin MODULE M \"m\"\n" +
        "/begin MEASUREMENT x \"d\" UBYTE CM 1 1 0 100 /end MEASUREMENT\n" +
        "/begin IF_DATA 0x1234\n" +
        "  DA_BLOCK \"XCP\" 1 2\n" +
        "/end IF_DATA\n" +
        "/end MODULE\n" +
        "/end PROJECT\n";

    [Fact]
    public void ModuleLevel_UnknownBlock_PreservedInModel()
    {
        var doc = Asap131Parser.ParseText(UnknownBlockDoc).Value!;

        var unknown = doc.Modules[0].UnknownBlockList;
        unknown.Should().HaveCount(1);
        unknown[0].BlockType.Should().Be("IF_DATA");
        unknown[0].RawText.Should().Contain("/begin IF_DATA 0x1234");
        unknown[0].RawText.Should().Contain("DA_BLOCK \"XCP\" 1 2");
        unknown[0].RawText.Should().Contain("/end IF_DATA");
    }

    [Fact]
    public void UnknownBlock_RawTextIsVerbatimSourceSpan()
    {
        var doc = Asap131Parser.ParseText(UnknownBlockDoc).Value!;

        doc.Modules[0].UnknownBlockList[0].RawText.Should().Be(
            "/begin IF_DATA 0x1234\n  DA_BLOCK \"XCP\" 1 2\n/end IF_DATA",
            "捕获的必须是源文逐字节 span（含缩进与换行，仅去尾空白）");
    }

    [Fact]
    public void ProjectLevel_UnknownBlock_PreservedInModel()
    {
        const string text =
            "/begin PROJECT P \"c\"\n" +
            "/begin FUNCTION \"f\" \"desc\"\n" +
            "/end FUNCTION\n" +
            "/begin MODULE M \"m\"\n" +
            "/end MODULE\n" +
            "/end PROJECT\n";

        var doc = Asap131Parser.ParseText(text).Value!;

        doc.UnknownBlockList.Should().HaveCount(1);
        doc.UnknownBlockList[0].BlockType.Should().Be("FUNCTION");
    }

    [Fact]
    public void ClearedRawText_WriterEmitsUnknownBlocks_RoundTrips()
    {
        var doc = Asap131Parser.ParseText(UnknownBlockDoc).Value!;
        doc = doc with { RawText = "" };

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc, sw);

        var output = sw.ToString();
        output.Should().Contain("/begin IF_DATA 0x1234");
        output.Should().Contain("/end IF_DATA");

        // 写回结果再解析，未知块仍然在模型里。
        var reparsed = Asap131Parser.ParseText(output).Value!;
        reparsed.Modules[0].UnknownBlockList.Should().HaveCount(1);
    }

    [Fact]
    public void SemanticEdit_AfterMapStyleAddressUpdate_KeepsUnknownBlocks()
    {
        // MAP 应用路径: doc with { RawText = "" } 后 Writer 重写 —— 未知块必须幸存。
        var doc = Asap131Parser.ParseText(UnknownBlockDoc).Value!;
        var edited = doc with { RawText = "" };

        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(edited, sw);

        sw.ToString().Should().Contain("DA_BLOCK \"XCP\" 1 2",
            "语义保存是 v0.20 静默销毁 IF_DATA/XCP 配置的现场，必须原样保留");
    }
}
