namespace A2lEditor.Core.Model;

/// <summary>解析器未建模的 ASAP2 块（IF_DATA/FUNCTION/COMPU_VTAB/…）的逐字副本（v0.21 B1）。</summary>
public sealed record A2lUnknownBlock(
    string BlockType,
    string RawText,
    LineRange SourceLines);
