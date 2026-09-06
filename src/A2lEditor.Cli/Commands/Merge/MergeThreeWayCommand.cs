using System.CommandLine;
using System.CommandLine.Invocation;
using A2lEditor.Core.Diff;
using A2lEditor.Core.Merge;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;

namespace A2lEditor.Cli.Commands.Merge;

public static class MergeThreeWayCommand
{
    public static Command Create()
    {
        var ancestorArg = new Argument<string>("ancestor", "Common ancestor .a2l file");
        var oursArg = new Argument<string>("ours", "Ours .a2l file (conflicts resolve to ours)");
        var theirsArg = new Argument<string>("theirs", "Theirs .a2l file");
        var outputOpt = new Option<string?>("--output", "Output path (default: <ours>_merged.a2l)");

        var cmd = new Command("threeway", "Three-way merge with common ancestor and conflict detection (v0.21 C2)")
        {
            ancestorArg, oursArg, theirsArg, outputOpt
        };

        cmd.SetHandler((InvocationContext ctx) =>
        {
            var ancestorPath = ctx.ParseResult.GetValueForArgument(ancestorArg);
            var oursPath = ctx.ParseResult.GetValueForArgument(oursArg);
            var theirsPath = ctx.ParseResult.GetValueForArgument(theirsArg);
            var output = ctx.ParseResult.GetValueForOption(outputOpt);

            foreach (var (label, path) in new[]
                     {
                         ("Ancestor", ancestorPath), ("Ours", oursPath), ("Theirs", theirsPath)
                     })
            {
                if (!File.Exists(path))
                {
                    Console.Error.WriteLine($"{label} file not found: {path}");
                    ctx.ExitCode = ExitCodes.Error;
                    return Task.CompletedTask;
                }
            }

            try
            {
                var ancestor = A2lDocument.LoadFromFile(ancestorPath);
                var ours = A2lDocument.LoadFromFile(oursPath);
                var theirs = A2lDocument.LoadFromFile(theirsPath);

                var service = new A2lMergeService(new A2lDiffService());
                var result = service.MergeThreeWay(ancestor, ours, theirs);

                Console.WriteLine(
                    $"A2L Three-way Merge: {Path.GetFileName(ancestorPath)} + {Path.GetFileName(oursPath)} + {Path.GetFileName(theirsPath)}");

                var outPath = output ?? Path.ChangeExtension(oursPath, null) + "_merged.a2l";
                new A2lDocumentWriter().WriteToFile(result.MergedDocument, outPath);

                Console.WriteLine($"  Conflicts: {result.Conflicts.Count}");
                foreach (var c in result.Conflicts)
                    Console.Error.WriteLine($"  CONFLICT [{c.Scope}] {c.BlockType} '{c.BlockName}': {c.Reason}");
                Console.WriteLine($"  Written to: {outPath}");

                ctx.ExitCode = result.HasConflicts ? ExitCodes.Findings : ExitCodes.Success;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Merge error: {ex.Message}");
                ctx.ExitCode = ExitCodes.Error;
            }

            return Task.CompletedTask;
        });

        return cmd;
    }
}
