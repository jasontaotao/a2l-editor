using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Tests.Diff;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Merge;

// ====================================================================
//  v0.21 C2-5: 三路合并（共同祖先 + 冲突检测）
//  语义（块级粒度）：单侧改动采纳；双侧同改幂等；双侧异改 → 冲突 + ours 胜出。
// ====================================================================

public class A2lThreeWayMergeTests
{
    private readonly A2lMergeService _sut = new(new A2lDiffService());

    private static A2lDocument Doc(params A2lMeasurement[] ms) =>
        DiffFixtures.DocWith(measurements: ms);

    private static A2lMeasurement Meas(string name, ulong addr) =>
        new(name, name + " desc", A2lDataType.UBYTE, "CM", "1", "1", "0", "100", addr, new LineRange(0, 0));

    [Fact]
    public void MergeThreeWay_DisjointChanges_BothApplied()
    {
        var ancestor = Doc(Meas("V", 0x1000));
        var ours = Doc(Meas("V", 0x2000));                       // ours: 改 V 地址
        var theirs = DiffFixtures.DocWith(                       // theirs: 改 CM1 格式 + V 不变
            measurements: new[] { DiffFixtures.Meas("V") },
            compuMethods: new[] { DiffFixtures.Compu("CM1", "TAB_VERB") });

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        var mod = result.MergedDocument.Modules[0];
        mod.Measurements[0].EcuAddress.Should().Be(0x2000UL);    // ours 的改动
        mod.CompuMethods[0].ConversionType.Should().Be("TAB_VERB"); // theirs 的改动
    }

    [Fact]
    public void MergeThreeWay_SameChangeOnBothSides_Idempotent()
    {
        var ancestor = Doc(Meas("V", 0x1000));
        var ours = Doc(Meas("V", 0x3000));
        var theirs = Doc(Meas("V", 0x3000));

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        result.MergedDocument.Modules[0].Measurements[0].EcuAddress.Should().Be(0x3000UL);
    }

    [Fact]
    public void MergeThreeWay_DivergentEdits_ConflictRecorded_OursWins()
    {
        var ancestor = Doc(Meas("V", 0x1000));
        var ours = Doc(Meas("V", 0x2000));
        var theirs = Doc(Meas("V", 0x4000));

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().ContainSingle(c =>
            c.Scope == "Module:TestModule" && c.BlockType == "MEASUREMENT" && c.BlockName == "V");
        result.MergedDocument.Modules[0].Measurements[0].EcuAddress.Should().Be(0x2000UL);
    }

    [Fact]
    public void MergeThreeWay_AddedOnBothSides_Equal_AddedOnce()
    {
        var ancestor = Doc(Meas("V", 0x1000));
        var ours = Doc(Meas("V", 0x1000), Meas("New1", 0x5000));
        var theirs = Doc(Meas("V", 0x1000), Meas("New1", 0x5000));

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        result.MergedDocument.Modules[0].Measurements.Should().HaveCount(2);
    }

    [Fact]
    public void MergeThreeWay_AddedOnBothSides_Different_ConflictTakesOurs()
    {
        var ancestor = Doc(Meas("V", 0x1000));
        var ours = Doc(Meas("V", 0x1000), Meas("New1", 0x5000));
        var theirs = Doc(Meas("V", 0x1000), Meas("New1", 0x7000));

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().ContainSingle(c =>
            c.BlockType == "MEASUREMENT" && c.BlockName == "New1");
        result.MergedDocument.Modules[0].Measurements.Should().ContainSingle(m => m.Name == "New1")
            .Which.EcuAddress.Should().Be(0x5000UL);
    }

    [Fact]
    public void MergeThreeWay_RemovedInOneSide_UnchangedInOther_Removed()
    {
        var ancestor = Doc(Meas("V", 0x1000), Meas("W", 0x2000));
        var ours = Doc(Meas("V", 0x1000));          // ours 删了 W
        var theirs = Doc(Meas("V", 0x1000), Meas("W", 0x2000));  // theirs 未动 W

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        result.MergedDocument.Modules[0].Measurements.Should().ContainSingle().Which.Name.Should().Be("V");
    }

    [Fact]
    public void MergeThreeWay_RemovedInOneSide_ModifiedInOther_Conflict_OursStateWins()
    {
        var ancestor = Doc(Meas("V", 0x1000), Meas("W", 0x2000));
        var ours = Doc(Meas("V", 0x1000), Meas("W", 0x2500));    // ours 改了 W
        var theirs = Doc(Meas("V", 0x1000));                      // theirs 删了 W

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().ContainSingle(c =>
            c.BlockType == "MEASUREMENT" && c.BlockName == "W");
        // ours 胜出：保留 ours 修改后的 W
        result.MergedDocument.Modules[0].Measurements.Should().ContainSingle(m => m.Name == "W")
            .Which.EcuAddress.Should().Be(0x2500UL);
    }

    [Fact]
    public void MergeThreeWay_DocumentFieldConflict_OursWins_Recorded()
    {
        var ancestor = DiffFixtures.DocWith(projectComment: "base");
        var ours = DiffFixtures.DocWith(projectComment: "ours comment");
        var theirs = DiffFixtures.DocWith(projectComment: "theirs comment");

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().Contain(c =>
            c.Scope == "Document" && c.BlockType == "PROJECT" && c.BlockName == "ProjectComment");
        result.MergedDocument.ProjectComment.Should().Be("ours comment");
    }

