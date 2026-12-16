using System.Text;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Skeleton;

// DIE 解析结果：A2L 数据类型 + 数组维度（标量为 null）；指针首版不生成对象，IsPointer 供上层丢弃。
internal sealed record ResolvedType(A2lDataType DataType, int? ArrayLength, bool IsPointer = false);

internal static class DwarfTypeResolver
{
    private const uint TagArrayType = 0x01;
    private const uint TagPointerType = 0x0f;
    private const uint TagTypedef = 0x16;
    private const uint TagSubrangeType = 0x21;
    private const uint TagBaseType = 0x24;
    private const uint TagConstType = 0x26;
    private const uint TagVolatileType = 0x35;

    private const uint AttrName = 0x03;
    private const uint AttrByteSize = 0x0b;
    private const uint AttrUpperBound = 0x2f;
    private const uint AttrCount = 0x37;
    private const uint AttrType = 0x49;

    private const uint FormString = 0x08;
    private const uint FormRefAddr = 0x10;
    private const uint FormRef1 = 0x11;
    private const uint FormRef2 = 0x12;
    private const uint FormRef4 = 0x13;
    private const uint FormRef8 = 0x14;
    private const uint FormRefUdata = 0x15;

    private const int MaxTypeDepth = 64;

    // 基础类型名 → A2L 数据类型；未知名字按字节大小退化（不区分符号）。
    public static A2lDataType FromBaseTypeName(string name, int byteSize) => name.ToLowerInvariant() switch
    {
        "unsigned char" or "uchar" or "uint8_t" or "u8" => A2lDataType.UBYTE,
        "signed char" or "char" or "int8_t" or "s8" => A2lDataType.SBYTE,
        "unsigned short" or "uint16_t" or "u16" => A2lDataType.UWORD,
        "short" or "int16_t" or "s16" => A2lDataType.SWORD,
        "unsigned int" or "unsigned long" or "uint32_t" or "u32" => A2lDataType.ULONG,
        "int" or "long" or "int32_t" or "s32" => A2lDataType.SLONG,
        "float" => A2lDataType.FLOAT32_IEEE,
        "double" => A2lDataType.FLOAT64_IEEE,
        "bool" or "_bool" => A2lDataType.BOOLEAN,
        _ => FromByteSize(byteSize),
    };

    // 解析变量/类型 DIE 的 A2L 类型：先跟 DW_AT_type，引用缺失或无法解析时按 byte_size 退化。
    public static ResolvedType Resolve(DwarfUnit unit, DwarfDie die, byte[] info)
    {
        if (IsTypeTag(die.Tag))
            return ResolveTypeDie(unit, die, info, 0);

        var target = ResolveTypeAttr(unit, die);
        return target is null
            ? Degraded(GetByteSize(die))
            : ResolveTypeDie(unit, target, info, 0);
    }

    private static ResolvedType ResolveTypeDie(DwarfUnit unit, DwarfDie die, byte[] info, int depth)
    {
        if (depth > MaxTypeDepth)
            return Degraded(GetByteSize(die));

        switch (die.Tag)
        {
            case TagBaseType:
                return ResolveBaseType(die, info);

            case TagTypedef:
            case TagConstType:
            case TagVolatileType:
            {
                var target = ResolveTypeAttr(unit, die);
                return target is null
                    ? Degraded(GetByteSize(die))
                    : ResolveTypeDie(unit, target, info, depth + 1);
            }

            case TagArrayType:
                return ResolveArrayType(unit, die, info, depth);

            case TagPointerType:
                // 首版指针不生成对象：返回 UBYTE 占位并打标记，由上层丢弃。
                return new ResolvedType(A2lDataType.UBYTE, null, IsPointer: true);

            default:
                return Degraded(GetByteSize(die));
        }
    }

    private static ResolvedType ResolveBaseType(DwarfDie die, byte[] info)
    {
        var byteSize = GetByteSize(die);
        var name = GetName(die, info);
        // 名字缺失或为 DW_FORM_strp（指向首版未加载的 .debug_str）时按大小退化。
        return name is null
            ? new ResolvedType(FromByteSize(byteSize), null)
            : new ResolvedType(FromBaseTypeName(name, byteSize), null);
    }

