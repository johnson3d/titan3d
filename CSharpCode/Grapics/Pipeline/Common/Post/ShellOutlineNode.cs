using EngineNS.GamePlay;
using EngineNS.Graphics.Mesh;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.NxRHI;
using System;
using System.ComponentModel;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    public class TtShellOutlineShading : Shader.TtGraphicsShadingEnv
    {
        public TtShellOutlineShading()
        {
            CodeName = RName.GetRName("shaders/ShadingEnv/Post/ShellOutline.cginc", RName.ERNameType.Engine);
        }
        public override EVertexStreamType[] GetNeedStreams()
        {
            return new EVertexStreamType[] { EVertexStreamType.VST_Position, EVertexStreamType.VST_Normal };
        }
        public override EPixelShaderInput[] GetPSNeedInputs()
        {
            // PST_Normal 不是为了像素插值: 少了它 PS_INPUT 里就不存在 vNormal 字段
            // (字段与默认拷贝都带 USE_PS_Normal 守卫), output.Get_vNormal() 会退化成返回 0,
            // 外扩量恒为 0, 描边静默消失。
            return new EPixelShaderInput[] { EPixelShaderInput.PST_Position, EPixelShaderInput.PST_Normal };
        }
        public override unsafe void OnBuildDrawCall(TtRenderPolicy policy, TtGraphicDraw drawcall)
        {
            var node = drawcall.TagObject as TtShellOutlineNode;
            if (node == null)
                return;
            // GetDrawCall 里固定 BindPipeline(Material.Pipeline)(BACK 剔除 + 写深度),
            // 壳必须整体替换成 CMD_FRONT + 只测不写的那份。见 CodingGuidelines §1.2 对
            // OnBuildDrawCall 作为唯一合法覆盖点的说明。
            drawcall.mCoreObject.BindPipeline(TtEngine.Instance.GfxDevice.RenderContext.mCoreObject,
                node.GetOrCreateShellPipeline().mCoreObject);
        }
        public override void OnDrawCall(ICommandList cmd, TtGraphicDraw drawcall, TtRenderPolicy policy, TtRenderMesh.TtAtom atom)
        {
            base.OnDrawCall(cmd, drawcall, policy, atom);

            var node = drawcall.TagObject as TtShellOutlineNode;
            if (node == null)
                return;

            var binder = drawcall.FindBinder("cbShellOutline");
            if (binder.IsValidPointer)
                drawcall.BindCBV(binder, node.GetOrCreateOutlineCBuffer(binder));
        }
    }

    /// <summary>
    /// 反向外扩壳描边 (inverted hull): 沿法线把网格放大一圈, 只画背面, 落在真实轮廓之外的那一环就是线。
    /// 与屏幕空间 TtOutlineNode 互补 —— 壳负责外轮廓且宽度与距离无关, 屏幕空间负责内部折线。
    /// 本节点在 DeferredDirLighting 之后写 HDR 颜色, 所以描边是纯色, 不受光照调制。
    /// </summary>
    [Bricks.CodeBuilder.ContextMenu("ShellOutline", "Post\\ShellOutline", Bricks.RenderPolicyEditor.TtPolicyGraph.RGDEditorKeyword)]
    [Rtti.Meta("")]
    public class TtShellOutlineNode : TAuxRenderGraphNode<TtShellOutlineNode>
    {
        // 只做 BFT_NONE 的依赖传递, 真正取数据是读 CpuCullNode.VisParameter。
        public TtRenderGraphPin VisiblesPinIn = TtRenderGraphPin.CreateInput("Visibles", NxRHI.EBufferType.BFT_NONE);
        // InputOutput: SetRenderTarget 只接受非 Input 的 pin(见 TtGraphicsBuffers.SetRenderTarget)。
        // 连线后 AttachmentName 会被改成上游的, 于是与 DirLighting 的 HDR 输出是同一张纹理。
        public TtRenderGraphPin ColorPin = TtRenderGraphPin.CreateInputOutput("Color", true,
            EPixelFormat.PXF_R11G11B10_FLOAT, NxRHI.EBufferType.BFT_RTV | NxRHI.EBufferType.BFT_SRV);
        public TtRenderGraphPin DepthPin = TtRenderGraphPin.CreateInputOutput("DepthStencil", true,
            EPixelFormat.PXF_D24_UNORM_S8_UINT, NxRHI.EBufferType.BFT_DSV | NxRHI.EBufferType.BFT_SRV);

        public TtShellOutlineNode()
        {
            Name = "ShellOutlineNode";
            mParams.SetDefault();
        }
        public override void InitNodePins()
        {
            AddInput(VisiblesPinIn);

            AddInputOutput(ColorPin);
            ColorPin.IsAllowInputNull = true;

            AddInputOutput(DepthPin);
            DepthPin.IsAllowInputNull = true;
        }

        public TtShellOutlineShading mShading;
        public TtCpuCullingNode CpuCullNode = null;
        public override TtGraphicsShadingEnv GetPassShading(TtRenderMesh.TtAtom atom = null)
        {
            return mShading;
        }
        public override async Thread.Async.TtTask Initialize(TtRenderPolicy policy, string debugName)
        {
            await base.Initialize(policy, debugName);

            mShading = await Shader.TtShadingEnv.CreateShadingEnv<TtShellOutlineShading>();

            // 必须用 GetNakedHostNode: 编辑器保存图时会给 fan-out 的边自动插入 TtPolyLineNode 中转,
            // 这时 OutPin.HostNode 是 polyline 而不是 CpuCulling, 直接 `as TtCpuCullingNode` 会静默拿到 null,
            // 整个 pass 就在 Tick 第一行被 return 掉, 抓帧里连 marker 都不会出现。
            // ForwordNode / SdfForwordNode / HitproxyNode 的 Visibles 同样走这条安全路径。
            var linker = VisiblesPinIn.FindInLinker();
            if (linker != null)
                CpuCullNode = linker.OutPin.GetNakedHostNode<TtCpuCullingNode>();
            // CpuCulling 在 TickSync 里才 Reset, 所以本节点 Tick 时 VisParameter 仍然有效;
            // 这里不做断言, 没连可视列表就静默不画(只报一次), 避免刷屏。
            if (CpuCullNode == null)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"ShellOutline({debugName}): Visibles pin is not linked to a TtCpuCullingNode, this pass will be skipped.");
            }
        }

        #region Parameters
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 16)]
        internal struct FOutlineParams
        {
            public void SetDefault()
            {
                Color = new Vector4(0.05f, 0.05f, 0.06f, 1.0f);
                Width = 2.0f;
                _Pad0 = 0.0f;
                _Pad1 = Vector2.Zero;
            }
            public Vector4 Color;
            public float Width;    // 像素宽度
            public float _Pad0;
            public Vector2 _Pad1;
        }
        internal FOutlineParams mParams = new FOutlineParams();

        [Category("ShellOutline")]
        [Rtti.Meta("")]
        public Vector4 OutlineColor
        {
            get => mParams.Color;
            set => mParams.Color = value;
        }
        [Category("ShellOutline")]
        [Rtti.Meta("")]
        [EGui.Controls.PropertyGrid.TtValueRange(0, 16)]
        [EGui.Controls.PropertyGrid.TtValueChangeStep(0.1f)]
        public float Width
        {
            get => mParams.Width;
            set => mParams.Width = value;
        }
        bool mOnlyToon = true;
        [Category("ShellOutline")]
        [Rtti.Meta("")]
        public bool OnlyToon
        {
            get => mOnlyToon;
            set => mOnlyToon = value;
        }
        #endregion

        #region Pipeline
        TtGpuPipeline mShellPipeline;
        public unsafe TtGpuPipeline GetOrCreateShellPipeline()
        {
            if (mShellPipeline != null)
                return mShellPipeline;

            var desc = new FGpuPipelineDesc();
            desc.SetDefault();

            // 只保留外扩出来的那一圈: 壳在真实轮廓内部整体位于真实表面之后, 深度测试会丢弃它。
            desc.m_Rasterizer.m_CullMode = ECullMode.CMD_FRONT;
            // 不加 DepthBias: 深度比较用的是 *_EQUAL(由 SetDefault 按 IsReverseZ 选),
            // 轮廓处壳与真实表面共面也能通过测试; 而 Bias 的正负号在 reverse-Z 下是反的,
            // 写错方向会把最该画的那一圈轮廓吃掉。

            // 只测不写: 壳的深度没有语义, 写进去会污染后续雾/体积/HZB 仍然读取的深度缓冲。
            desc.m_DepthStencil.m_DepthEnable = 1;
            desc.m_DepthStencil.m_DepthWriteMask = EDepthWriteMask.DSWM_ZERO;

            // 壳边缘按 alpha 淡出, 否则外轮廓会是硬台阶。
            desc.m_Blend.RenderTarget[0].BlendEnable = 1;
            desc.m_Blend.RenderTarget[0].SrcBlend = EBlend.BLD_SRC_ALPHA;
            desc.m_Blend.RenderTarget[0].DestBlend = EBlend.BLD_INV_SRC_ALPHA;

            mShellPipeline = TtEngine.Instance.GfxDevice.PipelineManager.GetPipelineState(
                TtEngine.Instance.GfxDevice.RenderContext, in desc);
            return mShellPipeline;
        }
        #endregion

        #region CBuffer
        public TtCbView CBOutline;
        public TtCbView GetOrCreateOutlineCBuffer(FEffectBinder binder)
        {
            if (CBOutline == null)
            {
                CBOutline = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(binder);
                // §1.1: 首帧必须全字段 + FlushDirty, 否则 GPU 读到未初始化数据。
                CBOutline.SetValue("ShellParams", in mParams);
                CBOutline.MarkDirty();
                CBOutline.FlushDirty();
                return CBOutline;
            }
            CBOutline.SetValue("ShellParams", in mParams);
            return CBOutline;
        }
        #endregion

        #region Render
        public TtGraphicsBuffers GBuffers { get; private set; }
        EPixelFormat mColorFormat = EPixelFormat.PXF_UNKNOWN;
        EPixelFormat mDepthFormat = EPixelFormat.PXF_UNKNOWN;

        unsafe void CreateBuffers(TtRenderPolicy policy)
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            // Load/Store 而不是 Clear: 本 pass 是在已着色的 HDR 结果上叠加描边, 且深度来自 base pass。
            var passDesc = new FRenderPassDesc();
            passDesc.NumOfMRT = 1;
            passDesc.AttachmentMRTs[0].Format = mColorFormat;
            passDesc.AttachmentMRTs[0].Samples = 1;
            passDesc.AttachmentMRTs[0].LoadAction = EFrameBufferLoadAction.LoadActionLoad;
            passDesc.AttachmentMRTs[0].StoreAction = EFrameBufferStoreAction.StoreActionStore;
            passDesc.m_AttachmentDepthStencil.Format = mDepthFormat;
            passDesc.m_AttachmentDepthStencil.Samples = 1;
            passDesc.m_AttachmentDepthStencil.LoadAction = EFrameBufferLoadAction.LoadActionLoad;
            passDesc.m_AttachmentDepthStencil.StoreAction = EFrameBufferStoreAction.StoreActionStore;
            passDesc.m_AttachmentDepthStencil.StencilLoadAction = EFrameBufferLoadAction.LoadActionLoad;
            passDesc.m_AttachmentDepthStencil.StencilStoreAction = EFrameBufferStoreAction.StoreActionStore;

            var renderPass = TtEngine.Instance.GfxDevice.RenderPassManager.GetPipelineState<FRenderPassDesc>(rc, in passDesc);

            GBuffers = new TtGraphicsBuffers();
            GBuffers.Initialize(policy, renderPass);
            GBuffers.SetRenderTarget(policy, 0, ColorPin);
            GBuffers.SetDepthStencil(policy, DepthPin);
            // 与 base pass 用同一个 TargetViewIdentifier 会让 atom 复用 base pass 的 drawcall(不同 PSO),
            // 所以壳必须要有自己的 view id 才能拿到独立的一批 drawcall。
            GBuffers.TargetViewIdentifier = new TtGraphicsBuffers.TtTargetViewIdentifier();
            GBuffers.SetSize(ColorPin.Attachement.Width, ColorPin.Attachement.Height);
        }

        public override void OnResize(TtRenderPolicy policy, float x, float y)
        {
            // 不用入参 (x,y): 上游 DirLighting 可能按 OutputScaleFactor 缩放输出,
            // 只有 pin 上的尺寸才和实际绑定的 RT 一致。
            if (ColorPin.Attachement.Width > 0 && ColorPin.Attachement.Height > 0)
                GBuffers?.SetSize(ColorPin.Attachement.Width, ColorPin.Attachement.Height);
        }

        public override void BeforeTick(TtRenderPolicy policy)
        {
            var colorFormat = ColorPin.Attachement.Format;
            var depthFormat = DepthPin.Attachement.Format;

            if (GBuffers != null && (mColorFormat != colorFormat || mDepthFormat != depthFormat))
            {
                GBuffers.Dispose();
                GBuffers = null;
            }
            if (GBuffers == null)
            {
                mColorFormat = colorFormat;
                mDepthFormat = depthFormat;
                CreateBuffers(policy);
            }

            // 建 GBuffers 的时刻可能早于 pin 拿到真实尺寸, 每帧按 pin 兜底同步一次
            // (只改 Viewport 与 PerViewportCBuffer, 很便宜)。
            if (ColorPin.Attachement.Width > 0 && ColorPin.Attachement.Height > 0)
                GBuffers?.SetSize(ColorPin.Attachement.Width, ColorPin.Attachement.Height);
        }

        // 每种跳过原因只报一次: 首次进入时能直接看出来是卡在哪一条, 之后不再刷日志。
        [System.Flags]
        enum ESkipReason
        {
            None = 0,
            NoShading = 1,
            NoCullNode = 2,
            NoGBuffers = 4,
            NoDepth = 8,
        }
        ESkipReason mLoggedSkip = ESkipReason.None;
        void LogSkipOnce(ESkipReason reason, string msg)
        {
            if ((mLoggedSkip & reason) != 0)
                return;
            mLoggedSkip |= reason;
            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                $"ShellOutline: {msg}, pass skipped.");
        }

        public override unsafe void Tick(GamePlay.TtWorld world, TtRenderPolicy policy, NxRHI.TtCommandList frameCmdList, bool bClear)
        {
            if (mShading == null)
            {
                LogSkipOnce(ESkipReason.NoShading, "shading env is null");
                return;
            }
            if (CpuCullNode == null)
            {
                LogSkipOnce(ESkipReason.NoCullNode, "Visibles is not linked to a TtCpuCullingNode");
                return;
            }
            if (GBuffers == null)
            {
                LogSkipOnce(ESkipReason.NoGBuffers, "graphics buffers are null");
                return;
            }
            // 没拿到深度就没有"壳在表面之后"这个前提, 画出来会是实心块, 宁可不画。
            if (GetAttachBuffer(DepthPin)?.Dsv == null)
            {
                LogSkipOnce(ESkipReason.NoDepth, "DepthStencil attachment has no DSV");
                return;
            }

            var cmdlist = NxRHI.TtCommandList.GetCmdList();
            using (new NxRHI.TtCmdListScope(cmdlist, "ShellOutline"))
            {
                GBuffers.BuildFrameBuffers(policy);

                var passClears = new FRenderPassClears();
                passClears.SetDefault();
                passClears.ClearFlags = (ERenderPassClearFlags)0;

                cmdlist.SetViewport(in GBuffers.Viewport);
                var scissor = new FScissorRect();
                scissor.MinX = 0;
                scissor.MinY = 0;
                scissor.MaxX = (int)GBuffers.Viewport.Width;
                scissor.MaxY = (int)GBuffers.Viewport.Height;
                cmdlist.SetScissor(in scissor);

                cmdlist.BeginPass(GBuffers.FrameBuffers, in passClears, "ShellOutline");

                var visibleMeshes = CpuCullNode.VisParameter.VisibleMeshes;
                foreach (var i in visibleMeshes)
                {
                    if (i.DrawMode == FVisibleMesh.EDrawMode.Instance)
                        continue;
                    if (i.Mesh == null)
                        continue;

                    foreach (var j in i.Mesh.SubMeshes)
                    {
                        foreach (var k in j.Atoms)
                        {
                            if (k == null || k.Material == null)
                                continue;
                            // meshlet atom 走的是 DispatchMesh + TtDeferredOpaqueMeshlets, 喂给顶点着色器
                            // 会是垃圾数据, 直接跳过。
                            if (k.MeshPrimitives == null || k.MeshPrimitives.Meshlets != null)
                                continue;
                            // 只给不透明层描边: 半透(头发/布料)的外扩壳会画出实心轮廓, 那是错的。
                            if (k.Material.RenderLayer != ERenderLayer.RL_Opaque)
                                continue;
                            if (mOnlyToon && k.Material.ShadingMode != Shader.TtMaterial.EShadingMode.Toon)
                                continue;

                            var drawcall = k.GetDrawCall(cmdlist.mCoreObject, GBuffers, policy, this);
                            if (drawcall == null)
                                continue;

                            cmdlist.PushGpuDraw(drawcall);
                        }
                    }
                }

                cmdlist.FlushDraws();
                cmdlist.EndPass();
            }
            policy.CommitCommandList(cmdlist, "ShellOutline");
        }
        #endregion

        public override void Dispose()
        {
            CoreSDK.DisposeObject(ref CBOutline);
            GBuffers?.Dispose();
            GBuffers = null;
            base.Dispose();
        }
    }
}
