using System.Linq;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>
/// S1-T15: DAQ 10 位置项 + DAQ_LIST（首项位置、其余 tagged）+ EVENT（8 全位置项）
/// （spec §4.4 + §11.3）。TIME_UNIT 按"本文件 A2ML 枚举"换算（UNIT_1MS=6），
/// 绝不用 ASAM 在线表的字节值——S2 线上比对只能信 PeriodMicroseconds。
/// </summary>
public partial class XcpDaqTests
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
        list.EventFixed.Should().Be(0);   // Fix-1 MINOR-3: EVENT_FIXED 锚进真机口径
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

public partial class XcpDaqTests
{
    [Fact]
    public void Uchar_Bound_Violation_Degrades_The_Whole_Daq_Block()
    {
        // Fix-1 (Important): schema 把 MAX_ODT_ENTRIES 声明为 uchar；0x1000 越界 =
        // 值形态不符 → 整块降级 + Missing/Warning 指名字段，绝不静默入模成 4096。
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin DAQ\n STATIC 1 1 0 OPTIMISATION_TYPE_DEFAULT " +
            "ADDRESS_EXTENSION_FREE IDENTIFICATION_FIELD_TYPE_ABSOLUTE " +
            "GRANULARITY_ODT_ENTRY_SIZE_DAQ_BYTE 4 NO_OVERLOAD_INDICATION\n" +
            " /begin DAQ_LIST\n  0x00\n  DAQ_LIST_TYPE DAQ\n  MAX_ODT 0x0F\n" +
            "  MAX_ODT_ENTRIES 0x1000\n  FIRST_PID 0x00\n  EVENT_FIXED 0x00\n" +
            " /end DAQ_LIST\n/end DAQ\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("DAQ") && e.Message.Contains("MAX_ODT_ENTRIES"));
        var xcp = r.Value!.Modules[0].IfDataXcp!;
        xcp.Daq.Should().BeNull("整块降级 = 不建模");
        xcp.Missing.Should().Contain(f => f.Field == "MAX_ODT_ENTRIES" &&
            f.Reason.Contains("uchar"));
        xcp.Unmodelled.Single().RawText.Should().Contain("MAX_ODT_ENTRIES 0x1000",
            "整块降级 = 原样保真，不是丢掉");
    }
}