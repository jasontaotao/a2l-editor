using System.Linq;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>
/// S1-T15: DAQ 10 位置项 + DAQ_LIST（首项位置、其余 tagged）+ EVENT（8 全位置项）
/// （spec §4.4 + §11.3）。TIME_UNIT 按"本文件 A2ML 枚举"换算（UNIT_1MS=6），
/// 绝不用 ASAM 在线表的字节值——S2 线上比对只能信 PeriodMicroseconds。
/// </summary>
public class XcpDaqTests
{
    [Fact]
    public void RealSample_Daq_Capabilities()
    {
        var dq = SampleFiles.LoadReal().Modules.Single(m => m.IfDataXcp?.Daq is not null).IfDataXcp!.Daq!;
        dq.Dynamic.Should().BeFalse();                       // STATIC
        dq.MaxDaq.Should().Be(1);                            // ⇒ 只有一张表，S2 轮转受此限制（spec §4.4）
        dq.MaxEventChannel.Should().Be(1); dq.MinDaq.Should().Be(0);
        dq.MaxOdtEntrySizeDaq.Should().Be(4); dq.OverloadIndication.Should().BeFalse();
        var list = dq.Lists.Single();
        list.MaxOdt.Should().Be(15); list.MaxOdtEntries.Should().Be(100); list.FirstPid.Should().Be(0);
        var ev = dq.Events.Single();
        ev.Name.Should().Be("Event0"); ev.Direction.Should().Be("DAQ");
        ev.TimeCycle.Should().Be(10); ev.TimeUnitCode.Should().Be(6);
        ev.PeriodMicroseconds.Should().Be(10_000);          // 10 ms ⇒ 100 Hz
        ev.TimeUnitBasis.Should().Be("A2ML UNIT_1MS=6 (this file's enum, not the XCP wire table)");
        dq.Missing.Should().BeEmpty();
    }

    [Fact]
    public void Budget_Formula_Uses_Modelled_Numbers_Not_Hardcoded_Ones()
    {
        var ifd = SampleFiles.LoadReal().Modules[0].IfDataXcp!;
        var dq = ifd.Daq!; var pl = ifd.ProtocolLayer!;
        // 每拍字节数 = MAX_ODT × (MAX_DTO − 1)。MAX_DTO 来自协议层（Task 14），
        // 不是 MAX_ODT_ENTRIES——拿后者凑会写出一个"碰巧等于 105"的假公式。
        (pl.MaxDto!.Value - 1).Should().Be(7u);
        (dq.Lists.Single().MaxOdt!.Value * (pl.MaxDto!.Value - 1)).Should().Be(105u);
    }
}
