using System;
using System.Collections.Generic;

namespace EngineNS.Bricks.VirtualTexture
{
    /// <summary>
    /// SVT 全局入口 —— 全局唯一的那一份状态都在这里:
    ///   · SvtPageTable : R32_UINT Texture2DArray, MaxPageGrid x MaxPageGrid x MaxTexIds,
    ///                    slice = 全局 texId, 值 = 物理格号 phys (layer * PoolLayerTiles + local),
    ///                    0xFFFFFFFF = 未驻留。mip 链是 32x32 的满链 (6 级)。
    ///   · SvtDescs     : StructuredBuffer&lt;FSvtDesc&gt;, 下标 = 全局 texId。
    ///   · texId 分配    : 单调递增, 上限 MaxTexIds。
    ///   · 请求队列      : CPU 矩形请求与 PS feedback 回灌在 RequestPage 合流。
    ///   · feedback     : 全局一份 (只有 PS 采样点会写)。
    /// 物理页池本身按 format 分 (TtSvtPool, 每个 format 一张 Texture2DArray)。
    ///
    /// 实例归 <see cref="TtEngine.SvtManager"/> 持有 (引擎内禁止新增静态单件, 否则构造/析构时序不可控)。
    ///
    /// 线程约定: 所有方法都在引擎主线程调用。上传走 FTransientCmd(QU_Transfer),
    /// 每帧由需要 SVT 的渲染节点调 <see cref="Tick"/> 推进驻留闭环 —— 不挂 ITickable,
    /// 因为 TickableManager 的 Tick 派发在编辑器/游戏两条路径上都没有统一保证。
    /// </summary>
    public sealed class TtSvtManager : IDisposable
    {
        public const uint MaxPageGrid = (uint)ESvtConstants.MaxPageGrid;
        public const uint TexIdCapacity = (uint)ESvtConstants.MaxTexIds;
        /// <summary>页表 mip 链长度 = 1 + log2(MaxPageGrid); 32x32 的满链只有 6 级</summary>
        public const uint PageMipCount = (uint)ESvtConstants.PageMipCount;

        readonly Dictionary<EPixelFormat, TtSvtPool> mPools = new Dictionary<EPixelFormat, TtSvtPool>();
        /// <summary>族 → 池 (shader 里每族只有一张 Texture2DArray, 同族多池只能后者胜)</summary>
        readonly TtSvtPool[] mFamilyPools = new TtSvtPool[(int)ESvtPoolFamily.BC7 + 1];
        long mLastTickFrame = -1;

        /// <summary>
        /// 待登记队列: 材质/贴图资产加载完成时 (任意线程) 塞进来,
        /// 由 <see cref="Tick"/> 在渲染线程消费 —— 建池/建 GPU 资源只能在渲染线程做。
        /// </summary>
        readonly List<RName> mPendingSrv = new List<RName>();
        readonly HashSet<RName> mPendingSrvSet = new HashSet<RName>();
        /// <summary>待处理状态: true = 登记成池成员, false = 从池里注销 (IsSvt 取消勾选)</summary>
        readonly Dictionary<RName, bool> mPendingSrvState = new Dictionary<RName, bool>();

        /// <summary>srv 自动登记时每个 format 的默认池预算 (MB)</summary>
        public uint SrvPoolSizeMB { get; set; } = 64;

        /// <summary>渲染帧序号 (每池 LRU 的 lastUse 时间轴)</summary>
        public long FrameNumber { get; private set; }

        // ---- 全局页表 ----
        public NxRHI.TtTexture PageTable { get; private set; }
        public NxRHI.TtSrView PageTableSrv { get; private set; }
        /// <summary>CPU 侧页表镜像: [mip][texId * gridW*gridH + y*gridW + x]</summary>
        uint[][] mCpuPageTable;
        /// <summary>[mip * TexIdCapacity + texId] 的脏位: 只重传改过的 slice, 不做整片重传</summary>
        bool[] mPageTableDirty;
        /// <summary>页表上传用的 CPU 临时区 (MaxPageGrid² uint), 复用避免每次 Flush 都 new</summary>
        uint[] mPageTableScratch;

