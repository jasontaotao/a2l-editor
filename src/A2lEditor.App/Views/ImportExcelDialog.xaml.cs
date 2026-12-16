using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Skeleton;

namespace A2lEditor.App.Views;

public partial class ImportExcelDialog : Window
{
    private const string DefaultComment = "Generated from Excel";

    private A2lDocument? _generatedDoc;
    private string? _excelPath;
    private bool _hasSaved;
    private string? _savedOptionsKey;

    /// <summary>本次对话框内最后保存成功的文件路径（未保存或预览已失效则为 null）。</summary>
    public string? SavedFilePath { get; private set; }
    private int _previewRequestId;
    private bool _suppressOptionEvents;
    private bool _closed;
    private readonly System.Windows.Threading.DispatcherTimer _previewDebounce;

    public ImportExcelDialog()
    {
        // 构造期控件初始化引发的 TextChanged 一律忽略；此标志必须在 InitializeComponent 之前生效。
        _suppressOptionEvents = true;
        InitializeComponent();
        _previewDebounce = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(400) };
        _previewDebounce.Tick += OnPreviewDebounceTick;
        _suppressOptionEvents = false;
        UpdateButtonStates();
    }

    // ====================================================================
    // 事件处理
    // ====================================================================

    private void OnBrowseExcel(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Excel 文件（*.xlsx）|*.xlsx|所有文件|*.*",
            Title = "选择 .xlsx 文件"
        };
        if (dlg.ShowDialog() != true) return;

        _previewDebounce.Stop();
        _previewRequestId++;            // 作废在途的旧请求
        _excelPath = dlg.FileName;
        // 换文件：旧保存结果和旧预览都不再对应当前文件。
        _hasSaved = false;
        _savedOptionsKey = null;
        SavedFilePath = null;
        ExcelPathBox.Text = dlg.FileName;
        PreviewBlock.Text = "正在生成预览...";
        DetailBox.Text = "";
        _generatedDoc = null;
        UpdateButtonStates();

        // 选完文件直接生成预览：少一次「选文件 → 点预览」的往返。
        _ = RunPreviewAsync();
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        _previewDebounce.Stop();
        _ = RunPreviewAsync();
    }

    private void OnPreviewDebounceTick(object? sender, EventArgs e)
    {
        _previewDebounce.Stop();
        if (_closed || _excelPath is null) return;
        _ = RunPreviewAsync();
    }

    private async System.Threading.Tasks.Task RunPreviewAsync()
    {
        if (string.IsNullOrEmpty(_excelPath))
        {
            _generatedDoc = null;
            PreviewBlock.Text = "请先选择 .xlsx 文件。";
            DetailBox.Text = "";
            UpdateButtonStates();
            return;
        }

        if (!File.Exists(_excelPath))
        {
            _generatedDoc = null;
            PreviewBlock.Text = $"文件不存在：{_excelPath}";
            DetailBox.Text = "";
            UpdateButtonStates();
            return;
        }

        _previewRequestId++;
        var requestId = _previewRequestId;
        var path = _excelPath;
        var sheet = string.IsNullOrWhiteSpace(SheetBox.Text) ? null : SheetBox.Text.Trim();
        var moduleName = string.IsNullOrWhiteSpace(ModuleBox.Text) ? "ImportedModule" : ModuleBox.Text.Trim();
        var comment = string.IsNullOrWhiteSpace(CommentBox.Text) ? DefaultComment : CommentBox.Text.Trim();

        SetBusy(true);
        try
        {
            var doc = await System.Threading.Tasks.Task.Run(() =>
            {
                var options = new SkeletonGenerateOptions(sheet, moduleName, comment);
                return new A2lSkeletonService().GenerateFromExcel(path, options);
            });
            if (requestId != _previewRequestId || _closed)
                return;   // 已有更新的预览请求或窗口已关闭：丢弃过期结果
            _generatedDoc = doc;
            // 新预览内容对应的是当前选项：只有与上次保存时的选项快照一致才保留「已保存」，
            // 否则之前的保存不再代表当前预览内容。
            var optionsKey = BuildOptionsKey(sheet, moduleName, comment);
            if (!string.Equals(optionsKey, _savedOptionsKey, StringComparison.Ordinal))
            {
                _hasSaved = false;
                SavedFilePath = null;
            }

            var module = doc.Modules is [var m, ..]
                ? m : throw new InvalidOperationException("生成文档中没有 MODULE。");
            var preview = FormatPreview(
                Path.GetFileName(path),
                moduleName,
                module.Measurements.Count,
                module.Characteristics.Count,
                module.CompuMethods.Count);

            PreviewBlock.Text = $"模块：{moduleName} — " +
                $"{module.Measurements.Count} 个 MEASUREMENT，" +
                $"{module.Characteristics.Count} 个 CHARACTERISTIC，" +
                $"{module.CompuMethods.Count} 个 COMPU_METHOD";

            DetailBox.Text = preview + "\n\n" + BuildDetailText(module);
        }
        catch (Exception ex)
        {
            if (requestId != _previewRequestId || _closed)
                return;
            PreviewBlock.Text = $"生成失败：{ex.Message}";
            DetailBox.Text = "";
            _generatedDoc = null;
            _hasSaved = false;
            _savedOptionsKey = null;
            SavedFilePath = null;
        }
        finally
        {
            if (requestId == _previewRequestId && !_closed)
            {
                SetBusy(false);
                UpdateButtonStates();
            }
        }
    }

    // 选项改动走防抖：输入过程中不打断用户按键，停手 400ms 后再刷新预览。
    private void OnOptionTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressOptionEvents) return;
        InvalidateCachedPreview();
        _previewDebounce.Stop();
        if (_excelPath is not null)
            _previewDebounce.Start();
    }

    // 选项变化后旧的预览缓存失效：避免 Save 写出与当前界面选项不一致的文档。
    private void InvalidateCachedPreview()
    {
        // 选项变了：作废在途预览（选项值已在发起前快照，结果可安全丢弃），
        // 这样生成中的选项框也不必禁用，不会打断用户输入。
        _previewRequestId++;
        _hasSaved = false;
        _savedOptionsKey = null;
        SavedFilePath = null;
        if (_generatedDoc is null)
            return;
        _generatedDoc = null;
        PreviewBlock.Text = "选项已更改，正在刷新预览...";
        DetailBox.Text = "";
        UpdateButtonStates();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_generatedDoc is null)
        {
            PreviewBlock.Text = "请先生成预览。";
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ASAP2 文件（*.a2l）|*.a2l|所有文件|*.*",
            FileName = _excelPath is null
                ? "skeleton.a2l"
                : Path.GetFileNameWithoutExtension(_excelPath) + ".a2l"
        };
        if (dlg.ShowDialog() != true) return;

        SetBusy(true);
        try
        {
            new A2lDocumentWriter().WriteToFile(_generatedDoc, dlg.FileName);
            _hasSaved = true;
            _savedOptionsKey = BuildOptionsKey(
                string.IsNullOrWhiteSpace(SheetBox.Text) ? null : SheetBox.Text.Trim(),
                string.IsNullOrWhiteSpace(ModuleBox.Text) ? "ImportedModule" : ModuleBox.Text.Trim(),
                string.IsNullOrWhiteSpace(CommentBox.Text) ? DefaultComment : CommentBox.Text.Trim());
            SavedFilePath = dlg.FileName;
            PreviewBlock.Text = $"A2L 骨架已保存到：{Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            // 保存失败：之前若成功保存过旧文件，不能让它冒充本次结果被自动打开。
            _hasSaved = false;
            _savedOptionsKey = null;
            SavedFilePath = null;
            PreviewBlock.Text = $"保存失败：{ex.Message}";
        }
        finally
        {
            SetBusy(false);
            UpdateButtonStates();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // 预览过但没保存就关窗：提醒一次，避免以为已经写出文件。
        if (_generatedDoc is not null && !_hasSaved)
        {
            var answer = MessageBox.Show(this,
                "生成的 A2L 骨架尚未保存，确定关闭吗？",
                "关闭确认", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK)
            {
                e.Cancel = true;
                return;
            }
        }
        // 关闭后作废在途预览并收尾，防止后台任务回来操作已关闭窗口、等待光标滞留。
        _closed = true;
        _previewRequestId++;
        _previewDebounce.Stop();
        Mouse.OverrideCursor = null;
        base.OnClosing(e);
    }

    private void SetBusy(bool busy)
    {
        BrowseButton.IsEnabled = !busy;
        PreviewButton.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy && _generatedDoc is not null;
        // 选项输入框保持可用：改选项会通过 _previewRequestId 作废在途预览，
        // 不会把旧选项生成的文档当成新选项缓存，因此不必禁用输入、打断用户。
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
    }

    private void UpdateButtonStates()
    {
        var ready = !string.IsNullOrEmpty(_excelPath) && File.Exists(_excelPath);
        PreviewButton.IsEnabled = ready;
        SaveButton.IsEnabled = _generatedDoc is not null;
    }

    private static string BuildOptionsKey(string? sheet, string moduleName, string comment)
        => (sheet ?? "") + "" + moduleName + "" + comment;

    // ====================================================================
    // 格式化（测试用 internal static）
    // ====================================================================

    /// <summary>封面概要文本（测试用，无需 Window 实例化）。</summary>
    internal static string FormatPreview(
        string fileName,
        string moduleName,
        int measurementCount,
        int characteristicCount,
        int compuMethodCount)
    {
        return $"文件：{fileName}\n" +
               $"模块：{moduleName}\n" +
               $"MEASUREMENT 数：{measurementCount}\n" +
               $"CHARACTERISTIC 数：{characteristicCount}\n" +
               $"COMPU_METHOD 数：{compuMethodCount}";
    }

    /// <summary>构建详细信号列表文本。</summary>
    private static string BuildDetailText(A2lModule module)
    {
        using var w = new StringWriter();

        if (module.Measurements.Count > 0)
        {
            w.WriteLine("[MEASUREMENT]");
            foreach (var m in module.Measurements)
                w.WriteLine($"  {m.Name}  ({m.DataType})  ECUA=0x{m.EcuAddress:X}");
        }

        if (module.Characteristics.Count > 0)
        {
            if (module.Measurements.Count > 0) w.WriteLine();
            w.WriteLine("[CHARACTERISTIC]");
            foreach (var c in module.Characteristics)
                w.WriteLine(c.EcuAddress is { } charAddr ? $"  {c.Name}  ECUA=0x{charAddr:X}" : $"  {c.Name}  ECUA=");
        }

        if (module.CompuMethods.Count > 0)
        {
            if (module.Measurements.Count > 0 || module.Characteristics.Count > 0) w.WriteLine();
            w.WriteLine("[COMPU_METHOD]");
            foreach (var cm in module.CompuMethods)
                w.WriteLine($"  {cm.Name}  ({cm.ConversionType})");
        }

        return w.ToString();
    }
}
