using System.Collections.ObjectModel;
using System.IO;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.App.RecentFiles;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Services;
using A2lEditor.Core.Skeleton;
using A2lEditor.Core.Validation;
using A2lEditor.Core.Addressing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace A2lEditor.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IDialogService _dialog;
    private readonly RecentFilesStore _recentStore;
    private readonly IMapAlignmentService _mapService;

    // S1-fix5a: 加载时实测的源文件编码/BOM 形态——Save/SaveAs 重解析后必须贴回 doc，
    // 否则写盘恒走 UTF-8 无 BOM（带 BOM 的 UTF-8 或 UTF-16 源编辑后存盘即失真）。
    private string? _sourceEncodingWebName;
    private bool _sourceHasBom;

    [ObservableProperty] private string _filePath = "";
    [ObservableProperty] private string _title = "a2l-editor — (no file)";
    [ObservableProperty] private string _rawText = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _moduleSummary = "";
    [ObservableProperty] private string _statusMessage = "Ready";

    [ObservableProperty] private ObservableCollection<ParseError> _parseErrors = new();
    [ObservableProperty] private ObservableCollection<RecentFileEntry> _recentFiles = new();
    [ObservableProperty] private string _recentFilesStatusMessage = "";

    public event Action<int>? NavigateToLineRequested;

    /// <summary>True when a file path is set (used to gate Save As / file-scoped commands).</summary>
    public bool IsFileOpen => !string.IsNullOrEmpty(FilePath);

    public MainWindowViewModel(IDialogService dialog)
        : this(dialog, new MapAlignmentService(new MapSymbolTableAdapter())) { }

    /// <summary>v0.21 C4: DI 主构造函数（App 的 ServiceCollection 解析此签名）。</summary>
    public MainWindowViewModel(IDialogService dialog, IMapAlignmentService mapService)
        : this(dialog, mapService, new RecentFilesStore()) { }

    internal MainWindowViewModel(IDialogService dialog, IMapAlignmentService mapService, RecentFilesStore recentStore)
    {
        _dialog = dialog;
        _recentStore = recentStore;
        _mapService = mapService;
        RefreshRecentFiles();
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = _dialog.OpenA2lFile();
        if (path is null) return;
        await LoadFromPathAsync(path);
    }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrEmpty(FilePath)) return;
        var result = Asap131Parser.ParseText(RawText);
        UpdateParseErrors(result);
        if (result.HasFatalErrors || result.Value is null)
        {
            _dialog.ShowError("Cannot save",
                "Parse failed:\n" + string.Join("\n", result.Errors.Select(e => e.Message)));
            return;
        }
        // S1-fix5a: 重解析产物贴回加载时实测的编码/BOM 形态（必须在 SaveGuard 之前一次贴齐），
        // 否则 WriteToFile 恒走 UTF-8 无 BOM，带 BOM/UTF-16 源存盘即失真。
        var doc = result.Value with { SourceEncoding = _sourceEncodingWebName, SourceHasBom = _sourceHasBom };
        // S1-T12（spec §9 唯一严重性升级）：存盘前拦截——emit→重解析指纹比对
        // 不等价就不写盘（宁可误报也不许静默改坏用户文件），差异行进错误窗。
        if (!SaveGuard.Verify(doc, out var saveGuardDiff))
        {
            _dialog.ShowError("Cannot save",
                "SaveGuard refused to write: emitted output does not match the model.\n" +
                string.Join("\n", saveGuardDiff));
            return;
        }
        // v0.21 C5: IO 层抛异常（两分法），GUI 层兜底转成错误对话框
        try
        {
            new A2lDocumentWriter().WriteToFile(doc, FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialog.ShowError("Cannot save", $"Write failed: {ex.Message}");
            return;
        }
        IsDirty = false;
        StatusMessage = $"Saved at {DateTime.Now:HH:mm:ss}";
    }

    [RelayCommand]
    private void JumpToLine(int? line)
    {
        if (line is null or < 1) return;
        if (string.IsNullOrEmpty(RawText)) return;
        NavigateToLineRequested?.Invoke(line.Value);
    }

    [RelayCommand]
    private async Task OpenRecentAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!File.Exists(path))
        {
            _dialog.ShowError("Cannot open recent file", $"File not found: {path}");
            try
            {
                _recentStore.Remove(path);
                RefreshRecentFiles();
            }
            catch (RecentFilesStoreException ex)
            {
                RecentFilesStatusMessage = $"Failed to update recent files: {ex.Message}";
            }
            return;
        }
        await LoadFromPathAsync(path);
    }

    [RelayCommand]
    private void ClearRecent()
    {
        try
        {
            _recentStore.Clear();
            RefreshRecentFiles();
        }
        catch (RecentFilesStoreException ex)
        {
            RecentFilesStatusMessage = $"Failed to clear recent files: {ex.Message}";
        }
    }

    /// <summary>Reset to an empty (no-file) state (v0.21 R3).</summary>
    public void NewFile()
    {
        FilePath = "";
        RawText = "";
        Title = "a2l-editor — (no file)";
        IsDirty = false;
        ModuleSummary = "";
        StatusMessage = "New file";
        ParseErrors.Clear();
        _sourceEncodingWebName = null;
        _sourceHasBom = false;
    }

    /// <summary>Save the current text to <paramref name="path"/> and adopt it as the file path.</summary>
    public void SaveAs(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        var result = Asap131Parser.ParseText(RawText);
        UpdateParseErrors(result);
        if (result.HasFatalErrors || result.Value is null)
        {
            _dialog.ShowError("Cannot save",
                "Parse failed:\n" + string.Join("\n", result.Errors.Select(e => e.Message)));
            return;
        }
        // S1-fix5a: 重解析产物贴回加载时实测的编码/BOM 形态（必须在 SaveGuard 之前一次贴齐）。
        var doc = result.Value with { SourceEncoding = _sourceEncodingWebName, SourceHasBom = _sourceHasBom };
        // S1-T12（spec §9 唯一严重性升级）：存盘前拦截——emit→重解析指纹比对
        // 不等价就不写盘（宁可误报也不许静默改坏用户文件），差异行进错误窗。
        if (!SaveGuard.Verify(doc, out var saveGuardDiff))
        {
            _dialog.ShowError("Cannot save",
                "SaveGuard refused to write: emitted output does not match the model.\n" +
                string.Join("\n", saveGuardDiff));
            return;
        }
        // v0.21 C5: IO 层抛异常（两分法），GUI 层兜底转成错误对话框
        try
        {
            new A2lDocumentWriter().WriteToFile(doc, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialog.ShowError("Cannot save", $"Write failed: {ex.Message}");
            return;
        }
        FilePath = path;
        IsDirty = false;
        StatusMessage = $"Saved as {Path.GetFileName(path)} at {DateTime.Now:HH:mm:ss}";
    }

    /// <summary>v0.21 C4: MAP/ELF 地址对齐（业务逻辑从静态 ApplyMapCommand 下沉）。</summary>
    [RelayCommand]
    private void ApplyMap()
    {
        if (string.IsNullOrEmpty(RawText))
        {
            _dialog.ShowError("Apply MAP", "Apply MAP requires an open document.");
            return;
        }
        var parseResult = Asap131Parser.ParseText(RawText);
        if (parseResult.HasFatalErrors || parseResult.Value is null)
        {
            _dialog.ShowError("Apply MAP", "Cannot apply MAP: current document has parse errors.");
            return;
        }
        var doc = parseResult.Value;
        var mapPath = _dialog.OpenMapFile();
        if (mapPath is null) return;

        try
        {
            var symbols = _mapService.LoadMapSymbols(mapPath);
            var report = _mapService.ValidateCoverage(symbols, doc);
            var message = $"Matched: {report.MatchedInA2l}/{report.TotalMapSymbols}\n" +
                          $"Missing from .a2l: {report.MissingFromA2l}\n" +
                          $"Extra in .a2l: {report.ExtraInA2l.Count}\n\n" +
                          "Apply these updates?";
            if (!_dialog.Confirm("Apply MAP", message)) return;

            var result = _mapService.ApplyAddresses(doc, symbols, new MapApplyOptions(false, false, null));
            if (result.NewDocument is null) return;

            // S1-T25-fix3（defect C）："看起来成功其实啥也没改"必须明示。
            if (result.UpdatedCount == 0)
            {
                StatusMessage = $"MAP applied: 0 updated, {result.SkippedCount} skipped";
                return;
            }

            // S1-T25-fix3：优先外科手术补丁——只改 ECU_ADDRESS token 行，其余字节
            // 逐字不动（全文件语义重排已实测摧毁真机排版，§4.8 保真优先）。
            // 补丁无法安全落位时回退语义 emit（defect A/B 修复后该路径也按真机
            // 书写序多行输出且保留转义）。
            string newText;
            // S1-fix7：外科补丁不可行时先试行级补丁（仅重写被编辑块行区间，
            // 其余行逐字保留），仍不可行才回退全文件语义 emit。
            var patched = MapTextPatcher.TryPatch(doc, result.AppliedUpdates)
                ?? (A2lDocumentWriter.TryEmitWithLinePatches(result.NewDocument, out var linePatched)
                    ? linePatched
                    : null);
            if (patched is not null)
            {
                newText = patched;
            }
            else
            {
                var writer = new A2lDocumentWriter();
                using var sw = new StringWriter();
                writer.WriteToString(result.NewDocument, sw);
                newText = sw.ToString();
            }
            RawText = newText;
            IsDirty = true;
            StatusMessage = $"MAP applied: {result.UpdatedCount} updated, {result.SkippedCount} skipped";
        }
        catch (FileNotFoundException ex)
        {
            _dialog.ShowError("Apply MAP", $"MAP file not found: {ex.FileName}");
        }
        catch (InvalidMapException ex)
        {
            _dialog.ShowError("Apply MAP", ex.Message);
        }
    }

    /// <summary>v0.21 C7: 关闭前未保存提示——脏文档弹 Confirm；true=允许关闭。</summary>
    public bool ConfirmClose()
    {
        if (!IsDirty) return true;
        return _dialog.Confirm("a2l-editor", "Document has unsaved changes. Close anyway?");
    }

    /// <summary>v0.21 C6: Format = 解析当前文本后语义重排版（未知块逐字保真，B1）。</summary>
    [RelayCommand]
    private void Format()
    {
        if (string.IsNullOrEmpty(RawText)) return;
        var result = Asap131Parser.ParseText(RawText);
        if (result.HasFatalErrors || result.Value is null)
        {
            _dialog.ShowError("Format", "Cannot format: document has parse errors.");
            return;
        }
        var writer = new A2lDocumentWriter();
        using var sw = new StringWriter();
        writer.WriteToString(result.Value with { HasSemanticEdits = true }, sw);
        RawText = sw.ToString();
        IsDirty = true;
        StatusMessage = "Formatted";
    }

    /// <summary>Re-run semantic validation over the current text and surface findings in the error list.</summary>
    public void Validate()
    {
        var result = Asap131Parser.ParseText(RawText);
        if (result.HasFatalErrors || result.Value is null)
        {
            UpdateParseErrors(result);
            return;
        }
        var errors = new A2lValidator().Validate(result.Value);
        SetParseErrors(errors);
        StatusMessage = $"Validated: {errors.Count} issue(s)";
    }

    /// <summary>Prompt for a Save-As destination via the dialog service. Returns null if cancelled.</summary>
    public string? OpenSaveAsDialog()
    {
        var defaultName = string.IsNullOrEmpty(FilePath)
            ? "untitled.a2l"
            : Path.GetFileName(FilePath);
        return _dialog.SaveA2lFile(defaultName);
    }

    /// <summary>v0.21 C3: 导出信号表到 Excel（业务逻辑从 MainWindow code-behind 下沉）。</summary>
    [RelayCommand]
    private void ExportToExcel()
    {
        if (string.IsNullOrEmpty(RawText))
        {
            _dialog.ShowError("Export to Excel", "No document open. Open an .a2l file first.");
            return;
        }
        var path = _dialog.SaveExcelFile("signals.xlsx");
        if (path is null) return;
        try
        {
            var parseResult = Asap131Parser.ParseText(RawText);
            if (parseResult.HasFatalErrors || parseResult.Value is null)
            {
                _dialog.ShowError("Export to Excel", "Cannot export: document has parse errors.");
                return;
            }
            new A2lExcelExporter().Export(parseResult.Value, path);
            StatusMessage = $"Exported to: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _dialog.ShowError("Export to Excel", $"Export error: {ex.Message}");
        }
    }

    /// <summary>v0.21 C2-2: 异步加载——读取/解析在后台线程，大文件不冻 UI；结果回贴调用上下文。</summary>
    private async Task LoadFromPathAsync(string path)
    {
        string text;
        string encodingWebName;
        bool hasBom;
        ParseResult<A2lDocument> result;
        try
        {
            (text, encodingWebName, hasBom) = await A2lTextFileReader.ReadTextAsync(path);
            result = await Asap131Parser.ParseTextAsync(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 评审修复 I-2：IO 异常不能被 AsyncRelayCommand 静默吞掉——经对话框上报。
            _dialog.ShowError("Cannot open file", ex.Message);
            return;
        }
        var doc = result.Value is null
            ? null
            : result.Value with { SourceEncoding = encodingWebName, SourceHasBom = hasBom };
        UpdateParseErrors(result);
        if (result.HasFatalErrors || doc is null)
        {
            _dialog.ShowError("Parse failed", string.Join("\n",
                result.Errors.Select(e => $"L{e.Line}: {e.Message}")));
            return;
        }
        _sourceEncodingWebName = encodingWebName;
        _sourceHasBom = hasBom;
        FilePath = path;
        RawText = doc.RawText;
        Title = $"a2l-editor — {Path.GetFileName(path)}";
        IsDirty = false;
        var total = doc.Modules.Sum(m => m.Measurements.Count + m.Characteristics.Count);
        ModuleSummary = $"Modules: {doc.Modules.Count}, signals: {total}";
        StatusMessage = $"Parsed {doc.SourceLineCount} lines, {result.Errors.Count} warnings";

        try
        {
            _recentStore.Add(path);
            RefreshRecentFiles();
        }
        catch (RecentFilesStoreException ex)
        {
            RecentFilesStatusMessage = $"Failed to save recent file: {ex.Message}";
        }
    }

    private void UpdateParseErrors<T>(ParseResult<T> result)
    {
        ParseErrors.Clear();
        foreach (var e in result.Errors) ParseErrors.Add(e);
    }

    private void SetParseErrors(IReadOnlyList<ParseError> errors)
    {
        ParseErrors.Clear();
        foreach (var e in errors) ParseErrors.Add(e);
    }

    private void RefreshRecentFiles()
    {
        RecentFiles.Clear();
        foreach (var e in _recentStore.Entries) RecentFiles.Add(e);
    }
}