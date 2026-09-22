using System.IO;
using System.Text.RegularExpressions;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Architecture;

/// <summary>
/// S1-T12 Step 2: 常绿守卫 #2 —— 原样保留（spec §8.3 第 3 条"覆盖面等价"）。
/// 期望值写死在本文件里（来源：Task 1 census 实测 + T5/T9/T9b 逐次收紧的记录），
/// 不在测试里对源文现算——否则守卫坏了会跟着一起瞎。
/// 计数方法：/begin 块按 <c>/begin NAME</c> 计；MATRIX_DIM / FORMAT " 按词计。
/// </summary>
public class UnmodeledContentPreservedGuardTests
{
    private static readonly (string Label, string Pattern, int Expected)[] Expectations =
    {
        ("/begin MEMORY_SEGMENT", @"/begin\s+MEMORY_SEGMENT\b", 1),
        // Task 1 census 的 IF_DATA=2 是模块层口径；文本计数 = 模块层 2 + MEMORY_SEGMENT 内嵌 1。
        ("/begin IF_DATA", @"/begin\s+IF_DATA\b", 3),
        // IF_DATA CANAPE_ADDRESS_UPDATE 变体（census 的 CANAPE_ADDRESS_UPDATE=1）。
        ("/begin IF_DATA CANAPE_ADDRESS_UPDATE", @"/begin\s+IF_DATA\s+CANAPE_ADDRESS_UPDATE\b", 1),
        ("/begin A2ML", @"/begin\s+A2ML\b", 1),
        ("/begin REF_MEASUREMENT", @"/begin\s+REF_MEASUREMENT\b", 23),
        // census 的 REF_CHARACTERISTIC=6 是 T9 归属修复前的模块层泄漏口径；
        // 全文件 2227 处全部归属 GROUP（GroupAttributionTests 已锁定归属）。
        ("/begin REF_CHARACTERISTIC", @"/begin\s+REF_CHARACTERISTIC\b", 2227),
        ("/begin GROUP", @"/begin\s+GROUP\b", 2691),
        ("/begin SUB_GROUP", @"/begin\s+SUB_GROUP\b", 386),
        ("/begin AXIS_DESCR", @"/begin\s+AXIS_DESCR\b", 112),
        ("MATRIX_DIM", @"\bMATRIX_DIM\b", 148),
        // §8.3 第 3 条：无编辑的语义输出里 FORMAT " 出现次数必须与源文一致。
        ("FORMAT \"", "FORMAT \\\"", 2503),
    };

    [Fact]
    public void UneditedSemanticOutput_Preserves_CensusCounts()
    {
        var source = File.ReadAllText(SampleFiles.RealPath);
        var doc = SampleFiles.LoadReal();
        var emitted = new A2lDocumentWriter()
            .EmitToString(doc with { RawText = "", HasSemanticEdits = true });

        foreach (var (label, pattern, expected) in Expectations)
        {
            Count(source, pattern).Should().Be(expected, $"源文基线：{label}");
            Count(emitted, pattern).Should().Be(expected, $"语义 emit 输出必须原样保留：{label}");
        }
    }

    [Fact]
    public void AxisDescr_Nested112_AndModuleLevelZero()
    {
        var doc = SampleFiles.LoadReal();
        doc.Modules.Sum(m => m.AxisDescr.Count).Should().Be(0, "T9b：AXIS_DESCR 全部内嵌归属");
        doc.Modules.Sum(m => m.Characteristics.Sum(c => c.AxisDescrs.Count)).Should().Be(112);
        doc.Modules.Sum(m => m.Characteristics.Count(c => c.MatrixDim is { Length: > 0 }))
            .Should().Be(48, "MATRIX_DIM 48 处在 CHARACTERISTIC（全 VAL_BLK）");
    }

    private static int Count(string text, string pattern) =>
        Regex.Matches(text, pattern).Count;
}