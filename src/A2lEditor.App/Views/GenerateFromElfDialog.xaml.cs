using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using A2lEditor.Core;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;

namespace A2lEditor.App.Views;

public partial class GenerateFromElfDialog : Window
{
    private const int MaxDetailRowsPerCategory = 200;

    private A2lDocument? _generatedDoc;
    private string? _elfPath;

    public GenerateFromElfDialog()
    {
        InitializeComponent();
    }

    // ====================================================================
    // 事件处理
    // ====================================================================

    private void OnBrowseElf(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ELF files|*.elf|All files|*.*",
            Title = "Select .elf file"
        };
        if (dlg.ShowDialog() != true) return;

        _elfPath = dlg.FileName;
        ElfPathBox.Text = dlg.FileName;
        PreviewBlock.Text = "Click Preview to scan the file.";
        DetailBox.Text = "";
        _generatedDoc = null;
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_elfPath))
        {
            _generatedDoc = null;
            PreviewBlock.Text = "Please select an .elf file first.";
            DetailBox.Text = "";
            return;
        }

        if (!File.Exists(_elfPath))
        {
            _generatedDoc = null;
            PreviewBlock.Text = $"File not found: {_elfPath}";
            DetailBox.Text = "";
            return;
        }

        var path = _elfPath;
        var moduleName = string.IsNullOrWhiteSpace(ModuleBox.Text) ? null : ModuleBox.Text.Trim();
        var comment = string.IsNullOrWhiteSpace(CommentBox.Text) ? "Generated from ELF" : CommentBox.Text.Trim();
        var symtabOnly = SymtabOnlyBox.IsChecked == true;

        SetBusy(true);
        try
        {
            // 真实 ELF 完整模式解析 DWARF 约 1 秒：放后台线程，避免 UI 冻结。
            var doc = await Task.Run(() =>
                Asap2PackageApi.GenerateA2lFromElf(path, moduleName, comment, symtabOnly));
            _generatedDoc = doc;

            var module = doc.Modules is [var m, ..]
                ? m : throw new InvalidOperationException("Generated document has no modules.");
            var preview = FormatPreview(
                Path.GetFileName(path),
                module.Name,
                module.Measurements.Count,
                module.Characteristics.Count,
                module.CompuMethods.Count,
                module.RecordLayouts.Count);

            PreviewBlock.Text = $"Module: {module.Name} — " +
                $"{module.Measurements.Count} MEASUREMENTs, " +
                $"{module.Characteristics.Count} CHARACTERISTICs, " +
                $"{module.CompuMethods.Count} COMPU_METHODs, " +
                $"{module.RecordLayouts.Count} RECORD_LAYOUTs";

            DetailBox.Text = preview + "\n\n" + BuildDetailText(module);
        }
        catch (Exception ex)
        {
            PreviewBlock.Text = $"Error: {ex.Message}";
            DetailBox.Text = "";
            _generatedDoc = null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnOptionTextChanged(object sender, TextChangedEventArgs e) => InvalidateCachedPreview();

    private void OnOptionCheckChanged(object sender, RoutedEventArgs e) => InvalidateCachedPreview();

    // 选项变化后旧的预览缓存失效：避免 Save 写出与当前界面选项不一致的文档。
    private void InvalidateCachedPreview()
    {
        if (_generatedDoc is null)
            return;
        _generatedDoc = null;
        PreviewBlock.Text = "Options changed — click Preview to refresh.";
        DetailBox.Text = "";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_generatedDoc is null)
        {
            PreviewBlock.Text = "Please run Preview first.";
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ASAP2 files|*.a2l|All files|*.*",
            FileName = _elfPath is null
                ? "generated.a2l"
                : Path.GetFileNameWithoutExtension(_elfPath) + ".a2l"
        };
        if (dlg.ShowDialog() != true) return;

        SetBusy(true);
        try
        {
            new A2lDocumentWriter().WriteToFile(_generatedDoc, dlg.FileName);

            PreviewBlock.Text = $"A2L saved to: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            PreviewBlock.Text = $"Save error: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void SetBusy(bool busy)
    {
        BrowseButton.IsEnabled = !busy;
        PreviewButton.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy;
        // 生成期间禁用选项输入，防止异步返回后把旧选项生成的文档当成新选项缓存。
        ModuleBox.IsEnabled = !busy;
        CommentBox.IsEnabled = !busy;
        SymtabOnlyBox.IsEnabled = !busy;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
    }

    // ====================================================================
    // 格式化（测试用 internal static）
    // ====================================================================

    /// <summary>封面概要文本（测试用，无需 Window 实例化）。</summary>
    internal static string FormatPreview(
        string fileName,
        string moduleName,
        int measurementCount,
        int characteristicCount,
        int compuMethodCount,
        int recordLayoutCount)
    {
        return $"File: {fileName}\n" +
               $"Module: {moduleName}\n" +
               $"MEASUREMENTS:   {measurementCount}\n" +
               $"CHARACTERISTICS: {characteristicCount}\n" +
               $"COMPU_METHODS:  {compuMethodCount}\n" +
               $"RECORD_LAYOUTS: {recordLayoutCount}";
    }

    /// <summary>构建详细对象列表文本（每类最多列 MaxDetailRowsPerCategory 条，防止大 ELF 卡 UI）。</summary>
    internal static string BuildDetailText(A2lModule module)
    {
        using var w = new StringWriter();

        if (module.Measurements.Count > 0)
        {
            w.WriteLine("[MEASUREMENTS]");
            foreach (var m in module.Measurements.Take(MaxDetailRowsPerCategory))
                w.WriteLine($"  {m.Name}  ({m.DataType})  ECUA=0x{m.EcuAddress:X}");
            AppendTruncation(w, module.Measurements.Count);
        }

        if (module.Characteristics.Count > 0)
        {
            if (module.Measurements.Count > 0) w.WriteLine();
            w.WriteLine("[CHARACTERISTICS]");
            foreach (var c in module.Characteristics.Take(MaxDetailRowsPerCategory))
                w.WriteLine(c.EcuAddress is { } charAddr ? $"  {c.Name}  ECUA=0x{charAddr:X}" : $"  {c.Name}  ECUA=");
            AppendTruncation(w, module.Characteristics.Count);
        }

        if (module.CompuMethods.Count > 0)
        {
            if (module.Measurements.Count > 0 || module.Characteristics.Count > 0) w.WriteLine();
            w.WriteLine("[COMPU_METHODS]");
            foreach (var cm in module.CompuMethods.Take(MaxDetailRowsPerCategory))
                w.WriteLine($"  {cm.Name}  ({cm.ConversionType})");
            AppendTruncation(w, module.CompuMethods.Count);
        }

        if (module.RecordLayouts.Count > 0)
        {
            if (module.Measurements.Count > 0 || module.Characteristics.Count > 0 || module.CompuMethods.Count > 0) w.WriteLine();
            w.WriteLine("[RECORD_LAYOUTS]");
            foreach (var rl in module.RecordLayouts.Take(MaxDetailRowsPerCategory))
                w.WriteLine($"  {rl.Name}");
            AppendTruncation(w, module.RecordLayouts.Count);
        }

        return w.ToString();
    }

    private static void AppendTruncation(StringWriter w, int total)
    {
        if (total > MaxDetailRowsPerCategory)
            w.WriteLine($"  ... ({total - MaxDetailRowsPerCategory} more)");
    }
}
