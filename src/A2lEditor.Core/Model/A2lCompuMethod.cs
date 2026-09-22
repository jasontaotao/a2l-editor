namespace A2lEditor.Core.Model;

public sealed record A2lCompuMethod(
    string Name,
    string LongIdentifier,
    string ConversionType,
    string Format,
    string Unit,
    double CoeffA,
    double CoeffB,
    double CoeffC,
    double CoeffD,
    double CoeffE,
    double CoeffF,
    LineRange SourceLines,

    // S1-T10: 未建模换算表体——"可复现的近似原文"（lexer 已去引号/反转义后重新加引号还原）；
    // 逐字节原文由 Task 11 的对象级 SourceText 负责，两者别混。非空 ⇔ 表体未建模。
    string? UnsupportedBody = null);
