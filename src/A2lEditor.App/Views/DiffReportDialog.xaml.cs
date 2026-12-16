using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using A2lEditor.App.Diff;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;

namespace A2lEditor.App.Views;

public partial class DiffReportDialog : Window
{
    private string? _baselinePath;
    private string? _comparedPath;
    private A2lDiffReport? _lastReport;
    private IReadOnlyList<DiffEntryBuilder.DiffEntryRow> _allEntries =
        Array.Empty<DiffEntryBuilder.DiffEntryRow>();

    /// <summary>
    /// P1-4：双击 diff 条目请求跳转（目标文件路径 + 1-based 行号）。
    /// MainWindow 决定目标文件是否是编辑器当前打开的文件。
    /// </summary>
    public event Action<string, int>? NavigateToFileLineRequested;

    public DiffReportDialog()
    {
        InitializeComponent();
    }

    private string? PickA2lFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ASAP2 文件（*.a2l）|*.a2l|所有文件|*.*",
            Title = "选择 .a2l 文件"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    /// <summary>换文件后旧比对结果立即作废：报告、条目、选中态都跟着当前文件走。</summary>
    private void InvalidateComparison()
    {
        _lastReport = null;
        _allEntries = Array.Empty<DiffEntryBuilder.DiffEntryRow>();
        ApplyFilter(FilterBox.Text);
        ReportBox.Text = "";
        SummaryBlock.Text = "请选择两个 .a2l 文件，然后点击“比较”。";
    }

    private void OnSelectBaseline(object sender, RoutedEventArgs e)
    {
        var path = PickA2lFile();
        if (path is null) return;
        _baselinePath = path;
        BaselinePathBox.Text = path;
        InvalidateComparison();
    }

    private void OnSelectCompared(object sender, RoutedEventArgs e)
    {
        var path = PickA2lFile();
        if (path is null) return;
        _comparedPath = path;
        ComparedPathBox.Text = path;
        InvalidateComparison();
    }

