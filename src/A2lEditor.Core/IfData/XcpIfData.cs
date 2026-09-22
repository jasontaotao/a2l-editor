using A2lEditor.Core.Model;

namespace A2lEditor.Core.IfData;

/// <summary>一份 /begin IF_DATA XCP 的解析结果。Scope 决定允许哪些子块（spec §4.2）。</summary>
public sealed record XcpIfData(
    XcpIfDataScope Scope,
    XcpProtocolLayer? ProtocolLayer,
    XcpDaq? Daq,
    XcpPag? Pag,
    XcpPgm? Pgm,
    IReadOnlyList<XcpOnCan> OnCan,
    IReadOnlyList<XcpSegment> Segments,
    // 本轮不建强类型、只保真的子块（DAQ_EVENT 等，spec §4.2）。
    IReadOnlyList<A2lUnknownBlock> Unmodelled,
    IReadOnlyList<XcpMissingField> Missing,
    string SourceText);          // 整块原文：未编辑时按 §8.3 原样 emit

public enum XcpIfDataScope { ModuleLevel, MemorySegmentLevel }

// ---------------------------------------------------------------------------
// 十个块 record 的 Task 13 占位形状：SourceText + Missing 两个成员（brief 钉死）。
// Task 14–18 逐块填字段——每个任务只碰自己那几个 record，公开面名单（Task 7）
// 同步加名；所有 record 都住在本文件（Modify 路径指这里，别再拆文件）。
// Missing 每个块都要带（spec §4.8：读不下去要能指到行）。
// ---------------------------------------------------------------------------

/// <summary>PROTOCOL_LAYER（a2l 747-777）。Task 14 填 12 位置项 + OPTIONAL_CMD/COMMUNICATION_MODE。</summary>
public sealed record XcpProtocolLayer(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>DAQ（a2l 778-807）。Task 15 填 10 位置项 + DAQ_LIST/EVENT 子块。</summary>
public sealed record XcpDaq(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>DAQ 内嵌 DAQ_LIST（a2l 789-796）。Task 15 填。</summary>
public sealed record XcpDaqList(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>DAQ 内嵌 EVENT（a2l 797-806）。Task 15 填 8 个全位置项。</summary>
public sealed record XcpEvent(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>PAG（a2l 808-810）。Task 16 填。</summary>
public sealed record XcpPag(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>PGM（a2l 811-824）。Task 16 填 + SECTOR 子块。</summary>
public sealed record XcpPgm(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>PGM 内嵌 SECTOR（a2l 815-823）。Task 16 填 7 个全位置项。</summary>
public sealed record XcpSector(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>XCP_ON_CAN（a2l 825-835）。Task 17 填。</summary>
public sealed record XcpOnCan(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>SEGMENT（a2l 845-849，真机在 MEMORY_SEGMENT 内嵌 IF_DATA 里）。Task 18 填。</summary>
public sealed record XcpSegment(string SourceText, IReadOnlyList<XcpMissingField> Missing);

/// <summary>SEGMENT 内嵌 ADDRESS_MAPPING（a2l 851-854）。Task 18 填。</summary>
public sealed record XcpAddressMapping(string SourceText, IReadOnlyList<XcpMissingField> Missing);
