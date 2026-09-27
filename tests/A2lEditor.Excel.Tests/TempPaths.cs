namespace A2lEditor.Excel.Tests;

/// <summary>
/// 评审 10.3-12：<c>Path.GetTempFileName() + ".ext"</c> 的后缀式用法会先创建一个
/// 0 字节 .tmp 且从不删除——在 %TEMP% 永久残留。本助手生成"不落盘"的唯一路径。
/// </summary>
internal static class TempPaths
{
    public static string NewPath(string extension) =>
        Path.Combine(Path.GetTempPath(), $"a2l-editor-test-{Guid.NewGuid():N}{extension}");
}
