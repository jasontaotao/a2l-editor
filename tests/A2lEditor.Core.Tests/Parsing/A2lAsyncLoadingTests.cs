using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

// ====================================================================
//  v0.21 C2-1: 异步加载/解析重载（大文件不冻 UI；解析在后台线程）
// ====================================================================

public class A2lAsyncLoadingTests
{
    private static string SamplePath() =>
        Path.Combine(AppContext.BaseDirectory, "samples", "BmsModel.a2l");

    [Fact]
    public async Task LoadFromFileAsync_MatchesSyncResult()
    {
        var sync = A2lDocument.LoadFromFile(SamplePath());
        var asyncDoc = await A2lDocument.LoadFromFileAsync(SamplePath());
        asyncDoc.ProjectName.Should().Be(sync.ProjectName);
        asyncDoc.SourceEncoding.Should().Be(sync.SourceEncoding);
        asyncDoc.TotalMeasurementCount.Should().Be(sync.TotalMeasurementCount);
        asyncDoc.TotalCharacteristicCount.Should().Be(sync.TotalCharacteristicCount);
    }

    [Fact]
    public async Task ParseTextAsync_CancelledToken_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Asap131Parser.ParseTextAsync("/begin PROJECT P \"c\"\n/end PROJECT\n", cts.Token));
    }

    [Fact]
    public async Task ReadTextAsync_CancelledToken_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => A2lTextFileReader.ReadTextAsync(SamplePath(), cts.Token));
    }

    [Fact]
    public async Task ReadTextAsync_MatchesSyncResult()
    {
        var sync = A2lTextFileReader.ReadText(SamplePath());
        var async_ = await A2lTextFileReader.ReadTextAsync(SamplePath());
        async_.Text.Should().Be(sync.Text);
        async_.EncodingWebName.Should().Be(sync.EncodingWebName);
    }
}
