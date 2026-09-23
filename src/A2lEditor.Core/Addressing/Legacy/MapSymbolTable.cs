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
        // 老 IAR 格式（*** SYMBOL TABLE）：addr-first 行 "0x.... 0x.... Name"
        private static readonly Regex EntryLineRegex = new Regex(
            @"^\s*(?<addr>0x[0-9A-Fa-f']+)\s+(?<size>0x[0-9A-Fa-f']+|\d+)\s+(?<name>.+?)\s*$",
            RegexOptions.Compiled);

        // 真 IAR 9.x 格式（*** ENTRY LIST）：name-first 行 "Name 0x.... [size] Type ..."
        // ——地址是行内第一个 0x token，名字在它之前；size 可为 "--" 或整体缺席。
        // 边界断言（fix4 修复轮）：AUTOSAR DSP 风格名字内嵌 "0x"（如
        // DataServices_DspData_0x0102_0_ReadData_Services）不得被当成地址 token——
        // 前面不能是名字字符（字母/数字/下划线），后面同理。真机实测 1,695 个
        // 这类符号曾被静默丢表。
        private static readonly Regex EntryListAddressRegex = new Regex(
            @"(?<![0-9A-Za-z_])0x[0-9A-Fa-f']+(?![0-9A-Za-z_])",
            RegexOptions.Compiled);

        // 分节标记（S1-T25-fix4）：真 IAR 9.x 的符号在 *** ENTRY LIST 分节
        // （真机 1.8MB map 实测无 *** SYMBOL TABLE 分节，老 reader 因此解析出 0 符号）。
        private static readonly string[] SectionMarkers =
        {
            "*** SYMBOL TABLE",
            "*** ENTRY LIST",
        };

        public static MapSymbolTable Read(string path)
        {
            var table = new MapSymbolTable();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("未找到 MAP 文件", path);

            bool inSection = false;
            string? pendingName = null;   // ENTRY LIST 换行长符号：名字行暂存，等地址行合并

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.Default))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("***", StringComparison.Ordinal))
                    {
                        // 裸 "***" 是 ENTRY LIST 头后的装饰行（真机 L6821），不是分节终止符
                        if (trimmed == "***")
                            continue;

                        bool isMarker = false;
                        foreach (var marker in SectionMarkers)
                        {
                            if (trimmed.StartsWith(marker, StringComparison.Ordinal))
                            {
                                isMarker = true;
                                break;
                            }
                        }
                        if (isMarker && !inSection)
                        {
                            inSection = true;
                            pendingName = null;
                            continue;
                        }
                        // 其它 *** 行（新分节头/全宽星线/*** END）终止当前分节
                        if (inSection)
                            break;
                        continue;
                    }

                    if (!inSection)
                        continue;

                    ParseEntryListLine(line, trimmed, table, ref pendingName);
                }
            }
            // 分节结束时丢弃未合并的 pending 名字（不猜测归属）
            return table;
        }

        // ENTRY LIST 行的三种形态：
        //   1) "Name 0x.... [size] [Type] ..." —— 名字在前，地址为行内第一个 0x token
        //   2) "    0x.... size Type ..."      —— 换行长符号的地址续行（pending 合并）
        //   3) 列头 "Entry ... Address ..." / 横线行 / 无 0x 的杂行 —— 跳过（横线不误收，
        //      尾部 memory summary（"725'222 bytes"）与 "[n] = path" 行均无 0x，不误收）
        private static void ParseEntryListLine(string line, string trimmed, MapSymbolTable table, ref string? pendingName)
        {
            if (trimmed.Length == 0)
            {
                return;
            }

            // 形态 2：续行（pending 在等）——trimmed 以 0x 开头
            if (pendingName is not null && trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                var m = EntryListAddressRegex.Match(trimmed);
                if (m.Success && TryParseHexToken(m.Value, out ulong addr))
                {
                    table.Put(StripQuotes(pendingName), addr);
                }
                pendingName = null;
                return;
            }

            // 老 *** SYMBOL TABLE 分节的 addr-first 行（无 pending 语境）
            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && pendingName is null)
            {
                ParseLine(trimmed, table);
                return;
            }

            // 形态 3：横线行 / 列头
            if (IsDashesOnly(trimmed))
                return;
            if (trimmed.StartsWith("Entry", StringComparison.Ordinal) &&
                trimmed.Contains("Address", StringComparison.Ordinal))
                return;

            // 形态 1 / 名字行：行内第一个 0x token 之前是名字
            var m2 = EntryListAddressRegex.Match(line);
            if (m2.Success && TryParseHexToken(m2.Value, out ulong addr2))
            {
                string name = line.Substring(0, m2.Index).Trim();
                if (name.Length == 0)
                {
                    // 缩进的纯地址行但没有 pending 名字：归属不明，跳过（不猜）
                    return;
                }
                table.Put(StripQuotes(name), addr2);
                pendingName = null;
            }
            else
            {
                // 无 0x 的名字行（换行长符号第一行）——暂存等续行
                pendingName = trimmed;
            }
        }

        private static bool IsDashesOnly(string s)
        {
            foreach (char ch in s)
            {
                if (ch != '-' && !char.IsWhiteSpace(ch)) return false;
            }
            return true;
        }

        private static string StripQuotes(string name)
        {
            if (name.Length >= 2 && name[0] == '"' && name[name.Length - 1] == '"')
                name = name.Substring(1, name.Length - 2);
            return name;
        }

        private static bool TryParseHexToken(string token, out ulong addr)
        {
            // Strip "0x"/"0X" prefix explicitly: ulong.TryParse with HexNumber does
            // not consume the prefix on the .NET runtime used here (verified 2026-07-17
            // on .NET 8/9 — HexNumber == AllowLeadingWhite | AllowTrailingWhite only).
            string raw = token.Replace("'", "");
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                raw = raw.Substring(2);
            return ulong.TryParse(raw, System.Globalization.NumberStyles.HexNumber, null, out addr);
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
