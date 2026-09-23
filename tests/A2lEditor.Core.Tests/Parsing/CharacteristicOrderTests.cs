using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// 真机书写序：Type ADDRESS RecordLayout [DisplayIdentifier] Lower Upper [MaxDiff] [Conversion]
/// 模型声明序：Type RecordLayout Address Lower Upper ...——两者不同，解析器负责翻译。
public class CharacteristicOrderTests
{
    private const string RealStyle =
        "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin CHARACTERISTIC B2V_ST1_ChgMode_P \"mode 0x1: DC charging\"\n" +
        "  VALUE 0x20019CB2 Scalar_UBYTE 0 255\n/end CHARACTERISTIC\n" +
        "/end MODULE\n/end PROJECT\n";

    [Fact]
    public void RealStyle_Type_Address_RecordLayout_Limits_AllLandInRightFields()
    {
        var ch = Asap131Parser.ParseText(RealStyle).Value!.Modules[0].Characteristics[0];
        ch.Name.Should().Be("B2V_ST1_ChgMode_P");
        ch.Type.Should().Be("VALUE");
        ch.EcuAddress.Should().Be(0x20019CB2);
        ch.EcuAddressText.Should().Be("0x20019CB2");
        ch.RecordLayout.Should().Be("Scalar_UBYTE");   // 当前实现会把地址当 RecordLayout
        ch.LowerLimit.Should().Be("0");
        ch.UpperLimit.Should().Be("255");
    }

    [Fact]
    public void RealSample_NoCharacteristicHasLostRecordLayout()
    {
        var doc = SampleFiles.LoadReal();
        var chars = doc.Modules.SelectMany(m => m.Characteristics).ToList();
        chars.Should().HaveCount(1377);
        chars.Count(c => string.IsNullOrWhiteSpace(c.RecordLayout)).Should().Be(0,
            "书写序错位时 RecordLayout 会拿到数值或空");
        chars.Count(c => c.EcuAddress == 0).Should().Be(5,
            "spec §4.6：只有那 5 个 0x0 对象没有地址");
    }
}
