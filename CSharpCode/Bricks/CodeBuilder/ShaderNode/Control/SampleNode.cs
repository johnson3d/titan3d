using System;
using System.Collections.Generic;
using System.ComponentModel;
using EngineNS.Bricks.NodeGraph;
using EngineNS.Graphics.Pipeline.Shader;

namespace EngineNS.Bricks.CodeBuilder.ShaderNode.Control
{
    public class SampleLevel2DNode : CallNode
    {
        public SampleLevel2DNode()
        {
            PrevSize = new Vector2(100, 100);
            TextureVarName = $"Texture_{(uint)NodeId.GetHashCode()}";

            mSampler.SetDefault();
        }
        ~SampleLevel2DNode()
        {
            CoreSDK.DisposeObject(ref CmdParameters);
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string TextureVarName { get; set; }
        /// <summary>
        /// 是否使用动态 SRV（运行时由 TtDynamicSrvRegistry 提供，而非静态纹理资产）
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
        RName mAssetName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName AssetName
        {
            get
            {
                return mAssetName;
            }
            set
            {
                mAssetName = value;
                if (value == null)
                {
                    TextureSRV = null;
                    return;
                }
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
        TtGraphicsEffect mSlateEffect;
        EngineNS.Editor.Forms.TtTextureViewerCmdParams CmdParameters = null;
        NxRHI.FSamplerDesc mSampler;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.FSamplerDesc Sampler
        {
            get => mSampler;
            set => mSampler = value;
        }
        private NxRHI.TtSrView TextureSRV;
        public unsafe override void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null || mSlateEffect == null)
                return;

            Var.Texture2D.PreviewDraw(ref CmdParameters, mSlateEffect, TextureSRV, in prevStart, in prevEnd, cmdlist);
        }
        
        protected override TtExpressionBase GetNoneLinkedParameterExp(NodeGraph.PinIn pin, int argIdx, ref NodeGraph.BuildCodeStatementsData data)
        {
            var method = Method;
            if (method.Parameters[argIdx].Name == "texture")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "sampler")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "Samp_" + TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "uv")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "input.vUV"
                };
                return retVal;
            }
            return base.GetNoneLinkedParameterExp(pin, argIdx, ref data);
        }
        public override void BuildStatements(NodePin pin, ref NodeGraph.BuildCodeStatementsData data)
        {
            var material = data.UserData as TtMaterial;
            var texturePinIn = FindPinIn("texture");
            if (texturePinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair();
                tmp.Name = TextureVarName;
                tmp.ShaderType = "Texture2D";
                tmp.IsDynamic = IsDynamic;
                tmp.DynamicSrvName = DynamicSrvName;
                if (material.FindSRV(tmp.Name) == null)
                {
                    if (!IsDynamic)
                        tmp.Value = AssetName;
                    material.UsedSrView.Add(tmp);
                }
            }
            var samplerPinIn = FindPinIn("sampler");
            if (samplerPinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameSamplerStateDescPair();
                tmp.Name = "Samp_" + TextureVarName;
                if (material.FindSampler(tmp.Name) == null)
                {
                    tmp.Value = Sampler;
                    material.UsedSamplerStates.Add(tmp);
                }
            }
            base.BuildStatements(pin, ref data);
        }
    }

    public class Sample2DNode : CallNode
    {
        public Sample2DNode()
        {
            PrevSize = new Vector2(100, 100);
            TextureVarName = $"Texture_{(uint)NodeId.GetHashCode()}";

            mSampler.SetDefault();
        }
        ~Sample2DNode()
        {
            CoreSDK.DisposeObject(ref CmdParameters);
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string TextureVarName { get; set; }
        /// <summary>
        /// 是否使用动态 SRV（运行时由 TtDynamicSrvRegistry 提供）
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDynamic { get; set; } = false;
        /// <summary>
        /// 动态 SRV 在 TtDynamicSrvRegistry 中的注册名
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string DynamicSrvName { get; set; }

        RName mAssetName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName AssetName
        {
            get
            {
                return mAssetName;
            }
            set
            {
                mAssetName = value;
                if (value == null)
                {
                    TextureSRV = null;
                    return;
                }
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
        TtGraphicsEffect mSlateEffect;
        EngineNS.Editor.Forms.TtTextureViewerCmdParams CmdParameters = null;
        NxRHI.FSamplerDesc mSampler;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.FSamplerDesc Sampler { get => mSampler; set => mSampler = value; }
        private NxRHI.TtSrView TextureSRV;
        public unsafe override void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null || mSlateEffect == null)
                return;

            Var.Texture2D.PreviewDraw(ref CmdParameters, mSlateEffect, TextureSRV, in prevStart, in prevEnd, cmdlist);
        }
        protected override TtExpressionBase GetNoneLinkedParameterExp(NodeGraph.PinIn pin, int argIdx, ref NodeGraph.BuildCodeStatementsData data)
        {
            var method = Method;
            if (method.Parameters[argIdx].Name == "texture")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "sampler")
            {
                //var t method.FindParameter("texture");
                var texPin = data.GraphHostNode.FindPinIn("texture");
                if (data.NodeGraph.PinHasLinker(texPin))
                {
                    var retVal = new TtVariableReferenceExpression()
                    {
                        VariableName = "DefaultSampLinear"
                    };
                    return retVal;
                }
                else
                {
                    var retVal = new TtVariableReferenceExpression()
                    {
                        VariableName = "Samp_" + TextureVarName
                    };
                    return retVal;
                }
            }
            else if (method.Parameters[argIdx].Name == "uv")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "input.vUV"
                };
                return retVal;
            }
            return base.GetNoneLinkedParameterExp(pin, argIdx, ref data);
        }
        public override void BuildStatements(NodePin pin, ref NodeGraph.BuildCodeStatementsData data)
        {
            var hostNodeStore = data.GraphHostNode;
            data.GraphHostNode = this;
            var material = data.UserData as TtMaterial;
            var texturePinIn = FindPinIn("texture");
            if (texturePinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair();
                tmp.Name = TextureVarName;
                tmp.ShaderType = "Texture2D";
                tmp.IsDynamic = IsDynamic;
                tmp.DynamicSrvName = DynamicSrvName;
                if (material.FindSRV(tmp.Name) == null)
                {
                    if (!IsDynamic)
                        tmp.Value = AssetName;
                    material.UsedSrView.Add(tmp);
                }
            }
            var samplerPinIn = FindPinIn("sampler");
            if (samplerPinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameSamplerStateDescPair();
                tmp.Name = "Samp_" + TextureVarName;
                if (material.FindSampler(tmp.Name) == null)
                {
                    tmp.Value = Sampler;
                    material.UsedSamplerStates.Add(tmp);
                }
            }
            base.BuildStatements(pin, ref data);
            data.GraphHostNode = hostNodeStore;
        }
    }

    /// <summary>
    /// SVT 采样节点的池格式族选择 (材质侧只会用 srv 贴图, 它们是 BC 块压缩):
    ///   Auto         - 运行期按 FSvtDesc.PoolFamily 选池 (通用, 但每像素多一次分支);
    ///   SvtPoolBC1/3/5/7 - 编译期锁死对应 BC 池, 生成 SVT_Sample_BCn / SVT_SampleAndRequest_BCn。
    /// 未压缩族 (RGBA8/R16F) 只服务地形这种渲染产物, 不进材质节点枚举。
    /// 名称后缀与 SvtCommon.cginc 的 SVT_DEFINE_POOL_FAMILY 一一对应。
    /// </summary>
    public enum ESvtSamplePool
    {
        Auto = 0,
        SvtPoolBC1 = 1,
        SvtPoolBC3 = 2,
        SvtPoolBC5 = 3,
        SvtPoolBC7 = 4,
    }

    /// <summary>
    /// SVT 采样节点: 和 Sample2D 一样接一个 Var.Texture2D, 但采样目标不是它的 SRV,
    /// 而是它在全局 SVT 池里的 texId (页表 slice / 描述表下标)。
    /// texId 是运行期分配的, 所以纹理节点的表达式是 cbPerMaterial 的 uint 字段
    /// SvtTexId_&lt;VarName&gt;, 每帧由材质按资产名回填实际 texId。连线即代表“这张图走 SVT”。
    /// </summary>
    public class SvtSampleNode : CallNode
    {
        public SvtSampleNode()
        {
            PrevSize = new Vector2(140, 100);
        }

        /// <summary>池格式族: Auto 运行期选池, 其余编译期锁死 (多数情况格式已知, 省掉运行期分支)</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public ESvtSamplePool PoolFamily { get; set; } = ESvtSamplePool.Auto;

        /// <summary>
        /// HLSL 入口基名 (未加池族后缀)。默认就是 C# 占位方法的元数据名;
        /// uint 版节点换了个 C# 占位签名复用同一 HLSL 入口, 靠覆盖这里把名字改回真正的入口。
        /// </summary>
        protected virtual string GetInvokeBaseName()
        {
            return base.GetInvokeMethodName();
        }

        /// <summary>按 PoolFamily 给采样入口加编译期后缀 (Auto 保持原入口名)</summary>
        protected override string GetInvokeMethodName()
        {
            var baseName = GetInvokeBaseName();
            switch (PoolFamily)
            {
                case ESvtSamplePool.SvtPoolBC1:
                    return baseName + "_BC1";
                case ESvtSamplePool.SvtPoolBC3:
                    return baseName + "_BC3";
                case ESvtSamplePool.SvtPoolBC5:
                    return baseName + "_BC5";
                case ESvtSamplePool.SvtPoolBC7:
                    return baseName + "_BC7";
                default:
                    return baseName;
            }
        }

        public override void BuildStatements(NodePin pin, ref BuildCodeStatementsData data)
        {
            // “用了即走 SVT”: 把连进来的纹理节点标记成虚拟纹理。这样它的 GetExpression
            // 会返回 texId 字段而不是 SRV 名, 且不再登记 UsedSrView, 也不会被普通 Sample2D 误用。
            var texPin = FindPinIn("texture");
            if (texPin != null && data.NodeGraph.PinHasLinker(texPin))
            {
                var texNode = data.NodeGraph.GetOppositePinNode(texPin) as Var.Texture2D;
                if (texNode != null)
                    texNode.IsVirtual = true;
            }
            base.BuildStatements(pin, ref data);
        }

        protected override TtExpressionBase GetNoneLinkedParameterExp(NodeGraph.PinIn pin, int argIdx, ref NodeGraph.BuildCodeStatementsData data)
        {
            var paramName = Method.Parameters[argIdx].Name;
            if (paramName == "uv")
            {
                return new TtVariableReferenceExpression() { VariableName = "input.vUV" };
            }
            if (paramName == "texture")
            {
                // 没接纹理: 给 0 号 texId, SVT_SampleOr 越界后返回洋红兜底
                return new TtVariableReferenceExpression() { VariableName = "0u" };
            }
            return base.GetNoneLinkedParameterExp(pin, argIdx, ref data);
        }
    }

    /// <summary>
    /// SVT 采样节点 (uint 版): 首参直接吃 texId, 不需要 Texture2D 资产节点。
    /// 上游可以是任意 uint 输出 (常量 / cbPerMaterial 扩展数据 / 查表结果);
    /// HLSL 入口与 SvtSampleNode 相同, 只是 C# 占位签名把 texture 声明成了 uint。
    /// </summary>
    public class SvtSampleTexIdNode : SvtSampleNode
    {
        protected override string GetInvokeBaseName()
        {
            // Method 是 SVT_SampleTexId / SVT_SampleAndRequestTexId, HLSL 侧没有这两个名字:
            // 去掉 TexId 尾缀回到真正的入口名 (池族后缀仍由基类统一拼)。
            var name = Method.MethodName;
            const string tail = "TexId";
            if (name.EndsWith(tail, StringComparison.Ordinal))
                return name.Substring(0, name.Length - tail.Length);
            return name;
        }
    }

    public class Sample2DBiasNode : CallNode
    {
        public Sample2DBiasNode()
        {
            PrevSize = new Vector2(100, 100);
            TextureVarName = $"TextureBias_{(uint)NodeId.GetHashCode()}";

            mSampler.SetDefault();
        }
        ~Sample2DBiasNode()
        {
            CoreSDK.DisposeObject(ref CmdParameters);
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string TextureVarName { get; set; }
        /// <summary>
        /// 是否使用动态 SRV（运行时由 TtDynamicSrvRegistry 提供）
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDynamic { get; set; } = false;
        /// <summary>
        /// 动态 SRV 在 TtDynamicSrvRegistry 中的注册名
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string DynamicSrvName { get; set; }
        RName mAssetName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName AssetName
        {
            get
            {
                return mAssetName;
            }
            set
            {
                mAssetName = value;
                if (value == null)
                {
                    TextureSRV = null;
                    return;
                }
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
        TtGraphicsEffect mSlateEffect;
        EngineNS.Editor.Forms.TtTextureViewerCmdParams CmdParameters = null;
        NxRHI.FSamplerDesc mSampler;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.FSamplerDesc Sampler { get => mSampler; set => mSampler = value; }
        private NxRHI.TtSrView TextureSRV;
        public unsafe override void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null || mSlateEffect == null)
                return;

            Var.Texture2D.PreviewDraw(ref CmdParameters, mSlateEffect, TextureSRV, in prevStart, in prevEnd, cmdlist);
        }
        protected override TtExpressionBase GetNoneLinkedParameterExp(NodeGraph.PinIn pin, int argIdx, ref NodeGraph.BuildCodeStatementsData data)
        {
            var method = Method;
            if (method.Parameters[argIdx].Name == "texture")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "sampler")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "Samp_" + TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "uv")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "input.vUV"
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "bias")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "0"
                };
                return retVal;
            }
            return base.GetNoneLinkedParameterExp(pin, argIdx, ref data);
        }
        public override void BuildStatements(NodePin pin, ref NodeGraph.BuildCodeStatementsData data)
        {
            var material = data.UserData as TtMaterial;
            var texturePinIn = FindPinIn("texture");
            if (texturePinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair();
                tmp.Name = TextureVarName;
                tmp.ShaderType = "Texture2D";
                tmp.IsDynamic = IsDynamic;
                tmp.DynamicSrvName = DynamicSrvName;
                if (material.FindSRV(tmp.Name) == null)
                {
                    if (!IsDynamic)
                        tmp.Value = AssetName;
                    material.UsedSrView.Add(tmp);
                }
            }
            var samplerPinIn = FindPinIn("sampler");
            if (samplerPinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameSamplerStateDescPair();
                tmp.Name = "Samp_" + TextureVarName;
                if (material.FindSampler(tmp.Name) == null)
                {
                    tmp.Value = Sampler;
                    material.UsedSamplerStates.Add(tmp);
                }
            }
            base.BuildStatements(pin, ref data);
        }
    }

    public class SampleArrayLevel2DNode : CallNode
    {
        public SampleArrayLevel2DNode()
        {
            PrevSize = new Vector2(100, 100);
            TextureVarName = $"TextureArray_{(uint)NodeId.GetHashCode()}";

            mSampler.SetDefault();
        }
        ~SampleArrayLevel2DNode()
        {
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string TextureVarName { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDynamic { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string DynamicSrvName { get; set; }
        RName mAssetName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName AssetName
        {
            get
            {
                return mAssetName;
            }
            set
            {
                mAssetName = value;
                if (value == null)
                {
                    TextureSRV = null;
                    return;
                }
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
        TtGraphicsEffect mSlateEffect;
        EngineNS.Editor.Forms.TtTextureViewerCmdParams CmdParameters = null;
        NxRHI.FSamplerDesc mSampler;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.FSamplerDesc Sampler
        {
            get => mSampler;
            set => mSampler = value;
        }
        private NxRHI.TtSrView TextureSRV;
        public unsafe override void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null)
                return;

            Var.Texture2D.PreviewDraw(ref CmdParameters, mSlateEffect, TextureSRV, in prevStart, in prevEnd, cmdlist);
        }
        protected override TtExpressionBase GetNoneLinkedParameterExp(NodeGraph.PinIn pin, int argIdx, ref NodeGraph.BuildCodeStatementsData data)
        {
            var method = Method;
            if (method.Parameters[argIdx].Name == "texture")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "sampler")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "Samp_" + TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "uv")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "input.vUV"
                };
                return retVal;
            }
            return base.GetNoneLinkedParameterExp(pin, argIdx, ref data);
        }
        public override void BuildStatements(NodePin pin, ref NodeGraph.BuildCodeStatementsData data)
        {
            var material = data.UserData as TtMaterial;
            var texturePinIn = FindPinIn("texture");
            if (texturePinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair();
                tmp.Name = TextureVarName;
                tmp.ShaderType = "Texture2D";
                tmp.IsDynamic = IsDynamic;
                tmp.DynamicSrvName = DynamicSrvName;
                if (material.FindSRV(tmp.Name) == null)
                {
                    if (!IsDynamic)
                        tmp.Value = AssetName;
                    material.UsedSrView.Add(tmp);
                }
            }
            var samplerPinIn = FindPinIn("sampler");
            if (samplerPinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameSamplerStateDescPair();
                tmp.Name = "Samp_" + TextureVarName;
                if (material.FindSampler(tmp.Name) == null)
                {
                    tmp.Value = Sampler;
                    material.UsedSamplerStates.Add(tmp);
                }
            }
            base.BuildStatements(pin, ref data);
        }
    }

    public class SampleArray2DNode : CallNode
    {
        public SampleArray2DNode()
        {
            PrevSize = new Vector2(100, 100);
            TextureVarName = $"TextureArray_{(uint)NodeId.GetHashCode()}";

            mSampler.SetDefault();
        }
        ~SampleArray2DNode()
        {
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string TextureVarName { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDynamic { get; set; } = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public string DynamicSrvName { get; set; }
        RName mAssetName;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName AssetName
        {
            get
            {
                return mAssetName;
            }
            set
            {
                mAssetName = value;
                if (value == null)
                {
                    TextureSRV = null;
                    return;
                }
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
        TtGraphicsEffect mSlateEffect;
        EngineNS.Editor.Forms.TtTextureViewerCmdParams CmdParameters = null;
        NxRHI.FSamplerDesc mSampler;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public NxRHI.FSamplerDesc Sampler
        {
            get => mSampler;
            set => mSampler = value;
        }
        private NxRHI.TtSrView TextureSRV;
        public unsafe override void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            if (TextureSRV == null)
                return;

            Var.Texture2D.PreviewDraw(ref CmdParameters, mSlateEffect, TextureSRV, in prevStart, in prevEnd, cmdlist);
        }
        protected override TtExpressionBase GetNoneLinkedParameterExp(NodeGraph.PinIn pin, int argIdx, ref NodeGraph.BuildCodeStatementsData data)
        {
            var method = Method;
            if (method.Parameters[argIdx].Name == "texture")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "sampler")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "Samp_" + TextureVarName
                };
                return retVal;
            }
            else if (method.Parameters[argIdx].Name == "uv")
            {
                var retVal = new TtVariableReferenceExpression()
                {
                    VariableName = "input.vUV"
                };
                return retVal;
            }
            return base.GetNoneLinkedParameterExp(pin, argIdx, ref data);
        }
        public override void BuildStatements(NodePin pin, ref NodeGraph.BuildCodeStatementsData data)
        {
            var material = data.UserData as TtMaterial;
            var texturePinIn = FindPinIn("texture");
            if (texturePinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameRNamePair();
                tmp.Name = TextureVarName;
                tmp.ShaderType = "Texture2D";
                tmp.IsDynamic = IsDynamic;
                tmp.DynamicSrvName = DynamicSrvName;
                if (material.FindSRV(tmp.Name) == null)
                {
                    if (!IsDynamic)
                        tmp.Value = AssetName;
                    material.UsedSrView.Add(tmp);
                }
            }
            var samplerPinIn = FindPinIn("sampler");
            if (samplerPinIn.HasLinker() == false)
            {
                var tmp = new Graphics.Pipeline.Shader.TtMaterial.NameSamplerStateDescPair();
                tmp.Name = "Samp_" + TextureVarName;
                if (material.FindSampler(tmp.Name) == null)
                {
                    tmp.Value = Sampler;
                    material.UsedSamplerStates.Add(tmp);
                }
            }
            base.BuildStatements(pin, ref data);
        }
    }
}
