using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Diff;

/// <summary>
/// 结构化 A2L diff 引擎。
/// 利用 C# record 内置值相等性做块级按名字匹配的差异分析。
/// </summary>
public sealed class A2lDiffService : IA2lDiffService
{
    private const int MaxFieldValueLength = 120;

    /// <summary>排除比较的属性名。</summary>
    private static readonly HashSet<string> ExcludeProperties = new(StringComparer.Ordinal)
    {
        "SourceLines",
        "EqualityContract",
    };

    /// <summary>默认格式化：null → "null"，否则截断。</summary>
    private static string Fmt(string? v) =>
        v is null ? "null" : Truncate(v);

    /// <summary>截断长值（适合字段值的显示）。</summary>
    internal static string Truncate(string s)
    {
        if (s.Length <= MaxFieldValueLength) return s;
        var truncated = s.Substring(0, MaxFieldValueLength);
        return truncated.Replace("\r\n", "↵").Replace("\n", "↵") + "...";
    }

    // ====================================================================
    // 顶层入口
    // ====================================================================

    public A2lDiffReport DiffDocuments(
        A2lDocument? baseline,
        A2lDocument? compared,
        string? baselinePath = null,
        string? comparedPath = null)
    {
        if (baseline is null && compared is null)
            return EmptyReport(baselinePath, comparedPath);

        if (baseline is null)
        {
            var added = AllModulesAdded(compared!);
            return new A2lDiffReport(
                baselinePath, comparedPath, DiffKind.Added,
                Array.Empty<FieldChange>(), added);
        }

        if (compared is null)
        {
            var removed = AllModulesRemoved(baseline);
            return new A2lDiffReport(
                baselinePath, comparedPath, DiffKind.Removed,
                Array.Empty<FieldChange>(), removed);
        }

        // 1. 文档级字段对比
        var docChanges = CompareDocumentFields(baseline, compared);

        // 2. 模块匹配（v0.21 B6: 重名按出现序配对，不再 ToDictionary 崩溃）
        var baselineMods = GroupByKey(baseline.Modules, m => m.Name);
        var comparedMods = GroupByKey(compared.Modules, m => m.Name);
        var allNames = new HashSet<string>(
            baselineMods.Keys.Concat(comparedMods.Keys), StringComparer.Ordinal);
        var moduleDiffs = new List<ModuleDiff>();

        foreach (var name in allNames.OrderBy(n => n, StringComparer.Ordinal))
        {
            baselineMods.TryGetValue(name, out var leftList);
            comparedMods.TryGetValue(name, out var rightList);
            leftList ??= new List<A2lModule>();
            rightList ??= new List<A2lModule>();

            int pairCount = Math.Max(leftList.Count, rightList.Count);
            for (int i = 0; i < pairCount; i++)
            {
                var displayName = DisplayKey(name, i);
                if (i >= leftList.Count)
                    moduleDiffs.Add(BuildModuleAdded(rightList[i]) with { ModuleName = displayName });
                else if (i >= rightList.Count)
                    moduleDiffs.Add(BuildModuleRemoved(leftList[i]) with { ModuleName = displayName });
                else
                    moduleDiffs.Add(CompareModuleBlocks(leftList[i], rightList[i]) with { ModuleName = displayName });
            }
        }

        var anyChange = docChanges.Any(c => !c.IsUnchanged)
                        || moduleDiffs.Any(m => m.Kind != DiffKind.Unchanged);
        var overallKind = anyChange ? DiffKind.Modified : DiffKind.Unchanged;

        return new A2lDiffReport(
            baselinePath, comparedPath, overallKind,
            docChanges, moduleDiffs);
    }

    // ====================================================================
    // 空/全增/全删 辅助
    // ====================================================================

    private static A2lDiffReport EmptyReport(string? bp, string? cp) =>
        new(bp, cp, DiffKind.Unchanged, Array.Empty<FieldChange>(), Array.Empty<ModuleDiff>());

