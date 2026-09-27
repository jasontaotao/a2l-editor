using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Services;
using A2lEditor.Core.Addressing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Map;

public class MapAlignmentServiceTests
{
    private readonly MapAlignmentService _sut = new(new NoopAdapter());

    private sealed class NoopAdapter : IMapSymbolTableAdapter
    {
        public IReadOnlyList<MapSymbol> LoadSymbols(string mapPath) =>
            Array.Empty<MapSymbol>();
    }

    private static A2lDocument DocWith(params A2lMeasurement[] ms) =>
        new(
            A2lVersion.V1_31, "P", "", "", null,
            new[]
            {
                new A2lModule(
                    "M", "", ms,
                    Array.Empty<A2lCharacteristic>(),
                    Array.Empty<A2lAxisPts>(),
                    Array.Empty<A2lCompuMethod>(),
                    Array.Empty<A2lRecordLayout>(),
                    Array.Empty<A2lGroup>(),
                    null,
                    Array.Empty<A2lAxisDescr>(),
                    Array.Empty<A2lUserRights>(),
                    Array.Empty<A2lVersionInfo>(),
                    Array.Empty<A2lAxisPtsX>(),
                    new LineRange(0, 0))
            },
            "", 0);

    [Fact]
    public void ValidateCoverage_AllMatched_ReturnsZeroMissing()
    {
        var syms = new[] { new MapSymbol("Battery_Voltage", 0x1000), new MapSymbol("Cell_Temp", 0x2000) };
        var doc = DocWith(
            new A2lMeasurement("Battery_Voltage", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0, new LineRange(0, 0)),
            new A2lMeasurement("Cell_Temp", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0, new LineRange(0, 0)));
        var report = _sut.ValidateCoverage(syms, doc);
        report.TotalMapSymbols.Should().Be(2);
        report.MatchedInA2l.Should().Be(2);
        report.MissingFromA2l.Should().Be(0);
        report.ExtraInA2l.Should().BeEmpty();
    }

    [Fact]
    public void ValidateCoverage_PartialMatch_ReturnsMissingAndExtra()
    {
        var syms = new[] { new MapSymbol("Battery_Voltage", 0x1000), new MapSymbol("Ghost_Symbol", 0x9000) };
        var doc = DocWith(
            new A2lMeasurement("Battery_Voltage", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0, new LineRange(0, 0)),
            new A2lMeasurement("Unrelated_Measurement", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0, new LineRange(0, 0)));
        var report = _sut.ValidateCoverage(syms, doc);
        report.TotalMapSymbols.Should().Be(2);
        report.MatchedInA2l.Should().Be(1);
        report.MissingFromA2l.Should().Be(1);
        report.ExtraInA2l.Should().Contain("Unrelated_Measurement");
    }

    [Fact]
    public void ApplyAddresses_MatchedMeasurements_UpdatesEcuAddress()
    {
        var syms = new[] { new MapSymbol("Battery_Voltage", 0xABCD) };
        var doc = DocWith(
            new A2lMeasurement("Battery_Voltage", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0x0000, new LineRange(0, 0)));
        var result = _sut.ApplyAddresses(doc, syms, new MapApplyOptions(false, false, null));
        result.UpdatedCount.Should().Be(1);
        result.SkippedCount.Should().Be(0);
        result.NewDocument.Should().NotBeNull();
        result.NewDocument!.Modules[0].Measurements[0].EcuAddress.Should().Be(0xABCDUL);
    }

    [Fact]
    public void ApplyAddresses_DryRun_ReturnsNullNewDocument()
    {
        var syms = new[] { new MapSymbol("Battery_Voltage", 0xABCD) };
        var doc = DocWith(
            new A2lMeasurement("Battery_Voltage", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0x0000, new LineRange(0, 0)));
        var result = _sut.ApplyAddresses(doc, syms, new MapApplyOptions(true, false, null));
        result.UpdatedCount.Should().Be(1);
        result.NewDocument.Should().BeNull();
    }

