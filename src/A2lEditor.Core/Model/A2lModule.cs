using System;

namespace A2lEditor.Core.Model;

public sealed record A2lModule(
    string Name,
    string Comment,
    IReadOnlyList<A2lMeasurement> Measurements,
    IReadOnlyList<A2lCharacteristic> Characteristics,
    IReadOnlyList<A2lAxisPts> AxisPts,
    IReadOnlyList<A2lCompuMethod> CompuMethods,
    IReadOnlyList<A2lRecordLayout> RecordLayouts,
    IReadOnlyList<A2lGroup> Groups,
    string? ModPar,
    IReadOnlyList<A2lAxisDescr> AxisDescr,
    IReadOnlyList<A2lUserRights> UserRights,
    IReadOnlyList<A2lVersionInfo> VersionInfo,
    IReadOnlyList<A2lAxisPtsX> AxisPtsX,
    LineRange SourceLines,
    IReadOnlyList<A2lUnknownBlock>? UnknownBlocks = null,
    IReadOnlyList<A2lMemorySegment>? MemorySegments = null,
    string? SourceText = null,
    // S1-T12 裁定（T11 ledger）：reserved——解析器从不填充（MODULE 是容器，未建模
    // 尾巴由子对象各自的 BodyTail 承担）；保留给序列化往返与未来用途。
    string? BodyTail = null,
    // S1-T13: 模块级 IF_DATA XCP（brief 尾参）。MEMORY_SEGMENT 内嵌份仍走
    // A2lMemorySegment.IfData 原样保真，挂载进强类型是后续任务的事。
    A2lEditor.Core.IfData.XcpIfData? IfDataXcp = null)
{
    /// <summary>解析器未建模、按源文逐字保留的块（v0.21 B1）。恒非空。</summary>
    public IReadOnlyList<A2lUnknownBlock> UnknownBlockList =>
        UnknownBlocks ?? Array.Empty<A2lUnknownBlock>();

    /// <summary>MOD_PAR 容器内的 MEMORY_SEGMENT 列表（S1-T5）。恒非空。</summary>
    public IReadOnlyList<A2lMemorySegment> MemorySegmentList =>
        MemorySegments ?? Array.Empty<A2lMemorySegment>();
}
