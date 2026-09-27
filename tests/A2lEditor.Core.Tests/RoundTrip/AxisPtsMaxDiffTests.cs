using System;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.RoundTrip;

/// <summary>
/// 2026-09-27 评审 P1-5（§7-1）钉约：AXIS_PTS 的 MaxDiff 槽位已建模——编辑入口
/// （WithEditedAddress）落地后，语义 emit 必须带全这个位置项，SaveGuard 指纹
/// 的 AXIS_PTS 段必须能看见它。此前该槽位解析时被跳过，谁先给 AXIS_PTS 加
/// 编辑入口谁就当场丢一个位置项。
/// </summary>
public class AxisPtsMaxDiffTests
{
    private const string DocText = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin MODULE M "m"
          /begin AXIS_PTS A1 "axis"
           0x1000 IQ RL 5 CM 10 0 100
          /end AXIS_PTS
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private static A2lDocument Parse(string text) =>
        Asap131Parser.ParseText(text).Value ?? throw new InvalidOperationException("fixture must parse");

    [Fact]
    public void Parse_CapturesMaxDiff()
    {
        var doc = Parse(DocText);
        doc.Modules[0].AxisPts[0].MaxDiff.Should().Be("5",
            "MaxDiff 槽位必须建模（此前解析时静默跳过）");
    }

    [Fact]
    public void EditedAddress_SemanticEmit_PreservesMaxDiff()
    {
        var doc = Parse(DocText);
        var ax = doc.Modules[0].AxisPts[0].WithEditedAddress(0x2000, "0x2000");
        var edited = doc with
        {
            Modules = new[] { doc.Modules[0] with { AxisPts = new[] { ax } } },
            HasSemanticEdits = true,
        };

        var text = new A2lDocumentWriter().EmitToString(edited);
        var reparsed = Asap131Parser.ParseText(text).Value!;

        reparsed.Modules[0].AxisPts[0].EcuAddress.Should().Be(0x2000UL);
        reparsed.Modules[0].AxisPts[0].MaxDiff.Should().Be("5",
            "语义 emit 必须带全 MaxDiff（真机书写序 RecordLayout [MaxDiff] CompuMethod）");
    }

    [Fact]
    public void EditedAddress_SemanticEmit_PassesSaveGuard()
    {
        var doc = Parse(DocText);
        var ax = doc.Modules[0].AxisPts[0].WithEditedAddress(0x2000, "0x2000");
        var edited = doc with
        {
            Modules = new[] { doc.Modules[0] with { AxisPts = new[] { ax } } },
            HasSemanticEdits = true,
        };

        SaveGuard.Verify(edited, out var diffs).Should().BeTrue(
            "合法 AXIS_PTS 地址编辑不得被守卫误伤：" + string.Join("\n", diffs));
    }
}
