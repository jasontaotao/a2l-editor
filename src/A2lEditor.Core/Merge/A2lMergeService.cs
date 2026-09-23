using System;
using System.Collections.Generic;
using System.Linq;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Merge;

/// <summary>
/// 两路 A2L merge 引擎。compared-wins 策略。
/// </summary>
public sealed class A2lMergeService : IA2lMergeService
{
    private readonly IA2lDiffService _diffService;

    public A2lMergeService(IA2lDiffService diffService)
    {
        _diffService = diffService ?? throw new ArgumentNullException(nameof(diffService));
    }

    public A2lMergeResult Merge(
        A2lDocument baseline,
        A2lDocument modified,
        string? baselinePath = null,
        string? modifiedPath = null,
        HashSet<string>? acceptedChanges = null)
    {
        if (baseline is null)
            throw new ArgumentNullException(nameof(baseline));
        if (modified is null)
            throw new ArgumentNullException(nameof(modified));

        var diff = _diffService.DiffDocuments(baseline, modified, baselinePath, modifiedPath);

        var messages = new List<string>();
        int applied = 0, skipped = 0;

        // 1. 文档级字段合并（compared wins）
        var mergedVersion = modified.Version;
        var mergedProjectName = modified.ProjectName;
        var mergedProjectComment = modified.ProjectComment;
        var mergedHeaderComment = modified.HeaderComment;
        var mergedModCommon = modified.ModCommon ?? baseline.ModCommon;

        // 2. 模块合并
        var baselineMods = baseline.Modules.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var modifiedMods = modified.Modules.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var mergedModules = new List<A2lModule>();

        // 优先处理 baseline 中的模块（保留顺序）
        foreach (var baseMod in baseline.Modules)
        {
            if (!modifiedMods.TryGetValue(baseMod.Name, out var modMod))
            {
                // Removed — 保留 baseline 版本（two-way 不删除）
                mergedModules.Add(baseMod);
                skipped++;
                messages.Add($"  [SKIP] Module {baseMod.Name}: kept baseline (removed in modified)");
                continue;
            }

            var modDiff = diff.ModuleDiffs.FirstOrDefault(d => d.ModuleName == baseMod.Name);
            var mergedMod = MergeModule(baseMod, modMod, modDiff, messages, ref applied, ref skipped, acceptedChanges);
            mergedModules.Add(mergedMod);
        }

        // 追加 only-in-modified 的模块（Added）
        foreach (var modMod in modified.Modules)
        {
            if (!baselineMods.ContainsKey(modMod.Name))
            {
                mergedModules.Add(modMod);
                applied++;
                messages.Add($"  [ADD] Module {modMod.Name}: added from modified");
            }
        }

        // 3. 构造 merged document
        var mergedDoc = new A2lDocument(
            mergedVersion, mergedProjectName, mergedProjectComment,
            mergedHeaderComment, mergedModCommon, mergedModules,
            "", 0, HasSemanticEdits: true)  // v0.21 C1: merge 产物必走 semantic emit
        // S1-fix5a: 产物以 baseline 为落盘基准（MergeApplyCommand 默认写 *_merged.a2l 替换 baseline），
        // 编码/BOM 形态必须继承 baseline，否则 merge 落盘把 UTF-16/BOM 源转成 UTF-8 无 BOM。
        with { SourceEncoding = baseline.SourceEncoding, SourceHasBom = baseline.SourceHasBom };

        return new A2lMergeResult(mergedDoc, applied, skipped, messages);
    }

    // ====================================================================
    // 模块级合并
    // ====================================================================

