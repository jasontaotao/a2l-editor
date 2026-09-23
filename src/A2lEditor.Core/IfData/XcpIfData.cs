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

/// <summary>协议层字节序（A2ML BYTE_ORDER 枚举；与 MOD_COMMON 的 A2lByteOrder 是两套，不共用）。</summary>
public enum XcpByteOrder { MsbLast, MsbFirst }

/// <summary>地址粒度（A2ML ADDRESS_GRANULARITY 枚举；值 1/2/4，只存语义不存数值）。</summary>
public enum XcpAddressGranularity { Byte, Word, DWord }

/// <summary>
/// PROTOCOL_LAYER（a2l 747-777）。12 位置项 + OPTIONAL_CMD ×n + COMMUNICATION_MODE_SUPPORTED
/// （spec §4.3）。MAX_CTO/MAX_DTO 为 null = 没读到（§4.8，不猜默认值）；本机没有 MASTER
/// 子块时 BlockModeSupportedByMaster=false 且 MaxBlockSize/MinStPin=null（spec §4.4.1）。
/// ByteOrderLine 是 BYTE_ORDER 值 token 的真机行号：§4.7-a 的冲突提醒要求把两处行号都报给人。
/// </summary>
public sealed record XcpProtocolLayer(
    string SourceVersion, uint XcpVersion,
    uint T1Ms, uint T2Ms, uint T3Ms, uint T4Ms, uint T5Ms, uint T6Ms, uint T7Ms,
    uint? MaxCto, uint? MaxDto,
    XcpByteOrder ByteOrder, XcpAddressGranularity AddressGranularity,
    IReadOnlyList<string> OptionalCommands,
    bool BlockModeSupportedBySlave, bool BlockModeSupportedByMaster,
    uint? MaxBlockSize, uint? MinStPin,
    int ByteOrderLine,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// DAQ（a2l 778-807）。10 位置项 + DAQ_LIST/EVENT 子块（spec §4.4）。
/// OPTIMISATION_TYPE 等四项按 brief 存 A2ML 枚举原文；Missing 是 DAQ 级聚合
///（子块降级也记到这里，DAQ_LIST/EVENT 自身不带 Missing——brief 钉死）。
/// </summary>
public sealed record XcpDaq(
    bool Dynamic, uint? MaxDaq, uint? MaxEventChannel, uint? MinDaq,
    string OptimisationType, string AddressExtension, string IdentificationFieldType,
    string GranularityOdtEntrySizeDaq, uint? MaxOdtEntrySizeDaq, bool OverloadIndication,
    IReadOnlyList<XcpDaqList> Lists, IReadOnlyList<XcpEventChannel> Events,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// DAQ 内嵌 DAQ_LIST（a2l 789-796）：首项位置（DAQ_LIST_NUMBER）、其余 tagged。
/// Direction 空串 = DAQ_LIST_TYPE 缺席（tagged 项缺席的留痕在父块 DAQ.Missing，
/// 消费方必须交叉核对）；形状按 brief 保持非 nullable string，不引入 null 分支。
/// </summary>
public sealed record XcpDaqList(uint Number, string Direction, uint? MaxOdt, uint? MaxOdtEntries,
    uint? FirstPid, uint? EventFixed, string SourceText);

/// <summary>
/// DAQ 内嵌 EVENT（a2l 797-806）：8 个全位置项。
/// PeriodMicroseconds 按"本文件 A2ML 的 EVENT.TIME_UNIT 枚举"换算（UNIT_1MS=6）——
/// XCP 线上表的 TIME_UNIT 编号与 A2ML 差 3 档，Task 21 的适配性判定只准读
/// PeriodMicroseconds，绝不去拿 TimeUnitCode 自己换算（出处钉在 TimeUnitBasis）。
/// PeriodMicroseconds 的哨兵合同：0 = 未换算（TIME_UNIT 未知/越界/溢出），0 永远
/// 不是有效周期——消费方必须先核对父块 DAQ.Missing 再使用本字段。
/// </summary>
public sealed record XcpEventChannel(string Name, string ShortName, uint Number, string Direction,
    uint? MaxDaqList, uint TimeCycle, uint TimeUnitCode, uint Priority,
    uint PeriodMicroseconds, string TimeUnitBasis)
{
    /// <summary>本机无 TIMESTAMP_SUPPORTED（A2ML 100-179 真机未用）；Task 15 只到声明层。</summary>
    public bool HasTimestamp => false;
}

/// <summary>
/// PAG（a2l 808-810）。MAX_SEGMENTS 位置项 + FREEZE_SUPPORTED 无值旗标（真机未声明
/// → false；旗标缺席是合法形态，不进 Missing——§4.8 只管"该有而没有"的位置项）。
/// </summary>
public sealed record XcpPag(uint? MaxSegments, bool FreezeSupported, int MaxSegmentsLine,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// PGM（a2l 811-824）。3 位置项 + SECTOR 子块。PGM_MODE 存 A2ML 枚举原文
///（解析期对 XcpSchema.EnumOf("PGM","PGM_MODE") 自检，未知值整块降级）。
/// MaxCtoPgmLine 是 MAX_CTO_PGM 值 token 的真机行号：§4.5 的报警要指到 token
///（与 T14 ByteOrderLine 同一口径），模型对 MaxCtoPgm=0 原样保留、绝不改值。
/// </summary>
public sealed record XcpPgm(string PgmMode, uint? MaxSectors, uint? MaxCtoPgm,
    IReadOnlyList<XcpSector> Sectors, int MaxCtoPgmLine,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// PGM 内嵌 SECTOR（a2l 815-823）。7 个全位置项；后三项是 A2ML 注释里的
/// 清除/编程序列号与编程方法（brief 记作 CLEAR/PROGRAMMING/CODING_IDENTIFIER）。
/// Address/Length 按 A2ML 注释语义用 ulong 收（schema 枚举形态仍按数字 token 自检）。
/// </summary>
public sealed record XcpSector(string Name, uint Number, ulong Address, ulong Length,
    uint ClearIdentifier, uint ProgrammingIdentifier, uint CodingIdentifier,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// XCP_ON_CAN（a2l 825-835，A2ML CAN_Parameters）：1 位置项（CAN_VERSION）+ tagged 项。
/// MasterCanIdRaw/SlaveCanIdRaw 硬规矩（spec §4.7-b）：**原样存**，0x98FFF666 这类
/// 超 29 位的值不掩码、不改写、不换进制——掩码规则归 host 侧，Core 只在
/// CollectCrossChecks 报提醒级 note（CanIdBeyond29Bits）。Master/SlaveCanIdLine 是
/// CAN_ID_* 值 token 的真机行号（§4.7-b 报警 Lines 与 T14 ByteOrderLine 同口径）。
/// SampleRate/SyncEdge 空 = tag 缺席（留痕在 Missing，DAQ_LIST.Direction 同口径）；
/// MAX_DLC_REQUIRED 是 flag，缺席合法（false，不进 Missing，FREEZE_SUPPORTED 先例）。
/// </summary>
public sealed record XcpOnCan(
    uint CanVersion, uint MasterCanIdRaw, uint SlaveCanIdRaw,
    uint Baudrate, uint? SamplePoint, string SampleRate, uint? BtlCycles, uint? Sjw,
    string SyncEdge, bool MaxDlcRequired,
    int MasterCanIdLine, int SlaveCanIdLine,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// SEGMENT（a2l 845-856，真机在 MEMORY_SEGMENT 内嵌 IF_DATA 里）。5 个全位置项
/// （schema 均 Uchar，走 T16 的 ReadBoundedPositionalUint 界限）+ ADDRESS_MAPPING 子块。
/// NUMBER_OF_PAGES 真机值 2 与 PAG.MAX_SEGMENTS=1 矛盾——模型原样存 2、绝不改成 1，
/// 矛盾由 CollectCrossChecks 的 SegmentPageMismatch 报警（§4.7-c）。NumberOfPagesLine
/// 是值 token 的真机行号（§4.7-c 报警 Lines 与 T14 ByteOrderLine 同口径）。
/// CHECKSUM/PAGE/PGM_VERIFY 本轮不建模，仍走整块原文保真（T23 前不扩展）。
/// </summary>
public sealed record XcpSegment(uint Number, uint? NumberOfPages, uint? AddressExtension,
    uint? Compression, uint? Encryption, IReadOnlyList<XcpAddressMapping> Mappings,
    int NumberOfPagesLine, IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// SEGMENT 内嵌 ADDRESS_MAPPING（a2l 851-854）。逻辑/物理/长度三元组按 A2ML 注释
/// 口径用 ulong 收（schema 表的 Uint 形态只约束 token 是数字——真机值 0x20015F00
/// 恰在 uint 内属巧合，第三方 ECU 出现大地址是常态）。长度 0 = 不覆盖任何地址。
/// </summary>
public sealed record XcpAddressMapping(ulong LogicalAddress, ulong PhysicalAddress, ulong Length,
    IReadOnlyList<XcpMissingField> Missing, string SourceText);

/// <summary>
/// 逻辑→物理地址翻译的唯一入口（spec §4.6：S2 上传前、S5 写回前都必须走这里）。
/// 只报真实覆盖：地址不在任何 ADDRESS_MAPPING 的 [logical, logical+length) 内时
/// TryTranslate 返回 false、SegmentsCovering 不含该段（§4.8：覆盖不到要说不知道，
/// 绝不因"本 ECU 恒等映射"而假装恒等成立）。只读 MEMORY_SEGMENT 内嵌份的 SEGMENT
/// （A2ML 中 ADDRESS_MAPPING 语义归属 SEGMENT；模块级 SEGMENT 仅声明层，不参与翻译）。
/// </summary>
public static class XcpAddressMap
{
    public static bool TryTranslate(A2lDocument doc, ulong logical, out ulong physical)
    {
        foreach (var sm in doc.Modules.SelectMany(m => m.MemorySegmentList))
        foreach (var seg in sm.IfDataXcp?.Segments ?? Array.Empty<XcpSegment>())
        foreach (var map in seg.Mappings)
        {
            if (!Covers(map, logical))
                continue;
            physical = map.PhysicalAddress + (logical - map.LogicalAddress);
            return true;
        }
        physical = 0;
        return false;
    }

    public static IReadOnlyList<A2lMemorySegment> SegmentsCovering(A2lDocument doc, ulong address) =>
        doc.Modules.SelectMany(m => m.MemorySegmentList)
            .Where(sm => sm.IfDataXcp?.Segments.Any(seg => seg.Mappings.Any(map =>
                Covers(map, address))) == true)
            .ToList();

    /// <summary>
    /// 真实覆盖判定（半开区间 [logical, logical+length)）。T22 承接 T18 parked：
    /// 基址+长度溢出 64 位的病态映射一律不覆盖——平移在这种映射上会回绕出错误
    /// 物理地址，宁可返回 false（解析期 CollectCrossChecks 会报
    /// AddressMappingOverflow 提醒），也不算出说谎的结果（§4.8）。
    /// </summary>
    private static bool Covers(XcpAddressMapping map, ulong address)
    {
        if (map.Length == 0 || address < map.LogicalAddress ||
            address - map.LogicalAddress >= map.Length)
            return false;
        return map.LogicalAddress <= ulong.MaxValue - map.Length &&
               map.PhysicalAddress <= ulong.MaxValue - map.Length;
    }
}
