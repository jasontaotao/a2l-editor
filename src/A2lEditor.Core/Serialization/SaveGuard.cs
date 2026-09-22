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
    // T11b card attributes (FORMAT/EXTENDED_LIMITS + CAL_ACCESS section) so
    // "emit dropped a typed attribute" is visible per-field family.
    // ------------------------------------------------------------------
    internal static string Fingerprint(A2lDocument d) => string.Join("\n",
        "MEASUREMENT count = " + d.Modules.Sum(m => m.Measurements.Count),
        "CHARACTERISTIC count = " + d.Modules.Sum(m => m.Characteristics.Count),
        "MOD_COMMON ByteOrder/DataSize = " +
            $"mc={d.ModCommon?.ByteOrder}|{d.ModCommon?.DataSize}",
        "counts (COMPU_METHOD/RECORD_LAYOUT/MEMORY_SEGMENT) = " +
            $"n={d.Modules.Sum(m => m.CompuMethods.Count)}" +
            $"/{d.Modules.Sum(m => m.RecordLayouts.Count)}" +
            $"/{d.Modules.Sum(m => m.MemorySegmentList.Count)}",
        "COMPU_METHOD Name/ConversionType/FORMAT/COEFFS = " +
            string.Join(";", d.Modules.SelectMany(m => m.CompuMethods)
                .Select(c => $"{c.Name}:{c.ConversionType}:{c.Format}:{Fmt(c.CoeffB)}")
                .OrderBy(x => x, StringComparer.Ordinal)),
        "MEASUREMENT Name/DataType/ECU_ADDRESS/limits/FORMAT/EXTENDED_LIMITS = " +
            string.Join(";", d.Modules.SelectMany(m => m.Measurements)
                .Select(x => $"{x.Name}:{x.DataType}:{AddrText(x.EcuAddressText, x.EcuAddress)}" +
                             $":{x.LowerLimit}:{x.UpperLimit}:{x.Format}:{Fmt(x.ExtLowerLimit)}:{Fmt(x.ExtUpperLimit)}")
                .OrderBy(x => x, StringComparer.Ordinal)),
        "CHARACTERISTIC limits/FORMAT/EXTENDED_LIMITS/CAL_ACCESS = " +
            string.Join(";", d.Modules.SelectMany(m => m.Characteristics)
                .Select(c => $"{c.Name}:{c.LowerLimit}:{c.UpperLimit}:{c.Format}:" +
                             $"{Fmt(c.ExtLowerLimit)}:{Fmt(c.ExtUpperLimit)}:{c.CalAccessKind}:" +
                             string.Join(",", c.CalAccessFlags))
                .OrderBy(x => x, StringComparer.Ordinal)),
        "UNKNOWN_BLOCKS verbatim = " +
            string.Concat(d.UnknownBlockList.Concat(d.Modules.SelectMany(m => m.UnknownBlockList))
                .Select(u => u.RawText).OrderBy(x => x, StringComparer.Ordinal)));

    /// <summary>Normalize the address the same way the MEASUREMENT emit path does
    /// (text verbatim, else "0x"+hex, else nothing) so a legit edit never false-positives.</summary>
    private static string AddrText(string? text, ulong? address) =>
        !string.IsNullOrEmpty(text) ? text
        : address is { } a && a != 0 ? "0x" + a.ToString("X")
        : "";

    private static string Fmt(double? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Fmt(double value) => value.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // Stale-SourceText scan: field-by-field comparison of every record that
    // still carries SourceText (the 8 short-circuit types) against its
    // re-parsed twin. Excluded from comparison: SourceLines/SourceText
    // (positional/provenance, not semantics).
    // ------------------------------------------------------------------
    private static void ScanStaleSourceText(A2lDocument model, A2lDocument emitted,
        List<string> diffs)
    {
        if (model.ModCommon?.SourceText is { Length: > 0 })
            CompareModCommon(model.ModCommon, emitted.ModCommon, diffs);

        for (var mi = 0; mi < model.Modules.Count && mi < emitted.Modules.Count; mi++)
        {
            var m = model.Modules[mi];
            var e = emitted.Modules[mi];

            Zip(m.Measurements, e.Measurements, "MEASUREMENT", m.Name, diffs, CompareMeasurement);
            Zip(m.Characteristics, e.Characteristics, "CHARACTERISTIC", m.Name, diffs, CompareCharacteristic);
            Zip(m.AxisPts, e.AxisPts, "AXIS_PTS", m.Name, diffs, CompareAxisPts);
            Zip(m.RecordLayouts, e.RecordLayouts, "RECORD_LAYOUT", m.Name, diffs, CompareRecordLayout);
            Zip(m.Groups, e.Groups, "GROUP", m.Name, diffs, CompareGroup);
            Zip(m.MemorySegmentList, e.MemorySegmentList, "MEMORY_SEGMENT", m.Name, diffs, CompareMemorySegment);
            Zip(m.AxisDescr, e.AxisDescr, "AXIS_DESCR", m.Name, diffs, CompareAxisDescr);
        }
    }

    private static void Zip<T>(IReadOnlyList<T> model, IReadOnlyList<T> emitted,
        string typeName, string moduleName, List<string> diffs, Action<T, T, List<string>> compare)
    {
        // Counts are guarded by the fingerprint; only pairwise-compare the common
        // prefix so a count mismatch does not throw here.
        var n = Math.Min(model.Count, emitted.Count);
        for (int i = 0; i < n; i++) compare(model[i], emitted[i], diffs);
        _ = typeName; _ = moduleName; // kept for future richer diff prefixes
    }

    private static bool HasSourceText(string? s) => s is { Length: > 0 };

    private static void Add(string what, string kind, string name, List<string> diffs) =>
        diffs.Add($"STALE SourceText: {kind} '{name}': {what.ToUpperInvariant()} differs between model and " +
                  $"emitted output — saving would silently drop it (mutated fields with stale SourceText, " +
                  "or emitter defect)");

    private static void CompareModCommon(A2lModCommon m, A2lModCommon? e, List<string> diffs)
    {
        if (e is null || !HasSourceText(m.SourceText)) return;
        var name = m.Comment;
        if (m.Comment != e.Comment) Add("Comment", "MOD_COMMON", name, diffs);
        if (m.ByteOrder != e.ByteOrder) Add("ByteOrder", "MOD_COMMON", name, diffs);
        if (m.DataSize != e.DataSize) Add("DataSize", "MOD_COMMON", name, diffs);
        if (m.AlignmentByteOrder != e.AlignmentByteOrder) Add("AlignmentByteOrder", "MOD_COMMON", name, diffs);
        if (m.AlignmentOffset != e.AlignmentOffset) Add("AlignmentOffset", "MOD_COMMON", name, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "MOD_COMMON", name, diffs);
    }

    private static void CompareMeasurement(A2lMeasurement m, A2lMeasurement e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "MEASUREMENT", m.Name, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "MEASUREMENT", m.Name, diffs);
        if (m.DataType != e.DataType) Add("DataType", "MEASUREMENT", m.Name, diffs);
        if (m.CompuMethod != e.CompuMethod) Add("CompuMethod", "MEASUREMENT", m.Name, diffs);
        if (m.Resolution != e.Resolution) Add("Resolution", "MEASUREMENT", m.Name, diffs);
        if (m.Accuracy != e.Accuracy) Add("Accuracy", "MEASUREMENT", m.Name, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", "MEASUREMENT", m.Name, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", "MEASUREMENT", m.Name, diffs);
        if (m.EcuAddress != e.EcuAddress) Add("EcuAddress", "MEASUREMENT", m.Name, diffs);
        if (m.EcuAddressText != e.EcuAddressText) Add("EcuAddressText", "MEASUREMENT", m.Name, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "MEASUREMENT", m.Name, diffs);
        if (m.Format != e.Format) Add("Format", "MEASUREMENT", m.Name, diffs);
        if (m.ExtLowerLimit != e.ExtLowerLimit) Add("ExtLowerLimit", "MEASUREMENT", m.Name, diffs);
        if (m.ExtUpperLimit != e.ExtUpperLimit) Add("ExtUpperLimit", "MEASUREMENT", m.Name, diffs);
        if (m.IsReadOnly != e.IsReadOnly) Add("IsReadOnly", "MEASUREMENT", m.Name, diffs);
    }

    private static void CompareCharacteristic(A2lCharacteristic m, A2lCharacteristic e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "CHARACTERISTIC", m.Name, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "CHARACTERISTIC", m.Name, diffs);
        if (m.Type != e.Type) Add("Type", "CHARACTERISTIC", m.Name, diffs);
        if (m.RecordLayout != e.RecordLayout) Add("RecordLayout", "CHARACTERISTIC", m.Name, diffs);
        if (m.EcuAddress != e.EcuAddress) Add("EcuAddress", "CHARACTERISTIC", m.Name, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", "CHARACTERISTIC", m.Name, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", "CHARACTERISTIC", m.Name, diffs);
        if (m.MaxDiff != e.MaxDiff) Add("MaxDiff", "CHARACTERISTIC", m.Name, diffs);
        if (m.Conversion != e.Conversion) Add("Conversion", "CHARACTERISTIC", m.Name, diffs);
        if (m.Format != e.Format) Add("Format", "CHARACTERISTIC", m.Name, diffs);
        if (m.ExtLowerLimit != e.ExtLowerLimit) Add("ExtLowerLimit", "CHARACTERISTIC", m.Name, diffs);
        if (m.ExtUpperLimit != e.ExtUpperLimit) Add("ExtUpperLimit", "CHARACTERISTIC", m.Name, diffs);
        if (m.CalAccessKind != e.CalAccessKind) Add("CalAccessKind", "CHARACTERISTIC", m.Name, diffs);
        if (!m.CalAccessFlags.SequenceEqual(e.CalAccessFlags)) Add("CalAccessFlags", "CHARACTERISTIC", m.Name, diffs);
        if (!m.MatrixDim.SequenceEqual(e.MatrixDim)) Add("MatrixDim", "CHARACTERISTIC", m.Name, diffs);
        if (!m.BodyTail.SequenceEqual(e.BodyTail)) Add("BodyTail", "CHARACTERISTIC", m.Name, diffs);
        if (m.AxisDescrs.Count != e.AxisDescrs.Count)
            Add("AxisDescrs.Count", "CHARACTERISTIC", m.Name, diffs);
        else
            for (int i = 0; i < m.AxisDescrs.Count; i++)
                CompareAxisDescr(m.AxisDescrs[i], e.AxisDescrs[i], diffs);
    }

    private static void CompareAxisPts(A2lAxisPts m, A2lAxisPts e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "AXIS_PTS", m.Name, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "AXIS_PTS", m.Name, diffs);
        if (m.RecordLayout != e.RecordLayout) Add("RecordLayout", "AXIS_PTS", m.Name, diffs);
        if (m.EcuAddress != e.EcuAddress) Add("EcuAddress", "AXIS_PTS", m.Name, diffs);
        if (m.InputQuantity != e.InputQuantity) Add("InputQuantity", "AXIS_PTS", m.Name, diffs);
        if (m.CompuMethod != e.CompuMethod) Add("CompuMethod", "AXIS_PTS", m.Name, diffs);
        if (m.NumberOfAxisPts != e.NumberOfAxisPts) Add("NumberOfAxisPts", "AXIS_PTS", m.Name, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", "AXIS_PTS", m.Name, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", "AXIS_PTS", m.Name, diffs);
        if (m.EcuAddressText != e.EcuAddressText) Add("EcuAddressText", "AXIS_PTS", m.Name, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "AXIS_PTS", m.Name, diffs);
        if (m.Format != e.Format) Add("Format", "AXIS_PTS", m.Name, diffs);
        if (m.ExtLowerLimit != e.ExtLowerLimit) Add("ExtLowerLimit", "AXIS_PTS", m.Name, diffs);
        if (m.ExtUpperLimit != e.ExtUpperLimit) Add("ExtUpperLimit", "AXIS_PTS", m.Name, diffs);
    }

    private static void CompareRecordLayout(A2lRecordLayout m, A2lRecordLayout e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "RECORD_LAYOUT", m.Name, diffs);
        if (m.Entries.Count != e.Entries.Count
            || !m.Entries.Zip(e.Entries, (a, b) => a.Equals(b)).All(x => x))
            Add("Entries", "RECORD_LAYOUT", m.Name, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "RECORD_LAYOUT", m.Name, diffs);
    }

    private static void CompareGroup(A2lGroup m, A2lGroup e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "GROUP", m.Name, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "GROUP", m.Name, diffs);
        if (m.IsRoot != e.IsRoot) Add("IsRoot", "GROUP", m.Name, diffs);
        if (!m.RefMeasurements.SequenceEqual(e.RefMeasurements)) Add("RefMeasurements", "GROUP", m.Name, diffs);
        if (!m.RefCharacteristics.SequenceEqual(e.RefCharacteristics)) Add("RefCharacteristics", "GROUP", m.Name, diffs);
        if (!m.RefGroups.SequenceEqual(e.RefGroups)) Add("RefGroups", "GROUP", m.Name, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "GROUP", m.Name, diffs);
        // 命名 SUB_GROUP（形态②）也带 SourceLines/SourceText——逐字段递归比。
        var mSubs = m.SubGroups ?? (IReadOnlyList<A2lGroup>)Array.Empty<A2lGroup>();
        var eSubs = e.SubGroups ?? (IReadOnlyList<A2lGroup>)Array.Empty<A2lGroup>();
        if (mSubs.Count != eSubs.Count)
        {
            Add("SubGroups.Count", "GROUP", m.Name, diffs);
        }
        else
        {
            for (int i = 0; i < mSubs.Count; i++)
                CompareGroup(mSubs[i], eSubs[i], diffs);
        }
    }

    private static void CompareMemorySegment(A2lMemorySegment m, A2lMemorySegment e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Name != e.Name) Add("Name", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.LongIdentifier != e.LongIdentifier) Add("LongIdentifier", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.MemoryType != e.MemoryType) Add("MemoryType", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.BankType != e.BankType) Add("BankType", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.Distribution != e.Distribution) Add("Distribution", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.Address != e.Address) Add("Address", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.Size != e.Size) Add("Size", "MEMORY_SEGMENT", m.Name, diffs);
        if (!m.TailFlags.SequenceEqual(e.TailFlags)) Add("TailFlags", "MEMORY_SEGMENT", m.Name, diffs);
        if (m.BodyTail != e.BodyTail) Add("BodyTail", "MEMORY_SEGMENT", m.Name, diffs);
        // A2lUnknownBlock 带位置行号（SourceLines），emit 后行号必然漂移——
        // 只比语义面（块名 + 原文），不比位置。
        var mIfData = m.IfDataBlocks ?? (IReadOnlyList<A2lUnknownBlock>)Array.Empty<A2lUnknownBlock>();
        var eIfData = e.IfDataBlocks ?? (IReadOnlyList<A2lUnknownBlock>)Array.Empty<A2lUnknownBlock>();
        if (mIfData.Count != eIfData.Count
            || !mIfData.Zip(eIfData, (a, b) => a.BlockType == b.BlockType && a.RawText == b.RawText).All(x => x))
            Add("IfDataBlocks", "MEMORY_SEGMENT", m.Name, diffs);
    }

    private static void CompareAxisDescr(A2lAxisDescr m, A2lAxisDescr e, List<string> diffs)
    {
        if (!HasSourceText(m.SourceText)) return;
        if (m.Attribute != e.Attribute) Add("Attribute", "AXIS_DESCR", m.Attribute, diffs);
        if (m.InputQuantity != e.InputQuantity) Add("InputQuantity", "AXIS_DESCR", m.Attribute, diffs);
        if (m.Conversion != e.Conversion) Add("Conversion", "AXIS_DESCR", m.Attribute, diffs);
        if (m.MaxNumberOfAxisPoints != e.MaxNumberOfAxisPoints) Add("MaxNumberOfAxisPoints", "AXIS_DESCR", m.Attribute, diffs);
        if (m.LowerLimit != e.LowerLimit) Add("LOWER_LIMIT", "AXIS_DESCR", m.Attribute, diffs);
        if (m.UpperLimit != e.UpperLimit) Add("UPPER_LIMIT", "AXIS_DESCR", m.Attribute, diffs);
        if (m.Deposit != e.Deposit) Add("Deposit", "AXIS_DESCR", m.Attribute, diffs);
        if (m.AxisPtsRef != e.AxisPtsRef) Add("AxisPtsRef", "AXIS_DESCR", m.Attribute, diffs);
        if (m.Format != e.Format) Add("Format", "AXIS_DESCR", m.Attribute, diffs);
        if (!m.BodyTail.SequenceEqual(e.BodyTail)) Add("BodyTail", "AXIS_DESCR", m.Attribute, diffs);
    }
}