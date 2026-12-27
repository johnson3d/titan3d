using System;
using System.Linq;

namespace CppWeaving.Cpp2CS;

internal sealed partial class BinderType
{
    static Arg[] CallbackArgs(UFunction f) => f.GetCsParameters(callback: true);
    static string CallbackResult(UFunction f) => new Arg(f.ReturnType.GetCsTypeName(), "").Raw;

    static bool Wrapper(UProperty p) => p.NumOfTypePointer == 1 &&
        p.PropertyType.ClassType == UTypeBase.EClassType.PointerType;
    static string RawArg(UFunction f, Arg arg, int i) => Wrapper(f.Parameters[i]) ? "void*" : arg.Raw;
    static string CallbackPointer(UFunction f, bool context = false)
    {
        var types = CallbackArgs(f).Select((arg, i) => RawArg(f, arg, i));
        return Pointer(context ? types.Prepend("nint") : types, CallbackResult(f));
    }

    static void WriteNativeCallback(UCodeBase w, UTypeBase member, string name, string result)
    {
        var property = member is UFunction method ? method.ReturnType : (UProperty)member;
        var f = ((UDelegate)property.PropertyType).FunctionType;
        var args = CallbackArgs(f);
        var values = args.Select(a => a.Wrapper ? $"{a.Name}.NativePointer.ToPointer()"
            : a.Type == "bool" ? $"{a.Name} ? (byte)1 : (byte)0" : a.Name);
        var ret = f.ReturnType.GetCsTypeName();
        var convert = ret == "bool" ? " != 0" : "";
        w.AddLine($"private sealed class __Native_{name} : {Runtime}.NativeCallback<{result}>");
        w.PushBrackets();
        w.AddLine($"internal __Native_{name}(nint address) : base(address) {{ }}");
        w.AddLine($"internal {ret} Invoke({string.Join(", ", args.AsEnumerable())})");
        w.AddLine($"    => (({CallbackPointer(f)})Address)({string.Join(", ", values)}){convert};");
        w.PopBrackets();
    }

    static void WriteGlobalCallback(UCodeBase w, string name, string type, UFunction f)
    {
        w.AddLine($"private static readonly object __lock_{name} = new object();");
        w.AddLine($"private static {type} __target_{name};");
        WriteThunk(w, name, f, $"global::System.Threading.Volatile.Read(ref __target_{name})", false);
    }

    static void WriteThunk(UCodeBase w, string name, UFunction f, string target, bool context, string method = "")
    {
        var args = CallbackArgs(f);
        var parameters = args.Select((a, i) => $"{RawArg(f, a, i)} {a.Name}");
        if (context) parameters = parameters.Prepend("nint __context");
        var values = args.Select((a, i) => Wrapper(f.Parameters[i]) ? $"new {a.Type}({a.Name})"
            : a.Type == "bool" ? $"{a.Name} != 0" : a.Name);
        string ret = CallbackResult(f);
        string fallback = ret == "void" ? "return;" : "return default;";
        w.AddLine(Uco);
        w.AddLine($"private static {ret} __invoke_{name}({string.Join(", ", parameters)})");
        w.PushBrackets();
        w.AddLine("try");
        w.PushBrackets();
        w.AddLine($"var __callback = {target};");
        w.AddLine($"if (__callback == null) {fallback}");
        string expr = $"__callback{method}({string.Join(", ", values)})";
        if (f.ReturnType.GetCsTypeName() == "bool") expr += " ? (byte)1 : (byte)0";
        w.AddLine((ret == "void" ? "" : "return ") + expr + ";");
        w.PopBrackets();
        w.AddLine($"catch (Exception ex) {{ {Runtime}.Report(ex); {fallback} }}");
        w.PopBrackets();
    }

