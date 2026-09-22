using System.Linq;
using A2lEditor.Core;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Layout;

/// <summary>
/// S1-T22: 反查索引（PID+ODT+条目 / 地址→段归属，spec §5.3-2）+ 获取方式适配性
/// 续形（Routes/Reasons，spec §5.3-4/§11.5）。真机锚点：DAQ_LIST FIRST_PID=0x00
/// （a2l 794）、B2V_ST1_ChgMode_P @0x20019CB2（a2l 1845）。
/// brief 自相矛盾裁决（主控）：BitFieldReadWholeByteThenMask 测试删除——接口注释已
/// 撤该字段（真机 BIT_MASK 0 处、ValueContract 无位域成员，spec §5.6 判据 3 的
/// 无来源占位字段），以接口注释为准。
/// </summary>
public class AcquisitionPlanTests
{
    private static A2lDocument RealDoc() => SampleFiles.LoadReal();

    // ------------------------------------------------------------------
    // 两张索引（spec §5.3-2）
    // ------------------------------------------------------------------

    [Fact]
    public void Triple_Resolves_Real_First_Entry_With_FirstPid_Zero()
    {
        // 真机 DAQ_LIST FIRST_PID=0x00（a2l 794）+ 表 STATIC 未预定义 ⇒ 占位口径：
        // 从 FIRST_PID 起按文档对象顺序编号（ODT 固定 0），S2 拿到真实映射后整体替换。
        var plan = AcquisitionPlan.Build(RealDoc());
        var expected = plan.Contracts.All.First(c => c.Segments.Count > 0).ObjectName;

        plan.TryResolve(0, 0, 0, out var first).Should().BeTrue();
        first.Should().ContainSingle();
        first[0].ObjectName.Should().Be(expected);
        first[0].Address.Should().Be(plan.Contracts[expected].Segments[0].Address);

        // XCP PID 规则：ODT 0 的条目 k 占 PID = FIRST_PID + k（与从机打包一致）
        plan.TryResolve(1, 0, 1, out var second).Should().BeTrue();
        second[0].ObjectName.Should().NotBe(expected, "条目序号递进对应不同对象");
        plan.TryResolve(0, 0, 1, out _).Should().BeFalse("(pid=0, entry=1) 不是 XCP 合法编号组合");
    }

    [Fact]
    public void Address_Lookup_Returns_The_Owning_Contract()
    {
        // Trace 叠加显示要用（brief 锚点：VALUE 0x20019CB2 Scalar_UBYTE）
        var plan = AcquisitionPlan.Build(RealDoc());
        plan.TryResolveByAddress(0x20019CB2, out var fragments).Should().BeTrue();
        fragments.Should().ContainSingle();
        fragments[0].ObjectName.Should().Be("B2V_ST1_ChgMode_P");
        fragments[0].ByteLength.Should().Be(1);
    }

    [Fact]
    public void Address_Overlap_Returns_All_Fragments_Never_Guesses()
    {
        // 地址重叠命中多个时全部返回不猜（brief Step 3 / T18 parked 承接：
        // 歧义在 AcquisitionPlan 层统一暴露，不引入 TryTranslate 新异常出口）
        var mod = MakeModule(measurements: new[]
        {
            Meas("M_A", A2lDataType.UWORD, "CM_ID", 0x1000),
            Meas("M_B", A2lDataType.UWORD, "CM_ID", 0x1000),
        });
        var plan = AcquisitionPlan.Build(Doc(A2lByteOrder.MSB_LAST, mod));

        plan.TryResolveByAddress(0x1000, out var hits).Should().BeTrue();
        hits.Select(f => f.ObjectName).Should().Equal("M_A", "M_B");

        plan.TryResolveByAddress(0x1001, out hits).Should().BeTrue();
        hits.Should().HaveCount(2, "段内的每个字节都归属两个对象");

        plan.TryResolveByAddress(0x1002, out _).Should().BeFalse("半开区间 [addr, addr+len) 外不命中");
    }

