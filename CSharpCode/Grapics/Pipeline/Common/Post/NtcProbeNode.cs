using System;
using EngineNS.NxRHI;
using EngineNS.GamePlay;
using EngineNS.Graphics.Mesh;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    // NTC(神经纹理压缩) 解码探针的 RenderGraph 节点.
    //
    // 数据通路: .ntc 文件 -> ByteAddressBuffer --(BC4 解块 + 多级双线性)--> groupshared
    //            --(三层 MLP)--> 输出纹理 + 校验缓冲
    // 节点自己会按同一份 .ntc 做一遍 CPU 参考解码(标量), 把 GPU 写回的中间结果读回来逐元素比对,
    // 所以这个节点同时是一份可判定的正确性测试.
    //
    // 只在 tutorials/ntc/ntc.rpolicy 里启用, 不参与默认管线.
    public class TtNtcProbeShading : Shader.TtComputeShadingEnv
    {
        public override Vector3ui DispatchArg
        {
            // 32 线程 = NVIDIA 上一个完整 wave. 一个组负责一行 32 个像素(两个 16 像素的 tile),
            // wave 作用域的 matmul 由整个 wave 协作完成, 一组一个 wave 才能保证 groupshared 不被重复写.
            get => new Vector3ui(32, 1, 1);
        }

        // 形状来自资产头, 由 Configure 写入; EnvShadingDefines 把它们注入成编译期宏.
        // 资产形状与宏不一致时解码结果是错的而且不报错, 所以形状一变必须重编 effect.
        public int ShapeKPadded { get; private set; } = 16;
        public int ShapeHidden { get; private set; } = 64;
        public int ShapeOutPad { get; private set; } = 16;
        public int ShapeOutCh { get; private set; } = 9;
        public int ShapeLevels { get; private set; } = 4;
        public int ShapeLatentCh { get; private set; } = 4;

        public TtNtcProbeShading()
        {
            CodeName = RName.GetRName("shaders/Ntc/NtcProbe.cginc", RName.ERNameType.Engine);
            MainName = "CS_NtcProbeMain";
            // 这里**不能**再 UpdatePermutation().AddWaitTask(): TtShadingEnv.Clone() 是用
            // Activator.CreateInstance 重建实例的, 每次 Clone 都会再跑一遍构造函数, 于是每克隆
            // 一次就多挂一个编译任务, 任务自我繁殖。首次编译由 CreateShadingEnv<T> 统一 await。
        }

        /// <summary>写入一组新形状, 返回 true 表示与上一次不同(调用方需要重编 effect)。</summary>
        public bool Configure(int kPadded, int hidden, int outCh, int levels, int latentCh)
        {
            int outPad = Math.Max(16, (outCh + 15) / 16 * 16);
            if (ShapeKPadded == kPadded && ShapeHidden == hidden && ShapeOutPad == outPad &&
                ShapeOutCh == outCh && ShapeLevels == levels && ShapeLatentCh == latentCh)
                return false;
            ShapeKPadded = kPadded;
            ShapeHidden = hidden;
            ShapeOutPad = outPad;
            ShapeOutCh = outCh;
            ShapeLevels = levels;
            ShapeLatentCh = latentCh;
            return true;
        }

        /// <summary>
        /// 基类 Clone 用 Activator.CreateInstance 重建实例, 只搬基类字段。形状全在子类上,
        /// 不显式搬过去的话 effect 会按**默认形状**编出来 —— 而且不报错, 只是解码结果全错。
        /// </summary>
        public override TtNtcProbeShading Clone()
        {
            var result = base.Clone() as TtNtcProbeShading;
            if (result == null)
                return null;
            result.ShapeKPadded = ShapeKPadded;
            result.ShapeHidden = ShapeHidden;
            result.ShapeOutPad = ShapeOutPad;
            result.ShapeOutCh = ShapeOutCh;
            result.ShapeLevels = ShapeLevels;
            result.ShapeLatentCh = ShapeLatentCh;
            return result;
        }

        protected override void EnvShadingDefines(in FPermutationId id, NxRHI.TtShaderDefinitions defines)
        {
            base.EnvShadingDefines(id, defines);
            defines.AddDefine("NTC_K_PAD", ShapeKPadded);
            defines.AddDefine("NTC_HIDDEN", ShapeHidden);
            defines.AddDefine("NTC_OUT_PAD", ShapeOutPad);
            defines.AddDefine("NTC_OUT_CH", ShapeOutCh);
            defines.AddDefine("NTC_LEVEL_COUNT", ShapeLevels);
            defines.AddDefine("NTC_LATENT_CH", ShapeLatentCh);
        }

        public override void OnDrawCall(NxRHI.TtComputeDraw drawcall, TtRenderPolicy policy)
        {
            var node = drawcall.TagObject as TtNtcProbeNode;
            if (node == null)
                return;

            var index = drawcall.FindBinder(EShaderBindType.SBT_SRV, "NtcFile");
            if (index.IsValidPointer && node.NtcBuffer != null && node.NtcBuffer.Srv != null)
                drawcall.BindSrv(index, node.NtcBuffer.Srv);

            index = drawcall.FindBinder(EShaderBindType.SBT_SRV, "RefTex");
            if (index.IsValidPointer && node.RefSrv != null)
            {
                drawcall.BindSrv(index, node.RefSrv);
            }

            // shader 靠 HasRef 决定是整张解码还是左右对比; 未绑定时读回 0 就等于"没给对照"
            var cbBinder = drawcall.FindBinder(EShaderBindType.SBT_CBV, "cbNtcProbe");
            if (cbBinder.IsValidPointer)
                drawcall.BindCBV(cbBinder, node.GetOrCreateCBuffer(cbBinder));

            index = drawcall.FindBinder(EShaderBindType.SBT_Sampler, "Samp_LinearClamp");
            if (index.IsValidPointer)
                drawcall.BindSampler(index, TtEngine.Instance.GfxDevice.SamplerStateManager.LinearClampState);

            index = drawcall.FindBinder(EShaderBindType.SBT_UAV, "Output");
            if (index.IsValidPointer)
                drawcall.BindUav(index, node.GetAttachBuffer(node.NtcPinOut).Uav);

            index = drawcall.FindBinder(EShaderBindType.SBT_UAV, "Verify");
            if (index.IsValidPointer && node.VerifyBuffer != null && node.VerifyBuffer.Uav != null)
                drawcall.BindUav(index, node.VerifyBuffer.Uav);
        }
    }

    [Bricks.CodeBuilder.ContextMenu("NtcProbe", "Post\\NtcProbe", Bricks.RenderPolicyEditor.TtPolicyGraph.RGDEditorKeyword)]
    [Rtti.Meta("")]
    public class TtNtcProbeNode : TAuxRenderGraphNode<TtNtcProbeNode>
    {
        public TtNtcProbeNode()
        {
            // 节点图第一行显示 Name, 第二行显示 Label; 不在构造里给默认值就会拖出个 NoName
            Name = "NtcProbeNode";
        }

        // 形状只有在资产加载后才知道, 这里只放与资产无关的调度常量
        public const int NtcTile = 16;          // 一个 wave tile 的像素数
        public const int NtcGroupPixels = 32;   // 一个 group 负责的像素数(= 两个 tile)
        private const int BlobHeaderBytes = 8;  // FetchGpuData 先写 RowPitch/DepthPitch
        private const int MaxVerifyAttempts = 3;

        public TtRenderGraphPin NtcPinOut = TtRenderGraphPin.CreateOutput("Ntc", true, EPixelFormat.PXF_R8G8B8A8_UNORM,
            NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);

        /// <summary>
        /// 可选的对照纹理: 给了就左半 NTC / 右半原图, 不给则整张输出都是 NTC 解码结果.
        /// 多通道输出时, 这里应该指向与 ChannelBase 对应的那一张源纹理。
        /// </summary>
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = ".srv")]
        [System.ComponentModel.Category("NTC")]
        public RName RefName { get; set; }

        /// <summary>显示 NTC 输出的哪 3 个通道: 0=RGB, 3=N, 6=MASK01... 其余通道只进校验缓冲。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        public uint ChannelBase { get; set; }

        public NxRHI.TtSrView RefSrv;               // 由 RefName 加载, 可能为 null
        private NxRHI.TtCbView mCbView;
        private string mLoadedRefName = null;
        private bool mRefLoading = false;
        private bool mRefFailedLogged = false;
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = TtNtcAsset.AssetExt)]
        [System.ComponentModel.Category("NTC")]
        public RName NtcName { get; set; }

        public NxRHI.TtComputeDraw NtcDrawcall;
        public TtNtcProbeShading NtcShading;
        public TtCpu2GpuBuffer<uint> NtcBuffer;     // 整个 .ntc blob (BuildBlob 拼出来的) 原样上传
        public TtGpuBuffer<uint> VerifyBuffer;      // GPU 写回的中间结果

        private string mLoadedName = null;
        private NtcFileData mFile = null;           // CPU 侧解析出来的同一份数据
        private float[] mExpectedLatent;            // [32][K_PAD], 与 Verify 的 latent 段同序
        private float[] mExpectedOut;               // [32][OUT_PAD]
        private bool mNotReadyLogged = false;
        private bool mSizeZeroLogged = false;
        private bool mFirstDispatchLogged = false;
        private bool mLoadFailedLogged = false;
        private bool mShapeMismatchLogged = false;
        private int mVerifyFrameDelay = -1;
        private bool mVerifyRequested = false;
        private bool mVerified = false;
        private int mVerifyAttempts = 0;

        private sealed class LevelInfo
        {
            public int Scale, Ch, Bytes, Offset;
            public int LatW, LatH, BlockW, PlaneBytes;
        }

        private sealed class NtcFileData
        {
            public int TexW, TexH, OutCh, InCh, KPadded, Hidden, LevelCount, LevelTableOff, OutPad;
            public byte[] Desc;         // 128 字节头 + 级表
            public byte[] Latent;       // BC4 字节流(各级顺序拼接, 级内通道优先)
            public byte[] Weights;      // fp16 权重流
            public LevelInfo[] Levels;

            /// <summary>从资产拿数据; Desc/Latent/Weights 直接引用资产数组, 级表单独解析一份。</summary>
            public static NtcFileData FromAsset(TtNtcAsset asset)
            {
                if (asset == null || asset.Desc == null || asset.Latent == null || asset.Weights == null)
                    throw new InvalidOperationException("NTC 资产数据不完整");

                var f = new NtcFileData
                {
                    TexW = (int)asset.TexW, TexH = (int)asset.TexH,
                    OutCh = (int)asset.OutCh, InCh = (int)asset.InCh,
                    KPadded = (int)asset.KPadded, Hidden = (int)asset.Hidden,
                    LevelCount = (int)asset.LevelCount, LevelTableOff = (int)asset.LevelTableOff,
                    Desc = asset.Desc, Latent = asset.Latent, Weights = asset.Weights,
                };
                f.OutPad = Math.Max(16, (f.OutCh + 15) / 16 * 16);
                f.Levels = new LevelInfo[f.LevelCount];
                for (int i = 0; i < f.LevelCount; i++)
                {
                    int ofs = f.LevelTableOff + i * TtNtcAsset.LevelEntryBytes;
                    var lv = new LevelInfo
                    {
                        Scale = (int)BitConverter.ToUInt32(f.Desc, ofs + 0),
                        Ch = (int)BitConverter.ToUInt32(f.Desc, ofs + 4),
                        Bytes = (int)BitConverter.ToUInt32(f.Desc, ofs + 8),
                        Offset = (int)BitConverter.ToUInt32(f.Desc, ofs + 12),
                    };
                    lv.LatW = Math.Max(1, f.TexW / Math.Max(1, lv.Scale));
                    lv.LatH = Math.Max(1, f.TexH / Math.Max(1, lv.Scale));
                    lv.BlockW = (lv.LatW + 3) / 4;
                    int blockH = (lv.LatH + 3) / 4;
                    lv.PlaneBytes = lv.BlockW * blockH * 8;
                    f.Levels[i] = lv;
                }
                return f;
            }
        }

        public override void Dispose()
        {
            CoreSDK.DisposeObject(ref NtcDrawcall);
            CoreSDK.DisposeObject(ref NtcBuffer);
            CoreSDK.DisposeObject(ref VerifyBuffer);
            CoreSDK.DisposeObject(ref mCbView);
            RefSrv = null;          // 纹理归 TextureManager 持有, 这里只放引用
            NtcShading = null;
            base.Dispose();
        }
        public override void InitNodePins()
        {
            AddOutput(NtcPinOut);
            base.InitNodePins();
        }
        public override async Thread.Async.TtTask Initialize(TtRenderPolicy policy, string debugName)
        {
            await base.Initialize(policy, debugName);

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            CoreSDK.DisposeObject(ref NtcDrawcall);
            NtcDrawcall = rc.CreateComputeDraw();

            NtcShading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtNtcProbeShading>();

            CoreSDK.DisposeObject(ref NtcBuffer);
            NtcBuffer = new TtCpu2GpuBuffer<uint>();
            NtcBuffer.Initialize(NxRHI.EBufferType.BFT_SRV);

            mLoadedName = null;     // 下一次 Tick 重新加载 .ntc 并重置校验状态
        }
        /// <summary>
        /// 仅用于日志: 本配置实际会不会走 SM6.10 的 wave matmul 后端。真正的守卫在
        /// NtcCommon.cginc 的 NTC_WAVE_BACKEND(TT_LINALG && 形状 16x16x16 && SM>=6.10 && HV2021 && 16bit),
        /// 这里只是把同一组条件复述一遍方便对照日志, 不参与任何编译决定。
        /// </summary>
        private static bool WillUseWaveBackend(NtcFileData file)
        {
            int outPad = Math.Max(16, (file.OutCh + 15) / 16 * 16);
            if (file.Hidden != 16 || file.KPadded != 16 || outPad != 16)
                return false;
            return TtEngine.Instance.GfxDevice.Config.EnableLinearAlgebra;
        }
        public override void BeforeTick(TtRenderPolicy policy)
        {
            base.BeforeTick(policy);

            // 输出尺寸必须取 .ntc 头里记录的 texW/texH, 不能跟随上游:
            // shader 的 uv 就是用 meta.TexW/TexH 归一化的, 尺寸比它大则越界像素全夹到边缘
            // (右边一整片同色), 比它小则只显示左上角一块.
            EnsureFileLoaded();
            EnsureRefTexture();
            if (mFile != null)
            {
                NtcPinOut.Attachement.Width = (uint)mFile.TexW;
                NtcPinOut.Attachement.Height = (uint)mFile.TexH;
            }
        }
        public override void Tick(TtWorld world, TtRenderPolicy policy, NxRHI.TtCommandList frameCmdList, bool bClear)
        {
            if (NtcDrawcall == null || NtcShading == null || NtcBuffer == null || VerifyBuffer == null)
                return;

            // effect 未就绪(后台编译中)时不能 dispatch: drawcall 拿不到 PSO 会空引用.
            if (!NtcShading.IsReady)
            {
                if (!mNotReadyLogged)
                {
                    mNotReadyLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                        "TtNtcProbeNode: effect 未就绪, 跳过 dispatch. " +
                        "首次打开会后台编译 NtcProbe.cginc, 稍候即可; 若一直不就绪, " +
                        "查日志里有无 [DX12] CreateComputePipelineState failed (E_INVALIDARG 多半是 shader 目标 SM 高于 device 能力)");
                }
                return;
            }

            if (NtcPinOut.Attachement.Width == 0 || NtcPinOut.Attachement.Height == 0)
            {
                if (!mSizeZeroLogged)
                {
                    mSizeZeroLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                        $"TtNtcProbeNode: 输出尺寸 0x0, 跳过 dispatch. pin={NtcPinOut.Attachement.Width}x{NtcPinOut.Attachement.Height}");
                }
                return;
            }

            var outAttach = GetAttachBuffer(NtcPinOut);
            if (outAttach == null || outAttach.BufferDesc.Width == 0 || outAttach.BufferDesc.Height == 0)
                return;

            if (!EnsureFileLoaded())
                return;

            var cmd = NxRHI.TtCommandList.GetCmdList();
            using (new NxRHI.TtCmdListScope(cmd, "NtcDecode"))
            {
                // Flush2GPU 不是 Bind 系列, 可以放在 Tick; 首次调用同时把 Srv 建出来
                NtcBuffer.Flush2GPU(cmd);

                NtcShading.SetDrawcallDispatch(this, policy, NtcDrawcall,
                    outAttach.BufferDesc.Width, outAttach.BufferDesc.Height, 1, true);
                cmd.PushGpuDraw(NtcDrawcall);

                if (!mFirstDispatchLogged)
                {
                    mFirstDispatchLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                        $"TtNtcProbeNode: first dispatch submitted, main={NtcShading.MainName} " +
                        $"size={outAttach.BufferDesc.Width}x{outAttach.BufferDesc.Height} " +
                        $"tex={mFile.TexW}x{mFile.TexH} levels={mFile.LevelCount} " +
                        $"kPad={mFile.KPadded} hidden={mFile.Hidden} outCh={mFile.OutCh} " +
                        $"bpp={BppOf(mFile):F3}/ch");
                }
                cmd.FlushDraws();
            }
            policy.CommitCommandList(cmd, "NtcDecode");

            ScheduleVerify();
        }

        private static double BppOf(NtcFileData f)
        {
            if (f.TexW == 0 || f.TexH == 0 || f.OutCh == 0)
                return 0;
            long bits = (long)f.Latent.Length * 8 + (long)f.Weights.Length * 8;
            return bits / (double)(f.TexW * f.TexH * f.OutCh);
        }

        /// <summary>
        /// 按 RefName 准备对照 srv. 命中缓存就直接用, 没命中就异步加载一次;
        /// 渲染线程不能等加载, 加载完成之前按"没有对照"渲染整张 NTC.
        /// </summary>
        private void EnsureRefTexture()
        {
            if (RefName == null)
            {
                RefSrv = null;
                mLoadedRefName = null;
                mRefFailedLogged = false;
                return;
            }
            // mLoadedRefName 表示"这个名字处理过了": 成功时 RefSrv 非空, 失败时 RefSrv 保持 null.
            // 失败也记名, 否则每帧都会重开一次加载任务.
            if (mLoadedRefName == RefName.Name)
                return;

            var cached = TtEngine.Instance.GfxDevice.TextureManager.TryGetTexture(RefName);
            if (cached != null)
            {
                RefSrv = cached;
                mLoadedRefName = RefName.Name;
                mRefFailedLogged = false;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"TtNtcProbeNode: ref srv ready: {RefName}, {cached.Width}x{cached.Height}");
                return;
            }
            if (!mRefLoading)
            {
                mRefLoading = true;
                TtEngine.Instance.TaskCollector.AddWaitTask(LoadRefTextureAsync(RefName));
            }
        }
        private async Thread.Async.TtTask LoadRefTextureAsync(RName rn)
        {
            try
            {
                var srv = await TtEngine.Instance.GfxDevice.TextureManager.GetOrNewTexture(rn);
                if (srv == null)
                {
                    LogRefFailed(rn, "GetOrNewTexture returned null");
                    return;
                }
                RefSrv = srv;
                mLoadedRefName = rn.Name;
                mRefFailedLogged = false;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"TtNtcProbeNode: ref srv loaded: {rn}, {srv.Width}x{srv.Height}");
            }
            catch (Exception e)
            {
                LogRefFailed(rn, e.Message);
            }
            finally
            {
                mRefLoading = false;
            }
        }
        private void LogRefFailed(RName rn, string reason)
        {
            mLoadedRefName = rn.Name;    // 同一个名字不再重试, 换 RefName 才会再加载
            if (mRefFailedLogged)
                return;
            mRefFailedLogged = true;
            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                $"TtNtcProbeNode: 加载对照 srv 失败: {rn}, {reason}");
        }
        public NxRHI.TtCbView GetOrCreateCBuffer(NxRHI.FShaderBinder binder)
        {
            if (mCbView == null)
                mCbView = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(binder);
            mCbView.SetValue("HasRef", RefSrv != null ? 1u : 0u);
            mCbView.SetValue("ChannelBase", ChannelBase);
            mCbView.MarkDirty();
            mCbView.FlushDirty();
            return mCbView;
        }
        private bool EnsureFileLoaded()
        {
            if (NtcName == null)
            {
                if (!mLoadFailedLogged)
                {
                    mLoadFailedLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                        "TtNtcProbeNode: 未指定 NtcName (NTC 资产), 跳过 dispatch");
                }
                return false;
            }
            // 只比 RName: 同名资产重新训练后需要重启编辑器才会重新加载
            if (mLoadedName == NtcName.Name && mFile != null)
                return true;

            byte[] raw = null;
            NtcFileData file = null;
            try
            {
                var asset = TtNtcAsset.LoadAsset(NtcName);
                if (asset != null)
                {
                    raw = asset.BuildBlob();
                    if (raw != null)
                        file = NtcFileData.FromAsset(asset);
                }
            }
            catch (Exception e)
            {
                if (!mLoadFailedLogged)
                {
                    mLoadFailedLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                        $"TtNtcProbeNode: 加载 NTC 资产失败: {NtcName}, {e.Message}");
                }
                return false;
            }
            if (raw == null || file == null)
            {
                if (!mLoadFailedLogged)
                {
                    mLoadFailedLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                        $"TtNtcProbeNode: 无法从资产拼出 blob: {NtcName}, {TtNtcAsset.LastLoadError}");
                }
                return false;
            }

            // 形状与编译期宏不一致时解码结果必然错, 而且不会崩 —— 必须显式挡住并重编
            var shader = NtcShading;
            if (shader != null)
            {
                int latentCh = file.InCh / Math.Max(1, file.LevelCount);
                if (shader.Configure(file.KPadded, file.Hidden, file.OutCh, file.LevelCount, latentCh))
                {
                    if (!mShapeMismatchLogged)
                    {
                        mShapeMismatchLogged = true;
                        Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                            $"TtNtcProbeNode: 形状变化, 重编 effect: kPad={file.KPadded} hidden={file.Hidden} " +
                            $"outCh={file.OutCh} levels={file.LevelCount} latentCh={latentCh} " +
                            $"backend={(WillUseWaveBackend(file) ? "wave(SM6.10 matmul)" : "scalar")}");
                    }
                    TtEngine.Instance.TaskCollector.AddWaitTask(shader.UpdatePermutation());
                    return false;       // 本次不 dispatch, 等 effect 编好
                }
            }

            mFile = file;

            // 校验缓冲按形状分配: latent 段 KPaded 个 half/像素, 输出段 OutPad 个 float/像素
            int verifyBytes = NtcGroupPixels * file.KPadded * sizeof(ushort) + NtcGroupPixels * file.OutPad * sizeof(float);
            int verifyUintCount = verifyBytes / 4;
            CoreSDK.DisposeObject(ref VerifyBuffer);
            VerifyBuffer = new TtGpuBuffer<uint>();
            unsafe
            {
                VerifyBuffer.SetSize((uint)verifyUintCount, null, NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);
            }
            SetChannelBaseSize(file.OutPad);

            // 整 blob 按 dword 上传, shader 直接按字节偏移读头, 不需要 cbuffer
            int dwordCount = (raw.Length + 3) / 4;
            NtcBuffer.Clear();
            NtcBuffer.SetSize(dwordCount);
            unsafe
            {
                var pad = new byte[dwordCount * 4];
                raw.CopyTo(pad, 0);
                fixed (byte* p = pad)
                {
                    NtcBuffer.UpdateData(0, p, pad.Length);
                }
            }

            mLoadedName = NtcName.Name;
            mLoadFailedLogged = false;
            BuildCpuReference();

            Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                $"TtNtcProbeNode: loaded {NtcName} blob={raw.Length} bytes, tex={mFile.TexW}x{mFile.TexH}, " +
                $"levels={mFile.LevelCount} kPad={mFile.KPadded} hidden={mFile.Hidden} outCh={mFile.OutCh}");
            return true;
        }

        private void SetChannelBaseSize(int outPad)
        {
            if (ChannelBase >= (uint)outPad)
                ChannelBase = 0;
        }

        // ---- CPU 参考解码: 与 NtcCommon.cginc 里的标量后端逐行对应 ----
        private void BuildCpuReference()
        {
            mExpectedLatent = new float[NtcGroupPixels * mFile.KPadded];
            mExpectedOut = new float[NtcGroupPixels * mFile.OutPad];

            var latent = new float[mFile.KPadded];
            var outv = new float[mFile.OutPad];
            for (int px = 0; px < NtcGroupPixels; px++)
            {
                // shader 把越界像素夹到边缘(TexW < 32 时才会发生), 这里同序
                int cx = Math.Min(px, mFile.TexW - 1);
                int cy = Math.Min(0, mFile.TexH - 1);
                CpuSampleLatent(cx, cy, latent);
                Array.Copy(latent, 0, mExpectedLatent, px * mFile.KPadded, mFile.KPadded);

                CpuMlpForward(latent, outv);
                Array.Copy(outv, 0, mExpectedOut, px * mFile.OutPad, mFile.OutPad);
            }

            mVerifyFrameDelay = -1;
            mVerifyRequested = false;
            mVerified = false;
            mVerifyAttempts = 0;
        }

        private float Bc4Level(int e0, int e1, int i)
        {
            if (e0 > e1)
            {
                if (i == 0) return e0 / 255f;
                if (i == 1) return e1 / 255f;
                return ((8 - i) * e0 + (i - 1) * e1) / 7 / 255f;
            }
            if (i == 0) return e0 / 255f;
            if (i == 1) return e1 / 255f;
            if (i == 6) return 0f;
            if (i == 7) return 1f;
            return ((6 - i) * e0 + (i - 1) * e1) / 5 / 255f;
        }

        private float DecodeBc4Texel(LevelInfo lv, int x, int y)
        {
            int planeOfs = lv.Offset;
            int blockIdx = (y / 4) * lv.BlockW + (x / 4);
            int ofs = planeOfs + blockIdx * 8;
            int e0 = mFile.Latent[ofs];
            int e1 = mFile.Latent[ofs + 1];
            int local = (y & 3) * 4 + (x & 3);
            ulong bits = 0;
            for (int b = 0; b < 6; b++)
                bits |= (ulong)mFile.Latent[ofs + 2 + b] << (8 * b);
            return Bc4Level(e0, e1, (int)((bits >> (3 * local)) & 7UL));
        }

        private void CpuSampleLatent(int px, int py, float[] latent)
        {
            var f = mFile;
            Array.Clear(latent, 0, latent.Length);
            int latentCh = f.InCh / Math.Max(1, f.LevelCount);

            double u = (px + 0.5) / f.TexW;
            double v = (py + 0.5) / f.TexH;

            for (int li = 0; li < f.Levels.Length; li++)
            {
                var lv = f.Levels[li];
                double fx = u * lv.LatW - 0.5;
                double fy = v * lv.LatH - 0.5;

                int ix0 = (int)Math.Floor(fx);
                int iy0 = (int)Math.Floor(fy);
                double tx = fx - ix0;
                double ty = fy - iy0;

                int ix1 = ix0 + 1;
                int iy1 = iy0 + 1;
                ix0 = Math.Clamp(ix0, 0, lv.LatW - 1);
                iy0 = Math.Clamp(iy0, 0, lv.LatH - 1);
                ix1 = Math.Clamp(ix1, 0, lv.LatW - 1);
                iy1 = Math.Clamp(iy1, 0, lv.LatH - 1);

                for (int c = 0; c < latentCh; c++)
                {
                    int outIdx = li * latentCh + c;
                    if (outIdx >= latent.Length || c >= lv.Ch)
                        continue;
                    var planeLv = lv;
                    planeLv.Offset = lv.Offset + c * lv.PlaneBytes;
                    double v00 = DecodeBc4Texel(planeLv, ix0, iy0);
                    double v10 = DecodeBc4Texel(planeLv, ix1, iy0);
                    double v01 = DecodeBc4Texel(planeLv, ix0, iy1);
                    double v11 = DecodeBc4Texel(planeLv, ix1, iy1);
                    double top = v00 + (v10 - v00) * tx;
                    double bottom = v01 + (v11 - v01) * tx;
                    latent[outIdx] = (float)(top + (bottom - top) * ty);
                }
            }
        }

        private float HalfAt(byte[] src, int byteOfs)
        {
            // 权重段都是 128 对齐, 但这里用逐字节拼避免 *((ushort*)...) 的对齐假设
            int bits = src[byteOfs] | (src[byteOfs + 1] << 8);
            return (float)BitConverter.UInt16BitsToHalf((ushort)bits);
        }

        private void CpuMlpForward(float[] latent, float[] outp)
        {
            var f = mFile;
            int kPad = f.KPadded, hidden = f.Hidden, outPad = f.OutPad;

            // 权重段偏移与 ntc_format.weight_layout 一致
            int w1 = 0;
            int w2 = TtNtcAsset.AlignUp(w1 + kPad * hidden * 2, TtNtcAsset.WeightAlign);
            int w3 = TtNtcAsset.AlignUp(w2 + hidden * hidden * 2, TtNtcAsset.WeightAlign);
            int b1 = TtNtcAsset.AlignUp(w3 + hidden * outPad * 2, TtNtcAsset.WeightAlign);
            int b2 = TtNtcAsset.AlignUp(b1 + hidden * 2, TtNtcAsset.WeightAlign);
            int b3 = TtNtcAsset.AlignUp(b2 + hidden * 2, TtNtcAsset.WeightAlign);

            Span<double> h1 = hidden <= 256 ? stackalloc double[hidden] : new double[hidden];
            Span<double> h2 = hidden <= 256 ? stackalloc double[hidden] : new double[hidden];

            for (int n = 0; n < hidden; n++)
            {
                double sum = HalfAt(f.Weights, b1 + n * 2);
                for (int k = 0; k < kPad; k++)
                    sum += latent[k] * HalfAt(f.Weights, w1 + (k * hidden + n) * 2);
                h1[n] = sum >= 0 ? sum : sum * 0.01;       // LeakyReLU
            }
            for (int n = 0; n < hidden; n++)
            {
                double sum = HalfAt(f.Weights, b2 + n * 2);
                for (int k = 0; k < hidden; k++)
                    sum += h1[k] * HalfAt(f.Weights, w2 + (k * hidden + n) * 2);
                h2[n] = sum >= 0 ? sum : sum * 0.01;
            }
            for (int c = 0; c < outPad; c++)
            {
                if (c >= f.OutCh)
                {
                    // shader 对超出 OutCh 的补零列直接写 0(见 NtcMlpForwardThread).
                    // 这里不能算 sigmoid(b3): b3 的补零列是 0, 会得到 0.5, 校验会全红.
                    outp[c] = 0f;
                    continue;
                }
                double sum = HalfAt(f.Weights, b3 + c * 2);
                for (int k = 0; k < hidden; k++)
                    sum += h2[k] * HalfAt(f.Weights, w3 + (k * outPad + c) * 2);
                outp[c] = (float)(1.0 / (1.0 + Math.Exp(-sum)));
            }
        }

        private void ScheduleVerify()
        {
            if (mVerified || mVerifyRequested || mExpectedOut == null)
                return;

            // 同帧读会抢在 dispatch 之前(dispatch 排队到帧末提交, 而回读的 copy 是立刻提交的), 隔帧发
            if (mVerifyFrameDelay < 0)
            {
                mVerifyFrameDelay = 1;
                return;
            }
            if (mVerifyFrameDelay > 0)
            {
                mVerifyFrameDelay--;
                return;
            }

            mVerifyRequested = true;
            mVerifyAttempts++;
            TtEngine.Instance.TaskCollector.AddWaitTask(VerifyResultAsync());
        }
        private async Thread.Async.TtTask VerifyResultAsync()
        {
            try
            {
                using (var blob = new Support.TtBlobObject())
                {
                    var ok = await VerifyBuffer.GpuBuffer.AsyncFetchGpuData(0, blob.mCoreObject);
                    if (ok == false)
                    {
                        VerifyFailed("AsyncFetchGpuData returned false");
                        return;
                    }
                    VerifyContent(blob);
                }
            }
            catch (Exception e)
            {
                VerifyFailed(e.ToString());
            }
        }
        private unsafe void VerifyContent(Support.TtBlobObject blob)
        {
            int kPad = mFile.KPadded, outPad = mFile.OutPad;
            int latentHalfCount = NtcGroupPixels * kPad;
            int latentBytes = latentHalfCount * sizeof(ushort);
            int outBytes = NtcGroupPixels * outPad * sizeof(float);
            int required = BlobHeaderBytes + latentBytes + outBytes;
            if (blob.Size < required)
            {
                VerifyFailed($"blob 太小: {blob.Size} < {required}");
                return;
            }

            // FetchGpuData 先写两个 UINT(RowPitch/DepthPitch), 真数据从 +8 开始
            var basePtr = (byte*)blob.DataPointer + BlobHeaderBytes;

            // 第一段: BC4 解码 + 金字塔双线性. 这一段错了说明解块/插值/坐标约定不对, 与 matmul 无关.
            double maxLatentErr = 0;
            int badLatent = 0;
            double firstLatentGot = 0, firstLatentExp = 0;
            int firstLatentIdx = -1;
            var latentHalves = (System.Half*)basePtr;
            for (int i = 0; i < latentHalfCount; i++)
            {
                double got = (double)latentHalves[i];
                double exp = mExpectedLatent[i];
                double err = Math.Abs(got - exp);
                if (err > maxLatentErr)
                    maxLatentErr = err;
                if (err > 2.0e-3)
                {
                    badLatent++;
                    if (firstLatentIdx < 0)
                    {
                        firstLatentIdx = i;
                        firstLatentGot = got;
                        firstLatentExp = exp;
                    }
                }
            }

            // 第二段: 最终输出. 这一段错了而 latent 对, 就是 matmul / 权重布局 / 激活的问题.
            double maxOutErr = 0;
            int badOut = 0;
            double firstOutGot = 0, firstOutExp = 0;
            int firstOutIdx = -1;
            var outFloats = (float*)(basePtr + latentBytes);
            for (int px = 0; px < NtcGroupPixels; px++)
            {
                for (int c = 0; c < outPad; c++)
                {
                    double got = outFloats[px * outPad + c];
                    double exp = mExpectedOut[px * outPad + c];
                    double err = Math.Abs(got - exp);
                    if (err > maxOutErr)
                        maxOutErr = err;
                    if (err > 3.0e-3)
                    {
                        badOut++;
                        if (firstOutIdx < 0)
                        {
                            firstOutIdx = px * outPad + c;
                            firstOutGot = got;
                            firstOutExp = exp;
                        }
                    }
                }
            }

            if (badLatent == 0 && badOut == 0)
            {
                mVerified = true;
                mVerifyRequested = false;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"TtNtcProbeNode: NTC decode verified on GPU " +
                    $"(latent {NtcGroupPixels}x{kPad} + out {NtcGroupPixels}x{outPad}, " +
                    $"levels={mFile.LevelCount} hidden={mFile.Hidden}), " +
                    $"max|err| latent={maxLatentErr:G3} out={maxOutErr:G3}");
            }
            else
            {
                if (mVerifyAttempts >= MaxVerifyAttempts && badLatent > 0)
                    DumpLatent(latentHalves, kPad);
                if (mVerifyAttempts >= MaxVerifyAttempts && badOut > 0)
                    DumpOut(outFloats, outPad);
                VerifyFailed($"NTC mismatch: latent {badLatent}/{latentHalfCount} (max|err|={maxLatentErr:G3}" +
                    (firstLatentIdx >= 0 ? $", first[{firstLatentIdx}] got={firstLatentGot:G6} exp={firstLatentExp:G6}" : "") +
                    $"), out {badOut}/{NtcGroupPixels * outPad} (max|err|={maxOutErr:G3}" +
                    (firstOutIdx >= 0 ? $", first[{firstOutIdx}] got={firstOutGot:G6} exp={firstOutExp:G6}" : "") + ")");
            }
        }
        private unsafe void DumpLatent(System.Half* latentHalves, int kPad)
        {
            // latent 不对时先看“移位”还是“拾取错位置”: got[c] 与 exp[c+1] 对得上就是通道错位
            for (int px = 0; px < 2; px++)
            {
                var got = $"px{px:D2} got=";
                var exp = $"px{px:D2} exp=";
                for (int c = 0; c < kPad; c++)
                {
                    got += $"{(double)latentHalves[px * kPad + c]:F3} ";
                    exp += $"{mExpectedLatent[px * kPad + c]:F3} ";
                }
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "  ntc " + got);
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "  ntc " + exp);
            }
        }
        private unsafe void DumpOut(float* outFloats, int outPad)
        {
            // latent 段对而输出段错时, 前几个像素的分布足以区分"全错(权重 offset/stride 错)"
            // 和"逐步放大(精度)"这两种情况
            for (int px = 0; px < 4; px++)
            {
                var got = $"px{px:D2} got=";
                var exp = $"px{px:D2} exp=";
                for (int c = 0; c < outPad; c++)
                {
                    got += $"{outFloats[px * outPad + c]:G5} ";
                    exp += $"{mExpectedOut[px * outPad + c]:G5} ";
                }
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "  ntc " + got);
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "  ntc " + exp);
            }
        }
        private void VerifyFailed(string reason)
        {
            mVerifyRequested = false;
            if (mVerifyAttempts >= MaxVerifyAttempts)
            {
                mVerified = true;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"TtNtcProbeNode: GPU 校验失败({mVerifyAttempts} 次): {reason}");
                return;
            }
            mVerifyFrameDelay = 1;
        }
    }
}
