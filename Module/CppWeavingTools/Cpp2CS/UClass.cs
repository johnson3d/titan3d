using ClangSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

namespace CppWeaving.Cpp2CS
{
    class UClass : UTypeBase
    {
        public UClass(string ns, string name)
        {
            Namespace = ns;
            Name = name;
        }
        public TUCreator CompileUnit;
        public ClangSharp.CXXRecordDecl Decl;

        //public int Size;
        public List<UClass> BaseTypes = new List<UClass>();
        public List<UFunction> Constructors = new List<UFunction>();
        public List<UFunction> Functions = new List<UFunction>();
        public List<UProperty> Properties = new List<UProperty>();

        public List<string> Friends = new List<string>();

        public string VisitorNS;
        public string VisitorClassName;
        public string VisitorName;
        public string VisitorPInvoke;
        public BinderType Binding;
        public bool IsExpProtected;
        public void GetNamespaceAndName(string fullname, out string ns, out string name)
        {
            if (fullname.StartsWith("class "))
                fullname = fullname.Substring("class ".Length);
            else if (fullname.StartsWith("struct "))
                fullname = fullname.Substring("struct ".Length);

            var pos = fullname.LastIndexOf("::");
            if (pos >= 0)
            {
                name = fullname.Substring(pos + 2);
                ns = fullname.Substring(0, pos);
            }
            else
            {
                ns = "";
                name = fullname;
            }
        }
        public void BuildClass()
        {
            MetaInfos.Clear();
            UTypeManager.BuildMetaData(Decl.Attrs, MetaInfos);

            Friends.Clear();
            foreach (ClangSharp.FriendDecl i in Decl.Friends)
            {
                foreach (var j in i.CursorChildren)
                {
                    Friends.Add(j.Spelling);
                }
            }

            IsExpProtected = false;
            foreach (var i in Friends)
            {
                GetNamespaceAndName(i, out VisitorNS, out VisitorClassName);
                if (VisitorClassName.EndsWith("_Visitor"))
                {
                    IsExpProtected = true;
                    break;
                }
            }
            if (IsExpProtected == false)
            {
                VisitorClassName = Name + "_Visitor";
            }
            if (string.IsNullOrEmpty(VisitorNS) == false)
            {
                VisitorName = VisitorNS + "::" + VisitorClassName;
            }
            else
            {
                VisitorName = VisitorClassName;
            }

            VisitorPInvoke = VisitorName.Replace("::", "_");

            foreach (var i in Decl.Bases)
            {
                var parent = i.Referenced as ClangSharp.CXXRecordDecl;
                if (parent == null)
                    continue;
                var basekls = UTypeManager.Instance.FindClass(parent.TypeForDecl.Handle);
                if (basekls != null)
                    BaseTypes.Add(basekls);
            }

            var fields = Decl.Fields;
            foreach (var i in fields)
            {
                if (i.Name == UTypeManager.DebugFieldName)
                {
                    UTypeManager.DoDebugAction();
                }
                UDelegate func;
                if (IsIgnoreField(i, out func))
                    continue;

                if (func != null)
                {
                    if (func.FunctionType.CheckTypes() == false)
                    {
                        var type = func.Decl.AsString;
                        continue;
                    }
                }

                var tmp = new UField();
                tmp.BuildMetaInfo(i.Attrs);
                tmp.MetaInfos["SV_SuppressGC"] = "SV_SuppressGC";
                if (func != null)
                {
                    tmp.Name = i.Name;
                    func.Name = i.Name;
                    func.FunctionType.Name = i.Name;
                    tmp.PropertyType = func;
                    tmp.IsDelegate = true;
                    var funcDef = i.Type.PointeeType as ClangSharp.FunctionProtoType;
                    tmp.CxxName = funcDef.AsString;
                    var pos = tmp.CxxName.IndexOf('(');
                    tmp.CxxName = tmp.CxxName.Insert(pos, $"(*{i.Name})");
                    tmp.Size = (int)i.Type.Handle.SizeOf;
                }
                else
                {
                    var type = i.Type;
                    tmp.NumOfTypePointer = UTypeManager.GetPointerNumOfType(type.Handle, out tmp.IsReference);
                    tmp.Size = (int)type.Handle.SizeOf;
                    tmp.CxxName = type.AsString;
                    if(i.Type.Desugar is ClangSharp.TemplateSpecializationType)
                    {
                        var templateType = i.Type.Desugar as ClangSharp.TemplateSpecializationType;
                        switch(templateType.TemplateName.AsTemplateDecl.Name)
                        {
                            case "AutoRef":
                                type = templateType.Args[0].AsType;
                                tmp.NumOfTypePointer = 1;
                                tmp.CxxName = type.AsString + " *";
                                break;
                        }
                    }
                    tmp.Name = i.Name;
                    tmp.IsTypeDef = type.Desugar.Kind == ClangSharp.Interop.CXTypeKind.CXType_Typedef;
                    tmp.PropertyType = UTypeManager.Instance.FindType(type.Handle);
                    tmp.NumOfElement = (int)type.Handle.NumElements;
                }

                switch (i.Access)
                {
                    case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPublic:
                        tmp.Access = EAccess.Public;
                        break;
                    case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXProtected:
                        tmp.Access = EAccess.Protected;
                        break;
                    case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPrivate:
                        tmp.Access = EAccess.Private;
                        break;
                }
                tmp.Offset = (int)Decl.TypeForDecl.Handle.GetOffsetOf(i.Name);
                Properties.Add(tmp);
            }

            var methods = Decl.Methods;
            foreach (var i in methods)
            {
                if (i.Name == UTypeManager.DebugFunctionName)
                {
                    UTypeManager.DoDebugAction();
                }
                if (IsIgnoreFunction(i, Decl))
                    continue;

                if (CheckTypes(i) == false)
                    continue;

                var tmp = new UFunction();
                tmp.BuildMetaInfo(i.Attrs);
                switch (i.Access)
                {
                    case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPublic:
                        tmp.Access = EAccess.Public;
                        break;
                    case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXProtected:
                        tmp.Access = EAccess.Protected;
                        break;
                    case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPrivate:
                        tmp.Access = EAccess.Private;
                        break;
                }
                tmp.Name = i.Name;
                tmp.IsStatic = i.IsStatic;
                tmp.IsVirtual = i.IsVirtual;
                foreach (var j in i.Parameters)
                {
                    var arg = new UProperty();
                    arg.BuildMetaInfo(j.Attrs);
                    arg.Name = j.Name;
                    arg.PropertyType = UTypeManager.Instance.FindType(j.Type.Handle);
                    arg.IsConst = j.Type.Handle.Spelling.ToString().StartsWith("const ");
                    arg.IsDelegate = arg.PropertyType is UDelegate;
                    arg.NumOfTypePointer = UTypeManager.GetPointerNumOfType(j.Type.Handle, out arg.IsReference);
                    arg.MarshalType = UTypeManager.GetMeta(j.Attrs, UProjectSettings.SV_Marshal);
                    arg.MarshalTypeCS = UTypeManager.GetMeta(j.Attrs, UProjectSettings.SV_MarshalCS);
                    arg.NumOfElement = (int)j.Type.Handle.ArraySize;
                    arg.IsTypeDef = j.Type.Desugar.Kind == ClangSharp.Interop.CXTypeKind.CXType_Typedef;

                    if (arg.IsDelegate)
                    {
                        var funcDef = j.Type.PointeeType as ClangSharp.FunctionProtoType;
                        arg.CxxName = funcDef.AsString;
                        var pos = arg.CxxName.IndexOf('(');
                        arg.CxxName = arg.CxxName.Insert(pos, $"(*{arg.Name})");
                    }
                    else
                    {
                        arg.CxxName = j.Type.AsString;
                    }
                    tmp.Parameters.Add(arg);
                }

                if (i.Name == Decl.Name)
                {
                    tmp.ReturnType = null;

                    tmp.UpdateFunctionHash(i);

                    if (Decl.IsAbstract == false)
                        Constructors.Add(tmp);
                }
                else
                {
                    var ret = new UProperty();
                    ret.PropertyType = UTypeManager.Instance.FindType(i.ReturnType.Handle);
                    ret.NumOfTypePointer = UTypeManager.GetPointerNumOfType(i.ReturnType.Handle, out ret.IsReference);
                    ret.IsDelegate = ret.PropertyType is UDelegate;
                    //ret.Name = "Function_Ret";

                    if (ret.IsDelegate)
                    {
                        var funcDef = i.ReturnType.PointeeType as ClangSharp.FunctionProtoType;
                        ret.CxxName = funcDef.AsString;
                        var pos = ret.CxxName.IndexOf('(');
                        ret.CxxName = ret.CxxName.Insert(pos, $"(*Function_Ret)");
                    }
                    else
                    {
                        ret.CxxName = i.ReturnType.AsString;
                        ret.CxxName = UTypeManager.GetFullName(i.ReturnType.Handle);
                    }
                    tmp.ReturnType = ret;
                    tmp.UpdateFunctionHash(i);

                    if (tmp.CheckTypes() == false)
                        continue;
                    Functions.Add(tmp);
                }
            }

            if (this.HasMeta(UProjectSettings.SV_BaseFunction))
            {
                foreach (var bs in Decl.Bases)
                {
                    var bsd = bs.Referenced as ClangSharp.CXXRecordDecl;
                    if (bsd == null)
                        continue;
                    foreach (var i in bsd.Methods)
                    {
                        if (IsIgnoreFunction(i, bsd))
                            continue;

                        if (CheckTypes(i) == false)
                            continue;

                        var tmp = new UFunction();
                        tmp.BuildMetaInfo(i.Attrs);
                        switch (i.Access)
                        {
                            case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPublic:
                                tmp.Access = EAccess.Public;
                                break;
                            case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXProtected:
                                tmp.Access = EAccess.Protected;
                                break;
                            case ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPrivate:
                                tmp.Access = EAccess.Private;
                                break;
                        }
                        tmp.Name = i.Name;
                        tmp.IsStatic = i.IsStatic;
                        foreach (var j in i.Parameters)
                        {
                            var arg = new UProperty();
                            arg.BuildMetaInfo(j.Attrs);
                            arg.Name = j.Name;
                            arg.PropertyType = UTypeManager.Instance.FindType(j.Type.Handle);
                            arg.IsConst = j.Type.Handle.Spelling.ToString().StartsWith("const ");
                            arg.IsDelegate = arg.PropertyType is UDelegate;
                            arg.NumOfTypePointer = UTypeManager.GetPointerNumOfType(j.Type.Handle, out arg.IsReference);
                            arg.MarshalType = UTypeManager.GetMeta(j.Attrs, UProjectSettings.SV_Marshal);
                            arg.MarshalTypeCS = UTypeManager.GetMeta(j.Attrs, UProjectSettings.SV_MarshalCS);
                            arg.NumOfElement = (int)j.Type.Handle.ArraySize;
                            arg.IsTypeDef = j.Type.Desugar.Kind == ClangSharp.Interop.CXTypeKind.CXType_Typedef;

                            if (arg.IsDelegate)
                            {
                                var funcDef = j.Type.PointeeType as ClangSharp.FunctionProtoType;
                                arg.CxxName = funcDef.AsString;
                                var pos = arg.CxxName.IndexOf('(');
                                arg.CxxName = arg.CxxName.Insert(pos, $"(*{arg.Name})");
                            }
                            else
                            {
                                arg.CxxName = j.Type.AsString;
                            }
                            tmp.Parameters.Add(arg);
                        }

                        if (i.Name == bsd.Name)
                        {
                            
                        }
                        else
                        {
                            var ret = new UProperty();
                            ret.PropertyType = UTypeManager.Instance.FindType(i.ReturnType.Handle);
                            ret.NumOfTypePointer = UTypeManager.GetPointerNumOfType(i.ReturnType.Handle, out ret.IsReference);
                            ret.IsDelegate = ret.PropertyType is UDelegate;
                            //ret.Name = "Function_Ret";

                            if (ret.IsDelegate)
                            {
                                var funcDef = i.ReturnType.PointeeType as ClangSharp.FunctionProtoType;
                                ret.CxxName = funcDef.AsString;
                                var pos = ret.CxxName.IndexOf('(');
                                ret.CxxName = ret.CxxName.Insert(pos, $"(*Function_Ret)");
                            }
                            else
                            {
                                ret.CxxName = i.ReturnType.AsString;
                            }
                            tmp.ReturnType = ret;
                            tmp.UpdateFunctionHash(i);

                            if (tmp.CheckTypes() == false)
                                continue;
                            Functions.Add(tmp);
                        }
                    }
                }
            }
        }
        bool IsIgnoreFieldInteral(ClangSharp.Type type)
        {
            if (UTypeManager.Instance.FindClass(type.Handle) != null)
                return false;
            if (UTypeManager.Instance.FindEnum(type.Handle) != null)
                return false;
            if (UTypeManager.Instance.FindDelegate(type.Handle) != null)
                return false;
            return true;
        }
        public bool IsIgnoreField(ClangSharp.FieldDecl decl, out UDelegate funcPtr)
        {
            funcPtr = null;
            if (UTypeManager.HasMeta(decl.Attrs, UProjectSettings.SV_NoBind))
                return true;
            if (decl.Type.IsPointerType)
            {
                var funcDef = decl.Type.PointeeType as ClangSharp.FunctionProtoType;
                if (funcDef != null)
                {
                    funcPtr = new UDelegate();
                    funcPtr.Decl = funcDef;
                    // Never emit a calli signature from a partially parsed callback.
                    return !funcPtr.BuildType(allowOpaquePointers: true);
                }
            }
            else if(decl.Type.Desugar is ClangSharp.TemplateSpecializationType)
            {
                var templateType = decl.Type.Desugar as ClangSharp.TemplateSpecializationType;
                switch(templateType.TemplateName.AsTemplateDecl.Name)
                {
                    case "AutoRef":
                        {
                            var argType = templateType.Args[0].AsType;
                            return IsIgnoreFieldInteral(argType);
                        }
                }
            }
            if (decl.IsAnonymousField)
                return true;
            return IsIgnoreFieldInteral(decl.Type);
        }
        public bool IsIgnoreFunction(ClangSharp.FunctionDecl decl, ClangSharp.CXXRecordDecl host)
        {
            if (UTypeManager.HasMeta(decl.Attrs, UProjectSettings.SV_NoBind))
                return true;
            if (decl.Access != ClangSharp.Interop.CX_CXXAccessSpecifier.CX_CXXPublic)
                return true;
            if (decl.Name.StartsWith("~"))
                return true;
            if (decl.Name.StartsWith("operator"))
                return true;
            if (decl.Kind == ClangSharp.Interop.CX_DeclKind.CX_DeclKind_CXXConstructor && decl.Parameters.Count == 1)
            {
                if (decl.Parameters[0].Type.Kind == ClangSharp.Interop.CXTypeKind.CXType_LValueReference)
                {
                    if (decl.Parameters[0].Type.PointeeType.Desugar == host.TypeForDecl)
                        return true;
                    //var realType = decl.Parameters[0].Type.CanonicalType;
                    //if (realType.AsCXXRecordDecl == host)
                    //	return true;
                }
            }
            return false;
        }
        public static bool IsValidType(ClangSharp.Interop.CXType t)
        {
            if (UTypeManager.Instance.FindClass(t) != null)
                return true;
            if (UTypeManager.Instance.FindEnum(t) != null)
                return true;
            if (UTypeManager.Instance.FindDelegate(t) != null)
                return true;
            return false;
        }
        public static bool CheckTypes(ClangSharp.FunctionDecl decl)
        {
            if (IsValidType(decl.ReturnType.Handle) == false)
            {
                return false;
            }
            foreach (var i in decl.Parameters)
            {
                //var marshal = GetParameterMarshal(GetFullName(i.Type.Handle));
                //if (marshal != null)
                //	continue;
                if (IsValidType(i.Type.Handle) == false)
                    return false;
            }
            return true;
        }
    }


}
