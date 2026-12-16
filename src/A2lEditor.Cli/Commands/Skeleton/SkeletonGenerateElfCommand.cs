using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text.Json;
using A2lEditor.Core;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Skeleton;

namespace A2lEditor.Cli.Commands.Skeleton;

internal static class SkeletonGenerateElfCommand
{
    public static Command Create()
    {
        var elfArg = new Argument<string>("elf", "Path to ELF file");
        var outputOpt = new Option<string?>(
            "--output", () => null, "Output .a2l path (default: <elf>.a2l)");
        var moduleOpt = new Option<string?>(
            "--module", () => null, "Module name (default: ELF file name stem)");
        var commentOpt = new Option<string?>(
            "--comment", () => null, "Module comment (default: Generated from ELF)");
        var symtabOnlyOpt = new Option<bool>(
            "--symtab-only", () => false, "Use .symtab only (skip DWARF)");
        var filterOpt = new Option<string?>(
            "--filter", () => null, "Regex filter on object names");
        var addressRangeOpt = new Option<string?>(
            "--address-range", () => null, "Inclusive address range lo-hi (decimal or 0x hex)");
        var jsonOpt = new Option<bool>(
            "--json", () => false, "Output summary as JSON");

        var cmd = new Command("generate-elf", "Generate A2L skeleton from ELF (.elf)")
        {
            elfArg, outputOpt, moduleOpt, commentOpt, symtabOnlyOpt, filterOpt, addressRangeOpt, jsonOpt
        };

        cmd.SetHandler((InvocationContext ctx) =>
        {
            var elfPath = ctx.ParseResult.GetValueForArgument(elfArg);
            if (!File.Exists(elfPath))
            {
                Console.Error.WriteLine($"File not found: {elfPath}");
                ctx.ExitCode = ExitCodes.Error;
                return Task.CompletedTask;
            }

            var output = ctx.ParseResult.GetValueForOption(outputOpt);
            var moduleName = ctx.ParseResult.GetValueForOption(moduleOpt);
            var comment = ctx.ParseResult.GetValueForOption(commentOpt) ?? "Generated from ELF";
            var symtabOnly = ctx.ParseResult.GetValueForOption(symtabOnlyOpt);
            var filter = ctx.ParseResult.GetValueForOption(filterOpt);
            var addressRange = ctx.ParseResult.GetValueForOption(addressRangeOpt);
            var json = ctx.ParseResult.GetValueForOption(jsonOpt);

            try
            {
                var doc = Asap2PackageApi.GenerateA2lFromElf(
                    elfPath, moduleName, comment, symtabOnly, filter, addressRange);
                var fallbackReason = symtabOnly
                    ? null
                    : A2lFromElfService.GetDwarfFallbackReason(elfPath);
                var outPath = output ?? Path.ChangeExtension(elfPath, ".a2l");
                new A2lDocumentWriter().WriteToFile(doc, outPath);

                // 默认模式缺可用 DWARF 会静默退化为 symtab-only，必须显式提示（spec §7.3）；
                // 提示走 stderr，保证 --json 的 stdout 仍是纯 JSON。
                if (fallbackReason is not null)
                    Console.Error.WriteLine(
                        $"Note: {fallbackReason} in '{elfPath}' — falling back to symtab-only " +
                        "(all objects as MEASUREMENT, size-degraded types).");

                var m = doc.Modules[0];
                if (json)
                {
                    var summary = new Dictionary<string, object>
                    {
                        ["elf"] = elfPath,
                        ["output"] = outPath,
                        ["measurements"] = m.Measurements.Count,
                        ["characteristics"] = m.Characteristics.Count,
                        ["recordLayouts"] = m.RecordLayouts.Count,
                        ["compuMethods"] = m.CompuMethods.Count,
                    };
                    if (fallbackReason is not null)
                        summary["fallback"] = "symtab-only";
                    Console.WriteLine(JsonSerializer.Serialize(summary));
                }
                else
                {
                    Console.WriteLine($"Generated {m.Measurements.Count} MEASUREMENTs, " +
                        $"{m.Characteristics.Count} CHARACTERISTICs, " +
                        $"{m.RecordLayouts.Count} RECORD_LAYOUTs, " +
                        $"{m.CompuMethods.Count} COMPU_METHODs from {Path.GetFileName(elfPath)}");
                    Console.WriteLine($"Written to: {outPath}");
                }
                ctx.ExitCode = ExitCodes.Success;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                ctx.ExitCode = ExitCodes.Error;
            }

            return Task.CompletedTask;
        });

        return cmd;
    }
}
