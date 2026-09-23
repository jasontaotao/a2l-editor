using System;
using System.Collections.Generic;
using System.Globalization;

namespace A2lEditor.Core.Layout;

/// <summary>FORM 公式里出现了受限文法之外的写法（函数、条件、未知变量、括号不配平…）。</summary>
public sealed class FormNotSupportedException : Exception
{
    public FormNotSupportedException(string message) : base(message) { }
}

/// <summary>
/// S1-T20: 受限 FORM 求值器（spec §5.3-3：FORM 换算要能解码）。
/// 只支持 ASAP2 FORM 里常见的算术文法：+ - * / ( ) 数字与 %f/%X（原始值占位）。
/// 不支持的写法（三角函数、条件、未知变量）抛 <see cref="FormNotSupportedException"/>——
/// 由解码链转成 MissingCause.ConversionUnsupported 提醒，绝不返回 0（spec §4.8）。
/// 反解：一元一次（线性 in %f）才有逆，EvaluateInverse 直接移项。
/// </summary>
public sealed class FormExpression
{
    private abstract record Node;
    private sealed record Const(double Value) : Node;
    private sealed record Raw : Node;
    private sealed record Neg(Node Inner) : Node;
    private sealed record Add(Node Left, Node Right) : Node;
    private sealed record Sub(Node Left, Node Right) : Node;
    private sealed record Mul(Node Left, Node Right) : Node;
    private sealed record Div(Node Left, Node Right) : Node;

    private readonly Node _root;

    private FormExpression(Node root, int rawPlaceholders) => (_root, RawPlaceholderCount) = (root, rawPlaceholders);

    /// <summary>占位符出现次数（IsInverseSupported 要求恰一次）。</summary>
    public int RawPlaceholderCount { get; }

    /// <summary>
    /// 只出现一次占位符且对它是线性的（a·raw + b，a≠0）⇒ 可反解。
    /// </summary>
    public bool IsInverseSupported =>
        RawPlaceholderCount == 1 && AnalyzeLinearity(_root) is { IsLinear: true, Scale: not 0 };

    public static FormExpression Parse(string format)
    {
        if (string.IsNullOrWhiteSpace(format))
            throw new FormNotSupportedException("FORM formula is empty");
        var parser = new Parser(Tokenizer.Tokenize(format));
        var root = parser.ParseExpression();
        RejectStaticZeroDivision(root);
        parser.ExpectEnd();
        return new FormExpression(root, parser.Placeholders);
    }

    public double Evaluate(double rawValue) => Eval(_root, rawValue);

    public double EvaluateInverse(double physicalValue)
    {
        var lin = AnalyzeLinearity(_root);
        if (RawPlaceholderCount != 1 || lin is not { IsLinear: true, Scale: var a } || a == 0)
            throw new FormNotSupportedException(
                "FORM inverse not supported: formula must be linear in exactly one raw-value placeholder");
        return (physicalValue - lin.Offset) / a;
    }

    // ---------------- evaluation ----------------

    // 静态可判的除零（除数是字面 0）在 Parse 期就拒绝，别等 Evaluate 才炸。
    private static void RejectStaticZeroDivision(Node node)
    {
        switch (node)
        {
            case Div { Right: Const { Value: 0 } }:
                throw new FormNotSupportedException("FORM division by constant zero (spec §4.8)");
            case Neg n: RejectStaticZeroDivision(n.Inner); break;
            case Add a: RejectStaticZeroDivision(a.Left); RejectStaticZeroDivision(a.Right); break;
            case Sub s: RejectStaticZeroDivision(s.Left); RejectStaticZeroDivision(s.Right); break;
            case Mul m: RejectStaticZeroDivision(m.Left); RejectStaticZeroDivision(m.Right); break;
            case Div d: RejectStaticZeroDivision(d.Left); RejectStaticZeroDivision(d.Right); break;
        }
    }

    private static double Eval(Node node, double raw) => node switch
    {
        Const c => c.Value,
        Raw => raw,
        Neg n => -Eval(n.Inner, raw),
        Add a => Eval(a.Left, raw) + Eval(a.Right, raw),
        Sub s => Eval(s.Left, raw) - Eval(s.Right, raw),
        Mul m => Eval(m.Left, raw) * Eval(m.Right, raw),
        Div d => SafeDiv(Eval(d.Left, raw), Eval(d.Right, raw)),
        _ => throw new FormNotSupportedException($"unsupported FORM node {node.GetType().Name}"),
    };

    private static double SafeDiv(double numerator, double denominator) =>
        denominator == 0
            ? throw new FormNotSupportedException("FORM division by zero — refusing to fake a value (spec §4.8)")
            : numerator / denominator;

    // ---------------- linearity analysis ----------------

    private readonly record struct Linearity(bool IsLinear, double Scale, double Offset);

    private static Linearity AnalyzeLinearity(Node node) => node switch
    {
        Const c => new Linearity(true, 0, c.Value),
        Raw => new Linearity(true, 1, 0),
        Neg n => Flip(AnalyzeLinearity(n.Inner)),
        Add a => Combine(AnalyzeLinearity(a.Left), AnalyzeLinearity(a.Right), +1),
        Sub s => Combine(AnalyzeLinearity(s.Left), AnalyzeLinearity(s.Right), -1),
        Mul m => ScaleByConst(AnalyzeLinearity(m.Left), m.Right) ?? ScaleByConst(AnalyzeLinearity(m.Right), m.Left) ?? default,
        Div d => DivideByConst(AnalyzeLinearity(d.Left), d.Right),
        _ => default, // IsLinear = false
    };

