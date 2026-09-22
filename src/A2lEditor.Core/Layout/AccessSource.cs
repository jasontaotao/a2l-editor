namespace A2lEditor.Core.Layout;

/// <summary>
/// 可写性判定来源（spec §5.5-2）：有显式声明（READONLY/READ_ONLY/WRITE_NO_ACCESS）
/// 才是 Declared；没声明就按类别推断并必须报 ValueNote——不得静默当可写。
/// </summary>
public enum AccessSource
{
    Declared,
    InferredFromCategory,
}

/// <summary>合同覆盖的对象类别（spec §11.5 四类端到端断言的对象面）。</summary>
public enum A2lObjectCategory
{
    Measurement,
    Characteristic,
    AxisPts,
}
