namespace A2lEditor.Core.Layout;

/// <summary>
/// 获取方式适配性（spec §11.5"两类判定各一条"）：超过单条目上限 ⇒ 打包必须拆段；
/// 否则可进 DAQ。MAX_ODT_ENTRY_SIZE_DAQ 来自 IF_DATA DAQ 块（Task 15），
/// 缺块时按 XCP 缺省 4。形状Task 22 会按打包规划需要继续加成员。
/// </summary>
public sealed class AcquisitionSuitability
{
    public AcquisitionSuitability(int totalByteLength, uint maxOdtEntrySizeDaq)
    {
        MaxOdtEntrySizeDaq = maxOdtEntrySizeDaq;
        NeedsSplitAtDaqPacking = totalByteLength > maxOdtEntrySizeDaq;
        EligibleForDaq = totalByteLength > 0 && totalByteLength <= maxOdtEntrySizeDaq;
    }

    public bool NeedsSplitAtDaqPacking { get; }

    public bool EligibleForDaq { get; }

    public uint MaxOdtEntrySizeDaq { get; }
}
