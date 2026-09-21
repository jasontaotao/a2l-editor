namespace A2lEditor.Core.Addressing;

public sealed record MapCoverageReport(
    int TotalMapSymbols,
    int MatchedInA2l,
    int MissingFromA2l,
    IReadOnlyList<string> ExtraInA2l);
