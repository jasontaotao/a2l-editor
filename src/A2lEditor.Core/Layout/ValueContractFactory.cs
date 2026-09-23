using System;
using System.Collections.Generic;
using System.Globalization;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T21: 合同工厂——"只要一个对象"的便捷入口；全量入口是
/// <see cref="Asap2PackageApi.Contracts(A2lDocument)"/>（解析期一次建好 §5.3-1，
/// 收包线程只查 ContractSet，不许现建）。
/// </summary>
public static class ValueContractFactory
{
    public static ValueContract For(A2lDocument doc, A2lMeasurement m) =>
        Builder.BuildMeasurement(doc, m);

    public static ValueContract For(A2lDocument doc, A2lCharacteristic c) =>
        Builder.BuildCharacteristic(doc, c);

    public static ValueContract For(A2lDocument doc, A2lAxisPts a) =>
        Builder.BuildAxisPts(doc, a);
}

/// <summary>三条构造路径共用的取数逻辑（模块解析、端序、COMPU_METHOD/RECORD_LAYOUT 查找）。</summary>
internal static class Builder
{
    private sealed record Context(A2lDocument Doc, A2lModule Module, bool BigEndian, uint MaxOdtEntrySizeDaq)
    {
        public A2lCompuMethod? FindCompuMethod(string name)
        {
            foreach (var cm in Module.CompuMethods)
                if (string.Equals(cm.Name, name, StringComparison.Ordinal))
                    return cm;
            foreach (var mod in Doc.Modules)
            foreach (var cm in mod.CompuMethods)
                if (string.Equals(cm.Name, name, StringComparison.Ordinal))
                    return cm;
            return null;
        }

        public A2lRecordLayout? FindRecordLayout(string name)
        {
            foreach (var rl in Module.RecordLayouts)
                if (string.Equals(rl.Name, name, StringComparison.Ordinal))
                    return rl;
            foreach (var mod in Doc.Modules)
            foreach (var rl in mod.RecordLayouts)
                if (string.Equals(rl.Name, name, StringComparison.Ordinal))
                    return rl;
            return null;
        }
    }

    private static Context ContextOf(A2lDocument doc, A2lModule module)
    {
        // 端序只认 MOD_COMMON（§4.7-a）；缺 MOD_COMMON 按 ASAP2 缺省 MSB_LAST（解析器同口径）。
        var bigEndian = doc.ModCommon?.ByteOrder == A2lByteOrder.MSB_FIRST;
        var maxEntry = module.IfDataXcp?.Daq?.MaxOdtEntrySizeDaq ?? 4;
        return new Context(doc, module, bigEndian, maxEntry);
    }

    private static A2lModule? FindOwningModule(A2lDocument doc, Func<A2lModule, bool> contains)
    {
        foreach (var module in doc.Modules)
            if (contains(module))
                return module;
        return doc.Modules.Count > 0 ? doc.Modules[0] : null;
    }

    // ------------------------------------------------------------------
    // MEASUREMENT：元素类型自带，长度 = SizeOf(DataType)
    // ------------------------------------------------------------------

    internal static ValueContract BuildMeasurement(A2lDocument doc, A2lMeasurement m)
    {
        var module = FindOwningModule(doc, mod => mod.Measurements.Contains(m))!;
        var ctx = ContextOf(doc, module);
        var notes = new List<ValueNote>();

        var elem = ByteLayout.SizeOf(m.DataType);
        var segments = SegmentList(m.EcuAddress, m.EcuAddressText, elem, notes, m.SourceLines.Start);

        var (conversion, unit) = ResolveCompuMethod(ctx, m.CompuMethod, notes, m.SourceLines.Start);
        var (isWritable, accessSource) = ResolveAccess(
            declaredReadOnly: m.IsReadOnly == true || TailHasReadOnlyToken(m.BodyTail) || TailHasToken(m.BodyTail, "WRITE_NO_ACCESS"),
            inferredWritable: false, notes, m.SourceLines.Start, m.Name);

        return new ValueContract(
            m.Name, A2lObjectCategory.Measurement, null,
            segments, elem, m.DataType, ctx.BigEndian,
            unit, m.Format,
            ParseLimit(m.LowerLimit), ParseLimit(m.UpperLimit), m.ExtLowerLimit, m.ExtUpperLimit,
            isWritable, accessSource, conversion,
            new AcquisitionSuitability(elem, ctx.MaxOdtEntrySizeDaq, segments.Count > 0),
            axis: null, comment: m.LongIdentifier, notes, m.SourceLines.Start);
    }

    // ------------------------------------------------------------------
    // AXIS_PTS：长度 = 点数 × SizeOf(自身 RECORD_LAYOUT 的 FNC_VALUES 类型)
    // ------------------------------------------------------------------

