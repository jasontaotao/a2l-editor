using System.CommandLine;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Cli.Tests;

[Collection("ConsoleSerial")]
public class FindCommandTests
{
    [Fact]
    public async Task Find_ByAddress_Hit_ExitsZero_PrintsObject()
    {
        // 真机样本实测：0x1FFE7608 = MEASUREMENT B2V_ST1_ChgMode（段起址）。
        var (exitCode, stdout) = await InvokeFind("samples/App_merge_INCA.a2l", "--address", "0x1FFE7608");
        exitCode.Should().Be(0);
        stdout.Should().Contain("MEASUREMENT").And.Contain("B2V_ST1_ChgMode");
    }

    [Fact]
    public async Task Find_NoMatch_ExitsOne()
    {
        var (exitCode, _) = await InvokeFind("samples/App_merge_INCA.a2l", "--address", "0xDEAD0000");
        exitCode.Should().Be(1, "no matches is a finding, not an error (v0.21 C2 口径)");
    }

    [Fact]
    public async Task Find_NoSelector_ExitsTwo()
    {
        var (exitCode, _) = await InvokeFind("samples/App_merge_INCA.a2l");
        exitCode.Should().Be(2);
    }

    [Fact]
    public async Task Find_TwoSelectors_ExitsTwo()
    {
        var (exitCode, _) = await InvokeFind("samples/App_merge_INCA.a2l", "--address", "0x1000", "--unit", "V");
        exitCode.Should().Be(2);
    }

    [Fact]
    public async Task Find_FileNotFound_ExitsTwo()
    {
        var (exitCode, _) = await InvokeFind("samples/does_not_exist.a2l", "--unit", "V");
        exitCode.Should().Be(2);
    }

    [Fact]
    public async Task Find_ParseFailure_ExitsTwo()
    {
        var garbage = TempPaths.NewPath(".a2l");
        await File.WriteAllTextAsync(garbage, "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n/begin MEASUREMENT X\n");
        try
        {
            var (exitCode, _) = await InvokeFind(garbage, "--unit", "V");
            exitCode.Should().Be(2);
        }
        finally { File.Delete(garbage); }
    }

    [Theory]
    [InlineData("0x1FFE7608", 0x1FFE7608UL)]
    [InlineData("3735879680", 0xDEAD0000UL)] // 纯十进制 = 0xDEAD0000
    [InlineData("dead0000", 0xDEAD0000UL)]   // 字母十六进制（无 0x 前缀，同解析器 ECU_ADDRESS 口径）
    public void ParseAddress_AcceptsParserRadixes(string text, ulong expected) =>
        Commands.Find.FindCommand.ParseAddress(text).Should().Be(expected);

    [Fact]
    public void ParseAddress_RejectsGarbage() =>
        Assert.Throws<FormatException>(() => Commands.Find.FindCommand.ParseAddress("0xZZ"));

    // ------------------------------------------------------------------

    private static async Task<(int ExitCode, string Stdout)> InvokeFind(params string[] args)
    {
        // 与 MapCommandsTests 同口径：args 必须带子命令名。
        var full = new[] { "find" }.Concat(args).ToArray();
        var root = new RootCommand { Commands.Find.FindCommand.Create() };
        var stdout = new StringWriter();
        var originalOut = Console.Out;
        Console.SetOut(stdout);
        try
        {
            var exitCode = await root.InvokeAsync(full);
            return (exitCode, stdout.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}
