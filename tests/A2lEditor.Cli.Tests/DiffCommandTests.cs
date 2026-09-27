using System.CommandLine;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Cli.Tests;

[Collection("ConsoleSerial")]
public class DiffCommandTests
{
    [Fact]
    public async Task DiffCommand_IdenticalFiles_ExitsZero()
    {
        var exitCode = await InvokeDiff(MinimalPath, MinimalPath);
        exitCode.Should().Be(0, "identical files should exit 0");
    }

    [Fact]
    public async Task DiffCommand_DifferentFiles_ExitsOne()
    {
        var exitCode = await InvokeDiff(MinimalPath, ModifiedPath);
        exitCode.Should().Be(1, "different files should exit 1");
    }

    [Fact]
    public async Task DiffCommand_FileNotFound_ExitsTwo()
    {
        var exitCode = await InvokeDiff(MinimalPath, "samples/nonexistent.a2l");
        exitCode.Should().Be(2, "missing file should exit 2");
    }

    // v0.21 C2: 解析失败是操作性错误 → 2（此前与"有差异"共用 1，语义歧义）。
    [Fact]
    public async Task DiffCommand_ParseFailure_ExitsTwo()
    {
        var garbage = TempPaths.NewPath(".a2l");
        const string garbageText = "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n/begin MEASUREMENT X\n";
        await File.WriteAllTextAsync(garbage, garbageText);
        try
        {
            var exitCode = await InvokeDiff(garbage, MinimalPath);
            exitCode.Should().Be(2, "parse failure is an operational error, not a finding");
        }
        finally { File.Delete(garbage); }
    }

    [Fact]
    public async Task DiffCommand_OutputContainsBlockName()
    {
        var stdout = new StringWriter();
        var originalOut = Console.Out;
        Console.SetOut(stdout);
        try
        {
            var exitCode = await InvokeDiff(MinimalPath, ModifiedPath);
            exitCode.Should().Be(1);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
        var output = stdout.ToString();
        output.Should().Contain("V", "output should contain changed block name");
    }

    // 2026-09-27 评审 P1-4：--json 机器可读输出——报告从"一坨文本"变成可核对清单。
    [Fact]
    public async Task DiffCommand_JsonOption_EmitsJsonReport()
    {
        var stdout = new StringWriter();
        var originalOut = Console.Out;
        Console.SetOut(stdout);
        try
        {
            var exitCode = await InvokeDiff(MinimalPath, ModifiedPath, "--json");
            exitCode.Should().Be(1, "JSON 模式退出码口径不变：有差异=1");
        }
        finally
        {
            Console.SetOut(originalOut);
        }
        var output = stdout.ToString();
        output.Should().Contain("ModuleDiffs", "JSON 报告应含模块级差异列表");
        output.Should().Contain("Modified");
    }

    private static async Task<int> InvokeDiff(string file1, string file2, params string[] extraArgs)
    {
        var root = new RootCommand
        {
            A2lEditor.Cli.Commands.Diff.DiffRootCommand.Create()
        };
        return await root.InvokeAsync(new[] { "diff", "compare", file1, file2 }
            .Concat(extraArgs).ToArray());
    }

    private static readonly string MinimalPath =
        Path.Combine("samples", "minimal-diff.a2l");

    private static readonly string ModifiedPath =
        Path.Combine("samples", "minimal-diff-modified.a2l");
}