        // ---- 全局描述表 ----
        public Graphics.Pipeline.TtCpu2GpuBuffer<FSvtDesc> Descs { get; } = new Graphics.Pipeline.TtCpu2GpuBuffer<FSvtDesc>();

        // ---- texId 分配 ----
        /// <summary>下标 = texId; 已释放的槽位是 null (槽位由 mFreeTexIds 复用)</summary>
        readonly List<TtSvtTexture> mTextures = new List<TtSvtTexture>();
        /// <summary>已释放的 texId 槽位: 不复用的话 level 流式进出会把 512 格吃光</summary>
        readonly Stack<uint> mFreeTexIds = new Stack<uint>();
        public IReadOnlyList<TtSvtTexture> Textures
        {
            get => mTextures;
        }
        /// <summary>已分配的 texId 高水位 (含已释放的槽位); 页表回传按它遍历</summary>
        public int TextureCount
        {
            get => mTextures.Count;
        }
        /// <summary>活着的成员数 (不含已释放槽位)</summary>
        public int LiveTextureCount
        {
            get => mTextures.Count - mFreeTexIds.Count;
        }
        /// <summary>
        /// texId 分配表版本号: 每次分配/回收都递增。
        /// 材质侧用它做"要不要重写 cbPerMaterial.SvtTexId_*"的脏判断 ——
        /// 按名字查 texId 是线性扫 (512 格), 不能每个 drawcall 都跑。
        /// </summary>
        public uint TexIdSerial { get; private set; }

        /// <summary>
        /// 按纹理资产名查它当前的 texId (材质层 SVT 绑定时用)。
        /// texId 是运行期分配的, 跨会话/流式进出会变, 所以只能运行时查, 不能编译期写死。
        /// </summary>
        public bool TryGetTexId(RName name, out uint texId)
        {
            if (name != null)
            {
                for (int i = 0; i < mTextures.Count; i++)
                {
                    var tex = mTextures[i];
                    if (tex != null && tex.TexId != uint.MaxValue && tex.Name == name)
                    {
                        texId = (uint)i;
                        return true;
                    }
                }
            }
            texId = uint.MaxValue;
            return false;
        }

        /// <summary>PS 缺页请求通路 (全局一份; 只有 PS 采样的 texId 会被收集)</summary>
        public TtSvtFeedback Feedback { get; private set; }

        // ---- 请求队列 (CPU 矩形请求 + feedback 回灌的合流点) ----
        readonly HashSet<ulong> mRequests = new HashSet<ulong>();
        readonly List<ulong> mRequestOrder = new List<ulong>();

        /// <summary>GPU 资源已建 (页表一旦建就不再变)</summary>
        bool mGpuCreated;

        public bool IsReady
        {
            get => mGpuCreated && PageTable != null && PageTableSrv != null;
        }

        public TtSvtManager()
        {
            // TtCpu2GpuBuffer 必须先 Initialize 才能 PushData
            Descs.Initialize(NxRHI.EBufferType.BFT_SRV);
        }

        public IEnumerable<TtSvtPool> Pools => mPools.Values;

        public TtSvtPool FindPool(EPixelFormat format)
        {
            mPools.TryGetValue(format, out var pool);
            return pool;
        }

        /// <summary>
        /// 取某格式族的池 (绘制绑定的入口)。shader 端每族只声明一张 Texture2DArray,
        /// 所以同族只能有一张对外可见; 建第二个同族池时仅告警, 绑定以最新一个为准。
        /// </summary>
        public TtSvtPool FindFamilyPool(ESvtPoolFamily family)
        {
            var idx = (int)family;
            if (idx < 0 || idx >= mFamilyPools.Length)
                return null;
            return mFamilyPools[idx];
        }

