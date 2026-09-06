using System.Windows.Controls;
using A2lEditor.App;
using A2lEditor.App.Tests.Controls;
using A2lEditor.App.ViewModels;
using FluentAssertions;
using Moq;
using Xunit;

namespace A2lEditor.App.Tests;

/// <summary>
/// v0.21 C2-3: 大文件的树懒加载——RebuildTree 只建模块级条目（含占位符），
/// MEASUREMENT/CHARACTERISTIC 子节点在首次展开时才填充。
/// </summary>
public class ModuleTreeLazyLoadTests
{
    private const string TwoModuleText =
        "/begin PROJECT P \"c\"\n" +
        "/begin MODULE M1 \"m\"\n" +
        "/begin MEASUREMENT A \"a\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x1 /end MEASUREMENT\n" +
        "/begin MEASUREMENT B \"b\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x2 /end MEASUREMENT\n" +
        "/end MODULE\n" +
        "/begin MODULE M2 \"m\"\n" +
        "/begin MEASUREMENT C \"c\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x3 /end MEASUREMENT\n" +
        "/end MODULE\n" +
        "/end PROJECT\n";

    private static MainWindowViewModel VmWithText()
    {
        var vm = new MainWindowViewModel(new Mock<IDialogService>().Object)
        {
            RawText = TwoModuleText
        };
        return vm;
    }

    [Fact]
    public void RebuildTree_BuildsOnlyModuleItems()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var vm = VmWithText();
            window.RebuildTree(vm);
            window.ModuleTree.Items.Count.Should().Be(2);   // 只有模块条目，无急切子节点
        });
    }

    [Fact]
    public void ModuleExpand_PopulatesSignalChildrenLazily()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var vm = VmWithText();
            window.RebuildTree(vm);

            var mod = (TreeViewItem)window.ModuleTree.Items[0]!;
            mod.Header.Should().BeOfType<string>().And.Subject.Should().NotBeNull();
            ((string)mod.Header).Should().Contain("M1");
            mod.Items.Count.Should().Be(1);      // 占位符（展开箭头）
            mod.IsExpanded = true;               // 触发懒填充
            mod.Items.Count.Should().Be(2);      // 2 个 MEASUREMENT 子节点
            mod.Items.OfType<TreeViewItem>().Should().OnlyContain(i => i.Tag != null);
        });
    }
}
