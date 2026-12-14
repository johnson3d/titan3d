using System;
using System.Collections.Concurrent;
using EngineNS.Graphics.Pipeline;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.NxRHI;

namespace EngineNS.Bricks.VirtualTexture
{
    /// <summary>
    /// Feedback compute 的资源绑定契约。
    /// ShadingEnv 只在 OnDrawCall 阶段通过它拿资源 (CodingGuidelines §1.2)。
    /// </summary>
    public interface TtISvtFeedbackBinder
    {
        void BindFeedbackResources(NxRHI.TtComputeDraw drawcall, string mainName);
    }

    /// <summary>两个 entry 共用 SvtResolve.cginc, 绑定全部转给 TtSvtFeedback.</summary>
    public abstract class TtSvtFeedbackShadingBase : TtComputeShadingEnv
    {
        private readonly Vector3ui mDispatchArg;

        protected TtSvtFeedbackShadingBase(string mainName, Vector3ui dispatchArg)
        {
            CodeName = RName.GetRName("shaders/Bricks/VirtualTexture/SvtResolve.cginc", RName.ERNameType.Engine);
            MainName = mainName;
            mDispatchArg = dispatchArg;
        }

        public override Vector3ui DispatchArg
        {
            get => mDispatchArg;
        }

        public override void OnDrawCall(NxRHI.TtComputeDraw drawcall, TtRenderPolicy policy)
        {
            var binder = drawcall.TagObject as TtISvtFeedbackBinder;
            if (binder == null)
                return;
            binder.BindFeedbackResources(drawcall, MainName);
        }
    }

    /// <summary>scratch -> out: 把上一帧 PS 写下的请求搬到回读缓冲 (按 Capacity 截断)。</summary>
    public class TtSvtFeedbackPassResolveShading : TtSvtFeedbackShadingBase
    {
        public const uint ThreadsPerGroup = 64;

        public TtSvtFeedbackPassResolveShading()
            : base("CS_SvtFeedbackResolve", new Vector3ui(ThreadsPerGroup, 1, 1))
        {
        }
    }

    /// <summary>帧戳自增 + scratch 计数清零, 给本帧 PS 用。</summary>
    public class TtSvtFeedbackPassResetShading : TtSvtFeedbackShadingBase
    {
        public TtSvtFeedbackPassResetShading()
            : base("CS_SvtFeedbackResetScratch", new Vector3ui(1, 1, 1))
        {
        }
    }

    /// <summary>
    /// SVT feedback 通路: PS 请求 -> resolve -> 异步回读 -> 回灌池请求。
    ///
    /// 缓冲布局与 SvtCommon.cginc / SvtResolve.cginc 逐字节一致 (raw ByteAddress):
    ///   Control[0] : 帧戳 (Reset 每帧 +1, PS 读出来给 stamp 表去重)
    ///   Scratch    : [0] = 计数, 4 + slot*16 起每项 TexId/Mip/PageX/PageY
    ///   OutList    : 与 Scratch 同尺寸, Resolve 拷贝出来供 AsyncFetchGpuData 回读
    ///   StampTable : R32_UINT Texture2DArray (MaxPageGrid x (MaxPageGrid*PageMipCount) x MaxTexIds),
    ///                键 = (page.x, page.y + mip * MaxPageGrid, texId), 值 = 最近一次请求它的帧戳;
    ///                同帧同 (页, mip) 只入列一次, 否则 1080p 一帧就能顶穿 1024 容量。
    ///                带 mip 维是必需的: 不同 mip 的页坐标会重合, 不带就会把请求互相吞掉。
    ///
    /// 时序 (TtSvtManager.Tick 开头调用):
    ///   1. 先把上一次回读解析出的请求灌回池 (赶在本帧上传预算之前)
    ///   2. 提交 Resolve(上一帧 scratch -> out) + Reset(清 scratch / 帧戳+1)
    ///   3. 隔帧 AsyncFetchGpuData(OutList) —— 同帧读会抢在 resolve 之前
    /// </summary>
    public sealed class TtSvtFeedback : IDisposable, TtISvtFeedbackBinder
    {
        /// <summary>必须与 SvtCommon.cginc 的 SVT_FEEDBACK_CAPACITY 一致</summary>
        public const uint Capacity = 1024;
        /// <summary>每项 4 个 uint (TexId/Mip/PageX/PageY)</summary>
        const uint EntryUints = 4;
        const uint ControlUints = 4;
        /// <summary>AsyncFetchGpuData 先写 RowPitch/DepthPitch 两个 uint</summary>
        const int BlobHeaderBytes = 8;

