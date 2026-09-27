using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace A2lEditor.App.Tests;

/// <summary>
/// P2（评审 §4-7）：测试进程的最近文件列表隔离。
/// MainWindowViewModelTests 大量使用 1 参构造，其内部 RecentFilesStore 直落
/// DefaultPath（真实 %APPDATA%\a2l-editor\recent.json）——曾经会清掉开发机上
/// 真实的最近文件列表。这里在模块加载期（早于任何测试触碰 RecentFilesStore）
/// 把 A2L_EDITOR_RECENT_PATH 指到本次运行的临时目录，整进程隔离。
/// </summary>
internal static class TestIsolation
{
    [ModuleInitializer]
    internal static void RedirectRecentFilesToTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "a2l-editor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("A2L_EDITOR_RECENT_PATH", Path.Combine(dir, "recent.json"));
    }
}
