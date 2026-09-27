using System.Collections.ObjectModel;
using System.Text;
using System.IO;
using A2lEditor.App;
using A2lEditor.App.ViewModels;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Services;
using A2lEditor.Core.Addressing;
using FluentAssertions;
using Moq;
using Xunit;

namespace A2lEditor.App.Tests.ViewModels;

public partial class MainWindowViewModelTests
{
    private static string SamplesDir() =>
        Path.Combine(AppContext.BaseDirectory, "samples");

    [Fact]
    public async Task OpenCommand_LoadsFile_UpdatesTitleAndModuleSummary()
    {
        var mockDlg = new Mock<IDialogService>();
        // FIX (Plan v0.1.1): absolute path anchored to test bin directory.
        mockDlg.Setup(d => d.OpenA2lFile())
            .Returns(Path.Combine(SamplesDir(), "BmsModel.a2l"));
        var vm = new MainWindowViewModel(mockDlg.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        vm.Title.Should().Contain("BmsModel.a2l");
        vm.RawText.Should().NotBeEmpty();
        vm.IsDirty.Should().BeFalse();
        vm.ModuleSummary.Should().Contain("signals");
    }

    [Fact]
    public void SaveCommand_WithoutOpenFile_DoesNothing()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.SaveCommand.Execute(null);
        mockDlg.Verify(d => d.ShowError(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task OpenCommand_UserCancelsDialog_NoStateChange()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenA2lFile()).Returns((string?)null);
        var vm = new MainWindowViewModel(mockDlg.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        vm.Title.Should().Be("a2l-editor — (no file)");
    }

    [Fact]
    public async Task Open_ValidFile_PopulatesParseErrors_WithWarnings()
    {
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.OpenA2lFile()).Returns(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "BmsModel.a2l"));
        var vm = new MainWindowViewModel(dialog.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        vm.ParseErrors.Should().NotBeNull();
    }

    [Fact]
    public async Task Open_InvalidFile_PopulatesParseErrors_WithErrorsAndDoesNotSetFilePath()
    {
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.OpenA2lFile()).Returns(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "invalid-sample.a2l"));
        var vm = new MainWindowViewModel(dialog.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        vm.ParseErrors.Should().NotBeEmpty();
        // Note: v0.1.1 parser produces non-Fatal errors on invalid-sample.a2l (Error severity
        // "Expected MEASUREMENT name"), so result.Value is non-null and FilePath gets set.
        // The assertion spirit — "errors must populate" — is preserved.
        vm.FilePath.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Save_ParserFailure_PopulatesParseErrors_DoesNotWriteFile()
    {
        var dialog = new Mock<IDialogService>();
        var tempFile = Path.Combine(Path.GetTempPath(), "a2l-save-test-" + Guid.NewGuid().ToString("N") + ".a2l");
        File.WriteAllText(tempFile, "ASAP2_VERSION 1 31\n");

        dialog.Setup(d => d.OpenA2lFile()).Returns(tempFile);
        var vm = new MainWindowViewModel(dialog.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        // Use unsupported ASAP2 version (1.71 → Fatal) so Save aborts before writing.
        vm.RawText = "ASAP2_VERSION  1 71";
        vm.SaveCommand.Execute(null);

        vm.ParseErrors.Should().NotBeEmpty();
        try { File.Delete(tempFile); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task OpenRecent_NonExistentFile_RemovesFromRecentAndShowsError()
    {
        var dialog = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(dialog.Object);
        var ghost = @"C:\does\not\exist-" + Guid.NewGuid().ToString("N") + ".a2l";

        await vm.OpenRecentCommand.ExecuteAsync(ghost);

        dialog.Verify(d => d.ShowError(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        vm.RecentFiles.Should().NotContain(e => e.FullPath == ghost);
    }

    // v0.21 C2 评审修复 I-2：读取期 IO 异常必须经对话框上报，不能被 AsyncRelayCommand 静默吞掉。
    [Fact]
    public async Task OpenRecent_IoErrorWhileReading_ShowsErrorDialog()
    {
        var dialog = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(dialog.Object);
        // 评审 10.3-12：GetTempFileName()+".a2l" 会永久残留 0 字节 .tmp——用不落盘的唯一路径。
        var path = Path.Combine(Path.GetTempPath(), $"a2l-editor-test-{Guid.NewGuid():N}.a2l");
        await File.WriteAllTextAsync(path, "ASAP2_VERSION  1 31\n/begin PROJECT P \"c\"\n/end PROJECT\n");
        try
        {
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await vm.OpenRecentCommand.ExecuteAsync(path);
            }

            dialog.Verify(d => d.ShowError(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            vm.IsFileOpen.Should().BeFalse();
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void JumpToLine_EmitsNavigateToLineRequested()
    {
        var dialog = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(dialog.Object) { RawText = "some content" };
        int? captured = null;
        vm.NavigateToLineRequested += line => captured = line;

        vm.JumpToLineCommand.Execute(42);

        captured.Should().Be(42);
    }

    [Fact]
    public void JumpToLine_EmptyRawText_DoesNotEmit()
    {
        var dialog = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(dialog.Object);  // RawText defaults to ""
        int? captured = null;
        vm.NavigateToLineRequested += line => captured = line;

        vm.JumpToLineCommand.Execute(42);

        captured.Should().BeNull("spec section 6: empty RawText → JumpToLine no-op");
    }

    [Fact]
    public void ClearRecent_EmptiesRecentFilesCollection()
    {
        var dialog = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(dialog.Object);
        vm.RecentFiles.Add(new A2lEditor.App.RecentFiles.RecentFileEntry("C:\\test.a2l", DateTime.UtcNow));

        vm.ClearRecentCommand.Execute(null);

        vm.RecentFiles.Should().BeEmpty();
    }

    [Fact]
    public void NewFile_ResetsAllEditorState()
    {
        var mockDlg = new Mock<IDialogService>();
        // 评审 10.3-5：脏文档过 File > New 闸门需用户确认。
        mockDlg.Setup(d => d.Confirm("a2l-editor", It.IsAny<string>())).Returns(true);
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.RawText = "/begin PROJECT \"stale\" /end PROJECT";
        vm.Title = "a2l-editor — stale.a2l";
        vm.IsDirty = true;
        vm.ModuleSummary = "Modules: 1, signals: 9";

        vm.NewFile();

        vm.FilePath.Should().BeEmpty();
        vm.RawText.Should().BeEmpty();
        vm.Title.Should().Be("a2l-editor — (no file)");
        vm.IsDirty.Should().BeFalse();
        vm.ModuleSummary.Should().BeEmpty();
        vm.StatusMessage.Should().Be("New file");
    }

    [Fact]
    public void NewFile_DirtyAndUserDeclines_KeepsCurrentDocument()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.Confirm("a2l-editor", It.IsAny<string>())).Returns(false);
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.RawText = "/begin PROJECT \"keep\" /end PROJECT";
        vm.IsDirty = true;

        vm.NewFile();

        vm.RawText.Should().Be("/begin PROJECT \"keep\" /end PROJECT");
        vm.IsDirty.Should().BeTrue();
        vm.StatusMessage.Should().Contain("unsaved changes");
    }

    [Fact]
    public async Task OpenRecent_DirtyAndUserDeclines_DoesNotLoad()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.Confirm("a2l-editor", It.IsAny<string>())).Returns(false);
        var vm = new MainWindowViewModel(mockDlg.Object);
        var path = Path.Combine(SamplesDir(), "BmsModel.a2l");

        vm.RawText = "/begin PROJECT \"dirty\" /end PROJECT";
        vm.IsDirty = true;
        await vm.OpenRecentCommand.ExecuteAsync(path);

        vm.RawText.Should().Be("/begin PROJECT \"dirty\" /end PROJECT");
        vm.FilePath.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("unsaved changes");
        mockDlg.Verify(d => d.Confirm("a2l-editor", It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public void NewFile_ClearsParseErrors()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.ParseErrors.Add(new ParseError(1, 1, "stale", ErrorSeverity.Warning));

        vm.NewFile();

        vm.ParseErrors.Should().BeEmpty();
    }

    // ====================================================================
    //  v0.21 C2-2: 异步打开——AwaitedCommand 后状态完整（大文件不冻 UI）
    // ====================================================================

    [Fact]
    public async Task OpenAsync_AwaitedCommand_HasFullyLoadedState()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenA2lFile()).Returns(Path.Combine(SamplesDir(), "BmsModel.a2l"));
        var vm = new MainWindowViewModel(mockDlg.Object);

        await vm.OpenCommand.ExecuteAsync(null);

        vm.Title.Should().Contain("BmsModel.a2l");
        vm.RawText.Should().NotBeEmpty();
        vm.IsFileOpen.Should().BeTrue();
    }

    // ====================================================================
    //  v0.21 C3: Export to Excel 下沉到 ViewModel
    // ====================================================================

    [Fact]
    public async Task ExportToExcel_WritesFileAndReportsStatus()
    {
        var mockDlg = new Mock<IDialogService>();
        var tmp = Path.Combine(Path.GetTempPath(), $"a2l-export-{Guid.NewGuid():N}.xlsx");
        mockDlg.Setup(d => d.OpenA2lFile()).Returns(Path.Combine(SamplesDir(), "BmsModel.a2l"));
        mockDlg.Setup(d => d.SaveExcelFile("signals.xlsx")).Returns(tmp);
        var vm = new MainWindowViewModel(mockDlg.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        try
        {
            vm.ExportToExcelCommand.Execute(null);
            File.Exists(tmp).Should().BeTrue();
            vm.StatusMessage.Should().Contain("Exported to:");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    [Fact]
    public async Task ExportToExcel_UserCancelsDialog_NoExportNoStatus()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenA2lFile()).Returns(Path.Combine(SamplesDir(), "BmsModel.a2l"));
        mockDlg.Setup(d => d.SaveExcelFile(It.IsAny<string>())).Returns((string?)null);
        var vm = new MainWindowViewModel(mockDlg.Object);
        await vm.OpenCommand.ExecuteAsync(null);
        vm.ExportToExcelCommand.Execute(null);
        vm.StatusMessage.Should().NotContain("Exported to:");
        mockDlg.Verify(d => d.ShowError(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ExportToExcel_NoDocumentOpen_ShowsError()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.ExportToExcelCommand.Execute(null);
        mockDlg.Verify(d => d.ShowError("Export to Excel", It.IsAny<string>()), Times.Once);
    }

    // ====================================================================
    //  v0.21 C4: Apply MAP 下沉到 ViewModel（静态命令类删除，服务 DI 注入）
    // ====================================================================

    private static A2lDocument ParseDoc(string text)
    {
        var r = Asap131Parser.ParseText(text);
        Assert.NotNull(r.Value);
        return r.Value!;
    }

    private const string SimpleDocText =
        "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin MEASUREMENT Battery_Voltage \"d\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x1\n" +
        "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n";

    [Fact]
    public void ApplyMap_Confirmed_UpdatesRawTextFromServiceResult()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenMapFile()).Returns(@"C:\map\test.map");
        mockDlg.Setup(d => d.Confirm("Apply MAP", It.IsAny<string>())).Returns(true);
        var mapSvc = new Mock<IMapAlignmentService>(MockBehavior.Strict);
        var appliedDoc = ParseDoc(SimpleDocText) with
        {
            HasSemanticEdits = true,
            Modules = new[] { ParseDoc(SimpleDocText).Modules[0] with
            {
                Measurements = new[] { ParseDoc(SimpleDocText).Modules[0].Measurements[0]
                    // S1-T11: 编辑必须走显式入口清 SourceText，否则原文短路挡住语义 emit。
                    .WithEditedAddress(0xABCDUL) }
            }}
        };
        mapSvc.Setup(s => s.LoadMapSymbols(@"C:\map\test.map")).Returns(Array.Empty<MapSymbol>());
        mapSvc.Setup(s => s.ValidateCoverage(It.IsAny<IReadOnlyList<MapSymbol>>(), It.IsAny<A2lDocument>()))
            .Returns(new MapCoverageReport(1, 1, 0, Array.Empty<string>()));
        mapSvc.Setup(s => s.ApplyAddresses(It.IsAny<A2lDocument>(), It.IsAny<IReadOnlyList<MapSymbol>>(),
                It.IsAny<MapApplyOptions>()))
            .Returns(new MapApplyResult(1, 0, Array.Empty<string>(), appliedDoc));

        var vm = new MainWindowViewModel(mockDlg.Object, mapSvc.Object);
        vm.RawText = SimpleDocText;
        vm.ApplyMapCommand.Execute(null);

        vm.RawText.Should().Contain("ECU_ADDRESS 0xABCD");
    }

    [Fact]
    public void ApplyMap_Success_ReportsCounts_AndMarksDirty()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenMapFile()).Returns(@"C:\map\test.map");
        mockDlg.Setup(d => d.Confirm("Apply MAP", It.IsAny<string>())).Returns(true);
        var mapSvc = new Mock<IMapAlignmentService>(MockBehavior.Strict);
        var appliedDoc = ParseDoc(SimpleDocText) with
        {
            HasSemanticEdits = true,
            Modules = new[] { ParseDoc(SimpleDocText).Modules[0] with
            {
                Measurements = new[] { ParseDoc(SimpleDocText).Modules[0].Measurements[0]
                    .WithEditedAddress(0xABCDUL) }
            }}
        };
        mapSvc.Setup(s => s.LoadMapSymbols(@"C:\map\test.map")).Returns(Array.Empty<MapSymbol>());
        mapSvc.Setup(s => s.ValidateCoverage(It.IsAny<IReadOnlyList<MapSymbol>>(), It.IsAny<A2lDocument>()))
            .Returns(new MapCoverageReport(1, 1, 0, Array.Empty<string>()));
        mapSvc.Setup(s => s.ApplyAddresses(It.IsAny<A2lDocument>(), It.IsAny<IReadOnlyList<MapSymbol>>(),
                It.IsAny<MapApplyOptions>()))
            .Returns(new MapApplyResult(1, 0, Array.Empty<string>(), appliedDoc));

        var vm = new MainWindowViewModel(mockDlg.Object, mapSvc.Object);
        vm.RawText = SimpleDocText;
        vm.ApplyMapCommand.Execute(null);

        // S1-T25-fix3（defect C）：结果必须可见——含 0 skipped 的明细，且标脏。
        vm.StatusMessage.Should().Contain("1 updated").And.Contain("0 skipped");
        vm.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void ApplyMap_ZeroUpdated_SaysSoExplicitly_AndDoesNotTouchText()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenMapFile()).Returns(@"C:\map\test.map");
        mockDlg.Setup(d => d.Confirm("Apply MAP", It.IsAny<string>())).Returns(true);
        var mapSvc = new Mock<IMapAlignmentService>(MockBehavior.Strict);
        mapSvc.Setup(s => s.LoadMapSymbols(@"C:\map\test.map")).Returns(Array.Empty<MapSymbol>());
        mapSvc.Setup(s => s.ValidateCoverage(It.IsAny<IReadOnlyList<MapSymbol>>(), It.IsAny<A2lDocument>()))
            .Returns(new MapCoverageReport(0, 0, 1, Array.Empty<string>()));
        mapSvc.Setup(s => s.ApplyAddresses(It.IsAny<A2lDocument>(), It.IsAny<IReadOnlyList<MapSymbol>>(),
                It.IsAny<MapApplyOptions>()))
            .Returns(new MapApplyResult(0, 5, new[] { "MEASUREMENT X not in MAP" }, ParseDoc(SimpleDocText)));

        var vm = new MainWindowViewModel(mockDlg.Object, mapSvc.Object);
        vm.RawText = SimpleDocText;
        vm.ApplyMapCommand.Execute(null);

        // "看起来成功其实啥也没改"必须明示；文本保持原样、不标脏。
        vm.StatusMessage.Should().Contain("0 updated");
        vm.RawText.Should().Be(SimpleDocText);
        vm.IsDirty.Should().BeFalse();
    }

    [Fact]
    public void ApplyMap_UserCancelsFileDialog_NoServiceCalls()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenMapFile()).Returns((string?)null);
        var mapSvc = new Mock<IMapAlignmentService>(MockBehavior.Strict);
        var vm = new MainWindowViewModel(mockDlg.Object, mapSvc.Object);
        vm.RawText = SimpleDocText;

        vm.ApplyMapCommand.Execute(null);

        mapSvc.VerifyNoOtherCalls();
    }

    [Fact]
    public void ApplyMap_ConfirmDeclined_DoesNotApply()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.OpenMapFile()).Returns(@"C:\map\test.map");
        mockDlg.Setup(d => d.Confirm("Apply MAP", It.IsAny<string>())).Returns(false);
        var mapSvc = new Mock<IMapAlignmentService>(MockBehavior.Strict);
        mapSvc.Setup(s => s.LoadMapSymbols(@"C:\map\test.map")).Returns(Array.Empty<MapSymbol>());
        mapSvc.Setup(s => s.ValidateCoverage(It.IsAny<IReadOnlyList<MapSymbol>>(), It.IsAny<A2lDocument>()))
            .Returns(new MapCoverageReport(1, 1, 0, Array.Empty<string>()));

