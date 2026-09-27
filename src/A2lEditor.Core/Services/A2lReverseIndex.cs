using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Services;

/// <summary>
/// 反向索引入口（2026-09-27 评审 P1-3 §8）：按地址 / 按单位 / 按 COMPU_METHOD 名
/// 反查对象——回答"这个地址是谁的""哪些对象用这个单位""谁挂在这个换算上"。
///
/// 地址口径是段包含（起址 ≤ 地址 &lt; 起址 + 长度），走 ContractSet.FragmentsAtAddress
/// 的线性扫描：命中 MAP 内部字节也能定位到整个 MAP（标定工程师问"这个地址是谁的"
/// 时，段中地址答"这个 MAP 的"比答"没人"有用）。刻意不走 AcquisitionPlan——
/// 它的占位 PID 编号在多模块文档上硬崩（评审 §3.2-6），查询工具不能在合法文件上炸。
/// 单位/换算口径按模型引用字段（BlockKind.ConversionNameOf）+ COMPU_METHOD 的 UNIT。
/// </summary>
public static class A2lReverseIndex
{
    /// <summary>一条反查命中。Address 是对象 ECU 地址（段查询时与命中地址可能不同，Detail 说明）。</summary>
    public sealed record ObjectHit(
        string Keyword, string Module, string Name,
        ulong? Address, string? Unit, string? Conversion,
        int Line, string? Detail = null);

    // ------------------------------------------------------------------
    // 按地址（段包含口径）
    // ------------------------------------------------------------------

    public static IReadOnlyList<ObjectHit> ByAddress(A2lDocument doc, ulong address)
    {
        var fragments = new ContractSet(doc).FragmentsAtAddress(address);
        if (fragments.Count == 0)
            return Array.Empty<ObjectHit>();

        var hits = new List<ObjectHit>(fragments.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in fragments)
        {
            if (!TryFind(doc, f.ObjectName, out var hit))
                continue; // 合同与模型失同步（重名之外的形态不该出现）——不猜，跳过

            var detail = address == f.Address
                ? (f.SegmentIndex == 0 ? null : $"segment#{f.SegmentIndex}")
                : $"segment#{f.SegmentIndex} 0x{f.Address:X}+{f.ByteLength}B (offset {address - f.Address})";

            var key = $"{hit.Keyword}|{hit.Module}|{hit.Name}|{f.SegmentIndex}";
            if (!seen.Add(key)) continue;
            hits.Add(hit with { Detail = detail });
        }
        return hits;
    }

    // ------------------------------------------------------------------
    // 按单位（对象引用的 COMPU_METHOD 的 UNIT，忽略大小写）
    // ------------------------------------------------------------------

    public static IReadOnlyList<ObjectHit> ByUnit(A2lDocument doc, string unit) =>
        Scan(doc, (m, cmName) =>
            cmName is not null &&
            string.Equals(UnitOf(doc, m, cmName), unit, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------
    // 按 COMPU_METHOD 名（对象引用字段直比，Ordinal；CHARACTERISTIC 内嵌轴换算也算）
    // ------------------------------------------------------------------

    public static IReadOnlyList<ObjectHit> ByConversion(A2lDocument doc, string conversionName)
    {
        var hits = new List<ObjectHit>();
        hits.AddRange(Scan(doc, (_, cmName) =>
            string.Equals(cmName, conversionName, StringComparison.Ordinal)));

        // CURVE/MAP 的 AXIS_DESCR[i].Conversion 引用不落在这三个槽上——单独扫。
        foreach (var module in doc.Modules)
            foreach (var c in module.Characteristics)
                for (int i = 0; i < c.AxisDescrs.Count; i++)
                    if (string.Equals(c.AxisDescrs[i].Conversion, conversionName, StringComparison.Ordinal))
                        hits.Add(HitOf(BlockTypes.Characteristic, module, c, detail: $"AXIS_DESCR[{i}]"));
        return hits;
    }

    // ------------------------------------------------------------------
    // shared
    // ------------------------------------------------------------------

    private static List<ObjectHit> Scan(A2lDocument doc, Func<A2lModule, string?, bool> matches)
    {
        var hits = new List<ObjectHit>();
        foreach (var module in doc.Modules)
        {
            ScanKind(BlockTypes.Measurement, doc, module, matches, hits);
            ScanKind(BlockTypes.Characteristic, doc, module, matches, hits);
            ScanKind(BlockTypes.AxisPts, doc, module, matches, hits);
        }
        return hits;
    }

    private static void ScanKind<T>(
        BlockKind<T> kind, A2lDocument doc, A2lModule module,
        Func<A2lModule, string?, bool> matches, List<ObjectHit> hits)
    {
        foreach (var item in kind.ItemsOf(module))
        {
            var cmName = kind.ConversionNameOf(item);
            if (matches(module, cmName))
                hits.Add(HitOf(kind, module, item, unit: UnitOf(doc, module, cmName)));
        }
    }

    private static ObjectHit HitOf<T>(
        BlockKind<T> kind, A2lModule module, T item, string? unit = null, string? detail = null) =>
        new(kind.Keyword, module.Name, kind.NameOf(item), kind.AddressOf(item),
            unit, kind.ConversionNameOf(item), kind.SourceLinesOf(item).Start, detail);

    private static bool TryFind(A2lDocument doc, string objectName, out ObjectHit hit)
    {
        var found = FindOf(BlockTypes.Measurement, doc, objectName)
                 ?? FindOf(BlockTypes.Characteristic, doc, objectName)
                 ?? FindOf(BlockTypes.AxisPts, doc, objectName);
        if (found is null) { hit = null!; return false; }
        hit = found;
        return true;
    }

    private static ObjectHit? FindOf<T>(BlockKind<T> kind, A2lDocument doc, string objectName)
    {
        foreach (var module in doc.Modules)
            foreach (var item in kind.ItemsOf(module))
                if (string.Equals(kind.NameOf(item), objectName, StringComparison.Ordinal))
                    return HitOf(kind, module, item,
                        unit: UnitOf(doc, module, kind.ConversionNameOf(item)));
        return null;
    }

    /// <summary>COMPU_METHOD 单位：先本模块，再全文档（与 ValueContractFactory 查找口径一致）。</summary>
    private static string? UnitOf(A2lDocument doc, A2lModule module, string? cmName)
    {
        if (string.IsNullOrEmpty(cmName)) return null;
        foreach (var cm in module.CompuMethods)
            if (string.Equals(cm.Name, cmName, StringComparison.Ordinal))
                return cm.Unit;
        foreach (var mod in doc.Modules)
            foreach (var cm in mod.CompuMethods)
                if (string.Equals(cm.Name, cmName, StringComparison.Ordinal))
                    return cm.Unit;
        return null;
    }
}
