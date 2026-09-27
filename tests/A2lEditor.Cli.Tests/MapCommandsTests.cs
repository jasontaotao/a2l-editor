using System.CommandLine;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Cli.Tests;

[Collection("ConsoleSerial")]
public class MapCommandsTests
{
    [Fact]
    public async Task MapUpdate_DryRun_ExitsZero_DoesNotWriteFile()
    {
        var a2lPath = Path.Combine("samples", "BmsModel.a2l");
        var mapPath = Path.Combine("samples", "MiniMapFixture.iar.map");
        var backupPath = a2lPath + ".bak";

        var before = await File.ReadAllBytesAsync(a2lPath);
        var exitCode = await InvokeCli("map", "update", a2lPath, mapPath, "--dry-run");
        var after = await File.ReadAllBytesAsync(a2lPath);

        exitCode.Should().Be(0);
        after.Should().Equal(before, "dry-run must not modify the a2l file");
        File.Exists(backupPath).Should().BeFalse("dry-run must not create a backup");
    }

    [Fact]
    public async Task MapUpdate_MapNotFound_ExitsTwo()
    {
        var a2lPath = Path.Combine("samples", "BmsModel.a2l");
        var exitCode = await InvokeCli("map", "update", a2lPath, "samples/does_not_exist.map", "--dry-run");
        exitCode.Should().Be(2);
    }

    [Fact]
    public async Task MapDumpSymbols_OutputsAlignedTable()
    {
        var stdout = new System.IO.StringWriter();
        var originalOut = Console.Out;
        Console.SetOut(stdout);
        try
        {
            var exitCode = await InvokeCli("map", "dump-symbols", "samples/MiniMapFixture.iar.map");
            exitCode.Should().Be(0);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
        var output = stdout.ToString();
        output.Should().Contain("Battery_Voltage");
        output.Should().Contain("0x8000000");
    }

    // 2026-09-27 评审 P0-2（实验 1）：0 更新 = 有可上报发现（覆盖缺失）——不写盘、
    // 退出码 1。此前 0/6 匹配仍整文件重写并转码（684KB→700KB）且 exit 0。
    [Fact]
    public async Task MapUpdate_ZeroUpdates_DoesNotWrite_ExitsOne()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "a2l-cli-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // A2L 不含 map 里的任何符号 → 0 matched
            const string docText =
                "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
                "/begin MEASUREMENT Unrelated_Signal \"d\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x1000\n" +
                "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n";
            var a2lPath = Path.Combine(tempDir, "zero.a2l");
            await File.WriteAllTextAsync(a2lPath, docText);
            var before = await File.ReadAllBytesAsync(a2lPath);
            var outPath = Path.Combine(tempDir, "out.a2l");

            var exitCode = await InvokeCli("map", "update", a2lPath,
                Path.Combine("samples", "MiniMapFixture.iar.map"), "--no-dry-run", "--output", outPath);

            exitCode.Should().Be(1, "0 更新=有可上报发现（ExitCodes.Findings）");
            File.Exists(outPath).Should().BeFalse("0 更新不得写盘");
            (await File.ReadAllBytesAsync(a2lPath)).Should().Equal(before, "输入文件字节不动");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task<int> InvokeCli(params string[] args)
    {
        var root = new System.CommandLine.RootCommand
        {
            A2lEditor.Cli.Commands.Map.MapRootCommand.Create()
        };
        // Also register validate so help prints in standard shape.
        root.Add(A2lEditor.Cli.Commands.ValidateCommand.Create());
        return await root.InvokeAsync(args);
    }

    // S1-fix6：--no-dry-run 单独使用必须生效（此前与默认 dry-run=true 误判为冲突）。
    [Fact]
    public async Task MapUpdate_NoDryRunAlone_WritesFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "a2l-cli-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            const string docText =
                "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
                "/begin MEASUREMENT Battery_Voltage \"d\" UBYTE CM 1 1 0 100\n" +
                "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n";
            var a2lPath = Path.Combine(tempDir, "nodry.a2l");
            await File.WriteAllTextAsync(a2lPath, docText);
            var outPath = Path.Combine(tempDir, "out.a2l");

            var exitCode = await InvokeCli("map", "update", a2lPath,
                Path.Combine("samples", "MiniMapFixture.iar.map"), "--no-dry-run", "--output", outPath);

            exitCode.Should().Be(0, "--no-dry-run 单独使用应直接落盘，而不是报 Cannot combine");
            File.Exists(outPath).Should().BeTrue("--no-dry-run 单独使用必须实际写出文件");
            var content = await File.ReadAllTextAsync(outPath);
            content.Should().Contain("ECU_ADDRESS");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
    // S1-fix5a F1: 语义 emit 回退路径不得再用 File.CreateText（恒 UTF-8 无 BOM）
    // 写盘——编码/BOM 必须跟随源文件形态。MEASUREMENT 无 ECU_ADDRESS token
    // 时 MapTextPatcher 无法安全落位，正好落入该回退分支。
    [Fact]
    public async Task MapUpdate_FallbackSemanticEmit_PreservesSourceBom()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "a2l-cli-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            const string docText =
                "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
                "/begin MEASUREMENT Battery_Voltage \"d\" UBYTE CM 1 1 0 100\n" +
                "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n";
            var a2lPath = Path.Combine(tempDir, "bom-source.a2l");
            await File.WriteAllTextAsync(a2lPath, docText, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var outPath = Path.Combine(tempDir, "out.a2l");

            var exitCode = await InvokeCli("map", "update", a2lPath,
                Path.Combine("samples", "MiniMapFixture.iar.map"), "--dry-run", "false", "--no-dry-run", "--output", outPath);

            exitCode.Should().Be(0);
            var bytes = await File.ReadAllBytesAsync(outPath);
            bytes.Should().StartWith(new byte[] { 0xEF, 0xBB, 0xBF },
                "语义 emit 回退写盘必须与 Writer 的编码解析一致，保留源 BOM");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }}
