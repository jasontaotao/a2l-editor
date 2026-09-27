namespace A2lEditor.App.ViewModels;

/// <summary>Apply MAP 后的逐条清单行（2026-09-27 评审 P1-5：对象名 + 旧地址 + 新地址 + 行号）。</summary>
public sealed record MapUpdateRow(
    string ObjectName,
    string OldAddress,
    string NewAddress,
    int Line);

/// <summary>
/// Apply MAP 结果报告——VM 经 <see cref="MainWindowViewModel.MapApplyReportRequested"/>
/// 事件交给 MainWindow 弹清单对话框。此前 result.AppliedUpdates（对象名+新地址+行区间）
/// 在 GUI 被整个丢掉，状态栏只剩两个数（评审 §5.2-4）。
/// </summary>
public sealed record MapApplyReport(
    IReadOnlyList<MapUpdateRow> Updates,
    IReadOnlyList<string> SkippedReasons);
