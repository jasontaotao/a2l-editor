using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using A2lEditor.Core;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;

namespace A2lEditor.App.Views;

public partial class GenerateFromElfDialog : Window
{
    private const int MaxDetailRowsPerCategory = 200;
    private const string DefaultComment = "Generated from ELF";

    private A2lDocument? _generatedDoc;
    private string? _elfPath;
    private bool _hasSaved;
    private string? _savedOptionsKey;
    private bool _closed;
    private int _previewRequestId;
    private bool _suppressOptionEvents;
    private readonly DispatcherTimer _previewDebounce;

    /// <summary>本次对话框内最后保存成功的文件路径（未保存或预览已失效则为 null）。</summary>
    public string? SavedFilePath { get; private set; }

    public GenerateFromElfDialog()
    {
        // 构造期控件初始化引发的 TextChanged 一律忽略；此标志必须在 InitializeComponent 之前生效。
        _suppressOptionEvents = true;
        InitializeComponent();
        _previewDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _previewDebounce.Tick += OnPreviewDebounceTick;
        _suppressOptionEvents = false;
        UpdateButtonStates();
    }

    // ====================================================================
    // 事件处理
    // ====================================================================

    private void OnBrowseElf(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ELF 文件（*.elf）|*.elf|所有文件|*.*",
            Title = "选择 ELF 文件"
        };
        if (dlg.ShowDialog() != true) return;

