using System.Globalization;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

namespace A2lEditor.Core.Serialization;

/// <summary>
/// Semantic emit seam for SaveGuard (spec §9). The production emitter is
/// A2lDocumentWriter itself; tests inject a deliberately-broken implementation
/// to simulate emit defects (e.g. forgetting to write FORMAT).
/// </summary>
public interface IA2lEmitter
{
    string EmitToString(A2lDocument doc);
}

/// <summary>
/// Pre-save intercept (spec §9 last paragraph — the single severity escalation):
/// semantic emit once → re-parse → compare against the incoming model via
/// fingerprint plus a stale-SourceText scan. Not equivalent ⇒ refuse to save and
/// report the differing lines (first 50 are enough to locate the problem).
/// </summary>
public static class SaveGuard
{
    private const int MaxDiffLines = 50;

    // P1-1：kind 标签从 BlockTypes 注册表取——"漏一类"事故（AXIS_PTS 曾整类
    // 不在指纹里）的收口点；三个比较器的参与行也一样。
    private static readonly string KMeas = BlockTypes.Measurement.Keyword;
    private static readonly string KChar = BlockTypes.Characteristic.Keyword;
    private static readonly string KAxis = BlockTypes.AxisPts.Keyword;

    public static bool Verify(A2lDocument doc, out IReadOnlyList<string> diffLines)
        => Verify(doc, new A2lDocumentWriter(), out diffLines);

    public static bool Verify(A2lDocument doc, IA2lEmitter emitter,
        out IReadOnlyList<string> diffLines)
    {
        var diffs = new List<string>();

        var emitted = emitter.EmitToString(doc);
        var reparsed = Asap131Parser.ParseText(emitted).Value;
        if (reparsed is null)
        {
            diffLines = new[] { "SaveGuard: re-parsing the emitted text failed — refusing to save" };
            return false;
        }

        // S1-T12 ledger (from T11 review): semantic-path guard for the edit-entry
        // discipline. A record with BOTH non-null SourceText and mutated fields means
        // the semantic emit will short-circuit to SourceText and silently drop the
        // edit (§13 hazard). Both sides are parsed by the same code from the same
        // tokens, so any field difference here is a post-parse mutation.
        ScanStaleSourceText(doc, reparsed, diffs);

        // 指纹是"编辑过的记录"（SourceText 已清）的唯一等价判定面——edited path 上
        // stale 扫描会跳过（无 SourceText 可比），emit 漏写任何入模属性都必须在
        // 指纹里现形（fix round 1 IMPORTANT：CHARACTERISTIC 段因此覆盖全部入模字段）。
        var modelLines = Fingerprint(doc).Split('\n');
        var emitLines = Fingerprint(reparsed).Split('\n');
        for (int i = 0; i < modelLines.Length; i++)
        {
            if (i < emitLines.Length && modelLines[i] == emitLines[i]) continue;
            diffs.Add($"{modelLines[i]}");
            diffs.Add(i < emitLines.Length
                ? $"  != emitted: {emitLines[i]}"
                : "  != emitted: <missing section>");
        }

        diffLines = diffs.Take(MaxDiffLines).ToList();
        return diffs.Count == 0;
    }

