// Vendored from src/ScriptTool/A2L_UpdateProj/ (read-only legacy source) — v0.21 C8.
// 原仓库外相对路径链接（../../../src/ScriptTool/）改为仓库内副本，消除外部路径依赖。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ELFSharp.ELF;
using ELFSharp.ELF.Sections;

namespace A2lEditor.Core.Addressing.Legacy
{
    // 格式枚举与 MapFormatDetector 统一（与 MapFormatDetector.cs 中的 MapFormat 一致）
    // 此处只放 MapSymbolTable 及其 reader，enum/detector 全部由 MapFormatDetector.cs 提供
    internal sealed class MapSymbolTable
    {
        public Dictionary<string, ulong> Addr { get; }
            = new Dictionary<string, ulong>(StringComparer.Ordinal);

        public void Put(string name, ulong address)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (!Addr.ContainsKey(name))
                Addr[name] = address;
        }

        public bool TryGet(string name, out ulong address)
        {
            if (string.IsNullOrEmpty(name))
            {
                address = 0UL;
                return false;
            }
            return Addr.TryGetValue(name, out address);
        }

        public static MapSymbolTable FromFile(string path)
        {
            var fmt = MapFormatDetector.Detect(path);
            switch (fmt)
            {
                case MapFormat.IAR:      return IarMapReader.Read(path);
                case MapFormat.HighTech: return HightechMapReader.Read(path);
                case MapFormat.GCC:      return GccMapReader.Read(path);
                case MapFormat.ELF:      return ElfSymReader.Read(path);
                default:
                    throw new InvalidDataException($"暂不支持的 MAP/ELF 格式: {fmt}");
            }
        }
    }

    internal static class IarMapReader
    {
        private static readonly Regex EntryLineRegex = new Regex(
            @"^\s*(?<addr>0x[0-9A-Fa-f']+)\s+(?<size>0x[0-9A-Fa-f']+|\d+)\s+(?<name>.+?)\s*$",
            RegexOptions.Compiled);

        private const string ModuleSummaryMarker = "*** SYMBOL TABLE";

        public static MapSymbolTable Read(string path)
        {
            var table = new MapSymbolTable();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("未找到 MAP 文件", path);

            bool inSymbolTable = false;
            bool symbolTableDone = false;

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.Default))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (!symbolTableDone)
                    {
                        if (!inSymbolTable)
                        {
                            if (line.StartsWith(ModuleSummaryMarker, StringComparison.Ordinal))
                                inSymbolTable = true;
                            continue;
                        }

                        if (line.StartsWith("***", StringComparison.Ordinal))
                        {
                            symbolTableDone = true;
                            continue;
                        }
                    }
                    else
                    {
                        break;
                    }

                    ParseLine(line, table);
                }
            }
            return table;
        }

        private static void ParseLine(string line, MapSymbolTable table)
        {
            int firstNonSpace = 0;
            while (firstNonSpace < line.Length && line[firstNonSpace] == ' ') firstNonSpace++;
            if (firstNonSpace >= line.Length || line[firstNonSpace] != '0') return;

            var m = EntryLineRegex.Match(line);
            if (!m.Success) return;

            string rawAddr = m.Groups["addr"].Value.Replace("'", "");
            string rawName = m.Groups["name"].Value.Trim();

            if (rawName.Length >= 2 && rawName[0] == '"' && rawName[rawName.Length - 1] == '"')
                rawName = rawName.Substring(1, rawName.Length - 2);

            if (string.IsNullOrEmpty(rawName)) return;
            // Strip "0x"/"0X" prefix explicitly: ulong.TryParse with HexNumber does
            // not consume the prefix on the .NET runtime used here (verified 2026-07-17
            // on .NET 8/9 — HexNumber == AllowLeadingWhite | AllowTrailingWhite only).
            if (rawAddr.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                rawAddr = rawAddr.Substring(2);
            if (!ulong.TryParse(rawAddr, System.Globalization.NumberStyles.HexNumber, null, out ulong addr))
                return;

            table.Put(rawName, addr);
        }
    }

    internal static class HightechMapReader
    {
        public static MapSymbolTable Read(string path)
        {
            var table = new MapSymbolTable();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("未找到 MAP 文件", path);

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.Default))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    var trimmed = line.TrimStart();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    if (trimmed[0] != '0') continue;
                    if (trimmed.Length < 3 || trimmed[1] != 'x' && trimmed[1] != 'X') continue;

                    var tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 2) continue;

                    string rawAddr = tokens[0].Replace("'", "");
                    // Strip "0x"/"0X" prefix explicitly: see IarMapReader.ParseLine note
                    // (2026-07-17 — ulong.TryParse HexNumber does not consume the prefix
                    // on the .NET runtime used here).
                    if (rawAddr.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        rawAddr = rawAddr.Substring(2);
                    if (!ulong.TryParse(rawAddr, System.Globalization.NumberStyles.HexNumber, null, out ulong addr))
                        continue;

                    string name = tokens[tokens.Length - 1];
                    if (string.IsNullOrEmpty(name)) continue;

                    table.Put(name, addr);
                }
            }
            return table;
        }
    }

    internal static class GccMapReader
    {
        // nm 风格行示例：0x00001234 T Foo_bar
        // 或：00000000020001234 T Foo.bar
        private static readonly Regex NmLineRegex = new Regex(
            @"^\s*(?<addr>0x[0-9A-Fa-f]+|[0-9A-Fa-f]+)\s+(?<type>[A-Za-z])\s+(?<name>.+?)\s*$",
            RegexOptions.Compiled);

        public static MapSymbolTable Read(string path)
        {
            var table = new MapSymbolTable();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("未找到 MAP 文件", path);

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.Default))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    var m = NmLineRegex.Match(line);
                    if (!m.Success) continue;

                    string rawAddr = m.Groups["addr"].Value;
                    string name    = m.Groups["name"].Value.Trim();
                    if (string.IsNullOrEmpty(name)) continue;

                    if (!ulong.TryParse(rawAddr, System.Globalization.NumberStyles.HexNumber, null, out ulong addr))
                        continue;

                    table.Put(name, addr);
                }
            }
            return table;
        }
    }

    internal static class ElfSymReader
    {
        public static MapSymbolTable Read(string path)
        {
            var table = new MapSymbolTable();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("未找到 ELF 文件", path);

            var elf = ELFReader.Load(path);

            // ELFSharp 2.17.3: ISymbolEntry 接口本身不暴露 Value/Size（这是抽象基类 SymbolEntry<T> 的成员）
            // 而 ISymbolTable.Entries 又是 IEnumerable<ISymbolEntry>，所以只能向下转型到具体泛型类型
            // SymbolTable<uint> (ELF32) 或 SymbolTable<ulong> (ELF64)
            foreach (var sec in elf.Sections)
            {
                if (sec is SymbolTable<uint> st32)
                {
                    foreach (var s in st32.Entries)
                    {
                        if (string.IsNullOrEmpty(s.Name)) continue;
                        if (s.Type == SymbolType.Section || s.Type == SymbolType.File) continue;
                        // 不再按 Value==0 过滤：地址 0 在 Flash 起始为 0 的 MCU 上是合法的；
                        // 未定义符号（SHN_UNDEF）虽然 Value 也为 0，但上层通过 TryGet 的 bool
                        // 返回值区分"找到"和"未找到"，不会误更新。
                        table.Put(s.Name, s.Value);
                    }
                }
                else if (sec is SymbolTable<ulong> st64)
                {
                    foreach (var s in st64.Entries)
                    {
                        if (string.IsNullOrEmpty(s.Name)) continue;
                        if (s.Type == SymbolType.Section || s.Type == SymbolType.File) continue;
                        table.Put(s.Name, s.Value);
                    }
                }
            }

            if (elf is IDisposable d) d.Dispose();
            return table;
        }
    }
}
