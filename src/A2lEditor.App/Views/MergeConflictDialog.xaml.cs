using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using A2lEditor.Core.Diff;

namespace A2lEditor.App.Views;

public partial class MergeConflictDialog : Window
{
    private readonly ObservableCollection<ChangeItem> _items = new();

    public MergeConflictDialog(A2lDiffReport report)
    {
        InitializeComponent();
        LoadReport(report);
    }

    /// <summary>返回用户接受的变更集合（键格式 "BlockType:BlockName"）。</summary>
    public HashSet<string> GetAcceptedChanges()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in _items)
        {
            if (item.Accepted && item.ChangeKey is not null)
                set.Add(item.ChangeKey);
        }
        return set;
    }

    private void LoadReport(A2lDiffReport report)
    {
        foreach (var mod in report.ModuleDiffs)
        {
            int added, removed, modified;
            CountChanges(mod, out added, out removed, out modified);
            if (added == 0 && removed == 0 && modified == 0 && mod.ModParChange is null)
                continue;

            // 每个区块类型的变更
            AddBlockDiffs(mod.ModuleName, mod.MeasurementDiffs);
            AddBlockDiffs(mod.ModuleName, mod.CharacteristicDiffs);
            AddBlockDiffs(mod.ModuleName, mod.AxisPtsDiffs);
            AddBlockDiffs(mod.ModuleName, mod.AxisPtsXDiffs);
            AddBlockDiffs(mod.ModuleName, mod.CompuMethodDiffs);
            AddBlockDiffs(mod.ModuleName, mod.RecordLayoutDiffs);
            AddBlockDiffs(mod.ModuleName, mod.GroupDiffs);
            AddBlockDiffs(mod.ModuleName, mod.AxisDescrDiffs);
            AddBlockDiffs(mod.ModuleName, mod.UserRightsDiffs);
            AddBlockDiffs(mod.ModuleName, mod.VersionInfoDiffs);
            // P0-3：MEMORY_SEGMENT / 模块级未知块 / 模块级 IF_DATA 三路
            AddBlockDiffs(mod.ModuleName, mod.MemorySegmentDiffList);
            AddBlockDiffs(mod.ModuleName, mod.UnknownBlockDiffList);
            AddBlockDiffs(mod.ModuleName, mod.IfDataDiffList);

            // MOD_PAR（v0.21 B7: 键带 module 命名空间）
            if (mod.ModParChange is not null)
            {
                _items.Add(new ChangeItem
                {
                    Module = mod.ModuleName,
                    ChangeKey = $"{mod.ModuleName}:MOD_PAR",
                    Title = $"MOD_PAR ({mod.ModuleName})",
                    KindLabel = "MODIFIED",
                    Details = $"{mod.ModParChange.OldValue} → {mod.ModParChange.NewValue}",
                    Accepted = true,
                });
            }

            // P0-3：模块注释（MergeModule 以 "{module}:COMMENT" 键门控）
            if (mod.CommentChange is not null)
            {
                _items.Add(new ChangeItem
                {
                    Module = mod.ModuleName,
                    ChangeKey = $"{mod.ModuleName}:COMMENT",
                    Title = $"模块注释（{mod.ModuleName}）",
                    KindLabel = "MODIFIED",
                    Details = $"{mod.CommentChange.OldValue} → {mod.CommentChange.NewValue}",
                    Accepted = true,
                });
            }
        }

        ChangeList.ItemsSource = _items;

        var totalModified = _items.Count(i => i.KindLabel == "MODIFIED");
        var totalAdded = _items.Count(i => i.KindLabel == "ADDED");
        var totalRemoved = _items.Count(i => i.KindLabel == "REMOVED");

        if (_items.Count == 0)
        {
            SummaryBlock.Text = "未检测到变更，内容均为最新。";
        }
        else
        {
            SummaryBlock.Text =
                $"共 {_items.Count} 处变更：修改 {totalModified}，新增 {totalAdded}，删除 {totalRemoved}" +
                "（未勾选的变更将保留基准版本）";
        }
    }

    private void AddBlockDiffs(string moduleName, IReadOnlyList<BlockDiff> diffs)
    {
        foreach (var diff in diffs)
        {
            if (diff.Kind == DiffKind.Unchanged) continue;

            var details = diff.Kind == DiffKind.Modified
                ? string.Join("; ", diff.FieldChanges.Select(fc => $"{fc.FieldName}: {fc.OldValue} → {fc.NewValue}"))
                : "";

            // Removed 和 Added 以外的变更默认选中
            var isAccepted = diff.Kind != DiffKind.Removed;

            // v0.21 B7: 键带 module 命名空间 —— 不同模块的同名块互不株连。
            _items.Add(new ChangeItem
            {
                Module = moduleName,
                ChangeKey = $"{moduleName}:{diff.BlockType}:{diff.BlockName}",
                Title = $"{diff.BlockType} {diff.BlockName}",
                KindLabel = diff.Kind switch
                {
                    DiffKind.Added => "ADDED",
                    DiffKind.Removed => "REMOVED",
                    DiffKind.Modified => "MODIFIED",
                    _ => diff.Kind.ToString(),
                },
                Details = details,
                Accepted = isAccepted,
            });
        }
    }

    private static void CountChanges(ModuleDiff mod,
        out int added, out int removed, out int modified)
    {
        // v0.21 B7: 统计全部 10 类块 —— 只看 Measurement 会让其它块类型
        // 变更的模块在 LoadReport 里被 continue 整体跳过。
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

    private static int CountKind(IReadOnlyList<BlockDiff> diffs, DiffKind kind) =>
        diffs.Count(d => d.Kind == kind);

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

/// <summary>
/// 对话框中的单条变更条目（ViewModel）。
/// </summary>
public sealed class ChangeItem : INotifyPropertyChanged
{
    private bool _accepted = true;

    public string? Module { get; set; }
    public string? ChangeKey { get; set; }
    public string? Title { get; set; }
    public string? KindLabel { get; set; }
    public string? Details { get; set; }

    public bool Accepted
    {
        get => _accepted;
        set { _accepted = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Accepted))); }
    }

    /// <summary>界面显示用的中文变更类型（内部码 KindLabel 仍为 ADDED/REMOVED/MODIFIED，供合并逻辑与测试用）。</summary>
    public string KindLabelZh => KindLabel switch
    {
        "ADDED" => "新增",
        "REMOVED" => "删除",
        "MODIFIED" => "修改",
        _ => KindLabel ?? "",
    };

    public Brush KindColor => KindLabel switch
    {
        "ADDED" => Brushes.Green,
        "REMOVED" => Brushes.Red,
        "MODIFIED" => Brushes.DodgerBlue,
        _ => Brushes.Gray,
    };

    public event PropertyChangedEventHandler? PropertyChanged;
}
