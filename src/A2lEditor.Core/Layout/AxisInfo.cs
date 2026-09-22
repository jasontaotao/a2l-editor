namespace A2lEditor.Core.Layout;

/// <summary>
/// CURVE / MAP 的轴信息（spec §5.2 显示元数据）。点数与 DEPOSIT 来自 Task 9b
/// 归好属的 AXIS_DESCR；轴数组自身的长度来自它引用的 AXIS_PTS 对象（真机 49 个）。
/// NumberOfPoints = 0 是哨兵：AXIS_DESCR 点数缺失（§4.8 不猜）——消费方必须先看
/// contract.Notes，与 Task 15 的 PeriodMicroseconds 哨兵同一口径。
/// </summary>
public sealed record AxisInfo(string? AxisPtsRef, uint NumberOfPoints, string Deposit, string? Format);
