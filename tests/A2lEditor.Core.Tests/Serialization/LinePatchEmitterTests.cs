using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Serialization;

/// <summary>
/// S1-fix7：LinePatchEmitter——语义编辑行级化。
/// 以 doc.RawText 为底稿，仅替换被编辑块（SourceText==null 且 SourceLines 有效）的
/// 行区间为该块的语义 emit 文本；空行/自由注释/未编辑块/版本行逐字保留。
/// 不可行时必须整体回退（return false），绝不半途而废。
/// </summary>
public class LinePatchEmitterTests
{
    private const string Cr = "\r\n";

    // 行号（1-based）：1 版本行 / 2 PROJECT / 3 MODULE / 4-5 MEASUREMENT A /
    // 6 空行 / 7 自由注释 / 8-11 MEASUREMENT B（9 FORMAT、10 MY_FLAG 尾巴）/
    // 12-13 MEASUREMENT C / 14 /end MODULE / 15 /end PROJECT / 16 尾空行。
    private const string SampleCrLf =
        "ASAP2_VERSION 1 40" + Cr +
        "/begin PROJECT P \"demo\"" + Cr +
        "  /begin MODULE M \"m\"" + Cr +
        "    /begin MEASUREMENT A \"a\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x100" + Cr +
        "    /end MEASUREMENT" + Cr +
        Cr +
        "    // free comment between blocks" + Cr +
        "    /begin MEASUREMENT B \"b\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x200" + Cr +
        "      FORMAT \"%u\"" + Cr +
        "      MY_FLAG" + Cr +
        "    /end MEASUREMENT" + Cr +
        "    /begin MEASUREMENT C \"c\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x300" + Cr +
        "    /end MEASUREMENT" + Cr +
        "  /end MODULE" + Cr +
        "/end PROJECT" + Cr;

    private static A2lDocument Parse(string text) => Asap131Parser.ParseText(text).Value!;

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
    // 行级补丁：除被编辑块外逐字节保留（含空行、自由注释、\r\n）
    // ------------------------------------------------------------------

    [Fact]
    public void EditedMeasurement_NonEditedLinesAreByteIdentical()
    {
        var doc = Parse(SampleCrLf);
        var edited = WithEditedMeasurement(doc, "B", 0x999);

        var ok = A2lDocumentWriter.TryEmitWithLinePatches(edited, out var patched);

        ok.Should().BeTrue();
        var originalLines = SampleCrLf.Split("\r\n");
        var patchedLines = patched.Split("\r\n");

        // 被编辑块 B 的行区间：8..11（/begin B 起、/end MEASUREMENT 止）。
        // 区间外所有行逐字节相等（空行、注释、版本行、\r\n 形态全部原样）。
        patchedLines.Take(7).Should().Equal(originalLines.Take(7));
        patchedLines.Skip(patchedLines.Length - (originalLines.Length - 11))
            .Should().Equal(originalLines.Skip(11));

        // 编辑后块内语义正确：新地址在、FORMAT/MY_FLAG（未建模尾巴）不丢。
        patched.Should().Contain("ECU_ADDRESS 0x999");
        patched.Should().Contain("      FORMAT \"%u\"");
        patched.Should().Contain("MY_FLAG");
        patched.Should().NotContain("0x200");

        var reparsed = Parse(patched);
        reparsed.Modules[0].Measurements.Single(m => m.Name == "B").EcuAddress.Should().Be(0x999);
        reparsed.Modules[0].Measurements.Should().HaveCount(3);
        // 未编辑块 A 原文保留。
        patched.Should().Contain("    /begin MEASUREMENT A \"a\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x100");
    }

    [Fact]
    public void EditedMeasurement_LfOnlyFile_KeepsLfOutsideBlock()
    {
        var sampleLf = SampleCrLf.Replace("\r\n", "\n");
        var doc = Parse(sampleLf);
        var edited = WithEditedMeasurement(doc, "B", 0x999);

        var ok = A2lDocumentWriter.TryEmitWithLinePatches(edited, out var patched);

        ok.Should().BeTrue();
        var originalLines = sampleLf.Split('\n');
        var patchedLines = patched.Split('\n');
        patchedLines.Take(7).Should().Equal(originalLines.Take(7));
        patchedLines.Skip(patchedLines.Length - (originalLines.Length - 11))
            .Should().Equal(originalLines.Skip(11));

        // S1-fix7-polish: LF file - replacement text of the edited block must follow LF too.
        patched.Should().NotContain("\r");
    }

    // ------------------------------------------------------------------
    // 新增块插入
    // ------------------------------------------------------------------

