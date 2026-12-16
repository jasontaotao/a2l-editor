using System.Buffers.Binary;

namespace A2lEditor.Core.Skeleton;

internal readonly record struct DwarfAttrSpec(uint Attr, uint Form, long? ImplicitConst = null);
internal sealed record DwarfAbbrev(uint Code, uint Tag, bool HasChildren, IReadOnlyList<DwarfAttrSpec> Attrs);

internal static class ElfDwarfReader
{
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
