using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Services;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Corpus;

/// <summary>
/// P2（评审 §4-4）：语料参数化回归——全部自带样本走"解析 → SaveGuard 往返
/// 指纹 → 反查索引自洽"。此前 diff/merge 的测试没有一个从真实解析出发，
/// 实验 3/4/5 那类假阴性在这套理论下无处藏身（真解析已由 RealParsingDiff/
/// MergeTests 钉住，这里补"每个语料文件都过守卫"的全量面）。
/// </summary>
public class CorpusTests
{
    public static TheoryData<string> CorpusFiles()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles("samples", "*.a2l"))
            data.Add(Path.GetFileName(file));
        return data;
    }

    [Theory]
    [MemberData(nameof(CorpusFiles))]
    public void CorpusFile_Parses_GuardsAndReverseIndexHold(string fileName)
    {
        var path = Path.Combine("samples", fileName);

        if (fileName == "invalid-sample.a2l")
        {
            // 语料里唯一的坏文件（MEASUREMENT 缺名字+缺 datatype）：宽容解析器的
            // 契约是"报错不崩"——Errors 非空，且不抛出。
            var act = () => A2lDocument.LoadFromFile(path);
            act.Should().NotThrow();
            var result = Asap131Parser.ParseText(File.ReadAllText(path));
            result.Errors.Should().NotBeEmpty("invalid-sample 必须报错");
            return;
        }

        var doc = A2lDocument.LoadFromFile(path);
        doc.Modules.Should().NotBeEmpty($"{fileName} 至少一个 MODULE");

        // SaveGuard（echo emit → 重解析 → 指纹）：语料上必须全绿——这就是
        // "未编辑文档解析往返等价"的全量面。
        SaveGuard.Verify(doc, out var diffLines).Should().BeTrue(
            $"{fileName} 指纹不等价: {string.Join(" | ", diffLines.Take(3))}");

        // 反查索引自洽：任取一个有地址的对象，按地址反查必须能回到它。
        var probe = FindFirstAddressableObject(doc);
        if (probe is not null)
        {
            var (address, name) = probe.Value;
            A2lReverseIndex.ByAddress(doc, address)
                .Should().Contain(h => h.Name == name,
                    $"{fileName}: 对象 '{name}' @ 0x{address:X} 必须经地址反查命中");
        }
    }

    /// <summary>第一个带非零 ECU 地址的可寻址对象（跨三类、跨模块）。</summary>
    private static (ulong Address, string Name)? FindFirstAddressableObject(A2lDocument doc)
    {
        foreach (var module in doc.Modules)
        {
            foreach (var m in module.Measurements)
                if (m.EcuAddress is { } a && a != 0) return (a, m.Name);
            foreach (var c in module.Characteristics)
                if (c.EcuAddress is { } a && a != 0) return (a, c.Name);
            foreach (var ax in module.AxisPts)
                if (ax.EcuAddress is { } a && a != 0) return (a, ax.Name);
        }
        return null;
    }
}
