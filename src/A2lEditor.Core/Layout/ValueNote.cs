namespace A2lEditor.Core.Layout;

/// <summary>
/// "没数据"的归因枚举，由包定义、不由界面定义（spec §5.3-6）：
/// 未采集 / 采集到但缺段 / 换算方法不支持 / 权限或切页挡住 / 采集中断。
/// S1-T22 承接 T21 F4：AccessInferred 把"按类别推断的访问权"提醒与
/// "明确被挡"（Declared 只读）分开——UI 按 AccessBlocked 过滤"被挡"时
/// 不再被 2391 条推断 note 全命中。
/// </summary>
public enum MissingCause
{
    NotAcquired,
    SegmentMissing,
    ConversionUnsupported,
    AccessBlocked,
    AccessInferred,
    AcquisitionInterrupted,
}

/// <summary>对象级一条提醒（缺地址、换算未支持、权限推断说出口…）。</summary>
public sealed record ValueNote(MissingCause Cause, string Message, int? Line);
