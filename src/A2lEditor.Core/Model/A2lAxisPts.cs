namespace A2lEditor.Core.Model;

/// <summary>
/// ASAP2 AXIS_PTS block.
/// 真机书写序（S1-T4）：EcuAddress InputQuantity RecordLayout [MaxDiff] CompuMethod NumberOfAxisPts LowerLimit UpperLimit——
/// 字段声明序保持模型语义序，书写序由 Asap131Parser 负责翻译；MaxDiff 槽位未建模，解析时跳过。
/// </summary>
public sealed record A2lAxisPts(
    string Name,
    string LongIdentifier,
    string RecordLayout,
    ulong EcuAddress,
    string InputQuantity,
    string CompuMethod,
    int NumberOfAxisPts,
    string LowerLimit,
    string UpperLimit,
    LineRange SourceLines,
    string? EcuAddressText = null);
