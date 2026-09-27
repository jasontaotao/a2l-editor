using System.Diagnostics;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Corpus;

/// <summary>
/// P2（评审 §4-9）：计时上界——今天没有任何断言守住"大文件不塌"。
/// 真机实测基线：1.5 MB 解析+校验 0.244 s、两份 0.68 MB diff 0.200 s（2026-09-27 评审）。
/// 上界按实测的 20 倍给，防"退化成 O(n²)"而不是比拼机器。
/// 标记 Category=Slow：CI 资源紧张时可 -Trait "Category!=Slow" 跳过。
/// </summary>
[Trait("Category", "Slow")]
public class TimingBoundTests
{
    private const int ParseBoundMs = 5_000;
    private const int DiffBoundMs = 10_000;
    private const int GuardBoundMs = 5_000;

    [Fact]
    public void RealSample_Parse_StaysUnderBound()
    {
        var sw = Stopwatch.StartNew();
        var doc = A2lDocument.LoadFromFile("samples/App_merge_INCA.a2l");
        sw.Stop();

        doc.TotalMeasurementCount.Should().Be(965, "真机普查口径，顺手钉住");
        sw.ElapsedMilliseconds.Should().BeLessThan(ParseBoundMs,
            $"1.5 MB 解析实测 244 ms，上界 {ParseBoundMs} ms——超界即结构退化");
    }

    [Fact]
    public void RealSample_Diff_StaysUnderBound()
    {
        var doc1 = A2lDocument.LoadFromFile("samples/App_merge_INCA.a2l");
        var doc2 = A2lDocument.LoadFromFile("samples/ConversionBaseline.a2l");

        var sw = Stopwatch.StartNew();
        var report = new A2lDiffService().DiffDocuments(doc1, doc2);
        sw.Stop();

        report.HasChanges.Should().BeTrue();
        sw.ElapsedMilliseconds.Should().BeLessThan(DiffBoundMs,
            $"大文件 diff 实测约 200 ms，上界 {DiffBoundMs} ms");
    }

    [Fact]
    public void RealSample_SaveGuardVerify_StaysUnderBound()
    {
        var doc = A2lDocument.LoadFromFile("samples/App_merge_INCA.a2l");

        var sw = Stopwatch.StartNew();
        var ok = SaveGuard.Verify(doc, out var diffs);
        sw.Stop();

        ok.Should().BeTrue();
        sw.ElapsedMilliseconds.Should().BeLessThan(GuardBoundMs,
            $"SaveGuard（emit+重解析+指纹）随语义 emit 变重，上界 {GuardBoundMs} ms");
    }
}
