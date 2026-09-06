using System.Text;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Parsing;

/// <summary>
/// v0.21 B5: 唯一文件加载入口（UtfUnknown 检测），记录 SourceEncoding 并在写回时使用。
/// </summary>
public class A2lFileLoadingTests : IDisposable
{
    private readonly string _path = System.IO.Path.GetTempFileName() + ".a2l";

    public void Dispose()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }

    private const string MinimalDoc =
        "/begin PROJECT P \"中文注释\"\n" +
        "/begin MODULE M \"m\"\n" +
        "/end MODULE\n" +
        "/end PROJECT\n";

    [Fact]
    public void ParseFile_Utf8WithBom_ParsesAndRecordsEncoding()
    {
        File.WriteAllBytes(_path, Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(MinimalDoc)).ToArray());

        var result = Asap131Parser.ParseFile(_path);

        result.Value.Should().NotBeNull();
        result.Value!.RawText.Should().NotContain("\uFEFF", "BOM 必须在加载时剥离");
        result.Value.SourceEncoding.Should().Be("utf-8");
    }

    [Fact]
    public void ParseFile_Gb18030ChineseComment_NoReplacementChars()
    {
        // "中文注释内容测试" 的 GB18030 字节（与 GBK 同）。手工拼字节——
        // 测试进程本身没有 CodePages provider。中文段重复 20 次给检测器
        // 足够样本（小样本检不出，已用探针验证）。
        var gbSeg = new byte[] { 0xD6, 0xD0, 0xCE, 0xC4, 0xD7, 0xA2, 0xCA, 0xCD,
                                 0xC4, 0xDA, 0xC8, 0xDD, 0xB2, 0xE2, 0xCA, 0xD4 };
        var mid = new List<byte>();
        for (int i = 0; i < 20; i++) mid.AddRange(gbSeg);
        var bytes = Encoding.ASCII.GetBytes("/begin PROJECT P \"")
            .Concat(mid)
            .Concat(Encoding.ASCII.GetBytes("\"\n/begin MODULE M \"m\"\n/end MODULE\n/end PROJECT\n"))
            .ToArray();
        File.WriteAllBytes(_path, bytes);

        var result = Asap131Parser.ParseFile(_path);

        result.Value.Should().NotBeNull("UtfUnknown 应检出 GB18030 并正确解码");
        result.Value!.SourceEncoding.Should().Be("gb18030");
        var expected = string.Concat(Enumerable.Repeat("中文注释内容测试", 20));
        result.Value.ProjectComment.Should().Be(expected,
            "v0.20 把 GBK 字节读成 U+FFFD 乱码；注册 CodePages provider 后必须完整解码");
    }

    [Fact]
    public void LoadFromFile_Utf16File_PreservesEncodingOnWrite()
    {
        // Encoding.Unicode.GetBytes 不含 BOM 前导 —— 显式拼接 preamble。
        File.WriteAllBytes(_path, Encoding.Unicode.GetPreamble()
            .Concat(Encoding.Unicode.GetBytes(MinimalDoc)).ToArray());

        var doc = A2lDocument.LoadFromFile(_path);
        doc.SourceEncoding.Should().Be("utf-16");

        var outPath = _path + ".out";
        try
        {
            new A2lDocumentWriter().WriteToFile(doc, outPath);
            var head = File.ReadAllBytes(outPath)[..2];
            head.Should().Equal(new byte[] { 0xFF, 0xFE },
                "UTF-16 源文件写回应保持 UTF-16（v0.20 恒写 UTF-8）");
        }
        finally { if (File.Exists(outPath)) File.Delete(outPath); }
    }

    [Fact]
    public void Writer_NonUnicodeSourceEncoding_FallsBackToUtf8()
    {
        // 写回策略（v0.21 B5）：仅 Unicode 系编码做原编码写回。
        // BmsModel.a2l 这类纯 ASCII 文件常被 UtfUnknown 误检为 gb18030 ——
        // 盲目按检出编码写回会破坏 v0.20 的 UTF-8+BOM byte 保真，故回退 UTF-8。
        var doc = Asap131Parser.ParseText(MinimalDoc).Value! with { SourceEncoding = "gb18030" };

        new A2lDocumentWriter().WriteToFile(doc, _path);

        File.ReadAllBytes(_path)[..3].Should().Equal(new byte[] { 0xEF, 0xBB, 0xBF },
            "非 Unicode 源编码回退 UTF-8（带 BOM），字符零丢失");
        File.ReadAllText(_path).Should().Contain("中文注释");
    }

    [Fact]
    public void ParseFile_And_LoadFromFile_ProduceIdenticalRawText()
    {
        File.WriteAllText(_path, MinimalDoc, Encoding.UTF8);

        var viaParse = Asap131Parser.ParseFile(_path).Value!;
        var viaLoad = A2lDocument.LoadFromFile(_path);

        viaLoad.RawText.Should().Be(viaParse.RawText,
            "两条加载路径必须收敛到同一入口");
    }
}
