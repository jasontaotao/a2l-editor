using A2lEditor.App.Tests.Controls;
using A2lEditor.App.Views;
using A2lEditor.Core.Diff;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests;

public class MergeConflictDialogTests
{
    [Fact]
    public void ChangeItem_DefaultAccepted_IsTrue()
    {
        var item = new ChangeItem();
        item.Accepted.Should().BeTrue();
    }

    [Fact]
    public void ChangeItem_AddedKind_IsGreen()
    {
        var item = new ChangeItem { KindLabel = "ADDED" };
        item.KindColor.Should().Be(System.Windows.Media.Brushes.Green);
    }

    [Fact]
    public void ChangeItem_RemovedKind_IsRed()
    {
        var item = new ChangeItem { KindLabel = "REMOVED" };
        item.KindColor.Should().Be(System.Windows.Media.Brushes.Red);
    }

    [Fact]
    public void ChangeItem_ModifiedKind_IsDodgerBlue()
    {
        var item = new ChangeItem { KindLabel = "MODIFIED" };
        item.KindColor.Should().Be(System.Windows.Media.Brushes.DodgerBlue);
    }

    [Fact]
    public void Dialog_ModuleWithOnlyCompuMethodChanges_ShowsItems()
    {
        // v0.20: CountChanges 只统计 MeasurementDiffs → 该模块被整体跳过。
        StaRunner.Run(() =>
        {
            var noDiffs = Array.Empty<BlockDiff>();
            var mod = new ModuleDiff("TestModule", DiffKind.Modified,
                noDiffs, noDiffs, noDiffs, noDiffs,
                new[]
                {
                    new BlockDiff("COMPU_METHOD", "CM1", DiffKind.Modified,
                        new[] { new FieldChange("CoeffA", "1", "2") }),
                },
                noDiffs, noDiffs, noDiffs, noDiffs, noDiffs, null);
            var report = new A2lDiffReport("a.a2l", "b.a2l", DiffKind.Modified,
                Array.Empty<FieldChange>(), new[] { mod });

            var dlg = new MergeConflictDialog(report);

            dlg.GetAcceptedChanges().Should().Contain("TestModule:COMPU_METHOD:CM1",
                "非 Measurement 块的变更必须进入对话框（module 命名空间键）");
        });
    }

    [Fact]
    public void Dialog_ModParChange_UsesModuleScopedKey()
    {
        StaRunner.Run(() =>
        {
            var noDiffs = Array.Empty<BlockDiff>();
            var mod = new ModuleDiff("TestModule", DiffKind.Modified,
                noDiffs, noDiffs, noDiffs, noDiffs, noDiffs, noDiffs, noDiffs,
                noDiffs, noDiffs, noDiffs,
                new FieldChange("ModPar", "old", "new"));
            var report = new A2lDiffReport("a.a2l", "b.a2l", DiffKind.Modified,
                Array.Empty<FieldChange>(), new[] { mod });

            var dlg = new MergeConflictDialog(report);

            dlg.GetAcceptedChanges().Should().Contain("TestModule:MOD_PAR");
        });
    }
}
