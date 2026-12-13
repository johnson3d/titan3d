using EngineNS.Graphics.Pipeline.Shader;
using System;
using System.Collections.Generic;
using EngineNS.Bricks.NodeGraph;
using System.ComponentModel;

namespace EngineNS.Bricks.CodeBuilder.ShaderNode.Var
{
    [ContextMenu("texture2d", "Data\\Texture2D@_serial@", TtMaterialGraph.MaterialEditorKeyword)]
    public class Texture2D : VarNode
    {
        [Browsable(false)]
        public PinOut OutTex { get; set; } = new PinOut();
        RName mAssetName;
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        [System.ComponentModel.Category("Option")]
        public RName AssetName
        {
            get
            {
                if (TextureSRV == null)
                    return mAssetName;
                return TextureSRV.AssetName;
            }
            set
            {
                mAssetName = value;
                System.Action exec = async () =>
                {
                    TextureSRV = await value.GetAsset<NxRHI.TtSrView>();
                    mSlateEffect = await TtEngine.Instance.GfxDevice.EffectManager.GetGraphicEffect(
                        await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<EngineNS.Editor.Forms.TtSlateTextureViewerShading>(),
                        TtEngine.Instance.GfxDevice.MaterialManager.ScreenMaterial, new Graphics.Mesh.TtMdfStaticMesh());
                };
                exec();
            }
        }
        bool mIsVirtual = false;
        /// <summary>
        /// 这张图走 SVT 流送: 生成的是全局 texId (cbPerMaterial 的 uint 字段) 而不是 Texture2D SRV。
        /// 连到 SVT_Sample / SVT_SampleAndRequest 节点时会被自动置 true; 也可手动勾选。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsVirtual { get => mIsVirtual; set => mIsVirtual = value; }
        /// <summary> IsVirtual 时 texture 的表达式就是这条 texId uniform 字段名 </summary>
        public string SvtTexIdVarName => "SvtTexId_" + Name;
        public Texture2D()
        {
            VarType = Rtti.TtTypeDescGetter<Texture2D>.TypeDesc;
            PrevSize = new Vector2(100, 100);

            Icon.Size = new Vector2(25, 25);
            Icon.Color = 0xFF40FF40;
            TitleColor = 0xFF804020;
            BackColor = 0x80808080;

            OutTex.Name = "texture";
            OutTex.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            OutTex.MultiLinks = true;
            this.AddPinOut(OutTex);
        }
        ~Texture2D()
        {
            
        }
        public override Rtti.TtTypeDesc GetOutPinType(PinOut pin)
        {
            return VarType;
        }
        TtGraphicsEffect mSlateEffect;
        EngineNS.Editor.Forms.TtTextureViewerCmdParams CmdParameters = null;
        NxRHI.FSamplerDesc mSampler;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.FSamplerDesc Sampler { get => mSampler; set => mSampler = value; }

        bool mIsDynamic = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDynamic { get => mIsDynamic; set => mIsDynamic = value; }

        string mDynamicSrvName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string DynamicSrvName { get => mDynamicSrvName; set => mDynamicSrvName = value; }
        private NxRHI.TtSrView TextureSRV;
        public static unsafe void PreviewDraw(ref Editor.Forms.TtTextureViewerCmdParams CmdParameters, TtGraphicsEffect mSlateEffect, NxRHI.TtSrView TextureSRV, 
            in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null || mSlateEffect == null)
                return;

            if (CmdParameters == null)
            {
                var rc = TtEngine.Instance.GfxDevice.RenderContext;

                var iptDesc = new NxRHI.TtInputLayoutDesc();
                unsafe
                {
                    iptDesc.mCoreObject.AddElement("POSITION", 0, EPixelFormat.PXF_R32G32_FLOAT, 0, 0, 0, 0);
                    iptDesc.mCoreObject.AddElement("TEXCOORD", 0, EPixelFormat.PXF_R32G32_FLOAT, 0, (uint)sizeof(Vector2), 0, 0);
                    iptDesc.mCoreObject.AddElement("COLOR", 0, EPixelFormat.PXF_R8G8B8A8_UNORM, 0, (uint)sizeof(Vector2) * 2, 0, 0);
                    //iptDesc.SetShaderDesc(SlateEffect.GraphicsEffect);
                }
                iptDesc.mCoreObject.SetShaderDesc(mSlateEffect.DescVS.mCoreObject);
                var InputLayout = rc.CreateInputLayout(iptDesc); //TtEngine.Instance.GfxDevice.InputLayoutManager.GetPipelineState(rc, iptDesc);
                mSlateEffect.ShaderEffect.BindInputLayout(InputLayout);
                mSlateEffect.ShaderEffect.DebugName = "ShaderNode.Var.Texture2D";

                var cmdParams = EGui.TtImDrawCmdParameters.CreateInstance<EngineNS.Editor.Forms.TtTextureViewerCmdParams>();
                var cbBinder = mSlateEffect.ShaderEffect.FindBinder("cbShadingEnv");
                if (cbBinder == null)
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "Texture2D", $"Find binder cbShadingEnv");
                    return;
                }
                cmdParams.CBuffer = rc.CreateCBV(cbBinder);
                cmdParams.Drawcall.BindShaderEffect(mSlateEffect, mSlateEffect.ShadingEnv);
                cmdParams.Drawcall.BindCBV(cbBinder.mCoreObject, cmdParams.CBuffer);
                cmdParams.Drawcall.BindSRV(TtNameTable.FontTexture, TextureSRV);
                cmdParams.Drawcall.BindSampler(TtNameTable.Samp_FontTexture, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);

