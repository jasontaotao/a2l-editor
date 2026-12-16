using A2lEditor.App.ObjectDetails;
using A2lEditor.Core.Model;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests.ObjectDetails;

/// <summary>
/// 2026-09-27 评审 P1-2：详情面板的数据映射（纯函数，不触 WPF）。
/// raw↔physical 计算走 Core 的 CompuFormula（RAT_FUNC / IDENTICAL）。
/// </summary>
public class ObjectDetailsBuilderTests
{
    private static readonly A2lCompuMethod Cm2x =
        new("CM_2X", "double", "RAT_FUNC", "%.2", "V",
            new RatFuncConversion(0, 2, 0, 0, 0, 1), new LineRange(0, 0));

    private static readonly A2lModule Module = new(
        "M", "module comment",
        new[]
        {
            new A2lMeasurement("Vbat", "battery", A2lDataType.UBYTE, "CM_2X",
                "1", "1", "0", "100", 0x1000, new LineRange(0, 0), Format: "%4.0"),
        },
        new[]
        {
            new A2lCharacteristic("Cur", "curve", "CURVE", "RL", 0x2000,
                "0", "100", null, "CM_2X", new LineRange(0, 0)),
        },
        Array.Empty<A2lAxisPts>(),
        new[] { Cm2x },
        Array.Empty<A2lRecordLayout>(),
        Array.Empty<A2lGroup>(),
        null,
        Array.Empty<A2lAxisDescr>(),
        Array.Empty<A2lUserRights>(),
        Array.Empty<A2lVersionInfo>(),
        Array.Empty<A2lAxisPtsX>(),
        new LineRange(0, 0));

    [Fact]
    public void BuildMeasurement_ShowsTypeAddressConversionUnit()
    {
        var rows = ObjectDetailsBuilder.Build(Module, Module.Measurements[0]);

        rows.Should().Contain(r => r.Label == "数据类型" && r.Value == "UBYTE");
        rows.Should().Contain(r => r.Label == "ECU_ADDRESS" && r.Value == "0x1000");
        rows.Should().Contain(r => r.Label == "换算" &&
                                   r.Value == "RAT_FUNC COEFFS 0 2 0 0 0 1");
        rows.Should().Contain(r => r.Label == "单位" && r.Value == "V");
        rows.Should().Contain(r => r.Label == "格式" && r.Value == "%4.0");
    }

    [Fact]
    public void BuildCharacteristic_ShowsTypeAndConversionDetail()
    {
        var rows = ObjectDetailsBuilder.Build(Module, Module.Characteristics[0]);

        rows.Should().Contain(r => r.Label == "块" && r.Value == "CHARACTERISTIC");
        rows.Should().Contain(r => r.Label == "类型" && r.Value == "CURVE");
        rows.Should().Contain(r => r.Label == "换算详情" &&
                                   r.Value == "RAT_FUNC COEFFS 0 2 0 0 0 1");
    }

    [Fact]
    public void RawToPhysical_UsesRatFuncCoeffs()
    {
        // phys = (0·x² + 2·x + 0) / (0·x² + 0·x + 1) = 2x
        ObjectDetailsBuilder.TryComputePhysical(Cm2x, 3, out var phys).Should().BeTrue();
        phys.Should().Be(6);

        ObjectDetailsBuilder.TryComputeRaw(Cm2x, 6, out var raw).Should().BeTrue();
        raw.Should().Be(3);
    }

    [Fact]
    public void IdenticalConversion_ComputesIdentity()
    {
        var cm = new A2lCompuMethod("CM_ID", "id", "IDENTICAL", "%.0", "",
            new IdenticalConversion(), new LineRange(0, 0));

        ObjectDetailsBuilder.TryComputePhysical(cm, 7, out var phys).Should().BeTrue();
        phys.Should().Be(7);
        ObjectDetailsBuilder.TryComputeRaw(cm, 7, out var raw).Should().BeTrue();
        raw.Should().Be(7);
        ObjectDetailsBuilder.DescribeConversion(cm).Should().Contain("IDENTICAL");
    }

    [Fact]
    public void DegenerateRatFunc_IsFlagged_AndNotComputed()
    {
        var cm = new A2lCompuMethod("CM_BAD", "bad", "RAT_FUNC", "%.2", "",
            new RatFuncConversion(0, 0, 0, 0, 0, 0), new LineRange(0, 0));

        ObjectDetailsBuilder.DescribeConversion(cm).Should().Contain("[退化换算!]");
        ObjectDetailsBuilder.TryComputePhysical(cm, 1, out _).Should().BeFalse(
            "退化换算不许伪造数值（spec §4.8）");
    }

    [Fact]
    public void TabVerbConversion_IsNotComputable()
    {
        var cm = new A2lCompuMethod("CM_TAB", "tab", "TAB_VERB", "%.2", "",
            new TabVerbConversion(false, Array.Empty<CompuAxisPoint>(), true), new LineRange(0, 0));

        ObjectDetailsBuilder.TryComputePhysical(cm, 1, out _).Should().BeFalse();
        ObjectDetailsBuilder.DescribeConversion(cm).Should().Contain("TAB_VERB");
    }

    [Fact]
    public void CoeffsLinearConversion_ComputesBothDirections_AndDescribes()
    {
        // ELF 生成的 CM_DEFAULT 用 COEFFS_LINEAR 1 0（恒等换算）：详情面板必须认它。
        var cm = new A2lCompuMethod("CM_DEFAULT", "", "LINEAR", "%.2", "",
            new CoeffsLinearConversion(1.0, 0.0), new LineRange(0, 0));

        ObjectDetailsBuilder.TryComputePhysical(cm, 5, out var phys).Should().BeTrue();
        phys.Should().Be(5);
        ObjectDetailsBuilder.TryComputeRaw(cm, 5, out var raw).Should().BeTrue();
        raw.Should().Be(5);
        ObjectDetailsBuilder.DescribeConversion(cm).Should().Contain("COEFFS_LINEAR 1 0");

        // 非恒等系数：phys = 2·raw + 3
        var cm2 = new A2lCompuMethod("CM_2X3", "", "LINEAR", "%.2", "",
            new CoeffsLinearConversion(2.0, 3.0), new LineRange(0, 0));
        ObjectDetailsBuilder.TryComputePhysical(cm2, 4, out var phys2).Should().BeTrue();
        phys2.Should().Be(11);
        ObjectDetailsBuilder.TryComputeRaw(cm2, 11, out var raw2).Should().BeTrue();
        raw2.Should().Be(4);
    }

    [Fact]
    public void CoeffsLinearConversion_ZeroSlope_IsNotInvertible()
    {
        var cm = new A2lCompuMethod("CM_CONST", "", "LINEAR", "%.2", "",
            new CoeffsLinearConversion(0.0, 5.0), new LineRange(0, 0));

        ObjectDetailsBuilder.TryComputePhysical(cm, 4, out var phys).Should().BeTrue();
        phys.Should().Be(5);
        ObjectDetailsBuilder.TryComputeRaw(cm, 5, out _).Should().BeFalse();
    }
}
