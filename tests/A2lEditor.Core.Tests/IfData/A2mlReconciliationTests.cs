using A2lEditor.Core.IfData;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

// S1-T19：A2ML 对账（spec §7.4）——XcpSchema 的位置前缀/字段名/枚举值必须与
// 真机样本自带的 /begin A2ML 一致。schema 错位是 §4.1 定义的头号风险面，这里用
// 文件内嵌的 A2ML 当外部权威：两套数据源独立维护，抄错/挪位当场炸测试。
public class A2mlReconciliationTests
{
    private static readonly A2mlScanner Scanner = A2mlScanner.FromSample(SampleFiles.RealPath);

    // ------------------------------------------------------------------
    // Step 2：扫描器自校（防它先坏掉导致对账空转）。struct 名以文件为准：
    //   Protocol_Layer  具名        A2ML 14 行
    //   Daq             具名        A2ML 103 行
    //   EVENT           内联块 tag   A2ML 213 行 (block "EVENT" struct {)——无具名 Event
    //   Pag             具名        A2ML 246 行
    //   Pgm             具名        A2ML 253 行
    //   SECTOR          内联块 tag   A2ML 262 行 (block "SECTOR" struct {)
    //   Segment         具名        A2ML 284 行
    // ------------------------------------------------------------------
    [Fact]
    public void Scanner_SelfCheck_HardCounts()
    {
        Scanner.PositionalOf("Protocol_Layer").Should().HaveCount(12);
        Scanner.PositionalOf("Daq").Should().HaveCount(10);
        Scanner.PositionalOf("EVENT").Should().HaveCount(8);      // A2ML 213 行内联块
        Scanner.PositionalOf("Pag").Should().HaveCount(1);
        Scanner.PositionalOf("Pgm").Should().HaveCount(3);
        Scanner.PositionalOf("SECTOR").Should().HaveCount(7);     // A2ML 262 行内联块
        Scanner.PositionalOf("Segment").Should().HaveCount(5);
        Scanner.EnumValueCount("OPTIONAL_CMD").Should().Be(52);   // A2ML 36-87
        SampleFiles.LoadReal().Modules.Single(m => m.IfDataXcp?.ProtocolLayer is not null)
            .IfDataXcp!.ProtocolLayer!.OptionalCommands.Should().HaveCount(15);   // 真机 760-774
    }

    // A2ML ulong 与 XcpFieldKind.Uint 的等价裁决：XcpFieldKind 故意没有 Ulong——
    // ulong 位置项（SECTOR_ADDRESS/LENGTH、ADDRESS_MAPPING 三项）在 schema 记 Uint
    //（无界）+ 模型侧 ulong（XcpSector.Address/Length 按 A2ML 注释用 ulong，
    // 解析走 ParseXcpUlong 越界整块降级）。对账按此等价映射，不是放宽。
    private static XcpFieldKind MapKind(string a2mlKind) => a2mlKind switch
    {
        "uint" => XcpFieldKind.Uint,
        "ushort" => XcpFieldKind.Ushort,
        "uchar" => XcpFieldKind.Uchar,
        "word" => XcpFieldKind.Word,
        "ulong" => XcpFieldKind.Uint,          // 等价裁决，见上注释
        var k when k.StartsWith("char[") => XcpFieldKind.String,
        "enum" => XcpFieldKind.Enum,
        _ => throw new InvalidOperationException($"A2mlScanner: unmapped A2ML kind '{a2mlKind}'"),
    };

    // ------------------------------------------------------------------
    // Step 3：10 个块逐块对账位置序/类型/字段名。名字只在 A2ML 注释抓得到时比
    //（A2ML 字段身份只写在注释里，很多注释没有冒号前缀）。
    // ------------------------------------------------------------------
    [Theory]
    [InlineData("PROTOCOL_LAYER", "Protocol_Layer")]     // 具名，A2ML 14 行
    [InlineData("DAQ", "Daq")]                           // 具名，A2ML 103 行
    [InlineData("EVENT", "EVENT")]                       // 内联块，A2ML 213 行
    [InlineData("PAG", "Pag")]                           // 具名，A2ML 246 行
    [InlineData("PGM", "Pgm")]                           // 具名，A2ML 253 行
    [InlineData("SECTOR", "SECTOR")]                     // 内联块，A2ML 262 行
    [InlineData("SEGMENT", "Segment")]                   // 具名，A2ML 284 行
    [InlineData("ADDRESS_MAPPING", "ADDRESS_MAPPING")]   // 内联块，A2ML 333 行
    [InlineData("DAQ_LIST", "DAQ_LIST")]                 // 内联块，A2ML 183 行
    [InlineData("XCP_ON_CAN", "CAN_Parameters")]         // 具名，A2ML 351 行
    public void Schema_Matches_A2ml_Positional_Prefix(string block, string a2mlStruct)
    {
        var expected = Scanner.PositionalOf(a2mlStruct);
        var actual = XcpSchema.PositionalOf(block);
        actual.Select(f => f.Kind).Should().Equal(expected.Select(f => MapKind(f.Kind)),
            $"{block} 的位置序/类型必须与 A2L 自带 A2ML 一致");
        foreach (var (index, name, spec) in expected.Select((f, i) => (i, f.Name, actual[i])))
            if (name is not null)
                spec.Name.Should().Be(name, $"{block} 第 {index + 1} 项名字错位");
    }

    // Step 4：枚举值也要对——BYTE_ORDER 码表是 OPTIONAL_CMD 那 52 条命令字节的
    // 同源（S2 主站编码直接用），错了总线上一帧都看不出来。

    // T19 F1（T23 承接）：OPTIONAL_CMD 52 条全量值序列对账——之前只有双侧条数 +
    // 15 条真机成员校验，码表内容本身没对过；S2 主站编码直接用这张表，抄错一条
    // 命令字节就发错帧，必须逐条 Equal（与 BYTE_ORDER 同模式）。
    [Fact]
    public void OptionalCmd_Enum_Values_Match_A2ml_FullSequence()
    {
        // OPTIONAL_CMD 在 A2ML 里是 ("OPTIONAL_CMD" enum {…})* 重复 tag，
        // 不是 Protocol_Layer 的具名位置项——走 EnumValuesOf 取全序列。
        var a2ml = Scanner.EnumValuesOf("OPTIONAL_CMD");
        a2ml.Should().HaveCount(52, "A2ML 36-87 行");
        XcpSchema.EnumOf("PROTOCOL_LAYER", "OPTIONAL_CMD")
            .Select(v => (v.Name, int.Parse(v.Value, System.Globalization.CultureInfo.InvariantCulture)))
            .Should().Equal(a2ml, "52 条命令码表必须逐条一致");
    }
    [Fact]
    public void ByteOrder_Enum_Values_Match_A2ml()
    {
        var a2ml = Scanner.PositionalOf("Protocol_Layer").Single(f => f.Name == "BYTE_ORDER");
        a2ml.EnumValues.Should().NotBeNull();
        XcpSchema.EnumOf("PROTOCOL_LAYER", "BYTE_ORDER")
            .Select(v => (v.Name, int.Parse(v.Value))).Should().Equal(a2ml.EnumValues!);
    }
}

