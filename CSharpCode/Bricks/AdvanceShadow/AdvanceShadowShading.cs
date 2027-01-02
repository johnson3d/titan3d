using EngineNS.GamePlay;
using EngineNS.GamePlay.Scene;
using EngineNS.Graphics.Mesh;
using EngineNS.Graphics.Pipeline;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.NxRHI;
using EngineNS.Thread.Async;
using System;
using System.Collections.Generic;
using System.ComponentModel;
//using Microsoft.Toolkit.HighPerformance.Buffers;

namespace EngineNS.Bricks.AdvanceShadow
{
    public class TtAdvanceShadowShading : Graphics.Pipeline.Shader.TtGraphicsShadingEnv
    {
        public TtAdvanceShadowShading()
        {
            CodeName = RName.GetRName("shaders/ShadingEnv/Sys/SSM.cginc", RName.ERNameType.Engine);
        }
        public override NxRHI.EVertexStreamType[] GetNeedStreams()
        {
            return new NxRHI.EVertexStreamType[] { NxRHI.EVertexStreamType.VST_Position, NxRHI.EVertexStreamType.VST_UV, };
        }
        public override EPixelShaderInput[] GetPSNeedInputs()
        {
            return new EPixelShaderInput[] {
                EPixelShaderInput.PST_Position,
                //EPixelShaderInput.PST_Custom0,//for test
            };
        }
        public override void OnBuildDrawCall(TtRenderPolicy policy, NxRHI.TtGraphicDraw drawcall)
        {
            var shadowMapNode = drawcall.TagObject as TtAdvanceShadowMapNode;

            drawcall.mCoreObject.BindPipeline(TtEngine.Instance.GfxDevice.RenderContext.mCoreObject, shadowMapNode.DepthRaster.mCoreObject);
        }
        public override void OnDrawCall(ICommandList cmd, TtGraphicDraw drawcall, TtRenderPolicy policy, TtRenderMesh.TtAtom atom)
        {
            var rdgnd = drawcall.TagObject as TtAdvanceShadowMapNode;

            var index = drawcall.FindBinder("cbAdvanceShadow");
            if (index.IsValidPointer)
            {
                drawcall.BindCBV(index, rdgnd.mDirLightingCBV);
            }
            rdgnd.OnDrawCall(this, cmd, drawcall, policy, atom);
        }
    }

    public class TtESMShading : Graphics.Pipeline.Shader.TtGraphicsShadingEnv
    {
        public TtPermutationItem DisableESM { get; set; }
        public TtPermutationItem LinearizeDepth { get; set; }

        public TtESMShading()
        {
            CodeName = RName.GetRName("shaders/Bricks/AdvanceShadow/ESM.cginc", RName.ERNameType.Engine);

            this.BeginPermutaion();
            DisableESM = this.PushPermutation<EPermutation_Bool>("DISABLE_ESM", (int)EPermutation_Bool.BitWidth);
            DisableESM.SetValue((int)EPermutation_Bool.FalseValue);
            LinearizeDepth = this.PushPermutation<EPermutation_Bool>("LINEARIZE_DEPTH", (int)EPermutation_Bool.BitWidth);
            LinearizeDepth.SetValue((int)EPermutation_Bool.FalseValue);
        }
        public override NxRHI.EVertexStreamType[] GetNeedStreams()
        {
            return new NxRHI.EVertexStreamType[] { NxRHI.EVertexStreamType.VST_Position, NxRHI.EVertexStreamType.VST_UV, };
        }
        public override void OnBuildDrawCall(TtRenderPolicy policy, NxRHI.TtGraphicDraw drawcall)
        {
            
        }
        public override void OnDrawCall(ICommandList cmd, TtGraphicDraw drawcall, TtRenderPolicy policy, TtRenderMesh.TtAtom atom)
        {
            var rdgnd = drawcall.TagObject as TtRenderGraphNode;

            rdgnd.OnDrawCall(this, cmd, drawcall, policy, atom);
        }
    }

    [Bricks.CodeBuilder.ContextMenu("AdvanceShadow", "Shadow\\AdvanceShadow", Bricks.RenderPolicyEditor.TtPolicyGraph.RGDEditorKeyword)]
    public class TtAdvanceShadowMapNode : TAuxRenderGraphNode<TtAdvanceShadowMapNode>
    {
        public TtRenderGraphPin DepthPinOut = TtRenderGraphPin.CreateOutput("Depth", false, EPixelFormat.PXF_R16_FLOAT, NxRHI.EBufferType.BFT_RTV | NxRHI.EBufferType.BFT_SRV);//or D32
        public TtRenderGraphPin SelfNodePinOut = TtRenderGraphPin.CreateOutput("Self", false, EPixelFormat.PXF_UNKNOWN, NxRHI.EBufferType.BFT_NONE);
        bool mIsDepth32 = false;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool IsDepth32
        {
            get => mIsDepth32;
            set
            {
                mIsDepth32 = value;
            }
        }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int PageResolution { get; set; } = 128;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int PoolDimPages { get; set; } = 16;

        /// <summary>
        /// Maximum age (in frames) before an unrequested cached page is evicted.
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public uint PageMaxAge { get; set; } = 30;

        /// <summary>
        /// Enable directional light shadow via Clipmap.
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool EnableDirLightShadow { get; set; } = true;

