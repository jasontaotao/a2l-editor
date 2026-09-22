using A2lEditor.Core.Diff;
using A2lEditor.Core.Model;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Diff;

public class A2lDiffServiceTests
{
    private readonly A2lDiffService _sut = new();

    // ========================================================
    // Test 1: 相同文件 → 全部 Unchanged
    // ========================================================

    [Fact]
    public void DiffDocuments_IdenticalFiles_AllUnchanged()
    {
        var doc = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V") },
            characteristics: new[] { DiffFixtures.Char("C") });

        var report = _sut.DiffDocuments(doc, doc);

        report.Kind.Should().Be(DiffKind.Unchanged);
        report.HasChanges.Should().BeFalse();
        report.TotalAdded.Should().Be(0);
        report.TotalRemoved.Should().Be(0);
        report.TotalModified.Should().Be(0);
        report.DocumentChanges.Should().BeEmpty();
        report.ModuleDiffs.Should().ContainSingle()
            .Which.Kind.Should().Be(DiffKind.Unchanged);
    }

    // ========================================================
    // Test 2: MEASUREMENT ECU_ADDRESS 变化
    // ========================================================

    [Fact]
    public void DiffDocuments_DifferentMeasurementEcuAddress_DetectsModification()
    {
        var left = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x1000) });
        var right = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V", ecuAddress: 0x2000) });

        var report = _sut.DiffDocuments(left, right);

        report.Kind.Should().Be(DiffKind.Modified);
        report.TotalModified.Should().Be(1);
        var measDiff = report.ModuleDiffs[0].MeasurementDiffs[0];
        measDiff.Kind.Should().Be(DiffKind.Modified);
        measDiff.BlockName.Should().Be("V");
        measDiff.BlockType.Should().Be("MEASUREMENT");
        measDiff.FieldChanges.Should().Contain(fc =>
            fc.FieldName == "EcuAddress" &&
            fc.OldValue == "0x1000" &&
            fc.NewValue == "0x2000");
    }

    // ========================================================
    // Test 3: 新增 MEASUREMENT
    // ========================================================

    [Fact]
    public void DiffDocuments_AddedMeasurement_DetectsAdded()
    {
        var left = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V") });
        var right = DiffFixtures.DocWith(
            measurements: new[] { DiffFixtures.Meas("V"), DiffFixtures.Meas("I") });

        var report = _sut.DiffDocuments(left, right);

        report.TotalAdded.Should().Be(1);
        var added = report.ModuleDiffs[0].MeasurementDiffs
            .Single(b => b.Kind == DiffKind.Added);
        added.BlockName.Should().Be("I");
        added.BlockType.Should().Be("MEASUREMENT");
    }

    // ========================================================
    // Test 4: 删除 CHARACTERISTIC
    // ========================================================

    [Fact]
    public void DiffDocuments_RemovedCharacteristic_DetectsRemoved()
    {
        var left = DiffFixtures.DocWith(
            characteristics: new[] { DiffFixtures.Char("C") });
        var right = DiffFixtures.DocWith(
            characteristics: Array.Empty<A2lCharacteristic>());

        var report = _sut.DiffDocuments(left, right);

        report.TotalRemoved.Should().Be(1);
        var removed = report.ModuleDiffs[0].CharacteristicDiffs
            .Single(b => b.Kind == DiffKind.Removed);
        removed.BlockName.Should().Be("C");
    }

    // ========================================================
    // Test 5: 模块增减
    // ========================================================

    [Fact]
    public void DiffDocuments_AddedAndRemovedModule_DetectsModuleChanges()
    {
        var modA = new A2lModule("A", "", Array.Empty<A2lMeasurement>(),
            Array.Empty<A2lCharacteristic>(), Array.Empty<A2lAxisPts>(),
            Array.Empty<A2lCompuMethod>(), Array.Empty<A2lRecordLayout>(),
            Array.Empty<A2lGroup>(), null,
            Array.Empty<A2lAxisDescr>(), Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(), Array.Empty<A2lAxisPtsX>(),
            new LineRange(0, 0));
        var modB = modA with { Name = "B" };
        var modC = modA with { Name = "C" };

        var left = new A2lDocument(A2lVersion.V1_31, "P", "", "", null,
            new[] { modA, modB }, "", 0);
        var right = new A2lDocument(A2lVersion.V1_31, "P", "", "", null,
            new[] { modA, modC }, "", 0);

        var report = _sut.DiffDocuments(left, right);

        report.ModuleDiffs.Should().HaveCount(3); // A, B, C
        report.ModuleDiffs.Single(m => m.ModuleName == "A").Kind.Should().Be(DiffKind.Unchanged);
        report.ModuleDiffs.Single(m => m.ModuleName == "B").Kind.Should().Be(DiffKind.Removed);
        report.ModuleDiffs.Single(m => m.ModuleName == "C").Kind.Should().Be(DiffKind.Added);

        report.TotalAdded.Should().Be(0); // Module C is added, but it has no blocks inside — total added blocks = 0
        report.TotalRemoved.Should().Be(0);
    }

    // ========================================================
    // Test 6: 多字段同时变化
    // ========================================================

    [Fact]
    public void DiffDocuments_MultipleFieldChanges_AllCaptured()
    {
        var left = DiffFixtures.DocWith(
            measurements: new[] { new A2lMeasurement("V", "Voltage", A2lDataType.UBYTE, "CM1", "0.1", "1.0", "0", "100", 0x1000, new LineRange(0, 0)) });
        var right = DiffFixtures.DocWith(
            measurements: new[] { new A2lMeasurement("V", "Battery voltage", A2lDataType.SWORD, "CM2", "0.01", "0.5", "-50", "150", 0x2000, new LineRange(0, 0)) });

        var report = _sut.DiffDocuments(left, right);

        var changes = report.ModuleDiffs[0].MeasurementDiffs[0].FieldChanges;
        changes.Should().HaveCountGreaterThan(2);
        changes.Should().Contain(fc => fc.FieldName == "LongIdentifier");
        changes.Should().Contain(fc => fc.FieldName == "DataType");
        changes.Should().Contain(fc => fc.FieldName == "EcuAddress");
        changes.Should().Contain(fc => fc.FieldName == "LowerLimit");
    }

    // ========================================================
    // Test 7: COMPU_METHOD 系数变化
    // ========================================================

    [Fact]
    public void DiffDocuments_CompuMethodCoeffsChanged_DetectsModification()
    {
        var left = DiffFixtures.DocWith(
            compuMethods: new[] { DiffFixtures.Compu("VoltTable") });
        var right = DiffFixtures.DocWith(
            compuMethods: new[] { new A2lCompuMethod("VoltTable", "Voltage table", "LINEAR", "%.2", "V", 2.0, 1.0, 0.0, 0.0, 0.0, 0.0, new LineRange(0, 0)) });

        var report = _sut.DiffDocuments(left, right);

        report.TotalModified.Should().Be(1);
        var diff = report.ModuleDiffs[0].CompuMethodDiffs[0];
        diff.Kind.Should().Be(DiffKind.Modified);
        diff.FieldChanges.Should().Contain(fc => fc.FieldName == "CoeffA");
        diff.FieldChanges.Should().Contain(fc => fc.FieldName == "CoeffB");
    }

    // ========================================================
    // Test 8: RECORD_LAYOUT entry 变化
    // ========================================================

    [Fact]
    public void DiffDocuments_RecordLayoutEntryChanged_DetectsModification()
    {
        var left = DiffFixtures.DocWith(
            recordLayouts: new[]
            {
                new A2lRecordLayout("RL1", new[]
                {
                    new RecordLayoutEntry("NO_OF_BITS", 0, "UBYTE", "INDEX_INCR", "DIRECT", null, null),
                }, new LineRange(0, 0))
            });
        var right = DiffFixtures.DocWith(
            recordLayouts: new[]
            {
                new A2lRecordLayout("RL1", new[]
                {
                    new RecordLayoutEntry("NO_OF_BITS", 0, "SWORD", "INDEX_INCR", "DIRECT", null, null),
                }, new LineRange(0, 0))
            });

        var report = _sut.DiffDocuments(left, right);

        report.TotalModified.Should().Be(1);
        report.ModuleDiffs[0].RecordLayoutDiffs[0].Kind.Should().Be(DiffKind.Modified);
    }

    // ========================================================
    // Test 9: MOD_PAR 变化
    // ========================================================

    [Fact]
    public void DiffDocuments_ModParChanged_DetectsChange()
    {
        var left = DiffFixtures.DocWith(modPar: "original config");
        var right = DiffFixtures.DocWith(modPar: "updated config");

        var report = _sut.DiffDocuments(left, right);

        report.TotalModified.Should().Be(0); // ModPar is a module-level field, not counted in blocks
        report.ModuleDiffs[0].ModParChange.Should().NotBeNull();
        report.ModuleDiffs[0].ModParChange!.FieldName.Should().Be("ModPar");
        report.ModuleDiffs[0].ModParChange!.OldValue.Should().Contain("original");
        report.ModuleDiffs[0].ModParChange!.NewValue.Should().Contain("updated");
    }

    // ========================================================
    // Test 10: GROUP REF_MEASUREMENT 变化
    // ========================================================

    [Fact]
    public void DiffDocuments_GroupRefsChanged_DetectsChange()
    {
        var left = DiffFixtures.DocWith(
            groups: new[] { DiffFixtures.Group("G1", refMeasurements: new[] { "V", "I" }) });
        var right = DiffFixtures.DocWith(
            groups: new[] { DiffFixtures.Group("G1", refMeasurements: new[] { "V", "I", "T" }) });

        var report = _sut.DiffDocuments(left, right);

        report.TotalModified.Should().Be(1);
        var diff = report.ModuleDiffs[0].GroupDiffs[0];
        diff.Kind.Should().Be(DiffKind.Modified);
        diff.FieldChanges.Should().Contain(fc => fc.FieldName == "RefMeasurements");
    }

    // ========================================================
    // Test 11: AXIS_DESCR 属性匹配（替代索引匹配）
    // ========================================================

    [Fact]
    public void DiffDocuments_AxisDescrMatchedByAttribute()
    {
        // 两个 AXIS_DESCR 属性相同 → 匹配后对比字段变化
        var left = DiffFixtures.DocWith(
            axisDescr: new[]
            {
                new A2lAxisDescr("STD_AXIS", "X", "CM1", 10, "0", "100", new LineRange(0, 0)),
                new A2lAxisDescr("CURVE_AXIS", "Time", "CM2", 20, "0", "500", new LineRange(0, 0)),
            });
        var right = DiffFixtures.DocWith(
            axisDescr: new[]
            {
                new A2lAxisDescr("STD_AXIS", "X", "CM1", 10, "0", "100", new LineRange(0, 0)),      // unchanged
                new A2lAxisDescr("CURVE_AXIS", "Speed", "CM2", 20, "0", "500", new LineRange(0, 0)), // InputQuantity changed
            });

        var report = _sut.DiffDocuments(left, right);

        // STD_AXIS 完全一致 → Unchanged；CURVE_AXIS InputQuantity 变化 → Modified
        report.TotalModified.Should().Be(1);
        report.ModuleDiffs[0].AxisDescrDiffs.Should().HaveCount(2);
        report.ModuleDiffs[0].AxisDescrDiffs[0].Kind.Should().Be(DiffKind.Modified);
        report.ModuleDiffs[0].AxisDescrDiffs[0].BlockName.Should().Be("CURVE_AXIS");
        report.ModuleDiffs[0].AxisDescrDiffs[0].FieldChanges.Should()
            .Contain(fc => fc.FieldName == "InputQuantity");
        report.ModuleDiffs[0].AxisDescrDiffs[1].Kind.Should().Be(DiffKind.Unchanged);
        report.ModuleDiffs[0].AxisDescrDiffs[1].BlockName.Should().Be("STD_AXIS");
    }

    [Fact]
    public void DiffDocuments_AxisDescrAttributeChange_DetectsAddedAndRemoved()
    {
        var left = DiffFixtures.DocWith(
            axisDescr: new[] { DiffFixtures.AxisDescr("STD_AXIS") });
        var right = DiffFixtures.DocWith(
            axisDescr: new[] { DiffFixtures.AxisDescr("CURVE_AXIS") });

        var report = _sut.DiffDocuments(left, right);

        report.TotalAdded.Should().Be(1);
        report.TotalRemoved.Should().Be(1);
        report.ModuleDiffs[0].AxisDescrDiffs.Should().HaveCount(2);
    }

    // ========================================================
    // v0.21 B6: 重名块防护 —— ToDictionary 重名抛异常 → 按出现序配对
    // ========================================================

    private static A2lDocument TwoModuleDoc(string modAComment, string modBComment)
    {
        // 用 ModPar 造差异（CompareModuleBlocks 不比较模块 Comment）
        var mA = DiffFixtures.DocWith().Modules[0] with { ModPar = modAComment };
        var mB = DiffFixtures.DocWith().Modules[0] with { ModPar = modBComment };
        return DiffFixtures.DocWith() with { Modules = new[] { mA, mB } };
    }

    [Fact]
    public void Diff_DuplicateModuleNames_PairedByOccurrence_NoThrow()
    {
        var baseline = TwoModuleDoc("v1", "v1");
        var modified = TwoModuleDoc("v1", "v2");   // 第二个同名模块有差异

        var report = _sut.DiffDocuments(baseline, modified);

        report.ModuleDiffs.Should().HaveCount(2);
        report.ModuleDiffs.Select(d => d.ModuleName).Should().Equal("TestModule", "TestModule#1");
        report.ModuleDiffs[1].Kind.Should().Be(DiffKind.Modified);
    }

    [Fact]
    public void Diff_DuplicateMeasurementNames_PairedByOccurrence()
    {
        var baseline = DiffFixtures.DocWith(measurements: new[]
            { DiffFixtures.Meas("X"), DiffFixtures.Meas("X", ecuAddress: 0x1111) });
        var modified = DiffFixtures.DocWith(measurements: new[]
            { DiffFixtures.Meas("X"), DiffFixtures.Meas("X", ecuAddress: 0x2222) });

        var report = _sut.DiffDocuments(baseline, modified);

        var measDiffs = report.ModuleDiffs[0].MeasurementDiffs;
        measDiffs.Select(d => d.BlockName).Should().Equal("X", "X#1");
        measDiffs[0].Kind.Should().Be(DiffKind.Unchanged);
        measDiffs[1].Kind.Should().Be(DiffKind.Modified);
        measDiffs[1].FieldChanges.Should().Contain(fc => fc.FieldName == "EcuAddress");
    }

    [Fact]
    public void Diff_DuplicateAxisDescr_SameAttribute_NoThrow()
    {
        var baseline = DiffFixtures.DocWith(axisDescr: new[]
            { DiffFixtures.AxisDescr("CURVE"), DiffFixtures.AxisDescr("CURVE", "Y1") });
        var modified = DiffFixtures.DocWith(axisDescr: new[]
            { DiffFixtures.AxisDescr("CURVE"), DiffFixtures.AxisDescr("CURVE", "Y2") });

        var report = _sut.DiffDocuments(baseline, modified);

        var diffs = report.ModuleDiffs[0].AxisDescrDiffs;
        diffs.Select(d => d.BlockName).Should().Equal("CURVE", "CURVE#1");
        diffs[1].Kind.Should().Be(DiffKind.Modified);
    }

    [Fact]
    public void Diff_ExtraDuplicateOnOneSide_ReportsAddedOrRemoved()
    {
        var baseline = DiffFixtures.DocWith(measurements: new[] { DiffFixtures.Meas("X") });
        var modified = DiffFixtures.DocWith(measurements: new[]
            { DiffFixtures.Meas("X"), DiffFixtures.Meas("X", ecuAddress: 0x9999) });

        var report = _sut.DiffDocuments(baseline, modified);

        var measDiffs = report.ModuleDiffs[0].MeasurementDiffs;
        measDiffs.Select(d => d.BlockName).Should().Equal("X", "X#1");
        measDiffs[0].Kind.Should().Be(DiffKind.Unchanged);
        measDiffs[1].Kind.Should().Be(DiffKind.Added);
    }

    // ========================================================
    // S1-T9 fix1: RefGroups-only move → 两个 GROUP 都要 Modified，
    // 否则 diff 驱动的 merge 会把子组归属移动丢掉。
    // ========================================================

    private static A2lGroup GroupWithRefGroups(string name, params string[] refGroups) =>
        new(name, $"{name} desc", false,
            Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0),
            null, refGroups);

    [Fact]
    public void Diff_RefGroupsMovedBetweenGroups_BothGroupsModified()
    {
        var baseline = DiffFixtures.DocWith(groups: new[]
        {
            GroupWithRefGroups("G1", "S1", "S2"),
            GroupWithRefGroups("G2", "S3"),
        });
        var modified = DiffFixtures.DocWith(groups: new[]
        {
            GroupWithRefGroups("G1", "S1"),
            GroupWithRefGroups("G2", "S2", "S3"),
        });

        var report = _sut.DiffDocuments(baseline, modified);

        var groupDiffs = report.ModuleDiffs[0].GroupDiffs;
        groupDiffs.Should().HaveCount(2);
        groupDiffs.Should().OnlyContain(d => d.Kind == DiffKind.Modified);
        groupDiffs.First(d => d.BlockName == "G1").FieldChanges
            .Should().Contain(fc => fc.FieldName == "RefGroups");
        groupDiffs.First(d => d.BlockName == "G2").FieldChanges
            .Should().Contain(fc => fc.FieldName == "RefGroups");
    }

    [Fact]
    public void Diff_NamedSubGroupHeaderChanged_DetectedAtDirectLevel()
    {
        var baseline = DiffFixtures.DocWith(groups: new[]
        {
            new A2lGroup("G1", "desc", false,
                Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0),
                new[] { new A2lGroup("Sub1", "old longId", false,
                    Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0)) }),
        });
        var modified = DiffFixtures.DocWith(groups: new[]
        {
            new A2lGroup("G1", "desc", false,
                Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0),
                new[] { new A2lGroup("Sub1", "new longId", false,
                    Array.Empty<string>(), Array.Empty<string>(), new LineRange(0, 0)) }),
        });

        var report = _sut.DiffDocuments(baseline, modified);

        var groupDiff = report.ModuleDiffs[0].GroupDiffs.Single();
        groupDiff.Kind.Should().Be(DiffKind.Modified);
        groupDiff.FieldChanges.Should().Contain(fc =>
            fc.FieldName == "SubGroups" && fc.OldValue!.Contains("old longId"));
    }
}
