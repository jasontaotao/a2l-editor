using Xunit;

namespace A2lEditor.Cli.Tests;

// Console.SetOut / Console.SetError 是进程全局静态，任何并发测试类都可能与
// 重定向/还原窗口交叠导致输出互串（T24 flake 根因，见 task-24-report.md）。
// 挂进本 collection 的测试类全部串行执行（DisableParallelization）。
[CollectionDefinition("ConsoleSerial", DisableParallelization = true)]
public sealed class ConsoleSerialCollection
{
}
