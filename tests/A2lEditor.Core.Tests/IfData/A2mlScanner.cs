using System.Text.RegularExpressions;

namespace A2lEditor.Core.Tests.IfData;

/// <summary>A2ML 里一个位置项：注释抓到的名字（抓不到为 null）、类型原文、枚举值表。</summary>
public sealed record A2mlField(string? Name, string Kind, IReadOnlyList<(string Name, int Value)>? EnumValues);

/// <summary>
/// S1-T19 专用轻量 A2ML 扫描器（spec §7.4 外部约束）：逐行 + 花括号计数，
/// 从真机样本的 /begin A2ML … /end A2ML 提取 struct/taggedstruct/taggedunion 定义，
/// 供对账测试核对 XcpSchema 的位置前缀/类型/字段名/枚举值是否与 A2L 自带 A2ML 一致。
/// 不求完整 A2ML 语法（不写 ATL），只保证本样本这套行式书写能被忠实读出。
/// </summary>
public sealed partial class A2mlScanner
{
    private readonly Dictionary<string, IReadOnlyList<string>> _structs = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> StructNames => _structs.Keys;

    public static A2mlScanner FromSample(string a2lPath)
    {
        var lines = File.ReadAllLines(a2lPath);
        var body = new List<string>();
        var inA2ml = false;
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (t == "/begin A2ML") { inA2ml = true; continue; }
            if (t == "/end A2ML") break;
            if (inA2ml) body.Add(l);
        }
        var s = new A2mlScanner();
        s.CollectStructs(body);
        return s;
    }

    // ------------------------------------------------------------------
    // 第一遍：收 struct / taggedstruct / taggedunion 的体（含内层块行，原样保留）。
    // 三种头形态都收：具名定义（struct Protocol_Layer {）、内联块（block "SECTOR"
    // struct {）、tag 内联（"BLOCK" taggedstruct {）——EVENT、DAQ_LIST、SECTOR、
    // ADDRESS_MAPPING 在本样本里都是内联块（A2ML 213/183/262/333 行），按 tag 名注册。
    // 嵌套定义靠"逐行扫每个头"自然收入，互不干扰。
    // ------------------------------------------------------------------
    private void CollectStructs(IReadOnlyList<string> body)
    {
        var code = body.Select(StripComments).ToList();
        for (var i = 0; i < body.Count; i++)
        {
            var m = StructHeader().Match(code[i]);
            if (!m.Success) continue;

            // 花括号计数收体：头行的 { 计 1，收到配平为止（括号一律看去注释后的文本）。
            var depth = 0;
            var end = -1;
            for (var j = i; j < body.Count; j++)
            {
                foreach (var c in code[j])
                {
                    if (c == '{') depth++;
                    else if (c == '}') depth--;
                }
                if (depth <= 0) { end = j; break; }
            }
            if (end < 0 || depth != 0) continue;

            var structBody = new List<string>();
            for (var j = i + 1; j <= end; j++) structBody.Add(body[j]);
            _structs[ResolveHeader(m)] = structBody;
        }
    }

    // 位置前缀 = 从体首到第一个 tagged 项（"MAX_ODT" / (block "…") / taggedstruct|taggedunion
    // 关键字）之前的匿名项序列。位置项支持 uint/uchar/ushort/ulong/word/int/long、
    // char[n]、跨多行的 enum { … }。
    public IReadOnlyList<A2mlField> PositionalOf(string structName)
    {
        if (!_structs.TryGetValue(structName, out var body))
            throw new KeyNotFoundException(
                $"A2mlScanner: struct '{structName}' not found; known: {string.Join(", ", _structs.Keys)}");

        var fields = new List<A2mlField>();
        for (var i = 0; i < body.Count; i++)
        {
            var code = StripComments(body[i]).Trim();
            if (code.Length == 0) continue;

            // tagged 项开始 → 位置前缀结束
            if (code.StartsWith("\"") || code.StartsWith("(") || code.StartsWith("block \"") ||
                code.StartsWith("taggedstruct") || code.StartsWith("taggedunion"))
                break;

            var scalar = ScalarType().Match(code);
            if (scalar.Success)
            {
                fields.Add(new A2mlField(NameOf(body[i], null), scalar.Groups[1].Value, null));
                continue;
            }

            var charArr = CharArrayType().Match(code);
            if (charArr.Success)
            {
                fields.Add(new A2mlField(NameOf(body[i], null), $"char[{charArr.Groups[1].Value}]", null));
                continue;
            }

            if (code.StartsWith("enum"))
            {
                var values = CollectEnumValues(body, code, i, out var last);
                fields.Add(new A2mlField(NameOf(body[last], values), "enum", values));
                i = last;
                continue;
            }

            // 位置级内联 struct { … }（本样本 10 块的位置前缀没有，防御性跳过）
            if (code.StartsWith("struct") || code.StartsWith("taggedunion"))
                i = SkipBalanced(body, code, i);
        }
        return fields;
    }

    /// <summary>按 tag 名数枚举值（如 "OPTIONAL_CMD"：A2ML 35-88 的 ("OPTIONAL_CMD" enum { … })*）。</summary>
    public int EnumValueCount(string tagName)
    {
        foreach (var body in _structs.Values)
        {
            for (var i = 0; i < body.Count; i++)
            {
                var code = StripComments(body[i]).Trim();
                if (!code.Contains("\"" + tagName + "\" enum")) continue;
                return CollectEnumValues(body, code, i, out _).Count;
            }
        }
        throw new KeyNotFoundException($"A2mlScanner: enum tag '{tagName}' not found");
    }

    /// <summary>按 tag 名取枚举值全序列（T23 承接 T19 F1：OPTIONAL_CMD 52 条逐条对账用）。</summary>
    public IReadOnlyList<(string Name, int Value)> EnumValuesOf(string tagName)
    {
        foreach (var body in _structs.Values)
        {
            for (var i = 0; i < body.Count; i++)
            {
                var code = StripComments(body[i]).Trim();
                if (!code.Contains("\"" + tagName + "\" enum")) continue;
                return CollectEnumValues(body, code, i, out _);
            }
        }
        throw new KeyNotFoundException($"A2mlScanner: enum tag '{tagName}' not found");
    }
    // enum { … } 跨多行：从起始行走到配平的收括号，收 "NAME" = value 序列，返回结束行号。
    private static List<(string Name, int Value)> CollectEnumValues(
        IReadOnlyList<string> body, string firstCode, int start, out int lastLine)
    {
        var values = new List<(string, int)>();
        var depth = 0;
        lastLine = start;
        for (var j = start; j < body.Count; j++)
        {
            var code = j == start ? firstCode : StripComments(body[j]);
            foreach (var c in code)
            {
                if (c == '{') depth++;
                else if (c == '}') depth--;
            }

            foreach (Match m in EnumValueEntry().Matches(code))
                values.Add((m.Groups[1].Value, int.Parse(m.Groups[2].Value)));

            if (depth <= 0 && j > start)
            {
                lastLine = j;
                return values;
            }
            lastLine = j;
        }
        throw new FormatException($"A2mlScanner: enum starting at body line {start} is never closed");
    }

    // 名字抓取：行尾 /* … */ 里冒号前那段（必须长得像标识符）。两条防呆：
    // 1) 抓到的是该字段自己枚举值的名字 → 注释在讲枚举值不是字段名（真机 141 行
    //    "OVERLOAD_INDICATION_PID: …"、221 行 "DAQ: …"），按无名处理；
    // 2) 抓不到（无冒号 / 非标识符）→ null。
    private static string? NameOf(string rawLine, IReadOnlyList<(string Name, int Value)>? enumValues)
    {
        var m = TrailingComment().Match(rawLine);
        if (!m.Success) return null;
        var comment = m.Groups[1].Value;
        var colon = comment.IndexOf(':');
        if (colon <= 0) return null;
        var name = comment[..colon].Trim();
        if (!Identifier().IsMatch(name)) return null;
        if (enumValues is not null && enumValues.Any(v => v.Name == name)) return null;
        return name;
    }

    /// <summary>去 /* … */ 注释（成对的先去；未闭合的截掉其后内容——本样本多行注释以 /* 开头延续到下一行）。</summary>
    private static string StripComments(string line)
    {
        var s = CommentSpan().Replace(line, " ");
        var open = s.IndexOf("/*", StringComparison.Ordinal);
        return open >= 0 ? s[..open] : s;
    }

    // 跳过一个配平的 {…} 块（防御路径用），返回最后一行下标。
    private static int SkipBalanced(IReadOnlyList<string> body, string firstCode, int start)
    {
        var depth = 0;
        for (var j = start; j < body.Count; j++)
        {
            var code = j == start ? firstCode : StripComments(body[j]);
            foreach (var c in code)
            {
                if (c == '{') depth++;
                else if (c == '}') depth--;
            }
            if (depth <= 0 && j > start) return j;
        }
        return body.Count - 1;
    }

    // 具名用 name 组；内联用 tag 组（block 形态 tag / tag 形态 tag2）。
    private static string ResolveHeader(Match m)
    {
        if (m.Groups["name"].Success && m.Groups["name"].Value.Length > 0)
            return m.Groups["name"].Value;
        if (m.Groups["tag"].Success && m.Groups["tag"].Value.Length > 0)
            return m.Groups["tag"].Value;
        return m.Groups["tag2"].Value;
    }

    // 三种头形态：
    //   具名定义        struct Protocol_Layer {        （A2ML 14 行）
    //   内联块（block）  block "SECTOR" struct {        （A2ML 262 行）
    //   内联块（tag）    "BLOCK" taggedstruct {         （A2ML 90 行）
    [GeneratedRegex(@"\b(?:struct|taggedstruct|taggedunion)\s+(?<name>[A-Za-z_]\w*)\s*\{
                            |\bblock\s+""(?<tag>[A-Za-z_]\w*)""\s+(?:struct|taggedstruct|taggedunion)\s*\{
                            |""(?<tag2>[A-Za-z_]\w*)""\s+(?:struct|taggedstruct|taggedunion)\s*\{",
        RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex StructHeader();

    [GeneratedRegex(@"^\b(uint|uchar|ushort|ulong|word|int|long)\s*;")]
    private static partial Regex ScalarType();

    [GeneratedRegex(@"^char\s*\[\s*(\d+)\s*\]\s*;")]
    private static partial Regex CharArrayType();

    [GeneratedRegex(@"""([A-Za-z_]\w*)""\s*=\s*(\d+)")]
    private static partial Regex EnumValueEntry();

    [GeneratedRegex(@"/\*([^\r\n]*)")]
    private static partial Regex TrailingComment();

    [GeneratedRegex(@"^[A-Za-z_]\w*$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"/\*.*?\*/")]
    private static partial Regex CommentSpan();
}