    internal static ValueContract BuildAxisPts(A2lDocument doc, A2lAxisPts a)
    {
        var module = FindOwningModule(doc, mod => mod.AxisPts.Contains(a))!;
        var ctx = ContextOf(doc, module);
        var notes = new List<ValueNote>();

        var dataType = ResolveElementDataType(ctx, a.RecordLayout, notes, a.SourceLines.Start,
            preferred: "AXIS_PTS_X", fallback: "FNC_VALUES");
        int total = 0;
        if (dataType is { } dt && a.NumberOfAxisPts is { } points)
            total = points * ByteLayout.SizeOf(dt);
        else if (a.NumberOfAxisPts is null)
            notes.Add(new ValueNote(MissingCause.SegmentMissing,
                $"AXIS_PTS '{a.Name}': NUMBER_OF_AXIS_POINTS missing, length unknown (spec §4.8)",
                a.SourceLines.Start));

        var segments = SegmentList(a.EcuAddress, a.EcuAddressText, total, notes, a.SourceLines.Start);
        var (conversion, unit) = ResolveCompuMethod(ctx, a.CompuMethod, notes, a.SourceLines.Start);
        var (isWritable, accessSource) = ResolveAccess(
            declaredReadOnly: TailHasReadOnlyToken(a.BodyTail) || TailHasToken(a.BodyTail, "WRITE_NO_ACCESS"),
            inferredWritable: false, notes, a.SourceLines.Start, a.Name);

        return new ValueContract(
            a.Name, A2lObjectCategory.AxisPts, null,
            segments, total, dataType, ctx.BigEndian,
            unit, a.Format,
            ParseLimit(a.LowerLimit), ParseLimit(a.UpperLimit), a.ExtLowerLimit, a.ExtUpperLimit,
            isWritable, accessSource, conversion,
            new AcquisitionSuitability(total, ctx.MaxOdtEntrySizeDaq, segments.Count > 0),
            axis: null, comment: a.LongIdentifier, notes, a.SourceLines.Start);
    }

    // ------------------------------------------------------------------
    // CHARACTERISTIC：VALUE=标量；CURVE=点数×元素；VAL_BLK=MATRIX_DIM[0]×元素；
    // MAP=两轴点数相乘×元素；>2 维报警不猜（长度来源全在 Task 9b 供的数上）
    // ------------------------------------------------------------------

