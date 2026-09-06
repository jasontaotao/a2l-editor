namespace A2lEditor.Cli;

/// <summary>
/// 统一退出码（v0.21 C2）：
/// 0 = 成功且无可上报发现；1 = 操作成功但有可上报发现（diff 有差异、validate 有 Error、
/// coverage 有 missing）；2 = 操作性错误（文件缺失、解析失败、IO 异常、非法输入）。
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int Findings = 1;
    public const int Error = 2;
}
