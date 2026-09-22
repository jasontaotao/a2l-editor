using System.Linq;
using A2lEditor.Core;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>
/// S1-T17: XCP_ON_CAN（a2l 825-835，A2ML CAN_Parameters）。CAN 号原样存是硬规矩
///（spec §4.7-b）：0x98FFF666 超 29 位也不掩码、不改写、不换进制——掩码规则归
/// host 侧，Core 只报提醒级 note。
/// </summary>
public class XcpOnCanTests
{
    [Fact]
    public void RealSample_XcpOnCan_Raw_Ids_And_Bit_Timing()
    {
        var c = SampleFiles.LoadReal().Modules.Single(m => m.IfDataXcp?.OnCan.Count > 0)
            .IfDataXcp!.OnCan.Single();
        c.CanVersion.Should().Be(0x0100);
        c.MasterCanIdRaw.Should().Be(0x98FFF666, "> 0x1FFFFFFF：包不动它，掩码规则归 host（spec §4.7-b）");
        c.SlaveCanIdRaw.Should().Be(0x98FFF667);
        c.MasterCanIdLine.Should().Be(827, "§4.7-b 报警要能指到 CAN_ID_MASTER 值 token 行");
        c.SlaveCanIdLine.Should().Be(828);
        c.Baudrate.Should().Be(500_000);          // 真机 0x07A120
        c.SamplePoint.Should().Be(75);            // 真机 0x4B
        c.SampleRate.Should().Be("SINGLE");
        c.BtlCycles.Should().Be(8);               // 真机 0x08
        c.Sjw.Should().Be(2);                     // 真机 0x02
        c.SyncEdge.Should().Be("SINGLE");
        c.MaxDlcRequired.Should().BeFalse("真机未声明 MAX_DLC_REQUIRED（flag 缺席合法，FREEZE_SUPPORTED 先例）");
        c.Missing.Should().BeEmpty();
        c.SourceText.Should().Contain("0x98FFF666", "整块原文保真（spec §8.3）");
    }

    [Fact]
    public void Out_Of_Range_Can_Id_Is_Warned_But_Not_Renumbered()
    {
        var notes = Asap2PackageApi.CollectCrossChecks(SampleFiles.LoadReal());
        var n = notes.Single(x => x.Kind == CrossCheckKind.CanIdBeyond29Bits);
        n.Message.Should().Contain("0x98FFF666").And.Contain("0x1FFFFFFF").And.Contain("host 侧掩码待定");
        n.Severity.Should().Be(ErrorSeverity.Warning);
        n.Lines.Should().Contain(827).And.Contain(828);
        notes.Should().NotContain(x => x.Kind == CrossCheckKind.CanIdBeyond29Bits && x.Severity == ErrorSeverity.Error);
    }
}