        void AttachFamilyPool(TtSvtPool pool)
        {
            var idx = (int)pool.Family;
            if (idx < 0 || idx >= mFamilyPools.Length)
                return;
            var old = mFamilyPools[idx];
            if (old != null && ReferenceEquals(old, pool) == false)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"SvtManager: pool {pool.Format} shares shader family {pool.Family} with {old.Format}; " +
                    $"only the newest one is bindable (add a Texture2DArray per family in SvtCommon.cginc to split)");
            }
            mFamilyPools[idx] = pool;
        }

        // ------------------------------------------------------------------
        // GPU 资源 (页表 / 描述表 / feedback)
        // ------------------------------------------------------------------
        /// <summary>建全局页表 + CPU 镜像 + feedback。幂等, 首次需要 SVT 时调用。</summary>
        public void EnsureGpuResources()
        {
            if (mGpuCreated)
                return;     // 只在首次建; 创建失败也不重试 (避免每帧刷屏 + 反复分配)
            mGpuCreated = true;

            var rc = TtEngine.Instance.GfxDevice.RenderContext;

            var ptDesc = new NxRHI.FTextureDesc();
            ptDesc.SetDefault();
            ptDesc.Usage = NxRHI.EGpuUsage.USAGE_DEFAULT;
            ptDesc.BindFlags = NxRHI.EBufferType.BFT_SRV;
            ptDesc.Format = EPixelFormat.PXF_R32_UINT;
            ptDesc.Width = MaxPageGrid;
            ptDesc.Height = MaxPageGrid;
            ptDesc.ArraySize = TexIdCapacity;
            ptDesc.MipLevels = PageMipCount;
            PageTable = rc.CreateTexture(in ptDesc);
            if (PageTable == null)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"SvtManager: create page table {MaxPageGrid}x{MaxPageGrid}x{TexIdCapacity} failed");
                return;
            }
            PageTable.SetDebugName("SvtPageTable");

            var ptSrvDesc = new NxRHI.FSrvDesc();
            ptSrvDesc.SetTexture2DArray();
            ptSrvDesc.Type = NxRHI.ESrvType.ST_Texture2DArray;
            ptSrvDesc.Format = EPixelFormat.PXF_R32_UINT;
            ptSrvDesc.Texture2DArray.MipLevels = PageMipCount;
            ptSrvDesc.Texture2DArray.FirstArraySlice = 0;
            ptSrvDesc.Texture2DArray.ArraySize = TexIdCapacity;
            PageTableSrv = rc.CreateSRV(PageTable, in ptSrvDesc);
            if (PageTableSrv == null)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    "SvtManager: create page table srv failed");
                return;
            }

            // CPU 镜像: 全部初始化为未驻留 (纹理创建后内容是未定义的)
            mCpuPageTable = new uint[PageMipCount][];
            mPageTableDirty = new bool[PageMipCount * TexIdCapacity];
            for (uint mip = 0; mip < PageMipCount; mip++)
            {
                var w = Math.Max(1u, MaxPageGrid >> (int)mip);
                var cells = new uint[w * w * TexIdCapacity];
                for (int i = 0; i < cells.Length; i++)
                    cells[i] = TtSvtPool.PageNotResident;
                mCpuPageTable[mip] = cells;
            }

            Feedback ??= new TtSvtFeedback();

            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"SvtManager: created global page table {MaxPageGrid}x{MaxPageGrid}x{TexIdCapacity} " +
                $"mips={PageMipCount} descStride={System.Runtime.InteropServices.Marshal.SizeOf<FSvtDesc>()}B feedback=on");
        }

        // ------------------------------------------------------------------
        // 池
        // ------------------------------------------------------------------
        /// <summary>
        /// 取该 format 的池 (每 format 一张 Texture2DArray, 一个 format 只能有一份池)。
        /// 未压缩格式的页数据从源纹理 GPU→GPU 按页拷贝 (AddDynamicTexture),
        /// BC 格式的页数据来自 .svtile 静态切片 (AddTexture)。
        /// </summary>
        public TtSvtPool GetOrCreatePool(EPixelFormat format, uint poolSizeMB)
        {
            if (mPools.TryGetValue(format, out var pool))
                return pool;
            EnsureGpuResources();
            pool = new TtSvtPool(this, format, poolSizeMB);
            mPools[format] = pool;
            AttachFamilyPool(pool);
            return pool;
        }

        /// <summary>地形等运行时生成纹理的入口 (语义与 GetOrCreatePool 完全相同, 名字保留兼容)</summary>
        public TtSvtPool GetOrCreateDynamicPool(EPixelFormat format, uint poolSizeMB)
        {
            return GetOrCreatePool(format, poolSizeMB);
        }

        // ------------------------------------------------------------------
        // srv 资产自动登记 (材质层 SVT)
        // ------------------------------------------------------------------
        /// <summary>登记一个 srv 成池成员 (等价于 <see cref="SetSrvAssetEnabled"/>(name, true))</summary>
        public void RegisterSrvAsset(RName srvAsset)
        {
            SetSrvAssetEnabled(srvAsset, true);
        }

        /// <summary>
        /// 设置某 srv 的 SVT 启用状态 (任意线程): true = 登记成对应 BC 池成员, false = 从池里注销。
        /// 只入队, 真正的建池/切片/释放由渲染线程的 Tick 做 ——
        /// 编辑器里勾/取消 IsSvt 后不需要重启 (保底消费者见 <see cref="TickPending"/>)。
        /// </summary>
        public void SetSrvAssetEnabled(RName srvAsset, bool enabled)
        {
            if (srvAsset == null)
                return;
            lock (mPendingSrv)
            {
                mPendingSrvState[srvAsset] = enabled;
                if (mPendingSrvSet.Add(srvAsset))
                    mPendingSrv.Add(srvAsset);
            }
        }

        /// <summary>
        /// 渲染线程保底入口: 只有排队操作时才推一次 Tick。
        /// 纯空场景/纯 UI 场景没有地形与 SVT 材质节点调 Tick, 靠这里消费登记/注销队列。
        /// </summary>
        public void TickPending()
        {
            bool has;
            lock (mPendingSrv)
                has = mPendingSrv.Count > 0;
            if (has)
                Tick();
        }

        /// <summary>
        /// 若该 srv 资产在 ameta 里标了 IsSvt 就入队登记 (任意线程)。
        /// TextureManager 首次加载 srv 时调用 —— 材质走 TextureManager 直取贴图,
        /// 不一定经过 <see cref="NxRHI.TtSrViewAMeta.GetAsset"/> 那条路。
        /// </summary>
        public void RegisterSrvAssetIfMarked(RName srvAsset)
        {
            if (srvAsset == null || TtEngine.Instance.Config.Feature_UseSVT == false)
                return;
            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(srvAsset) as NxRHI.TtSrViewAMeta;
            if (ameta != null && ameta.IsSvt)
                RegisterSrvAsset(srvAsset);
        }

        void ProcessPendingSrv()
        {
            RName[] batch;
            bool[] states;
            lock (mPendingSrv)
            {
                if (mPendingSrv.Count == 0)
                    return;
                batch = mPendingSrv.ToArray();
                states = new bool[batch.Length];
                for (int i = 0; i < batch.Length; i++)
                    states[i] = mPendingSrvState.TryGetValue(batch[i], out var enabled) == false || enabled;
                mPendingSrv.Clear();
                mPendingSrvSet.Clear();
                mPendingSrvState.Clear();
            }
            for (int i = 0; i < batch.Length; i++)
            {
                if (states[i])
                    RegisterSrvAssetNow(batch[i]);
                else
                    ReleaseSrvAssetNow(batch[i]);
            }
        }

        /// <summary>
        /// 渲染线程: 把一个 .srv 登记成对应 format 池的静态成员。
        /// .svtile 只写 BC 块压缩 (TtSvtileWriter 注释), 所以未压缩贴图必须先 cook 成 BC。
        /// </summary>
        void RegisterSrvAssetNow(RName srvAsset)
        {
            if (TryGetTexId(srvAsset, out _))
                return;     // 已登记 (重复启用/重复加载), 不重复建成员
            var desc = NxRHI.TtTextureCookManager.LoadEffectivePictureDesc(srvAsset);
            if (desc == null)
            {
                if (NxRHI.TtTextureCookManager.Cook(srvAsset) == false)
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                        $"SvtManager: {srvAsset.Name} 标为 SVT 但 cook 失败, 无法登记");
                    return;
                }
                desc = NxRHI.TtTextureCookManager.LoadEffectivePictureDesc(srvAsset);
                if (desc == null)
                    return;
            }
            var family = TtSvtPool.FamilyOf(desc.Format);
            if (TtSvtPool.IsBCFamily(family) == false)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"SvtManager: {srvAsset.Name} format={desc.Format} 不是 BC 块压缩; " +
                    $".svtile 只接受 BC, 请在贴图资产里改压缩格式后重新 cook");
                return;
            }
            var pool = GetOrCreatePool(desc.Format, SrvPoolSizeMB);
            var tex = pool.AddTexture(srvAsset, true, 0, out var msg);
            if (tex == null)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"SvtManager: {srvAsset.Name} 登记 SVT 失败: {msg}");
                return;
            }
            // 静态成员没有 PreloadMember 调用点 (只有地形动态成员会调), 所以这里必须主动补一次:
            // 粗 mip 尾部不常驻的话, shader 缺页上溯走到 MipCount-1 仍然没页 → 洋红,
            // 表现为球体轮廓/极点等 mip>=1 的区域永远缺页 (与 texId 来源无关)。
            var preload = pool.PreloadMember(tex);
            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"SvtManager: +srv texId={tex.TexId} {srvAsset.Name} ({desc.Format} {tex.Width}x{tex.Height} " +
                $"grid={tex.GridW0}x{tex.GridH0} mips={tex.MipCount} preload={preload} pages)");
        }

        /// <summary>
        /// 渲染线程: 把 srv 从池里注销 (IsSvt 取消勾选 / 贴图换回普通采样)。
        /// 归还物理格 + 复位页表 slice + 回收 texId, 否则池容量与 texId 会被死成员吃掉。
        /// </summary>
        void ReleaseSrvAssetNow(RName srvAsset)
        {
            for (int i = 0; i < mTextures.Count; i++)
            {
                var tex = mTextures[i];
                if (tex == null || tex.TexId == uint.MaxValue || tex.Name != srvAsset)
                    continue;
                var texId = tex.TexId;
                ReleaseTexture(tex);
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"SvtManager: -srv texId={texId} {srvAsset.Name}");
                return;
            }
        }

        // ------------------------------------------------------------------
        // texId / 描述表 / 页表
        // ------------------------------------------------------------------
        /// <summary>
        /// 分配全局 texId 并把成员写进描述表 + 把该 slice 的整条页表置为未驻留。
        /// 返回 false 表示 texId 用尽或页表未建。
        /// </summary>
        public bool RegisterTexture(TtSvtTexture tex, TtSvtPool pool, uint texW, uint texH,
            uint mipCount, uint gridW, uint gridH)
        {
            if (tex == null || pool == null)
                return false;
            EnsureGpuResources();
            if (IsReady == false)
                return false;
            if (mTextures.Count >= (int)TexIdCapacity)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"SvtManager: texId exhausted ({mTextures.Count}/{TexIdCapacity})");
                return false;
            }

            // 优先复用已释放的槽位: level 反复流式进出时 texId 不能单调增长
            var texId = mFreeTexIds.Count > 0 ? mFreeTexIds.Pop() : (uint)mTextures.Count;
            tex.TexId = texId;
            tex.Pool = pool;
            if (texId < (uint)mTextures.Count)
                mTextures[(int)texId] = tex;
            else
                mTextures.Add(tex);

            // 该 slice 的整条页表先置为未驻留, 避免读到别的纹理残留的物理格号。
            // 覆盖全部页表 mip (而不是只到成员 mipCount): 未定义的 GPU 内容不许被采样端读到。
            for (int mip = 0; mip < PageMipCount; mip++)
            {
                ResetSliceMip(texId, mip);
                MarkPageTableDirty(mip, texId);
            }

            var desc = new FSvtDesc
            {
                mTexW = texW,
                mTexH = texH,
                mMipCount = mipCount,
                mSlice = texId,
                mGridW = gridW,
                mGridH = gridH,
                mPoolFamily = (uint)pool.Family,
                mFlags = 0,
            };
            // 复用槽位时必须覆盖原描述, 不能追加 (追加会让下标与 texId 错位)
            if (texId < (uint)Descs.DataArray.Count)
                Descs.UpdateData((int)texId, desc);
            else
                Descs.PushData(desc);
            Descs.Flush2GPU(null);

            // 首帧采样之前页表里就必须是"未驻留"而不是垃圾: 立刻推一次
            using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtPageTableInit"))
            {
                FlushPageTable(tsCmd.CmdList);
            }
            TexIdSerial++;
            return true;
        }

        /// <summary>
        /// 释放一个成员: 归还它占着的物理格 + 复位页表 slice + 回收 texId。
        /// 不回收的后果: texId 在 level 流式进出时单调增长 (512 格用尽后新 level 登记失败,
        /// 整层退化成兜底色), 已驻留页也会永久占住池容量 (LRU 只能在活成员之间轮转)。
        /// 必须在渲染线程调用 (与 Tick 同一线程)。
        /// </summary>
        public void ReleaseTexture(TtSvtTexture tex)
        {
            if (tex == null)
                return;
            var texId = tex.TexId;
            if (texId == uint.MaxValue || texId >= (uint)mTextures.Count ||
                ReferenceEquals(mTextures[(int)texId], tex) == false)
                return;     // 已释放/不是这个槽位的成员

            // 1) 池里的物理格先还回去 (页表里的 phys 也在这里被失效)
            tex.Pool?.FreeMember(tex);

            // 2) 该 texId 的整条页表 slice 复位: 池格马上会被别的成员占走,
            //    旧 phys 绝不能再被采样端读到
            for (int mip = 0; mip < PageMipCount; mip++)
            {
                ResetSliceMip(texId, mip);
                MarkPageTableDirty(mip, texId);
            }

            // 3) 丢弃这个 texId 上还没派发的请求: 槽位会在下一帧被复用,
            //    旧 (texId, mip, page) 键会指向新成员的错误页
            mRequests.RemoveWhere(k => (uint)(k >> 40) == texId);
            mRequestOrder.RemoveAll(k => (uint)(k >> 40) == texId);

            mTextures[(int)texId] = null;
            mFreeTexIds.Push(texId);
            tex.TexId = uint.MaxValue;
            tex.Pool = null;
            tex.Dispose();
            TexIdSerial++;

            // 4) 立刻回传一次页表: 池格同帧就可能被复用, 不能等下一次 Tick
            if (IsReady)
            {
                using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtRelease"))
                {
                    FlushPageTable(tsCmd.CmdList);
                }
            }
        }

        void ResetSliceMip(uint texId, int mip)
        {
            var gridW = (int)Math.Max(1u, MaxPageGrid >> mip);
            var cells = mCpuPageTable[mip];
            var start = (int)(texId * (uint)(gridW * gridW));
            for (int i = 0; i < gridW * gridW; i++)
                cells[start + i] = TtSvtPool.PageNotResident;
        }

        /// <summary>CPU 镜像里 (mip, texId, px, py) 那一格</summary>
        internal ref uint PageRef(int mip, uint texId, int px, int py, out int gridW)
        {
            gridW = (int)Math.Max(1u, MaxPageGrid >> mip);
            var idx = (int)(texId * (uint)(gridW * gridW) + (uint)(py * gridW + px));
            return ref mCpuPageTable[mip][idx];
        }

        /// <summary>标记 (mip, texId) 这一格页表需要回传 GPU</summary>
        internal void MarkPageTableDirty(int mip, uint texId)
        {
            if (mPageTableDirty == null)
                return;
            mPageTableDirty[mip * TexIdCapacity + texId] = true;
        }

        /// <summary>把脏页表 slice 回传 GPU</summary>
        internal void FlushPageTable(NxRHI.ICommandList cmd)
        {
            if (mPageTableDirty == null)
                return;
            var count = (uint)mTextures.Count;
            for (int mip = 0; mip < PageMipCount; mip++)
            {
                var baseIdx = mip * TexIdCapacity;
                for (uint t = 0; t < count; t++)
                {
                    if (mPageTableDirty[baseIdx + t] == false)
                        continue;
                    UploadPageTableMip(cmd, mip, t);
                    mPageTableDirty[baseIdx + t] = false;
                }
            }
        }

        unsafe void UploadPageTableMip(NxRHI.ICommandList cmd, int mip, uint texId)
        {
            var gridW = (int)Math.Max(1u, MaxPageGrid >> mip);
            // 只把该纹理自己的网格上传; 网格外的像素本来就读不到 (采样端按 grid 钳制)
            var stride = gridW * gridW;
            if (mPageTableScratch == null)
                mPageTableScratch = new uint[MaxPageGrid * MaxPageGrid];
            var cells = mPageTableScratch;
            Array.Copy(mCpuPageTable[mip], (int)(texId * (uint)stride), cells, 0, stride);

            var fp = new NxRHI.FSubResourceFootPrint();
            fp.SetDefault();
            fp.Format = EPixelFormat.PXF_R32_UINT;
            fp.X = 0;
            fp.Y = 0;
            fp.Z = 0;
            fp.Width = (uint)gridW;
            fp.Height = (uint)gridW;
            fp.Depth = 1;
            fp.RowPitch = (uint)(gridW * sizeof(uint));
            fp.TotalSize = (uint)(gridW * gridW * sizeof(uint));

            fixed (uint* p = cells)
            {
                // 子资源序号必须走引擎的 ITexture::GetSubResource(mip, array, plane)
                // = mip + array * MipLevels。曾误写成 mip * ArraySize + slice, 结果
                // 除 texId 0 的 mip0 外所有 slice 的 mip0 都没被写过, GPU 侧读到 0
                // (而不是 0xFFFFFFFF) → shader 认为页已驻留 → phys=0 → 全图都去采样
                // 池里 layer0/cell0 那一格, 且 SVT_RequestPage 直接短路, feedback 恒为 0 请求。
                var subRes = PageTable.mCoreObject.GetSubResource((uint)mip, texId, 0);
                PageTable.UpdateGpuData(cmd, subRes, p, &fp);
            }
        }

        // ------------------------------------------------------------------
        // 请求
        // ------------------------------------------------------------------
        /// <summary>
        /// 登记一次页请求 (CPU 侧调用; PS 侧请求走 feedback 通路后回灌到同一入口)。
        /// </summary>
        public void RequestPage(TtSvtTexture tex, int mip, uint tx, uint ty)
        {
            var pool = tex?.Pool;
            if (pool == null || mip < 0 || mip >= tex.MipCount)
                return;
            if (mip >= PageMipCount)
                mip = (int)PageMipCount - 1;
            if (tx >= (uint)tex.GridW(mip) || ty >= (uint)tex.GridH(mip))
                return;
            // 已驻留的页不必再上传。feedback 每帧都会把同一批缺页重新报一遍 (直到被补上),
            // 没有这个短路就会和无驻留检查的 CPU 请求叠在一起白跑上传预算。
            if (mCpuPageTable != null && PageRef(mip, tex.TexId, (int)tx, (int)ty, out _) != TtSvtPool.PageNotResident)
                return;
            var key = TtSvtPool.PackKey(tex.TexId, mip, tx, ty);
            if (mRequests.Add(key))
            {
                mRequestOrder.Add(key);
                pool.StatRequests++;
            }
        }

        // ------------------------------------------------------------------
        // 每帧
        // ------------------------------------------------------------------
        /// <summary>每帧推一次驻留闭环; 同一帧内多处调用只会真的执行一次。</summary>
        public void Tick()
        {
            var frame = (long)TtEngine.Instance.CurrentTickFrame;
            if (frame == mLastTickFrame)
                return;
            mLastTickFrame = frame;
            FrameNumber++;
            // 先把刚加载的 srv 资产登记进池 (会建池/建 GPU 资源), 再推进驻留;
            // 放在 mPools.Count 判断之前 —— 纯材质场景里这一帧可能刚建出第一个池。
            ProcessPendingSrv();
            if (mPools.Count == 0)
                return;
            EnsureGpuResources();
            if (IsReady == false)
                return;

            // feedback 必须在本帧处理请求之前: 它把上一帧 GPU 缺页灌进请求表, 同帧就能上传
            Feedback?.TickOnRenderThread(this);

            foreach (var kv in mPools)
                kv.Value.BeginTick();

            if (mRequestOrder.Count == 0)
            {
                if (AnyPageTableDirty())
                {
                    using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtPageTable"))
                    {
                        FlushPageTable(tsCmd.CmdList);
                    }
                }
                foreach (var kv in mPools)
                    kv.Value.EndTick();
                return;
            }

            // 粗 mip 优先: 先补全祖先页, 采样回落的画面才不会出现大片缺页
            mRequestOrder.Sort(TtSvtPool.CoarseMipFirst);

            using (var tsCmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Transfer, "SvtUpload"))
            {
                var cmd = tsCmd.CmdList;
                // 预算按池算: 一个池用满不影响另一个池 (高度池与颜色池同时流送)
                int write = 0;
                for (int i = 0; i < mRequestOrder.Count; i++)
                {
                    var key = mRequestOrder[i];
                    TtSvtPool.UnpackKey(key, out var texId, out var mip, out var tx, out var ty);
                    var tex = texId < (uint)mTextures.Count ? mTextures[(int)texId] : null;
                    var pool = tex?.Pool;
                    if (pool == null || pool.IsReady == false)
                        continue;    // 无效请求 (成员已释放/池未建) 直接丢弃
                    if (pool.HasUploadBudget == false)
                    {
                        // 超预算的请求留到下一帧, 不能直接丢 (CPU 侧可能只请求一次)
                        mRequestOrder[write++] = key;
                        continue;
                    }
                    pool.EnsurePage(cmd, tex, mip, (int)tx, (int)ty, true);
                }
                if (write < mRequestOrder.Count)
                    mRequestOrder.RemoveRange(write, mRequestOrder.Count - write);
                mRequests.Clear();
                foreach (var k in mRequestOrder)
                    mRequests.Add(k);

                FlushPageTable(cmd);
            }

            foreach (var kv in mPools)
                kv.Value.EndTick();
        }

        bool AnyPageTableDirty()
        {
            if (mPageTableDirty == null)
                return false;
            for (int i = 0; i < mPageTableDirty.Length; i++)
            {
                if (mPageTableDirty[i])
                    return true;
            }
            return false;
        }

        // ------------------------------------------------------------------
        // 统计 (编辑器面板/日志用)
        // ------------------------------------------------------------------
        public string GetPoolStatLine()
        {
            uint capacity = 0;
            int free = 0;
            long uploads = 0, lastTick = 0, evictions = 0;
            foreach (var kv in mPools)
            {
                capacity += kv.Value.Capacity;
                free += kv.Value.FreeTileCount;
                uploads += kv.Value.StatUploads;
                lastTick += kv.Value.StatLastTickUploads;
                evictions += kv.Value.StatEvictions;
            }
            return $"resident={capacity - (uint)free}/{capacity} poolUploads={uploads} lastTick={lastTick} " +
                   $"evictions={evictions} texIds={LiveTextureCount}/{TexIdCapacity}";
        }

        public void Dispose()
        {
            // 属性不能传 ref, 拆成局部变量再写回
            var feedback = Feedback;
            CoreSDK.DisposeObject(ref feedback);
            Feedback = feedback;
            foreach (var kv in mPools)
                kv.Value.Dispose();
            mPools.Clear();
            // 属性不能传 ref, 拆成局部变量再写回
            var pageTableSrv = PageTableSrv;
            CoreSDK.DisposeObject(ref pageTableSrv);
            PageTableSrv = pageTableSrv;
            var pageTable = PageTable;
            CoreSDK.DisposeObject(ref pageTable);
            PageTable = pageTable;
            foreach (var i in mTextures)
            {
                // 已释放的 texId 槽位按设计保留为 null (见 ReleaseTexture)
                if (i != null)
                    i.Dispose();
            }
            mTextures.Clear();
            Array.Clear(mFamilyPools, 0, mFamilyPools.Length);
            Descs.Dispose();
            mCpuPageTable = null;
            mPageTableDirty = null;
            mRequests.Clear();
            mRequestOrder.Clear();
        }
    }
}

namespace EngineNS
{
    public partial class TtEngine
    {
        Bricks.VirtualTexture.TtSvtManager mSvtManager;

        /// <summary>
        /// 统一 SVT 调度器。引擎生命周期内唯一实例, 首次访问时创建,
        /// FinalCleanup 阶段随引擎一起释放 (池里的纹理/页表必须在 GfxDevice 销毁前归还)。
        /// 不使用静态单件: 引擎内的全局状态一律挂在 TtEngine 上, 由它统一控制构造/析构时序。
        /// </summary>
        public Bricks.VirtualTexture.TtSvtManager SvtManager
        {
            get
            {
                if (mSvtManager == null)
                {
                    mSvtManager = new Bricks.VirtualTexture.TtSvtManager();
                    RegFinalCleanupAction(() =>
                    {
                        mSvtManager?.Dispose();
                        mSvtManager = null;
                    });
                }
                return mSvtManager;
            }
        }
    }
}
