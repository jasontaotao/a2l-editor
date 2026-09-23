using System.IO;
using System.Text.RegularExpressions;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.RoundTrip;

/// <summary>
/// 语义保存绝不能销毁"模型没建、文件里写了"的属性（FORMAT / EXTENDED_LIMITS …，
/// spec §8.3）。硬数字口径：真机样本 App_merge_INCA.a2l 里 `FORMAT "` 共 2503 处
/// （实测钉死，不许用动态计算掩盖回归）。
/// </summary>
public class ObjectSourceTextFidelityTests
{
    private const string Probe = "B2V_ST1_ChgMode";
    private const int ExpectedFormatCount = 2503;

    [Fact]
    public void RealSample_Measurement_Carries_Whole_Block_Source_Span()
    {
        var m = SampleFiles.LoadReal().Modules.SelectMany(x => x.Measurements).Single(x => x.Name == Probe);
        m.SourceText.Should().NotBeNull();
        m.SourceText.Should().StartWith("/begin MEASUREMENT").And.Contain("FORMAT \"%3.0\"")
            .And.EndWith("/end MEASUREMENT");
        // S1-T11b: FORMAT 已建强类型——不再落 BodyTail（同一文本不许两处存）。
        m.Format.Should().Be("%3.0");
        m.BodyTail.Should().NotContain("FORMAT");
    }

    [Fact]
    public void SemanticEmit_WithNo_Edits_Keeps_Every_Attribute_That_Exists()
    {
        var doc = SampleFiles.LoadReal();
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(doc with { RawText = "", HasSemanticEdits = true }, sw);
        Regex.Matches(sw.ToString(), "FORMAT \"").Count.Should().Be(ExpectedFormatCount);
    }

    [Fact]
    public void Edited_Object_Still_Emits_Its_Tail()
    {
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var target = module.Measurements.Single(m => m.Name == Probe);
        var edited = target.WithEditedAddress(0x1234, "0x1234");
        edited.SourceText.Should().BeNull("编辑入口必须显式清掉原文 span（冻结规则）");
        var sem = doc with
        {
            RawText = "",
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Measurements = m.Measurements.Select(x => x == target ? edited : x).ToList() }
                : m).ToList()
        };
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(sem, sw);
        var outText = sw.ToString();
        outText.Should().Contain(Probe).And.Contain("0x1234");
        Regex.Matches(outText, "FORMAT \"").Count.Should().Be(ExpectedFormatCount,
            "改一个对象的地址不得让别的对象的 FORMAT 消失");
        // 被编辑对象自己的 FORMAT 由强类型字段 emit（S1-T11b），不再依赖尾巴贴回。
        Regex.Matches(outText, "FORMAT \"%3.0\"").Count.Should().BeGreaterOrEqualTo(1);
    }

    private static string? NormalizeNewlines(string? s) => s?.Replace("\r\n", "\n");

    [Theory]
    [InlineData("json")]
    [InlineData("xml")]
    public void Serializer_RoundTrip_Preserves_SourceText_And_BodyTail(string format)
    {
        var doc = SampleFiles.LoadReal();
        var expected = doc.Modules.SelectMany(x => x.Measurements).Single(x => x.Name == Probe);
        var serializer = new A2lDocumentSerializer();

        var roundTripped = format == "json"
            ? serializer.DeserializeFromJson(serializer.SerializeToJson(doc))
            : serializer.DeserializeFromXml(serializer.SerializeToXml(doc));

        var actual = roundTripped.Modules.SelectMany(x => x.Measurements).Single(x => x.Name == Probe);
        // XML 文本节点按 XML 规范把 CRLF 归一成 LF（与既有 RawText 元素同一已知损耗），
        // 比较前统一换行；JSON 无此问题。
        NormalizeNewlines(actual.SourceText).Should().Be(NormalizeNewlines(expected.SourceText));
        NormalizeNewlines(actual.BodyTail).Should().Be(NormalizeNewlines(expected.BodyTail));
    }
}
