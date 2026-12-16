using A2lEditor.Core.Skeleton;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Skeleton;

public class ElfObjectCollectorTests
{
    [Fact]
    public void Collect_MiniMapFixture_ReturnsThreeObjects()
    {
        var objs = ElfObjectCollector.Collect("samples/MiniMapFixture.elf");

        objs.Should().HaveCount(3);
        objs.Select(o => o.Name).Should().Contain(new[] { "Battery_Voltage", "Cell_Temperature", "Pack_Current" });
        objs.Should().OnlyContain(o => o.Address == 0x08000000UL && o.Size == 4u);
    }

    [Fact]
    public void Collect_ExcludesDotAndDollarPrefixedNames()
    {
        var objs = ElfObjectCollector.Collect("samples/MiniMapFixture.elf");

        objs.Should().OnlyContain(o => !o.Name.StartsWith('.') && !o.Name.StartsWith('$'));
    }

    [Fact]
    public void Collect_MissingFile_ThrowsFileNotFoundException()
    {
        FluentActions.Invoking(() => ElfObjectCollector.Collect("samples/nope.elf"))
            .Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void LoadDebugInfo_MiniMapFixtureWithoutDebugInfo_ReturnsNull()
    {
        var bytes = ElfObjectCollector.LoadDebugInfo("samples/MiniMapFixture.elf");

        bytes.Should().BeNull();
    }
}
