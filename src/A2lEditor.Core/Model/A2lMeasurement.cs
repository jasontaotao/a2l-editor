namespace A2lEditor.Core.Model;

/// <summary>
/// ASAP2 MEASUREMENT 块。
/// S1-T11（spec §8.3）：SourceText 是整块原文（/begin…/end）；BodyTail 是模型没吃的尾部 token/子块。
/// S1-T11b：FORMAT/EXTENDED_LIMITS/READONLY 建强类型（卡片数据源，spec §5.6 断链），
/// 已类型化属性不得再落进 BodyTail（Task 12 等价守卫会重复计数）。
/// 写回规则冻结：SourceText 非空 → 原样输出；被编辑 → 编辑入口
/// （WithEditedAddress）把 SourceText 置 null，语义 emit 后贴回 BodyTail。
/// </summary>
public sealed record A2lMeasurement(
    string Name,
    string LongIdentifier,
    A2lDataType DataType,
    string CompuMethod,
    string Resolution,
    string Accuracy,
    string LowerLimit,
    string UpperLimit,
    ulong EcuAddress,
    LineRange SourceLines,
    string? EcuAddressText = null,
    string? SourceText = null,
    string? BodyTail = null,
    string? Format = null,
    double? ExtLowerLimit = null,
    double? ExtUpperLimit = null,
    bool? IsReadOnly = null)
{
    /// <summary>
    /// 数据类型原文 token（2026-09-27 评审三轮 ③）。仅当源文件写的类型名不在
    /// <see cref="A2lDataType"/> 里时才非空（真机存在 A_UINT / BYTE / S_LONG 这类
    /// 厂商扩展名）：模型枚举仍按最接近的 UBYTE 走（可解码），但语义 emit 必须
    /// 按这个原文写回——否则一次 MAP 回填就把用户的类型名改写没了。
    /// 已知类型名恒 null（不新增第二事实源）。
    /// </summary>
    public string? RawDataType { get; init; }

    /// <summary>
    /// 显式编辑入口（冻结规则）：改地址必须走这里——自动清掉 SourceText，
    /// 保证语义 emit 生效；BodyTail 原样保留（FORMAT 等不丢）。禁止调用方手搓
    /// <c>with { SourceText = null }</c>。
    /// </summary>
    public A2lMeasurement WithEditedAddress(ulong address, string? addressText = null) =>
        this with { EcuAddress = address, EcuAddressText = addressText, SourceText = null };
}
