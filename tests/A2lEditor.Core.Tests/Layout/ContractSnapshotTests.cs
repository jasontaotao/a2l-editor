using System.IO;
using A2lEditor.Core;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Model;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Layout;

/// <summary>
/// S1-T23：契约快照（spec §5.3-5/§5.3-6）。快照字段值类型平铺——文件里的东西要能被
/// 三年前的读法读回来，多态判别符一旦改名就完蛋。spec 硬要求：只靠快照也能 Decode，
/// 采集适配性一律 None（只回放，不给能采集的假象）。
/// </summary>
public class ContractSnapshotTests
{
    private const string SamplePath = "samples/ConversionBaseline.a2l";

    private static A2lDocument Baseline() => A2lDocument.LoadFromFile(SamplePath);

    private static ContractSnapshot BuildBaseline() =>
        ContractSnapshotCodec.Build(Baseline(), AcquisitionPlan.Build(Baseline()));

    // ------------------------------------------------------------------
    // 往返 + 指纹
    // ------------------------------------------------------------------

    [Fact]
    public void Snapshot_RoundTrips_And_Carries_A2L_Fingerprint()
    {
        var s = BuildBaseline();
        var back = ContractSnapshotCodec.Decode(ContractSnapshotCodec.Encode(s));

        back.ContractSchemaVersion.Should().Be(1);
        back.A2lSha256.Should().Be(SampleFiles.Sha256(SamplePath));
        back.PackageVersion.Should().Be(Asap2PackageApi.PackageVersion);
        back.A2l.Should().Be(new A2lFingerprint(
            MeasurementCount: 4, CharacteristicCount: 4, AxisPtsCount: 1,
            CompuMethodCount: 5, BlockCount: 1),
            "指纹要能认出是哪一版映射（对象计数，不是行数）");
        // 快照 record（SnapshottedContract，无 Suitability）逐成员结构比较。
        back.Contracts.Should().BeEquivalentTo(s.Contracts, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Encode_Is_Deterministic_FixedIndent_WithSchemaVersion()
    {
        var json1 = ContractSnapshotCodec.Encode(BuildBaseline());
        var json2 = ContractSnapshotCodec.Encode(BuildBaseline());
        json1.Should().Be(json2, "同一 doc 两次 Encode 必须逐字节相同");
        json1.Should().Contain("\"contractSchemaVersion\": 1",
            "字段名写死（spec §5.3-5），从 1 起");
        json1.Should().NotContain("\t", "固定缩进，不吃环境的格式化配置");
    }

    [Fact]
    public void Snapshot_Enums_Encode_As_Strings_Never_Numbers()
    {
        // F1 修复（评审 Important）：JSON 枚举一律字符串形态——数字编码会被
        // 插入式枚举成员静默错义（T22 补 AccessInferred 已让数字漂过一次）。
        var json = ContractSnapshotCodec.Encode(BuildBaseline());
        json.Should().Contain("\"cause\": \"ConversionUnsupported\"",
            "TAB_INH 的归因 note 必须是字符串枚举");
        json.Should().Contain("\"cause\": \"AccessInferred\"");
        json.Should().NotMatchRegex("\"cause\":\\s*\\d", "绝不落数字");
    }
    [Fact]
    public void Snapshot_Import_Rejects_UnknownSchemaVersion()
    {
        var json = ContractSnapshotCodec.Encode(BuildBaseline());
        var future = json.Replace("\"contractSchemaVersion\": 1", "\"contractSchemaVersion\": 99");
        var act = () => ContractSnapshotCodec.Import(future);
        act.Should().Throw<FormatException>("旧读法遇到新版本必须响亮失败，不许猜");
    }

    // ------------------------------------------------------------------
    // spec §5.3-5 硬要求：只靠快照也能 Decode
    // ------------------------------------------------------------------

    [Fact]
    public void Snapshot_Alane_Decodes_WithoutTheA2L()
    {
        var json = ContractSnapshotCodec.Encode(BuildBaseline());
        var set = ContractSnapshotCodec.DecodeContracts(json);      // 不喂 A2L

        var scaled = set["ScaledFloat"];
        scaled.Decode(new byte[] { 0x64, 0, 0, 0 }).Should().BeApproximately(42.0, 1e-6);
        scaled.Unit.Should().Be("V");
        scaled.Format.Should().Be("%8.2");

        set.All.Any(c => c.Suitability.Routes != AcquisitionRoute.None).Should().BeFalse(
            "脱离 A2L 之后采集适配性无从判定，快照解出来的 contract 只能回放");
        set.All.Should().OnlyContain(c =>
            c.Suitability.Reasons.Any(r => r.Contains("Replay-only")),
            "“仅回放”必须显式说出口（spec §5.3-5）");
    }

    [Fact]
    public void Snapshot_Replay_Supports_Encode_And_TextTables()
    {
        var json = ContractSnapshotCodec.Encode(BuildBaseline());
        var set = ContractSnapshotCodec.DecodeContracts(json);

        // 换算反解不依赖 A2L：phys → raw 双向都要通
        var rat = set["LiveMeas"];
        var buf = new byte[1];
        rat.Encode(330.0 / 101.0, buf);
        buf[0].Should().Be(10);
        rat.Decode(buf).Should().BeApproximately(330.0 / 101.0, 1e-9);

        // TAB_VERB 文字表随快照平铺携带
        set["TextDisplay"].DecodeText(new byte[] { 2 }).Should().Be("discharge");
    }

    // ------------------------------------------------------------------
    // 值类型平铺：换算字段全部展开，判别符只是普通字符串
    // ------------------------------------------------------------------

    [Fact]
    public void Snapshot_Conversion_Is_Flat_NonPolymorphic()
    {
        var s = BuildBaseline();
        var rat = s.Contracts.Single(c => c.ObjectName == "LiveMeas").Conversion;
        rat.Kind.Should().Be("rat-func");
        rat.A.Should().Be(0); rat.B.Should().Be(1); rat.C.Should().Be(320);
        rat.D.Should().Be(0); rat.E.Should().Be(10); rat.F.Should().Be(1);
        rat.Formula.Should().BeNull();
        rat.Points.Should().BeNull();

        var tab = s.Contracts.Single(c => c.ObjectName == "TextDisplay").Conversion;
        tab.Kind.Should().Be("tab-verb");
        tab.Points.Should().Equal(new CompuAxisPoint(0, "idle"),
            new CompuAxisPoint(1, "charge"), new CompuAxisPoint(2, "discharge"));

        var unsup = s.Contracts.Single(c => c.ObjectName == "TabInhObj").Conversion;
        unsup.Kind.Should().Be("unsupported");
        unsup.Keyword.Should().Be("TAB_INH");
        unsup.RawBody.Should().NotBeNullOrEmpty();
    }

    // ------------------------------------------------------------------
    // 真机样本指纹：对象计数（965/1377/49/195，spec §4.6 普查口径）
    // ------------------------------------------------------------------

    [Fact]
    public void RealSample_Snapshot_Fingerprints_ObjectCounts_And_RoundTrips()
    {
        var doc = SampleFiles.LoadReal();
        var s = ContractSnapshotCodec.Build(doc, AcquisitionPlan.Build(doc));

        s.A2l.MeasurementCount.Should().Be(965);
        s.A2l.CharacteristicCount.Should().Be(1377);
        s.A2l.AxisPtsCount.Should().Be(49);
        s.A2l.CompuMethodCount.Should().Be(195);
        s.A2l.BlockCount.Should().Be(2763,
            "RECORD_LAYOUT 69 + GROUP 2691 + MEMORY_SEGMENT 1 + UnknownBlock 2（69/2691 是台账硬计数）");
        s.Contracts.Should().HaveCount(2391);
        s.A2lSha256.Should().NotBeEmpty();

        var back = ContractSnapshotCodec.DecodeContracts(ContractSnapshotCodec.Encode(s));
        back.All.Should().HaveCount(2391);
        back["B2V_ST1_ChgMode_P"].Decode(new byte[] { 3 }).Should().Be(3, "真机全是恒等换算");
    }

    // ------------------------------------------------------------------
    // Asap2PackageApi 门面（spec §3 决定 1：新能力挂门面）
    // ------------------------------------------------------------------

    [Fact]
    public void Package_Facade_ExportImport_Match_Codec()
    {
        var doc = Baseline();
        var snapshot = Asap2PackageApi.ExportSnapshot(doc, AcquisitionPlan.Build(doc));
        snapshot.Should().BeEquivalentTo(BuildBaseline(), o => o.WithStrictOrdering());

        var set = Asap2PackageApi.ImportSnapshot(ContractSnapshotCodec.Encode(snapshot));
        set["ScaledFloat"].ExtUpperLimit.Should().Be(60.0);
    }
}
