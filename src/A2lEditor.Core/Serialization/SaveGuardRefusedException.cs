namespace A2lEditor.Core.Serialization;

/// <summary>
/// spec §9 唯一严重性升级：SaveGuard 在写盘前拦截失败——emit→重解析指纹与模型
/// 不等价，宁可拒绝写盘也不静默改坏用户文件。2026-09-27 评审 P0-4：守卫从"构造上
/// 恒等"的 GUI Save 路径移到真正能整文件重排的落盘点（WriteToFile 对
/// HasSemanticEdits 文档强制执行）。
/// </summary>
public sealed class SaveGuardRefusedException : InvalidOperationException
{
    public SaveGuardRefusedException(IReadOnlyList<string> diffLines)
        : base("SaveGuard refused to write: emitted output does not match the model.\n" +
               string.Join("\n", diffLines))
    {
        DiffLines = diffLines;
    }

    /// <summary>模型 vs 重解析产物的差异行（前 50 行，定位用）。</summary>
    public IReadOnlyList<string> DiffLines { get; }
}
