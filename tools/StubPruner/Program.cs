using System;
using System.Collections.Generic;
using System.IO;

namespace StubPruning
{
    /// <summary>
    /// Command line of the stub writer; tools/strip-references.ps1 calls it.
    /// <code>StubPruner --out DIR [--mod PLUGIN.dll] [--keep FILE] [--ref LIBRARY.dll]... GAME.dll...</code>
    /// A <c>--ref</c> is a library the plugin builds against besides the game (another mod, say): the
    /// game types its signatures mention stay in the stubs, since the compiler reads them.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string? outDir = null;
            string? mod = null;
            string? keepFile = null;
            var inputs = new List<string>();
            var references = new List<string>();

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--ref" when i + 1 < args.Length:
                        references.Add(args[++i]);
                        break;
                    case "--out" when i + 1 < args.Length:
                        outDir = args[++i];
                        break;
                    case "--mod" when i + 1 < args.Length:
                        mod = args[++i];
                        break;
                    case "--keep" when i + 1 < args.Length:
                        keepFile = args[++i];
                        break;
                    default:
                        inputs.Add(args[i]);
                        break;
                }
            }

            if (outDir == null || inputs.Count == 0)
            {
                Console.Error.WriteLine("Usage: StubPruner --out DIR [--mod PLUGIN.dll] [--keep FILE] [--ref LIBRARY.dll]... GAME.dll...");
                return 2;
            }

            var keep = keepFile != null && File.Exists(keepFile) ? File.ReadAllLines(keepFile) : Array.Empty<string>();
            var report = Pruner.Run(new PruneOptions { Inputs = inputs, OutDir = outDir, ModPath = mod, Keep = keep, References = references });

            foreach (var a in report.Assemblies)
            {
                Console.WriteLine("{0,-42} {1,8:N0} KB -> {2,7:N0} KB   {3,6:N0} -> {4,5:N0} types", a.Name, a.BytesBefore / 1024.0, a.BytesAfter / 1024.0, a.TypesBefore, a.TypesAfter);
            }
            foreach (var warning in report.Warnings)
            {
                Console.Error.WriteLine("warning: " + warning);
            }
            return report.Warnings.Count == 0 ? 0 : 1;
        }
    }
}
