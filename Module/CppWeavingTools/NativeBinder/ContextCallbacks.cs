using System;
using System.Linq;

namespace CppWeaving.Cpp2CS;

internal sealed partial class BinderType
{
    internal bool UsesManagedHandles => owner.HasMeta(UProjectSettings.SV_CSImplement) ||
        owner.Properties.Any(p => p.HasMeta("SV_ManagedContext")) ||
        owner.Functions.Any(f => f.HasMeta("SV_ManagedContext"));

    static UFunction CallbackType(UTypeBase member)
    {
        var property = member is UFunction f ? f.Parameters.Single() : (UProperty)member;
        return ((UDelegate)property.PropertyType).FunctionType;
    }

    void WriteContextAdapters(UCodeBase w)
    {
        foreach (var member in owner.Properties.Cast<UTypeBase>().Concat(owner.Functions))
        {
            var field = member.GetMeta("SV_ManagedContext");
            if (field == null) continue;
            var f = CallbackType(member);
            string name = "Bind_" + member.Name;
            string type = owner.ToCppName();
            string decl = $"void {name}({type}* self, intptr_t context, decltype({type}::{field})::Function fn)";
            AddNative(name, decl + f.GetParameterDefineCpp());
            SetSignature(name, Pointer(new[] { "void*", "nint", CallbackPointer(f, true) }, "void"));
            w.AddLine($"static {decl}");
            w.PushBrackets();
            w.AddLine($"self->{field}.Set(context, fn, &TitanManaged::ReleaseHandle);");
            w.PopBrackets();
            if (member is UField)
            {
                string read = "Read_" + member.Name;
                string getter = $"intptr_t {read}({type}* self)";
                AddNative(read, getter);
                SetSignature(read, Pointer(new[] { "void*" }, "nint"));
                w.AddLine($"static {getter}");
                w.PushBrackets();
                w.AddLine($"auto current = self->{field}.Acquire();");
                w.AddLine("return current ? TitanManaged::RetainHandle(current->context) : 0;");
                w.PopBrackets();
            }
        }
    }

    bool WriteContextCall(UCodeBase w, UTypeBase member, string name, Arg[] args, Arg ret)
    {
        if (member?.HasMeta("SV_ManagedContext") != true) return false;
        string self = args[0].Name;
        if (ret.IsDelegate)
        {
            w.AddLine($"if ({self} == null) return null;");
            w.AddLine($"var __handle = __Api->Read_{member.Name}({self});");
            w.AddLine("if (__handle != 0)");
            w.AddLine($"    return {Runtime}.TakeTarget<{ret.Type}>(__handle);");
            return false;
        }
        var callback = args[1];
        var kind = member.HasMeta("SV_WeakCallback") ? "Weak" : "Normal";
        w.AddLine($"if ({self} == null) return;");
        w.AddLine("var api = __Api;");
        w.AddLine($"if ({callback.Name} == null) {{ api->Bind_{member.Name}({self}, 0, null); return; }}");
        w.AddLine($"var handle = {Runtime}.CreateHandle({callback.Name}, GCHandleType.{kind});");
        w.AddLine($"api->Bind_{member.Name}({self}, handle, &__invoke_{name});");
        w.AddLine($"GC.KeepAlive({callback.Name});");
        return true;
    }
}
