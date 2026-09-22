namespace A2lEditor.Core.Model;

// S1-T9：SUB_GROUP 双形态承载 ——
// ① 只列子组名的 SUB_GROUP：名字序列进父组 RefGroups（真机形状）；
// ② 自带 REF_* 的命名 SUB_GROUP（v1.7x 允许）：作为 SubGroups 元素递归挂载。
// 注：RefGroups 声明为非空（默认 null!，解析器始终传实际列表）—— brief 草图里的 `?`
// 会让 brief 自己的 SelectMany(g => g.RefGroups) 在 TreatWarningsAsErrors 下编译失败（CS8603）。
public sealed record A2lGroup(
    string Name,
    string LongIdentifier,
    bool IsRoot,
    IReadOnlyList<string> RefMeasurements,
    IReadOnlyList<string> RefCharacteristics,
    LineRange SourceLines,
    IReadOnlyList<A2lGroup>? SubGroups = null,          // 自带 REF_* 的 SUB_GROUP（null 视为空）
    IReadOnlyList<string> RefGroups = null!)              // 真机形状：SUB_GROUP 里那一串子组名
{
    // 递归展平（含本层）：Diff/Merge 比较用，SUB_GROUP 里的 refs 不能漏。
    // 返回类型用 IReadOnlyList（仍是 IEnumerable<string>）：A2lMergeService.DeepEquals
    // 的反射比较按 IReadOnlyList 逐元素走；纯惰性 IEnumerable 会被当成"永远不等"。
    public IReadOnlyList<string> AllRefMeasurements
    {
        get
        {
            var all = new List<string>(RefMeasurements);
            if (SubGroups != null)
                foreach (var sub in SubGroups)
                    all.AddRange(sub.AllRefMeasurements);
            return all;
        }
    }

    public IReadOnlyList<string> AllRefCharacteristics
    {
        get
        {
            var all = new List<string>(RefCharacteristics);
            if (SubGroups != null)
                foreach (var sub in SubGroups)
                    all.AddRange(sub.AllRefCharacteristics);
            return all;
        }
    }
}
