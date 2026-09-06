using A2lEditor.Core.Model;

namespace A2lEditor.Core.Merge;

/// <summary>
/// 三路合并冲突记录（v0.21 C2-5）。冲突时合并结果一律 ours 胜出，
/// 本记录仅用于向调用方（CLI/GUI）展示分歧点。
/// </summary>
public sealed record ThreeWayConflict(
    string Scope,        // "Document" 或 "Module:<name>"
    string BlockType,    // "PROJECT" / "MEASUREMENT" / "MOD_PAR" / "MODULE" / ...
    string BlockName,    // 块名或字段名（文档级）
    string Reason);      // 人读的分歧描述

public sealed record A2lThreeWayMergeResult(
    A2lDocument MergedDocument,
    IReadOnlyList<ThreeWayConflict> Conflicts)
{
    public bool HasConflicts => Conflicts.Count > 0;
}
