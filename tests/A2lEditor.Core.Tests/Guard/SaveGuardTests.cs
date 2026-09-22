using System.Linq;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Guard;

/// <summary>
/// S1-T12 Step 4: 存盘前拦截（spec §9 唯一"往严重性上升级"的点）。
/// 两路都必须有：正常文档必须 true（防误报——误报等于用户存不了盘）；
/// 故意漏写的 emitter 必须 false 且差异行里点名。
/// </summary>
public class SaveGuardTests
{
    /// <summary>模拟"emit 忘了写 FORMAT"的缺陷实现。</summary>
    private sealed class DropsFormatEmitter : IA2lEmitter
    {
        public string EmitToString(A2lDocument d) =>
            new A2lDocumentWriter().EmitToString(d).Replace(" FORMAT \"%3.0\"", "");
    }

    [Fact]
    public void CleanDocument_Saves_IsAllowed()
    {
        var doc = SampleFiles.LoadReal();   // 未编辑 ⇒ SourceText 短路，仍应放行
        SaveGuard.Verify(doc, out var diff).Should().BeTrue(string.Join("\n", diff));
    }

    [Fact]
    public void EmitterThatDropsFormat_IsBlockedAndNamesIt()
    {
        var doc = SampleFiles.LoadReal();
        SaveGuard.Verify(doc, new DropsFormatEmitter(), out var diff).Should().BeFalse();
        diff.Should().Contain(d => d.Contains("FORMAT"));
    }

    [Fact]
    public void LegitimatelyEditedDocument_Saves_IsAllowed()
    {
        // 主编辑路径（WithEditedAddress 自动清 SourceText）绝不能被守卫误伤。
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var editedMeas = module.Measurements[0].WithEditedAddress(0xDEAD);
        var newModule = module with
        {
            Measurements = new[] { editedMeas }.Concat(module.Measurements.Skip(1)).ToList(),
        };
        var edited = doc with
        {
            Modules = new[] { newModule }.Concat(doc.Modules.Skip(1)).ToList(),
            HasSemanticEdits = true,
        };
        SaveGuard.Verify(edited, out var diff).Should().BeTrue(string.Join("\n", diff));
    }

    [Fact]
    public void StaleSourceText_WithMutatedFields_IsBlockedAndNamed()
    {
        // T11 ledger：字段被改但 SourceText 未清（编辑入口纪律违反）⇒
        // 语义 emit 会原样输出 SourceText，编辑静默丢失——必须在存盘前拦下。
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var stale = module.Measurements[0] with { LowerLimit = "999" };
        var newModule = module with
        {
            Measurements = new[] { stale }.Concat(module.Measurements.Skip(1)).ToList(),
        };
        var edited = doc with
        {
            Modules = new[] { newModule }.Concat(doc.Modules.Skip(1)).ToList(),
            HasSemanticEdits = true,
        };
        SaveGuard.Verify(edited, out var diff).Should().BeFalse();
        diff.Should().Contain(d => d.Contains("STALE SourceText") && d.Contains("LOWER_LIMIT"));
    }
}