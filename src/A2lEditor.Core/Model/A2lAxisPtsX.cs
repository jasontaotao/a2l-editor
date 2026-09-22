namespace A2lEditor.Core.Model;

/// <summary>S1-T12（§4.8）：ECU_ADDRESS/MaxAxisPoints 位置项缺失时为 null（不拿 0 凑数），并伴随解析警告。</summary>
public sealed record A2lAxisPtsX(
    string Name,
    string LongIdentifier,
    string RecordLayout,
    ulong? EcuAddress,
    string InputQuantity,
    string CompuMethod,
    int? MaxAxisPoints,
    string LowerLimit,
    string UpperLimit,
    LineRange SourceLines,
    string? EcuAddressText = null);