    private static List<ModuleDiff> AllModulesAdded(A2lDocument doc) =>
        doc.Modules.Select(m => new ModuleDiff(
            m.Name, DiffKind.Added,
            AllBlocksAdded(m.Measurements, "MEASUREMENT", x => x.Name),
            AllBlocksAdded(m.Characteristics, "CHARACTERISTIC", x => x.Name),
            AllBlocksAdded(m.AxisPts, "AXIS_PTS", x => x.Name),
            AllBlocksAdded(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
            AllBlocksAdded(m.CompuMethods, "COMPU_METHOD", x => x.Name),
            AllBlocksAdded(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
            AllBlocksAdded(m.Groups, "GROUP", x => x.Name),
            AllBlocksAdded(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
            AllBlocksAdded(m.UserRights, "USER_RIGHTS", x => x.UserId),
            AllBlocksAdded(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
            m.ModPar is null ? null : new FieldChange("ModPar", null, Truncate(m.ModPar)))
        ).ToList();

    private static List<ModuleDiff> AllModulesRemoved(A2lDocument doc) =>
        doc.Modules.Select(m => new ModuleDiff(
            m.Name, DiffKind.Removed,
            AllBlocksRemoved(m.Measurements, "MEASUREMENT", x => x.Name),
            AllBlocksRemoved(m.Characteristics, "CHARACTERISTIC", x => x.Name),
            AllBlocksRemoved(m.AxisPts, "AXIS_PTS", x => x.Name),
            AllBlocksRemoved(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
            AllBlocksRemoved(m.CompuMethods, "COMPU_METHOD", x => x.Name),
            AllBlocksRemoved(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
            AllBlocksRemoved(m.Groups, "GROUP", x => x.Name),
            AllBlocksRemoved(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
            AllBlocksRemoved(m.UserRights, "USER_RIGHTS", x => x.UserId),
            AllBlocksRemoved(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
            m.ModPar is null ? null : new FieldChange("ModPar", Truncate(m.ModPar), null))
        ).ToList();

    private static List<BlockDiff> AllBlocksAdded<T>(
        IReadOnlyList<T> items, string blockType, Func<T, string> keySelector) =>
        items.Select(x => new BlockDiff(blockType, keySelector(x), DiffKind.Added, Array.Empty<FieldChange>())).ToList();

    private static List<BlockDiff> AllBlocksRemoved<T>(
        IReadOnlyList<T> items, string blockType, Func<T, string> keySelector) =>
        items.Select(x => new BlockDiff(blockType, keySelector(x), DiffKind.Removed, Array.Empty<FieldChange>())).ToList();

    private static List<BlockDiff> AllBlocksAddedByIndex<T>(
        IReadOnlyList<T> items, string blockType) =>
        items.Select((x, i) => new BlockDiff(blockType, $"#{i}", DiffKind.Added, Array.Empty<FieldChange>())).ToList();

    private static List<BlockDiff> AllBlocksRemovedByIndex<T>(
        IReadOnlyList<T> items, string blockType) =>
        items.Select((x, i) => new BlockDiff(blockType, $"#{i}", DiffKind.Removed, Array.Empty<FieldChange>())).ToList();

    // ====================================================================
    // 文档级字段对比（Version / ProjectName / ProjectComment / HeaderComment / ModCommon）
    // ====================================================================

    private static List<FieldChange> CompareDocumentFields(A2lDocument left, A2lDocument right)
    {
        var changes = new List<FieldChange>();

        AddIfChanged(changes, "Version", left.Version.ToString(), right.Version.ToString());
        AddIfChanged(changes, "ProjectName", left.ProjectName, right.ProjectName);
        AddIfChanged(changes, "ProjectComment", left.ProjectComment, right.ProjectComment);
        AddIfChanged(changes, "HeaderComment", left.HeaderComment, right.HeaderComment);

        // ModCommon — 嵌套 record，逐字段对比
        CompareModCommon(changes, left.ModCommon, right.ModCommon);

        return changes;
    }

    private static void CompareModCommon(
        List<FieldChange> changes, A2lModCommon? left, A2lModCommon? right)
    {
        if (left is null && right is null) return;
        if (left is null)
        {
            changes.Add(new FieldChange("ModCommon", "null", "present"));
            return;
        }
        if (right is null)
        {
            changes.Add(new FieldChange("ModCommon", "present", "null"));
            return;
        }

        AddIfChanged(changes, "ModCommon.Comment", left.Comment, right.Comment);
        AddIfChanged(changes, "ModCommon.ByteOrder", left.ByteOrder.ToString(), right.ByteOrder.ToString());
        AddIfChanged(changes, "ModCommon.DataSize",
            left.DataSize?.ToString() ?? "null",
            right.DataSize?.ToString() ?? "null");
        AddIfChanged(changes, "ModCommon.AlignmentByteOrder",
            left.AlignmentByteOrder?.ToString() ?? "null",
            right.AlignmentByteOrder?.ToString() ?? "null");
        AddIfChanged(changes, "ModCommon.AlignmentOffset",
            left.AlignmentOffset?.ToString() ?? "null",
            right.AlignmentOffset?.ToString() ?? "null");
    }

    // ====================================================================
    // 模块内部块级对比
    // ====================================================================

    private static ModuleDiff CompareModuleBlocks(A2lModule left, A2lModule right)
    {
        var meas = CompareBlockCollection(
            left.Measurements, right.Measurements,
            "MEASUREMENT", m => m.Name, CompareMeasurement);

        var chars = CompareBlockCollection(
            left.Characteristics, right.Characteristics,
            "CHARACTERISTIC", c => c.Name, CompareCharacteristic);

        var axisPts = CompareBlockCollection(
            left.AxisPts, right.AxisPts,
            "AXIS_PTS", a => a.Name, CompareAxisPts);

        var axisPtsX = CompareBlockCollection(
            left.AxisPtsX, right.AxisPtsX,
            "AXIS_PTS_X", a => a.Name, CompareAxisPtsX);

        var compu = CompareBlockCollection(
            left.CompuMethods, right.CompuMethods,
            "COMPU_METHOD", c => c.Name, CompareCompuMethod);

        var layouts = CompareBlockCollection(
            left.RecordLayouts, right.RecordLayouts,
            "RECORD_LAYOUT", r => r.Name, CompareRecordLayout);

        var groups = CompareBlockCollection(
            left.Groups, right.Groups,
            "GROUP", g => g.Name, CompareGroup);

        var axisDescr = CompareBlockCollection(
            left.AxisDescr, right.AxisDescr,
            "AXIS_DESCR", ad => ad.Attribute, CompareAxisDescr);

        var rights = CompareBlockCollection(
            left.UserRights, right.UserRights,
            "USER_RIGHTS", u => u.UserId, CompareUserRights);

        var versions = CompareBlockCollection(
            left.VersionInfo, right.VersionInfo,
            "VERSION", v => $"{v.Vendor}:{v.VersionNo}", CompareVersionInfo);

        // ModPar 字符串对比
        FieldChange? modParChange = null;
        if (!string.Equals(left.ModPar ?? "", right.ModPar ?? "", StringComparison.Ordinal))
        {
            modParChange = new FieldChange(
                "ModPar", Fmt(left.ModPar), Fmt(right.ModPar));
        }

        var allUnchanged = meas.All(b => b.Kind == DiffKind.Unchanged)
                         && chars.All(b => b.Kind == DiffKind.Unchanged)
                         && axisPts.All(b => b.Kind == DiffKind.Unchanged)
                         && axisPtsX.All(b => b.Kind == DiffKind.Unchanged)
                         && compu.All(b => b.Kind == DiffKind.Unchanged)
                         && layouts.All(b => b.Kind == DiffKind.Unchanged)
                         && groups.All(b => b.Kind == DiffKind.Unchanged)
                         && axisDescr.All(b => b.Kind == DiffKind.Unchanged)
                         && rights.All(b => b.Kind == DiffKind.Unchanged)
                         && versions.All(b => b.Kind == DiffKind.Unchanged)
                         && modParChange is null;

        var kind = allUnchanged ? DiffKind.Unchanged : DiffKind.Modified;

        return new ModuleDiff(
            left.Name, kind,
            meas, chars, axisPts, axisPtsX, compu, layouts, groups,
            axisDescr, rights, versions, modParChange);
    }

    // ====================================================================
    // 通用块级对比
    // ====================================================================

    // v0.21 B6: 重名安全分组 —— 同名块保留出现顺序，逐对配对。
    private static Dictionary<string, List<T>> GroupByKey<T>(
        IReadOnlyList<T> items, Func<T, string> keySelector)
    {
        var groups = new Dictionary<string, List<T>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var key = keySelector(item);
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = new List<T>();
            list.Add(item);
        }
        return groups;
    }

    /// <summary>第 i 次（i≥1）出现的展示名："{key}#{i}"。</summary>
    private static string DisplayKey(string key, int occurrence) =>
        occurrence == 0 ? key : $"{key}#{occurrence}";

    private static List<BlockDiff> CompareBlockCollection<T>(
        IReadOnlyList<T> left, IReadOnlyList<T> right,
        string blockType, Func<T, string> keySelector,
        Func<T, T, List<FieldChange>> fieldComparer)
    {
        var leftGroups = GroupByKey(left, keySelector);
        var rightGroups = GroupByKey(right, keySelector);
        var allKeys = new HashSet<string>(
            leftGroups.Keys.Concat(rightGroups.Keys), StringComparer.Ordinal);

        var results = new List<BlockDiff>();
        foreach (var key in allKeys.OrderBy(k => k, StringComparer.Ordinal))
        {
            leftGroups.TryGetValue(key, out var lList);
            rightGroups.TryGetValue(key, out var rList);
            lList ??= new List<T>();
            rList ??= new List<T>();

            int pairCount = Math.Max(lList.Count, rList.Count);
            for (int i = 0; i < pairCount; i++)
            {
                bool hasLeft = i < lList.Count;
                bool hasRight = i < rList.Count;
                var displayName = DisplayKey(key, i);

                if (!hasLeft)
                {
                    results.Add(new BlockDiff(blockType, displayName, DiffKind.Added, Array.Empty<FieldChange>()));
                }
                else if (!hasRight)
                {
                    results.Add(new BlockDiff(blockType, displayName, DiffKind.Removed, Array.Empty<FieldChange>()));
                }
                else
                {
                    var leftItem = lList[i];
                    var rightItem = rList[i];
                    // 两边都有 — 利用 record 值相等性快速判断
                    if (EqualityComparer<T>.Default.Equals(leftItem, rightItem))
                    {
                        results.Add(new BlockDiff(blockType, displayName, DiffKind.Unchanged, Array.Empty<FieldChange>()));
                    }
                    else
                    {
                        var changes = fieldComparer(leftItem, rightItem);
                        // Field comparer 排除 SourceLines；如果 SourceLines 是唯一差异，降级 Unchanged
                        var kind = changes.Count > 0 ? DiffKind.Modified : DiffKind.Unchanged;
                        results.Add(new BlockDiff(blockType, displayName, kind, changes));
                    }
                }
            }
        }
        return results;
    }

    /// <summary>按索引位置对比（适用无唯一 Name 的块类型，如 AXIS_DESCR）。</summary>
    private static List<BlockDiff> CompareBlockCollectionByIndex<T>(
        IReadOnlyList<T> left, IReadOnlyList<T> right,
        string blockType, Func<T, T, List<FieldChange>> fieldComparer)
    {
        var maxCount = Math.Max(left.Count, right.Count);
        var results = new List<BlockDiff>(maxCount);

        for (int i = 0; i < maxCount; i++)
        {
            var key = $"#{i}";
            if (i >= left.Count)
            {
                results.Add(new BlockDiff(blockType, key, DiffKind.Added, Array.Empty<FieldChange>()));
            }
            else if (i >= right.Count)
            {
                results.Add(new BlockDiff(blockType, key, DiffKind.Removed, Array.Empty<FieldChange>()));
            }
            else
            {
                if (EqualityComparer<T>.Default.Equals(left[i], right[i]))
                {
                    results.Add(new BlockDiff(blockType, key, DiffKind.Unchanged, Array.Empty<FieldChange>()));
                }
                else
                {
                    var changes = fieldComparer(left[i], right[i]);
                    var kind = changes.Count > 0 ? DiffKind.Modified : DiffKind.Unchanged;
                    results.Add(new BlockDiff(blockType, key, kind, changes));
                }
            }
        }
        return results;
    }

    // ====================================================================
    // 逐块类型字段对比
    // ====================================================================

    private static List<FieldChange> CompareMeasurement(A2lMeasurement left, A2lMeasurement right)
    {
        var c = new List<FieldChange>(8);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "DataType", left.DataType.ToString(), right.DataType.ToString());
        AddIfChanged(c, "CompuMethod", left.CompuMethod, right.CompuMethod);
        AddIfChanged(c, "Resolution", left.Resolution, right.Resolution);
        AddIfChanged(c, "Accuracy", left.Accuracy, right.Accuracy);
        AddIfChanged(c, "LowerLimit", left.LowerLimit, right.LowerLimit);
        AddIfChanged(c, "UpperLimit", left.UpperLimit, right.UpperLimit);
        AddIfChangedHex(c, "EcuAddress", left.EcuAddress, right.EcuAddress);
        return c;
    }

    private static List<FieldChange> CompareCharacteristic(A2lCharacteristic left, A2lCharacteristic right)
    {
        var c = new List<FieldChange>(9);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "Type", left.Type, right.Type);
        AddIfChanged(c, "RecordLayout", left.RecordLayout, right.RecordLayout);
        AddIfChangedHex(c, "EcuAddress", left.EcuAddress, right.EcuAddress);
        AddIfChanged(c, "LowerLimit", left.LowerLimit, right.LowerLimit);
        AddIfChanged(c, "UpperLimit", left.UpperLimit, right.UpperLimit);
        AddIfChanged(c, "MaxDiff", left.MaxDiff ?? "", right.MaxDiff ?? "");
        AddIfChanged(c, "Conversion", left.Conversion ?? "", right.Conversion ?? "");
        return c;
    }

    private static List<FieldChange> CompareAxisPts(A2lAxisPts left, A2lAxisPts right)
    {
        var c = new List<FieldChange>(9);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "RecordLayout", left.RecordLayout, right.RecordLayout);
        AddIfChangedHex(c, "EcuAddress", left.EcuAddress, right.EcuAddress);
        AddIfChanged(c, "InputQuantity", left.InputQuantity, right.InputQuantity);
        AddIfChanged(c, "CompuMethod", left.CompuMethod, right.CompuMethod);
        AddIfChangedInt(c, "NumberOfAxisPts", left.NumberOfAxisPts, right.NumberOfAxisPts);
        AddIfChanged(c, "LowerLimit", left.LowerLimit, right.LowerLimit);
        AddIfChanged(c, "UpperLimit", left.UpperLimit, right.UpperLimit);
        return c;
    }

    private static List<FieldChange> CompareAxisPtsX(A2lAxisPtsX left, A2lAxisPtsX right)
    {
        var c = new List<FieldChange>(9);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "RecordLayout", left.RecordLayout, right.RecordLayout);
        AddIfChangedHex(c, "EcuAddress", left.EcuAddress, right.EcuAddress);
        AddIfChanged(c, "InputQuantity", left.InputQuantity, right.InputQuantity);
        AddIfChanged(c, "CompuMethod", left.CompuMethod, right.CompuMethod);
        AddIfChangedInt(c, "MaxAxisPoints", left.MaxAxisPoints, right.MaxAxisPoints);
        AddIfChanged(c, "LowerLimit", left.LowerLimit, right.LowerLimit);
        AddIfChanged(c, "UpperLimit", left.UpperLimit, right.UpperLimit);
        return c;
    }

    private static List<FieldChange> CompareCompuMethod(A2lCompuMethod left, A2lCompuMethod right)
    {
        var c = new List<FieldChange>(11);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "ConversionType", left.ConversionType, right.ConversionType);
        AddIfChanged(c, "Format", left.Format, right.Format);
        AddIfChanged(c, "Unit", left.Unit, right.Unit);
        AddIfChangedDouble(c, "CoeffA", left.CoeffA, right.CoeffA);
        AddIfChangedDouble(c, "CoeffB", left.CoeffB, right.CoeffB);
        AddIfChangedDouble(c, "CoeffC", left.CoeffC, right.CoeffC);
        AddIfChangedDouble(c, "CoeffD", left.CoeffD, right.CoeffD);
        AddIfChangedDouble(c, "CoeffE", left.CoeffE, right.CoeffE);
        AddIfChangedDouble(c, "CoeffF", left.CoeffF, right.CoeffF);
        return c;
    }

    private static List<FieldChange> CompareRecordLayout(A2lRecordLayout left, A2lRecordLayout right)
    {
        var c = new List<FieldChange>(2);
        AddIfChanged(c, "Name", left.Name, right.Name);

        // Entries — IReadOnlyList<RecordLayoutEntry>
        var leftStr = FormatRecordLayoutEntries(left.Entries);
        var rightStr = FormatRecordLayoutEntries(right.Entries);
        if (!string.Equals(leftStr, rightStr, StringComparison.Ordinal))
        {
            c.Add(new FieldChange("Entries", Truncate(leftStr), Truncate(rightStr)));
        }
        return c;
    }

    private static List<FieldChange> CompareGroup(A2lGroup left, A2lGroup right)
    {
        var c = new List<FieldChange>(5);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "IsRoot", left.IsRoot.ToString(), right.IsRoot.ToString());

        // S1-T9：用递归展平的 refs，SUB_GROUP 里的变化不能漏。
        var leftRefs = FormatStringList(left.AllRefMeasurements);
        var rightRefs = FormatStringList(right.AllRefMeasurements);
        if (!string.Equals(leftRefs, rightRefs, StringComparison.Ordinal))
            c.Add(new FieldChange("RefMeasurements", Truncate(leftRefs), Truncate(rightRefs)));

        var leftChars = FormatStringList(left.AllRefCharacteristics);
        var rightChars = FormatStringList(right.AllRefCharacteristics);
        if (!string.Equals(leftChars, rightChars, StringComparison.Ordinal))
            c.Add(new FieldChange("RefCharacteristics", Truncate(leftChars), Truncate(rightChars)));

        // S1-T9 fix1：RefGroups 的名字序列变化必须可见 —— 否则 RefGroups-only 的归属移动
        // 在 diff 里是 Unchanged，diff 驱动的 merge 会把改动丢掉。移动会同时让两侧
        // GROUP 各自的 RefGroups 列表变化 → 两个 GROUP 都报 Modified。
        var leftRefGroups = FormatStringList(left.RefGroups ?? Array.Empty<string>());
        var rightRefGroups = FormatStringList(right.RefGroups ?? Array.Empty<string>());
        if (!string.Equals(leftRefGroups, rightRefGroups, StringComparison.Ordinal))
            c.Add(new FieldChange("RefGroups", Truncate(leftRefGroups), Truncate(rightRefGroups)));

        // 命名 SUB_GROUP：直接层比较每个子组的 Name/LongIdentifier（按顺序）。
        // 边界：不递归子组内部的 REF_* 与更深层的嵌套 —— 子组 REF_* 已被上面的
        // AllRef* 展平覆盖；当前语法（S1-T9 解析器）命名子组只支持一层，无更深嵌套。
        var leftSubs = FormatSubGroups(left.SubGroups);
        var rightSubs = FormatSubGroups(right.SubGroups);
        if (!string.Equals(leftSubs, rightSubs, StringComparison.Ordinal))
            c.Add(new FieldChange("SubGroups", Truncate(leftSubs), Truncate(rightSubs)));

        return c;
    }

    private static string FormatSubGroups(IReadOnlyList<A2lGroup>? subGroups)
    {
        var subs = subGroups ?? Array.Empty<A2lGroup>();
        return subs.Count == 0 ? "" : string.Join(", ",
            subs.Select(s => $"{s.Name} ({s.LongIdentifier})"));
    }

    private static List<FieldChange> CompareAxisDescr(A2lAxisDescr left, A2lAxisDescr right)
    {
        var c = new List<FieldChange>(6);
        AddIfChanged(c, "Attribute", left.Attribute, right.Attribute);
        AddIfChanged(c, "InputQuantity", left.InputQuantity, right.InputQuantity);
        AddIfChanged(c, "Conversion", left.Conversion, right.Conversion);
        AddIfChanged(c, "MaxNumberOfAxisPoints", Num(left.MaxNumberOfAxisPoints), Num(right.MaxNumberOfAxisPoints));
        AddIfChanged(c, "LowerLimit", left.LowerLimit, right.LowerLimit);
        AddIfChanged(c, "UpperLimit", left.UpperLimit, right.UpperLimit);
        return c;
    }

    private static List<FieldChange> CompareUserRights(A2lUserRights left, A2lUserRights right)
    {
        var c = new List<FieldChange>(4);
        AddIfChanged(c, "UserId", left.UserId, right.UserId);
        AddIfChanged(c, "ReadAccess", left.ReadAccess, right.ReadAccess);
        AddIfChanged(c, "WriteAccess", left.WriteAccess, right.WriteAccess);
        AddIfChanged(c, "AccessMethod", left.AccessMethod, right.AccessMethod);
        return c;
    }

    private static List<FieldChange> CompareVersionInfo(A2lVersionInfo left, A2lVersionInfo right)
    {
        var c = new List<FieldChange>(4);
        AddIfChanged(c, "VersionNo", left.VersionNo, right.VersionNo);
        AddIfChanged(c, "Date", left.Date.ToString("yyyy-MM-dd"), right.Date.ToString("yyyy-MM-dd"));
        AddIfChanged(c, "Vendor", left.Vendor, right.Vendor);
        AddIfChanged(c, "Description", left.Description, right.Description);
        return c;
    }

    // ====================================================================
    // 格式化
    // ====================================================================

    private static string FormatStringList(IReadOnlyList<string> items) =>
        items.Count == 0 ? "[]" : "[" + string.Join(", ", items) + "]";

    private static string FormatRecordLayoutEntries(IReadOnlyList<RecordLayoutEntry> entries)
    {
        var parts = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var s = $"{e.Keyword} Pos={e.Position} DT={e.DataType} IM={e.IndexMode} AM={e.AddressingMode}";
            if (e.IndexIncr.HasValue) s += $" INC={e.IndexIncr.Value}";
            if (e.IndexDecr.HasValue) s += $" DEC={e.IndexDecr.Value}";
            parts[i] = s;
        }
        return "[" + string.Join("; ", parts) + "]";
    }

