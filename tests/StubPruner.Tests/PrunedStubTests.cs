using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace StubPruning.Tests
{
    /// <summary>
    /// What the pruned reference stubs must hold so the plugin builds against them as it builds against
    /// the game, and what they must drop. A stub is for compiling against: the plugin has to come out
    /// byte for byte as it does against the full stubs.
    /// </summary>
    public class PrunedStubTests
    {
        private const string G = "Game";

        private static void PluginBuildsUnchanged(Outcome r)
        {
            Assert.True(r.CompilesAgainstPruned, "The plugin no longer builds against the pruned stubs:\n" + string.Join("\n", r.ErrorsAgainstPruned));
            Assert.True(r.PluginIsUnchanged, "The plugin builds to something else against the pruned stubs.");
        }

        // ---- what the plugin calls stays -------------------------------------------------------------

        [Fact]
        public void AMethodThePluginCallsStillBuildsAgainstTheStub()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } } }");
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Counter", "Count"));
        }

        [Fact]
        public void AFieldThePluginReadsStillBuildsAgainstTheStub()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Box { public int Size; public int Spare; } }");
            var r = s.Run("class P { int Run(G.Box b) { return b.Size; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Box", "Size"));
            Assert.False(r.HasMember(G, "G.Box", "Spare"));
        }

        [Fact]
        public void APropertyThePluginReadsKeepsItsDefinitionAndBothAccessors()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Level { public int Value { get; set; } } }");
            var r = s.Run("class P { int Run(G.Level l) { return l.Value; } }");

            PluginBuildsUnchanged(r);
            var property = r.Type(G, "G.Level").Properties.Single(p => p.Name == "Value");
            Assert.NotNull(property.GetMethod);
            Assert.NotNull(property.SetMethod);
        }

        [Fact]
        public void AnEventThePluginSubscribesToKeepsItsDefinition()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Bell { public event System.Action Rung; public void Ring() { Rung?.Invoke(); } } }");
            var r = s.Run("class P { void Run(G.Bell b) { b.Rung += () => { }; } }");

            PluginBuildsUnchanged(r);
            Assert.Contains(r.Type(G, "G.Bell").Events, e => e.Name == "Rung");
        }

        [Fact]
        public void AllOverloadsOfACalledMethodStaySoALaterEditCannotBindToAnother()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public class Bag {
                    public void Add(int v) { }
                    public void Add(long v) { }
                    public void Add(string v) { }
                    public void Clear() { }
                } }
                """);
            var r = s.Run("class P { void Run(G.Bag b) { b.Add(1); } }");

            PluginBuildsUnchanged(r);
            Assert.Equal(3, r.Type(G, "G.Bag").Methods.Count(m => m.Name == "Add"));
            Assert.False(r.HasMember(G, "G.Bag", "Clear"));
        }

        [Fact]
        public void TheTypesInTheSignatureOfAKeptOverloadStayToo()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Widget { public void Spin() { } }
                    public class Gadget { public void Whirr() { } }
                    public class Bag {
                        public void Add(int v) { }
                        public void Add(Widget w) { }
                        public Gadget Add(string s) { return null; }
                    }
                }
                """);
            var r = s.Run("class P { void Run(G.Bag b) { b.Add(1); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Widget"));
            Assert.True(r.HasType(G, "G.Gadget"));
            Assert.False(r.HasMember(G, "G.Widget", "Spin"));
        }

        [Fact]
        public void TheTypeOfAStructFieldStaysEvenWhenNothingNamesIt()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Widget { public void Spin() { } }
                    public struct Holder { private Widget held; public int count; }
                }
                """);
            var r = s.Run("class P { object Run() { return new G.Holder(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Widget"));
        }

        [Fact]
        public void AnExtensionMethodStillBinds()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public static class Ext {
                    public static int Twice(this int v) { return v * 2; }
                    public static int Thrice(this int v) { return v * 3; }
                } }
                """);
            var r = s.Run("using G; class P { int Run() { return 3.Twice(); } }");

            PluginBuildsUnchanged(r);
            Assert.False(r.HasMember(G, "G.Ext", "Thrice"));
        }

        [Fact]
        public void AGenericMethodKeepsTheTypeItIsCalledWithAndItsConstraint()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Marker { }
                    public class Thing : Marker { }
                    public class Finder { public T Get<T>() where T : Marker { return default(T); } }
                }
                """);
            var r = s.Run("class P { object Run() { return new G.Finder().Get<G.Thing>(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Marker"));
            Assert.True(r.HasType(G, "G.Thing"));
        }

        [Fact]
        public void ADelegateTheCodeCreatesAndCallsKeepsItsSignature()
        {
            using var s = new Scenario().Game(G, "namespace G { public delegate int Hook(int a); }");
            var r = s.Run("class P { G.Hook h = a => a; int Run() { return h(1); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Hook", "Invoke"));
        }

        [Fact]
        public void ADelegateThePluginOnlyAssignsStillKeepsItsSignatureForTheLambda()
        {
            using var s = new Scenario().Game(G, "namespace G { public delegate int Hook(int a); }");
            var r = s.Run("class P { G.Hook h = a => a; }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Hook", "Invoke"));
        }

        [Fact]
        public void AnOverrideThePluginCallsKeepsTheMethodItOverrides()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Base { public virtual int Score() { return 0; } }
                    public class Derived : Base { public override int Score() { return 1; } }
                }
                """);
            var r = s.Run("class P { int Run() { return new G.Derived().Score(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Base", "Score"));
        }

        [Fact]
        public void AConstructorOfABaseClassIsNotKeptForTheTypeThePluginCreates()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Base { public Base(int a) { } public Base(string b) { } }
                    public class Derived : Base { public Derived() : base(1) { } }
                }
                """);
            var r = s.Run("class P { object Run() { return new G.Derived(); } }");

            PluginBuildsUnchanged(r);
            Assert.Equal(0, r.Type(G, "G.Base").Methods.Count(m => m.Name == ".ctor"));
        }

        [Fact]
        public void AMultiDimensionalArrayOfAGameTypeReportsNothingMissing()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Item { public int Weight; } }");
            var r = s.Run("class P { void Run() { var grid = new G.Item[2, 2]; grid[0, 0] = new G.Item(); } }");

            PluginBuildsUnchanged(r);
            Assert.Empty(r.Report.Warnings);
        }

        [Fact]
        public void ADefaultParameterOfAFrameworkEnumIsWrittenWithTheFrameworkOfTheGameFolder()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public class Files { public int Open(System.IO.FileAccess access = System.IO.FileAccess.Read) { return 1; } } }
                """);
            var r = s.Run("class P { int Run() { return new G.Files().Open(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Files", "Open"));
        }

        [Fact]
        public void AConstantOfATypeTheCodeUsesStaysBecauseTheCompilerInlinesIt()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public class Cap {
                    public const int Max = 3;
                    public const int Min = 1;
                    public int Get() { return 1; }
                } }
                """);
            var r = s.Run("class P { int Run() { return new G.Cap().Get() + G.Cap.Max; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Cap", "Max"));
            Assert.True(r.HasMember(G, "G.Cap", "Min"));
        }

        // ---- what the plugin never touches goes ------------------------------------------------------

        [Fact]
        public void ATypeThePluginNeverTouchesIsNotInTheStub()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Counter { public int Count() { return 1; } public int Spare() { return 2; } private int hidden; internal void Quiet() { } }
                    public class Hidden { public void Boo() { } }
                }
                """);
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            PluginBuildsUnchanged(r);
            Assert.False(r.HasType(G, "G.Hidden"));
            Assert.False(r.HasMember(G, "G.Counter", "Spare"));
            Assert.False(r.HasMember(G, "G.Counter", "hidden"));
            Assert.False(r.HasMember(G, "G.Counter", "Quiet"));
        }

        [Fact]
        public void ABaseClassOfAUsedTypeStaysWithoutItsOtherMembers()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Obj { public string name; public void Destroy() { } }
                    public class Comp : Obj { public void Poke() { } }
                    public class Beh : Comp { public void Enable() { } }
                }
                """);
            var r = s.Run("class P { void Run(G.Beh b) { b.Enable(); G.Comp c = b; G.Obj o = c; o.ToString(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Obj"));
            Assert.True(r.HasType(G, "G.Comp"));
            Assert.False(r.HasMember(G, "G.Comp", "Poke"));
            Assert.False(r.HasMember(G, "G.Obj", "Destroy"));
            Assert.False(r.HasMember(G, "G.Obj", "name"));
        }

        [Fact]
        public void ATypeTheCodeOnlyPassesAlongIsKeptWithoutItsMembers()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Maker { public Widget Make() { return null; } }
                    public class Widget { public void Spin() { } }
                }
                """);
            var r = s.Run("class P { object Run() { return new G.Maker().Make(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Widget"));
            Assert.False(r.HasMember(G, "G.Widget", "Spin"));
        }

        [Fact]
        public void ANestedTypeKeepsItsDeclaringTypeAndNotItsSiblings()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public class Outer {
                    public class Inner { public int V; }
                    public class Other { public int W; }
                } }
                """);
            var r = s.Run("class P { int Run() { return new G.Outer.Inner().V; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Outer"));
            Assert.True(r.HasType(G, "G.Outer/Inner"));
            Assert.False(r.HasType(G, "G.Outer/Other"));
        }

        [Fact]
        public void ANestedTypeOnlyAKeptOverloadReturnsKeepsItsDeclaringType()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Outer { public class Inner { public int V; } }
                    public class Maker {
                        public int Make(int a) { return a; }
                        public Outer.Inner Make(string s) { return null; }
                    }
                }
                """);
            var r = s.Run("class P { int Run() { return new G.Maker().Make(1); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Outer"));
            Assert.True(r.HasType(G, "G.Outer/Inner"));
        }

        [Fact]
        public void AnAssemblyThePluginNeverUsesStaysAsAnEmptyShell()
        {
            using var s = new Scenario()
                .Game("Used", "namespace G { public class Counter { public int Count() { return 1; } } }")
                .Game("Unused", "namespace U { public class Other { public int Spare() { return 2; } } }");
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(File.Exists(Path.Combine(r.PrunedDir, "Unused.dll")));
            Assert.Empty(r.Types("Unused"));
        }

        // ---- what the code of the game's own types needs ---------------------------------------------

        [Fact]
        public void AnOverrideOfAGameVirtualMethodStillBuildsAndEveryVirtualStays()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public class Base {
                    protected virtual void OnEnable() { }
                    public virtual int Score() { return 0; }
                    protected virtual void Spare() { }
                    public void Plain() { }
                } }
                """);
            var r = s.Run("class Mine : G.Base { protected override void OnEnable() { } public override int Score() { return 5; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Base", "OnEnable"));
            Assert.True(r.HasMember(G, "G.Base", "Score"));
            Assert.True(r.HasMember(G, "G.Base", "Spare"));
            Assert.False(r.HasMember(G, "G.Base", "Plain"));
        }

        [Fact]
        public void AbstractMembersThePluginImplementsStayInTheStub()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public abstract class Job {
                    public abstract void Run();
                    public abstract int Id { get; }
                } }
                """);
            var r = s.Run("class Mine : G.Job { public override void Run() { } public override int Id { get { return 1; } } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Job", "Run"));
            Assert.True(r.HasMember(G, "G.Job", "Id"));
        }

        [Fact]
        public void AGameInterfaceThePluginImplementsKeepsAllItsMembers()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public interface IHandler {
                    void Handle(int a);
                    void Spare();
                    int Level { get; }
                } }
                """);
            var r = s.Run("class Mine : G.IHandler { public void Handle(int a) { } public void Spare() { } public int Level { get { return 1; } } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.IHandler", "Handle"));
            Assert.True(r.HasMember(G, "G.IHandler", "Spare"));
            Assert.True(r.HasMember(G, "G.IHandler", "Level"));
        }

        [Fact]
        public void AGameInterfaceThePluginImplementsKeepsTheMembersOfTheInterfacesItBuildsOn()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public interface IParent { void Walk(); }
                    public interface IChild : IParent { void Run(); }
                }
                """);
            var r = s.Run("class Mine : G.IChild { public void Walk() { } public void Run() { } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.IParent", "Walk"));
            Assert.True(r.HasMember(G, "G.IChild", "Run"));
        }

        [Fact]
        public void AGenericGameClassThePluginDerivesFromKeepsWhatItCanOverride()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Thing { }
                    public class Holder<T> { public virtual T Get() { return default(T); } public void Plain() { } }
                }
                """);
            var r = s.Run("class Mine : G.Holder<G.Thing> { public override G.Thing Get() { return null; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Holder`1", "Get"));
            Assert.False(r.HasMember(G, "G.Holder`1", "Plain"));
        }

        [Fact]
        public void AStructKeepsEveryInstanceFieldAndNothingElse()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public struct Stack {
                    public int count;
                    private int hidden;
                    public int Total() { return count + hidden; }
                } }
                """);
            var r = s.Run("class P { int Run() { var s = new G.Stack(); s.count = 2; return s.count; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Stack", "count"));
            Assert.True(r.HasMember(G, "G.Stack", "hidden"));
            Assert.False(r.HasMember(G, "G.Stack", "Total"));
        }

        [Fact]
        public void AnEnumKeepsEveryValue()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public enum Mode { Slow = 1, Fast = 2, Turbo = 4 }
                    public class Gear { public Mode Mode; }
                }
                """);
            var r = s.Run("class P { bool Run(G.Gear g) { return g.Mode == G.Mode.Fast; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Mode", "Slow"));
            Assert.True(r.HasMember(G, "G.Mode", "Fast"));
            Assert.True(r.HasMember(G, "G.Mode", "Turbo"));
        }

        // ---- attributes ------------------------------------------------------------------------------

        [Fact]
        public void ATypeNamedOnlyInAnAttributeArgumentStaysWithTheNamedProperty()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class PatchAttribute : System.Attribute {
                        public PatchAttribute(System.Type target, string method) { }
                        public int Order { get; set; }
                        public int Spare { get; set; }
                    }
                    public class Target { public void Hit() { } }
                }
                """);
            var r = s.Run("""[G.Patch(typeof(G.Target), "Hit", Order = 3)] class P { }""");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Target"));
            Assert.True(r.HasMember(G, "G.PatchAttribute", "Order"));
            Assert.False(r.HasMember(G, "G.PatchAttribute", "Spare"));
        }

        [Fact]
        public void AttributesOfTheGameAreDroppedAndThoseOfTheFrameworkStay()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public sealed class TooltipAttribute : System.Attribute { public TooltipAttribute(string text) { } }
                    [Tooltip("on the type"), System.Obsolete("old")]
                    public class Counter { [Tooltip("on the method")] public int Count() { return 1; } }
                }
                """);
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            Assert.True(r.CompilesAgainstPruned, string.Join("\n", r.ErrorsAgainstPruned));
            var counter = r.Type(G, "G.Counter");
            Assert.DoesNotContain(counter.CustomAttributes, a => a.AttributeType.Name == "TooltipAttribute");
            Assert.Contains(counter.CustomAttributes, a => a.AttributeType.Name == "ObsoleteAttribute");
            Assert.DoesNotContain(counter.Methods.Single(m => m.Name == "Count").CustomAttributes, a => a.AttributeType.Name == "TooltipAttribute");
            Assert.False(r.HasType(G, "G.TooltipAttribute"));
        }

        [Fact]
        public void ACompilerAttributeDefinedInTheGameStaysWithItsType()
        {
            using var s = new Scenario().Game(G, """
                namespace System.Runtime.CompilerServices { public sealed class MarkerAttribute : Attribute { } }
                namespace G { public class Counter { [System.Runtime.CompilerServices.Marker] public int Count() { return 1; } } }
                """);
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "System.Runtime.CompilerServices.MarkerAttribute"));
            var method = r.Type(G, "G.Counter").Methods.Single(m => m.Name == "Count");
            Assert.Contains(method.CustomAttributes, a => a.AttributeType.Name == "MarkerAttribute");
        }

        // ---- type forwarding -------------------------------------------------------------------------

        [Fact]
        public void AFacadeForwardsOnlyTheTypesThatStay()
        {
            using var s = new Scenario()
                .Game("Engine", "namespace E { public class A { public void Go() { } } public class B { } }")
                .Game("Facade", """
                    [assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(E.A))]
                    [assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(E.B))]
                    """);
            var r = s.Run("class P { void Run(E.A a) { a.Go(); } }");

            PluginBuildsUnchanged(r);
            Assert.Equal(new[] { "E.A" }, r.Stub("Facade").ExportedTypes.Select(t => t.FullName).ToArray());
        }

        // ---- other libraries the plugin builds against -----------------------------------------------

        [Fact]
        public void AGameTypeAnOverloadOfAThirdPartyCallMentionsStaysSoTheCompilerCanChooseAmongThem()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Icon { } public class Holder { } }")
                .Library("Lib", """
                    namespace L { public static class Settings {
                        public static void SetIcon(G.Icon icon) { }
                        public static void SetIcon(G.Holder holder, string name) { }
                        public static void Unrelated(G.Holder holder) { }
                    } }
                    """);
            var r = s.Run("class P { void Run() { L.Settings.SetIcon(new G.Icon()); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Holder"));
        }

        [Fact]
        public void AGameTypeAThirdPartyTypeBuildsOnStays()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Frame { public void Show() { } } public class Panel : Frame { } }")
                .Library("Lib", "namespace L { public class Window : G.Panel { public void Open() { } } }");
            var r = s.Run("class P { void Run() { new L.Window().Open(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Frame"));
            Assert.True(r.HasType(G, "G.Panel"));
            Assert.False(r.HasMember(G, "G.Frame", "Show"));
        }

        [Fact]
        public void AGameTypeInTheFieldOfAThirdPartyTypeTheCodeReadsStays()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Holder { } }")
                .Library("Lib", "namespace L { public class Box { public G.Holder Held; public int Size; } }");
            var r = s.Run("class P { object Run(L.Box b) { return b.Held; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Holder"));
        }

        [Fact]
        public void AGameTypeAThirdPartyTypeBuildsOnStaysWhenTheCodeOnlyNamesThatTypeInASignature()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Thing { } }")
                .Library("Lib", "namespace L { public class Item : G.Thing { } }");
            var r = s.Run("class P { string Run(L.Item item) { return item.ToString(); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Thing"));
        }

        [Fact]
        public void AGameInterfaceAThirdPartyTypeImplementsStaysSoTheCompilerCanTestTheTypeAgainstAnother()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public interface IThing { } }")
                .Library("Lib", "namespace L { public class Item : G.IThing { } }");
            var r = s.Run("class P { bool Run(L.Item item) { return item is System.IDisposable; } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.IThing"));
        }

        [Fact]
        public void AGameTypeTheOtherOverloadsOfAGenericThirdPartyTypeMentionStays()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Icon { } public class Holder { } }")
                .Library("Lib", """
                    namespace L { public class Settings<T> {
                        public void SetIcon(G.Icon icon) { }
                        public void SetIcon(G.Holder holder, string name) { }
                    } }
                    """);
            var r = s.Run("class P { void Run(L.Settings<int> settings) { settings.SetIcon(new G.Icon()); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Holder"));
        }

        [Fact]
        public void AGameTypeAThirdPartyTypeInAnOverloadBuildsOnStays()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Thing { } }")
                .Library("Lib", """
                    namespace L {
                        public class Other : G.Thing { }
                        public static class Box {
                            public static void Mix(string text) { }
                            public static void Mix(Other other) { }
                        }
                    }
                    """);
            var r = s.Run("class P { void Run() { L.Box.Mix(\"a\"); } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasType(G, "G.Thing"));
        }

        [Fact]
        public void AGameClassBeyondAThirdPartyClassThePluginDerivesFromKeepsWhatThePluginOverrides()
        {
            using var s = new Scenario()
                .Game(G, "namespace G { public class Base { public virtual void Tick() { } public void Other() { } } }")
                .Library("Lib", "namespace L { public class Mid : G.Base { } }");
            var r = s.Run("class P : L.Mid { public override void Tick() { } }");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Base", "Tick"));
            Assert.False(r.HasMember(G, "G.Base", "Other"));
        }

        // ---- what the plugin names only in its source ------------------------------------------------

        [Fact]
        public void ATypeOnlyTheSourceNamesIsLostAndTheBuildSaysWhich()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Limits { public const int Max = 5; public const int Min = 1; }
                    public class Counter { public int Count() { return 1; } }
                }
                """);
            var r = s.Run("class P { const int M = G.Limits.Max; int Run() { return new G.Counter().Count(); } }");

            Assert.False(r.CompilesAgainstPruned);
            Assert.Contains(r.ErrorsAgainstPruned, e => e.Contains("Limits"));
        }

        [Fact]
        public void AKeepEntryForATypeRestoresItWithAllItsMembers()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Limits { public const int Max = 5; public const int Min = 1; public int Spare() { return 0; } }
                    public class Counter { public int Count() { return 1; } }
                }
                """);
            var r = s.Run("class P { const int M = G.Limits.Max; int Run() { return new G.Counter().Count(); } }", "G.Limits");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Limits", "Min"));
            Assert.True(r.HasMember(G, "G.Limits", "Spare"));
        }

        [Fact]
        public void AKeepEntryForAMemberKeepsTheTypeWithoutTheRestOfItsMembers()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Limits { public const int Max = 5; public const int Min = 1; public int Spare() { return 0; } }
                    public class Counter { public int Count() { return 1; } }
                }
                """);
            var r = s.Run("class P { const int M = G.Limits.Max; int Run() { return new G.Counter().Count(); } }", "G.Limits::Max");

            PluginBuildsUnchanged(r);
            Assert.True(r.HasMember(G, "G.Limits", "Max"));
            Assert.False(r.HasMember(G, "G.Limits", "Spare"));
            Assert.Empty(r.Report.Warnings);
        }

        [Fact]
        public void AKeepEntryThatMatchesNothingIsReported()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } } }");
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }", "G.Nowhere", "G.Counter::Nothing");

            Assert.Contains(r.Report.Warnings, w => w.Contains("G.Nowhere"));
            Assert.Contains(r.Report.Warnings, w => w.Contains("G.Counter::Nothing"));
        }

        // ---- no game code, no churn ------------------------------------------------------------------

        [Fact]
        public void NoCodeResourceOrDataOfTheGameRemainsInAStub()
        {
            using var s = new Scenario().Game(G, """
                namespace G { public class Counter {
                    public static readonly byte[] Table = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                    public int Count() { int sum = 0; for (int i = 0; i < 10; i++) sum += i; return sum; }
                } }
                """);
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            PluginBuildsUnchanged(r);
            AssertNothingOfTheGameRemains(r.Stub(G));
        }

        [Fact]
        public void WithNoPluginEveryTypeAndMemberStaysAndOnlyTheCodeGoes()
        {
            using var s = new Scenario().Game(G, """
                namespace G {
                    public class Counter { public static readonly byte[] Table = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }; public int Count() { return 1; } private int Spare() { return 2; } }
                    public class Hidden { public void Boo() { } }
                }
                """);
            var r = s.StubsOnly();

            Assert.True(r.HasMember(G, "G.Counter", "Count"));
            Assert.True(r.HasMember(G, "G.Counter", "Spare"));
            Assert.True(r.HasType(G, "G.Hidden"));
            AssertNothingOfTheGameRemains(r.Stub(G));
        }

        [Fact]
        public void TheSameInputsGiveTheSameBytesSoACommittedStubDoesNotChurn()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } public int Spare() { return 2; } } }");
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            var again = Path.Combine(r.Root, "again");
            Pruner.Run(new PruneOptions { Inputs = r.Inputs, OutDir = again, ModPath = r.PluginPath });

            Assert.Equal(File.ReadAllBytes(Path.Combine(r.PrunedDir, G + ".dll")), File.ReadAllBytes(Path.Combine(again, G + ".dll")));
        }

        [Fact]
        public void AStubHasAnIdentityOfItsOwnSoNoToolTakesItForTheGameFile()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } } }");
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            using var game = ModuleDefinition.ReadModule(r.Inputs[0]);
            Assert.NotEqual(game.Mvid, r.Stub(G).Mvid);
        }

        [Fact]
        public void TheGameFilesAreNeverChanged()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } public int Spare() { return 2; } } }");
            var before = s.Run("class P { int Run() { return new G.Counter().Count(); } }");
            var hashes = before.Inputs.Select(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))).ToArray();

            var again = Path.Combine(before.Root, "again");
            Pruner.Run(new PruneOptions { Inputs = before.Inputs, OutDir = again, ModPath = before.PluginPath });

            Assert.Equal(hashes, before.Inputs.Select(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))).ToArray());
        }

        // ---- a game update ---------------------------------------------------------------------------

        [Fact]
        public void AGameUpdateThatRemovedWhatThePluginCallsIsReportedByName()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } } }");
            var r = s.RunAfterGameUpdate(
                "class P { int Run() { return new G.Counter().Count(); } }",
                G,
                "namespace G { public class Counter { public int Total() { return 1; } } }");

            Assert.Contains(r.Report.Warnings, w => w.Contains("Count"));
        }

        [Fact]
        public void ARunThatFindsEverythingThePluginUsesReportsNothing()
        {
            using var s = new Scenario().Game(G, "namespace G { public class Counter { public int Count() { return 1; } } }");
            var r = s.Run("class P { int Run() { return new G.Counter().Count(); } }");

            Assert.Empty(r.Report.Warnings);
        }

        // ----------------------------------------------------------------------------------------------

        private static void AssertNothingOfTheGameRemains(ModuleDefinition module)
        {
            Assert.Empty(module.Resources);
            foreach (var type in module.GetTypes())
            {
                foreach (var field in type.Fields)
                {
                    Assert.True(field.InitialValue == null || field.InitialValue.Length == 0, type.FullName + "::" + field.Name + " still carries data");
                }
                foreach (var method in type.Methods.Where(m => m.HasBody))
                {
                    var code = method.Body.Instructions.Select(i => i.OpCode).ToArray();
                    Assert.True(code.SequenceEqual(new[] { OpCodes.Ldnull, OpCodes.Throw }), type.FullName + "::" + method.Name + " still has code");
                }
            }
        }
    }
}