    // ------------------------------------------------------------------
    // Fingerprint: the Step 1 model fingerprint (brief) extended with the
    // T11b card attributes (FORMAT/EXTENDED_LIMITS + CAL_ACCESS section) and
    // (fix round 1) every modeled CHARACTERISTIC field incl. MATRIX_DIM and
    // nested AXIS_DESCR — the T9b TotalByteLength chain leans on them.
    // ------------------------------------------------------------------
    internal static string Fingerprint(A2lDocument d) => string.Join("\n",
        // S1-fix6：PROJECT 级字段入指纹——"仅 PROJECT 无 module" 的文档丢
        // HEADER/项目注释/MOD_COMMON/项目级未知块时，旧指纹等价判定为瞎。
        "PROJECT Name/Comment/Header = " +
            $"{d.ProjectName}|{d.ProjectComment}|{d.HeaderComment}",
        "PROJECT MOD_COMMON present = " + (d.ModCommon is not null),
        "PROJECT unknown-block count = " + d.UnknownBlockList.Count,
        KMeas + " count = " + d.Modules.Sum(m => m.Measurements.Count),
        KChar + " count = " + d.Modules.Sum(m => m.Characteristics.Count),
        "MOD_COMMON ByteOrder/DataSize = " +
            $"mc={d.ModCommon?.ByteOrder}|{d.ModCommon?.DataSize}",
        "counts (COMPU_METHOD/RECORD_LAYOUT/MEMORY_SEGMENT) = " +
            $"n={d.Modules.Sum(m => m.CompuMethods.Count)}" +
            $"/{d.Modules.Sum(m => m.RecordLayouts.Count)}" +
            $"/{d.Modules.Sum(m => m.MemorySegmentList.Count)}",
        "COMPU_METHOD Name/ConversionType/FORMAT/COEFFS = " +
            string.Join(";", d.Modules.SelectMany(m => m.CompuMethods)
                .Select(c => $"{c.Name}:{c.ConversionType}:{c.Format}:{c.Conversion}")
                .OrderBy(x => x, StringComparer.Ordinal)),
        KMeas + " Name/DataType(含未建模原文)/ECU_ADDRESS/limits/FORMAT/EXTENDED_LIMITS = " +
            string.Join(";", d.Modules.SelectMany(m => m.Measurements)
                .Select(x => $"{x.Name}:{x.RawDataType ?? x.DataType.ToString()}:" +
                             $"{MeasAddrText(x.EcuAddressText, x.EcuAddress)}" +
                             $":{x.LowerLimit}:{x.UpperLimit}:{x.Format}:{Fmt(x.ExtLowerLimit)}:{Fmt(x.ExtUpperLimit)}")
                .OrderBy(x => x, StringComparer.Ordinal)),
        KChar + " Type/RecordLayout/ECU_ADDRESS/limits/MaxDiff/Conversion/FORMAT/" +
            "EXTENDED_LIMITS/CAL_ACCESS/MATRIX_DIM/AXIS_DESCR = " +
            string.Join(";", d.Modules.SelectMany(m => m.Characteristics)
                .Select(c => $"{c.Name}:{c.Type}:{c.RecordLayout}:{CharAddrText(c.EcuAddressText, c.EcuAddress)}:" +
                             $"{c.LowerLimit}:{c.UpperLimit}:{c.MaxDiff}:{c.Conversion}:{c.Format}:" +
                             $"{Fmt(c.ExtLowerLimit)}:{Fmt(c.ExtUpperLimit)}:{c.CalAccessKind}:" +
                             $"{string.Join(",", c.CalAccessFlags)}:{MatrixDimText(c.MatrixDim)}:" +
                             AxisDescrText(c.AxisDescrs))
                .OrderBy(x => x, StringComparer.Ordinal)),
        KAxis + " Name/RecordLayout/ECU_ADDRESS/CompuMethod/NoPts/limits/MaxDiff = " +
            string.Join(";", d.Modules.SelectMany(m => m.AxisPts)
                .Select(x => $"{x.Name}:{x.RecordLayout}:{CharAddrText(x.EcuAddressText, x.EcuAddress)}:" +
                             $"{x.CompuMethod}:{x.NumberOfAxisPts}:{x.LowerLimit}:{x.UpperLimit}:{x.MaxDiff}")
                .OrderBy(x => x, StringComparer.Ordinal)),
        "UNKNOWN_BLOCKS verbatim = " +
            string.Concat(d.UnknownBlockList.Concat(d.Modules.SelectMany(m => m.UnknownBlockList))
                .Select(u => u.RawText).OrderBy(x => x, StringComparer.Ordinal)));

