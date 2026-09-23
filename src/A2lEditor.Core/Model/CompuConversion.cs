using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace A2lEditor.Core.Model;

/// <summary>
/// S1-T20: COMPU_METHOD 的换算代数（spec §5.3-3 / §6）。
/// <see cref="A2lCompuMethod.Conversion"/> 是权威；ConversionType 字符串仅用于
/// 显示与 Diff。JSON 快照契约（§5.5-3）用 "kind" 判别符，从 S1 起固定。
/// 注：不用 record——TabVerbConversion 的表体必须逐点结构相等（record 自动相等
/// 对集合成员是引用相等，会给 Diff/JSON 往返造假变化），所以家族统一手写相等性。
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(IdenticalConversion), "identical")]
[JsonDerivedType(typeof(RatFuncConversion), "rat-func")]
[JsonDerivedType(typeof(CoeffsLinearConversion), "coeffs-linear")]
[JsonDerivedType(typeof(FormConversion), "form")]
[JsonDerivedType(typeof(TabVerbConversion), "tab-verb")]
[JsonDerivedType(typeof(UnsupportedConversion), "unsupported")]
public abstract class CompuConversion
{
}

/// <summary>IDENTICAL：phys = raw。</summary>
public sealed class IdenticalConversion : CompuConversion
{
    public bool Equals(IdenticalConversion? other) => other is not null;
    public override bool Equals(object? obj) => obj is IdenticalConversion;
    public override int GetHashCode() => typeof(IdenticalConversion).GetHashCode();
    public static bool operator ==(IdenticalConversion? left, IdenticalConversion? right) =>
        left is null ? right is null : left.Equals(right);
    public static bool operator !=(IdenticalConversion? left, IdenticalConversion? right) => !(left == right);
    public override string ToString() => "IdenticalConversion { }";
}

/// <summary>
/// RAT_FUNC COEFFS a b c d e f：phys = (A·x² + B·x + C) / (D·x² + E·x + F)。
/// 这是 ASAP2 标准序——恒等 `COEFFS 0 1 0 0 0 1` 得 phys = x。
/// （brief 原文公式 (E·x²+D·x+F)/(C·x²+B·x+A) 与其自带测试及真机恒等系数
/// 互相矛盾，已裁决按 ASAP2 标准序落，见 task-20-report 偏离记录。）
/// 换算一律走 <see cref="CompuFormula"/>，别在消费者侧各写一份。
/// </summary>
public sealed class RatFuncConversion : CompuConversion
{
    public RatFuncConversion(double a, double b, double c, double d, double e, double f)
    {
        A = a; B = b; C = c; D = d; E = e; F = f;
    }

    public double A { get; init; }
    public double B { get; init; }
    public double C { get; init; }
    public double D { get; init; }
    public double E { get; init; }
    public double F { get; init; }

    public bool Equals(RatFuncConversion? other) =>
        other is not null &&
        A == other.A && B == other.B && C == other.C &&
        D == other.D && E == other.E && F == other.F;

    public override bool Equals(object? obj) => obj is RatFuncConversion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(A, B, C, D, E, F);

    public static bool operator ==(RatFuncConversion? left, RatFuncConversion? right) =>
        left is null ? right is null : left.Equals(right);
    public static bool operator !=(RatFuncConversion? left, RatFuncConversion? right) => !(left == right);
    public override string ToString() =>
        $"RatFuncConversion {{ A = {A}, B = {B}, C = {C}, D = {D}, E = {E}, F = {F} }}";
}

/// <summary>COEFFS_LINEAR a b：phys = A·x + B。</summary>
public sealed class CoeffsLinearConversion : CompuConversion
{
    public CoeffsLinearConversion(double a, double b)
    {
        A = a;
        B = b;
    }

    public double A { get; init; }
    public double B { get; init; }

    public bool Equals(CoeffsLinearConversion? other) =>
        other is not null && A == other.A && B == other.B;

    public override bool Equals(object? obj) => obj is CoeffsLinearConversion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(A, B);

    public static bool operator ==(CoeffsLinearConversion? left, CoeffsLinearConversion? right) =>
        left is null ? right is null : left.Equals(right);
    public static bool operator !=(CoeffsLinearConversion? left, CoeffsLinearConversion? right) => !(left == right);
    public override string ToString() => $"CoeffsLinearConversion {{ A = {A}, B = {B} }}";
}

/// <summary>FORM：公式串原样承载；求值走 <see cref="Layout.FormExpression"/>（受限文法）。</summary>
public sealed class FormConversion : CompuConversion
{
    public FormConversion(string formula) => Formula = formula;

    public string Formula { get; init; }

    public bool Equals(FormConversion? other) =>
        other is not null && string.Equals(Formula, other.Formula, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is FormConversion other && Equals(other);

    public override int GetHashCode() => Formula.GetHashCode(StringComparison.Ordinal);

    public static bool operator ==(FormConversion? left, FormConversion? right) =>
        left is null ? right is null : left.Equals(right);
    public static bool operator !=(FormConversion? left, FormConversion? right) => !(left == right);
    public override string ToString() => $"FormConversion {{ Formula = {Formula} }}";
}

/// <summary>查表的一个折点：原始值 → 文字值。</summary>
public sealed record CompuAxisPoint(double RawValue, string Text);

/// <summary>
/// TAB_VERB 表体；TAB_NOINTP 用 NoInterpolation = true 表达（同一形状）。
/// </summary>
public sealed class TabVerbConversion : CompuConversion
{
    public TabVerbConversion(bool noInterpolation, IReadOnlyList<CompuAxisPoint> points, bool interpolateBetween)
    {
        NoInterpolation = noInterpolation;
        Points = points;
        InterpolateBetween = interpolateBetween;
    }

