using System.Text;

namespace A2lEditor.Core.Serialization;

internal static class StringLiteralEscaper
{
    // S1-T25-fix3（defect B）：转义保真规则与 lexer ReadString 互为镜像——
    // ASAP2 规范不定义字符串转义，`\`+任意字符 的对子原样保留（不解码、
    // 不翻倍）。否则真机 571 处含 `\n` 的描述串会被滚雪球：emit `\\n` →
    // 重解析 `\\n` → 再 emit `\\\\n`。只有"独立"的 `"` 才写成 `\"`
    //（来源：程序化构造的模型值；源文件里的 `\"` 已带反斜杠成对保留）。
    // 控制字符（真实换行等）不经转义直接通过——lexer 原生支持多行字符串。

    /// <summary>Escape a string for A2L output. Pair-copy rule: see class comment.</summary>
    public static string Escape(string s)
    {
        if (s is null) throw new ArgumentNullException(nameof(s));
        if (s.Length == 0) return s;

        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                sb.Append(c);
                sb.Append(s[i + 1]);
                i++;
            }
            else if (c == '"')
            {
                sb.Append("\\\"");
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Emit a multi-line string literal directly to a TextWriter (sibling of Escape).
    /// Pair-copy rule identical to Escape; CR is skipped to handle Windows line
    /// endings; real newlines pass through for multi-line string support.
    /// </summary>
    public static void EmitMultiLine(TextWriter sw, string? s)
    {
        if (string.IsNullOrEmpty(s)) return;
        sw.Write('"');
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '\\' && i + 1 < s.Length)
            {
                sw.Write(ch);
                sw.Write(s[i + 1]);
                i++;
            }
            else if (ch == '"') sw.Write("\\\"");
            else if (ch == '\n') sw.Write('\n');   // 真实换行（多行注释支持）
            else if (ch == '\r') { }               // skip CR (Windows line endings)
            else sw.Write(ch);
        }
        sw.Write('"');
    }
}
