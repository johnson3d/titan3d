using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net.Mail;
using System.Reflection;
using System.Text;

namespace EngineNS.Graphics.Pipeline
{
    public struct FAttachBufferDesc
    {
        public NxRHI.EBufferType BufferViewTypes;// = NxRHI.EBufferType.BFT_RTV | NxRHI.EBufferType.BFT_SRV
        public EPixelFormat Format;
        public NxRHI.ECpuAccess CpuAccess;
        public NxRHI.EResourceMiscFlag Flags;
        public uint Width;
        public uint Height;
        public bool IsMatch(in FAttachBufferDesc desc)
        {
            return (Format == desc.Format) && (Width == desc.Width) && (Height == desc.Height) && 
                ((BufferViewTypes & desc.BufferViewTypes) == desc.BufferViewTypes) && (CpuAccess == desc.CpuAccess);
        }
        public bool IsMatchSize(in FAttachBufferDesc desc)
        {
            return (Width == desc.Width) && (Height == desc.Height);
        }
        public override string ToString()
        {
            return $"{Format}({Width},{Height},{BufferViewTypes},{CpuAccess})";
        }
        public override int GetHashCode()
        {
            return (int)(Width + Height + (uint)Format + (uint)BufferViewTypes);
        }
        public int CompareTo(FAttachBufferDesc other)
        {
            var cmp = Format.CompareTo(other.Format);
            if (cmp == 0)
            {
                cmp = Width.CompareTo(other.Width);
                if (cmp == 0)
                {
                    return Height.CompareTo(other.Height);
                }
                else
                {
                    return cmp;
                }
            }
            else
            {
                return cmp;
            }
        }
    }
    public class TtAttachmentDesc
    {
        public FHashText AttachmentName;
        public FAttachBufferDesc BufferDesc;
        public void SetDesc(TtAttachmentDesc desc)
        {
            AttachmentName = desc.AttachmentName;
            BufferDesc = desc.BufferDesc;
        }
        public EPixelFormat Format
        {
            get => BufferDesc.Format;
            set => BufferDesc.Format = value;
        }
        public NxRHI.EBufferType BufferViewTypes
        {
            get => BufferDesc.BufferViewTypes;
            set => BufferDesc.BufferViewTypes = value;
        }
        public uint Width
        {
            get => BufferDesc.Width;
            set => BufferDesc.Width = value;
        }
        public uint Height
        {
            get => BufferDesc.Height;
            set => BufferDesc.Height = value;
        }
    }
    public class TtAttachBuffer : IPooledObject, IDisposable
    {
        public bool IsAlloc { get; set; } = false;
        int mRefCount = 0;
        public int RefCount
        {
            get => mRefCount;
        }
        public void AddRef()
        {
            System.Threading.Interlocked.Increment(ref mRefCount);
        }
        public void AddRef(int Num)
        {
            System.Threading.Interlocked.Add(ref mRefCount, Num);
        }
        public int Release()
        {
            return System.Threading.Interlocked.Decrement(ref mRefCount);           
        }
        public void FreeBuffer()
        {
            if (LifeMode == TtAttachBuffer.ELifeMode.Imported)
                return;
            var manager = TtEngine.Instance.GfxDevice.AttachBufferManager;
            mRefCount = 0;
            manager.Free(this);
        }
        public enum ELifeMode
        {
            Imported,
            Transient,
        }
        public ELifeMode LifeMode = ELifeMode.Imported;
        public FAttachBufferDesc BufferDesc;
        public NxRHI.TtGpuResource GpuResource;
        public NxRHI.TtBuffer Buffer
        {
            get { return GpuResource as NxRHI.TtBuffer; }
        }
        public NxRHI.TtTexture Texture
        {
            get { return GpuResource as NxRHI.TtTexture; }
        }
        public NxRHI.TtRenderTargetView Rtv;
        public NxRHI.TtDepthStencilView Dsv;
        public NxRHI.TtUaView Uav;
        public NxRHI.TtSrView Srv;
        public NxRHI.TtCbView Cbv;
        public NxRHI.TtSrView StencilSrv;
        public void SetImportedBuffer(TtGpuBufferBase gpuBuffer)
        {
            GpuResource = gpuBuffer.GpuResource;
            Srv = gpuBuffer.Srv;
            Uav = gpuBuffer.Uav;
            Cbv = gpuBuffer.Cbv;
            Rtv = gpuBuffer.Rtv;
            Dsv = gpuBuffer.Dsv;
            StencilSrv = null;
        }
        public void Dispose()
        {
            if (LifeMode == ELifeMode.Imported)
            {
                GpuResource = null;
                Rtv = null;
                Dsv = null;
                Uav = null;
                Srv = null;
                StencilSrv = null;
            }
            else
            {
                CoreSDK.DisposeObject(ref Srv);
                CoreSDK.DisposeObject(ref StencilSrv);
                CoreSDK.DisposeObject(ref Rtv);
                CoreSDK.DisposeObject(ref Dsv);
                CoreSDK.DisposeObject(ref Uav);
                CoreSDK.DisposeObject(ref GpuResource);
            }
        }
        public bool CreateBufferViews(in FAttachBufferDesc abfdesc)
        {
            LifeMode = ELifeMode.Transient;
            BufferDesc = abfdesc;
            // 0 尺寸的 attach 分配不出 GPU 内存: DX12 侧 SetDebugName/CreateUAV 会直接解空指针崩进程.
            // 悬空的可选输入 pin(没连线)就是这种描述, 这里产一个没资源的空 buffer,
            // 让调用方按 Srv/Uav 为 null 跳过绑定即可.
            if (abfdesc.Width == 0 || abfdesc.Height == 0)
                return false;
            var types = BufferDesc.BufferViewTypes;
            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            if (BufferDesc.Format != EPixelFormat.PXF_UNKNOWN || (BufferDesc.BufferViewTypes & (NxRHI.EBufferType.BFT_RTV | NxRHI.EBufferType.BFT_DSV)) != 0)
            {
                var desc = new NxRHI.FTextureDesc();
                desc.SetDefault();
                //if (isCpuRead)
                //{
                //    desc.CpuAccess = (NxRHI.ECpuAccess.CAS_WRITE | NxRHI.ECpuAccess.CAS_READ);
                //}
                desc.m_Width = BufferDesc.Width;
                desc.m_Height = BufferDesc.Height;
                desc.m_Format = BufferDesc.Format;
                desc.MiscFlags = abfdesc.Flags;
                desc.CpuAccess = BufferDesc.CpuAccess;
                if (BufferDesc.CpuAccess != NxRHI.ECpuAccess.CAS_DEFAULT)
                {
                    desc.Usage = NxRHI.EGpuUsage.USAGE_STAGING;
                    System.Diagnostics.Debug.Assert(false);
                }
                else
                {
                    desc.Usage = NxRHI.EGpuUsage.USAGE_DEFAULT;
                    if ((types & NxRHI.EBufferType.BFT_DSV) != 0)
                    {
                        desc.m_BindFlags |= NxRHI.EBufferType.BFT_DSV;
                        //types |= NxRHI.EBufferType.BFT_DSV;
                    }
                    if ((types & NxRHI.EBufferType.BFT_RTV) != 0)
                    {
                        desc.m_BindFlags |= NxRHI.EBufferType.BFT_RTV;
                        //types |= NxRHI.EBufferType.BFT_RTV;
                    }
                    if ((types & NxRHI.EBufferType.BFT_SRV) != 0)
                    {
                        desc.m_BindFlags |= NxRHI.EBufferType.BFT_SRV;
                        //types |= NxRHI.EBufferType.BFT_SRV;
                    }
                    if ((types & NxRHI.EBufferType.BFT_UAV) != 0)
                    {
                        desc.m_BindFlags |= NxRHI.EBufferType.BFT_UAV;
                        //types |= NxRHI.EBufferType.BFT_UAV;
                    }
                }
                
                if (desc.Format == EPixelFormat.PXF_D24_UNORM_S8_UINT ||
                    desc.Format == EPixelFormat.PXF_D16_UNORM ||
                    desc.Format == EPixelFormat.PXF_D32_FLOAT ||
                    desc.Format == EPixelFormat.PXF_D32_FLOAT_S8X24_UINT ||
                    desc.Format == EPixelFormat.PXF_R32G8X24_TYPELESS
                    )
                {
                    desc.m_BindFlags |= NxRHI.EBufferType.BFT_DSV;
                    //types |= NxRHI.EBufferType.BFT_DSV;
                }
                GpuResource = rc.CreateTexture(in desc);
                GpuResource.SetDebugName("TtAttachBuffer");
                System.Diagnostics.Debug.Assert(GpuResource != null);

                if ((types & NxRHI.EBufferType.BFT_RTV) != 0)
                {
                    var viewDesc = new NxRHI.FRtvDesc();
                    viewDesc.SetTexture2D();
                    viewDesc.Format = BufferDesc.Format;
                    viewDesc.Width = BufferDesc.Width;
                    viewDesc.Height = BufferDesc.Height;
                    viewDesc.Texture2D.MipSlice = 0;
                    Rtv = rc.CreateRTV(GpuResource as NxRHI.TtTexture, in viewDesc);
                    System.Diagnostics.Debug.Assert(Rtv != null);
                }
                if ((types & NxRHI.EBufferType.BFT_DSV) != 0)
                {
                    var viewDesc = new NxRHI.FDsvDesc();
                    viewDesc.SetDefault();
                    viewDesc.Format = BufferDesc.Format;
                    viewDesc.Width = BufferDesc.Width;
                    viewDesc.Height = BufferDesc.Height;
                    viewDesc.MipLevel = 0;
                    Dsv = rc.CreateDSV(GpuResource as NxRHI.TtTexture, in viewDesc);
                    System.Diagnostics.Debug.Assert(Dsv != null);
                }
                if ((types & NxRHI.EBufferType.BFT_SRV) != 0)
                {
                    var viewDesc = new NxRHI.FSrvDesc();
                    viewDesc.SetTexture2D();
                    viewDesc.Type = NxRHI.ESrvType.ST_Texture2D;
                    viewDesc.Format = BufferDesc.Format;
                    viewDesc.Texture2D.MipLevels = 1;
                    Srv = rc.CreateSRV(GpuResource as NxRHI.TtTexture, in viewDesc);
                    System.Diagnostics.Debug.Assert(Srv != null);

                    if (BufferDesc.Format == EPixelFormat.PXF_D24_UNORM_S8_UINT)
                    {
                        viewDesc.Format = EPixelFormat.PXF_X24_TYPELESS_G8_UINT;
                        StencilSrv = rc.CreateSRV(GpuResource as NxRHI.TtTexture, in viewDesc);
                    }
                }
                if ((types & NxRHI.EBufferType.BFT_UAV) != 0)
                {
                    var viewDesc = new NxRHI.FUavDesc();
                    viewDesc.SetTexture2D();
                    viewDesc.Format = BufferDesc.Format;
                    viewDesc.Texture2D.MipSlice = 0;
                    Uav = rc.CreateUAV(GpuResource as NxRHI.TtTexture, in viewDesc);
                    System.Diagnostics.Debug.Assert(Uav != null);
                }
            }
            else
            {
                var desc = new NxRHI.FBufferDesc();
                desc.SetDefault(false, types);
                desc.CpuAccess = BufferDesc.CpuAccess;
                desc.MiscFlags = abfdesc.Flags;
                desc.Size = BufferDesc.Width * BufferDesc.Height;
                desc.StructureStride = BufferDesc.Width;
                if (BufferDesc.CpuAccess!= NxRHI.ECpuAccess.CAS_DEFAULT)
                {
                    desc.Usage = NxRHI.EGpuUsage.USAGE_STAGING;
                }
                GpuResource = rc.CreateBuffer(in desc);
                GpuResource.SetDebugName("TtAttachBuffer");
                if (BufferDesc.CpuAccess == NxRHI.ECpuAccess.CAS_DEFAULT && (types & NxRHI.EBufferType.BFT_SRV) != 0)
                {
                    var viewDesc = new NxRHI.FSrvDesc();
                    viewDesc.SetBuffer(false);
                    viewDesc.Type = NxRHI.ESrvType.ST_BufferSRV;
                    viewDesc.Format = BufferDesc.Format;
                    //viewDesc.Buffer.FirstElement = 1;
                    viewDesc.Buffer.NumElements = BufferDesc.Height;
                    viewDesc.Buffer.StructureByteStride = desc.StructureStride;
                    Srv = rc.CreateSRV(GpuResource as NxRHI.TtBuffer, in viewDesc);
                    System.Diagnostics.Debug.Assert(Srv != null);
                }
                if (BufferDesc.CpuAccess == NxRHI.ECpuAccess.CAS_DEFAULT && (types & NxRHI.EBufferType.BFT_UAV) != 0)
                {
                    var viewDesc = new NxRHI.FUavDesc();
                    viewDesc.SetBuffer(false);
                    viewDesc.Format = BufferDesc.Format;
                    viewDesc.Buffer.FirstElement = 0;
                    viewDesc.Buffer.NumElements = BufferDesc.Height;
                    viewDesc.Buffer.StructureByteStride = desc.StructureStride;
                    Uav = rc.CreateUAV(GpuResource as NxRHI.TtBuffer, in viewDesc);
                    System.Diagnostics.Debug.Assert(Uav != null);
                }
            }

            return false;
        }
        public TtAttachBuffer Clone()
        {
            var result = new TtAttachBuffer();
            result.BufferDesc = BufferDesc;
            result.CreateBufferViews(in BufferDesc);
            return result;
        }
    }

