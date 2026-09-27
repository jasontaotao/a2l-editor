using System.Reflection;
using System.Text.RegularExpressions;
using A2lEditor.App.Diff;
using A2lEditor.App.ObjectDetails;
using A2lEditor.App.RecentFiles;
using A2lEditor.App.ViewModels;
using A2lEditor.App.Views;
using A2lEditor.Core.Parsing;
using FluentAssertions;
using Xunit;

namespace A2lEditor.App.Tests;

/// <summary>
/// P2（评审 §4-5）：XAML 绑定守卫。把 App 全部 .xaml 里的 {Binding ...} 路径
/// 提出来，首段必须命中候选 DataContext 类型的公开属性之一。
/// 已知局限（评审口径内）：面板的 DataContext 由继承/代码后置决定，这里对
/// "候选类型并集"校验——抓得住"VM 属性改名/删除"这类整片失效，抓不住恰好
/// 撞上别的候选类型属性的笔误。
/// </summary>
public class XamlBindingGuardTests
{
    private static readonly string AppSourceDir = LocateAppSourceDir();

    private static readonly HashSet<string> KnownProperties =
        typeof(MainWindowViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Concat(typeof(ParseError).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Concat(typeof(RecentFileEntry).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Concat(typeof(DetailRow).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Concat(typeof(MapUpdateRow).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Concat(typeof(DiffEntryBuilder.DiffEntryRow).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Concat(typeof(ChangeItem).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

    public static TheoryData<string, string, string> Bindings()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var xaml in Directory.EnumerateFiles(AppSourceDir, "*.xaml", SearchOption.AllDirectories))
        {
            if (xaml.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(xaml);
            foreach (Match m in Regex.Matches(text, @"\{Binding\s+([^}]+)\}"))
            {
                var raw = m.Groups[1].Value.Trim();
                if (raw.Length == 0) continue; // {Binding} 直绑 ItemsSource，无路径
                data.Add(Path.GetFileName(xaml), raw, ExtractPath(raw));
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Bindings))]
    public void BindingPaths_ResolveAgainstKnownDataContexts(string xamlFile, string raw, string path)
    {
        KnownProperties.Should().Contain(path,
            $"{xamlFile} 的绑定 {{{raw}}} 没有任何候选 DataContext 类型持有属性 '{path}'" +
            "——VM 改名/删除会让这一片绑定静默失联");
    }

    /// <summary>取路径首段：剥 Path= 前缀、DataContext. 前缀、逗号后的 Mode 等。</summary>
    private static string ExtractPath(string raw)
    {
        var head = raw.Split(',')[0].Trim();
        if (head.StartsWith("Path=", StringComparison.OrdinalIgnoreCase)) head = head[5..].Trim();
        if (head.StartsWith("DataContext.", StringComparison.Ordinal)) head = head["DataContext.".Length..];
        if (head.StartsWith("/", StringComparison.Ordinal)) head = head[1..]; // current-item 前缀
        var dot = head.IndexOf('.');
        var first = dot > 0 ? head[..dot] : head;
        // 带索引器（如 Items[i]）的路径不在本守卫范围，标记为已知豁免。
        return first.Contains('[') ? first[..first.IndexOf('[')] : first;
    }

    private static string LocateAppSourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir!.FullName, "src", "A2lEditor.App");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException("A2lEditor.App 源目录未找到（从测试输出目录向上找了 10 层）");
    }
}
