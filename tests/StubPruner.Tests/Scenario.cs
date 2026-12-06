using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mono.Cecil;

namespace StubPruning.Tests
{
    /// <summary>
    /// A small game and a plugin built against it. <see cref="Run"/> does what tools/strip-references.ps1
    /// does with the real ones: write the full stubs, build the plugin against them, prune the stubs to
    /// what that plugin uses, and build the plugin again against the pruned stubs.
    /// </summary>
    internal sealed class Scenario : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "stubpruner-" + Guid.NewGuid().ToString("N"));
        private readonly List<(string Name, string Source)> games = new List<(string, string)>();
        private readonly List<(string Name, string Source)> libraries = new List<(string, string)>();

        public Scenario()
        {
            Directory.CreateDirectory(root);
        }

        /// <summary>Adds a game assembly. One added later can use the ones added before it.</summary>
        public Scenario Game(string name, string source)
        {
            games.Add((name, source));
            return this;
        }

        /// <summary>
        /// Adds a library the plugin builds against besides the game, such as another mod. It is built against
        /// the game, referenced as it is and not written as a stub.
        /// </summary>
        public Scenario Library(string name, string source)
        {
            libraries.Add((name, source));
            return this;
        }

        /// <summary>The stubs with no plugin to cut them down.</summary>
        public Outcome StubsOnly()
        {
            var inputs = BuildGame("game", games);
            var full = Path.Combine(root, "full");
            var report = Pruner.Run(new PruneOptions { Inputs = inputs, OutDir = full });
            return new Outcome(root, report, full, null, null, new List<string>(), inputs);
        }

        public Outcome Run(string pluginSource, params string[] keep)
        {
            return Run(pluginSource, games, keep);
        }

        /// <summary>The plugin was built against the game as it was; the stubs are written from the game as it is now.</summary>
        public Outcome RunAfterGameUpdate(string pluginSource, string updatedName, string updatedSource)
        {
            return Run(pluginSource, games.Select(g => g.Name == updatedName ? (g.Name, updatedSource) : g).ToList());
        }

        private Outcome Run(string pluginSource, List<(string Name, string Source)> gamesAtPruning, params string[] keep)
        {
            var original = BuildGame("game", games);
            var inputs = ReferenceEquals(gamesAtPruning, games) ? original : BuildGame("game-updated", gamesAtPruning);

            var references = BuildLibraries(original);

            var full = Path.Combine(root, "full");
            Pruner.Run(new PruneOptions { Inputs = original, OutDir = full });

            var pluginAgainstFull = BuildPlugin(pluginSource, full, references, out var fullErrors);
            if (pluginAgainstFull == null)
            {
                throw new InvalidOperationException("The plugin does not build against the full stubs:\n" + string.Join("\n", fullErrors));
            }
            var pluginPath = Path.Combine(root, "plugin.dll");
            File.WriteAllBytes(pluginPath, pluginAgainstFull);

            var pruned = Path.Combine(root, "pruned");
            var report = Pruner.Run(new PruneOptions { Inputs = inputs, OutDir = pruned, ModPath = pluginPath, Keep = keep, References = references });

            var pluginAgainstPruned = BuildPlugin(pluginSource, pruned, references, out var prunedErrors);
            return new Outcome(root, report, full, pruned, pluginAgainstFull, prunedErrors, inputs) { PluginAgainstPruned = pluginAgainstPruned, PluginPath = pluginPath };
        }

        private List<string> BuildGame(string folder, List<(string Name, string Source)> sources)
        {
            var dir = Path.Combine(root, folder);
            Directory.CreateDirectory(dir);
            var paths = new List<string>();
            foreach (var (name, source) in sources)
            {
                var compilation = Compile(name, source, paths);
                var path = Path.Combine(dir, name + ".dll");
                using (var stream = File.Create(path))
                {
                    // Every game assembly carries a resource, as the real ones carry theirs.
                    var resource = new ResourceDescription(name + ".secret", () => new MemoryStream(new byte[] { 1, 2, 3, 4 }), true);
                    var result = compilation.Emit(stream, manifestResources: new[] { resource });
                    if (!result.Success)
                    {
                        throw new InvalidOperationException("The game assembly " + name + " does not build:\n" + Errors(result));
                    }
                }
                paths.Add(path);
            }
            // The game folder holds the framework as well; a stub is written with the help of the part it needs.
            File.WriteAllBytes(Path.Combine(dir, "System.Runtime.dll"), Net80.Resources.SystemRuntime);
            return paths;
        }

        private List<string> BuildLibraries(List<string> game)
        {
            var dir = Path.Combine(root, "libraries");
            Directory.CreateDirectory(dir);
            var paths = new List<string>();
            foreach (var (name, source) in libraries)
            {
                var compilation = Compile(name, source, game.Concat(paths));
                var path = Path.Combine(dir, name + ".dll");
                var result = compilation.Emit(path);
                if (!result.Success)
                {
                    throw new InvalidOperationException("The library " + name + " does not build:\n" + Errors(result));
                }
                paths.Add(path);
            }
            return paths;
        }

        private static byte[] BuildPlugin(string source, string stubDir, List<string> libraries, out List<string> errors)
        {
            var compilation = Compile("Plugin", source, Directory.GetFiles(stubDir, "*.dll").Concat(libraries));
            using (var stream = new MemoryStream())
            {
                var result = compilation.Emit(stream);
                errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).ToList();
                return result.Success ? stream.ToArray() : null;
            }
        }

        private static CSharpCompilation Compile(string name, string source, IEnumerable<string> referencePaths)
        {
            var references = Net80.References.All
                .Cast<MetadataReference>()
                .Concat(referencePaths.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)));
            return CSharpCompilation.Create(
                name,
                new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, deterministic: true));
        }

        private static string Errors(Microsoft.CodeAnalysis.Emit.EmitResult result)
        {
            return string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
                // A temp folder that stays is harmless.
            }
        }
    }

    /// <summary>What a <see cref="Scenario"/> produced, and ways to look into the stubs.</summary>
    internal sealed class Outcome
    {
        private readonly string full;
        private readonly string pruned;
        private readonly Dictionary<string, ModuleDefinition> loaded = new Dictionary<string, ModuleDefinition>();

        public Outcome(string root, PruneReport report, string full, string pruned, byte[] pluginAgainstFull, List<string> errorsAgainstPruned, List<string> inputs)
        {
            Root = root;
            Report = report;
            this.full = full;
            this.pruned = pruned;
            PluginAgainstFull = pluginAgainstFull;
            ErrorsAgainstPruned = errorsAgainstPruned;
            Inputs = inputs;
        }

        public string Root { get; }
        public PruneReport Report { get; }
        public byte[] PluginAgainstFull { get; }
        public byte[] PluginAgainstPruned { get; init; }
        public string PluginPath { get; init; }
        public List<string> ErrorsAgainstPruned { get; }
        public List<string> Inputs { get; }

        public bool CompilesAgainstPruned => PluginAgainstPruned != null;

        /// <summary>The plugin compiles against the pruned stubs to exactly what it compiled to against the full ones.</summary>
        public bool PluginIsUnchanged => PluginAgainstPruned != null && PluginAgainstPruned.AsSpan().SequenceEqual(PluginAgainstFull);

        public string PrunedDir => pruned;

        /// <summary>The stub of an assembly: the pruned one when there was a plugin, the full one otherwise.</summary>
        public ModuleDefinition Stub(string assembly)
        {
            if (!loaded.TryGetValue(assembly, out var module))
            {
                var path = Path.Combine(pruned ?? full, assembly + ".dll");
                module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true });
                loaded[assembly] = module;
            }
            return module;
        }

        public IEnumerable<TypeDefinition> Types(string assembly)
        {
            return Walk(Stub(assembly).Types).Where(t => t.Name != "<Module>");
        }

        public TypeDefinition Type(string assembly, string fullName)
        {
            return Types(assembly).FirstOrDefault(t => t.FullName == fullName);
        }

        public bool HasType(string assembly, string fullName) => Type(assembly, fullName) != null;

        public bool HasMember(string assembly, string type, string name)
        {
            var t = Type(assembly, type);
            return t != null
                && (t.Methods.Any(m => m.Name == name) || t.Fields.Any(f => f.Name == name)
                    || t.Properties.Any(p => p.Name == name) || t.Events.Any(e => e.Name == name));
        }

        private static IEnumerable<TypeDefinition> Walk(IEnumerable<TypeDefinition> types)
        {
            foreach (var t in types)
            {
                yield return t;
                foreach (var nested in Walk(t.NestedTypes)) yield return nested;
            }
        }
    }
}
