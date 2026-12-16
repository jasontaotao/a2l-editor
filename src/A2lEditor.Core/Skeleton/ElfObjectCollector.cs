using ELFSharp.ELF;
using ELFSharp.ELF.Sections;

namespace A2lEditor.Core.Skeleton;

internal sealed record ElfObject(string Name, ulong Address, uint Size);

internal static class ElfObjectCollector
{
    public static IReadOnlyList<ElfObject> Collect(string elfPath)
    {
        if (string.IsNullOrEmpty(elfPath) || !File.Exists(elfPath))
            throw new FileNotFoundException("ELF file not found", elfPath);

        // using 确保 IELF 释放底层文件句柄，避免锁住 ELF 文件。
        using var elf = ELFReader.Load(elfPath);
        var result = new List<ElfObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in elf.Sections)
        {
            if (section is SymbolTable<uint> st32)
                Add(st32.Entries, result, seen);
            else if (section is SymbolTable<ulong> st64)
                Add(st64.Entries, result, seen);
        }
        return result;
    }

    // 读取 .debug_info 原始字节；无该节或节为空返回 null，供调用方判定是否走 DWARF 路径。
    public static byte[]? LoadDebugInfo(string elfPath) => LoadSection(elfPath, ".debug_info");

    // 读取 .debug_abbrev 原始字节；与 LoadDebugInfo 同口径（无节/空节返回 null）。
    public static byte[]? LoadDebugAbbrev(string elfPath) => LoadSection(elfPath, ".debug_abbrev");

    private static byte[]? LoadSection(string elfPath, string sectionName)
    {
        if (string.IsNullOrEmpty(elfPath) || !File.Exists(elfPath))
            throw new FileNotFoundException("ELF file not found", elfPath);

        using var elf = ELFReader.Load(elfPath);
        if (!elf.TryGetSection(sectionName, out var section))
            return null;

        var contents = section.GetContents();
        return contents is null || contents.Length == 0 ? null : contents;
    }

    private static void Add<T>(IEnumerable<SymbolEntry<T>> entries, List<ElfObject> result, HashSet<string> seen)
        where T : struct
    {
        foreach (var s in entries)
        {
            // 只保留数据对象（OBJECT）与带 size 的 NOTYPE；SECTION/FILE/FUNCTION 等不生成 A2L 对象。
            if (s.Type != SymbolType.Object && s.Type != SymbolType.NotSpecified)
                continue;

            var name = s.Name;
            if (string.IsNullOrEmpty(name))
                continue;
            if (name[0] == '.' || name[0] == '$')
                continue;
            if (s.PointedSectionIndex == 0) // STN_UNDEF：未定义符号
                continue;

            var size = Convert.ToUInt64(s.Size);
            if (size == 0)
                continue;

            if (!seen.Add(name))
                continue;

            var address = Convert.ToUInt64(s.Value);
            // A2L 对象尺寸为 uint；超过 uint.MaxValue 的 ELF64 符号显式报错而非静默截断
            result.Add(new ElfObject(name, address, checked((uint)size)));
        }
    }
}
