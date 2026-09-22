using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

namespace A2lEditor.Core;

/// <summary>
/// Package facade. New capabilities (IF_DATA read entry, decode chain) hang here;
/// they no longer open their own public types (spec §3 决定 1, S1-T7).
/// </summary>
public static class Asap2PackageApi
{
    public static string PackageVersion => typeof(Asap2PackageApi).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public static ParseResult<A2lDocument> Parse(string text) => Asap131Parser.ParseText(text);
    public static ParseResult<A2lDocument> ParseFile(string path) => Asap131Parser.ParseFile(path);
}
