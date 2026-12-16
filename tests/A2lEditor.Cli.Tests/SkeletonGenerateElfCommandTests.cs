using System.CommandLine;
using System.Text.Json;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Validation;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Cli.Tests;

[Collection("ConsoleSerial")]
public class SkeletonGenerateElfCommandTests
{
    private const string FixtureElf = "samples/MiniMapFixture.elf";

    private static async Task<int> Invoke(params string[] args)
    {
        var root = new RootCommand
        {
            A2lEditor.Cli.Commands.Skeleton.SkeletonRootCommand.Create()
        };
        return await root.InvokeAsync(args);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> InvokeCaptured(
        params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            var rc = await Invoke(args);
            return (rc, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    [Fact]
    public async Task GenerateElf_SymtabOnly_MiniMapFixture_ExitsZeroAndWritesValidFile()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, stdout, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--output", output);
            rc.Should().Be(0);
            File.Exists(output).Should().BeTrue();
            File.ReadAllText(output).Should().Contain("MEASUREMENT");
            stdout.Should().Contain("Generated 3 MEASUREMENTs");
            stderr.Should().NotContain("falling back",
                "用户显式指定 --symtab-only 不是降级，不应打印降级提示");

            var loaded = A2lDocument.LoadFromFile(output);
            new A2lValidator().Validate(loaded)
                .Should().NotContain(e => e.Severity == ErrorSeverity.Error);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_MissingFile_ExitsTwo()
    {
        var stderr = new StringWriter();
        var originalErr = Console.Error;
        Console.SetError(stderr);
        try
        {
            var rc = await Invoke("skeleton", "generate-elf", "samples/nope.elf");
            rc.Should().Be(2);
        }
        finally { Console.SetError(originalErr); }

        stderr.ToString().Should().Contain("File not found:");
    }

    [Fact]
    public async Task GenerateElf_FullMode_NoDwarf_AutoFallsBackToSymtabOnly()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var rc = await Invoke("skeleton", "generate-elf", FixtureElf,
                "--output", output);
            rc.Should().Be(0);
            File.Exists(output).Should().BeTrue();

            var loaded = A2lDocument.LoadFromFile(output);
            loaded.Modules.Should().HaveCount(1);
            loaded.Modules[0].Measurements.Should().HaveCount(3);
            loaded.Modules[0].Characteristics.Should().BeEmpty();
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_DefaultMode_NoDwarf_PrintsFallbackNoticeAndExitsZero()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, stdout, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--output", output);

            rc.Should().Be(0);
            File.Exists(output).Should().BeTrue();
            stderr.Should().Contain($"Note: no .debug_info in '{FixtureElf}'");
            stderr.Should().Contain("falling back to symtab-only");
            stdout.Should().Contain("Generated 3 MEASUREMENTs");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_JsonOption_EmitsJsonSummaryWithCounts()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, stdout, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--json", "--output", output);

            rc.Should().Be(0);
            File.Exists(output).Should().BeTrue("JSON mode still writes the A2L file");
            stderr.Should().NotContain("falling back");

            using var json = JsonDocument.Parse(stdout.Trim());
            var root = json.RootElement;
            root.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                "elf", "output", "measurements", "characteristics", "recordLayouts", "compuMethods");
            root.GetProperty("elf").GetString().Should().Be(FixtureElf);
            root.GetProperty("output").GetString().Should().Be(output);
            root.GetProperty("measurements").GetInt32().Should().Be(3);
            root.GetProperty("characteristics").GetInt32().Should().Be(0);
            root.GetProperty("recordLayouts").GetInt32().Should().BeGreaterThan(0);
            root.GetProperty("compuMethods").GetInt32().Should().Be(1);
            root.TryGetProperty("fallback", out _).Should().BeFalse("--symtab-only 不是降级");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_JsonOption_NoDwarf_IncludesFallbackField()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, stdout, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--json", "--output", output);

            rc.Should().Be(0);
            stderr.Should().Contain("falling back to symtab-only");

            using var json = JsonDocument.Parse(stdout.Trim());
            var root = json.RootElement;
            root.GetProperty("fallback").GetString().Should().Be("symtab-only");
            root.GetProperty("measurements").GetInt32().Should().Be(3);
            root.GetProperty("characteristics").GetInt32().Should().Be(0);
            root.GetProperty("recordLayouts").GetInt32().Should().BeGreaterThan(0);
            root.GetProperty("compuMethods").GetInt32().Should().Be(1);
            root.EnumerateObject().Should().HaveCount(7);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_ModuleAndComment_ArePassedThroughToOutput()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, _, _) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--module", "MyBms", "--comment", "Custom comment",
                "--output", output);

            rc.Should().Be(0);
            var loaded = A2lDocument.LoadFromFile(output);
            loaded.Modules.Should().ContainSingle();
            loaded.Modules[0].Name.Should().Be("MyBms");
            loaded.ProjectName.Should().Be("MyBms");
            loaded.Modules[0].Comment.Should().Be("Custom comment");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_PositiveFilter_KeepsOnlyMatchingObjects()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, _, _) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--filter", "^Battery", "--output", output);

            rc.Should().Be(0);
            var loaded = A2lDocument.LoadFromFile(output);
            loaded.Modules[0].Measurements.Should().ContainSingle()
                .Which.Name.Should().Be("Battery_Voltage");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_PositiveAddressRange_KeepsInRangeObjects()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, _, _) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--address-range", "0x08000000-0x08000000", "--output", output);

            rc.Should().Be(0);
            var loaded = A2lDocument.LoadFromFile(output);
            loaded.Modules[0].Measurements.Should().HaveCount(3);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_AddressRangeExcludesAll_ExitsTwoAndDoesNotWriteOutput()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, _, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--address-range", "0x08000001-0x08000010", "--output", output);

            rc.Should().Be(2);
            File.Exists(output).Should().BeFalse();
            stderr.Should().Contain("No A2L-generatable objects");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_FilterMatchesNothing_ExitsTwo()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var rc = await Invoke("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--filter", "^ZZZ_NoSuch", "--output", output);
            rc.Should().Be(2);
            File.Exists(output).Should().BeFalse();
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_InvalidAddressRange_ExitsTwo()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, _, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--address-range", "not-a-range", "--output", output);
            rc.Should().Be(2);
            File.Exists(output).Should().BeFalse();
            stderr.Should().Contain("Invalid address range");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_InvalidRegex_ExitsTwo()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, _, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--filter", "[", "--output", output);
            rc.Should().Be(2);
            File.Exists(output).Should().BeFalse();
            stderr.Should().Contain("Error:");
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_JsonInvalidFilter_ExitsTwoWithEmptyStdoutAndErrorStderr()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var (rc, stdout, stderr) = await InvokeCaptured("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--json", "--filter", "[", "--output", output);
            rc.Should().Be(2);
            stdout.Should().BeEmpty();
            stderr.Should().Contain("Error:");
            File.Exists(output).Should().BeFalse();
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_DefaultOutput_SwapsExtensionToA2l()
    {
        var elfCopy = TempPaths.NewPath(".elf");
        var defaultOut = Path.ChangeExtension(elfCopy, ".a2l");
        File.Copy(FixtureElf, elfCopy);
        try
        {
            var rc = await Invoke("skeleton", "generate-elf", elfCopy, "--symtab-only");
            rc.Should().Be(0);
            File.Exists(defaultOut).Should().BeTrue();
        }
        finally
        {
            if (File.Exists(elfCopy)) File.Delete(elfCopy);
            if (File.Exists(defaultOut)) File.Delete(defaultOut);
        }
    }
}
