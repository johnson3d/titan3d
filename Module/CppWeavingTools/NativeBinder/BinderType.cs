using System;
using System.Collections.Generic;
using System.Linq;

namespace CppWeaving.Cpp2CS;

// One instance belongs to one parsed class. Both writers address the same slots by
// their existing overload-qualified names, never by traversal or dictionary order.
internal sealed partial class BinderType(UClass owner)
{
    internal sealed record Slot(string Native, bool Indirect)
    {
        internal string Managed;
        internal bool SuppressGC;
    }

    internal readonly SortedDictionary<string, Slot> Slots = new(StringComparer.Ordinal);
    internal string Id => owner.FullName.Replace('.', '_');
    internal string Register => $"TitanRegister_{Id}";
    internal const string Runtime = "global::EngineNS.TtNativeBinder";
    internal const string Uco = "[UnmanagedCallersOnly(CallConvs = new[] { typeof(global::System.Runtime.CompilerServices.CallConvCdecl) })]";

    internal void AddNative(string name, string declaration, bool indirect = false)
    {
        if (!Slots.TryAdd(name, new Slot(declaration, indirect)))
            throw new InvalidOperationException($"Duplicate native slot {owner.FullName}.{name}");
    }

    internal void WriteNativeTable(UCodeBase w)
    {
        WriteNativeProxy(w);
        WriteContextAdapters(w);
        w.AddLine($"const void* {Register}()");
        w.PushBrackets();
        w.AddLine("struct Table");
        w.PushBrackets();
        int index = 0;
        foreach (var name in Slots.Keys)
            w.AddLine($"decltype(&{name}) f{index++};");
        w.PopBrackets(true);
        w.AddLine($"static_assert(sizeof(Table) == {Slots.Count} * sizeof(void*), \"Unsupported pointer layout\");");
        w.AddLine("static const Table table = {");
        foreach (var name in Slots.Keys)
            w.AddLine($"    &{name},");
        w.AddLine("};");
        w.AddLine("return &table;");
        w.PopBrackets();
    }

    internal void SetSignature(string name, string signature)
    {
        if (!Slots.TryGetValue(name, out var slot) || slot.Managed != null)
            throw new InvalidOperationException($"Missing or duplicate binding {owner.FullName}.{name}");
        slot.Managed = signature;
    }

    internal void WriteManagedTable(UCodeBase w)
    {
        w.AddLine("[StructLayout(LayoutKind.Sequential)]");
        w.AddLine("internal struct __NativeApi");
        w.PushBrackets();
        foreach (var (name, slot) in Slots)
        {
            // The native writer also exposes RTTI for value types without a C# GetTypeRtti.
            if (slot.Managed == null && owner is UStruct && name.EndsWith("_GetTypeRtti", StringComparison.Ordinal))
                slot.Managed = "delegate* unmanaged[Cdecl]<EngineNS.FRttiStruct*>";
            if (slot.Managed == null)
                throw new InvalidOperationException($"Unpaired native slot {owner.FullName}.{name}");
            if (slot.SuppressGC)
            {
                w.AddLine("#if !DEBUG");
                w.AddLine($"internal {slot.Managed.Replace("[Cdecl]", "[Cdecl, SuppressGCTransition]")} {name};");
                w.AddLine("#else");
            }
            w.AddLine($"internal {slot.Managed} {name};");
            if (slot.SuppressGC) w.AddLine("#endif");
        }
        w.PopBrackets();
        // Delay module resolution until the first native call on this specific type.
        // Do not attach the initializer to the public struct (it may be used for layout alone).
        w.AddLine("private static class __ApiCache");
        w.PushBrackets();
        w.AddLine("internal static readonly __NativeApi* Value;");
        w.AddLine("static __ApiCache()");
        w.PushBrackets();
        w.AddLine($"Value = {Runtime}.Api->{Id};");
        w.AddLine($"if (Value == null) throw new PlatformNotSupportedException(\"{owner.FullName} is not in this native module\");");
        w.PopBrackets();
        w.PopBrackets();
        w.AddLine("private static __NativeApi* __Api => __ApiCache.Value;");
    }

    internal static readonly Arg Self = new("void*", "Self");
    internal record Arg(string Type, string Name, string Custom = null, bool Wrapper = false)
    {
        public bool IsDelegate => Type.StartsWith("FDelegate_", StringComparison.Ordinal);
        public string Raw => IsDelegate ? "nint" : Wrapper ? "void*" : Type switch
        {
            "string" => "byte*",
            "bool" => "byte",
            _ => Type
        };
        public string Legacy => !string.IsNullOrEmpty(Custom)
            ? $"[MarshalAs(UnmanagedType.CustomMarshaler, MarshalTypeRef = typeof({Custom}))] {this}"
            : Type == "string" ? $"[MarshalAs(UnmanagedType.LPUTF8Str)] {this}" : ToString();
        public override string ToString() => $"{Type} {Name}";
    }

