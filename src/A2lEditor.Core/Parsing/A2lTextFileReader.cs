using System.Text;
using UtfUnknown;

namespace A2lEditor.Core.Parsing;

/// <summary>
/// 唯一文件读取入口（v0.21 B5）。UtfUnknown 做 BOM 感知字符集检测；
/// ASCII 升级为 UTF-8；BOM 从文本中剥离。取代 ParseFile 里失效的
/// "UTF-8 → GB18030" 回退（死代码：GetString 从不抛出，且 GetEncoding("GB18030")
/// 在无 CodePages provider 的 .NET 上会抛异常）。
/// </summary>
public static class A2lTextFileReader
{
    public static (string Text, string EncodingWebName, bool HasBom) ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Decode(bytes);
    }

    /// <summary>v0.21 C2-1: 异步读入（检测/解码在后台线程——UtfUnknown 检测对大文件是 O(N)，
    /// 不能在调用线程执行）；检测/解码逻辑与同步版共用。</summary>
    public static async Task<(string Text, string EncodingWebName, bool HasBom)> ReadTextAsync(
        string path, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return await Task.Run(() => Decode(bytes), ct).ConfigureAwait(false);
    }

    private static (string Text, string EncodingWebName, bool HasBom) Decode(byte[] bytes)
    {
        CodePagesEncodingSupport.EnsureRegistered();
        var detected = CharsetDetector.DetectFromBytes(bytes);
        var encoding = ResolveEncoding(detected);
        var text = encoding.GetString(bytes);
        var hasBom = detected.Detected is { HasBOM: true } && text.Length > 0 && text[0] == '\uFEFF';
        if (hasBom)
        {
            text = text[1..];
        }
        // S1-T25-fix2: HasBom 随文本带出——写回时 BOM 跟随源形态（spec §11.8 存盘零差异）。
        return (text, encoding.WebName, hasBom);
    }

    private static Encoding ResolveEncoding(DetectionResult result)
    {
        var webName = result.Detected?.Encoding?.WebName;
        if (string.IsNullOrEmpty(webName) ||
            webName.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) ||
            webName.Equals("ascii", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8;   // ASCII ⊂ UTF-8，安全升级
        }
        try { return Encoding.GetEncoding(webName); }
        catch (ArgumentException) { return Encoding.UTF8; }
    }
}
