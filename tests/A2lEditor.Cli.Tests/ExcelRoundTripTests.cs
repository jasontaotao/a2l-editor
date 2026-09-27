using System.CommandLine;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Cli.Tests;

/// <summary>
/// 2026-09-27 评审实验 2 钉约：Excel 导出→回读在自家真机样本上必须完成。
/// 此前导出端写出的 Scalar_BOOLEAN → 导入端 8 项白名单不认
/// （"Unknown data type 'BOOLEAN' at Excel row 1014"，exit 2 无产物）。
/// P1-1 收窄版：白名单从 A2lDataType 枚举生成，两侧永远同源。
/// </summary>
[Collection("ConsoleSerial")]
public class ExcelRoundTripTests : IDisposable
{
    private readonly string _dir;

    public ExcelRoundTripTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "a2l-cli-xlsx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task SkeletonRoundTrip_OnRealMachineFile_Completes()
    {
        var xlsx = Path.Combine(_dir, "rt.xlsx");
        var back = Path.Combine(_dir, "rt.a2l");

        var exportExit = await InvokeSkeleton(new[]
        {
            "skeleton", "export", Path.Combine("samples", "App_merge_INCA.a2l"), "--output", xlsx,
        });
        exportExit.Should().Be(0);

        var generateExit = await InvokeSkeleton(new[]
        {
            "skeleton", "generate", xlsx, "--output", back,
        });
        generateExit.Should().Be(0, "导出端写出的类型名导入端必须认（评审实验 2）");
        File.Exists(back).Should().BeTrue();
    }

    private static async Task<int> InvokeSkeleton(string[] args)
    {
        var root = new RootCommand
        {
            A2lEditor.Cli.Commands.Skeleton.SkeletonRootCommand.Create(),
        };
        return await root.InvokeAsync(args);
    }
}
