using System.Linq;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>
/// S1-T14: PROTOCOL_LAYER 12 位置项 + 15 条 OPTIONAL_CMD + 通信模式（spec §4.3），
/// 以及 §4.7-a 的字节序冲突提醒（解码以 MOD_COMMON 为准，两处行号都要报）。
/// </summary>
public class XcpProtocolLayerTests
{
    private static XcpProtocolLayer RealProtocolLayer()
    {
        var doc = SampleFiles.LoadReal();
        return doc.Modules.Single(m => m.IfDataXcp?.ProtocolLayer is not null)
            .IfDataXcp!.ProtocolLayer!;
    }

    [Fact]
    public void RealSample_ProtocolLayer_ExpectedValues()
    {
        var pl = RealProtocolLayer();
        pl.XcpVersion.Should().Be(0x0100);
        pl.T1Ms.Should().Be(2000);
        pl.T2Ms.Should().Be(10000);
        new[] { pl.T3Ms, pl.T4Ms, pl.T5Ms, pl.T6Ms, pl.T7Ms }.Should().AllBeEquivalentTo(0u);
        pl.MaxCto.Should().Be(8);
        pl.MaxDto.Should().Be(8);
        pl.ByteOrder.Should().Be(XcpByteOrder.MsbFirst);
        pl.AddressGranularity.Should().Be(XcpAddressGranularity.Byte);
        pl.OptionalCommands.Should().HaveCount(15)
            .And.Contain(new[]
            {
                "SET_MTA", "UPLOAD", "SHORT_UPLOAD", "DOWNLOAD", "CLEAR_DAQ_LIST",
                "SET_DAQ_PTR", "WRITE_DAQ", "SET_DAQ_LIST_MODE", "START_STOP_DAQ_LIST",
                "START_STOP_SYNCH", "GET_DAQ_PROCESSOR_INFO", "GET_DAQ_RESOLUTION_INFO",
                "GET_DAQ_LIST_INFO", "GET_DAQ_EVENT_INFO", "GET_COMM_MODE_INFO",
            });
        pl.OptionalCommands.Should().NotContain("GET_SEED");   // spec §4.3：不需要解锁
        pl.BlockModeSupportedBySlave.Should().BeTrue();
        pl.BlockModeSupportedByMaster.Should().BeFalse();
        pl.MaxBlockSize.Should().BeNull();
        pl.MinStPin.Should().BeNull();
    }

    [Fact]
    public void RealSample_ByteOrder_Conflict_Is_Reported_With_Both_Lines()
    {
        var doc = SampleFiles.LoadReal();
        var note = Asap2PackageApi.CollectCrossChecks(doc)
            .Single(n => n.Kind == CrossCheckKind.ByteOrderConflict);
        note.Lines.Should().Contain(new[] { 738, 758 });   // MOD_COMMON 行 + PROTOCOL_LAYER 行
        note.Message.Should().Contain("MOD_COMMON")
            .And.Contain("解码以 MOD_COMMON 为准");
    }

    [Fact]
    public void NoConflict_WhenModCommonMatchesProtocolLayer()
    {
        const string text = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin MOD_COMMON \"c\"\n BYTE_ORDER MSB_LAST\n/end MOD_COMMON\n" +
            "/begin IF_DATA XCP\n/begin PROTOCOL_LAYER\n 0x0100 0x07D0 0x2710 0 0 0 0 0 8 8\n" +
            " BYTE_ORDER_MSB_LAST ADDRESS_GRANULARITY_BYTE\n/end PROTOCOL_LAYER\n" +
            "/begin DAQ\n STATIC 1 1 0 OPTIMISATION_TYPE_DEFAULT ADDRESS_EXTENSION_FREE " +
            "IDENTIFICATION_FIELD_TYPE_ABSOLUTE GRANULARITY_ODT_ENTRY_SIZE_DAQ_BYTE 4 " +
            "NO_OVERLOAD_INDICATION\n/end DAQ\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var doc = Asap131Parser.ParseText(text).Value!;
        doc.Modules[0].IfDataXcp!.ProtocolLayer!.ByteOrder.Should().Be(XcpByteOrder.MsbLast);
        Asap2PackageApi.CollectCrossChecks(doc)
            .Should().NotContain(n => n.Kind == CrossCheckKind.ByteOrderConflict);
    }
}