    internal static string Pointer(IEnumerable<string> args, string result)
        => $"delegate* unmanaged[Cdecl]<{string.Join(", ", args.Append(result))}>";

    internal void AddManaged(UCodeBase w, UTypeBase member, string result, string name, Arg[] args)
    {
        if (member?.GetMeta("CallingConvention") is string cc && !cc.EndsWith(".Cdecl", StringComparison.Ordinal))
            throw new NotSupportedException($"{name} needs an explicit ABI for {cc}");

        var ret = new Arg(result, "");
        var raw = args.Select(a => a.Raw);
        bool indirect = Slots[name].Indirect;
        SetSignature(name, indirect ? Pointer(raw.Append(result + "*"), "void") : Pointer(raw, ret.Raw));
        var func = member as UFunction;
        // The legacy parser tags every field. Restrict that implicit hint to
        // scalar loads/stores. A pointer setter may release an object and re-enter C#.
        if (member?.HasMeta(UProjectSettings.SV_SuppressGC) == true)
        {
            if (func != null && (func.IsVirtual || args.Any(a => a.IsDelegate || a.Type == "string") || ret.IsDelegate))
                throw new NotSupportedException($"SV_SuppressGC requires a leaf call: {name}");
            Slots[name].SuppressGC = func != null || (member is UField field &&
                field.NumOfElement <= 0 && field.NumOfTypePointer == 0 && !field.IsDelegate &&
                field.GetCsTypeName() is "int" or "uint" or "long" or "ulong" or "short" or "ushort"
                    or "byte" or "sbyte" or "float" or "double" or "bool");
        }
        var callback = func is { IsStatic: true, Parameters.Count: 1 } && func.Name.StartsWith("Set", StringComparison.Ordinal)
            && result == "void" && args.Length == 1 && args[0].IsDelegate;
        if (member?.HasMeta("SV_ManagedContext") == true && !ret.IsDelegate)
            WriteThunk(w, name, CallbackType(member), $"{Runtime}.GetTarget<{args[1].Type}>(__context)", true);
        if (callback)
            WriteGlobalCallback(w, name, args[0].Type, ((UDelegate)func.Parameters[0].PropertyType).FunctionType);
        if (ret.IsDelegate)
            WriteNativeCallback(w, member, name, result);

        w.AddLine($"private static {result} {name}({string.Join(", ", args.AsEnumerable())})");
        w.PushBrackets();
        if (WriteContextCall(w, member, name, args, ret))
        {
            w.PopBrackets();
            return;
        }
        var call = new List<string>();
        var keepAlive = new List<string>();
        foreach (var arg in args)
        {
            var id = arg.Name;
            if (arg.Type == "string")
            {
                string custom = string.IsNullOrEmpty(arg.Custom) ? "" : $", {arg.Custom}.GetInstance(null)";
                w.AddLine($"using var __str{call.Count} = new {Runtime}.Utf8({id}{custom});");
                call.Add($"__str{call.Count}.Pointer");
            }
            else if (arg.IsDelegate)
            {
                if (callback)
                {
                    w.AddLine($"var __api = __Api;");
                    w.AddLine($"lock (__lock_{name})");
                    w.PushBrackets();
                    w.AddLine($"global::System.Threading.Volatile.Write(ref __target_{name}, {id});");
                    w.AddLine($"__api->{name}({id} == null ? 0 : (nint)({CallbackPointer(((UDelegate)func.Parameters[0].PropertyType).FunctionType)})&__invoke_{name});");
                    w.PopBrackets();
                    w.PopBrackets();
                    return;
                }
                // Opaque external callback ABIs have no user-data slot. As with
                // P/Invoke the owner must keep stored delegates alive past return.
                call.Add($"{Runtime}.NativeCallback<{arg.Type}>.ToPointer({id})");
                keepAlive.Add(id);
            }
            else if (arg.Wrapper)
                call.Add($"{id}.NativePointer.ToPointer()");
            else if (arg.Type == "bool")
                call.Add($"{id} ? (byte)1 : (byte)0");
            else call.Add(id);
        }
        if (indirect)
        {
            w.AddLine($"{result} __result = default;");
            call.Add("&__result");
        }
        var expr = $"__Api->{name}({string.Join(", ", call)})";
        w.AddLine(result == "void" || indirect ? $"{expr};" : $"var __result = {expr};");
        foreach (var id in keepAlive) w.AddLine($"GC.KeepAlive({id});");
        if (ret.IsDelegate)
            w.AddLine($"return {Runtime}.NativeCallback<{result}>.FromPointer(__result, static p => new __Native_{name}(p).Invoke);");
        else if (result != "void")
            w.AddLine("return __result;");
        w.PopBrackets();
    }
}
