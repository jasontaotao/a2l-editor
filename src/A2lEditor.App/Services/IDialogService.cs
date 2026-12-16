using System.Windows;

namespace A2lEditor.App;

public interface IDialogService
{
    string? OpenA2lFile();
    string? SaveA2lFile(string defaultName);
    void ShowError(string title, string message);

    // v0.21 C3/C4: 对话框统一走服务——Export/Apply MAP/关闭提示共用
    string? SaveExcelFile(string defaultName);
    string? OpenMapFile();
    bool Confirm(string title, string message);
}

public sealed class WpfDialogService : IDialogService
{
    public string? OpenA2lFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ASAP2 文件（*.a2l）|*.a2l|所有文件|*.*"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? SaveA2lFile(string defaultName)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            Filter = "ASAP2 文件（*.a2l）|*.a2l"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public void ShowError(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public string? SaveExcelFile(string defaultName)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            Filter = "Excel 文件（*.xlsx）|*.xlsx|所有文件|*.*"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? OpenMapFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "MAP 或 ELF 文件（*.map;*.elf）|*.map;*.elf|所有文件|*.*",
            Title = "选择 MAP 或 ELF 文件"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public bool Confirm(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question)
            == MessageBoxResult.OK;
}
