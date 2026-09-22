using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Layout;

/// <summary>
/// S1-T21 Step 1: datatype → 字节数全表（spec §5.2；A2L 标准宽度）。
/// </summary>
public class ByteLayoutTests
{
    [Theory]
    [InlineData(A2lDataType.UBYTE, 1)]
    [InlineData(A2lDataType.SBYTE, 1)]
    [InlineData(A2lDataType.UWORD, 2)]
    [InlineData(A2lDataType.SWORD, 2)]
    [InlineData(A2lDataType.ULONG, 4)]
    [InlineData(A2lDataType.SLONG, 4)]
    [InlineData(A2lDataType.FLOAT32_IEEE, 4)]
    [InlineData(A2lDataType.FLOAT64_IEEE, 8)]
    public void DataType_Byte_Length(A2lDataType t, int expected) =>
        ByteLayout.SizeOf(t).Should().Be(expected);

    [Fact]
    public void Unknown_DataType_Value_Fails_Loud_Not_Zero()
    {
        // 枚举扩展了新值而忘了补表 ⇒ 必须炸，不能静默按 0/1 字节算长度（§4.8）。
        var act = () => ByteLayout.SizeOf((A2lDataType)999);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Encode_Rounds_Half_Away_From_Zero()
    {
        // T21 修复轮 F2：舍入口径钉死——0.5 一律 AwayFromZero（ToEven 会给 254）。
        var buffer = new byte[1];
        ByteLayout.WriteRaw(254.5, A2lDataType.UBYTE, bigEndian: false, buffer);
        buffer[0].Should().Be(255);
    }

    [Theory]
    [InlineData(255.6)]   // 越上界
    [InlineData(-1.0)]    // 越下界
    [InlineData(double.NaN)]
    public void Encode_Out_Of_Range_Throws_Never_Clamps(double value)
    {
        // T21 修复轮 F2：§4.8"绝不静默 clamp"——越界抛 DecodeException(ConversionUnsupported)，
        // 改成 clamp/截断立刻红。
        var buffer = new byte[1];
        var act = () => ByteLayout.WriteRaw(value, A2lDataType.UBYTE, bigEndian: false, buffer);
        act.Should().Throw<DecodeException>().Which.Cause.Should().Be(MissingCause.ConversionUnsupported);
    }
}

