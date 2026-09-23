namespace A2lEditor.Core.Addressing;

public interface IMapSymbolTableAdapter
{
    IReadOnlyList<MapSymbol> LoadSymbols(string mapPath);
}
