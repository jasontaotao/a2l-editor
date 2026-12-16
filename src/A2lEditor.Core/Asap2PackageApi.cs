using A2lEditor.Core.IfData;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

namespace A2lEditor.Core;

/// <summary>跨块检查的类别（spec §4.7 三处矛盾 + 缺地址）。T16/17/18 只加分支。</summary>
public enum CrossCheckKind
{
    ByteOrderConflict,      // §4.7-a: MOD_COMMON vs PROTOCOL_LAYER.BYTE_ORDER
    MaxCtoPgmZero,          // §4.5: PGM 的 MAX_CTO_PGM=0（生成缺陷）
    CanIdBeyond29Bits,      // §4.7-b: CAN ID 超 29 位
    SegmentPageMismatch,    // §4.7-c: SEGMENT 2 页 vs PAG.MAX_SEGMENTS=1
    AddressMappingOverflow, // §4.8: ADDRESS_MAPPING 基址+长度溢出 64 位（T18 parked，T22 收）
    MissingAddress,
}

/// <summary>
/// 跨块检查结果。Lines = 涉及的真机行号（§4.7-a 要求两处都列出来，供人判）。
/// Severity=T16 加位：§4.5 的生成缺陷按 Warning 报（人判后放行），不冒充 Error。
/// </summary>
public sealed record ValidationNote(CrossCheckKind Kind, string Message, IReadOnlyList<int> Lines,
    ErrorSeverity Severity);

/// <summary>
/// Package facade. New capabilities (IF_DATA read entry, decode chain) hang here;
/// they no longer open their own public types (spec §3 决定 1, S1-T7).
/// </summary>
public static class Asap2PackageApi
{
    public static string PackageVersion => typeof(Asap2PackageApi).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public static ParseResult<A2lDocument> Parse(string text) => Asap131Parser.ParseText(text);
    public static ParseResult<A2lDocument> ParseFile(string path) => Asap131Parser.ParseFile(path);

    /// <summary>
    /// 从 ELF（.symtab + 可选 DWARF）生成 A2L 骨架文档（spec §4.4 / §6 D1–D4）。
    /// symtabOnly=true 或 ELF 无 .debug_info 时退化为全 MEASUREMENT；完整模式标量 →
    /// CHARACTERISTIC、数组 → MEASUREMENT + MATRIX_DIM、指针对象丢弃。
    /// </summary>
    public static A2lDocument GenerateA2lFromElf(string elfPath, string? moduleName = null,
        string comment = "Generated from ELF", bool symtabOnly = false,
        string? filter = null, string? addressRange = null)
        => Skeleton.A2lFromElfService.Generate(elfPath, moduleName, comment, symtabOnly, filter, addressRange);

    /// <summary>
    /// 默认模式（symtabOnly=false）生成时是否会退化为仅符号表模式；返回退化原因
    /// （无可用 .debug_info / .debug_abbrev），DWARF 可正常读取时返回 null。
    /// 供 GUI 在预览里提示"已退化"，与 CLI 的 stderr 提示同判据。
    /// </summary>
    public static string? GetElfDwarfFallbackReason(string elfPath)
        => Skeleton.A2lFromElfService.GetDwarfFallbackReason(elfPath);

