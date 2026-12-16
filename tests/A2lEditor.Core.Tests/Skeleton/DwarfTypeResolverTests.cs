using System.Text;
using A2lEditor.Core.Model;
using A2lEditor.Core.Skeleton;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class DwarfTypeResolverTests
{
    private const uint TagArrayType = 0x01;
    private const uint TagPointerType = 0x0f;
    private const uint TagStructureType = 0x13;
    private const uint TagTypedef = 0x16;
    private const uint TagSubrangeType = 0x21;
    private const uint TagBaseType = 0x24;
    private const uint TagConstType = 0x26;
    private const uint TagVariable = 0x34;
    private const uint TagVolatileType = 0x35;

    private const uint AttrName = 0x03;
    private const uint AttrByteSize = 0x0b;
    private const uint AttrUpperBound = 0x2f;
    private const uint AttrCount = 0x37;
    private const uint AttrType = 0x49;

    private const uint FormString = 0x08;
    private const uint FormData1 = 0x0b;
    private const uint FormStrp = 0x0e;
    private const uint FormUdata = 0x0f;
    private const uint FormRefAddr = 0x10;
    private const uint FormRef1 = 0x11;
    private const uint FormRef2 = 0x12;
    private const uint FormRef4 = 0x13;
    private const uint FormRef8 = 0x14;
    private const uint FormRefUdata = 0x15;

    [Theory]
    [InlineData("unsigned char", 1, A2lDataType.UBYTE)]
    [InlineData("unsigned short", 2, A2lDataType.UWORD)]
    [InlineData("float", 4, A2lDataType.FLOAT32_IEEE)]
    [InlineData("double", 8, A2lDataType.FLOAT64_IEEE)]
    [InlineData("bool", 1, A2lDataType.BOOLEAN)]
    [InlineData("some_vendor_name", 1, A2lDataType.UBYTE)]   // 退化
    [InlineData("some_vendor_name", 8, A2lDataType.SLONG)]   // 退化
    [InlineData("uchar", 1, A2lDataType.UBYTE)]
    [InlineData("uint8_t", 1, A2lDataType.UBYTE)]
    [InlineData("U8", 1, A2lDataType.UBYTE)]
    [InlineData("signed char", 1, A2lDataType.SBYTE)]
    [InlineData("char", 1, A2lDataType.SBYTE)]
    [InlineData("int8_t", 1, A2lDataType.SBYTE)]
    [InlineData("S8", 1, A2lDataType.SBYTE)]
    [InlineData("uint16_t", 2, A2lDataType.UWORD)]
    [InlineData("U16", 2, A2lDataType.UWORD)]
    [InlineData("short", 2, A2lDataType.SWORD)]
    [InlineData("int16_t", 2, A2lDataType.SWORD)]
    [InlineData("S16", 2, A2lDataType.SWORD)]
    [InlineData("unsigned int", 4, A2lDataType.ULONG)]
    [InlineData("unsigned long", 4, A2lDataType.ULONG)]
    [InlineData("uint32_t", 4, A2lDataType.ULONG)]
    [InlineData("U32", 4, A2lDataType.ULONG)]
    [InlineData("int", 4, A2lDataType.SLONG)]
    [InlineData("long", 4, A2lDataType.SLONG)]
    [InlineData("int32_t", 4, A2lDataType.SLONG)]
    [InlineData("S32", 4, A2lDataType.SLONG)]
    [InlineData("_Bool", 1, A2lDataType.BOOLEAN)]
    [InlineData("some_vendor_name", 2, A2lDataType.UWORD)]   // 退化
    [InlineData("some_vendor_name", 4, A2lDataType.ULONG)]   // 退化
    public void FromBaseTypeName_MapsOrDegrades(string name, int size, A2lDataType expected)
    {
        DwarfTypeResolver.FromBaseTypeName(name, size).Should().Be(expected);
    }

    [Fact]
    public void Resolve_VariableViaRef4_ResolvesBaseType()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("uint16_t");
        body.Data1(2);
        body.Die(2);
        body.String("value");
        body.TypeRef(FormRef4, baseOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);
        var resolved = ResolveVariable(unit, info);

        resolved.Should().Be(new ResolvedType(A2lDataType.UWORD, null));
        resolved.IsPointer.Should().BeFalse();
        resolved.ArrayLength.Should().BeNull();
    }

    [Fact]
    public void Resolve_TypedefChain_FollowsTypeReference()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)),
            Abbr(3, TagTypedef, false, (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("float");
        body.Data1(4);
        var typedefOffset = body.Offset;
        body.Die(3);
        body.TypeRef(FormRef4, baseOffset);
        body.Die(2);
        body.String("ratio");
        body.TypeRef(FormRef4, typedefOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.FLOAT32_IEEE, null));
    }

    [Fact]
    public void Resolve_ConstAndVolatile_AreTransparent()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)),
            Abbr(3, TagConstType, false, (AttrType, FormRef4)),
            Abbr(4, TagVolatileType, false, (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("uint32_t");
        body.Data1(4);
        var volatileOffset = body.Offset;
        body.Die(4);
        body.TypeRef(FormRef4, baseOffset);
        var constOffset = body.Offset;
        body.Die(3);
        body.TypeRef(FormRef4, volatileOffset);
        body.Die(2);
        body.String("counter");
        body.TypeRef(FormRef4, constOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.ULONG, null));
    }

    [Theory]
    [InlineData(FormRefAddr)]   // 整个 .debug_info 的绝对偏移
    [InlineData(FormRef1)]
    [InlineData(FormRef2)]
    [InlineData(FormRef4)]
    [InlineData(FormRef8)]
    [InlineData(FormRefUdata)]
    public void Resolve_AllTypeReferenceForms_ResolveTargetDie(uint form)
    {
        // 期望 FLOAT32_IEEE 而非 SLONG：变量 DIE 无 byte_size 时引用解析失败会退化到 Degraded(0)→SLONG，
        // 用 float 才能让任一引用 form 分支失效时测试变红。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, form)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("float");
        body.Data1(4);
        body.Die(2);
        body.String("v");
        body.TypeRef(form, baseOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.FLOAT32_IEEE, null));
    }

    [Fact]
    public void Resolve_RefAddr_IsAbsolute_NotRelativeToNonZeroUnitOffset()
    {
        // ref_addr 是全 .debug_info 绝对偏移：unit.Offset 非零时不能再叠加 unit.Offset。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRefAddr)));

        var first = new BodyBuilder();
        first.Die(1);
        first.String("int");
        first.Data1(4);
        var unit1 = first.ToUnit();

        var second = new BodyBuilder(unit1.Length);
        var baseOffset = second.Offset;
        second.Die(1);
        second.String("float");
        second.Data1(4);
        second.Die(2);
        second.String("v");
        second.TypeRef(FormRefAddr, baseOffset);
        var info = unit1.Concat(second.ToUnit()).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(2);
        units[1].Offset.Should().Be(unit1.Length);

        ResolveVariable(units[1], info).Should().Be(new ResolvedType(A2lDataType.FLOAT32_IEEE, null));
    }

    [Fact]
    public void Resolve_RefAddr_CrossUnit_ResolvesTypeInOtherUnit()
    {
        // 真实 IAR ELF：变量的 DW_AT_type(ref_addr) 指向另一 CU 的类型 DIE。
        // 多 CU 入口必须跨 CU 找到目标；单 CU 入口对其退化是已知行为。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRefAddr)));

        var typeUnit = new BodyBuilder();
        var floatOffset = typeUnit.Offset;
        typeUnit.Die(1);
        typeUnit.String("float");
        typeUnit.Data1(4);
        var unit1 = typeUnit.ToUnit();

        var varUnit = new BodyBuilder(unit1.Length);
        varUnit.Die(2);
        varUnit.String("v");
        varUnit.TypeRef(FormRefAddr, floatOffset);
        var info = unit1.Concat(varUnit.ToUnit()).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(2);

        DwarfTypeResolver.Resolve(units, units[1], units[1].Dies.Single(d => d.Tag == TagVariable), info)
            .Should().Be(new ResolvedType(A2lDataType.FLOAT32_IEEE, null));
    }

    [Fact]
    public void Resolve_RefAddr_CrossUnitTypedefChain_UsesTargetUnitForRelativeRefs()
    {
        // unit1: base_type float ← typedef MyFloat(ref4，相对 unit1)；unit2: var → ref_addr → typedef。
        // 跨 CU 后必须切回目标 DIE 所属 unit 解释 ref4；若仍用变量所在 unit 计算会找到错误偏移而退化。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagTypedef, false, (AttrName, FormString), (AttrType, FormRef4)),
            Abbr(3, TagVariable, false, (AttrName, FormString), (AttrType, FormRefAddr)));

        var typeUnit = new BodyBuilder();
        var floatOffset = typeUnit.Offset;
        typeUnit.Die(1);
        typeUnit.String("float");
        typeUnit.Data1(4);
        var typedefOffset = typeUnit.Offset;
        typeUnit.Die(2);
        typeUnit.String("MyFloat");
        typeUnit.TypeRef(FormRef4, floatOffset);
        var unit1 = typeUnit.ToUnit();

        var varUnit = new BodyBuilder(unit1.Length);
        varUnit.Die(3);
        varUnit.String("v");
        varUnit.TypeRef(FormRefAddr, typedefOffset);
        var info = unit1.Concat(varUnit.ToUnit()).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(2);

        DwarfTypeResolver.Resolve(units, units[1], units[1].Dies.Single(d => d.Tag == TagVariable), info)
            .Should().Be(new ResolvedType(A2lDataType.FLOAT32_IEEE, null));
    }

    [Fact]
    public void Resolve_RefAddr_CrossUnitArray_UsesTargetUnitForSubrangeChildren()
    {
        // unit1: unsigned short[6] 数组（subrange 是 unit1 里的子 DIE）；unit2: var → ref_addr → array。
        // 数组长度必须到目标 DIE 所属 unit 的子 DIE 列表中找。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagArrayType, true, (AttrType, FormRef4)),
            Abbr(3, TagSubrangeType, false, (AttrUpperBound, FormData1)),
            Abbr(4, TagVariable, false, (AttrName, FormString), (AttrType, FormRefAddr)));

        var typeUnit = new BodyBuilder();
        var baseOffset = typeUnit.Offset;
        typeUnit.Die(1);
        typeUnit.String("unsigned short");
        typeUnit.Data1(2);
        var arrayOffset = typeUnit.Offset;
        typeUnit.Die(2);
        typeUnit.TypeRef(FormRef4, baseOffset);
        typeUnit.Die(3);
        typeUnit.Data1(5); // upper_bound=5 → 长度 6
        typeUnit.EndChildren();
        var unit1 = typeUnit.ToUnit();

        var varUnit = new BodyBuilder(unit1.Length);
        varUnit.Die(4);
        varUnit.String("arr");
        varUnit.TypeRef(FormRefAddr, arrayOffset);
        var info = unit1.Concat(varUnit.ToUnit()).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(2);

        DwarfTypeResolver.Resolve(units, units[1], units[1].Dies.Single(d => d.Tag == TagVariable), info)
            .Should().Be(new ResolvedType(A2lDataType.UWORD, 6));
    }

    [Fact]
    public void Resolve_Ref4_IsRelativeToUnitOffset()
    {
        // 第二个 CU 起始偏移非 0：ref4 必须加 unit.Offset（CU 长度字段起点），不能按 unit.Offset + 11 或裸值查。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)));

        var first = new BodyBuilder();
        first.Die(1);
        first.String("int");
        first.Data1(4);
        var unit1 = first.ToUnit();

        var second = new BodyBuilder(unit1.Length);
        var baseOffset = second.Offset;
        second.Die(1);
        second.String("unsigned char");
        second.Data1(1);
        second.Die(2);
        second.String("flag");
        second.TypeRef(FormRef4, baseOffset);
        var info = unit1.Concat(second.ToUnit()).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(2);
        units[1].Offset.Should().Be(unit1.Length);

        ResolveVariable(units[1], info).Should().Be(new ResolvedType(A2lDataType.UBYTE, null));
    }

    [Fact]
    public void Resolve_DieOffset_PointsAtAbbrevCodeStart_EvenForMultiByteUleb()
    {
        var abbrev = BuildAbbrev(
            Abbr(200, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(1, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(200);
        body.String("int16_t");
        body.Data1(2);
        body.Die(1);
        body.String("v");
        body.TypeRef(FormRef4, baseOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);
        unit.Dies.Single(d => d.Tag == TagBaseType).Offset.Should().Be(baseOffset);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.SWORD, null));
    }

    [Fact]
    public void Resolve_ArrayType_UpperBound_ProducesArrayLength()
    {
        // DW_AT_upper_bound 是闭区间上界：int arr[10] 的 upper_bound = 9 → ArrayLength = 10。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)),
            Abbr(3, TagArrayType, true, (AttrType, FormRef4)),
            Abbr(4, TagSubrangeType, false, (AttrUpperBound, FormData1)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("unsigned char");
        body.Data1(1);
        var arrayOffset = body.Offset;
        body.Die(3);
        body.TypeRef(FormRef4, baseOffset);
        body.Die(4);
        body.Data1(9);
        body.EndChildren();
        body.Die(2);
        body.String("buf");
        body.TypeRef(FormRef4, arrayOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.UBYTE, 10));
    }

    [Fact]
    public void Resolve_ArrayType_Count_ProducesArrayLength()
    {
        // 元素类型经 typedef 穿透；子 range 用 DW_AT_count 直接给元素个数。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)),
            Abbr(3, TagTypedef, false, (AttrType, FormRef4)),
            Abbr(4, TagArrayType, true, (AttrType, FormRef4)),
            Abbr(5, TagSubrangeType, false, (AttrCount, FormUdata)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("double");
        body.Data1(8);
        var typedefOffset = body.Offset;
        body.Die(3);
        body.TypeRef(FormRef4, baseOffset);
        var arrayOffset = body.Offset;
        body.Die(4);
        body.TypeRef(FormRef4, typedefOffset);
        body.Die(5);
        body.Uleb(5);
        body.EndChildren();
        body.Die(2);
        body.String("samples");
        body.TypeRef(FormRef4, arrayOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.FLOAT64_IEEE, 5));
    }

    [Fact]
    public void Resolve_PointerType_MarksPointerAndReturnsUbyte()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)),
            Abbr(3, TagPointerType, false, (AttrType, FormRef4), (AttrByteSize, FormData1)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("char");
        body.Data1(1);
        var pointerOffset = body.Offset;
        body.Die(3);
        body.TypeRef(FormRef4, baseOffset);
        body.Data1(4);
        body.Die(2);
        body.String("ptr");
        body.TypeRef(FormRef4, pointerOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);
        var resolved = ResolveVariable(unit, info);

        resolved.Should().Be(new ResolvedType(A2lDataType.UBYTE, null, IsPointer: true));
    }

    [Fact]
    public void Resolve_NoTypeReference_DegradesByByteSize()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagVariable, false, (AttrName, FormString), (AttrByteSize, FormData1)));
        var body = new BodyBuilder();
        body.Die(1);
        body.String("raw");
        body.Data1(4);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.ULONG, null));
    }

    [Fact]
    public void Resolve_UnknownTypeTag_DegradesByByteSize()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagStructureType, false, (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var structOffset = body.Offset;
        body.Die(1);
        body.Data1(2);
        body.Die(2);
        body.String("packed");
        body.TypeRef(FormRef4, structOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.UWORD, null));
    }

    [Fact]
    public void Resolve_UnknownBaseTypeName_DegradesByByteSize()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var baseOffset = body.Offset;
        body.Die(1);
        body.String("my_vendor_wide_t");
        body.Data1(8);
        body.Die(2);
        body.String("vendor");
        body.TypeRef(FormRef4, baseOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.SLONG, null));
    }

    [Fact]
    public void Resolve_BaseTypeWithStrpName_DegradesByByteSize()
    {
        // DW_AT_name 为 DW_FORM_strp(0x0e) 时指向 .debug_str，首版没有该节缓冲；
        // 即使 .debug_info 里恰有同偏移的字符串 "float"，也只能按 byte_size 退化。
        var abbrev = BuildAbbrev(
            Abbr(1, TagBaseType, false, (AttrName, FormString), (AttrByteSize, FormData1)),
            Abbr(2, TagBaseType, false, (AttrName, FormStrp), (AttrByteSize, FormData1)));

        var first = new BodyBuilder();
        first.Die(1);
        var floatStringOffset = first.String("float");
        first.Data1(4);
        var unit1 = first.ToUnit();

        var second = new BodyBuilder(unit1.Length);
        second.Die(2);
        second.Data4((uint)floatStringOffset);
        second.Data1(8);
        var info = unit1.Concat(second.ToUnit()).ToArray();

        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(2);

        // base_type 本身是类型 DIE，直接解析（无 DW_AT_type 时按自身分派）。
        DwarfTypeResolver.Resolve(units[1], units[1].Dies[0], info)
            .Should().Be(new ResolvedType(A2lDataType.SLONG, null));
    }

    [Fact]
    public void Resolve_TypedefCycle_TerminatesAndDegrades()
    {
        var abbrev = BuildAbbrev(
            Abbr(1, TagTypedef, false, (AttrType, FormRef4), (AttrByteSize, FormData1)),
            Abbr(2, TagVariable, false, (AttrName, FormString), (AttrType, FormRef4)));
        var body = new BodyBuilder();
        var typedefOffset = body.Offset;
        body.Die(1);
        body.TypeRef(FormRef4, typedefOffset); // 自引用环：必须靠深度上限终止
        body.Data1(2);
        body.Die(2);
        body.String("loop");
        body.TypeRef(FormRef4, typedefOffset);

        var info = body.ToUnit();
        var unit = ParseSingleUnit(abbrev, info);

        ResolveVariable(unit, info).Should().Be(new ResolvedType(A2lDataType.UWORD, null));
    }

    private static ResolvedType ResolveVariable(DwarfUnit unit, byte[] info)
        => DwarfTypeResolver.Resolve(unit, unit.Dies.Single(d => d.Tag == TagVariable), info);

    private static DwarfUnit ParseSingleUnit(byte[] abbrev, byte[] info)
    {
        var units = ElfDwarfReader.ReadDebugInfo(info, abbrev);
        units.Should().HaveCount(1);
        return units[0];
    }

    private static (uint Code, uint Tag, bool HasChildren, (uint Attr, uint Form)[] Attrs) Abbr(
        uint code, uint tag, bool hasChildren, params (uint Attr, uint Form)[] attrs)
        => (code, tag, hasChildren, attrs);

    private static byte[] BuildAbbrev(
        params (uint Code, uint Tag, bool HasChildren, (uint Attr, uint Form)[] Attrs)[] entries)
    {
        var bytes = new List<byte>();
        foreach (var (code, tag, hasChildren, attrs) in entries)
        {
            bytes.AddRange(EncodeUleb(code));
            bytes.AddRange(EncodeUleb(tag));
            bytes.Add(hasChildren ? (byte)1 : (byte)0);
            foreach (var (attr, form) in attrs)
            {
                bytes.AddRange(EncodeUleb(attr));
                bytes.AddRange(EncodeUleb(form));
            }
            bytes.Add(0);
        }
        bytes.Add(0);
        return bytes.ToArray();
    }

    private static byte[] EncodeUleb(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var b = (byte)(value & 0x7f);
            value >>= 7;
            if (value != 0)
                b |= 0x80;
            bytes.Add(b);
        } while (value != 0);
        return bytes.ToArray();
    }

    // 测试用 DWARF CU 构造器：维护 body 字节与当前绝对偏移（11 字节 CU 头 + body），便于写 ref4 引用。
    private sealed class BodyBuilder
    {
        private readonly List<byte> _body = new();
        private readonly int _unitOffset;

        public BodyBuilder(int unitOffset = 0) => _unitOffset = unitOffset;

        public int Offset => _unitOffset + 11 + _body.Count;

        public void Die(uint code) => _body.AddRange(EncodeUleb(code));

        public void EndChildren() => _body.Add(0);

        public int String(string value)
        {
            var offset = Offset;
            foreach (var b in Encoding.ASCII.GetBytes(value))
                _body.Add(b);
            _body.Add(0);
            return offset;
        }

        public void Data1(byte value) => _body.Add(value);

        public void Data4(uint value) => _body.AddRange(BitConverter.GetBytes(value));

        public void Uleb(uint value) => _body.AddRange(EncodeUleb(value));

        // 按 DWARF form 写入类型引用：CU 相对 form 写 target - unitStart，ref_addr 写绝对偏移。
        public void TypeRef(uint form, int targetAbsoluteOffset)
        {
            var value = form == FormRefAddr
                ? (long)targetAbsoluteOffset
                : targetAbsoluteOffset - _unitOffset;
            switch (form)
            {
                case FormRefAddr:
                case FormRef4:
                    _body.AddRange(BitConverter.GetBytes(checked((uint)value)));
                    break;
                case FormRef1:
                    _body.Add(checked((byte)value));
                    break;
                case FormRef2:
                    _body.AddRange(BitConverter.GetBytes(checked((ushort)value)));
                    break;
                case FormRef8:
                    _body.AddRange(BitConverter.GetBytes((ulong)value));
                    break;
                case FormRefUdata:
                    _body.AddRange(EncodeUleb((ulong)value));
                    break;
                default:
                    throw new InvalidOperationException($"unsupported test reference form 0x{form:X}");
            }
        }

        public byte[] ToUnit(uint abbrevOffset = 0, byte addrSize = 4)
        {
            var body = _body.ToArray();
            var unit = new List<byte>(11 + body.Length);
            unit.AddRange(BitConverter.GetBytes((uint)(7 + body.Length)));
            unit.AddRange(BitConverter.GetBytes((ushort)4));
            unit.AddRange(BitConverter.GetBytes(abbrevOffset));
            unit.Add(addrSize);
            unit.AddRange(body);
            return unit.ToArray();
        }
    }
}