    /// <summary>Normalize the address the same way the MEASUREMENT emit path does
    /// (text verbatim, else "0x"+hex, else nothing) so a legit edit never false-positives.</summary>
    private static string MeasAddrText(string? text, ulong? address) =>
        !string.IsNullOrEmpty(text) ? text
        : address is { } a && a != 0 ? "0x" + a.ToString("X")
        : "";

    /// <summary>CHARACTERISTIC/AXIS_PTS 的地址槽 emit 不带 0x 前缀——指纹按同一口径归一化。</summary>
    private static string CharAddrText(string? text, ulong? address) =>
        !string.IsNullOrEmpty(text) ? text
        : address is { } a && a != 0 ? a.ToString("X")
        : "";

    private static string MatrixDimText(uint[]? dims) =>
        dims is { Length: > 0 } ? string.Join(" ", dims) : "";

    /// <summary>嵌套 AXIS_DESCR 的解码链字段（T9b：MAX_AXIS_POINTS/DEPOSIT/AXIS_PTS_REF/FORMAT）。</summary>
    private static string AxisDescrText(IReadOnlyList<A2lAxisDescr> axes) =>
        string.Join("|", axes.Select(a =>
            $"{a.Attribute}:{a.InputQuantity}:{a.Conversion}:{a.MaxNumberOfAxisPoints}:" +
            $"{a.Deposit}:{a.Format}:{a.AxisPtsRef}"));

