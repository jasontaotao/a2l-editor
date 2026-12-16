using A2lEditor.Core;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Validation;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

// 真实 IAR ELF 冒烟（17.7 MB 样本不入 git）：A2L_ELF_SAMPLE 未设置或文件不存在时静默跳过。
public class RealElfSmokeTests
{
    [Fact]
    public void RealIarElf_FullMode_GeneratesValidA2lWithCalibratedTypes()
    {
        var path = GetSamplePath();
        if (path is null)
            return;

        var doc = Asap2PackageApi.GenerateA2lFromElf(path);
        var module = doc.Modules[0];

        new A2lValidator().Validate(doc)
            .Should().NotContain(e => e.Severity == ErrorSeverity.Error);

        (module.Measurements.Count + module.Characteristics.Count).Should().BeGreaterThan(100);
        module.Measurements.Should().NotBeEmpty();
        module.Characteristics.Should().NotBeEmpty();

        // 类型分布不能全部退化：FLOAT32_IEEE/BOOLEAN 只能来自真实 base_type 名解析，
        // 按 byte_size 退化只会产出 UBYTE/UWORD/ULONG/SLONG。
        // CHARACTERISTIC 用 RecordLayout "Scalar_<DataType>" 承载类型。
        var characteristicLayouts = module.Characteristics.Select(c => c.RecordLayout).ToList();
        characteristicLayouts.Should().Contain("Scalar_FLOAT32_IEEE");
        characteristicLayouts.Should().Contain("Scalar_BOOLEAN");
        characteristicLayouts.Should().Contain("Scalar_ULONG");
        characteristicLayouts.Should().Contain("Scalar_UBYTE");

        // 数组对象 → MEASUREMENT + MATRIX_DIM，且元素类型同样经过 DWARF 解析而非全退化。
        var arrays = module.Measurements
            .Where(m => m.BodyTail is not null && m.BodyTail.Contains("MATRIX_DIM "))
            .ToList();
        arrays.Should().NotBeEmpty();
        arrays.Select(m => m.DataType).Should().Contain(A2lDataType.FLOAT32_IEEE);

        // CM_DEFAULT 修复后，全量产物语义 emit 再解析必须 0 Error。
        var text = new A2lDocumentWriter().EmitToString(doc);
        var reparsed = Asap131Parser.ParseText(text);
        reparsed.Value.Should().NotBeNull();
        reparsed.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Error);
        new A2lValidator().Validate(reparsed.Value!)
            .Should().NotContain(e => e.Severity == ErrorSeverity.Error);
    }

    [Fact]
    public void RealIarElf_SymtabOnly_GeneratesMeasurementsOnlyValidA2l()
    {
        var path = GetSamplePath();
        if (path is null)
            return;

        var doc = Asap2PackageApi.GenerateA2lFromElf(path, symtabOnly: true);
        var module = doc.Modules[0];

        new A2lValidator().Validate(doc)
            .Should().NotContain(e => e.Severity == ErrorSeverity.Error);

        module.Measurements.Count.Should().BeGreaterThan(100);
        module.Characteristics.Should().BeEmpty();
        module.Measurements.Should().OnlyContain(m => m.BodyTail == null);

        var text = new A2lDocumentWriter().EmitToString(doc);
        var reparsed = Asap131Parser.ParseText(text);
        reparsed.Value.Should().NotBeNull();
        reparsed.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Error);
        new A2lValidator().Validate(reparsed.Value!)
            .Should().NotContain(e => e.Severity == ErrorSeverity.Error);
    }

    private static string? GetSamplePath()
    {
        var path = Environment.GetEnvironmentVariable("A2L_ELF_SAMPLE");
        return string.IsNullOrEmpty(path) || !File.Exists(path) ? null : path;
    }
}
