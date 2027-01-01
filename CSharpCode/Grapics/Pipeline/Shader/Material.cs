using EngineNS.Animation.Macross.BlendTree;
using EngineNS.Bricks.CodeBuilder;
using EngineNS.Bricks.NodeGraph;
using EngineNS.GamePlay;
using EngineNS.Graphics.Pipeline.Deferred;
using EngineNS.Graphics.Pipeline.UserParameters;
using EngineNS.NxRHI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using static EngineNS.Graphics.Pipeline.Shader.TtMaterial;

namespace EngineNS.Graphics.Pipeline.Shader
{
    public class TtShaderCodeViewerAttribute : EGui.Controls.PropertyGrid.TtPGCustomValueEditorAttribute
    {
        bool mPopupOpen = false;
        string mPopupId;
        EGui.TtCodeEditor mCodeEditor;
        string mCachedCode;

        public override unsafe bool OnDraw(in EditorInfo info, out object newValue)
        {
            newValue = info.Value;
            var code = info.Value as string ?? "";
            var preview = code.Length > 60 ? code.Substring(0, 60) + "..." : code;
            if (string.IsNullOrEmpty(preview))
                preview = "(empty)";

            var buttonSize = new Vector2(-1, 0);
            if (ImGuiAPI.Button($"{preview}##{info.Name}_btn", in buttonSize))
            {
                mPopupId = $"ShaderCode: {info.Name}##popup_{info.Name}";
                mCachedCode = code;
                if (mCodeEditor == null)
                {
                    mCodeEditor = new EGui.TtCodeEditor();
                    mCodeEditor.SetLanguage("HLSL");
                    mCodeEditor.SetReadOnly(true);
                }
                mCodeEditor.SetText(mCachedCode);
                mPopupOpen = true;
                ImGuiAPI.OpenPopup(mPopupId, ImGuiPopupFlags_.ImGuiPopupFlags_None);
            }

            if (mPopupOpen)
            {
                var popupSize = new Vector2(900, 600);
                ImGuiAPI.SetNextWindowSize(in popupSize, ImGuiCond_.ImGuiCond_Appearing);
                if (ImGuiAPI.BeginPopupModal(mPopupId, ref mPopupOpen, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    var contentSize = ImGuiAPI.GetContentRegionAvail();
                    var editorSize = new Vector2(contentSize.X, contentSize.Y - 30);
                    mCodeEditor.Render("##code_viewer", in editorSize, true);

                    var closeSize = new Vector2(120, 0);
                    if (ImGuiAPI.Button(TtLocalization.Tr("Close"), in closeSize))
                    {
                        mPopupOpen = false;
                        ImGuiAPI.CloseCurrentPopup();
                    }
                    ImGuiAPI.EndPopup();
                }
            }
            return false;
        }
    }

    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Graphics.Pipeline.Shader.UMaterialAMeta@EngineCore" })]
    public partial class TtMaterialAMeta : IO.IAssetMeta
    {
        public override string TypeExt
        {
            get => TtMaterial.AssetExt;
        }
        public const string AssetTypeName = "Material";
        public override string GetAssetTypeName()
        {
            return AssetTypeName;
        }
        public override async Thread.Async.TtTask<IO.IAsset> GetAsset(params object[] args)
        {
            return await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(GetAssetName());
        }
        public override async Thread.Async.TtTask<IO.IAsset> CreateAsset(params object[] args)
        {
            return await TtEngine.Instance.GfxDevice.MaterialManager.CreateMaterial(GetAssetName());
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            //必须是TextureAsset
            return true;
        }
        public override Color4b GetBorderColor()
        {
            return TtEngine.Instance.EditorInstance.Config.MaterialBoderColor;
        }
        //public override void OnDrawSnapshot(in ImDrawList cmdlist, ref Vector2 start, ref Vector2 end)
        //{
        //    base.OnDrawSnapshot(in cmdlist, ref start, ref end);
        //    cmdlist.AddText(in start, 0xFFFFFFFF, "Mtl", null);
        //}
    }
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Graphics.Pipeline.Shader.UMaterial@EngineCore" })]
    [TtMaterial.MaterialImport]
    [IO.AssetCreateMenu(MenuName = "Graphics/Material")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public partial class TtMaterial : IO.BaseSerializer, IO.IAsset, IO.IAssetSerializedDataMigration, IShaderCodeProvider
    {
        public const string AssetExt = ".material";
        public string TypeExt { get => AssetExt; }
        public TtMaterial()
        {
            mPipelineDesc.SetDefault();
        }
        public bool IsEditingMaterial { get; set; }

        public override string ToString()
        {
            string result = $"Materai:{AssetName}";
            return result;
        }
        protected Hash160 mMaterialHash;
        [Rtti.Meta("")]
        [Browsable(false)]
        public virtual Hash160 MaterialHash
        {
            get
            {
                return mMaterialHash;
            }
            set
            {
                mMaterialHash = value;
            }
        }
        public Hash160 GetHash()
        {
            string result = DefineCode?.TextCode;
            result += SourceCode?.TextCode;
            mMaterialHash = Hash160.CreateHash160(result);
            return mMaterialHash;
        }
        internal uint mSerialId = 0;
        [Browsable(false)]
        public virtual uint SerialId
        {
            get => mSerialId;
            set
            {
                mSerialId = value;
                if (PerMaterialCBuffer != null)
                    this.UpdateCBufferVars(PerMaterialCBuffer, PerMaterialCBuffer.ShaderBinder);
            }
        }
        public class MaterialImportAttribute : IO.CommonCreateAttribute
        {
            public override async Thread.Async.TtTask DoCreate(RName dir, Rtti.TtTypeDesc type, string ext)
            {
                await base.DoCreate(dir, type, ext);

                var material = (mAsset as TtMaterial);
                material.mPipelineDesc.SetDefault();
                material.UpdateShaderCode();
            }
        }
        #region IAsset
        public virtual IO.IAssetMeta CreateAMeta()
        {
            var result = new TtMaterialAMeta();
            return result;
        }
        public virtual IO.IAssetMeta GetAMeta()
        {
            return TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName);
        }
        public virtual void UpdateAMetaReferences(IO.IAssetMeta ameta, Bricks.CodeBuilder.ShaderNode.TtMaterialGraph MaterialGraph)
        {
            ameta.RefAssetRNames.Clear();
            foreach (var i in UsedSrView)
            {
                if (i.Value == null)
                    continue;
                ameta.AddReferenceAsset(i.Value);
            }
            foreach (var i in MaterialGraph.Nodes)
            {
                var f = i as Bricks.CodeBuilder.ShaderNode.TtShadeBaseNode;
                if (f == null)
                    continue;
                f.UpdateAMetaReferences(ameta, MaterialGraph);
            }
        }
        /// <summary>
        /// 把 GraphXMLString 反序列化成一张临时图。图里的连线存的是 pin 名字符串,
        /// 所以这一步会走到加载期的兼容回退 (见 UUniformVar.FindPinOut 对 LegacyShaderName 的处理)。
        /// </summary>
        private Bricks.CodeBuilder.ShaderNode.TtMaterialGraph LoadGraphFromXMLString()
        {
            var materialGraph = new Bricks.CodeBuilder.ShaderNode.TtMaterialGraph();
            var xml = IO.TtFileManager.LoadXmlFromString(this.GraphXMLString);
            if (xml != null)
            {
                var node = xml.LastChild as System.Xml.XmlElement;
                object pThis = materialGraph;
                IO.SerializerHelper.ReadObjectMetaFields(this, node, ref pThis, null);
            }
            return materialGraph;
        }
        /// <summary>
        /// 把 GraphXMLString 按当前引擎结构重新生成一遍。SaveAssetTo 只重新生成 HLSLCode,
        /// GraphXMLString 是原样写回的 —— 意味着字段改名后旧 pin 名会一直留在资产里, 永久依赖
        /// 加载期回退。这里把回退后的 live 图重新序列化回去, 旧名就真正变成新名了。
        /// 只处理本来就有图数据的资产: 空模板材质 (GraphXMLString 为空) 不能因为迁移就被填上一张图。
        /// </summary>
        public virtual bool MigrateSerializedData()
        {
            if (string.IsNullOrEmpty(this.GraphXMLString))
                return false;

            var materialGraph = LoadGraphFromXMLString();
            var xmlDoc = new System.Xml.XmlDocument();
            var xmlRoot = xmlDoc.CreateElement("Root", xmlDoc.NamespaceURI);
            xmlDoc.AppendChild(xmlRoot);
            IO.SerializerHelper.WriteObjectMetaFields(xmlDoc, xmlRoot, materialGraph);
            this.GraphXMLString = IO.TtFileManager.GetXmlText(xmlDoc);
            return true;
        }
        [Rtti.Meta("")]
        public virtual void SaveAssetTo(RName name)
        {
            var MaterialGraph = LoadGraphFromXMLString();

            var MaterialOutput = MaterialGraph.FindFirstTypedNode<Bricks.CodeBuilder.ShaderNode.TtMaterialOutput>("Output", false);
            if (MaterialOutput == null)
            {
                MaterialOutput = Bricks.CodeBuilder.ShaderNode.TtMaterialOutput.NewNode(MaterialGraph);
                MaterialGraph.AddNode(MaterialOutput);
            }
            string code = "";
            try
            {
                GenMateralGraphCode(ref code, this, new UHLSLCodeGenerator(), MaterialGraph, MaterialOutput);
            }
            catch(Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }

            var ameta = this.GetAMeta();
            if (ameta != null)
            {
                UpdateAMetaReferences(ameta, MaterialGraph);
                ameta.SaveAMeta(this);
            }

            var typeStr = Rtti.TtTypeDesc.TypeOf(this.GetType()).TypeString;
            using (var xnd = new IO.TtXndHolder(typeStr, 0, 0))
            {
                using (var attr = xnd.NewAttribute("Material", 0, 0))
                {
                    using (var ar = attr.GetWriter(512))
                    {
                        ar.Write(this);
                    }
                    xnd.RootNode.AddAttribute(attr);
                }

                xnd.SaveXnd(name.Address);
            }
            this.SerialId++;
            name.AMeta?.AddAssetFile(name.Address);
            TtEngine.Instance.SourceControlModule.AddFile(name.Address);
        }
        public static bool ReloadXnd(TtMaterial material, TtMaterialManager manager, IO.TtXndNode node)
        {
            var attr = node.TryGetAttribute("Material");
            if (attr.NativePointer != IntPtr.Zero)
            {
                using (var ar = attr.GetReader(null))
                {
                    try
                    {
                        ar.ReadTo(material, null);
                        material.UpdateShaderCode();
                        material.SerialId++;
                    }
                    catch (Exception ex)
                    {
                        Profiler.Log.WriteException(ex);
                    }
                }
            }
            return true;
        }
        [Rtti.Meta("")]
        [RName.PGRName(ReadOnly = true)]
        [System.ComponentModel.Category("Option")]
        public RName AssetName
        {
            get;
            set;
        }
        #endregion

        [Browsable(false)]
        public virtual TtMaterial ParentMaterial
        {
            get { return this; }
            protected set { }
        }
        public virtual void GetDefines(List<KeyValuePair<string, string>> vars)
        {
        }
        public static TtMaterial LoadXnd(TtMaterialManager manager, IO.TtXndNode xndNode)
        {
            IO.ISerializer result = null;
            var attr = xndNode.TryGetAttribute("Material");
            if (attr.NativePointer != IntPtr.Zero)
            {
                using (var ar = attr.GetReader(null))
                {
                    ar.Read(out result, null);
                }
            }

            var material = result as TtMaterial;
            if (material != null)
            {
                var MaterialGraph = new Bricks.CodeBuilder.ShaderNode.TtMaterialGraph();
                var xml = IO.TtFileManager.LoadXmlFromString(material.GraphXMLString);
                if (xml != null)
                {
                    var node = xml.LastChild as System.Xml.XmlElement;
                    var thisTypeStr = node.GetAttribute("Type");
                    var typeDesc = Rtti.TtTypeDesc.TypeOf(thisTypeStr);
                    object pThis = MaterialGraph;
                    IO.SerializerHelper.ReadObjectMetaFields(material, node, ref pThis, null);

                    foreach (var i in MaterialGraph.Nodes)
                    {
                        var cb = i as Bricks.CodeBuilder.ShaderNode.Control.TtCallCBufferParameterNode;
                        if (cb != null)
                        {
                            if (material.CBufferNodes == null)
                            {
                                material.CBufferNodes = new List<Bricks.CodeBuilder.ShaderNode.Control.TtCallCBufferParameterNode>();
                            }
                            material.CBufferNodes.Add(cb);
                        }
                        if (i is Bricks.CodeBuilder.ShaderNode.Control.ShadowMaskSampleNode)
                        {
                            material.UseShadowMaskSample = true;
                        }
                        var materialOutput = i as Bricks.CodeBuilder.ShaderNode.TtMaterialOutput;
                        if (materialOutput != null)
                        {
                            material.HasShadowMaskOutput = materialOutput.IsFieldPinLinked("ShadowMask");
                        }
                    }
                }

                // 图解析回填 HasShadowMaskOutput 之后再生成代码, 保证 MTL_USE_SHADOWMASK 宏与图一致
                material.UpdateShaderCode();
                return material;
            }
            return null;
        }
        public List<Bricks.CodeBuilder.ShaderNode.Control.TtCallCBufferParameterNode> CBufferNodes = null;
        public virtual void OnDrawCall(Mesh.TtRenderMesh.TtAtom atom, NxRHI.TtGraphicDraw drawcall, Graphics.Pipeline.TtRenderPolicy policy)
        {
            // 材质图里有 IsVirtual 纹理 (用了 SVT_Sample 节点): 先绑页表/池/采样器/feedback 全局资源。
            // 不用的材质跳过, 不做多余的 binder 查找。
            if (mUsedSvtTextures.Count > 0)
            {
                // texId 会随流式进出/注销变化: 版本号变了才重写 CB (按名字扫表不便宜)
                var svt = TtEngine.Instance.SvtManager;
                if (svt != null && mSvtTexIdSerial != svt.TexIdSerial)
                {
                    mSvtTexIdSerial = svt.TexIdSerial;
                    UpdateSvtTextureUniforms();
                }
                Bricks.VirtualTexture.TtSvtMaterialBinding.Bind(drawcall, policy);
            }

            if (CBufferNodes == null)
                return;

            foreach (var i in CBufferNodes)
            {
                i.OnDrawCall(atom, i.CBufferParameter, drawcall, policy);
            }
        }
        public static void GenMateralGraphCode(ref string code, TtMaterial Material, UHLSLCodeGenerator mHLSLCodeGen, 
            Bricks.CodeBuilder.ShaderNode.TtMaterialGraph MaterialGraph, 
            Bricks.CodeBuilder.ShaderNode.TtMaterialOutput MaterialOutput)
        {
            var codeText = new TtCodeText(code);
            GenMateralGraphCode(codeText, Material, mHLSLCodeGen, MaterialGraph, MaterialOutput);
            code = codeText.ToString();
        }
        public static void GenMateralGraphCode(TtCodeText code, TtMaterial Material, UHLSLCodeGenerator mHLSLCodeGen, 
            Bricks.CodeBuilder.ShaderNode.TtMaterialGraph MaterialGraph, 
            Bricks.CodeBuilder.ShaderNode.TtMaterialOutput MaterialOutput)
        {
            foreach (var i in MaterialGraph.Nodes)
            {
                var f = i as Bricks.CodeBuilder.ShaderNode.Control.TtCallMaterialFunctionNode;
                if (f != null)
                {
                    f.MaterialFunction.WriteRefHLSLCode(code);
                }

                var cb = i as Bricks.CodeBuilder.ShaderNode.Control.TtCallCBufferParameterNode;
                if (cb != null)
                {
                    cb.CBufferParameter.WriteRefHLSLCode(code);
                }
            }

            Material.UsedSrView.Clear();
            Material.UsedSvtTextures.Clear();
            Material.UsedUniformVars.Clear();
            Material.UsedSamplerStates.Clear();
            Material.UseShadowMaskSample = false;
            foreach (var i in MaterialGraph.Nodes)
            {
                if (i is Bricks.CodeBuilder.ShaderNode.Control.ShadowMaskSampleNode)
                    Material.UseShadowMaskSample = true;
            }
            Material.HasShadowMaskOutput = MaterialOutput != null && MaterialOutput.IsFieldPinLinked("ShadowMask");

            try
            {
                var MaterialClass = new TtClassDeclaration();

                var gen = mHLSLCodeGen.GetCodeObjectGen(Rtti.TtTypeDescGetter<TtMethodDeclaration>.TypeDesc);
                BuildCodeStatementsData data = new BuildCodeStatementsData()
                {
                    ClassDec = MaterialClass,
                    NodeGraph = MaterialGraph,
                    UserData = Material,
                    CodeGen = mHLSLCodeGen,
                };
                MaterialOutput.BuildStatements(null, ref data);
                var incGen = mHLSLCodeGen.GetCodeObjectGen(Rtti.TtTypeDescGetter<TtIncludeDeclaration>.TypeDesc);
                TtCodeGeneratorData genData = new TtCodeGeneratorData()
                {
                    Method = null,
                    CodeGen = mHLSLCodeGen,
                    UserData = Material,
                };
                Material.IncludeFiles.Clear();
                foreach (var i in MaterialClass.PreIncludeHeads)
                {
                    incGen.GenCodes(i, code, ref genData);
                    Material.IncludeFiles.Add(i.FilePath);
                }
                genData = new TtCodeGeneratorData()
                {
                    Method = MaterialOutput.VSFunction,
                    CodeGen = mHLSLCodeGen,
                    UserData = Material,
                };
                gen.GenCodes(MaterialOutput.VSFunction, code, ref genData);
                genData = new TtCodeGeneratorData()
                {
                    Method = MaterialOutput.PSFunction,
                    CodeGen = mHLSLCodeGen,
                    UserData = Material,
                };
                gen.GenCodes(MaterialOutput.PSFunction, code, ref genData);

                Material.HLSLCode = code.ToString();
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
            Material.VSNeedStreams = MaterialOutput.GetVSNeedStreams();
            Material.PSNeedInputs = MaterialOutput.GetPSNeedInputs();

            if (Material.NormalMode == Graphics.Pipeline.Shader.TtMaterial.ENormalMode.NormalMap)
            {
                if (Material.VSNeedStreams.Contains(NxRHI.EVertexStreamType.VST_Normal) == false)
                    Material.VSNeedStreams.Add(NxRHI.EVertexStreamType.VST_Normal);
                if (Material.VSNeedStreams.Contains(NxRHI.EVertexStreamType.VST_Tangent) == false)
                    Material.VSNeedStreams.Add(NxRHI.EVertexStreamType.VST_Tangent);

                if (Material.PSNeedInputs.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal) == false)
                    Material.PSNeedInputs.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal);
                if (Material.PSNeedInputs.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Tangent) == false)
                    Material.PSNeedInputs.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Tangent);
            }
            else if (Material.NormalMode == Graphics.Pipeline.Shader.TtMaterial.ENormalMode.Normal)
            {
                if (Material.VSNeedStreams.Contains(NxRHI.EVertexStreamType.VST_Normal) == false)
                    Material.VSNeedStreams.Add(NxRHI.EVertexStreamType.VST_Normal);
                if (Material.PSNeedInputs.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal) == false)
                    Material.PSNeedInputs.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal);
            }
            Material.UpdateShaderCode();
        }
        #region Render Option
        [Flags]
        public enum InnerFlags : UInt32
        {
            Deprecated = 0,
        }
        public enum ELightingMode : uint
        {
            Deprecated = 0,
        }
        public enum ENormalMode
        {
            Normal,
            NormalMap,
            NormalMapRGB,
            NormalNone,
        }
        ENormalMode mNormalMode = ENormalMode.NormalMap;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual ENormalMode NormalMode
        {
            get => mNormalMode;
            set
            {
                mNormalMode = value;
            }
        }
        /// <summary>
        /// 贴花材质写哪几张 GBuffer RT (仅 <see cref="ERenderLayer.RL_Decal"/> 材质有意义)。
        /// 决定贴花 pass 的 PSO 写掩码与 shader 变体 (ENV_DECAL_WRITE_NORMAL),
        /// 对应 UE 的 DecalBlendMode。修改后需重新保存材质 (走 UpdateShaderCode →
        /// MaterialHash 变化 → effect 自动 Refresh 的既有链路)。
        /// </summary>
        public enum EDecalMode : uint
        {
            /// <summary>缺省。只写 rt0 (base color) + rt2 (R/M/S), 两张都开硬件 alpha 混合, 不碰法线。</summary>
            ColorAndMaterial = 0,
            /// <summary>
            /// 额外写 rt1 (法线)。rt1 上硬件混合关闭 (八面体编码不能线性混合),
            /// 淡出改为世界空间 lerp(baseNormal, decalNormal, w) 烤进法线值本身。
            /// 需要材质 NormalMode 提供法线 (NormalMap/Normal), 否则自动降级为 ColorAndMaterial。
            /// </summary>
            WithNormal,
        }
        EDecalMode mDecalMode = EDecalMode.ColorAndMaterial;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual EDecalMode DecalMode
        {
            get => mDecalMode;
            set
            {
                mDecalMode = value;
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsFlowMapTangent { get; set; } = false;
        protected ERenderLayer mRenderLayer = ERenderLayer.RL_Opaque;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual unsafe ERenderLayer RenderLayer
        {
            get => mRenderLayer;
            set
            {
                mRenderLayer = value;
                if (mRenderLayer == ERenderLayer.RL_Translucent ||
                    mRenderLayer == ERenderLayer.RL_PostTranslucent ||
                    mRenderLayer == ERenderLayer.RL_TranslucentGizmos)
                {
                    mPipelineDesc.m_Blend.RenderTarget[0].BlendEnable = 1;
                }
                else
                {
                    mPipelineDesc.m_Blend.RenderTarget[0].BlendEnable = 0;
                }
                SerialId++;
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual bool AlphaTest
        {
            get;
            set;
        } = true;

        // 材质图里含全自动 ShadowMask 采样节点时自动置位 (GenMateralGraphCode / LoadXnd),
        // 渲染提交阶段据此自动绑定场景 lightmap 图集与每子网格/实例 UV 仿射 (cbLightmap)
        bool mUseShadowMaskSample = false;
        [Rtti.Meta("")]
        [Browsable(false)]
        public bool UseShadowMaskSample
        {
            get => mUseShadowMaskSample;
            set => mUseShadowMaskSample = value;
        }

        // 材质图 Output 的 ShadowMask 输入 pin 是否连线 (GenMateralGraphCode / LoadXnd 自动维护),
        // UpdateShaderCode 据此生成 MTL_USE_SHADOWMASK 宏, base pass 未连线时整段裁掉 ShadowMask 位写入
        bool mHasShadowMaskOutput = false;
        [Rtti.Meta("")]
        [Browsable(false)]
        public virtual bool HasShadowMaskOutput
        {
            get => mHasShadowMaskOutput;
            set => mHasShadowMaskOutput = value;
        }

        [Flags]
        [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "ERenderFlags")]
        public enum ERenderFlags : uint
        {
            None = 0,
            // bit0~2: LightChannels (contiguous 3-bit mask matching ELightChannels)
            LightChannel0 = (1 << 0),
            LightChannel1 = (1 << 1),
            LightChannel2 = (1 << 2),
            LightChannelMask = LightChannel0 | LightChannel1 | LightChannel2,
            // bit3~5: shadow flags (merged into GBuffer at encode time)
            AcceptShadow = (1 << 3),
            // ShadowMask: baked shadow mask 标记（rt3.b 的 RenderFlags_10Bit），解码端用 GBuffer.IsShadowMask() 读取
            ShadowMask = (1 << 4),
            // ShadowMaskValid: 材质图 Output 连了 ShadowMask pin (MTL_USE_SHADOWMASK) 时由 base pass 置位，
            // 用于区分"烘焙暗部 (有效但 ShadowMask 位=0)"与"没连 ShadowMask 的普通材质 (数据无效)"
            ShadowMaskValid = (1 << 5),
            // bit6~9: ShadingMode (4 bits, use EShadingMode enum)
            ShadingModeMask = 0x03C0, // (0xF << 6)
            ShadingModeMaskShift = 6,
        }

        [Flags]
        public enum ELightChannels : uint
        {
            None = 0,
            Channel0 = 1 << 0,
            Channel1 = 1 << 1,
            Channel2 = 1 << 2,
            All = Channel0 | Channel1 | Channel2,
        }

        public static ERenderFlags LightChannelsToRenderFlags(ELightChannels channels)
        {
            return (ERenderFlags)((uint)channels & (uint)ERenderFlags.LightChannelMask);
        }

        public static ELightChannels RenderFlagsToLightChannels(ERenderFlags flags)
        {
            return (ELightChannels)((uint)flags & (uint)ERenderFlags.LightChannelMask);
        }

        [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "EShadingMode")]
        public enum EShadingMode : uint
        {
            PBR = 0,
            Subsurface = 1,
            Hair = 2,
            // NPR (cel / anime). ShadingMode is a runtime G-Buffer flag: the Toon branch in
            // DeferredDirLighting.cginc is ALWAYS compiled, never gated by a permutation,
            // otherwise EncodeGBuffer and the lighting decode would disagree per-material.
            Toon = 3,
            Unlit = 15,
        }

        private const int ShadingModeBitOffset = 6;

        private ERenderFlags mRenderFlags = ERenderFlags.None;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual ERenderFlags RenderFlags { get => mRenderFlags; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual EShadingMode ShadingMode
        {
            get
            {
                return (EShadingMode)(((uint)mRenderFlags & (uint)ERenderFlags.ShadingModeMask) >> ShadingModeBitOffset);
            }
            set
            {
                var newFlags = (ERenderFlags)(((uint)mRenderFlags & ~(uint)ERenderFlags.ShadingModeMask)
                    | (((uint)value << ShadingModeBitOffset) & (uint)ERenderFlags.ShadingModeMask));
                if (mRenderFlags == newFlags)
                    return;
                mRenderFlags = newFlags;

                // ShadingMode 会被写进 MTL_SHADINGMODE 宏 (见 UpdateShaderCode), base pass 据此
                // 静态裁剪 G-Buffer 打包与语义字段赋值。必须立刻重建 SourceCode, 否则
                // effect 的 MaterialHash 与宏不同步: hash 不变则不重建(仍按旧模式), hash 变了
                // 但宏还是旧值则更糟(编译出旧模式的打包却写新 ShadingMode 到 rt3.b)。
                UpdateShaderCode();
            }
        }
        #endregion

        [Rtti.Meta("")]
        public List<string> UserDefines { get; set; } = new List<string>();
        internal virtual void UpdateShaderCode()
        {
            var codeBuilder = new Bricks.CodeBuilder.UHLSLCodeGenerator();
            var sourceCode = new TtCodeText();
            codeBuilder.AddLine($"#ifndef _Material_H_", sourceCode);
            codeBuilder.AddLine($"#define _Material_H_", sourceCode);

            foreach (var i in this.UsedSrView)
            {
                codeBuilder.AddLine($"{i.ShaderType} {i.Name} DX_AUTOBIND;", sourceCode);
            }

            foreach (var i in this.UsedSamplerStates)
            {
                codeBuilder.AddLine($"SamplerState {i.Name} DX_AUTOBIND;", sourceCode);
            }

            //Defines.AddDefine("USE_VS_UV", "1");
            //Defines.AddDefine("USE_VS_Color", "1");
            foreach (var i in IncludeFiles)
            {
                var incCode = EngineNS.Editor.ShaderCompiler.TtHLSLCompiler.GetIncludeCode(i);
                if (incCode.IsValidPointer)
                {
                    var t = UniHash32.XXHash(incCode.GetSourceCode());
                    sourceCode += $"//{i}:{t}\r\n";
                }
            }

            {
                sourceCode += this.HLSLCode;
                //codeBuilder.AppendCode(this.HLSLCode, false, true);
                if (sourceCode.IndexOf("DO_VS_MATERIAL_IMPL") < 0)
                {
                    codeBuilder.AddLine("void DO_VS_MATERIAL_IMPL(in PS_INPUT input, inout MTL_OUTPUT mtl)", sourceCode);
                    codeBuilder.PushSegment(sourceCode);
                    codeBuilder.PopSegment(sourceCode);
                }
            }

            codeBuilder.AddLine("#undef DO_VS_MATERIAL", sourceCode);
            codeBuilder.AddLine("#define DO_VS_MATERIAL DO_VS_MATERIAL_IMPL", sourceCode);
            codeBuilder.AddLine("#undef DO_PS_MATERIAL", sourceCode);
            codeBuilder.AddLine("#define DO_PS_MATERIAL DO_PS_MATERIAL_IMPL", sourceCode);

            //if (Is64bitVColorAlpha)
            //    codeBuilder.AddLine("#define MTL_ID_64BITVCOLORALPHA 1", sourceCode);
            //else
            //    codeBuilder.AddLine("#define MTL_ID_64BITVCOLORALPHA 0", sourceCode);

            codeBuilder.AddLine($"#define MTL_RENDERFLAGS {(uint)mRenderFlags}", sourceCode);

            //codeBuilder.AddLine($"#define MTL_LightingMode {nameof(ELightingMode)}_{System.Enum.GetName(LightingMode)}", sourceCode);
            switch (NormalMode)
            {
                case ENormalMode.Normal:
                    codeBuilder.AddLine("#define MTL_NORMAL_MODE MTL_NORMAL", sourceCode);
                    break;
                case ENormalMode.NormalMap:
                    codeBuilder.AddLine("#define MTL_NORMAL_MODE MTL_NORMALMAP", sourceCode);
                    break;
                case ENormalMode.NormalMapRGB:
                    codeBuilder.AddLine("#define MTL_NORMAL_MODE MTL_NORMALMAP_RGB", sourceCode);
                    break;
                case ENormalMode.NormalNone:
                default:
                    codeBuilder.AddLine("#define MTL_NORMAL_MODE MTL_NORMALNONE", sourceCode);
                    break;
            }

            // ShadingMode 是材质级常量: 同一个 drawcall 内不会变化, 因此直接编成宏,
            // 让 base pass 的 G-Buffer 打包 (DeferredCommon.cginc/EncodeGBuffer) 静态分派。
            // 未选中模式的分支及喂给它的语义字段赋值会被整体 DCE (GBuffer 是 local)。
            // 解码端 (DeferredDirLighting) 必须保持运行期分派 —— 它一次处理全屏所有材质,
            // 无法按材质特化, 所以不读这个宏。
            codeBuilder.AddLine($"#define MTL_SHADINGMODE {(uint)ShadingMode}", sourceCode);

            // 只有材质图 Output 的 ShadowMask pin 真正连线时才生成: base pass 据此把
            // 读取 mtl.mShadowMask 与写入 rt3.b 的 ERenderFlags_ShadowMask 位整段裁掉
            if (HasShadowMaskOutput)
            {
                codeBuilder.AddLine("#define MTL_USE_SHADOWMASK 1", sourceCode);
            }

            // 贴花材质域: 生成 shader 变体开关。非 RL_Decal 材质不注入,
            // DecalPS.cginc 里的 #ifndef 兜底为 0 (等效 ColorAndMaterial)。
            // 材质没有法线手段 (NormalNone) 时强制降级, 避免写出全零法线。
            if (mRenderLayer == ERenderLayer.RL_Decal)
            {
                var writeNormal = (mDecalMode == EDecalMode.WithNormal && mNormalMode != ENormalMode.NormalNone) ? 1 : 0;
                codeBuilder.AddLine($"#define ENV_DECAL_WRITE_NORMAL {writeNormal}", sourceCode);
            }

            if (IsFlowMapTangent)
            {
                codeBuilder.AddLine("#define MTL_FLOWMAP_TANGENT 1", sourceCode);
            }

            if (AlphaTest)
            {
                codeBuilder.AddLine("#define ALPHA_TEST", sourceCode);
            }

            if (UserDefines != null)
            {
                foreach (var i in UserDefines)
                {
                    codeBuilder.AddLine($"#define {i}", sourceCode);
                }
            }

            codeBuilder.AddLine("#endif//_Material_H_", sourceCode);
            var sourceCodeStr = sourceCode.ToString();
            if (SourceCode.TextCode.ToString() != sourceCodeStr)
            {
                this.SerialId++;
                SourceCode.TextCode = sourceCodeStr;
            }

            string uniformVarsCode = "";
            foreach (var i in this.UsedUniformVars)
            {
                if (i.VarType == "float4")
                {
                    uniformVarsCode += $"{i.VarType} {i.Name} = float4({i.Value});";
                }
                else if(i.VarType == "float3")
                {
                    uniformVarsCode += $"{i.VarType} {i.Name} = float3({i.Value});";
                }
                else if (i.VarType == "float2")
                {
                    uniformVarsCode += $"{i.VarType} {i.Name} = float2({i.Value});";
                }
                else if (i.VarType == "float1" || i.VarType == "float")
                {
                    uniformVarsCode += $"{i.VarType} {i.Name} = {i.Value};";
                }
                else if (i.VarType == "uint")
                {
                    uniformVarsCode += $"uint {i.Name} = {i.Value};";
                }
                else if (i.VarType == "int")
                {
                    uniformVarsCode += $"int {i.Name} = {i.Value};";
                }
            }

            if (DefineCode.TextCode != uniformVarsCode)
            {
                this.SerialId++;
                DefineCode.TextCode = uniformVarsCode;
            }

            mPerMaterialCBuffer = null;

            mMaterialHash = GetHash();
        }
        public NxRHI.TtShaderCode DefineCode { get; } = new NxRHI.TtShaderCode();
        public NxRHI.TtShaderCode SourceCode { get; } = new NxRHI.TtShaderCode();
        [TtShaderCodeViewer]
        [System.ComponentModel.Category("Option")]
        public string DefineCodeText
        {
            get
            {
                return DefineCode.TextCode;
            }
        }
        [TtShaderCodeViewer]
        [System.ComponentModel.Category("Option")]
        public string SourceCodeText
        {
            get
            {
                return SourceCode.TextCode;
            }
        }
        public NxRHI.TtShaderDefinitions Defines { get; } = new NxRHI.TtShaderDefinitions();

        public EngineNS.NxRHI.EVertexStreamType[] GetVSNeedStreams()
        {
            if(VSNeedStreams == null)
            {
                return new EngineNS.NxRHI.EVertexStreamType[] {
                    EngineNS.NxRHI.EVertexStreamType.VST_Position,
                    EngineNS.NxRHI.EVertexStreamType.VST_Normal,
                    EngineNS.NxRHI.EVertexStreamType.VST_UV,
                };
            }
            else
            {
                var result = new List<NxRHI.EVertexStreamType>(VSNeedStreams);
                if (mNormalMode == ENormalMode.NormalMap)
                {
                    if (result.Contains(NxRHI.EVertexStreamType.VST_Normal) == false)
                        result.Add(NxRHI.EVertexStreamType.VST_Normal);
                    if (result.Contains(NxRHI.EVertexStreamType.VST_Tangent) == false)
                        result.Add(NxRHI.EVertexStreamType.VST_Tangent);
                }
                else if (mNormalMode == ENormalMode.Normal)
                {
                    if (result.Contains(NxRHI.EVertexStreamType.VST_Normal) == false)
                        result.Add(NxRHI.EVertexStreamType.VST_Normal);
                }
                return result.ToArray();
            }
        }
        public EPixelShaderInput[] GetPSNeedInputs()
        {
            if (PSNeedInputs == null)
            {
                return new EPixelShaderInput[] {
                    EPixelShaderInput.PST_Position,
                    EPixelShaderInput.PST_Normal,
                    EPixelShaderInput.PST_Color,
                    EPixelShaderInput.PST_UV,
                    EPixelShaderInput.PST_WorldPos,
                    EPixelShaderInput.PST_Tangent,
                    EPixelShaderInput.PST_ExtraUV,
                    EPixelShaderInput.PST_Custom0,
                    EPixelShaderInput.PST_Custom1,
                    EPixelShaderInput.PST_Custom2,
                    EPixelShaderInput.PST_Custom3,
                    EPixelShaderInput.PST_Custom4,
                    EPixelShaderInput.PST_F4_1,
                    EPixelShaderInput.PST_F4_2,
                    EPixelShaderInput.PST_F4_3,
                    EPixelShaderInput.PST_SpecialData,
                    EPixelShaderInput.PST_InstanceID,
                 };
            }
            else
            {
                var result = new List<Graphics.Pipeline.Shader.EPixelShaderInput>(PSNeedInputs);
                if (mNormalMode == ENormalMode.NormalMap)
                {
                    if (result.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal) == false)
                        result.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal);
                    if (result.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Tangent) == false)
                        result.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Tangent);
                }
                else if (mNormalMode == ENormalMode.Normal)
                {
                    if (result.Contains(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal) == false)
                        result.Add(Graphics.Pipeline.Shader.EPixelShaderInput.PST_Normal);
                }
                return result.ToArray();
            }
        }

        #region Data

        #region Code&Graph
        [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
        [Browsable(false)]
        public string GraphXMLString
        {
            get;
            set;
        }
        string mHLSLCode;
        [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
        [Browsable(false)]
        public string HLSLCode
        {
            get => mHLSLCode;
            set
            {
                mHLSLCode = value;
                MaterialHash = GetHash();
            }
        }
        [Rtti.Meta("",Flags = Rtti.MetaAttribute.EMetaFlags.DiscardWhenCooked)]
        public List<string> IncludeFiles { get; set; } = new List<string>();
        [Rtti.Meta("")]
        public List<EngineNS.NxRHI.EVertexStreamType> VSNeedStreams
        {
            get;
            set;
        } = null;        
        [Rtti.Meta("")]
        public List<Graphics.Pipeline.Shader.EPixelShaderInput> PSNeedInputs 
        { 
            get; 
            set;
        } = null;
        #endregion
        #region Texture
        [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Graphics.Pipeline.Shader.UMaterial.NameRNamePair@EngineCore" })]
        [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
        public class NameRNamePair : IO.BaseSerializer
        {
            public override void OnPreRead(object tagObject, object hostObject, bool fromXml)
            {
                HostMaterial = hostObject as TtMaterial;
            }
            TtMaterial HostMaterial;
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            [ReadOnly(true)]
            public string Name { get; set; }
            RName mValue;
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
            public RName Value
            {
                get => mValue;
                set
                {
                    mValue = value;
                    if (HostMaterial != null)
                        HostMaterial.SerialId++;
                }
            }
            [Rtti.Meta("")]
            public string ShaderType { get; set; } = "Texture2D";
            /// <summary>
            /// 是否为动态 SRV（运行时由 TtDynamicSrvRegistry 提供，而非静态纹理资产）
            /// </summary>
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            public bool IsDynamic { get; set; } = false;
            /// <summary>
            /// 动态 SRV 在 TtDynamicSrvRegistry 中的注册名（仅 IsDynamic=true 时有效）
            /// </summary>
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            public string DynamicSrvName { get; set; }
            public NameRNamePair Clone(TtMaterial mtl)
            {
                var result = new NameRNamePair();
                result.HostMaterial = mtl;
                result.Name = Name;
                result.mValue = mValue;
                result.IsDynamic = IsDynamic;
                result.DynamicSrvName = DynamicSrvName;
                return result;
            }
            public object SrvObject { get; set; } = null;
        }
        protected List<NameRNamePair> mUsedSrView = new List<NameRNamePair>();
        [Rtti.Meta("",NameAlias = new string[] { "UsedRSView" })]
        [System.ComponentModel.Category("Variable")]
        public List<NameRNamePair> UsedSrView { get => mUsedSrView; }
        /// <summary>
        /// 材质图里标了 IsVirtual 的 Var.Texture2D: Name = cbPerMaterial 的 texId 字段名,
        /// Value = 纹理资产名。texId 是运行期分配的, 每帧按资产查 SvtManager 回填该字段。
        /// </summary>
        protected List<NameRNamePair> mUsedSvtTextures = new List<NameRNamePair>();
        /// <summary>上次回填 texId 时的 SvtManager.TexIdSerial; 相等就跳过重写 CB</summary>
        uint mSvtTexIdSerial = uint.MaxValue;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Variable")]
        public List<NameRNamePair> UsedSvtTextures { get => mUsedSvtTextures; }
        public NameRNamePair FindSRV(string name)
        {
            foreach (var i in mUsedSrView)
            {
                if (i.Name == name)
                    return i;
            }
            return null;
        }
        public int NumOfSRV
        {
            get
            {
                return UsedSrView.Count;
            }
        }
        public string GetNameOfSRV(int index)
        {
            if (index < 0 || index >= UsedSrView.Count)
                return null;
            return UsedSrView[index]?.Name;
        }
        public virtual async Thread.Async.TtTask<NxRHI.TtSrView> GetSRV(int index)
        {
            var entry = UsedSrView[index];
            // 动态 SRV: 每帧从注册表实时查找（不缓存，因为 ping-pong 纹理会变）
            if (entry.IsDynamic)
                return TtEngine.Instance.GfxDevice.DynamicSrvRegistry.Find(entry.DynamicSrvName);
            var srv = entry.SrvObject as NxRHI.TtSrView;
            if (srv != null)
                return srv;
            if (entry.Value == null)
                return null;
            entry.SrvObject = await entry.Value.GetAsset<NxRHI.TtSrView>();
            return entry.SrvObject as NxRHI.TtSrView;
        }
        public NxRHI.TtSrView TryGetSRV(int index)
        {
            var entry = UsedSrView[index];
            // 动态 SRV: 每帧从注册表实时查找
            if (entry.IsDynamic)
                return TtEngine.Instance.GfxDevice.DynamicSrvRegistry.Find(entry.DynamicSrvName);
            var srv = entry.SrvObject as NxRHI.TtSrView;
            if (srv != null)
                return srv;
            entry.SrvObject = TtEngine.Instance.GfxDevice.TextureManager.TryGetTexture(entry.Value);
            return entry.SrvObject as NxRHI.TtSrView;
        }
        #endregion
        #region Sampler
        [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Graphics.Pipeline.Shader.UMaterial.NameSamplerStateDescPair@EngineCore" })]
        [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
        public class NameSamplerStateDescPair : IO.BaseSerializer
        {
            public NameSamplerStateDescPair()
            {
                mValue.SetDefault();
            }
            public override void OnPreRead(object tagObject, object hostObject, bool fromXml)
            {
                HostMaterial = hostObject as TtMaterial;
            }
            TtMaterial HostMaterial;
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            [ReadOnly(true)]
            public string Name { get; set; }
            internal NxRHI.FSamplerDesc mValue;
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            public NxRHI.FSamplerDesc Value
            {
                get => mValue;
                set
                {
                    mValue = value;
                    if (HostMaterial != null)
                        HostMaterial.SerialId++;
                }
            }
            public NameSamplerStateDescPair Clone(TtMaterial mtl)
            {
                var result = new NameSamplerStateDescPair();
                result.HostMaterial = mtl;
                result.Name = Name;
                result.mValue = mValue;
                return result;
            }
        }
        protected List<NameSamplerStateDescPair> mUsedSamplerStates = new List<NameSamplerStateDescPair>();
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Variable")]
        public List<NameSamplerStateDescPair> UsedSamplerStates { 
            get => mUsedSamplerStates; 
            set => mUsedSamplerStates = value; }
        public int NumOfSampler
        {
            get
            {
                return mUsedSamplerStates.Count;
            }
        }
        public string GetNameOfSampler(int index)
        {
            if (index < 0 || index >= mUsedSamplerStates.Count)
                return null;
            return mUsedSamplerStates[index].Name;
        }
        public NxRHI.TtSampler GetSampler(int index)
        {
            if (mUsedSamplerStates[index].mValue.m_AddressU == 0)
            {
                mUsedSamplerStates[index].mValue.SetDefault();
            }
            //if (mUsedSamplerStates[index].mValue.m_AddressV == 0)
            //{
            //    mUsedSamplerStates[index].mValue.m_AddressV = EAddressMode.ADM_WRAP;
            //}
            //if (mUsedSamplerStates[index].mValue.m_AddressW == 0)
            //{
            //    mUsedSamplerStates[index].mValue.m_AddressW = EAddressMode.ADM_WRAP;
            //}
            return TtEngine.Instance.GfxDevice.SamplerStateManager.GetPipelineState(TtEngine.Instance.GfxDevice.RenderContext, in mUsedSamplerStates[index].mValue);
        }
        public NameSamplerStateDescPair FindSampler(string name)
        {
            foreach (var i in mUsedSamplerStates)
            {
                if (i.Name == name)
                    return i;
            }
            return null;
        }
        #endregion
        #region UniformVar
        [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Graphics.Pipeline.Shader.UMaterial.NameValuePair@EngineCore" })]
        [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
        public class NameValuePair : IO.BaseSerializer
        {
            public override void OnPreRead(object tagObject, object hostObject, bool fromXml)
            {
                HostMaterial = hostObject as TtMaterial;
            }
            TtMaterial HostMaterial;
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            [ReadOnly(true)]
            public string VarType { get; set; }
            [System.ComponentModel.Category("Option")]
            [ReadOnly(true)]
            [Rtti.Meta("")]
            public string Name { get; set; }
            string mValue;
            [Rtti.Meta("")]
            [System.ComponentModel.Category("Option")]
            public string Value
            {
                get => mValue;
                set
                {
                    mValue = value;
                    if (HostMaterial != null)
                        HostMaterial.SerialId++;
                }
            }
            public bool SetValue(in Color3f v)
            {
                if (VarType != "float3")
                    return false;
                Value = v.ToVector3().ToString();
                return true;
            }
            public bool SetValue(in Color4f v)
            {
                if (VarType != "float4")
                    return false;
                Value = v.ToVector4().ToString();
                return true;
            }
            public bool SetValue(in Vector4 v)
            {
                if (VarType != "float4")
                    return false;
                Value = v.ToString();
                return true;
            }
            public bool SetValue(in Vector3 v)
            {
                if (VarType != "float3")
                    return false;
                Value = v.ToString();
                return true;
            }
            public bool SetValue(in Vector2 v)
            {
                if (VarType != "float2")
                    return false;
                Value = v.ToString();
                return true;
            }
            public bool SetValue(float v)
            {
                if (VarType != "float")
                    return false;
                Value = v.ToString();
                return true;
            }
            public NameValuePair Clone(TtMaterial mtl)
            {
                var result = new NameValuePair();
                result.HostMaterial = mtl;
                result.VarType = VarType;
                result.Name = Name;
                result.mValue = mValue;
                return result;
            }
        }
        protected List<NameValuePair> mUsedUniformVars = new List<NameValuePair>();
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Variable")]
        public List<NameValuePair> UsedUniformVars { get => mUsedUniformVars; }

        /// <summary>
        /// The SubsurfaceProfile asset referenced by this material (if any).
        /// Set during material compilation from TtSubsurfaceProfileIdNode.
        /// Used at runtime to resolve the dynamic profile index in CBuffer.
        /// </summary>
        [Rtti.Meta("")]
        [Browsable(false)]
        public RName SubsurfaceProfileAsset { get; set; }
        public NameValuePair FindVar(string name)
        {
            foreach(var i in mUsedUniformVars)
            {
                if (i.Name == name)
                    return i;
            }
            return null;
        }
        public virtual int NumOfUniformVars
        {
            get
            {
                return UsedUniformVars.Count;
            }
        }
        public virtual string GetNameOfUniformVar(int index)
        {
            if (index < 0 || index >= UsedUniformVars.Count)
                return null;
            return UsedUniformVars[index]?.Name;
        }
        internal unsafe virtual void UpdateCBufferVars(NxRHI.TtCbView cBuffer, NxRHI.FShaderBinder binder)
        {
            foreach (var i in UsedUniformVars)
            {
                var desc = binder.FindField(i.Name);
                switch (desc.Type)
                {
                    case NxRHI.EShaderVarType.SVT_Float:
                        {
                            switch (desc.Columns)
                            {
                                case 1:
                                    {
                                        float v = 0;
                                        if(float.TryParse(i.Value, out v))
                                            cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                                case 2:
                                    {
                                        var v = Vector2.FromString(i.Value);
                                        cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                                case 3:
                                    {
                                        var v = Vector3.FromString(i.Value);
                                        cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                                case 4:
                                    {
                                        var v = Vector4.FromString(i.Value);
                                        cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                            }
                        }
                        break;
                    case NxRHI.EShaderVarType.SVT_Int:
                        {
                            switch (desc.Columns)
                            {
                                case 1:
                                    {
                                        int v = 0;
                                        if(int.TryParse(i.Value, out v))
                                            cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                                case 2:
                                    {
                                        var v = Vector2.FromString(i.Value);
                                        cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                                case 3:
                                    {
                                        var v = Vector3.FromString(i.Value);
                                        cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                                case 4:
                                    {
                                        var v = Vector4.FromString(i.Value);
                                        cBuffer.SetValue(desc, in v);
                                    }
                                    break;
                            }
                        }
                        break;
                    default:
                        break;
                }
            }
            var index = binder.FindField("MaterialRenderFlags");
            if (index.IsValidPointer)
            {
                cBuffer.SetValue(index, (uint)RenderFlags);
            }
        }

        /// <summary>
        /// Updates the SubsurfaceProfileIndex uniform in PerMaterialCBuffer at runtime.
        /// Because profile indices are assigned dynamically during asset loading,
        /// we must resolve the RName→index mapping each frame before draw.
        /// </summary>
        internal void UpdateSubsurfaceProfileIndex()
        {
            if (SubsurfaceProfileAsset == null)
                return;
            if (mPerMaterialCBuffer == null)
                return;

            var profileManager = TtEngine.Instance?.GfxDevice?.SubsurfaceProfileManager;
            if (profileManager == null)
                return;

            int profileIndex = profileManager.GetIndexByRName(SubsurfaceProfileAsset);

            var fieldDesc = mPerMaterialCBuffer.ShaderBinder.FindField(
                Bricks.CodeBuilder.ShaderNode.Var.TtSubsurfaceProfileIdNode.UniformVarName);
            if (fieldDesc.IsValidPointer)
            {
                float indexAsFloat = (float)profileIndex;
                mPerMaterialCBuffer.SetValue(fieldDesc, in indexAsFloat);
            }
        }
        #endregion

        #endregion

        #region RHIResource
        protected NxRHI.FGpuPipelineDesc mPipelineDesc;
        public ref NxRHI.FGpuPipelineDesc PipelineDesc
        {
            get => ref mPipelineDesc;
        }

        NxRHI.TtGpuPipeline mPipeline;
        public NxRHI.TtGpuPipeline Pipeline
        {
            get
            {
                if (mPipeline == null)
                    UpdatePipeline();
                return mPipeline;
            }
        }
        internal void UpdatePipeline()
        {
            mPipeline = TtEngine.Instance.GfxDevice.PipelineManager.GetPipelineState(TtEngine.Instance.GfxDevice.RenderContext, in mPipelineDesc);
        }
        NxRHI.TtCbView mPerMaterialCBuffer;
        [Browsable(false)]
        public NxRHI.TtCbView PerMaterialCBuffer 
        {
            get
            {
                return mPerMaterialCBuffer;
            }
        }
        [Rtti.Meta("")]
        public bool SetSrv(string name,
            [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
            RName srv)
        {
            foreach (var i in mUsedSrView)
            {
                if (i.Name == name)
                {
                    i.Value = srv;
                    return true;
                }
            }
            return false;
        }
        [Rtti.Meta("")]
        public bool SetColor4(string name, in Color4f color)
        {
            var v = FindVar(name);
            if (v == null)
                return false;
            v.SetValue(in color);
            PerMaterialCBuffer?.SetValue(name, in color);
            return true;
        }
        [Rtti.Meta("")]
        public bool SetColor3(string name, in Color3f color)
        {
            var v = FindVar(name);
            if (v == null)
                return false;
            v.SetValue(in color);
            PerMaterialCBuffer?.SetValue(name, in color);
            return true;
        }
        [Rtti.Meta("")]
        public bool SetFloat4(string name, in Vector4 value)
        {
            var v = FindVar(name);
            if (v == null)
                return false;
            v.SetValue(in value);
            PerMaterialCBuffer?.SetValue(name, in value);
            return true;
        }
        public bool CreateCBuffer(TtGraphicsEffect effect)
        {
            var binder = effect.ShaderEffect.FindBinder("cbPerMaterial");
            if (binder == null)
                return false;
            mPerMaterialCBuffer = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(binder);
            UpdateSvtTextureUniforms();
            // 首建必须立刻落盘: 本帧的 draw 已经要用它, 等 frame end 的自动 flush 就晚了
            mPerMaterialCBuffer.MarkDirty();
            mPerMaterialCBuffer.FlushDirty();
            return true;
        }
        /// <summary>
        /// 未登记/已注销的 SVT texId 哨兵, 与 SvtCommon.cginc 的 SVT_TEXID_INVALID 一致。
        /// shader 侧见到它直接返回缺页洋红并跳过页表/feedback。
        /// 不能落成 0: 0 是合法 texId, SvtDescs[0] 的全零 desc 会让页表读回 0 被当成
        /// "驻留 phys=0", 最终采样到空池返回 0 —— 整片黑色而不是洋红, 静默且难归因。
        /// </summary>
        public const uint SvtTexIdInvalid = 0xFFFFFFFFu;
        /// <summary>
        /// 把材质图里 IsVirtual 纹理资产解析成当前 texId 写进 cbPerMaterial。
        /// texId 运行期才确定且会随流式进出变化, 所以绑定前刷新一次。
        /// 解析失败 (SVT 未开启 / 资产未登记 / 已注销) 必须显式写哨兵:
        /// 保留旧值或留在 CB 默认 0 都会让材质静默采样空池, 屏上看是黑块。
        /// </summary>
        public void UpdateSvtTextureUniforms()
        {
            if (mPerMaterialCBuffer == null || mUsedSvtTextures.Count == 0)
                return;
            var svt = TtEngine.Instance.SvtManager;
            foreach (var i in mUsedSvtTextures)
            {
                var texId = SvtTexIdInvalid;
                if (svt != null && svt.TryGetTexId(i.Value, out var id))
                    texId = id;
                mPerMaterialCBuffer.SetValue(i.Name, in texId);
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("State")]
        public NxRHI.FRasterizerDesc Rasterizer
        {
            get => mPipelineDesc.m_Rasterizer;
            set
            {
                mPipelineDesc.m_Rasterizer = value; 
                UpdatePipeline();
                SerialId++;
            }
    }
        public const uint StencilWriteDisabled = 0xFFFFFFFF;
        protected uint mStencilWriteValue = StencilWriteDisabled;
        [Rtti.Meta("", Order = 1)]
        [System.ComponentModel.Category("State")]
        [System.ComponentModel.Description("Stencil tag written during BasePass (0~254). 0xFFFFFFFF = disabled")]
        public uint StencilWriteValue
        {
            get => mStencilWriteValue;
            set
            {
                if (mStencilWriteValue == value)
                    return;
                mStencilWriteValue = value;
                ref var dsDesc = ref mPipelineDesc.m_DepthStencil;
                if (value == StencilWriteDisabled)
                {
                    dsDesc.StencilEnable = 0;
                    dsDesc.StencilWriteMask = 0;
                    dsDesc.StencilRef = 0;
                    mPipelineDesc.StencilRef = 0;
                }
                else
                {
                    dsDesc.StencilEnable = 1;
                    dsDesc.StencilReadMask = 0xFF;
                    dsDesc.StencilWriteMask = 0xFF;
                    dsDesc.StencilRef = value;
                    mPipelineDesc.StencilRef = value;
                    var opDesc = new NxRHI.FStencilOpDesc();
                    opDesc.StencilFailOp = NxRHI.EStencilOp.STOP_KEEP;
                    opDesc.StencilDepthFailOp = NxRHI.EStencilOp.STOP_KEEP;
                    opDesc.StencilPassOp = NxRHI.EStencilOp.STOP_REPLACE;
                    opDesc.StencilFunc = NxRHI.EComparisionMode.CMP_ALWAYS;
                    dsDesc.FrontFace = opDesc;
                    dsDesc.BackFace = opDesc;
                }
                mPipelineDesc.m_DepthStencil = dsDesc;
                UpdatePipeline();
                SerialId++;
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("State")]
        public NxRHI.FDepthStencilDesc DepthStencil
        {
            get => mPipelineDesc.m_DepthStencil;
            set
            {
                mPipelineDesc.m_DepthStencil = value;
                // Re-apply StencilWriteValue if active, because deserialization
                // order may cause DepthStencil to overwrite the stencil state
                // that StencilWriteValue setter already configured.
                if (mStencilWriteValue != StencilWriteDisabled)
                {
                    ref var ds = ref mPipelineDesc.m_DepthStencil;
                    ds.StencilEnable = 1;
                    ds.StencilReadMask = 0xFF;
                    ds.StencilWriteMask = 0xFF;
                    ds.StencilRef = mStencilWriteValue;
                    var opDesc = new NxRHI.FStencilOpDesc();
                    opDesc.StencilFailOp = NxRHI.EStencilOp.STOP_KEEP;
                    opDesc.StencilDepthFailOp = NxRHI.EStencilOp.STOP_KEEP;
                    opDesc.StencilPassOp = NxRHI.EStencilOp.STOP_REPLACE;
                    opDesc.StencilFunc = NxRHI.EComparisionMode.CMP_ALWAYS;
                    ds.FrontFace = opDesc;
                    ds.BackFace = opDesc;
                }
                UpdatePipeline();
                SerialId++;
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("State")]
        public NxRHI.FBlendDesc Blend
        {
            get => mPipelineDesc.m_Blend;
            set
            {
                mPipelineDesc.m_Blend = value;
                UpdatePipeline();
                SerialId++;
            }
        }
        #endregion

        #region Utility
        public class FTextureSpaceResult
        {
            public TtAttachBuffer Buffer;
            public FSubResourceFootPrint Footprint;
            public void SavePng(string file)
            {

            }
        }
        public static async Thread.Async.TtTask<FTextureSpaceResult> GetTextureSpaceResult(TtMaterial material, int width = 512, int height = 512)
        {
            TtRenderPolicy policy = await TtRenderPolicy.CreatRenderPolicy(RName.GetRName("graphics/material_to_texture.rpolicy", RName.ERNameType.Engine));
            var m2t = policy.FindFirstNode<Graphics.Pipeline.Utility.TtMaterialToTextureNode>();
            if (m2t==null)
                return null;
            //m2t.MaterialName = materialName;
            m2t.SetMaterial(material);

            policy.IsSyncBuildDrawcall = true;
            policy.OnResize(width, height);

            var renderer = new GamePlay.Scene.TtWorldImmRenderer();
            TtWorld ttWorld = new TtWorld(null, false);
            await ttWorld.InitWorld();
            renderer.Initialize(ttWorld, policy);

            //TtEngine.Instance.GfxDevice.RenderSwapQueue.CaptureRenderDocFrame = true;
            //TtEngine.Instance.GfxDevice.RenderSwapQueue.BeginFrameCapture();
            renderer.TickLogic(0);
            //TtEngine.Instance.GfxDevice.RenderSwapQueue.EndFrameCapture("Mat2Textur");

            var fence = renderer.RenderPolicy.FindFirstNode<Graphics.Pipeline.Common.TtFenceIncreaseNode>();
            fence.WaitFence();

            //TtEngine.Instance.GfxDevice.RenderContext.GpuQueue.Flush(EQueueType.QU_ALL);
            var node = renderer.RenderPolicy.FindFirstNode<Graphics.Pipeline.Common.TtCopy2ReadbackNode>();
            var result = new FTextureSpaceResult();
            result.Buffer = node.ResultBuffer;
            result.Footprint = node.mCopyDrawcall.FootPrint;
            return result;
        }
        #endregion
    }
    public partial class TtMaterialManager : IDisposable
    {
        public void Dispose()
        {
            NavMeshDebugMaterial = null;
            NavMeshDebugWireMaterial = null;
            PxDebugMaterial = null;
            ScreenMaterial = null;
            VtxColorMaterial = null;

            foreach (var i in Materials)
            {
                foreach(var j in i.Value.UsedSrView)
                {
                    j.SrvObject = null;
                }
            }
            Materials.Clear();
        }
        public async Thread.Async.TtTask Initialize(TtGfxDevice device)
        {
            await Thread.TtAsyncDummyClass.DummyFunc();
            ScreenMaterial = new TtMaterial();

            var dsDesc = new NxRHI.FDepthStencilDesc();
            dsDesc.SetDefault();
            dsDesc.m_DepthEnable = 0;
            dsDesc.m_DepthWriteMask = 0;
            ScreenMaterial.DepthStencil = dsDesc;

            PxDebugMaterial = await RName.GetRName("material/sysdft_color.material", RName.ERNameType.Engine).CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            VtxColorMaterial = await RName.GetRName("material/vfx_color.material", RName.ERNameType.Engine).CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            NavMeshDebugMaterial = await RName.GetRName("material/sysdft_color.material", RName.ERNameType.Engine).CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            NavMeshDebugMaterial.SetColor4("clr4_0", new Color4f(Color4b.White));
            NavMeshDebugWireMaterial = await RName.GetRName("material/sysdft_color.material", RName.ERNameType.Engine).CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            NavMeshDebugWireMaterial.SetColor4("clr4_0", new Color4f(Color4b.PaleVioletRed));
            var rast = NavMeshDebugWireMaterial.Rasterizer;
            rast.FillMode = NxRHI.EFillMode.FMD_WIREFRAME;
            rast.CullMode = ECullMode.CMD_NONE;
            NavMeshDebugWireMaterial.Rasterizer = rast;
        }
        public TtMaterial ScreenMaterial;
        public TtMaterial PxDebugMaterial;
        public TtMaterial NavMeshDebugMaterial;
        public TtMaterial NavMeshDebugWireMaterial;
        public TtMaterial VtxColorMaterial;
        public Dictionary<RName, TtMaterial> Materials { get; } = new Dictionary<RName, TtMaterial>();
        public async Thread.Async.TtTask<TtMaterial> CreateMaterial(RName rn)
        {
            TtMaterial result;
            result = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                using (var xnd = IO.TtXndHolder.LoadXnd(rn.Address))
                {
                    if (xnd != null)
                    {
                        var material = TtMaterial.LoadXnd(this, xnd.RootNode);
                        if (material == null)
                            return null;

                        material.AssetName = rn;
                        return material;
                    }
                    else
                    {
                        return null;
                    }
                }
            }, Thread.Async.EAsyncTarget.AsyncIO);
            if (result != null && result.AssetName != rn)
            {
                Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Material({rn}): AssetName({result.AssetName})");
            }
            return result;
        }
        public async Thread.Async.TtTask<bool> ReloadMaterial(RName rn)
        {
            TtMaterial result;
            if (Materials.TryGetValue(rn, out result) == false)
                return true;

            var ok = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                using (var xnd = IO.TtXndHolder.LoadXnd(rn.Address))
                {
                    if (xnd != null)
                    {
                        return TtMaterial.ReloadXnd(result, this, xnd.RootNode);
                    }
                    else
                    {
                        return false;
                    }
                }
            }, Thread.Async.EAsyncTarget.AsyncIO);

            var effects = TtEngine.Instance.GfxDevice.EffectManager.GraphicsEffects;
            foreach (var i in effects)
            {
                if (i.Value.Desc.MaterialName == rn)
                {
                    if (i.Value.Desc.MaterialHash != result.MaterialHash)
                    {
                        await i.Value.RefreshEffect(result);
                    }
                }
            }

            return ok;
        }
        internal TtMaterial UnsafeRemove(RName name)
        {
            lock (Materials)
            {
                if (Materials.TryGetValue(name, out var result))
                {
                    Materials.Remove(name);
                    return result;
                }
                return null;
            }
        }
        internal void UnsafeAdd(RName name, TtMaterial obj)
        {
            lock (Materials)
            {
                Materials.Add(name, obj);
            }
        }
        [Rtti.Meta("")]
        public TtMaterial FindMaterial(RName rn)
        {
            if (rn == null)
                return null;

            TtMaterial result;
            if (Materials.TryGetValue(rn, out result))
                return result;
            return null;
        }
        private Thread.TtAwaitSessionManager<RName, TtMaterial> mCreatingSession = new ();
        [Rtti.Meta("")]
        public async Thread.Async.TtTask<TtMaterial> GetMaterial(RName rn)
        {
            if (rn == null)
                return null;

            TtMaterial result;
            if (Materials.TryGetValue(rn, out result))
                return result;

            Thread.TtSemaphore smp;
            var session = mCreatingSession.GetOrNewSession(rn, out smp);
            if (smp != null)
            {
                await smp.Await();
                return session.Result;
            }

            result = await TtEngine.Instance.EventPoster.Post((state) =>
            {
                using (var xnd = IO.TtXndHolder.LoadXnd(rn.Address))
                {
                    if (xnd != null)
                    {
                        var material = TtMaterial.LoadXnd(this, xnd.RootNode);
                        if (material == null)
                            return null;

                        material.AssetName = rn;
                        return material;
                    }
                    else
                    {
                        return null;
                    }
                }   
            }, Thread.Async.EAsyncTarget.AsyncIO);

            if (result != null)
            {
                if (result.AssetName != rn)
                {
                    Profiler.Log.WriteLine<Profiler.TtIOCategory>(Profiler.ELogTag.Warning, $"Material({rn}): AssetName({result.AssetName})");
                }
                Materials.Add(rn, result);
                session.FinishSession(rn, result);
                return result;
            }

            return null;
        }
    }
}
