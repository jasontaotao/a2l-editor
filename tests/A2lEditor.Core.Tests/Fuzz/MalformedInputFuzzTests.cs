using System.Text;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Fuzz;

/// <summary>
/// P2（评审 §4-6）：非交互 fuzz——非法输入的契约是"返回 ParseResult（Value 可为
/// null、Errors 非空），绝不抛异常"。种子固定 ⇒ 变异集可复现，不是随机碰运气。
/// 覆盖评审点名的形态：未闭合字符串 / 0 字节 / 孤立 /end / 截断 / 字节翻转 / 二进制。
/// </summary>
public class MalformedInputFuzzTests
{
    [Fact]
    public void ParseText_NeverThrows_OnDeterministicMutations()
    {
        var seedText = File.ReadAllText("samples/minimal-diff.a2l");
        var seedBytes = Encoding.UTF8.GetBytes(seedText);
        var rng = new Random(20260927); // 固定种子：变异集可复现

        var inputs = new List<string> { "", " ", "/end PROJECT", "/end", "/begin", "\"unclosed",
            "/begin PROJECT P \"unclosed", seedText.Replace("\n", "\r\n") };

        // 截断谱系：每 5% 一档。
        for (int pct = 5; pct < 100; pct += 5)
            inputs.Add(seedText[..(seedText.Length * pct / 100)]);

        // 孤立 /end 撒在各位置（评审：截断体不得吞后续 /end 的姐妹形态）。
        inputs.Add(seedText + "\n/end MODULE\n/end PROJECT\n/end PROJECT\n");

        // 种子化单字节翻转：ASCII 语料上每个字节都有语义潜力。
        for (int i = 0; i < 40; i++)
        {
            var bytes = (byte[])seedBytes.Clone();
            var pos = rng.Next(bytes.Length);
            bytes[pos] = (byte)rng.Next(32, 127); // 可打印区，保证文本可解码
            inputs.Add(Encoding.UTF8.GetString(bytes));
        }

        // 拉丁1 解码的随机字节 → 任意二进制噪声（含 0 字节、控制字符）。
        var noise = new byte[512];
        rng.NextBytes(noise);
        inputs.Add(Encoding.Latin1.GetString(noise));
        inputs.Add(Encoding.Latin1.GetString(noise) + seedText);

        // 倍增放大（资源放大形态）。
        inputs.Add(string.Concat(Enumerable.Repeat(seedText, 50)));

        foreach (var input in inputs)
        {
            var act = () => Asap131Parser.ParseText(input);
            act.Should().NotThrow($"input: {Preview(input)}");
        }
    }

    [Fact]
    public void ParseText_CrlfVariant_SameStructureAsLf()
    {
        // CRLF/LF 同构：换行形态不该改变解析结构。
        var lf = Asap131Parser.ParseText(File.ReadAllText("samples/minimal-diff.a2l")).Value!;
        var crlf = Asap131Parser.ParseText(
            File.ReadAllText("samples/minimal-diff.a2l").Replace("\n", "\r\n")).Value!;

        crlf.Should().NotBeNull();
        crlf.Modules.Count.Should().Be(lf.Modules.Count);
        crlf.TotalMeasurementCount.Should().Be(lf.TotalMeasurementCount);
        crlf.Modules[0].CompuMethods.Count.Should().Be(lf.Modules[0].CompuMethods.Count);
    }

    private static string Preview(string s) =>
        s.Length <= 60 ? s.Replace("\n", "\\n").Replace("\r", "")
                        : s[..60].Replace("\n", "\\n").Replace("\r", "") + $"…({s.Length} chars)";
}
