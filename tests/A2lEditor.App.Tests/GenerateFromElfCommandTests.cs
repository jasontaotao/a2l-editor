using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using A2lEditor.App.Tests.Controls;
using A2lEditor.App.Views;
using A2lEditor.Core;
using A2lEditor.Core.Model;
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

    [Fact]
    public void BuildDetailText_CapsEveryCategoryAtMaxRows()
    {
        var measurements = Enumerable.Range(0, 205).Select(i => new A2lMeasurement(
            $"m{i}", "", A2lDataType.ULONG, "CM_DEFAULT", "0", "0", "0", "0",
            0x1000UL + (ulong)i, new LineRange(0, 0))).ToList();
        var characteristics = Enumerable.Range(0, 203).Select(i => new A2lCharacteristic(
            $"c{i}", "", "VALUE", "Scalar_ULONG", 0x2000UL + (ulong)i,
            "0", "0", null, "CM_DEFAULT", new LineRange(0, 0))).ToList();
        var compuMethods = Enumerable.Range(0, 201).Select(i => new A2lCompuMethod(
            $"cm{i}", "", "LINEAR", "%.2", "", new CoeffsLinearConversion(1.0, 0.0),
            new LineRange(0, 0))).ToList();
        var recordLayouts = Enumerable.Range(0, 202).Select(i => new A2lRecordLayout(
            $"rl{i}", Array.Empty<RecordLayoutEntry>(), new LineRange(0, 0))).ToList();
        var module = BuildModule(measurements, characteristics, compuMethods, recordLayouts);

        var text = GenerateFromElfDialog.BuildDetailText(module);

        text.Should().Contain("[MEASUREMENTS]");
        text.Should().Contain("[CHARACTERISTICS]");
        text.Should().Contain("[COMPU_METHODS]");
        text.Should().Contain("[RECORD_LAYOUTS]");
        // 每类都截断到 200 条并打印剩余数
        text.Should().Contain("  ... (5 more)");
        text.Should().Contain("  ... (3 more)");
        text.Should().Contain("  ... (1 more)");
        text.Should().Contain("  ... (2 more)");
        text.Should().Contain("  m199  ");
        text.Should().NotContain("  m200  ");
        text.Should().Contain("  c199  ");
        text.Should().NotContain("  c200  ");
        text.Should().Contain("  cm199  ");
        text.Should().NotContain("  cm200  ");
        text.Should().Contain("  rl199");
        text.Should().NotContain("  rl200");
    }

    [Fact]
    public void OptionChange_AfterPreview_ClearsCachedDocumentAndDetail()
    {
        StaRunner.Run(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var docField = typeof(GenerateFromElfDialog).GetField(
                "_generatedDoc", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var moduleBox = (TextBox)dlg.FindName("ModuleBox")!;
            var commentBox = (TextBox)dlg.FindName("CommentBox")!;
            var symtabOnlyBox = (CheckBox)dlg.FindName("SymtabOnlyBox")!;
            var previewBlock = (TextBlock)dlg.FindName("PreviewBlock")!;
            var detailBox = (TextBox)dlg.FindName("DetailBox")!;
            var cachedDoc = CachedDocument();

            docField.SetValue(dlg, cachedDoc);
            detailBox.Text = "stale detail";
            moduleBox.Text = "RenamedModule";
            docField.GetValue(dlg).Should().BeNull("Module 编辑后旧预览文档必须失效");
            detailBox.Text.Should().BeEmpty();
            previewBlock.Text.Should().Contain("Options changed");

            docField.SetValue(dlg, cachedDoc);
            commentBox.Text = "Changed comment";
            docField.GetValue(dlg).Should().BeNull("Comment 编辑后旧预览文档必须失效");

            docField.SetValue(dlg, cachedDoc);
            symtabOnlyBox.IsChecked = true;
            docField.GetValue(dlg).Should().BeNull("Symtab-only 切换后旧预览文档必须失效");
        });
    }

    [Fact]
    public void Preview_NoPath_ClearsCachedDocumentAndDetail()
    {
        StaRunner.Run(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var docField = typeof(GenerateFromElfDialog).GetField(
                "_generatedDoc", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var previewBlock = (TextBlock)dlg.FindName("PreviewBlock")!;
            var detailBox = (TextBox)dlg.FindName("DetailBox")!;
            docField.SetValue(dlg, CachedDocument());
            detailBox.Text = "stale detail";

            InvokePreview(dlg);

            docField.GetValue(dlg).Should().BeNull();
            detailBox.Text.Should().BeEmpty();
            previewBlock.Text.Should().Contain("Please select an .elf file first.");
        });
    }

    [Fact]
    public void Preview_MissingFile_ClearsCachedDocumentAndDetail()
    {
        StaRunner.Run(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var docField = typeof(GenerateFromElfDialog).GetField(
                "_generatedDoc", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var pathField = typeof(GenerateFromElfDialog).GetField(
                "_elfPath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var previewBlock = (TextBlock)dlg.FindName("PreviewBlock")!;
            var detailBox = (TextBox)dlg.FindName("DetailBox")!;
            pathField.SetValue(dlg,
                Path.Combine(AppContext.BaseDirectory, "samples", "does-not-exist.elf"));
            docField.SetValue(dlg, CachedDocument());
            detailBox.Text = "stale detail";

            InvokePreview(dlg);

            docField.GetValue(dlg).Should().BeNull();
            detailBox.Text.Should().BeEmpty();
            previewBlock.Text.Should().Contain("File not found:");
        });
    }

    private static A2lModule BuildModule(
        IReadOnlyList<A2lMeasurement>? measurements = null,
        IReadOnlyList<A2lCharacteristic>? characteristics = null,
        IReadOnlyList<A2lCompuMethod>? compuMethods = null,
        IReadOnlyList<A2lRecordLayout>? recordLayouts = null) =>
        new("Mod", "comment",
            measurements ?? Array.Empty<A2lMeasurement>(),
            characteristics ?? Array.Empty<A2lCharacteristic>(),
            Array.Empty<A2lAxisPts>(),
            compuMethods ?? Array.Empty<A2lCompuMethod>(),
            recordLayouts ?? Array.Empty<A2lRecordLayout>(),
            Array.Empty<A2lGroup>(),
            null,
            Array.Empty<A2lAxisDescr>(),
            Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(),
            Array.Empty<A2lAxisPtsX>(),
            new LineRange(0, 0));

    private static A2lDocument CachedDocument() =>
        Asap2PackageApi.GenerateA2lFromElf(
            Path.Combine(AppContext.BaseDirectory, "samples", "MiniMapFixture.elf"),
            symtabOnly: true);

    private static void InvokePreview(GenerateFromElfDialog dlg)
    {
        var method = typeof(GenerateFromElfDialog).GetMethod(
            "OnPreview", BindingFlags.NonPublic | BindingFlags.Instance)!;
        method.Invoke(dlg, new object?[] { dlg, new RoutedEventArgs() });
    }
}
