using A2lEditor.Core.Addressing;
using A2lEditor.Core.Model;
using A2lEditor.Core.Services;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Map;

// S1-T25-fix4: real IAR 9.30 map (*** ENTRY LIST section — name-first rows,
// apostrophe-grouped hex addresses, wrapped long symbol names, "--" sizes,
// Code rows without size) parsed to 0 symbols before this fix (silent failure
// -> apply 0/0). Fixtures are redacted excerpts of a real map.
public class Iar930EntryListTests
{
    private readonly MapSymbolTableAdapter _sut = new();

    [Fact]
    public void LoadSymbols_EntryList_ParsesAllShapes()
    {
        var symbols = _sut.LoadSymbols("samples/MiniMapFixture.iar930.map");

        symbols.Should().HaveCount(6);
        symbols.First(s => s.Name == "B2V_ST1_ChgMode").Address.Should().Be(0x2001_137aUL);
        // "--" size (segment Base/Limit symbols) must still be collected
        symbols.First(s => s.Name == ".XCP_CAL$$Base").Address.Should().Be(0x2001_1f00UL);
        // wrapped long symbol: name on its own line, indented address on the next
        symbols.First(s => s.Name == "ACU_Status_E2E_Cbk::AliverCounterErrFlg").Address.Should().Be(0x2000_7df2UL);
        // no apostrophe in address + wrapped name
        symbols.First(s => s.Name == "ADC12BSARV2_BASE_ADDR32").Address.Should().Be(0xd4f4UL);
        // no size column (Type directly after address)
        symbols.First(s => s.Name == "?main").Address.Should().Be(0xbaff5UL);
    }

    [Fact]
    public void LoadSymbols_OldSymbolTableFormat_StillWorks()
    {
        // legacy IAR format (addr-first, *** SYMBOL TABLE) must not regress
        var symbols = _sut.LoadSymbols("samples/MiniMapFixture.iar.map");
        symbols.Should().HaveCount(3);
        symbols.First(s => s.Name == "Battery_Voltage").Address.Should().Be(0x08000000UL);
    }

    [Fact]
    public void LoadSymbols_ZeroSymbols_ThrowsInvalidMapException()
    {
        // downstream honesty: parse-success-but-0-symbols must fail loudly,
        // never the silent 0/0 chain
        var act = () => _sut.LoadSymbols("samples/MiniMapFixture.iar930-empty.map");
        act.Should().Throw<InvalidMapException>().WithMessage("*0 symbols*");
    }

    [Fact]
    public void Apply_RealA2l_OnlyTouchesEcuAddressLine()
    {
        var symbols = _sut.LoadSymbols("samples/MiniMapFixture.iar930.map");
        var doc = A2lDocument.LoadFromFile("samples/App_merge_INCA.a2l");
        var svc = new MapAlignmentService(_sut);

        var coverage = svc.ValidateCoverage(symbols, doc);
        coverage.MatchedInA2l.Should().BeGreaterThan(0);   // B2V_ST1_ChgMode is a real MEASUREMENT (L1838)

        var result = svc.ApplyAddresses(doc, symbols, new MapApplyOptions(false, false, null));
        result.UpdatedCount.Should().Be(1);

        var patched = MapTextPatcher.TryPatch(doc, result.AppliedUpdates!);
        patched.Should().NotBeNull();

        var origLines = doc.RawText.Split('\n');
        var newLines = patched!.Split('\n');
        newLines.Length.Should().Be(origLines.Length);
        var changed = origLines.Zip(newLines, (a, b) => (A: a, B: b))
                               .Where(t => t.A != t.B)
                               .Select(t => t.B)
                               .ToList();
        changed.Should().HaveCount(1);                     // surgical patch: 1 changed line out of 35,844
        changed[0].Should().Contain("ECU_ADDRESS 0x2001137A");
    }
}
