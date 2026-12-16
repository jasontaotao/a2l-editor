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

    [Fact]
    public async Task GenerateElf_SymtabOnly_MiniMapFixture_ExitsZeroAndWritesValidFile()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var rc = await Invoke("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--output", output);
            rc.Should().Be(0);
            File.Exists(output).Should().BeTrue();
            File.ReadAllText(output).Should().Contain("MEASUREMENT");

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
    public async Task GenerateElf_JsonOption_EmitsJsonSummaryWithCounts()
    {
        var output = TempPaths.NewPath(".a2l");
        var stdout = new StringWriter();
        var originalOut = Console.Out;
        int rc;
        Console.SetOut(stdout);
        try
        {
            rc = await Invoke("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--json", "--output", output);
        }
        finally { Console.SetOut(originalOut); }

        try
        {
            rc.Should().Be(0);
            File.Exists(output).Should().BeTrue("JSON mode still writes the A2L file");

            using var json = JsonDocument.Parse(stdout.ToString().Trim());
            var root = json.RootElement;
            root.GetProperty("elf").GetString().Should().Be(FixtureElf);
            root.GetProperty("output").GetString().Should().Be(output);
            root.GetProperty("measurements").GetInt32().Should().Be(3);
            root.GetProperty("characteristics").GetInt32().Should().Be(0);
            root.GetProperty("recordLayouts").GetInt32().Should().BeGreaterThan(0);
            root.GetProperty("compuMethods").GetInt32().Should().Be(1);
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
            var rc = await Invoke("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--address-range", "not-a-range", "--output", output);
            rc.Should().Be(2);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [Fact]
    public async Task GenerateElf_InvalidRegex_ExitsTwo()
    {
        var output = TempPaths.NewPath(".a2l");
        try
        {
            var rc = await Invoke("skeleton", "generate-elf", FixtureElf,
                "--symtab-only", "--filter", "[", "--output", output);
            rc.Should().Be(2);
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
