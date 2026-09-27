using System.IO;
using System.Text.RegularExpressions;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Addressing;
using A2lEditor.Core.Services;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.RoundTrip;

/// <summary>
/// S1-T25-fix3：MAP 应用链路保真（用户验收实踩三个缺陷）。
/// 缺陷 B：lexer 把 `\n` 转义吞成 `n`——语义 emit 一碰到被编辑块就写坏描述串。
/// 缺陷 A：MEASUREMENT/CHARACTERISTIC/AXIS_PTS 语义 emit 压成单行，毁掉真机排版。
/// 缺陷 C 的地址应用另加外科手术补丁（MapTextPatcher）：只改 ECU_ADDRESS token 行，
/// 其余行逐字节不动——全文件语义重排已实测摧毁真机排版（34,748/35,844 行 diff）。
/// </summary>
public class MapApplyFidelityTests
{
    private const string EscapedDoc =
        "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin MEASUREMENT X \"line1\\nline2\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x1\n" +
        "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n";

    private static A2lDocument Parse(string text) => Asap131Parser.ParseText(text).Value!;

    private static string SemanticEmit(A2lDocument edited)
    {
        var sw = new StringWriter();
        new A2lDocumentWriter().WriteToString(edited, sw);
        return sw.ToString();
    }

    private static A2lDocument WithEditedMeasurement(A2lDocument doc, string name, ulong address)
    {
        var module = doc.Modules[0];
        var target = module.Measurements.Single(m => m.Name == name);
        var edited = target.WithEditedAddress(address);
        return doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Measurements = m.Measurements.Select(x => x == target ? edited : x).ToList() }
                : m).ToList()
        };
    }

    // ------------------------------------------------------------------
    // 缺陷 B：转义逐字保真
    // ------------------------------------------------------------------

    [Fact]
    public void Lexer_KeepsEscapeSequences_Verbatim()
    {
        var doc = Parse(EscapedDoc);
        // 修复前 lexer 吞反斜杠：`\n` → `n`（"line1nline2"）。
        doc.Modules[0].Measurements[0].LongIdentifier.Should().Be("line1\\nline2");
    }

    [Fact]
    public void SemanticEmit_EditedMeasurement_PreservesEscapeSequences()
    {
        var doc = Parse(EscapedDoc);
        var emitted = SemanticEmit(WithEditedMeasurement(doc, "X", 0x2));

        // emit 文本里转义序列原样在（不丢反斜杠、也不翻倍成 \\n）。
        emitted.Should().Contain("\"line1\\nline2\"");

        var reparsed = Parse(emitted);
        reparsed.Modules[0].Measurements[0].LongIdentifier.Should().Be("line1\\nline2");
    }

    // ------------------------------------------------------------------
    // 缺陷 A：语义 emit 按真机书写序多行输出
    // ------------------------------------------------------------------

    [Fact]
    public void SemanticEmit_EditedMeasurement_IsMultiLine_MachineLayout()
    {
        var doc = Parse(EscapedDoc);
        var emitted = SemanticEmit(WithEditedMeasurement(doc, "X", 0x2));
        var lines = emitted.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        lines.Should().Contain("/begin MEASUREMENT X \"line1\\nline2\"");
        lines.Should().Contain("      UBYTE CM 1 1 0 100");          // 属性行 6 空格缩进
        lines.Should().Contain("      ECU_ADDRESS 0x2");             // ECU_ADDRESS 独占一行
        lines.Should().Contain("    /end MEASUREMENT");              // /end 4 空格缩进
    }

    [Fact]
    public void SemanticEmit_EditedCharacteristic_IsMultiLine_SourceOrder()
    {
        const string text =
            "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin CHARACTERISTIC C \"d\"\n" +
            "      VALUE 0x1 Scalar_UBYTE 0 CM1 0 100\n" +
            "      EXTENDED_LIMITS 0 100\n" +
            "      FORMAT \"%3.0\"\n" +
            "    /end CHARACTERISTIC\n" +
            "/end MODULE\n/end PROJECT\n";
        var doc = Parse(text);
        var module = doc.Modules[0];
        var target = module.Characteristics.Single(c => c.Name == "C");
        var edited = target with { EcuAddressText = "0x2", SourceText = null };
        var editedDoc = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Characteristics = m.Characteristics.Select(x => x == target ? edited : x).ToList() }
                : m).ToList()
        };
        var emitted = SemanticEmit(editedDoc);
        var lines = emitted.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        // 真机书写序：Type Addr RecordLayout MaxDiff Conversion Lower Upper。
        lines.Should().Contain("      VALUE 0x2 Scalar_UBYTE 0 CM1 0 100");
        lines.Should().Contain("      EXTENDED_LIMITS 0 100");
        lines.Should().Contain("      FORMAT \"%3.0\"");
        lines.Should().Contain("    /end CHARACTERISTIC");

        // 往返：emit → 重解析字段一致。
        var reparsed = Parse(emitted).Modules[0].Characteristics.Single(c => c.Name == "C");
        reparsed.EcuAddressText.Should().Be("0x2");
        reparsed.MaxDiff.Should().Be(target.MaxDiff);
        reparsed.Conversion.Should().Be(target.Conversion);
        reparsed.LowerLimit.Should().Be(target.LowerLimit);
        reparsed.UpperLimit.Should().Be(target.UpperLimit);
        reparsed.Format.Should().Be("%3.0");
    }

    [Fact]
    public void SemanticEmit_EditedAxisPts_IsMultiLine_SourceOrder()
    {
        const string text =
            "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin AXIS_PTS A \"d\"\n" +
            "      0x1 NO_INPUT_QUANTITY RL1 0 CM1 5 -10 10\n" +
            "    /end AXIS_PTS\n" +
            "/end MODULE\n/end PROJECT\n";
        var doc = Parse(text);
        var module = doc.Modules[0];
        var target = module.AxisPts.Single(a => a.Name == "A");
        var edited = target with { EcuAddressText = "0x2", SourceText = null };
        var editedDoc = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { AxisPts = m.AxisPts.Select(x => x == target ? edited : x).ToList() }
                : m).ToList()
        };
        var emitted = SemanticEmit(editedDoc);
        var lines = emitted.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        // 真机书写序：Addr InputQuantity RecordLayout [MaxDiff] CompuMethod NumberOfAxisPts Lower Upper。
        // 2026-09-27 评审 P1-5（§7-1）：MaxDiff 槽位已建模——语义 emit 必须携带
        //（取代旧的"不建模不携带"冻结裁决，否则编辑入口落地即丢位置项）。
        lines.Should().Contain("      0x2 NO_INPUT_QUANTITY RL1 0 CM1 5 -10 10");
        lines.Should().Contain("    /end AXIS_PTS");

        var reparsed = Parse(emitted).Modules[0].AxisPts.Single(a => a.Name == "A");
        reparsed.EcuAddressText.Should().Be("0x2");
        reparsed.MaxDiff.Should().Be("0", "MaxDiff 槽位必须随语义 emit 往返");
        reparsed.CompuMethod.Should().Be("CM1");
        reparsed.NumberOfAxisPts.Should().Be(target.NumberOfAxisPts);
        reparsed.LowerLimit.Should().Be(target.LowerLimit);
        reparsed.UpperLimit.Should().Be(target.UpperLimit);
    }

    // ------------------------------------------------------------------
    // 外科手术补丁：apply 1 个地址 → 全文件仅 1 行差异
    // ------------------------------------------------------------------

    [Fact]
    public void MapTextPatcher_OnRealSample_PatchesExactlyOneLine()
    {
        var doc = SampleFiles.LoadReal();
        var target = doc.Modules[0].Measurements.Single(m => m.Name == "B2V_ST1_ChgMode");

        var patched = MapTextPatcher.TryPatch(doc,
            new[] { new MapAddressUpdate(target.Name, 0x12345678UL, target.SourceLines) });

        patched.Should().NotBeNull();
        var origLines = File.ReadAllText(SampleFiles.RealPath).Split('\n');
        var newLines = patched!.Split('\n');
        newLines.Length.Should().Be(origLines.Length);

        var diffIndexes = new List<int>();
        for (int i = 0; i < origLines.Length; i++)
            if (origLines[i].TrimEnd('\r') != newLines[i].TrimEnd('\r'))
                diffIndexes.Add(i);

        diffIndexes.Should().ContainSingle("apply 1 个地址只许改 1 行");
        newLines[diffIndexes[0]].TrimEnd('\r').Should().MatchRegex(@"^\s*ECU_ADDRESS\s+0x12345678\s*$");

        // 重解析补丁文本：地址已更新、含 `\n` 转义的描述串逐字未动。
        var reparsed = Parse(patched);
        var m = reparsed.Modules[0].Measurements.Single(x => x.Name == target.Name);
        m.EcuAddress.Should().Be(0x12345678UL);
        m.EcuAddressText.Should().Be("0x12345678");
    }

    [Fact]
    public void MapTextPatcher_NoEcuAddressLine_ReturnsNull()
    {
        var doc = Parse(EscapedDoc);
        var target = doc.Modules[0].Measurements.Single(m => m.Name == "X");
        var noAddr = target with { SourceText = target.SourceText!.Replace("ECU_ADDRESS 0x1", "FORMAT \"%3.0\"") };
        var doc2 = doc with
        {
            Modules = doc.Modules.Select(m => m with
            {
                Measurements = m.Measurements.Select(x => x == target ? noAddr : x).ToList()
            }).ToList()
        };
        MapTextPatcher.TryPatch(doc2,
            new[] { new MapAddressUpdate(noAddr.Name, 0x2UL, noAddr.SourceLines) }).Should().BeNull();
    }

    [Fact]
    public void ApplyAddresses_ReportsAppliedUpdates_ForPatcher()
    {
        var doc = Parse(EscapedDoc);
        var symbols = new[] { new MapSymbol("X", 0x2UL) };
        var result = new MapAlignmentService(new StubTable()).ApplyAddresses(
            doc, symbols, new MapApplyOptions(false, false, null));

        result.UpdatedCount.Should().Be(1);
        result.AppliedUpdates.Should().ContainSingle();
        result.AppliedUpdates![0].ObjectName.Should().Be("X");
        result.AppliedUpdates[0].NewAddress.Should().Be(0x2UL);
        result.AppliedUpdates[0].SourceLines.Should().Be(doc.Modules[0].Measurements[0].SourceLines);
    }

    private sealed class StubTable : IMapSymbolTableAdapter
    {
        public IReadOnlyList<MapSymbol> LoadSymbols(string mapPath) => Array.Empty<MapSymbol>();
    }
}
