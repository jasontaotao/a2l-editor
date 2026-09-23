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
        var a2lNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in doc.Modules)
            foreach (var meas in m.Measurements)
                a2lNames.Add(meas.Name);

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
            var newMeasurements = new List<A2lMeasurement>(module.Measurements.Count);
            foreach (var meas in module.Measurements)
            {
                if (symbolByName.TryGetValue(meas.Name, out var sym))
                {
                    // S1-T11: 编辑必须走显式入口——WithEditedAddress 自动清掉
                    // SourceText（否则语义 emit 被原文短路挡住），BodyTail 原样保留。
                    newMeasurements.Add(meas.WithEditedAddress(sym.Address));
                    appliedUpdates.Add(new MapAddressUpdate(meas.Name, sym.Address, meas.SourceLines));
                    updated++;
                }
                else
                {
                    skipped.Add($"MEASUREMENT {meas.Name} not in MAP");
                    newMeasurements.Add(meas);
                }
            }
            newModules.Add(module with { Measurements = newMeasurements });
        }

        var newDoc = options.DryRun
            ? null
            // v0.21 C1: 显式不变量——HasSemanticEdits=true 让 Writer 走语义 emit；
            // RawText 保留原始文本（v0.20 时代 MAP2 修复用的 RawText="" 销毁式
            // 做法废除，改由 Writer 检查 HasSemanticEdits）。
            : doc with { Modules = newModules, HasSemanticEdits = true };

        return new MapApplyResult(updated, skipped.Count, skipped, newDoc, appliedUpdates);
    }
}
