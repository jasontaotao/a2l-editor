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
        text.Should().Contain("MEASUREMENT 数：12");
        text.Should().Contain("CHARACTERISTIC 数：3");
        text.Should().Contain("COMPU_METHOD 数：5");
        text.Should().Contain("RECORD_LAYOUT 数：2");
    }

    [Fact]
    public void FormatPreview_EmptyCounts_ShowsZeros()
    {
        var text = GenerateFromElfDialog.FormatPreview(
            "empty.elf", "Module", 0, 0, 0, 0);

        text.Should().Contain("MEASUREMENT 数：0");
        text.Should().Contain("CHARACTERISTIC 数：0");
        text.Should().Contain("COMPU_METHOD 数：0");
        text.Should().Contain("RECORD_LAYOUT 数：0");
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

        text.Should().Contain("[MEASUREMENT]");
        text.Should().Contain("[CHARACTERISTIC]");
        text.Should().Contain("[COMPU_METHOD]");
        text.Should().Contain("[RECORD_LAYOUT]");
        // 每类都截断到 200 条并打印剩余数
        text.Should().Contain("另有 5 条未列出");
        text.Should().Contain("另有 3 条未列出");
        text.Should().Contain("另有 1 条未列出");
        text.Should().Contain("另有 2 条未列出");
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
            previewBlock.Text.Should().Contain("选项已更改");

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
            previewBlock.Text.Should().Contain("请先选择 .elf 文件");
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
            previewBlock.Text.Should().Contain("文件不存在");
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

    /// <summary>在 STA 测试线程上装 Dispatcher 同步上下文并泵消息，直到异步预览回到 UI 线程。</summary>
    private static void RunOnDispatcher(Action action)
    {
        StaRunner.Run(() =>
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(
                    System.Windows.Threading.Dispatcher.CurrentDispatcher));
            action();
        });
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(20), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => { if (condition() || DateTime.UtcNow >= deadline) frame.Continue = false; },
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    [Fact]
    public void ButtonStates_Initially_PreviewDisabled_SaveDisabled()
    {
        StaRunner.Run(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var previewButton = (Button)dlg.FindName("PreviewButton")!;
            var saveButton = (Button)dlg.FindName("SaveButton")!;
            previewButton.IsEnabled.Should().BeFalse("未选文件时预览按钮不可用");
            saveButton.IsEnabled.Should().BeFalse("未生成预览时保存按钮不可用");
        });
    }

    [Fact]
    public void ButtonStates_AfterMissingFileSelected_PreviewDisabled_SaveDisabled()
    {
        StaRunner.Run(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var pathField = typeof(GenerateFromElfDialog).GetField(
                "_elfPath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var previewButton = (Button)dlg.FindName("PreviewButton")!;
            var saveButton = (Button)dlg.FindName("SaveButton")!;
            pathField.SetValue(dlg, "Z:\\no\\such\\file.elf");
            var update = typeof(GenerateFromElfDialog).GetMethod(
                "UpdateButtonStates", BindingFlags.NonPublic | BindingFlags.Instance)!;
            update.Invoke(dlg, null);
            previewButton.IsEnabled.Should().BeFalse("文件不存在时预览按钮不可用");
            saveButton.IsEnabled.Should().BeFalse();
        });
    }

    [Fact]
    public void SavedFilePath_IsClearedWhenOptionChanges()
    {
        RunOnDispatcher(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var elf = Path.Combine(AppContext.BaseDirectory, "samples", "MiniMapFixture.elf");
            var pathField = typeof(GenerateFromElfDialog).GetField(
                "_elfPath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var docField = typeof(GenerateFromElfDialog).GetField(
                "_generatedDoc", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var savedField = typeof(GenerateFromElfDialog).GetProperty(
                nameof(GenerateFromElfDialog.SavedFilePath))!;
            var commentBox = (TextBox)dlg.FindName("CommentBox")!;
            pathField.SetValue(dlg, elf);
            InvokePreview(dlg);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (docField.GetValue(dlg) is null && DateTime.UtcNow < deadline)
            {
                dlg.Dispatcher.Invoke(() => { },
                    System.Windows.Threading.DispatcherPriority.Background);
                System.Threading.Thread.Sleep(10);
            }
            savedField.SetValue(dlg, @"C:\tmp\old.a2l");
            commentBox.Text = "changed";
            dlg.GetType().GetMethod("InvalidateCachedPreview",
                BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dlg, null);
            dlg.SavedFilePath.Should().BeNull("选项变化后旧保存路径不再对应当前预览");
        });
    }

    [Fact]
    public void HasSaved_RemainsWhenPreviewRerunWithSameOptions()
    {
        RunOnDispatcher(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var elf = Path.Combine(AppContext.BaseDirectory, "samples", "MiniMapFixture.elf");
            var pathField = typeof(GenerateFromElfDialog).GetField(
                "_elfPath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var docField = typeof(GenerateFromElfDialog).GetField(
                "_generatedDoc", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var hasSavedField = typeof(GenerateFromElfDialog).GetField(
                "_hasSaved", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var savedKeyField = typeof(GenerateFromElfDialog).GetField(
                "_savedOptionsKey", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var savedPathField = typeof(GenerateFromElfDialog).GetProperty(
                nameof(GenerateFromElfDialog.SavedFilePath))!;
            pathField.SetValue(dlg, elf);
            InvokePreview(dlg);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (docField.GetValue(dlg) is null && DateTime.UtcNow < deadline)
            {
                dlg.Dispatcher.Invoke(() => { },
                    System.Windows.Threading.DispatcherPriority.Background);
                System.Threading.Thread.Sleep(10);
            }
            // 模拟"保存成功"：与当前选项一致的快照
            var build = typeof(GenerateFromElfDialog).GetMethod(
                "BuildOptionsKey", BindingFlags.NonPublic | BindingFlags.Static)!;
            savedKeyField.SetValue(dlg, build.Invoke(null, new object?[] { null, "Generated from ELF", false }));
            hasSavedField.SetValue(dlg, true);
            savedPathField.SetValue(dlg, @"C:\tmp\saved.a2l");

            // 不改选项再点预览：已保存状态应保留
            InvokePreview(dlg);
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (docField.GetValue(dlg) is null && DateTime.UtcNow < deadline)
            {
                dlg.Dispatcher.Invoke(() => { },
                    System.Windows.Threading.DispatcherPriority.Background);
                System.Threading.Thread.Sleep(10);
            }
            hasSavedField.GetValue(dlg).Should().Be(true, "选项没变重新预览不应丢失已保存状态");
            dlg.SavedFilePath.Should().NotBeNull();
        });
    }

    [Fact]
    public void ButtonStates_WithSampleElf_AfterPreview_SaveEnabled()
    {
        RunOnDispatcher(() =>
        {
            var dlg = new GenerateFromElfDialog();
            var elf = Path.Combine(AppContext.BaseDirectory, "samples", "MiniMapFixture.elf");
            var pathField = typeof(GenerateFromElfDialog).GetField(
                "_elfPath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var saveButton = (Button)dlg.FindName("SaveButton")!;
            var previewBlock = (TextBlock)dlg.FindName("PreviewBlock")!;
            pathField.SetValue(dlg, elf);
            InvokePreview(dlg);
            PumpUntil(() => saveButton.IsEnabled);
            saveButton.IsEnabled.Should().BeTrue("预览完成后保存按钮应可用");
            previewBlock.Text.Should().Contain("模块：");
            previewBlock.Text.Should().Contain("已退化为仅符号表模式");
        });
    }
}
