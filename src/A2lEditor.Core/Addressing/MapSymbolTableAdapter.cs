namespace A2lEditor.Core.Addressing;

public sealed class MapSymbolTableAdapter : IMapSymbolTableAdapter
{
    public IReadOnlyList<MapSymbol> LoadSymbols(string mapPath)
    {
        if (string.IsNullOrEmpty(mapPath))
            throw new ArgumentException("Map path must not be empty.", nameof(mapPath));

        // Let FileNotFoundException propagate (caller maps to CLI exit 2).
        Legacy.MapSymbolTable table;
        try
        {
            table = Legacy.MapSymbolTable.FromFile(mapPath);
        }
        catch (FileNotFoundException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            // Legacy throws InvalidDataException for unknown MAP/ELF format.
            throw new InvalidMapException(
                $"Unrecognized MAP/ELF format: {mapPath}", ex);
        }
        catch (Exception ex)
        {
            // ELFSharp or any other legacy parse error.
            throw new InvalidMapException(
                $"Failed to parse MAP/ELF file: {mapPath}", ex);
        }

        var result = new List<MapSymbol>(table.Addr.Count);
        foreach (var kvp in table.Addr)
        {
            result.Add(new MapSymbol(kvp.Key, kvp.Value));
        }

        // S1-T25-fix4：解析"成功"但 0 符号 = 布局不认识（真 IAR 9.30 ENTRY LIST 实测），
        // 必须响亮失败，禁止 0/0 静默链（用户视角"加载失败"却无任何报错）。
        if (result.Count == 0)
        {
            throw new InvalidMapException(
                $"MAP file parsed but contains 0 symbols — unsupported linker map layout? {mapPath}");
        }
        return result;
    }
}
