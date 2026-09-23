namespace A2lEditor.Core.Layout;

/// <summary>
/// 获取方式路由（spec §5.3-4：适配性判定用 IF_DATA 建模结果，不发明）。
/// SlaveBlockMode 旗标保留枚举位但 S1 不置位：A2L IF_DATA 里没有 SLAVE_BLOCK_MODE
/// 声明（来源只有 Xcp_Std_Cfg.h，spec §5.6 判据 3——无来源不上判定）。
/// </summary>
[System.Flags]
public enum AcquisitionRoute
{
    None = 0,
    Daq = 1,
    Polling = 2,
    SlaveBlockMode = 4,
}

/// <summary>
/// 获取方式适配性（spec §11.5"两类判定各一条"）：超过单条目上限 ⇒ 打包必须拆段；
/// 否则可进 DAQ。MAX_ODT_ENTRY_SIZE_DAQ 来自 IF_DATA DAQ 块（Task 15），
/// 缺块时按 XCP 缺省 4。
/// S1-T22 续形（spec §5.6 反向清单：只显示"能不能"不显示"为什么"等于半个断链）：
/// Routes 给出本轮可判定的路由位，Reasons 逐条列出判据原文——每条都指向它的来源
/// （IF_DATA DAQ 块 / ECU_ADDRESS / 无来源声明），装箱微调面板直接渲染。
/// </summary>
public sealed class AcquisitionSuitability
{
    public AcquisitionSuitability(int totalByteLength, uint maxOdtEntrySizeDaq, bool addressLocated)
    {
        MaxOdtEntrySizeDaq = maxOdtEntrySizeDaq;
        NeedsSplitAtDaqPacking = totalByteLength > maxOdtEntrySizeDaq;
        EligibleForDaq = totalByteLength > 0 && totalByteLength <= maxOdtEntrySizeDaq;

        var reasons = new List<string>
        {
            $"MAX_ODT_ENTRY_SIZE_DAQ={maxOdtEntrySizeDaq} (IF_DATA XCP DAQ block, spec §5.3-4)",
        };

        Routes = AcquisitionRoute.None;
        if (EligibleForDaq)
        {
            Routes |= AcquisitionRoute.Daq;
            reasons.Add($"TotalByteLength={totalByteLength} <= MAX_ODT_ENTRY_SIZE_DAQ={maxOdtEntrySizeDaq}: fits a single DAQ entry");
        }
        if (NeedsSplitAtDaqPacking)
        {
            reasons.Add($"TotalByteLength={totalByteLength} > MAX_ODT_ENTRY_SIZE_DAQ={maxOdtEntrySizeDaq}: DAQ packing must split into multiple entries (NeedsSplitAtDaqPacking)");
        }

        if (addressLocated)
        {
            Routes |= AcquisitionRoute.Polling;
            reasons.Add("Polling (SHORT_UPLOAD) available: ECU_ADDRESS located");
        }
        else
        {
            reasons.Add("Polling unavailable: ECU_ADDRESS missing/zero, memory segment not locatable");
        }

        reasons.Add("SlaveBlockMode not asserted: no SLAVE_BLOCK_MODE declaration in A2L IF_DATA (spec §5.6 判据 3)");
        Reasons = reasons;
    }

    // 内部全量构造：快照解码等"已判定完成"的场景复用，不再重新推导路由位。
    internal AcquisitionSuitability(
        bool eligibleForDaq, bool needsSplitAtDaqPacking, uint maxOdtEntrySizeDaq,
        AcquisitionRoute routes, IReadOnlyList<string> reasons)
    {
        EligibleForDaq = eligibleForDaq;
        NeedsSplitAtDaqPacking = needsSplitAtDaqPacking;
        MaxOdtEntrySizeDaq = maxOdtEntrySizeDaq;
        Routes = routes;
        Reasons = reasons;
    }

    /// <summary>
    /// S1-T23（spec §5.3-5）：从 ContractSnapshot 解出的合同只回放——脱离 A2L 之后
    /// 采集适配性无从判定，路由位显式全空，理由说出口，绝不给"能采集"的假象。
    /// </summary>
    public static AcquisitionSuitability ReplayOnly(int totalByteLength) => new(
        eligibleForDaq: false,
        needsSplitAtDaqPacking: false,
        maxOdtEntrySizeDaq: 0,
        routes: AcquisitionRoute.None,
        reasons: new[]
        {
            "Replay-only contract restored from ContractSnapshot (spec §5.3-5): the A2L is " +
            "not available, acquisition suitability cannot be re-judged " +
            $"(snapshot TotalByteLength={totalByteLength}); records may be replayed, never acquired",
        });

    public bool NeedsSplitAtDaqPacking { get; }

    public bool EligibleForDaq { get; }

    public uint MaxOdtEntrySizeDaq { get; }

    /// <summary>本轮可判定的路由位（§5.6 判据 3：无来源的位不置位）。</summary>
    public AcquisitionRoute Routes { get; }

    /// <summary>判定依据逐条说出口（装箱微调面板渲染用，spec §5.6 反向清单）。</summary>
    public IReadOnlyList<string> Reasons { get; }
}