    [Fact]
    public void ApplyAddresses_Immutability_OriginalDocUnchanged()
    {
        var syms = new[] { new MapSymbol("Battery_Voltage", 0xABCD) };
        var origMeas = new A2lMeasurement("Battery_Voltage", "", A2lDataType.UBYTE, "", "1", "1", "0", "100", 0x0000, new LineRange(0, 0));
        var doc = DocWith(origMeas);
        _sut.ApplyAddresses(doc, syms, new MapApplyOptions(false, false, null));
        // Original doc's measurement EcuAddress unchanged.
        doc.Modules[0].Measurements[0].EcuAddress.Should().Be(0x0000UL);
    }

    // ====================================================================
    //  v0.21 B2: MAP 覆盖地址后，原始书写形式（EcuAddressText）已失真，
    //  必须置 null 让 Writer 走规范化 0x emit，而不是写回旧文本。
    // ====================================================================

    [Fact]
    public void ApplyAddresses_OverwrittenAddress_ClearsOriginalText()
    {
        var doc = Asap131Parser.ParseText(
            "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin MEASUREMENT Battery_Voltage \"d\" UBYTE CM 1 1 0 100 ECU_ADDRESS 6800\n" +
            "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n").Value!;
        var syms = new[] { new MapSymbol("Battery_Voltage", 0xABCD) };

        var result = _sut.ApplyAddresses(doc, syms, new MapApplyOptions(false, false, null));
        var sw = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(result.NewDocument!, sw);

        result.NewDocument!.Modules[0].Measurements[0].EcuAddressText.Should().BeNull(
            "地址被 MAP 覆盖后旧书写形式已失真，必须置 null 走规范化 emit");
        sw.ToString().Should().Contain("ECU_ADDRESS 0xABCD");
    }

    // ====================================================================
    //  MAP2 regression — when the source document was loaded from a real
    //  .a2l file it carries the full RawText. A2lDocumentWriter short-circuits
    //  on non-empty RawText (Asap131DocumentWriter L18-22) and emits the
    //  original bytes verbatim. MapAlignmentService.ApplyAddresses used to
    //  spread results via "doc with { Modules = ... }" which PRESERVES
    //  RawText, so a real "map update --no-dry-run" wrote the file back
    //  UNCHANGED and the ECU_ADDRESS edits were silently lost.
    //  Existing unit tests missed this because their helper (DocWith) sets
    //  RawText="" — the writer then walks the semantic path and the loss
    //  never happens. This test loads a real doc with RawText to close the
    //  blind spot.
    // ====================================================================

    private const string RawDocWithEcuAddress =
        "ASAP2_VERSION  1 31\n"
        + "/begin PROJECT P \"comment\"\n"
        + " /begin MODULE M \"\"\n"
        + "  /begin MEASUREMENT VBatt \"\" UBYTE CM 0 0 0 255 ECU_ADDRESS 0x1000 /end MEASUREMENT\n"
        + " /end MODULE\n"
        + "/end PROJECT\n";

    [Fact]
    public void ApplyAddresses_OnDocumentWithRawText_PersistsEcuAddress_InWriterOutput()
    {
        // Real-world path: open a .a2l file (RawText populated) → apply → write.
        var doc = Asap131Parser.ParseText(RawDocWithEcuAddress).Value!;
        doc.Modules[0].Measurements[0].EcuAddress.Should().Be(0x1000UL);

        // Supply a map symbol that forces a NEW distinct address (0xDEAD).
        var syms = new[] { new MapSymbol("VBatt", 0xDEAD) };
        var result = _sut.ApplyAddresses(doc, syms, new MapApplyOptions(false, false, null));
        result.UpdatedCount.Should().Be(1);
        result.NewDocument.Should().NotBeNull();

        var sw = new System.IO.StringWriter();
        new A2lDocumentWriter().WriteToString(result.NewDocument!, sw);
        var written = sw.ToString();

        written.Should().Contain("ECU_ADDRESS 0xDEAD",
            "MAP2 regression: with RawText preserved, the writer short-circuited to "
            + "the original text and the address update was silently lost");
        written.Should().NotContain("ECU_ADDRESS 0x1000",
            "the old address must be replaced, not duplicated");
        // Round-trip sanity: semantic emit must still produce A2L the parser
        // can re-read with the new address intact (writer did not corrupt the
        // structure when forced off the RawText path).
        Asap131Parser.ParseText(written).Value!.Modules[0].Measurements[0]
            .EcuAddress.Should().Be(0xDEADUL);
    }

