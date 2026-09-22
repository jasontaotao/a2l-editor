using A2lEditor.Core.IfData;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Layout;

/// <summary>
/// S1-T21 Step 2: 端到端断言（spec §11.5 四类 + double 拆段 + 字节序 + 双向换算）。
/// 真机样本（§5.4 基线）覆盖四类对象；人造样本（直接构模型 record）只补真机没有的
/// 分支：MSB_FIRST 大端、FORM/非恒等 RAT_FUNC 换算、TAB_VERB 文字表、>2 维 MAP、
/// Declared 访问声明（真机 CAL_ACCESS/READONLY 全 0，spec §5.5-2）。
/// </summary>
public class ValueContractTests
{
    // ------------------------------------------------------------------
    // 真机样本（§5.4 基线：MOD_COMMON MSB_LAST，协议层 MSB_FIRST——冲突组合）
    // ------------------------------------------------------------------

    private static A2lDocument RealDoc() => Samples.SampleFiles.LoadReal();

    [Fact]
    public void ContractSet_Covers_Every_Object_Of_The_Real_File()
    {
        var doc = RealDoc();
        var set = Asap2PackageApi.Contracts(doc);

        // brief 写 2342 = 965 MEASUREMENT + 1377 CHARACTERISTIC（spec §11.4 普计数）；
        // 合同类别枚举还含 AxisPts（49 个，spec §5.2/§11.5 第四类），全量 = 965+1377+49。
        set.All.Count.Should().Be(2391);
        set.All.Count(c => c.Category == A2lObjectCategory.Measurement).Should().Be(965);
        set.All.Count(c => c.Category == A2lObjectCategory.Characteristic).Should().Be(1377);
        set.All.Count(c => c.Category == A2lObjectCategory.AxisPts).Should().Be(49);
    }

    [Fact]
    public void Real_Sample_Is_All_Inferred_Access_Never_Silently_Writable()
    {
        // 真机 CAL_ACCESS/READONLY 全 0（spec §5.5-2）⇒ 全部按类别推断，
        // 且每条合同必须带 ValueNote 把"推断"说出口，不得静默当可写。
        var set = Asap2PackageApi.Contracts(RealDoc());
        set.All.Should().OnlyContain(c => c.AccessSource == AccessSource.InferredFromCategory);
        set.All.Should().OnlyContain(c =>
            c.Notes.Any(n => n.Cause == MissingCause.AccessInferred));
        set.All.Count(c => c.IsWritable).Should().Be(1377,
            "推断规则：标定量可写；测量量与轴量只读（spec §5.5-2）");
    }

    [Fact]
    public void Measurement_Contract_End_To_End_On_Real_File()
    {
        var doc = RealDoc();
        var m = doc.Modules.SelectMany(mod => mod.Measurements).First();
        var c = ValueContractFactory.For(doc, m);

        c.Category.Should().Be(A2lObjectCategory.Measurement);
        c.ObjectName.Should().Be(m.Name);
        c.CharacteristicKind.Should().BeNull();
        c.TotalByteLength.Should().Be(ByteLayout.SizeOf(m.DataType));
        c.Segments.Should().HaveCount(1);
        c.Segments[0].Address.Should().Be(m.EcuAddress);
        c.Segments[0].ByteLength.Should().Be(c.TotalByteLength);
        c.Segments[0].SourceOffset.Should().Be(0);
        c.BigEndian.Should().BeFalse("真机 MOD_COMMON 是 MSB_LAST（little-endian）");
        c.Comment.Should().Be(m.LongIdentifier, "值表本轮无数据源，注释原文照搬（§5.5-3）");

        // 双向往返（真机 RAT_FUNC 0 1 0 0 0 1：phys = raw）
        var buf = new byte[c.TotalByteLength];
        foreach (var raw in new double[] { 0, 1, 42, 255 })
        {
            c.Encode(raw, buf);
            c.Decode(buf).Should().BeApproximately(raw, 1e-6);
        }
    }

