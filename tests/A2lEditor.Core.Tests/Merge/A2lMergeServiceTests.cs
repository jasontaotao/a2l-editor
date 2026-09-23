using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Tests.Diff;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Merge;

public class A2lMergeServiceTests
{
    private readonly A2lMergeService _sut = new(new A2lDiffService());

    // ========================================================
    // Test 1: 相同文件 → merged ≈ baseline
    // ========================================================

    [Fact]
    public void Merge_IdenticalFiles_ReturnsOriginal()
    {
        var doc = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V") },
            compuMethods: new[] { DiffFixtures.Compu("CM1") });

        var result = _sut.Merge(doc, doc);

        result.MergedDocument.Should().NotBeNull();
        result.MergedDocument!.Modules[0]
            .Should().Be(doc.Modules[0]);
    }

    // ========================================================
    // Test 2: MEASUREMENT 改 ECU_ADDRESS
    // ========================================================

    [Fact]
    public void Merge_ModifiedMeasurement_AppliesChange()
    {
        var baseline = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x1000) });
        var modified = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x2000) });

        var result = _sut.Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        result.MergedDocument.Should().NotBeNull();
        result.MergedDocument!.Modules[0].Measurements[0]
            .EcuAddress.Should().Be(0x2000UL);
        // v0.21 C1: merge 产物必走 semantic emit
        result.MergedDocument!.HasSemanticEdits.Should().BeTrue();
    }

    // ========================================================
    // Test 3: 新增 MEASUREMENT
    // ========================================================

    [Fact]
    public void Merge_AddedMeasurement_IncludedInResult()
    {
        var baseline = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V") });
        var modified = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V"), DiffFixtures.Meas("I") });

        var result = _sut.Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        result.MergedDocument!.Modules[0].Measurements
            .Should().HaveCount(2);
        result.MergedDocument!.Modules[0].Measurements[1]
            .Name.Should().Be("I");
    }

    // ========================================================
    // Test 4: 删除的 block → baseline 版保留
    // ========================================================

    [Fact]
    public void Merge_RemovedBlock_KeptInBaseline()
    {
        var baseline = DiffFixtures.DocWith(
            characteristics: new[] { DiffFixtures.Char("C") });
        var modified = DiffFixtures.DocWith(
            characteristics: Array.Empty<A2lCharacteristic>());

        var result = _sut.Merge(baseline, modified);

        // two-way merge 不删除
        result.MergedDocument!.Modules[0].Characteristics
            .Should().Contain(c => c.Name == "C");
    }

    // ========================================================
    // Test 5: COMPU_METHOD 变化
    // ========================================================

    [Fact]
    public void Merge_ModifiedCompuMethod_AppliesChange()
    {
        var leftCm = new A2lCompuMethod("CM1", "desc", "LINEAR", "%.1", "V",
            new RatFuncConversion(1.0, 0.0, 0.0, 0.0, 0.0, 0.0), new LineRange(0, 0));
        var rightCm = new A2lCompuMethod("CM1", "desc", "LINEAR", "%.2", "mV",
            new RatFuncConversion(1.5, 0.0, 0.0, 0.0, 0.0, 0.0), new LineRange(0, 0));

        var baseline = DiffFixtures.DocWith(compuMethods: new[] { leftCm });
        var modified = DiffFixtures.DocWith(compuMethods: new[] { rightCm });

        var result = _sut.Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        var merged = result.MergedDocument!.Modules[0].CompuMethods[0];
        merged.Format.Should().Be("%.2");
        merged.Unit.Should().Be("mV");
        merged.Conversion.Should().Be(new RatFuncConversion(1.5, 0.0, 0.0, 0.0, 0.0, 0.0), "S1-T20：换算代数随块级合并整体采纳");
    }

    // ========================================================
    // Test 6: 新增模块
    // ========================================================

    [Fact]
    public void Merge_AddedModule_Included()
    {
        var modB = new A2lModule("B", "",
            Array.Empty<A2lMeasurement>(), Array.Empty<A2lCharacteristic>(),
            Array.Empty<A2lAxisPts>(), Array.Empty<A2lCompuMethod>(),
            Array.Empty<A2lRecordLayout>(), Array.Empty<A2lGroup>(), null,
            Array.Empty<A2lAxisDescr>(), Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(), Array.Empty<A2lAxisPtsX>(),
            new LineRange(0, 0));

        var baseline = DiffFixtures.DocWith(measurements: new[] { DiffFixtures.Meas("V") });
        var modified = new A2lDocument(A2lVersion.V1_31, "P", "", "", null,
            new[] { baseline.Modules[0], modB }, "", 0);

        var result = _sut.Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        result.MergedDocument!.Modules.Should().HaveCount(2);
        result.MergedDocument.Modules[1].Name.Should().Be("B");
    }

    // ========================================================
    // Test 7: 交互式合并 — 接受部分变更
    // ========================================================

    [Fact]
    public void Merge_WithAcceptedChanges_FiltersOutRejected()
    {
        var baseline = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V"), DiffFixtures.Meas("I") },
            characteristics: new[] { DiffFixtures.Char("C1") });
        var modified = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x2000), DiffFixtures.Meas("I", ecuAddress: 0x3000) },
            characteristics: new[] { DiffFixtures.Char("C1"), DiffFixtures.Char("C2") });

        // 只接受 MEASUREMENT V 和 CHARACTERISTIC C2（v0.21 B7: 键带 module 命名空间）
        var accepted = new HashSet<string>(StringComparer.Ordinal)
        {
            "TestModule:MEASUREMENT:V",
            "TestModule:CHARACTERISTIC:C2",
        };

        var result = _sut.Merge(baseline, modified, acceptedChanges: accepted);

        // V 的地址应变更（被接受），I 的地址不变（被拒绝）
        result.AppliedCount.Should().Be(2); // V 的修改 + C2 的新增
        result.MergedDocument.Should().NotBeNull();
        var merged = result.MergedDocument!.Modules[0];

        merged.Measurements.Should().HaveCount(2);
        merged.Measurements[0].Name.Should().Be("V");
        merged.Measurements[0].EcuAddress.Should().Be(0x2000); // accepted
        merged.Measurements[1].Name.Should().Be("I");
        merged.Measurements[1].EcuAddress.Should().Be(0x1000); // rejected, kept baseline

        merged.Characteristics.Should().HaveCount(2);
        merged.Characteristics[0].Name.Should().Be("C1"); // kept baseline
        merged.Characteristics[1].Name.Should().Be("C2"); // added from modified
    }

    [Fact]
    public void Merge_WithAllRejected_KeepsBaseline()
    {
        var baseline = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V") });
        var modified = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x2000) });

        var accepted = new HashSet<string>(StringComparer.Ordinal); // empty = reject all
        var result = _sut.Merge(baseline, modified, acceptedChanges: accepted);

        // 不应应用任何修改
        result.AppliedCount.Should().Be(0);
        result.MergedDocument!.Modules[0].Measurements[0].EcuAddress.Should().Be(0x1000);
    }

    // ========================================================
    // v0.21 B7: module 命名空间键 + MOD_PAR 门控
    // ========================================================

    private static A2lDocument TwoNamedModulesDoc(
        string modAName, ulong addrA, string modBName, ulong addrB)
    {
        var moduleA = DiffFixtures.DocWith().Modules[0] with
        {
            Name = modAName,
            Measurements = new[] { DiffFixtures.Meas("V", ecuAddress: addrA) },
        };
        var moduleB = DiffFixtures.DocWith().Modules[0] with
        {
            Name = modBName,
            Measurements = new[] { DiffFixtures.Meas("V", ecuAddress: addrB) },
        };
        return DiffFixtures.DocWith() with { Modules = new[] { moduleA, moduleB } };
    }

    [Fact]
    public void Merge_AcceptedChanges_ModuleScoped_OnlyAppliesToNamedModule()
    {
        var baseline = TwoNamedModulesDoc("A", 0x1000, "B", 0x1000);
        var modified = TwoNamedModulesDoc("A", 0x2000, "B", 0x3000);
        var accepted = new HashSet<string>(StringComparer.Ordinal) { "A:MEASUREMENT:V" };

        var result = _sut.Merge(baseline, modified, acceptedChanges: accepted);

        result.MergedDocument!.Modules.First(m => m.Name == "A").Measurements[0].EcuAddress
            .Should().Be(0x2000, "被接受的模块 A 变更生效");
        result.MergedDocument!.Modules.First(m => m.Name == "B").Measurements[0].EcuAddress
            .Should().Be(0x1000, "未接受的模块 B 同名变更不得被株连（v0.20 无命名空间会株连）");
    }

    [Fact]
    public void Merge_ModPar_Rejected_KeepsBaseline()
    {
        var baseline = DiffFixtures.DocWith(modPar: "old par");
        var modified = DiffFixtures.DocWith(modPar: "new par");
        var accepted = new HashSet<string>(StringComparer.Ordinal); // 空 = 全部拒绝

        var result = _sut.Merge(baseline, modified, acceptedChanges: accepted);

        result.MergedDocument!.Modules[0].ModPar.Should().Be("old par",
            "MOD_PAR 也受 acceptedChanges 门控（v0.20 无条件 compared-wins）");
    }
    // ========================================================
    // S1-T9 fix1: Diff 检出的 RefGroups 变化必须经 merge 存活
    // ========================================================

    [Fact]
    public void Merge_RefGroupsChange_AppliedFromModified()
    {
        A2lGroup GroupWithRefGroups(string name, params string[] refGroups) =>
            new(name, $"{name} desc", false,
                Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0),
                null, refGroups);

        var baseline = DiffFixtures.DocWith(groups: new[] { GroupWithRefGroups("G1", "S1") });
        var modified = DiffFixtures.DocWith(groups: new[] { GroupWithRefGroups("G1", "S1", "S2") });

        var result = _sut.Merge(baseline, modified);

        result.AppliedCount.Should().Be(1);
        result.MergedDocument!.Modules[0].Groups[0]
            .RefGroups.Should().Equal("S1", "S2");
    }
    // ========================================================
    // S1-fix5a F1: merge 产物必须继承 baseline 的编码/BOM 形态
    // （MergeApplyCommand 以 baseline 为落盘基准文件）
    // ========================================================

    [Fact]
    public void Merge_InheritsBaselineSourceEncodingAndBom()
    {
        var baseline = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V") })
            with { SourceEncoding = "utf-16le", SourceHasBom = true };
        var modified = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x2000) });

        var result = _sut.Merge(baseline, modified);

        result.MergedDocument!.SourceEncoding.Should().Be("utf-16le");
        result.MergedDocument!.SourceHasBom.Should().BeTrue();
    }}
