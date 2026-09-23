using A2lEditor.Core.Highlighting;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Highlighting;

public class TokenClassifierTests
{
    [Fact]
    public void Classify_EmptyText_ReturnsEmptyList()
    {
        var spans = TokenClassifier.Classify("");
        spans.Should().BeEmpty();
    }

    [Fact]
    public void Classify_BlockKeywords_BeginEnd_AreBlockKeyword()
    {
        var spans = TokenClassifier.Classify("/begin /end");
        spans.Should().HaveCount(2);
        spans.Should().AllSatisfy(s => s.Category.Should().Be(TokenCategory.BlockKeyword));
    }

    [Fact]
    public void Classify_StructuralKeywords_ProjectModule_AreStructuralKeyword()
    {
        var spans = TokenClassifier.Classify("PROJECT MODULE");
        spans.Where(s => s.Category == TokenCategory.StructuralKeyword)
            .Select(s => s.StartOffset)
            .Should().BeEquivalentTo(new[] { 0, 8 });
    }

    [Fact]
    public void Classify_DataTypes_UbyteSbyte_AreDataTypeKeyword()
    {
        var spans = TokenClassifier.Classify("UBYTE SBYTE UWORD SWORD");
        spans.Where(s => s.Category == TokenCategory.DataTypeKeyword)
            .Should().HaveCount(4);
    }

    [Fact]
    public void Classify_StringLiteral_HasCorrectOffset()
    {
        var spans = TokenClassifier.Classify("\"hello\"");
        spans.Should().ContainSingle(s => s.Category == TokenCategory.StringLiteral)
            .Which.StartOffset.Should().Be(0);
    }

    [Fact]
    public void Classify_Number_HexAndDecimal_BothNumber()
    {
        var spans = TokenClassifier.Classify("0x1A 42");
        spans.Where(s => s.Category == TokenCategory.Number)
            .Should().HaveCount(2);
    }

    [Fact]
    public void Classify_Comments_BlockAndLine_AreCommentCategory()
    {
        var spans = TokenClassifier.Classify("/* block */ // line\n");
        spans.Where(s => s.Category == TokenCategory.Comment)
            .Should().HaveCount(2);
    }

    [Fact]
    public void Classify_EscapedNewlineInString_TokensAfterStringStillSpanned()
    {
        // 转义串 \n 在原文里是两个字符（'\'+'n'），解码后的 token.Text 与原文不再逐字匹配。
        // 回归背景（S1 人工验收）：旧实现用 IndexOf 反查偏移，遇转义串失配 → -1 →
        // Classify 的 safety break 静默截断其后所有 token spans（真机 4.2% 处全黑）。
        const string text =
            "/begin MEASUREMENT X \"line1\\nline2\" UBYTE 0x10 0 0 0 0 /end MEASUREMENT";

        var spans = TokenClassifier.Classify(text);

        // 串后至少 5 个 Number token（0x10 与四个 0）必须仍有 span。
        spans.Count(s => s.Category == TokenCategory.Number)
            .Should().BeGreaterThanOrEqualTo(5);

        // 结尾 /end 关键字必须被照亮。
        var endOffset = text.IndexOf("/end", StringComparison.Ordinal);
        spans.Should().Contain(s =>
            s.Category == TokenCategory.BlockKeyword && s.StartOffset == endOffset);
    }

    [Fact]
    public void Classify_EscapedString_SpanCoversRawTextIncludingQuotes()
    {
        // 偏移必须指向原文：span 回读出的片段含首尾引号，且保留原始的 \n 两字符转义。
        const string text =
            "/begin MEASUREMENT X \"line1\\nline2\" UBYTE 0x10 /end MEASUREMENT";

        var span = TokenClassifier.Classify(text)
            .Should().ContainSingle(s => s.Category == TokenCategory.StringLiteral).Which;

        var raw = text.Substring(span.StartOffset, span.Length);
        raw.Should().StartWith("\"").And.EndWith("\"");
        raw.Should().Contain("\\n"); // 转义在原文里原样存在
        text.Substring(span.StartOffset, span.Length)
            .Should().Be("\"line1\\nline2\"");
    }

    [Fact]
    public void Classify_RealMachineSample_CoverageBeyond95Percent()
    {
        // 真机锚点（S1-T25-fix）：1.5MB App_merge_INCA.a2l 含 571 处 \n 转义串。
        // 旧实现最后一个 token span 止于 62,309 字符（4.2%），其后全黑。
        var text = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "samples", "App_merge_INCA.a2l"));

        var spans = TokenClassifier.Classify(text);

        spans.Should().NotBeEmpty();
        // 探针实测（S1-T25-fix 修复后）：82,602 spans / 覆盖率 100.000% / 54ms。
        // 旧实现仅 5,108 spans，止于 62,309 字符（4.2%）。
        spans.Count.Should().BeGreaterThan(60_000);
        var coverage = (double)spans.Max(s => s.StartOffset + s.Length) / text.Length;
        coverage.Should().BeGreaterThan(0.95,
            "token spans must survive past the first escaped string literal");
    }

    [Fact]
    public void Classify_RealMachineSample_EscapedDescriptionHasStringSpan()
    {
        // B2V_ST1_ChgMode 的描述是全文第一个含 \n 转义的字符串（旧实现断点）。
        var text = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "samples", "App_merge_INCA.a2l"));

        var spans = TokenClassifier.Classify(text);
        var nameOffset = text.IndexOf("B2V_ST1_ChgMode", StringComparison.Ordinal);
        nameOffset.Should().BeGreaterThan(0);

        var stringSpan = spans.Should().ContainSingle(s =>
            s.Category == TokenCategory.StringLiteral &&
            s.StartOffset > nameOffset &&
            s.StartOffset < nameOffset + "B2V_ST1_ChgMode".Length + 3).Which;

        var raw = text.Substring(stringSpan.StartOffset, stringSpan.Length);
        raw.Should().StartWith("\"").And.EndWith("\"");
        raw.Should().Contain("\\n");
    }

    [Fact]
    public void Classify_RealMachineSample_SpanOffsetsRoundTripToRawText()
    {
        // 抽样回读：span 指向的原文片段必须是合法 token 原文（字符串含引号、标识符无空白）。
        var text = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "samples", "App_merge_INCA.a2l"));

        var spans = TokenClassifier.Classify(text);

        spans.Where(s => s.Category == TokenCategory.StringLiteral)
            .Take(3)
            .Should().OnlyContain(s =>
                text[s.StartOffset] == '"' &&
                text[s.StartOffset + s.Length - 1] == '"');

        spans.Where(s => s.Category == TokenCategory.Identifier)
            .Take(3)
            .Should().OnlyContain(s =>
                text.Substring(s.StartOffset, s.Length)
                    .All(c => !char.IsWhiteSpace(c) && c != '"' && c != '(' && c != ')'));
    }

    [Fact]
    public void Classify_FullSample_BmsModel_SpansAreSortedAndNonOverlapping()
    {
        var text = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "samples", "BmsModel.a2l"));
        var spans = TokenClassifier.Classify(text);
        spans.Should().NotBeEmpty();
        for (var i = 1; i < spans.Count; i++)
        {
            spans[i].StartOffset.Should().BeGreaterThanOrEqualTo(
                spans[i - 1].StartOffset + spans[i - 1].Length,
                "spans must be sorted and non-overlapping");
        }
    }
}
