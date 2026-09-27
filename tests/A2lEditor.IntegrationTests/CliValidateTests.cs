using System.Diagnostics;
using FluentAssertions;
using Xunit;

namespace A2lEditor.IntegrationTests;

public class CliValidateTests
{
    // Repo root is four directories up from this test project's bin folder:
    //   tests/A2lEditor.IntegrationTests/bin/Debug/net8.0/  → ../../../../  → a2l-editor/
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    // 评审 10.3-9：测试程序集按什么配置编译，CLI 就按什么配置构建/运行——
    // 此前 Release CI（--no-build）会在测试中途触发一次 Debug 重建。
    // dotnet run 的默认配置是 Debug，必须显式 -c 对齐，--no-build 才找得到产物。
#if DEBUG
    private const string CliConfiguration = "Debug";
#else
    private const string CliConfiguration = "Release";
#endif

    // 评审 §4-6：无超时的 WaitForExit 在 CI 卡死时只能靠 6 小时 job 超时兜底。
    private const int CliTimeoutMs = 180_000;

    private static (int ExitCode, string StdOut, string StdErr) RunCli(string args)
    {
        var cliProject = Path.GetFullPath(Path.Combine(RepoRoot, "src", "A2lEditor.Cli"));
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"run --project \"{cliProject}\" -c {CliConfiguration} --no-build -- {args}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = RepoRoot,
        };
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(CliTimeoutMs))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException($"CLI run timed out after {CliTimeoutMs / 1000} s: {args}");
        }
        return (p.ExitCode, p.StandardOutput.ReadToEnd(), p.StandardError.ReadToEnd());
    }

    [Fact]
    public void Validate_ValidFile_ExitsZero()
    {
        // Build the CLI once so --no-build is meaningful.
        BuildCli();

        var sample = Path.Combine(RepoRoot, "samples", "BmsModel.a2l");
        var result = RunCli($"validate \"{sample}\"");
        result.ExitCode.Should().Be(0, "valid BmsModel.a2l must produce exit code 0");
    }

    [Fact]
    public void Validate_InvalidFile_ExitsOne()
    {
        BuildCli();

        var sample = Path.Combine(RepoRoot, "samples", "invalid-sample.a2l");
        var result = RunCli($"validate \"{sample}\"");
        result.ExitCode.Should().Be(1, "invalid-sample.a2l has parser errors → exit 1");
    }

    [Fact]
    public void Validate_MissingFile_ExitsTwo()
    {
        BuildCli();

        var result = RunCli("validate \"nonexistent-a2l-fixture.a2l\"");
        result.ExitCode.Should().Be(2, "missing file → exit 2");
    }

    private static int _cliBuilt;
    private static readonly object _buildLock = new();

    private static void BuildCli()
    {
        lock (_buildLock)
        {
            if (_cliBuilt == 1) return;
            var cliProject = Path.GetFullPath(Path.Combine(RepoRoot, "src", "A2lEditor.Cli"));
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build \"{cliProject}\" -c {CliConfiguration}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = RepoRoot,
            };
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(CliTimeoutMs))
            {
                p.Kill(entireProcessTree: true);
                throw new TimeoutException($"CLI build timed out after {CliTimeoutMs / 1000} s");
            }
            if (p.ExitCode != 0)
                throw new InvalidOperationException(
                    $"CLI build failed (exit {p.ExitCode}):\n{p.StandardOutput.ReadToEnd()}\n{p.StandardError.ReadToEnd()}");
            Interlocked.Exchange(ref _cliBuilt, 1);
        }
    }
}