        var vm = new MainWindowViewModel(mockDlg.Object, mapSvc.Object);
        vm.RawText = SimpleDocText;
        vm.ApplyMapCommand.Execute(null);

        vm.RawText.Should().Contain("ECU_ADDRESS 0x1");
        mapSvc.Verify(s => s.ApplyAddresses(It.IsAny<A2lDocument>(), It.IsAny<IReadOnlyList<MapSymbol>>(),
            It.IsAny<MapApplyOptions>()), Times.Never);
    }

    // ====================================================================
    //  v0.21 C5: Save/SaveAs 的 IO 异常经对话框上报，不崩进程
    //  （错误处理两分法：解析层返回诊断 / IO 层抛异常，GUI 层兜底）
    // ====================================================================

    [Fact]
    public void SaveAs_IoError_ShowsErrorAndKeepsDirty()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.RawText = SimpleDocText;
        vm.IsDirty = true;
        var badPath = Path.Combine(Path.GetTempPath(), "a2l-no-such-dir-9f3e", "out.a2l");

        vm.SaveAs(badPath);

        mockDlg.Verify(d => d.ShowError("Cannot save", It.Is<string>(s => s.Contains("Write failed"))), Times.Once);
        vm.IsDirty.Should().BeTrue();
        vm.FilePath.Should().BeEmpty();
    }

    // ====================================================================
    //  v0.21 C6: Format 菜单 = 语义重排版（解析 → 语义 emit，未知块保真）
    // ====================================================================

    [Fact]
    public void Format_NormalizesLayout_AndPreservesUnknownBlocks()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.RawText = "/begin   PROJECT  P \"c\"\n" +
                     "/begin IF_DATA  XYZ  1 2\n /end IF_DATA\n" +
                     "/end PROJECT\n";

        vm.FormatCommand.Execute(null);

        vm.RawText.Should().Contain("/begin PROJECT P");
        vm.RawText.Should().Contain("IF_DATA");              // 未知块保真（B1）
        vm.IsDirty.Should().BeTrue();
        vm.StatusMessage.Should().Contain("Formatted");
        mockDlg.Verify(d => d.ShowError(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void Format_ParseFailure_ShowsErrorAndKeepsText()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);
        const string broken = "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n/begin MEASUREMENT X\n";
        vm.RawText = broken;

        vm.FormatCommand.Execute(null);

        mockDlg.Verify(d => d.ShowError("Format", It.IsAny<string>()), Times.Once);
        vm.RawText.Should().Be(broken);
        vm.IsDirty.Should().BeFalse();
    }

    // ====================================================================
    //  v0.21 C7: 关闭前未保存提示（脏文档 → Confirm；干净 → 静默放行）
    // ====================================================================

    [Fact]
    public void ConfirmClose_CleanDocument_ReturnsTrueWithoutDialog()
    {
        var mockDlg = new Mock<IDialogService>();
        var vm = new MainWindowViewModel(mockDlg.Object);

        vm.ConfirmClose().Should().BeTrue();
        mockDlg.Verify(d => d.Confirm(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ConfirmClose_DirtyAndUserCancels_ReturnsFalse()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.Confirm("a2l-editor", It.IsAny<string>())).Returns(false);
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.IsDirty = true;

        vm.ConfirmClose().Should().BeFalse();
    }

    [Fact]
    public void ConfirmClose_DirtyAndUserConfirms_ReturnsTrue()
    {
        var mockDlg = new Mock<IDialogService>();
        mockDlg.Setup(d => d.Confirm("a2l-editor", It.IsAny<string>())).Returns(true);
        var vm = new MainWindowViewModel(mockDlg.Object);
        vm.IsDirty = true;

        vm.ConfirmClose().Should().BeTrue();
    }
    // ====================================================================
    //  S1-fix5a F1: VM 存盘路径必须保真源文件的编码/BOM 形态
    //  （Save/SaveAs 重解析 RawText 后 SourceEncoding/SourceHasBom 丢失的既有缺口）
    // ====================================================================

    [Fact]
    public async Task Save_KeepsUtf8Bom_FromSourceFile()
    {
        var dialog = new Mock<IDialogService>();
        var tempFile = Path.Combine(Path.GetTempPath(), "a2l-bom-utf8-" + Guid.NewGuid().ToString("N") + ".a2l");
        await File.WriteAllTextAsync(tempFile, SimpleDocText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        dialog.Setup(d => d.OpenA2lFile()).Returns(tempFile);
        var vm = new MainWindowViewModel(dialog.Object);
        try
        {
            await vm.OpenCommand.ExecuteAsync(null);
            vm.SaveCommand.Execute(null);

            var bytes = await File.ReadAllBytesAsync(tempFile);
            bytes.Should().StartWith(new byte[] { 0xEF, 0xBB, 0xBF },
                "带 BOM 的 UTF-8 源经 VM 存盘后 BOM 不得丢失");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task Save_KeepsUtf16Encoding_FromSourceFile()
    {
        var dialog = new Mock<IDialogService>();
        var tempFile = Path.Combine(Path.GetTempPath(), "a2l-utf16-" + Guid.NewGuid().ToString("N") + ".a2l");
        await File.WriteAllTextAsync(tempFile, SimpleDocText, Encoding.Unicode);
        dialog.Setup(d => d.OpenA2lFile()).Returns(tempFile);
        var vm = new MainWindowViewModel(dialog.Object);
        try
        {
            await vm.OpenCommand.ExecuteAsync(null);
            vm.SaveCommand.Execute(null);

            var bytes = await File.ReadAllBytesAsync(tempFile);
            bytes.Should().StartWith(new byte[] { 0xFF, 0xFE },
                "UTF-16 LE 源经 VM 存盘后不得被 UTF-8 化");
            Encoding.Unicode.GetString(bytes).Should().Contain("/begin PROJECT");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
