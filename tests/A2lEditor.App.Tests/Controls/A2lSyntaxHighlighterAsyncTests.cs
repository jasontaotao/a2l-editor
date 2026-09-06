using System.Linq;
using A2lEditor.App.Highlighting;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests.Controls;

// ====================================================================
//  v0.21 C2-4: 高亮分类在后台线程执行（不冻 UI），generation 守卫保证
//  只有最新一代的分类结果落地（快速输入时丢弃过期请求）。
// ====================================================================

public class A2lSyntaxHighlighterAsyncTests
{
    [Fact]
    public async Task Refresh_TwoRapidCalls_OnlyLatestGenerationLands()
    {
        var hl = new A2lSyntaxHighlighter();
        hl.Refresh("/begin PROJECT");
        hl.Refresh("/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n/end MODULE\n/end PROJECT\n");

        await hl.LatestRefreshForTests;

        hl.SpansForTests.Should().NotBeEmpty();
        // 最新一代 span 的最大 offset 覆盖长文本（不是第一代短文本）
        hl.SpansForTests.Max(s => s.StartOffset + s.Length)
          .Should().BeGreaterThanOrEqualTo("/begin PROJECT P".Length);
    }

    [Fact]
    public async Task Refresh_LatestGeneration_ClampsToItsOwnText()
    {
        var hl = new A2lSyntaxHighlighter();
        hl.Refresh(new string('x', 10_000));                    // 第一代：大文本
        hl.Refresh("/begin PROJECT\n/end PROJECT\n");           // 第二代：小文本胜出

        await hl.LatestRefreshForTests;

        hl.SpansForTests.Max(s => s.StartOffset + s.Length)
          .Should().BeLessThanOrEqualTo("/begin PROJECT\n/end PROJECT\n".Length);
    }
}
