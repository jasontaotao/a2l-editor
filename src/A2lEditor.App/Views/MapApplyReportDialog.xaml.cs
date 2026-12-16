using System.Windows;
using A2lEditor.App.ViewModels;

namespace A2lEditor.App.Views;

public partial class MapApplyReportDialog : Window
{
    public MapApplyReportDialog(MapApplyReport report)
    {
        InitializeComponent();
        RowsList.ItemsSource = report.Updates;
        SkippedBlock.Text = report.SkippedReasons.Count == 0
            ? ""
            : $"已跳过 {report.SkippedReasons.Count} 项：\n" +
              string.Join("\n", report.SkippedReasons.Take(50)) +
              (report.SkippedReasons.Count > 50 ? "\n..." : "");
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