    [Fact]
    public void Value_Characteristic_Contract_End_To_End_On_Real_File()
    {
        var doc = RealDoc();
        var mod = doc.Modules[0];
        var ch = mod.Characteristics.First(x => x.Type == "VALUE");
        var c = ValueContractFactory.For(doc, ch);

        c.Category.Should().Be(A2lObjectCategory.Characteristic);
        c.CharacteristicKind.Should().Be("VALUE");
        c.Axis.Should().BeNull("VALUE 没有轴");
        var elem = ElementSize(doc, ch);
        c.TotalByteLength.Should().Be(elem);
        c.Segments.Should().HaveCount(1);
        c.Segments[0].Address.Should().Be(ch.EcuAddress!.Value);
        c.IsWritable.Should().BeTrue("按类别推断：标定量可写");
    }

    [Fact]
    public void Curve_Contract_End_To_End_On_Real_File()
    {
        var doc = RealDoc();
        var mod = doc.Modules[0];
        var ch = mod.Characteristics.First(x => x.Type == "CURVE");
        var c = ValueContractFactory.For(doc, ch);

        ch.AxisDescrs.Should().HaveCount(1);
        var axis = ch.AxisDescrs[0];
        var elem = ElementSize(doc, ch);
        c.TotalByteLength.Should().Be((int)axis.MaxNumberOfAxisPoints!.Value * elem,
            "CURVE = 轴点数 × 元素字节（长度来源 Task 9b 的 AXIS_DESCR）");
        c.Axis.Should().NotBeNull();
        c.Axis!.NumberOfPoints.Should().Be((uint)axis.MaxNumberOfAxisPoints!.Value);
        c.Axis.Deposit.Should().Be(axis.Deposit ?? "");
        c.Axis.AxisPtsRef.Should().Be(axis.AxisPtsRef);
        c.Segments.Should().HaveCount(1);
        c.Segments[0].ByteLength.Should().Be(c.TotalByteLength);
    }