        public TtGpuBuffer<uint> Control { get; private set; }
        public TtGpuBuffer<uint> Scratch { get; private set; }
        public TtGpuBuffer<uint> OutList { get; private set; }
        public NxRHI.TtTexture StampTable { get; private set; }
        public NxRHI.TtUaView StampUav { get; private set; }

        // ---- 统计 (编辑器面板/日志用) ----
        public uint LastFetchedCount;
        public uint LastAppliedCount;
        public long StatFetchedRequests;
        public long StatAppliedRequests;

        TtSvtFeedbackPassResolveShading mResolveShading;
        TtSvtFeedbackPassResetShading mResetShading;
        NxRHI.TtComputeDraw mResolveDraw;
        NxRHI.TtComputeDraw mResetDraw;
        /// <summary>异步线程写入、渲染线程 Tick 里消费</summary>
        readonly ConcurrentQueue<(uint texId, uint mip, uint px, uint py)> mInbox =
            new ConcurrentQueue<(uint texId, uint mip, uint px, uint py)>();

        bool mShadingRequested;
        bool mNotReadyLogged;
        bool mFirstDispatchLogged;
        bool mFirstNonZeroFetchLogged;
        long StatDispatches;
        bool mFetchInflight;
        int mFetchDelay = -1;
        bool mDisposed;
        long mFrameCount;
        /// <summary>
        /// 回读 target。作为成员持久复用 —— 每次 new 会产生托管对象并让 native 缓冲重新分配,
        /// 而这条路径约每 2~3 帧就走一次。用 TtBlobObject 而不是裸 IBlobObject:
        /// 它是 AuxPtrType, 自带 IDisposable + 终结器兜底, 不会漏释放 native 引用。
        /// 单次飞行由 mFetchInflight 保证。
        /// </summary>
        EngineNS.Support.TtBlobObject mFetchBlob;

        public bool IsReady
        {
            get => BuffersReady && StampUav != null;
        }

        /// <summary>三块缓冲是否齐 (stamp 表在缓冲之后建, 不能拿 IsReady 做建表前置判断)</summary>
        bool BuffersReady
        {
            get => Control != null && Scratch != null && OutList != null;
        }

        public bool IsShadingReady
        {
            get => mResolveShading != null && mResolveShading.IsReady &&
                   mResetShading != null && mResetShading.IsReady;
        }

        // ------------------------------------------------------------------
        // 资源
        // ------------------------------------------------------------------
        /// <summary>建缓冲/去重表并异步编译 shader. 幂等, 由 manager 在首次 Tick 时调。</summary>
        public void EnsureInit(TtSvtManager owner)
        {
            if (mDisposed || IsReady || owner == null)
                return;

            var scratchUints = 1 + Capacity * EntryUints;
            unsafe
            {
                // 必须给零初值: 和探针同一个坑, 未初始化时 scratch[0] 是个随机大数,
                // resolve 会照它去拷贝一片垃圾请求
                var zeros = new uint[scratchUints];
                fixed (uint* p = zeros)
                {
                    Control = AllocUintBuffer(ControlUints, p);
                    Scratch = AllocUintBuffer(scratchUints, p);
                    OutList = AllocUintBuffer(scratchUints, p);
                }
            }
            if (!BuffersReady)
                return;

            CreateStampTable();
            RequestShadings();

            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"SvtFeedback: created scratch={1 + Capacity * EntryUints}u capacity={Capacity} " +
                $"stamp={TtSvtManager.MaxPageGrid}x{TtSvtManager.MaxPageGrid * TtSvtManager.PageMipCount}x{TtSvtManager.TexIdCapacity}");
        }