    // ====================================================================
    //  v0.21 C1: 语义修改改为显式 HasSemanticEdits 标记——RawText 保留原样
    //  （v0.20 时代的 RawText="" 销毁式做法废除）。
    // ====================================================================

    [Fact]
    public void ApplyAddresses_ResultDocument_KeepsRawTextAndMarksSemanticEdits()
    {
        var doc = Asap131Parser.ParseText(RawDocWithEcuAddress).Value!;
        var syms = new[] { new MapSymbol("VBatt", 0xDEAD) };

        var result = _sut.ApplyAddresses(doc, syms, new MapApplyOptions(false, false, null));

        result.NewDocument!.RawText.Should().Be(doc.RawText,
            "语义修改不再销毁原始文本");
        result.NewDocument.HasSemanticEdits.Should().BeTrue();
    }

    // ====================================================================
    // 2026-09-27 评审 P1-5：覆盖率与回填扩到 CHARACTERISTIC/AXIS_PTS——此前只数
    // MEASUREMENT，真机 1,377 个 CHARACTERISTIC 既不参与统计也永不被回填（§5.2-4）。
    // ====================================================================

    private static A2lDocument ThreeKindDoc() => new(
        A2lVersion.V1_31, "P", "", "", null,
        new[]
        {
            new A2lModule(
                "M", "",
                Array.Empty<A2lMeasurement>(),
                new[]
                {
                    new A2lCharacteristic("Char_One", "d", "VALUE", "RL",
                        0x777, "0", "100", null, null, new LineRange(0, 0)),
                },
                new[]
                {
                    new A2lAxisPts("Axis_One", "d", "RL", 0x555, "iq", "cm",
                        10, "0", "100", new LineRange(0, 0), MaxDiff: "5"),
                },
                Array.Empty<A2lCompuMethod>(),
                Array.Empty<A2lRecordLayout>(),
                Array.Empty<A2lGroup>(),
                null,
                Array.Empty<A2lAxisDescr>(),
                Array.Empty<A2lUserRights>(),
                Array.Empty<A2lVersionInfo>(),
                Array.Empty<A2lAxisPtsX>(),
                new LineRange(0, 0))
        },
        "", 0);

    [Fact]
    public void ValidateCoverage_IncludesCharacteristicsAndAxisPts()
    {
        var syms = new[]
        {
            new MapSymbol("Char_One", 0x10),
            new MapSymbol("Axis_One", 0x20),
            new MapSymbol("Ghost_Symbol", 0x30),
        };

        var report = _sut.ValidateCoverage(syms, ThreeKindDoc());

        report.MatchedInA2l.Should().Be(2, "CHARACTERISTIC/AXIS_PTS 也计入覆盖统计（§5.2-4）");
        report.MissingFromA2l.Should().Be(1);
    }

    [Fact]
    public void ApplyAddresses_BackfillsCharacteristicsAndAxisPts_AndRecordsOldAddress()
    {
        var syms = new[]
        {
            new MapSymbol("Char_One", 0xABCD),
            new MapSymbol("Axis_One", 0x1234),
        };

        var result = _sut.ApplyAddresses(ThreeKindDoc(), syms, new MapApplyOptions(false, false, null));

        result.UpdatedCount.Should().Be(2);
        var mod = result.NewDocument!.Modules[0];
        mod.Characteristics[0].EcuAddress.Should().Be(0xABCDUL);
        mod.AxisPts[0].EcuAddress.Should().Be(0x1234UL);
        mod.AxisPts[0].MaxDiff.Should().Be("5", "编辑入口不得丢 MaxDiff 槽位（评审 §7-1）");
        result.AppliedUpdates.Should().Contain(u => u.ObjectName == "Char_One" && u.OldAddress == 0x777UL,
            "逐条清单需要旧地址（P1-5）");
    }
}
