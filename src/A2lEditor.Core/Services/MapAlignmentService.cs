using A2lEditor.Core.Model;
using A2lEditor.Core.Addressing;

namespace A2lEditor.Core.Services;

public sealed class MapAlignmentService : IMapAlignmentService
{
    private readonly IMapSymbolTableAdapter _adapter;

    public MapAlignmentService(IMapSymbolTableAdapter adapter)
    {
        _adapter = adapter;
    }

    public IReadOnlyList<MapSymbol> LoadMapSymbols(string mapPath) =>
        _adapter.LoadSymbols(mapPath);

    public MapCoverageReport ValidateCoverage(IReadOnlyList<MapSymbol> symbols, A2lDocument doc)
    {
        // 2026-09-27 评审 P1-5（§5.2-4）：覆盖率口径扩到 MEASUREMENT/CHARACTERISTIC/
        // AXIS_PTS 三类——此前只数 MEASUREMENT，真机 1,377 个 CHARACTERISTIC 既不
        // 参与统计也永不被回填。P1-1：三类从 BlockTypes 注册表枚举。
        var a2lNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in doc.Modules)
            foreach (var kind in BlockTypes.All)
                foreach (var name in kind.NamesIn(module))
                    a2lNames.Add(name);

        var mapNames = new HashSet<string>(symbols.Select(s => s.Name), StringComparer.Ordinal);
        int matched = symbols.Count(s => a2lNames.Contains(s.Name));
        int missing = symbols.Count(s => !a2lNames.Contains(s.Name));
        var extra = a2lNames.Where(n => !mapNames.Contains(n)).ToList();

        return new MapCoverageReport(symbols.Count, matched, missing, extra);
    }

    public MapApplyResult ApplyAddresses(A2lDocument doc, IReadOnlyList<MapSymbol> symbols, MapApplyOptions options)
    {
        var symbolByName = symbols.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var skipped = new List<string>();
        var appliedUpdates = new List<MapAddressUpdate>();
        var newModules = new List<A2lModule>(doc.Modules.Count);
        int updated = 0;

        foreach (var module in doc.Modules)
        {
            // P1-5：三类对象统一走"显式编辑入口 + SourceText 清除 + 逐条更新档案"。
            var measurements = ApplyKind(BlockTypes.Measurement, module, symbolByName, appliedUpdates, skipped, ref updated);
            var characteristics = ApplyKind(BlockTypes.Characteristic, module, symbolByName, appliedUpdates, skipped, ref updated);
            var axisPts = ApplyKind(BlockTypes.AxisPts, module, symbolByName, appliedUpdates, skipped, ref updated);

            newModules.Add(module with
            {
                Measurements = measurements,
                Characteristics = characteristics,
                AxisPts = axisPts,
            });
        }

        var newDoc = options.DryRun
            ? null
            // v0.21 C1: 显式不变量——HasSemanticEdits=true 让 Writer 走语义 emit；
            // RawText 保留原始文本（v0.20 时代 MAP2 修复用的 RawText="" 销毁式
            // 做法废除，改由 Writer 检查 HasSemanticEdits）。
            // 2026-09-27 评审 P0-2：0 更新不置位——否则一次空跑也会触发全文件
            // 重排/转码（实验 1 的 GUI 版本）。
            : doc with { Modules = newModules, HasSemanticEdits = updated > 0 };

        return new MapApplyResult(updated, skipped.Count, skipped, newDoc, appliedUpdates);
    }

    /// <summary>
    /// 按 kind 回填一个模块内的一类对象。命中走 <see cref="BlockKind{T}.WithAddress"/>
    /// 显式编辑入口（自动清 SourceText，否则语义 emit 被原文短路挡住），未命中原样
    /// 保留并记 skip 档案。
    /// </summary>
    private static IReadOnlyList<T> ApplyKind<T>(
        BlockKind<T> kind, A2lModule module,
        Dictionary<string, MapSymbol> symbolByName,
        List<MapAddressUpdate> appliedUpdates, List<string> skipped, ref int updated)
    {
        var items = kind.ItemsOf(module);
        var result = new List<T>(items.Count);
        foreach (var item in items)
        {
            var name = kind.NameOf(item);
            if (symbolByName.TryGetValue(name, out var sym))
            {
                result.Add(kind.WithAddress(item, sym.Address));
                appliedUpdates.Add(new MapAddressUpdate(name, sym.Address, kind.SourceLinesOf(item), kind.AddressOf(item)));
                updated++;
            }
            else
            {
                skipped.Add($"{kind.Keyword} {name} not in MAP");
                result.Add(item);
            }
        }
        return result;
    }
}