        static unsafe TtGpuBuffer<uint> AllocUintBuffer(uint count, uint* pInit)
        {
            var buf = new TtGpuBuffer<uint>();
            buf.SetSize(count, pInit, NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);
            return buf;
        }

        void CreateStampTable()
        {
            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            var desc = new NxRHI.FTextureDesc();
            desc.SetDefault();
            desc.Usage = NxRHI.EGpuUsage.USAGE_DEFAULT;
            desc.BindFlags = NxRHI.EBufferType.BFT_UAV;
            desc.Format = EPixelFormat.PXF_R32_UINT;
            desc.Width = TtSvtManager.MaxPageGrid;
            // 第二维按 mip 摊开: 去重键 = (page.x, page.y + mip * MaxPageGrid, slice),
            // 与 SvtCommon.cginc 的 SVT_RequestPage 索引方式逐字对应
            desc.Height = TtSvtManager.MaxPageGrid * TtSvtManager.PageMipCount;
            desc.ArraySize = TtSvtManager.TexIdCapacity;
            desc.MipLevels = 1;
            StampTable = rc.CreateTexture(in desc);
            if (StampTable == null)
                return;
            StampTable.SetDebugName("SvtFeedbackStamp");

            var uavDesc = new NxRHI.FUavDesc();
            uavDesc.SetTexture2D();
            uavDesc.Format = EPixelFormat.PXF_R32_UINT;
            uavDesc.ViewDimension = NxRHI.EDimensionUAV.UAV_DIMENSION_TEXTURE2DARRAY;
            uavDesc.Texture2DArray.MipSlice = 0;
            uavDesc.Texture2DArray.FirstArraySlice = 0;
            uavDesc.Texture2DArray.ArraySize = TtSvtManager.TexIdCapacity;
            uavDesc.Texture2DArray.PlaneSlice = 0;
            StampUav = rc.CreateUAV(StampTable, in uavDesc);
        }

        void RequestShadings()
        {
            if (mShadingRequested)
                return;
            mShadingRequested = true;

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            mResolveDraw = rc.CreateComputeDraw();
            mResetDraw = rc.CreateComputeDraw();
            TtEngine.Instance.TaskCollector.AddWaitTask(CreateShadingsAsync());
        }

        async Thread.Async.TtTask CreateShadingsAsync()
        {
            try
            {
                mResolveShading = (TtSvtFeedbackPassResolveShading)await TtShadingEnv.CreateShadingEnv(
                    typeof(TtSvtFeedbackPassResolveShading));
                mResetShading = (TtSvtFeedbackPassResetShading)await TtShadingEnv.CreateShadingEnv(
                    typeof(TtSvtFeedbackPassResetShading));
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtFeedback: shadings ready resolve={(mResolveShading != null && mResolveShading.IsReady)} " +
                    $"reset={(mResetShading != null && mResetShading.IsReady)}");
            }
            catch (Exception e)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"SvtFeedback: create shading failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // 每帧 (渲染线程)
        // ------------------------------------------------------------------
        public void TickOnRenderThread(TtSvtManager owner)
        {
            if (mDisposed || owner == null)
                return;

            EnsureInit(owner);
            if (!IsReady)
                return;

            DrainInbox(owner);

            // 每 ~120 帧打一行统计: 验收时要能直接从日志判断请求/回灌量是否合理
            if ((++mFrameCount % 120) == 0)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtFeedback: {GetStatLine()} {owner.GetPoolStatLine()} dispatches={StatDispatches}");
            }

