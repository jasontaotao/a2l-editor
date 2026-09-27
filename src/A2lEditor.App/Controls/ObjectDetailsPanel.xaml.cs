using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using A2lEditor.App.ObjectDetails;
using A2lEditor.Core.Model;

namespace A2lEditor.App.Controls;

/// <summary>
/// P1-2（评审 §5）：属性/详情面板。行数据由 ObjectDetailsBuilder（纯函数，可单测）
/// 构造；raw↔physical 双向计算走 Core 的 CompuFormula。
/// </summary>
public partial class ObjectDetailsPanel : UserControl
{
    private A2lCompuMethod? _compuMethod;

    public ObjectDetailsPanel()
    {
        InitializeComponent();
    }

    public void Show(IReadOnlyList<DetailRow> rows)
    {
        RowsList.ItemsSource = rows;
    }

    /// <summary>当前选中对象关联的 COMPU_METHOD（供 raw↔physical 计算）。</summary>
    public void SetConversion(A2lCompuMethod? compuMethod)
    {
        _compuMethod = compuMethod;
        PhysResult.Text = "";
        RawResult.Text = "";
    }

    private void OnRawToPhys(object sender, RoutedEventArgs e) => ComputeRawToPhys();
    private void OnRawEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ComputeRawToPhys();
    }

    private void OnPhysToRaw(object sender, RoutedEventArgs e) => ComputePhysToRaw();
    private void OnPhysEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ComputePhysToRaw();
    }

    private void ComputeRawToPhys()
    {
        if (!TryParse(RawInput.Text, out var raw)) { PhysResult.Text = "invalid"; return; }
        PhysResult.Text = ObjectDetailsBuilder.TryComputePhysical(_compuMethod, raw, out var phys)
            ? Fmt(phys)
            : "(unsupported)";
    }

    private void ComputePhysToRaw()
    {
        if (!TryParse(PhysInput.Text, out var phys)) { RawResult.Text = "invalid"; return; }
        RawResult.Text = ObjectDetailsBuilder.TryComputeRaw(_compuMethod, phys, out var raw)
            ? Fmt(raw)
            : "(unsupported)";
    }

    private static bool TryParse(string? text, out double value) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string Fmt(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
