using System;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Serialization;

public class StringLiteralEscaperTests
{
    [Fact]
    public void Escape_Null_Throws()
    {
        var act = () => StringLiteralEscaper.Escape(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Escape_Empty_ReturnsEmpty()
    {
        StringLiteralEscaper.Escape("").Should().Be("");
    }

    [Fact]
    public void Escape_PlainText_ReturnsUnchanged()
    {
        StringLiteralEscaper.Escape("hello world").Should().Be("hello world");
    }

    [Fact]
    public void Escape_Quotes_Escaped_BackslashPairs_Preserved()
    {
        // S1-T25-fix3 pair-copy 规则（与 lexer ReadString 镜像）：`\`+字符 的对子
        // 原样保留（旧版把 `\` 翻倍，会让真机 `\n` 转义滚雪球成 `\\n`）；
        // 只有独立的 `"` 才转义成 `\"`。
        StringLiteralEscaper.Escape("hello \"world\" with \\backslash")
            .Should().Be("hello \\\"world\\\" with \\backslash");
    }

    [Fact]
    public void Escape_BackslashN_Pair_PreservedVerbatim()
    {
        // 真机 571 处描述串含 `\n` 转义——emit 必须逐字带回。
        StringLiteralEscaper.Escape("Reserved\\n      0x1: DC").Should().Be("Reserved\\n      0x1: DC");
    }

    [Fact]
    public void Escape_IsIdempotent_OnItsOwnOutput()
    {
        // 语义 emit 往返稳定性：Escape(Escape(x)) == Escape(x)。
        var once = StringLiteralEscaper.Escape("a \"b\" c\\n d");
        StringLiteralEscaper.Escape(once).Should().Be(once);
    }

    [Fact]
    public void Escape_NewlinesCarriageReturnsTabs_PassThrough()
    {
        // 控制字符不经转义直接通过——A2L lexer (ReadString) 不解释 \n \r \t 转义序列，
        // 所以 escaper 也不产生它们。多行字符串由 lexer 原生支持（读取到闭合 " 为止）。
        var input = "line1\nline2\r\ttab";
        StringLiteralEscaper.Escape(input).Should().Be(input);
    }
}