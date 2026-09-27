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

        // 2. 模块合并（2026-09-27 评审实验 5：重名模块按出现序配对——diff 侧
        // v0.21 B6 已修，merge 侧跟上，不再 ToDictionary 撞键崩溃）
        var modifiedByName = GroupAllByKey(modified.Modules, m => m.Name);
        var consumedModified = new HashSet<A2lModule>(ReferenceComparer.Instance);
        var mergedModules = new List<A2lModule>();
        var baselineOccurrences = new Dictionary<string, int>(StringComparer.Ordinal);

        // 优先处理 baseline 中的模块（保留顺序）
        foreach (var baseMod in baseline.Modules)
        {
            int occurrence = baselineOccurrences.TryGetValue(baseMod.Name, out var o) ? o : 0;
            baselineOccurrences[baseMod.Name] = occurrence + 1;
            var displayName = DisplayKey(baseMod.Name, occurrence);

            IReadOnlyList<A2lModule> candidates = modifiedByName.TryGetValue(baseMod.Name, out var list)
                ? list
                : Array.Empty<A2lModule>();

            if (occurrence >= candidates.Count)
            {
                // Removed — 保留 baseline 版本（two-way 不删除）
                mergedModules.Add(baseMod);
                skipped++;
                messages.Add($"  [SKIP] Module {displayName}: kept baseline (removed in modified)");
                continue;
            }

            var modMod = candidates[occurrence];
            consumedModified.Add(modMod);
            var modDiff = diff.ModuleDiffs.FirstOrDefault(d => d.ModuleName == displayName);
            var mergedMod = MergeModule(baseMod, modMod, modDiff, messages, ref applied, ref skipped, acceptedChanges);
            mergedModules.Add(mergedMod);
        }

        // 追加 only-in-modified 的模块（Added；含重名多出的出现序）
        foreach (var modMod in modified.Modules)
        {
            if (!consumedModified.Contains(modMod))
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
        // 2026-09-27 评审（§10.3-1）：PROJECT 级未建模块不再被丢弃——compared-wins，
        // 与文档级字段同口径。
        with
        {
            SourceEncoding = baseline.SourceEncoding,
            SourceHasBom = baseline.SourceHasBom,
            UnknownBlocks = modified.UnknownBlocks ?? baseline.UnknownBlocks,
        };

        return new A2lMergeResult(mergedDoc, applied, skipped, messages);
    }

    /// <summary>重名安全分组——同名块保留出现顺序（P0-3 模块配对用）。</summary>
    private static Dictionary<string, List<T>> GroupAllByKey<T>(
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

    /// <summary>第 i 次（i≥1）出现的展示名："{key}#{i}"——与 A2lDiffService.DisplayKey 同口径。</summary>
    private static string DisplayKey(string key, int occurrence) =>
        occurrence == 0 ? key : $"{key}#{occurrence}";

    /// <summary>netstandard2.0 无 ReferenceEqualityComparer——按引用判等的本地实现。</summary>
    private sealed class ReferenceComparer : IEqualityComparer<A2lModule>
    {
        internal static readonly ReferenceComparer Instance = new();
        public bool Equals(A2lModule? x, A2lModule? y) => ReferenceEquals(x, y);
        public int GetHashCode(A2lModule obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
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

        // 勾选键的模块前缀必须与 MergeConflictDialog 一致——对话框用的是 diff 侧
        // DisplayKey（重名模块为 "Dup#1"），拿 baseline.Name 拼键在重名模块上
        // 永远对不上，用户勾了的改动会被当成没勾（2026-09-27 评审三轮 ①）。
        var moduleKey = modDiff.ModuleName;

        var mergedMeas = MergeBlocks(
            baseline.Measurements, modified.Measurements,
            modDiff.MeasurementDiffs, m => m.Name, BlockTypes.Measurement.Keyword, moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedChars = MergeBlocks(
            baseline.Characteristics, modified.Characteristics,
            modDiff.CharacteristicDiffs, c => c.Name, BlockTypes.Characteristic.Keyword, moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedAxisPts = MergeBlocks(
            baseline.AxisPts, modified.AxisPts,
            modDiff.AxisPtsDiffs, a => a.Name, BlockTypes.AxisPts.Keyword, moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedAxisPtsX = MergeBlocks(
            baseline.AxisPtsX, modified.AxisPtsX,
            modDiff.AxisPtsXDiffs, a => a.Name, "AXIS_PTS_X", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedCompu = MergeBlocks(
            baseline.CompuMethods, modified.CompuMethods,
            modDiff.CompuMethodDiffs, c => c.Name, "COMPU_METHOD", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedLayouts = MergeBlocks(
            baseline.RecordLayouts, modified.RecordLayouts,
            modDiff.RecordLayoutDiffs, r => r.Name, "RECORD_LAYOUT", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedGroups = MergeBlocks(
            baseline.Groups, modified.Groups,
            modDiff.GroupDiffs, g => g.Name, "GROUP", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        // AXIS_DESCR — 按 Attribute 匹配
        var mergedAxisDescr = MergeBlocks(
            baseline.AxisDescr, modified.AxisDescr,
            modDiff.AxisDescrDiffs, ad => ad.Attribute, "AXIS_DESCR", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedRights = MergeBlocks(
            baseline.UserRights, modified.UserRights,
            modDiff.UserRightsDiffs, u => u.UserId, "USER_RIGHTS", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedVersions = MergeBlocks(
            baseline.VersionInfo, modified.VersionInfo,
            modDiff.VersionInfoDiffs, v => $"{v.Vendor}:{v.VersionNo}", "VERSION", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        // P0-3：MEMORY_SEGMENT / 模块级未知块 / 模块级 IF_DATA / 模块注释——
        // diff 补了这四路，merge 必须跟上，否则 diff 报了 Modified 合并却丢弃。
        var mergedSegments = MergeBlocks(
            baseline.MemorySegmentList, modified.MemorySegmentList,
            modDiff.MemorySegmentDiffList, s => s.Name, "MEMORY_SEGMENT", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedUnknown = MergeBlocks(
            baseline.UnknownBlockList, modified.UnknownBlockList,
            modDiff.UnknownBlockDiffList, u => u.BlockType, "UNKNOWN_BLOCK", moduleKey, messages, ref applied, ref skipped, acceptedChanges);

        var mergedIfData = MergeModuleIfData(baseline, modified, modDiff, acceptedChanges);

        var mergedComment = modDiff.CommentChange is not null
            && (acceptedChanges is null || acceptedChanges.Contains($"{moduleKey}:COMMENT"))
                ? modified.Comment
                : baseline.Comment;

        // MOD_PAR — compared wins（v0.21 B7: 亦受 acceptedChanges 门控，
        // 对话框以 "{module}:MOD_PAR" 键列出该项）
        string? mergedModPar = modDiff.ModParChange is not null
            && (acceptedChanges is null || acceptedChanges.Contains($"{moduleKey}:MOD_PAR"))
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
            MemorySegments = mergedSegments,
            UnknownBlocks = mergedUnknown,
            IfDataXcp = mergedIfData,
            Comment = mergedComment,
        };

        return mergedModule;
    }

    /// <summary>模块级 IF_DATA（XCP 结构化份）：Modified 且 modified 有值 → compared wins；
    /// Added → 采纳；Removed → 保留 baseline（two-way 不删除）。</summary>
    private static A2lEditor.Core.IfData.XcpIfData? MergeModuleIfData(
        A2lModule baseline, A2lModule modified, ModuleDiff modDiff, HashSet<string>? acceptedChanges)
    {
        var merged = baseline.IfDataXcp;
        var moduleKey = modDiff.ModuleName;   // 勾选键前缀与对话框同为 DisplayKey
        foreach (var d in modDiff.IfDataDiffList)
        {
            if (d.Kind == DiffKind.Modified && modified.IfDataXcp is not null
                && (acceptedChanges is null || acceptedChanges.Contains($"{moduleKey}:IF_DATA:XCP")))
                merged = modified.IfDataXcp;
            else if (d.Kind == DiffKind.Added && modified.IfDataXcp is not null)
                merged = modified.IfDataXcp;
        }
        return merged;
    }

    // ====================================================================
    // 泛型块级合并
    // ====================================================================

    /// <summary>
    /// 块级合并。键 = DisplayKey(名字, 出现序)，与 <see cref="Diff.A2lDiffService"/> 的
    /// 配对口径逐字一致（2026-09-27 评审三轮 ①）。
    ///
    /// 旧实现按"原始名"查 diff、按"首现"取 modified 对象，于是重名块（同一模块里两个
    /// MEASUREMENT V、两个同型未知块）第 2..n 次出现的条目（"V#1"）在这里永远查不到：
    /// baseline 的每个同名项都去撞第 1 条 diff，改动被静默丢掉（exit 0、Applied 不含它），
    /// 而 GUI 勾选框给出的键是 "{module}:{type}:V#1"，与这里的 "V" 对不上——用户勾了
    /// 也不生效。模块级上一轮已按出现序配对，块级跟上。
    /// </summary>
    private static List<T> MergeBlocks<T>(
        IReadOnlyList<T> baseline, IReadOnlyList<T> modified,
        IReadOnlyList<BlockDiff> diffs,
        Func<T, string> keySelector, string blockType, string moduleName,
        List<string> messages, ref int applied, ref int skipped,
        HashSet<string>? acceptedChanges = null)
    {
        // diff 侧的 BlockName 已是 DisplayKey 形态且组内唯一，直接建表不会再撞键。
        var diffByKey = diffs.ToDictionary(d => d.BlockName, StringComparer.Ordinal);
        var modifiedGroups = GroupAllByKey(modified, keySelector);
        var baselineGroups = GroupAllByKey(baseline, keySelector);
        var accepted = acceptedChanges; // capture for closure
        var result = new List<T>(baseline.Count + diffs.Count(d => d.Kind == DiffKind.Added));

        // 先处理 baseline 顺序（Unchanged/Modified/Removed 保持原位置）
        var baselineOccurrence = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in baseline)
        {
            var name = keySelector(item);
            var occ = TakeOccurrence(baselineOccurrence, name);
            var displayKey = DisplayKey(name, occ);

            // i↔i 配对（与 A2lDiffService 一致）：baseline 的第 occ 个 ↔ modified 的第 occ 个。
            if (!modifiedGroups.TryGetValue(name, out var sameName) || occ >= sameName.Count)
            {
                result.Add(item);   // 对面没有同序对象 → 保留 baseline
                continue;
            }

            if (diffByKey.TryGetValue(displayKey, out var diff) &&
                diff.Kind == DiffKind.Modified &&
                (accepted is null || accepted.Contains($"{moduleName}:{blockType}:{displayKey}")))
            {
                result.Add(sameName[occ]);
                applied++;
                messages.Add($"  [UPD] {blockType} {displayKey}: applied from modified");
            }
            else
            {
                result.Add(item);  // Unchanged 或 Removed → 保留 baseline
            }
        }

        // 追加 only-in-modified 的 block（Added：baseline 侧没有的那个出现序）
        var addedOccurrence = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in modified)
        {
            var name = keySelector(item);
            var occ = TakeOccurrence(addedOccurrence, name);
            var baselineCount = baselineGroups.TryGetValue(name, out var bl) ? bl.Count : 0;
            if (occ < baselineCount) continue;  // 已在上面按出现序配过对

            var displayKey = DisplayKey(name, occ);
            if (accepted is null || accepted.Contains($"{moduleName}:{blockType}:{displayKey}"))
            {
                result.Add(item);
                applied++;
                messages.Add($"  [ADD] {blockType} {displayKey}: added from modified");
            }
        }

        return result;
    }

    /// <summary>取该键的第几次出现（0-based），并把计数器推下一格。</summary>
    private static int TakeOccurrence(Dictionary<string, int> counters, string key)
    {
        int index = counters.TryGetValue(key, out var n) ? n : 0;
        counters[key] = index + 1;
        return index;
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
        // P0-3（§10.3-1）：PROJECT 级未知块不再是"ours 静默胜出"——theirs 的改动产生冲突记录。
        var unknownBlocks = Pick("Document", "UNKNOWN_BLOCK", "PROJECT",
            ancestor.UnknownBlocks, ours.UnknownBlocks, theirs.UnknownBlocks, conflicts);

        // 2. 模块集合（分歧模块再逐块集合合并）
        // 重名模块按出现序逐个配对（2026-09-27 评审三轮 ①）：GroupFirst 每个名字只认
        // 第一个，第二个同名模块在三路输出里直接消失（two-way 上一轮已按出现序修，
        // 三路是同一道口子）。
        var mergedModules = new List<A2lModule>();
        var ancMods = GroupAllByKey(ancestor.Modules, m => m.Name);
        var oursMods = GroupAllByKey(ours.Modules, m => m.Name);
        var theirsMods = GroupAllByKey(theirs.Modules, m => m.Name);

        foreach (var name in OrderedKeys(ancMods, oursMods, theirsMods))
        {
            for (int i = 0; i < OccurrencesOf(ancMods, oursMods, theirsMods, name); i++)
            {
                var a = At(ancMods, name, i);
                var o = At(oursMods, name, i);
                var t = At(theirsMods, name, i);
                var moduleKey = DisplayKey(name, i);

                if (a is not null && o is not null && t is not null)
                {
                    // 注意：A2lModule 含集合属性，record 相等性只比集合引用，不可靠——
                    // 因此模块一律深合并（逐块集合三路合并），冲突只在块级/MOD_PAR 记录。
                    mergedModules.Add(MergeModuleThreeWay($"Module:{moduleKey}", a, o, t, conflicts));
                }
                else if (a is not null && o is null && t is not null)
                {
                    if (!DeepEquals(t, a))
                        conflicts.Add(new ThreeWayConflict("Document", "MODULE", moduleKey,
                            "removed in ours but modified in theirs (ours wins: removed)"));
                }
                else if (a is not null && o is not null && t is null)
                {
                    if (!DeepEquals(o, a))
                        conflicts.Add(new ThreeWayConflict("Document", "MODULE", moduleKey,
                            "modified in ours but removed in theirs (ours wins: kept)"));
                    mergedModules.Add(o);
                }
                else if (o is not null && t is not null)
                {
                    // 双侧新增同名模块：内容不同 → 冲突并整模块取 ours（与块级 ours-wins 同规则）
                    if (!DeepEquals(o, t))
                        conflicts.Add(new ThreeWayConflict("Document", "MODULE", moduleKey,
                            "added on both sides with different content (ours wins)"));
                    mergedModules.Add(o);
                }
                else if (o is not null) mergedModules.Add(o);
                else if (t is not null) mergedModules.Add(t);
            }
        }

        var mergedDoc = new A2lDocument(
            version, projectName, projectComment, headerComment, modCommon, mergedModules,
            "", 0, HasSemanticEdits: true, UnknownBlocks: unknownBlocks)
        // P0（§10.3-3）：三路产物以 ours 为落盘基准（CLI 默认写 <ours>_merged.a2l），
        // 编码/BOM 必须继承 ours——此前为 null，UTF-16/带 BOM 源经 threeway 落盘即被降级 UTF-8。
        with { SourceEncoding = ours.SourceEncoding, SourceHasBom = ours.SourceHasBom };

        return new A2lThreeWayMergeResult(mergedDoc, conflicts);
    }

    private A2lModule MergeModuleThreeWay(string scope, A2lModule ancestor, A2lModule ours, A2lModule theirs,
        List<ThreeWayConflict> conflicts)
    {
        var modPar = Pick(scope, "MOD_PAR", "MOD_PAR", ancestor.ModPar, ours.ModPar, theirs.ModPar, conflicts);
        // P0-3：模块注释与 MEMORY_SEGMENT/未知块/IF_DATA 三路补齐（ours-wins 口径不变）。
        var comment = Pick(scope, "MODULE", "Comment", ancestor.Comment, ours.Comment, theirs.Comment, conflicts);
        var ifData = Pick(scope, "IF_DATA", "XCP", ancestor.IfDataXcp, ours.IfDataXcp, theirs.IfDataXcp, conflicts);

        var (meas, c1) = MergeThreeWayCollection(scope, BlockTypes.Measurement.Keyword, ancestor.Measurements, ours.Measurements, theirs.Measurements, m => m.Name);
        var (chars, c2) = MergeThreeWayCollection(scope, BlockTypes.Characteristic.Keyword, ancestor.Characteristics, ours.Characteristics, theirs.Characteristics, c => c.Name);
        var (ap, c3) = MergeThreeWayCollection(scope, BlockTypes.AxisPts.Keyword, ancestor.AxisPts, ours.AxisPts, theirs.AxisPts, a => a.Name);
        var (apx, c4) = MergeThreeWayCollection(scope, "AXIS_PTS_X", ancestor.AxisPtsX, ours.AxisPtsX, theirs.AxisPtsX, a => a.Name);
        var (cm, c5) = MergeThreeWayCollection(scope, "COMPU_METHOD", ancestor.CompuMethods, ours.CompuMethods, theirs.CompuMethods, c => c.Name);
        var (rl, c6) = MergeThreeWayCollection(scope, "RECORD_LAYOUT", ancestor.RecordLayouts, ours.RecordLayouts, theirs.RecordLayouts, r => r.Name);
        var (gr, c7) = MergeThreeWayCollection(scope, "GROUP", ancestor.Groups, ours.Groups, theirs.Groups, g => g.Name);
        var (ad, c8) = MergeThreeWayCollection(scope, "AXIS_DESCR", ancestor.AxisDescr, ours.AxisDescr, theirs.AxisDescr, a => a.Attribute);
        var (ur, c9) = MergeThreeWayCollection(scope, "USER_RIGHTS", ancestor.UserRights, ours.UserRights, theirs.UserRights, u => u.UserId);
        var (vi, c10) = MergeThreeWayCollection(scope, "VERSION", ancestor.VersionInfo, ours.VersionInfo, theirs.VersionInfo, v => v.VersionNo ?? "");
        var (segs, c11) = MergeThreeWayCollection(scope, "MEMORY_SEGMENT", ancestor.MemorySegmentList, ours.MemorySegmentList, theirs.MemorySegmentList, s => s.Name);
        var (ubs, c12) = MergeThreeWayCollection(scope, "UNKNOWN_BLOCK", ancestor.UnknownBlockList, ours.UnknownBlockList, theirs.UnknownBlockList, u => u.BlockType);

        conflicts.AddRange(c1); conflicts.AddRange(c2); conflicts.AddRange(c3); conflicts.AddRange(c4);
        conflicts.AddRange(c5); conflicts.AddRange(c6); conflicts.AddRange(c7); conflicts.AddRange(c8);
        conflicts.AddRange(c9); conflicts.AddRange(c10); conflicts.AddRange(c11); conflicts.AddRange(c12);

        // 以 ours 为基底（冲突时 ours 胜出），集合与 MOD_PAR 按三路结果覆盖
        return ours with
        {
            ModPar = modPar,
            Comment = comment,
            IfDataXcp = ifData,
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
            MemorySegments = segs,
            UnknownBlocks = ubs,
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

        var ancByKey = GroupAllByKey(ancestor, keySelector);
        var oursByKey = GroupAllByKey(ours, keySelector);
        var theirsByKey = GroupAllByKey(theirs, keySelector);

        foreach (var k in OrderedKeys(ancByKey, oursByKey, theirsByKey))
        {
            // 同名多块按出现序逐对三路（评审三轮 ①）：只认首现会把第 2..n 个同名块
            // 从合并产物里整个抹掉。冲突名与 diff/merge 的 DisplayKey 同口径。
            for (int i = 0; i < OccurrencesOf(ancByKey, oursByKey, theirsByKey, k); i++)
            {
                var a = At(ancByKey, k, i);
                var o = At(oursByKey, k, i);
                var t = At(theirsByKey, k, i);
                var blockKey = DisplayKey(k, i);

                if (a is not null && o is not null && t is not null)
                {
                    if (DeepEquals(o, a) && !DeepEquals(t, a)) merged.Add(t);
                    else if (DeepEquals(t, a) && !DeepEquals(o, a)) merged.Add(o);
                    else if (DeepEquals(o, t)) merged.Add(o);
                    else
                    {
                        conflicts.Add(new ThreeWayConflict(scope, blockType, blockKey,
                            "modified in both sides with different content (ours wins)"));
                        merged.Add(o);
                    }
                }
                else if (a is not null && o is null && t is not null)
                {
                    // ours 删除：t 未动 → 删除生效；t 改过 → 冲突，仍按 ours 状态（删除）
                    if (!DeepEquals(t, a))
                        conflicts.Add(new ThreeWayConflict(scope, blockType, blockKey,
                            "removed in ours but modified in theirs (ours wins: removed)"));
                }
                else if (a is not null && o is not null && t is null)
                {
                    // theirs 删除：o 未动 → 删除生效；o 改过 → 冲突，保留 ours 版本
                    if (!DeepEquals(o, a))
                    {
                        conflicts.Add(new ThreeWayConflict(scope, blockType, blockKey,
                            "modified in ours but removed in theirs (ours wins: kept)"));
                        merged.Add(o);
                    }
                }
                else if (a is null && o is not null && t is not null)
                {
                    // 双侧新增
                    if (!DeepEquals(o, t))
                        conflicts.Add(new ThreeWayConflict(scope, blockType, blockKey,
                            "added on both sides with different content (ours wins)"));
                    merged.Add(o);
                }
                else if (o is not null) merged.Add(o);   // ours 新增
                else if (t is not null) merged.Add(t);   // theirs 新增
                // 仅祖先有（双侧删除）→ 不进结果
            }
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

    /// <summary>某键在三方里最多出现几次（出现序配对的上界）。</summary>
    private static int OccurrencesOf<T>(
        Dictionary<string, List<T>> ancestor, Dictionary<string, List<T>> ours,
        Dictionary<string, List<T>> theirs, string key)
    {
        int Count(Dictionary<string, List<T>> groups) =>
            groups.TryGetValue(key, out var list) ? list.Count : 0;
        return Math.Max(Count(ancestor), Math.Max(Count(ours), Count(theirs)));
    }

    /// <summary>取该键第 index 次出现的对象；该侧没有则 default（调用侧按 null 判存在）。</summary>
    private static T At<T>(Dictionary<string, List<T>> groups, string key, int index) =>
        groups.TryGetValue(key, out var list) && index < list.Count ? list[index] : default!;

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
