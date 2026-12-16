using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using A2lEditor.App;
using A2lEditor.App.Tests.Controls;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests;

/// <summary>
/// Menu skeleton tests for MainWindow (v0.7 Task 2).
///
/// Verifies the 5 top-level menus (File / Edit / View / Tools / Help) plus key
/// sub-items. All tests run on STA via StaRunner because MainWindow's ctor
/// constructs WPF FrameworkElements which require single-threaded apartment.
/// </summary>
public class MainWindowMenuTests
{
    [Fact]
    public void Menu_HasFiveTopLevelItems()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var named = window.FindName("MainMenu");
            named.Should().NotBeNull("MainWindow must expose a named 'MainMenu' element");
            var menu = (Menu)named;
            menu.Items.Count.Should().Be(5);
            ((MenuItem)menu.Items[0]).Header.ToString().Should().Contain("文件");
            ((MenuItem)menu.Items[1]).Header.ToString().Should().Contain("编辑");
            ((MenuItem)menu.Items[2]).Header.ToString().Should().Contain("视图");
            ((MenuItem)menu.Items[3]).Header.ToString().Should().Contain("工具");
            ((MenuItem)menu.Items[4]).Header.ToString().Should().Contain("帮助");
        });
    }

    [Fact]
    public void EditMenu_HasUndoRedoCutCopyPasteFind()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var menu = (Menu)window.FindName("MainMenu")!;
            var editMenu = (MenuItem)menu.Items[1];
            editMenu.Header.ToString().Should().Contain("编辑");
            var subItems = editMenu.Items.OfType<MenuItem>().Select(m => m.Header.ToString()).ToList();
            subItems.Should().Contain(h => h.Replace("_", "").Contains("撤销"));
            subItems.Should().Contain(h => h.Replace("_", "").Contains("重做"));
            subItems.Should().Contain(h => h.Replace("_", "").Contains("剪切"));
            subItems.Should().Contain(h => h.Replace("_", "").Contains("复制"));
            subItems.Should().Contain(h => h.Replace("_", "").Contains("粘贴"));
            subItems.Should().Contain(h => h.Replace("_", "").Contains("查找"));
        });
    }

    [Fact]
    public void ToolsMenu_HasValidateAndFormat()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var menu = (Menu)window.FindName("MainMenu")!;
            var toolsMenu = (MenuItem)menu.Items[3];
            toolsMenu.Header.ToString().Should().Contain("工具");
            var subItems = toolsMenu.Items.OfType<MenuItem>().Select(m => m.Header.ToString()).ToList();
            subItems.Should().Contain(h => h.Contains("校验"));
            subItems.Should().Contain(h => h.Contains("格式化"));
            subItems.Should().Contain(h => h.Replace("_", "").Contains("从 ELF 生成"));
        });
    }
}