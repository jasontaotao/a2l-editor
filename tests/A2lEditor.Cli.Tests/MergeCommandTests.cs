using System.CommandLine;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Cli.Tests;

[Collection("ConsoleSerial")]
public class MergeCommandTests
{
    [Fact]
    public async Task MergeApply_DryRun_ExitsZero()
    {
        var exitCode = await InvokeMerge("--dry-run");
        exitCode.Should().Be(0);
    }

    [Fact]
    public async Task MergeApply_FileNotFound_ExitsTwo()
    {
        var root = new RootCommand
        {
            A2lEditor.Cli.Commands.Merge.MergeRootCommand.Create()
        };
        var exitCode = await root.InvokeAsync(new[]
            { "merge", "apply", "samples/nonexistent.a2l", "samples/minimal-diff.a2l" });
        exitCode.Should().Be(2);
    }

    // v0.21 C2: 解析失败等异常是操作性错误 → 2（catch-all 原为 1）。
    [Fact]
    public async Task MergeApply_ParseFailure_ExitsTwo()
    {
        var garbage = Path.GetTempFileName() + ".a2l";
        const string garbageText = "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n/begin MEASUREMENT X\n";
        await File.WriteAllTextAsync(garbage, garbageText);
        try
        {
            var root = new RootCommand
            {
                A2lEditor.Cli.Commands.Merge.MergeRootCommand.Create()
            };
            var exitCode = await root.InvokeAsync(new[]
                { "merge", "apply", garbage, "samples/minimal-diff-modified.a2l" });
            exitCode.Should().Be(2, "parse failure is an operational error");
        }
        finally { File.Delete(garbage); }
    }

    [Fact]
    public async Task MergeApply_OutputExists_FileWritten()
    {
        var outPath = Path.GetTempFileName();
        try
        {
            var root = new RootCommand
            {
                A2lEditor.Cli.Commands.Merge.MergeRootCommand.Create()
            };
            var exitCode = await root.InvokeAsync(new[]
                { "merge", "apply", "samples/minimal-diff.a2l", "samples/minimal-diff-modified.a2l",
                  "--output", outPath });
            exitCode.Should().Be(0);
            File.Exists(outPath).Should().BeTrue();
            var content = File.ReadAllText(outPath);
            content.Should().Contain("ASAP2_VERSION");
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    // ====================================================================
    //  v0.21 C2-6: merge threeway（共同祖先三路合并，冲突 → 1，ours-wins 仍写出）
    // ====================================================================

    [Fact]
    public async Task MergeThreeWay_NoConflicts_ExitsZero_WritesOutput()
    {
        var ancestor = Path.Combine("samples", "minimal-diff.a2l");
        var ours = WriteTempSample("0x2000");    // ours 改 V 地址
        var theirs = ancestor;                    // theirs 未动
        var mergedPath = Path.ChangeExtension(ours, null) + "_merged.a2l";
        try
        {
            var exitCode = await InvokeThreeWay(ancestor, ours, theirs);
            exitCode.Should().Be(0);
            File.Exists(mergedPath).Should().BeTrue("default output is <ours>_merged.a2l");
            File.ReadAllText(mergedPath).Should().Contain("0x2000");
        }
        finally
        {
            File.Delete(ours);
            if (File.Exists(mergedPath)) File.Delete(mergedPath);
        }
    }

    [Fact]
    public async Task MergeThreeWay_WithConflicts_ExitsOne_ListsConflictsOnStderr()
    {
        var ancestor = Path.Combine("samples", "minimal-diff.a2l");
        var ours = WriteTempSample("0x2000");
        var theirs = WriteTempSample("0x4000");
        var mergedPath = Path.ChangeExtension(ours, null) + "_merged.a2l";
        var stderr = new StringWriter();
        var originalErr = Console.Error;
        Console.SetError(stderr);
        try
        {
            var exitCode = await InvokeThreeWay(ancestor, ours, theirs, "--output", mergedPath);
            exitCode.Should().Be(1, "conflicts are reportable findings");
            File.Exists(mergedPath).Should().BeTrue("ours-wins result is still written");
            File.ReadAllText(mergedPath).Should().Contain("0x2000", "ours wins");
            stderr.ToString().Should().Contain("MEASUREMENT").And.Contain("V");
        }
        finally
        {
            Console.SetError(originalErr);
            File.Delete(ours);
            File.Delete(theirs);
            if (File.Exists(mergedPath)) File.Delete(mergedPath);
        }
    }

    [Fact]
    public async Task MergeThreeWay_MissingFile_ExitsTwo()
    {
        var ancestor = Path.Combine("samples", "minimal-diff.a2l");
        var ours = WriteTempSample("0x2000");
        try
        {
            var exitCode = await InvokeThreeWay(ancestor, "samples/nonexistent.a2l", ancestor);
            exitCode.Should().Be(2);
        }
        finally { File.Delete(ours); }
    }

    private static async Task<int> InvokeThreeWay(params string[] args)
    {
        var root = new RootCommand
        {
            A2lEditor.Cli.Commands.Merge.MergeRootCommand.Create()
        };
        var all = new List<string> { "merge", "threeway" };
        all.AddRange(args);
        return await root.InvokeAsync(all.ToArray());
    }

    private static string WriteTempSample(string address)
    {
        var text = File.ReadAllText(Path.Combine("samples", "minimal-diff.a2l"))
            .Replace("ECU_ADDRESS 0x1000", $"ECU_ADDRESS {address}");
        var tmp = Path.GetTempFileName();
        File.Delete(tmp);   // 避免 GetTempFileName 的零字节 .tmp 残留
        var path = tmp + ".a2l";
        File.WriteAllText(path, text);
        return path;
    }

    private static async Task<int> InvokeMerge(params string[] extraArgs)
    {
        var root = new RootCommand
        {
            A2lEditor.Cli.Commands.Merge.MergeRootCommand.Create()
        };
        var args = new List<string> { "merge", "apply",
            "samples/minimal-diff.a2l", "samples/minimal-diff-modified.a2l" };
        args.AddRange(extraArgs);
        return await root.InvokeAsync(args.ToArray());
    }
}
