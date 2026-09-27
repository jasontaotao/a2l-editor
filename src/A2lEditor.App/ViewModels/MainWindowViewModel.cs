using System.Collections.ObjectModel;
using System.IO;
using System.Text;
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

    // P0-4（评审 §3.2-4）：加载时实测的磁盘文件指纹——Save 前比对，外部工具
    // （INCA/同事）改过文件不再被静默整文件覆盖。
    private (DateTime LastWriteUtc, long Length)? _loadedStamp;

    [ObservableProperty] private string _filePath = "";
    [ObservableProperty] private string _title = "a2l-editor — (no file)";
    [ObservableProperty] private string _rawText = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _moduleSummary = "";
    [ObservableProperty] private string _statusMessage = "Ready";
    // P0-1（评审 §5.1）：状态栏编码显示——检测做了、转码也发生过，但此前 UI 上一处都不说。
    [ObservableProperty] private string _encodingDisplay = "";

    [ObservableProperty] private ObservableCollection<ParseError> _parseErrors = new();
    [ObservableProperty] private ObservableCollection<RecentFileEntry> _recentFiles = new();
    [ObservableProperty] private string _recentFilesStatusMessage = "";

    public event Action<int>? NavigateToLineRequested;

    /// <summary>P1-5（评审 §5.2-4）：Apply MAP 后的逐条清单——由 MainWindow 弹对话框显示。</summary>
    public event Action<MapApplyReport>? MapApplyReportRequested;

    /// <summary>True when a file path is set (used to gate Save As / file-scoped commands).</summary>
    public bool IsFileOpen => !string.IsNullOrEmpty(FilePath);

    // 评审 10.3-11：菜单/工具栏 Save 的可用态走 CommandBinding(CanExecute=IsDirty)，
    // CommandManager 不感知 VM 属性变化——IsDirty 翻转时主动触发重查询，两个入口同步。
    partial void OnIsDirtyChanged(bool value) =>
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();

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

        // P0-4：外部改动检测——加载后被其它工具改过的文件，覆盖前显式确认。
        if (HasExternalChange(FilePath))
        {
            if (!_dialog.Confirm("File changed on disk",
                    "The file was modified outside the editor since it was loaded.\n" +
                    "Overwrite the external changes anyway?"))
            {
                StatusMessage = "Save cancelled: file changed on disk";
                return;
            }
        }

        var doc = result.Value with { SourceEncoding = _sourceEncodingWebName, SourceHasBom = _sourceHasBom };

        // P0-1（评审实验 1）：源编码 ≠ 将写出的编码时，落盘前显式确认——
        // 静默转码就是把整份交付文件换成另一种编码。
        var plannedEncoding = A2lDocumentWriter.ResolveWriteEncoding(doc.SourceEncoding, doc.SourceHasBom, RawText);
        if (!SameEncoding(plannedEncoding, _sourceEncodingWebName))
        {
            if (!_dialog.Confirm("Encoding will change",
                    $"The file will be written as {plannedEncoding.WebName.ToUpperInvariant()} " +
                    $"(loaded as {_sourceEncodingWebName?.ToUpperInvariant()}).\n" +
                    "The bytes of the whole file will change. Continue?"))
            {
                StatusMessage = "Save cancelled: encoding change";
                return;
            }
        }

        // P0-1：写盘前留一份 .bak（保留最近 1 份，尽力而为）。
        MakeBackup(FilePath);

        // v0.21 C5: IO 层抛异常（两分法），GUI 层兜底转成错误对话框。
        // SaveGuard（P0-4）已接进 WriteToFile 落盘点：语义编辑的文档 emit 指纹
        // 不等价会抛 SaveGuardRefusedException——恒等回显路径不触发守卫。
        Encoding usedEncoding;
        try
        {
            usedEncoding = new A2lDocumentWriter().WriteToFile(doc, FilePath);
        }
        catch (SaveGuardRefusedException ex)
        {
            _dialog.ShowError("Cannot save", ex.Message);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialog.ShowError("Cannot save", $"Write failed: {ex.Message}");
            return;
        }
        // 先算"源编码 → 写出编码"的提示，再把状态对齐到实际写出的那份
        // （评审三轮 ⑥：不回写则状态栏永远停在加载时编码，且每次 Ctrl+S 重弹
        // 一遍"编码将改变"确认框）。
        var changeNote = EncodingChangeNote(usedEncoding);
        AdoptWrittenEncoding(usedEncoding.WebName, doc.SourceHasBom);
        _loadedStamp = GetStamp(FilePath);
        IsDirty = false;
        StatusMessage = $"Saved at {DateTime.Now:HH:mm:ss}" + changeNote;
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
        // 评审 10.3-5：File > New 同属加载类入口——脏文档清空前先问。
        if (IsDirty && !_dialog.Confirm("a2l-editor",
                "Document has unsaved changes.\nDiscard them and start a new file?"))
        {
            StatusMessage = "New file cancelled: unsaved changes";
            return;
        }

        FilePath = "";
        RawText = "";
        Title = "a2l-editor — (no file)";
        IsDirty = false;
        ModuleSummary = "";
        StatusMessage = "New file";
        ParseErrors.Clear();
        _sourceEncodingWebName = null;
        _sourceHasBom = false;
        _loadedStamp = null;
        EncodingDisplay = "";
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

        // P0-4：目标文件被外部改过（且我们刚从它加载）时同样确认——SaveAs 覆盖既有文件即如此。
        if (string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase) && HasExternalChange(path))
        {
            if (!_dialog.Confirm("File changed on disk",
                    "The file was modified outside the editor since it was loaded.\n" +
                    "Overwrite the external changes anyway?"))
            {
                StatusMessage = "Save cancelled: file changed on disk";
                return;
            }
        }

        var doc = result.Value with { SourceEncoding = _sourceEncodingWebName, SourceHasBom = _sourceHasBom };

        // P0-1：源编码 ≠ 将写出的编码时，落盘前显式确认。
        var plannedEncoding = A2lDocumentWriter.ResolveWriteEncoding(doc.SourceEncoding, doc.SourceHasBom, RawText);
        if (!SameEncoding(plannedEncoding, _sourceEncodingWebName))
        {
            if (!_dialog.Confirm("Encoding will change",
                    $"The file will be written as {plannedEncoding.WebName.ToUpperInvariant()} " +
                    $"(loaded as {_sourceEncodingWebName?.ToUpperInvariant()}).\n" +
                    "The bytes of the whole file will change. Continue?"))
            {
                StatusMessage = "Save cancelled: encoding change";
                return;
            }
        }

        // P0-1：覆盖既有文件前留 .bak（保留最近 1 份，尽力而为）。
        MakeBackup(path);

        Encoding usedEncoding;
        try
        {
            usedEncoding = new A2lDocumentWriter().WriteToFile(doc, path);
        }
        catch (SaveGuardRefusedException ex)
        {
            _dialog.ShowError("Cannot save", ex.Message);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialog.ShowError("Cannot save", $"Write failed: {ex.Message}");
            return;
        }
        var asNote = EncodingChangeNote(usedEncoding);
        FilePath = path;
        _loadedStamp = GetStamp(path);
        IsDirty = false;
        AdoptWrittenEncoding(usedEncoding.WebName, doc.SourceHasBom);
        StatusMessage = $"Saved as {Path.GetFileName(path)} at {DateTime.Now:HH:mm:ss}" + asNote;
    }

    /// <summary>落盘成功后把"源编码/源 BOM"状态对齐到实际写出的那份（评审三轮 ⑥）。
    /// 编码提示（EncodingChangeNote）必须在此之前算好，否则自己把自己比成不变。</summary>
    private void AdoptWrittenEncoding(string? encodingWebName, bool hasBom)
    {
        _sourceEncodingWebName = encodingWebName;
        _sourceHasBom = hasBom;
        EncodingDisplay = DescribeEncoding(encodingWebName, hasBom);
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
                // 全文件语义重排是保真最低的一档：出文本前先过 SaveGuard 指纹
                // （评审三轮 ④），不等价就拒绝，不把重排结果灌进编辑器。
                newText = new A2lDocumentWriter().EmitGuarded(result.NewDocument);
            }
            RawText = newText;
            IsDirty = true;
            StatusMessage = $"MAP applied: {result.UpdatedCount} updated, {result.SkippedCount} skipped";
            // P1-5（评审 §5.2-4）：逐条清单（对象名 + 旧地址 → 新地址 + 行号）——
            // 此前 AppliedUpdates 在 GUI 被整个丢掉，无法复核这次到底改了哪些变量。
            MapApplyReportRequested?.Invoke(new MapApplyReport(
                BuildApplyRows(doc, result.AppliedUpdates ?? Array.Empty<MapAddressUpdate>()),
                result.SkippedReasons));
        }
        catch (FileNotFoundException ex)
        {
            _dialog.ShowError("Apply MAP", $"MAP file not found: {ex.FileName}");
        }
        catch (InvalidMapException ex)
        {
            _dialog.ShowError("Apply MAP", ex.Message);
        }
        catch (SaveGuardRefusedException ex)
        {
            // 语义重排不过指纹自检：一个字也不改，把差异行摊给用户看。
            _dialog.ShowError("Apply MAP refused", ex.Message);
        }
    }

    /// <summary>v0.21 C7: 关闭前未保存提示——脏文档弹 Confirm；true=允许关闭。</summary>
    public bool ConfirmClose()
    {
        if (!IsDirty) return true;
        return _dialog.Confirm("a2l-editor", "Document has unsaved changes. Close anyway?");
    }

    /// <summary>v0.21 C6: Format = 解析当前文本后语义重排版（未知块逐字保真，B1）。
    /// 2026-09-27 评审三轮 ④：重排结果走 EmitGuarded——emit 出来的一刻就对指纹，
    /// 不等价不把半成品灌进缓冲区（这条路上落盘点的 SaveGuard 构造上不会响）。</summary>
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
        string formatted;
        try
        {
            formatted = new A2lDocumentWriter()
                .EmitGuarded(result.Value with { HasSemanticEdits = true });
        }
        catch (SaveGuardRefusedException ex)
        {
            _dialog.ShowError("Format refused", ex.Message);
            return;
        }
        RawText = formatted;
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
        // 评审 10.3-5：加载路径的中央脏文档闸门——File>Open、拖放、Recent Files 三条
        // 入口都汇到这里，脏文档换文件前一律先问（此前只有窗口 Closing 会问）。
        if (IsDirty && !_dialog.Confirm("a2l-editor",
                "Document has unsaved changes.\nDiscard them and open the new file?"))
        {
            StatusMessage = "Open cancelled: unsaved changes";
            return;
        }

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
        _loadedStamp = GetStamp(path);
        EncodingDisplay = DescribeEncoding(encodingWebName, hasBom);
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

    // ====================================================================
    // P0-1 / P0-4 辅助（2026-09-27 评审）
    // ====================================================================

    private static (DateTime LastWriteUtc, long Length)? GetStamp(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? (fi.LastWriteTimeUtc, fi.Length) : null;
    }

    /// <summary>加载后文件被外部改动（INCA/同事/其它工具）→ true。从未加载（stamp 为空）→ false。</summary>
    private bool HasExternalChange(string path)
    {
        if (_loadedStamp is null) return false;
        var current = GetStamp(path);
        return current is not null && current != _loadedStamp;
    }

    /// <summary>P0-1：写盘前留 .bak（保留最近 1 份）。尽力而为——备份失败不阻断保存。</summary>
    private static void MakeBackup(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Copy(path, path + ".bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 备份是附加保障；磁盘/权限问题时直接保存仍优于拒绝保存。
        }
    }

    private static bool SameEncoding(Encoding encoding, string? sourceWebName) =>
        string.IsNullOrEmpty(sourceWebName) ||
        string.Equals(encoding.WebName, sourceWebName, StringComparison.OrdinalIgnoreCase);

    /// <summary>写出编码与源编码不同时，在状态栏带上"源编码 → 写出编码"。</summary>
    private string EncodingChangeNote(Encoding used) =>
        SameEncoding(used, _sourceEncodingWebName) || string.IsNullOrEmpty(_sourceEncodingWebName)
            ? ""
            : $" — encoding changed: {_sourceEncodingWebName.ToUpperInvariant()} → {used.WebName.ToUpperInvariant()}";

    private static string DescribeEncoding(string? webName, bool hasBom) =>
        string.IsNullOrEmpty(webName) ? "" : webName.ToUpperInvariant() + (hasBom ? " (BOM)" : "");

    /// <summary>P1-5：把 AppliedUpdates 与应用前的文档合成逐条清单行（旧地址从原文档查）。</summary>
    private static IReadOnlyList<MapUpdateRow> BuildApplyRows(
        A2lDocument before, IReadOnlyList<MapAddressUpdate> updates)
    {
        var oldByName = new Dictionary<string, (string? Text, ulong? Addr)>(StringComparer.Ordinal);
        foreach (var m in before.Modules)
        {
            foreach (var x in m.Measurements) oldByName.TryAdd(x.Name, (x.EcuAddressText, x.EcuAddress));
            foreach (var x in m.Characteristics) oldByName.TryAdd(x.Name, (x.EcuAddressText, x.EcuAddress));
            foreach (var x in m.AxisPts) oldByName.TryAdd(x.Name, (x.EcuAddressText, x.EcuAddress));
        }
        return updates.Select(u =>
        {
            var (text, addr) = oldByName.TryGetValue(u.ObjectName, out var o) ? o : (null, (ulong?)null);
            var old = text is { Length: > 0 } ? text
                : addr is { } a && a != 0 ? "0x" + a.ToString("X")
                : "(none)";
            return new MapUpdateRow(u.ObjectName, old, "0x" + u.NewAddress.ToString("X"), u.SourceLines.Start);
        }).ToList();
    }
}