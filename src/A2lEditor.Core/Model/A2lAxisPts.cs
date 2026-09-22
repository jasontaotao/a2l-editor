namespace A2lEditor.Core.Model;

/// <summary>
/// ASAP2 AXIS_PTS block.
/// 真机书写序（S1-T4）：EcuAddress InputQuantity RecordLayout [MaxDiff] CompuMethod NumberOfAxisPts LowerLimit UpperLimit——
/// 字段声明序保持模型语义序，书写序由 Asap131Parser 负责翻译；MaxDiff 槽位未建模，解析时跳过。
/// S1-T11：SourceText 整块原文 + BodyTail 未建模尾巴（spec §8.3）。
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
    double? ExtUpperLimit = null);