    /// <summary>将模块做成 Added 状态（空 DiffReport 时用）。</summary>
    private static ModuleDiff BuildModuleAdded(A2lModule m) => new(
        m.Name, DiffKind.Added,
        AllBlocksAdded(m.Measurements, "MEASUREMENT", x => x.Name),
        AllBlocksAdded(m.Characteristics, "CHARACTERISTIC", x => x.Name),
        AllBlocksAdded(m.AxisPts, "AXIS_PTS", x => x.Name),
        AllBlocksAdded(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
        AllBlocksAdded(m.CompuMethods, "COMPU_METHOD", x => x.Name),
        AllBlocksAdded(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
        AllBlocksAdded(m.Groups, "GROUP", x => x.Name),
        AllBlocksAdded(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
        AllBlocksAdded(m.UserRights, "USER_RIGHTS", x => x.UserId),
        AllBlocksAdded(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
        m.ModPar is null ? null : new FieldChange("ModPar", null, Truncate(m.ModPar)));

    /// <summary>将模块做成 Removed 状态。</summary>
    private static ModuleDiff BuildModuleRemoved(A2lModule m) => new(
        m.Name, DiffKind.Removed,
        AllBlocksRemoved(m.Measurements, "MEASUREMENT", x => x.Name),
        AllBlocksRemoved(m.Characteristics, "CHARACTERISTIC", x => x.Name),
        AllBlocksRemoved(m.AxisPts, "AXIS_PTS", x => x.Name),
        AllBlocksRemoved(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
        AllBlocksRemoved(m.CompuMethods, "COMPU_METHOD", x => x.Name),
        AllBlocksRemoved(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
        AllBlocksRemoved(m.Groups, "GROUP", x => x.Name),
        AllBlocksRemoved(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
        AllBlocksRemoved(m.UserRights, "USER_RIGHTS", x => x.UserId),
        AllBlocksRemoved(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
        m.ModPar is null ? null : new FieldChange("ModPar", Truncate(m.ModPar), null));

    // ====================================================================
    // 字段级 Diff 辅助
    // ====================================================================

    private static void AddIfChanged(List<FieldChange> changes, string name, string left, string right)
    {
        if (!string.Equals(left, right, StringComparison.Ordinal))
            changes.Add(new FieldChange(name, Fmt(left), Fmt(right)));
    }

    private static void AddIfChangedHex(List<FieldChange> changes, string name, ulong left, ulong right)
    {
        if (left != right)
            changes.Add(new FieldChange(name, $"0x{left:X}", $"0x{right:X}"));
    }

    // S1-T12: 位置项可空化（§4.8）后的对比重载——null 显示为空串，不冒充 0。
    private static void AddIfChangedHex(List<FieldChange> changes, string name, ulong? left, ulong? right)
    {
        if (!Nullable.Equals(left, right))
            changes.Add(new FieldChange(name, Hex(left), Hex(right)));
    }

    private static void AddIfChangedInt(List<FieldChange> changes, string name, int? left, int? right)
    {
        if (!Nullable.Equals(left, right))
            changes.Add(new FieldChange(name, Num(left), Num(right)));
    }

    private static string Hex(ulong? value) => value is { } v ? $"0x{v:X}" : "";

    private static string Num(ulong? value) => value is { } v ? v.ToString(CultureInfo.InvariantCulture) : "";

    private static string Num(int? value) => value is { } v ? v.ToString(CultureInfo.InvariantCulture) : "";

    private static void AddIfChangedInt(List<FieldChange> changes, string name, int left, int right)
    {
        if (left != right)
            changes.Add(new FieldChange(name, left.ToString(CultureInfo.InvariantCulture), right.ToString(CultureInfo.InvariantCulture)));
    }

    private static void AddIfChangedDouble(List<FieldChange> changes, string name, double left, double right)
    {
        // ReSharper disable once CompareOfFloatsByEqualityOperator — intentional IEEE 754 bitwise for record parity
        if (left != right)
            changes.Add(new FieldChange(name,
                left.ToString("G", CultureInfo.InvariantCulture),
                right.ToString("G", CultureInfo.InvariantCulture)));
    }
}
