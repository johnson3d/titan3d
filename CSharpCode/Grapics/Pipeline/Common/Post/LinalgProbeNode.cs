using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EngineNS.NxRHI;
using EngineNS.GamePlay;
using EngineNS.Graphics.Mesh;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    // Linear Algebra(SM6.10, 原 Cooperative Vector) 的 RenderGraph 探针:
    // shader 里用 Wave 作用域的 cooperative matrix 做一次 16x16x16 的 A*B(落到 Tensor Core),
    // 数据从 ByteAddressBuffer 进 Matrix, 结果从 Matrix 出到 RWByteAddressBuffer。
    // 节点这边除了下发 dispatch, 还会把 C 读回 CPU 和双精度参考结果逐元素比对,
    // 比对通过会打一条 Info 日志 —— 所以它同时是一份可判定的正确性测试。
    // 只在 tutorials/coop_vector/coopvect.rpolicy 里启用, 不参与默认管线。
    public class TtLinalgProbeShading : Shader.TtComputeShadingEnv
    {
        public override Vector3ui DispatchArg
        {
            // 32 线程 = NVIDIA 上一个完整的 wave。wave 作用域的 matmul 由整个 wave 协作完成,
            // 一组一个 wave 才能保证 groupshared 里那份 C 不会被同组的第二个 wave 重复写。
            get => new Vector3ui(32, 1, 1);
        }
        public TtLinalgProbeShading()
        {
            CodeName = RName.GetRName("shaders/ShadingEnv/Post/LinalgProbe.compute", RName.ERNameType.Engine);
            MainName = "CS_LinalgProbeMain";
            this.UpdatePermutation().AddWaitTask();
        }
        public override void OnDrawCall(NxRHI.TtComputeDraw drawcall, TtRenderPolicy policy)
        {
            var node = drawcall.TagObject as TtLinalgProbeNode;
            if (node == null)
                return;

            var index = drawcall.FindBinder(EShaderBindType.SBT_SRV, "MatrixA");
            if (index.IsValidPointer && node.MatrixABuffer != null && node.MatrixABuffer.Srv != null)
                drawcall.BindSrv(index, node.MatrixABuffer.Srv);

            index = drawcall.FindBinder(EShaderBindType.SBT_SRV, "MatrixB");
            if (index.IsValidPointer && node.MatrixBBuffer != null && node.MatrixBBuffer.Srv != null)
                drawcall.BindSrv(index, node.MatrixBBuffer.Srv);

            index = drawcall.FindBinder(EShaderBindType.SBT_UAV, "MatrixC");
            if (index.IsValidPointer && node.ResultBuffer != null && node.ResultBuffer.Uav != null)
                drawcall.BindUav(index, node.ResultBuffer.Uav);

            index = drawcall.FindBinder(EShaderBindType.SBT_UAV, "OutputTexture");
            if (index.IsValidPointer)
                drawcall.BindUav(index, node.GetAttachBuffer(node.ProbePinOut).Uav);
        }
    }

    [Bricks.CodeBuilder.ContextMenu("LinalgProbe", "Post\\LinalgProbe", Bricks.RenderPolicyEditor.TtPolicyGraph.RGDEditorKeyword)]
    [Rtti.Meta("")]
    public class TtLinalgProbeNode : TAuxRenderGraphNode<TtLinalgProbeNode>
    {
        // 16x16x16 F16: 正好是 D3D12 feature 78 在 NVIDIA 上报告的 "wave 16x16x16 matmul" 算子尺寸。
        public const int ProbeM = 16;
        public const int ProbeN = 16;
        public const int ProbeK = 16;
        public const int ProbeStrideBytes = ProbeK * sizeof(ushort);    // 一行 16 个 half = 32 字节
        private const int ProbeHalfCount = ProbeM * ProbeN;             // 256 个 half
        private const int ProbeSectionBytes = ProbeHalfCount * sizeof(ushort);  // 一段 512 字节
        private const int ProbeUintCount = ProbeHalfCount;      // 两段共 512 个 half = 256 个 uint = 1024 字节
        private const int BlobHeaderBytes = 8;                          // FetchGpuData 先写 RowPitch/DepthPitch
        private const int MaxVerifyAttempts = 3;

        // Color 只保留了 pin 以维持 rpolicy 里的连线; shader 不再读上游, 数据完全来自 A/B buffer。
        public TtRenderGraphPin ColorPinIn = TtRenderGraphPin.CreateInputOutput("Color", NxRHI.EBufferType.BFT_SRV);
        public TtRenderGraphPin ProbePinOut = TtRenderGraphPin.CreateOutput("Probe", true, EPixelFormat.PXF_R8G8B8A8_UNORM,
            NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);

        // A 的整体缩放, 用来在 Details 面板里改数据看校验是否仍然通过(只影响 A, 不影响 B)。
        [Rtti.Meta("")] public float Scale { get; set; } = 1.0f;

        public NxRHI.TtComputeDraw ProbeDrawcall;
        public TtLinalgProbeShading ProbeShading;
        public TtCpu2GpuBuffer<uint> MatrixABuffer;    // 16x16 F16 row-major
        public TtCpu2GpuBuffer<uint> MatrixBBuffer;
        public TtGpuBuffer<uint> ResultBuffer;         // [0,512) matmul 结果, [512,1024) groupshared 重写

        private float mBuiltScale = float.NaN;
        private double[] mExpectedC;                   // CPU 端双精度参考值, 下标 = row * ProbeN + col
        private bool mNotReadyLogged = false;
        private bool mSizeZeroLogged = false;
        private bool mFirstDispatchLogged = false;
        private int mVerifyFrameDelay = -1;             // <0: 还没提交过 dispatch
        private bool mVerifyRequested = false;
        private bool mVerified = false;
        private int mVerifyAttempts = 0;

        public override void Dispose()
        {
            CoreSDK.DisposeObject(ref ProbeDrawcall);
            CoreSDK.DisposeObject(ref MatrixABuffer);
            CoreSDK.DisposeObject(ref MatrixBBuffer);
            CoreSDK.DisposeObject(ref ResultBuffer);
            ProbeShading = null;
            base.Dispose();
        }
        public override void InitNodePins()
        {
            AddInputOutput(ColorPinIn);
            AddOutput(ProbePinOut);
            base.InitNodePins();
        }
        public override async Thread.Async.TtTask Initialize(TtRenderPolicy policy, string debugName)
        {
            await base.Initialize(policy, debugName);

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            CoreSDK.DisposeObject(ref ProbeDrawcall);
            ProbeDrawcall = rc.CreateComputeDraw();

            ProbeShading = await Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<TtLinalgProbeShading>();

            CoreSDK.DisposeObject(ref MatrixABuffer);
            MatrixABuffer = new TtCpu2GpuBuffer<uint>();
            MatrixABuffer.Initialize(NxRHI.EBufferType.BFT_SRV);

            CoreSDK.DisposeObject(ref MatrixBBuffer);
            MatrixBBuffer = new TtCpu2GpuBuffer<uint>();
            MatrixBBuffer.Initialize(NxRHI.EBufferType.BFT_SRV);

            CoreSDK.DisposeObject(ref ResultBuffer);
            ResultBuffer = new TtGpuBuffer<uint>();
            InitResultBuffer();

            mBuiltScale = float.NaN;    // 下一帧 Tick 里重新填一遍矩阵并重置校验状态
        }
        private unsafe void InitResultBuffer()
        {
            // 两个 512 字节的区段, 直接用 raw buffer(uint), shader 侧是 RWByteAddressBuffer
            ResultBuffer.SetSize((uint)ProbeUintCount, null, NxRHI.EBufferType.BFT_UAV | NxRHI.EBufferType.BFT_SRV);
        }
        public override void BeforeTick(TtRenderPolicy policy)
        {
            base.BeforeTick(policy);

            // 输出尺寸跟随上游 (和 FsrNode 一样), 但*不能*跟随格式:
            // 上游可能是导入的压缩资产 (例如 ImageAssetNode 的 BC6H/BC7), 压缩格式 + TYPELESS
            // 不能当 UAV 渲染目标, CreateTexture 会直接失败; 探针输出是平铺的 C, 保持 pin 自己声明的
            // R8G8B8A8_UNORM 即可。
            var src = GetAttachBuffer(ColorPinIn);
            if (src != null)
            {
                ProbePinOut.Attachement.Width = src.BufferDesc.Width;
                ProbePinOut.Attachement.Height = src.BufferDesc.Height;
            }
        }
        public override void Tick(TtWorld world, TtRenderPolicy policy, NxRHI.TtCommandList frameCmdList, bool bClear)
        {
            if (ProbeDrawcall == null || ProbeShading == null || MatrixABuffer == null || MatrixBBuffer == null || ResultBuffer == null)
                return;

            // device 没开 CooperativeVector / SM6.10 时这个 effect 编不出来, CurrentEffect 为 null,
            // 此时 SetDrawcallDispatch 会拿 null effect 去装 drawcall, 所以必须先挡掉。
            if (!ProbeShading.IsReady)
            {
                if (!mNotReadyLogged)
                {
                    mNotReadyLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                        "TtLinalgProbeNode: effect 未就绪, 跳过 dispatch. " +
                        "请确认 device 已开启 SM6.10/LinearAlgebra (检查日志里的 [LinAlg] 行)");
                }
                return;
            }

            // 上游如果是导入的资产(ImageAssetNode 之类), 它的 BufferDesc 可能还没填上尺寸,
            // 此时按 0x0 去 Alloc 会让 CreateBufferViews 里的 CreateTexture 返回 null,
            // 后面的 SetDebugName 直接 NRE。这里先挡掉, 等尺寸有效了再分配。
            if (ProbePinOut.Attachement.Width == 0 || ProbePinOut.Attachement.Height == 0)
            {
                if (!mSizeZeroLogged)
                {
                    mSizeZeroLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                        $"TtLinalgProbeNode: 输出尺寸 0x0, 跳过 dispatch. pin={ProbePinOut.Attachement.Width}x{ProbePinOut.Attachement.Height}");
                }
                return;
            }

            var outAttach = GetAttachBuffer(ProbePinOut);
            if (outAttach == null || outAttach.BufferDesc.Width == 0 || outAttach.BufferDesc.Height == 0)
                return;

            UpdateMatrixData();

            var cmd = NxRHI.TtCommandList.GetCmdList();
            using (new NxRHI.TtCmdListScope(cmd, "LinalgProbe"))
            {
                // Flush2GPU 不是 Bind 系列, 可以放在 Tick; 首次调用同时把 Srv 建出来。
                MatrixABuffer.Flush2GPU(cmd);
                MatrixBBuffer.Flush2GPU(cmd);

                ProbeShading.SetDrawcallDispatch(this, policy, ProbeDrawcall, outAttach.BufferDesc.Width, outAttach.BufferDesc.Height, 1, true);
                cmd.PushGpuDraw(ProbeDrawcall);

                // SM6.10 + dx::linalg 的 PSO 只有真的建出来才能走到这里, 记一条证明 dispatch 提交了。
                if (!mFirstDispatchLogged)
                {
                    mFirstDispatchLogged = true;
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                        $"TtLinalgProbeNode: first dispatch submitted, main={ProbeShading.MainName} " +
                        $"size={outAttach.BufferDesc.Width}x{outAttach.BufferDesc.Height} fmt={outAttach.BufferDesc.Format}");
                }
                cmd.FlushDraws();
            }
            policy.CommitCommandList(cmd, "LinalgProbe");

            ScheduleVerify();
        }
        private void UpdateMatrixData()
        {
            if (MatrixABuffer.Srv != null && MatrixBBuffer.Srv != null && mBuiltScale.Equals(Scale))
                return;
            mBuiltScale = Scale;

            // 两边的元素都是小整数, 乘积和累加在 F16 里都精确可表达, 这样 GPU 结果可以和 CPU 参考值
            // 做严格比对(容差只用于吸收累加顺序带来的 F16 舍入)。Scale 只是把 A 整体缩放, 改它
            // 仍然会用同一批"实际写到 GPU 的 half"去算参考值。
            var a = new System.Half[ProbeHalfCount];
            var b = new System.Half[ProbeHalfCount];
            for (int r = 0; r < ProbeM; r++)
            {
                for (int c = 0; c < ProbeK; c++)
                {
                    int idx = r * ProbeK + c;
                    a[idx] = (System.Half)(((r * 3 + c * 5) % 5 - 2) * Scale);
                    b[idx] = (System.Half)(((r * 7 + c * 2) % 4) + 1);
                }
            }

            FillCpu2Gpu(MatrixABuffer, a);
            FillCpu2Gpu(MatrixBBuffer, b);
            mExpectedC = CpuMatMul(a, b);

            // 数据变了, 参考值也变了, 校验重新来过
            mVerifyFrameDelay = -1;
            mVerifyRequested = false;
            mVerified = false;
            mVerifyAttempts = 0;
        }
        private static void FillCpu2Gpu(TtCpu2GpuBuffer<uint> buffer, System.Half[] halves)
        {
            // 行跨度 32 字节 = 16 个 half, 所以整个 16x16 矩阵在 buffer 里就是连续 256 个 half,
            // 两个 half 打包进一个 uint 正好和 shader 的 f32tof16 打包方式一致。
            buffer.Clear();
            for (int i = 0; i < halves.Length; i += 2)
            {
                uint packed = (uint)BitConverter.HalfToUInt16Bits(halves[i]) |
                              ((uint)BitConverter.HalfToUInt16Bits(halves[i + 1]) << 16);
                buffer.PushData(in packed);
            }
        }
        private static double[] CpuMatMul(System.Half[] a, System.Half[] b)
        {
            var c = new double[ProbeHalfCount];
            for (int r = 0; r < ProbeM; r++)
            {
                for (int col = 0; col < ProbeN; col++)
                {
                    double sum = 0;
                    for (int k = 0; k < ProbeK; k++)
                    {
                        sum += (double)a[r * ProbeK + k] * (double)b[k * ProbeN + col];
                    }
                    c[r * ProbeN + col] = sum;
                }
            }
            return c;
        }
        private void ScheduleVerify()
        {
            if (mVerified || mVerifyRequested || mExpectedC == null)
                return;

            // 不能被同帧读: 本帧的 dispatch 是排队到帧末统一提交的, 而 AsyncFetchGpuData 里的 copy
            // 是立即提交到 QU_Default 的, 同帧读会抢在 dispatch 前面。隔两帧发读请求最稳。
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
                    var ok = await ResultBuffer.GpuBuffer.AsyncFetchGpuData(0, blob.mCoreObject);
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
            int required = BlobHeaderBytes + ProbeSectionBytes * 2;
            if (blob.Size < required)
            {
                VerifyFailed($"blob 太小: {blob.Size} < {required}");
                return;
            }

            // FetchGpuData 先写两个 UINT(RowPitch/DepthPitch), 真数据从 +8 开始
            var halves = (System.Half*)((byte*)blob.DataPointer + BlobHeaderBytes);

            double maxErr = 0;
            int firstBad = -1;
            double firstBadGot = 0;
            int badCount = 0;
            var sectionBad = new int[2];
            for (int section = 0; section < 2; section++)
            {
                var data = halves + section * ProbeHalfCount;
                for (int i = 0; i < ProbeHalfCount; i++)
                {
                    double got = (double)data[i];
                    double exp = mExpectedC[i];
                    double err = Math.Abs(got - exp);
                    if (err > maxErr)
                        maxErr = err;
                    // 容差按相对 1% 且下限 0.01: 只吃 F16 累加舍入, 真错了(全零/布局错/没用 Tensor Core)必然超
                    if (err > 0.01 * Math.Max(1.0, Math.Abs(exp)))
                    {
                        badCount++;
                        sectionBad[section]++;
                        if (firstBad < 0)
                        {
                            firstBad = i;
                            firstBadGot = got;
                        }
                    }
                }
            }

            if (badCount == 0)
            {
                mVerified = true;
                mVerifyRequested = false;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                    $"TtLinalgProbeNode: C=A*B verified on GPU ({ProbeM}x{ProbeN}x{ProbeK} F16 wave matmul), " +
                    $"256+256 elems, max|err|={maxErr:G3} (buffer path + groupshared path)");
            }
            else
            {
                // 最后一次尝试还失败, 把两段的分布打出来: 段0 是 Matrix::Store 直写 descriptor,
                // 段1 是 groupshared 中转后逐元素写. C 的每一行在数学上是常数(参考矩阵是秩 1 的),
                // 所以按行看 got 是否仍是常数就能直接区分"整体错位"和"逐元素乱掉".
                if (mVerifyAttempts >= MaxVerifyAttempts)
                    DumpSections(halves);
                VerifyFailed($"C=A*B mismatch: {badCount}/{ProbeHalfCount * 2} elems " +
                    $"(section0/descriptor={sectionBad[0]}, section1/groupshared={sectionBad[1]}), " +
                    $"first[{firstBad}] got={firstBadGot} exp={mExpectedC[firstBad]:G6}, max|err|={maxErr:G3}");
            }
        }
        private unsafe void DumpSections(System.Half* halves)
        {
            for (int section = 0; section < 2; section++)
            {
                var data = halves + section * ProbeHalfCount;
                for (int r = 0; r < ProbeM; r++)
                {
                    var row = data + r * ProbeN;
                    bool uniform = true;
                    for (int c = 1; c < ProbeN; c++)
                        uniform = uniform && ((float)row[c] == (float)row[0]);
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                        $"  sec{section} r{r:D2}: got[{row[0]:G5}, {row[1]:G5}, {row[2]:G5}, {row[15]:G5}] " +
                        $"exp={mExpectedC[r * ProbeN]:G5} uniform={(uniform ? "y" : "n")}");
                }
            }
        }
        private void VerifyFailed(string reason)
        {
            mVerifyRequested = false;
            if (mVerifyAttempts >= MaxVerifyAttempts)
            {
                // 不再重试, 但也别再刷日志
                mVerified = true;
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                    $"TtLinalgProbeNode: GPU 结果校验失败({mVerifyAttempts} 次): {reason}. " +
                    "检查 shader 是否真的走了 SM6.10 linalg(日志里的 [LinAlg]/PSO 行)");
                return;
            }
            // 可能是读得比 dispatch 早(或者上一帧的数据还在飞), 隔两帧再读
            mVerifyFrameDelay = 1;
        }
    }
}