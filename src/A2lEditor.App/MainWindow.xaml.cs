using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using A2lEditor.App.Controls;
using A2lEditor.App.Highlighting;
using A2lEditor.App.ObjectDetails;
using A2lEditor.App.ViewModels;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

namespace A2lEditor.App;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private A2lSyntaxHighlighter? _highlighter;

    // v0.7: Debounce tree rebuild on rapid editor typing.
    // 200 ms quiet period coalesces a burst of TextChanged events into one RebuildTree call.
    private readonly DispatcherTimer _debounceTimer;

    public MainWindow()
    {
        InitializeComponent();
        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _debounceTimer.Tick += OnDebounceTick;
        TextEditor.Editor.TextChanged += OnEditorTextChanged;
        // v0.21 R1.3: forward ErrorListPanel double-click to the jump chain.
        // Resolves ViewModel lazily: DataContext is assigned after the ctor
        // (App.OnStartup uses an object initializer).
        ErrorPanel.NavigateToLineRequested += line => ViewModel?.JumpToLineCommand.Execute(line);
        Closing += OnClosing;
    }

    /// <summary>Current view model resolved from DataContext (null before DI wires it up).</summary>
    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (DataContext is MainWindowViewModel vm)
        {
            _vm = vm;

            // v0.1.1 perf fix: rebuild tree only on FilePath change.
            vm.PropertyChanged += (s, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.FilePath))
                    RebuildTree(vm);
            };

            // Bind button.IsEnabled to Open/Save CanExecute.
            vm.OpenCommand.CanExecuteChanged += (_, _) => OpenButton.IsEnabled = vm.OpenCommand.CanExecute(null);
            vm.SaveCommand.CanExecuteChanged += (_, _) => SaveButton.IsEnabled = vm.SaveCommand.CanExecute(null);

            // Wire navigate-to-line event from VM to editor.
            vm.NavigateToLineRequested += line =>
            {
                TextEditor.ScrollToLine(line);
                TextEditor.HighlightLine(line);
            };

            // P1-5: Apply MAP 后弹逐条清单（对象名 + 旧地址 → 新地址 + 行号）。
            vm.MapApplyReportRequested += ShowMapApplyReport;

            // Attach syntax highlighter (classification runs off the UI thread, C2-4).
            _highlighter = new A2lSyntaxHighlighter
            {
                AttachedTextView = TextEditor.Editor.TextArea.TextView
            };
            TextEditor.Editor.TextArea.TextView.LineTransformers.Add(_highlighter);
            TextEditor.Editor.TextChanged += (_, _) =>
            {
                if (_vm is not null) _highlighter!.Refresh(_vm.RawText);
            };
            _highlighter.Refresh(vm.RawText);
        }
    }

    // v0.21 C2-3: 懒加载树——只急切构建模块级条目（各挂一个占位符让展开箭头可见）；
    // MEASUREMENT/CHARACTERISTIC 子节点在首次展开时填充，大文件不再一次性建几万个 TreeViewItem。
    internal void RebuildTree(MainWindowViewModel vm)
    {
        ModuleTree.Items.Clear();
        if (string.IsNullOrEmpty(vm.RawText)) return;
        var result = Asap131Parser.ParseText(vm.RawText);
        if (result.Value is null) return;
        foreach (var module in result.Value.Modules)
        {
            var moduleItem = new TreeViewItem
            {
                Header = $"MODULE {module.Name}（{module.Measurements.Count + module.Characteristics.Count} 个信号）",
                IsExpanded = false,
                Tag = module
            };
            moduleItem.Items.Add(new TreeViewItem { Header = "…" });   // 占位符
            moduleItem.Expanded += (_, _) => PopulateModuleChildren(moduleItem, module);
            ModuleTree.Items.Add(moduleItem);
        }
    }

    private static void PopulateModuleChildren(TreeViewItem moduleItem, A2lModule module)
    {
        if (moduleItem.Items.Count > 1) return;   // 已填充
        moduleItem.Items.Clear();
        foreach (var meas in module.Measurements)
        {
            moduleItem.Items.Add(new TreeViewItem
            {
                Header = $"  MEASUREMENT {meas.Name}",
                Tag = meas
            });
        }
        foreach (var ch in module.Characteristics)
        {
            moduleItem.Items.Add(new TreeViewItem
            {
                Header = $"  CHARACTERISTIC {ch.Name}",
                Tag = ch
            });
        }
    }

    private void ModuleTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // P1-2：详情面板跟随选中行（与跳转并行，不再只有"跳行"一个动作）。
        UpdateDetailsPanel(e.NewValue as TreeViewItem);

        if (e.NewValue is TreeViewItem item && item.Tag is A2lMeasurement meas && meas.SourceLines.Start > 0)
        {
            _vm?.JumpToLineCommand.Execute(meas.SourceLines.Start);
        }
        else if (e.NewValue is TreeViewItem item2 && item2.Tag is A2lCharacteristic ch && ch.SourceLines.Start > 0)
        {
            _vm?.JumpToLineCommand.Execute(ch.SourceLines.Start);
        }
    }

    // --- P1-2: 详情面板 --------------------------------------------------------

    private void UpdateDetailsPanel(TreeViewItem? item)
    {
        var module = item is null ? null : FindModule(item);
        if (item is null || module is null)
        {
            DetailsPanel.Show(Array.Empty<DetailRow>());
            DetailsPanel.SetConversion(null);
            return;
        }
        switch (item.Tag)
        {
            case A2lModule m:
                DetailsPanel.Show(ObjectDetailsBuilder.Build(module, m));
                DetailsPanel.SetConversion(null);
                break;
            case A2lMeasurement meas:
                DetailsPanel.Show(ObjectDetailsBuilder.Build(module, meas));
                DetailsPanel.SetConversion(module.CompuMethods.FirstOrDefault(c => c.Name == meas.CompuMethod));
                break;
            case A2lCharacteristic ch:
                DetailsPanel.Show(ObjectDetailsBuilder.Build(module, ch));
                DetailsPanel.SetConversion(module.CompuMethods.FirstOrDefault(c => c.Name == ch.Conversion));
                break;
            default:
                DetailsPanel.Show(Array.Empty<DetailRow>());
                DetailsPanel.SetConversion(null);
                break;
        }
    }

    private static A2lModule? FindModule(TreeViewItem item)
    {
        for (var cur = item; cur is not null; cur = cur.Parent as TreeViewItem)
            if (cur.Tag is A2lModule m) return m;
        return null;
    }

    // --- P1-5: Apply MAP 逐条清单 ----------------------------------------------

    private void ShowMapApplyReport(MapApplyReport report)
    {
        new Views.MapApplyReportDialog(report) { Owner = this }.ShowDialog();
    }

    // --- v0.7 drag-and-drop ---------------------------------------------------
    // 拖放事件从内层 DropTargetBorder 冒泡到 Window；处理器绑定在 Window 上。
    // 判定逻辑抽到 ComputeDropEffects / TryGetDroppableA2lFile 两个纯方法便于单测
    // （WPF 的 DragEventArgs 无公共构造器，无法直接在测试里构造）。

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = ComputeDropEffects(e.Data);
        SetDropTargetVisualFeedback(e.Effects == DragDropEffects.Copy);
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = ComputeDropEffects(e.Data);
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        SetDropTargetVisualFeedback(false);
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        SetDropTargetVisualFeedback(false);
        var a2lFile = TryGetDroppableA2lFile(e.Data);
        if (a2lFile is null) return;
        ViewModel?.OpenRecentCommand.Execute(a2lFile);
        e.Handled = true;
    }

    /// <summary>Copy effect only for a FileDrop payload; otherwise None.</summary>
    internal DragDropEffects ComputeDropEffects(IDataObject data)
        => data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;

    /// <summary>First dropped path ending in <c>.a2l</c> (case-insensitive), or null.</summary>
    internal string? TryGetDroppableA2lFile(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
        if (data.GetData(DataFormats.FileDrop) is not string[] files) return null;
        return files.FirstOrDefault(f =>
            f.EndsWith(".a2l", StringComparison.OrdinalIgnoreCase));
    }

    private void SetDropTargetVisualFeedback(bool active)
        => DropTargetBorder.BorderBrush = active ? Brushes.DodgerBlue : Brushes.Transparent;

    // --- v0.7 menu command handlers -------------------------------------------
    // Thin View-layer handlers: file/validate ops delegate to the ViewModel;
    // editor ops (cut/copy/paste/zoom) target the inner AvalonEdit (TextEditor.Editor);
    // unimplemented v0.8+ features surface a MessageBox placeholder.

    private void OnNew(object sender, ExecutedRoutedEventArgs e) => ViewModel?.NewFile();

    private void OnOpen(object sender, ExecutedRoutedEventArgs e)
        => ViewModel?.OpenCommand.Execute(null);

    private void OnSave(object sender, ExecutedRoutedEventArgs e)
        => ViewModel?.SaveCommand.Execute(null);

    private void OnSave_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        => e.CanExecute = ViewModel?.IsDirty ?? false;

    private void OnSaveAs(object sender, ExecutedRoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var path = ViewModel.OpenSaveAsDialog();
        if (path is not null) ViewModel.SaveAs(path);
    }

    private void OnSaveAs_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        => e.CanExecute = ViewModel?.IsFileOpen ?? false;

    private void OnExit(object sender, ExecutedRoutedEventArgs e) => Close();

    private void OnUndo(object sender, ExecutedRoutedEventArgs e)
        => TextEditor.Editor.Undo();

    private void OnRedo(object sender, ExecutedRoutedEventArgs e)
        => TextEditor.Editor.Redo();

    private void OnCut(object sender, ExecutedRoutedEventArgs e) => TextEditor.Editor.Cut();

    private void OnCopy(object sender, ExecutedRoutedEventArgs e) => TextEditor.Editor.Copy();

    private void OnPaste(object sender, ExecutedRoutedEventArgs e) => TextEditor.Editor.Paste();

    private void OnFind(object sender, ExecutedRoutedEventArgs e)
        => TextEditor.ShowSearch();

    private void OnZoomIn(object sender, ExecutedRoutedEventArgs e)
        => TextEditor.Editor.FontSize = Math.Min(TextEditor.Editor.FontSize + 2, 32);

    private void OnZoomOut(object sender, ExecutedRoutedEventArgs e)
        => TextEditor.Editor.FontSize = Math.Max(TextEditor.Editor.FontSize - 2, 8);

    private void OnResetZoom(object sender, ExecutedRoutedEventArgs e)
        => TextEditor.Editor.FontSize = 12;

    // v0.21 R2: Toggle Tree hides/shows the left tree column.
    private void OnToggleTree(object sender, RoutedEventArgs e)
        => TreeColumn.Width = new GridLength(ToggleTreeMenuItem.IsChecked == true ? 280 : 0);

    private void OnAbout(object sender, ExecutedRoutedEventArgs e)
        => MessageBox.Show("a2l-editor v0.21\n\nASAP2（.a2l）图形与命令行编辑器。\nhttps://github.com/jasontaotao/a2l-editor", "关于");

    private void OnValidate(object sender, ExecutedRoutedEventArgs e) => ViewModel?.Validate();

    // v0.21 C6: Format 实装（语义重排版），逻辑在 ViewModel。
    private void OnFormat(object sender, ExecutedRoutedEventArgs e)
        => ViewModel?.FormatCommand.Execute(null);

    // v0.21 C4: 业务逻辑在 ViewModel；View 只做转发。
    private void OnApplyMap(object sender, ExecutedRoutedEventArgs e)
        => ViewModel?.ApplyMapCommand.Execute(null);

    private void OnDiffFiles(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new Views.DiffReportDialog { Owner = this };
        // P1-4：diff 条目双击跳转——目标文件是编辑器当前文件才跳，
        // 否则只提示（不开新文件，避免覆盖未保存的编辑现场）。
        dialog.NavigateToFileLineRequested += (path, line) =>
        {
            var vm = ViewModel;
            if (vm is null) return;
            if (string.Equals(vm.FilePath, path, StringComparison.OrdinalIgnoreCase))
                vm.JumpToLineCommand.Execute(line);
            else
                MessageBox.Show(this,
                    $"目标文件未在编辑器中打开，已跳过跳转：\n{path}",
                    "差异跳转", MessageBoxButton.OK, MessageBoxImage.Information);
        };
        dialog.ShowDialog();
    }

    private void OnImportFromExcel(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new Views.ImportExcelDialog { Owner = this };
        dialog.ShowDialog();
        OpenJustSavedFile(dialog.SavedFilePath);
    }

    private void OnGenerateFromElf(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new Views.GenerateFromElfDialog { Owner = this };
        dialog.ShowDialog();
        OpenJustSavedFile(dialog.SavedFilePath);
    }

    /// <summary>对话框保存成功后把产物直接送进编辑器：省去用户再去「文件→打开」找一次。</summary>
    private void OpenJustSavedFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        ViewModel?.OpenRecentCommand.Execute(path);
    }

    // v0.21 C3: 业务逻辑在 ViewModel；View 只做转发。
    private void OnExportToExcel(object sender, ExecutedRoutedEventArgs e)
        => ViewModel?.ExportToExcelCommand.Execute(null);

    // --- v0.7 debounced tree rebuild ------------------------------------------
    // Each TextChanged event restarts the 200 ms timer; if no further changes arrive
    // before the tick, the tree is rebuilt exactly once.

    // v0.21 C7: close gate — dirty document asks for confirmation via the dialog service.
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _debounceTimer.Stop();
        if (ViewModel is { IsDirty: true } && !ViewModel.ConfirmClose())
            e.Cancel = true;
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        if (ViewModel is not null) RebuildTree(ViewModel);
    }
}