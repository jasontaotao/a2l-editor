using System;
using System.Linq;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.RoundTrip;

/// <summary>
/// 2026-09-27 评审三轮 ③回归：未建模的数据类型名（真机的 A_UINT / BYTE / S_LONG）
/// 不得在写回时被改写成 UBYTE。旧实现只在解析时 warn 一句"原文会保真"，而
/// MEASUREMENT 一旦被编辑（MAP 回填走行级补丁重建整块），落盘就是 UBYTE——
/// 警告与行为相反。
/// </summary>
public class RawDataTypeTests
{
    private const string Doc = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE M "m"
          /begin MEASUREMENT V "v" A_UINT CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000
          /end MEASUREMENT
          /begin MEASUREMENT W "w" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x2000
          /end MEASUREMENT
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private static A2lDocument Parsed() =>
        Asap131Parser.ParseText(Doc).Value ?? throw new InvalidOperationException("fixture must parse");

    /// <summary>把第一个 MEASUREMENT 按显式编辑入口改地址：SourceText 被清掉，
    /// 语义 emit 从此要重建整块——MAP 回填就是这个形态。</summary>
    private static A2lDocument Edited()
    {
        var doc = Parsed();
        var module = doc.Modules[0];
        return doc with
        {
            Modules = new[] { module with
            {
                Measurements = new[]
                {
                    module.Measurements[0].WithEditedAddress(0x1100),
                    module.Measurements[1],
                },
            } },
            HasSemanticEdits = true,
        };
    }

    [Fact]
    public void Parse_UnknownDataType_KeepsTokenAndWarns()
    {
        var result = Asap131Parser.ParseText(Doc);
        var measurement = result.Value!.Modules[0].Measurements[0];

        measurement.RawDataType.Should().Be("A_UINT");
        // 模型枚举仍给最接近的可解码类型，解码链不炸
        measurement.DataType.Should().Be(A2lDataType.UBYTE);
        result.Errors.Should().Contain(e =>
            e.Message.Contains("A_UINT") && e.Message.Contains("verbatim"),
            "警告要说清原文会被原样写回，不要留一句做不到的承诺");
    }

    [Fact]
    public void Parse_KnownDataType_LeavesRawSlotEmpty() =>
        Parsed().Modules[0].Measurements[1].RawDataType.Should().BeNull(
            "已知类型不另立第二事实源");

    [Fact]
    public void EditedMeasurement_EmitsOriginalToken()
    {
        var text = new A2lDocumentWriter().EmitToString(Edited());

        // 只看被编辑的 V 块（W 是 UBYTE，逐字回显，别拿它当反例）。
        var vBlock = text[..text.IndexOf("/end MEASUREMENT", StringComparison.Ordinal)];
        vBlock.Should().Contain("A_UINT", "类型名不许被改写");
        vBlock.Should().NotContain("UBYTE", "被编辑的块没理由换成 UBYTE");
    }

    [Fact]
    public void EditedMeasurement_PassesSaveGuard()
    {
        var ok = SaveGuard.Verify(Edited(), out var diff);

        ok.Should().BeTrue(string.Join(" / ", diff));
    }

    [Fact]
    public void EmitterThatDropsRawDataType_IsRefused()
    {
        // 守卫逐字段只查"被编辑过、要走语义 emit 重建"的块（未编辑块整块原文回显），
        // 所以先编辑再喂给丢字段的发射器。
        var refused = SaveGuard.Verify(Edited(), new DropsRawTypeEmitter(), out var diffLines);

        refused.Should().BeFalse("丢类型原文的发射器必须被拦");
        diffLines.Should().Contain(l => l.Contains("A_UINT"),
            "差异行要能把人带到那个类型名上（指纹行含未建模原文）");

        var act = () => new A2lDocumentWriter().EmitGuarded(Edited(), new DropsRawTypeEmitter());
        act.Should().Throw<SaveGuardRefusedException>();
    }

    /// <summary>故意在语义 emit 时丢掉未建模类型原文的发射器。</summary>
    private sealed class DropsRawTypeEmitter : IA2lEmitter
    {
        public string EmitToString(A2lDocument d) =>
            new A2lDocumentWriter().EmitToString(d).Replace("A_UINT", "UBYTE");
    }
}
