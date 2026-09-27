using System;
using System.Globalization;
using System.Linq;
using A2lEditor.Core.Model;
using ClosedXML.Excel;

namespace A2lEditor.Core.Skeleton;

/// <summary>
/// 将 <see cref="A2lDocument"/> 中的信号定义导出为 Excel (.xlsx)。
/// 输出格式与 <see cref="A2lSkeletonService"/> 的输入列映射一致：
///   A=Name, B=LongIdentifier, C=BlockType, D=DataType, E=CompuMethod,
///   F=LowerLimit, G=UpperLimit, H=EcuAddressHex, I=Resolution, J=Accuracy
/// </summary>
public sealed class A2lExcelExporter
{
    /// <summary>
    /// 将 A2L 文档导出为 .xlsx 文件。
    /// </summary>
    /// <param name="doc">要导出的文档。</param>
    /// <param name="outputPath">输出的 .xlsx 文件路径。</param>
    /// <param name="sheetName">工作表名（默认 "Signals"）。</param>
    public void Export(A2lDocument doc, string outputPath, string? sheetName = null)
    {
        if (doc is null) throw new ArgumentNullException(nameof(doc));
        if (string.IsNullOrEmpty(outputPath))
            throw new ArgumentException("Output path must not be empty.", nameof(outputPath));

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add(sheetName ?? "Signals");

        // Header
        ws.Cell(1, 1).Value = "Name";
        ws.Cell(1, 2).Value = "LongIdentifier";
        ws.Cell(1, 3).Value = "BlockType";
        ws.Cell(1, 4).Value = "DataType";
        ws.Cell(1, 5).Value = "CompuMethod";
        ws.Cell(1, 6).Value = "LowerLimit";
        ws.Cell(1, 7).Value = "UpperLimit";
        ws.Cell(1, 8).Value = "EcuAddressHex";
        ws.Cell(1, 9).Value = "Resolution";
        ws.Cell(1, 10).Value = "Accuracy";

        int row = 2;
        foreach (var module in doc.Modules)
        {
            foreach (var m in module.Measurements)
            {
                ws.Cell(row, 1).Value = m.Name;
                ws.Cell(row, 2).Value = m.LongIdentifier;
                ws.Cell(row, 3).Value = BlockTypes.Measurement.Keyword;
                ws.Cell(row, 4).Value = m.DataType.ToString();
                ws.Cell(row, 5).Value = m.CompuMethod;
                ws.Cell(row, 6).Value = m.LowerLimit;
                ws.Cell(row, 7).Value = m.UpperLimit;
                ws.Cell(row, 8).Value = $"0x{m.EcuAddress:X}";
                ws.Cell(row, 9).Value = m.Resolution;
                ws.Cell(row, 10).Value = m.Accuracy;
                row++;
            }

            foreach (var c in module.Characteristics)
            {
                ws.Cell(row, 1).Value = c.Name;
                ws.Cell(row, 2).Value = c.LongIdentifier;
                ws.Cell(row, 3).Value = BlockTypes.Characteristic.Keyword;
                // v0.21 B4: RecordLayout 名（Scalar_ULONG）编码了数据类型 —— 导出为空
                // 会让再导入回退 Scalar_UBYTE，篡改定义；Conversion 导出为空会丢
                // COMPU_METHOD 引用。两者按生成端的列映射回写。
                ws.Cell(row, 4).Value = RecordLayoutSuffix(c.RecordLayout);
                ws.Cell(row, 5).Value = c.Conversion ?? "";
                ws.Cell(row, 6).Value = c.LowerLimit;
                ws.Cell(row, 7).Value = c.UpperLimit;
                ws.Cell(row, 8).Value = c.EcuAddress is { } charAddr ? $"0x{charAddr:X}" : "";
                ws.Cell(row, 9).Value = "";
                ws.Cell(row, 10).Value = "";
                row++;
            }
        }

        // 自动调整列宽
        ws.Columns().AdjustToContents();

        workbook.SaveAs(outputPath);
    }

    // "Scalar_ULONG" → "ULONG"；skeleton 生成端按 D 列重建 "Scalar_" + D 列。
    // 2026-09-27 评审三轮 ③：D 列在 CHARACTERISTIC 行是 RECORD_LAYOUT 后缀名，不是
    // 数据类型，所以后缀原样透传。上一轮为了让导入端类型白名单点头，把非枚举后缀
    // （真机的 Scalar_BYTE / Scalar_LONG）抹空，代价是导入即降级 Scalar_UBYTE——
    // 符号位丢了还不吭声。白名单现在只拦 MEASUREMENT 行（那里才真映射到 A2lDataType）。
    // 已知边界：非 Scalar_ 前缀的布局名（MAP/CURVE 用的 AC_1、Lookup1D_… 等）
    // 10 列格式表达不了，留空——承载它要改列结构，属 v1.0 的表格式议题。
    private static string RecordLayoutSuffix(string recordLayout) =>
        recordLayout.StartsWith("Scalar_", StringComparison.Ordinal)
            ? recordLayout["Scalar_".Length..]
            : "";
}
