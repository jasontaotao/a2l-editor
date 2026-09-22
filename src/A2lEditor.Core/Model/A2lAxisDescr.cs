namespace A2lEditor.Core.Model;

/// <summary>
/// ASAP2 AXIS_DESCR block. Real-sample order (S1-T9b survey):
///   Attribute InputQuantity Conversion MaxNumberOfAxisPoints LowerLimit UpperLimit
///   [EXTENDED_LIMITS lo hi] [DEPOSIT word] [FORMAT "str"] [AXIS_PTS_REF ident]
/// The three optional attributes are the length/linkage source for CURVE/MAP decoding
/// (MaxNumberOfAxisPoints = point count; AxisPtsRef = referenced AXIS_PTS object).
/// BodyTail keeps unmodeled tokens/blocks verbatim so the semantic emit path never
/// silently drops content (spec §4.8 / §8.3).
/// </summary>
public sealed record A2lAxisDescr(
    string Attribute,
    string InputQuantity,
    string Conversion,
    ulong MaxNumberOfAxisPoints,
    string LowerLimit,
    string UpperLimit,
    LineRange SourceLines,
    string? Deposit = null,
    string? AxisPtsRef = null,
    string? Format = null,
    IReadOnlyList<string>? BodyTail = null)
{
    /// <summary>解析器未建模的尾巴 token/子块（恒非空，保持位置参数兼容）。</summary>
    public IReadOnlyList<string> BodyTailList => BodyTail ?? Array.Empty<string>();
}