    internal static ValueContract BuildCharacteristic(A2lDocument doc, A2lCharacteristic c)
    {
        var module = FindOwningModule(doc, mod => mod.Characteristics.Contains(c))!;
        var ctx = ContextOf(doc, module);
        var notes = new List<ValueNote>();

        var dataType = ResolveElementDataType(ctx, c.RecordLayout, notes, c.SourceLines.Start,
            preferred: "FNC_VALUES", fallback: "AXIS_PTS_X");
        int elem = dataType is { } dt ? ByteLayout.SizeOf(dt) : 0;

        AxisInfo? axis = null;
        int total = 0;
        var kind = c.Type;
        switch (NormalizeKind(kind))
        {
            case "VALUE" or "ASCII":
                total = elem;
                break;

            case "CURVE":
            {
                if (c.AxisDescrs.Count == 0)
                {
                    notes.Add(new ValueNote(MissingCause.SegmentMissing,
                        $"CHARACTERISTIC '{c.Name}' ({kind}): AXIS_DESCR missing, length unknown (Task 9b source absent)",
                        c.SourceLines.Start));
                    break;
                }
                var d = c.AxisDescrs[0];
                axis = AxisOf(d);
                if (d.MaxNumberOfAxisPoints is { } pts && elem > 0)
                    total = checked((int)pts) * elem;
                else
                    notes.Add(new ValueNote(MissingCause.SegmentMissing,
                        $"CHARACTERISTIC '{c.Name}' ({kind}): axis point count missing, length unknown (spec §4.8)",
                        c.SourceLines.Start));
                break;
            }

            case "MAP":
            {
                if (c.AxisDescrs.Count < 2)
                {
                    notes.Add(new ValueNote(MissingCause.SegmentMissing,
                        $"CHARACTERISTIC '{c.Name}' ({kind}): needs 2 AXIS_DESCR, got {c.AxisDescrs.Count}, length unknown",
                        c.SourceLines.Start));
                    break;
                }
                if (c.AxisDescrs.Count > 2)
                {
                    // >2 维本轮不建模：报警不猜（brief/spec §11.5 明文）。
                    notes.Add(new ValueNote(MissingCause.SegmentMissing,
                        $"CHARACTERISTIC '{c.Name}' ({kind}): 维度 {c.AxisDescrs.Count} > 2 本轮不建模，长度未知，不猜 (spec §5.6)",
                        c.SourceLines.Start));
                    break;
                }
                axis = AxisOf(c.AxisDescrs[0]);
                if (c.AxisDescrs[0].MaxNumberOfAxisPoints is { } p0 &&
                    c.AxisDescrs[1].MaxNumberOfAxisPoints is { } p1 && elem > 0)
                    total = checked((int)p0 * (int)p1) * elem;
                else
                    notes.Add(new ValueNote(MissingCause.SegmentMissing,
                        $"CHARACTERISTIC '{c.Name}' ({kind}): axis point count missing, length unknown (spec §4.8)",
                        c.SourceLines.Start));
                break;
            }

            case "VAL_BLK":
            {
                if (c.MatrixDim is not { Length: > 0 })
                {
                    notes.Add(new ValueNote(MissingCause.SegmentMissing,
                        $"CHARACTERISTIC '{c.Name}' ({kind}): MATRIX_DIM missing, length unknown (Task 9b source absent)",
                        c.SourceLines.Start));
                    break;
                }
                total = checked((int)c.MatrixDim[0]) * elem;
                break;
            }

            default:
                notes.Add(new ValueNote(MissingCause.SegmentMissing,
                    $"CHARACTERISTIC '{c.Name}': length rule for kind '{kind}' not modelled this round (spec §4.8)",
                    c.SourceLines.Start));
                break;
        }

        var segments = SegmentList(c.EcuAddress, c.EcuAddressText, total, notes, c.SourceLines.Start);
        var (conversion, unit) = ResolveCompuMethod(ctx, c.Conversion ?? string.Empty, notes, c.SourceLines.Start);
        var readOnlyDeclared = TailHasReadOnlyToken(c.BodyTail) || TailHasToken(c.BodyTail, "WRITE_NO_ACCESS");
        bool isWritable;
        AccessSource accessSource;
        if (readOnlyDeclared)
        {
            (isWritable, accessSource) = ResolveAccess(
                declaredReadOnly: true, inferredWritable: false, notes, c.SourceLines.Start, c.Name);
        }
        else if (c.CalAccessKind is { } calKind)
        {
            // T23：CAL_ACCESS 是显式声明（spec §5.5-2 Declared）——真机 0 处，
            // 人造第二基线 ConversionBaseline 的 ScaledFloat 承载这条分支。
            // CAL_RDWR 即声明可读写；其余 kind 声明存在但不可写（语义待 S5，§4.8 不猜）。
            accessSource = AccessSource.Declared;
            isWritable = calKind == "CAL_RDWR";
        }
        else
        {
            (isWritable, accessSource) = ResolveAccess(
                declaredReadOnly: false, inferredWritable: true, notes, c.SourceLines.Start, c.Name);
        }

        return new ValueContract(
            c.Name, A2lObjectCategory.Characteristic, kind,
            segments, total, dataType, ctx.BigEndian,
            unit, c.Format,
            ParseLimit(c.LowerLimit), ParseLimit(c.UpperLimit), c.ExtLowerLimit, c.ExtUpperLimit,
            isWritable, accessSource, conversion,
            new AcquisitionSuitability(total, ctx.MaxOdtEntrySizeDaq, segments.Count > 0),
            axis, comment: c.LongIdentifier, notes, c.SourceLines.Start);
    }

    // ------------------------------------------------------------------
    // shared helpers
    // ------------------------------------------------------------------

    private static string NormalizeKind(string kind) => kind.ToUpperInvariant();

    private static AxisInfo AxisOf(A2lAxisDescr d) => new(
        d.AxisPtsRef,
        d.MaxNumberOfAxisPoints is { } p && p <= uint.MaxValue ? (uint)p : 0,
        d.Deposit ?? "",
        d.Format);

    private static (CompuConversion, string?) ResolveCompuMethod(
        Context ctx, string name, List<ValueNote> notes, int line)
    {
        var cm = ctx.FindCompuMethod(name);
        if (cm is not null)
        {
            // §5.3-6：未支持的换算（TAB_INH 等）必须报出来，不能只靠 Decode 抛异常——
            // 卡片归因显示靠这条 note（"本轮不建必须报出来而不是当成恒等"）。
            if (cm.Conversion is UnsupportedConversion u)
                notes.Add(new ValueNote(MissingCause.ConversionUnsupported,
                    $"conversion '{u.Keyword}' of COMPU_METHOD '{cm.Name}' is not supported this round; " +
                    "body preserved verbatim (spec §5.3-3/§4.8)", line));
            return (cm.Conversion, cm.Unit);
        }
        notes.Add(new ValueNote(MissingCause.ConversionUnsupported,
            $"COMPU_METHOD '{name}' referenced but not found in document; conversion unsupported (spec §4.8)", line));
        return (new UnsupportedConversion("COMPU_METHOD", name), null);
    }