            if (!IsShadingReady)
            {
                if (!mNotReadyLogged)
                {
                    mNotReadyLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                        "SvtFeedback: shader 尚未编译完成, 本帧跳过 dispatch (稍候自动生效)");
                }
                return;
            }

            SubmitResolveAndReset();
            ScheduleFetch();
        }

        void SubmitResolveAndReset()
        {
            var cmd = NxRHI.TtCommandList.GetCmdList();
            using (new NxRHI.TtCmdListScope(cmd, "SvtFeedback"))
            {
                uint groups = (Capacity + TtSvtFeedbackPassResolveShading.ThreadsPerGroup - 1) /
                              TtSvtFeedbackPassResolveShading.ThreadsPerGroup;
                mResolveShading.SetDrawcallDispatch(this, null, mResolveDraw, groups, 1, 1, false);
                cmd.PushGpuDraw(mResolveDraw);

                // resolve 之后才能清零: 反过来会把上一帧的请求丢掉
                mResetShading.SetDrawcallDispatch(this, null, mResetDraw, 1, 1, 1, false);
                cmd.PushGpuDraw(mResetDraw);
                cmd.FlushDraws();
            }
            TtEngine.Instance.GfxDevice.RenderQueue.QueueCmdlist(cmd, "SvtFeedback.Resolve",
                NxRHI.EQueueType.QU_Default, false);

            StatDispatches++;
            if (!mFirstDispatchLogged)
            {
                mFirstDispatchLogged = true;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtFeedback: first resolve/reset dispatch submitted (resolve groups={(Capacity + TtSvtFeedbackPassResolveShading.ThreadsPerGroup - 1) / TtSvtFeedbackPassResolveShading.ThreadsPerGroup}, reset 1)");
            }
        }

        void ScheduleFetch()
        {
            if (mFetchInflight)
                return;
            // dispatch 排在本帧命令末尾, 同帧回读会抢在它前面执行 —— 隔帧发
            if (mFetchDelay < 0)
            {
                mFetchDelay = 1;
                return;
            }
            if (mFetchDelay > 0)
            {
                mFetchDelay--;
                return;
            }
            mFetchInflight = true;
            TtEngine.Instance.TaskCollector.AddWaitTask(FetchAsync());
        }

        /// <summary>取回读 blob (首次创建) 并清空上一轮内容。native FetchGpuData 是 PushData 追加语义, 不清会越读越长。</summary>
        bool EnsureFetchBlob()
        {
            if (mFetchBlob == null)
                mFetchBlob = new EngineNS.Support.TtBlobObject();
            if (mFetchBlob.mCoreObject.IsValidPointer == false)
                return false;
            mFetchBlob.ReSize(0);
            return true;
        }

        void ReleaseFetchBlob()
        {
            CoreSDK.DisposeObject(ref mFetchBlob);
        }

        async Thread.Async.TtTask FetchAsync()
        {
            try
            {
                if (EnsureFetchBlob() == false)
                    return;
                if (await OutList.GpuBuffer.AsyncFetchGpuData(0, mFetchBlob.mCoreObject) == false)
                    return;
                unsafe
                {
                    if (mFetchBlob.Size <= BlobHeaderBytes)
                        return;
                    var u = (uint*)((byte*)mFetchBlob.DataPointer + BlobHeaderBytes);
                    uint count = u[0];
                    if (count > Capacity)
                        count = Capacity;
                    LastFetchedCount = count;
                    for (uint i = 0; i < count; i++)
                    {
                        uint o = 1 + i * EntryUints;
                        mInbox.Enqueue((u[o + 0], u[o + 1], u[o + 2], u[o + 3]));
                    }
                    StatFetchedRequests += count;
                    if (count > 0 && !mFirstNonZeroFetchLogged)
                    {
                        mFirstNonZeroFetchLogged = true;
                        // 诊断增强: 把前 8 条原样打出来 (shader 侧用 Mip 字段当探测 tag)
                        var sb = new System.Text.StringBuilder();
                        uint probe = count < 8 ? count : 8;
                        for (uint k = 0; k < probe; k++)
                        {
                            uint oo = 1 + k * EntryUints;
                            sb.Append($"[{k}] tex{u[oo]} mip{u[oo + 1]} a={u[oo + 2]} b={u[oo + 3]} | ");
                        }
                        Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                            $"SvtFeedback: first non-zero fetch count={count} {sb}");
                    }
                }
            }
            catch (Exception e)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"SvtFeedback: AsyncFetchGpuData failed: {e}");
            }
            finally
            {
                mFetchInflight = false;
                mFetchDelay = 1;
                // Dispose 时正有回读在飞: 由这里收尾, 避免释放掉还在写给它的 native blob
                if (mDisposed)
                    ReleaseFetchBlob();
            }
        }

        void DrainInbox(TtSvtManager owner)
        {
            // 单帧上限: 回读最多 Capacity 条, 多出来的留到下一帧, 不阻塞渲染
            var budget = (int)Capacity * 2;
            int applied = 0;
            while (applied < budget && mInbox.TryDequeue(out var req))
            {
                if (req.texId < (uint)owner.TextureCount)
                    owner.RequestPage(owner.Textures[(int)req.texId], (int)req.mip, req.px, req.py);
                applied++;
            }
            LastAppliedCount = (uint)applied;
            StatAppliedRequests += applied;
        }

        // ------------------------------------------------------------------
        // 绑定 (只允许在 OnDrawCall 里调)
        // ------------------------------------------------------------------
        public void BindFeedbackResources(NxRHI.TtComputeDraw drawcall, string mainName)
        {
            if (drawcall == null || !IsReady)
                return;

            switch (mainName)
            {
                case "CS_SvtFeedbackResolve":
                    drawcall.BindSrv("SvtFeedbackScratchRead", Scratch.Srv);
                    drawcall.BindUav("SvtFeedbackOut", OutList.Uav);
                    break;
                case "CS_SvtFeedbackResetScratch":
                    // Control 的 RW 视图在 SvtResolve.cginc 里叫 SvtFeedbackControlRW
                    // (PS 侧同名变量是只读 ByteAddressBuffer, 不能重复声明成 UAV)
                    drawcall.BindUav("SvtFeedbackScratch", Scratch.Uav);
                    drawcall.BindUav("SvtFeedbackControlRW", Control.Uav);
                    break;
            }
        }

        // ------------------------------------------------------------------
        // 日志
        // ------------------------------------------------------------------
        public string GetStatLine()
        {
            return $"feedback fetched={StatFetchedRequests} applied={StatAppliedRequests} " +
                   $"lastFetch={LastFetchedCount} lastApply={LastAppliedCount} pending={mInbox.Count}";
        }

        public void Dispose()
        {
            if (mDisposed)
                return;
            mDisposed = true;

            CoreSDK.DisposeObject(ref mResolveDraw);
            CoreSDK.DisposeObject(ref mResetDraw);
            // 属性不能传 ref, 拆成局部变量再写回
            var control = Control;
            CoreSDK.DisposeObject(ref control);
            Control = control;
            var scratch = Scratch;
            CoreSDK.DisposeObject(ref scratch);
            Scratch = scratch;
            var outList = OutList;
            CoreSDK.DisposeObject(ref outList);
            OutList = outList;
            var stampUav = StampUav;
            CoreSDK.DisposeObject(ref stampUav);
            StampUav = stampUav;
            var stampTable = StampTable;
            CoreSDK.DisposeObject(ref stampTable);
            StampTable = stampTable;
            mResolveShading = null;
            mResetShading = null;
            mInbox.Clear();
            // 没有回读在飞就立即释放; 在飞的情况由 FetchAsync 的 finally 释放
            if (mFetchInflight == false)
                ReleaseFetchBlob();
        }
    }
}
