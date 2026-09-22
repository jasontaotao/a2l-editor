namespace A2lEditor.Core.Model;

/// <summary>
/// MOD_PAR 的 MEMORY_SEGMENT 子块。ASAP2 位置序：
/// name longId memoryType bankType distribution address size 尾随标志×5。
/// </summary>
public sealed record A2lMemorySegment(
    string Name,
    string LongIdentifier,
    string MemoryType,          // DATA | CODE | DATA_AND_CODE
    string BankType,            // FLASH | ROM | EEPROM ...
    string Distribution,        // INTERN | EXTERN
    ulong Address,
    ulong Size,
    IReadOnlyList<string> TailFlags,   // 原样存 token 文本（真机是 5 个 "-1"），不猜含义
    LineRange SourceLines,
    IReadOnlyList<A2lUnknownBlock>? IfDataBlocks = null,  // Task 13 前：内嵌 IF_DATA 先原样保真
    string? SourceText = null,
    string? BodyTail = null);