    private static A2lModule MergeModule(
        A2lModule baseline, A2lModule modified,
        ModuleDiff? modDiff,
        List<string> messages, ref int applied, ref int skipped,
        HashSet<string>? acceptedChanges = null)
    {
        if (modDiff is null)
            return baseline;  // 无 diff → 完整保留

        var mergedMeas = MergeBlocks(
            baseline.Measurements, modified.Measurements,
            modDiff.MeasurementDiffs, m => m.Name, "MEASUREMENT", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedChars = MergeBlocks(
            baseline.Characteristics, modified.Characteristics,
            modDiff.CharacteristicDiffs, c => c.Name, "CHARACTERISTIC", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedAxisPts = MergeBlocks(
            baseline.AxisPts, modified.AxisPts,
            modDiff.AxisPtsDiffs, a => a.Name, "AXIS_PTS", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedAxisPtsX = MergeBlocks(
            baseline.AxisPtsX, modified.AxisPtsX,
            modDiff.AxisPtsXDiffs, a => a.Name, "AXIS_PTS_X", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedCompu = MergeBlocks(
            baseline.CompuMethods, modified.CompuMethods,
            modDiff.CompuMethodDiffs, c => c.Name, "COMPU_METHOD", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedLayouts = MergeBlocks(
            baseline.RecordLayouts, modified.RecordLayouts,
            modDiff.RecordLayoutDiffs, r => r.Name, "RECORD_LAYOUT", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedGroups = MergeBlocks(
            baseline.Groups, modified.Groups,
            modDiff.GroupDiffs, g => g.Name, "GROUP", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        // AXIS_DESCR — 按 Attribute 匹配
        var mergedAxisDescr = MergeBlocks(
            baseline.AxisDescr, modified.AxisDescr,
            modDiff.AxisDescrDiffs, ad => ad.Attribute, "AXIS_DESCR", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedRights = MergeBlocks(
            baseline.UserRights, modified.UserRights,
            modDiff.UserRightsDiffs, u => u.UserId, "USER_RIGHTS", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        var mergedVersions = MergeBlocks(
            baseline.VersionInfo, modified.VersionInfo,
            modDiff.VersionInfoDiffs, v => $"{v.Vendor}:{v.VersionNo}", "VERSION", baseline.Name, messages, ref applied, ref skipped, acceptedChanges);

        // MOD_PAR — compared wins（v0.21 B7: 亦受 acceptedChanges 门控，
        // 对话框以 "{module}:MOD_PAR" 键列出该项）
        string? mergedModPar = modDiff.ModParChange is not null
            && (acceptedChanges is null || acceptedChanges.Contains($"{baseline.Name}:MOD_PAR"))
                ? modified.ModPar
                : baseline.ModPar;

        // 如果完全无变化，返回原始 baseline（避免不必要的副本和集合引用差异）
        if (applied == 0 && skipped == 0)
            return baseline;

        var mergedModule = baseline with
        {
            Measurements = mergedMeas,
            Characteristics = mergedChars,
            AxisPts = mergedAxisPts,
            AxisPtsX = mergedAxisPtsX,
            CompuMethods = mergedCompu,
            RecordLayouts = mergedLayouts,
            Groups = mergedGroups,
            AxisDescr = mergedAxisDescr,
            UserRights = mergedRights,
            VersionInfo = mergedVersions,
            ModPar = mergedModPar,
        };

        return mergedModule;
    }

    // ====================================================================
    // 泛型块级合并
    // ====================================================================

    private static List<T> MergeBlocks<T>(
        IReadOnlyList<T> baseline, IReadOnlyList<T> modified,
        IReadOnlyList<BlockDiff> diffs,
        Func<T, string> keySelector, string blockType, string moduleName,
        List<string> messages, ref int applied, ref int skipped,
        HashSet<string>? acceptedChanges = null)
    {
        var diffByName = diffs.ToDictionary(d => d.BlockName, StringComparer.Ordinal);
        // v0.21 B6 连带：重名不崩 —— 首现匹配。
        var modifiedByKey = GroupFirstByKey(modified, keySelector);
        var baselineByKey = GroupFirstByKey(baseline, keySelector);
        var accepted = acceptedChanges; // capture for closure
        var result = new List<T>(baseline.Count + diffs.Count(d => d.Kind == DiffKind.Added));

        // 先处理 baseline 顺序（Unchanged/Modified/Removed 保持原位置）
        foreach (var item in baseline)
        {
            var name = keySelector(item);
            if (diffByName.TryGetValue(name, out var diff) && diff.Kind == DiffKind.Modified
                && modifiedByKey.TryGetValue(name, out var m)
                && (accepted is null || accepted.Contains($"{moduleName}:{blockType}:{name}")))
            {
                result.Add(m);
                applied++;
                messages.Add($"  [UPD] {blockType} {name}: applied from modified");
            }
            else
            {
                result.Add(item);  // Unchanged 或 Removed → 保留 baseline
            }
        }

        // 追加 only-in-modified 的 block（Added）
        foreach (var item in modified)
        {
            var name = keySelector(item);
            if (!baselineByKey.ContainsKey(name)
                && (accepted is null || accepted.Contains($"{moduleName}:{blockType}:{name}")))
            {
                result.Add(item);
                applied++;
                messages.Add($"  [ADD] {blockType} {name}: added from modified");
            }
        }

        return result;
    }

    private static Dictionary<string, T> GroupFirstByKey<T>(
        IReadOnlyList<T> items, Func<T, string> keySelector)
    {
        var dict = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var key = keySelector(item);
            if (!dict.ContainsKey(key)) dict[key] = item;
        }
        return dict;
    }

    /// <summary>按索引合并（AXIS_DESCR）。</summary>
    private static List<T> MergeBlocksByIndex<T>(
        IReadOnlyList<T> baseline, IReadOnlyList<T> modified,
        IReadOnlyList<BlockDiff> diffs, string blockType,
        List<string> messages, ref int applied, ref int skipped)
    {
        var result = new List<T>(diffs.Count);
        int idx = 0;

        foreach (var diff in diffs)
        {
            switch (diff.Kind)
            {
                case DiffKind.Unchanged:
                case DiffKind.Removed:
                    if (idx < baseline.Count)
                        result.Add(baseline[idx]);
                    break;
                case DiffKind.Modified:
                case DiffKind.Added:
                    if (idx < modified.Count)
                    {
                        result.Add(modified[idx]);
                        applied++;
                        messages.Add($"  [UPD] {blockType} #{idx} ({diff.BlockName}): applied from modified");
                    }
                    break;
            }
            idx++;
        }

        return result;
    }

    // ====================================================================
    //  三路合并（v0.21 C2-5）
    // ====================================================================

    /// <summary>
    /// 三路合并（v0.21 C2-5）：共同祖先 + ours/theirs，块级粒度（record 值相等性判定改动）。
    /// 语义：单侧改动采纳；双侧同改幂等；双侧异改 → 记录冲突并 ours 胜出。
    /// 限制：同一块内"ours 改字段 A / theirs 改字段 B"视为冲突（不做字段级细粒度合并）。
    /// </summary>
    public A2lThreeWayMergeResult MergeThreeWay(A2lDocument ancestor, A2lDocument ours, A2lDocument theirs)
    {
        if (ancestor is null) throw new ArgumentNullException(nameof(ancestor));
        if (ours is null) throw new ArgumentNullException(nameof(ours));
        if (theirs is null) throw new ArgumentNullException(nameof(theirs));

        var conflicts = new List<ThreeWayConflict>();

        // 1. 文档级字段
        var version = Pick("Document", "PROJECT", "Version", ancestor.Version, ours.Version, theirs.Version, conflicts);
        var projectName = Pick("Document", "PROJECT", "ProjectName", ancestor.ProjectName, ours.ProjectName, theirs.ProjectName, conflicts);
        var projectComment = Pick("Document", "PROJECT", "ProjectComment", ancestor.ProjectComment, ours.ProjectComment, theirs.ProjectComment, conflicts);
        var headerComment = Pick("Document", "PROJECT", "HeaderComment", ancestor.HeaderComment, ours.HeaderComment, theirs.HeaderComment, conflicts);
        var modCommon = Pick("Document", "PROJECT", "MOD_COMMON", ancestor.ModCommon, ours.ModCommon, theirs.ModCommon, conflicts);

        // 2. 模块集合（分歧模块再逐块集合合并）
        var mergedModules = new List<A2lModule>();
        var ancMods = GroupFirst(ancestor.Modules, m => m.Name);
        var oursMods = GroupFirst(ours.Modules, m => m.Name);
        var theirsMods = GroupFirst(theirs.Modules, m => m.Name);

        foreach (var name in OrderedKeys(ancMods, oursMods, theirsMods))
        {
            ancMods.TryGetValue(name, out var a);
            oursMods.TryGetValue(name, out var o);
            theirsMods.TryGetValue(name, out var t);

            if (a is not null && o is not null && t is not null)
            {
                // 注意：A2lModule 含集合属性，record 相等性只比集合引用，不可靠——
                // 因此模块一律深合并（逐块集合三路合并），冲突只在块级/MOD_PAR 记录。
                mergedModules.Add(MergeModuleThreeWay($"Module:{name}", a, o, t, conflicts));
            }
            else if (a is not null && o is null && t is not null)
            {
                if (!DeepEquals(t, a))
                    conflicts.Add(new ThreeWayConflict("Document", "MODULE", name,
                        "removed in ours but modified in theirs (ours wins: removed)"));
            }
            else if (a is not null && o is not null && t is null)
            {
                if (!DeepEquals(o, a))
                    conflicts.Add(new ThreeWayConflict("Document", "MODULE", name,
                        "modified in ours but removed in theirs (ours wins: kept)"));
                mergedModules.Add(o);
            }
            else if (o is not null && t is not null)
            {
                // 双侧新增同名模块：内容不同 → 冲突并整模块取 ours（与块级 ours-wins 同规则）
                if (!DeepEquals(o, t))
                    conflicts.Add(new ThreeWayConflict("Document", "MODULE", name,
                        "added on both sides with different content (ours wins)"));
                mergedModules.Add(o);
            }
            else if (o is not null) mergedModules.Add(o);
            else if (t is not null) mergedModules.Add(t);
        }

        var mergedDoc = new A2lDocument(
            version, projectName, projectComment, headerComment, modCommon, mergedModules,
            "", 0, HasSemanticEdits: true, UnknownBlocks: ours.UnknownBlocks);

        return new A2lThreeWayMergeResult(mergedDoc, conflicts);
    }

    private A2lModule MergeModuleThreeWay(string scope, A2lModule ancestor, A2lModule ours, A2lModule theirs,
        List<ThreeWayConflict> conflicts)
    {
        var modPar = Pick(scope, "MOD_PAR", "MOD_PAR", ancestor.ModPar, ours.ModPar, theirs.ModPar, conflicts);

        var (meas, c1) = MergeThreeWayCollection(scope, "MEASUREMENT", ancestor.Measurements, ours.Measurements, theirs.Measurements, m => m.Name);
        var (chars, c2) = MergeThreeWayCollection(scope, "CHARACTERISTIC", ancestor.Characteristics, ours.Characteristics, theirs.Characteristics, c => c.Name);
        var (ap, c3) = MergeThreeWayCollection(scope, "AXIS_PTS", ancestor.AxisPts, ours.AxisPts, theirs.AxisPts, a => a.Name);
        var (apx, c4) = MergeThreeWayCollection(scope, "AXIS_PTS_X", ancestor.AxisPtsX, ours.AxisPtsX, theirs.AxisPtsX, a => a.Name);
        var (cm, c5) = MergeThreeWayCollection(scope, "COMPU_METHOD", ancestor.CompuMethods, ours.CompuMethods, theirs.CompuMethods, c => c.Name);
        var (rl, c6) = MergeThreeWayCollection(scope, "RECORD_LAYOUT", ancestor.RecordLayouts, ours.RecordLayouts, theirs.RecordLayouts, r => r.Name);
        var (gr, c7) = MergeThreeWayCollection(scope, "GROUP", ancestor.Groups, ours.Groups, theirs.Groups, g => g.Name);
        var (ad, c8) = MergeThreeWayCollection(scope, "AXIS_DESCR", ancestor.AxisDescr, ours.AxisDescr, theirs.AxisDescr, a => a.Attribute);
        var (ur, c9) = MergeThreeWayCollection(scope, "USER_RIGHTS", ancestor.UserRights, ours.UserRights, theirs.UserRights, u => u.UserId);
        var (vi, c10) = MergeThreeWayCollection(scope, "VERSION", ancestor.VersionInfo, ours.VersionInfo, theirs.VersionInfo, v => v.VersionNo ?? "");

        conflicts.AddRange(c1); conflicts.AddRange(c2); conflicts.AddRange(c3); conflicts.AddRange(c4);
        conflicts.AddRange(c5); conflicts.AddRange(c6); conflicts.AddRange(c7); conflicts.AddRange(c8);
        conflicts.AddRange(c9); conflicts.AddRange(c10);

        // 以 ours 为基底（冲突时 ours 胜出），集合与 MOD_PAR 按三路结果覆盖
        return ours with
        {
            ModPar = modPar,
            Measurements = meas,
            Characteristics = chars,
            AxisPts = ap,
            AxisPtsX = apx,
            CompuMethods = cm,
            RecordLayouts = rl,
            Groups = gr,
            AxisDescr = ad,
            UserRights = ur,
            VersionInfo = vi,
        };
    }

    private static (List<T> merged, List<ThreeWayConflict> conflicts) MergeThreeWayCollection<T>(
        string scope, string blockType,
        IReadOnlyList<T> ancestor, IReadOnlyList<T> ours, IReadOnlyList<T> theirs,
        Func<T, string> keySelector)
        where T : notnull
    {
        var conflicts = new List<ThreeWayConflict>();
        var merged = new List<T>();

        var ancByKey = GroupFirst(ancestor, keySelector);
        var oursByKey = GroupFirst(ours, keySelector);
        var theirsByKey = GroupFirst(theirs, keySelector);

        foreach (var k in OrderedKeys(ancByKey, oursByKey, theirsByKey))
        {
            ancByKey.TryGetValue(k, out var a);
            oursByKey.TryGetValue(k, out var o);
            theirsByKey.TryGetValue(k, out var t);

            if (a is not null && o is not null && t is not null)
            {
                if (DeepEquals(o, a) && !DeepEquals(t, a)) merged.Add(t);
                else if (DeepEquals(t, a) && !DeepEquals(o, a)) merged.Add(o);
                else if (DeepEquals(o, t)) merged.Add(o);
                else
                {
                    conflicts.Add(new ThreeWayConflict(scope, blockType, k,
                        "modified in both sides with different content (ours wins)"));
                    merged.Add(o);
                }
            }
            else if (a is not null && o is null && t is not null)
            {
                // ours 删除：t 未动 → 删除生效；t 改过 → 冲突，仍按 ours 状态（删除）
                if (!DeepEquals(t, a))
                    conflicts.Add(new ThreeWayConflict(scope, blockType, k,
                        "removed in ours but modified in theirs (ours wins: removed)"));
            }
            else if (a is not null && o is not null && t is null)
            {
                // theirs 删除：o 未动 → 删除生效；o 改过 → 冲突，保留 ours 版本
                if (!DeepEquals(o, a))
                {
                    conflicts.Add(new ThreeWayConflict(scope, blockType, k,
                        "modified in ours but removed in theirs (ours wins: kept)"));
                    merged.Add(o);
                }
            }
            else if (a is null && o is not null && t is not null)
            {
                // 双侧新增
                if (!DeepEquals(o, t))
                    conflicts.Add(new ThreeWayConflict(scope, blockType, k,
                        "added on both sides with different content (ours wins)"));
                merged.Add(o);
            }
            else if (o is not null) merged.Add(o);   // ours 新增
            else if (t is not null) merged.Add(t);   // theirs 新增
            // 仅祖先有（双侧删除）→ 不进结果
        }

        return (merged, conflicts);
    }

    /// <summary>值级三选一：单侧改动采纳；双侧同改幂等；双侧异改 → 冲突 + ours。</summary>
    private static T Pick<T>(string scope, string blockType, string blockName,
        T ancestor, T ours, T theirs, List<ThreeWayConflict> conflicts)
    {
        var oursEq = DeepEquals(ours, ancestor);
        var theirsEq = DeepEquals(theirs, ancestor);

        if (oursEq && !theirsEq) return theirs;
        if (theirsEq && !oursEq) return ours;
        if (DeepEquals(ours, theirs)) return ours;

        conflicts.Add(new ThreeWayConflict(scope, blockType, blockName,
            "modified in both sides with different content (ours wins)"));
        return ours;
    }

    /// <summary>
    /// 结构相等比较：record 默认 Equals 对 IReadOnlyList 集合成员只比引用，
    /// 独立解析出的同名块（RECORD_LAYOUT.Entries / GROUP 的 RefMeasurements/AllRefMeasurements、
    /// S1-T9 新增的 SubGroups/RefGroups 等）会被误判为"已改动"。
    /// 集合成员逐元素递归比较；record 逐属性递归比较；基元/字符串走默认相等性。
    /// </summary>
    private static bool DeepEquals(object? x, object? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        var t = x.GetType();
        if (t != y.GetType()) return false;
        if (t.IsPrimitive || t.IsEnum || x is string) return x.Equals(y);

        if (t.IsArray)
        {
            var arrX = (Array)x;
            var arrY = (Array)y;
            if (arrX.Length != arrY.Length) return false;
            for (var n = 0; n < arrX.Length; n++)
                if (!DeepEquals(arrX.GetValue(n), arrY.GetValue(n)))
                    return false;
            return true;
        }

        foreach (var i in t.GetInterfaces())
        {
            if (!i.IsGenericType || i.GetGenericTypeDefinition() != typeof(IReadOnlyList<>))
                continue;
            // Count 声明在基接口 IReadOnlyCollection<> 上；Item(index) 声明在 IReadOnlyList<> 上
            var elemType = i.GetGenericArguments()[0];
            var countProp = typeof(IReadOnlyCollection<>)
                .MakeGenericType(elemType).GetProperty("Count")!;
            var itemProp = i.GetProperty("Item")!;
            var count = (int)countProp.GetValue(x)!;
            if (count != (int)countProp.GetValue(y)!) return false;
            for (var n = 0; n < count; n++)
                if (!DeepEquals(itemProp.GetValue(x, new object[] { n }),
                                itemProp.GetValue(y, new object[] { n })))
                    return false;
            return true;
        }

        var props = t.GetProperties();
        if (props.Length == 0) return x.Equals(y);
        foreach (var p in props)
            if (!DeepEquals(p.GetValue(x), p.GetValue(y)))
                return false;
        return true;
    }

    private static Dictionary<string, T> GroupFirst<T>(
        IReadOnlyList<T> items, Func<T, string> keySelector)
        where T : notnull
    {
        var dict = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var key = keySelector(item);
            if (!dict.ContainsKey(key)) dict[key] = item;
        }
        return dict;
    }

    private static IEnumerable<string> OrderedKeys<T>(
        Dictionary<string, T> anc, Dictionary<string, T> ours, Dictionary<string, T> theirs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dict in new[] { anc, ours, theirs })
            foreach (var k in dict.Keys)
                if (seen.Add(k))
                    yield return k;
    }
}