    [Fact]
    public void Map_Contract_End_To_End_On_Real_File()
    {
        var doc = RealDoc();
        var mod = doc.Modules[0];
        var ch = mod.Characteristics.First(x => x.Type == "MAP");
        var c = ValueContractFactory.For(doc, ch);

        ch.AxisDescrs.Should().HaveCount(2);
        var elem = ElementSize(doc, ch);
        var expected = (int)ch.AxisDescrs[0].MaxNumberOfAxisPoints!.Value
                     * (int)ch.AxisDescrs[1].MaxNumberOfAxisPoints!.Value * elem;
        c.TotalByteLength.Should().Be(expected, "MAP = 两轴点数相乘 × 元素字节");
        c.TotalByteLength.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ValBlk_Contract_End_To_End_On_Real_File()
    {
        var doc = RealDoc();
        var mod = doc.Modules[0];
        var ch = mod.Characteristics.First(x => x.Type == "VAL_BLK");
        var c = ValueContractFactory.For(doc, ch);

        ch.MatrixDim.Should().NotBeNullOrEmpty("Task 9b：MATRIX_DIM 是 VAL_BLK 元素数的唯一来源");
        var elem = ElementSize(doc, ch);
        c.TotalByteLength.Should().Be((int)ch.MatrixDim![0] * elem, "VAL_BLK 看 MATRIX_DIM[0]");
    }

    [Fact]
    public void AxisPts_Contract_End_To_End_On_Real_File()
    {
        var doc = RealDoc();
        var mod = doc.Modules[0];
        var a = mod.AxisPts.First();
        var c = ValueContractFactory.For(doc, a);

        c.Category.Should().Be(A2lObjectCategory.AxisPts);
        var elem = ElementSize(doc, a.RecordLayout);
        c.TotalByteLength.Should().Be(a.NumberOfAxisPts!.Value * elem,
            "AXIS_PTS 轴对象自身占一段地址，长度 = 点数 × 元素字节");
        c.Segments.Should().HaveCount(1);
        c.Segments[0].Address.Should().Be(a.EcuAddress!.Value);
        c.IsWritable.Should().BeFalse("轴量按类别推断为只读（spec §5.5-2）");
    }

    [Fact]
    public void Small_Object_Is_Eligible_For_Daq_On_Real_File()
    {
        // T21 修复轮 F1：spec §11.5"两类判定各一条"的 true 侧——4 字节 ≤ MAX_ODT_ENTRY_SIZE=4
        // ⇒ 可进 DAQ、无须拆段。比较符回归（> 写成 >=）会在此被抓。
        var doc = RealDoc();
        var m = doc.Modules.SelectMany(mod => mod.Measurements)
            .First(x => x.DataType == A2lDataType.ULONG);
        var c = ValueContractFactory.For(doc, m);
        c.TotalByteLength.Should().Be(4);
        c.Suitability.MaxOdtEntrySizeDaq.Should().Be(4, "真机 DAQ 块实配 MAX_ODT_ENTRY_SIZE=4（Task 15 钉）");
        c.Suitability.EligibleForDaq.Should().BeTrue();
        c.Suitability.NeedsSplitAtDaqPacking.Should().BeFalse();
    }

    [Fact]
    public void Decode_Respects_MOD_COMMON_Byte_Order_Not_The_Protocol_Layer()
    {
        // 真机正是这种冲突组合（MOD_COMMON MSB_LAST、协议层 MSB_FIRST），
        // §4.7-a 的口径要靠这条钉住：解码只认 MOD_COMMON。
        var doc = RealDoc();
        doc.ModCommon!.ByteOrder.Should().Be(A2lByteOrder.MSB_LAST);
        doc.Modules[0].IfDataXcp!.ProtocolLayer!.ByteOrder.Should().Be(XcpByteOrder.MsbFirst);

        var m = doc.Modules.SelectMany(mod => mod.Measurements)
            .First(x => x.DataType == A2lDataType.UWORD);
        var c = ValueContractFactory.For(doc, m);
        c.BigEndian.Should().BeFalse();
        c.Decode(new byte[] { 0x21, 0x43 }).Should().Be(0x4321);
    }

    [Fact]
    public void Real_Object_Is_Reachable_By_Address_From_ContractSet()
    {
        var set = Asap2PackageApi.Contracts(RealDoc());
        var target = set.All.First(c => c.Segments.Count > 0);
        var hit = set.FragmentsAtAddress(target.Segments[0].Address);
        hit.Should().Contain(f => f.ObjectName == target.ObjectName);
        hit[0].Address.Should().Be(target.Segments[0].Address);
        hit[0].ByteLength.Should().Be(target.Segments[0].ByteLength);
    }

    [Fact]
    public void ContractSet_TryGet_Miss_False_With_Cause_Indexer_Throws()
    {
        var set = Asap2PackageApi.Contracts(RealDoc());
        set.TryGet("__no_such_object__", out var contract).Should().BeFalse();
        contract.Should().BeNull();
        set.MissingCauseOf("__no_such_object__").Should().Be(MissingCause.NotAcquired);

        var act = () => set["__no_such_object__"];
        act.Should().Throw<KeyNotFoundException>();

        set.TryGet(set.All[0].ObjectName, out var hit).Should().BeTrue();
        hit!.ObjectName.Should().Be(set.All[0].ObjectName);
    }

    // ------------------------------------------------------------------
    // 人造样本（直接构模型 record）：真机没有的分支，spec §5.4/§11.5 允许
    // ------------------------------------------------------------------

    private static readonly A2lRecordLayout RlF64 =
        new("RL_F64", new[] { new RecordLayoutEntry("FNC_VALUES", 0, "FLOAT64_IEEE", "COLUMN_DIR", "DIRECT", null, null) },
            new LineRange(1, 1));

    private static readonly A2lRecordLayout U16Layout =
        new("RL_U16", new[] { new RecordLayoutEntry("FNC_VALUES", 0, "UWORD", "COLUMN_DIR", "DIRECT", null, null) },
            new LineRange(1, 1));

    private static readonly A2lCompuMethod CmIdentical =
        new("CM_ID", "id", "IDENTICAL", "%d", "-", new IdenticalConversion(), new LineRange(1, 1));

    private static A2lCompuMethod Cm(string name, CompuConversion conversion) =>
        new(name, "d", "CONV", "%3.1", "-", conversion, new LineRange(1, 1));

    private static A2lModule MakeModule(
        A2lCompuMethod[]? compuMethods = null,
        A2lCharacteristic[]? characteristics = null,
        A2lMeasurement[]? measurements = null,
        A2lRecordLayout[]? layouts = null)
    {
        return new A2lModule("M", "m",
            measurements ?? Array.Empty<A2lMeasurement>(),
            characteristics ?? Array.Empty<A2lCharacteristic>(),
            Array.Empty<A2lAxisPts>(),
            compuMethods ?? new[] { CmIdentical },
            layouts ?? Array.Empty<A2lRecordLayout>(),
            Array.Empty<A2lGroup>(), null,
            Array.Empty<A2lAxisDescr>(), Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(), Array.Empty<A2lAxisPtsX>(),
            new LineRange(1, 1));
    }

    private static A2lDocument Doc(A2lByteOrder order, A2lModule module) =>
        new(A2lVersion.V1_6x, "P", "", "",
            new A2lModCommon("", order, null, null, null, new LineRange(1, 1)),
            new[] { module }, "", 1);

    private static A2lMeasurement Meas(string name, A2lDataType dt, string cm, ulong addr) =>
        new(name, "d", dt, cm, "0", "0", "0", "65535", addr, new LineRange(1, 1));

    private static A2lCharacteristic Char(
        string name, string type, string layout, ulong addr, string cm,
        uint[]? matrixDim = null, A2lAxisDescr[]? axes = null,
        IReadOnlyList<string>? tail = null)
    {
        return new A2lCharacteristic(name, "d", type, layout, addr, "0", "100", null, cm,
            new LineRange(1, 1),
            MatrixDim: matrixDim, AxisDescrs: axes, BodyTail: tail);
    }

    [Fact]
    public void Double_Characteristic_Is_Split_Into_Two_Odt_Eligible_Segments()
    {
        // MAX_ODT_ENTRY_SIZE_DAQ 缺省 4，FLOAT64 = 8 ⇒ 一个条目装不下（真机必然遇到的形态）。
        // 真机 DAQ 块的 MAX_ODT_ENTRY_SIZE 实配 = 4（Task 15 钉过），此处无 IF_DATA 走缺省。
        var mod = MakeModule(
            characteristics: new[] { Char("C_F64", "VALUE", "RL_F64", 0x1000, "CM_ID") },
            layouts: new[] { RlF64 });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);

        c.TotalByteLength.Should().Be(8);
        c.Segments.Should().HaveCount(1);                       // 内存里仍是一段连续 8 字节
        c.Suitability.NeedsSplitAtDaqPacking.Should().BeTrue(); // 但打包必须拆两条目（Task 22）
        c.Suitability.EligibleForDaq.Should().BeFalse();
        var raw = new byte[] { 0x40, 0x24, 0, 0, 0, 0, 0, 0 };  // 10.0 big-endian（brief 里 0..0x24,0x40 实为 little-endian，注释笔误，已按真字节序纠正）
        c.Decode(raw).Should().Be(10.0);
    }

