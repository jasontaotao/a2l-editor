using System.Linq;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Guard;

/// <summary>
/// S1-T12 Step 4: 存盘前拦截（spec §9 唯一"往严重性上升级"的点）。
/// 两路都必须有：正常文档必须 true（防误报——误报等于用户存不了盘）；
/// 故意漏写的 emitter 必须 false 且差异行里点名。
/// </summary>
public class SaveGuardTests
{
    /// <summary>模拟"emit 忘了写 FORMAT"的缺陷实现。</summary>
    private sealed class DropsFormatEmitter : IA2lEmitter
    {
        public string EmitToString(A2lDocument d) =>
            new A2lDocumentWriter().EmitToString(d).Replace(" FORMAT \"%3.0\"", "");
    }

    [Fact]
    public void CleanDocument_Saves_IsAllowed()
    {
        var doc = SampleFiles.LoadReal();   // 未编辑 ⇒ SourceText 短路，仍应放行
        SaveGuard.Verify(doc, out var diff).Should().BeTrue(string.Join("\n", diff));
    }

    [Fact]
    public void EmitterThatDropsFormat_IsBlockedAndNamesIt()
    {
        var doc = SampleFiles.LoadReal();
        SaveGuard.Verify(doc, new DropsFormatEmitter(), out var diff).Should().BeFalse();
        diff.Should().Contain(d => d.Contains("FORMAT"));
    }

    /// <summary>
    /// 模拟"emit 忘了写 MATRIX_DIM"的缺陷实现（fix round 1 回归：edited VAL_BLK 场景）。
    /// 只删目标对象自己的那一处（/begin CHARACTERISTIC &lt;name&gt; 之后的第一个匹配），
    /// 不误伤同维度的其它对象——这样唯一差异就落在编辑对象的指纹上，正面证明修复有效。
    /// </summary>
    private sealed class DropsMatrixDimEmitter : IA2lEmitter
    {
        private readonly A2lCharacteristic _target;
        private readonly string _pattern;

        public DropsMatrixDimEmitter(A2lCharacteristic target)
        {
            _target = target;
            _pattern = "MATRIX_DIM " + string.Join(" ", target.MatrixDim!);
        }

        public string EmitToString(A2lDocument d)
        {
            var text = new A2lDocumentWriter().EmitToString(d);
            var marker = "/begin CHARACTERISTIC " + _target.Name + " ";
            var start = text.IndexOf(marker, StringComparison.Ordinal);
            var idx = start < 0 ? -1 : text.IndexOf(_pattern, start, StringComparison.Ordinal);
            return idx < 0 ? text : text.Remove(idx, _pattern.Length);
        }
    }

    /// <summary>把首个带 MATRIX_DIM 的 VAL_BLK 切到编辑路径（清 SourceText）。</summary>
    private static (A2lDocument Doc, A2lCharacteristic Edited, string ModuleName) EditedValBlkDocument()
    {
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var valBlk = module.Characteristics
            .First(c => c.Type == "VAL_BLK" && c.MatrixDim is { Length: > 0 });
        var edited = valBlk with { SourceText = null };   // 编辑路径：SourceText 已清
        var newModule = module with
        {
            Characteristics = module.Characteristics.Select(c => ReferenceEquals(c, valBlk) ? edited : c).ToList(),
        };
        var editedDoc = doc with
        {
            Modules = new[] { newModule }.Concat(doc.Modules.Skip(1)).ToList(),
            HasSemanticEdits = true,
        };
        return (editedDoc, edited, module.Name);
    }

    [Fact]
    public void EditedValBlk_DroppedMatrixDim_IsBlockedAndNamesIt()
    {
        // fix round 1 IMPORTANT：edited 记录（SourceText 已清）不进 stale 扫描，
        // 指纹必须能独自抓住"emit 漏写 MATRIX_DIM"——否则 T9b 的 TotalByteLength 链断。
        var (editedDoc, editedValBlk, _) = EditedValBlkDocument();
        SaveGuard.Verify(editedDoc, new DropsMatrixDimEmitter(editedValBlk), out var diff)
            .Should().BeFalse();
        diff.Should().Contain(d => d.Contains("MATRIX_DIM"));
    }

    [Fact]
    public void EditedValBlk_DroppedMatrixDim_FingerprintAloneCatchesIt()
    {
        // 直接证明指纹不等价：编辑副本上把 MatrixDim 抹掉（= emitter 漏写后重解析
        // 会得到的结果）。修复前 CHARACTERISTIC 指纹段不含 MatrixDim ⇒ 两份相等 ⇒ 守卫瞎。
        var (editedDoc, _, _) = EditedValBlkDocument();
        var module = editedDoc.Modules[0];
        var dropped = module.Characteristics
            .Select(c => c.SourceText is null ? c with { MatrixDim = null } : c)
            .ToList();
        var emittedLike = editedDoc with
        {
            Modules = new[] { module with { Characteristics = dropped } }.Concat(editedDoc.Modules.Skip(1)).ToList(),
        };
        SaveGuard.Fingerprint(emittedLike).Should().NotBe(SaveGuard.Fingerprint(editedDoc),
            "CHARACTERISTIC 指纹段必须覆盖 MATRIX_DIM（T9b 解码链的长度来源）");
    }

