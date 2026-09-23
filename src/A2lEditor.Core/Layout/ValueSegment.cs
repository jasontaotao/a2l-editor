namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T21: 对象内存里一段连续字节的定位（spec §5.2"段列表"的最小形状）。
/// SourceOffset 是这段在本对象原始数据 blob 里的偏移——单段对象恒 0，
/// 将来 double 按 MAX_ODT_ENTRY_SIZE 拆条目时（Task 22 打包）用它对位。
/// </summary>
public sealed record ValueSegment(ulong Address, int ByteLength, int AddressExtension, int SourceOffset);