    [Fact]
    public void Unknown_Address_Returns_False_With_Empty_Fragments()
    {
        var plan = AcquisitionPlan.Build(RealDoc());
        plan.TryResolveByAddress(0x7FFF_FFFF, out var fragments).Should().BeFalse();
        fragments.Should().BeEmpty();
    }

    [Fact]
    public void All_Contains_Every_Locatable_Segment()
    {
        var plan = AcquisitionPlan.Build(RealDoc());
        plan.All.Should().HaveCount(plan.Contracts.All.Sum(c => c.Segments.Count));
    }

    // ------------------------------------------------------------------
    // 获取方式适配性续形（spec §5.3-4 / §11.5 两类判定各一条）
    // ------------------------------------------------------------------

    [Fact]
    public void Eight_Byte_Value_Needs_Split_And_States_The_Limit()
    {
        var mod = MakeModule(
            characteristics: new[] { Char("C_F64", "VALUE", "RL_F64", 0x1000, "CM_ID") },
            layouts: new[] { F64Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);
        var s = c.Suitability;

        s.NeedsSplitAtDaqPacking.Should().BeTrue();
        s.EligibleForDaq.Should().BeFalse();
        s.Routes.Should().NotHaveFlag(AcquisitionRoute.Daq);
        s.Routes.Should().HaveFlag(AcquisitionRoute.Polling, "ECU_ADDRESS 已定位，SHORT_UPLOAD 可用");
        s.Reasons.Should().Contain(r => r.Contains("MAX_ODT_ENTRY_SIZE_DAQ=4"));
    }

    [Fact]
    public void One_Byte_Aligned_Value_Is_Daq_Eligible()
    {
        var doc = RealDoc();
        var c = ValueContractFactory.For(doc,
            doc.Modules[0].Characteristics.First(x => x.Name == "B2V_ST1_ChgMode_P"));
        c.Suitability.Routes.Should().HaveFlag(AcquisitionRoute.Daq);
        c.Suitability.NeedsSplitAtDaqPacking.Should().BeFalse();
        c.Suitability.Reasons.Should().Contain(r => r.Contains("MAX_ODT_ENTRY_SIZE_DAQ=4"));
    }

    [Fact]
    public void Missing_Address_Object_Gets_No_Routes_And_Says_Why()
    {
        // ECU_ADDRESS 缺失（0x0 无原文，Task 12 口径）⇒ 无段无路由，原因要说出口
        var ch = new A2lCharacteristic("C_NOADDR", "d", "VALUE", "RL_F64", null,
            "0", "100", null, "CM_ID", new LineRange(1, 1));
        var mod = MakeModule(characteristics: new[] { ch }, layouts: new[] { F64Layout });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Characteristics[0]);

        c.Segments.Should().BeEmpty();
        c.Suitability.Routes.Should().Be(AcquisitionRoute.None);
        c.Suitability.Reasons.Should().Contain(r => r.Contains("Polling unavailable"));
    }

    // ------------------------------------------------------------------
    // T18/T21 parked 承接
    // ------------------------------------------------------------------

    [Fact]
    public void Multi_Module_Pid_Collision_Fails_Loud_With_Location()
    {
        // T22 修复轮 F1：占位编号是 per-module FIRST_PID 基址——两个模块同 FIRST_PID
        // （缺省 0）⇒ 全局字典撞键，解析期 fail-loud（§4.8：宁可炸在解析期，
        // 也不让 TryResolve 静默消歧失败）。消息必须带 PID 与模块名便于定位。
        var m1 = MakeModule(measurements: new[] { Meas("M1_OBJ", A2lDataType.UWORD, "CM_ID", 0x1000) });
        var m2 = MakeModule(measurements: new[] { Meas("M2_OBJ", A2lDataType.UWORD, "CM_ID", 0x2000) })
            with { Name = "M2" };
        var doc = Doc(A2lByteOrder.MSB_LAST, m1) with { Modules = new[] { m1, m2 } };

        var ex = Assert.Throws<InvalidOperationException>(() => AcquisitionPlan.Build(doc));
        ex.Message.Should().Contain("collision").And.Contain("PID=0").And.Contain("M2");
    }