    public bool NoInterpolation { get; init; }
    public IReadOnlyList<CompuAxisPoint> Points { get; init; }
    public bool InterpolateBetween { get; init; }

    // record 的自动相等对集合成员是引用相等——表体必须逐点结构相等，
    // 否则 Diff 会对"内容相同、实例不同"的两份解析结果报假变化（T9 纪律）。
    public bool Equals(TabVerbConversion? other) =>
        other is not null &&
        NoInterpolation == other.NoInterpolation &&
        InterpolateBetween == other.InterpolateBetween &&
        Points.SequenceEqual(other.Points);

    public override bool Equals(object? obj) => obj is TabVerbConversion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(NoInterpolation);
        hash.Add(InterpolateBetween);
        foreach (var p in Points) hash.Add(p);
        return hash.ToHashCode();
    }

    public static bool operator ==(TabVerbConversion? left, TabVerbConversion? right) =>
        left is null ? right is null : left.Equals(right);
    public static bool operator !=(TabVerbConversion? left, TabVerbConversion? right) => !(left == right);
    public override string ToString() =>
        new StringBuilder("TabVerbConversion { NoInterpolation = ").Append(NoInterpolation)
            .Append(", Points = [").Append(string.Join(", ", Points.Select(p => p.ToString())))
            .Append("], InterpolateBetween = ").Append(InterpolateBetween).Append(" }").ToString();
}

/// <summary>
/// 本轮未建模语义的换算（畸形 COEFFS / TAB_INH / 未知类型，spec §5.3-3 与 §5.5-3：
/// 报提醒并原样保真，绝不静默丢表体、绝不静默返回 0）。
/// </summary>
public sealed class UnsupportedConversion : CompuConversion
{
    public UnsupportedConversion(string keyword, string rawBody)
    {
        Keyword = keyword;
        RawBody = rawBody;
    }

    public string Keyword { get; init; }
    public string RawBody { get; init; }

    public bool Equals(UnsupportedConversion? other) =>
        other is not null &&
        string.Equals(Keyword, other.Keyword, StringComparison.Ordinal) &&
        string.Equals(RawBody, other.RawBody, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is UnsupportedConversion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Keyword, RawBody);

    public static bool operator ==(UnsupportedConversion? left, UnsupportedConversion? right) =>
        left is null ? right is null : left.Equals(right);
    public static bool operator !=(UnsupportedConversion? left, UnsupportedConversion? right) => !(left == right);
    public override string ToString() =>
        $"UnsupportedConversion {{ Keyword = {Keyword}, RawBody = {RawBody} }}";
}

/// <summary>
/// 唯一正确的 RAT_FUNC 公式（写死一处，别让每个消费者各背一遍）。
/// </summary>
public static class CompuFormula
{
    /// <summary>phys = (A·x² + B·x + C) / (D·x² + E·x + F)。</summary>
    public static double RatFunc(double raw, RatFuncConversion c)
    {
        if (IsDegenerate(c))
            throw new InvalidOperationException(
                "degenerate conversion: identically-zero numerator or denominator (spec §4.8, never fake a value)");
        return (c.A * raw * raw + c.B * raw + c.C) / (c.D * raw * raw + c.E * raw + c.F);
    }

    /// <summary>
    /// 解 p = (A·x²+B·x+C)/(D·x²+E·x+F) 的 x：(A−pD)x² + (B−pE)x + (C−pF) = 0。
    /// 线性时直接反解；二次取实根（两根取数值稳定侧的大模根——按量程消歧留 S5）；
    /// 无实根/无解抛 InvalidOperationException。
    /// </summary>
    public static double InverseRatFunc(double phys, RatFuncConversion c)
    {
        if (IsDegenerate(c))
            throw new InvalidOperationException(
                "degenerate conversion: identically-zero numerator or denominator (spec §4.8, never fake a value)");
        double qa = c.A - phys * c.D;
        double qb = c.B - phys * c.E;
        double qc = c.C - phys * c.F;

        if (qa == 0)
        {
            if (qb == 0)
                throw new InvalidOperationException(
                    $"no inverse: conversion is constant for phys={phys} (spec §4.8)");
            return -qc / qb;
        }

        var disc = qb * qb - 4 * qa * qc;
        if (disc < 0)
            throw new InvalidOperationException($"no real inverse root for phys={phys} (spec §4.8)");
        var sqrt = Math.Sqrt(disc);
        // 数值稳定二次求根：q 与 -qb 同号；两个根是 q/qa 与 qc/q。
        var q = -(qb + (qb >= 0 ? sqrt : -sqrt)) / 2;
        var r1 = q / qa;
        var r2 = q != 0 ? qc / q : r1;
        return Math.Abs(r1) >= Math.Abs(r2) ? r1 : r2;
    }

    /// <summary>
    /// 退化判定（§4.8 不说谎）：分母恒 0（D=E=F=0，恒除零）或分子恒 0
    /// （A=B=C=0，phys 恒 0——正是"静默返 0"病灶）都算退化。
    /// </summary>
    public static bool IsDegenerate(RatFuncConversion c) =>
        (c.D == 0 && c.E == 0 && c.F == 0) || (c.A == 0 && c.B == 0 && c.C == 0);
}


