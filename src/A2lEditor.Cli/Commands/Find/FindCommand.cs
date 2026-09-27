using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using System.Text.Json;
using A2lEditor.Core.Model;
using A2lEditor.Core.Services;

namespace A2lEditor.Cli.Commands.Find;

/// <summary>
/// 反向索引查询（2026-09-27 评审 P1-3 §8）：
///   a2l-editor find &lt;a2l&gt; --address 0x1000        段包含口径：MAP 内部字节报所属 MAP
///   a2l-editor find &lt;a2l&gt; --unit "V"               按引用 COMPU_METHOD 的 UNIT
///   a2l-editor find &lt;a2l&gt; --conversion CM_X        按引用 COMPU_METHOD 名（含内嵌轴换算）
/// 三选一；退出码 0=有命中，1=无命中（可上报发现），2=文件缺失/解析失败/参数错误。
/// </summary>
public static class FindCommand
{
    public static Command Create()
    {
        var a2lArg = new Argument<string>("a2l", "Path to .a2l file");
        var addrOpt = new Option<string?>("--address", "ECU address to look up (0x hex, decimal, or letter-hex)");
        var unitOpt = new Option<string?>("--unit", "COMPU_METHOD unit to search for (case-insensitive)");
        var convOpt = new Option<string?>("--conversion", "COMPU_METHOD name referenced by objects");
        var jsonOpt = new Option<bool>("--json", "Emit hits as JSON (machine-readable)");

        var cmd = new Command("find", "Reverse lookup: find objects by address / unit / COMPU_METHOD")
            { a2lArg, addrOpt, unitOpt, convOpt, jsonOpt };

        cmd.SetHandler((InvocationContext ctx) =>
        {
            var a2lPath = ctx.ParseResult.GetValueForArgument(a2lArg);
            var addrText = ctx.ParseResult.GetValueForOption(addrOpt);
            var unit = ctx.ParseResult.GetValueForOption(unitOpt);
            var conversion = ctx.ParseResult.GetValueForOption(convOpt);
            var json = ctx.ParseResult.GetValueForOption(jsonOpt);

            var selectors = new[] { addrText, unit, conversion }.Count(s => !string.IsNullOrEmpty(s));
            if (selectors == 0)
            {
                Console.Error.WriteLine("Nothing to look up: pass exactly one of --address / --unit / --conversion.");
                ctx.ExitCode = ExitCodes.Error;
                return Task.CompletedTask;
            }
            if (selectors > 1)
            {
                Console.Error.WriteLine("Pass only one of --address / --unit / --conversion.");
                ctx.ExitCode = ExitCodes.Error;
                return Task.CompletedTask;
            }
            if (!File.Exists(a2lPath))
            {
                Console.Error.WriteLine($"A2L file not found: {a2lPath}");
                ctx.ExitCode = ExitCodes.Error;
                return Task.CompletedTask;
            }

            try
            {
                var doc = A2lDocument.LoadFromFile(a2lPath);
                var hits = addrText is not null
                    ? A2lReverseIndex.ByAddress(doc, ParseAddress(addrText))
                    : unit is not null
                        ? A2lReverseIndex.ByUnit(doc, unit)
                        : A2lReverseIndex.ByConversion(doc, conversion!);

                if (json)
                {
                    Console.WriteLine(JsonSerializer.Serialize(hits,
                        new JsonSerializerOptions { WriteIndented = true }));
                }
                else if (hits.Count == 0)
                {
                    Console.WriteLine("no matches");
                }
                else
                {
                    foreach (var h in hits)
                    {
                        var addr = h.Address is { } a ? $"0x{a:X}" : "-";
                        var extra = h.Detail is { } d ? $" [{d}]" : "";
                        Console.WriteLine(
                            $"{h.Keyword} {h.Module}/{h.Name} address={addr} unit={h.Unit ?? "-"} " +
                            $"conversion={h.Conversion ?? "-"} line={h.Line}{extra}");
                    }
                    Console.WriteLine($"-- {hits.Count} hit(s)");
                }

                ctx.ExitCode = hits.Count > 0 ? ExitCodes.Success : ExitCodes.Findings;
            }
            catch (FormatException ex)
            {
                Console.Error.WriteLine(ex.Message);
                ctx.ExitCode = ExitCodes.Error;
            }
            catch (InvalidOperationException ex)
            {
                // LoadFromFile 解析失败抛 InvalidOperationException（v0.21 C2 口径：操作性错误）。
                Console.Error.WriteLine($"Parse error: {ex.Message}");
                ctx.ExitCode = ExitCodes.Error;
            }
            return Task.CompletedTask;
        });

        return cmd;
    }

    /// <summary>地址解析与解析器 ECU_ADDRESS 同口径（0x hex / 十进制 / 字母十六进制）。</summary>
    public static ulong ParseAddress(string text)
    {
        var t = text.Trim();
        try
        {
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.Parse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (t.All(c => Uri.IsHexDigit(c)) && t.Any(c => char.IsLetter(c)))
                return ulong.Parse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ulong.Parse(t, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new FormatException($"Invalid address '{text}': expected 0x hex, decimal, or letter-hex digits.");
        }
    }
}
