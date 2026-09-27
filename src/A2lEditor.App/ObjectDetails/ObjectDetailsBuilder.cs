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
        new DetailRow("Block", "MODULE"),
        new DetailRow("Name", m.Name),
        new DetailRow("Comment", m.Comment),
        new DetailRow("Measurements", Num(m.Measurements.Count)),
        new DetailRow("Characteristics", Num(m.Characteristics.Count)),
        new DetailRow("AXIS_PTS", Num(m.AxisPts.Count)),
        new DetailRow("MEMORY_SEGMENT", Num(m.MemorySegmentList.Count)),
    };

    public static IReadOnlyList<DetailRow> Build(A2lModule module, A2lMeasurement m)
    {
        var cm = FindCompuMethod(module, m.CompuMethod);
        var rows = new List<DetailRow>
        {
            new("Block", "MEASUREMENT"),
            new("Name", m.Name),
            new("LongIdentifier", m.LongIdentifier),
            new("DataType", m.DataType.ToString()),
            new("ECU_ADDRESS", FormatAddress(m.EcuAddressText, m.EcuAddress)),
            new("CompuMethod", m.CompuMethod),
            new("Conversion", DescribeConversion(cm)),
            new("Unit", cm?.Unit ?? ""),
            new("Resolution", m.Resolution),
            new("Accuracy", m.Accuracy),
            new("LowerLimit", m.LowerLimit),
            new("UpperLimit", m.UpperLimit),
        };
        if (!string.IsNullOrEmpty(m.Format)) rows.Add(new("Format", m.Format!));
        if (m.ExtLowerLimit is not null || m.ExtUpperLimit is not null)
            rows.Add(new("EXTENDED_LIMITS", $"{FmtD(m.ExtLowerLimit)} .. {FmtD(m.ExtUpperLimit)}"));
        if (m.IsReadOnly == true) rows.Add(new("Access", "READONLY"));
        return rows;
    }

    public static IReadOnlyList<DetailRow> Build(A2lModule module, A2lCharacteristic c)
    {
        var cm = FindCompuMethod(module, c.Conversion);
        var rows = new List<DetailRow>
        {
            new("Block", "CHARACTERISTIC"),
            new("Name", c.Name),
            new("LongIdentifier", c.LongIdentifier),
            new("Type", c.Type),
            new("RecordLayout", c.RecordLayout),
            new("ECU_ADDRESS", FormatAddress(c.EcuAddressText, c.EcuAddress)),
            new("Conversion", c.Conversion ?? ""),
            new("Conversion detail", DescribeConversion(cm)),
            new("Unit", cm?.Unit ?? ""),
            new("LowerLimit", c.LowerLimit),
            new("UpperLimit", c.UpperLimit),
        };
        if (c.MaxDiff is { Length: > 0 }) rows.Add(new("MaxDiff", c.MaxDiff));
        if (!string.IsNullOrEmpty(c.Format)) rows.Add(new("Format", c.Format!));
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
            rows.Add(new($"Axis[{i}]", $"{a.Attribute} {a.InputQuantity} {a.Conversion} " +
                $"{a.MaxNumberOfAxisPoints} [{a.LowerLimit}..{a.UpperLimit}]"));
        }
        return rows;
    }

    /// <summary>raw → physical。RAT_FUNC/IDENTICAL 可算；其余返回 false（面板显示 unsupported）。</summary>
    public static bool TryComputePhysical(A2lCompuMethod? cm, double raw, out double physical)
    {
        physical = 0;
        if (cm?.Conversion is RatFuncConversion r)
        {
            try { physical = CompuFormula.RatFunc(raw, r); return true; }
            catch (InvalidOperationException) { return false; }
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
        if (cm?.Conversion is IdenticalConversion) { raw = physical; return true; }
        return false;
    }

    public static string DescribeConversion(A2lCompuMethod? cm) => cm switch
    {
        null => "",
        { Conversion: RatFuncConversion r } =>
            $"RAT_FUNC COEFFS {FmtD(r.A)} {FmtD(r.B)} {FmtD(r.C)} {FmtD(r.D)} {FmtD(r.E)} {FmtD(r.F)}" +
            (CompuFormula.IsDegenerate(r) ? "  [DEGENERATE!]" : ""),
        { Conversion: IdenticalConversion } => "IDENTICAL (raw == phys)",
        { Conversion: FormConversion f } => $"FORM {f.Formula}",
        { Conversion: TabVerbConversion t } => $"TAB_VERB ({t.Points.Count} points)",
        { Conversion: UnsupportedConversion u } => $"UNSUPPORTED ({u.Keyword})",
        _ => cm.ConversionType,
    };

    private static A2lCompuMethod? FindCompuMethod(A2lModule module, string? name) =>
        string.IsNullOrEmpty(name) ? null : module.CompuMethods.FirstOrDefault(c => c.Name == name);

    private static string FormatAddress(string? text, ulong? address) =>
        !string.IsNullOrEmpty(text) ? text
        : address is { } a && a != 0 ? "0x" + a.ToString("X")
        : "(none)";

    private static string FmtD(double? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? "";

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);
}