    private static string Fmt(double? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Fmt(double value) => value.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // Stale-SourceText scan: field-by-field comparison of every record that
    // still carries SourceText (the 8 short-circuit types) against its
    // re-parsed twin. Excluded from comparison: SourceLines/SourceText
    // (positional/provenance, not semantics). Edited records (SourceText
    // cleared) are covered by the fingerprint above.
    // ------------------------------------------------------------------
    private static void ScanStaleSourceText(A2lDocument model, A2lDocument emitted,
        List<string> diffs)
    {
        if (model.ModCommon?.SourceText is { Length: > 0 })
            CompareModCommon(model.ModCommon, emitted.ModCommon, "(project)", diffs);

        for (var mi = 0; mi < model.Modules.Count && mi < emitted.Modules.Count; mi++)
        {
            var m = model.Modules[mi];
            var e = emitted.Modules[mi];

            // fix round 1 MINOR-2: diff 前缀带 module，跨模块同名对象可定位。
            Zip(m.Measurements, e.Measurements, KMeas, m.Name, diffs, CompareMeasurement);
            Zip(m.Characteristics, e.Characteristics, KChar, m.Name, diffs, CompareCharacteristic);
            Zip(m.AxisPts, e.AxisPts, KAxis, m.Name, diffs, CompareAxisPts);
            Zip(m.RecordLayouts, e.RecordLayouts, "RECORD_LAYOUT", m.Name, diffs, CompareRecordLayout);
            Zip(m.Groups, e.Groups, "GROUP", m.Name, diffs, CompareGroup);
            Zip(m.MemorySegmentList, e.MemorySegmentList, "MEMORY_SEGMENT", m.Name, diffs, CompareMemorySegment);
            Zip(m.AxisDescr, e.AxisDescr, "AXIS_DESCR", m.Name, diffs, CompareAxisDescr);
        }
    }

    private static void Zip<T>(IReadOnlyList<T> model, IReadOnlyList<T> emitted,
        string kind, string moduleName, List<string> diffs, Action<T, T, string, List<string>> compare)
    {
        // Counts are guarded by the fingerprint; only pairwise-compare the common
        // prefix so a count mismatch does not throw here.
        var n = Math.Min(model.Count, emitted.Count);
        for (int i = 0; i < n; i++) compare(model[i], emitted[i], moduleName, diffs);
    }

    private static bool HasSourceText(string? s) => s is { Length: > 0 };

    private static void Add(string what, string kind, string name, string module, List<string> diffs) =>
        diffs.Add($"STALE SourceText: {module}/{kind} '{name}': {what.ToUpperInvariant()} differs between " +
                  "model and emitted output — saving would silently drop it (mutated fields with stale " +
                  "SourceText, or emitter defect)");

    private static void CompareModCommon(A2lModCommon m, A2lModCommon? e, string module, List<string> diffs)
    {
        if (e is null || !HasSourceText(m.SourceText)) return;
        if (m.Comment != e.Comment) Add("Comment", "MOD_COMMON", m.Comment, module, diffs);
        if (m.ByteOrder != e.ByteOrder) Add("ByteOrder", "MOD_COMMON", m.Comment, module, diffs);
        if (m.DataSize != e.DataSize) Add("DataSize", "MOD_COMMON", m.Comment, module, diffs);
        if (m.AlignmentByteOrder != e.AlignmentByteOrder) Add("AlignmentByteOrder", "MOD_COMMON", m.Comment, module, diffs);
        if (m.AlignmentOffset != e.AlignmentOffset) Add("AlignmentOffset", "MOD_COMMON", m.Comment, module, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "MOD_COMMON", m.Comment, module, diffs);
    }

    private static void CompareMeasurement(A2lMeasurement m, A2lMeasurement e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", KMeas, m.Name, module, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", KMeas, m.Name, module, diffs);
        if (m.DataType != e.DataType) Add("DataType", KMeas, m.Name, module, diffs);
        // 未建模类型名的原文槽（2026-09-27 评审三轮 ③）：被编辑块语义 emit 必须
        // 把 A_UINT 这类 token 原样写回，丢了就是改了用户的类型定义。
        if (m.RawDataType != e.RawDataType) Add("RawDataType", KMeas, m.Name, module, diffs);
        if (m.CompuMethod != e.CompuMethod) Add("CompuMethod", KMeas, m.Name, module, diffs);
        if (m.Resolution != e.Resolution) Add("Resolution", KMeas, m.Name, module, diffs);
        if (m.Accuracy != e.Accuracy) Add("Accuracy", KMeas, m.Name, module, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", KMeas, m.Name, module, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", KMeas, m.Name, module, diffs);
        if (m.EcuAddress != e.EcuAddress) Add("EcuAddress", KMeas, m.Name, module, diffs);
        if (m.EcuAddressText != e.EcuAddressText) Add("EcuAddressText", KMeas, m.Name, module, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", KMeas, m.Name, module, diffs);
        if (m.Format != e.Format) Add("Format", KMeas, m.Name, module, diffs);
        if (m.ExtLowerLimit != e.ExtLowerLimit) Add("ExtLowerLimit", KMeas, m.Name, module, diffs);
        if (m.ExtUpperLimit != e.ExtUpperLimit) Add("ExtUpperLimit", KMeas, m.Name, module, diffs);
        if (m.IsReadOnly != e.IsReadOnly) Add("IsReadOnly", KMeas, m.Name, module, diffs);
    }

    private static void CompareCharacteristic(A2lCharacteristic m, A2lCharacteristic e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", KChar, m.Name, module, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", KChar, m.Name, module, diffs);
        if (m.Type != e.Type) Add("Type", KChar, m.Name, module, diffs);
        if (m.RecordLayout != e.RecordLayout) Add("RecordLayout", KChar, m.Name, module, diffs);
        if (m.EcuAddress != e.EcuAddress) Add("EcuAddress", KChar, m.Name, module, diffs);
        // fix round 1 MINOR-1: 与 sibling 比较器对齐，EcuAddressText 也在比对面里。
        if (m.EcuAddressText != e.EcuAddressText) Add("EcuAddressText", KChar, m.Name, module, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", KChar, m.Name, module, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", KChar, m.Name, module, diffs);
        if (m.MaxDiff != e.MaxDiff) Add("MaxDiff", KChar, m.Name, module, diffs);
        if (m.Conversion != e.Conversion) Add("Conversion", KChar, m.Name, module, diffs);
        if (m.Format != e.Format) Add("Format", KChar, m.Name, module, diffs);
        if (m.ExtLowerLimit != e.ExtLowerLimit) Add("ExtLowerLimit", KChar, m.Name, module, diffs);
        if (m.ExtUpperLimit != e.ExtUpperLimit) Add("ExtUpperLimit", KChar, m.Name, module, diffs);
        if (m.CalAccessKind != e.CalAccessKind) Add("CalAccessKind", KChar, m.Name, module, diffs);
        if (!m.CalAccessFlags.SequenceEqual(e.CalAccessFlags)) Add("CalAccessFlags", KChar, m.Name, module, diffs);
        if (!m.MatrixDim.SequenceEqual(e.MatrixDim)) Add("MATRIX_DIM", KChar, m.Name, module, diffs);
        if (!m.BodyTail.SequenceEqual(e.BodyTail)) Add("BodyTail", KChar, m.Name, module, diffs);
        if (m.AxisDescrs.Count != e.AxisDescrs.Count)
            Add("AxisDescrs.Count", KChar, m.Name, module, diffs);
        else
            for (int i = 0; i < m.AxisDescrs.Count; i++)
                CompareAxisDescr(m.AxisDescrs[i], e.AxisDescrs[i], module, diffs);
    }

