using System.Windows;
using System.Windows.Controls;
using A2lEditor.App;
using A2lEditor.App.Tests.Controls;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests;

/// <summary>
/// v0.21 R2: Toggle Tree was an IsCheckable MenuItem with no Click handler —
/// checking it did nothing. Tests lock both states and the default.
/// </summary>
public class MainWindowToggleTreeTests
{
    private static (MenuItem item, ColumnDefinition column) Arrange(MainWindow window)
    {
        var item = (MenuItem)window.FindName("ToggleTreeMenuItem")!;
        var column = (ColumnDefinition)window.FindName("TreeColumn")!;
        return (item, column);
    }

    [Fact]
    public void Default_TreeColumnVisible()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var (_, column) = Arrange(window);
            column.Width.Value.Should().Be(280);
        });
    }

    [Fact]
    public void Uncheck_HidesTreeColumn()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var (item, column) = Arrange(window);
            item.IsChecked = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            column.Width.Value.Should().Be(0);
        });
    }

    [Fact]
    public void CheckAgain_RestoresTreeColumn()
    {
        StaRunner.Run(() =>
        {
            var window = new MainWindow();
            var (item, column) = Arrange(window);
            item.IsChecked = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            item.IsChecked = true;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            column.Width.Value.Should().Be(280);
        });
    }
}