    public class TtAttachBufferManager : IDisposable
    {
        public class TtAttachBufferPool : TtObjectPool<TtAttachBuffer>, IDisposable
        {
            public void Dispose()
            {
                this.Cleanup();
            }
            public string Name;
            public FAttachBufferDesc BufferDesc;
            //本帧内，最高同时存活数量
            public int FrameMaxLiveCount { get; set; } = 0;
            //当前存活的帧数量
            public int FrameLiveCount { get; set; } = 0;
            //当前帧，pool内分配的数量
            public int FrameAllocCount { get; set; } = 0;
            //有多少帧没有用过本Pool了
            public int NoHitFrameCount { get; set; } = 0;
            protected override TtAttachBuffer CreateObjectSync()
            {
                var result = new TtAttachBuffer();
                result.CreateBufferViews(in BufferDesc);
                return result;
            }
            protected override void OnFinalObject(TtAttachBuffer obj)
            {
                obj.Dispose();
                base.OnFinalObject(obj);
            }
            protected override void OnObjectQuery(TtAttachBuffer obj)
            {
                System.Diagnostics.Debug.Assert(obj.IsAlloc == false);
                FrameAllocCount++;
                FrameLiveCount++;
                if (FrameLiveCount > FrameMaxLiveCount)
                    FrameMaxLiveCount = FrameLiveCount;
            }
            protected override bool OnObjectRelease(TtAttachBuffer obj)
            {
                FrameLiveCount--;
                return true;
            }

        }
        ~TtAttachBufferManager()
        {
            Dispose();
        }
        public void Dispose()
        {
            foreach (var i in Pools)
            {
                i.Value.Dispose();
            }
            Pools.Clear();
        }
        public struct TtPoolCmp : IEqualityComparer<FAttachBufferDesc>
        {
            public bool Equals(FAttachBufferDesc x, FAttachBufferDesc y)
            {
                return x.IsMatch(in y);
            }
            public int GetHashCode(FAttachBufferDesc obj)
            {
                return obj.GetHashCode();
            }
        }
        public Dictionary<FAttachBufferDesc, TtAttachBufferPool> Pools { get; } = new Dictionary<FAttachBufferDesc, TtAttachBufferPool>(new TtPoolCmp());
        public TtAttachBuffer Alloc(in FAttachBufferDesc desc)
        {
            TtAttachBufferPool pool;
            if (false == Pools.TryGetValue(desc, out pool))
            {
                pool = new TtAttachBufferPool();
                pool.GrowStep = 1;
                pool.BufferDesc = desc;
                Pools.Add(desc, pool);
            }
            return pool.QueryObjectSync();
        }
        public void Free(TtAttachBuffer buffer)
        {
            TtAttachBufferPool pool;
            if (Pools.TryGetValue(buffer.BufferDesc, out pool))
            {
                pool.ReleaseObject(buffer);
            }
            else
            {
                System.Diagnostics.Debug.Assert(false);
            }
        }
        private List<FAttachBufferDesc> mRmvPools = new List<FAttachBufferDesc>();
        [ThreadStatic]
        private static Profiler.TimeScope mScopeTick;
        private static Profiler.TimeScope ScopeTick
        {
            get
            {
                if (mScopeTick == null)
                    mScopeTick = new Profiler.TimeScope(typeof(TtAttachBufferManager), nameof(Tick));
                return mScopeTick;
            }
        }
        public void Tick()
        {
            using (new Profiler.TimeScopeHelper(ScopeTick))
            {
                TryPrintCachedBuffer();
                mRmvPools.Clear();
                foreach (var i in Pools)
                {
                    if (i.Value.FrameAllocCount == 0)
                    {//本帧内，这个Pool没有分配过Buffer，可能需要丢弃
                        i.Value.NoHitFrameCount++;
                        if (i.Value.NoHitFrameCount >= 5)
                        {//连续5帧没有命中使用，丢弃
                            i.Value.Dispose();
                            mRmvPools.Add(i.Key);
                            continue;
                        }
                    }
                    else
                    {
                        i.Value.NoHitFrameCount = 0;

                        if (i.Value.PoolSize > i.Value.FrameMaxLiveCount + 2)
                        {
                            i.Value.Shrink(i.Value.FrameMaxLiveCount);
                        }
                    }
                    i.Value.FrameLiveCount = 0;
                    i.Value.FrameAllocCount = 0;
                    i.Value.FrameMaxLiveCount = 0;
                }
                foreach (var i in mRmvPools)
                {
                    Pools.Remove(i);
                }
                mRmvPools.Clear();
            }   
        }
        public bool PrintCachedBuffer { get; set; } = false;
        public void TryPrintCachedBuffer()
        {
            if (PrintCachedBuffer == false)
                return;
            PrintCachedBuffer = false;
            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "Begin AttachBuffer====");
            foreach (var i in Pools)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, $"{i.Key.ToString()} X {i.Value.PoolSize} => Max({i.Value.FrameMaxLiveCount}) / Alloc({i.Value.FrameAllocCount})");
            }
            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "End AttachBuffer====");
        }
    }
    
    public class TtGraphicsBuffers
        : IDisposable
    {
        public void Dispose()
        {
            CoreSDK.DisposeObject(ref mFrameBuffers);
            RenderTargets = null;
            DepthStencil = null;
        }
        public class TtTargetViewIdentifier
        {
            static int CurrentTargetViewId = 0;
            public TtTargetViewIdentifier()
            {
                TargetViewId = CurrentTargetViewId++;
                if (CurrentTargetViewId == int.MaxValue)
                    CurrentTargetViewId = 0;
            }
            ~TtTargetViewIdentifier()
            {
                TargetViewId = -1;
            }
            public int TargetViewId;
        }
        public TtTargetViewIdentifier TargetViewIdentifier;
        public NxRHI.FViewPort Viewport = new NxRHI.FViewPort();
        public NxRHI.TtRenderPass RenderPass { get; protected set; }
        NxRHI.TtFrameBuffers mFrameBuffers;
        public NxRHI.TtFrameBuffers FrameBuffers { get => mFrameBuffers; set => mFrameBuffers = value; }
        public TtRenderGraphPin[] RenderTargets;
        public TtRenderGraphPin DepthStencil;
        NxRHI.TtCbView mPerViewportCBuffer;
        public NxRHI.TtCbView PerViewportCBuffer
        {
            get
            {
                if (mPerViewportCBuffer == null)
                {
                    mPerViewportCBuffer = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.Binder.mCoreObject);
                    PerViewportCBuffer.SetDebugName($"Viewport");
                    UpdateViewportCBuffer();
                }
                return mPerViewportCBuffer;
            }
        }
        public void SetViewportCBuffer(GamePlay.TtWorld world, TtRenderPolicy rPolicy)
        {
            NxRHI.TtCbView cBuffer = PerViewportCBuffer;
            if (cBuffer == null)
                return;
            var shadowNode = rPolicy.FindFirstNode<Shadow.TtShadowMapNode>();
            if (shadowNode != null)
            {
                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.FadeParam, in shadowNode.mFadeParam);
                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.ShadowTransitionScale, in shadowNode.mShadowTransitionScale);
                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.ShadowMapSizeAndRcp, in shadowNode.mShadowMapSizeAndRcp);
                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.Viewer2ShadowMtx, in shadowNode.mViewer2ShadowMtx);

                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.ShadowDistance, in shadowNode.mShadowDistance);

                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.CsmDistanceArray, in shadowNode.mSumDistanceFarVec);

                cBuffer.SetMatrix(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.Viewer2ShadowMtxArray, 0, in shadowNode.mViewer2ShadowMtxArray[0]);
                cBuffer.SetMatrix(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.Viewer2ShadowMtxArray, 1, in shadowNode.mViewer2ShadowMtxArray[1]);
                cBuffer.SetMatrix(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.Viewer2ShadowMtxArray, 2, in shadowNode.mViewer2ShadowMtxArray[2]);
                cBuffer.SetMatrix(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.Viewer2ShadowMtxArray, 3, in shadowNode.mViewer2ShadowMtxArray[3]);

                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.ShadowTransitionScaleArray, in shadowNode.mShadowTransitionScaleVec);
                cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.CsmNum, in shadowNode.mCsmNum);
            }

            var dirLight = world.DirectionLight.mDirLight;
            cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.DirLight, in dirLight);

            float EnvMapMaxMipLevel = 10.0f;
            cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.EnvMapMaxMipLevel, in EnvMapMaxMipLevel);
            cBuffer.SetValue(Graphics.Pipeline.TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.EyeEnvMapMaxMipLevel, in EnvMapMaxMipLevel);

            if (rPolicy.IsImmediateFlushCBuffer)
            {
                cBuffer.FlushDirty();
            }
        }
        public unsafe void SureRenderPassFormats(TtRenderGraph policy)
        {
            var passDesc = RenderPass.mCoreObject.Desc;
            bool bNeedCreateRenderPass = false;
            for (int i = 0; i < RenderTargets.Length; i++)
            {
                var attachment = policy.AttachmentCache.GetAttachement(RenderTargets[i].Attachement.AttachmentName, RenderTargets[i].Attachement);
                if (attachment.BufferDesc.Format != passDesc.AttachmentMRTs[i].Format)
                {
                    bNeedCreateRenderPass = true;
                    passDesc.AttachmentMRTs[i].Format = attachment.BufferDesc.Format;
                }
            }
            if (DepthStencil != null)
            {
                var attachment = policy.AttachmentCache.GetAttachement(DepthStencil.Attachement.AttachmentName, DepthStencil.Attachement);
                if (attachment.BufferDesc.Format != passDesc.AttachmentDepthStencil.Format)
                {
                    bNeedCreateRenderPass = true;
                    passDesc.m_AttachmentDepthStencil.Format = attachment.BufferDesc.Format;
                }
            }
            if (bNeedCreateRenderPass)
            {
                var rc = TtEngine.Instance.GfxDevice.RenderContext;
                RenderPass = TtEngine.Instance.GfxDevice.RenderPassManager.GetPipelineState<NxRHI.FRenderPassDesc>(rc, in passDesc);

                CoreSDK.DisposeObject(ref mFrameBuffers);
                mFrameBuffers = rc.CreateFrameBuffers(RenderPass);
            }
        }
        public unsafe void BuildFrameBuffers(TtRenderGraph policy)
        {
            SureRenderPassFormats(policy);

            for (int i = 0; i < RenderTargets.Length; i++)
            {
                var attachment = policy.AttachmentCache.GetAttachement(RenderTargets[i].Attachement.AttachmentName, RenderTargets[i].Attachement);
                //RenderTargets[i].AttachBuffer = attachment;
                FrameBuffers.BindRenderTargetView((uint)i, attachment.Rtv);
            }
            if (DepthStencil != null)
            {
                var attachment = policy.AttachmentCache.GetAttachement(DepthStencil.Attachement.AttachmentName, DepthStencil.Attachement);                
                //DepthStencil.AttachBuffer = attachment;
                if (FrameBuffers != null && attachment.Dsv != null)
                {
                    FrameBuffers.BindDepthStencilView(attachment.Dsv);
                }
            }
            FrameBuffers.FlushModify();
            //UpdateFrameBuffers(, y);
        }
        public unsafe void Initialize(TtRenderPolicy policy, NxRHI.TtRenderPass renderPass)
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            RenderPass = renderPass;
            FrameBuffers = rc.CreateFrameBuffers(renderPass);

            var rpsDesc = renderPass.mCoreObject.Desc;
            RenderTargets = new TtRenderGraphPin[renderPass.mCoreObject.Desc.m_NumOfMRT];

            Viewport.m_TopLeftX = 0;
            Viewport.m_TopLeftY = 0;
            Viewport.m_MinDepth = 0;
            Viewport.m_MaxDepth = 1.0f;
            //UpdateFrameBuffers();
        }
        public unsafe bool SetRenderTarget(uint index, NxRHI.TtRenderTargetView rtv)
        {
            if (RenderPass.mCoreObject.Desc.AttachmentMRTs[index].Format != rtv.mCoreObject.Desc.Format)
                return false;
            if (RenderTargets[index] == null)
            {
                RenderTargets[index] = new TtRenderGraphPin();
            }
            RenderTargets[index].LifeMode = TtAttachBuffer.ELifeMode.Imported;
            RenderTargets[index].ImportedBuffer = new TtAttachBuffer();
            RenderTargets[index].ImportedBuffer.Rtv = rtv;
            FrameBuffers.BindRenderTargetView(index, rtv);
            return true;
        }
        public bool SetDepthStencil(NxRHI.TtDepthStencilView dsv)
        {
            if (RenderPass.mCoreObject.Desc.AttachmentDepthStencil.Format != dsv.mCoreObject.Desc.Format)
                return false;
            if (DepthStencil == null)
            {
                DepthStencil = new TtRenderGraphPin();
            }
            DepthStencil.LifeMode = TtAttachBuffer.ELifeMode.Imported;
            DepthStencil.ImportedBuffer = new TtAttachBuffer();
            DepthStencil.ImportedBuffer.Dsv = dsv;
            FrameBuffers.BindDepthStencilView(dsv);
            return true;
        }
        public void FlushModify()
        {
            FrameBuffers.FlushModify();
        }
        public bool SetRenderTarget(TtRenderGraph policy, int index, TtRenderGraphPin pin)
        {
            if (pin.PinType == TtRenderGraphPin.EPinType.Input ||
                (pin.Attachement.BufferViewTypes & NxRHI.EBufferType.BFT_RTV) != NxRHI.EBufferType.BFT_RTV)
            {
                System.Diagnostics.Debug.Assert(false);
                return false;
            }
            RenderTargets[index] = pin;
            return true;
        }
        public bool SetDepthStencil(TtRenderGraph policy, TtRenderGraphPin pin)
        {
            if (pin.PinType == TtRenderGraphPin.EPinType.Input ||
                (pin.Attachement.BufferViewTypes & NxRHI.EBufferType.BFT_DSV) != NxRHI.EBufferType.BFT_DSV)
            {
                System.Diagnostics.Debug.Assert(false);
                return false;
            }
            DepthStencil = pin;            
            return true;
        }
        public unsafe void SetSize(float x, float y)
        {
            if (x < 1.0f)
                x = 1.0f;
            if (y < 1.0f)
                y = 1.0f;
            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            if (rc == null)
                return;

            Viewport.Width = (float)x;
            Viewport.Height = (float)y;

            //UpdateFrameBuffers(x, y);
            UpdateViewportCBuffer();
        }
        public void UpdateViewportCBuffer()
        {
            unsafe
            {
                if (PerViewportCBuffer != null)
                {
                    Vector4 ViewportSizeAndRcp = new Vector4(Viewport.Width, Viewport.Height, 1 / Viewport.Width, 1 / Viewport.Height);
                    PerViewportCBuffer.SetValue(TtCoreShaderBinder.TtPerViewCBufferVarIndexer.Instance.ViewportSizeAndRcp, in ViewportSizeAndRcp);
                }
            }
        }
    }
}


namespace EngineNS.NxRHI
{
    public partial class TtGraphicDraw
    {
        public void BindGBuffer(Graphics.Pipeline.TtCamera camera, Graphics.Pipeline.TtGraphicsBuffers GBuffers)
        {
            //TtEngine.Instance.GfxDevice.CoreShaderBinder.ShaderResource.cbPerViewport
            //TtEngine.Instance.GfxDevice.CoreShaderBinder.ShaderResource.cbPerCamera

            if (GBuffers.PerViewportCBuffer != null && Effect.BindIndexer.cbPerViewport != null)
                mCoreObject.BindResource(Effect.BindIndexer.cbPerViewport.mCoreObject, GBuffers.PerViewportCBuffer.mCoreObject.NativeSuper.NativeSuper);
            if (camera.PerCameraCBuffer != null && Effect.BindIndexer.cbPerCamera != null)
                mCoreObject.BindResource(Effect.BindIndexer.cbPerCamera.mCoreObject, camera.PerCameraCBuffer.mCoreObject.NativeSuper.NativeSuper);
        }
    }
}