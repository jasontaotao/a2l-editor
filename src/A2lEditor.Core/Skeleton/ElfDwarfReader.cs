using System.Buffers.Binary;

namespace A2lEditor.Core.Skeleton;

internal readonly record struct DwarfAttrSpec(uint Attr, uint Form, long? ImplicitConst = null);
internal sealed record DwarfAbbrev(uint Code, uint Tag, bool HasChildren, IReadOnlyList<DwarfAttrSpec> Attrs);
internal sealed record DwarfDie(uint Code, uint Tag, DwarfAbbrev Abbrev,
    IReadOnlyList<(uint Attr, uint Form, long Value)> Attrs, int Depth, int Offset);
internal sealed record DwarfUnit(int Offset, int End, int AbbrevOffset, int AddrSize, IReadOnlyList<DwarfDie> Dies);

internal static class ElfDwarfReader
{
    private const int MaxDiesPerUnit = 2_000_000;

    // 解析 .debug_info：每个 CU 独立解析，任何 CU 畸形或不支持只跳过该 CU，不向外抛异常。
    // attrs 里 form 0x08(string) 的 Value 约定为字符串在 info 内的绝对字节偏移（Task 4 按该偏移读名字）。
    public static IReadOnlyList<DwarfUnit> ReadDebugInfo(byte[] info, byte[] abbrev)
    {
        var units = new List<DwarfUnit>();
        if (info is null || abbrev is null || info.Length < 11 || abbrev.Length == 0)
            return units;

        // 第一遍只读 CU 头并收集 abbrev 偏移：ReadAbbrevTable 会把标准单零表尾当作 IAR 双零、
        // 串读后面拼接的另一张表，所以这里先按 [当前表偏移, 下一个表偏移) 切片再交给它解析。
        var headers = new List<(int Offset, int End, ushort Version, int AbbrevOffset, int AddrSize)>();
        var pos = 0;
        while (pos + 11 <= info.Length)
        {
            var len = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(pos));
            if ((len & 0x80000000u) != 0)
            {
                // 64-bit DWARF（长度字 0xFFFFFFFF 后跟 8 字节长度）：首版不支持，跳过整段。
                if (len != 0xFFFFFFFFu || pos + 12 > info.Length)
                    break;
                var len64 = BinaryPrimitives.ReadUInt64LittleEndian(info.AsSpan(pos + 4));
                if (len64 < 11 || len64 > (ulong)(info.Length - pos - 12))
                    break;
                pos += 12 + (int)len64;
                continue;
            }
            if (len < 7 || len > (uint)(info.Length - pos - 4))
                break; // 空、损坏或截断的 CU 长度，后续已无法可靠定位
            var end = pos + 4 + (int)len;
            var version = BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(pos + 4));
            var abbrevOff = BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(pos + 6));
            var addrSize = info[pos + 10];
            headers.Add((pos, end, version, abbrevOff, addrSize));
            pos = end; // 先跳到下一个 CU；当前 CU 解析失败时直接跳过
        }

        var tables = SliceAbbrevTables(abbrev, headers);
        foreach (var h in headers)
        {
            if (h.Version != 4) // 首版只支持 DWARF4
                continue;
            if (h.AbbrevOffset < 0 || h.AbbrevOffset >= abbrev.Length)
                continue;
            if (h.AddrSize != 1 && h.AddrSize != 2 && h.AddrSize != 4 && h.AddrSize != 8)
                continue;
            if (!tables.TryGetValue(h.AbbrevOffset, out var table))
                continue;
            var dies = TryReadDies(info, h.Offset + 11, h.End, h.AddrSize, table);
            if (dies is not null)
                units.Add(new DwarfUnit(h.Offset, h.End, h.AbbrevOffset, h.AddrSize, dies));
        }
        return units;
    }

    private static Dictionary<int, Dictionary<uint, DwarfAbbrev>> SliceAbbrevTables(
        byte[] abbrev, List<(int Offset, int End, ushort Version, int AbbrevOffset, int AddrSize)> headers)
    {
        var offsets = new SortedSet<int>();
        foreach (var h in headers)
        {
            if (h.AbbrevOffset >= 0 && h.AbbrevOffset < abbrev.Length)
                offsets.Add(h.AbbrevOffset);
        }
        var ordered = new int[offsets.Count];
        offsets.CopyTo(ordered);
        var tables = new Dictionary<int, Dictionary<uint, DwarfAbbrev>>();
        for (var i = 0; i < ordered.Length; i++)
        {
            var start = ordered[i];
            var end = i + 1 < ordered.Length ? ordered[i + 1] : abbrev.Length;
            if (end <= start)
                continue;
            var slice = new byte[end - start];
            Array.Copy(abbrev, start, slice, 0, slice.Length);
            var table = ReadAbbrevTable(slice, 0);
            if (table.Count > 0)
                tables[start] = table;
        }
        return tables;
    }

    private static List<DwarfDie>? TryReadDies(byte[] info, int start, int end, int addrSize,
        Dictionary<uint, DwarfAbbrev> abbrev)
    {
        var dies = new List<DwarfDie>();
        var p = start;
        var depth = 0;
        var guard = 0;
        try
        {
            while (p < end)
            {
                if (++guard > MaxDiesPerUnit)
                    return null;
                var dieOffset = p; // DIE 的 abbrev code 首字节在 info 内的绝对偏移，供 DW_FORM_ref4 查找目标 DIE
                if (!TryReadUleb(info, end, ref p, out var code))
                    return null;
                if (code == 0)
                {
                    // code=0 是子节点列表结束标记；depth 只在 DIE 的 HasChildren 为真时增加。
                    depth = Math.Max(0, depth - 1);
                    continue;
                }
                if (!abbrev.TryGetValue(code, out var abrv))
                    return null;
                var attrs = new List<(uint Attr, uint Form, long Value)>(abrv.Attrs.Count);
                foreach (var spec in abrv.Attrs)
                {
                    if (spec.Form == 0x21)
                    {
                        // DW_FORM_implicit_const：常量值保存在 abbrev 表里，DIE 本体不占字节
                        attrs.Add((spec.Attr, spec.Form, spec.ImplicitConst ?? 0));
                        continue;
                    }
                    if (!TryReadFormValue(info, p, end, spec.Form, addrSize, out var value, out var next))
                        return null;
                    attrs.Add((spec.Attr, spec.Form, value));
                    p = next;
                }
                dies.Add(new DwarfDie(code, abrv.Tag, abrv, attrs, depth, dieOffset));
                if (abrv.HasChildren)
                    depth++;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // 契约：单个 CU 解析失败只跳过该 CU 不向外抛；底层 AdvanceForm 无越界保护，这里是兜底。
            return null;
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
        return dies;
    }

    // 读取一个属性值并推进偏移；越界、截断或未知 form 都返回 false，由调用方放弃整个 CU。
    private static bool TryReadFormValue(byte[] info, int pos, int limit, uint form, int addrSize,
        out long value, out int next)
    {
        value = 0;
        next = pos;
        switch (form)
        {
            case 0x08:
            {
                // 字符串不交给 AdvanceForm（它会扫到整个 buffer 末尾）：以 CU 边界为界找 NUL。
                // Value 记录字符串在 info 内的绝对字节偏移，Task 4 按该偏移读取类型名。
                var e = pos;
                while (e < limit && info[e] != 0)
                    e++;
                if (e >= limit)
                    return false;
                value = pos;
                next = e + 1;
                return true;
            }
            case 0x03:
                if (pos + 2 > limit
                    || BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(pos)) > limit - pos - 2)
                    return false;
                break;
            case 0x04:
                if (pos + 4 > limit
                    || BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(pos)) > (uint)(limit - pos - 4))
                    return false;
                break;
            case 0x0a:
                if (pos + 1 > limit || info[pos] > limit - pos - 1)
                    return false;
                break;
            case 0x09:
            case 0x18:
            {
                var u = pos;
                if (!TryReadUleb(info, limit, ref u, out var blockLen) || blockLen > (uint)(limit - u))
                    return false;
                break;
            }
            case 0x0d:
            {
                var s = pos;
                if (!TryReadSleb(info, limit, ref s, out _))
                    return false;
                break;
            }
            case 0x0f:
            case 0x15:
            {
                var u = pos;
                if (!TryReadUleb64(info, limit, ref u, out _))
                    return false;
                break;
            }
            default:
                break;
        }

        // 先用有界检查挡住 AdvanceForm 会抛异常/溢出的截断输入，再交给它推进并校验返回值。
        int advanced;
        bool unsupported;
        try
        {
            advanced = AdvanceForm(info, pos, form, addrSize, out unsupported);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        catch (IndexOutOfRangeException)
        {
            return false;
        }
        if (unsupported || advanced < pos || advanced > limit)
            return false;
        next = advanced;
        return TryDecodeFormValue(info, pos, next, form, addrSize, out value);
    }

    private static bool TryDecodeFormValue(byte[] info, int pos, int next, uint form, int addrSize,
        out long value)
    {
        value = 0;
        switch (form)
        {
            case 0x01:
            case 0x10:
                if (next - pos != addrSize)
                    return false;
                value = ReadLittleEndianUnsigned(info, pos, addrSize);
                return true;
            case 0x05:
            case 0x12:
                if (next - pos != 2)
                    return false;
                value = BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(pos));
                return true;
            case 0x06:
                if (next - pos != 4)
                    return false;
                value = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(pos));
                return true;
            case 0x07:
            case 0x14:
            case 0x20:
                if (next - pos != 8)
                    return false;
                value = unchecked((long)BinaryPrimitives.ReadUInt64LittleEndian(info.AsSpan(pos)));
                return true;
            case 0x0b:
                if (next - pos != 1)
                    return false;
                value = info[pos];
                return true;
            case 0x0c:
                if (next - pos != 1)
                    return false;
                value = info[pos] != 0 ? 1 : 0;
                return true;
            case 0x0d:
            {
                var p = pos;
                if (!TryReadSleb(info, next, ref p, out value) || p != next)
                    return false;
                return true;
            }
            case 0x0e:
            case 0x13:
            case 0x17:
                if (next - pos != 4)
                    return false;
                value = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(pos));
                return true;
            case 0x0f:
            case 0x15:
            {
                var p = pos;
                if (!TryReadUleb64(info, next, ref p, out var u) || p != next)
                    return false;
                value = u;
                return true;
            }
            case 0x11:
                if (next - pos != 1)
                    return false;
                value = info[pos];
                return true;
            case 0x19:
                if (next != pos)
                    return false;
                value = 1; // DW_FORM_flag_present 不占字节，表示 true
                return true;
            case 0x03:
            case 0x04:
            case 0x09:
            case 0x0a:
            case 0x18:
            case 0x21:
                return true; // 块/表达式/implicit_const 不写入 Value，保持 0
            default:
                return false;
        }
    }

    private static long ReadLittleEndianUnsigned(byte[] buf, int pos, int size)
    {
        ulong v = 0;
        for (var i = 0; i < size; i++)
            v |= (ulong)buf[pos + i] << (8 * i);
        return (long)v;
    }

    // 有界 ULEB128 读取（最多 5 字节，uint 范围内）；超出 limit 或溢出返回 false，pos 不保证回滚。
    private static bool TryReadUleb(byte[] buf, int limit, ref int pos, out uint value)
    {
        ulong r = 0;
        var shift = 0;
        while (pos < limit && shift < 35)
        {
            var x = buf[pos++];
            r |= (ulong)(x & 0x7f) << shift;
            if ((x & 0x80) == 0)
            {
                if (r > uint.MaxValue)
                {
                    value = 0;
                    return false;
                }
                value = (uint)r;
                return true;
            }
            shift += 7;
        }
        value = 0;
        return false;
    }

    // 有界 64 位 ULEB128 读取（最多 10 字节），供 DW_FORM_udata/ref_udata 使用。
    // 真实 IAR ELF 用 10 字节编码 -1（如 subrange upper_bound 无界），32 位版本会误弃整个 CU。
    private static bool TryReadUleb64(byte[] buf, int limit, ref int pos, out long value)
    {
        ulong r = 0;
        var shift = 0;
        while (pos < limit && shift < 64)
        {
            var x = buf[pos++];
            // 第 10 字节只有 bit0 能落入 64 位范围，其余高位溢出必须判非法。
            if (shift == 63 && (x & 0x7e) != 0)
                break;
            r |= (ulong)(x & 0x7f) << shift;
            shift += 7;
            if ((x & 0x80) == 0)
            {
                value = unchecked((long)r);
                return true;
            }
        }
        value = 0;
        return false;
    }

    // 有界 SLEB128 读取（最多 10 字节）；超出 limit 或溢出返回 false。
    private static bool TryReadSleb(byte[] buf, int limit, ref int pos, out long value)
    {
        ulong r = 0;
        var shift = 0;
        while (pos < limit && shift < 64)
        {
            var x = buf[pos++];
            r |= (ulong)(x & 0x7f) << shift;
            shift += 7;
            if ((x & 0x80) == 0)
            {
                if (shift < 64 && (x & 0x40) != 0)
                    r |= ulong.MaxValue << shift;
                value = unchecked((long)r);
                return true;
            }
        }
        value = 0;
        return false;
    }

    public static Dictionary<uint, DwarfAbbrev> ReadAbbrevTable(byte[] abbrev, int offset)
    {
        var table = new Dictionary<uint, DwarfAbbrev>();
        var pos = offset;
        while (pos < abbrev.Length)
        {
            var code = Uleb(abbrev, ref pos, out _);
            if (code == 0) break;
            var tag = Uleb(abbrev, ref pos, out _);
            if (pos >= abbrev.Length) break;
            var children = abbrev[pos++] != 0;
            var attrs = new List<DwarfAttrSpec>();
            while (true)
            {
                var attr = Uleb(abbrev, ref pos, out var ok);
                if (!ok) return table;
                if (attr == 0)
                {
                    // IAR 9.30 用 00 00 双零终止 attr 列表（标准 DWARF 只有单个 0x00），多消费一个 0。
                    if (pos < abbrev.Length && abbrev[pos] == 0) pos++;
                    break;
                }
                var form = Uleb(abbrev, ref pos, out ok);
                if (!ok) return table;
                long? implicitConst = null;
                if (form == 0x21) { var c = Uleb(abbrev, ref pos, out _); implicitConst = (long)c; }
                attrs.Add(new DwarfAttrSpec((uint)attr, (uint)form, implicitConst));
            }
            table[(uint)code] = new DwarfAbbrev((uint)code, (uint)tag, children, attrs);
        }
        return table;
    }

    public static int AdvanceForm(byte[] buf, int pos, uint form, int addrSize, out bool unsupported)
    {
        unsupported = false;
        switch (form)
        {
            case 0x01: return pos + addrSize;
            case 0x03: { var n = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos)); return pos + 2 + n; }
            case 0x04: { var n = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos)); return pos + 4 + (int)n; }
            case 0x05: return pos + 2;
            case 0x06: return pos + 4;
            case 0x07: return pos + 8;
            case 0x08: { var e = pos; while (e < buf.Length && buf[e] != 0) e++; return e + 1; }
            case 0x09: { var n = Uleb(buf, ref pos, out _); return pos + n; }
            case 0x0a: return pos + 1 + buf[pos];
            case 0x0b: case 0x0c: return pos + 1;
            case 0x0d: Uleb(buf, ref pos, out _); return pos;
            case 0x0e: return pos + 4;
            case 0x0f: Uleb(buf, ref pos, out _); return pos;
            case 0x10: return pos + addrSize;
            case 0x11: return pos + 1;
            case 0x12: return pos + 2;
            case 0x13: return pos + 4;
            case 0x14: return pos + 8;
            case 0x15: Uleb(buf, ref pos, out _); return pos;
            case 0x17: return pos + 4;
            case 0x18: { var n = Uleb(buf, ref pos, out _); return pos + n; }
            case 0x19: return pos;
            case 0x20: return pos + 8;
            case 0x21: return pos;
            default: unsupported = true; return pos;
        }
    }

    private static int Uleb(byte[] b, ref int pos, out bool ok)
    {
        int r = 0, s = 0;
        ok = false;
        while (pos < b.Length)
        {
            var x = b[pos++];
            r |= (x & 0x7f) << s;
            s += 7;
            if ((x & 0x80) == 0) { ok = true; return r; }
        }
        return r;
    }
}