    private static A2lDataType? ResolveElementDataType(
        Context ctx, string layoutName, List<ValueNote> notes, int line,
        string preferred, string fallback)
    {
        // 数据类型条目的关键字随对象类别不同：CHARACTERISTIC 用 FNC_VALUES，
        // AXIS_PTS 自身用 AXIS_PTS_X（真机 Lookup1D_X_* 布局实测）；两者互为回退。
        var layout = ctx.FindRecordLayout(layoutName);
        if (layout is null)
        {
            notes.Add(new ValueNote(MissingCause.SegmentMissing,
                $"RECORD_LAYOUT '{layoutName}' not found in document, element size unknown (spec §4.8)", line));
            return null;
        }
        foreach (var keyword in new[] { preferred, fallback })
        foreach (var entry in layout.Entries)
        {
            if (!string.Equals(entry.Keyword, keyword, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Enum.TryParse<A2lDataType>(entry.DataType, ignoreCase: true, out var dt))
                return dt;
            notes.Add(new ValueNote(MissingCause.SegmentMissing,
                $"RECORD_LAYOUT '{layoutName}': FNC_VALUES datatype '{entry.DataType}' not recognised, element size unknown",
                line));
            return null;
        }
        notes.Add(new ValueNote(MissingCause.SegmentMissing,
            $"RECORD_LAYOUT '{layoutName}' has no FNC_VALUES entry, element size unknown (spec §4.8)", line));
        return null;
    }

    private static List<ValueSegment> SegmentList(
        ulong? address, string? addressText, int byteLength, List<ValueNote> notes, int line)
    {
        var result = new List<ValueSegment>();
        if (byteLength <= 0)
            return result;
        // §11.6：0x0 地址对象（无论显式写 0x0 还是缺位置项）都要报警催补
        // （CollectCrossChecks 的 MissingAddress），不拿 0 当合法地址凑数——
        // 地址 0 永远不可定位（T23 修复：显式 0x0 之前会漏进这里造出 0 地址段）。
        if (address is null || address == 0)
        {
            notes.Add(new ValueNote(MissingCause.SegmentMissing,
                $"ECU_ADDRESS missing or zero, memory segment not locatable " +
                "(spec §4.8/§11.6, no zero-fill)", line));
            return result;
        }
        result.Add(new ValueSegment(address.Value, byteLength, 0, 0));
        return result;
    }

    private static (bool IsWritable, AccessSource Source) ResolveAccess(
        bool declaredReadOnly, bool inferredWritable, List<ValueNote> notes, int line, string name)
    {
        if (declaredReadOnly)
        {
            notes.Add(new ValueNote(MissingCause.AccessBlocked,
                $"object '{name}': declared read-only (READONLY/READ_ONLY/WRITE_NO_ACCESS), not writable (spec §5.5-2)", line));
            return (false, AccessSource.Declared);
        }

        // §5.5-2：未声明就按类别推断，且必须把"推断"说出口——不得静默当可写。
        // T21 F4（T22 收口）：推断提醒与"被挡"分 cause——UI 按 AccessBlocked 过滤
        // "被挡"时不再被全量推断 note 命中（真机 2391 条全是推断）。
        notes.Add(new ValueNote(MissingCause.AccessInferred,
            $"object '{name}': access rights undeclared, inferred by category " +
            $"({(inferredWritable ? "characteristic = writable" : "measurement/axis = read-only")}); " +
            "confirm before writing (spec §5.5-2)",
            line));
        return (inferredWritable, AccessSource.InferredFromCategory);
    }

    /// <summary>READONLY（brief/模型拼写）与 READ_ONLY（ASAP2 规范拼写）同一别名，两种都认。</summary>
    private static bool TailHasReadOnlyToken(string? tail) =>
        TailHasToken(tail, "READONLY") || TailHasToken(tail, "READ_ONLY");

    private static bool TailHasToken(string? tail, string token) =>
        !string.IsNullOrEmpty(tail) && HasToken(tail, token);

    // CHARACTERISTIC 的 BodyTail 是 IReadOnlyList<string>（T9b 口径），元素可能是
    // 多 token 连写（如 "CAL_ACCESS XYZ"），逐元素拆词后再比对。
    private static bool TailHasReadOnlyToken(IReadOnlyList<string>? tail) =>
        tail is not null && CollectionHasToken(tail, "READONLY") || tail is not null && CollectionHasToken(tail, "READ_ONLY");

    private static bool TailHasToken(IReadOnlyList<string>? tail, string token) =>
        tail is not null && CollectionHasToken(tail, token);

    private static bool CollectionHasToken(IReadOnlyList<string> tail, string token)
    {
        foreach (var part in tail)
            if (HasToken(part, token))
                return true;
        return false;
    }

    private static bool HasToken(string text, string token)
    {
        foreach (var part in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (part.Equals(token, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static double? ParseLimit(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}
