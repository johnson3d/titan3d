using System;
using System.Collections.Generic;

namespace EngineNS.Graphics.Pipeline.Shader
{
    /// <summary>
    /// 材质扩展数据表布局常量, C# 侧唯一真源 (CodingGuidelines §3.6)。
    /// HLSL 侧由 [TtShaderDefine] 注入成 <c>#define EMaterialExtraConstants_Xxx</c>,
    /// 再由 MaterialExtraData.cginc 的 MATERIAL_EXTRA_* 别名统一引用。
    /// </summary>
    [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "EMaterialExtraConstants")]
    public enum EMaterialExtraConstants : uint
    {
        /// <summary>
        /// 每个槽位在固定区里的 uint 容量。handle 路径最多读到这么多,
        /// 超出的部分读 0 (变长区路径不受此限)。
        /// </summary>
        SlotUints = 16,
        /// <summary>
        /// 槽位总数, 必须是 2 的幂 (handle 低位直接当 slot 下标)。
        /// handle = generation * SlotCount + slot, 所以 generation 与 slot 的划分
        /// 由这个常量决定, 改动它等于换 handle 编码, 所有烘出去的 handle 都会失效。
        /// </summary>
        SlotCount = 4096,
    }

    /// <summary>
    /// 材质层全局资源索引器。任意材质只要 include 了 MaterialExtraData.cginc,
    /// effect 里就会有对应的 binder; 没 include 的为 null, 绑定侧逐个判空跳过。
    /// </summary>
    public class TtMaterialExtraDataShaderBinder : NxRHI.TtShader.AuxShaderBinderIndexer<TtMaterialExtraDataShaderBinder>
    {
        /// <summary>路径 A 的变长 payload (cbPerMaterial 窗口指向它)</summary>
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder MaterialExtraDataTable;
        /// <summary>路径 B 的固定槽位 payload; 只在走 handle 的 shader 里才非 null</summary>
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder MaterialExtraDataSlotTable;
        /// <summary>槽位级索引 (count, generation); 只在走 handle 的 shader 里才非 null</summary>
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder MaterialExtraDataHeader;
    }

    /// <summary>
    /// per-material 扩展数据表, 提供两条读取路径:
    ///
    /// 路径 A (变长区): 所有材质的 ExtraData 首尾相接存在一张 raw uint buffer 里,
    ///   每个材质在 cbPerMaterial.MaterialExtraData 里持有自己的 (offset, length), 长度不设上限。
    ///   布局延迟一帧定稿: 本帧收集, 下一帧帧首重建, 保证帧内已绑定的 SRV 不被 dispose。
    ///
    /// 路径 B (固定槽位区): 每个材质占一个定长槽位, 由 <see cref="AcquireHandle"/> 分配 handle,
    ///   外部 (instance data 等) 只持 handle, offset 全在 GPU 的 header 里 ——
    ///   因此变长区怎么重排都不影响 handle 持有者, 不需要通知任何人刷新记录。
    ///
    ///   槽位有界 (SlotCount), 用尽时按"最后绑定帧"做 LRU 回收: 回收即 generation + 1,
    ///   旧 handle 在 shader 里 generation 校验失败后读 0, 绝不会读到后来占用该槽位的材质数据。
    ///   这就是"不回收会耗尽 / 回收会脏读"两难的正解: 回收 + 代际校验。
    /// </summary>
    public class TtMaterialExtraDataTable : IDisposable
    {
        /// <summary>路径 A 的布局槽位 (每帧重建)</summary>
        struct FSlot
        {
            public uint Offset;
            public uint Length;
            public uint DataVersion;
        }

        /// <summary>路径 B 的稳定槽位 (跨帧存活, 只被 LRU 接管)</summary>
        struct FStableSlot
        {
            /// <summary>
            /// 弱引用: 表不替材质续命。材质被回收后槽位数据仍留在 GPU 上
            /// (可能还有 instance data 持着旧 handle 在读), 直到 LRU 需要它。
            /// </summary>
            public WeakReference<TtMaterial> Material;
            /// <summary>该槽位被分配过几次; 编进 handle, 用来判定"旧 handle 是否已失效"</summary>
            public uint Generation;
            /// <summary>最后一次被 acquire/bind 的帧号, LRU 依据</summary>
            public long LastBindFrame;
            /// <summary>当前写进槽位的 uint 个数 (<= SlotUints)</summary>
            public int Length;
            /// <summary>上次写 payload 时材质的 MaterialExtraDataVersion</summary>
            public uint DataVersion;
        }

        sealed class FHandleBox
        {
            public uint Handle;
            public int Slot;
            public uint Generation;
        }

        /// <summary>没有 handle 来源时的哨兵, 与 cginc 的 MATERIAL_EXTRA_HANDLE_INVALID 同值。</summary>
        public const uint InvalidHandle = 0xFFFFFFFFu;
        /// <summary>每槽位 uint 容量, 与 shader 的 MATERIAL_EXTRA_SLOT_UINTS 同源。</summary>
        public const int SlotUints = (int)EMaterialExtraConstants.SlotUints;
        /// <summary>槽位总数 (handle 编码的进制), 与 shader 的 MATERIAL_EXTRA_SLOT_COUNT 同源。</summary>
        public const uint SlotCount = (uint)EMaterialExtraConstants.SlotCount;
        /// <summary>generation 上限: 超过它 handle 就会从 uint 溢出, 回绕到 1。</summary>
        static readonly uint MaxGeneration = 0xFFFFFFFFu / SlotCount;

        // ---- 路径 A: 变长区 ----
        Pipeline.TtCpu2GpuBuffer<uint> mData = new Pipeline.TtCpu2GpuBuffer<uint>();
        readonly Dictionary<TtMaterial, FSlot> mSlots = new Dictionary<TtMaterial, FSlot>();
        readonly HashSet<TtMaterial> mActive = new HashSet<TtMaterial>();
        readonly HashSet<TtMaterial> mCollecting = new HashSet<TtMaterial>();
        readonly List<uint> mScratch = new List<uint>(256);

        // ---- 路径 B: 固定槽位区 ----
        readonly int mMaxSlots;
        readonly FStableSlot[] mStableSlots;
        readonly Vector4ui[] mHeaderCpu;
        readonly uint[] mSlotCpu;
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<TtMaterial, FHandleBox> mHandles =
            new System.Runtime.CompilerServices.ConditionalWeakTable<TtMaterial, FHandleBox>();
        Pipeline.TtCpu2GpuBuffer<uint> mSlotData = new Pipeline.TtCpu2GpuBuffer<uint>();
        Pipeline.TtCpu2GpuBuffer<Vector4ui> mHeader = new Pipeline.TtCpu2GpuBuffer<Vector4ui>();
        /// <summary>已分配过的最大槽位下标, 上送只传到它为止 (后面的 shader 读到 0 = 未分配)</summary>
        int mSlotHighWater;
        bool mStableDirty;

        long mLastSyncFrame = -1;

        /// <summary>变长区是否真的有材质扩展数据 (仅用于调试观察)。</summary>
        public bool HasData { get; private set; }
        /// <summary>已分配出去的稳定槽位数 (仅用于调试观察)。</summary>
        public int UsedSlotCount
        {
            get
            {
                int n = 0;
                for (int i = 1; i <= mSlotHighWater; i++)
                    if (mStableSlots[i].Generation != 0)
                        n++;
                return n;
            }
        }

        /// <param name="maxSlots">
        /// 实际可分配的槽位数, 默认 SlotCount。只能调小不能调大 (handle 编码用 SlotCount 做进制),
        /// 供无 GUI 的命令行单元自检用小表快速触发 LRU 回收。
        /// </param>
        public TtMaterialExtraDataTable(int maxSlots = (int)EMaterialExtraConstants.SlotCount)
        {
            mMaxSlots = Math.Clamp(maxSlots, 2, (int)SlotCount);
            mStableSlots = new FStableSlot[mMaxSlots];
            mHeaderCpu = new Vector4ui[mMaxSlots];
            mSlotCpu = new uint[mMaxSlots * SlotUints];

            mData.Initialize(NxRHI.EBufferType.BFT_SRV);
            // 永远保证至少 1 个元素: 否则 Srv 为 null, 绑定端只能额外判空
            mData.PushData(0u);
            mData.Flush2GPU((NxRHI.TtCommandList)null);

            mSlotData.Initialize(NxRHI.EBufferType.BFT_SRV);
            mHeader.Initialize(NxRHI.EBufferType.BFT_SRV);
            // 槽位 0 保留不用 (让 handle 恒非 0), 但 buffer 至少要 1 个元素
            mSlotData.PushData(0u);
            mSlotData.Flush2GPU((NxRHI.TtCommandList)null);
            mHeader.PushData(default(Vector4ui));
            mHeader.Flush2GPU((NxRHI.TtCommandList)null);
        }

        public void Dispose()
        {
            CoreSDK.DisposeObject(ref mData);
            CoreSDK.DisposeObject(ref mSlotData);
            CoreSDK.DisposeObject(ref mHeader);
            mSlots.Clear();
            mActive.Clear();
            mCollecting.Clear();
            mScratch.Clear();
            HasData = false;
            mStableDirty = false;
            mSlotHighWater = 0;
        }

        // ==================== 路径 B: 稳定 handle ====================

        /// <summary>
        /// 取材质的 handle (没有就分配)。上层把它烘进 instance data / GPU 结构,
        /// shader 侧用 GetMaterialExtraUintByMat(handle, index) 读。
        ///
        /// handle 语义: 槽位可能被 LRU 回收并改分配给别的材质, 那时 handle 失效 (shader 读 0),
        /// 材质下次被 acquire 时会拿到新 handle 并推进 <see cref="TtMaterial.MaterialExtraDataHandleVersion"/>,
        /// 需要严格一致的调用方 (例如重建 instance 数据) 应比对这个版本号。
        /// 反过来, 材质自己的 ExtraData 内容/长度变化**不会**改 handle —— 槽位定长, 原地更新。
        /// </summary>
        public uint AcquireHandle(TtMaterial mtl)
        {
            return AcquireHandle(mtl, CurrentFrame);
        }

        /// <param name="frame">
        /// 显式帧号, 只给无 GUI 的命令行自检用 (TitanCMD 不跑 Tick 循环, 引擎帧号不动,
        /// 拿它模拟"隔了一帧再分配"来触发 LRU)。游戏路径一律用无参重载。
        /// </param>
        public uint AcquireHandle(TtMaterial mtl, long frame)
        {
            if (mtl == null)
                return InvalidHandle;

            if (mHandles.TryGetValue(mtl, out var box))
            {
                if (mStableSlots[box.Slot].Generation == box.Generation)
                {
                    ref var alive = ref mStableSlots[box.Slot];
                    alive.LastBindFrame = frame;
                    RefreshSlotPayload(box.Slot, mtl, ref alive);
                    return box.Handle;
                }
                // 槽位在上次回收时被别的材质接管了, 这条映射作废, 下面重新分配
                mHandles.Remove(mtl);
            }

            int victim = FindVictimSlot(frame);
            if (victim < 0)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"MaterialExtraDataTable: 一帧内需要稳定槽位的材质数超过 {mMaxSlots - 1}, " +
                    $"handle 无法分配 ({mtl.AssetName}); 该材质本帧回落 cbPerMaterial 窗口");
                mtl.SetMaterialExtraDataHandle(InvalidHandle);
                return InvalidHandle;
            }

            ref var slot = ref mStableSlots[victim];
            if (slot.Material != null && slot.Material.TryGetTarget(out var previous) && previous != mtl)
            {
                // 被淘汰的材质还活着: 撤掉映射并通知它"handle 失效了"。
                // 这就是让上层 (instance 数据填充等) 有机会通过 MaterialExtraDataHandleVersion 发现该重建的地方。
                mHandles.Remove(previous);
                previous.SetMaterialExtraDataHandle(InvalidHandle);
            }

            uint generation = NextGeneration(slot.Generation);
            slot = new FStableSlot
            {
                Material = new WeakReference<TtMaterial>(mtl),
                Generation = generation,
                LastBindFrame = frame,
                Length = 0,
                DataVersion = 0,
            };
            if (victim > mSlotHighWater)
                mSlotHighWater = victim;

            uint handle = generation * SlotCount + (uint)victim;
            box = new FHandleBox { Handle = handle, Slot = victim, Generation = generation };
            mHandles.Remove(mtl); // CWT.Add 重复键会抛异常 (理论上走不到, 防御)
            mHandles.Add(mtl, box);
            mtl.SetMaterialExtraDataHandle(handle);

            RefreshSlotPayload(victim, mtl, ref slot);
            return handle;
        }

        /// <summary>查已有 handle, 不分配。给"只想继承上游材质 handle"的调用方用。</summary>
        public bool TryGetHandle(TtMaterial mtl, out uint handle)
        {
            if (mtl != null && mHandles.TryGetValue(mtl, out var box) &&
                mStableSlots[box.Slot].Generation == box.Generation)
            {
                handle = box.Handle;
                return true;
            }
            handle = InvalidHandle;
            return false;
        }

        /// <summary>
        /// 挑一个可回收的槽位: 死材质槽 > 未分配槽 > 最久没被绑定的槽。
        /// 本帧刚用过的槽位一律不碰 (否则同一帧内会互相踢, handle 反复失效)。
        /// </summary>
        int FindVictimSlot(long frame)
        {
            int dead = -1;
            int vacant = -1;
            int lru = -1;
            long lruFrame = long.MaxValue;
            for (int i = 1; i < mMaxSlots; i++)
            {
                ref var s = ref mStableSlots[i];
                if (s.Generation == 0)
                {
                    vacant = i;
                    break; // 未分配槽位总是最优
                }
                if (s.Material == null || s.Material.TryGetTarget(out _) == false)
                {
                    dead = i;
                    continue;
                }
                if (s.LastBindFrame >= frame)
                    continue; // 本帧在用
                if (s.LastBindFrame < lruFrame)
                {
                    lruFrame = s.LastBindFrame;
                    lru = i;
                }
            }
            if (vacant >= 0)
                return vacant;
            if (dead >= 0)
                return dead;
            return lru;
        }

        /// <summary>
        /// 材质数据版本变了就把内容刷进它自己的槽位 (定长, 原地覆盖, handle 不变)。
        /// </summary>
        void RefreshSlotPayload(int slotIndex, TtMaterial mtl, ref FStableSlot slot)
        {
            if (slot.DataVersion == mtl.MaterialExtraDataVersion)
                return;

            var data = mtl.MaterialExtraData;
            int n = data == null ? 0 : data.Count;
            int copy = Math.Min(n, SlotUints);
            if (n > SlotUints && slot.Length != SlotUints)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"MaterialExtraDataTable: {mtl.AssetName} 的扩展数据有 {n} 项, " +
                    $"handle 路径每槽位只装 {SlotUints} 项, 超出的部分 shader 读到 0 " +
                    $"(变长区路径不受限)");
            }

            int baseIndex = slotIndex * SlotUints;
            for (int i = 0; i < SlotUints; i++)
                mSlotCpu[baseIndex + i] = i < copy ? data[i] : 0u;

            slot.Length = copy;
            slot.DataVersion = mtl.MaterialExtraDataVersion;
            mHeaderCpu[slotIndex] = new Vector4ui((uint)copy, slot.Generation, 0, 0);
            mStableDirty = true;
        }

        /// <summary>帧首巡检一次: 已分配槽位上材质的数据版本变了就刷新 payload。</summary>
        void RefreshStableSlotsOnNewFrame()
        {
            for (int i = 1; i <= mSlotHighWater; i++)
            {
                ref var slot = ref mStableSlots[i];
                if (slot.Generation == 0 || slot.Material == null)
                    continue;
                if (slot.Material.TryGetTarget(out var mtl) == false)
                    continue; // 材质已回收: 保留数据给可能还在读的 instance, 等 LRU 接管
                RefreshSlotPayload(i, mtl, ref slot);
            }
        }

        /// <summary>把有变化的槽位区与 header 传上 GPU (无变化时零开销)。</summary>
        void UploadStableSlots()
        {
            if (!mStableDirty)
                return;
            mStableDirty = false;

            int span = Math.Min(mSlotHighWater + 1, mMaxSlots);
            int slotSpan = Math.Max(1, span) * SlotUints;

            mSlotData.Clear();
            for (int i = 0; i < slotSpan; i++)
                mSlotData.PushData(mSlotCpu[i]);
            mSlotData.Flush2GPU((NxRHI.TtCommandList)null);

            mHeader.Clear();
            for (int i = 0; i < span; i++)
                mHeader.PushData(mHeaderCpu[i]);
            mHeader.Flush2GPU((NxRHI.TtCommandList)null);
        }

        /// <summary>当前引擎帧号; 表里的"帧"只用做 LRU 的新旧比较。</summary>
        static long CurrentFrame => (long)TtEngine.Instance.CurrentTickFrame;

        /// <summary>generation 回绕到 1: 与极老的 handle 撞车概率是 1/MaxGeneration, 可忽略。</summary>
        static uint NextGeneration(uint previous)
        {
            var next = previous + 1;
            if (next == 0 || next > MaxGeneration)
                next = 1;
            return next;
        }

        // ==================== 每帧绑定 ====================

        /// <summary>每帧每个材质 drawcall 调一次: 帧首推进布局, 写 cbPerMaterial, 绑 SRV。</summary>
        public void Bind(TtMaterial mtl, NxRHI.TtGraphicDraw drawcall)
        {
            if (mtl == null || drawcall == null || drawcall.Effect == null)
                return;

            Sync();
            mCollecting.Add(mtl);
            // 稳定 handle 随材质首次绘制就分配好: 上层 (instance 填数据) 可能比 draw 更早拿到材质对象
            AcquireHandle(mtl);

            FSlot slot;
            if (!mSlots.TryGetValue(mtl, out slot))
            {
                slot.Offset = 0;
                slot.Length = 0;
            }
            WriteSlotToCB(mtl, in slot);

            var b = drawcall.Effect.GetTypedBindIndexer<TtMaterialExtraDataShaderBinder>();
            if (b.MaterialExtraDataTable != null && mData != null && mData.Srv != null)
                drawcall.BindSRV(b.MaterialExtraDataTable, mData.Srv);
            if (b.MaterialExtraDataSlotTable != null && mSlotData != null && mSlotData.Srv != null)
                drawcall.BindSRV(b.MaterialExtraDataSlotTable, mSlotData.Srv);
            // 按 handle 访问的 shader 多绑一张级索引表; 没声明该变量的 effect 这里为 null
            if (b.MaterialExtraDataHeader != null && mHeader != null && mHeader.Srv != null)
                drawcall.BindSRV(b.MaterialExtraDataHeader, mHeader.Srv);

            UploadStableSlots();
        }

        /// <summary>同帧去重; 用上一帧收集到的材质集合重建本帧布局。</summary>
        void Sync()
        {
            var frame = (long)TtEngine.Instance.CurrentTickFrame;
            if (frame == mLastSyncFrame)
                return;
            mLastSyncFrame = frame;

            RefreshStableSlotsOnNewFrame();

            bool needRebuild = (mCollecting.Count != mActive.Count);
            if (!needRebuild)
            {
                foreach (var mtl in mCollecting)
                {
                    FSlot slot;
                    if (!mSlots.TryGetValue(mtl, out slot) ||
                        slot.DataVersion != mtl.MaterialExtraDataVersion)
                    {
                        needRebuild = true;
                        break;
                    }
                }
            }

            if (needRebuild)
                RebuildWorkingSet();

            // mCollecting 里是上一帧的收集结果, 清空后开始收集本帧
            mCollecting.Clear();
        }

        void RebuildWorkingSet()
        {
            mSlots.Clear();
            mActive.Clear();
            mScratch.Clear();
            // 第 0 个元素是占位, 保证 buffer 至少 1 个元素
            mScratch.Add(0u);

            foreach (var mtl in mCollecting)
            {
                mActive.Add(mtl);
                var data = mtl.MaterialExtraData;
                int n = data == null ? 0 : data.Count;
                mSlots[mtl] = new FSlot
                {
                    Offset = (uint)mScratch.Count,
                    Length = (uint)n,
                    DataVersion = mtl.MaterialExtraDataVersion,
                };
                if (n > 0)
                    mScratch.AddRange(data);
            }

            mData.Clear();
            for (int i = 0; i < mScratch.Count; i++)
                mData.PushData(mScratch[i]);
            // cmd == null: 内部自建 TransientCmd 同步提交, 保证全帧可见
            mData.Flush2GPU((NxRHI.TtCommandList)null);

            HasData = mScratch.Count > 1;
        }

        static void WriteSlotToCB(TtMaterial mtl, in FSlot slot)
        {
            var cb = mtl.PerMaterialCBuffer;
            if (cb == null)
                return; // 还没建 CBV, 本帧 draw 读到 0, 下一帧补上
            var desc = cb.ShaderBinder.FindField("MaterialExtraData");
            if (desc.IsValidPointer == false)
                return;
            var v = new Vector4ui(slot.Offset, slot.Length, 0, 0);
            cb.SetValue(desc, in v);
        }
    }
}

namespace EngineNS
{
    public partial class TtEngine
    {
        Graphics.Pipeline.Shader.TtMaterialExtraDataTable mMaterialExtraDataTable;

        /// <summary>
        /// 材质扩展数据表。引擎生命周期内唯一实例, 首次访问时创建,
        /// FinalCleanup 阶段随引擎一起释放 (buffer 必须在 GfxDevice 销毁前归还)。
        /// 不使用静态单件: 引擎内的全局状态一律挂在 TtEngine 上。
        /// </summary>
        public Graphics.Pipeline.Shader.TtMaterialExtraDataTable MaterialExtraDataTable
        {
            get
            {
                if (mMaterialExtraDataTable == null)
                {
                    mMaterialExtraDataTable = new Graphics.Pipeline.Shader.TtMaterialExtraDataTable();
                    RegFinalCleanupAction(() =>
                    {
                        mMaterialExtraDataTable?.Dispose();
                        mMaterialExtraDataTable = null;
                    });
                }
                return mMaterialExtraDataTable;
            }
        }
    }
}
