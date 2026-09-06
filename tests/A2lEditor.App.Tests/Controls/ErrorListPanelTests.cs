using System.Collections.ObjectModel;
using System.Windows.Controls;
using A2lEditor.App.Controls;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests.Controls;

/// <summary>
/// Regression tests for the v0.20 ErrorListPanel disconnection: the panel
/// previously never received ParseErrors (binding pointed at the UserControl
/// itself), so count/auto-expand never fired. All tests run on STA via
/// StaRunner (FrameworkElement ctor requirement).
/// </summary>
public class ErrorListPanelTests
{
    private static ErrorListPanel CreatePanel(ObservableCollection<ParseError> errors)
    {
        var panel = new ErrorListPanel { DataContext = errors };
        return panel;
    }

    [Fact]
    public void CountText_ReflectsErrorCount()
    {
        StaRunner.Run(() =>
        {
            var errors = new ObservableCollection<ParseError>
            {
                new(3, 1, "w1", ErrorSeverity.Warning),
                new(7, 2, "w2", ErrorSeverity.Warning),
            };
            var panel = CreatePanel(errors);
            var count = (TextBlock)panel.FindName("ErrorCountText");
            count!.Text.Should().Be("2");
        });
    }

    [Fact]
    public void CountText_EmptyCollection_ShowsZero()
    {
        StaRunner.Run(() =>
        {
            var panel = CreatePanel(new ObservableCollection<ParseError>());
            var count = (TextBlock)panel.FindName("ErrorCountText");
            count!.Text.Should().Be("0");
        });
    }

    [Fact]
    public void Expander_AutoExpands_OnFirstErrorBatch()
    {
        StaRunner.Run(() =>
        {
            var panel = CreatePanel(new ObservableCollection<ParseError>
            {
                new(1, 1, "w", ErrorSeverity.Warning),
            });
            var expander = (Expander)panel.FindName("ErrorExpander");
            expander!.IsExpanded.Should().BeTrue();
        });
    }

    [Fact]
    public void Expander_ManualCollapse_NotReExpandedByLaterErrors()
    {
        StaRunner.Run(() =>
        {
            var errors = new ObservableCollection<ParseError>
            {
                new(1, 1, "w", ErrorSeverity.Warning),
            };
            var panel = CreatePanel(errors);
            var expander = (Expander)panel.FindName("ErrorExpander");
            expander!.IsExpanded = false; // user collapses it
            errors.Add(new ParseError(2, 1, "w2", ErrorSeverity.Warning));
            expander.IsExpanded.Should().BeFalse("auto-expand must fire only once");
        });
    }

    [Fact]
    public void ListItems_ReflectErrors()
    {
        StaRunner.Run(() =>
        {
            var errors = new ObservableCollection<ParseError>
            {
                new(3, 1, "w1", ErrorSeverity.Warning),
                new(7, 2, "w2", ErrorSeverity.Warning),
            };
            var panel = CreatePanel(errors);
            // StaRunner's STA thread never runs the Dispatcher; WPF binding
            // evaluation can be queued, so drain it synchronously before asserting.
            panel.Dispatcher.Invoke(() => { },
                System.Windows.Threading.DispatcherPriority.ContextIdle);
            var list = (ListBox)panel.FindName("ErrorList");
            list!.Items.Count.Should().Be(2,
                "ErrorList.ItemsSource must bind the DataContext (the errors collection), " +
                "not the UserControl itself (v0.20 bug: '{Binding ParseErrors, ElementName=Root}' " +
                "resolved against a type with no ParseErrors property and failed silently)");
        });
    }
}
