using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Tests.Samples;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.RoundTrip;

/// <summary>
/// S1-T12 Step 1: 常绿守卫 #1 —— 语义 emit 等价（spec §8 第 2 条断言）。
/// 强制语义路径写出 → 重解析 → 模型指纹逐项一致。指纹实现放 SaveGuard
/// （运行时存盘拦截复用同一份）；这里锚定两个真机样本，期望值就是"等价"。
/// </summary>
public class SemanticEmitEquivalenceTests
{
    [Theory]
    [InlineData("samples/BmsModel.a2l")]
    [InlineData("samples/App_merge_INCA.a2l")]
    public void SemanticEmit_ThenReparse_Keeps_Fingerprint(string path)
    {
        var doc = A2lDocument.LoadFromFile(path);

        var emitted = new A2lDocumentWriter()
            .EmitToString(doc with { RawText = "", HasSemanticEdits = true });
        var reparsed = Asap131Parser.ParseText(emitted).Value!;

        SaveGuard.Fingerprint(reparsed).Should().Be(SaveGuard.Fingerprint(doc),
            "语义 emit 后重解析的模型必须与原模型指纹一致");
    }
}