    private void OnCompare(object sender, RoutedEventArgs e)
    {
        if (_baselinePath is null || _comparedPath is null)
        {
            SummaryBlock.Text = "请先选择两个文件。";
            return;
        }

        if (!File.Exists(_baselinePath))
        {
            SummaryBlock.Text = $"文件不存在：{_baselinePath}";
            return;
        }
        if (!File.Exists(_comparedPath))
        {
            SummaryBlock.Text = $"文件不存在：{_comparedPath}";
            return;
        }

        try
        {
            Mouse.OverrideCursor = Cursors.Wait;

            var doc1 = A2lDocument.LoadFromFile(_baselinePath);
            var doc2 = A2lDocument.LoadFromFile(_comparedPath);

            var service = new A2lDiffService();
            _lastReport = service.DiffDocuments(doc1, doc2, _baselinePath, _comparedPath);

            // P1-4：报告同时展开为可过滤/可跳转的条目行。
            _allEntries = DiffEntryBuilder.Build(_lastReport, doc1, doc2);
            ApplyFilter(FilterBox.Text);

            ReportBox.Text = FormatReport(_lastReport);

            if (!_lastReport.HasChanges)
            {
                SummaryBlock.Text = "所有块均未变化。";
            }
            else
            {
                SummaryBlock.Text = $"汇总：新增 {_lastReport.TotalAdded}，删除 {_lastReport.TotalRemoved}，修改 {_lastReport.TotalModified}";
            }
        }
        catch (Exception ex)
        {
            // 失败不能留旧报告冒充本次比对结果。
            _lastReport = null;
            _allEntries = Array.Empty<DiffEntryBuilder.DiffEntryRow>();
            ApplyFilter(FilterBox.Text);
            SummaryBlock.Text = $"错误：{ex.Message}";
            ReportBox.Text = "";
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private void OnSaveMerged(object sender, RoutedEventArgs e)
    {
        if (_baselinePath is null || _comparedPath is null)
        {
            SummaryBlock.Text = "请先执行比较。";
            return;
        }
        if (_lastReport is null)
        {
            SummaryBlock.Text = "请先执行比较。";
            return;
        }

        try
        {
            Mouse.OverrideCursor = Cursors.Wait;

            var doc1 = A2lDocument.LoadFromFile(_baselinePath);
            var doc2 = A2lDocument.LoadFromFile(_comparedPath);

            // 交互式冲突审查
            Mouse.OverrideCursor = null;
            var conflictDlg = new MergeConflictDialog(_lastReport)
            {
                Owner = this
            };
            if (conflictDlg.ShowDialog() != true)
            {
                SummaryBlock.Text = "已取消合并。";
                return;
            }
            var acceptedChanges = conflictDlg.GetAcceptedChanges();
            Mouse.OverrideCursor = Cursors.Wait;

            var service = new A2lMergeService(new A2lDiffService());
            var result = service.Merge(doc1, doc2, _baselinePath, _comparedPath, acceptedChanges);

            if (result.MergedDocument is null)
            {
                SummaryBlock.Text = "合并没有产生结果。";
                return;
            }

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "ASAP2 文件（*.a2l）|*.a2l|所有文件|*.*",
                FileName = "merged.a2l"
            };
            if (dlg.ShowDialog() != true) return;

            new A2lDocumentWriter().WriteToFile(result.MergedDocument, dlg.FileName);
            SummaryBlock.Text = $"合并结果已保存：{Path.GetFileName(dlg.FileName)}（应用了 {result.AppliedCount} 处变更）";
        }
        catch (Exception ex)
        {
            SummaryBlock.Text = $"合并失败：{ex.Message}";
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private void OnCopyReport(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ReportBox.Text)) return;
        try
        {
            Clipboard.SetText(ReportBox.Text);
            SummaryBlock.Text = "报告已复制到剪贴板。";
        }
        catch
        {
            SummaryBlock.Text = "复制到剪贴板失败。";
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    // ====================================================================
    // P1-4：结果过滤 + 双击跳转
    // ====================================================================

    private void OnFilterChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => ApplyFilter(FilterBox.Text);

    private void ApplyFilter(string? filter)
    {
        if (EntriesList is null) return; // XAML 尚未初始化完
        var view = _allEntries.Where(r => r.Matches(filter)).ToList();
        EntriesList.ItemsSource = view;
        FilterCountBlock.Text = _allEntries.Count == 0
            ? ""
            : $"{view.Count} / {_allEntries.Count} 条变更";
    }

    private void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntriesList.SelectedItem is not DiffEntryBuilder.DiffEntryRow row) return;
        var (path, line) = row.PreferJump(_baselinePath, _comparedPath);
        if (path is null || line <= 0)
        {
            SummaryBlock.Text = "该条目未定位到源行（未找到对应模块/块）。";
            return;
        }
        NavigateToFileLineRequested?.Invoke(path, line);
    }

    // ====================================================================
    // 报告格式化（与 CLI 输出格式一致）
    // ====================================================================

    internal static string FormatReport(A2lDiffReport report)
    {
        var short1 = report.BaselinePath is not null
            ? Path.GetFileName(report.BaselinePath) : "?";
        var short2 = report.ComparedPath is not null
            ? Path.GetFileName(report.ComparedPath) : "?";

        var w = new StringWriter();

        w.WriteLine($"A2L 差异：{short1} ↔ {short2}");
        w.WriteLine(new string('=', 50));
        w.WriteLine();

        // 文档级变化
        var docChanges = report.DocumentChanges.Where(fc => !fc.IsUnchanged).ToList();
        if (docChanges.Count > 0)
        {
            w.WriteLine("[文档] — 修改");
            foreach (var fc in docChanges)
                w.WriteLine($"    {fc.FieldName}: {fc.OldValue} → {fc.NewValue}");
            w.WriteLine();
        }

        // 模块级
        foreach (var mod in report.ModuleDiffs)
        {
            int added, removed, modified;
            CountModuleChanges(mod, out added, out removed, out modified);

            if (added == 0 && removed == 0 && modified == 0 && mod.ModParChange is null)
                continue;

            var label = mod.Kind switch
            {
                DiffKind.Added => "新增",
                DiffKind.Removed => "删除",
                DiffKind.Modified => "修改",
                _ => "未变",
            };

            w.WriteLine($"[MODULE] {mod.ModuleName} — {label}");

            // MOD_PAR
            if (mod.ModParChange is not null)
            {
                w.WriteLine($"    ─ MOD_PAR — 修改");
                w.WriteLine($"        {mod.ModParChange.OldValue} → {mod.ModParChange.NewValue}");
            }

            // P0-3：模块注释
            if (mod.CommentChange is not null)
            {
                w.WriteLine($"    ─ 模块注释 — 修改");
                w.WriteLine($"        {mod.CommentChange.OldValue} → {mod.CommentChange.NewValue}");
            }

            WriteBlockDiffs(w, mod.MeasurementDiffs);
            WriteBlockDiffs(w, mod.CharacteristicDiffs);
            WriteBlockDiffs(w, mod.AxisPtsDiffs);
            WriteBlockDiffs(w, mod.AxisPtsXDiffs);
            WriteBlockDiffs(w, mod.CompuMethodDiffs);
            WriteBlockDiffs(w, mod.RecordLayoutDiffs);
            WriteBlockDiffs(w, mod.GroupDiffs);
            WriteBlockDiffs(w, mod.AxisDescrDiffs);
            WriteBlockDiffs(w, mod.UserRightsDiffs);
            WriteBlockDiffs(w, mod.VersionInfoDiffs);
            WriteBlockDiffs(w, mod.MemorySegmentDiffList);
            WriteBlockDiffs(w, mod.UnknownBlockDiffList);
            WriteBlockDiffs(w, mod.IfDataDiffList);

            w.WriteLine();
        }

        w.Write($"汇总：新增 {report.TotalAdded}，删除 {report.TotalRemoved}，修改 {report.TotalModified}");
        if (!report.HasChanges)
            w.Write(" — 所有块均未变化。");

        return w.ToString();
    }

    private static void WriteBlockDiffs(TextWriter w, System.Collections.Generic.IReadOnlyList<BlockDiff> diffs)
    {
        foreach (var block in diffs)
        {
            if (block.Kind == DiffKind.Unchanged) continue;

            var label = block.Kind switch
            {
                DiffKind.Added => "新增",
                DiffKind.Removed => "删除",
                DiffKind.Modified => "修改",
                _ => "",
            };

            w.WriteLine($"    ─ {block.BlockType} {block.BlockName} — {label}");

            foreach (var fc in block.FieldChanges)
            {
                w.WriteLine($"        {fc.FieldName}: {fc.OldValue} → {fc.NewValue}");
            }
        }
    }

    private static void CountModuleChanges(ModuleDiff mod,
        out int added, out int removed, out int modified)
    {
        added = CountKind(mod.MeasurementDiffs, DiffKind.Added)
              + CountKind(mod.CharacteristicDiffs, DiffKind.Added)
              + CountKind(mod.AxisPtsDiffs, DiffKind.Added)
              + CountKind(mod.AxisPtsXDiffs, DiffKind.Added)
              + CountKind(mod.CompuMethodDiffs, DiffKind.Added)
              + CountKind(mod.RecordLayoutDiffs, DiffKind.Added)
              + CountKind(mod.GroupDiffs, DiffKind.Added)
              + CountKind(mod.AxisDescrDiffs, DiffKind.Added)
              + CountKind(mod.UserRightsDiffs, DiffKind.Added)
              + CountKind(mod.VersionInfoDiffs, DiffKind.Added)
              + CountKind(mod.MemorySegmentDiffList, DiffKind.Added)
              + CountKind(mod.UnknownBlockDiffList, DiffKind.Added)
              + CountKind(mod.IfDataDiffList, DiffKind.Added);

        removed = CountKind(mod.MeasurementDiffs, DiffKind.Removed)
                + CountKind(mod.CharacteristicDiffs, DiffKind.Removed)
                + CountKind(mod.AxisPtsDiffs, DiffKind.Removed)
                + CountKind(mod.AxisPtsXDiffs, DiffKind.Removed)
                + CountKind(mod.CompuMethodDiffs, DiffKind.Removed)
                + CountKind(mod.RecordLayoutDiffs, DiffKind.Removed)
                + CountKind(mod.GroupDiffs, DiffKind.Removed)
                + CountKind(mod.AxisDescrDiffs, DiffKind.Removed)
                + CountKind(mod.UserRightsDiffs, DiffKind.Removed)
                + CountKind(mod.VersionInfoDiffs, DiffKind.Removed)
                + CountKind(mod.MemorySegmentDiffList, DiffKind.Removed)
                + CountKind(mod.UnknownBlockDiffList, DiffKind.Removed)
                + CountKind(mod.IfDataDiffList, DiffKind.Removed);

        modified = CountKind(mod.MeasurementDiffs, DiffKind.Modified)
                 + CountKind(mod.CharacteristicDiffs, DiffKind.Modified)
                 + CountKind(mod.AxisPtsDiffs, DiffKind.Modified)
                 + CountKind(mod.AxisPtsXDiffs, DiffKind.Modified)
                 + CountKind(mod.CompuMethodDiffs, DiffKind.Modified)
                 + CountKind(mod.RecordLayoutDiffs, DiffKind.Modified)
                 + CountKind(mod.GroupDiffs, DiffKind.Modified)
                 + CountKind(mod.AxisDescrDiffs, DiffKind.Modified)
                 + CountKind(mod.UserRightsDiffs, DiffKind.Modified)
                 + CountKind(mod.VersionInfoDiffs, DiffKind.Modified)
                 + CountKind(mod.MemorySegmentDiffList, DiffKind.Modified)
                 + CountKind(mod.UnknownBlockDiffList, DiffKind.Modified)
                 + CountKind(mod.IfDataDiffList, DiffKind.Modified);
    }

    private static int CountKind(System.Collections.Generic.IReadOnlyList<BlockDiff> diffs, DiffKind kind) =>
        diffs.Count(d => d.Kind == kind);
}
