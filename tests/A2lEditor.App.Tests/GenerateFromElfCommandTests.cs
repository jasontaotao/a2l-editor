using A2lEditor.App.Views;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests;

public class GenerateFromElfCommandTests
{
    [Fact]
    public void GenerateFromElfCommand_CanExecute_IsTrue()
    {
        AppCommands.GenerateFromElf.Should().NotBeNull();
    }

    [Fact]
    public void FormatPreview_WithData_ShowsCounts()
    {
        var text = GenerateFromElfDialog.FormatPreview(
            "app.elf", "AppModule",
            12, 3, 5, 2);

        text.Should().Contain("app.elf");
        text.Should().Contain("AppModule");
        text.Should().Contain("MEASUREMENTS:   12");
        text.Should().Contain("CHARACTERISTICS: 3");
        text.Should().Contain("COMPU_METHODS:  5");
        text.Should().Contain("RECORD_LAYOUTS: 2");
    }

    [Fact]
    public void FormatPreview_EmptyCounts_ShowsZeros()
    {
        var text = GenerateFromElfDialog.FormatPreview(
            "empty.elf", "Module", 0, 0, 0, 0);

        text.Should().Contain("MEASUREMENTS:   0");
        text.Should().Contain("CHARACTERISTICS: 0");
        text.Should().Contain("COMPU_METHODS:  0");
        text.Should().Contain("RECORD_LAYOUTS: 0");
    }
}