        /// <summary>
        /// Enable local point light cube-face shadows in the shared VSM page pool.
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool EnableLocalLightShadow { get; set; } = true;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("LocalShadow")]
        public int MaxLocalShadowLights { get; set; } = 24;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("LocalShadow")]
        public int MaxLocalShadowFacesPerFrame { get; set; } = 36;

        /// <summary>
        /// Enable Exponential Shadow Maps. When false, uses traditional depth comparison.
        /// Disabling ESM is useful for debugging depth precision issues with R16F.
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public bool EnableESM
        {
            get => mEnableESM;
            set
            {
                if (mEnableESM == value)
                    return;
                mEnableESM = value;
                if (mEsmShading != null)
                {
                    mEsmShading.DisableESM.SetValue(value ? (uint)EPermutation_Bool.FalseValue : (uint)EPermutation_Bool.TrueValue);
                    mEsmShading.UpdatePermutation().AddWaitTask();
                }
            }
        }
        private bool mEnableESM = true;

        /// <summary>
        /// PCF kernel half-size when ESM is disabled. 1=3x3, 2=5x5, 3=7x7, etc.
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public int PcfRadius { get; set; } = 2;

        /// <summary>
        /// Depth bias for PCF shadow comparison to reduce shadow acne.
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public float PcfDepthBias { get; set; } = 0.005f;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("ESM")]
        public float EsmConstant { get; set; } = 80.0f;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("ESM")]
        public float MaxExp { get; set; } = 50.0f;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("ESM")]
        public float GaussSigma { get; set; } = 1.5f;

        // ---- Virtual Shadow Map Page Pool (Phase 1) ----
        public TtVSMPagePool PagePool { get; private set; }

        // ---- Phase 4: Clipmap for Directional Light ----
        public TtVSMClipmap Clipmap { get; private set; }

        [Rtti.Meta("")]
        [System.ComponentModel.Category("Clipmap")]
        public int ClipmapLevelCount
        {
            get => mClipmapLevelCount;
            set
            {
                if (mClipmapLevelCount == value)
                    return;
                mClipmapLevelCount = value;
                RebuildClipmap();
            }
        }
        private int mClipmapLevelCount = 8;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("Clipmap")]
        public float ClipmapBaseHalfExtent
        {
            get => mClipmapBaseHalfExtent;
            set
            {
                if (MathF.Abs(mClipmapBaseHalfExtent - value) < 1e-6f)
                    return;
                mClipmapBaseHalfExtent = value;
                RebuildClipmap();
            }
        }
        private float mClipmapBaseHalfExtent = 8.0f;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("Clipmap")]
        public int ClipmapPagesPerDim
        {
            get => mClipmapPagesPerDim;
            set
            {
                if (mClipmapPagesPerDim == value)
                    return;
                mClipmapPagesPerDim = value;
                RebuildClipmap();
            }
        }
        private int mClipmapPagesPerDim = 4;

        // ---- Clipmap Debug (read-only, shown in Inspector) ----
        [System.ComponentModel.Category("Clipmap Debug")]
        public int ClipmapDirtyPages => Clipmap?.DirtyPageCount ?? 0;

        [System.ComponentModel.Category("Clipmap Debug")]
        public int ClipmapMappedPages => Clipmap?.MappedPageCount ?? 0;

        [System.ComponentModel.Category("Clipmap Debug")]
        public int ClipmapCachedPages => Clipmap?.CachedPageCount ?? 0;

        [System.ComponentModel.Category("Clipmap Debug")]
        public int ClipmapTotalVirtualPages => Clipmap?.TotalVirtualPages ?? 0;

        [System.ComponentModel.Category("Clipmap Debug")]
        public int PagePoolAllocated => PagePool?.AllocatedPageCount ?? 0;

        [System.ComponentModel.Category("Clipmap Debug")]
        public int PagePoolFree => PagePool?.FreePageCount ?? 0;

        // ---- Legacy resources kept for single-page depth pass (per-page rendering scratch) ----
        public TtTexture PageDepthTexture;
        public TtSrView PageDepthTextureSRV;
        public TtDepthStencilView PageDepthTextureDSV;

        public NxRHI.TtTexture DepthTextureArray;
        public NxRHI.TtSrView DepthTextureArraySRV;
        public TtAdvanceShadowShading mShadowShading;
        public TtESMShading mEsmShading;
        public TtESMShading mPointLinearShading;
        public NxRHI.TtGpuPipeline DepthRaster;
        public TtGraphicsBuffers mGBuffer;
        public TtRenderTargetView[] mRtViews;
        public TtSrView[] mDebuggerSRViews;
        public TtAttachBuffer DepthAttachment = new TtAttachBuffer();

        public TtCbView mDirLightingCBV = null;

        // Per-clipmap-page VP matrix + near/far, uploaded each frame for shadow projection
        public TtCpu2GpuBuffer<FVSMClipmapPageData> ClipmapPageDataBuffer;

        public Graphics.Mesh.TtRenderMesh ESMScreenMesh;
        public Graphics.Mesh.TtRenderMesh PointLinearScreenMesh;
        public TtGraphicsBuffers mDrawScreenGBuffers { get; protected set; } = new TtGraphicsBuffers();
        public TtAdvanceShadowMapNode()
        {
            Name = "AdvShadowMap";
        }
        public override void Dispose()
        {
            ClipmapPageDataBuffer?.Dispose();
            ClipmapPageDataBuffer = null;

            PagePool?.Dispose();
            PagePool = null;

            if (mPointFaceCameras != null)
            {
                foreach (var cam in mPointFaceCameras)
                    cam?.Dispose();
                mPointFaceCameras = null;
            }

            if (mRtViews != null)
            {
                foreach (var view in mRtViews)
                {
                    view.Dispose();
                }
                mRtViews = null;
            }
            CoreSDK.DisposeObject(ref DepthTextureArray);
            base.Dispose();
        }
        public override void InitNodePins()
        {
            AddOutput(DepthPinOut);
            AddOutput(SelfNodePinOut);
            SelfNodePinOut.LinkType = "AdvShadow";
        }
        public override TtGraphicsShadingEnv GetPassShading(TtRenderMesh.TtAtom atom = null)
        {
            if (atom?.SubMesh?.Mesh?.Tag is TtESMShading esm)
                return esm;
            else
                return mShadowShading;
        }
        public override async Thread.Async.TtTask Initialize(TtRenderPolicy policy, string debugName)
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            mShadowShading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtAdvanceShadowShading>();
            mEsmShading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtESMShading>();
            {
                mEsmShading.DisableESM.SetValue(this.EnableESM ? (uint)EPermutation_Bool.FalseValue : (uint)EPermutation_Bool.TrueValue);
                mEsmShading.LinearizeDepth.SetValue((uint)EPermutation_Bool.FalseValue);
                await mEsmShading.UpdatePermutation();
            }
            mPointLinearShading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtESMShading>();
            {
                mPointLinearShading.DisableESM.SetValue((uint)EPermutation_Bool.TrueValue);
                mPointLinearShading.LinearizeDepth.SetValue((uint)EPermutation_Bool.TrueValue);
                await mPointLinearShading.UpdatePermutation();
            }

            FTextureDesc desc = new FTextureDesc();
            desc.SetDefault();
            desc.BindFlags = EBufferType.BFT_SRV | EBufferType.BFT_DSV;
            desc.Width = (uint)PageResolution;
            desc.Height = (uint)PageResolution;
            desc.MipLevels = 1;
            desc.Format = (DepthPinOut.Attachement.Format == EPixelFormat.PXF_R16_FLOAT) ? EPixelFormat.PXF_D16_UNORM : EPixelFormat.PXF_D32_FLOAT;
            DepthPinOut.Attachement.Width = desc.Width;
            DepthPinOut.Attachement.Height = desc.Height;
            PageDepthTexture = rc.CreateTexture(in desc);
            PageDepthTexture.SetDebugName("AdvShadowDepth");

            FSrvDesc srvDesc = new FSrvDesc();
            srvDesc.SetTexture2D();
            srvDesc.Format = desc.Format;
            srvDesc.Texture2D.MipLevels = desc.MipLevels;
            srvDesc.Texture2D.MostDetailedMip = 0;
            PageDepthTextureSRV = rc.CreateSRV(PageDepthTexture, in srvDesc);

            var dsDesc = new FDsvDesc();
            dsDesc.SetDefault();
            dsDesc.Type = NxRHI.EDsvType.DSV_Texture2D;
            dsDesc.Format = desc.Format;
            dsDesc.Width = desc.Width;
            dsDesc.Height = desc.Height;
            dsDesc.MipLevel = 0;
            PageDepthTextureDSV = rc.CreateDSV(PageDepthTexture, in dsDesc);

            BuildGBuffer(policy, desc.Format);

            var dpRastDesc = new NxRHI.FGpuPipelineDesc();
            dpRastDesc.SetDefault();
            dpRastDesc.m_Rasterizer.m_DepthBias = 1;
            dpRastDesc.m_Rasterizer.m_SlopeScaledDepthBias = 2.0f;
            DepthRaster = TtEngine.Instance.GfxDevice.PipelineManager.GetPipelineState(rc, in dpRastDesc);

            ESMScreenMesh = Graphics.Pipeline.Common.TtSceenSpaceNode.CreateScreenMesh(null);
            ESMScreenMesh.Tag = mEsmShading;
            PointLinearScreenMesh = Graphics.Pipeline.Common.TtSceenSpaceNode.CreateScreenMesh(null);
            PointLinearScreenMesh.Tag = mPointLinearShading;

            if (this.Enable)
                this.Enable = true;

            InitializePagePool();
            InitializeDepthTextureArray();
        }
        private int LocalLightVirtualPageOffset => Clipmap?.TotalVirtualPages ?? 0;
        private void InitializePagePool()
        {
            if (PagePool != null)
                return;

            var config = new FVSMPoolConfig
            {
                PageResolution = this.PageResolution,
                PoolDimPages = this.PoolDimPages,
            };

            var clipConfig = FVSMClipmapConfig.CreateDefault();
            clipConfig.LevelCount = this.ClipmapLevelCount;
            clipConfig.BaseHalfExtent = this.ClipmapBaseHalfExtent;
            clipConfig.PagesPerDim = this.ClipmapPagesPerDim;
            clipConfig.PageResolution = this.PageResolution;
            int clipmapVirtualPages = clipConfig.TotalVirtualPages;
            int localLightVirtualPages = Math.Max(0, MaxLocalShadowLights) * 6;

            int maxVirtualPages = clipmapVirtualPages + localLightVirtualPages;
            PagePool = new TtVSMPagePool();
            PagePool.Initialize(maxVirtualPages, in config);

            InitializeClipmap(0);
        }

        /// <summary>
        /// Initialize the directional light clipmap. Uses the shared PagePool.
        /// </summary>
        /// <param name="virtualPageOffset">Offset to avoid overlap with QTree virtual page indices.</param>
        private void InitializeClipmap(int virtualPageOffset)
        {
            if (Clipmap != null || PagePool == null)
                return;

            var clipConfig = new FVSMClipmapConfig
            {
                LevelCount = this.ClipmapLevelCount,
                BaseHalfExtent = this.ClipmapBaseHalfExtent,
                PagesPerDim = this.ClipmapPagesPerDim,
                PageResolution = this.PageResolution,
            };

            Clipmap = new TtVSMClipmap();
            Clipmap.Initialize(in clipConfig, PagePool);
            Clipmap.VirtualPageOffset = virtualPageOffset;

            // Create per-page data buffer for shader (VP matrix + near/far per clipmap page)
            int totalClipmapPages = clipConfig.TotalVirtualPages;
            ClipmapPageDataBuffer = new TtCpu2GpuBuffer<FVSMClipmapPageData>();
            ClipmapPageDataBuffer.Initialize(NxRHI.EBufferType.BFT_SRV);
            ClipmapPageDataBuffer.SetSize(totalClipmapPages);
        }

        /// <summary>
        /// Destroy and recreate the Clipmap, PagePool, and related GPU buffers
        /// so that runtime changes to ClipmapLevelCount / BaseHalfExtent / PagesPerDim take effect.
        /// Safe to call before first initialization (early-out if QTree not yet available).
        /// </summary>
        private void RebuildClipmap()
        {
            if (PagePool == null)
                return;

            // Tear down Clipmap + its per-page data buffer
            ClipmapPageDataBuffer?.Dispose();
            ClipmapPageDataBuffer = null;
            Clipmap?.Dispose();
            Clipmap = null;

            // Tear down PagePool (virtual page count depends on clipmap config)
            PagePool?.Dispose();
            PagePool = null;

            // Force the CBV to be recreated on next draw so it picks up new pool/clipmap params
            mDirLightingCBV = null;

            // Re-initialize both (InitializePagePool calls InitializeClipmap internally)
            InitializePagePool();
        }

        /// <summary>
        /// Create the DepthTextureArray and associated views. Called once after PagePool init.
        /// </summary>
        private void InitializeDepthTextureArray()
        {
            if (DepthTextureArray != null || PagePool == null)
                return;

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            int totalSlices = PagePool.Config.TotalPhysicalPages;

            FTextureDesc desc = new FTextureDesc();
            desc.SetDefault();
            desc.BindFlags = EBufferType.BFT_SRV | EBufferType.BFT_RTV;
            desc.Width = (uint)PageResolution;
            desc.Height = (uint)PageResolution;
            desc.MipLevels = 1;
            desc.ArraySize = (uint)totalSlices;
            desc.Format = DepthPinOut.Attachement.Format;
            DepthPinOut.Attachement.Width = desc.Width;
            DepthPinOut.Attachement.Height = desc.Height;
            DepthTextureArray = rc.CreateTexture(in desc);
            DepthTextureArray.SetDebugName("AdvShadowDepthArray");

            FSrvDesc srvDesc = new FSrvDesc();
            srvDesc.SetTexture2DArray();
            srvDesc.Format = desc.Format;
            srvDesc.Texture2DArray.MipLevels = desc.MipLevels;
            srvDesc.Texture2DArray.ArraySize = desc.ArraySize;
            srvDesc.Texture2DArray.FirstArraySlice = 0;
            srvDesc.Texture2DArray.MostDetailedMip = 0;
            DepthTextureArraySRV = rc.CreateSRV(DepthTextureArray, in srvDesc);

            if (mDebuggerSRViews != null)
            {
                foreach (var view in mDebuggerSRViews)
                    view.Dispose();
            }
            mDebuggerSRViews = new TtSrView[totalSlices];
            for (int i = 0; i < mDebuggerSRViews.Length; i++)
            {
                var srvDesc1 = new FSrvDesc();
                srvDesc1.SetTexture2DArray();
                srvDesc1.Format = desc.Format;
                srvDesc1.Texture2DArray.MostDetailedMip = 0;
                srvDesc1.Texture2DArray.MipLevels = 1;
                srvDesc1.Texture2DArray.FirstArraySlice = (uint)i;
                srvDesc1.Texture2DArray.ArraySize = 1;
                mDebuggerSRViews[i] = rc.CreateSRV(DepthTextureArray, in srvDesc1);
            }

            if (mRtViews != null)
            {
                foreach (var view in mRtViews)
                    view.Dispose();
            }
            mRtViews = new TtRenderTargetView[totalSlices];
            for (int i = 0; i < mRtViews.Length; i++)
            {
                var rtvDesc = new FRtvDesc();
                rtvDesc.SetTexture2D();
                rtvDesc.Type = NxRHI.ERtvType.RTV_Texture2DArray;
                rtvDesc.Format = desc.Format;
                rtvDesc.Width = desc.Width;
                rtvDesc.Height = desc.Height;
                rtvDesc.Texture2DArray.MipSlice = 0;
                rtvDesc.Texture2DArray.FirstArraySlice = (uint)i;
                rtvDesc.Texture2DArray.ArraySize = 1;
                mRtViews[i] = rc.CreateRTV(DepthTextureArray, in rtvDesc);
            }
        }

        public unsafe void BuildGBuffer(TtRenderPolicy policy, EPixelFormat dsFormat)
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            {
                var PassDesc = new NxRHI.FRenderPassDesc();
                PassDesc.NumOfMRT = 0;

                PassDesc.m_AttachmentDepthStencil.Format = dsFormat;
                PassDesc.m_AttachmentDepthStencil.Samples = 1;
                PassDesc.m_AttachmentDepthStencil.LoadAction = NxRHI.EFrameBufferLoadAction.LoadActionClear;
                PassDesc.m_AttachmentDepthStencil.StoreAction = NxRHI.EFrameBufferStoreAction.StoreActionStore;
                PassDesc.m_AttachmentDepthStencil.StencilLoadAction = NxRHI.EFrameBufferLoadAction.LoadActionClear;
                PassDesc.m_AttachmentDepthStencil.StencilStoreAction = NxRHI.EFrameBufferStoreAction.StoreActionStore;
                NxRHI.TtRenderPass RenderPass = TtEngine.Instance.GfxDevice.RenderPassManager.GetPipelineState<NxRHI.FRenderPassDesc>(rc, in PassDesc);

                mGBuffer = new TtGraphicsBuffers();
                mGBuffer.Initialize(policy, RenderPass);
                mGBuffer.TargetViewIdentifier = new TtGraphicsBuffers.TtTargetViewIdentifier();
                mGBuffer.SetSize(PageResolution, PageResolution);
            }
            {
                var PassDesc = new NxRHI.FRenderPassDesc();
                PassDesc.NumOfMRT = 1;
                PassDesc.AttachmentMRTs[0].Format = (dsFormat == EPixelFormat.PXF_D16_UNORM) ? EPixelFormat.PXF_R16_FLOAT : EPixelFormat.PXF_R32_FLOAT;
                PassDesc.AttachmentMRTs[0].Samples = 1;
                PassDesc.AttachmentMRTs[0].LoadAction = NxRHI.EFrameBufferLoadAction.LoadActionClear;
                PassDesc.AttachmentMRTs[0].StoreAction = NxRHI.EFrameBufferStoreAction.StoreActionStore;

                var RenderPass = TtEngine.Instance.GfxDevice.RenderPassManager.GetPipelineState<NxRHI.FRenderPassDesc>(rc, in PassDesc);
                mDrawScreenGBuffers.Initialize(policy, RenderPass);
                mDrawScreenGBuffers.TargetViewIdentifier = new TtGraphicsBuffers.TtTargetViewIdentifier();
                mDrawScreenGBuffers.SetSize(PageResolution, PageResolution);
            }
        }
        // Independent shadow caster list for Clipmap (rebuilt each frame)
        private List<GamePlay.Scene.TtNode> mShadowCasters = new List<GamePlay.Scene.TtNode>();
        private List<GamePlay.Scene.TtPointLightNode> mShadowPointLights = new List<GamePlay.Scene.TtPointLightNode>();
        private TtCamera[] mPointFaceCameras;
        private readonly Dictionary<int, int> mLightCasterHashes = new Dictionary<int, int>();
        private int mPointShadowLightCursor = 0;

        private static readonly Vector3[] sCubeFaceDirs = new Vector3[]
        {
            new Vector3( 1,  0,  0), // +X
            new Vector3(-1,  0,  0), // -X
            new Vector3( 0,  1,  0), // +Y
            new Vector3( 0, -1,  0), // -Y
            new Vector3( 0,  0,  1), // +Z
            new Vector3( 0,  0, -1), // -Z
        };
        private static readonly Vector3[] sCubeFaceUps = new Vector3[]
        {
            new Vector3(0,  1,  0), // +X
            new Vector3(0,  1,  0), // -X
            new Vector3(0,  0, -1), // +Y
            new Vector3(0,  0,  1), // -Y
            new Vector3(0,  1,  0), // +Z
            new Vector3(0,  1,  0), // -Z
        };

        /// <summary>
        /// True when clipmap dirty pages were actually rendered this frame.
        /// Consumed by OnDirLightingDrawCall to fill cbAdvanceShadow.ClipmapValid:
        /// receivers must be treated as lit when false (stale pages = uninitialized depth).
        /// Reset at the beginning of each Tick, set after DrawClipmapDirtyPages runs.
        /// </summary>
        public bool ClipmapRenderedThisFrame;
        /// <summary>
        /// True when local point light shadows have valid cached/rendered pages in the pool.
        /// </summary>
        public bool LocalLightShadowValidThisFrame;
        public GamePlay.TtWorld.TtVisParameter mVisParameter = new GamePlay.TtWorld.TtVisParameter();
        private static TtMaterial.ELightChannels GetCasterLightChannels(GamePlay.Scene.TtNode node)
        {
            if (node is GamePlay.Scene.TtMeshNode mn)
                return mn.LightChannels;
            return TtMaterial.ELightChannels.Channel0;
        }

        public override unsafe void Tick(GamePlay.TtWorld world, TtRenderPolicy policy, NxRHI.TtCommandList frameCmdList, bool bClear)
        {
            // Reset per-frame "did we render" flags before anything can early-out.
            // OnDirLightingDrawCall reads them later in the same frame.
            ClipmapRenderedThisFrame = false;
            LocalLightShadowValidThisFrame = false;

            // Collect shadow casters every frame (handles spawn/destroy)
            mShadowCasters.Clear();
            mShadowPointLights.Clear();
            world.Root.IterateNodes(static (node, arg) =>
            {
                var self = arg as TtAdvanceShadowMapNode;
                if (node is GamePlay.Scene.TtPointLightNode pl)
                {
                    if (pl.IsCastShadow && pl.LightData != null && pl.LightData.Radius > 0.1f)
                        self.mShadowPointLights.Add(pl);
                    return true;
                }
                if (node.IsCastShadow)
                {
                    self.mShadowCasters.Add(node);
                }
                return true;
            }, this);

            InitializePagePool();
            InitializeDepthTextureArray();

            var attachment = ImportAttachment(DepthPinOut, DepthAttachment);
            attachment.GpuResource = DepthTextureArray;

            // PagePool frame begin: evict stale pages and prepare for new allocations
            if (PagePool != null)
            {
                PagePool.BeginFrame();
                PagePool.EvictStalePages(PageMaxAge);
            }

            {
                if (EnableDirLightShadow && Clipmap != null)
                {
                    Clipmap.MarkAllPagesDirty();

                    if (policy.DefaultCamera != null)
                    {
                        var camPos = policy.DefaultCamera.GetPosition() - world.CameraOffset;
                        Clipmap.Update(this, in camPos, world.DirectionLight.Direction);
                    }
                }

                policy.QueueCmd((TtRCmdQueue queue, ref FRCmdInfo info) =>
                {
                    TtEngine.Instance.GfxDevice.RenderContext.GpuQueue.BeginEvent("AdvShadowDrawShadowMap");
                }, "BeginAdvShadowDrawShadowMap");

                // ---- Directional light path: Clipmap dirty pages ----
                if (EnableDirLightShadow)
                {
                    if (Clipmap != null && Clipmap.DirtyPages.Count > 0)
                    {
                        DrawClipmapDirtyPages(world, policy);
                        ClipmapRenderedThisFrame = true;
                    }
                }

                // ---- Local lights path: PointLight cube faces in shared PagePool ----
                if (EnableLocalLightShadow && policy.EnableLocalLights && PagePool != null)
                {
                    LocalLightShadowValidThisFrame = DrawLocalPointLightShadows(world, policy);
                }
                else
                {
                    for (int i = 0; i < mShadowPointLights.Count; i++)
                        mShadowPointLights[i].ShadowVirtualPageBase = -1;
                }

                policy.QueueCmd((TtRCmdQueue queue, ref FRCmdInfo info) =>
                {
                    TtEngine.Instance.GfxDevice.RenderContext.GpuQueue.EndEvent("AdvShadowDrawShadowMap");
                }, "EndAdvShadowDrawShadowMap");
            }

            // After rendering, mark pages as cached and flush page table to GPU
            if (PagePool != null)
            {
                // Mark Clipmap pages cached
                Clipmap?.MarkRenderedPagesCached();

                PagePool.ClearRenderFlags();
            }

            mVisParameter.ClearVisibles();
        }

        // Camera pool for clipmap page rendering (each dirty page needs its own CBuffer)
        
        private TtCamera GetClipmapPageCamera(int index)
        {
            return this.Clipmap.mClipmapPageCameras[index];
        }

        /// <summary>
        /// Build 4 cull planes for a clipmap page, identical to QTree's BuildCullPlanes.
        /// Each plane is formed by extruding a page edge along the light direction.
        /// A caster fully outside any plane cannot cast shadow into this page.
        /// </summary>
        private static unsafe void BuildPageCullPlanes(in Vector3 lightDir, float pageMinX, float pageMaxX, float pageMinZ, float pageMaxZ, DPlane[] pageCullPlanes)
        {
            // Planes 0,2: edges along Z axis → normal = cross(UnitZ, lightDir)
            var norm = Vector3.Cross(in Vector3.UnitZ, in lightDir);
            norm.Normalize();
            var normD = norm.AsDVector();
            pageCullPlanes[0] = new DPlane(new DVector3(pageMinX, 0, pageMinZ), normD);
            pageCullPlanes[2] = new DPlane(new DVector3(pageMaxX, 0, pageMaxZ), normD);

            // Planes 1,3: edges along X axis → normal = cross(UnitX, lightDir)
            norm = Vector3.Cross(in Vector3.UnitX, in lightDir);
            norm.Normalize();
            normD = norm.AsDVector();
            pageCullPlanes[1] = new DPlane(new DVector3(pageMaxX, 0, pageMaxZ), normD);
            pageCullPlanes[3] = new DPlane(new DVector3(pageMinX, 0, pageMinZ), normD);

            // Flip normals so page center is on the inside (negative half-space)
            double centerX = (pageMinX + pageMaxX) * 0.5;
            double centerZ = (pageMinZ + pageMaxZ) * 0.5;
            var center3D = new DVector3(centerX, 0, centerZ);
            for (int i = 0; i < 4; i++)
            {
                if (DPlane.DotCoordinate(pageCullPlanes[i], center3D) > 0)
                {
                    pageCullPlanes[i].Normal = -pageCullPlanes[i].Normal;
                    pageCullPlanes[i].D = -pageCullPlanes[i].D;
                }
            }
        }

        private unsafe void DrawClipmapDirtyPages(GamePlay.TtWorld world, TtRenderPolicy policy)
        {
            mVisParameter.CullType = GamePlay.TtWorld.TtVisParameter.EVisCull.Shadow;
            mVisParameter.World = world;
            mVisParameter.IsGatherVisibleNodes = false;

            // Clear all dirty page entries so pages with no casters won't use stale VP matrices.
            // Shader checks pageData.ZFar <= 0 and returns 1.0 (lit) for invalid pages.
            FVSMClipmapPageData pageData;
            foreach (var dp in Clipmap.DirtyPages)
            {
                int idx = Clipmap.GetLocalPageIndex(in dp);
                pageData.mViewProj = Matrix.Identity;
                pageData.mZNear = 0;
                pageData.mZFar = 0;
                pageData.mPad0 = 0;
                pageData.mPad1 = 0;
                ClipmapPageDataBuffer.UpdateData(idx, in pageData);
            }

            // The per-page caster gather needs a valid CullCamera (terrain FrustumCull skips
            // everything when CullCamera==null), but the tight page camera can only be built
            // AFTER the gather (it needs mergedAABB). Previously CullCamera was null/stale at
            // gather time, so every page found zero visible meshes and no shadow page was ever
            // rendered (rdc: AdvShadowDrawShadowMap region with zero GPU commands).
            // Break the deadlock: build a provisional camera from the union of all caster
            // AABBs first, gather with it, then rebuild the tight camera for the final render.
            // Caster AABBs are absolute world space, while the page cameras, the clipmap center and
            // the shader's WorldPos all work in CameraOffset-relative space - shift by renderOffset
            // below so the two sides meet in the same space.
            var renderOffset = world.CameraOffset;
            var provisionalAABB = new DBoundingBox();
            provisionalAABB.InitEmptyBox();
            for (int i = 0; i < mShadowCasters.Count; i++)
            {
                provisionalAABB.Merge(in mShadowCasters[i].BoundVolume.AbsAABB);
            }
            // Translating the union is equivalent to translating every box, so shift just once here.
            provisionalAABB.Minimum -= renderOffset;
            provisionalAABB.Maximum -= renderOffset;

            foreach (var dirtyPage in Clipmap.DirtyPages)
            {
                // 1) Compute page bounds in light-view XY space for precise culling
                Clipmap.GetPageLightViewBounds(in dirtyPage, out float pageLVMinX, out float pageLVMaxX, out float pageLVMinY, out float pageLVMaxY);

                int localIndex = Clipmap.GetLocalPageIndex(in dirtyPage);

                // 2) Provisional camera (conservative depth range from all casters) so the
                //    gather below has a valid frustum to cull against
                var pageCamera = GetClipmapPageCamera(localIndex);
                // 预演相机只用于 CPU 剔除, 不提交 cbPerCamera (bFlushCb:false), 避免同帧对同一 cbPerCamera
                // 先 Auto/预演写入再 Immediately 最终写入导致最终 Immediately flush 被跳过
                Clipmap.BuildPageCamera(in dirtyPage, pageCamera, world, in provisionalAABB, out _, out _, bFlushCb: false);
                mVisParameter.CullCamera = pageCamera;

                // 3) Gather casters: test caster AABB overlap in light-view XY space
                mVisParameter.ClearVisibles();
                GatherShadowCastersForPageLV(out var mergedAABB, pageLVMinX, pageLVMaxX, pageLVMinY, pageLVMaxY, in renderOffset);

                if (mVisParameter.VisibleMeshes.Count == 0)
                    continue;

                ref var pageTableEntry = ref Clipmap.GetPageTableEntry(dirtyPage.VirtualPageIndex);
                pageTableEntry.MarkDynamicDirty();

                // 4) Rebuild the page camera with tight depth range from the gathered casters
                //    (bFlushCb 默认 true: 以 Immediately 提交 cbPerCamera, 保证与本帧 ClipmapPageData 同帧生效)
                Clipmap.BuildPageCamera(in dirtyPage, pageCamera, world, in mergedAABB, out float tightNear, out float tightFar);

                // 5) Fill per-page data for shader
                // Per CodingGuidelines §1.7: StructuredBuffer upload requires manual Transpose.
                // Engine matrices are row-major C#; HLSL float4x4 in structured buffer is column-major.

                pageData.mViewProj = Matrix.Transpose(pageCamera.GetViewProjection());
                pageData.mZNear = tightNear;
                pageData.mZFar = tightFar;
                pageData.mPad0 = 0;
                pageData.mPad1 = 0;
                ClipmapPageDataBuffer.UpdateData(localIndex, in pageData);

                // 6) Render depth into DepthTextureArray at physical page slot
                int pageIndex = dirtyPage.VirtualPageIndex;
                int physicalIndex = GetPhysicalPageIndex(pageIndex);
                if (physicalIndex < 0 || physicalIndex >= (mRtViews?.Length ?? 0))
                    continue;

                var cmdlist = TtCommandList.GetCmdList();
                using (new NxRHI.TtCmdListScope(cmdlist, "ClipmapPage"))
                {
                    mGBuffer.SetDepthStencil(PageDepthTextureDSV);
                    mGBuffer.FlushModify();
                    DrawClipmapDepth(cmdlist, world, policy, pageCamera);

                    mDrawScreenGBuffers.SetRenderTarget(0, mRtViews[physicalIndex]);
                    mDrawScreenGBuffers.FlushModify();
                    DrawClipmapESM(cmdlist, world, policy, pageCamera);
                }
                policy.CommitCommandList(cmdlist, "ClipmapPage");
            }

            // Upload per-page data (VP + near/far) to GPU immediately after all pages are filled
            ClipmapPageDataBuffer.Flush2GPU(null);
        }

        /// <summary>
        /// Gather shadow casters by testing overlap in light-view XY space.
        /// This is precise for orthographic projection: a caster can only appear in a page
        /// if its AABB, projected onto the light-view XY plane, overlaps the page's XY range.
        /// Caster AABBs are absolute world space, so cameraOffset (world.CameraOffset) is subtracted
        /// to test them against the page window in the same CameraOffset-relative space the page
        /// camera and the depth pass vertices use.
        /// </summary>
        private unsafe void GatherShadowCastersForPageLV(out DBoundingBox mergedAABB,
            float pageLVMinX, float pageLVMaxX, float pageLVMinY, float pageLVMaxY, in DVector3 cameraOffset)
        {
            mergedAABB = new DBoundingBox();
            mergedAABB.InitEmptyBox();

            ref var wToLV = ref Clipmap.WorldToLightViewRotation;
            var sunChannels = TtMaterial.RenderFlagsToLightChannels((TtMaterial.ERenderFlags)(mVisParameter.World?.DirectionLight?.mDirLight.LightChannels ?? (uint)TtMaterial.ERenderFlags.LightChannel0));
            if (sunChannels == TtMaterial.ELightChannels.None)
                sunChannels = TtMaterial.ELightChannels.Channel0;

            for (int i = 0; i < mShadowCasters.Count; i++)
            {
                var caster = mShadowCasters[i];
                if ((GetCasterLightChannels(caster) & sunChannels) == 0)
                    continue;
                ref var absAABB = ref caster.BoundVolume.AbsAABB;
                var aabb = new DBoundingBox(absAABB.Minimum - cameraOffset, absAABB.Maximum - cameraOffset);

                // Project caster AABB to light-view space and compute LV XY bounds
                float casterLVMinX = float.MaxValue, casterLVMaxX = float.MinValue;
                float casterLVMinY = float.MaxValue, casterLVMaxY = float.MinValue;
                for (int c = 0; c < 8; c++)
                {
                    var corner = aabb.GetCorner(c);
                    var cornerF = new Vector3((float)corner.X, (float)corner.Y, (float)corner.Z);
                    // LV_X = dot(corner, column0), LV_Y = dot(corner, column1)
                    float lvX = cornerF.X * wToLV.M11 + cornerF.Y * wToLV.M21 + cornerF.Z * wToLV.M31;
                    float lvY = cornerF.X * wToLV.M12 + cornerF.Y * wToLV.M22 + cornerF.Z * wToLV.M32;

                    if (lvX < casterLVMinX) casterLVMinX = lvX;
                    if (lvX > casterLVMaxX) casterLVMaxX = lvX;
                    if (lvY < casterLVMinY) casterLVMinY = lvY;
                    if (lvY > casterLVMaxY) casterLVMaxY = lvY;
                }

                // AABB overlap test in light-view XY
                if (casterLVMaxX < pageLVMinX || casterLVMinX > pageLVMaxX ||
                    casterLVMaxY < pageLVMinY || casterLVMinY > pageLVMaxY)
                    continue;

                caster.OnGatherVisibleMeshes_OnRenderThread(mVisParameter);
                mergedAABB.Merge(in aabb);
            }
        }

        /// <summary>
        /// Given a world-space position, find which clipmap page it belongs to and return its virtual page index.
        /// Searches from the finest (level 0) to coarsest level, returning the first hit.
        /// Returns -1 if the position is outside all clipmap levels or Clipmap is not initialized.
        /// </summary>
        /// <param name="worldPosition">World-space position to query.</param>
        /// <returns>Virtual page index in the page table, or -1 if not covered.</returns>
        public int GetVirtualPageIndexAtWorldPosition(in Vector3 worldPosition)
        {
            if (Clipmap == null)
                return -1;

            return Clipmap.GetVirtualPageIndexAtWorldPosition(in worldPosition);
        }

        /// <summary>
        /// Get the physical page linear index for a virtual page, used to index mRtViews.
        /// </summary>
        private int GetPhysicalPageIndex(int virtualPageIndex)
        {
            if (PagePool == null || !PagePool.IsPageMapped(virtualPageIndex))
                return -1;

            var viewport = PagePool.GetPageViewport(virtualPageIndex);
            int pageRes = PagePool.Config.PageResolution;
            int pageX = (int)(viewport.TopLeftX / pageRes);
            int pageY = (int)(viewport.TopLeftY / pageRes);
            return pageY * PagePool.Config.PoolDimPages + pageX;
        }

        /// <summary>
        /// Depth pass for a single clipmap page.
        /// </summary>
        private void DrawClipmapDepth(NxRHI.TtCommandList cmdlist, GamePlay.TtWorld world, TtRenderPolicy policy, TtCamera pageCamera)
        {
            mBasePassRecorder.ResetGpuDraws();
            foreach (var i in mVisParameter.VisibleMeshes)
            {
                if (i.Mesh.IsCastShadow == false)
                    continue;
                if (i.DrawMode == FVisibleMesh.EDrawMode.Instance)
                    continue;
                foreach (var j in i.Mesh.SubMeshes)
                {
                    foreach (var k in j.Atoms)
                    {
                        var drawcall = k.GetDrawCall(cmdlist.mCoreObject, mGBuffer, policy, this);
                        if (drawcall != null)
                        {
                            drawcall.BindCBV(drawcall.Effect.BindIndexer.cbPerViewport, mGBuffer.PerViewportCBuffer);
                            drawcall.BindCBV(drawcall.Effect.BindIndexer.cbPerCamera, pageCamera.PerCameraCBuffer);
                            mBasePassRecorder.PushGpuDraw(drawcall);
                        }
                    }
                }
            }

            FViewPort viewport = new FViewPort();
            viewport.MinDepth = mGBuffer.Viewport.MinDepth;
            viewport.MaxDepth = mGBuffer.Viewport.MaxDepth;
            viewport.TopLeftX = 0;
            viewport.TopLeftY = 0;
            viewport.Width = mGBuffer.Viewport.Width;
            viewport.Height = mGBuffer.Viewport.Height;

            cmdlist.SetViewport(in viewport);
            var scissor = new NxRHI.FScissorRect();
            scissor.MinX = 0;
            scissor.MinY = 0;
            scissor.MaxX = (int)viewport.Width;
            scissor.MaxY = (int)viewport.Height;
            cmdlist.SetScissor(in scissor);

            var passClear = new NxRHI.FRenderPassClears();
            passClear.SetDefault();
            passClear.ClearFlags = ERenderPassClearFlags.CLEAR_DEPTH;
            passClear.SetClearColor(0, new Color4f(1, 1, 0, 0));

            cmdlist.BeginPass(mGBuffer.FrameBuffers, in passClear, "ClipmapDepth");
            cmdlist.AppendDraws(mBasePassRecorder);
            cmdlist.FlushDraws();
            cmdlist.EndPass();
            mBasePassRecorder.ResetGpuDraws();
        }

        /// <summary>
        /// ESM pass for a single clipmap page. Reads scratch depth → outputs to DepthTextureArray slice.
        /// </summary>
        private void DrawClipmapESM(NxRHI.TtCommandList cmdlist, GamePlay.TtWorld world, TtRenderPolicy policy, TtCamera pageCamera)
        {
            cmdlist.SetViewport(in mDrawScreenGBuffers.Viewport);
            var scissor = new NxRHI.FScissorRect();
            scissor.MinX = 0;
            scissor.MinY = 0;
            scissor.MaxX = (int)mDrawScreenGBuffers.Viewport.Width;
            scissor.MaxY = (int)mDrawScreenGBuffers.Viewport.Height;
            cmdlist.SetScissor(in scissor);

            var passClears = new NxRHI.FRenderPassClears();
            passClears.SetDefault();
            passClears.ClearFlags = ERenderPassClearFlags.CLEAR_NONE;
            passClears.SetClearColor(0, new Color4f(0, 0, 0, 0));

            cmdlist.BeginPass(mDrawScreenGBuffers.FrameBuffers, in passClears, "ClipmapESM");
            if (ESMScreenMesh != null)
            {
                foreach (var i in ESMScreenMesh.SubMeshes)
                {
                    foreach (var j in i.Atoms)
                    {
                        var drawcall = j.GetDrawCall(cmdlist.mCoreObject, mDrawScreenGBuffers, policy, this);
                        if (drawcall == null)
                            continue;
                        drawcall.TagObject = this;
                        drawcall.BindCBV(drawcall.Effect.BindIndexer.cbPerViewport, mDrawScreenGBuffers.PerViewportCBuffer);
                        drawcall.BindCBV(drawcall.Effect.BindIndexer.cbPerCamera, pageCamera.PerCameraCBuffer);
                        cmdlist.PushGpuDraw(drawcall);
                    }
                }
            }
            cmdlist.FlushDraws();
            cmdlist.EndPass();
        }

        NxRHI.TtCmdRecorder mBasePassRecorder = new NxRHI.TtCmdRecorder();

        #region Local point light shadow drawing (shared PagePool + DepthTextureArray)
        private TtCamera GetPointFaceCamera(int index)
        {
            int cap = Math.Max(6, MaxLocalShadowFacesPerFrame);
            if (mPointFaceCameras == null || mPointFaceCameras.Length < cap)
            {
                if (mPointFaceCameras != null)
                {
                    foreach (var cam in mPointFaceCameras)
                        cam?.Dispose();
                }
                mPointFaceCameras = new TtCamera[cap];
                for (int i = 0; i < cap; i++)
                    mPointFaceCameras[i] = new TtCamera();
            }
            return mPointFaceCameras[index];
        }

        private static bool AabbOverlapsSphere(in DBoundingBox aabb, in DVector3 center, double radius)
        {
            double dx = 0.0, dy = 0.0, dz = 0.0;
            if (center.X < aabb.Minimum.X) dx = aabb.Minimum.X - center.X;
            else if (center.X > aabb.Maximum.X) dx = center.X - aabb.Maximum.X;
            if (center.Y < aabb.Minimum.Y) dy = aabb.Minimum.Y - center.Y;
            else if (center.Y > aabb.Maximum.Y) dy = center.Y - aabb.Maximum.Y;
            if (center.Z < aabb.Minimum.Z) dz = aabb.Minimum.Z - center.Z;
            else if (center.Z > aabb.Maximum.Z) dz = center.Z - aabb.Maximum.Z;
            return (dx * dx + dy * dy + dz * dz) <= (radius * radius);
        }

        private unsafe bool DrawLocalPointLightShadows(GamePlay.TtWorld world, TtRenderPolicy policy)
        {
            if (mShadowPointLights.Count == 0 || mRtViews == null)
                return false;

            var renderOffset = world.CameraOffset;
            int maxLights = Math.Min(mShadowPointLights.Count, Math.Max(0, MaxLocalShadowLights));
            int faceBudget = Math.Max(6, MaxLocalShadowFacesPerFrame);
            int facesRendered = 0;
            bool anyValid = false;

            mVisParameter.CullType = GamePlay.TtWorld.TtVisParameter.EVisCull.Shadow;
            mVisParameter.World = world;
            mVisParameter.IsGatherVisibleNodes = false;

            var gpuScene = policy.FindFirstNode<Graphics.Pipeline.Common.TtGpuSceneNode>();
            bool gpuSceneUpdated = false;
            int startLight = maxLights > 0 ? (mPointShadowLightCursor % maxLights) : 0;
            int nextCursor = startLight;

            for (int li = maxLights; li < mShadowPointLights.Count; li++)
            {
                mShadowPointLights[li].ShadowVirtualPageBase = -1;
            }

            for (int step = 0; step < maxLights; step++)
            {
                int li = (startLight + step) % maxLights;
                var pl = mShadowPointLights[li];

                int vBase = LocalLightVirtualPageOffset + li * 6;
                var lightPos = pl.Placement.AbsTransform.Position;
                float radius = pl.LightData.Radius;
                float zNear = Math.Max(0.08f, radius * 0.005f);
                float zFar = Math.Max(zNear + 0.1f, radius);

                if (pl.ShadowVirtualPageBase != vBase)
                    pl.ShadowDirty = true;
                pl.ShadowVirtualPageBase = vBase;
                pl.ShadowZNear = zNear;
                pl.ShadowZFar = zFar;
                var plChannels = pl.LightChannels;

                int casterHash = 17;
                for (int ci = 0; ci < mShadowCasters.Count; ci++)
                {
                    var caster = mShadowCasters[ci];
                    if ((GetCasterLightChannels(caster) & plChannels) == 0)
                        continue;
                    ref var absAABB = ref caster.BoundVolume.AbsAABB;
                    if (!AabbOverlapsSphere(in absAABB, in lightPos, radius))
                        continue;
                    unchecked
                    {
                        casterHash = casterHash * 31 + caster.NodeId.GetHashCode();
                        casterHash = casterHash * 31 + absAABB.Minimum.GetHashCode();
                        casterHash = casterHash * 31 + absAABB.Maximum.GetHashCode();
                    }
                }

                bool lightMoved = (lightPos - pl.LastShadowPos).LengthSquared() > 1e-6 || Math.Abs(radius - pl.LastShadowRadius) > 1e-4f;
                int prevHash;
                bool castersChanged = !mLightCasterHashes.TryGetValue(li, out prevHash) || prevHash != casterHash;
                if (lightMoved || castersChanged || pl.ShadowDirty)
                {
                    for (int f = 0; f < 6; f++)
                        PagePool.InvalidatePage(vBase + f);
                    pl.LastShadowPos = lightPos;
                    pl.LastShadowRadius = radius;
                    pl.ShadowDirty = false;
                    mLightCasterHashes[li] = casterHash;
                }

                var posLocal = lightPos - renderOffset;
                bool hitFaceBudget = false;

                for (int face = 0; face < 6; face++)
                {
                    int vPage = vBase + face;
                    int physIndex = PagePool.AllocatePage(vPage);
                    if (physIndex < 0 || physIndex >= mRtViews.Length)
                        continue;

                    if (PagePool.NeedsRendering(vPage))
                    {
                        if (facesRendered >= faceBudget)
                        {
                            hitFaceBudget = true;
                            goto CheckPageMapped;
                        }
                        var faceCam = GetPointFaceCamera(facesRendered++);
                        faceCam.PerspectiveFovLH((float)(Math.PI * 0.5), 1.0f, 1.0f, zNear, zFar);
                        var lookAt = posLocal + sCubeFaceDirs[face].AsDVector();
                        faceCam.LookAtLH(in posLocal, in lookAt, in sCubeFaceUps[face]);
                        faceCam.UpdateConstBufferData(TtEngine.Instance.GfxDevice.RenderContext, NxRHI.TtCbView.EUpdateMode.Immediately, true);

                        mVisParameter.ClearVisibles();
                        mVisParameter.CullCamera = faceCam;
                        for (int ci = 0; ci < mShadowCasters.Count; ci++)
                        {
                            var caster = mShadowCasters[ci];
                            if ((GetCasterLightChannels(caster) & plChannels) == 0)
                                continue;
                            ref var absAABB = ref caster.BoundVolume.AbsAABB;
                            if (!AabbOverlapsSphere(in absAABB, in lightPos, radius))
                                continue;
                            if (faceCam.WhichContainTypeFast(world, in absAABB, true) == CONTAIN_TYPE.CONTAIN_TEST_OUTER)
                                continue;
                            caster.OnGatherVisibleMeshes_OnRenderThread(mVisParameter);
                        }

                        var cmdlist = TtCommandList.GetCmdList();
                        using (new NxRHI.TtCmdListScope(cmdlist, "PointLightFace"))
                        {
                            mGBuffer.SetDepthStencil(PageDepthTextureDSV);
                            mGBuffer.FlushModify();
                            DrawClipmapDepth(cmdlist, world, policy, faceCam);

                            mDrawScreenGBuffers.SetRenderTarget(0, mRtViews[physIndex]);
                            mDrawScreenGBuffers.FlushModify();
                            DrawPointFaceLinearDepth(cmdlist, world, policy, faceCam);
                        }
                        policy.CommitCommandList(cmdlist, "PointLightFace");
                        PagePool.MarkPageCached(vPage);
                    }

                CheckPageMapped:
                    if (PagePool.IsPageMapped(vPage))
                        anyValid = true;
                }
                if (hitFaceBudget && nextCursor == startLight)
                {
                    nextCursor = li;
                }

                if (gpuScene != null && pl.IndexInGpuScene >= 0 && pl.IndexInGpuScene < gpuScene.PointLights.DataArray.Count)
                {
                    var gpuLight = gpuScene.PointLights.DataArray[pl.IndexInGpuScene];
                    gpuLight.ShadowInfo = new Vector4(pl.ShadowVirtualPageBase, pl.ShadowZNear, pl.ShadowZFar, pl.LightData.ShadowBias);
                    gpuScene.PointLights.UpdateData(pl.IndexInGpuScene, in gpuLight);
                    gpuSceneUpdated = true;
                }
            }
            mPointShadowLightCursor = nextCursor;

            if (gpuSceneUpdated)
                gpuScene.PointLights.Flush2GPU(null);

            return anyValid;
        }

        private void DrawPointFaceLinearDepth(NxRHI.TtCommandList cmdlist, GamePlay.TtWorld world, TtRenderPolicy policy, TtCamera pageCamera)
        {
            cmdlist.SetViewport(in mDrawScreenGBuffers.Viewport);
            var scissor = new NxRHI.FScissorRect();
            scissor.MinX = 0;
            scissor.MinY = 0;
            scissor.MaxX = (int)mDrawScreenGBuffers.Viewport.Width;
            scissor.MaxY = (int)mDrawScreenGBuffers.Viewport.Height;
            cmdlist.SetScissor(in scissor);

            var passClears = new NxRHI.FRenderPassClears();
            passClears.SetDefault();
            passClears.ClearFlags = ERenderPassClearFlags.CLEAR_NONE;
            passClears.SetClearColor(0, new Color4f(0, 0, 0, 0));

            cmdlist.BeginPass(mDrawScreenGBuffers.FrameBuffers, in passClears, "PointLightLinearDepth");
            if (PointLinearScreenMesh != null)
            {
                foreach (var i in PointLinearScreenMesh.SubMeshes)
                {
                    foreach (var j in i.Atoms)
                    {
                        var drawcall = j.GetDrawCall(cmdlist.mCoreObject, mDrawScreenGBuffers, policy, this);
                        if (drawcall == null)
                            continue;
                        drawcall.TagObject = this;
                        drawcall.BindCBV(drawcall.Effect.BindIndexer.cbPerViewport, mDrawScreenGBuffers.PerViewportCBuffer);
                        drawcall.BindCBV(drawcall.Effect.BindIndexer.cbPerCamera, pageCamera.PerCameraCBuffer);
                        cmdlist.PushGpuDraw(drawcall);
                    }
                }
            }
            cmdlist.FlushDraws();
            cmdlist.EndPass();
        }
        #endregion

        public override void OnDrawCall(TtGraphicsShadingEnv shading, ICommandList cmd, TtGraphicDraw drawcall, TtRenderPolicy policy, TtRenderMesh.TtAtom atom)
        {
            if (shading == mEsmShading || shading == mPointLinearShading)
            {
                var index = drawcall.FindBinder("DepthBuffer");
                if (index.IsValidPointer)
                {
                    drawcall.BindSRV(index, PageDepthTextureSRV);
                }
                index = drawcall.FindBinder("Samp_DepthBuffer");
                if (index.IsValidPointer)
                {
                    drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.PointState);
                }
                index = drawcall.FindBinder("cbAdvanceShadow");
                if (index.IsValidPointer)
                {
                    drawcall.BindCBV(index, mDirLightingCBV);
                }
            }
        }
        public unsafe void OnDirLightingDrawCall(NxRHI.ICommandList cmd, NxRHI.TtGraphicDraw drawcall, TtRenderPolicy policy, Graphics.Mesh.TtRenderMesh.TtAtom atom)
        {
            if (PagePool == null)
                return;

            var index = drawcall.FindBinder("GShadowMapArray");
            if (index.IsValidPointer)
            {
                drawcall.BindSRV(index, DepthTextureArraySRV);
            }
            index = drawcall.FindBinder("Samp_GShadowMap");
            if (index.IsValidPointer)
            {
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.LinearClampState);
            }
            index = drawcall.FindBinder("Samp_GShadowMapArray");
            if (index.IsValidPointer)
            {
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.LinearClampState);
            }

            // Bind the PageTable buffer for virtual→physical page lookup in projection shader
            if (PagePool != null)
            {
                index = drawcall.FindBinder("VSMPageTable");
                if (index.IsValidPointer)
                {
                    PagePool.FlushPageTableToGpu(cmd);
                    drawcall.BindSRV(index, PagePool.PageTableBuffer.Srv);
                }
            }

            // Bind per-clipmap-page VP + near/far buffer (data already written in DrawClipmapDirtyPages)
            if (ClipmapPageDataBuffer != null)
            {
                index = drawcall.FindBinder("ClipmapPageBuffer");
                if (index.IsValidPointer)
                {
                    ClipmapPageDataBuffer.Flush2GPU(cmd);
                    drawcall.BindSRV(index, ClipmapPageDataBuffer.Srv);
                }
            }

            index = drawcall.FindBinder("cbAdvanceShadow");
            if (index.IsValidPointer)
            {
                if (mDirLightingCBV == null)
                {
                    // 用 USAGE_DEFAULT: DYNAMIC 位于 upload heap, 每帧 FlushDirty(false) 是 CPU 原地覆盖,
                    // 上一帧仍在 GPU 上 in-flight 的主光照会读到本帧新写的 ClipmapCenter/WorldToLightView,
                    // 与上一帧的 PageTable/ClipmapPageData 不匹配 → 相机运动时阴影闪烁.
                    // DEFAULT 的更新走 staging 拷贝在 GPU 队列中排队, 与 cbPerCamera 同理由 (见 7a91aaa1b)
                    mDirLightingCBV = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(index, NxRHI.EGpuUsage.USAGE_DEFAULT);
                    // Defaults for per-frame validity flags; real values are set every frame below.
                    mDirLightingCBV.SetValue("ClipmapValid", 0);
                    mDirLightingCBV.SetValue("LocalLightShadowValid", 0);
                    mDirLightingCBV.MarkDirty();
                    mDirLightingCBV.FlushDirty();
                }
                
                mDirLightingCBV.SetValue("EsmConstant", EsmConstant);
                mDirLightingCBV.SetValue("MaxExp", MaxExp);
                mDirLightingCBV.SetValue("GaussSigma", GaussSigma);

                // Page pool parameters
                if (PagePool != null)
                {
                    mDirLightingCBV.SetValue("PoolDimPages", PagePool.Config.PoolDimPages);
                }
                // Update per-frame clipmap data (light-view space center + rotation matrix).
                // Use SNAPSHOT values taken at shadow-render time, not live Clipmap state,
                // because another viewport's TickLogic may have overwritten Clipmap since then.
                if (Clipmap != null)
                {
                    mDirLightingCBV.SetValue("ClipmapPageResolution", Clipmap.Config.PageResolution);
                    mDirLightingCBV.SetValue("ClipmapLevelCount", Clipmap.Config.LevelCount);
                    mDirLightingCBV.SetValue("ClipmapBaseHalfExtent", Clipmap.Config.BaseHalfExtent);
                    mDirLightingCBV.SetValue("ClipmapPagesPerDim", Clipmap.Config.PagesPerDim);
                    mDirLightingCBV.SetValue("ClipmapVirtualPageOffset", Clipmap.VirtualPageOffset);

                    mDirLightingCBV.SetValue("ClipmapCenter", Clipmap.SnappedLightViewCenter);

                    // Shader does dot(worldPos, RowN.xyz) to get light-view coords.
                    // So each row uploaded must be the axis vector (right/up/forward).
                    // In C# matrix (columns = axes): right=(M11,M21,M31), up=(M12,M22,M32), fwd=(M13,M23,M33)
                    ref var m = ref Clipmap.WorldToLightViewRotation;
                    mDirLightingCBV.SetValue("WorldToLightViewRow0", new Vector4(m.M11, m.M21, m.M31, 0)); // right axis
                    mDirLightingCBV.SetValue("WorldToLightViewRow1", new Vector4(m.M12, m.M22, m.M32, 0)); // up axis
                    mDirLightingCBV.SetValue("WorldToLightViewRow2", new Vector4(m.M13, m.M23, m.M33, 0)); // forward axis
                }

                mDirLightingCBV.SetValue("UseESM", mEnableESM ? 1 : 0);
                mDirLightingCBV.SetValue("PcfRadius", PcfRadius);
                mDirLightingCBV.SetValue("PcfDepthBias", PcfDepthBias);
                mDirLightingCBV.SetValue("LocalLightShadowValid", LocalLightShadowValidThisFrame ? 1 : 0);
                // Per-frame "did we actually render" flags: stale pages must read as lit.
                mDirLightingCBV.SetValue("ClipmapValid", ClipmapRenderedThisFrame ? 1 : 0);
                if (mDirLightingCBV.IsDirty)
                    mDirLightingCBV.FlushDirty(false);

                drawcall.BindCBV(index, mDirLightingCBV);
            }
        }
    }
}