    private static void CompareAxisPts(A2lAxisPts m, A2lAxisPts e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", KAxis, m.Name, module, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", KAxis, m.Name, module, diffs);
        if (m.RecordLayout != e.RecordLayout) Add("RecordLayout", KAxis, m.Name, module, diffs);
        if (m.EcuAddress != e.EcuAddress) Add("EcuAddress", KAxis, m.Name, module, diffs);
        if (m.InputQuantity != e.InputQuantity) Add("InputQuantity", KAxis, m.Name, module, diffs);
        if (m.CompuMethod != e.CompuMethod) Add("CompuMethod", KAxis, m.Name, module, diffs);
        if (m.NumberOfAxisPts != e.NumberOfAxisPts) Add("NumberOfAxisPts", KAxis, m.Name, module, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", KAxis, m.Name, module, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", KAxis, m.Name, module, diffs);
        if (m.EcuAddressText != e.EcuAddressText) Add("EcuAddressText", KAxis, m.Name, module, diffs);
        // 2026-09-27 评审 P1-5：MaxDiff 已建模（§7-1），入比对面——编辑入口落地后
        // 语义 emit 必须带全这个位置项。
        if (m.MaxDiff != e.MaxDiff) Add("MaxDiff", KAxis, m.Name, module, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", KAxis, m.Name, module, diffs);
        if (m.Format != e.Format) Add("Format", KAxis, m.Name, module, diffs);
        if (m.ExtLowerLimit != e.ExtLowerLimit) Add("ExtLowerLimit", KAxis, m.Name, module, diffs);
        if (m.ExtUpperLimit != e.ExtUpperLimit) Add("ExtUpperLimit", KAxis, m.Name, module, diffs);
    }

