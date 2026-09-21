using System.IO;
using System.Security.Cryptography;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

namespace A2lEditor.Core.Tests.Samples;

internal static class SampleFiles
{
    public const string RealPath = "samples/App_merge_INCA.a2l";
    public const string RealOriginalPath =
        @"D:\claude_proj2\src\S32K148_EAS_EB_3399A\EAS_Cfg\SwcComponents\App_merge_INCA.a2l";

    public static A2lDocument LoadReal() => A2lDocument.LoadFromFile(RealPath);

    /// Task 23 的快照指纹要用；现在建好，免得那边再开一份私有实现。
    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// 把"Unknown block X, preserved verbatim"这类警告按块名归类。
    public static IReadOnlyDictionary<string, int> WarningCensus(ParseResult<A2lDocument> result) =>
        result.Errors
            .Where(e => e.Severity == ErrorSeverity.Warning)
            .Select(e =>
            {
                int s = e.Message.IndexOf("Unknown block ", StringComparison.Ordinal);
                if (s < 0) return "<other>";
                int t = e.Message.IndexOf(',', s + 14);
                return t < 0 ? "<other>" : e.Message.Substring(s + 14, t - s - 14);
            })
            .GroupBy(x => x)
            .ToDictionary(g => g.Key, g => g.Count());
}
