namespace A2lEditor.Core.Layout;

/// <summary>
/// "没数据"的归因枚举，由包定义、不由界面定义（spec §5.3-6）：
/// 未采集 / 采集到但缺段 / 换算方法不支持 / 权限或切页挡住 / 采集中断。
/// </summary>
public enum MissingCause
{
    NotAcquired,
    SegmentMissing,
    ConversionUnsupported,
    AccessBlocked,
    AcquisitionInterrupted,
}

/// <summary>对象级一条提醒（缺地址、换算未支持、权限推断说出口…）。</summary>
public sealed record ValueNote(MissingCause Cause, string Message, int? Line);
