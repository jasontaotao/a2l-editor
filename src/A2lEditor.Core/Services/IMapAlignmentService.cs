using A2lEditor.Core.Model;
using A2lEditor.Core.Addressing;

namespace A2lEditor.Core.Services;

public sealed record MapApplyOptions(
    bool DryRun,
    bool Backup,
    string? OutputPath);

/// <summary>一条已应用的地址更新（S1-T25-fix3）：外科手术补丁 MapTextPatcher 的输入——
/// 行号取自解析期 SourceLines（原文件 1-based 闭区间），调用方必须在同一原文上打补丁。
/// 2026-09-27 评审 P1-5：OldAddress 入档（逐条清单"旧地址 → 新地址"用）。</summary>
public sealed record MapAddressUpdate(
    string ObjectName,
    ulong NewAddress,
    LineRange SourceLines,
    ulong? OldAddress = null);

public sealed record MapApplyResult(
    int UpdatedCount,
    int SkippedCount,
    IReadOnlyList<string> SkippedReasons,
    A2lDocument? NewDocument,
    IReadOnlyList<MapAddressUpdate>? AppliedUpdates = null);

public interface IMapAlignmentService
{
    IReadOnlyList<MapSymbol> LoadMapSymbols(string mapPath);
    MapCoverageReport ValidateCoverage(IReadOnlyList<MapSymbol> symbols, A2lDocument doc);
    MapApplyResult ApplyAddresses(A2lDocument doc, IReadOnlyList<MapSymbol> symbols, MapApplyOptions options);
}
