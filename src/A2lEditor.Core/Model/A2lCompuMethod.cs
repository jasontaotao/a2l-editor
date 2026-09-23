namespace A2lEditor.Core.Model;

public sealed record A2lCompuMethod(
    string Name,
    string LongIdentifier,
    string ConversionType,
    string Format,
    string Unit,

    // S1-T20: 换算的权威（多态代数）；ConversionType 字符串仅用于显示与 Diff。
    CompuConversion Conversion,
    LineRange SourceLines,

    // S1-T10: 建模换算之外剩下的表体尾巴（如 RAT_FUNC 后的 EXTENDED_LIMITS）——
    // "可复现的近似原文"（lexer 已去引号/反转义后重新加引号还原）；
    // 逐字节原文由 Task 11 的对象级 SourceText 负责，两者别混。非空 ⇔ 有尾巴未入模。
    string? UnsupportedBody = null);