    UFunction[] Overrides => owner.Functions.Where(f => f.IsVirtual && f.HasMeta(UProjectSettings.SV_CSImplement))
        .OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.FunctionHash).ToArray();

    void WriteNativeProxy(UCodeBase w)
    {
        if (!owner.HasMeta(UProjectSettings.SV_CSImplement)) return;
        var methods = Overrides;
        string type = owner.ToCppName();
        w.AddLine($"struct TitanProxy_{Id} final : {type}");
        w.PushBrackets();
        w.AddLine("intptr_t context = 0;");
        w.AddLine($"~TitanProxy_{Id}() override {{ if (context) TitanManaged::ReleaseHandle(context); }}");
        foreach (var f in methods)
        {
            if (f.Parameters.Any(p => p.IsReference || p.IsDelegate || p.MarshalType != null) ||
                f.ReturnType.IsReference || (f.ReturnType.IsStructType && f.ReturnType.PropertyType is not USystemTypeStruct) || f.ReturnType.IsDelegate)
                throw new NotSupportedException($"Unsupported virtual callback {type}::{f.Name}");
            string result = f.ReturnType.GetCppTypeName();
            string args = f.GetParameterDefineCpp();
            string suffix = args.Length == 0 ? "" : ", " + args;
            w.AddLine($"using Fn_{f.Name}_{f.FunctionHash} = {result} (*)(intptr_t{suffix});");
            w.AddLine($"Fn_{f.Name}_{f.FunctionHash} fn_{f.Name}_{f.FunctionHash};");
            w.AddLine($"{result} {f.Name}({args}) override");
            w.PushBrackets();
            w.AddLine($"return fn_{f.Name}_{f.FunctionHash}(context{(args.Length == 0 ? "" : ", " + f.GetParameterCalleeCpp(false))});");
            w.PopBrackets();
        }
        w.PopBrackets(true);
        var callbacks = methods.Select(f => $", TitanProxy_{Id}::Fn_{f.Name}_{f.FunctionHash} cb_{f.Name}_{f.FunctionHash}");
        string decl = $"{type}* CreateProxy(intptr_t context{string.Concat(callbacks)})";
        AddNative("CreateProxy", decl + " " + string.Join(" ", methods.Select(f => f.GetParameterDefineCpp())));
        w.AddLine($"static {decl}");
        w.PushBrackets();
        w.AddLine($"auto* obj = new TitanProxy_{Id}();");
        w.AddLine("obj->context = context;");
        foreach (var f in methods) w.AddLine($"obj->fn_{f.Name}_{f.FunctionHash} = cb_{f.Name}_{f.FunctionHash};");
        w.AddLine("return obj;");
        w.PopBrackets();
        SetSignature("CreateProxy", Pointer(new[] { "nint" }
            .Concat(methods.Select(f => CallbackPointer(f, true))), "void*"));
    }

    internal void WriteManagedProxy(UCodeBase w)
    {
        var methods = Overrides;
        string type = owner.Name;
        w.AddLine($"public unsafe abstract partial class I_{type} : AuxPtrType<{type}>");
        w.PushBrackets();
        w.AddLine($"protected I_{type}()");
        w.PushBrackets();
        w.AddLine($"var handle = {Runtime}.CreateHandle(this, GCHandleType.WeakTrackResurrection);");
        w.AddLine("try");
        w.PushBrackets();
        w.AddLine($"var table = {Runtime}.Api->{Id};");
        w.AddLine("if (table == null) throw new PlatformNotSupportedException();");
        var callbacks = methods.Select(f => $", &__invoke_{f.Name}_{f.FunctionHash}");
        w.AddLine($"mCoreObject = new {type}(table->CreateProxy(handle{string.Concat(callbacks)}));");
        w.PopBrackets();
        w.AddLine($"catch {{ {Runtime}.FreeHandle(handle); throw; }}");
        w.PopBrackets();
        foreach (var f in methods)
        {
            var result = Wrapper(f.ReturnType) ? f.ReturnType.PropertyType.ToCsName() : f.ReturnType.GetCsTypeName();
            w.AddLine($"{w.GetAccessDefine(f.Access)} abstract {result} {f.Name}({f.GetParameterDefineCs(UFunction.EParameterDefineUsage.Delegate)});");
            WriteThunk(w, $"{f.Name}_{f.FunctionHash}", f, $"{Runtime}.GetTarget<I_{type}>(__context)", true, "." + f.Name);
        }
        w.PopBrackets();
    }
}
