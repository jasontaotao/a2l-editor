using System.Globalization;
using A2lEditor.Core.Model;

namespace A2lEditor.App.ObjectDetails;

/// <summary>详情面板一行。</summary>
public sealed record DetailRow(string Label, string Value);

/// <summary>
/// P1-2（评审 §5"属性/详情面板"）：树选中对象 → 属性行的纯映射（不触 WPF，可单测）。
/// v1 覆盖 MODULE / MEASUREMENT / CHARACTERISTIC；raw↔physical 计算走 Core 的
/// CompuFormula（RAT_FUNC / IDENTICAL 可算，其余换算类型显示"unsupported"）。
/// </summary>
public static class ObjectDetailsBuilder
{
    public static IReadOnlyList<DetailRow> Build(A2lModule module, A2lModule m) => new[]
    {
        new DetailRow("块", "MODULE"),
        new DetailRow("名称", m.Name),
        new DetailRow("注释", m.Comment),
        new DetailRow("MEASUREMENT 数", Num(m.Measurements.Count)),
        new DetailRow("CHARACTERISTIC 数", Num(m.Characteristics.Count)),
        new DetailRow("AXIS_PTS 数", Num(m.AxisPts.Count)),
        new DetailRow("MEMORY_SEGMENT 数", Num(m.MemorySegmentList.Count)),
    };

    public static IReadOnlyList<DetailRow> Build(A2lModule module, A2lMeasurement m)
    {
        var cm = FindCompuMethod(module, m.CompuMethod);
        var rows = new List<DetailRow>
        {
            new("块", "MEASUREMENT"),
            new("名称", m.Name),
            new("长标识", m.LongIdentifier),
            new("数据类型", m.DataType.ToString()),
            new("ECU_ADDRESS", FormatAddress(m.EcuAddressText, m.EcuAddress)),
            new("换算方法", m.CompuMethod),
            new("换算", DescribeConversion(cm)),
            new("单位", cm?.Unit ?? ""),
            new("分辨率", m.Resolution),
            new("精度", m.Accuracy),
            new("下限", m.LowerLimit),
            new("上限", m.UpperLimit),
        };
        if (!string.IsNullOrEmpty(m.Format)) rows.Add(new("格式", m.Format!));
        if (m.ExtLowerLimit is not null || m.ExtUpperLimit is not null)
            rows.Add(new("EXTENDED_LIMITS", $"{FmtD(m.ExtLowerLimit)} .. {FmtD(m.ExtUpperLimit)}"));
        if (m.IsReadOnly == true) rows.Add(new("访问权限", "READONLY"));
        return rows;
    }

    public static IReadOnlyList<DetailRow> Build(A2lModule module, A2lCharacteristic c)
    {
        var cm = FindCompuMethod(module, c.Conversion);
        var rows = new List<DetailRow>
        {
            new("块", "CHARACTERISTIC"),
            new("名称", c.Name),
            new("长标识", c.LongIdentifier),
            new("类型", c.Type),
            new("记录布局", c.RecordLayout),
            new("ECU_ADDRESS", FormatAddress(c.EcuAddressText, c.EcuAddress)),
            new("换算", c.Conversion ?? ""),
            new("换算详情", DescribeConversion(cm)),
            new("单位", cm?.Unit ?? ""),
            new("下限", c.LowerLimit),
            new("上限", c.UpperLimit),
        };
        if (c.MaxDiff is { Length: > 0 }) rows.Add(new("MaxDiff", c.MaxDiff));
        if (!string.IsNullOrEmpty(c.Format)) rows.Add(new("格式", c.Format!));
        if (c.ExtLowerLimit is not null || c.ExtUpperLimit is not null)
            rows.Add(new("EXTENDED_LIMITS", $"{FmtD(c.ExtLowerLimit)} .. {FmtD(c.ExtUpperLimit)}"));
        if (c.CalAccessKind is not null)
            rows.Add(new("CAL_ACCESS", c.CalAccessKind +
                (c.CalAccessFlags.Count > 0 ? " " + string.Join(" ", c.CalAccessFlags) : "")));
        if (c.MatrixDim is { Length: > 0 })
            rows.Add(new("MATRIX_DIM", string.Join(" ", c.MatrixDim)));
        for (var i = 0; i < c.AxisDescrs.Count; i++)
        {
            var a = c.AxisDescrs[i];
            rows.Add(new($"轴[{i}]", $"{a.Attribute} {a.InputQuantity} {a.Conversion} " +
                $"{a.MaxNumberOfAxisPoints} [{a.LowerLimit}..{a.UpperLimit}]"));
        }
        return rows;
    }

    /// <summary>raw → physical。RAT_FUNC/COEFFS_LINEAR/IDENTICAL 可算；其余返回 false（面板显示 unsupported）。</summary>
    public static bool TryComputePhysical(A2lCompuMethod? cm, double raw, out double physical)
    {
        physical = 0;
        if (cm?.Conversion is RatFuncConversion r)
        {
            try { physical = CompuFormula.RatFunc(raw, r); return true; }
            catch (InvalidOperationException) { return false; }
        }
        if (cm?.Conversion is CoeffsLinearConversion l)
        {
            physical = l.A * raw + l.B;
            return true;
        }
        if (cm?.Conversion is IdenticalConversion) { physical = raw; return true; }
        return false;
    }

    /// <summary>physical → raw（同上口径）。</summary>
    public static bool TryComputeRaw(A2lCompuMethod? cm, double physical, out double raw)
    {
        raw = 0;
        if (cm?.Conversion is RatFuncConversion r)
        {
            try { raw = CompuFormula.InverseRatFunc(physical, r); return true; }
            catch (InvalidOperationException) { return false; }
        }
        if (cm?.Conversion is CoeffsLinearConversion l)
        {
            if (l.A == 0) return false;   // 常值换算不可逆
            raw = (physical - l.B) / l.A;
            return true;
        }
        if (cm?.Conversion is IdenticalConversion) { raw = physical; return true; }
        return false;
    }

    public static string DescribeConversion(A2lCompuMethod? cm) => cm switch
    {
        null => "",
        { Conversion: RatFuncConversion r } =>
            $"RAT_FUNC COEFFS {FmtD(r.A)} {FmtD(r.B)} {FmtD(r.C)} {FmtD(r.D)} {FmtD(r.E)} {FmtD(r.F)}" +
            (CompuFormula.IsDegenerate(r) ? "  [退化换算!]" : ""),
        { Conversion: CoeffsLinearConversion l } =>
            $"COEFFS_LINEAR {FmtD(l.A)} {FmtD(l.B)} (phys = {FmtD(l.A)}·raw + {FmtD(l.B)})",
        { Conversion: IdenticalConversion } => "IDENTICAL（原始值 == 工程值）",
        { Conversion: FormConversion f } => $"FORM {f.Formula}",
        { Conversion: TabVerbConversion t } => $"TAB_VERB（{t.Points.Count} 个点）",
        { Conversion: UnsupportedConversion u } => $"UNSUPPORTED ({u.Keyword})",
        _ => cm.ConversionType,
    };

    private static A2lCompuMethod? FindCompuMethod(A2lModule module, string? name) =>
        string.IsNullOrEmpty(name) ? null : module.CompuMethods.FirstOrDefault(c => c.Name == name);

    private static string FormatAddress(string? text, ulong? address) =>
        !string.IsNullOrEmpty(text) ? text
        : address is { } a && a != 0 ? "0x" + a.ToString("X")
        : "(无)";

    private static string FmtD(double? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? "";

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);
}