    /// <summary>
    /// 真机数据的跨块一致性检查（spec §4.7 的三处矛盾）。Task 14/16/17/18 各往里加一种
    /// 检查；本任务只做 §4.7-a 的字节序冲突提醒。
    /// </summary>
    /// <summary>
    /// S1-T21: 解码链入口（spec §5.2/§5.3-1）——解析期一次把全文档对象建好成
    /// ContractSet；S2 收包线程只查它，不现建。ValueContractFactory.For 是
    /// "只要一个对象"的便捷入口，同一条实现路径。
    /// </summary>
    public static ContractSet Contracts(A2lDocument doc) => new(doc);
    public static IReadOnlyList<ValidationNote> CollectCrossChecks(A2lDocument doc)
    {
        var notes = new List<ValidationNote>();

        // §4.7-a：解码以 MOD_COMMON 的字节序为准，协议层的 BYTE_ORDER 不参与解码；
        // 两者冲突时只提醒（附两处行号），不阻断、不悄悄改值。
        if (doc.ModCommon is { ByteOrder: A2lByteOrder.MSB_LAST })
        {
            var modCommonLine = FindByteOrderTokenLine(doc.ModCommon);
            foreach (var module in doc.Modules)
            {
                var pl = module.IfDataXcp?.ProtocolLayer;
                if (pl is null || pl.ByteOrder != XcpByteOrder.MsbFirst) continue;
                notes.Add(new ValidationNote(
                    CrossCheckKind.ByteOrderConflict,
                    $"Byte order conflict: MOD_COMMON (line {modCommonLine}) is MSB_LAST but " +
                    $"PROTOCOL_LAYER (line {pl.ByteOrderLine}) is MSB_FIRST; " +
                    "解码以 MOD_COMMON 为准 (spec §4.7-a)",
                    new[] { modCommonLine, pl.ByteOrderLine }, ErrorSeverity.Warning));
            }
        }

        // §4.5：PGM 的 MAX_CTO_PGM=0 是生成器缺陷（从机 Xcp_Cfg.c 实配 MAX_CTO=8，
        // 0 不是合法 CTO 尺寸）——A2L 原样保留、只报警提醒，绝不悄悄改成 8。
        foreach (var module in doc.Modules)
        {
            var pgm = module.IfDataXcp?.Pgm;
            if (pgm is null || pgm.MaxCtoPgm != 0) continue;
            var pl = module.IfDataXcp!.ProtocolLayer;
            notes.Add(new ValidationNote(
                CrossCheckKind.MaxCtoPgmZero,
                $"MAX_CTO_PGM=0 (line {pgm.MaxCtoPgmLine}) is a generation defect: " +
                $"the slave is actually configured with MAX_CTO={(pl?.MaxCto?.ToString() ?? "8")} " +
                "(Xcp_Cfg.c); PGM 帧按 0 字节 CTO 发不出去。A2L 原样保留，不悄悄改值 " +
                "(spec §4.5 生成缺陷)",
                new[] { pgm.MaxCtoPgmLine }, ErrorSeverity.Warning));
        }

        // §4.7-b：XCP 的 CAN 号超出 29 位标准范围（>0x1FFFFFFF）。从机 CanIf_Lcfg.c
        // 侧掩码 0xDFFFFFFF ⇒ 真实 29 位号疑似 0x18FFF666（最高位是扩展帧标志）——
        // 但那是 host 侧的规则、待实测（附录 A）：Core 只原样存 + 报提醒，绝不掩码
        // 改写。同一块的两个 ID 同根同源（同一生成器写出），合一条 note 一起报，
        // 人一次判完；Lines 只列越界方向的 token 行。
        const uint canId29BitMax = 0x1FFF_FFFF;
        foreach (var module in doc.Modules)
        {
            foreach (var onCan in module.IfDataXcp?.OnCan ?? Enumerable.Empty<XcpOnCan>())
            {
                var offenders = new List<string>();
                var lines = new List<int>();
                if (onCan.MasterCanIdRaw > canId29BitMax)
                {
                    offenders.Add($"MASTER 0x{onCan.MasterCanIdRaw:X8} (line {onCan.MasterCanIdLine})");
                    lines.Add(onCan.MasterCanIdLine);
                }
                if (onCan.SlaveCanIdRaw > canId29BitMax)
                {
                    offenders.Add($"SLAVE 0x{onCan.SlaveCanIdRaw:X8} (line {onCan.SlaveCanIdLine})");
                    lines.Add(onCan.SlaveCanIdLine);
                }
                if (offenders.Count == 0) continue;
                notes.Add(new ValidationNote(
                    CrossCheckKind.CanIdBeyond29Bits,
                    $"CAN ID beyond 29-bit range: {string.Join(", ", offenders)} > 0x1FFFFFFF; " +
                    "A2L 原样保留，不掩码不改写——host 侧掩码待定（从机 CanIf_Lcfg.c 用 " +
                    "0xDFFFFFFF 掩码，最高位疑为扩展帧标志）(spec §4.7-b)",
                    lines, ErrorSeverity.Warning));
            }
        }

        // §4.7-c：SEGMENT 的 NUMBER_OF_PAGES 与 PAG.MAX_SEGMENTS 矛盾（真机 SEGMENT
        // 声明 2 页 vs PAG 只声明 MAX_SEGMENTS=1——疑为生成器两处口径不同）。模型对
        // 两个值都原样保留、不悄悄改，只报提醒让两处行号一起上屏，由人判。
        foreach (var module in doc.Modules)
        {
            var pag = module.IfDataXcp?.Pag;
            if (pag?.MaxSegments is null) continue;
            foreach (var sm in module.MemorySegmentList)
            foreach (var seg in sm.IfDataXcp?.Segments ?? Enumerable.Empty<XcpSegment>())
            {
                if (seg.NumberOfPages is null || seg.NumberOfPages == pag.MaxSegments) continue;
                notes.Add(new ValidationNote(
                    CrossCheckKind.SegmentPageMismatch,
                    $"SEGMENT {seg.Number} (NUMBER_OF_PAGES line {seg.NumberOfPagesLine}) declares " +
                    $"{seg.NumberOfPages} pages but PAG declares MAX_SEGMENTS={pag.MaxSegments} " +
                    $"(line {pag.MaxSegmentsLine}); A2L 原样保留，不悄悄改值 (spec §4.7-c)",
                    new[] { seg.NumberOfPagesLine, pag.MaxSegmentsLine }, ErrorSeverity.Warning));
            }
        }

        // T18 parked 承接（T22 收口）：ADDRESS_MAPPING 基址+长度溢出 64 位是文件
        // 自相矛盾的病态映射——XcpAddressMap.TryTranslate 对它拒绝翻译（不说谎），
        // 解析期在这里一次性报提醒；模型原样保留，不裁剪不改写（§4.8）。
        // XcpAddressMapping 未带 token 行号（T18 record 形状），定位靠消息文本，
        // 后续如需行号随映射行号字段一并加。
        foreach (var module in doc.Modules)
        {
            // 两个来源都扫：模块级 IF_DATA XCP 的 SEGMENT（解析器白名单内可出现）
            // 与 MEMORY_SEGMENT 内嵌份（真机形态，a2l 845-856）。
            var xcpSources = new List<XcpIfData>();
            if (module.IfDataXcp is { } moduleXcp) xcpSources.Add(moduleXcp);
            foreach (var sm in module.MemorySegmentList)
                if (sm.IfDataXcp is { } embedded) xcpSources.Add(embedded);
            foreach (var xcp in xcpSources)
        foreach (var seg in xcp.Segments)
        foreach (var map in seg.Mappings)
        {
            if (map.Length == 0) continue;
            if (map.LogicalAddress <= ulong.MaxValue - map.Length &&
                map.PhysicalAddress <= ulong.MaxValue - map.Length)
                continue;
            // T22 修复轮 F2：措辞与翻译现实对齐——MEMORY_SEGMENT 内嵌份真正参与
            // 翻译（"translation refuses it"）；模块级 SEGMENT 本就只是声明层、
            // 不进翻译（spec §4.6），说"excluded from translation coverage"。
            var tail = xcp.Scope == XcpIfDataScope.MemorySegmentLevel
                ? "mapping kept verbatim, translation refuses it (spec §4.8)"
                : "mapping kept verbatim; module-level SEGMENT is declaration-only, " +
                  "excluded from translation coverage (spec §4.6/§4.8)";
            notes.Add(new ValidationNote(
                CrossCheckKind.AddressMappingOverflow,
                $"ADDRESS_MAPPING in SEGMENT {seg.Number}: base 0x{map.LogicalAddress:X16}/0x{map.PhysicalAddress:X16} " +
                $"+ length 0x{map.Length:X} overflows the 64-bit address space; {tail}",
                Array.Empty<int>(), ErrorSeverity.Warning));
            }
        }

        // §11.6：地址为 0x0 的对象是"地址缺失"的真实样本——报警催补（从 MAP/ELF
        // 回填），不拿 0 当合法地址。一个对象一条 note（计数 = 对象数；真机恰 5 个，
        // 全在 CHARACTERISTIC 上，spec §4.6 普查实测）。T23：位置项缺失（null）由
        // 解析期警告覆盖，这里只管显式 0x0。
        foreach (var module in doc.Modules)
        {
            foreach (var m in module.Measurements)
                if (m.EcuAddress == 0)
                    notes.Add(new ValidationNote(
                        CrossCheckKind.MissingAddress,
                        $"MEASUREMENT '{m.Name}' (line {m.SourceLines.Start}) has ECU_ADDRESS 0x0; " +
                        "地址待回填，A2L 原样保留，不拿 0 当合法地址 (spec §11.6)",
                        new[] { m.SourceLines.Start }, ErrorSeverity.Warning));
            foreach (var c in module.Characteristics)
                if (c.EcuAddress is 0)
                    notes.Add(new ValidationNote(
                        CrossCheckKind.MissingAddress,
                        $"CHARACTERISTIC '{c.Name}' (line {c.SourceLines.Start}) has address 0x0; " +
                        "地址待回填，A2L 原样保留，不拿 0 当合法地址 (spec §11.6)",
                        new[] { c.SourceLines.Start }, ErrorSeverity.Warning));
            foreach (var a in module.AxisPts)
                if (a.EcuAddress is 0)
                    notes.Add(new ValidationNote(
                        CrossCheckKind.MissingAddress,
                        $"AXIS_PTS '{a.Name}' (line {a.SourceLines.Start}) has address 0x0; " +
                        "地址待回填，A2L 原样保留，不拿 0 当合法地址 (spec §11.6)",
                        new[] { a.SourceLines.Start }, ErrorSeverity.Warning));
        }

        return notes;
    }

