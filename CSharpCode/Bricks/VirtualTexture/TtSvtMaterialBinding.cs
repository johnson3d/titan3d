namespace EngineNS.Bricks.VirtualTexture
{
    /// <summary>
    /// 材质层 SVT 需要的全局资源索引器（与地形 TtMdfShaderBinder 里那组同名）。
    /// 任意材质只要用了 Var.Texture2D(IsVirtual)，effect 里就会有这些 binder；
    /// 不用的材质这里全是 null，绑定侧逐个判空跳过。
    /// </summary>
    public class TtSvtShaderBinder : NxRHI.TtShader.AuxShaderBinderIndexer<TtSvtShaderBinder>
    {
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPageTable;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
        public NxRHI.TtEffectBinder SvtDescs;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPoolRGBA8;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPoolR16F;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPoolBC1;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPoolBC3;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPoolBC5;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtPoolBC7;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
        public NxRHI.TtEffectBinder Samp_SvtLinear;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
        public NxRHI.TtEffectBinder Samp_SvtPoint;

        // ---- feedback 三件套 (PS 缺页请求, 只有颜色池有) ----
        // Control 是 SRV (PS 只读帧戳), Scratch/Stamp 是 UAV (PS 写入)
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
        public NxRHI.TtEffectBinder SvtFeedbackControl;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
        public NxRHI.TtEffectBinder SvtFeedbackScratch;
        [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
        public NxRHI.TtEffectBinder SvtFeedbackStamp;
    }

    /// <summary>
    /// 材质 drawcall 的 SVT 全局资源绑定：页表/描述表/每族页池/采样器/feedback 三件套。
    /// 与 TerrainMdfQueue.BindSvtResources 同源，区别只在没有 cbPerPatch/cbPerTerrain。
    /// 未就绪时宁可不绑，也不能绑 null（BindSRV 对 null 资源会断言）。
    /// </summary>
    public static class TtSvtMaterialBinding
    {
        public static void Bind(NxRHI.TtGraphicDraw drawcall, Graphics.Pipeline.TtRenderPolicy policy)
        {
            if (drawcall == null || drawcall.Effect == null)
                return;
            var svt = TtEngine.Instance.SvtManager;
            if (svt == null)
                return;

            // 纯材质场景可能没有地形节点在推驻留闭环 (地形 Tick 挂在自己的渲染节点上),
            // 这里补一次 —— Tick 同帧去重, 地形已跑过时是 no-op。
            svt.Tick();

            var b = drawcall.Effect.GetTypedBindIndexer<TtSvtShaderBinder>();

            if (svt.IsReady)
            {
                if (b.SvtPageTable != null && svt.PageTableSrv != null)
                    drawcall.BindSRV(b.SvtPageTable, svt.PageTableSrv);
                if (b.SvtDescs != null && svt.Descs.Srv != null)
                    drawcall.BindSRV(b.SvtDescs, svt.Descs.Srv);

                var fb = svt.Feedback;
                if (fb != null && fb.IsReady)
                {
                    if (b.SvtFeedbackControl != null && fb.Control.Srv != null)
                        drawcall.BindSRV(b.SvtFeedbackControl, fb.Control.Srv);
                    if (b.SvtFeedbackScratch != null && fb.Scratch.Uav != null)
                        drawcall.BindUAV(b.SvtFeedbackScratch, fb.Scratch.Uav);
                    if (b.SvtFeedbackStamp != null && fb.StampUav != null)
                        drawcall.BindUAV(b.SvtFeedbackStamp, fb.StampUav);
                }
            }

            var r16Pool = svt.FindFamilyPool(ESvtPoolFamily.R16F);
            if (r16Pool != null && r16Pool.IsReady && b.SvtPoolR16F != null && r16Pool.PageArraySrv != null)
                drawcall.BindSRV(b.SvtPoolR16F, r16Pool.PageArraySrv);
            var rgba8Pool = svt.FindFamilyPool(ESvtPoolFamily.RGBA8);
            if (rgba8Pool != null && rgba8Pool.IsReady && b.SvtPoolRGBA8 != null && rgba8Pool.PageArraySrv != null)
                drawcall.BindSRV(b.SvtPoolRGBA8, rgba8Pool.PageArraySrv);
            var bc1Pool = svt.FindFamilyPool(ESvtPoolFamily.BC1);
            if (bc1Pool != null && bc1Pool.IsReady && b.SvtPoolBC1 != null && bc1Pool.PageArraySrv != null)
                drawcall.BindSRV(b.SvtPoolBC1, bc1Pool.PageArraySrv);
            var bc3Pool = svt.FindFamilyPool(ESvtPoolFamily.BC3);
            if (bc3Pool != null && bc3Pool.IsReady && b.SvtPoolBC3 != null && bc3Pool.PageArraySrv != null)
                drawcall.BindSRV(b.SvtPoolBC3, bc3Pool.PageArraySrv);
            var bc5Pool = svt.FindFamilyPool(ESvtPoolFamily.BC5);
            if (bc5Pool != null && bc5Pool.IsReady && b.SvtPoolBC5 != null && bc5Pool.PageArraySrv != null)
                drawcall.BindSRV(b.SvtPoolBC5, bc5Pool.PageArraySrv);
            var bc7Pool = svt.FindFamilyPool(ESvtPoolFamily.BC7);
            if (bc7Pool != null && bc7Pool.IsReady && b.SvtPoolBC7 != null && bc7Pool.PageArraySrv != null)
                drawcall.BindSRV(b.SvtPoolBC7, bc7Pool.PageArraySrv);

            if (b.Samp_SvtLinear != null && policy.ClampState != null)
                drawcall.BindSampler(b.Samp_SvtLinear, policy.ClampState);
            if (b.Samp_SvtPoint != null && policy.ClampPointState != null)
                drawcall.BindSampler(b.Samp_SvtPoint, policy.ClampPointState);
        }
    }
}
