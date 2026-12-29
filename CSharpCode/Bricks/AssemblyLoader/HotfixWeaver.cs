using Mono.Cecil;
using Mono.Cecil.Cil;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EngineNS.Hotfix
{
    // GameBuilder / 编辑器和 MSBuild 工具共享同一份实现。只处理 Roslyn 的实现程序集。
    public static class TtHotfixWeaver
    {
        private const string Marker = "EngineNS.Hotfix.TtHotfixableAttribute";
        private const string Namespace = "Titan.Generated";
        private const string Table = "<HotfixTable>";

        public static int Weave(string path)
        {
            path = Path.GetFullPath(path);
            var pdb = Path.ChangeExtension(path, ".pdb");
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(path));
            resolver.AddSearchDirectory(AppContext.BaseDirectory);
            using var module = ModuleDefinition.ReadModule(path, new ReaderParameters
            {
                InMemory = true, AssemblyResolver = resolver
            });
            var methods = module.GetTypes().SelectMany(t => t.Methods)
                .Where(m => m.CustomAttributes.Any(a => a.AttributeType.FullName == Marker)).ToArray();
            if (methods.Length == 0)
                return 0;

            var entries = methods.Select(m => new { Method = m, Id = MethodId(Signature(m)) }).ToArray();
            if (entries.Select(e => e.Id).Distinct().Count() != entries.Length)
                throw new InvalidDataException($"Ambiguous hotfix signatures in {path}");

            var table = module.GetType(Namespace, Table);
            if (table == null)
            {
                using var inputSymbols = ReadSymbols(module, pdb);
                if (module.Assembly.Name.HasPublicKey || !module.Attributes.HasFlag(ModuleAttributes.ILOnly))
                    throw new NotSupportedException($"Weave before signing or ReadyToRun: {path}");
                table = CreateTable(module, out var current);
                foreach (var entry in entries)
                    Inject(module, entry.Method, table, current, entry.Id);

                WriteModule(module, path, pdb);
            }
            return methods.Length;
        }

        private static string MethodId(string signature) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)), 0, 16);

        private static MemoryStream ReadSymbols(ModuleDefinition module, string pdb)
        {
            if (!File.Exists(pdb))
                return null;
            var input = new MemoryStream(File.ReadAllBytes(pdb));
            module.ReadSymbols(new PortablePdbReaderProvider().GetSymbolReader(module, input));
            return input;
        }

        private static void WriteModule(ModuleDefinition module, string path, string pdb)
        {
            using var il = new MemoryStream();
            using var symbols = new MemoryStream();
            module.Write(il, new WriterParameters
            {
                DeterministicMvid = true,
                WriteSymbols = module.HasSymbols,
                SymbolWriterProvider = module.HasSymbols ? new PortablePdbWriterProvider() : null,
                SymbolStream = module.HasSymbols ? symbols : null
            });
            if (symbols.Length != 0)
                File.WriteAllBytes(pdb, symbols.ToArray());
            File.WriteAllBytes(path, il.ToArray());
        }

        // 直接从发版 DLL 读取织入后的方法和槽位，无需加载或执行宿主代码。
        public static int BindPatch(string path, string hostDirectory, string expectedMvid = null)
        {
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(hostDirectory);
            using var patch = ModuleDefinition.ReadModule(path, new ReaderParameters
                { InMemory = true, AssemblyResolver = resolver });
            var pdb = Path.ChangeExtension(path, ".pdb");
            using var symbols = ReadSymbols(patch, pdb);
            var bound = new HashSet<string>();
            bool changed = false;
            AssemblyNameReference hostName = null;
            ModuleDefinition host = null;
            try
            {
                foreach (var method in patch.GetTypes().SelectMany(t => t.Methods))
                {
                    var marker = method.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "EngineNS.Hotfix.TtHotfixAttribute");
                    if (marker == null)
                        continue;
                    if (!method.IsStatic || !method.HasBody || method.HasGenericParameters || method.DeclaringType.HasGenericParameters ||
                        marker.ConstructorArguments[0].Value is not TypeReference owner ||
                        owner.Scope is not AssemblyNameReference scope || scope.Name != Path.GetFileName(scope.Name))
                        throw new InvalidDataException($"Expected a static patch targeting an external host: {method.FullName}");
                    if (host == null)
                    {
                        hostName = scope;
                        host = ModuleDefinition.ReadModule(Path.Combine(hostDirectory, scope.Name + ".dll"));
                        if (!string.IsNullOrEmpty(expectedMvid) && host.Mvid != Guid.Parse(expectedMvid))
                            throw new InvalidDataException($"Hotfix MVID mismatch: {host.Mvid} != {expectedMvid}");
                    }
                    if (scope.FullName != hostName.FullName || scope.FullName != host.Assembly.Name.FullName)
                        throw new InvalidDataException($"Patch targets must belong to one released assembly: {host.Assembly.Name}");

                    var name = (string)marker.ConstructorArguments[1].Value;
                    var type = host.GetType(owner.FullName) ?? throw new InvalidDataException($"Missing host type {owner.FullName}");
                    var matches = type.Methods.Where(m => m.Name == name && m.CustomAttributes.Any(a => a.AttributeType.FullName == Marker)
                        && Matches(m, method)).ToArray();
                    if (matches.Length != 1)
                        throw new InvalidDataException($"Expected one [TtHotfixable] overload for {owner.FullName}::{name}, found {matches.Length}. Check self, return type and parameters of {method.FullName}.");
                    string id = MethodId(Signature(matches[0]));
                    if (host.GetType(Namespace, Table)?.Fields.Any(f => f.Name == "M_" + id) != true)
                        throw new InvalidDataException($"Missing woven hotfix slot for {matches[0].FullName}");
                    if (!bound.Add(id))
                        throw new InvalidDataException($"Duplicate hotfix for {matches[0].FullName}");
                    changed |= SetProperty(marker, patch, "MethodId", id);
                    changed |= SetProperty(marker, patch, "HostMvid", host.Mvid.ToString("D"));
                }
                if (changed)
                    WriteModule(patch, path, pdb);
                return bound.Count;
            }
            finally
            {
                host?.Dispose();
            }
        }

        private static bool SetProperty(CustomAttribute marker, ModuleDefinition patch, string key, string value)
        {
            var old = marker.Properties.SingleOrDefault(p => p.Name == key);
            if (old.Name != null)
            {
                if ((string)old.Argument.Value == value)
                    return false;
                marker.Properties.Remove(old);
            }
            marker.Properties.Add(new CustomAttributeNamedArgument(key, new CustomAttributeArgument(patch.TypeSystem.String, value)));
            return true;
        }

        private static bool Matches(MethodDefinition target, MethodDefinition patch)
        {
            int offset = target.IsStatic ? 0 : 1;
            if (target.ReturnType.FullName != patch.ReturnType.FullName || target.Parameters.Count + offset != patch.Parameters.Count)
                return false;
            if (!target.IsStatic && (patch.Parameters[0].ParameterType.FullName != target.DeclaringType.FullName ||
                patch.Parameters[0].ParameterType.Scope.Name != target.Module.Assembly.Name.Name))
                return false;
            for (int i = 0; i < target.Parameters.Count; ++i)
            {
                var a = target.Parameters[i];
                var b = patch.Parameters[i + offset];
                if (a.ParameterType.FullName != b.ParameterType.FullName || a.IsIn != b.IsIn || a.IsOut != b.IsOut)
                    return false;
            }
            return true;
        }

        private static string Signature(MethodDefinition m)
        {
            var parameters = m.Parameters.Select(p =>
                (p.IsOut ? "out " : p.IsIn ? "in " : "") + p.ParameterType.FullName);
            return $"{(m.IsStatic ? "static" : "instance")} {m.ReturnType.FullName} {m.DeclaringType.FullName}::{m.Name}({string.Join(",", parameters)})";
        }

        private static TypeDefinition CreateTable(ModuleDefinition module, out FieldDefinition current)
        {
            var table = new TypeDefinition(Namespace, Table, TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                module.TypeSystem.Object);
            module.Types.Add(table);
            var generated = new TypeReference("System.Runtime.CompilerServices", "CompilerGeneratedAttribute",
                module, module.TypeSystem.CoreLibrary);
            table.CustomAttributes.Add(new CustomAttribute(new MethodReference(".ctor", module.TypeSystem.Void, generated)
                { HasThis = true }));
            current = new FieldDefinition("Current", FieldAttributes.Assembly | FieldAttributes.Static, table);
            table.Fields.Add(current);

            // 快照内所有委托就绪后，一次 release 写发布整个程序集的补丁。
            var publish = new MethodDefinition("Publish", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            table.Methods.Add(publish);
            publish.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            var il = publish.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, table);
            il.Emit(OpCodes.Volatile);
            il.Emit(OpCodes.Stsfld, current);
            il.Emit(OpCodes.Ret);
            return table;
        }

        private static void Inject(ModuleDefinition module, MethodDefinition method, TypeDefinition table,
            FieldDefinition current, string id)
        {
            var owner = method.DeclaringType;
            if (!method.HasBody || method.IsConstructor || method.HasGenericParameters || owner.HasGenericParameters ||
                method.ReturnType is RequiredModifierType { ElementType: ByReferenceType } ||
                owner.IsInterface || (owner.IsValueType && !method.IsStatic) || method.ReturnType.IsByReference ||
                method.CallingConvention == MethodCallingConvention.VarArg ||
                method.CustomAttributes.Any(a => a.AttributeType.Name is "AsyncStateMachineAttribute"
                    or "IteratorStateMachineAttribute" or "AsyncIteratorStateMachineAttribute"))
                throw new NotSupportedException($"Unsupported [TtHotfixable] method: {method.FullName}");

            var parent = new TypeReference("System", "MulticastDelegate", module, module.TypeSystem.CoreLibrary);
            var callback = new TypeDefinition("", "D_" + id, TypeAttributes.NestedAssembly | TypeAttributes.Sealed, parent);
            table.NestedTypes.Add(callback);
            var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.SpecialName |
                MethodAttributes.RTSpecialName | MethodAttributes.HideBySig, module.TypeSystem.Void)
                { ImplAttributes = MethodImplAttributes.Runtime };
            callback.Methods.Add(ctor);
            ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
            var invoke = new MethodDefinition("Invoke", MethodAttributes.Public | MethodAttributes.Virtual |
                MethodAttributes.NewSlot | MethodAttributes.HideBySig, method.ReturnType)
                { ImplAttributes = MethodImplAttributes.Runtime };
            callback.Methods.Add(invoke);
            if (!method.IsStatic)
                invoke.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, owner));
            foreach (var p in method.Parameters)
                invoke.Parameters.Add(new ParameterDefinition(p.Name,
                    p.Attributes & (ParameterAttributes.In | ParameterAttributes.Out), p.ParameterType));

            var slot = new FieldDefinition("M_" + id, FieldAttributes.Assembly, callback);
            table.Fields.Add(slot);
            var il = method.Body.GetILProcessor();
            var first = method.Body.Instructions[0];
            // 两个 miss 分支都留一个 null 给 pop，然后顺序进入原方法（可能以 try 开头）。
            // 原方法内的回边仍指向原首指令，不能再次分发。
            var miss = il.Create(OpCodes.Pop);
            void Emit(Instruction instruction) => il.InsertBefore(first, instruction);
            Emit(il.Create(OpCodes.Volatile));
            Emit(il.Create(OpCodes.Ldsfld, current));
            Emit(il.Create(OpCodes.Dup));
            Emit(il.Create(OpCodes.Brfalse, miss));
            Emit(il.Create(OpCodes.Ldfld, slot));
            Emit(il.Create(OpCodes.Dup));
            Emit(il.Create(OpCodes.Brfalse, miss));
            if (!method.IsStatic)
                Emit(il.Create(OpCodes.Ldarg_0));
            foreach (var p in method.Parameters)
                Emit(il.Create(OpCodes.Ldarg, p));
            Emit(il.Create(OpCodes.Callvirt, invoke));
            Emit(il.Create(OpCodes.Ret));
            Emit(miss);
        }
    }
}