    private static ResolvedType ResolveArrayType(DwarfUnit unit, DwarfDie die, byte[] info, int depth)
    {
        var length = FindArrayLength(unit, die);
        var elementDie = ResolveTypeAttr(unit, die);
        if (elementDie is null)
            return new ResolvedType(FromByteSize(GetByteSize(die)), length);

        var element = ResolveTypeDie(unit, elementDie, info, depth + 1);
        return new ResolvedType(element.DataType, length ?? element.ArrayLength, element.IsPointer);
    }

    // 数组维度：找 array_type 的一级子 DIE DW_TAG_subrange_type，取 upper_bound（闭区间，+1）或 count。
    private static int? FindArrayLength(DwarfUnit unit, DwarfDie array)
    {
        var dies = unit.Dies;
        var index = FindDieIndexByOffset(dies, array.Offset);
        if (index < 0)
            return null;
        for (var i = index + 1; i < dies.Count; i++)
        {
            var child = dies[i];
            if (child.Depth <= array.Depth)
                break;
            if (child.Depth != array.Depth + 1 || child.Tag != TagSubrangeType)
                continue;
            if (TryGetAttr(child, AttrUpperBound, out var upperBound))
                return upperBound >= 0 && upperBound < int.MaxValue ? (int)(upperBound + 1) : null;
            if (TryGetAttr(child, AttrCount, out var count))
                return count >= 0 && count <= int.MaxValue ? (int)count : null;
        }
        return null;
    }

    // 按 DW_AT_type 引用定位目标 DIE：ref_addr 为 .debug_info 绝对偏移，其余 ref* 为 CU 相对偏移。
    private static DwarfDie? ResolveTypeAttr(DwarfUnit unit, DwarfDie die)
    {
        foreach (var attr in die.Attrs)
        {
            if (attr.Attr != AttrType)
                continue;
            var absolute = attr.Form switch
            {
                FormRefAddr => attr.Value,
                FormRef1 or FormRef2 or FormRef4 or FormRef8 or FormRefUdata => unit.Offset + attr.Value,
                _ => (long?)null,
            };
            if (absolute is null || absolute < 0 || absolute > int.MaxValue)
                return null;
            return FindDieAtOffset(unit.Dies, (int)absolute);
        }
        return null;
    }

    // DW_AT_name：DW_FORM_string 的 Value 是 info 内绝对字节偏移；其他 form（如 strp 0x0e）首版无法解析。
    private static string? GetName(DwarfDie die, byte[] info)
    {
        foreach (var attr in die.Attrs)
        {
            if (attr.Attr != AttrName)
                continue;
            if (attr.Form != FormString)
                return null;
            return ReadString(info, attr.Value);
        }
        return null;
    }

    private static string? ReadString(byte[] info, long offset)
    {
        if (offset < 0 || offset >= info.Length)
            return null;
        var start = (int)offset;
        var end = start;
        while (end < info.Length && info[end] != 0)
            end++;
        return Encoding.UTF8.GetString(info, start, end - start);
    }

    private static int GetByteSize(DwarfDie die)
    {
        if (!TryGetAttr(die, AttrByteSize, out var value))
            return 0;
        return value >= 0 && value <= int.MaxValue ? (int)value : 0;
    }

    private static bool TryGetAttr(DwarfDie die, uint attr, out long value)
    {
        foreach (var a in die.Attrs)
        {
            if (a.Attr == attr)
            {
                value = a.Value;
                return true;
            }
        }
        value = 0;
        return false;
    }

    private static bool IsTypeTag(uint tag) => tag is TagBaseType or TagTypedef or TagConstType
        or TagVolatileType or TagArrayType or TagPointerType;

    private static ResolvedType Degraded(int byteSize) => new(FromByteSize(byteSize), null);

    private static A2lDataType FromByteSize(int byteSize) => byteSize switch
    {
        1 => A2lDataType.UBYTE,
        2 => A2lDataType.UWORD,
        4 => A2lDataType.ULONG,
        _ => A2lDataType.SLONG,
    };

    // unit.Dies 按 DIE 在 info 内的字节偏移升序（ElfDwarfReader 顺序产出），用二分查找定位引用目标。
    private static DwarfDie? FindDieAtOffset(IReadOnlyList<DwarfDie> dies, int offset)
    {
        var index = FindDieIndexByOffset(dies, offset);
        return index >= 0 ? dies[index] : null;
    }

    private static int FindDieIndexByOffset(IReadOnlyList<DwarfDie> dies, int offset)
    {
        var lo = 0;
        var hi = dies.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var midOffset = dies[mid].Offset;
            if (midOffset == offset)
                return mid;
            if (midOffset < offset)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return -1;
    }
}
