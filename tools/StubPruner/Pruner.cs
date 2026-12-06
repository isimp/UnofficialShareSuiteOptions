#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StubPruning
{
    /// <summary>What to prune and how.</summary>
    public sealed class PruneOptions
    {
        /// <summary>The assemblies to write stubs of: the game's own files.</summary>
        public IReadOnlyList<string> Inputs { get; init; } = Array.Empty<string>();

        /// <summary>The folder the stubs are written to, one file per input under its own name.</summary>
        public string OutDir { get; init; } = "";

        /// <summary>
        /// The compiled plugin. Only what it uses stays in the stubs; without it every type and member stays
        /// and only the code is removed.
        /// </summary>
        public string? ModPath { get; init; }

        /// <summary>
        /// Assemblies the plugin builds against besides the game, such as another mod. They are read and not
        /// written. The compiler looks at every overload of a member the plugin calls and at the base types of
        /// a type it uses, so the game types in those signatures and base types stay in the stubs.
        /// </summary>
        public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Entries that stay although the plugin's compiled code never names them: <c>Namespace.Type</c> keeps
        /// a type with all its members, <c>Namespace.Type::Name</c> keeps the type and the members called Name.
        /// Nested types are written <c>Outer/Inner</c>.
        /// </summary>
        public IReadOnlyList<string> Keep { get; init; } = Array.Empty<string>();
    }

    /// <summary>What happened to one assembly.</summary>
    public sealed class AssemblyResult
    {
        public string Name { get; init; } = "";
        public int TypesBefore { get; init; }
        public int TypesAfter { get; init; }
        public int MethodsBefore { get; init; }
        public int MethodsAfter { get; init; }
        public long BytesBefore { get; init; }
        public long BytesAfter { get; init; }
    }

    /// <summary>The outcome of a run.</summary>
    public sealed class PruneReport
    {
        public List<AssemblyResult> Assemblies { get; } = new List<AssemblyResult>();

        /// <summary>Things the plugin or the keep list names that no input has.</summary>
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Writes metadata-only stubs of game assemblies: what a compiler needs to build a plugin against
    /// them and nothing the game runs. Method bodies become <c>throw null</c>, resources and static data
    /// go, and with a compiled plugin to go by every type and member it does not use goes too.
    /// </summary>
    /// <remarks>
    /// What the compiler needs of an assembly is more than what the plugin's compiled code names, so the
    /// stubs keep, next to each named member: all overloads of its name (a later edit must not bind to
    /// another one unseen), its property or event definition with every accessor, the whole base chain and
    /// all interfaces of every kept type, the types in every kept signature, all constants of a kept type
    /// (the compiler inlines them, so the compiled code never names them), all fields of a struct, all
    /// values of an enum, and for a game class or interface the plugin derives from or implements, every
    /// member it could override or must implement. A dependency only the plugin's source has, such as a
    /// constant of a type nothing else names, is not in the compiled code and goes in the keep list.
    /// </remarks>
    public static class Pruner
    {
        public static PruneReport Run(PruneOptions options)
        {
            var report = new PruneReport();
            var resolver = new StubResolver();
            foreach (var directory in options.Inputs.Select(p => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(p))).Where(d => d != null).Distinct())
            {
                resolver.AddSearchDirectory(directory!);
            }
            var parameters = new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate, InMemory = true };

            var inputs = new List<(string Path, AssemblyDefinition Assembly)>();
            foreach (var path in options.Inputs)
            {
                var assembly = AssemblyDefinition.ReadAssembly(path, parameters);
                resolver.Add(assembly);
                inputs.Add((path, assembly));
            }

            var references = new List<AssemblyDefinition>();
            foreach (var path in options.References)
            {
                var assembly = AssemblyDefinition.ReadAssembly(path, parameters);
                resolver.Add(assembly);
                references.Add(assembly);
            }

            var closure = new Closure(inputs.Select(i => i.Assembly).ToList(), references);
            if (options.ModPath != null)
            {
                using (var plugin = ModuleDefinition.ReadModule(options.ModPath, parameters))
                {
                    closure.AddPlugin(plugin, report.Warnings);
                }
                closure.AddKeepList(options.Keep, report.Warnings);
            }

            var prune = options.ModPath != null;
            var before = inputs.ToDictionary(i => i.Assembly, i => Count(i.Assembly));

            // Members and attributes first, while every type can still be resolved; types go afterwards.
            foreach (var (_, assembly) in inputs)
            {
                foreach (var module in assembly.Modules) StripMembers(module, closure, prune);
            }
            if (prune)
            {
                foreach (var (_, assembly) in inputs)
                {
                    foreach (var module in assembly.Modules) RemoveTypes(module, closure);
                }
            }

            Directory.CreateDirectory(options.OutDir);
            foreach (var (path, assembly) in inputs)
            {
                var target = System.IO.Path.Combine(options.OutDir, System.IO.Path.GetFileName(path));
                assembly.Write(target, new WriterParameters { DeterministicMvid = true, Timestamp = 0 });

                var after = Count(assembly);
                report.Assemblies.Add(new AssemblyResult
                {
                    Name = System.IO.Path.GetFileName(path),
                    TypesBefore = before[assembly].Types,
                    TypesAfter = after.Types,
                    MethodsBefore = before[assembly].Methods,
                    MethodsAfter = after.Methods,
                    BytesBefore = new FileInfo(path).Length,
                    BytesAfter = new FileInfo(target).Length,
                });
            }
            return report;
        }

        private static (int Types, int Methods) Count(AssemblyDefinition assembly)
        {
            var types = assembly.Modules.SelectMany(m => m.GetTypes()).Where(t => t.Name != "<Module>").ToList();
            return (types.Count, types.Sum(t => t.Methods.Count));
        }

        // ---- writing the stub --------------------------------------------------------------------------

        private static void StripMembers(ModuleDefinition module, Closure closure, bool prune)
        {
            foreach (var type in module.Types)
            {
                if (type.Name == "<Module>")
                {
                    // Module initialisers and the like: code the stub never runs.
                    type.Methods.Clear();
                    type.Fields.Clear();
                }
                else if (!prune || closure.Types.Contains(type))
                {
                    StripType(type, closure, prune);
                }
            }

            if (prune)
            {
                foreach (var forward in module.ExportedTypes.ToList())
                {
                    var target = ResolveOrNull(forward);
                    if (target == null || !closure.Types.Contains(target))
                    {
                        module.ExportedTypes.Remove(forward);
                    }
                }
                RemoveGameAttributes(module.Assembly, closure);
                RemoveGameAttributes(module, closure);
            }

            module.Resources.Clear();
            module.Assembly.SecurityDeclarations.Clear();
        }

        private static void RemoveTypes(ModuleDefinition module, Closure closure)
        {
            foreach (var type in module.Types.ToList())
            {
                if (type.Name == "<Module>") continue;
                if (!closure.Types.Contains(type)) module.Types.Remove(type);
                else RemoveNestedTypes(type, closure);
            }
        }

        private static void RemoveNestedTypes(TypeDefinition type, Closure closure)
        {
            foreach (var nested in type.NestedTypes.ToList())
            {
                if (!closure.Types.Contains(nested)) type.NestedTypes.Remove(nested);
                else RemoveNestedTypes(nested, closure);
            }
        }

        private static void StripType(TypeDefinition type, Closure closure, bool prune)
        {
            foreach (var nested in type.NestedTypes)
            {
                if (!prune || closure.Types.Contains(nested)) StripType(nested, closure, prune);
            }

            if (prune)
            {
                foreach (var method in type.Methods.ToList()) if (!closure.Methods.Contains(method)) type.Methods.Remove(method);
                foreach (var field in type.Fields.ToList()) if (!closure.Fields.Contains(field)) type.Fields.Remove(field);
                foreach (var property in type.Properties.ToList()) if (!closure.Properties.Contains(property)) type.Properties.Remove(property);
                foreach (var ev in type.Events.ToList()) if (!closure.Events.Contains(ev)) type.Events.Remove(ev);

                RemoveGameAttributes(type, closure);
                foreach (var parameter in type.GenericParameters) RemoveGameAttributes(parameter, closure);
                foreach (var property in type.Properties) RemoveGameAttributes(property, closure);
                foreach (var ev in type.Events) RemoveGameAttributes(ev, closure);
                foreach (var field in type.Fields) RemoveGameAttributes(field, closure);
            }

            foreach (var method in type.Methods)
            {
                StripMethod(method);
                if (prune)
                {
                    RemoveGameAttributes(method, closure);
                    RemoveGameAttributes(method.MethodReturnType, closure);
                    foreach (var parameter in method.Parameters) RemoveGameAttributes(parameter, closure);
                    foreach (var parameter in method.GenericParameters) RemoveGameAttributes(parameter, closure);
                }
            }

            foreach (var field in type.Fields)
            {
                // Static arrays and the like keep their bytes in the file; the shape does not need them.
                if (field.InitialValue != null && field.InitialValue.Length > 0)
                {
                    field.InitialValue = Array.Empty<byte>();
                }
            }

            type.SecurityDeclarations.Clear();
        }

        private static void StripMethod(MethodDefinition method)
        {
            method.Overrides.Clear();
            method.SecurityDeclarations.Clear();
            if (!method.HasBody) return;

            var body = new MethodBody(method);
            var il = body.GetILProcessor();
            // `throw null` satisfies every return type without knowing what it is.
            il.Append(il.Create(OpCodes.Ldnull));
            il.Append(il.Create(OpCodes.Throw));
            method.Body = body;
        }

        /// <summary>
        /// Attributes the game defines tell the game's own tooling something and the compiler nothing, so they
        /// go. Those of the framework stay, and so do the compiler's own markers, which the game may define
        /// itself: the compiler reads them by name. Each of those stays with its type and constructor.
        /// </summary>
        private static void RemoveGameAttributes(ICustomAttributeProvider provider, Closure closure)
        {
            if (!provider.HasCustomAttributes) return;
            foreach (var attribute in provider.CustomAttributes.ToList())
            {
                var type = closure.Define(attribute.AttributeType);
                if (type == null) continue;
                var constructor = ResolveOrNull(attribute.Constructor);
                var keep = type.FullName.StartsWith("System.", StringComparison.Ordinal)
                    && closure.Types.Contains(type)
                    && constructor != null
                    && closure.Methods.Contains(constructor);
                if (!keep) provider.CustomAttributes.Remove(attribute);
            }
        }

        private static TypeDefinition? ResolveOrNull(ExportedType type)
        {
            try { return type.Resolve(); }
            catch (AssemblyResolutionException) { return null; }
        }

        private static MethodDefinition? ResolveOrNull(MethodReference method)
        {
            try { return method.Resolve(); }
            catch (AssemblyResolutionException) { return null; }
        }

        // ---- the assemblies the stubs are written from ---------------------------------------------------

        /// <summary>
        /// Finds the assemblies being written first. Writing a stub also needs the framework: a default
        /// value of an enum type is stored as its underlying type, which only the enum's own assembly
        /// tells. That assembly is looked up in the folders the inputs come from, where the game keeps
        /// its framework.
        /// </summary>
        private sealed class StubResolver : IAssemblyResolver
        {
            private readonly Dictionary<string, AssemblyDefinition> byName = new Dictionary<string, AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);
            private readonly DefaultAssemblyResolver neighbours = new DefaultAssemblyResolver();

            public void Add(AssemblyDefinition assembly) => byName[assembly.Name.Name] = assembly;

            public void AddSearchDirectory(string directory) => neighbours.AddSearchDirectory(directory);

            public AssemblyDefinition? Resolve(AssemblyNameReference name)
            {
                if (byName.TryGetValue(name.Name, out var found)) return found;
                try
                {
                    return neighbours.Resolve(name);
                }
                catch (AssemblyResolutionException)
                {
                    return null;
                }
            }

            public AssemblyDefinition? Resolve(AssemblyNameReference name, ReaderParameters parameters) => Resolve(name);

            public void Dispose()
            {
                neighbours.Dispose();
            }
        }

        // ---- what stays ------------------------------------------------------------------------------------

        /// <summary>Works out which types and members of the game assemblies the plugin needs.</summary>
        private sealed class Closure
        {
            private readonly HashSet<AssemblyDefinition> assemblies;
            private readonly HashSet<string> assemblyNames;
            private readonly List<TypeDefinition> allTypes;
            private readonly HashSet<TypeDefinition> gameTypes;
            private readonly HashSet<string> referenceNames;
            private readonly HashSet<TypeDefinition> referenceTypes;
            private readonly HashSet<TypeDefinition> seenReferenceTypes = new HashSet<TypeDefinition>();

            public Closure(List<AssemblyDefinition> game, List<AssemblyDefinition> references)
            {
                referenceNames = new HashSet<string>(references.Select(a => a.Name.Name), StringComparer.OrdinalIgnoreCase);
                referenceTypes = new HashSet<TypeDefinition>(references.SelectMany(a => a.Modules).SelectMany(m => m.GetTypes()));
                assemblies = new HashSet<AssemblyDefinition>(game);
                assemblyNames = new HashSet<string>(game.Select(a => a.Name.Name), StringComparer.OrdinalIgnoreCase);
                allTypes = game.SelectMany(a => a.Modules).SelectMany(m => m.GetTypes()).ToList();
                gameTypes = new HashSet<TypeDefinition>(allTypes);
            }

            public HashSet<TypeDefinition> Types { get; } = new HashSet<TypeDefinition>();
            public HashSet<MethodDefinition> Methods { get; } = new HashSet<MethodDefinition>();
            public HashSet<FieldDefinition> Fields { get; } = new HashSet<FieldDefinition>();
            public HashSet<PropertyDefinition> Properties { get; } = new HashSet<PropertyDefinition>();
            public HashSet<EventDefinition> Events { get; } = new HashSet<EventDefinition>();

            // ---- finding a game type ----

            /// <summary>The game type a reference names, or null for anything that is not one of the game assemblies.</summary>
            public TypeDefinition? Define(TypeReference? reference) => Find(reference, assemblyNames, gameTypes);

            /// <summary>The type of one of the other assemblies the plugin builds against, or null.</summary>
            private TypeDefinition? DefineReferenced(TypeReference? reference) => Find(reference, referenceNames, referenceTypes);

            private static TypeDefinition? Find(TypeReference? reference, HashSet<string> assemblyNames, HashSet<TypeDefinition> types)
            {
                if (reference == null || reference is GenericParameter || reference is TypeSpecification) return null;
                if (reference is TypeDefinition definition) return types.Contains(definition) ? definition : null;

                var scope = reference.Scope;
                var name = scope is AssemblyNameReference a ? a.Name : scope is ModuleDefinition m ? m.Assembly.Name.Name : null;
                if (name == null || !assemblyNames.Contains(name)) return null;
                try
                {
                    var resolved = reference.Resolve();
                    return resolved != null && types.Contains(resolved) ? resolved : null;
                }
                catch (AssemblyResolutionException)
                {
                    return null;
                }
            }

            private static IEnumerable<TypeReference> Parts(TypeReference? type)
            {
                switch (type)
                {
                    case null:
                    case GenericParameter _:
                        yield break;
                    case GenericInstanceType generic:
                        foreach (var part in Parts(generic.ElementType)) yield return part;
                        foreach (var argument in generic.GenericArguments)
                            foreach (var part in Parts(argument)) yield return part;
                        yield break;
                    case IModifierType modifier:
                        foreach (var part in Parts(modifier.ModifierType)) yield return part;
                        foreach (var part in Parts(((TypeSpecification)type).ElementType)) yield return part;
                        yield break;
                    case FunctionPointerType pointer:
                        foreach (var part in Parts(pointer.ReturnType)) yield return part;
                        foreach (var parameter in pointer.Parameters)
                            foreach (var part in Parts(parameter.ParameterType)) yield return part;
                        yield break;
                    case TypeSpecification specification:
                        foreach (var part in Parts(specification.ElementType)) yield return part;
                        yield break;
                    default:
                        yield return type;
                        yield break;
                }
            }

            private TypeDefinition? BaseOf(TypeDefinition type)
            {
                var baseType = type.BaseType;
                if (baseType is GenericInstanceType generic) baseType = generic.ElementType;
                return Define(baseType);
            }

            // ---- keeping ----

            private void KeepReference(TypeReference? reference)
            {
                foreach (var part in Parts(reference))
                {
                    var type = Define(part);
                    if (type != null) KeepType(type);
                }
            }

            private void KeepType(TypeDefinition type)
            {
                if (!Types.Add(type)) return;

                if (type.DeclaringType != null) KeepType(type.DeclaringType);
                KeepReference(type.BaseType);
                foreach (var implemented in type.Interfaces) KeepReference(implemented.InterfaceType);
                KeepGenericParameters(type.GenericParameters);
                KeepCompilerAttributes(type);

                var isDelegate = type.BaseType?.FullName == "System.MulticastDelegate";
                foreach (var field in type.Fields)
                {
                    // Constants are inlined where they are used, so the plugin's compiled code never names them.
                    if (field.IsLiteral || (type.IsValueType && !field.IsStatic)) KeepField(field);
                }
                if (isDelegate)
                {
                    foreach (var method in type.Methods) KeepMethod(method);
                }
            }

            private void KeepGenericParameters(IEnumerable<GenericParameter> parameters)
            {
                foreach (var parameter in parameters)
                    foreach (var constraint in parameter.Constraints)
                        KeepReference(constraint.ConstraintType);
            }

            private void KeepMethod(MethodDefinition method)
            {
                if (!Methods.Add(method)) return;

                var type = method.DeclaringType;
                KeepType(type);
                KeepReference(method.ReturnType);
                foreach (var parameter in method.Parameters)
                {
                    KeepReference(parameter.ParameterType);
                    KeepCompilerAttributes(parameter);
                }
                KeepGenericParameters(method.GenericParameters);
                KeepCompilerAttributes(method);
                KeepCompilerAttributes(method.MethodReturnType);

                foreach (var property in type.Properties)
                {
                    if (property.GetMethod == method || property.SetMethod == method || property.OtherMethods.Contains(method)) KeepProperty(property);
                }
                foreach (var ev in type.Events)
                {
                    if (ev.AddMethod == method || ev.RemoveMethod == method || ev.InvokeMethod == method || ev.OtherMethods.Contains(method)) KeepEvent(ev);
                }
            }

            private void KeepField(FieldDefinition field)
            {
                if (!Fields.Add(field)) return;
                KeepType(field.DeclaringType);
                KeepReference(field.FieldType);
                KeepCompilerAttributes(field);
            }

            private void KeepProperty(PropertyDefinition property)
            {
                if (!Properties.Add(property)) return;
                KeepType(property.DeclaringType);
                KeepReference(property.PropertyType);
                foreach (var parameter in property.Parameters) KeepReference(parameter.ParameterType);
                KeepCompilerAttributes(property);
                foreach (var accessor in new[] { property.GetMethod, property.SetMethod }.Concat(property.OtherMethods))
                {
                    if (accessor != null) KeepMethod(accessor);
                }
            }

            private void KeepEvent(EventDefinition ev)
            {
                if (!Events.Add(ev)) return;
                KeepType(ev.DeclaringType);
                KeepReference(ev.EventType);
                KeepCompilerAttributes(ev);
                foreach (var accessor in new[] { ev.AddMethod, ev.RemoveMethod, ev.InvokeMethod }.Concat(ev.OtherMethods))
                {
                    if (accessor != null) KeepMethod(accessor);
                }
            }

            private void KeepAllMembers(TypeDefinition type)
            {
                KeepType(type);
                foreach (var method in type.Methods) KeepMethod(method);
                foreach (var field in type.Fields) KeepField(field);
                foreach (var property in type.Properties) KeepProperty(property);
                foreach (var ev in type.Events) KeepEvent(ev);
            }

            /// <summary>
            /// The compiler reads some attributes by name, whichever assembly defines them (`IsReadOnly`, `Nullable`
            /// and the like); a game assembly may carry its own copies. Those stay with their constructors.
            /// </summary>
            private void KeepCompilerAttributes(ICustomAttributeProvider provider)
            {
                if (!provider.HasCustomAttributes) return;
                foreach (var attribute in provider.CustomAttributes)
                {
                    var type = Define(attribute.AttributeType);
                    if (type == null || !type.FullName.StartsWith("System.", StringComparison.Ordinal)) continue;
                    KeepType(type);
                    var constructor = ResolveOrNull(attribute.Constructor);
                    if (constructor != null && assemblies.Contains(constructor.Module.Assembly)) KeepMethod(constructor);
                }
            }

            // ---- roots ----

            /// <summary>Everything the plugin's compiled code names, and what the compiler needs to build it.</summary>
            public void AddPlugin(ModuleDefinition plugin, List<string> warnings)
            {
                foreach (var reference in plugin.GetTypeReferences()) KeepReference(reference);
                foreach (var member in plugin.GetMemberReferences()) KeepMemberReference(member, warnings);
                foreach (var reference in plugin.GetTypeReferences()) KeepReferencedType(reference);
                foreach (var member in plugin.GetMemberReferences()) KeepReferencedMember(member);

                foreach (var provider in Providers(plugin)) KeepAttributeUses(provider, warnings);

                foreach (var type in plugin.GetTypes())
                {
                    // A class the plugin derives from: the compiler matches each override against what the base
                    // offers, and the compiled code never names an override's base method.
                    for (var baseType = NextBase(type); baseType != null; baseType = NextBase(baseType))
                    {
                        // A class of another assembly is passed through; what it builds on is reached from the plugin's
                        // reference to it.
                        if (Define(baseType) == null) continue;
                        KeepType(baseType);
                        foreach (var method in baseType.Methods)
                        {
                            if (method.IsVirtual && !method.IsFinal && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly)) KeepMethod(method);
                        }
                    }
                    // An interface the plugin implements: the compiler matches every member. The compiler
                    // lists the interfaces such an interface builds on among the plugin's own.
                    foreach (var implemented in type.Interfaces)
                    {
                        foreach (var part in Parts(implemented.InterfaceType))
                        {
                            var definition = Define(part);
                            if (definition != null) KeepAllMembers(definition);
                        }
                    }
                }
            }

            // ---- the other assemblies the plugin builds against ----

            private TypeDefinition? NextBase(TypeDefinition type)
            {
                var baseType = type.BaseType is GenericInstanceType generic ? generic.ElementType : type.BaseType;
                return Define(baseType) ?? DefineReferenced(baseType);
            }

            /// <summary>The game types such a type builds on: they have to be there for the compiler to know it.</summary>
            private void KeepReferencedType(TypeReference reference)
            {
                foreach (var part in Parts(reference))
                {
                    var type = DefineReferenced(part);
                    if (type != null) KeepReferencedType(type);
                }
            }

            private void KeepReferencedType(TypeDefinition type)
            {
                if (!seenReferenceTypes.Add(type)) return;
                KeepReferencedTypeOrGame(type.BaseType);
                foreach (var implemented in type.Interfaces) KeepReferencedTypeOrGame(implemented.InterfaceType);
            }

            /// <summary>The game types in a signature of another assembly, and what that signature names of it.</summary>
            private void KeepReferencedTypeOrGame(TypeReference? reference)
            {
                KeepReference(reference);
                if (reference != null) KeepReferencedType(reference);
            }

            /// <summary>
            /// The compiler weighs every overload of a member the plugin calls, so each one's signature has to
            /// be readable, not only the one the compiled code names.
            /// </summary>
            private void KeepReferencedMember(MemberReference member)
            {
                var declaring = member.DeclaringType;
                if (declaring == null) return;
                var owner = DefineReferenced(declaring is GenericInstanceType generic ? generic.ElementType : declaring);
                if (owner == null) return;

                foreach (var method in owner.Methods.Where(m => m.Name == member.Name))
                {
                    foreach (var parameter in method.Parameters) KeepReferencedTypeOrGame(parameter.ParameterType);
                }
            }

            private void KeepMemberReference(MemberReference member, List<string> warnings)
            {
                var declaring = member.DeclaringType;
                if (declaring == null) return;
                var owner = Define(declaring is GenericInstanceType generic ? generic.ElementType : declaring);
                if (owner == null) return;

                KeepType(owner);
                var found = false;
                for (var type = owner; type != null && !found; type = BaseOf(type))
                {
                    if (member is FieldReference)
                    {
                        foreach (var field in type.Fields.Where(f => f.Name == member.Name))
                        {
                            KeepField(field);
                            found = true;
                        }
                    }
                    else
                    {
                        foreach (var method in type.Methods.Where(m => m.Name == member.Name))
                        {
                            KeepMethod(method);
                            found = true;
                        }
                    }
                }
                if (!found)
                {
                    warnings.Add($"{owner.FullName}::{member.Name} is used by the plugin and is not in {owner.Module.Assembly.Name.Name}");
                }
            }

            /// <summary>
            /// The properties and fields an attribute of the plugin sets are named only in its blob, not
            /// referenced by the compiled code. The types of its arguments are followed here as well, in case
            /// the compiler leaves them out of the type table.
            /// </summary>
            private void KeepAttributeUses(ICustomAttributeProvider provider, List<string> warnings)
            {
                if (!provider.HasCustomAttributes) return;
                foreach (var attribute in provider.CustomAttributes)
                {
                    KeepMemberReference(attribute.Constructor, warnings);
                    foreach (var argument in attribute.ConstructorArguments) KeepArgument(argument);

                    var attributeType = Define(attribute.AttributeType);
                    foreach (var named in attribute.Properties)
                    {
                        KeepArgument(named.Argument);
                        for (var type = attributeType; type != null; type = BaseOf(type))
                        {
                            var property = type.Properties.FirstOrDefault(p => p.Name == named.Name);
                            if (property == null) continue;
                            KeepProperty(property);
                            break;
                        }
                    }
                    foreach (var named in attribute.Fields)
                    {
                        KeepArgument(named.Argument);
                        for (var type = attributeType; type != null; type = BaseOf(type))
                        {
                            var field = type.Fields.FirstOrDefault(f => f.Name == named.Name);
                            if (field == null) continue;
                            KeepField(field);
                            break;
                        }
                    }
                }
            }

            private void KeepArgument(CustomAttributeArgument argument)
            {
                KeepReference(argument.Type);
                switch (argument.Value)
                {
                    case TypeReference type:
                        KeepReference(type);
                        break;
                    case CustomAttributeArgument[] items:
                        foreach (var item in items) KeepArgument(item);
                        break;
                    case CustomAttributeArgument boxed:
                        KeepArgument(boxed);
                        break;
                }
            }

            private static IEnumerable<ICustomAttributeProvider> Providers(ModuleDefinition module)
            {
                yield return module.Assembly;
                yield return module;
                foreach (var type in module.GetTypes())
                {
                    yield return type;
                    foreach (var parameter in type.GenericParameters) yield return parameter;
                    foreach (var field in type.Fields) yield return field;
                    foreach (var property in type.Properties) yield return property;
                    foreach (var ev in type.Events) yield return ev;
                    foreach (var method in type.Methods)
                    {
                        yield return method;
                        yield return method.MethodReturnType;
                        foreach (var parameter in method.Parameters) yield return parameter;
                        foreach (var parameter in method.GenericParameters) yield return parameter;
                    }
                }
            }

            // ---- the keep list ----

            public void AddKeepList(IEnumerable<string> entries, List<string> warnings)
            {
                foreach (var raw in entries)
                {
                    var entry = raw.Trim();
                    if (entry.Length == 0 || entry.StartsWith("#", StringComparison.Ordinal)) continue;

                    var separator = entry.IndexOf("::", StringComparison.Ordinal);
                    var typeName = separator < 0 ? entry : entry.Substring(0, separator);
                    var memberName = separator < 0 ? null : entry.Substring(separator + 2);

                    var type = allTypes.FirstOrDefault(t => t.FullName == typeName);
                    if (type == null)
                    {
                        warnings.Add($"The keep entry \"{entry}\" names a type no game assembly has");
                        continue;
                    }

                    if (memberName == null)
                    {
                        KeepAllMembers(type);
                        continue;
                    }

                    KeepType(type);
                    var any = false;
                    foreach (var method in type.Methods.Where(m => m.Name == memberName)) { KeepMethod(method); any = true; }
                    foreach (var field in type.Fields.Where(f => f.Name == memberName)) { KeepField(field); any = true; }
                    foreach (var property in type.Properties.Where(p => p.Name == memberName)) { KeepProperty(property); any = true; }
                    foreach (var ev in type.Events.Where(e => e.Name == memberName)) { KeepEvent(ev); any = true; }
                    if (!any) warnings.Add($"The keep entry \"{entry}\" names a member the type does not have");
                }
            }
        }
    }
}