        _previewDebounce.Stop();
        _previewRequestId++;            // 作废在途的旧请求
        _elfPath = dlg.FileName;
        // 换文件：旧保存结果和旧预览都不再对应当前文件。
        _hasSaved = false;
        _savedOptionsKey = null;
        SavedFilePath = null;
        ElfPathBox.Text = dlg.FileName;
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
        if (_closed || _elfPath is null) return;
        _ = RunPreviewAsync();
    }

    private async Task RunPreviewAsync()
    {
        if (_closed) return;

        if (string.IsNullOrEmpty(_elfPath))
        {
            _generatedDoc = null;
            PreviewBlock.Text = "请先选择 .elf 文件。";
            DetailBox.Text = "";
            UpdateButtonStates();
            return;
        }

        if (!File.Exists(_elfPath))
        {
            _generatedDoc = null;
            PreviewBlock.Text = $"文件不存在：{_elfPath}";
            DetailBox.Text = "";
            UpdateButtonStates();
            return;
        }

        // 反复触发（浏览后自动、改选项、再点预览）时只保留最后一次请求的结果，
        // 防止早发出的旧请求晚回来把新结果的缓存覆盖掉。
        _previewRequestId++;
        var requestId = _previewRequestId;
        var path = _elfPath;
        var moduleName = string.IsNullOrWhiteSpace(ModuleBox.Text) ? null : ModuleBox.Text.Trim();
        var comment = string.IsNullOrWhiteSpace(CommentBox.Text) ? DefaultComment : CommentBox.Text.Trim();
        var symtabOnly = SymtabOnlyBox.IsChecked == true;

        SetBusy(true);
        try
        {
            // 真实 ELF 完整模式解析 DWARF 约 1 秒：生成与 DWARF 可用性判断都放后台线程，
            // 避免 UI 冻结（GetElfDwarfFallbackReason 会读 .debug_info/.debug_abbrev 整节字节）。
            var (doc, fallbackReason) = await Task.Run(() =>
            {
                var reason = symtabOnly ? null : Asap2PackageApi.GetElfDwarfFallbackReason(path);
                var d = Asap2PackageApi.GenerateA2lFromElf(path, moduleName, comment, symtabOnly);
                return (d, reason);
            });
            if (requestId != _previewRequestId || _closed)
                return;   // 已有更新的预览请求或窗口已关闭：丢弃过期结果

            _generatedDoc = doc;
            // 新预览内容对应的是当前选项：只有与上次保存时的选项快照一致才保留「已保存」，
            // 否则之前的保存不再代表当前预览内容。
            var optionsKey = BuildOptionsKey(moduleName, comment, symtabOnly);
            if (!string.Equals(optionsKey, _savedOptionsKey, StringComparison.Ordinal))
            {
                _hasSaved = false;
                SavedFilePath = null;
            }

            var module = doc.Modules is [var m, ..]
                ? m : throw new InvalidOperationException("生成文档中没有 MODULE。");
            var preview = FormatPreview(
                Path.GetFileName(path),
                module.Name,
                module.Measurements.Count,
                module.Characteristics.Count,
                module.CompuMethods.Count,
                module.RecordLayouts.Count);

            PreviewBlock.Text = $"模块：{module.Name} — " +
                $"{module.Measurements.Count} 个 MEASUREMENT，" +
                $"{module.Characteristics.Count} 个 CHARACTERISTIC，" +
                $"{module.CompuMethods.Count} 个 COMPU_METHOD，" +
                $"{module.RecordLayouts.Count} 个 RECORD_LAYOUT" +
                (fallbackReason is null
                    ? ""
                    : $"（无可用 DWARF：{DescribeFallbackReason(fallbackReason)}，已退化为仅符号表模式）");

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
        if (_elfPath is not null)
            _previewDebounce.Start();
    }

    private void OnOptionCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressOptionEvents) return;
        InvalidateCachedPreview();
        _previewDebounce.Stop();
        if (_elfPath is not null)
            _ = RunPreviewAsync();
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
            FileName = _elfPath is null
                ? "generated.a2l"
                : Path.GetFileNameWithoutExtension(_elfPath) + ".a2l"
        };
        if (dlg.ShowDialog() != true) return;

        SetBusy(true);
        try
        {
            new A2lDocumentWriter().WriteToFile(_generatedDoc, dlg.FileName);
            _hasSaved = true;
            _savedOptionsKey = BuildOptionsKey(
                string.IsNullOrWhiteSpace(ModuleBox.Text) ? null : ModuleBox.Text.Trim(),
                string.IsNullOrWhiteSpace(CommentBox.Text) ? DefaultComment : CommentBox.Text.Trim(),
                SymtabOnlyBox.IsChecked == true);
            SavedFilePath = dlg.FileName;
            PreviewBlock.Text = $"A2L 已保存到：{Path.GetFileName(dlg.FileName)}";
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
                "生成的 A2L 尚未保存，确定关闭吗？",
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
        var ready = !string.IsNullOrEmpty(_elfPath) && File.Exists(_elfPath);
        PreviewButton.IsEnabled = ready;
        SaveButton.IsEnabled = _generatedDoc is not null;
    }

    private static string BuildOptionsKey(string? moduleName, string comment, bool symtabOnly)
        => (moduleName ?? "") + "" + comment + "" + (symtabOnly ? "1" : "0");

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
        return $"文件：{fileName}\n" +
               $"模块：{moduleName}\n" +
               $"MEASUREMENT 数：{measurementCount}\n" +
               $"CHARACTERISTIC 数：{characteristicCount}\n" +
               $"COMPU_METHOD 数：{compuMethodCount}\n" +
               $"RECORD_LAYOUT 数：{recordLayoutCount}";
    }

    /// <summary>构建详细对象列表文本（每类最多列 MaxDetailRowsPerCategory 条，防止大 ELF 卡 UI）。</summary>
    internal static string BuildDetailText(A2lModule module)
    {
        using var w = new StringWriter();

        if (module.Measurements.Count > 0)
        {
            w.WriteLine("[MEASUREMENT]");
            foreach (var m in module.Measurements.Take(MaxDetailRowsPerCategory))
                w.WriteLine($"  {m.Name}  ({m.DataType})  ECUA=0x{m.EcuAddress:X}");
            AppendTruncation(w, module.Measurements.Count);
        }

        if (module.Characteristics.Count > 0)
        {
            if (module.Measurements.Count > 0) w.WriteLine();
            w.WriteLine("[CHARACTERISTIC]");
            foreach (var c in module.Characteristics.Take(MaxDetailRowsPerCategory))
                w.WriteLine(c.EcuAddress is { } charAddr ? $"  {c.Name}  ECUA=0x{charAddr:X}" : $"  {c.Name}  ECUA=");
            AppendTruncation(w, module.Characteristics.Count);
        }

        if (module.CompuMethods.Count > 0)
        {
            if (module.Measurements.Count > 0 || module.Characteristics.Count > 0) w.WriteLine();
            w.WriteLine("[COMPU_METHOD]");
            foreach (var cm in module.CompuMethods.Take(MaxDetailRowsPerCategory))
                w.WriteLine($"  {cm.Name}  ({cm.ConversionType})");
            AppendTruncation(w, module.CompuMethods.Count);
        }

        if (module.RecordLayouts.Count > 0)
        {
            if (module.Measurements.Count > 0 || module.Characteristics.Count > 0 || module.CompuMethods.Count > 0) w.WriteLine();
            w.WriteLine("[RECORD_LAYOUT]");
            foreach (var rl in module.RecordLayouts.Take(MaxDetailRowsPerCategory))
                w.WriteLine($"  {rl.Name}");
            AppendTruncation(w, module.RecordLayouts.Count);
        }

        return w.ToString();
    }

    private static void AppendTruncation(StringWriter w, int total)
    {
        if (total > MaxDetailRowsPerCategory)
            w.WriteLine($"  ...（另有 {total - MaxDetailRowsPerCategory} 条未列出）");
    }

    /// <summary>把 Core 返回的 DWARF 退化原因（英文判据串）映射为界面中文说明。</summary>
    internal static string DescribeFallbackReason(string reason) => reason switch
    {
        "no .debug_info" => "缺少 .debug_info 节",
        "no usable .debug_info" => ".debug_info 节过短不可用",
        "no .debug_abbrev" => "缺少 .debug_abbrev 节",
        _ => reason,
    };
}
