namespace A2lEditor.Core.Model;

/// <summary>
/// ASAP2 CHARACTERISTIC block.
/// EB tresos v1.71 完整语法：
///   /begin CHARACTERISTIC Name LongIdentifier Type RecordLayout EcuAddress LowerLimit UpperLimit [MaxDiff] [Conversion]
/// Type: VALUE | CURVE | MAP | CUBOID | CUBE_4 | CUBE_5 | VAL_BLK | ASCII
/// 真机书写序（S1-T4）：Type EcuAddress RecordLayout [MaxDiff] [Conversion] LowerLimit UpperLimit——
/// 字段声明序保持模型语义序，书写序由 Asap131Parser 负责翻译。
/// S1-T9b：内嵌 AXIS_DESCR 子块归回所属对象（MAP 恰 2 个、CURVE 1 个），
/// S1-T11：SourceText 是整块原文（/begin…/end）；未编辑对象语义 emit 时原样输出。
/// MATRIX_DIM 是 VAL_BLK 元素数的唯一来源；FORMAT 是对象级显示格式
/// （Task 11b 的属性口子，本任务先保证不被吃丢）；BodyTail 保未建模尾巴。
/// </summary>
public sealed record A2lCharacteristic(
    string Name,
    string LongIdentifier,
    string Type,
    string RecordLayout,
    // S1-T12（§4.8）：位置项缺失时为 null（不拿 0 凑数），并伴随解析警告。
    ulong? EcuAddress,
    string LowerLimit,
    string UpperLimit,
    string? MaxDiff,
    string? Conversion,
    LineRange SourceLines,
    string? EcuAddressText = null,
    IReadOnlyList<A2lAxisDescr>? AxisDescrs = null,
    uint[]? MatrixDim = null,
    string? Format = null,
    IReadOnlyList<string>? BodyTail = null,
    string? SourceText = null,
    double? ExtLowerLimit = null,
    double? ExtUpperLimit = null,
    string? CalAccessKind = null,
    IReadOnlyList<string>? CalAccessFlags = null)
{
    /// <summary>内嵌 AXIS_DESCR（恒非空，保持位置参数兼容）。</summary>
    public IReadOnlyList<A2lAxisDescr> AxisDescrs { get; init; } =
        AxisDescrs ?? Array.Empty<A2lAxisDescr>();

    /// <summary>CAL_ACCESS 旗标（恒非空）。S1-T11b：原样收下不解释语义（§4.8）。</summary>
    public IReadOnlyList<string> CalAccessFlags { get; init; } =
        CalAccessFlags ?? Array.Empty<string>();

    /// <summary>解析器未建模的尾巴 token/子块（恒非空，保持位置参数兼容）。</summary>
    public IReadOnlyList<string> BodyTail { get; init; } =
        BodyTail ?? Array.Empty<string>();

    /// <summary>
    /// 显式编辑入口（与 A2lMeasurement 同一冻结规则）：改地址必须走这里——自动清掉
    /// SourceText 保证语义 emit 生效；BodyTail/AXIS_DESCR/MATRIX_DIM 等原样保留。
    /// （2026-09-27 评审 P1-5。）
    /// </summary>
    public A2lCharacteristic WithEditedAddress(ulong address, string? addressText = null) =>
        this with { EcuAddress = address, EcuAddressText = addressText, SourceText = null };
}
