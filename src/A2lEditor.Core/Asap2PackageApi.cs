using A2lEditor.Core.IfData;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

namespace A2lEditor.Core;

/// <summary>跨块检查的类别（spec §4.7 三处矛盾 + 缺地址）。T16/17/18 只加分支。</summary>
public enum CrossCheckKind
{
    ByteOrderConflict,      // §4.7-a: MOD_COMMON vs PROTOCOL_LAYER.BYTE_ORDER
    MaxCtoPgmZero,          // §4.5: PGM 的 MAX_CTO_PGM=0（生成缺陷）
    CanIdBeyond29Bits,      // §4.7-c: CAN ID 超 29 位
    SegmentPageMismatch,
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
    /// 真机数据的跨块一致性检查（spec §4.7 的三处矛盾）。Task 14/16/17/18 各往里加一种
    /// 检查；本任务只做 §4.7-a 的字节序冲突提醒。
    /// </summary>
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

        // 后续任务在此追加：CanIdBeyond29Bits(T17)、SegmentPageMismatch/... (T18)。
        return notes;
    }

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
