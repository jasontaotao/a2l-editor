using System.Linq;
using A2lEditor.Core;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>
/// S1-T16: PAG（1 位置项 + FREEZE_SUPPORTED flag）+ PGM（3 位置项）+ SECTOR（7 全位置项）
/// （spec §4.1 / a2l 808-824）。MAX_CTO_PGM=0 是生成器缺陷（spec §4.5）：模型原样存 0，
/// 由 CollectCrossChecks 报 Warning——绝不在模型里偷偷改成从机实配的 8。
/// </summary>
public class XcpPagPgmTests
{
    [Fact]
    public void RealSample_Pag_Pgm_Sector()
    {
        var xcp = SampleFiles.LoadReal().Modules.Single(m => m.IfDataXcp?.Pgm is not null).IfDataXcp!;
        xcp.Pag!.MaxSegments.Should().Be(1);
        xcp.Pag.FreezeSupported.Should().BeFalse("真机未声明 FREEZE_SUPPORTED");
        xcp.Pag.Missing.Should().BeEmpty();

        var pgm = xcp.Pgm!;
        pgm.PgmMode.Should().Be("PGM_MODE_ABSOLUTE");
        pgm.MaxSectors.Should().Be(1);
        pgm.MaxCtoPgm.Should().Be(0, "A2L 原样如此——缺陷由交叉检查报，不在模型里偷偷改成 8");
        pgm.MaxCtoPgmLine.Should().Be(814, "§4.5 报警要能指到 token 行");
        pgm.Missing.Should().BeEmpty();

        var s = pgm.Sectors.Single();
        s.Name.Should().Be("FLASH");
        s.Number.Should().Be(0);
        s.Address.Should().Be(0x10000000);
        s.Length.Should().Be(0x8000);
        new[] { s.ClearIdentifier, s.ProgrammingIdentifier, s.CodingIdentifier }
            .Should().AllBeEquivalentTo(0u);
        s.Missing.Should().BeEmpty();
    }

    [Fact]
    public void MaxCtoPgm_Zero_Is_Reported_As_Suspicious()
    {
        var notes = Asap2PackageApi.CollectCrossChecks(SampleFiles.LoadReal());
        var n = notes.Single(x => x.Kind == CrossCheckKind.MaxCtoPgmZero);
        n.Message.Should().Contain("生成缺陷").And.Contain("8");   // spec §4.5：从机实配 8（Xcp_Cfg.c:39）
        n.Severity.Should().Be(ErrorSeverity.Warning);
        n.Lines.Should().Contain(814, "行号指到 PGM 里 MAX_CTO_PGM 值 token（spec §4.5）");
    }

    [Fact]
    public void MaxCtoPgm_NonZero_Is_Not_Reported()
    {
        const string doc = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin PGM\n PGM_MODE_ABSOLUTE 0x01 0x08\n" +
            "/end PGM\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var notes = Asap2PackageApi.CollectCrossChecks(Asap131Parser.ParseText(doc).Value!);
        notes.Should().NotContain(x => x.Kind == CrossCheckKind.MaxCtoPgmZero);
    }

    [Fact]
    public void Unknown_PgmMode_Value_Degrades_The_Whole_Pgm_Block()
    {
        // PGM_MODE 枚举值不在 schema 码表 → 整块降级（§4.8 不猜），SECTOR 原样保真。
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin PGM\n PGM_MODE_WEIRD 0x01 0x00\n" +
            " /begin SECTOR\n  \"FLASH\" 0x00 0x10000000 0x8000 0x00 0x00 0x00\n /end SECTOR\n" +
            "/end PGM\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        r.Errors.Should().Contain(e => e.Severity == ErrorSeverity.Warning &&
            e.Message.Contains("PGM") && e.Message.Contains("PGM_MODE"));
        var xcp = r.Value!.Modules[0].IfDataXcp!;
        xcp.Pgm.Should().BeNull("整块降级 = 不建模");
        xcp.Missing.Should().Contain(f => f.Field == "PGM_MODE");
        xcp.Unmodelled.Single().RawText.Should().Contain("SECTOR", "整块降级 = 原样保真");
    }

    [Fact]
    public void Sector_Address_Beyond_Uint_Is_Accepted_As_Ulong()
    {
        // A2ML 注释：SECTOR_ADDRESS/SECTOR_LENGTH 语义是 ulong（schema 枚举形态仍按数字 token 收）。
        const string doc = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin PGM\n PGM_MODE_ABSOLUTE 0x01 0x08\n" +
            " /begin SECTOR\n  \"BIG\" 0x00 0x180000000 0x8000 0x00 0x00 0x00\n /end SECTOR\n" +
            "/end PGM\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var pgm = Asap131Parser.ParseText(doc).Value!.Modules[0].IfDataXcp!.Pgm!;
        pgm.Sectors.Single().Address.Should().Be(0x180000000);
    }

    [Fact]
    public void Sector_Number_Over_Uchar_Bound_Degrades_The_Whole_Pgm_Block()
    {
        // schema 把 SECTOR_NUMBER 声明为 uchar；0x100 越界 = 值形态不符 → 整块降级
        //（与 T15 的 tagged uchar 界限同一口径）。
        const string bad = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin PGM\n PGM_MODE_ABSOLUTE 0x01 0x08\n" +
            " /begin SECTOR\n  \"FLASH\" 0x100 0x10000000 0x8000 0x00 0x00 0x00\n /end SECTOR\n" +
            "/end PGM\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var r = Asap131Parser.ParseText(bad);
        var xcp = r.Value!.Modules[0].IfDataXcp!;
        xcp.Pgm.Should().BeNull();
        xcp.Missing.Should().Contain(f => f.Field == "SECTOR_NUMBER" && f.Reason.Contains("uchar"));
    }

    [Fact]
    public void FreezeSupported_Tag_Is_Recognized_As_Flag()
    {
        // 真机未用，但 PAG 的 FREEZE_SUPPORTED 是无值旗标：出现即 true，不能当未知 token 吞。
        const string doc = "ASAP2_VERSION 1 40\n/begin PROJECT P \"c\"\n/begin MODULE M \"m\"\n" +
            "/begin IF_DATA XCP\n/begin PAG\n 0x02\n FREEZE_SUPPORTED\n" +
            "/end PAG\n/end IF_DATA\n" +
            "/end MODULE\n/end PROJECT\n";
        var pag = Asap131Parser.ParseText(doc).Value!.Modules[0].IfDataXcp!.Pag!;
        pag.MaxSegments.Should().Be(2);
        pag.FreezeSupported.Should().BeTrue();
        pag.Missing.Should().BeEmpty();
    }
}
