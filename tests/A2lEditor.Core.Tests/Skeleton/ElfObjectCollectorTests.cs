using System.Buffers.Binary;
using System.Text;
using A2lEditor.Core.Skeleton;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class ElfObjectCollectorTests
{
    [Fact]
    public void Collect_MiniMapFixture_ReturnsThreeObjects()
    {
        var objs = ElfObjectCollector.Collect("samples/MiniMapFixture.elf");

        objs.Should().HaveCount(3);
        objs.Select(o => o.Name).Should().Contain(new[] { "Battery_Voltage", "Cell_Temperature", "Pack_Current" });
        objs.Should().OnlyContain(o => o.Address == 0x08000000UL && o.Size == 4u);
    }

    [Fact]
    public void Collect_SyntheticElf_AppliesAllFilterBoundaries()
    {
        var path = WriteTempElf(BuildSyntheticElf());

        try
        {
            var objs = ElfObjectCollector.Collect(path);

            // Only defined OBJECT/NOTYPE with size > 0 and a valid name survive.
            // Empty name, "." / "$" prefix, size 0, FUNC, SECTION, undefined (shndx 0),
            // and the second occurrence of a duplicate name are all dropped; address 0 is kept.
            objs.Should().Equal(
                new ElfObject("dup_sym", 0x1010UL, 4u),
                new ElfObject("addr_zero_sym", 0UL, 2u),
                new ElfObject("notype_data", 0x1020UL, 6u));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void Collect_SyntheticElf_DisposesFileHandle()
    {
        var path = WriteTempElf(BuildSyntheticElf());

        try
        {
            ElfObjectCollector.Collect(path);

            FluentActions.Invoking(() => File.Delete(path)).Should().NotThrow();
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void Collect_MissingFile_ThrowsFileNotFoundException()
    {
        FluentActions.Invoking(() => ElfObjectCollector.Collect("samples/nope.elf"))
            .Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void LoadDebugInfo_MiniMapFixtureWithoutDebugInfo_ReturnsNull()
    {
        var bytes = ElfObjectCollector.LoadDebugInfo("samples/MiniMapFixture.elf");

        bytes.Should().BeNull();
    }

    [Fact]
    public void LoadDebugInfo_SyntheticElfWithEmptyDebugInfo_ReturnsNull()
    {
        var path = WriteTempElf(BuildSyntheticElf(Array.Empty<byte>()));

        try
        {
            ElfObjectCollector.LoadDebugInfo(path).Should().BeNull();
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void LoadDebugInfo_SyntheticElfWithDebugInfo_ReturnsBytesAndDisposesFileHandle()
    {
        var payload = new byte[] { 0x01, 0x0B, 0x00, 0x00, 0xAA };
        var path = WriteTempElf(BuildSyntheticElf(payload));

        try
        {
            var bytes = ElfObjectCollector.LoadDebugInfo(path);

            bytes.Should().Equal(payload);
            FluentActions.Invoking(() => File.Delete(path)).Should().NotThrow();
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static string WriteTempElf(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"a2l-editor-elf-{Guid.NewGuid():N}.elf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // 清理失败不掩盖测试断言结果
        }
    }

    // Minimal ELF32 little-endian image:
    // sections: 0=NULL, 1=.shstrtab, 2=.strtab, 3=.symtab, 4=.data, 5=.debug_info (optional)
    private static byte[] BuildSyntheticElf(byte[]? debugInfo = null)
    {
        const byte stbGlobal = 1;
        const byte sttNotype = 0;
        const byte sttObject = 1;
        const ushort dataSectionIndex = 4;

        const byte sttFunc = 2;
        const byte sttSection = 3;

        var symbols = new (string Name, uint Value, uint Size, byte Type, ushort Shndx)[]
        {
            (".dot_sym", 0x1000, 4, sttObject, dataSectionIndex),
            ("$dollar_sym", 0x1004, 4, sttObject, dataSectionIndex),
            ("zero_size_sym", 0x1008, 0, sttObject, dataSectionIndex),
            ("func_sym", 0x100C, 8, sttFunc, dataSectionIndex),
            ("dup_sym", 0x1010, 4, sttObject, dataSectionIndex),
            ("dup_sym", 0x1014, 4, sttObject, dataSectionIndex),
            ("undef_sym", 0, 4, sttObject, 0),
            ("addr_zero_sym", 0, 2, sttObject, dataSectionIndex),
            ("notype_data", 0x1020, 6, sttNotype, dataSectionIndex),
            ("notype_zero", 0x1024, 0, sttNotype, dataSectionIndex),
            ("section_sym", 0x1030, 16, sttSection, dataSectionIndex),
            (string.Empty, 0x1040, 4, sttObject, dataSectionIndex),
        };

        var strtab = new List<byte> { 0 };
        var symbolNameOffsets = new uint[symbols.Length];
        for (var i = 0; i < symbols.Length; i++)
        {
            symbolNameOffsets[i] = symbols[i].Name.Length == 0
                ? 0u
                : (uint)AddString(strtab, symbols[i].Name);
        }

        var symtab = new byte[16 * (symbols.Length + 1)];
        for (var i = 0; i < symbols.Length; i++)
        {
            var s = symbols[i];
            var off = 16 * (i + 1);
            BinaryPrimitives.WriteUInt32LittleEndian(symtab.AsSpan(off), symbolNameOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(symtab.AsSpan(off + 4), s.Value);
            BinaryPrimitives.WriteUInt32LittleEndian(symtab.AsSpan(off + 8), s.Size);
            symtab[off + 12] = (byte)((stbGlobal << 4) | s.Type);
            symtab[off + 13] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(symtab.AsSpan(off + 14), s.Shndx);
        }

        var shstrtab = new List<byte> { 0 };
        var nameShstrtab = (uint)AddString(shstrtab, ".shstrtab");
        var nameStrtab = (uint)AddString(shstrtab, ".strtab");
        var nameSymtab = (uint)AddString(shstrtab, ".symtab");
        var nameData = (uint)AddString(shstrtab, ".data");
        var includeDebugInfo = debugInfo is not null;
        var nameDebugInfo = includeDebugInfo ? (uint)AddString(shstrtab, ".debug_info") : 0u;

        var data = new byte[16];
        var sectionCount = includeDebugInfo ? 6 : 5;

        var cursor = 52;
        var shstrtabOffset = Align4(cursor);
        cursor = shstrtabOffset + shstrtab.Count;
        var strtabOffset = Align4(cursor);
        cursor = strtabOffset + strtab.Count;
        var symtabOffset = Align4(cursor);
        cursor = symtabOffset + symtab.Length;
        var dataOffset = Align4(cursor);
        cursor = dataOffset + data.Length;
        var debugInfoOffset = 0;
        if (includeDebugInfo)
        {
            debugInfoOffset = Align4(cursor);
            cursor = debugInfoOffset + debugInfo!.Length;
        }
        var sectionHeadersOffset = Align4(cursor);
        cursor = sectionHeadersOffset + sectionCount * 40;

        var file = new byte[cursor];
        file[0] = 0x7F;
        file[1] = (byte)'E';
        file[2] = (byte)'L';
        file[3] = (byte)'F';
        file[4] = 1; // ELFCLASS32
        file[5] = 1; // ELFDATA2LSB
        file[6] = 1; // EV_CURRENT
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 2); // ET_EXEC
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), 3); // EM_386
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 1); // e_version
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), 0); // e_entry
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 0); // e_phoff
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), (uint)sectionHeadersOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), 0); // e_flags
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(40), 52); // e_ehsize
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(42), 0); // e_phentsize
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(44), 0); // e_phnum
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(46), 40); // e_shentsize
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(48), (ushort)sectionCount);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(50), 1); // e_shstrndx

        shstrtab.ToArray().CopyTo(file, shstrtabOffset);
        strtab.ToArray().CopyTo(file, strtabOffset);
        symtab.CopyTo(file, symtabOffset);
        data.CopyTo(file, dataOffset);
        if (includeDebugInfo)
            debugInfo!.CopyTo(file, debugInfoOffset);

        WriteSectionHeader(1, nameShstrtab, 3, 0, (uint)shstrtabOffset, (uint)shstrtab.Count, 0, 0, 1, 0);
        WriteSectionHeader(2, nameStrtab, 3, 0, (uint)strtabOffset, (uint)strtab.Count, 0, 0, 1, 0);
        WriteSectionHeader(3, nameSymtab, 2, 0, (uint)symtabOffset, (uint)symtab.Length, 2, 1, 4, 16);
        WriteSectionHeader(4, nameData, 1, 3, (uint)dataOffset, (uint)data.Length, 0, 0, 4, 0);
        if (includeDebugInfo)
            WriteSectionHeader(5, nameDebugInfo, 1, 0, (uint)debugInfoOffset, (uint)debugInfo!.Length, 0, 0, 1, 0);

        return file;

        static int Align4(int value) => (value + 3) & ~3;

        static int AddString(List<byte> table, string value)
        {
            var offset = table.Count;
            table.AddRange(Encoding.ASCII.GetBytes(value));
            table.Add(0);
            return offset;
        }

        void WriteSectionHeader(
            int index, uint name, uint type, uint flags, uint offset, uint size,
            uint link, uint info, uint align, uint entsize)
        {
            var p = sectionHeadersOffset + index * 40;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p), name);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 4), type);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 8), flags);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 12), 0); // sh_addr
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 16), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 20), size);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 24), link);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 28), info);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 32), align);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(p + 36), entsize);
        }
    }
}
