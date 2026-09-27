namespace A2lEditor.Core.Model;

public enum A2lDataType
{
    UBYTE,
    SBYTE,
    UWORD,
    SWORD,
    ULONG,
    SLONG,
    FLOAT32_IEEE,
    FLOAT64_IEEE,
    // 2026-09-27 评审 P0：BOOLEAN 是 ASAP2 合法数据类型（真机 App_merge_INCA 大量
    // Scalar_BOOLEAN），此前解析静默塌缩成 UBYTE——load→save 即改写（§10.3-2）。
    BOOLEAN
}
