using System;
using EngineNS.NxRHI;
using EngineNS.GamePlay;
using EngineNS.Graphics.Mesh;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    // NTC(神经纹理压缩) 解码探针的 RenderGraph 节点.
    //
    // 数据通路: .ntc 文件 -> ByteAddressBuffer --(latent 双线性)--> groupshared --(Wave 16x16x16 F16 matmul x3)-->
    //           累加器 --(groupshared 中转)--> 输出纹理 + 校验缓冲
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
        public TtNtcProbeShading()
        {
            CodeName = RName.GetRName("shaders/Ntc/NtcProbe.cginc", RName.ERNameType.Engine);
            MainName = "CS_NtcProbeMain";
            this.UpdatePermutation().AddWaitTask();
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

        // 与 NtcCommon.cginc / ntc_format.py 共用同一组常量
        public const int NtcK = 16;             // matmul 的 K, 也是 hidden / out 宽度
        public const int NtcOut = 3;
        public const int NtcTile = 16;          // 一个 wave tile 的像素数
        public const int NtcGroupPixels = 32;   // 一个 group 负责的像素数(= 两个 tile)
        private const int LatentHalfCount = NtcGroupPixels * NtcK;      // 校验段: 32 x 16 half
        private const int LatentBytes = LatentHalfCount * sizeof(ushort); // 1024
        private const int RgbBytes = NtcGroupPixels * 16;               // 32 x float4
        private const int VerifyBytes = LatentBytes + RgbBytes;         // 1536
        private const int VerifyUintCount = VerifyBytes / 4;
        private const int BlobHeaderBytes = 8;                          // FetchGpuData 先写 RowPitch/DepthPitch
        private const int MaxVerifyAttempts = 3;

        public TtRenderGraphPin NtcPinOut = TtRenderGraphPin.CreateOutput("Ntc", true, EPixelFormat.PXF_R8G8B8A8_UNORM,
            NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);

        /// <summary>
        /// 可选的对照纹理: 给了就左半 NTC / 右半原图, 不给则整张输出都是 NTC 解码结果.
        /// </summary>
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = ".srv")]
        [System.ComponentModel.Category("NTC")]
        public RName RefName { get; set; }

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
        private float[] mExpectedLatent;            // [32][16], 与 Verify 的 latent 段同序
        private float[] mExpectedRgb;               // [32][3]
        private bool mNotReadyLogged = false;
        private bool mSizeZeroLogged = false;
        private bool mFirstDispatchLogged = false;
        private bool mLoadFailedLogged = false;
        private int mVerifyFrameDelay = -1;
        private bool mVerifyRequested = false;
        private bool mVerified = false;
        private int mVerifyAttempts = 0;

        private sealed class NtcFileData
        {
            public int TexW, TexH, LatW, LatH, LatentCh;
            public ushort[] Latent;
            public ushort[] W1, W2, W3, B1, B2, B3;

            /// <summary>从资产拿数据; latent 直接引用资产数组, 只把权重拆成 6 段.</summary>
            public static NtcFileData FromAsset(TtNtcAsset asset)
            {
                if (asset == null || asset.Latent == null || asset.Weights == null)
                    throw new InvalidOperationException("NTC 资产数据不完整");

                var f = new NtcFileData
                {
                    TexW = (int)asset.TexW, TexH = (int)asset.TexH,
                    LatW = (int)asset.LatW, LatH = (int)asset.LatH,
                    LatentCh = (int)asset.LatentCh,
                    Latent = asset.Latent,
                };
                var w = asset.Weights;
                f.W1 = Slice(w, TtNtcAsset.WeightW1, TtNtcAsset.KPadded * TtNtcAsset.KPadded);
                f.W2 = Slice(w, TtNtcAsset.WeightW2, TtNtcAsset.Hidden * TtNtcAsset.KPadded);
                f.W3 = Slice(w, TtNtcAsset.WeightW3, TtNtcAsset.Hidden * TtNtcAsset.KPadded);
                f.B1 = Slice(w, TtNtcAsset.WeightB1, TtNtcAsset.KPadded);
                f.B2 = Slice(w, TtNtcAsset.WeightB2, TtNtcAsset.KPadded);
                f.B3 = Slice(w, TtNtcAsset.WeightB3, TtNtcAsset.KPadded);
                return f;
            }
            private static ushort[] Slice(ushort[] src, int byteOfs, int count)
            {
                var result = new ushort[count];
                Array.Copy(src, byteOfs / sizeof(ushort), result, 0, count);
                return result;
            }
            public static float Half(ushort bits) => (float)BitConverter.UInt16BitsToHalf(bits);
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

            CoreSDK.DisposeObject(ref VerifyBuffer);
            VerifyBuffer = new TtGpuBuffer<uint>();
            unsafe
            {
                VerifyBuffer.SetSize((uint)VerifyUintCount, null, NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);
            }

            mLoadedName = null;     // 下一次 Tick 重新加载 .ntc 并重置校验状态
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

            // 没开 SM6.10/LinearAlgebra 时 effect 编不出来, 这里必须先挡掉
            if (!NtcShading.IsReady)
            {
                if (!mNotReadyLogged)
                {
                    mNotReadyLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                        "TtNtcProbeNode: effect 未就绪, 跳过 dispatch. " +
                        "请确认 device 已开启 SM6.10/LinearAlgebra (检查日志里的 [DX12] LinearAlgebra 行)");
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
                        $"tex={mFile.TexW}x{mFile.TexH} latent={mFile.LatW}x{mFile.LatH}x{mFile.LatentCh} " +
                        $"bpp={mFile.LatentCh * 16.0 / (mFile.TexW / (double)mFile.LatW) / (mFile.TexH / (double)mFile.LatH):F2}");
                }
                cmd.FlushDraws();
            }
            policy.CommitCommandList(cmd, "NtcDecode");

            ScheduleVerify();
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
            if (raw == null)
            {
                if (!mLoadFailedLogged)
                {
                    mLoadFailedLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                        $"TtNtcProbeNode: 无法从资产拼出 blob: {NtcName}");
                }
                return false;
            }
            mFile = file;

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
                $"latent={mFile.LatW}x{mFile.LatH}x{mFile.LatentCh}");
            return true;
        }

        // ---- CPU 参考解码: 与 NtcCommon.cginc 里的标量后端逐行对应 ----
        private void BuildCpuReference()
        {
            mExpectedLatent = new float[NtcGroupPixels * NtcK];
            mExpectedRgb = new float[NtcGroupPixels * NtcOut];

            for (int px = 0; px < NtcGroupPixels; px++)
            {
                var latent = CpuSampleLatent(px, 0);
                Array.Copy(latent, 0, mExpectedLatent, px * NtcK, NtcK);

                var rgb = CpuMlpForward(latent);
                mExpectedRgb[px * NtcOut + 0] = (float)rgb[0];
                mExpectedRgb[px * NtcOut + 1] = (float)rgb[1];
                mExpectedRgb[px * NtcOut + 2] = (float)rgb[2];
            }

            mVerifyFrameDelay = -1;
            mVerifyRequested = false;
            mVerified = false;
            mVerifyAttempts = 0;
        }
        private float[] CpuSampleLatent(int px, int py)
        {
            var f = mFile;
            double u = (px + 0.5) / f.TexW;
            double v = (py + 0.5) / f.TexH;
            double fx = u * f.LatW - 0.5;
            double fy = v * f.LatH - 0.5;

            int ix0 = (int)Math.Floor(fx);
            int iy0 = (int)Math.Floor(fy);
            double tx = fx - ix0;
            double ty = fy - iy0;

            int ix1 = ix0 + 1;
            int iy1 = iy0 + 1;
            ix0 = Math.Clamp(ix0, 0, f.LatW - 1);
            iy0 = Math.Clamp(iy0, 0, f.LatH - 1);
            ix1 = Math.Clamp(ix1, 0, f.LatW - 1);
            iy1 = Math.Clamp(iy1, 0, f.LatH - 1);

            int stride = f.LatentCh;
            int i00 = (iy0 * f.LatW + ix0) * stride;
            int i10 = (iy0 * f.LatW + ix1) * stride;
            int i01 = (iy1 * f.LatW + ix0) * stride;
            int i11 = (iy1 * f.LatW + ix1) * stride;

            var latent = new float[NtcK];
            for (int c = 0; c < NtcK; c++)
            {
                if (c >= f.LatentCh)
                    continue;
                double v00 = NtcFileData.Half(f.Latent[i00 + c]);
                double v10 = NtcFileData.Half(f.Latent[i10 + c]);
                double v01 = NtcFileData.Half(f.Latent[i01 + c]);
                double v11 = NtcFileData.Half(f.Latent[i11 + c]);
                double top = v00 + (v10 - v00) * tx;
                double bottom = v01 + (v11 - v01) * tx;
                latent[c] = (float)(top + (bottom - top) * ty);
            }
            return latent;
        }
        private double[] CpuMlpForward(float[] latent)
        {
            var f = mFile;
            Span<double> h1 = stackalloc double[NtcK];
            Span<double> h2 = stackalloc double[NtcK];
            for (int n = 0; n < NtcK; n++)
            {
                double sum = NtcFileData.Half(f.B1[n]);
                for (int k = 0; k < NtcK; k++)
                    sum += latent[k] * NtcFileData.Half(f.W1[k * NtcK + n]);
                h1[n] = Math.Max(sum, 0.0);
            }
            for (int n = 0; n < NtcK; n++)
            {
                double sum = NtcFileData.Half(f.B2[n]);
                for (int k = 0; k < NtcK; k++)
                    sum += h1[k] * NtcFileData.Half(f.W2[k * NtcK + n]);
                h2[n] = Math.Max(sum, 0.0);
            }
            var result = new double[NtcOut];
            for (int c = 0; c < NtcOut; c++)
            {
                double sum = NtcFileData.Half(f.B3[c]);
                for (int k = 0; k < NtcK; k++)
                    sum += h2[k] * NtcFileData.Half(f.W3[k * NtcK + c]);
                result[c] = 1.0 / (1.0 + Math.Exp(-sum));
            }
            return result;
        }

        private void ScheduleVerify()
        {
            if (mVerified || mVerifyRequested || mExpectedRgb == null)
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
            int required = BlobHeaderBytes + VerifyBytes;
            if (blob.Size < required)
            {
                VerifyFailed($"blob 太小: {blob.Size} < {required}");
                return;
            }

            // FetchGpuData 先写两个 UINT(RowPitch/DepthPitch), 真数据从 +8 开始
            var basePtr = (byte*)blob.DataPointer + BlobHeaderBytes;

            // 第一段: latent 双线性. 这一段错了说明插值/坐标约定不对, 与 matmul 无关.
            double maxLatentErr = 0;
            int badLatent = 0;
            double firstLatentGot = 0, firstLatentExp = 0;
            int firstLatentIdx = -1;
            var latentHalves = (System.Half*)basePtr;
            for (int i = 0; i < LatentHalfCount; i++)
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

            // 第二段: 最终颜色. 这一段错了而 latent 对, 就是 matmul / 权重布局 / 激活的问题.
            double maxRgbErr = 0;
            int badRgb = 0;
            double firstRgbGot = 0, firstRgbExp = 0;
            int firstRgbIdx = -1;
            var rgbFloats = (float*)(basePtr + LatentBytes);
            for (int px = 0; px < NtcGroupPixels; px++)
            {
                for (int c = 0; c < NtcOut; c++)
                {
                    double got = rgbFloats[px * 4 + c];
                    double exp = mExpectedRgb[px * NtcOut + c];
                    double err = Math.Abs(got - exp);
                    if (err > maxRgbErr)
                        maxRgbErr = err;
                    if (err > 3.0e-3)
                    {
                        badRgb++;
                        if (firstRgbIdx < 0)
                        {
                            firstRgbIdx = px * NtcOut + c;
                            firstRgbGot = got;
                            firstRgbExp = exp;
                        }
                    }
                }
            }

            if (badLatent == 0 && badRgb == 0)
            {
                mVerified = true;
                mVerifyRequested = false;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"TtNtcProbeNode: NTC decode verified on GPU " +
                    $"(latent {NtcGroupPixels}x{NtcK} + rgb {NtcGroupPixels}x{NtcOut}, " +
                    $"3 layers 16x16x16 F16 wave matmul), " +
                    $"max|err| latent={maxLatentErr:G3} rgb={maxRgbErr:G3}");
            }
            else
            {
                if (mVerifyAttempts >= MaxVerifyAttempts && badLatent > 0)
                    DumpLatent(latentHalves);
                if (mVerifyAttempts >= MaxVerifyAttempts && badRgb > 0)
                    DumpRgb(rgbFloats);
                VerifyFailed($"NTC mismatch: latent {badLatent}/{LatentHalfCount} (max|err|={maxLatentErr:G3}" +
                    (firstLatentIdx >= 0 ? $", first[{firstLatentIdx}] got={firstLatentGot:G6} exp={firstLatentExp:G6}" : "") +
                    $"), rgb {badRgb}/{NtcGroupPixels * NtcOut} (max|err|={maxRgbErr:G3}" +
                    (firstRgbIdx >= 0 ? $", first[{firstRgbIdx}] got={firstRgbGot:G6} exp={firstRgbExp:G6}" : "") + ")");
            }
        }
        private unsafe void DumpLatent(System.Half* latentHalves)
        {
            // latent 不对时先看“移位”还是“拾取错位置”: got[c] 与 exp[c+1] 对得上就是通道错位
            for (int px = 0; px < 2; px++)
            {
                var got = $"px{px:D2} got=";
                var exp = $"px{px:D2} exp=";
                for (int c = 0; c < NtcK; c++)
                {
                    got += $"{(double)latentHalves[px * NtcK + c]:F3} ";
                    exp += $"{mExpectedLatent[px * NtcK + c]:F3} ";
                }
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "  ntc " + got);
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info, "  ntc " + exp);
            }
        }
        private unsafe void DumpRgb(float* rgbFloats)
        {
            // latent 段对而 rgb 段错时, 前 8 个像素的分布足以区分"全错(权重 offset/stride 错)"
            // 和"逐步放大(精度)"这两种情况
            for (int px = 0; px < 8; px++)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"  ntc px{px:D2}: got=({rgbFloats[px * 4]:G5}, {rgbFloats[px * 4 + 1]:G5}, {rgbFloats[px * 4 + 2]:G5}) " +
                    $"exp=({mExpectedRgb[px * NtcOut]:G5}, {mExpectedRgb[px * NtcOut + 1]:G5}, {mExpectedRgb[px * NtcOut + 2]:G5})");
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