    [Fact]
    public void LegitimatelyEditedDocument_Saves_IsAllowed()
    {
        // 主编辑路径（WithEditedAddress 自动清 SourceText）绝不能被守卫误伤。
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var editedMeas = module.Measurements[0].WithEditedAddress(0xDEAD);
        var newModule = module with
        {
            Measurements = new[] { editedMeas }.Concat(module.Measurements.Skip(1)).ToList(),
        };
        var edited = doc with
        {
            Modules = new[] { newModule }.Concat(doc.Modules.Skip(1)).ToList(),
            HasSemanticEdits = true,
        };
        SaveGuard.Verify(edited, out var diff).Should().BeTrue(string.Join("\n", diff));
    }

    // ------------------------------------------------------------------
    // S1-fix6：PROJECT 级字段指纹（评审发现）。此前指纹只含 module 级计数，
    // "仅 PROJECT 无 module" 的文档在语义 emit 丢 HEADER/项目注释/MOD_COMMON
    // 时 Verify 仍为 True——存盘静默丢内容。
    // ------------------------------------------------------------------
    private const string ProjectOnlyDocText =
        "/begin PROJECT P \"project comment\"\n" +
        " /begin HEADER \"header comment\"\n" +
        " /end HEADER\n" +
        " /begin MOD_COMMON \"mc\" BYTE_ORDER MSB_LAST\n" +
        " /end MOD_COMMON\n" +
        " /begin FUNCTION \"f\" \"d\"\n" +
        " /end FUNCTION\n" +
        "/end PROJECT\n";

    /// <summary>PROJECT-only 文档（无 MODULE），清 RawText 走语义 emit 路径。</summary>
    private static A2lDocument ProjectOnlyDocument()
    {
        var doc = Asap131Parser.ParseText(ProjectOnlyDocText).Value!;
        return doc with { RawText = "", HasSemanticEdits = true };
    }

    /// <summary>模拟"emit 忘了写 HEADER 块"的缺陷实现。</summary>
    private sealed class DropsHeaderEmitter : IA2lEmitter
    {
        public string EmitToString(A2lDocument d)
        {
            var text = new A2lDocumentWriter().EmitToString(d);
            var start = text.IndexOf("/begin HEADER", StringComparison.Ordinal);
            if (start < 0) return text;
            var end = text.IndexOf("/end HEADER", start, StringComparison.Ordinal)
                      + "/end HEADER".Length;
            return text.Remove(start, end - start);
        }
    }

    [Fact]
    public void ProjectOnlyDocument_DroppedHeader_IsBlocked()
    {
        // 语义 emit 丢 HEADER（HeaderComment）⇒ 重解析后字段为空 ⇒ 指纹必须现形。
        SaveGuard.Verify(ProjectOnlyDocument(), new DropsHeaderEmitter(), out _)
            .Should().BeFalse("PROJECT 级 HEADER 丢失必须在存盘前被拦下");
    }

    [Fact]
    public void Fingerprint_ProjectLevelFields_AreCovered()
    {
        var doc = ProjectOnlyDocument();
        SaveGuard.Fingerprint(doc with { ProjectComment = "", HeaderComment = "" })
            .Should().NotBe(SaveGuard.Fingerprint(doc),
                "ProjectComment/HeaderComment 必须进指纹");
        SaveGuard.Fingerprint(doc with { ModCommon = null })
            .Should().NotBe(SaveGuard.Fingerprint(doc),
                "MOD_COMMON 存在性必须进指纹（null 与空字段形态不可混淆）");
        SaveGuard.Fingerprint(doc with { ProjectName = "Other" })
            .Should().NotBe(SaveGuard.Fingerprint(doc),
                "ProjectName 必须进指纹");
    }

    [Fact]
    public void ProjectOnlyDocument_SemanticEmit_RoundTrips_VerifyTrue()
    {
        // 防误报：PROJECT-only 文档语义 emit 往返必须放行（指纹补 PROJECT 字段
        // 后，ProjectName/Comment/HeaderComment/ModCommon 任何往返失真都会在此现形）。
        SaveGuard.Verify(ProjectOnlyDocument(), out var diff)
            .Should().BeTrue(string.Join("\n", diff));
    }
    [Fact]
    public void StaleSourceText_WithMutatedFields_IsBlockedAndNamed()
    {
        // T11 ledger：字段被改但 SourceText 未清（编辑入口纪律违反）⇒
        // 语义 emit 会原样输出 SourceText，编辑静默丢失——必须在存盘前拦下。
        var doc = SampleFiles.LoadReal();
        var module = doc.Modules[0];
        var stale = module.Measurements[0] with { LowerLimit = "999" };
        var newModule = module with
        {
            Measurements = new[] { stale }.Concat(module.Measurements.Skip(1)).ToList(),
        };
        var edited = doc with
        {
            Modules = new[] { newModule }.Concat(doc.Modules.Skip(1)).ToList(),
            HasSemanticEdits = true,
        };
        SaveGuard.Verify(edited, out var diff).Should().BeFalse();
        diff.Should().Contain(d => d.Contains("STALE SourceText") && d.Contains("LOWER_LIMIT"));
    }
}