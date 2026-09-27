namespace A2lEditor.Core.Diff;

/// <summary>
/// 模块级别的 diff 结果。
/// 2026-09-27 评审 P0-3：补 MEMORY_SEGMENT / 模块级未知块（UNKNOWN_BLOCK）/ 模块级
/// IF_DATA 三路 + MODULE Comment——此前这些位置的变更全部报"零差异"（实验 3），
/// 或 diff/merge 双双失明（模块注释）。
/// </summary>
public sealed record ModuleDiff(
    string ModuleName,
    DiffKind Kind,
    IReadOnlyList<BlockDiff> MeasurementDiffs,
    IReadOnlyList<BlockDiff> CharacteristicDiffs,
    IReadOnlyList<BlockDiff> AxisPtsDiffs,
    IReadOnlyList<BlockDiff> AxisPtsXDiffs,
    IReadOnlyList<BlockDiff> CompuMethodDiffs,
    IReadOnlyList<BlockDiff> RecordLayoutDiffs,
    IReadOnlyList<BlockDiff> GroupDiffs,
    IReadOnlyList<BlockDiff> AxisDescrDiffs,
    IReadOnlyList<BlockDiff> UserRightsDiffs,
    IReadOnlyList<BlockDiff> VersionInfoDiffs,
    FieldChange? ModParChange,
    IReadOnlyList<BlockDiff>? MemorySegmentDiffs = null,
    IReadOnlyList<BlockDiff>? UnknownBlockDiffs = null,
    IReadOnlyList<BlockDiff>? IfDataDiffs = null,
    FieldChange? CommentChange = null)
{
    /// <summary>MOD_PAR 容器内 MEMORY_SEGMENT 列表的 diff（恒非空）。</summary>
    public IReadOnlyList<BlockDiff> MemorySegmentDiffList =>
        MemorySegmentDiffs ?? Array.Empty<BlockDiff>();

    /// <summary>模块级未建模块的 diff（按 BlockType 配对，恒非空）。</summary>
    public IReadOnlyList<BlockDiff> UnknownBlockDiffList =>
        UnknownBlockDiffs ?? Array.Empty<BlockDiff>();

    /// <summary>模块级 IF_DATA（XCP 结构化份）的 diff（恒非空）。</summary>
    public IReadOnlyList<BlockDiff> IfDataDiffList =>
        IfDataDiffs ?? Array.Empty<BlockDiff>();
}
