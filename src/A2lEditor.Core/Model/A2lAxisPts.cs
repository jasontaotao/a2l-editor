namespace A2lEditor.Core.Model;

/// <summary>
/// ASAP2 AXIS_PTS block.
/// 真机书写序（S1-T4）：EcuAddress InputQuantity RecordLayout [MaxDiff] CompuMethod NumberOfAxisPts LowerLimit UpperLimit——
/// 字段声明序保持模型语义序，书写序由 Asap131Parser 负责翻译。
/// S1-T11：SourceText 整块原文 + BodyTail 未建模尾巴（spec §8.3）。
/// 2026-09-27 评审 P1-5（§7-1）：MaxDiff 建模——编辑入口（WithEditedAddress）落地前
/// 必须先补这个槽位，否则语义 emit 丢位置项。
/// </summary>
public sealed record A2lAxisPts(
    string Name,
    string LongIdentifier,
    string RecordLayout,
    // S1-T12（§4.8）：位置项缺失时为 null（不拿 0 凑数），并伴随解析警告。
    ulong? EcuAddress,
    string InputQuantity,
    string CompuMethod,
    // S1-T12（§4.8）：位置项缺失时为 null（不拿 0 凑数），并伴随解析警告。
    int? NumberOfAxisPts,
    string LowerLimit,
    string UpperLimit,
    LineRange SourceLines,
    string? EcuAddressText = null,
    string? SourceText = null,
    string? BodyTail = null,
    string? Format = null,
    double? ExtLowerLimit = null,
    double? ExtUpperLimit = null,
    string? MaxDiff = null)
{
    /// <summary>
    /// 显式编辑入口（与 A2lMeasurement 同一冻结规则）：改地址必须走这里——自动清掉
    /// SourceText 保证语义 emit 生效；BodyTail/FORMAT/EXTENDED_LIMITS 原样保留。
    /// </summary>
    public A2lAxisPts WithEditedAddress(ulong address, string? addressText = null) =>
        this with { EcuAddress = address, EcuAddressText = addressText, SourceText = null };
}