    [Fact]
    public void Encode_Is_Inverse_Of_Decode_For_RatFunc_And_Form()
    {
        // 非恒等 RAT_FUNC：phys = raw/10（COEFFS 0 1 0 0 0 10，ASAP2 标准序——T20 裁决）
        // 与 FORM：phys = raw/10，两条双向都验。
        var rat = Cm("CM_SLASH10", new RatFuncConversion(0, 1, 0, 0, 0, 10));
        var form = Cm("CM_FORM10", new FormConversion("%f / 10"));
        foreach (var method in new[] { rat, form })
        {
            var mod = MakeModule(
                compuMethods: new[] { CmIdentical, method },
                characteristics: new[] { Char("C", "VALUE", "RL_U16", 0x1000, method.Name) },
                layouts: new[] { U16Layout });
            var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
            var contract = ValueContractFactory.For(doc, mod.Characteristics[0]);
            foreach (var raw in new double[] { 0, 1, 255, 4095 })
            {
                var buf = new byte[contract.TotalByteLength];
                contract.Encode(raw, buf);
                contract.Decode(buf).Should().BeApproximately(raw, 1e-6);
            }
        }
    }

    [Fact]
    public void Form_Exception_Becomes_ConversionUnsupported_Never_Fake_Zero()
    {
        // T20 parked 承接：FORM 求值器不支持的公式在合同上留 note，
        // Decode 抛 ConversionUnsupported 语义的 DecodeException——绝不返回 0。
        var mod = MakeModule(
            compuMethods: new[] { CmIdentical, Cm("CM_BAD", new FormConversion("sin(%f)")) },
            characteristics: new[] { Char("C", "VALUE", "RL_U16", 0x1000, "CM_BAD") },
            layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);

        c.Notes.Should().Contain(n => n.Cause == MissingCause.ConversionUnsupported);
        var act = () => c.Decode(new byte[] { 1, 0 });
        act.Should().Throw<DecodeException>().Which.Cause.Should().Be(MissingCause.ConversionUnsupported);
    }

