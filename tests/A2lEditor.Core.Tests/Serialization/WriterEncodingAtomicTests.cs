using System.Text;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Serialization;

/// <summary>
/// 2026-09-27 评审 P0-1/P0-2/P0-4 回归：编码保真（实验 1）、原子写、SaveGuard 落盘接线。
/// 此前：GB18030 文件零编辑存盘被静默转成 UTF-8（684KB→700KB 全文件 diff）、
/// 写盘非原子（断电留半截文件）、守卫挂在"构造上恒等"的路径上永远不响。
/// </summary>
public class WriterEncodingAtomicTests : IDisposable
{
    private readonly string _dir;

    public WriterEncodingAtomicTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "a2l-writer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private const string DocWithChinese =
        "/begin PROJECT 项目P \"中文注释\"\n" +
        "/begin MODULE M \"模块\"\n" +
        "/begin MEASUREMENT V \"电压\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x1000\n" +
        "/end MEASUREMENT\n" +
        "/end MODULE\n" +
        "/end PROJECT\n";

    // 实验 1 钉约：GB18030 文件零编辑存盘必须逐字节一致（此前被静默转成 UTF-8）。
    [Fact]
    public void WriteToFile_UneditedGb18030_IsByteForByteIdentical()
    {
        var path = Path.Combine(_dir, "gb.a2l");
        var gb = Encoding.GetEncoding("GB18030");
        File.WriteAllBytes(path, gb.GetBytes(DocWithChinese));
        var original = File.ReadAllBytes(path);

        var doc = A2lDocument.LoadFromFile(path);
        var writer = new A2lDocumentWriter();
        var used = writer.WriteToFile(doc, path);

        used.WebName.Should().Be(doc.SourceEncoding, "源编码必须原样写回（ResolveEncoding 认 CodePages 编码）");
        File.ReadAllBytes(path).Should().Equal(original, "零编辑存盘 = 逐字节一致（评审实验 1）");
        File.Exists(path + ".tmp").Should().BeFalse("原子写不得残留 temp");
    }

    // 无损判定：ASCII 检出的源编码表示不了新增字符（中文）→ 回落 UTF-8，字符不丢。
    [Fact]
    public void WriteToFile_UnrepresentableCharacter_FallsBackToUtf8()
    {
        var path = Path.Combine(_dir, "forced-ascii.a2l");
        var doc = new A2lDocument(A2lVersion.V1_31, "P", "c", "", null,
            Array.Empty<A2lModule>(), DocWithChinese, 6,
            SourceEncoding: "us-ascii", SourceHasBom: false);

        var writer = new A2lDocumentWriter();
        var used = writer.WriteToFile(doc, path);

        used.WebName.Should().Be("utf-8", "源编码表示不了的字符必须回落 UTF-8 而不是写成 '?'");
        File.ReadAllText(path).Should().Contain("电压");
    }

    // P0-1：覆盖既有文件 = temp + File.Replace，成功后无 temp 残留。
    [Fact]
    public void WriteToFile_OverExistingFile_ReplacesContent_NoTmpResidue()
    {
        var path = Path.Combine(_dir, "atomic.a2l");
        File.WriteAllText(path, "OLD");

        var doc = new A2lDocument(A2lVersion.V1_31, "P", "c", "", null,
            Array.Empty<A2lModule>(), "NEW", 1);
        var writer = new A2lDocumentWriter();
        writer.WriteToFile(doc, path);

        File.ReadAllText(path).Should().Be("NEW");
        Directory.GetFiles(_dir, "*.tmp").Should().BeEmpty();
    }

    // 2026-09-27 评审三轮 ⑤：temp 名必须唯一。固定 "目标.tmp" 时，用户自己放在那里的
    // 同名文件会被当 temp 覆盖、再改名上目标——实测被吃掉一份 "IMPORTANT DATA"。
    [Fact]
    public void WriteToFile_DoesNotConsumeExistingTmpNamedFile()
    {
        var path = Path.Combine(_dir, "keep.a2l");
        var neighbour = path + ".tmp";
        File.WriteAllText(path, "OLD");
        File.WriteAllText(neighbour, "IMPORTANT DATA");

        var doc = new A2lDocument(A2lVersion.V1_31, "P", "c", "", null,
            Array.Empty<A2lModule>(), "NEW", 1);
        new A2lDocumentWriter().WriteToFile(doc, path);

        File.ReadAllText(path).Should().Be("NEW");
        File.ReadAllText(neighbour).Should().Be("IMPORTANT DATA",
            "别人的文件不是我的临时垫脚石");
    }

    // P0-1：写失败（目标被占用）时原文件字节必须原封不动——半截 A2L 比旧文件更糟。
    [Fact]
    public void WriteToFile_WhenTargetLocked_OriginalBytesUnchanged()
    {
        var path = Path.Combine(_dir, "locked.a2l");
        File.WriteAllText(path, "ORIGINAL");

        var doc = new A2lDocument(A2lVersion.V1_31, "P", "c", "", null,
            Array.Empty<A2lModule>(), "NEW", 1);
        var writer = new A2lDocumentWriter();
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var act = () => writer.WriteToFile(doc, path);
            act.Should().Throw<IOException>("目标被占用必须报错而不是部分写入");
        }
        File.ReadAllText(path).Should().Be("ORIGINAL", "写失败时原文件字节不动（原子写）");
        Directory.GetFiles(_dir, "*.tmp").Should().BeEmpty();
    }

    // P0-4：HasSemanticEdits 的文档落盘必须过 SaveGuard——emit→重解析指纹不等价
    // 拒绝写盘（PROJECT 名内嵌换行：emit 出的文本重解析必然不等价，守卫在生产
    // 落盘点上第一次真正有机会响）。
    [Fact]
    public void WriteToFile_SemanticEdits_FingerprintMismatch_ThrowsAndDoesNotWrite()
    {
        var path = Path.Combine(_dir, "guarded.a2l");
        File.WriteAllText(path, "OLD");

        var doc = new A2lDocument(A2lVersion.V1_31, "Bad\nName", "c", "", null,
            Array.Empty<A2lModule>(), "", 0, HasSemanticEdits: true);
        var writer = new A2lDocumentWriter();
        var act = () => writer.WriteToFile(doc, path);

        act.Should().Throw<SaveGuardRefusedException>();
        File.ReadAllText(path).Should().Be("OLD", "守卫拒绝时不得写盘");
    }

    // P0-4 反向钉约：合法编辑（WithEditedAddress 清 SourceText）不得被守卫误伤。
    [Fact]
    public void WriteToFile_SemanticEdits_LegitAddressEdit_Passes()
    {
        var path = Path.Combine(_dir, "legit.a2l");
        File.WriteAllText(path, MinimalDoc);

        var doc = A2lDocument.LoadFromFile(path);
        var meas = doc.Modules[0].Measurements[0].WithEditedAddress(0x2000, "0x2000");
        var edited = doc with
        {
            Modules = new[] { doc.Modules[0] with { Measurements = new[] { meas } } },
            HasSemanticEdits = true,
        };

        var writer = new A2lDocumentWriter();
        var act = () => writer.WriteToFile(edited, path);
        act.Should().NotThrow("合法编辑不得被守卫误伤");
        File.ReadAllText(path).Should().Contain("0x2000");
    }

    private const string MinimalDoc =
        "/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
        "/begin MEASUREMENT V \"v\" UBYTE CM 1 1 0 100 ECU_ADDRESS 0x1000\n" +
        "/end MEASUREMENT\n/end MODULE\n/end PROJECT\n";
}
