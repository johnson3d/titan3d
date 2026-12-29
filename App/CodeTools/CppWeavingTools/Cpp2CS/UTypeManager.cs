using ClangSharp.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ConstrainedExecution;
using System.Text;
using System.Threading.Tasks;

namespace CppWeaving.Cpp2CS
{
    class UTypeManager : UTypeManagerBase
    {
        public static UTypeManager Instance = new UTypeManager();
        public Dictionary<string, UClass> ClassTypes = new Dictionary<string, UClass>();
        public Dictionary<string, UEnum> EnumTypes = new Dictionary<string, UEnum>();
        public Dictionary<string, UDelegate> DelegateTypes = new Dictionary<string, UDelegate>();
        public List<UClass> SortedClassTypes = new List<UClass>();
        public List<UEnum> SortedEnumTypes = new List<UEnum>();
        public List<UDelegate> SortedDelegateTypes = new List<UDelegate>();
        public void RegClass(TUCreator tu, ClangSharp.CXXRecordDecl decl, string ns, string name)
        {
            var fullname = ns + "." + name;
            if (string.IsNullOrEmpty(ns))
            {
                fullname = name;
            }

            fullname = fullname.Replace("::", ".");
            lock (ClassTypes)
            {
                UClass tmp;
                if (ClassTypes.TryGetValue(fullname, out tmp) == false)
                {
                    if (UTypeManager.HasMeta(decl.Attrs, UProjectSettings.SV_LayoutStruct))
                    {
                        tmp = new UStruct(ns, name);
                        tmp.ClassType = UClass.EClassType.StructType;
                    }
                    else
                    {
                        tmp = new UClass(ns, name);
                        tmp.ClassType = UClass.EClassType.PointerType;
                    }

                    ClangSharp.Interop.CXFile tfile;
                    uint line, col, offset;
                    decl.Location.GetFileLocation(out tfile, out line, out col, out offset);
                    var hpp = HppCollector.Instance.FindHpp(tfile.ToString());

                    tmp.ModuleName = hpp.Module;
                    tmp.CompileUnit = tu;
                    tmp.Decl = decl;
                    ClassTypes.Add(fullname, tmp);
                }
            }
        }
        public void RegEnum(TUCreator tu, ClangSharp.EnumDecl decl, string ns, string name)
        {
            var fullname = ns + "." + name;
            if (string.IsNullOrEmpty(ns))
            {
                fullname = name;
            }

            fullname = fullname.Replace("::", ".");
            lock (EnumTypes)
            {
                UEnum tmp;
                if (EnumTypes.TryGetValue(fullname, out tmp) == false)
                {
                    tmp = new UEnum();
                    ClangSharp.Interop.CXFile tfile;
                    uint line, col, offset;
                    decl.Location.GetFileLocation(out tfile, out line, out col, out offset);
                    var hpp = HppCollector.Instance.FindHpp(tfile.ToString());

                    tmp.ModuleName = hpp.Module;
                    tmp.Namespace = ns;
                    tmp.Name = name;
                    tmp.CompileUnit = tu;
                    tmp.Decl = decl;
                    EnumTypes.Add(fullname, tmp);
                }
            }
        }
        public void RegDelegate(TUCreator tu, ClangSharp.TypedefDecl decl, string ns, string name)
        {
            var t = decl.UnderlyingType.PointeeType as ClangSharp.FunctionProtoType;
            if (t == null)
                return;
            //var fullname = ns + "." + name;
            //if (string.IsNullOrEmpty(ns))
            //{
            //    fullname = name;
            //}
            //fullname = fullname.Replace("::", ".");

            var nakedType = UTypeManager.GetNakedType(t.Handle);
            if (nakedType.kind != ClangSharp.Interop.CXTypeKind.CXType_FunctionProto)
            {
                return;
            }
            var fullname = GetFullName(nakedType);

            lock (DelegateTypes)
            {
                UDelegate tmp;
                if (DelegateTypes.TryGetValue(fullname, out tmp) == false)
                {
                    tmp = new UDelegate();
                    ClangSharp.Interop.CXFile tfile;
                    uint line, col, offset;
                    decl.Location.GetFileLocation(out tfile, out line, out col, out offset);
                    var hpp = HppCollector.Instance.FindHpp(tfile.ToString());

                    tmp.ModuleName = hpp.Module;
                    tmp.Namespace = ns;
                    tmp.Name = name;
                    tmp.CompileUnit = tu;
                    tmp.Decl = t;
                    tmp.MetaInfos.Clear();
                    UTypeManager.BuildMetaData(decl.Attrs, tmp.MetaInfos);

                    if (tmp.Name == UTypeManager.DebugDelegateName)
                    {
                        UTypeManager.DoDebugAction();
                    }
                    DelegateTypes.Add(fullname, tmp);
                }
            }
        }
        public class TUTask : IBuilderTask
        {
            public UProjectSettings Settings;
            public HppCollector.HppUnit CppFile;
            public override void Execute(TaskThread thread)
            {
                var tmp = new TUCreator();
                if (tmp.CreateTU(CppFile, Settings.Includes, Settings.MacroDefines, Settings.Profile))
                {
                    UTypeManager.Instance.CollectTypes(tmp, tmp.mTransUnit.TranslationUnitDecl);
                }
            }
        }
        public void ClangAnalyse(UProjectSettings settings, bool allowParseErrors = false)
        {
            //foreach (var i in settings.ParseSources) 
            //{
            //	var tu = new TUCreator();
            //	if (tu.CreateTU(i, settings.Includes, settings.MacroDefines))
            //		CollectTypes(tu, tu.mTransUnit.TranslationUnitDecl);
            //}

            TaskThreadManager.Instance.InitThreads(60);
            foreach (var i in settings.ParseSources)
            {
                var tmp = new TUTask();
                tmp.Settings = settings;
                tmp.CppFile = i;
                TaskThreadManager.Instance.DispatchTask(tmp);
            }
            TaskThreadManager.Instance.StartThreads();
            TaskThreadManager.Instance.WaitAllThreadFinished();
            // 解析失败不能覆盖上一轮有效输出；显式诊断放行仍由入口报告。
            if (!allowParseErrors && ParseFailures.Snapshot().Count != 0)
                return;

            var rmvDelegates = new List<string>();
            foreach (var i in DelegateTypes)
            {
                if (i.Value.BuildType() == false)
                {
                    rmvDelegates.Add(i.Key);
                }
            }
            foreach (var i in rmvDelegates)
            {
                DelegateTypes.Remove(i);
            }
            SortedDelegateTypes = DelegateTypes.Values.ToList();
            SortedDelegateTypes.Sort((lh, rh) =>
            {
                return string.CompareOrdinal(lh.FullName, rh.FullName);
            });

            foreach (var i in ClassTypes)
            {
                i.Value.BuildClass();
            }
            SortedClassTypes = ClassTypes.Values.ToList();
            SortedClassTypes.Sort((lh, rh) =>
            {
                return string.CompareOrdinal(lh.FullName, rh.FullName);
            });

            foreach (var i in EnumTypes)
            {
                i.Value.BuildType();
            }
            SortedEnumTypes = EnumTypes.Values.ToList();
            SortedEnumTypes.Sort((lh, rh) =>
            {
                return string.CompareOrdinal(lh.FullName, rh.FullName);
            });

            {
                var cppGen = new UStructCodeCpp();
                cppGen.AddLine("#pragma once");

                foreach (var i in SortedClassTypes)
                {
                    if (i as UStruct != null)
                    {
                        cppGen.mClass = i;
                        cppGen.FullName = i.FullName;

                        cppGen.WritePODStruct();
                    }
                }
                var file = UProjectSettings.CppPODStruct;
                var saveFile = file;
                file = file.Replace("\\", "/").ToLower();
                if (!WroteFiles.ContainsKey(file))
                {
                    WroteFiles.Add(file, file);
                }

                if (System.IO.File.Exists(saveFile))
                {
                    var oldCode = System.IO.File.ReadAllText(saveFile);
                    if (oldCode != cppGen.ClassCode)
                        System.IO.File.WriteAllText(saveFile, cppGen.ClassCode);
                }
                else
                {
                    System.IO.File.WriteAllText(saveFile, cppGen.ClassCode);
                }
            }

            foreach (var i in SortedClassTypes)
            {
                i.Binding = settings.FunctionPointers ? new BinderType(i) : null;
                if (i as UStruct != null)
                {
                    var cppGen = new UStructCodeCpp(i);
                    cppGen.Write(this, settings.CppOutputDir);

                    var csGen = new UStructCodeCs(i);
                    csGen.Write(this, settings.CsOutputDir);
                }
                else
                {
                    var cppGen = new UClassCodeCpp(i);
                    cppGen.Write(this, settings.CppOutputDir);

                    var csGen = new UClassCodeCs(i);
                    csGen.Write(this, settings.CsOutputDir);
                }
            }
            foreach (var i in SortedEnumTypes)
            {
                var csGen = new UEnumCodeCs(i);
                csGen.Write(this, settings.CsOutputDir);
            }

            //{
            //	var csGen = new UDelegateCodeCs();
            //	csGen.AddLine("using System;");
            //	foreach (var i in SortedDelegateTypes) {
            //		csGen.mClass = i;
            //		csGen.OnGenCode();
            //	}

            //	var file = $"{settings.CsOutputDir}/DelegateBinder.gen.cs";
            //             var saveFile = file;
            //             file = file.Replace("\\", "/").ToLower();
            //             if (!WroteFiles.ContainsKey(file))
            //             {
            //                 WroteFiles.Add(file, file);
            //             }

            //             if (System.IO.File.Exists(saveFile)) {
            //		var oldCode = System.IO.File.ReadAllText(saveFile);
            //		if (oldCode != csGen.ClassCode)
            //			System.IO.File.WriteAllText(saveFile, csGen.ClassCode);
            //	} else {
            //		System.IO.File.WriteAllText(saveFile, csGen.ClassCode);
            //	}
            //}

            // Fixed NativeCallable services also need a reverse table with the legacy forward backend.
            BinderRegistry.Write(this, settings, SortedClassTypes, SortedEnumTypes);
            MakeSharedProjectCpp(settings.CppOutputDir + "/", "CodeGen.vcxitems");
            MakeSharedProjectCSharp(settings.CsOutputDir + "/", "CodeGenCSharp.projitems");
        }
        public UTypeBase FindType(ClangSharp.Interop.CXType t)
        {
            if (t.kind == ClangSharp.Interop.CXTypeKind.CXType_Typedef && t.ToString() == "size_t")
            {
                return USysClassManager.Instance.FindClass("size_t");
            }

            UTypeBase result = UTypeManager.Instance.FindClass(t);
            if (result != null)
                return result;
            result = UTypeManager.Instance.FindEnum(t);
            if (result != null)
                return result;
            result = UTypeManager.Instance.FindDelegate(t);
            if (result != null)
                return result;
            return null;
        }
        public UClass FindClass(ClangSharp.Interop.CXType t)
        {
            var nakedType = GetNakedType(t);
            var fullname = GetFullName(nakedType);
            var kls = USysClassManager.Instance.FindClass(fullname);
            if (kls != null)
                return kls;

            if (ClassTypes.TryGetValue(fullname, out kls))
                return kls;
            return null;
        }
        public UEnum FindEnum(ClangSharp.Interop.CXType t)
        {
            var nakedType = UTypeManager.GetNakedType(t);
            if (nakedType.kind != ClangSharp.Interop.CXTypeKind.CXType_Enum)
            {
                return null;
            }
            var fullname = GetFullName(nakedType);

            UEnum kls;
            if (EnumTypes.TryGetValue(fullname, out kls))
                return kls;
            return null;
        }
        public UDelegate FindDelegate(ClangSharp.Interop.CXType t)
        {
            var nakedType = UTypeManager.GetNakedType(t);
            if (nakedType.kind != ClangSharp.Interop.CXTypeKind.CXType_FunctionProto)
            {
                return null;
            }
            var fullname = GetFullName(nakedType);

            UDelegate kls;
            if (DelegateTypes.TryGetValue(fullname, out kls))
                return kls;
            return null;
        }
        public static string DebugFieldName = null;//"AttachmentMRTs";
        public static string DebugDelegateName = null;
        public static string DebugFunctionName = "Next";
        public static void DoDebugAction()
        {
            int xx = 0;
        }
        public static string GetFullName(ClangSharp.Interop.CXType decl)
        {
            var fullname = /*GetNamespace(decl.Typ) + "." + */decl.ToString();
            fullname = fullname.Replace("::", ".");
            return fullname;
        }
        public static ClangSharp.Interop.CXType GetNakedType(ClangSharp.Interop.CXType type)
        {
            //var cur = type.Desugar;
            //去除指针
            var cur = type;
            while(true)
            {
                if (USysClassManager.Instance.FindClass(cur.ToString()) != null)
                {
                    return cur;
                }
                if (cur.kind == CXTypeKind.CXType_Pointer || cur.kind == ClangSharp.Interop.CXTypeKind.CXType_LValueReference)
                {
                    //去除指针
                    cur = cur.PointeeType;
                }
                else if (cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Typedef || 
                    cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Elaborated ||
                    cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Unexposed)
                {
                    //去除typdef using
                    cur = cur.Desugar;
                }
                else if (cur.kind == CXTypeKind.CXType_FunctionProto)
                {
                    cur = cur.Desugar;
                    break;
                }
                else if (cur.NumElements > 0)
                {
                    //数组处理
                    cur = cur.ElementType;
                }
                else if (cur.ToString().StartsWith("const "))
                {
                    cur = cur.Desugar;
                }
                else
                {
                    break;
                }
            }
            
            if (cur.ToString().Contains("(*)"))
                return cur.PointeeType;

            return cur;
        }
        public static ClangSharp.Interop.CXType GetPointeeType(ClangSharp.Interop.CXType cur)
        {
            while (cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Pointer || cur.kind == ClangSharp.Interop.CXTypeKind.CXType_LValueReference)
            {
                if (USysClassManager.Instance.FindClass(cur.ToString()) != null)
                {
                    return cur;
                }
                cur = cur.PointeeType;
            }
            return cur;
        }
        public static ClangSharp.Interop.CXType GetDesugarType(ClangSharp.Interop.CXType type)
        {
            //var cur = type.Desugar;
            var cur = type;
            while (cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Typedef 
                || cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Elaborated)
            {
                if (USysClassManager.Instance.FindClass(cur.ToString()) != null)
                {
                    return cur;
                }
                else if(cur.kind == CXTypeKind.CXType_FunctionProto)
                {
                    return cur;
                }
                cur = cur.Desugar;
            }
            return cur;
        }
        public static int GetPointerNumOfType(ClangSharp.Interop.CXType type, out bool IsReference)
        {
            IsReference = false;

            type = GetDesugarType(type);
            if (type.NumElements >= 0)
            {
                type = type.ElementType;
            }
            //if (type.kind == ClangSharp.Interop.CXTypeKind.CXType_ConstantArray)
            //{
            //    return 1;
            //}
            int result = 0;
            var cur = type;
            while (cur.kind == ClangSharp.Interop.CXTypeKind.CXType_Pointer || cur.kind == ClangSharp.Interop.CXTypeKind.CXType_LValueReference)
            {
                if (cur.kind == ClangSharp.Interop.CXTypeKind.CXType_LValueReference)
                    IsReference = true;
                result++;
                cur = cur.PointeeType;
            }
            return result;
        }
        public void CollectTypes(TUCreator tu, ClangSharp.IDeclContext decl)
        {
            var nsDecls = decl.Decls.OfType<ClangSharp.NamespaceDecl>();
            var classDecls = decl.Decls.OfType<ClangSharp.CXXRecordDecl>();
            var enumsDecls = decl.Decls.OfType<ClangSharp.EnumDecl>();
            var typeDefs = decl.Decls.OfType<ClangSharp.TypedefDecl>();

            foreach (var j in classDecls)
            {
                CollectTypes(tu, j);
                if (GetExportDesc(j.Attrs) == null)
                {
                    continue;
                }

                var ns = GetNamespace(j.TypeForDecl);
                var name = j.Name;

                RegClass(tu, j, ns, name);
            }
            foreach (var j in enumsDecls)
            {
                if (GetExportDesc(j.Attrs) == null)
                {
                    continue;
                }
                var ns = GetNamespace(j.TypeForDecl);
                var name = j.Name;
                RegEnum(tu, j, ns, name);
            }
            foreach (var j in typeDefs)
            {
                if (GetExportDesc(j.Attrs) == null)
                {
                    continue;
                }
                var t = j.UnderlyingType.PointeeType as ClangSharp.FunctionProtoType;
                if (t != null)
                {
                    var ns = GetNamespace(j.TypeForDecl);
                    var name = j.Name;
                    RegDelegate(tu, j, ns, name);
                }
            }
            foreach (var j in nsDecls)
            {
                CollectTypes(tu, j);
            }
        }
        private string GetExportDesc(IReadOnlyList<ClangSharp.Attr> attrs)
        {
            foreach (var i in attrs)
            {
                if (i.Kind == ClangSharp.Interop.CX_AttrKind.CX_AttrKind_Annotate)
                {
                    return i.Spelling;
                }
            }
            return null;
        }
        public static string GetNamespace(ClangSharp.Type decl)
        {
            var sysType = decl as ClangSharp.BuiltinType;
            if (sysType != null)
                return "";

            ClangSharp.IDeclContext parent;
            var cxxTypeDef = decl as ClangSharp.TypedefType;
            if (cxxTypeDef != null)
            {
                parent = cxxTypeDef.Decl.DeclContext;
            }
            else
            {
                var cxxEnumDef = decl as ClangSharp.EnumType;
                if (cxxEnumDef != null)
                {
                    parent = cxxEnumDef.Decl.DeclContext;
                }
                else
                {
                    var cxxType = decl.AsCXXRecordDecl;
                    parent = cxxType.DeclContext;
                }
            }


            string ns = "";
            while (parent.IsNamespace || parent is ClangSharp.CXXRecordDecl)
            {
                var nsDecl = parent as ClangSharp.NamespaceDecl;
                var klsDecl = parent as ClangSharp.CXXRecordDecl;
                string parentName = "";
                if (klsDecl != null)
                {
                    parentName = klsDecl.Name;
                }
                else if (nsDecl != null)
                {
                    parentName = nsDecl.Name;
                }
                if (ns == "")
                    ns += parentName;
                else
                    ns = parentName + "." + ns;

                if (klsDecl != null)
                {
                    parent = klsDecl.DeclContext;
                }
                else if (nsDecl != null)
                {
                    parent = nsDecl.DeclContext;
                }
                else
                {
                    break;
                }
            }
            return ns;
        }
        // annotate 的 spelling 就是 #__VA_ARGS__ 的原文, 形如 "key1=value1, key2, key3=value3".
        // value 不允许随便 Split: SV_Attribute 的值是任意 C# 代码, 里面会有 , = ( ) [ ] { }
        // 和字符串, 所以只在最外层(且不在字符串字面量里)按 , 切 meta, 按第一个 = 切键值.
        // 同一个 key 写多次时逐行累积(用 \n 连接), SV_Attribute 靠这个支持多条 attribute.
        static bool IsMetaOpenChar(char c)
        {
            return c == '(' || c == '[' || c == '{';
        }
        static bool IsMetaCloseChar(char c)
        {
            return c == ')' || c == ']' || c == '}';
        }
        // 遍历 spelling, 对每个不在字符串/嵌套括号内的字符回调, 返回 false 可提前结束.
        static void IterateMetaDepth(string text, Func<int, char, bool> onTopLevel)
        {
            int depth = 0;
            bool inString = false;
            bool escaped = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (escaped)
                        escaped = false;
                    else if (c == '\\')
                        escaped = true;
                    else if (c == '"')
                        inString = false;
                    continue;
                }
                if (c == '"')
                {
                    inString = true;
                    continue;
                }
                if (IsMetaOpenChar(c))
                {
                    depth++;
                    continue;
                }
                if (IsMetaCloseChar(c))
                {
                    if (depth > 0)
                        depth--;
                    continue;
                }
                if (depth != 0)
                    continue;
                if (onTopLevel(i, c) == false)
                    return;
            }
        }
        public static void BuildMetaData(IReadOnlyList<ClangSharp.Attr> attrs, Dictionary<string, string> metas)
        {
            metas.Clear();
            foreach (var i in attrs)
            {
                if (i.Kind == ClangSharp.Interop.CX_AttrKind.CX_AttrKind_Annotate)
                {
                    var spelling = i.Spelling;
                    var segs = new List<string>();
                    int start = 0;
                    IterateMetaDepth(spelling, (pos, c) =>
                    {
                        if (c != ',')
                            return true;
                        segs.Add(spelling.Substring(start, pos - start));
                        start = pos + 1;
                        return true;
                    });
                    segs.Add(spelling.Substring(start));

                    foreach (var j in segs)
                    {
                        var seg = j.TrimStart(' ').TrimEnd(' ');
                        if (seg.Length == 0)
                            continue;
                        int eqPos = -1;
                        IterateMetaDepth(seg, (pos, c) =>
                        {
                            if (c != '=')
                                return true;
                            eqPos = pos;
                            return false;
                        });
                        var key = (eqPos < 0 ? seg : seg.Substring(0, eqPos)).Trim();
                        var val = eqPos < 0 ? null : seg.Substring(eqPos + 1).Trim();
                        if (key.Length == 0)
                            continue;
                        string old;
                        if (metas.TryGetValue(key, out old))
                            metas[key] = old + "\n" + (val ?? "");
                        else
                            metas.Add(key, val);
                    }
                    break;
                }
            }
        }
        public static bool HasMeta(IReadOnlyList<ClangSharp.Attr> attrs, string name)
        {
            Dictionary<string, string> metas = new Dictionary<string, string>();
            BuildMetaData(attrs, metas);
            return metas.ContainsKey(name);
        }
        public static string GetMeta(IReadOnlyList<ClangSharp.Attr> attrs, string name)
        {
            Dictionary<string, string> metas = new Dictionary<string, string>();
            BuildMetaData(attrs, metas);
            string result;
            if (metas.TryGetValue(name, out result))
                return result;
            return null;
        }
        // 按最外层逗号切分, 忽略字符串字面量和嵌套括号里的逗号.
        static List<string> SplitTopLevel(string text, char separator)
        {
            var result = new List<string>();
            int start = 0;
            IterateMetaDepth(text, (pos, c) =>
            {
                if (c != separator)
                    return true;
                result.Add(text.Substring(start, pos - start));
                start = pos + 1;
                return true;
            });
            result.Add(text.Substring(start));
            return result;
        }
        // SV_Attribute 支持数组形式: [A(...), B(...)], 只写一条时方括号可省.
        static List<string> SplitAttributeTexts(string attrText)
        {
            var result = new List<string>();
            var text = attrText.Trim();
            if (text.Length >= 2 && text[0] == '[' && text[text.Length - 1] == ']')
            {
                text = text.Substring(1, text.Length - 2);
                foreach (var i in SplitTopLevel(text, ','))
                {
                    var attr = i.Trim();
                    if (attr.Length > 0)
                        result.Add(attr);
                }
            }
            else
            {
                result.Add(text);
            }
            return result;
        }
        // SV_Attribute 的 meta 值是一组 C# attribute 正文(不带方括号), 这里拆开后逐条输出成 [值].
        public static void WriteUserAttributes(UCodeBase codeGen, UTypeBase type)
        {
            var attrs = type?.GetMeta(UProjectSettings.SV_Attribute);
            if (string.IsNullOrEmpty(attrs))
                return;
            // 同一个 meta 写多行时按行依次处理.
            foreach (var line in attrs.Split('\n'))
            {
                var text = line.Trim();
                if (text.Length == 0)
                    continue;
                foreach (var attr in SplitAttributeTexts(text))
                {
                    codeGen.AddLine($"[{attr}]");
                }
            }
        }
        public static void WritePInvokeAttribute(UCodeBase codeGen, UTypeBase attrs)
        {
            var CharSet = attrs?.GetMeta("CharSet");
            if (CharSet == null)
                CharSet = "CharSet.Ansi";
            var CallingConvention = attrs?.GetMeta("CallingConvention");
            if (CallingConvention == null)
                CallingConvention = "CallingConvention.Cdecl";
            codeGen.AddLine($"[System.Runtime.InteropServices.DllImport(ModuleNC, CallingConvention = {CallingConvention}, CharSet = {CharSet})]");

            var supressGC = attrs?.GetMeta("SV_SuppressGC");
            if (supressGC != null)
                codeGen.AddLine($"[SuppressGC]");
        }
    }
}