    [Fact]
    public void MergeThreeWay_DocumentField_OneSideChanged_TakesChangedSide()
    {
        var ancestor = DiffFixtures.DocWith(projectComment: "base");
        var ours = DiffFixtures.DocWith(projectComment: "base");
        var theirs = DiffFixtures.DocWith(projectComment: "theirs comment");

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        result.MergedDocument.ProjectComment.Should().Be("theirs comment");
    }

    [Fact]
    public void MergeThreeWay_ResultDocument_MarksSemanticEdits()
    {
        var ancestor = Doc(Meas("V", 0x1000));
        var ours = Doc(Meas("V", 0x2000));
        var theirs = Doc(Meas("V", 0x1000));

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.MergedDocument.HasSemanticEdits.Should().BeTrue();
    }

    [Fact]
    public void MergeThreeWay_ModuleAddedInOnlyOneSide_Included()
    {
        var extraMod = new A2lModule("ExtraMod", "m",
            new[] { Meas("Z", 0x9000) }, Array.Empty<A2lCharacteristic>(),
            Array.Empty<A2lAxisPts>(), Array.Empty<A2lCompuMethod>(), Array.Empty<A2lRecordLayout>(),
            Array.Empty<A2lGroup>(), null, Array.Empty<A2lAxisDescr>(), Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(), Array.Empty<A2lAxisPtsX>(), new LineRange(0, 0));
        var ancestor = DiffFixtures.DocWith();
        var ours = DiffFixtures.DocWith();
        var theirs = new A2lDocument(A2lVersion.V1_31, "TestProject", "Comment", "", null,
            new[] { ModuleOf(ancestor), extraMod }, "", 0);

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        result.MergedDocument.Modules.Should().Contain(m => m.Name == "ExtraMod");
        result.MergedDocument.Modules.Should().Contain(m => m.Name == "TestModule");
    }

    [Fact]
    public void MergeThreeWay_ModuleAddedOnBothSides_Different_OursWinsEntirely()
    {
        var oursExtra = new A2lModule("ExtraMod", "m",
            new[] { Meas("Z", 0x9000) }, Array.Empty<A2lCharacteristic>(),
            Array.Empty<A2lAxisPts>(), Array.Empty<A2lCompuMethod>(), Array.Empty<A2lRecordLayout>(),
            Array.Empty<A2lGroup>(), null, Array.Empty<A2lAxisDescr>(), Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(), Array.Empty<A2lAxisPtsX>(), new LineRange(0, 0));
        var theirsExtra = new A2lModule("ExtraMod", "m",
            new[] { Meas("Z", 0xB000) }, Array.Empty<A2lCharacteristic>(),
            Array.Empty<A2lAxisPts>(), Array.Empty<A2lCompuMethod>(), Array.Empty<A2lRecordLayout>(),
            Array.Empty<A2lGroup>(), null, Array.Empty<A2lAxisDescr>(), Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(), Array.Empty<A2lAxisPtsX>(), new LineRange(0, 0));
        var baseDoc = DiffFixtures.DocWith();
        var ours = new A2lDocument(A2lVersion.V1_31, "TestProject", "Comment", "", null,
            new[] { baseDoc.Modules[0], oursExtra }, "", 0);
        var theirs = new A2lDocument(A2lVersion.V1_31, "TestProject", "Comment", "", null,
            new[] { baseDoc.Modules[0], theirsExtra }, "", 0);

        var result = _sut.MergeThreeWay(baseDoc, ours, theirs);

        result.Conflicts.Should().Contain(c =>
            c.Scope == "Document" && c.BlockType == "MODULE" && c.BlockName == "ExtraMod");
        result.MergedDocument.Modules.Should().ContainSingle(m => m.Name == "ExtraMod")
            .Which.Measurements[0].EcuAddress.Should().Be(0x9000UL);
    }

    // 回归锁定 2e5ebf8：三份文档各自独立构造集合实例（模拟从文件独立解析）。
    // record 默认 Equals 对集合成员只比引用——无 DeepEquals 时此用例必然假冲突。
    [Fact]
    public void MergeThreeWay_BlockWithCollectionMembers_UnchangedOnBothSides_NoFalseConflict()
    {
        var ancestor = DiffFixtures.DocWith(groups: new[] { DiffFixtures.Group("G", refMeasurements: new[] { "V", "I" }) });
        var ours = DiffFixtures.DocWith(groups: new[] { DiffFixtures.Group("G", refMeasurements: new[] { "V", "I" }) });
        var theirs = DiffFixtures.DocWith(groups: new[] { DiffFixtures.Group("G", refMeasurements: new[] { "V", "I" }) });

        var result = _sut.MergeThreeWay(ancestor, ours, theirs);

        result.Conflicts.Should().BeEmpty();
        result.MergedDocument.Modules[0].Groups.Should().ContainSingle(g => g.Name == "G")
            .Which.RefMeasurements.Should().Equal("V", "I");
    }

    // v0.21 C2 评审修复：PROJECT 级 unknown blocks（IF_DATA 等）必须保留（B1 逐字保真不变量）。
    [Fact]
    public void MergeThreeWay_PreservesProjectLevelUnknownBlocks()
    {
        var unknown = new A2lUnknownBlock("IF_DATA",
            "/begin IF_DATA X 1234 /end IF_DATA", new LineRange(0, 0));
        var baseDoc = DiffFixtures.DocWith();
        var ours = baseDoc with { UnknownBlocks = new[] { unknown } };

        var result = _sut.MergeThreeWay(baseDoc, ours, baseDoc);

        result.MergedDocument.UnknownBlockList.Should().ContainSingle()
            .Which.RawText.Should().Be(unknown.RawText);
    }

    private static A2lModule ModuleOf(A2lDocument doc) => doc.Modules[0];
}
