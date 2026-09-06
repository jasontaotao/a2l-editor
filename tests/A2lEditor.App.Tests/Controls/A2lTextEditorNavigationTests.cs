using A2lEditor.App.Controls;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests.Controls;

public class A2lTextEditorNavigationTests
{
    [Fact]
    public void ScrollToLine_OutOfRangeLine_DoesNotThrow()
    {
        StaRunner.Run(() =>
        {
            var editor = new A2lTextEditor { Text = "line1\nline2\n" };
            var act = () => editor.ScrollToLine(999);
            act.Should().NotThrow();
        });
    }

    [Fact]
    public void ScrollToLine_EmptyText_DoesNotThrow()
    {
        StaRunner.Run(() =>
        {
            var editor = new A2lTextEditor();
            var act = () => editor.ScrollToLine(1);
            act.Should().NotThrow();
        });
    }

    [Fact]
    public void HighlightLine_OutOfRangeLine_DoesNotThrow()
    {
        StaRunner.Run(() =>
        {
            var editor = new A2lTextEditor { Text = "line1" };
            var act = () => editor.HighlightLine(999);
            act.Should().NotThrow();
        });
    }

    [Fact]
    public void ExternalClear_ClearsUndoStack()
    {
        StaRunner.Run(() =>
        {
            var editor = new A2lTextEditor { Text = "hello" };
            // Normalize away any undo state from the initial whole-document set,
            // then create genuine undo state the way user typing does.
            editor.Editor.Document.UndoStack.ClearAll();
            editor.Editor.Document.Insert(5, " world");
            editor.Editor.Document.UndoStack.CanUndo.Should().BeTrue(
                "sanity: an edit must exist before the external clear");

            editor.Text = ""; // File > New path
            editor.Editor.Document.UndoStack.CanUndo.Should().BeFalse(
                "Ctrl+Z after New must not resurrect the previous document");
        });
    }
}