using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CppWeaving.Cpp2CS;

// Read declarations with Roslyn before either side compiles. A narrow, explicit
// cross-platform ABI keeps NativeCallable independent of managed object layouts.
internal sealed class ManagedExports
{
    internal record Method(string Target, string Name, string Result, string[] Parameters);
    internal List<Method> Functions { get; } = new();

    // Keep engine headers out of TitanManaged.h. Record pointers cross the ABI as
    // opaque addresses and regain their declared type in the generated C# thunk.
    static bool RecordPointer(string type) => type.EndsWith('*') &&
        SyntaxFactory.ParseTypeName(type) is PointerTypeSyntax { ElementType: NameSyntax } &&
        type is not ("nint*" or "nuint*");

    static string Cpp(string type) => type switch
    {
        "void" => "void", "bool" or "byte" => "uint8_t", "sbyte" => "int8_t",
        "int" => "int32_t", "uint" => "uint32_t", "short" => "int16_t", "ushort" => "uint16_t",
        "long" => "int64_t", "ulong" => "uint64_t", "nint" => "intptr_t", "nuint" => "uintptr_t",
        "double" or "float" => type,
        "Vector2" or "EngineNS.Vector2" => "Float2",
        _ when RecordPointer(type) => "void*",
        _ when type.EndsWith('*') && type != "bool*" => Cpp(type[..^1]) + "*",
        _ => throw new NotSupportedException($"Unsupported NativeCallable ABI type: {type}")
    };
    static string Raw(string type) => type == "bool" ? "byte" : RecordPointer(type) ? "void*" : type;

    internal static ManagedExports Read(string root)
    {
        var result = new ManagedExports();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return result;
        foreach (var file in Directory.EnumerateFiles(root, "*.native.cs", SearchOption.AllDirectories))
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file);
            var error = tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            if (error != null) throw new InvalidDataException(error.ToString());
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                var attr = method.AttributeLists.SelectMany(a => a.Attributes)
                    .SingleOrDefault(a => a.Name.ToString().Split('.').Last() is "NativeCallable" or "NativeCallableAttribute");
                if (attr == null) continue;
                var name = method.Identifier.Text;
                if (attr.ArgumentList?.Arguments.Count > 0)
                {
                    if (attr.ArgumentList.Arguments.Single().Expression is not LiteralExpressionSyntax literal)
                        throw new InvalidDataException($"{file}: NativeCallable alias must be a string literal");
                    name = literal.Token.ValueText;
                }
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_]*$") ||
                    method.Parent is not TypeDeclarationSyntax host || host.TypeParameterList != null ||
                    host.Ancestors().OfType<TypeDeclarationSyntax>().Any() ||
                    method.TypeParameterList != null || !method.Modifiers.Any(SyntaxKind.StaticKeyword) ||
                    !method.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword) || m.IsKind(SyntaxKind.InternalKeyword)) ||
                    method.ParameterList.Parameters.Any(p => p.Modifiers.Count != 0))
                    throw new InvalidDataException($"{file}: {name} needs a public/internal static non-generic method in a top-level type");
                var path = method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse()
                    .Select(n => n.Name.ToString()).Append(host.Identifier.Text).Append(method.Identifier.Text);
                var item = new Method(string.Join(".", path), name, method.ReturnType.ToString(),
                    method.ParameterList.Parameters.Select(p => p.Type.ToString()).ToArray());
                foreach (var type in item.Parameters.Append(item.Result)) _ = Cpp(type);
                if (result.Functions.Any(f => f.Name == item.Name))
                    throw new InvalidDataException($"Duplicate NativeCallable '{name}'. Provide distinct aliases.");
                result.Functions.Add(item);
            }
        }
        result.Functions.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    internal void WriteCs(StringBuilder cs)
    {
        cs.AppendLine();
        cs.AppendLine("""
                    [StructLayout(LayoutKind.Sequential)]
                    internal struct ManagedApi
                    {
            """);
        foreach (var f in Functions)
            cs.AppendLine($"            internal {BinderType.Pointer(f.Parameters.Select(Raw), Raw(f.Result))} Call_{f.Name};");
        cs.AppendLine("""
                    }

                    private static ManagedApi CreateManagedApi() => new ManagedApi
                    {
            """);
        foreach (var f in Functions)
            cs.AppendLine($"            Call_{f.Name} = &Invoke_{f.Name},");
        cs.AppendLine("        };");
        foreach (var f in Functions)
        {
            var args = f.Parameters.Select((t, i) => $"{Raw(t)} a{i}");
            var values = f.Parameters.Select((t, i) => t == "bool" ? $"a{i} != 0" :
                RecordPointer(t) ? $"({t})a{i}" : $"a{i}");
            string call = $"global::{f.Target}({string.Join(", ", values)})";
            string statement = f.Result switch
            {
                "void" => $"{call};", "bool" => $"return {call} ? (byte)1 : (byte)0;", _ => $"return {call};"
            };
            cs.AppendLine();
            cs.AppendLine($$"""
                        {{BinderType.Uco}}
                        private static {{Raw(f.Result)}} Invoke_{{f.Name}}({{string.Join(", ", args)}})
                        {
                            try
                            {
                                {{statement}}
                            }
                            catch (Exception e)
                            {
                                Report(e);
                """);
            if (f.Result != "void")
                cs.AppendLine("                return default;");
            cs.AppendLine("""
                            }
                        }
                """);
        }
    }

    internal string Header()
    {
        var h = new StringBuilder("""
            #pragma once
            #include <stdint.h>
            #include <atomic>
            #include <cstdlib>
            namespace TitanManaged {
            struct Float2 { float x, y; };
            struct Api {
            """);
        h.AppendLine();
        foreach (var f in Functions)
            h.AppendLine($"    {Cpp(f.Result)} (*Call_{f.Name})({string.Join(", ", f.Parameters.Select(Cpp))});");
        h.AppendLine("""
            };
            inline std::atomic<const Api*> current{nullptr};
            inline bool Install(const Api& supplied) {
            """);
        foreach (var f in Functions) h.AppendLine($"    if (!supplied.Call_{f.Name}) return false;");
        h.AppendLine("    static const Api saved = supplied;");
        foreach (var f in Functions) h.AppendLine($"    if (saved.Call_{f.Name} != supplied.Call_{f.Name}) return false;");
        h.AppendLine("""
                current.store(&saved, std::memory_order_release);
                return true;
            }
            inline const Api* TryGet() { return current.load(std::memory_order_acquire); }
            """);
        foreach (var f in Functions)
        {
            string args = string.Join(", ", f.Parameters.Select((t, i) => $"{Cpp(t)} a{i}"));
            string values = string.Join(", ", f.Parameters.Select((_, i) => $"a{i}"));
            h.AppendLine($"inline {Cpp(f.Result)} {f.Name}({args}) {{");
            h.AppendLine("    auto api = TryGet(); if (!api) std::abort();");
            h.AppendLine($"    return api->Call_{f.Name}({values});");
            h.AppendLine("}");
        }
        h.AppendLine("}");
        return h.ToString();
    }
}
