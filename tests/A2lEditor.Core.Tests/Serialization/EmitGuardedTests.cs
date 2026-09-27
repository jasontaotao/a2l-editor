using System;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Serialization;

/// <summary>
/// 2026-09-27 评审三轮 ④回归：出文本点的自检。
/// WriteToFile 那道守卫只看得住"带 HasSemanticEdits 的文档进 WriteToFile"这条路；
/// GUI 的 Format 与 Apply MAP 全量回退是把 emit 结果灌回编辑缓冲区、之后按逐字回显
/// 落盘——落盘守卫构造上不会响。EmitGuarded 就是补在这一刻的闸。
/// </summary>
public class EmitGuardedTests
{
    private const string Doc = """
        ASAP2_VERSION  1 31
        /begin PROJECT P "p"
         /begin HEADER "h"
         /end HEADER
         /begin MODULE M "m"
          /begin MEASUREMENT V "v" UBYTE CM 0.1 1.0 0 100 ECU_ADDRESS 0x1000 FORMAT "%3.0"
          /end MEASUREMENT
          /begin COMPU_METHOD CM "c" IDENTICAL "%6.0" ""
          /end COMPU_METHOD
         /end MODULE
        /end PROJECT
        """;

    private static A2lDocument Semantic() =>
        (Asap131Parser.ParseText(Doc).Value ?? throw new InvalidOperationException("fixture must parse"))
        with { HasSemanticEdits = true };

    [Fact]
    public void EmitGuarded_GoodEmitter_ReturnsSameTextAsPlainEmit()
    {
        var writer = new A2lDocumentWriter();

        writer.EmitGuarded(Semantic())
            .Should().Be(writer.EmitToString(Semantic()));
    }

    [Fact]
    public void EmitGuarded_LossyEmitter_RefusesBeforeHandingTextOver()
    {
        var act = () => new A2lDocumentWriter().EmitGuarded(Semantic(), new DropsFormatEmitter());

        var ex = act.Should().Throw<SaveGuardRefusedException>().Which;
        ex.DiffLines.Should().NotBeEmpty("拒绝时要把差异行摊出来，否则用户无从下手");
    }

    /// <summary>故意丢 FORMAT 的发射器（与 SaveGuard 用过的同款）。</summary>
    private sealed class DropsFormatEmitter : IA2lEmitter
    {
        public string EmitToString(A2lDocument d) =>
            new A2lDocumentWriter().EmitToString(d).Replace(" FORMAT \"%3.0\"", "");
    }
}
