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

    // 评审 10.3-10：Apply MAP / Format 整体替换文本后，光标不得跳回文件头。
    [Fact]
    public void TextReplaced_Wholesale_CaretStaysAnchored()
    {
        StaRunner.Run(() =>
        {
            var editor = new A2lTextEditor { Text = "alpha\nbeta\ngamma\n" };
            editor.Editor.CaretOffset = 8; // inside "beta"

            var replacement = "ALPHA\nBETA\nGAMMA\nDELTA\n";
            editor.Text = replacement;

            editor.Editor.Text.Should().Be(replacement);
            editor.Editor.CaretOffset.Should().Be(8,
                "wholesale replacement must preserve the caret offset");
        });
    }

    [Fact]
    public void TextReplaced_CaretBeyondNewLength_Clamps()
    {
        StaRunner.Run(() =>
        {
            var editor = new A2lTextEditor { Text = "a very long document with lots of text\n" };
            editor.Editor.CaretOffset = 30;

            editor.Text = "short";

            editor.Editor.CaretOffset.Should().Be(5,
                "caret must clamp to the end of the new text instead of throwing");
        });
    }
}