                cmdParams.IsNormalMap = 0;
                if (TextureSRV.PicDesc.Format == EPixelFormat.PXF_BC5_UNORM || TextureSRV.PicDesc.Format == EPixelFormat.PXF_BC5_TYPELESS || TextureSRV.PicDesc.Format == EPixelFormat.PXF_BC5_SNORM)
                    cmdParams.IsNormalMap = 1;

                CmdParameters = cmdParams;
            }

            var uv0 = new Vector2(0, 0);
            var uv1 = new Vector2(1, 1);
            ImTextureRef imTextureRef = new ImTextureRef();
            imTextureRef.m__TexID = (ulong)CmdParameters.GetHandle();
            cmdlist.AddImage(imTextureRef, in prevStart, in prevEnd, in uv0, in uv1, 0xFFFFFFFF);
        }
        public unsafe override void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null || mSlateEffect == null)
                return;

            PreviewDraw(ref CmdParameters, mSlateEffect, TextureSRV, in prevStart, in prevEnd, cmdlist);
        }
        public override void OnLButtonClicked(NodePin clickedPin)
        {
            base.OnLButtonClicked(clickedPin);
            //var graph = UserData as TtMaterialGraphBase;
            //if (graph != null)
            //{
            //    graph.ShaderEditor.NodePropGrid.HideInheritDeclareType = Rtti.TtTypeDescGetter<VarNode>.TypeDesc;
            //}
        }
        //public override IExpression GetExpr(UMaterialGraph funGraph, ICodeGen cGen, PinOut oPin, bool bTakeResult)
        //{
        //    var Var = new OpUseVar(this.Name, false);
        //    return Var;
        //}

        public override void BuildStatements(NodePin pin, ref BuildCodeStatementsData data)
        {
            var material = data.UserData as TtMaterial;
            if (material == null)
                return;
            if (IsVirtual)
            {
                // SVT 纹理不进普通 SRV 表: 它活在全局池里, 采的是 texId。
                // 登记资产名, 运行期由材质按资产查 SvtManager 的实际 texId 回填该字段。
                if (material.UsedSvtTextures.Find(x => x.Name == SvtTexIdVarName) == null)
                {
                    material.UsedSvtTextures.Add(new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair()
                    {
                        Name = SvtTexIdVarName,
                        Value = AssetName,
                    });
                }
                // cbPerMaterial 里声明 uint 字段 (默认 0), 运行期回填实际 texId
                if (material.FindVar(SvtTexIdVarName) == null)
                {
                    material.UsedUniformVars.Add(new Graphics.Pipeline.Shader.TtMaterial.NameValuePair()
                    {
                        Name = SvtTexIdVarName,
                        VarType = "uint",
                        Value = "0",
                    });
                }
                return;
            }
            if(material.FindSRV(this.Name) == null)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair();
                tmp.Name = this.Name;
                tmp.IsDynamic = IsDynamic;
                tmp.DynamicSrvName = DynamicSrvName;
                if (!IsDynamic)
                    tmp.Value = AssetName;
                material.UsedSrView.Add(tmp);
            }
        }
        public override TtExpressionBase GetExpression(NodePin pin, ref BuildCodeStatementsData data)
        {
            // 虚拟纹理的“表达式”就是它的 texId 字段, 而不是 Texture2D 变量名
            return new TtVariableReferenceExpression(IsVirtual ? SvtTexIdVarName : Name);
        }
    }
    [ContextMenu("texture2darray", "Data\\Texture2DArray@_serial@", TtMaterialGraph.MaterialEditorKeyword)]
    public class Texture2DArray : VarNode
    {
        [Browsable(false)]
        public PinOut OutTex { get; set; } = new PinOut();
        public Texture2DArray()
        {
            VarType = Rtti.TtTypeDescGetter<Texture2DArray>.TypeDesc;
            PrevSize = new Vector2(100, 100);

            Icon.Size = new Vector2(25, 25);
            Icon.Color = 0xFF40FF40;
            TitleColor = 0xFF804020;
            BackColor = 0x80808080;

            OutTex.Name = "texture";
            OutTex.LinkDesc = TtMaterialEditorStyles.Instance.NewInOutPinDesc();
            OutTex.MultiLinks = true;
            this.AddPinOut(OutTex);
        }
        public override Rtti.TtTypeDesc GetOutPinType(PinOut pin)
        {
            return VarType;
        }
    }
}