    /// <summary>
    /// S1-T23：契约快照导出（spec §5.3-5/§5.3-6）。S4 记录文件只存原始值 + 快照；
    /// 指纹三样齐全（SHA-256 + 对象计数 + 包版本），换一版 A2L 也能认出旧记录。
    /// </summary>
    public static ContractSnapshot ExportSnapshot(A2lDocument doc, AcquisitionPlan plan) =>
        ContractSnapshotCodec.Build(doc, plan);

    /// <summary>
    /// spec §5.3-5 硬要求：只靠快照也能 Decode——产出脱离 A2L 的合同集，
    /// 采集适配性一律"仅回放"（ReplayOnly），不给能采集的假象。
    /// </summary>
    public static ContractSet ImportSnapshot(string json) =>
        ContractSnapshotCodec.DecodeContracts(json);

    /// <summary>
    /// MOD_COMMON 块内 BYTE_ORDER 值 token 的真机行号：SourceText 逐行找以 BYTE_ORDER
    /// 开头的行，行偏移 + 块首行号（§4.7-a 要求行号指到 token，不是块首）。
    /// Fallback 语义：MOD_COMMON 里找不到（或没有）BYTE_ORDER 时返回块首行——这不会
    /// 误报：解析器对缺 BYTE_ORDER 的 MOD_COMMON 按 ASAP2 缺省取 MSB_LAST（见
    /// Asap131Parser.ParseModCommonBody 的 byteOrder = A2lByteOrder.MSB_LAST 默认值），
    /// 所以"MSB_LAST 默认值 + PROTOCOL_LAYER MSB_FIRST"的冲突在语义上仍然成立，
    /// 只是行号精度从 token 行退到块首行，且提醒里可据此推断 MOD_COMMON 未显式声明。
    /// </summary>
    private static int FindByteOrderTokenLine(A2lEditor.Core.Model.A2lModCommon modCommon)
    {
        var text = modCommon.SourceText;
        if (string.IsNullOrEmpty(text)) return modCommon.SourceLines.Start;
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("BYTE_ORDER", StringComparison.OrdinalIgnoreCase))
                return modCommon.SourceLines.Start + i;
        }
        return modCommon.SourceLines.Start;
    }
}
