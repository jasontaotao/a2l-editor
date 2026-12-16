using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;

namespace A2lEditor.App.Diff;

/// <summary>
/// DiffReportDialog 的纯逻辑部分（2026-09-27 评审 P1-4 §8）：
/// 把 <see cref="A2lDiffReport"/> 展开成可过滤/可跳转的条目行，并在源文档上
/// 反查每条变更的块首行号（双击跳转的数据源）。不依赖 WPF，单测直接盖。
/// </summary>
public static class DiffEntryBuilder
{
    /// <summary>一行 diff 结果。BaselineLine/ComparedLine 为 1-based 行号，0 = 该侧不存在此块。</summary>
    public sealed record DiffEntryRow(
        string Module, string BlockType, string BlockName, string Kind,
        int BaselineLine, int ComparedLine)
    {
        /// <summary>跳转倾向侧：Added 去 compared，Removed 去 baseline，其余 baseline 优先。</summary>
        public (string? Path, int Line) PreferJump(string? baselinePath, string? comparedPath)
        {
            if (Kind == "Added" && ComparedLine > 0) return (comparedPath, ComparedLine);
            if (Kind == "Removed" && BaselineLine > 0) return (baselinePath, BaselineLine);
            if (BaselineLine > 0) return (baselinePath, BaselineLine);
            if (ComparedLine > 0) return (comparedPath, ComparedLine);
            return (null, 0);
        }

        /// <summary>界面显示用的中文变更类型（Kind 保持英文内部码，供 PreferJump/过滤逻辑使用）。</summary>
        public string KindDisplay => Kind switch
        {
            "Added" => "新增",
            "Removed" => "删除",
            "Modified" => "修改",
            _ => Kind,
        };

        public bool Matches(string? filter) =>
            string.IsNullOrWhiteSpace(filter)
            || Module.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || BlockType.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || BlockName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || Kind.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || KindDisplay.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把报告展开成条目行（只收 Added/Removed/Modified；Unchanged 不入列）。</summary>
    public static IReadOnlyList<DiffEntryRow> Build(A2lDiffReport report, A2lDocument baseline, A2lDocument compared)
    {
        var rows = new List<DiffEntryRow>();
        foreach (var mod in report.ModuleDiffs)
        {
            AddRange(rows, mod, mod.MeasurementDiffs, baseline, compared);
            AddRange(rows, mod, mod.CharacteristicDiffs, baseline, compared);
            AddRange(rows, mod, mod.AxisPtsDiffs, baseline, compared);
            AddRange(rows, mod, mod.AxisPtsXDiffs, baseline, compared);
            AddRange(rows, mod, mod.CompuMethodDiffs, baseline, compared);
            AddRange(rows, mod, mod.RecordLayoutDiffs, baseline, compared);
            AddRange(rows, mod, mod.GroupDiffs, baseline, compared);
            AddRange(rows, mod, mod.AxisDescrDiffs, baseline, compared);
            AddRange(rows, mod, mod.UserRightsDiffs, baseline, compared);
            AddRange(rows, mod, mod.VersionInfoDiffs, baseline, compared);
            AddRange(rows, mod, mod.MemorySegmentDiffList, baseline, compared);
            AddRange(rows, mod, mod.UnknownBlockDiffList, baseline, compared);
            AddRange(rows, mod, mod.IfDataDiffList, baseline, compared);
        }
        return rows;
    }

    private static void AddRange(
        List<DiffEntryRow> rows, ModuleDiff mod, IReadOnlyList<BlockDiff> blocks,
        A2lDocument baseline, A2lDocument compared)
    {
        foreach (var block in blocks)
        {
            if (block.Kind == DiffKind.Unchanged) continue;
            rows.Add(new DiffEntryRow(
                mod.ModuleName, block.BlockType, block.BlockName, block.Kind.ToString(),
                ResolveLine(baseline, mod.ModuleName, block.BlockType, block.BlockName),
                ResolveLine(compared, mod.ModuleName, block.BlockType, block.BlockName)));
        }
    }

    /// <summary>块名 → 源文档行号（模块内按 BlockType 找集合再按名找对象）。
    /// 找不到对象（如 Added 块在 baseline 侧）回退模块首行，再不行 0。
    ///
    /// 2026-09-27 评审三轮 ①：diff 侧对重名条目给的是 DisplayKey 形态的名字
    /// （"V#1" = V 的第 2 次出现，模块同理 "Dup#1"）。这里必须拆开后按出现序取数，
    /// 否则精确等值永远匹配不上，重名块的双击跳转会退回模块首行（看着像"跳错了行"）。</summary>
    public static int ResolveLine(A2lDocument doc, string moduleName, string blockType, string blockName)
    {
        var (moduleKey, moduleOccurrence) = SplitDisplayKey(modName: moduleName);
        var module = NthMatch(doc.Modules, m => m.Name, moduleKey, moduleOccurrence);
        if (module is null) return 0;

        var (blockKey, blockOccurrence) = SplitDisplayKey(modName: blockName);
        int? line = blockType switch
        {
            "MEASUREMENT" => FindIn(module.Measurements, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "CHARACTERISTIC" => FindIn(module.Characteristics, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "AXIS_PTS" => FindIn(module.AxisPts, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "AXIS_PTS_X" => FindIn(module.AxisPtsX, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "COMPU_METHOD" => FindIn(module.CompuMethods, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "RECORD_LAYOUT" => FindIn(module.RecordLayouts, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "GROUP" => FindIn(module.Groups, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "AXIS_DESCR" => FindIn(module.AxisDescr, x => x.Attribute, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "USER_RIGHTS" => FindIn(module.UserRights, x => x.UserId, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "VERSION" => FindIn(module.VersionInfo, x => $"{x.Vendor}:{x.VersionNo}",
                x => x.SourceLines.Start, blockKey, blockOccurrence),
            "MEMORY_SEGMENT" => FindIn(module.MemorySegmentList, x => x.Name, x => x.SourceLines.Start, blockKey, blockOccurrence),
            "UNKNOWN_BLOCK" => FindIn(module.UnknownBlockList, x => x.BlockType, x => x.SourceLines.Start, blockKey, blockOccurrence),
            // IF_DATA/XCP 没有可按名反查的对象——回退模块首行。
            _ => null,
        };
        return line ?? module.SourceLines.Start;
    }

    /// <summary>拆 DisplayKey：'V' → ('V',0)；'V#2' → ('V',2)。A2L 标识符字母表里
    /// 没有 '#'，所以后缀形不成歧义；解不出十进制后缀就当普通名字。</summary>
    private static (string Key, int Occurrence) SplitDisplayKey(string modName)
    {
        int hash = modName.LastIndexOf('#');
        if (hash <= 0 || hash == modName.Length - 1) return (modName, 0);
        return int.TryParse(modName[(hash + 1)..], out var occurrence)
            ? (modName[..hash], occurrence)
            : (modName, 0);
    }

    private static T? NthMatch<T>(IReadOnlyList<T> items, Func<T, string> keyOf,
        string key, int occurrence) where T : class
    {
        int seen = 0;
        foreach (var item in items)
        {
            if (!string.Equals(keyOf(item), key, StringComparison.Ordinal)) continue;
            if (seen == occurrence) return item;
            seen++;
        }
        return default;
    }

    private static int? FindIn<T>(
        IReadOnlyList<T> items, Func<T, string> nameOf, Func<T, int> lineOf,
        string key, int occurrence)
    {
        int seen = 0;
        foreach (var item in items)
        {
            if (!string.Equals(nameOf(item), key, StringComparison.Ordinal)) continue;
            if (seen == occurrence) return lineOf(item);
            seen++;
        }
        return null;
    }
}