    [Fact]
    public void NewMeasurement_InsertedAfterLastSibling()
    {
        var doc = Parse(SampleCrLf);
        var module = doc.Modules[0];
        var added = new A2lMeasurement("D", "d", A2lDataType.UBYTE, "CM", "1", "1", "0", "100",
            0x400, new LineRange(0, 0));
        var edited = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Measurements = module.Measurements.Append(added).ToList() }
                : m).ToList()
        };

        var ok = A2lDocumentWriter.TryEmitWithLinePatches(edited, out var patched);

        ok.Should().BeTrue();
        // 插在最后一个兄弟块（C）之后、/end MODULE 之前。
        var endC = patched.IndexOf("/end MEASUREMENT", patched.IndexOf("MEASUREMENT C", StringComparison.Ordinal), StringComparison.Ordinal);
        var beginD = patched.IndexOf("/begin MEASUREMENT D", StringComparison.Ordinal);
        var endModule = patched.IndexOf("/end MODULE", StringComparison.Ordinal);
        endC.Should().BeGreaterThan(-1);
        beginD.Should().BeGreaterThan(endC);
        endModule.Should().BeGreaterThan(beginD);

        var reparsed = Parse(patched);
        var d = reparsed.Modules[0].Measurements.Single(m => m.Name == "D");
        d.EcuAddress.Should().Be(0x400);
        reparsed.Modules[0].Measurements.Should().HaveCount(4);
    }

    [Fact]
    public void NewGroup_EmptyCollection_InsertedBeforeEndModule()
    {
        var doc = Parse(SampleCrLf);
        var module = doc.Modules[0];
        var added = new A2lGroup("G1", "g", false,
            Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0));
        var edited = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Groups = new[] { added } }
                : m).ToList()
        };

        var ok = A2lDocumentWriter.TryEmitWithLinePatches(edited, out var patched);

        ok.Should().BeTrue();
        var beginG = patched.IndexOf("/begin GROUP G1", StringComparison.Ordinal);
        var endModule = patched.IndexOf("/end MODULE", StringComparison.Ordinal);
        beginG.Should().BeGreaterThan(-1);
        endModule.Should().BeGreaterThan(beginG);

        var reparsed = Parse(patched);
        reparsed.Modules[0].Groups.Single(g => g.Name == "G1").Should().NotBeNull();
    }

    // ------------------------------------------------------------------
    // 回退锚：不可行必须 return false（宁可回退不可猜）
    // ------------------------------------------------------------------

    [Fact]
    public void RawTextEmpty_ReturnsFalse()
    {
        var doc = Parse(SampleCrLf) with { RawText = "" };
        var edited = WithEditedMeasurement(doc, "B", 0x999);

        A2lDocumentWriter.TryEmitWithLinePatches(edited, out _).Should().BeFalse();
    }

    [Fact]
    public void NoSemanticEdits_ReturnsFalse()
    {
        var doc = Parse(SampleCrLf);   // HasSemanticEdits=false

        A2lDocumentWriter.TryEmitWithLinePatches(doc, out _).Should().BeFalse();
    }

    [Fact]
    public void SourceLineCountMismatch_ReturnsFalse()
    {
        var doc = Parse(SampleCrLf);
        var edited = WithEditedMeasurement(doc, "B", 0x999) with { SourceLineCount = 9999 };

        A2lDocumentWriter.TryEmitWithLinePatches(edited, out _).Should().BeFalse();
    }
    // ------------------------------------------------------------------
    // S1-fix7-polish: unpatched collections (COMPU_METHOD/USER_RIGHTS/
    // VERSION/AXIS_PTS_X, no SourceText contract) containing a new block
    // (invalid SourceLines) must force a full fallback - never drop it.
    // ------------------------------------------------------------------

    [Fact]
    public void NewCompuMethod_UnhandledCollection_ReturnsFalse()
    {
        var doc = Parse(SampleCrLf);
        var module = doc.Modules[0];
        var added = new A2lCompuMethod("CM2", "new conversion", "RAT_FUNC", "%6.4", "%",
            new RatFuncConversion(1, 0, 0, 0, 1, 0), new LineRange(0, 0));
        var edited = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { CompuMethods = module.CompuMethods.Append(added).ToList() }
                : m).ToList()
        };

        A2lDocumentWriter.TryEmitWithLinePatches(edited, out _).Should().BeFalse();
    }

    [Fact]
    public void NewUserRightsOrVersionOrAxisPtsX_ReturnsFalse()
    {
        var doc = Parse(SampleCrLf);
        var module = doc.Modules[0];
        var edited = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with
                {
                    UserRights = module.UserRights.Append(
                        new A2lUserRights("U1", "READ", "WRITE", "", new LineRange(0, 0))).ToList(),
                    VersionInfo = module.VersionInfo.Append(
                        new A2lVersionInfo("1.0.0", DateTime.MinValue, "", "", new LineRange(0, 0))).ToList(),
                    AxisPtsX = module.AxisPtsX.Append(
                        new A2lAxisPtsX("AXX", "x", "RL", null, "IQ", "CM", null, "0", "100",
                            new LineRange(0, 0))).ToList()
                }
                : m).ToList()
        };

        A2lDocumentWriter.TryEmitWithLinePatches(edited, out _).Should().BeFalse();
    }

    // ------------------------------------------------------------------
    // S1-fix7-polish: LF file - replacement text of edited and inserted
    // blocks follows LF, not Environment.NewLine (which injects \r\n on
    // Windows into LF-only files).
    // ------------------------------------------------------------------

    [Fact]
    public void NewMeasurement_LfOnlyFile_InsertedTextKeepsLf()
    {
        var sampleLf = SampleCrLf.Replace("\r\n", "\n");
        var doc = Parse(sampleLf);
        var module = doc.Modules[0];
        var added = new A2lMeasurement("D", "d", A2lDataType.UBYTE, "CM", "1", "1", "0", "100",
            0x400, new LineRange(0, 0));
        var edited = doc with
        {
            HasSemanticEdits = true,
            Modules = doc.Modules.Select(m => m == module
                ? m with { Measurements = module.Measurements.Append(added).ToList() }
                : m).ToList()
        };

        var ok = A2lDocumentWriter.TryEmitWithLinePatches(edited, out var patched);

        ok.Should().BeTrue();
        patched.Should().NotContain("\r");
        var reparsed = Parse(patched);
        reparsed.Modules[0].Measurements.Single(m => m.Name == "D").EcuAddress.Should().Be(0x400);
    }
}
