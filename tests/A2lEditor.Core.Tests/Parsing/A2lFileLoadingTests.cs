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
    // 评审 10.3-12：GetTempFileName()+".a2l" 会永久残留 0 字节 .tmp——用不落盘的唯一路径。
    private readonly string _path =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"a2l-editor-test-{Guid.NewGuid():N}.a2l");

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
    public void Writer_NonUnicodeSourceEncoding_IsWrittenBackAsIs()
    {
        // 2026-09-27 评审 P0-2（取代旧"非 Unicode 一律回退 UTF-8"契约）：CodePages
        // 编码（gb18030 等）按源编码写回——零编辑存盘 = 逐字节一致，不再整文件转码。
        var doc = Asap131Parser.ParseText(MinimalDoc).Value! with { SourceEncoding = "gb18030" };

        var used = new A2lDocumentWriter().WriteToFile(doc, _path);

        used.CodePage.Should().Be(54936, "gb18030 源必须按 gb18030 写回（评审实验 1）");
        File.ReadAllBytes(_path).Should().Equal(Encoding.GetEncoding("GB18030").GetBytes(MinimalDoc));
        File.ReadAllText(_path, Encoding.GetEncoding("GB18030")).Should().Contain("中文注释");
    }

    [Fact]
    public void Writer_NonUnicodeSourceEncoding_NoPhantomBom()
    {
        // GB18030 没有 BOM 概念——SourceHasBom 标志不得催生 UTF-8 BOM 字节。
        var doc = Asap131Parser.ParseText(MinimalDoc).Value! with
        {
            SourceEncoding = "gb18030",
            SourceHasBom = true,
        };

        new A2lDocumentWriter().WriteToFile(doc, _path);

        File.ReadAllBytes(_path)[0].Should().NotBe(0xEF,
            "GB18030 写回不得出现 UTF-8 BOM（用户人工验收实踩的 3 字节差异）");
        File.ReadAllText(_path, Encoding.GetEncoding("GB18030")).Should().Contain("中文注释");
    }

    [Fact]
    public void ParseFile_RecordsSourceHasBom()
    {
        // S1-T25-fix2: 读取入口必须带出"源文件有没有 BOM"的事实，供写回跟随。
        File.WriteAllText(_path, MinimalDoc, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Asap131Parser.ParseFile(_path).Value!.SourceHasBom.Should().BeFalse();

        File.WriteAllBytes(_path, Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(MinimalDoc)).ToArray());
        Asap131Parser.ParseFile(_path).Value!.SourceHasBom.Should().BeTrue();
    }

    [Fact]
    public void Writer_ZeroEdit_NoBomSource_SaveIsByteIdentical()
    {
        // 用户人工验收 §11.8 第 4 样：无 BOM 的真机形态文件，零编辑存盘必须逐字节相等。
        // 旧实现恒写 UTF-8+BOM → 文件头多 3 字节（用户实踩）。
        var bytes = Encoding.UTF8.GetBytes(MinimalDoc);
        File.WriteAllBytes(_path, bytes);

        var doc = A2lDocument.LoadFromFile(_path);
        var outPath = _path + ".out";
        try
        {
            new A2lDocumentWriter().WriteToFile(doc, outPath);
            File.ReadAllBytes(outPath).Should().Equal(bytes);
        }
        finally { if (File.Exists(outPath)) File.Delete(outPath); }
    }

    [Fact]
    public void Writer_ZeroEdit_BomSource_SaveIsByteIdentical()
    {
        // 有 BOM 的源文件：BOM 保留，零编辑存盘同样逐字节相等。
        var bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(MinimalDoc)).ToArray();
        File.WriteAllBytes(_path, bytes);

        var doc = A2lDocument.LoadFromFile(_path);
        var outPath = _path + ".out";
        try
        {
            new A2lDocumentWriter().WriteToFile(doc, outPath);
            File.ReadAllBytes(outPath).Should().Equal(bytes);
        }
        finally { if (File.Exists(outPath)) File.Delete(outPath); }
    }

    [Fact]
    public void Writer_ZeroEdit_RealMachineSample_SaveIsByteIdentical()
    {
        // 真机锚点（spec §11.8）：App_merge_INCA.a2l 无 BOM。
        var samplePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "samples", "App_merge_INCA.a2l");
        var bytes = File.ReadAllBytes(samplePath);

        var doc = A2lDocument.LoadFromFile(samplePath);
        var outPath = _path + ".out";
        try
        {
            new A2lDocumentWriter().WriteToFile(doc, outPath);
            File.ReadAllBytes(outPath).Should().Equal(bytes);
        }
        finally { if (File.Exists(outPath)) File.Delete(outPath); }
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
