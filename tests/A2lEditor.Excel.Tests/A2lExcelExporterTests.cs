using System.IO;
using System.Linq;
using A2lEditor.Core.Model;
using A2lEditor.Core.Skeleton;
using A2lEditor.Core.Tests.Diff;
using A2lEditor.Excel.Tests;
using ClosedXML.Excel;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class A2lExcelExporterTests
{
    [Fact]
    public void Export_Measurements_WritesCorrectCells()
    {
        var doc = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V"), DiffFixtures.Meas("I") });

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(doc, xlsxPath);

            using var wb = new XLWorkbook(xlsxPath);
            var ws = wb.Worksheets.First();
            ws.Cell(1, 1).GetString().Should().Be("Name");
            ws.Cell(1, 3).GetString().Should().Be("BlockType");

            ws.Cell(2, 1).GetString().Should().Be("V");
            ws.Cell(2, 3).GetString().Should().Be("MEASUREMENT");
            ws.Cell(2, 4).GetString().Should().Be("UBYTE");
            ws.Cell(2, 8).GetString().Should().Be("0x1000");

            ws.Cell(3, 1).GetString().Should().Be("I");
            ws.Cell(3, 3).GetString().Should().Be("MEASUREMENT");
            ws.Cell(3, 8).GetString().Should().Be("0x1000");
        }
        finally
        {
            if (File.Exists(xlsxPath)) File.Delete(xlsxPath);
        }
    }

    [Fact]
    public void Export_Characteristics_WritesCorrectCells()
    {
        var doc = DiffFixtures.DocWith(
            characteristics: new[] { DiffFixtures.Char("Gain", 0x2000) });

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(doc, xlsxPath);

            using var wb = new XLWorkbook(xlsxPath);
            var ws = wb.Worksheets.First();

            ws.Cell(2, 1).GetString().Should().Be("Gain");
            ws.Cell(2, 3).GetString().Should().Be("CHARACTERISTIC");
            ws.Cell(2, 4).GetString().Should().Be("");  // Characteristics 无 DataType
            ws.Cell(2, 8).GetString().Should().Be("0x2000");
        }
        finally
        {
            if (File.Exists(xlsxPath)) File.Delete(xlsxPath);
        }
    }

    [Fact]
    public void Export_Mixed_RowOrderPreserved()
    {
        var doc = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V"), DiffFixtures.Meas("I") },
            characteristics: new[] { DiffFixtures.Char("C1") });

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(doc, xlsxPath);

            using var wb = new XLWorkbook(xlsxPath);
            var ws = wb.Worksheets.First();

            // 前两个 MEASUREMENT，后一个 CHARACTERISTIC
            ws.Cell(2, 1).GetString().Should().Be("V");
            ws.Cell(3, 1).GetString().Should().Be("I");
            ws.Cell(4, 1).GetString().Should().Be("C1");
            ws.LastRowUsed()!.RowNumber().Should().Be(4);
        }
        finally
        {
            if (File.Exists(xlsxPath)) File.Delete(xlsxPath);
        }
    }

    [Fact]
    public void Export_EmptyModule_ProducesHeaderOnly()
    {
        var doc = DiffFixtures.DocWith();

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(doc, xlsxPath);

            using var wb = new XLWorkbook(xlsxPath);
            var ws = wb.Worksheets.First();

            ws.Cell(1, 1).GetString().Should().Be("Name");
            ws.LastRowUsed()!.RowNumber().Should().Be(1);
        }
        finally
        {
            if (File.Exists(xlsxPath)) File.Delete(xlsxPath);
        }
    }

    // ==================== v0.21 B4: 导出→再导入保真 ====================

    [Fact]
    public void Export_Characteristic_DataTypeDerivedFromScalarRecordLayout()
    {
        var doc = DiffFixtures.DocWith(characteristics: new[]
        {
            new A2lCharacteristic("Gain", "d", "VALUE", "Scalar_ULONG", 0x2000, "0", "100", null, null, new LineRange(0, 0)),
        });

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(doc, xlsxPath);
            using var wb = new XLWorkbook(xlsxPath);
            var ws = wb.Worksheets.First();

            ws.Cell(2, 4).GetString().Should().Be("ULONG",
                "RecordLayout 名 Scalar_ULONG 编码了数据类型，导出丢失会让再导入回退 UBYTE");
            ws.Cell(2, 5).GetString().Should().Be("");
        }
        finally { if (File.Exists(xlsxPath)) File.Delete(xlsxPath); }
    }

    [Fact]
    public void ExportImport_Characteristic_RoundTripsDataTypeAndConversion()
    {
        var original = DiffFixtures.DocWith(characteristics: new[]
        {
            new A2lCharacteristic("Gain", "d", "VALUE", "Scalar_ULONG", 0x2000, "0", "100", null, "CM_Gain", new LineRange(0, 0)),
        });

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(original, xlsxPath);
            var regenerated = new A2lSkeletonService().GenerateFromExcel(xlsxPath);

            var ch = regenerated.Modules[0].Characteristics.Should().ContainSingle().Subject;
            ch.RecordLayout.Should().Be("Scalar_ULONG",
                "导出→再导入不得把 ULONG 篡改成 UBYTE（v0.20 缺陷）");
            regenerated.Modules[0].CompuMethods.Should().Contain(cm => cm.Name == "CM_Gain",
                "Conversion 列丢失会导致 COMPU_METHOD 存根缺失、引用悬空");
        }
        finally { if (File.Exists(xlsxPath)) File.Delete(xlsxPath); }
    }

    // 2026-09-27 评审三轮 ③：D 列在 CHARACTERISTIC 行承载的是 RECORD_LAYOUT 后缀名，
    // 不是数据类型。上一轮为了让导入端"类型白名单"点头，把非枚举后缀（真机的
    // Scalar_LONG / Scalar_BYTE）抹空 → 导入即降级 Scalar_UBYTE，符号位静默丢失。
    [Fact]
    public void ExportImport_Characteristic_KeepsNonEnumRecordLayoutSuffix()
    {
        var original = DiffFixtures.DocWith(characteristics: new[]
        {
            new A2lCharacteristic("Signed", "d", "VALUE", "Scalar_LONG", 0x2000, "-100", "100", null, "CM_X", new LineRange(0, 0)),
        });

        var xlsxPath = TempPaths.NewPath(".xlsx");
        try
        {
            new A2lExcelExporter().Export(original, xlsxPath);
            using (var wb = new XLWorkbook(xlsxPath))
                wb.Worksheets.First().Cell(2, 4).GetString().Should().Be("LONG",
                    "后缀原样写出，不许为了过类型白名单而抹空");

            var regenerated = new A2lSkeletonService().GenerateFromExcel(xlsxPath);

            var ch = regenerated.Modules[0].Characteristics.Should().ContainSingle().Subject;
            ch.RecordLayout.Should().Be("Scalar_LONG", "布局名（含符号性）必须原样回来");
            regenerated.Modules[0].RecordLayouts.Should()
                .Contain(rl => rl.Name == "Scalar_LONG",
                    "引用的 RECORD_LAYOUT 存根要按真实名字生成，不能再硬编码 Scalar_UBYTE");
        }
        finally { if (File.Exists(xlsxPath)) File.Delete(xlsxPath); }
    }

}
