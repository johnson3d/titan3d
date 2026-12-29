using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using EngineNS.Hotfix;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;

namespace Titan.Tests.Base;

[TestFixture]
public class HotfixTests
{
    private string mRoot;

    [SetUp]
    public void SetUp() => mRoot = Directory.CreateTempSubdirectory("titan-hotfix-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(mRoot, recursive: true);

    private string Compile(string name, string source, params string[] references)
    {
        var path = Path.Combine(mRoot, name + ".dll");
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var files = new[] { typeof(object).Assembly.Location, Path.Combine(runtime, "System.Runtime.dll"),
            typeof(TtHotfixableAttribute).Assembly.Location }.Concat(references);
        var compilation = CSharpCompilation.Create(name,
            new[] { CSharpSyntaxTree.ParseText(source, path: name + ".cs", encoding: Encoding.UTF8) },
            files.Select(f => MetadataReference.CreateFromFile(f)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var il = File.Create(path);
        using var symbols = File.Create(Path.ChangeExtension(path, ".pdb"));
        var result = compilation.Emit(il, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics));
        return path;
    }

    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [TestCase("pdb", 123)]
    [TestCase("tpdb", 123)]
    [TestCase("fallback", 123)]
    [TestCase("missing", 0)]
    [TestCase("mismatched", 0)]
    [TestCase("invalid", 0)]
    public void PatchStackTraceUsesOnlyMatchingSymbols(string symbols, int expectedLine)
    {
        var path = Compile("Host", "public class Actor { [EngineNS.Hotfix.TtHotfixable] public static void Hit() { } }");
        TtHotfixWeaver.Weave(path);
        var patch = Compile("Patch", """
            public static class Fix
            {
                [EngineNS.Hotfix.TtHotfix(typeof(Actor), nameof(Actor.Hit))]
                [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
                public static void Hit()
                {
            #line 123 "HitFix.cs"
                    throw new System.InvalidOperationException("patch");
                }
            }
            """, path);
        TtHotfixWeaver.BindPatch(patch, mRoot);
        var pdb = Path.ChangeExtension(patch, ".pdb");
        var tpdb = Path.ChangeExtension(patch, ".tpdb");
        switch (symbols)
        {
            case "tpdb": File.Move(pdb, tpdb); break;
            case "fallback":
                File.Move(pdb, tpdb);
                File.Copy(Path.ChangeExtension(path, ".pdb"), pdb);
                break;
            case "missing": File.Delete(pdb); break;
            case "mismatched": File.Copy(Path.ChangeExtension(path, ".pdb"), pdb, overwrite: true); break;
            case "invalid": File.WriteAllText(pdb, "invalid"); break;
        }
        var context = new AssemblyLoadContext("Symbols", isCollectible: true);
        try
        {
            var host = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
            var hit = host.GetType("Actor").GetMethod("Hit").CreateDelegate<Action>();
            using var manager = new TtHotfixManager();
            Assert.That(manager.Install(host, patch, Digest(patch)), Is.EqualTo(1));
            // 运行中可覆盖、移除开发产物，行号仍应来自安装时加载的符号。
            File.Delete(pdb);
            File.Delete(tpdb);
            var error = Assert.Throws<InvalidOperationException>(() => hit());
            var frame = new System.Diagnostics.StackTrace(error, true).GetFrame(0);
            Assert.That(frame.GetMethod().DeclaringType.Name, Is.EqualTo("Fix"));
            Assert.That(frame.GetFileLineNumber(), Is.EqualTo(expectedLine));
            if (expectedLine != 0)
                Assert.That(frame.GetFileName(), Does.EndWith("HitFix.cs"));
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public void InstallReplaceRejectAndUnloadOnExistingInstance()
    {
        var path = Compile("Host", """
            using EngineNS.Hotfix;
            public class Actor
            {
                public int State = 2;
                [TtHotfixable] public virtual int Hit(int amount)
                {
                    try { return State += amount; }
                    finally { State++; }
                }
                [TtHotfixable] public int Hit() => State;
                [TtHotfixable] public static void Move(ref int x, out int y, in int z) => y = ++x + z;
            }
            """);
        Assert.That(TtHotfixWeaver.Weave(path), Is.EqualTo(3));
        var digest = Digest(path);
        Assert.That(TtHotfixWeaver.Weave(path), Is.EqualTo(3));
        Assert.That(Digest(path), Is.EqualTo(digest));
        using (var symbols = Mono.Cecil.ModuleDefinition.ReadModule(path, new Mono.Cecil.ReaderParameters { ReadSymbols = true }))
        {
            var hit = symbols.GetType("Actor").Methods.First(m => m.Name == "Hit");
            Assert.That(hit.DebugInformation.SequencePoints.First().Offset, Is.GreaterThan(0));
        }

        Assert.That(File.Exists(Path.ChangeExtension(path, ".hotfix.json")), Is.False);
        Guid mvid;
        using (var woven = Mono.Cecil.ModuleDefinition.ReadModule(path))
            mvid = woven.Mvid;
        string Patch(string extra, int factor = 3, bool bind = true)
        {
            var result = Compile("Patch", $$"""
                using EngineNS.Hotfix;
                public static class Fix
                {
                    [TtHotfix(typeof(Actor), nameof(Actor.Hit))]
                    public static int FixHit(Actor self, int amount) => self.State += amount * {{factor}};
                    {{extra}}
                }
                """, path);
            if (bind)
                TtHotfixWeaver.BindPatch(result, mRoot);
            return result;
        }
        var context = new AssemblyLoadContext("Game", isCollectible: true);
        try
        {
            var host = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
            Assert.That(host.ManifestModule.ModuleVersionId, Is.EqualTo(mvid));
            var actor = host.GetType("Actor");
            var instance = Activator.CreateInstance(actor);
            var hit = actor.GetMethod("Hit", new[] { typeof(int) }).CreateDelegate<Func<int, int>>(instance);
            var state = actor.GetMethod("Hit", Type.EmptyTypes).CreateDelegate<Func<int>>(instance);
            var move = actor.GetMethod("Move").CreateDelegate<FMove>();
            using var manager = new TtHotfixManager();
            Assert.That(hit(1), Is.EqualTo(3));
            Assert.That(state(), Is.EqualTo(4));

            var good = Patch("""
                [TtHotfix(typeof(Actor), nameof(Actor.Move))]
                public static void FixMove(ref int x, out int y, in int z) => y = (x += 2) * z;
                """);
            var before = Digest(good);
            Assert.That(TtHotfixWeaver.BindPatch(good, mRoot, mvid.ToString()), Is.EqualTo(2));
            Assert.That(Digest(good), Is.EqualTo(before));
            Assert.Throws<InvalidDataException>(() => TtHotfixWeaver.BindPatch(good, mRoot, Guid.Empty.ToString()));
            Assert.Throws<InvalidDataException>(() => manager.Install(host, good, new string('0', 64)));
            Assert.That(manager.Install(host, good, Digest(good)), Is.EqualTo(2));
            Assert.That(hit(2), Is.EqualTo(10));
            Assert.That(state(), Is.EqualTo(10));
            int x = 1;
            move(ref x, out int y, 4);
            Assert.That((x, y), Is.EqualTo((3, 12)));

            var raw = Patch("", bind: false);
            Assert.Throws<InvalidDataException>(() => manager.Install(host, raw, Digest(raw)));
            Assert.Throws<InvalidDataException>(() => Patch("""[TtHotfix(typeof(Actor), "Unknown")] public static void Unknown() { }"""));
            Assert.Throws<InvalidDataException>(() => Patch("""
                [TtHotfix(typeof(Actor), nameof(Actor.Hit))]
                public static int Duplicate(Actor self, int x) => x;
                """));
            Assert.Throws<InvalidDataException>(() => Patch("""
                [TtHotfix(typeof(Actor), nameof(Actor.Move))]
                public static void Wrong(ref int x, ref int y, in int z) { }
                """, 99));
            Assert.That(hit(1), Is.EqualTo(13));
            var replacement = Patch("", 5);
            Assert.That(manager.Install(host, replacement, Digest(replacement)), Is.EqualTo(1));
            Assert.That(hit(1), Is.EqualTo(18));
            move(ref x, out y, 4);
            Assert.That((x, y), Is.EqualTo((4, 8)));
            Assert.That(manager.Uninstall(host), Is.True);
            Assert.That(hit(1), Is.EqualTo(19));
            Assert.That(state(), Is.EqualTo(20));
        }
        finally
        {
            context.Unload();
        }
    }

    private delegate void FMove(ref int x, out int y, in int z);

    [Test]
    public void PatchAndHostCanSwitchIndividualMethodsWithoutReloading()
    {
        var path = Compile("Host", """
            using EngineNS.Hotfix;
            public class Actor
            {
                [TtHotfixable] public int Hit() => 1;
                [TtHotfixable] public int Hit(int amount) => amount;
                [TtHotfixable] public static void Toggle(TtHotfixManager manager, bool enable) { }
            }
            """);
        TtHotfixWeaver.Weave(path);
        var patch = Compile("Patch", """
            using EngineNS.Hotfix;
            public static class Fix
            {
                private static int Calls;
                [TtHotfix(typeof(Actor), nameof(Actor.Hit))]
                public static int Get(Actor self) => 10 + ++Calls;
                [TtHotfix(typeof(Actor), nameof(Actor.Hit), AutoInstall = false)]
                public static int Boost(Actor self, int amount) => amount * 2;
                [TtHotfix(typeof(Actor), nameof(Actor.Toggle))]
                public static void Toggle(TtHotfixManager manager, bool enable)
                {
                    if (enable)
                        manager.Install(typeof(Actor), nameof(Actor.Hit), new[] { typeof(int) });
                    else
                        manager.Uninstall(typeof(Actor), nameof(Actor.Hit), new[] { typeof(int) });
                }
            }
            """, path);
        Assert.That(TtHotfixWeaver.BindPatch(patch, mRoot), Is.EqualTo(3));
        var context = new AssemblyLoadContext("Switch", isCollectible: true);
        try
        {
            var host = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
            var actor = host.GetType("Actor");
            var instance = Activator.CreateInstance(actor);
            var args = new[] { typeof(int) };
            var get = actor.GetMethod("Hit", Type.EmptyTypes).CreateDelegate<Func<int>>(instance);
            var hit = actor.GetMethod("Hit", args).CreateDelegate<Func<int, int>>(instance);
            var toggle = actor.GetMethod("Toggle").CreateDelegate<Action<TtHotfixManager, bool>>();
            using var manager = new TtHotfixManager();
            var hash = Digest(patch);
            Assert.That(manager.Install(host, patch, hash), Is.EqualTo(2));
            Assert.That(get(), Is.EqualTo(11));
            Assert.That(hit(4), Is.EqualTo(4));
            Assert.That(manager.IsInstalled(actor, "Hit", args), Is.False);
            Assert.Throws<AmbiguousMatchException>(() => manager.Uninstall(actor, "Hit"));
            Assert.That(manager.Install(actor, "Missing"), Is.False);
            Assert.That(manager.Install(actor, "Hit", new[] { typeof(long) }), Is.False);
            toggle(manager, true);
            Assert.That(hit(4), Is.EqualTo(8));
            Assert.That(manager.IsInstalled(actor, "Hit", args), Is.True);
            Assert.That(manager.Uninstall(actor, "Hit", Type.EmptyTypes), Is.True);
            Assert.That(get(), Is.EqualTo(1));
            Assert.That(hit(4), Is.EqualTo(8));
            Assert.Throws<InvalidDataException>(() => manager.Install(host, patch, new string('0', 64)));
            Assert.That(get(), Is.EqualTo(1));
            Assert.That(hit(4), Is.EqualTo(8));
            toggle(manager, false);
            Assert.That(hit(4), Is.EqualTo(4));
            Assert.That(manager.Uninstall(actor, "Toggle"), Is.True);
            Assert.That(manager.Uninstall(actor, "Toggle"), Is.True);
            Assert.That(manager.Install(actor, "Hit", Type.EmptyTypes), Is.True);
            Assert.That(get(), Is.EqualTo(12), "Re-enabling must reuse the loaded DLL.");

            Assert.That(manager.Install(host, patch, hash, autoInstall: false), Is.Zero);
            Assert.That(manager.HasPackage(host), Is.True);
            File.Delete(patch);
            Assert.That(get(), Is.EqualTo(1));
            Assert.That(manager.IsInstalled(actor, "Toggle"), Is.False);
            Assert.That(manager.Install(actor, "Toggle"), Is.True);
            toggle(manager, true);
            Assert.That(hit(3), Is.EqualTo(6));
            Assert.That(manager.Uninstall(host), Is.True);
            Assert.That(manager.HasPackage(host), Is.False);
            Assert.That(manager.Install(actor, "Toggle"), Is.False);
            Assert.That(hit(3), Is.EqualTo(3));
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public void BindingRejectsMissingSlotsUnmarkedAmbiguousAndMixedHosts()
    {
        var host = Compile("Host", """
            using EngineNS.Hotfix;
            public class Actor
            {
                public static void Unmarked() { }
                [TtHotfixable] public static void Run() { }
                [TtHotfixable] public void Hit() { }
                [TtHotfixable] public static void Hit(Actor actor) { }
            }
            """);
        var other = Compile("Other", """
            public class Enemy { [EngineNS.Hotfix.TtHotfixable] public static void Run() { } }
            """);
        TtHotfixWeaver.Weave(other);
        void Reject(string methods, string reason)
        {
            var patch = Compile("Patch", "using EngineNS.Hotfix; public static class Fix { " + methods + " }", host, other);
            var before = Digest(patch);
            var error = Assert.Throws<InvalidDataException>(() => TtHotfixWeaver.BindPatch(patch, mRoot));
            Assert.That(error.Message, Does.Contain(reason));
            Assert.That(Digest(patch), Is.EqualTo(before));
        }
        const string run = "[TtHotfix(typeof(Actor), nameof(Actor.Run))] public static void Run() { }";
        Reject(run, "Missing woven hotfix slot");
        TtHotfixWeaver.Weave(host);
        Reject("[TtHotfix(typeof(Actor), nameof(Actor.Unmarked))] public static void FixUnmarked() { }", "found 0");
        Reject("[TtHotfix(typeof(Actor), nameof(Actor.Hit))] public static void Hit(Actor self) { }", "found 2");
        Reject(run + "[TtHotfix(typeof(Enemy), nameof(Enemy.Run))] public static void RunEnemy() { }", "one released assembly");
    }

    [Test]
    public void UnsupportedMarkedMethodFailsBeforeWriting()
    {
        var path = Compile("Bad", "public class C<T> { [EngineNS.Hotfix.TtHotfixable] public T F(T x) => x; }");
        var before = Digest(path);
        Assert.Throws<NotSupportedException>(() => TtHotfixWeaver.Weave(path));
        Assert.That(Digest(path), Is.EqualTo(before));
    }
}