    [Fact]
    public void Unsupported_Conversion_Never_Decodes_To_Zero()
    {
        var mod = MakeModule(
            compuMethods: new[] { CmIdentical, Cm("CM_X", new UnsupportedConversion("TAB_INH", "2 0 1")) },
            characteristics: new[] { Char("C", "VALUE", "RL_U16", 0x1000, "CM_X") },
            layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);
        var act = () => c.Decode(new byte[] { 1, 0 });
        act.Should().Throw<DecodeException>().Which.Cause.Should().Be(MissingCause.ConversionUnsupported);
        var enc = () => c.Encode(1.0, new byte[2]);
        enc.Should().Throw<DecodeException>();
    }

    [Fact]
    public void TabVerb_DecodeText_Maps_Exact_Hits_And_Never_Invents_Values()
    {
        var table = new TabVerbConversion(false, new[]
        {
            new CompuAxisPoint(0, "OFF"), new CompuAxisPoint(1, "ON"),
        }, false);
        var mod = MakeModule(
            compuMethods: new[] { CmIdentical, Cm("CM_TAB", table) },
            characteristics: new[] { Char("C", "VALUE", "RL_U16", 0x1000, "CM_TAB") },
            layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);

        c.DecodeText(new byte[] { 0, 1 }).Should().Be("ON");
        var miss = () => c.DecodeText(new byte[] { 0, 7 });
        miss.Should().Throw<DecodeException>().Which.Cause.Should().Be(MissingCause.ConversionUnsupported);
        var numeric = () => c.Decode(new byte[] { 0, 1 });
        numeric.Should().Throw<DecodeException>();
    }

    [Fact]
    public void Over_Two_Dimensional_Map_Reports_Note_And_Does_Not_Guess_Length()
    {
        var axis = new A2lAxisDescr("CURVE", "in", "CM_ID", 3, "0", "10", new LineRange(1, 1),
            Deposit: "SHORT", AxisPtsRef: null, Format: null);
        var mod = MakeModule(
            characteristics: new[] { Char("C", "MAP", "RL_U16", 0x1000, "CM_ID", axes: new[] { axis, axis, axis }) },
            layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);

        c.TotalByteLength.Should().Be(0);
        c.Segments.Should().BeEmpty();
        c.Notes.Should().Contain(n => n.Cause == MissingCause.SegmentMissing
            && n.Message.Contains("维", StringComparison.Ordinal));
    }

