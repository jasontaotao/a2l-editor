using System.Buffers.Binary;
using System.Text;
using A2lEditor.Core;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Skeleton;
using A2lEditor.Core.Validation;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class A2lFromElfServiceTests
{
    [Fact]
    public void SymtabOnly_MiniMapFixture_ProducesMeasurementsWithModuleFromFileName()
    {
        var doc = Asap2PackageApi.GenerateA2lFromElf("samples/MiniMapFixture.elf", symtabOnly: true);
        doc.Modules.Should().HaveCount(1);
        doc.Modules[0].Name.Should().Be("MiniMapFixture");
        doc.ProjectName.Should().Be("MiniMapFixture");
        doc.Modules[0].Measurements.Should().HaveCount(3);
        doc.Modules[0].Characteristics.Should().BeEmpty();
        doc.Version.Should().Be(A2lVersion.V1_31);
        doc.HeaderComment.Should().Contain("samples/MiniMapFixture.elf");
        doc.Modules[0].Comment.Should().Be("Generated from ELF");
        doc.RawText.Should().BeEmpty();
        doc.SourceLineCount.Should().Be(0);
        new A2lValidator().Validate(doc).Should().NotContain(e => e.Severity == ErrorSeverity.Error);
    }

    [Fact]
    public void ModuleOverride_ChangesModuleAndProject()
    {
        var doc = Asap2PackageApi.GenerateA2lFromElf("samples/MiniMapFixture.elf", moduleName: "MyBms", symtabOnly: true);
        doc.Modules[0].Name.Should().Be("MyBms");
        doc.ProjectName.Should().Be("MyBms");
    }

    [Fact]
    public void FilterRegex_KeepsOnlyMatchingNames()
    {
        var doc = Asap2PackageApi.GenerateA2lFromElf("samples/MiniMapFixture.elf", symtabOnly: true, filter: "^Battery");
        var measurements = doc.Modules[0].Measurements;
        measurements.Should().ContainSingle();
        measurements[0].Name.Should().Be("Battery_Voltage");
    }

    [Fact]
    public void NoDebugInfo_FallsBackToSymtabOnly()
    {
        var doc = Asap2PackageApi.GenerateA2lFromElf("samples/MiniMapFixture.elf");
        doc.Modules[0].Measurements.Should().HaveCount(3); // 无 DWARF → 降级
        doc.Modules[0].Characteristics.Should().BeEmpty();

        // 降级产物同样必须能语义 emit 后无损重解析（0 Error）。
        var reparsed = Asap131Parser.ParseText(new A2lDocumentWriter().EmitToString(doc));
        reparsed.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Error);
    }

    [Fact]
    public void WillFallBack_MiniMapFixtureWithoutDebugInfo_TrueWithReason()
    {
        A2lFromElfService.WillFallBack("samples/MiniMapFixture.elf").Should().BeTrue();
        A2lFromElfService.GetDwarfFallbackReason("samples/MiniMapFixture.elf")
            .Should().Be("no .debug_info");
    }

    [Fact]
    public void WillFallBack_SyntheticElfWithDebugInfoAndAbbrev_False()
    {
        var elf = BuildSyntheticElf(
            new[] { ("scalar_u16", 0x1000u, 2u) },
            debugInfo: BuildDwarfInfo(),
            debugAbbrev: BuildDwarfAbbrev());
        var path = WriteTempElf(elf);

        try
        {
            A2lFromElfService.WillFallBack(path).Should().BeFalse();
            A2lFromElfService.GetDwarfFallbackReason(path).Should().BeNull();
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void WillFallBack_DebugInfoPresentButAbbrevMissing_TrueWithReason()
    {
        var elf = BuildSyntheticElf(
            new[] { ("scalar_u16", 0x1000u, 2u) },
            debugInfo: BuildDwarfInfo());
        var path = WriteTempElf(elf);

        try
        {
            A2lFromElfService.WillFallBack(path).Should().BeTrue();
            A2lFromElfService.GetDwarfFallbackReason(path).Should().Be("no .debug_abbrev");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void DwarfMode_DebugInfoPresentWithoutAbbrev_FallsBackToSymtabMeasurements()
    {
        var elf = BuildSyntheticElf(
            new[] { ("scalar_u16", 0x1000u, 2u) },
            debugInfo: BuildDwarfInfo());
        var path = WriteTempElf(elf);

        try
        {
            var doc = Asap2PackageApi.GenerateA2lFromElf(path);
            doc.Modules[0].Characteristics.Should().BeEmpty();
            doc.Modules[0].Measurements.Should().ContainSingle()
                .Which.Name.Should().Be("scalar_u16");
            doc.Modules[0].Measurements[0].DataType.Should().Be(A2lDataType.UWORD);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void FilterMatchesNothing_ThrowsInvalidOperationWithClearMessage()
    {
        FluentActions.Invoking(() => Asap2PackageApi.GenerateA2lFromElf(
                "samples/MiniMapFixture.elf", symtabOnly: true, filter: "^ZZZ_NoSuch"))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*No A2L-generatable objects*");
    }

    [Fact]
    public void EmittedText_HasSharedCmDefaultWithIdentityLinearCoefficients_AndReparsesClean()
    {
        var doc = Asap2PackageApi.GenerateA2lFromElf("samples/MiniMapFixture.elf", symtabOnly: true);
        doc.Modules[0].CompuMethods.Should().ContainSingle();
        doc.Modules[0].CompuMethods[0].Name.Should().Be("CM_DEFAULT");

        var text = new A2lDocumentWriter().EmitToString(doc);
        text.Should().Contain("CM_DEFAULT");
        // A2lDocumentWriter 对 CoeffsLinearConversion(1.0, 0.0) 输出 "COEFFS_LINEAR 1 0"
        text.Should().Contain("COEFFS_LINEAR 1 0");
        // 退化存根 COEFFS 1 0 0 0 0 0 不得回潮
        text.Should().NotContain("COEFFS 1 0 0 0 0 0");

        var reparsed = Asap131Parser.ParseText(text);
        reparsed.Value.Should().NotBeNull();
        reparsed.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Error);
        new A2lValidator().Validate(reparsed.Value!)
            .Should().NotContain(e => e.Severity == ErrorSeverity.Error);

        var cm = reparsed.Value!.Modules[0].CompuMethods.Single(c => c.Name == "CM_DEFAULT");
        cm.ConversionType.Should().Be("LINEAR");
        var linear = cm.Conversion.Should().BeOfType<CoeffsLinearConversion>().Subject;
        linear.A.Should().Be(1.0);
        linear.B.Should().Be(0.0);
    }

    [Theory]
    [InlineData("0x08000000-0x08000000")]
    [InlineData("0x08000000-0x08000004")]
    [InlineData("134217728-134217728")]
    public void AddressRange_ParsesHexAndDecimal_Inclusive(string range)
    {
        var doc = Asap2PackageApi.GenerateA2lFromElf(
            "samples/MiniMapFixture.elf", symtabOnly: true, addressRange: range);
        doc.Modules[0].Measurements.Should().HaveCount(3);
    }

    [Fact]
    public void AddressRange_DistinctAddresses_KeepsOnlyInclusiveInRangeObjects()
    {
        var elf = BuildSyntheticElf(new[]
        {
            ("low_addr", 0x1000u, 4u),
            ("mid_addr", 0x2000u, 4u),
            ("high_addr", 0x3000u, 4u),
        });
        var path = WriteTempElf(elf);

        try
        {
            // 闭区间：0x1000 与 0x2000 都在内，0x3000 被上界排除
            var hex = Asap2PackageApi.GenerateA2lFromElf(path, symtabOnly: true, addressRange: "0x1000-0x2000");
            hex.Modules[0].Measurements.Select(m => m.Name)
                .Should().BeEquivalentTo("low_addr", "mid_addr");

            // 十进制区间与十六进制等价
            var dec = Asap2PackageApi.GenerateA2lFromElf(path, symtabOnly: true, addressRange: "8192-12288");
            dec.Modules[0].Measurements.Select(m => m.Name)
                .Should().BeEquivalentTo("mid_addr", "high_addr");

            // 两端各收进 1 字节：两个端点对象都被排除
            var inner = Asap2PackageApi.GenerateA2lFromElf(path, symtabOnly: true, addressRange: "0x1001-0x2FFF");
            inner.Modules[0].Measurements.Select(m => m.Name)
                .Should().BeEquivalentTo("mid_addr");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Theory]
    [InlineData("0x4000-0x5000")]
    [InlineData("0x0-0xFFF")]
    public void AddressRange_ExcludesAllObjects_ThrowsInvalidOperation(string range)
    {
        var elf = BuildSyntheticElf(new[]
        {
            ("low_addr", 0x1000u, 4u),
            ("mid_addr", 0x2000u, 4u),
            ("high_addr", 0x3000u, 4u),
        });
        var path = WriteTempElf(elf);

        try
        {
            FluentActions.Invoking(() => Asap2PackageApi.GenerateA2lFromElf(
                    path, symtabOnly: true, addressRange: range))
                .Should().Throw<InvalidOperationException>()
                .WithMessage("*No A2L-generatable objects*");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void FilterAndAddressRange_BothApplyAsAnd()
    {
        var elf = BuildSyntheticElf(new[]
        {
            ("alpha_addr", 0x1000u, 4u),
            ("beta_addr", 0x2000u, 4u),
            ("gamma_addr", 0x3000u, 4u),
            ("delta_addr", 0x4000u, 4u),
        });
        var path = WriteTempElf(elf);

        try
        {
            // filter 单独留 alpha/beta；range 单独留 beta/gamma；AND 交集只剩 beta。
            var filterOnly = Asap2PackageApi.GenerateA2lFromElf(
                path, symtabOnly: true, filter: "^(alpha|beta)");
            filterOnly.Modules[0].Measurements.Select(m => m.Name)
                .Should().BeEquivalentTo("alpha_addr", "beta_addr");

            var rangeOnly = Asap2PackageApi.GenerateA2lFromElf(
                path, symtabOnly: true, addressRange: "0x2000-0x3000");
            rangeOnly.Modules[0].Measurements.Select(m => m.Name)
                .Should().BeEquivalentTo("beta_addr", "gamma_addr");

            var both = Asap2PackageApi.GenerateA2lFromElf(
                path, symtabOnly: true, filter: "^(alpha|beta)", addressRange: "0x2000-0x3000");
            both.Modules[0].Measurements.Should().ContainSingle();
            both.Modules[0].Measurements[0].Name.Should().Be("beta_addr");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Theory]
    [InlineData("not-a-range")]
    [InlineData("0x1000")]
    [InlineData("0x2000-0x1000")]
    [InlineData("0xZZ-0x1000")]
    public void InvalidAddressRange_ThrowsArgumentException(string range)
    {
        FluentActions.Invoking(() => Asap2PackageApi.GenerateA2lFromElf(
                "samples/MiniMapFixture.elf", symtabOnly: true, addressRange: range))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void InvalidFilterRegex_ThrowsArgumentException()
    {
        FluentActions.Invoking(() => Asap2PackageApi.GenerateA2lFromElf(
                "samples/MiniMapFixture.elf", symtabOnly: true, filter: "["))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SymtabOnly_WithDwarfPresent_IgnoresDwarfAndKeepsAllObjectsAsMeasurements()
    {
        var elf = BuildSyntheticElf(
            new[]
            {
                ("scalar_u16", 0x1000u, 2u),
                ("array_s32", 0x1010u, 8u),
                ("ptr_var", 0x1020u, 4u),
                ("untyped_sym", 0x1030u, 4u),
            },
            debugInfo: BuildDwarfInfo(),
            debugAbbrev: BuildDwarfAbbrev());
        var path = WriteTempElf(elf);

        try
        {
            var doc = Asap2PackageApi.GenerateA2lFromElf(path, symtabOnly: true);

            doc.Modules[0].Characteristics.Should().BeEmpty();
            doc.Modules[0].Measurements.Select(m => m.Name).Should().BeEquivalentTo(
                "scalar_u16", "array_s32", "ptr_var", "untyped_sym");
            doc.Modules[0].Measurements.Single(m => m.Name == "scalar_u16")
                .DataType.Should().Be(A2lDataType.UWORD); // size=2 → UWORD，不读 DWARF
            doc.Modules[0].Measurements.Should().OnlyContain(m => m.BodyTail == null);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void DwarfMode_MapsScalarsArraysPointersAndDegradesUndeclaredObjects()
    {
        var elf = BuildSyntheticElf(
            new[]
            {
                ("scalar_u16", 0x1000u, 2u),
                ("array_s32", 0x1010u, 8u),
                ("ptr_var", 0x1020u, 4u),
                ("untyped_sym", 0x1030u, 4u),
            },
            debugInfo: BuildDwarfInfo(),
            debugAbbrev: BuildDwarfAbbrev());
        var path = WriteTempElf(elf);

        try
        {
            var doc = Asap2PackageApi.GenerateA2lFromElf(path);
            var module = doc.Modules[0];

            // 标量 → CHARACTERISTIC(VALUE) + Scalar_<Type>
            module.Characteristics.Should().ContainSingle();
            var ch = module.Characteristics[0];
            ch.Name.Should().Be("scalar_u16");
            ch.Type.Should().Be("VALUE");
            ch.RecordLayout.Should().Be("Scalar_UWORD");
            ch.EcuAddress.Should().Be(0x1000UL);
            ch.EcuAddressText.Should().Be("0x1000");
            ch.Conversion.Should().Be("CM_DEFAULT");
            ch.LowerLimit.Should().Be("0");
            ch.UpperLimit.Should().Be("0");
            ch.MaxDiff.Should().BeNull();

            // 数组 → MEASUREMENT + MATRIX_DIM；指针丢弃；无 DIE → 按 size 降级 MEASUREMENT
            module.Measurements.Select(m => m.Name)
                .Should().BeEquivalentTo("array_s32", "untyped_sym");
            var array = module.Measurements.Single(m => m.Name == "array_s32");
            array.DataType.Should().Be(A2lDataType.SLONG);
            array.EcuAddress.Should().Be(0x1010UL);
            array.EcuAddressText.Should().Be("0x1010");
            array.CompuMethod.Should().Be("CM_DEFAULT");
            array.BodyTail.Should().Contain("MATRIX_DIM 2");

            var untyped = module.Measurements.Single(m => m.Name == "untyped_sym");
            untyped.DataType.Should().Be(A2lDataType.ULONG);
            untyped.EcuAddress.Should().Be(0x1030UL);
            untyped.CompuMethod.Should().Be("CM_DEFAULT");
            untyped.BodyTail.Should().BeNull();

            module.Characteristics.Should().NotContain(c => c.Name == "ptr_var");
            module.Measurements.Should().NotContain(m => m.Name == "ptr_var");

            module.CompuMethods.Should().ContainSingle();
            module.CompuMethods[0].Name.Should().Be("CM_DEFAULT");
            module.CompuMethods[0].ConversionType.Should().Be("LINEAR");
            module.CompuMethods[0].Conversion.Should().Be(new CoeffsLinearConversion(1.0, 0.0));
            module.RecordLayouts.Select(r => r.Name)
                .Should().BeEquivalentTo("Scalar_UWORD", "Scalar_SLONG", "Scalar_ULONG");
            var uwordLayout = module.RecordLayouts.Single(r => r.Name == "Scalar_UWORD");
            uwordLayout.Entries.Should().ContainSingle();
            uwordLayout.Entries[0].Should().Be(new RecordLayoutEntry(
                "FNC_VALUES", 1, "UWORD", "COLUMN_DIR", "DIRECT", null, null));
            new A2lValidator().Validate(doc).Should().NotContain(e => e.Severity == ErrorSeverity.Error);

            // 语义 emit 必须可被解析器无损读回：MATRIX_DIM 往返、CM_DEFAULT 恒等线性、0 Error。
            var text = new A2lDocumentWriter().EmitToString(doc);
            text.Should().Contain("MATRIX_DIM 2");
            text.Should().Contain("CM_DEFAULT");
            text.Should().Contain("COEFFS_LINEAR 1 0");
            var reparsed = Asap131Parser.ParseText(text);
            reparsed.Value.Should().NotBeNull();
            reparsed.Errors.Should().NotContain(e => e.Severity == ErrorSeverity.Error);
            new A2lValidator().Validate(reparsed.Value!)
                .Should().NotContain(e => e.Severity == ErrorSeverity.Error);
            reparsed.Value!.Modules[0].Measurements
                .Should().Contain(m => m.Name == "array_s32" && m.BodyTail != null &&
                                       m.BodyTail.Contains("MATRIX_DIM 2"));
            reparsed.Value!.Modules[0].CompuMethods.Single(c => c.Name == "CM_DEFAULT")
                .Conversion.Should().BeOfType<CoeffsLinearConversion>();
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void DwarfMode_CrossCuRefAddr_ResolvesTypeDefinedInAnotherCu()
    {
        // 真实 IAR ELF 的 DW_AT_type 用 ref_addr 指向另一 CU 的类型：服务必须把全部 unit 交给解析器。
        var elf = BuildSyntheticElf(
            new[] { ("cross_cu_float", 0x1000u, 4u) },
            debugInfo: BuildCrossCuDwarfInfo(),
            debugAbbrev: BuildCrossCuDwarfAbbrev());
        var path = WriteTempElf(elf);

        try
        {
            var doc = Asap2PackageApi.GenerateA2lFromElf(path);
            var ch = doc.Modules[0].Characteristics.Should().ContainSingle().Subject;
            ch.Name.Should().Be("cross_cu_float");
            ch.RecordLayout.Should().Be("Scalar_FLOAT32_IEEE");
        }
        finally
        {
            TryDelete(path);
        }
    }

    // ------------------------------------------------------------------
    // 合成 ELF + DWARF 夹具（仅测试用；真实 ELF 冒烟在 Task 6）
    // ------------------------------------------------------------------

    private static string WriteTempElf(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"a2l-editor-elf-gen-{Guid.NewGuid():N}.elf");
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

    // Minimal ELF32 LE image: sections 0=NULL, 1=.shstrtab, 2=.strtab, 3=.symtab, 4=.data,
    // then optional .debug_info / .debug_abbrev. All symbols are GLOBAL OBJECT in .data.
    private static byte[] BuildSyntheticElf(
        (string Name, uint Value, uint Size)[] symbols,
        byte[]? debugInfo = null,
        byte[]? debugAbbrev = null)
    {
        const ushort dataSectionIndex = 4;
        const int symEntrySize = 16;

        var strtab = new List<byte> { 0 };
        var symNameOffsets = new uint[symbols.Length];
        for (var i = 0; i < symbols.Length; i++)
        {
            symNameOffsets[i] = (uint)strtab.Count;
            strtab.AddRange(Encoding.ASCII.GetBytes(symbols[i].Name));
            strtab.Add(0);
        }

        var symtab = new byte[symEntrySize * (symbols.Length + 1)];
        for (var i = 0; i < symbols.Length; i++)
        {
            var off = symEntrySize * (i + 1);
            BinaryPrimitives.WriteUInt32LittleEndian(symtab.AsSpan(off), symNameOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(symtab.AsSpan(off + 4), symbols[i].Value);
            BinaryPrimitives.WriteUInt32LittleEndian(symtab.AsSpan(off + 8), symbols[i].Size);
            symtab[off + 12] = 0x11; // STB_GLOBAL(1) << 4 | STT_OBJECT(1)
            BinaryPrimitives.WriteUInt16LittleEndian(symtab.AsSpan(off + 14), dataSectionIndex);
        }

        var shstrtab = new List<byte> { 0 };
        uint AddShName(string name)
        {
            var offset = (uint)shstrtab.Count;
            shstrtab.AddRange(Encoding.ASCII.GetBytes(name));
            shstrtab.Add(0);
            return offset;
        }

        var nameShstrtab = AddShName(".shstrtab");
        var nameStrtab = AddShName(".strtab");
        var nameSymtab = AddShName(".symtab");
        var nameData = AddShName(".data");
        var hasInfo = debugInfo is { Length: > 0 };
        var hasAbbrev = debugAbbrev is { Length: > 0 };
        var nameInfo = hasInfo ? AddShName(".debug_info") : 0u;
        var nameAbbrev = hasAbbrev ? AddShName(".debug_abbrev") : 0u;

        var data = new byte[16];
        var sectionCount = 5 + (hasInfo ? 1 : 0) + (hasAbbrev ? 1 : 0);

        var cursor = 52;
        var shstrtabOffset = Align4(cursor);
        cursor = shstrtabOffset + shstrtab.Count;
        var strtabOffset = Align4(cursor);
        cursor = strtabOffset + strtab.Count;
        var symtabOffset = Align4(cursor);
        cursor = symtabOffset + symtab.Length;
        var dataOffset = Align4(cursor);
        cursor = dataOffset + data.Length;
        var infoOffset = 0;
        if (hasInfo)
        {
            infoOffset = Align4(cursor);
            cursor = infoOffset + debugInfo!.Length;
        }
        var abbrevOffset = 0;
        if (hasAbbrev)
        {
            abbrevOffset = Align4(cursor);
            cursor = abbrevOffset + debugAbbrev!.Length;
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
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), (uint)sectionHeadersOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(40), 52); // e_ehsize
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(46), 40); // e_shentsize
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(48), (ushort)sectionCount);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(50), 1); // e_shstrndx

        shstrtab.ToArray().CopyTo(file, shstrtabOffset);
        strtab.ToArray().CopyTo(file, strtabOffset);
        symtab.CopyTo(file, symtabOffset);
        data.CopyTo(file, dataOffset);
        if (hasInfo) debugInfo!.CopyTo(file, infoOffset);
        if (hasAbbrev) debugAbbrev!.CopyTo(file, abbrevOffset);

        WriteSectionHeader(1, nameShstrtab, 3, 0, (uint)shstrtabOffset, (uint)shstrtab.Count, 0, 0, 1, 0);
        WriteSectionHeader(2, nameStrtab, 3, 0, (uint)strtabOffset, (uint)strtab.Count, 0, 0, 1, 0);
        WriteSectionHeader(3, nameSymtab, 2, 0, (uint)symtabOffset, (uint)symtab.Length, 2, 1, 4, 16);
        WriteSectionHeader(4, nameData, 1, 3, (uint)dataOffset, (uint)data.Length, 0, 0, 4, 0);
        var nextSection = 5;
        if (hasInfo)
            WriteSectionHeader(nextSection++, nameInfo, 1, 0, (uint)infoOffset, (uint)debugInfo!.Length, 0, 0, 1, 0);
        if (hasAbbrev)
            WriteSectionHeader(nextSection, nameAbbrev, 1, 0, (uint)abbrevOffset, (uint)debugAbbrev!.Length, 0, 0, 1, 0);

        return file;

        static int Align4(int value) => (value + 3) & ~3;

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

    // DWARF4 abbrev（标准单零终止）：
    // 1 compile_unit(children), 2 base_type(name str, byte_size data1),
    // 3 variable(name str, type ref4), 4 array_type(children, type ref4),
    // 5 subrange_type(upper_bound data1), 6 pointer_type(byte_size data1)
    private static byte[] BuildDwarfAbbrev() => new byte[]
    {
        0x01, 0x11, 0x01, 0x00,
        0x02, 0x24, 0x00, 0x03, 0x08, 0x0b, 0x0b, 0x00,
        0x03, 0x34, 0x00, 0x03, 0x08, 0x49, 0x13, 0x00,
        0x04, 0x01, 0x01, 0x49, 0x13, 0x00,
        0x05, 0x21, 0x00, 0x2f, 0x0b, 0x00,
        0x06, 0x0f, 0x00, 0x0b, 0x0b, 0x00,
        0x00,
    };

    // 单个 CU：scalar_u16(uint16_t), array_s32(int32_t[2]), ptr_var(int32_t*)
    private static byte[] BuildDwarfInfo()
    {
        var body = new List<byte>();
        body.Add(0x01); // compile_unit 根 DIE（有子节点）
        var u16Offset = 11 + body.Count;
        body.Add(0x02); // base_type uint16_t
        AddAsciiZ(body, "uint16_t");
        body.Add(2);
        body.Add(0x03); // variable scalar_u16 -> uint16_t
        AddAsciiZ(body, "scalar_u16");
        AddU32(body, (uint)u16Offset);

        var s32Offset = 11 + body.Count;
        body.Add(0x02); // base_type int32_t
        AddAsciiZ(body, "int32_t");
        body.Add(4);

        var arrayOffset = 11 + body.Count;
        body.Add(0x04); // array_type int32_t
        AddU32(body, (uint)s32Offset);
        body.Add(0x05); // subrange upper_bound=1 → length 2
        body.Add(1);
        body.Add(0x00); // end array children

        body.Add(0x03); // variable array_s32 -> array
        AddAsciiZ(body, "array_s32");
        AddU32(body, (uint)arrayOffset);

        var ptrOffset = 11 + body.Count;
        body.Add(0x06); // pointer_type size 4
        body.Add(4);

        body.Add(0x03); // variable ptr_var -> pointer
        AddAsciiZ(body, "ptr_var");
        AddU32(body, (uint)ptrOffset);

        body.Add(0x00); // end compile_unit children

        var info = new List<byte>();
        AddU32(info, (uint)(7 + body.Count));
        AddU16(info, 4);
        AddU32(info, 0);
        info.Add(4);
        info.AddRange(body);
        return info.ToArray();

        static void AddAsciiZ(List<byte> target, string value)
        {
            target.AddRange(Encoding.ASCII.GetBytes(value));
            target.Add(0);
        }

        static void AddU16(List<byte> target, ushort value)
        {
            var buf = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(buf, value);
            target.AddRange(buf);
        }

        static void AddU32(List<byte> target, uint value)
        {
            var buf = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
            target.AddRange(buf);
        }
    }

    // 两个 CU：CU1 base_type(float)，CU2 variable "cross_cu_float" 用 ref_addr 绝对偏移 11 指向 CU1 的 base_type。
    // 标准单零终止 abbrev（真实 IAR 为双零，两个 reader 均支持）。
    private static byte[] BuildCrossCuDwarfAbbrev() => new byte[]
    {
        0x02, 0x24, 0x00, 0x03, 0x08, 0x0b, 0x0b, 0x00,
        0x03, 0x34, 0x00, 0x03, 0x08, 0x49, 0x10, 0x00,
        0x00,
    };

    private static byte[] BuildCrossCuDwarfInfo()
    {
        var body1 = new List<byte> { 0x02 };
        body1.AddRange(Encoding.ASCII.GetBytes("float"));
        body1.Add(0);
        body1.Add(4);
        var unit1 = BuildCu(body1);

        var body2 = new List<byte> { 0x03 };
        body2.AddRange(Encoding.ASCII.GetBytes("cross_cu_float"));
        body2.Add(0);
        var refAddr = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(refAddr, 11); // CU1 的 base_type DIE 在 .debug_info 的绝对偏移
        body2.AddRange(refAddr);
        var unit2 = BuildCu(body2);
        return unit1.Concat(unit2).ToArray();

        static byte[] BuildCu(List<byte> body)
        {
            var header = new byte[11];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), (uint)(7 + body.Count));
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 4);
            header[10] = 4;
            return header.Concat(body).ToArray();
        }
    }
}