    [Fact]
    public void Mapping_Overflow_64Bit_Is_Reported_And_Translation_Refuses()
    {
        // T18 parked：基址+长度溢出 64 位的病态映射——解析期报提醒（§4.8 不说谎），
        // TryTranslate 拒绝翻译（模型原样保留，不裁剪不改写）
        const string a2l = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin SEGMENT\n 0x00 0x02 0x00 0x00 0x00\n" +
            " /begin ADDRESS_MAPPING\n 0xFFFFFFFFFFFFFFFF 0xFFFFFFFFFFFFFFFF 0x10\n /end ADDRESS_MAPPING\n" +
            "/end SEGMENT\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var doc = Asap131Parser.ParseText(a2l).Value!;

        var notes = Asap2PackageApi.CollectCrossChecks(doc);
        notes.Should().Contain(n => n.Kind == CrossCheckKind.AddressMappingOverflow &&
            n.Severity == ErrorSeverity.Warning);
        // T22 修复轮 F2：本样本的 SEGMENT 在模块级（声明层、不进翻译）——
        // 措辞必须是 "excluded from translation coverage"，不说 "translation refuses"。
        notes.Single(n => n.Kind == CrossCheckKind.AddressMappingOverflow).Message
            .Should().Contain("excluded from translation coverage");
        XcpAddressMap.TryTranslate(doc, 0xFFFFFFFFFFFFFFFF, out _).Should().BeFalse();

        // 真机映射（0x20015F00 + 0x8000）不触发
        Asap2PackageApi.CollectCrossChecks(RealDoc())
            .Should().NotContain(n => n.Kind == CrossCheckKind.AddressMappingOverflow);
    }

    [Fact]
    public void Inferred_Access_Notes_Are_Not_AccessBlocked()
    {
        // T21 F4 承接：推断 note 与"访问被挡"分 cause，UI 按 AccessBlocked 过滤不再全命中
        var set = Asap2PackageApi.Contracts(RealDoc());
        set.All.Should().OnlyContain(c => c.Notes.Any(n => n.Cause == MissingCause.AccessInferred));
        set.All.Should().NotContain(c => c.Notes.Any(n => n.Cause == MissingCause.AccessBlocked),
            "真机无声明访问权，AccessBlocked 只留给 Declared 路径");

        var mod = MakeModule(measurements: new[]
        {
            Meas("M_RO", A2lDataType.UWORD, "CM_ID", 0x2000) with { BodyTail = "READONLY" },
        });
        var doc = Doc(A2lByteOrder.MSB_FIRST, mod);
        var c = ValueContractFactory.For(doc, mod.Measurements[0]);
        c.IsWritable.Should().BeFalse();
        c.Notes.Should().Contain(n => n.Cause == MissingCause.AccessBlocked,
            "Declared 只读仍是'被挡'，不改口径");
    }

    // ------------------------------------------------------------------
    // helpers（与 ValueContractTests 同口径的模型构造）
    // ------------------------------------------------------------------

    private static readonly A2lRecordLayout F64Layout =
        new("RL_F64", new[] { new RecordLayoutEntry("FNC_VALUES", 0, "FLOAT64_IEEE", "COLUMN_DIR", "DIRECT", null, null) },
            new LineRange(1, 1));

    private static A2lCompuMethod CmIdentical =>
        new("CM_ID", "id", "IDENTICAL", "%d", "-", new IdenticalConversion(), new LineRange(1, 1));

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
        string name, string type, string layout, ulong addr, string cm) =>
        new(name, "d", type, layout, addr, "0", "100", null, cm, new LineRange(1, 1));
}
