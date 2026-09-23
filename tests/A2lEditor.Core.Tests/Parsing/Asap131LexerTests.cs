using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

public sealed class Asap131LexerTests
{
    [Fact]
    public void EmptyInputProducesOnlyEof()
    {
        var tokens = new Asap131Lexer(string.Empty).Tokenize();

        tokens.Should().ContainSingle();
        tokens[0].Kind.Should().Be(TokenKind.Eof);
    }

    [Fact]
    public void KeywordIsRecognized()
    {
        var tokens = new Asap131Lexer("/begin PROJECT").Tokenize();

        tokens[0].Should().BeEquivalentTo(new Token(TokenKind.Keyword, "/begin", 1, 1, 0, 6));
        tokens[1].Should().BeEquivalentTo(new Token(TokenKind.Keyword, "PROJECT", 1, 8, 7, 14));
    }

    [Fact]
    public void StringLiteralPreservesText()
    {
        var tokens = new Asap131Lexer("\"BMS Model\"").Tokenize();

        tokens[0].Should().BeEquivalentTo(new Token(TokenKind.StringLiteral, "BMS Model", 1, 1, 0, 11));
    }

    [Fact]
    public void HexNumberIsRecognized()
    {
        var tokens = new Asap131Lexer("0x1A").Tokenize();

        tokens[0].Should().BeEquivalentTo(new Token(TokenKind.Number, "0x1A", 1, 1, 0, 4));
    }

    [Fact]
    public void CommentsAreSkipped()
    {
        var tokens = new Asap131Lexer("/* comment */ PROJECT // comment\n MODULE").Tokenize();

        tokens.Select(token => token.Text).Should().Equal("PROJECT", "MODULE", string.Empty);
    }

    [Fact]
    public void BmsModelFixtureProducesTokens()
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "BmsModel.a2l");
        var text = File.ReadAllText(fixturePath);

        var tokens = new Asap131Lexer(text).Tokenize();

        tokens.Should().NotBeEmpty();
        tokens.Should().Contain(token => token.Kind == TokenKind.Keyword && token.Text == "/begin");
        tokens[^1].Kind.Should().Be(TokenKind.Eof);
    }

    [Fact]
    public void HexNumberMidLine_DoesNotDriftLineNumbers()
    {
        // v0.20 bug: 每个十六进制字面量的 "0x" 消费带 1 次虚假换行，
        // 同一行后续 token 的 Line 被虚增。
        var tokens = new Asap131Lexer("A 0x1A B").Tokenize();

        tokens[2].Should().BeEquivalentTo(new Token(TokenKind.Identifier, "B", 1, 8, 7, 8));
    }

    [Fact]
    public void BlockComment_NewlinesCountedExactly()
    {
        // 注释以 "/*\n" 开头 —— v0.20 的 Advance(Advance(0)) 盲吃 2 字符
        // 不记账，紧跟 "/*" 的换行丢失 → PROJECT 被算到第 3 行（真实第 4 行）。
        var tokens = new Asap131Lexer("/*\na\nb */\nPROJECT").Tokenize();

        tokens[0].Should().BeEquivalentTo(new Token(TokenKind.Keyword, "PROJECT", 4, 1, 10, 17));
    }

    [Fact]
    public void BlockComment_SameLineNextToken_ColumnAccurate()
    {
        var tokens = new Asap131Lexer("/* hi */ PROJECT").Tokenize();

        tokens[0].Should().BeEquivalentTo(new Token(TokenKind.Keyword, "PROJECT", 1, 10, 9, 16));
    }

    [Fact]
    public void StringEscape_KeepsLineAccurate()
    {
        // A2L 源文: "a\"b" X —— 转义引号不应产生虚假换行。
        var tokens = new Asap131Lexer("\"a\\\"b\" X").Tokenize();

        tokens[1].Should().BeEquivalentTo(new Token(TokenKind.Identifier, "X", 1, 8, 7, 8));
    }
}