    private static void CompareRecordLayout(A2lRecordLayout m, A2lRecordLayout e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "RECORD_LAYOUT", m.Name, module, diffs);
        if (m.Entries.Count != e.Entries.Count
            || !m.Entries.Zip(e.Entries, (a, b) => a.Equals(b)).All(x => x))
            Add("Entries", "RECORD_LAYOUT", m.Name, module, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "RECORD_LAYOUT", m.Name, module, diffs);
    }

    private static void CompareGroup(A2lGroup m, A2lGroup e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "GROUP", m.Name, module, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "GROUP", m.Name, module, diffs);
        if (m.IsRoot != e.IsRoot) Add("IsRoot", "GROUP", m.Name, module, diffs);
        if (!m.RefMeasurements.SequenceEqual(e.RefMeasurements)) Add("RefMeasurements", "GROUP", m.Name, module, diffs);
        if (!m.RefCharacteristics.SequenceEqual(e.RefCharacteristics)) Add("RefCharacteristics", "GROUP", m.Name, module, diffs);
        if (!m.RefGroups.SequenceEqual(e.RefGroups)) Add("RefGroups", "GROUP", m.Name, module, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "GROUP", m.Name, module, diffs);
        // 命名 SUB_GROUP（形态②）也带 SourceLines/SourceText——逐字段递归比。
        var mSubs = m.SubGroups ?? (IReadOnlyList<A2lGroup>)Array.Empty<A2lGroup>();
        var eSubs = e.SubGroups ?? (IReadOnlyList<A2lGroup>)Array.Empty<A2lGroup>();
        if (mSubs.Count != eSubs.Count)
        {
            Add("SubGroups.Count", "GROUP", m.Name, module, diffs);
        }
        else
        {
            for (int i = 0; i < mSubs.Count; i++)
                CompareGroup(mSubs[i], eSubs[i], module, diffs);
        }
    }

    private static void CompareMemorySegment(A2lMemorySegment m, A2lMemorySegment e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.MemoryType != e.MemoryType) Add("MemoryType", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.BankType != e.BankType) Add("BankType", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.Distribution != e.Distribution) Add("Distribution", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.Address != e.Address) Add("Address", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.Size != e.Size) Add("Size", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (!m.TailFlags.SequenceEqual(e.TailFlags)) Add("TailFlags", "MEMORY_SEGMENT", m.Name, module, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "MEMORY_SEGMENT", m.Name, module, diffs);
        // S1-T18: 内嵌 IF_DATA XCP 结构化后，指纹改比 XcpIfData.SourceText——
        // 与旧 IfDataBlocks 的 RawText 比对同一口径（整块文本即语义：XCP 内没有
        // 编辑入口，未来入口接入时这里要跟着换结构化比对）。
        if (m.IfDataXcp?.SourceText != e.IfDataXcp?.SourceText)
            Add("IfDataXcp", "MEMORY_SEGMENT", m.Name, module, diffs);
        // 非 XCP 的内嵌块兜底仍比原文；A2lUnknownBlock 带位置行号（SourceLines），
        // emit 后行号必然漂移——只比语义面（块名 + 原文），不比位置。
        var mIfData = m.IfDataBlocks ?? (IReadOnlyList<A2lUnknownBlock>)Array.Empty<A2lUnknownBlock>();
        var eIfData = e.IfDataBlocks ?? (IReadOnlyList<A2lUnknownBlock>)Array.Empty<A2lUnknownBlock>();
        if (mIfData.Count != eIfData.Count
            || !mIfData.Zip(eIfData, (a, b) => a.BlockType == b.BlockType && a.RawText == b.RawText).All(x => x))
            Add("IfDataBlocks", "MEMORY_SEGMENT", m.Name, module, diffs);
    }

    private static void CompareAxisDescr(A2lAxisDescr m, A2lAxisDescr e, string module, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Attribute != e.Attribute) Add("Attribute", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.InputQuantity != e.InputQuantity) Add("InputQuantity", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.Conversion != e.Conversion) Add("Conversion", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.MaxNumberOfAxisPoints != e.MaxNumberOfAxisPoints) Add("MAX_AXIS_POINTS", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.Deposit != e.Deposit) Add("Deposit", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.AxisPtsRef != e.AxisPtsRef) Add("AxisPtsRef", "AXIS_DESCR", m.Attribute, module, diffs);
        if (m.Format != e.Format) Add("Format", "AXIS_DESCR", m.Attribute, module, diffs);
        if (!m.BodyTail.SequenceEqual(e.BodyTail)) Add("BodyTail", "AXIS_DESCR", m.Attribute, module, diffs);
    }
}
