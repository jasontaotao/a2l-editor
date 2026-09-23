using System;
using A2lEditor.Core.Parsing;
using UtfUnknown;

namespace A2lEditor.Core.Model;

public sealed record A2lDocument(
    A2lVersion Version,
    string ProjectName,
    string ProjectComment,
    string HeaderComment,
    A2lModCommon? ModCommon,
    IReadOnlyList<A2lModule> Modules,
    string RawText,
    int SourceLineCount,
    IReadOnlyList<A2lUnknownBlock>? UnknownBlocks = null,
    string? SourceEncoding = null,
    bool HasSemanticEdits = false,
    // S1-T25-fix2: 源文件是否带 BOM（加载时实测），写回时跟随以保字节级零差异（spec §11.8）。
    bool SourceHasBom = false,
    // S1-fix5b: 源文件 ASAP2_VERSION 的 minor 数值原文（如 "40"）。语义 emit 优先
    // 回写原文，null（程序构造/旧档）时回退 Version enum 映射。
    string? SourceVersionText = null,
    // S1-fix5b: 文件前导原文——首个 ASAP2_VERSION 行（无版本行时 /begin PROJECT 行）
    // 之前的全部内容（注释/CANAPE 头/空行），逐字保留；null 时语义 emit 不补前导。
    string? SourcePreamble = null)
{
    /// <summary>PROJECT 级未建模块的逐字保留（v0.21 B1）。恒非空。</summary>
    public IReadOnlyList<A2lUnknownBlock> UnknownBlockList =>
        UnknownBlocks ?? Array.Empty<A2lUnknownBlock>();

    public int TotalMeasurementCount =>
        Modules.Sum(m => m.Measurements.Count);

    public int TotalCharacteristicCount =>
        Modules.Sum(m => m.Characteristics.Count);

    // v0.21 B5: 统一加载入口 —— UtfUnknown 检测编码（BOM 感知），记录 SourceEncoding。
    public static A2lDocument LoadFromFile(string path)
    {
        var (text, encodingWebName, hasBom) = A2lTextFileReader.ReadText(path);
        var parseResult = Asap131Parser.ParseText(text);
        return parseResult.Value is null
            ? throw new InvalidOperationException($"Failed to parse A2L file: {path}")
            : parseResult.Value with { SourceEncoding = encodingWebName, SourceHasBom = hasBom };
    }

    /// <summary>v0.21 C2-1: 异步加载——读取不阻塞调用线程，解析走后台线程。</summary>
    public static async Task<A2lDocument> LoadFromFileAsync(string path, CancellationToken ct = default)
    {
        var (text, encodingWebName, hasBom) = await A2lTextFileReader.ReadTextAsync(path, ct).ConfigureAwait(false);
        var parseResult = await Asap131Parser.ParseTextAsync(text, ct).ConfigureAwait(false);
        return parseResult.Value is null
            ? throw new InvalidOperationException($"Failed to parse A2L file: {path}")
            : parseResult.Value with { SourceEncoding = encodingWebName, SourceHasBom = hasBom };
    }
}