    private static Linearity Flip(Linearity l) => l.IsLinear ? new Linearity(true, -l.Scale, -l.Offset) : default;

    private static Linearity Combine(Linearity l, Linearity r, int sign) =>
        l.IsLinear && r.IsLinear
            ? new Linearity(true, l.Scale + sign * r.Scale, l.Offset + sign * r.Offset)
            : default;

    private static Linearity? ScaleByConst(Linearity l, Node other) =>
        l.IsLinear && other is Const c
            ? new Linearity(true, l.Scale * c.Value, l.Offset * c.Value)
            : null;

    private static Linearity DivideByConst(Linearity l, Node divisor) =>
        divisor is Const c && c.Value != 0 && l.IsLinear
            ? new Linearity(true, l.Scale / c.Value, l.Offset / c.Value)
            : default;

    // ---------------- lexer ----------------

    private enum TokenKind { Number, Placeholder, Plus, Minus, Star, Slash, LParen, RParen, End }

    private readonly record struct Token(TokenKind Kind, string Text);

    private static class Tokenizer
    {
        public static List<Token> Tokenize(string text)
        {
            var tokens = new List<Token>();
            int i = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                switch (ch)
                {
                    case ' ' or '\t':
                        i++;
                        break;
                    case '+': tokens.Add(new(TokenKind.Plus, "+")); i++; break;
                    case '-': tokens.Add(new(TokenKind.Minus, "-")); i++; break;
                    case '*': tokens.Add(new(TokenKind.Star, "*")); i++; break;
                    case '/': tokens.Add(new(TokenKind.Slash, "/")); i++; break;
                    case '(': tokens.Add(new(TokenKind.LParen, "(")); i++; break;
                    case ')': tokens.Add(new(TokenKind.RParen, ")")); i++; break;
                    case '%':
                        // 占位符：%f / %X——% 后必须跟单个字母（原始值占位）。
                        if (i + 1 < text.Length && char.IsLetter(text[i + 1]))
                        {
                            tokens.Add(new(TokenKind.Placeholder, text.Substring(i, 2)));
                            i += 2;
                        }
                        else
                        {
                            throw new FormNotSupportedException(
                                $"unsupported FORM token at {i}: '%' must be followed by a placeholder letter");
                        }
                        break;
                    default:
                        if (char.IsDigit(ch) || ch == '.')
                        {
                            int start = i;
                            while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                            tokens.Add(new(TokenKind.Number, text[start..i]));
                        }
                        else if (char.IsLetter(ch))
                        {
                            // sin( / min( / 任何标识符都不在受限文法里
                            int start = i;
                            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                            throw new FormNotSupportedException(
                                $"unsupported FORM function or identifier '{text[start..i]}' (restricted grammar: + - * / ( ) numbers %f)");
                        }
                        else
                        {
                            throw new FormNotSupportedException($"unsupported FORM character '{ch}' at {i}");
                        }
                        break;
                }
            }
            tokens.Add(new(TokenKind.End, ""));
            return tokens;
        }
    }

    // ---------------- recursive-descent parser ----------------

    private sealed class Parser
    {
        private readonly List<Token> _tokens;
        private int _pos;

        public Parser(List<Token> tokens) => _tokens = tokens;

        private Token Current => _tokens[_pos];

        private Token Advance() => _tokens[_pos++];

        private int _placeholders;

        public int Placeholders => _placeholders;

        public Node ParseExpression() => ParseSum();

        private Node ParseSum()
        {
            var left = ParseProduct();
            while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                var op = Advance().Kind;
                var right = ParseProduct();
                left = op == TokenKind.Plus ? new Add(left, right) : new Sub(left, right);
            }
            return left;
        }

        private Node ParseProduct()
        {
            var left = ParseUnary();
            while (Current.Kind is TokenKind.Star or TokenKind.Slash)
            {
                var op = Advance().Kind;
                var right = ParseUnary();
                left = op == TokenKind.Star ? new Mul(left, right) : new Div(left, right);
            }
            return left;
        }

        private Node ParseUnary()
        {
            if (Current.Kind == TokenKind.Minus)
            {
                Advance();
                return new Neg(ParseUnary());
            }
            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            switch (Current.Kind)
            {
                case TokenKind.Number:
                {
                    var text = Advance().Text;
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                        throw new FormNotSupportedException($"invalid FORM number '{text}'");
                    return new Const(value);
                }
                case TokenKind.Placeholder:
                    Advance();
                    _placeholders++;
                    return new Raw();
                case TokenKind.LParen:
                {
                    Advance();
                    var inner = ParseSum();
                    if (Current.Kind != TokenKind.RParen)
                        throw new FormNotSupportedException("unbalanced '(' in FORM formula");
                    Advance();
                    return inner;
                }
                default:
                    throw new FormNotSupportedException(
                        $"unexpected FORM token '{Current.Text}' (restricted grammar: + - * / ( ) numbers %f)");
            }
        }

        public void ExpectEnd()
        {
            if (Current.Kind != TokenKind.End)
                throw new FormNotSupportedException($"unexpected trailing FORM token '{Current.Text}'");
        }
    }
}








