using A2lEditor.Core.Layout;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Layout;

/// S1-T20：受限 FORM 求值器——只支持 + - * / ( ) 数字与 %f/%X 占位；
/// 不支持的写法抛 FormNotSupportedException，绝不静默返回 0（spec §4.8）。
public class FormExpressionTests
{
    [Fact]
    public void Identity_Form_ConvertsBothWays()
    {
        var f = FormExpression.Parse("%f");
        f.Evaluate(42.5).Should().BeApproximately(42.5, 1e-9);
        f.IsInverseSupported.Should().BeTrue();
        f.EvaluateInverse(42.5).Should().BeApproximately(42.5, 1e-9);
    }

    [Fact]
    public void Affine_Form_Evaluates_And_Inverts()
    {
        var f = FormExpression.Parse("%f * 0.1 + 32");
        f.Evaluate(255).Should().BeApproximately(57.5, 1e-9);
        f.IsInverseSupported.Should().BeTrue();
        f.EvaluateInverse(57.5).Should().BeApproximately(255, 1e-9);
    }

    [Fact]
    public void Parenthesised_Affine_Form_Evaluates_And_Inverts()
    {
        // brief 里写的 "(%.f - 32) / 1.8" 是笔误——占位符是 %f，按 (%f - 32) / 1.8 收
        var f = FormExpression.Parse("(%f - 32) / 1.8");
        f.Evaluate(112).Should().BeApproximately(80 / 1.8, 1e-9);
        f.IsInverseSupported.Should().BeTrue();
        f.EvaluateInverse(0).Should().BeApproximately(32, 1e-9);
    }

    [Fact]
    public void NonLinear_Form_IsNot_Invertible()
    {
        var f = FormExpression.Parse("%f * %f");
        f.Evaluate(3).Should().BeApproximately(9, 1e-9);
        f.IsInverseSupported.Should().BeFalse();
    }

    [Fact]
    public void Unsupported_Syntax_Throws()
    {
        var act = () => FormExpression.Parse("sin(%f)");
        act.Should().Throw<FormNotSupportedException>();
    }

    [Theory]
    [InlineData("%f +")]
    [InlineData("(%f")]
    [InlineData("%f / 0")]
    [InlineData("foo(%f)")]
    public void Malformed_Form_Throws_FormNotSupportedException(string text)
    {
        var act = () => FormExpression.Parse(text);
        act.Should().Throw<FormNotSupportedException>();
    }
}
