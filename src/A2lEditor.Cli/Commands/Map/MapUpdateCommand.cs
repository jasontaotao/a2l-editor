using System.CommandLine;
using System.CommandLine.Invocation;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Serialization;
using A2lEditor.Core.Services;
using A2lEditor.Core.Addressing;
using Microsoft.Extensions.DependencyInjection;

namespace A2lEditor.Cli.Commands.Map;

public static class MapUpdateCommand
{
    public static Command Create()
    {
        var a2lArg = new Argument<string>("a2l", "Path to .a2l file");
        var mapArg = new Argument<string>("map", "Path to MAP or ELF file");
        var dryRunOpt = new Option<bool>("--dry-run", () => true, "Preview without writing (default: true)");
        var noDryRunOpt = new Option<bool>("--no-dry-run", "Disable dry-run; actually write the file");
        var backupOpt = new Option<bool>("--backup", "Write <a2l>.bak before applying");
        var outputOpt = new Option<string?>("--output", "Output path (default: in-place)");

        var cmd = new Command("update", "Apply MAP/ELF addresses to an .a2l file")
        {
            a2lArg, mapArg, dryRunOpt, noDryRunOpt, backupOpt, outputOpt
        };

        cmd.SetHandler((InvocationContext ctx) =>
        {
            var a2lPath = ctx.ParseResult.GetValueForArgument(a2lArg);
            var mapPath = ctx.ParseResult.GetValueForArgument(mapArg);
            var dryRun = ctx.ParseResult.GetValueForOption(dryRunOpt);
            var noDryRun = ctx.ParseResult.GetValueForOption(noDryRunOpt);
            var backup = ctx.ParseResult.GetValueForOption(backupOpt);
            var output = ctx.ParseResult.GetValueForOption(outputOpt);

            // S1-fix6：--no-dry-run 单独使用必须生效——只有用户显式给出真值 --dry-run
            // （如 "--dry-run true"）时才视为冲突；默认值触发的 dry-run 不算显式声明。
            var dryRunResult = ctx.ParseResult.FindResultFor(dryRunOpt);
            if (dryRunResult is { IsImplicit: false } && dryRun && noDryRun)
            {
                Console.Error.WriteLine("Cannot combine --dry-run and --no-dry-run.");
                ctx.ExitCode = 2;
                return Task.CompletedTask;
            }

            if (!File.Exists(a2lPath))
            {
                Console.Error.WriteLine($"A2L file not found: {a2lPath}");
                ctx.ExitCode = 2;
                return Task.CompletedTask;
            }

            if (!File.Exists(mapPath))
            {
                Console.Error.WriteLine($"MAP file not found: {mapPath}");
                ctx.ExitCode = 2;
                return Task.CompletedTask;
            }

            var sc = new ServiceCollection();
            sc.AddSingleton<IMapSymbolTableAdapter, MapSymbolTableAdapter>();
            sc.AddSingleton<IMapAlignmentService, MapAlignmentService>();
            var sp = sc.BuildServiceProvider();

            try
            {
                var svc = sp.GetRequiredService<IMapAlignmentService>();
                var symbols = svc.LoadMapSymbols(mapPath);
                var doc = A2lDocument.LoadFromFile(a2lPath);

                var report = svc.ValidateCoverage(symbols, doc);
                Console.Error.WriteLine($"[INFO] Loaded {symbols.Count} symbols from {mapPath}");
                Console.Error.WriteLine($"[INFO] Coverage: {report.MatchedInA2l}/{report.TotalMapSymbols} matched ({(report.TotalMapSymbols > 0 ? 100.0 * report.MatchedInA2l / report.TotalMapSymbols : 0):F1}%); {report.MissingFromA2l} missing, {report.ExtraInA2l.Count} extra");

                var effectiveDryRun = !noDryRun;
                var result = svc.ApplyAddresses(doc, symbols, new MapApplyOptions(effectiveDryRun, backup, output));

                if (effectiveDryRun)
                {
                    Console.Error.WriteLine($"[INFO] Dry-run: would update {result.UpdatedCount} MEASUREMENT.ECU_ADDRESS fields; {result.SkippedCount} skipped");
                    ctx.ExitCode = 0;
                    return Task.CompletedTask;
                }

                if (result.NewDocument is null)
                {
                    Console.Error.WriteLine("Apply returned no document.");
                    ctx.ExitCode = ExitCodes.Error;
                    return Task.CompletedTask;
                }

                // 2026-09-27 评审 P0-2：0 更新 = 有可上报发现（覆盖缺失）——不写盘。
                // 一次"什么都没改"的操作不能把整个文件重写/转码（实验 1：0/6 匹配
                // 仍整文件转码 684KB→700KB）。
                if (result.UpdatedCount == 0)
                {
                    Console.Error.WriteLine(
                        $"[SKIP] 0 fields updated ({result.SkippedCount} skipped) — file left untouched");
                    ctx.ExitCode = ExitCodes.Findings;
                    return Task.CompletedTask;
                }

                // P0（§10.3-7）：--backup 备份的是输入文件——显式给 flag 时不再因
                // --output 指向他处而被静默忽略。
                if (backup)
                {
                    File.Copy(a2lPath, a2lPath + ".bak", overwrite: true);
                    Console.Error.WriteLine($"[INFO] Backup written to {a2lPath}.bak");
                }

                var writer = new A2lDocumentWriter();
                var target = output ?? a2lPath;

                // S1-T25-fix3：外科手术补丁优先——只改 ECU_ADDRESS token 行，其余字节
                // 逐字不动（全文件语义重排违反 §4.8 保真，真机样本实测 34,748 行 diff）。
                // S1-fix7：外科补丁不可行时先试行级补丁（仅重写被编辑块行区间，
                // 其余行逐字保留），仍不可行才回退全文件语义 emit。
                var patched = MapTextPatcher.TryPatch(doc, result.AppliedUpdates)
                    ?? (A2lDocumentWriter.TryEmitWithLinePatches(result.NewDocument, out var linePatched)
                        ? linePatched
                        : null);
                if (patched is not null)
                {
                    var reparsed = Asap131Parser.ParseText(patched);
                    if (!reparsed.HasFatalErrors && reparsed.Value is not null)
                    {
                        // RawText 透传写回（writer 短路），编码跟随源文件。
                        var outDoc = reparsed.Value with
                        {
                            SourceEncoding = doc.SourceEncoding,
                            SourceHasBom = doc.SourceHasBom
                        };
                        writer.WriteToFile(outDoc, target);
                        Console.Error.WriteLine($"[OK] Updated {result.UpdatedCount} fields (surgical patch); written to {target}");
                        ctx.ExitCode = 0;
                        return Task.CompletedTask;
                    }
                    Console.Error.WriteLine("[WARN] Surgical patch did not reparse cleanly; falling back to full semantic emit.");
                }

                // S1-fix5a: 语义 emit 回退写盘必须与 Writer 编码解析一致——按源 doc 的
                // 编码/BOM 形态写回（File.CreateText 恒 UTF-8 无 BOM，带 BOM/UTF-16 源必失真）。
                writer.WriteToFile(
                    result.NewDocument with
                    {
                        SourceEncoding = doc.SourceEncoding,
                        SourceHasBom = doc.SourceHasBom
                    },
                    target);

                Console.Error.WriteLine($"[OK] Updated {result.UpdatedCount} fields; written to {target}");
                ctx.ExitCode = 0;
            }
            catch (FileNotFoundException ex)
            {
                Console.Error.WriteLine($"File not found: {ex.FileName}");
                ctx.ExitCode = 2;
            }
            catch (InvalidMapException ex)
            {
                Console.Error.WriteLine(ex.Message);
                ctx.ExitCode = ExitCodes.Error;
            }
            catch (SaveGuardRefusedException ex)
            {
                // P0-4：语义 emit 回退路径的落盘守卫——指纹不等价拒绝写盘。
                Console.Error.WriteLine(ex.Message);
                ctx.ExitCode = ExitCodes.Error;
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine($"I/O error: {ex.Message}");
                ctx.ExitCode = 2;
            }
            return Task.CompletedTask;
        });

        return cmd;
    }
}
