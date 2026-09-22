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
}
