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

    /// <summary>
    /// 排除比较的属性名（簿记/编译器生成，不代表语义变更）。
    /// 注意 SourceText 不在这里：块内注释/书写差异只体现在原文上，回显路径又按原文
    /// 落盘——把它当簿记排除，等于宣布"块内注释的改动不算变更"。
    /// </summary>
    private static readonly HashSet<string> ExcludeProperties = new(StringComparer.Ordinal)
    {
        "SourceLines",
        // 同一地址的两种写法（0x1000 / 4096）不是变更；写回保真由 SaveGuard 负责。
        "EcuAddressText",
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
            AllBlocksAdded(BlockTypes.Measurement, m),
            AllBlocksAdded(BlockTypes.Characteristic, m),
            AllBlocksAdded(BlockTypes.AxisPts, m),
            AllBlocksAdded(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
            AllBlocksAdded(m.CompuMethods, "COMPU_METHOD", x => x.Name),
            AllBlocksAdded(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
            AllBlocksAdded(m.Groups, "GROUP", x => x.Name),
            AllBlocksAdded(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
            AllBlocksAdded(m.UserRights, "USER_RIGHTS", x => x.UserId),
            AllBlocksAdded(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
            m.ModPar is null ? null : new FieldChange("ModPar", null, Truncate(m.ModPar)),
            AllBlocksAdded(m.MemorySegmentList, "MEMORY_SEGMENT", s => s.Name),
            AllBlocksAdded(m.UnknownBlockList, "UNKNOWN_BLOCK", u => u.BlockType),
            IfDataDiff(m, DiffKind.Added))
        ).ToList();

    private static List<ModuleDiff> AllModulesRemoved(A2lDocument doc) =>
        doc.Modules.Select(m => new ModuleDiff(
            m.Name, DiffKind.Removed,
            AllBlocksRemoved(BlockTypes.Measurement, m),
            AllBlocksRemoved(BlockTypes.Characteristic, m),
            AllBlocksRemoved(BlockTypes.AxisPts, m),
            AllBlocksRemoved(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
            AllBlocksRemoved(m.CompuMethods, "COMPU_METHOD", x => x.Name),
            AllBlocksRemoved(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
            AllBlocksRemoved(m.Groups, "GROUP", x => x.Name),
            AllBlocksRemoved(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
            AllBlocksRemoved(m.UserRights, "USER_RIGHTS", x => x.UserId),
            AllBlocksRemoved(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
            m.ModPar is null ? null : new FieldChange("ModPar", Truncate(m.ModPar), null),
            AllBlocksRemoved(m.MemorySegmentList, "MEMORY_SEGMENT", s => s.Name),
            AllBlocksRemoved(m.UnknownBlockList, "UNKNOWN_BLOCK", u => u.BlockType),
            IfDataDiff(m, DiffKind.Removed)))
        .ToList();

    /// <summary>整模块增删时模块级 IF_DATA（XCP）跟随增删；两侧皆无则不出条目。</summary>
    private static IReadOnlyList<BlockDiff> IfDataDiff(A2lModule m, DiffKind kind) =>
        m.IfDataXcp is null
            ? Array.Empty<BlockDiff>()
            : new BlockDiff[] { new("IF_DATA", "XCP", kind, Array.Empty<FieldChange>()) };

    private static List<BlockDiff> AllBlocksAdded<T>(
        IReadOnlyList<T> items, string blockType, Func<T, string> keySelector) =>
        items.Select(x => new BlockDiff(blockType, keySelector(x), DiffKind.Added, Array.Empty<FieldChange>())).ToList();

    private static List<BlockDiff> AllBlocksRemoved<T>(
        IReadOnlyList<T> items, string blockType, Func<T, string> keySelector) =>
        items.Select(x => new BlockDiff(blockType, keySelector(x), DiffKind.Removed, Array.Empty<FieldChange>())).ToList();

    // P1-1：可寻址对象块（MEASUREMENT/CHARACTERISTIC/AXIS_PTS）的三处调用
    // 直接吃 BlockKind——kind 名、名称选择器、集合选择器由注册表一处供给。
    private static List<BlockDiff> AllBlocksAdded<T>(BlockKind<T> kind, A2lModule module) =>
        AllBlocksAdded(kind.ItemsOf(module), kind.Keyword, kind.NameOf);

    private static List<BlockDiff> AllBlocksRemoved<T>(BlockKind<T> kind, A2lModule module) =>
        AllBlocksRemoved(kind.ItemsOf(module), kind.Keyword, kind.NameOf);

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

        // P0-3（实验 3）：PROJECT 级未建模块（IF_DATA 变体等）的内容变化必须可见。
        AddIfChangedFullText(changes, "UnknownBlocks (project-level)",
            FormatUnknownBlocks(left.UnknownBlockList), FormatUnknownBlocks(right.UnknownBlockList));

        // ModCommon — 嵌套 record，逐字段对比
        CompareModCommon(changes, left.ModCommon, right.ModCommon);

        return changes;
    }

    // 全文拼接（判定用）；显示截断由 AddIfChangedFullText 在生成条目时统一做。
    private static string FormatUnknownBlocks(IReadOnlyList<A2lUnknownBlock> blocks) =>
        blocks.Count == 0 ? "[]" :
        "[" + string.Join("; ", blocks.Select(u => $"{u.BlockType}: {u.RawText}")) + "]";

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
        var meas = CompareBlockCollection(BlockTypes.Measurement, left, right, CompareMeasurement);

        var chars = CompareBlockCollection(BlockTypes.Characteristic, left, right, CompareCharacteristic);

        var axisPts = CompareBlockCollection(BlockTypes.AxisPts, left, right, CompareAxisPts);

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

        // P0-3（实验 3）：MOD_PAR 内 MEMORY_SEGMENT / 模块级未知块 / 模块级 IF_DATA
        // 三路入比——此前这三类变更全部报"零差异"。
        var segments = CompareBlockCollection(
            left.MemorySegmentList, right.MemorySegmentList,
            "MEMORY_SEGMENT", s => s.Name, CompareMemorySegment);

        var unknownBlocks = CompareBlockCollection(
            left.UnknownBlockList, right.UnknownBlockList,
            "UNKNOWN_BLOCK", u => u.BlockType, CompareUnknownBlock);

        var ifData = CompareModuleIfData(left, right);

        // P0-3（§10.3-6）：模块注释入比。
        FieldChange? commentChange = null;
        if (!string.Equals(left.Comment ?? "", right.Comment ?? "", StringComparison.Ordinal))
            commentChange = new FieldChange("Comment", Fmt(left.Comment), Fmt(right.Comment));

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
                         && segments.All(b => b.Kind == DiffKind.Unchanged)
                         && unknownBlocks.All(b => b.Kind == DiffKind.Unchanged)
                         && ifData.All(b => b.Kind == DiffKind.Unchanged)
                         && modParChange is null
                         && commentChange is null;

        var kind = allUnchanged ? DiffKind.Unchanged : DiffKind.Modified;

        return new ModuleDiff(
            left.Name, kind,
            meas, chars, axisPts, axisPtsX, compu, layouts, groups,
            axisDescr, rights, versions, modParChange,
            segments, unknownBlocks, ifData, commentChange);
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

    // P1-1：可寻址对象块直接吃 BlockKind——kind 名、名称选择器、集合选择器由注册表供给。
    private static List<BlockDiff> CompareBlockCollection<T>(
        BlockKind<T> kind, A2lModule left, A2lModule right,
        Func<T, T, List<FieldChange>> fieldComparer) =>
        CompareBlockCollection(kind.ItemsOf(left), kind.ItemsOf(right),
            kind.Keyword, kind.NameOf, fieldComparer);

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
                        // 兜底（2026-09-27 评审三轮 ②）：字段比对器漏一个属性，过去
                        // 会把真实变更一路降级成"零差异"（同一轮补了 CHARACTERISTIC
                        // 却漏了 MEASUREMENT/AXIS_PTS 就是这么露的）。现在把"簿记字段
                        // 以外确实不同、而比对器没列出的属性"逐条补进条目——漏字段最多
                        // 是名字不够好听，不再等于变更消失。
                        AppendUnlistedDifferences(changes, leftItem!, rightItem!);
                        var kind = changes.Count > 0 ? DiffKind.Modified : DiffKind.Unchanged;
                        results.Add(new BlockDiff(blockType, displayName, kind, changes));
                    }
                }
            }
        }
        return results;
    }

    // ====================================================================
    // 漏字段兜底（2026-09-27 评审三轮 ②）
    // ====================================================================

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]>
        SignificantPropsCache = new();

    /// <summary>
    /// 比对器已经用别的显示名/格式覆盖的属性（都是"同一份内容的另一种写法"），兜底
    /// 不再重复列一行。加条目的同时要说清在哪覆盖的——删掉那处显式比较时，这里必须
    /// 一起删，否则又把盲区请回来。
    /// </summary>
    private static readonly HashSet<string> CoveredByOtherName = new(StringComparer.Ordinal)
    {
        nameof(A2lGroup.AllRefMeasurements),      // CompareGroup → "RefMeasurements"
        nameof(A2lGroup.AllRefCharacteristics),   // CompareGroup → "RefCharacteristics"
        nameof(A2lRecordLayout.Entries),          // CompareRecordLayout → "Entries"（Pos/DT/IM 全列）
    };

    private static PropertyInfo[] SignificantPropsOf(Type type) =>
        SignificantPropsCache.GetOrAdd(type, t => t
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 &&
                        !ExcludeProperties.Contains(p.Name) &&
                        !CoveredByOtherName.Contains(p.Name))
            .ToArray());

    /// <summary>
    /// 字段比对器漏掉的真实差异补进条目：属性不同、且 changes 里没有任何一条报告的
    /// 新旧值对得上它，就按属性名补一条。值对得上即视为"已覆盖"——比对器给字段起的
    /// 显示名（LOWER_LIMIT / EXTENDED_LIMITS lower）与属性名不同形，按名字猜会重复列。
    /// 反射只在 record 已经判出不等时跑（变更块量级），不在全量对象上跑。
    /// </summary>
    private static void AppendUnlistedDifferences(
        List<FieldChange> changes, object left, object right)
    {
        foreach (var prop in SignificantPropsOf(left.GetType()))
        {
            var oldValue = FormatFieldValue(prop.GetValue(left));
            var newValue = FormatFieldValue(prop.GetValue(right));
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) continue;
            if (changes.Any(fc => string.Equals(fc.OldValue ?? "", oldValue, StringComparison.Ordinal) &&
                                  string.Equals(fc.NewValue ?? "", newValue, StringComparison.Ordinal)))
                continue;
            changes.Add(new FieldChange(prop.Name, Truncate(oldValue), Truncate(newValue)));
        }
    }

    private static string FormatFieldValue(object? value) => value switch
    {
        null => "",
        string s => s,
        // 集合必须逐元素展开：MatrixDim 这类 int[] 直接 ToString() 得到
        // "System.Int32[]"，两个不同数组会被当成"值相同"，兜底就瞎了。
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        System.Collections.IEnumerable list => string.Join(",", Flatten(list)),
        _ => value.ToString() ?? "",
    };

    private static IEnumerable<string> Flatten(System.Collections.IEnumerable list)
    {
        foreach (var item in list)
            yield return item switch
            {
                null => "",
                string s => s,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => item.ToString() ?? "",
            };
    }

    /// <summary>
    /// "判据用全文、显示用截断"（2026-09-27 评审三轮 ②）：拿 Truncate 之后的串当
    /// 相等判据，等于宣布 120 字符以后的变更不存在——大未知块/内嵌 IF_DATA 正是
    /// 最长的那类内容。判定必须走全文，截断只留给报告排版。
    /// </summary>
    private static void AddIfChangedFullText(
        List<FieldChange> changes, string fieldName, string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal)) return;
        changes.Add(new FieldChange(fieldName, Truncate(left), Truncate(right)));
    }

    // ====================================================================
    // 逐块类型字段对比
    // ====================================================================

    private static List<FieldChange> CompareMeasurement(A2lMeasurement left, A2lMeasurement right)
    {
        var c = new List<FieldChange>(8);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "DataType",
            left.RawDataType ?? left.DataType.ToString(),
            right.RawDataType ?? right.DataType.ToString());
        AddIfChanged(c, "CompuMethod", left.CompuMethod, right.CompuMethod);
        AddIfChanged(c, "Resolution", left.Resolution, right.Resolution);
        AddIfChanged(c, "Accuracy", left.Accuracy, right.Accuracy);
        AddIfChanged(c, "LowerLimit", left.LowerLimit, right.LowerLimit);
        AddIfChanged(c, "UpperLimit", left.UpperLimit, right.UpperLimit);
        AddIfChangedHex(c, "EcuAddress", left.EcuAddress, right.EcuAddress);
        // 2026-09-27 评审三轮 ②：MEASUREMENT 的入模属性补齐——此前只差 FORMAT 的
        // 两个文件报"零差异"（exit 0），而这正是 CHARACTERISTIC 那轮已经修过的同一类。
        AddIfChanged(c, "Format", left.Format ?? "", right.Format ?? "");
        AddIfChanged(c, "EXTENDED_LIMITS lower", FmtD(left.ExtLowerLimit), FmtD(right.ExtLowerLimit));
        AddIfChanged(c, "EXTENDED_LIMITS upper", FmtD(left.ExtUpperLimit), FmtD(right.ExtUpperLimit));
        AddIfChanged(c, "READONLY", left.IsReadOnly == true ? "Y" : "",
            right.IsReadOnly == true ? "Y" : "");
        AddIfChanged(c, "BodyTail", left.BodyTail ?? "", right.BodyTail ?? "");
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
        // P0-3（实验 4）：父块标量之外的入模字段全入比——此前内嵌轴换算改名
        // （CM_AXIS_OLD → CM_AXIS_NEW）报"零差异"。
        AddIfChanged(c, "Format", left.Format ?? "", right.Format ?? "");
        AddIfChanged(c, "EXTENDED_LIMITS lower", FmtD(left.ExtLowerLimit), FmtD(right.ExtLowerLimit));
        AddIfChanged(c, "EXTENDED_LIMITS upper", FmtD(left.ExtUpperLimit), FmtD(right.ExtUpperLimit));
        AddIfChanged(c, "CAL_ACCESS kind", left.CalAccessKind ?? "", right.CalAccessKind ?? "");
        AddIfChanged(c, "CAL_ACCESS flags",
            string.Join(",", left.CalAccessFlags), string.Join(",", right.CalAccessFlags));
        AddIfChanged(c, "MATRIX_DIM",
            left.MatrixDim is { Length: > 0 } ? string.Join(" ", left.MatrixDim) : "",
            right.MatrixDim is { Length: > 0 } ? string.Join(" ", right.MatrixDim) : "");
        var axisCount = Math.Max(left.AxisDescrs.Count, right.AxisDescrs.Count);
        for (int i = 0; i < axisCount; i++)
        {
            var l = i < left.AxisDescrs.Count ? FormatAxisDescr(left.AxisDescrs[i]) : "<missing>";
            var r = i < right.AxisDescrs.Count ? FormatAxisDescr(right.AxisDescrs[i]) : "<missing>";
            AddIfChangedFullText(c, $"AxisDescr[{i}]", l, r);
        }
        AddIfChanged(c, "BodyTail",
            string.Join(" ", left.BodyTail), string.Join(" ", right.BodyTail));
        return c;
    }

    private static string FormatAxisDescr(A2lAxisDescr a) =>
        $"{a.Attribute} {a.InputQuantity} {a.Conversion} {a.MaxNumberOfAxisPoints} " +
        $"[{a.LowerLimit}..{a.UpperLimit}] {a.Deposit} {a.AxisPtsRef} {a.Format} " +
        // 尾巴也入摘要（评审三轮 ②）：EXTENDED_LIMITS 这类未建强类型的属性就住在
        // 这里，不列出来时"改了轴限值"照样零差异。截断由条目生成侧统一做。
        $@"{string.Join(" ", a.BodyTail)}";

    private static string FmtD(double? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? "";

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
        // 2026-09-27 评审三轮 ②：MaxDiff 这轮刚建模（P1-5），diff 侧没跟上就等于
        // "改了 MAX_DIFF 仍然零差异"；FORMAT/EXTENDED_LIMITS/尾巴同罪。
        AddIfChanged(c, "MaxDiff", left.MaxDiff ?? "", right.MaxDiff ?? "");
        AddIfChanged(c, "Format", left.Format ?? "", right.Format ?? "");
        AddIfChanged(c, "EXTENDED_LIMITS lower", FmtD(left.ExtLowerLimit), FmtD(right.ExtLowerLimit));
        AddIfChanged(c, "EXTENDED_LIMITS upper", FmtD(left.ExtUpperLimit), FmtD(right.ExtUpperLimit));
        AddIfChanged(c, "BodyTail", left.BodyTail ?? "", right.BodyTail ?? "");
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
        // S1-T20: CoeffA..F 六条槽位对比换成 Conversion 多态对比（record 结构相等，
        // TabVerbConversion 已覆写逐点相等）；字段名同步更新为 "Conversion"。
        AddIfChanged(c, "Conversion", left.Conversion.ToString(), right.Conversion.ToString());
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
    // P0-3：MEMORY_SEGMENT / 未知块 / 模块级 IF_DATA 的字段对比
    // ====================================================================

    private static List<FieldChange> CompareMemorySegment(A2lMemorySegment left, A2lMemorySegment right)
    {
        var c = new List<FieldChange>(8);
        AddIfChanged(c, "Name", left.Name, right.Name);
        AddIfChanged(c, "LongIdentifier", left.LongIdentifier, right.LongIdentifier);
        AddIfChanged(c, "MemoryType", left.MemoryType, right.MemoryType);
        AddIfChanged(c, "BankType", left.BankType, right.BankType);
        AddIfChanged(c, "Distribution", left.Distribution, right.Distribution);
        AddIfChangedHex(c, "Address", left.Address, right.Address);
        AddIfChangedHex(c, "Size", left.Size, right.Size);
        AddIfChanged(c, "TailFlags",
            string.Join(" ", left.TailFlags), string.Join(" ", right.TailFlags));
        // 内嵌 IF_DATA：XCP 结构化份比原文（整块文本即语义，无编辑入口）。
        AddIfChangedFullText(c, "IfDataXcp",
            left.IfDataXcp?.SourceText ?? "", right.IfDataXcp?.SourceText ?? "");
        // 非 XCP 内嵌块兜底：逐块文本。
        var lIf = left.IfDataBlocks ?? Array.Empty<A2lUnknownBlock>();
        var rIf = right.IfDataBlocks ?? Array.Empty<A2lUnknownBlock>();
        AddIfChangedFullText(c, "IfDataBlocks",
            string.Join("\n", lIf.Select(b => b.RawText)),
            string.Join("\n", rIf.Select(b => b.RawText)));
        return c;
    }

    private static List<FieldChange> CompareUnknownBlock(A2lUnknownBlock left, A2lUnknownBlock right) =>
        string.Equals(left.RawText, right.RawText, StringComparison.Ordinal)
            ? new List<FieldChange>()
            : new List<FieldChange>
            {
                new("RawText", Truncate(left.RawText), Truncate(right.RawText)),
            };

    /// <summary>模块级 IF_DATA（XCP 结构化份）。两侧都无 → 空列表（不制造 Unchanged 噪音）。</summary>
    private static List<BlockDiff> CompareModuleIfData(A2lModule left, A2lModule right)
    {
        const string type = "IF_DATA";
        const string name = "XCP";
        var lText = left.IfDataXcp?.SourceText ?? "";
        var rText = right.IfDataXcp?.SourceText ?? "";
        if (lText.Length == 0 && rText.Length == 0) return new List<BlockDiff>();
        if (lText.Length == 0)
            return new List<BlockDiff>
            {
                new(type, name, DiffKind.Added, Array.Empty<FieldChange>()),
            };
        if (rText.Length == 0)
            return new List<BlockDiff>
            {
                new(type, name, DiffKind.Removed, Array.Empty<FieldChange>()),
            };
        if (string.Equals(lText, rText, StringComparison.Ordinal))
            return new List<BlockDiff>
            {
                new(type, name, DiffKind.Unchanged, Array.Empty<FieldChange>()),
            };
        return new List<BlockDiff>
        {
            new(type, name, DiffKind.Modified,
                new FieldChange[] { new("IF_DATA text", Truncate(lText), Truncate(rText)) }),
        };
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
        AllBlocksAdded(BlockTypes.Measurement, m),
        AllBlocksAdded(BlockTypes.Characteristic, m),
        AllBlocksAdded(BlockTypes.AxisPts, m),
        AllBlocksAdded(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
        AllBlocksAdded(m.CompuMethods, "COMPU_METHOD", x => x.Name),
        AllBlocksAdded(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
        AllBlocksAdded(m.Groups, "GROUP", x => x.Name),
        AllBlocksAdded(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
        AllBlocksAdded(m.UserRights, "USER_RIGHTS", x => x.UserId),
        AllBlocksAdded(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
        m.ModPar is null ? null : new FieldChange("ModPar", null, Truncate(m.ModPar)),
        AllBlocksAdded(m.MemorySegmentList, "MEMORY_SEGMENT", s => s.Name),
        AllBlocksAdded(m.UnknownBlockList, "UNKNOWN_BLOCK", u => u.BlockType),
        IfDataDiff(m, DiffKind.Added));

    /// <summary>将模块做成 Removed 状态。</summary>
    private static ModuleDiff BuildModuleRemoved(A2lModule m) => new(
        m.Name, DiffKind.Removed,
        AllBlocksRemoved(BlockTypes.Measurement, m),
        AllBlocksRemoved(BlockTypes.Characteristic, m),
        AllBlocksRemoved(BlockTypes.AxisPts, m),
        AllBlocksRemoved(m.AxisPtsX, "AXIS_PTS_X", x => x.Name),
        AllBlocksRemoved(m.CompuMethods, "COMPU_METHOD", x => x.Name),
        AllBlocksRemoved(m.RecordLayouts, "RECORD_LAYOUT", x => x.Name),
        AllBlocksRemoved(m.Groups, "GROUP", x => x.Name),
        AllBlocksRemoved(m.AxisDescr, "AXIS_DESCR", ad => ad.Attribute),
        AllBlocksRemoved(m.UserRights, "USER_RIGHTS", x => x.UserId),
        AllBlocksRemoved(m.VersionInfo, "VERSION", v => $"{v.Vendor}:{v.VersionNo}"),
        m.ModPar is null ? null : new FieldChange("ModPar", Truncate(m.ModPar), null),
        AllBlocksRemoved(m.MemorySegmentList, "MEMORY_SEGMENT", s => s.Name),
        AllBlocksRemoved(m.UnknownBlockList, "UNKNOWN_BLOCK", u => u.BlockType),
        IfDataDiff(m, DiffKind.Removed));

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

