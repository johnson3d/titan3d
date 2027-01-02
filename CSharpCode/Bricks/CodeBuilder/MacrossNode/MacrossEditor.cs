using EngineNS.Editor;
using EngineNS.Macross;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Emit;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace EngineNS.Bricks.CodeBuilder.MacrossNode
{
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Bricks.CodeBuilder.MacrossNode.UMacrossEditor@EngineCore", "EngineNS.Bricks.CodeBuilder.MacrossNode.UMacrossEditor" })]
    public partial class TtMacrossEditor : IO.BaseSerializer, Editor.IAssetEditor, IRootForm, NodeGraph.IGraphEditor, IMacrossMethodHolder
    {
        public TtMacrossEditor()
        {
            mNewMethodMenuState.Reset();
            mOverrideMenuState.Reset();
        }
        public void Dispose()
        {

        }
        public bool IsGenShader { get; set; } = false;
        bool mInitialized = false;
        public virtual async Thread.Async.TtTask<bool> Initialize()
        {
            if (mInitialized)
                return true;
            mInitialized = true;
            InitializeManMenu();
            await PGMember.Initialize();
            await mUnionNodeConfigRenderer.Initialize();
            //mCodeEditor.SetLanguage("C#");
            mCodeEditor.SetLanguage(IsGenShader ? "HLSL" : "C#");
            mCodeEditor.SetViewStyle(EGui.ECodeEditorViewStyle.Dark);
            mCodeEditor.SetErrorMarkers(null);
            mCodeEditor.SetReadOnly(true);
            return true;
        }

        List<EGui.UIProxy.MenuItemProxy> mOverrideMethodMenuItems = new List<EGui.UIProxy.MenuItemProxy>();
        void InitializeOverrideMethodList()
        {
            for(int i=0; i<DefClass.SupperClassNames.Count; i++)
            {
                var superClass = Rtti.TtClassMetaManager.Instance.GetMetaFromFullName(DefClass.SupperClassNames[i]);
                //var superClass = Rtti.UTypeDescManager.Instance.GetTypeDescFromFullName(DefClass.SupperClassNames[i]);
                if (superClass == null)
                    continue;

                mOverrideMethodMenuItems.Clear();
                var methods = superClass.Methods; //.SystemType.GetMethods();
                for(int methodIdx=0; methodIdx < methods.Count; methodIdx++)
                {
                    if (!methods[methodIdx].IsVirtual)
                        continue;
                    var method = methods[methodIdx];

                    bool hasMethod = false;
                    var keyWord = TtMethodDeclaration.GetKeyword(method);
                    for(int mI = 0; mI < Methods.Count; mI++)
                    {
                        for(int dataIdx =0; dataIdx < Methods[mI].MethodDatas.Count; dataIdx++)
                        {
                            if(keyWord == Methods[mI].MethodDatas[dataIdx].MethodDec.GetKeyword())
                            {
                                hasMethod = true;
                                break;
                            }
                        }
                        if (hasMethod)
                            break;
                    }
                    if (hasMethod)
                        continue;

                    var menuItem = new EGui.UIProxy.MenuItemProxy();
                    //menuItem.MenuName = method.Name + "(";
                    //var parameters = method.GetParameters();
                    //for(int paramIdx = 0; paramIdx < parameters.Length; paramIdx++)
                    //{
                    //    menuItem.MenuName += parameters[paramIdx].ParameterType.Name + ",";
                    //}
                    //menuItem.MenuName = menuItem.MenuName.TrimEnd(',');
                    //menuItem.MenuName += ")";
                    menuItem.MenuName = keyWord;

                    menuItem.Action = (proxy, data) =>
                    {
                        var f = TtMethodDeclaration.GetMethodDeclaration(method);
                        var func = AddMethod(f);
                        func.AssetName = this.AssetName;
                        menuItem.Visible = false;
                    };

                    mOverrideMethodMenuItems.Add(menuItem);
                }
            }
        }

        public IRootForm GetRootForm()
        {
            return this;
        }
        [Rtti.Meta("",Order = 0)]
        public TtClassDeclaration DefClass { get; } = new TtClassDeclaration();
        //public DefineClass DefClass { get; } = new DefineClass();
        //[Rtti.Meta("",Order = 1)]
        public List<TtMacrossMethodGraph> Methods { get; } = new List<TtMacrossMethodGraph>();
        public List<TtMacrossMethodGraph> MethodDeletedList { get; } = new List<TtMacrossMethodGraph>();
        public RName AssetName { get; set; }
        protected bool mVisible = true;
        public bool Visible 
        {
            get => mVisible;
            set => mVisible = value;
        }
        public uint DockId { get; set; }
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;

        public EGui.Controls.PropertyGrid.TtPropertyGrid PGMember { get; set; } = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        public List<TtMacrossMethodGraph> OpenFunctions = new List<TtMacrossMethodGraph>();

        #region 统一Undo/Redo(开门)
        // 控制门就是是否new出历史栈: 需回退旧流程时把mEditorHistory改为null即可。
        // History挂编辑器级: 所有打开的方法图共用同一个栈(OpenMethodGraph时挂接), 图切换不清空历史
        public bool EnableUndoRedo => EditorHistory != null;
        public EngineNS.Editor.Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        EngineNS.Editor.Infrastructure.TtEditorHistory mEditorHistory = new EngineNS.Editor.Infrastructure.TtEditorHistory();
        EngineNS.Editor.Infrastructure.TtEditorHistoryPanel mHistoryPanel = new EngineNS.Editor.Infrastructure.TtEditorHistoryPanel();
        #endregion

        public MemberVar DraggingMember { get; set; }
        public bool IsDraggingMember { get; set; } = false;
        public MethodLocalVar DraggingLocalVar { get; set; }
        public bool IsDraggingLocalVar { get; set; } = false;
        public float LeftWidth = 300;
        //bool bFirstDraw = true;
        UCSharpCodeGenerator mCSCodeGen = new UCSharpCodeGenerator();
        public UCSharpCodeGenerator CSCodeGen => mCSCodeGen;

        UHLSLCodeGenerator mHlslCodeGen = new UHLSLCodeGenerator();
        public UHLSLCodeGenerator HlslCodeGen => mHlslCodeGen;

        public TtCodeGeneratorBase CodeGen
        {
            get
            {
                if (IsGenShader)
                    return HlslCodeGen;
                else
                    return CSCodeGen;
            }
        }
        string GetMethodFileName(RName rn, TtMacrossMethodGraph method)
        {
            string declName = "";
            foreach (var k in method.MethodDatas)
            {
                declName += k.MethodDec.GetKeyword();
            }
            return $"{rn.Address + FolderExt}/{method.Name}_{Hash160.CreateHash160(declName)}.fn";
        }
        public string FolderExt = "";
        void Save()
        {
            UpdateMacrossAssetMeta(AssetName);

            AssetName?.AMeta?.ClearAssetFiles();

            SaveClassGraph(AssetName);
            GenerateCode();
            CompileCode();
            mEditorHistory?.SetSavePoint();

            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName) as TtMacrossAMeta;
            if (ameta != null)
            {
                TtMacross.UpdateAMetaReferences(this, ameta);
                ameta.Description = $"MacrossType:{ameta.BaseTypeStr}\n";
                ameta.SaveAMeta((IO.IAsset)null);
            }
        }
        void UpdateMacrossAssetMeta(RName rn)
        {
            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName) as TtMacrossAMeta;
            if (ameta != null)
            {
                DefClass.SupperClassNames = DefClass.SupperClassNames.Distinct().ToList();
                if(DefClass.SupperClassNames.Count > 0)
                {
                    var baseType = Rtti.TtTypeDesc.TypeOfFullName(DefClass.SupperClassNames[0]);
                    if(baseType != null && ameta.BaseTypeStr != baseType.TypeString)
                    {
                        var tmp = new TtMacross();
                        tmp.AssetName = rn;
                        tmp.SelectedType = baseType;
                        tmp.UpdateAMetaReferences(ameta);
                        //ameta.SaveAMeta(tmp);
                    }
                    else if(baseType == null && !string.IsNullOrEmpty(ameta.BaseTypeStr))
                    {
                        var tmp = new TtMacross();
                        tmp.AssetName = rn;
                        tmp.SelectedType = null;
                        tmp.UpdateAMetaReferences(ameta);
                        //ameta.SaveAMeta(tmp);
                    }
                }
            }
        }
        public void SaveClassGraph(RName rn)
        {
            if (!IO.TtFileManager.DirectoryExists(rn.Address + FolderExt))
                IO.TtFileManager.CreateDirectory(rn.Address + FolderExt);
            
            var xml = new System.Xml.XmlDocument();
            var xmlRoot = xml.CreateElement($"Root", xml.NamespaceURI);
            xml.AppendChild(xmlRoot);
            IO.SerializerHelper.WriteObjectMetaFields(xml, xmlRoot, this);
            var xmlText = IO.TtFileManager.GetXmlText(xml);
            var graphDataFileName = $"{rn.Address + FolderExt}/class_graph.dat";
            IO.TtFileManager.WriteAllText(graphDataFileName, xmlText);
            rn.AMeta?.AddAssetFile(graphDataFileName);
            TtEngine.Instance.SourceControlModule.AddFile(graphDataFileName);

            for(int i=0; i<Methods.Count; i++)
            {
                var funcXml = new System.Xml.XmlDocument();
                var funcXmlRoot = funcXml.CreateElement($"Root", funcXml.NamespaceURI);
                funcXml.AppendChild(funcXmlRoot);
                IO.SerializerHelper.WriteObjectMetaFields(funcXml, funcXmlRoot, Methods[i]);
                var funcXmlText = IO.TtFileManager.GetXmlText(funcXml);
                var methodFileName = GetMethodFileName(rn, Methods[i]);
                IO.TtFileManager.WriteAllText(methodFileName, funcXmlText);
                rn.AMeta.AddAssetFile(methodFileName);
                TtEngine.Instance.SourceControlModule.AddFile(methodFileName);
            }

            //LoadClassGraph(rn);
        }
        public static MethodData.EErrorType MethodErrorCheckProcess(MethodData data, System.Reflection.MethodInfo[] methodInfos)
        {
            if (!data.MethodDec.IsOverride)
                return MethodData.EErrorType.None;

            bool bFind = false;
            MethodData.EErrorType lastErrorType = MethodData.EErrorType.None;
            for (int mIIdx = 0; mIIdx < methodInfos.Length; mIIdx++)
            {
                if (data.GetMethodName() != methodInfos[mIIdx].Name)
                    continue;
                lastErrorType = TtMethodDeclaration.IsMatching(data.MethodDec, methodInfos[mIIdx]);
                if (lastErrorType == MethodData.EErrorType.None)
                {
                    bFind = true;
                    break;
                }
            }
            if (!bFind)
            {
                data.ErrorType = (lastErrorType == MethodData.EErrorType.None) ? MethodData.EErrorType.InvalidMethodName : lastErrorType;
                return data.ErrorType;
            }

            return MethodData.EErrorType.None;
        }
        public void LoadClassGraph(RName rn, Func<MethodData, System.Reflection.MethodInfo[], MethodData.EErrorType> checkMethodDataValid = null)
        {
            AssetName = rn;
            DefClass.Reset();
            Methods.Clear();
            OpenFunctions.Clear();
            PGMember.Target = null;

            //Rtti.UTypeDescManager.Instance.Services .InterateTypes 

            {
                // old
                //var xml = IO.FileManager.LoadXml(rn.Address);
                //object pThis = this;
                //IO.SerializerHelper.ReadObjectMetaFields(this, xml.LastChild as System.Xml.XmlElement, ref pThis, null);
            }
            {
                var xml = IO.TtFileManager.LoadXml($"{rn.Address + FolderExt}/class_graph.dat");
                if (xml == null)
                    return;
                object pThis = this;
                IO.SerializerHelper.ReadObjectMetaFields(this, xml.LastChild as System.Xml.XmlElement, ref pThis, null);
                DefClass.Namespace = TtNamespaceDeclaration.GetNameSpaceFromRName(rn); 
                DefClass.ClearMethods();
                var funcFiles = IO.TtFileManager.GetFiles(rn.Address + FolderExt, "*.fn", false);
                if (funcFiles.Length == 0)
                {
                    funcFiles = IO.TtFileManager.GetFiles(rn.Address + FolderExt, "*.func", false);
                }
                Type clsType = null;
                for(int clsNameIdx=0; clsNameIdx < DefClass.SupperClassNames.Count; clsNameIdx++)
                {
                    var clsName = DefClass.SupperClassNames[clsNameIdx];
                    var cls = Type.GetType(clsName);
                    if(cls != null && cls.IsClass)
                    {
                        clsType = cls;
                        break;
                    }
                }
                for (int i = 0; i < funcFiles.Length; i++)
                {
                    try
                    {
                        var funcXml = IO.TtFileManager.LoadXml(funcFiles[i]);
                        var funcGraph = TtMacrossMethodGraph.NewGraph(this);
                        object pFuncGraph = funcGraph;
                        IO.SerializerHelper.ReadObjectMetaFields(null, funcXml.LastChild as System.Xml.XmlElement, ref pFuncGraph, null);

                        // check method valid
                        if(clsType != null)
                        {
                            var methodInfos = clsType.GetMethods();
                            for (int methodIdx = 0; methodIdx < funcGraph.MethodDatas.Count; methodIdx++)
                            {
                                if(checkMethodDataValid != null)
                                {
                                    checkMethodDataValid.Invoke(funcGraph.MethodDatas[methodIdx], methodInfos);
                                }
                                else
                                {
                                    MethodErrorCheckProcess(funcGraph.MethodDatas[methodIdx], methodInfos);
                                }
                            }
                        }
                        
                        for(int methodIdx = 0; methodIdx < funcGraph.MethodDatas.Count; methodIdx++)
                        {
                            //if (funcGraph.MethodDatas[methodIdx].IsDelegate)
                            //    continue;
                            if (funcGraph.MethodDatas[methodIdx].ErrorType != MethodData.EErrorType.None)
                                continue;
                            DefClass.AddMethod(funcGraph.MethodDatas[methodIdx].MethodDec);
                        }
                        funcGraph.AssetName = this.AssetName;
                        Methods.Add(funcGraph);
                    }
                    catch (System.Exception e)
                    {
                        Profiler.Log.WriteException(e);
                    }
                }
                for(int i=0; i<Methods.Count; i++)
                {
                    Methods[i].CanvasMenuDirty = true;

                    for (var nodeIdx = 0; nodeIdx < Methods[i].Nodes.Count; nodeIdx++)
                    {
                        var node = Methods[i].Nodes[nodeIdx];
                        node.UserData = this;
                        Methods[i].SetDefaultActionForNode(node);
                        var methodNode = node as MethodNode;
                        if (methodNode == null)
                            continue;

                        for (int methodIdx = 0; methodIdx < DefClass.Methods.Count; methodIdx++)
                        {
                            var meta = MethodNode.GetMethodMeta(DefClass.Methods[methodIdx]);
                            var metaWithoutNS = meta;
                            if(DefClass.Namespace != null)
                            {
                                metaWithoutNS = meta.Replace(DefClass.Namespace.Namespace + ".", "");
                            }
                            if (methodNode.MethodMeta == meta || methodNode.MethodMeta == metaWithoutNS)
                            {
                                methodNode.MethodDesc = DefClass.Methods[methodIdx];
                            }
                        }
                        //methodNode.SetDelegateGraph(this);
                    }
                }

                var delFuncFiles = IO.TtFileManager.GetFiles(rn.Address + FolderExt, "*.delfn", false);
                for(int i=0; i<delFuncFiles.Length; i++)
                {
                    try
                    {
                        var funcXml = IO.TtFileManager.LoadXml(delFuncFiles[i]);
                        var funcGraph = TtMacrossMethodGraph.NewGraph(this);
                        object pFuncGraph = funcGraph;
                        IO.SerializerHelper.ReadObjectMetaFields(null, funcXml.LastChild as System.Xml.XmlElement, ref pFuncGraph, null);
                        funcGraph.AssetName = this.AssetName;
                        MethodDeletedList.Add(funcGraph);
                    }
                    catch (System.Exception e)
                    {
                        Profiler.Log.WriteException(e);
                    }
                }
            }

            InitializeOverrideMethodList();

            foreach (var i in DefClass.SupperClassNames)
            {
                var type = Rtti.TtTypeDesc.TypeOfFullName(i);
                var macrossAttr = type.GetCustomAttribute<Macross.TtMacrossAttribute>(false);
                if (macrossAttr != null)
                {
                    this.IsGenShader = macrossAttr.IsGenShader;
                    return;
                }
            }
        }
        public Action<TtClassDeclaration> BeforeGenerateCode;

        static void GetRefPredefMacros(IMacrossMeta sourceMeta, IMacrossMeta ameta, HashSet<TtPredefinedMacros> predefineMacros, HashSet<IMacrossMeta> processedMeta)
        {
            if (ameta == null)
                return;
            if (processedMeta.Contains(ameta))
                return;
            var disableMacros = new TtPredefinedMacros()
            {
                NoDefine = true,
                MacrosString = ameta.GetDisablePredefineMacrosString(),
            };
            predefineMacros.Add(disableMacros);
            processedMeta.Add(ameta);
            for (int i = 0; i < ameta.RefAssetRNames.Count; i++)
            {
                var refMeta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(ameta.RefAssetRNames[i]) as IMacrossMeta;
                if (refMeta == sourceMeta)
                    continue;
                GetRefPredefMacros(sourceMeta, refMeta, predefineMacros, processedMeta);
            }
        }

        public string GenerateCode()
        {
            try
            {
                BeforeGenerateCode?.Invoke(DefClass);

                foreach (var i in Methods)
                {
                    i.BuildExpression(DefClass);
                }

                string code = "";
                if (IsGenShader)
                {
                    foreach(var i in this.Methods)
                    {
                        if (i.IsUseCustumCode)
                        {
                            code += i.CustumCode;
                            continue;
                        }
                        foreach(var j in i.MethodDatas)
                        {
                            var mtd = DefClass.FindMethod(j.GetMethodName());
                            if (mtd!= null &&mtd.OverrideMethod != null)
                            {
                                var meta = mtd.OverrideMethod.GetFirstCustomAttribute<Rtti.MetaAttribute>(false);
                                if (meta.ShaderName == null)
                                {
                                    code += $"//warning:{mtd.MethodName} is not a shader funtion";
                                }
                                continue;
                            }
                            var funcCode = new TtCodeText();
                            var data = new TtCodeGeneratorData(DefClass.Namespace, DefClass, mHlslCodeGen, null);
                            var methodDecGen = data.CodeGen.GetCodeObjectGen(j.MethodDec.GetType());
                            methodDecGen.GenCodes(j.MethodDec, funcCode, ref data);
                            code += funcCode.ToString();
                        }
                    }
                    //mHlslCodeGen.GenerateClassCode(DefClass, AssetName, ref code);
                    code += "\n";
                    code += $"#define USER_EMITTER\n";
                    SaveHlslFile(code);
                    mCodeEditor.SetLanguage("HLSL");
                    mCodeEditor.SetText(code);
                    TextEditorTitle = AssetName.PureName;

                    code = "";
                    mCSCodeGen.GenerateClassCode(DefClass, AssetName, ref code);
                    SaveCSFile(code);
                }
                else
                {
                    var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName) as IMacrossMeta;
                    if (ameta != null)
                    {
                        // get ref macross RNames
                        HashSet<RName> refRNames = new HashSet<RName>();
                        DefClass.GetReferenceMacrossRNames(refRNames);
                        foreach(var refName in refRNames)
                        {
                            ameta.AddReferenceAsset(refName);
                        }
                        HashSet<IMacrossMeta> processedMeta = new HashSet<IMacrossMeta>();
                        GetRefPredefMacros(ameta, ameta, DefClass.PredefineMacros, processedMeta);
                        if (ameta.IsDisable)
                        {
                            code += TtMacrossAMeta.DisablePreDefineKey + ameta.GetDisablePredefineMacrosString() + "\r\n";
                        }
                    }

                    var superClassNames = new List<string>(DefClass.SupperClassNames);
                    foreach(var clsName in superClassNames)
                    {
                        var type = Rtti.TtTypeDesc.TypeOfFullName(clsName);
                        if (type == null)
                            continue;
                        var att = (TtMacrossCustomCodeGenAttribute)(type.GetCustomAttribute<TtMacrossCustomCodeGenAttribute>(true));
                        if (att != null)
                            att.GenCustomCode(DefClass, CodeGen);
                    }

                    mCSCodeGen.GenerateClassCode(DefClass, AssetName, ref code);
                    SaveCSFile(code);
                    mCodeEditor.SetLanguage("C#");
                    mCodeEditor.SetText(code);
                    TextEditorTitle = AssetName.PureName;
                }
                DefClass.ResetRuntimeData();
                //GenerateAssemblyDescCreateInstanceCode();

                EngineNS.TtEngine.Instance.MacrossManager.GenerateProjects();
                return code;
            }
            catch (NodeGraph.GraphException ex)
            {
                if (ex.ErrorNode != null)
                {
                    ex.ErrorNode.HasError = true;
                    ex.ErrorNode.CodeExcept = ex;
                }
                Profiler.Log.WriteException(ex);
                return "";
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return "";
            }
        }
        public string GenerateMethodCode(TtCodeGeneratorBase gen, TtMethodDeclaration methodDesc)
        {
            var funcCode = new TtCodeText();
            try
            {
                var mtd = methodDesc;
                if (gen == mHlslCodeGen && mtd.OverrideMethod != null)
                {
                    var meta = mtd.OverrideMethod.GetFirstCustomAttribute<Rtti.MetaAttribute>(false);
                    if (meta.ShaderName == null)
                        return $"//warning:{mtd.MethodName} is not a shader funtion";
                }

                BeforeGenerateCode?.Invoke(DefClass);
                foreach (var i in Methods)
                {
                    //if (i.MethodDatas[0].MethodDec == mtd)
                    {
                        i.BuildExpression(DefClass);
                    }
                }
                
                var data = new TtCodeGeneratorData(DefClass.Namespace, DefClass, gen, null);
                var methodDecGen = data.CodeGen.GetCodeObjectGen(mtd.GetType());
                methodDecGen.GenCodes(mtd, funcCode, ref data);
            }
            catch (NodeGraph.GraphException ex)
            {
                if (ex.ErrorNode != null)
                {
                    ex.ErrorNode.HasError = true;
                    ex.ErrorNode.CodeExcept = ex;
                }
                Profiler.Log.WriteException(ex);
                return "";
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return "";
            }
            

            return funcCode.ToString();
        }

        //void GenerateAssemblyDescCreateInstanceCode()
        //{
        //    var projFolder = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + IO.TtFileManager.GetParentPathName(TtEngine.Instance.EditorInstance.Config.GameProject);
        //    var assemblyFileName = projFolder + "/Assembly.cs";
        //    string assemblyDescCodes = "";
        //    using(var sr = new System.IO.StreamReader(assemblyFileName, Encoding.UTF8, true))
        //    {
        //        assemblyDescCodes = sr.ReadToEnd();
        //    }

        //    var startKeyword = "#region MacrossGenerated Start";
        //    var idx = assemblyDescCodes.IndexOf(startKeyword);
        //    var startIdx = idx + startKeyword.Length + 1;
        //    var keyStr = $"if (name == RName.GetRName(\"{this.AssetName.Name}\", {this.AssetName.RNameType.GetType().FullName.Replace("+", ".")}.{this.AssetName.RNameType.ToString()}))";
        //    var keyIdx = assemblyDescCodes.IndexOf(keyStr, idx);
        //    var tab = "                ";
        //    var str = tab + keyStr + "\r\n";
        //    str += tab + "{\r\n";
        //    str += $"{tab}    return new {DefClass.GetFullName()}();\r\n";
        //    str += tab + "}\r\n";
        //    if (keyIdx < 0)
        //    {
        //        assemblyDescCodes = assemblyDescCodes.Insert(startIdx, str);
        //    }
        //    else
        //    {
        //        keyIdx -= tab.Length;
        //        var endIdx = assemblyDescCodes.IndexOf("}\r\n", keyIdx) + "}\r\n".Length;
        //        assemblyDescCodes = assemblyDescCodes.Remove(keyIdx, endIdx - keyIdx);
        //        assemblyDescCodes = assemblyDescCodes.Insert(keyIdx, str);
        //    }
        //    using(var sw = new System.IO.StreamWriter(assemblyFileName, false, Encoding.UTF8))
        //    {
        //        sw.Write(assemblyDescCodes);
        //    }
        //}
        //public static bool RemoveAssemblyDescCreateInstanceCode(string name, RName.ERNameType type)
        //{
        //    try
        //    {
        //        var projFolder = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + IO.TtFileManager.GetParentPathName(TtEngine.Instance.EditorInstance.Config.GameProject);
        //        var assemblyFileName = projFolder + "/Assembly.cs";
        //        string assemblyDescCodes = "";
        //        using (var sr = new System.IO.StreamReader(assemblyFileName, Encoding.UTF8, true))
        //        {
        //            assemblyDescCodes = sr.ReadToEnd();
        //        }
        //        if(string.IsNullOrEmpty(assemblyDescCodes))
        //        {
        //            Profiler.Log.WriteLine(Profiler.ELogTag.Error, "Macross", "Remove macross create instance code failed, Assembly file is empty!");
        //            return false;
        //        }
        //        var startKeyword = "#region MacrossGenerated Start";
        //        var idx = assemblyDescCodes.IndexOf(startKeyword);
        //        var startIdx = idx + startKeyword.Length + 1;
        //        var keyStr = $"if (name == RName.GetRName(\"{name}\", {type.GetType().FullName.Replace("+", ".")}.{type.ToString()}))";
        //        var keyIdx = assemblyDescCodes.IndexOf(keyStr, idx);
        //        var tab = "                ";
        //        if (keyIdx >= 0)
        //        {
        //            keyIdx -= tab.Length;
        //            var endIdx = assemblyDescCodes.IndexOf("}\r\n", keyIdx) + "}\r\n".Length;
        //            assemblyDescCodes = assemblyDescCodes.Remove(keyIdx, endIdx - keyIdx);
        //            using (var sw = new System.IO.StreamWriter(assemblyFileName, false, Encoding.UTF8))
        //            {
        //                sw.Write(assemblyDescCodes);
        //            }
        //            return true;
        //        }
        //    }
        //    catch(System.Exception ex)
        //    {
        //        Profiler.Log.WriteLine(Profiler.ELogTag.Error, "Macross", ex.ToString());
        //        return false;
        //    }
        //    return false;
        //}

        public Action<TtMacrossEditor> AfterCompileCode;
        CompileResult mLastCompileResult;
        public CompileResult LastCompileResult => mLastCompileResult;

        public void CompileCode()
        {
            TtEngine.Instance.MacrossManager.ClearGameProjectTemplateBuildFiles();
            var assemblyFile = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + TtEngine.Instance.EditorInstance.Config.GameAssembly;
            if (TtEngine.Instance.MacrossModule.CompileCode(assemblyFile, TtEngine.Instance.CurrentPlatform))
            {
                TtEngine.Instance.MacrossModule.ReloadAssembly(assemblyFile);
                var typeDesc = DefClass.TryGetTypeDesc();
                if(typeDesc != null)
                {
                    var meta = Rtti.TtClassMetaManager.Instance.GetMeta(typeDesc);
                    meta.BuildMethods();
                    meta.BuildFields();
                    var version = meta.BuildCurrentVersion();
                    version.SaveVersion();
                    meta.SaveClass();

                    for (int i = 0; i < Methods.Count; i++)
                    {
                        Methods[i].CanvasMenuDirty = true;
                    }

                    AfterCompileCode?.Invoke(this);
                }
            }
            mLastCompileResult = TtMacrossModule.LastCompileResult;
            ApplyCodeEditorDiagnostics();
        }

        void SaveCSFile(string code)
        {
            var fileName = AssetName.Address + FolderExt + "/" + DefClass.ClassName + ".cs";
            //using(var sr = new System.IO.StreamWriter(fileName, false, Encoding.UTF8))
            //{
            //    sr.Write(code);
            //}
            IO.TtFileManager.WriteAllText(fileName, code, Encoding.UTF8);
            TtEngine.Instance.SourceControlModule.AddFile(fileName);
        }
        void SaveHlslFile(string code)
        {
            var fileName = AssetName.Address + FolderExt + "/" + DefClass.ClassName + ".shader";
            //using (var sr = new System.IO.StreamWriter(fileName, false, Encoding.UTF8))
            //{
            //    sr.Write(code);
            //}
            IO.TtFileManager.WriteAllText(fileName, code, Encoding.UTF8);
            TtEngine.Instance.SourceControlModule.AddFile(fileName);
        }

        List<EGui.UIProxy.MenuItemProxy> mMenuItems = new List<EGui.UIProxy.MenuItemProxy>();
        void InitializeManMenu()
        {
            mMenuItems = new List<EGui.UIProxy.MenuItemProxy>()
            {
                new EGui.UIProxy.MenuItemProxy()
                {
                    MenuName = TtLocalization.Tr("File"),
                    IsTopMenuItem = true,
                    SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                    {
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Reload"),
                            Action = (item, data)=>
                            {
                                //LoadClassGraph(RName.GetRName("UTest/class_graph.xml"));
                                LoadClassGraph(AssetName);
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Save"),
                            Action = (item, data)=>
                            {
                                Save();
                            },
                        },
                    },
                }
            };
        }

        protected void OnDrawMainMenu()
        {
            if (ImGuiAPI.BeginMenuBar())
            {
                var drawList = ImGuiAPI.GetWindowDrawList();
                for (int i = 0; i < mMenuItems.Count; i++)
                    mMenuItems[i].OnDraw(in drawList, in Support.TtAnyPointer.Default);

                ImGuiAPI.EndMenuBar();
            }
        }

        public bool DockInitialized = false;
        public string DockPostName = "";
        protected ImGuiWindowClass mDockKeyClass;
        public ImGuiWindowClass DockKeyClass => mDockKeyClass;
        protected unsafe void ResetDockspace(bool force = false)
        {
            var pos = ImGuiAPI.GetCursorPos();
            var id = ImGuiAPI.GetID(AssetName.Name + DockPostName + "_Dockspace");
            mDockKeyClass.ClassId = id;
            ImGuiAPI.DockSpace(id, Vector2.Zero, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_None, mDockKeyClass);
            if (DockInitialized && !force)
                return;
            ImGuiAPI.DockBuilderRemoveNode(id);
            ImGuiAPI.DockBuilderAddNode(id, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_None);
            ImGuiAPI.DockBuilderSetNodePos(id, pos);
            ImGuiAPI.DockBuilderSetNodeSize(id, Vector2.One);
            DockInitialized = true;

            var graphId = id;
            uint leftId = 0;
            ImGuiAPI.DockBuilderSplitNode(graphId, ImGuiDir.ImGuiDir_Left, 0.2f, ref leftId, ref graphId);
            uint propertyId = 0;
            ImGuiAPI.DockBuilderSplitNode(graphId, ImGuiDir.ImGuiDir_Right, 0.2f, ref propertyId, ref graphId);
            uint unionConfigId = 0;
            ImGuiAPI.DockBuilderSplitNode(graphId, ImGuiDir.ImGuiDir_Right, 0.4f, ref unionConfigId, ref graphId);

            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("GraphWindow", mDockKeyClass), graphId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName(GetCodeEditorWindowTitle(), mDockKeyClass), graphId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("NodeProperty", mDockKeyClass), propertyId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), propertyId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("UnionNodeConfig", mDockKeyClass), unionConfigId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("ClassView", mDockKeyClass), leftId);
            ImGuiAPI.DockBuilderFinish(id);
        }

        public struct STToolButtonData
        {
            public bool IsMouseDown;
            public bool IsMouseHover;
        }
        enum EToolBarButton : int
        {
            Save,
            Undo,
            Redo,
            Debug,
            Disable,
            GenCode,
            MethodCustum,
            ClassSettings,
            DebugTest,
            Run,
            Count,
        }
        STToolButtonData[] mToolBtnDatas = new STToolButtonData[(int)EToolBarButton.Count];
        public Action<ImDrawList> DrawToolbarAction;
        protected unsafe void DrawToolbar()
        {
            var drawList = ImGuiAPI.GetWindowDrawList();
            if(DrawToolbarAction != null)
            {
                DrawToolbarAction.Invoke(drawList);
                return;
            }
            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName) as TtMacrossAMeta;
            if (ameta == null)
                return;
        
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            EGui.UIProxy.Toolbar.BeginToolbar(in drawList);
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Save, TtLocalization.Tr("Save"), in btSize, false, "##MacrossSave"))
            {
                Save();
            }
            ImGuiAPI.SameLine(0, -1);
            EngineNS.Editor.Infrastructure.EditorUndoUtils.DrawUndoRedoButtons(mEditorHistory);
        
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
        
            bool editorDebug = mCSCodeGen.IsEditorDebug;
            EGui.UIProxy.CustomButton.ToggleButton(EGui.UIProxy.EditorIcons.Terminal, TtLocalization.Tr("EditorDebug"), in btSize, ref editorDebug, "##MacrossEditorDebug");
            mCSCodeGen.IsEditorDebug = editorDebug;
        
            ImGuiAPI.SameLine(0, 4);
            bool isDisable = ameta.IsDisable;
            EGui.UIProxy.CustomButton.ToggleButton(EGui.UIProxy.EditorIcons.EyeSlash, TtLocalization.Tr("Disable"), in btSize, ref isDisable, "##MacrossDisable");
            if (isDisable != ameta.IsDisable)
                ameta.IsDisable = isDisable;
        
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
        
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Bolt, TtLocalization.Tr("GenCode"), in btSize, false, "##MacrossGenCode"))
            {
                GenerateCode();
                CompileCode();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Code, TtLocalization.Tr("MethodCustum"), in btSize, false, "##MacrossMethodCustum"))
            {
                if (CurrentTextoutMethod != null)
                    CurrentTextoutMethod.CustumCode = mCodeEditor.Text;
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Gear, TtLocalization.Tr("ClassSettings"), in btSize, false, "##MacrossClassSettings"))
            {
                PGMember.Target = DefClass;
            }
        
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
        
            if (EGui.UIProxy.CustomButton.AccentButton(
                EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Play, TtLocalization.Tr("Run")),
                in btSize,
                cfg.PGCreateButtonBGColor,
                cfg.PGCreateButtonBGHoverColor,
                cfg.PGCreateButtonBGActiveColor,
                cfg.PassStringColor,
                "##MacrossRun"))
            {
                Macross.TtMacrossDebugger.Instance.Run();
            }
        
            EGui.UIProxy.Toolbar.EndToolbar();
        }

        public string GetWindowsName()
        {
            return string.IsNullOrEmpty(FormName) ? $"Macross:{IO.TtFileManager.GetPureName(AssetName != null ? AssetName.Name : "NoName")}" : FormName;
        }

        public IRootForm HostForm = null;
        public IRootForm RootForm = null;
        public string FormName = null;
        public virtual unsafe void OnDraw()
        {
            if (HostForm != null && !HostForm.Visible)
                Visible = false;

            //ImGuiAPI.SetNextWindowDockID(DockId, DockCond);
            var result = EGui.UIProxy.DockProxy.BeginMainForm(
                GetWindowsName(),
                (RootForm != null) ? RootForm : this,
                ImGuiWindowFlags_.ImGuiWindowFlags_None | ImGuiWindowFlags_.ImGuiWindowFlags_MenuBar);
            if (result)
            {
                DrawToolbar();
                // mEditorHistory为null时快捷键为空操作
                EngineNS.Editor.Infrastructure.EditorUndoUtils.HandleUndoShortcut(mEditorHistory);

                if (ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_RootAndChildWindows))
                {
                    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                    if (mainEditor != null)
                        mainEditor.AssetEditorManager.CurrentActiveEditor = this;
                }

                OnDrawMainMenu(); 
            }
            ResetDockspace();
            EGui.UIProxy.DockProxy.EndMainForm(result);

            DrawClassView();
            DrawTextEditor();
            DrawGraph();
            DrawPropertyGrid();
            DrawUnionNodeConfig();
            if (mEditorHistory != null)
            {
                mHistoryPanel.OnDraw(in mDockKeyClass, "History", mEditorHistory);
            }

            if (IsDraggingMember == true && ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left) == false)
            {
                IsDraggingMember = false;
                DraggingMember = null;
            }
            if (IsDraggingLocalVar == true && ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left) == false)
            {
                IsDraggingLocalVar = false;
                DraggingLocalVar = null;
            }
        }

        public void RemoveMethod(TtMethodDeclaration methodDesc, bool realDelete)
        {
            for(var methodIdx = Methods.Count - 1; methodIdx >= 0; methodIdx--)
            {
                var method = Methods[methodIdx];
                for(int dataIdx = method.MethodDatas.Count - 1; dataIdx >= 0; dataIdx--)
                {
                    if(method.MethodDatas[dataIdx].MethodDec.Equals(methodDesc))
                    {
                        method.MethodDatas.RemoveAt(dataIdx);
                    }
                }
                if(method.MethodDatas.Count == 0)
                {
                    RemoveMethod(method, realDelete);
                }
            }
        }

        public Func<TtMacrossMethodGraph, bool> OnRemoveMethod;
        public void RemoveMethod(TtMacrossMethodGraph method, bool realDelete)
        {
            if (OnRemoveMethod != null)
            {
                if (!OnRemoveMethod.Invoke(method))
                    return;
            }
            if(realDelete)
            {
                if (AssetName != null)
                {
                    var funcFileName = GetMethodFileName(AssetName, method);
                    if(!IO.TtFileManager.FileExists(funcFileName))
                    {
                        funcFileName = IO.TtFileManager.RemoveExtName(funcFileName) + ".delfn";
                    }
                    IO.TtFileManager.DeleteFile(funcFileName);
                    TtEngine.Instance.SourceControlModule.RemoveFile(funcFileName);
                }
                MethodDeletedList.Remove(method);
            }
            else
            {
                if (AssetName != null)
                {
                    var funcFileName = GetMethodFileName(AssetName, method);
                    var delFuncName = IO.TtFileManager.RemoveExtName(funcFileName) + ".delfn";
                    IO.TtFileManager.MoveFile(funcFileName, delFuncName);
                    TtEngine.Instance.SourceControlModule.RemoveFile(funcFileName);
                    TtEngine.Instance.SourceControlModule.AddFile(delFuncName);
                }
                Methods.Remove(method);
                MethodDeletedList.Add(method);
                for (int methodIdx = 0; methodIdx < method.MethodDatas.Count; methodIdx++)
                    DefClass.RemoveMethod(method.MethodDatas[methodIdx].MethodDec);
                for (int itemIdx = 0; itemIdx < mOverrideMethodMenuItems.Count; itemIdx++)
                {
                    for (int dataIdx = 0; dataIdx < method.MethodDatas.Count; dataIdx++)
                    {
                        if (mOverrideMethodMenuItems[itemIdx].MenuName == method.MethodDatas[dataIdx].MethodDec.GetKeyword())
                        {
                            mOverrideMethodMenuItems[itemIdx].Visible = true;
                        }
                    }
                }
            }

            OpenFunctions.Remove(method);

        }

        public TtMacrossMethodGraph AddMethod(TtMethodDeclaration methodDesc)
        {
            var metaAtt = new TtAttribute()
            {
                AttributeType = new TtTypeReference(typeof(Rtti.MetaAttribute)),
            };
            if(!methodDesc.Attributes.Contains(metaAtt))
                methodDesc.Attributes.Add(metaAtt);
            DefClass.AddMethod(methodDesc);

            var func = TtMacrossMethodGraph.NewGraph(this, methodDesc);
            Methods.Add(func);
            for (int i = 0; i < OpenFunctions.Count; i++)
            {
                OpenFunctions[i].CanvasMenuDirty = true;
            }
            return func;
        }

        public Func<TtVariableDeclaration, bool> OnAddMember;
        public Func<TtVariableDeclaration, bool> OnRemoveMember;

        public Func<TtVariableDeclaration, TtMacrossMethodGraph, bool> OnAddMethodLocalVar;
        public Func<TtVariableDeclaration, TtMacrossMethodGraph, bool> OnRemoveMethodLocalVar;

        bool mClassViewShow = true;
        EGui.UIProxy.MenuItemProxy.MenuState mNewMethodMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();
        EGui.UIProxy.MenuItemProxy.MenuState mOverrideMenuState = new EGui.UIProxy.MenuItemProxy.MenuState();

        enum EDrawMethodButtonFlag : byte
        {
            None = 0,
            GenPreviewCode  = 1 << 0,
            CustomCode      = 1 << 1,
            Delete          = 1 << 2,
            All = 0xFF,
        }

        bool DrawMethod(
            TtMacrossMethodGraph method, 
            in Vector2 regionSize, 
            in Vector2 buttonSize, 
            float buttonOffset, 
            bool realDelete,
            ImGuiTreeNodeFlags_ treeNodeFlags,
            EDrawMethodButtonFlag buttonFlags)
        {
            var displayName = method.DisplayName;
            var keyName = method.KeyName;

            if (method.IsUseCustumCode)
            {
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.LinkStringColor);
            }
            bool methodTreeNodeResult = false;
            if (method.MethodHasError())
            {
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.ErrorStringColor);
                methodTreeNodeResult = ImGuiAPI.TreeNodeEx(TtLocalization.Tr("(E) ") + displayName + "##" + keyName, treeNodeFlags);
                if(ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None))
                {
                    if(ImGuiAPI.BeginTooltip())
                    {
                        var errorStr = "";
                        for(int i=0; i<method.MethodDatas.Count; i++)
                        {
                            var errorType = method.MethodDatas[i].ErrorType;
                            if((errorType & MethodData.EErrorType.InvalidMethodName) != 0)
                            {
                                errorStr += $"No method name {method.MethodDatas[i].GetMethodName()} \r\n";
                            }
                            if((errorType & MethodData.EErrorType.InvalidParam) != 0)
                            {
                                errorStr += $"Params has changed \r\n";
                            }
                            if((errorType & MethodData.EErrorType.InvalidReturn) != 0)
                            {
                                errorStr += $"Return type has changed \r\n";
                            }
                        }
                        ImGuiAPI.Text(errorStr);
                    }
                    ImGuiAPI.EndTooltip();
                }
                ImGuiAPI.PopStyleColor(1);
            }
            else
                methodTreeNodeResult = ImGuiAPI.TreeNodeEx(displayName + "##" + keyName, treeNodeFlags);
            ImGuiAPI.SameLine(0, EGui.UIProxy.StyleConfig.Instance.ItemSpacing.X);
            if (method.IsUseCustumCode)
            {
                ImGuiAPI.PopStyleColor(1);
            }
            var methodTreeNodeDoubleClicked = ImGuiAPI.IsItemDoubleClicked(ImGuiMouseButton_.ImGuiMouseButton_Left);
            var methodTreeNodeIsItemClicked = ImGuiAPI.IsItemClicked(ImGuiMouseButton_.ImGuiMouseButton_Left);
            if((buttonFlags & EDrawMethodButtonFlag.GenPreviewCode) != 0)
            {
                ImGuiAPI.SameLine(regionSize.X - buttonSize.X * 3 - buttonOffset, -1.0f);
                if (EGui.UIProxy.CustomButton.ToolButton("g", in buttonSize, 0xFF00FF00, "func_G_" + displayName + keyName))
                {
                    var methodCode = GenerateMethodCode(this.CodeGen, method.MethodDatas[0].MethodDec);
                    mCodeEditor.SetLanguage(IsGenShader ? "HLSL" : "C#");
                    mCodeEditor.SetText(methodCode);
                    TextEditorTitle = "Gen:" + displayName;
                    CurrentTextoutMethod = method;
                    return false;
                }
            }
            if((buttonFlags & EDrawMethodButtonFlag.CustomCode) != 0)
            {
                ImGuiAPI.SameLine(regionSize.X - buttonSize.X * 2 - buttonOffset, -1.0f);
                if (EGui.UIProxy.CustomButton.ToolButton("c", in buttonSize, 0xFF00FF00, "func_C_" + displayName + keyName))
                {
                    mCodeEditor.SetLanguage(IsGenShader ? "HLSL" : "C#");
                    if (method.CustumCode != null)
                        mCodeEditor.SetText(method.CustumCode);
                    else
                        mCodeEditor.SetText("//No CustumCode");
                    TextEditorTitle = "Custum:" + displayName;
                    CurrentTextoutMethod = method;
                    return false;
                }
            }
            if((buttonFlags & EDrawMethodButtonFlag.Delete) != 0)
            {
                ImGuiAPI.SameLine(regionSize.X - buttonSize.X - buttonOffset, -1.0f);
                var delFunckeyName = $"Delete func {displayName + "##" + keyName}?";
                if (EGui.UIProxy.CustomButton.ToolButton("x", in buttonSize, 0xFF0000FF, "func_X_" + displayName + keyName))
                {
                    EGui.UIProxy.MessageBox.Open(delFunckeyName);
                    return false;
                }
                EGui.UIProxy.MessageBox.Draw(delFunckeyName, $"Are you sure to delete {displayName + "##" + keyName}?", EGui.UIProxy.MessageBox.EButtonType.YesNo,
                () =>
                {
                    RemoveMethod(method, realDelete);
                }, null);
            }

            if (methodTreeNodeResult)
            {
                if (methodTreeNodeDoubleClicked)
                {
                    OpenMethodGraph(method);
                }
                else if (methodTreeNodeIsItemClicked)
                {
                    PGMember.Target = method;
                }
            }

            return true;
        }

        HashSet<string> mPropertyCategories = new HashSet<string>();
        protected unsafe void DrawClassView()
        {
            ImGuiTreeNodeFlags_ flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_NoTreePushOnOpen | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Bullet | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_SpanFullWidth;
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "ClassView", ref mClassViewShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                Vector2 buttonSize = new Vector2(16, 16);
                float buttonOffset = 16;
                var sz = new Vector2(-1, 0);
                //ImGuiAPI.SetNextItemWidth(-1);
                var regionSize = ImGuiAPI.GetContentRegionAvail();

                ImGuiAPI.SetNextItemAllowOverlap();
                var membersTreeNodeResult = ImGuiAPI.TreeNodeEx(TtLocalization.Tr("Members"), ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_None);
                ImGuiAPI.SameLine(regionSize.X - buttonSize.X - buttonOffset, -1.0f);
                if (EGui.UIProxy.CustomButton.ToolButton("+", in buttonSize, 0xFF00FF00))
                {
                    //ImGuiAPI.OpenPopup("MacrossMemTypeSelPopup", ImGuiPopupFlags_.ImGuiPopupFlags_None);
                    Type selectedType = typeof(int);
                    if(selectedType != null)
                    { 
                        var num = 0;
                        while (true)
                        {
                            bool bFind = false;
                            for (int i = 0; i < DefClass.Properties.Count; i++)
                            {
                                if (DefClass.Properties[i].VariableName == $"Member_{num}")
                                {
                                    num++;
                                    bFind = true;
                                    break;
                                }
                            }
                            if (!bFind)
                                break;
                        }

                        var mb = new TtVariableDeclaration();
                        mb.VariableType = new TtTypeReference(selectedType);
                        mb.VariableName = $"Member_{num}";
                        mb.VisitMode = EVisisMode.Local;
                        mb.InitValue = new TtPrimitiveExpression(Rtti.TtTypeDesc.TypeOf(selectedType), selectedType.IsValueType ? Rtti.TtTypeDescManager.CreateInstance(selectedType) : null);
                        mb.Comment = new TtCommentStatement("");
                        bool result = true;
                        if (OnAddMember != null)
                            result = OnAddMember.Invoke(mb);
                        if(result)
                            DefClass.Properties.Add(mb);
                    }
                }
                if (membersTreeNodeResult)
                {
                    if (DraggingMember != null && IsDraggingMember == false && ImGuiAPI.IsMouseDragging(ImGuiMouseButton_.ImGuiMouseButton_Left, 10))
                    {
                        IsDraggingMember = true;
                    }
                    var memRegionSize = ImGuiAPI.GetContentRegionAvail();
                    mPropertyCategories.Clear();
                    for (int i = 0; i < DefClass.Properties.Count; i++)
                    {
                        mPropertyCategories.Add(DefClass.Properties[i].Category);
                    }
                    foreach (var categoryName in mPropertyCategories)
                    {
                        bool categoryTreeNodeResult = true;
                        bool hasCategory = !string.IsNullOrEmpty(categoryName);
                        if (hasCategory)
                        {
                            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.TextDisableColor);
                            ImGuiAPI.SetNextItemAllowOverlap();
                            categoryTreeNodeResult = ImGuiAPI.TreeNodeEx(categoryName, ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_None);
                            ImGuiAPI.PopStyleColor(1);
                        }
                        if (categoryTreeNodeResult)
                        {
                            for (int i = 0; i < DefClass.Properties.Count; i++)
                            {
                                var mem = DefClass.Properties[i];
                                if (mem.Category != categoryName)
                                    continue;
                                var memberTreeNodeResult = ImGuiAPI.TreeNodeEx(mem.DisplayName, flags);
                                var memberTreeNodeClicked = ImGuiAPI.IsItemClicked(ImGuiMouseButton_.ImGuiMouseButton_Left);
                                ImGuiAPI.SameLine(regionSize.X - buttonSize.X - buttonOffset, -1.0f);
                                if (EGui.UIProxy.CustomButton.ToolButton("x", in buttonSize, 0xFF0000FF, "mem_X_" + i))
                                {
                                    // todo: 引用删除警告
                                    bool result = true;
                                    if (OnRemoveMember != null)
                                        result = OnRemoveMember.Invoke(mem);
                                    if (result)
                                        DefClass.Properties.Remove(mem);
                                    break;
                                }
                                if (memberTreeNodeResult)
                                {
                                    if (memberTreeNodeClicked)
                                    {
                                        PGMember.Target = mem;
                                        DraggingMember = MemberVar.NewMemberVar(DefClass, mem.VariableName,
                                            TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_LCTRL) ? false : true);
                                        DraggingMember.UserData = this;
                                        IsDraggingMember = false;
                                    }
                                }
                            }
                            if (hasCategory)
                            {
                                ImGuiAPI.TreePop();
                            }
                        }
                    }
                    ImGuiAPI.TreePop();
                }
                ImGuiAPI.SetNextItemAllowOverlap();
                var methodsTreeNodeResult = ImGuiAPI.TreeNodeEx(TtLocalization.Tr("Methods"), ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_None);
                ImGuiAPI.SameLine(regionSize.X - buttonSize.X - buttonOffset, -1.0f);
                if(EGui.UIProxy.CustomButton.ToolButton("+", in buttonSize, 0xFF00FF00))
                {
                    ImGuiAPI.OpenPopup("MacrossMethodSelectPopup", ImGuiPopupFlags_.ImGuiPopupFlags_None);
                }
                EGui.UIProxy.StyleConfig.Instance.PushPopupStyle();
                if(ImGuiAPI.BeginPopup("MacrossMethodSelectPopup", ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    var drawList = ImGuiAPI.GetWindowDrawList();
                    var menuData = new Support.TtAnyPointer();
                    if(EGui.UIProxy.MenuItemProxy.MenuItem(TtLocalization.Tr("New Method"), null, false, null, in drawList, in menuData, ref mNewMethodMenuState))
                    {
                        var num = 0;
                        while(true)
                        {
                            bool bFind = false;
                            for (int i = 0; i < DefClass.Methods.Count; i++)
                            {
                                if (DefClass.Methods[i].MethodName == $"Method_{num}")
                                {
                                    num++;
                                    bFind = true;
                                    break;
                                }
                            }
                            if (!bFind)
                                break;
                        }

                        var f = new TtMethodDeclaration()
                        {
                            MethodName = $"Method_{num}",
                            IsManual = true,
                            Id = Guid.NewGuid()
                        };
                        AddMethod(f);
                    }
                    if (EGui.UIProxy.MenuItemProxy.BeginMenuItem("Override Method", null, null, in drawList, in menuData, ref mOverrideMenuState))
                    {
                        for(int i=0; i < mOverrideMethodMenuItems.Count; i++)
                        {
                            mOverrideMethodMenuItems[i].OnDraw(in drawList, in menuData);
                        }
                        EGui.UIProxy.MenuItemProxy.EndMenuItem();
                    }

                    ImGuiAPI.EndPopup();
                }
                EGui.UIProxy.StyleConfig.Instance.PopPopupStyle();
                if (methodsTreeNodeResult)
                {
                    var funcRegionSize = ImGuiAPI.GetContentRegionAvail();
                    for(int i=Methods.Count - 1; i>=0; i--)
                    {
                        var method = Methods[i];
                        if (method.IsDelegateGraph())
                            continue;
                        
                        if (!DrawMethod(method, in regionSize, in buttonSize, buttonOffset, false, flags, EDrawMethodButtonFlag.All))
                            break;
                    }

                    ImGuiAPI.TreePop();
                }

                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.TextDisableColor);
                ImGuiAPI.SetNextItemAllowOverlap();
                var deletedMethodsTreeNodeResult = ImGuiAPI.TreeNodeEx(TtLocalization.Tr("Deleted Methods"), ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_None);
                if(deletedMethodsTreeNodeResult)
                {
                    for(int i=MethodDeletedList.Count - 1; i >= 0; i--)
                    {
                        var method = MethodDeletedList[i];
                        if (!DrawMethod(method, in regionSize, in buttonSize, buttonOffset, true, flags, EDrawMethodButtonFlag.Delete))
                            break;
                    }

                    ImGuiAPI.TreePop();
                }
                ImGuiAPI.PopStyleColor(1);

                if (CurrentOpenMethod != null)
                {
                    DrawMethodLocalVars(in regionSize, in buttonSize, buttonOffset, flags);
                }
                
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        private unsafe void DrawMethodLocalVars(in Vector2 regionSize, in Vector2 buttonSize, float buttonOffset, ImGuiTreeNodeFlags_ flags)
        {
            ImGuiAPI.SetNextItemAllowOverlap();
            var localVarsTreeNodeResult = ImGuiAPI.TreeNodeEx(TtLocalization.Tr("LocalVars"), ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_None);
            ImGuiAPI.SameLine(regionSize.X - buttonSize.X - buttonOffset, -1.0f);
            if (EGui.UIProxy.CustomButton.ToolButton("+", in buttonSize, 0xFF00FF00))
            {
                Type selectedType = typeof(int);
                if (selectedType != null)
                {
                    var num = 0;
                    while (true)
                    {
                        bool bFind = false;
                        for (int i = 0; i < CurrentOpenMethod.LocalVars.Count; i++)
                        {
                            if (CurrentOpenMethod.LocalVars[i].VariableName == $"Local_{num}")
                            {
                                num++;
                                bFind = true;
                                break;
                            }
                        }
                        if (!bFind)
                            break;
                    }

                    var mb = new TtVariableDeclaration();
                    mb.VariableType = new TtTypeReference(selectedType);
                    mb.VariableName = $"Local_{num}";
                    mb.VisitMode = EVisisMode.Local;
                    mb.InitValue = new TtPrimitiveExpression(Rtti.TtTypeDesc.TypeOf(selectedType), selectedType.IsValueType ? Rtti.TtTypeDescManager.CreateInstance(selectedType) : null);
                    mb.Comment = new TtCommentStatement("");
                    bool result = true;
                    if (OnAddMethodLocalVar != null)
                        result = OnAddMethodLocalVar.Invoke(mb, CurrentOpenMethod);
                    if (result)
                        CurrentOpenMethod.LocalVars.Add(mb);
                }
            }

            if (localVarsTreeNodeResult)
            {
                if (DraggingLocalVar != null && IsDraggingLocalVar == false && ImGuiAPI.IsMouseDragging(ImGuiMouseButton_.ImGuiMouseButton_Left, 10))
                {
                    IsDraggingLocalVar = true;
                }
                var memRegionSize = ImGuiAPI.GetContentRegionAvail();
                for (int i = 0; i < CurrentOpenMethod.LocalVars.Count; i++)
                {
                    var mem = CurrentOpenMethod.LocalVars[i];
                    var memberTreeNodeResult = ImGuiAPI.TreeNodeEx(mem.DisplayName, flags);
                    var memberTreeNodeClicked = ImGuiAPI.IsItemClicked(ImGuiMouseButton_.ImGuiMouseButton_Left);
                    ImGuiAPI.SameLine(regionSize.X - buttonSize.X - buttonOffset, -1.0f);
                    if (EGui.UIProxy.CustomButton.ToolButton("x", in buttonSize, 0xFF0000FF, "mem_X_" + i))
                    {
                        // todo: 引用删除警告
                        bool result = true;
                        if (OnRemoveMethodLocalVar != null)
                            result = OnRemoveMethodLocalVar.Invoke(mem, CurrentOpenMethod);
                        if (result)
                            CurrentOpenMethod.LocalVars.Remove(mem);
                        break;
                    }
                    if (memberTreeNodeResult)
                    {
                        if (memberTreeNodeClicked)
                        {
                            PGMember.Target = mem;
                            DraggingLocalVar = MethodLocalVar.NewMethodLocalVar(CurrentOpenMethod, mem.VariableName,
                                TtEngine.Instance.InputSystem.IsKeyDown(Input.Keycode.KEY_LCTRL) ? false : true);
                            DraggingLocalVar.UserData = this;
                            IsDraggingLocalVar = false;
                        }
                    }
                }
                ImGuiAPI.TreePop();
            }
        }
        public void OpenMethodGraph(TtMacrossMethodGraph method)
        {
            mSettingCurrentFuncIndex = OpenFunctions.IndexOf(method);
            if (mSettingCurrentFuncIndex < 0)
            {
                method.VisibleInClassGraphTables = true;
                // 编辑器级历史栈: 所有方法图共用, 跨图操作在同一栈里(命令闭包持有各自的graph引用)
                method.HistoryHost = mEditorHistory;
                method.GraphRenderer.DrawToolbarLeadingAction = DrawCurrentMethodEditModeCombo;
                method.GraphRenderer.SetGraph(method);
                mSettingCurrentFuncIndex = OpenFunctions.Count;
                OpenFunctions.Add(method);
            }
            TtMainEditorApplication.NeedFocusPanelName = EGui.UIProxy.DockProxy.GetDockWindowName("GraphWindow", mDockKeyClass);
        }
        bool mNodePropertyShow = true;
        protected void DrawPropertyGrid()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "NodeProperty", ref mNodePropertyShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                PGMember.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        NodeGraph.UnionNodeConfigRenderer mUnionNodeConfigRenderer = new NodeGraph.UnionNodeConfigRenderer();
        bool mUnionNodeConfigShow = false;
        protected void DrawUnionNodeConfig()
        {
            if (!mUnionNodeConfigShow)
                return;
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "UnionNodeConfig", ref mUnionNodeConfigShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                mUnionNodeConfigRenderer.DrawConfigPanel();
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        public void SetConfigUnionNode(NodeGraph.IUnionNode node)
        {
            mUnionNodeConfigRenderer?.SetUnionNode(node);
            mUnionNodeConfigShow = (node != null);
        }
        EGui.TtCodeEditor mCodeEditor = new EGui.TtCodeEditor();
        bool ShowTextEditor = true;
        string TextEditorTitle = "TextEditor";
        TtMacrossMethodGraph CurrentTextoutMethod = null;
        bool mCodeEditorReadOnly = true;
        EGui.ECodeEditorViewStyle mCodeEditorViewStyle = EGui.ECodeEditorViewStyle.Dark;

        string GetCodeEditorWindowTitle()
        {
            string title = "CodeEditor";
            //if (mLastCompileResult.IsInitialized)
            //{
            //    if (mLastCompileResult.Success)
            //    {
            //        title += "(Compile Success)";
            //    }
            //    else
            //    {
            //        title += "(Compile Failed)";
            //    }
            //}
            return title;
        }

        bool mTextEditorDockInitialized = false;
        bool mReporterShowSelfOnly = true;
        uint mTextEditorDockId;
        void ApplyCodeEditorDiagnostics()
        {
            if (!mLastCompileResult.IsInitialized || mLastCompileResult.Diagnostics == null)
            {
                mCodeEditor.SetErrorMarkers(null);
                return;
            }

            var markers = new List<(int Line, string Message)>();
            for (int i = 0; i < mLastCompileResult.Diagnostics.Count; i++)
            {
                var diagnostic = mLastCompileResult.Diagnostics[i];
                if (diagnostic.Severity != CompileDiagnostic.DiagnosticSeverity.Error &&
                    diagnostic.Severity != CompileDiagnostic.DiagnosticSeverity.Warning)
                    continue;
                if (diagnostic.Line < 0)
                    continue;
                markers.Add((diagnostic.Line, diagnostic.Message));
            }
            mCodeEditor.SetErrorMarkers(markers);
        }

        unsafe void DrawCodeEditorToolbar()
        {
            var drawList = ImGuiAPI.GetWindowDrawList();
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            EGui.UIProxy.Toolbar.BeginToolbar(in drawList);
            var btSize = Vector2.Zero;

            var statusText = "Not compiled";
            var statusIcon = EGui.UIProxy.EditorIcons.InfoCircle;
            var statusColor = cfg.TextDisableColor;
            if (mLastCompileResult.IsInitialized)
            {
                statusText = mLastCompileResult.Success ? "Compile Success" : "Compile Failed";
                statusIcon = mLastCompileResult.Success ? EGui.UIProxy.EditorIcons.CheckCircle : EGui.UIProxy.EditorIcons.ErrorCircle;
                statusColor = mLastCompileResult.Success ? cfg.PassStringColor : cfg.ErrorStringColor;
            }

            // 状态徽标: 与主状态栏一致的语义色胶囊
            var barTop = EGui.UIProxy.Toolbar.RectMin.Y;
            var barH = EGui.UIProxy.Toolbar.RectMax.Y - barTop;
            var statusLabel = EGui.UIProxy.EditorIcons.WithIcon(statusIcon, TtLocalization.Tr(statusText));
            var statusSize = ImGuiAPI.CalcTextSize(statusLabel, false, -1);
            var badgeH = barH - 10.0f;
            var badgeMin = ImGuiAPI.GetCursorScreenPos();
            badgeMin.Y = barTop + (barH - badgeH) * 0.5f;
            var badgeMax = new Vector2(badgeMin.X + statusSize.X + 16.0f, badgeMin.Y + badgeH);
            drawList.AddRectFilled(in badgeMin, in badgeMax, cfg.ToolbarButtonBg, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in badgeMin, in badgeMax, cfg.BorderColor, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var statusPos = new Vector2(badgeMin.X + 8.0f, badgeMin.Y + (badgeH - statusSize.Y) * 0.5f);
            drawList.AddText(in statusPos, statusColor, statusLabel, null);
            ImGuiAPI.SetCursorScreenPos(in badgeMin);
            var badgeSize = badgeMax - badgeMin;
            ImGuiAPI.Dummy(in badgeSize);

            ImGuiAPI.SameLine(0, 10);
            var titleCur = ImGuiAPI.GetCursorScreenPos();
            ImGuiAPI.SetCursorScreenPos(new Vector2(titleCur.X, barTop + (barH - ImGuiAPI.GetTextLineHeight()) * 0.5f));
            ImGuiAPI.AlignTextToFramePadding();
            ImGuiAPI.Text(TextEditorTitle);

            ImGuiAPI.SameLine(0, 6);
            bool readOnly = mCodeEditorReadOnly;
            EGui.UIProxy.CustomButton.ToggleButton(
                readOnly ? EGui.UIProxy.EditorIcons.Lock : EGui.UIProxy.EditorIcons.Unlock,
                TtLocalization.Tr("Read Only"), in btSize, ref readOnly, "##MacrossCodeReadOnly");
            if (readOnly != mCodeEditorReadOnly)
            {
                mCodeEditorReadOnly = readOnly;
                mCodeEditor.SetReadOnly(mCodeEditorReadOnly);
            }

            ImGuiAPI.SameLine(0, 6);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Undo, TtLocalization.Tr("Undo"), in btSize, false, "##MacrossCodeUndo"))
                mCodeEditor.Undo();
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Redo, TtLocalization.Tr("Redo"), in btSize, false, "##MacrossCodeRedo"))
                mCodeEditor.Redo();
            ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToolButton(TtLocalization.Tr("Copy"), in btSize, false, "##MacrossCodeCopy"))
                mCodeEditor.Copy();
            ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToolButton(TtLocalization.Tr("Paste"), in btSize, false, "##MacrossCodePaste"))
                mCodeEditor.Paste();
            ImGuiAPI.SameLine(0, 4);
            if (EGui.UIProxy.CustomButton.ToolButton(TtLocalization.Tr("Select All"), in btSize, false, "##MacrossCodeSelectAll"))
                mCodeEditor.SelectAll();

            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);

            var comboH = ImGuiAPI.GetFrameHeight();
            var comboCur = ImGuiAPI.GetCursorScreenPos();
            ImGuiAPI.SetCursorScreenPos(new Vector2(comboCur.X, barTop + MathF.Max(0.0f, (barH - comboH) * 0.5f)));
            if (EGui.UIProxy.ComboBox.BeginCombo("##CodePalette", mCodeEditorViewStyle.ToString(), 100))
            {
                foreach (EGui.ECodeEditorViewStyle style in Enum.GetValues(typeof(EGui.ECodeEditorViewStyle)))
                {
                    var selected = style == mCodeEditorViewStyle;
                    if (ImGuiAPI.Selectable(style.ToString(), selected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                    {
                        mCodeEditorViewStyle = style;
                        mCodeEditor.SetViewStyle(style);
                    }
                }
                EGui.UIProxy.ComboBox.EndCombo();
            }
            EGui.UIProxy.Toolbar.EndToolbar();
        }

        protected unsafe void DrawTextEditor()
        {
            var sz = new Vector2(-1);
            if(mLastCompileResult.IsInitialized)
            {
                if(mLastCompileResult.Success)
                    ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.PassStringColor);
                else
                    ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.ErrorStringColor);
            }
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, GetCodeEditorWindowTitle(), ref ShowTextEditor, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if(mLastCompileResult.IsInitialized)
                ImGuiAPI.PopStyleColor(1);
            if (show)
            {
                //var winPos = ImGuiAPI.GetWindowPos();
                //var vpMin = ImGuiAPI.GetWindowContentRegionMin();
                //var vpMax = ImGuiAPI.GetWindowContentRegionMax();
                mTextEditorDockId = ImGuiAPI.GetID(AssetName.Name + DockPostName + "_TextEditor_Dockspace");

                var textWinName = "CodeText##" + mTextEditorDockId;
                var reporterWinName = "CodeReport##" + mTextEditorDockId;

                var dockSize = Vector2.Zero;
                ImGuiAPI.DockSpace(mTextEditorDockId, &dockSize, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_NoUndocking | ImGuiDockNodeFlags_.ImGuiDockNodeFlags_AutoHideTabBar, null);
                if(!mTextEditorDockInitialized)
                {
                    mTextEditorDockInitialized = true;
                    ImGuiAPI.DockBuilderRemoveNode(mTextEditorDockId);
                    ImGuiAPI.DockBuilderAddNode(mTextEditorDockId, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_NoUndocking | ImGuiDockNodeFlags_.ImGuiDockNodeFlags_AutoHideTabBar);
                    ImGuiAPI.DockBuilderSetNodePos(mTextEditorDockId, ImGuiAPI.GetCursorPos());
                    ImGuiAPI.DockBuilderSetNodeSize(mTextEditorDockId, Vector2.One);

                    var textId = mTextEditorDockId;
                    uint reportId = 0;
                    ImGuiAPI.DockBuilderSplitNode(textId, ImGuiDir.ImGuiDir_Down, 0.3f, ref reportId, ref textId);

                    ImGuiAPI.DockBuilderDockWindow(textWinName, textId);
                    ImGuiAPI.DockBuilderDockWindow(reporterWinName, reportId);
                    ImGuiAPI.DockBuilderFinish(mTextEditorDockId);
                }

                // code
                bool open = true;
                if (ImGuiAPI.Begin(textWinName, ref open, ImGuiWindowFlags_.ImGuiWindowFlags_HorizontalScrollbar | ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar))
                {
                    DrawCodeEditorToolbar();
                    mCodeEditor.Render(AssetName.Name, in Vector2.Zero, false);
                }
                ImGuiAPI.End();
                // reporter
                if(ImGuiAPI.Begin(reporterWinName, ref open, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    var reporterDrawList = ImGuiAPI.GetWindowDrawList();
                    EGui.UIProxy.Toolbar.BeginToolbar(in reporterDrawList);
                    var reporterBtSize = Vector2.Zero;
                    EGui.UIProxy.CustomButton.ToggleButton(
                        EGui.UIProxy.EditorIcons.Filter, TtLocalization.Tr("Show self only"),
                        in reporterBtSize, ref mReporterShowSelfOnly, "##MacrossReportSelfOnly");
                    EGui.UIProxy.Toolbar.EndToolbar();
                    if (ImGuiAPI.BeginChild(reporterWinName + "child", Vector2.Zero, ImGuiChildFlags_.ImGuiChildFlags_None, ImGuiWindowFlags_.ImGuiWindowFlags_HorizontalScrollbar | ImGuiWindowFlags_.ImGuiWindowFlags_NoTitleBar))
                    {
                        if (mLastCompileResult.IsInitialized)
                        {
                            var tableFlags = ImGuiTableFlags_.ImGuiTableFlags_Resizable |
                                ImGuiTableFlags_.ImGuiTableFlags_RowBg |
                                ImGuiTableFlags_.ImGuiTableFlags_BordersInnerV |
                                ImGuiTableFlags_.ImGuiTableFlags_ScrollY;
                            if (ImGuiAPI.BeginTable("MacrossDiagnostics", 4, tableFlags, in Vector2.Zero, 0.0f))
                            {
                                ImGuiAPI.TableSetupScrollFreeze(0, 1);
                                ImGuiAPI.TableSetupColumn("Type", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 76, 0);
                                ImGuiAPI.TableSetupColumn("Line", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 60, 0);
                                ImGuiAPI.TableSetupColumn("File", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 220, 0);
                                ImGuiAPI.TableSetupColumn("Message", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthStretch, 0, 0);
                                ImGuiAPI.TableHeadersRow();

                                for (int i = 0; i < mLastCompileResult.Diagnostics.Count; i++)
                                {
                                    var diagnostic = mLastCompileResult.Diagnostics[i];
                                    if(mReporterShowSelfOnly)
                                    {
                                        var source = string.IsNullOrEmpty(diagnostic.FilePath) ? diagnostic.Message : diagnostic.FilePath;
                                        if (!source.Contains(AssetName.Address, StringComparison.OrdinalIgnoreCase))
                                            continue;
                                    }
                                    switch (diagnostic.Severity)
                                    {
                                        case CompileDiagnostic.DiagnosticSeverity.Warning:
                                            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.WarningStringColor);
                                            break;
                                        case CompileDiagnostic.DiagnosticSeverity.Error:
                                            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.ErrorStringColor);
                                            break;
                                        default:
                                            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.PassStringColor);
                                            break;
                                    }

                                    ImGuiAPI.TableNextRow(ImGuiTableRowFlags_.ImGuiTableRowFlags_None, 0);
                                    ImGuiAPI.TableSetColumnIndex(0);
                                    ImGuiAPI.Text(diagnostic.Severity.ToString());
                                    ImGuiAPI.TableSetColumnIndex(1);
                                    ImGuiAPI.Text(diagnostic.Line >= 0 ? (diagnostic.Line + 1).ToString() : TtLocalization.Tr("-"));
                                    ImGuiAPI.TableSetColumnIndex(2);
                                    ImGuiAPI.Text(string.IsNullOrEmpty(diagnostic.FilePath) ? TtLocalization.Tr("-") : IO.TtFileManager.GetPureName(diagnostic.FilePath));
                                    ImGuiAPI.TableSetColumnIndex(3);
                                    ImGuiAPI.Text(diagnostic.Message);
                                    ImGuiAPI.PopStyleColor(1);

                                    if (ImGuiAPI.IsItemClicked(ImGuiMouseButton_.ImGuiMouseButton_Left) && diagnostic.Line >= 0)
                                    {
                                        mCodeEditor.SetCursorPosition(diagnostic.Line, diagnostic.Column);
                                    }
                                    EGui.UIProxy.StyleConfig.Instance.PushPopupStyle();
                                    if (ImGuiAPI.BeginPopupContextItem($"DiagContext_{i}", ImGuiPopupFlags_.ImGuiPopupFlags_MouseButtonRight))
                                    {
                                        if (ImGuiAPI.MenuItem(TtLocalization.Tr("Copy Message"), null, false, true))
                                            ImGuiAPI.SetClipboardText(diagnostic.Message);
                                        if (!string.IsNullOrEmpty(diagnostic.FilePath) && ImGuiAPI.MenuItem(TtLocalization.Tr("Copy File Path"), null, false, true))
                                            ImGuiAPI.SetClipboardText(diagnostic.FilePath);
                                        ImGuiAPI.EndPopup();
                                    }
                                    EGui.UIProxy.StyleConfig.Instance.PopPopupStyle();
                                }
                                ImGuiAPI.EndTable();
                            }
                            else if (mLastCompileResult.Diagnostics.Count == 0)
                            {
                                ImGuiAPI.TextDisabled(mLastCompileResult.Success ? TtLocalization.Tr("No diagnostics.") : TtLocalization.Tr("No compiler diagnostics captured."));
                            }
                        }
                        else
                        {
                            ImGuiAPI.TextDisabled(TtLocalization.Tr("Compile the asset to show diagnostics."));
                        }
                    }
                    ImGuiAPI.EndChild();
                }
                ImGuiAPI.End();
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        Macross.TtMacrossBreak mBreakerStore = null;
        bool mGraphWindowShow = true;
        int mSettingCurrentFuncIndex = -1;
        TtMacrossMethodGraph CurrentOpenMethod = null;
        protected unsafe void DrawGraph()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "GraphWindow", ref mGraphWindowShow, ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollbar | ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollWithMouse);
            if (show)
            {
                var vMin = ImGuiAPI.GetWindowContentRegionMin();
                var vMax = ImGuiAPI.GetWindowContentRegionMax();
                CurrentOpenMethod = null;
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_WindowBg, EGui.UIProxy.StyleConfig.Instance.SecondPanelBackground);
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_ChildBg, EGui.UIProxy.StyleConfig.Instance.SecondPanelBackground);
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_TableHeaderBg, EGui.UIProxy.StyleConfig.Instance.SecondPanelBackground);
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_TabActive, EGui.UIProxy.StyleConfig.Instance.SecondPanelBackground);
                if (ImGuiAPI.BeginTabBar("OpenFuncTab", ImGuiTabBarFlags_.ImGuiTabBarFlags_DrawSelectedOverline | ImGuiTabBarFlags_.ImGuiTabBarFlags_Reorderable))
                {
                    var itMax = ImGuiAPI.GetItemRectSize();
                    vMin.Y += itMax.Y;
                    var sz = vMax - vMin;
                    bool breakerChanged = false;
                    if (mBreakerStore != Macross.TtMacrossDebugger.Instance.CurrrentBreak)
                    {
                        mBreakerStore = Macross.TtMacrossDebugger.Instance.CurrrentBreak;
                        breakerChanged = true;
                    }
                    
                    for (int i = 0; i < OpenFunctions.Count; i++)
                    {
                        var func = OpenFunctions[i];
                        if(breakerChanged)
                        {
                            for(int linkerIdx=0; linkerIdx < func.Linkers.Count; linkerIdx++)
                            {
                                func.Linkers[linkerIdx].InDebuggerLine = false;
                            }
                            if (mBreakerStore != null)
                                func.GraphRenderer.BreakerName = mBreakerStore.BreakName;
                            else
                                func.GraphRenderer.BreakerName = "";
                        }

                        var flag = ImGuiTabItemFlags_.ImGuiTabItemFlags_None;
                        if(mSettingCurrentFuncIndex == i)
                        {
                            flag |= ImGuiTabItemFlags_.ImGuiTabItemFlags_SetSelected;
                            mSettingCurrentFuncIndex = -1;
                        }
                        bool tabItemResult = false;
                        if(func.MethodHasError())
                        {
                            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Text, EGui.UIProxy.StyleConfig.Instance.ErrorStringColor);
                            tabItemResult = ImGuiAPI.BeginTabItem("(E) " + func.DisplayName + "##" + func.KeyName, ref func.VisibleInClassGraphTables, flag);
                            ImGuiAPI.PopStyleColor(1);
                        }
                        else
                            tabItemResult = ImGuiAPI.BeginTabItem(func.DisplayName + "##" + func.KeyName, ref func.VisibleInClassGraphTables, flag);

                        if (tabItemResult)
                        {
                            CurrentOpenMethod = func;
                            DrawFunctionGraph(func, sz);

                            ImGuiAPI.EndTabItem();
                        }
                    }
                    for (int i = 0; i < OpenFunctions.Count; i++)
                    {
                        if (OpenFunctions[i].VisibleInClassGraphTables == false)
                        {
                            OpenFunctions.RemoveAt(i);
                            i--;
                        }
                    }
                    ImGuiAPI.EndTabBar();
                }
                ImGuiAPI.PopStyleColor(4);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        void DrawCurrentMethodEditModeCombo(ImDrawList drawList)
        {
            if (CurrentOpenMethod != null)
                DrawMethodEditModeCombo(CurrentOpenMethod);
        }
        void DrawMethodEditModeCombo(TtMacrossMethodGraph func)
        {
            var barTop = EGui.UIProxy.Toolbar.RectMin.Y;
            var barH = EGui.UIProxy.Toolbar.RectMax.Y - barTop;
            var comboH = ImGuiAPI.GetFrameHeight();
            var centeredY = barTop + MathF.Max(0.0f, (barH - comboH) * 0.5f);
            var cur = ImGuiAPI.GetCursorScreenPos();
            ImGuiAPI.SetCursorScreenPos(new Vector2(cur.X, centeredY));
            ImGuiAPI.AlignTextToFramePadding();
            var muted = EGui.UIProxy.StyleConfig.ToColor4(EGui.UIProxy.StyleConfig.Instance.TextSecondaryColor);
            ImGuiAPI.TextColored(in muted, TtLocalization.Tr("Mode:"));
            ImGuiAPI.SameLine(0, -1);
            var comboPos = new Vector2(ImGuiAPI.GetCursorScreenPos().X, centeredY);
            ImGuiAPI.SetCursorScreenPos(in comboPos);
            var graphLabel = TtLocalization.Tr("Graph");
            var csharpLabel = TtLocalization.Tr("CSharp");
            var modeLabel = func.MethodEditMode == TtMacrossMethodGraph.EMethodEditMode.Graph ? graphLabel : csharpLabel;
            // 宽度按当前字体(含 DPI 缩放)算: 取两个选项里较宽的文本 + 下拉箭头按钮宽 + 两侧留白.
            // 硬编码 90 在高 DPI 下比字体还窄, 预览文字被裁且下拉弹窗比框宽.
            var previewW = MathF.Max(ImGuiAPI.CalcTextSize(graphLabel, false, -1).X, ImGuiAPI.CalcTextSize(csharpLabel, false, -1).X);
            ImGuiAPI.SetNextItemWidth(previewW + ImGuiAPI.GetFrameHeight() + 12.0f);
            if (ImGuiAPI.BeginCombo("##EditMode" + func.KeyName, modeLabel, ImGuiComboFlags_.ImGuiComboFlags_None))
            {
                if (ImGuiAPI.Selectable(graphLabel, func.MethodEditMode == TtMacrossMethodGraph.EMethodEditMode.Graph, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                    func.MethodEditMode = TtMacrossMethodGraph.EMethodEditMode.Graph;
                if (ImGuiAPI.Selectable(csharpLabel, func.MethodEditMode == TtMacrossMethodGraph.EMethodEditMode.CSharp, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, in Vector2.Zero))
                    func.MethodEditMode = TtMacrossMethodGraph.EMethodEditMode.CSharp;
                ImGuiAPI.EndCombo();
            }
        }
        public unsafe void DrawFunctionGraph(TtMacrossMethodGraph func, Vector2 size)
        {
            if (func.MethodEditMode == TtMacrossMethodGraph.EMethodEditMode.CSharp)
            {
                var drawList = ImGuiAPI.GetWindowDrawList();
                EGui.UIProxy.Toolbar.BeginToolbar(in drawList);
                DrawMethodEditModeCombo(func);
                EGui.UIProxy.Toolbar.EndToolbar();
                var csharpSize = new Vector2(size.X, size.Y - EGui.UIProxy.StyleConfig.Instance.ToolbarHeight);
                // CSharp script editing mode: show full function code editor
                func.EnsureScriptEditor();
                if (ImGuiAPI.BeginChild("ScriptEditor", in csharpSize, ImGuiChildFlags_.ImGuiChildFlags_None, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    func.ScriptEditor.Render("##ScriptCode", in csharpSize, false);
                    func.SyncScriptCodeFromEditor();
                }
                ImGuiAPI.EndChild();
            }
            else
            {
                // Graph 模式下模式切换已合并进 GraphRenderer 工具栏, 不再单独占一行
                if (ImGuiAPI.BeginChild("Function", in size, ImGuiChildFlags_.ImGuiChildFlags_None, ImGuiWindowFlags_.ImGuiWindowFlags_NoMove | ImGuiWindowFlags_.ImGuiWindowFlags_NoScrollbar))
                {
                    ((TtMacrossMethodGraph)(func.GraphRenderer.Graph)).UpdateSelectPG();
                    func.GraphRenderer.OnDraw();                
                    //func.OnDraw(null, false);
                }
                ImGuiAPI.EndChild();
            }
        }
        public float LoadingPercent { get; set; } = 1.0f;
        public string ProgressText { get; set; } = "Loading";
        public async Thread.Async.TtTask<bool> OpenEditor(Editor.TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            LoadClassGraph(AssetName);
            //LoadClassGraph(RName.GetRName("UTest/class_graph.xml"));
            mEditorHistory?.Clear();
            PGMember.HistoryHost = mEditorHistory;
            await Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }

        public void OnCloseEditor()
        {

        }

        public void OnEvent(in Bricks.Input.Event e)
        {

        }
    }
}

namespace EngineNS.UnitTest
{
    [TtTest]
    public class UTest_ClassGraph
    {
        public static UTest_ClassGraph Instance = new UTest_ClassGraph();

/* 项目“Engine.Android”的未合并的更改
在此之前:
        public Bricks.CodeBuilder.MacrossNode.UMacrossEditor mClassGraph = new Bricks.CodeBuilder.MacrossNode.UMacrossEditor();
        public void UT_Draw()
在此之后:
        public Bricks.CodeBuilder.MacrossNode.TtMacrossEditor mClassGraph = new Bricks.CodeBuilder.MacrossNode.UMacrossEditor();
        public void UT_Draw()
*/
        public Bricks.CodeBuilder.MacrossNode.TtMacrossEditor mClassGraph = new Bricks.CodeBuilder.MacrossNode.TtMacrossEditor();
        public void UT_Draw()
        {
            mClassGraph.OnDraw();
        }
        public void UnitTestEntrance()
        {

        }
    }
}

namespace EngineNS.Macross
{
    public struct CompileDiagnostic
    {
        public string Id;
        public bool IsWarningAsError;
        public string Message;
        public string FilePath;
        public int Line;
        public int Column;
        public enum DiagnosticSeverity
        {
            Hidden = 0,
            Info = 1,
            Warning = 2,
            Error = 3,
        }
        public DiagnosticSeverity Severity;
    }
    public struct CompileResult
    {
        public bool Success;
        public List<CompileDiagnostic> Diagnostics = new List<CompileDiagnostic>();
        EmitResult mEmitResult;


        public bool IsInitialized
        {
            get
            {
                return (mEmitResult != null);
            }
        }

        public CompileResult()
        {

        }
        public CompileResult(EmitResult result)
        {
            mEmitResult = result;
            Success = result.Success;

            foreach(var diagnostic in result.Diagnostics)
            {
                if (diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Hidden)
                    continue;
                CompileDiagnostic newDiagnostic = new CompileDiagnostic()
                {
                    Id = diagnostic.Id,
                    IsWarningAsError = diagnostic.IsWarningAsError,
                    Message = diagnostic.ToString(),
                    Severity = (CompileDiagnostic.DiagnosticSeverity)diagnostic.Severity,
                    FilePath = "",
                    Line = -1,
                    Column = -1,
                };
                var span = diagnostic.Location.GetLineSpan();
                if (span.IsValid)
                {
                    newDiagnostic.FilePath = span.Path;
                    newDiagnostic.Line = span.StartLinePosition.Line;
                    newDiagnostic.Column = span.StartLinePosition.Character;
                }
                Diagnostics.Add(newDiagnostic);
            }
        }
    }

    public partial class TtMacrossModule
    {
        static CompileResult mLastCompileResult;
        public static CompileResult LastCompileResult
        {
            get => mLastCompileResult;
            private set
            {
                mLastCompileResult = value;
            }
        }

        public bool CompileCode(string assemblyFile, EPlatformType platformType)
        {
            bool success = false;
            TryCompileCode(assemblyFile, ref success, platformType);
            return success;
        }
        partial void TryCompileCode(string assemblyFile, ref bool success, EPlatformType platformType)
        {
            var csFilesPath = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Game);
            var projectFile = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + TtEngine.Instance.ConfigManager.GetConfig<TtEditorConfig>().GameProject;
            success = CompileGameProject(csFilesPath, projectFile, assemblyFile, platformType);
        }
        /// <summary>
        /// GameProject 工程输入求值结果（引用与编译文件清单），由 MSBuild CLI 求值：
        /// 表达式（TFM、平台、import 链）与 Compile glob 均按真实 MSBuild 语义展开。
        /// </summary>
        public sealed class TitanProjectInputs
        {
            public List<string> References = new List<string>();
            public List<string> CompileFiles = new List<string>();
        }

        /// <summary>
        /// 用 dotnet msbuild 求值工程输入：-getItem:Reference 取引用（HintPath 已含求值后的
        /// TFM/平台表达式，如 $(TitanEngineAssemblyPath) 按宿主平台选引擎 dll），
        /// -t:TitanDumpCompileInputs 把最终 Compile 清单（含 Macross 落盘文件与生成文件 glob）
        /// dump 到临时文件。生成文件须在调用前落盘，才能被 Exists 条件命中。
        /// </summary>
        public static TitanProjectInputs EvaluateProjectCompileInputs(string projectFile,
            string gameCsRoot = null, string genCodeFile = null)
        {
            projectFile = Path.GetFullPath(projectFile);
            // 指纹缓存：热编译时 csproj/props/文件集合未变则直接复用上次求值结果，不重起 dotnet 进程
            var fingerprint = ComputeInputsFingerprint(projectFile, gameCsRoot, genCodeFile);
            lock (TitanInputsCacheLock)
            {
                if (TitanInputsCache.TryGetValue(projectFile, out var cached) &&
                    cached.Fingerprint == fingerprint)
                    return cached.Inputs;
            }
            var projectPath = Path.GetDirectoryName(projectFile);
            var fileManager = TtEngine.Instance.FileManager;
            var repoRoot = fileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource);
            // msbuild 子进程需要在 TEMP 下创建 MSBuildTemp* 目录：部分宿主环境(如 IDE 沙箱启动的编辑器)
            // 继承的 %TEMP% 对子进程不可写会报 MSB1025，这里统一把临时目录指向 ERootDir.CompileIntermediate 下的可写目录。
            var msbuildTemp = Path.Combine(fileManager.GetRoot(IO.TtFileManager.ERootDir.CompileIntermediate), "msbuild_temp");
            Directory.CreateDirectory(msbuildTemp);
            var inputsFile = Path.Combine(msbuildTemp, $"titan-compile-inputs-{Guid.NewGuid():N}.txt");

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.EnvironmentVariables["TEMP"] = msbuildTemp;
            psi.EnvironmentVariables["TMP"] = msbuildTemp;
            psi.ArgumentList.Add("msbuild");
            psi.ArgumentList.Add(projectFile);
            psi.ArgumentList.Add("-t:TitanDumpCompileInputs");
            psi.ArgumentList.Add("-getItem:Reference");
            psi.ArgumentList.Add($"-p:TitanCompileInputsFile={inputsFile}");
            psi.ArgumentList.Add("-nologo");
            psi.ArgumentList.Add("-v:q");

            using (var proc = System.Diagnostics.Process.Start(psi))
            {
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                try
                {
                    if (proc.ExitCode != 0)
                    {
                        var message = $"dotnet msbuild 求值工程输入失败({proc.ExitCode}): {projectFile}\n{stderr}\n{stdout}";
                        EngineNS.Profiler.Log.WriteLine<EngineNS.Profiler.TtIOCategory>(EngineNS.Profiler.ELogTag.Error, message);
                        throw new InvalidOperationException(message);
                    }

                    var inputs = new TitanProjectInputs();
                    var jsonStart = stdout.IndexOf('{');
                    if (jsonStart < 0)
                        throw new InvalidOperationException($"dotnet msbuild 未输出 JSON: {stdout}");
                    using (var doc = System.Text.Json.JsonDocument.Parse(stdout.Substring(jsonStart)))
                    {
                        if (doc.RootElement.TryGetProperty("Items", out var items) &&
                            items.TryGetProperty("Reference", out var refs))
                        {
                            foreach (var item in refs.EnumerateArray())
                            {
                                var hintPath = item.TryGetProperty("HintPath", out var hp) ? hp.GetString() : null;
                                var identity = item.TryGetProperty("Identity", out var id) ? id.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(hintPath))
                                    inputs.References.Add(Path.GetFullPath(Path.Combine(projectPath, hintPath)));
                                else if (!string.IsNullOrWhiteSpace(identity) &&
                                    (identity.Contains('/') || identity.Contains('\\')))
                                    inputs.References.Add(Path.GetFullPath(Path.Combine(projectPath, identity)));
                                // 裸程序集名（无路径）跳过，由 Roslyn 默认引用集提供
                            }
                        }
                    }
                    if (File.Exists(inputsFile))
                    {
                        foreach (var line in File.ReadAllLines(inputsFile))
                        {
                            if (string.IsNullOrWhiteSpace(line))
                                continue;
                            inputs.CompileFiles.Add(Path.GetFullPath(Path.Combine(projectPath, line)));
                        }
                    }
                    lock (TitanInputsCacheLock)
                    {
                        TitanInputsCache[projectFile] = new TitanInputsCacheEntry { Fingerprint = fingerprint, Inputs = inputs };
                    }
                    return inputs;
                }
                finally
                {
                    if (File.Exists(inputsFile))
                        File.Delete(inputsFile);
                }
            }
        }

        sealed class TitanInputsCacheEntry
        {
            public string Fingerprint;
            public TitanProjectInputs Inputs;
        }
        static readonly object TitanInputsCacheLock = new object();
        static readonly Dictionary<string, TitanInputsCacheEntry> TitanInputsCache =
            new Dictionary<string, TitanInputsCacheEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 求值输入指纹：csproj + 工程向上到仓库根的 Directory.Build.*/global.json +
        /// 已知影响求值的引擎 props；Macross 源码只看文件集合（内容/时间变化不改变清单）；
        /// 生成文件只看存在性。任一变化即缓存失效。
        /// </summary>
        static string ComputeInputsFingerprint(string projectFile, string gameCsRoot, string genCodeFile)
        {
            var sb = new StringBuilder();
            void AppendFile(string path)
            {
                if (!File.Exists(path))
                    return;
                var fi = new FileInfo(path);
                sb.Append(path.ToUpperInvariant()).Append('|')
                  .Append(fi.LastWriteTimeUtc.Ticks).Append('|').Append(fi.Length).Append(';');
            }
            AppendFile(projectFile);
            var repoRoot = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource);
            var dir = Path.GetDirectoryName(projectFile);
            while (dir != null)
            {
                AppendFile(Path.Combine(dir, "Directory.Build.props"));
                AppendFile(Path.Combine(dir, "Directory.Build.targets"));
                AppendFile(Path.Combine(dir, "Directory.Packages.props"));
                if (string.Equals(dir, repoRoot, StringComparison.OrdinalIgnoreCase))
                    break;
                dir = Path.GetDirectoryName(dir);
            }
            AppendFile(Path.Combine(repoRoot, "global.json"));
            AppendFile(Path.Combine(repoRoot, "BuildScript", "msbuild", "TitanManagedProject.props"));
            AppendFile(Path.Combine(repoRoot, "BuildScript", "msbuild", "TitanPlatform.props"));
            AppendFile(Path.Combine(repoRoot, "BuildScript", "msbuild", "TitanFramework.props"));
            AppendFile(Path.Combine(repoRoot, "BuildScript", "common", "dependencies.json"));
            if (!string.IsNullOrEmpty(gameCsRoot) && Directory.Exists(gameCsRoot))
            {
                var files = Directory.GetFiles(gameCsRoot, "*.cs", SearchOption.AllDirectories)
                    .Select(f => f.Substring(gameCsRoot.Length).ToUpperInvariant())
                    .OrderBy(f => f, StringComparer.Ordinal);
                sb.Append("GameCS:").Append(string.Join(";", files)).Append(';');
            }
            sb.Append("GenCode:").Append(genCodeFile != null && File.Exists(genCodeFile)).Append(';');
            return sb.ToString();
        }

        public static bool CompileGameProject(string csFilesPath, string projectFile, string assemblyFile, EPlatformType platformType, bool optimize = false)
        {
            csFilesPath = EngineNS.IO.TtFileManager.GetValidDirectory(csFilesPath);
            // Game 根下的 Macross 源码仅用于生成 CreateInstance 开关；编译清单由 MSBuild glob 提供
            var csFiles = new List<string>(EngineNS.IO.TtFileManager.GetFiles(csFilesPath, "*.cs"));
            
            var createInstanceCode = $@"
namespace EngineNS.Rtti
{{
    public partial class AssemblyEntry
    {{
        public partial class GameAssemblyDesc
        {{
            public override object CreateInstance(EngineNS.RName name)
            {{
                if(name == null)
                    return null;
                var nameHash = Standart.Hash.xxHash.xxHash64.ComputeHash(name.ToString());
                switch(nameHash)
                {{";
            foreach (var csFile in csFiles)
            {
                var code = IO.TtFileManager.ReadAllText(csFile);
                if (code.StartsWith("//This is a flag, Please keep it!"))
                    continue;
                var relativeFile = EngineNS.IO.TtFileManager.GetValidFileName(csFile).Replace(csFilesPath, "");
                var name = EngineNS.IO.TtFileManager.GetBaseDirectory(relativeFile, 1).TrimEnd('/').ToLower();
                var relativePath = EngineNS.IO.TtFileManager.GetBaseDirectory(relativeFile, 2).TrimEnd('/').ToLower();
                var fileName = EngineNS.IO.TtFileManager.GetPureName(relativeFile).ToLower(); 
                var hashCode = Standart.Hash.xxHash.xxHash64.ComputeHash($"{name}:{EngineNS.RName.ERNameType.Game}");
                createInstanceCode += $@"
                case {hashCode}:
                    return new NS_{relativePath.Replace("/", ".")}.{fileName}();";
            }
            createInstanceCode += $@"
                }}
                return null;
            }}
        }}
    }}
}}";
            var projectPath = EngineNS.IO.TtFileManager.GetBaseDirectory(projectFile, 1);
            var objDir = projectPath + "obj";
            if(!EngineNS.IO.TtFileManager.DirectoryExists(objDir))
            {
                EngineNS.IO.TtFileManager.CreateDirectory(objDir);
            }
            var genCodeFileName = objDir + "/_gencode.cs";
            using (var extCodeWriter = new StreamWriter(genCodeFileName, false, System.Text.Encoding.UTF8))
            {
                extCodeWriter.Write(createInstanceCode);
            }

            // 工程输入（引用 + 编译清单，含 Game 根 Macross 源码与生成的 _gencode.cs）交由 MSBuild 求值
            var projectInputs = EvaluateProjectCompileInputs(projectFile, csFilesPath, genCodeFileName);
            List<string> arguments = new List<string>();
            foreach (var csFile in projectInputs.CompileFiles)
            {
                arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.CSFile, csFile));
                string firstLine = System.IO.File.ReadLines(csFile).First();
                if (firstLine.StartsWith(Bricks.CodeBuilder.TtMacrossAMeta.DisablePreDefineKey))
                {
                    var predefine = firstLine.Replace(Bricks.CodeBuilder.TtMacrossAMeta.DisablePreDefineKey, "").Replace("\r\n", "");
                    arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.PreprocessorSymbol, predefine));
                }
            }

            foreach (var reference in projectInputs.References)
            {
                arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.RefAssemblyFile, reference));
            }

            // 插件 dll 统一部署在 ERootDir.Plugin (binaries/Plugins/)；不能用 BinariesDir(当前工作目录，
            // 平台化后是 binaries/<tfm>/)，否则 Roslyn 引用会指向不存在的 plugins 目录。
            var pluginDir = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Plugin);
            foreach (var i in TtEngine.Instance.Config.Plugins)
            {
                var plugin = TtEngine.Instance.PluginModuleManager.GetPluginModule(i);
                if (plugin == null)
                {
                    continue;
                }
                string platform = "";
                if (plugin.PluginDescriptor.Platforms.Contains(EPlatformType.PLTF_ALL))
                {
                    platform = "All";
                }
                else
                {
                    switch (platformType)
                    {
                        case EPlatformType.PLTF_Windows:
                            platform = "Window";
                            break;
                        case EPlatformType.PLTF_Android:
                            platform = "Android";
                            break;
                        case EPlatformType.PLTF_AppleIOS:
                            platform = "iOS";
                            break;
                        case EPlatformType.PLTF_Mac:
                            platform = "Mac";
                            break;
                    }
                }
                arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(
                        EngineNS.CodeCompiler.CSharpCompiler.enCommandType.RefAssemblyFile,
                        pluginDir + $"{i}/{i}.{platform}.dll"));
            }

            // 先在 obj 内织入，显式标记不受支持时不能把未织入的 DLL 留给编辑器或发布流程。
            var staging = Directory.CreateDirectory(Path.Combine(objDir, "hotfix"));
            var stagedDll = Path.Combine(staging.FullName, Path.GetFileName(assemblyFile));
            var stagedPdb = Path.ChangeExtension(stagedDll, ".pdb");
            arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.OutputFile, stagedDll));
            arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.PdbFile, stagedPdb));
            arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.Outputkind, Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary.ToString()));
            var optimization = optimize ? Microsoft.CodeAnalysis.OptimizationLevel.Release : Microsoft.CodeAnalysis.OptimizationLevel.Debug;
            arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.OptimizationLevel, optimization.ToString()));
            arguments.Add(EngineNS.CodeCompiler.CSharpCompiler.GetCommandArguments(EngineNS.CodeCompiler.CSharpCompiler.enCommandType.AllowUnsafe, "true"));

            File.Delete(stagedPdb);
            var compiled = EngineNS.CodeCompiler.CSharpCompiler.CompilerCSharpWithArguments(arguments.ToArray());
            if (EngineNS.CodeCompiler.CSharpCompiler.LastEmitResult != null)
                LastCompileResult = new CompileResult(EngineNS.CodeCompiler.CSharpCompiler.LastEmitResult);
            if (!compiled)
                return false;

            try
            {
                EngineNS.Hotfix.TtHotfixWeaver.Weave(stagedDll);
                File.Copy(stagedPdb, Path.ChangeExtension(assemblyFile, ".tpdb"), true);
                File.Copy(stagedDll, assemblyFile, true);
                return true;
            }
            catch (Exception ex)
            {
                var result = LastCompileResult;
                result.Success = false;
                result.Diagnostics.Add(new CompileDiagnostic
                {
                    Id = "TitanHotfix", Severity = CompileDiagnostic.DiagnosticSeverity.Error,
                    Message = ex.Message, FilePath = assemblyFile, Line = -1, Column = -1
                });
                LastCompileResult = result;
                Console.Error.WriteLine(ex);
                return false;
            }
        }
    }
}