    [Fact]
    public void Declared_Access_Recognizes_Both_SPELLINGS_With_And_Without_Underscore()
    {
        // T11b parked 承接：READONLY（brief/模型拼写）与 READ_ONLY（ASAP2 规范拼写）
        // 是同一别名的两种写法，接 Declared 时统一识别。
        foreach (var spelling in new[] { "READONLY", "READ_ONLY" })
        {
            var mod = MakeModule(
                characteristics: new[] { Char("C", "VALUE", "RL_U16", 0x1000, "CM_ID", tail: new[] { spelling }) },
                layouts: new[] { U16Layout });
            var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
            var c = ValueContractFactory.For(doc, mod.Characteristics[0]);
            c.AccessSource.Should().Be(AccessSource.Declared);
            c.IsWritable.Should().BeFalse();
            c.Notes.Should().Contain(n => n.Message.Contains(spelling, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Measurement_Declared_ReadOnly_Is_Not_Writable()
    {
        var mod = MakeModule(
            measurements: new[] { Meas("M_RO", A2lDataType.UWORD, "CM_ID", 0x2000) with { IsReadOnly = true } },
            layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Measurements[0]);
        c.AccessSource.Should().Be(AccessSource.Declared);
        c.IsWritable.Should().BeFalse();
    }

    [Fact]
    public void Measurement_Write_No_Access_Is_Declared_Not_Inferred()
    {
        // T21 修复轮 F3：测量量路径也要识别 WRITE_NO_ACCESS——否则 AccessSource 错档
        // 为 InferredFromCategory，归因说谎（IsWritable 结果碰巧不变，但 note 文本错）。
        var mod = MakeModule(
            measurements: new[] { Meas("M_WNA", A2lDataType.UWORD, "CM_ID", 0x2000) with { BodyTail = "WRITE_NO_ACCESS" } },
            layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Measurements[0]);
        c.AccessSource.Should().Be(AccessSource.Declared);
        c.IsWritable.Should().BeFalse();
        c.Notes.Should().Contain(n => n.Message.Contains("declared read-only", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_Address_Is_Reported_As_SegmentMissing_Not_Zero_Filled()
    {
        var ch = new A2lCharacteristic("C", "d", "VALUE", "RL_U16", null, "0", "100", null, "CM_ID",
            new LineRange(1, 1));
        var mod = MakeModule(characteristics: new[] { ch }, layouts: new[] { U16Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);
        c.Segments.Should().BeEmpty();
        c.Notes.Should().Contain(n => n.Cause == MissingCause.SegmentMissing);
    }

    [Fact]
    public void FragmentsAt_Index_Is_Declared_For_Task_22()
    {
        // PID+ODT+条目序号反查索引的实现在 Task 22（DAQ 打包知识在那边）；
        // 本任务先把接口立起来，返回空集不抛。
        var set = Asap2PackageApi.Contracts(RealDoc());
        set.FragmentsAt(0, 0, 0).Should().BeEmpty();
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private static int ElementSize(A2lDocument doc, A2lCharacteristic ch) =>
        ElementSize(doc, ch.RecordLayout);

    private static int ElementSize(A2lDocument doc, string layoutName)
    {
        // 与工厂同口径：RECORD_LAYOUT 跨全模块解析（真机对象与布局可能不同模块）。
        var layout = doc.Modules.SelectMany(m => m.RecordLayouts)
            .First(l => string.Equals(l.Name, layoutName, StringComparison.OrdinalIgnoreCase));
        var entry = layout.Entries.First(e =>
            string.Equals(e.Keyword, "FNC_VALUES", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Keyword, "AXIS_PTS_X", StringComparison.OrdinalIgnoreCase));
        return ByteLayout.SizeOf(Enum.Parse<A2lDataType>(entry.DataType, true));
    }
}




