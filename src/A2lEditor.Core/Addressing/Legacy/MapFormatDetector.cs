// Vendored from src/ScriptTool/A2L_UpdateProj/ (read-only legacy source) — v0.21 C8.
// 原仓库外相对路径链接（../../../src/ScriptTool/）改为仓库内副本，消除外部路径依赖。
using System;
using System.IO;
using System.Text;

namespace A2lEditor.Core.Addressing.Legacy
{
    internal enum MapFormat
    {
        IAR      = 0,
        HighTech = 1,
        ELF      = 2,
        GCC      = 3,
        Unknown  = 4,
    }

    internal static class MapFormatDetector
    {
        // 只看头部 16KB，足以覆盖 linker 签名行
        private const int HeaderBytes = 16 * 1024;

        public static MapFormat Detect(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return MapFormat.Unknown;

            // 1) 先判断 ELF：4 字节魔数 0x7F 'E' 'L' 'F'
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length >= 4)
                    {
                        Span<byte> magic = stackalloc byte[4];
                        int read = fs.Read(magic);
                        if (read == 4 &&
                            magic[0] == 0x7F &&
                            magic[1] == (byte)'E' &&
                            magic[2] == (byte)'L' &&
                            magic[3] == (byte)'F')
                        {
                            return MapFormat.ELF;
                        }
                    }
                }
            }
            catch
            {
                // 文件打不开则按文本继续嗅探
            }

            // 2) 文本头嗅探：读 16KB 文本头
            string head;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int len = (int)Math.Min(HeaderBytes, fs.Length);
                    var buf = new byte[len];
                    int read = fs.Read(buf, 0, len);
                    head = Encoding.Default.GetString(buf, 0, read);
                }
            }
            catch
            {
                return MapFormat.Unknown;
            }

            // IAR 特征
            if (ContainsAny(head,
                    "IAR ELF Linker",
                    "IAR XLINK",
                    "*** MODULE SUMMARY",
                    "*** SYMBOL TABLE",
                    "ENTRY LIST",
                    "RANGE LIST"))
            {
                return MapFormat.IAR;
            }

            // HighTech 特征
            if (ContainsAny(head,
                    "Linker script and memory map",
                    "HighTec",
                    "tricore-ld",
                    "triCore",
                    "Discarded input sections"))
            {
                return MapFormat.HighTech;
            }

            // GCC 特征
            if (ContainsAny(head,
                    "GNU ld",
                    "OUTPUT(elf"))
            {
                return MapFormat.GCC;
            }

            return MapFormat.Unknown;
        }

        private static bool ContainsAny(string haystack, params string[] needles)
        {
            foreach (var n in needles)
            {
                if (!string.IsNullOrEmpty(n) &&
                    haystack.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }
    }
}

