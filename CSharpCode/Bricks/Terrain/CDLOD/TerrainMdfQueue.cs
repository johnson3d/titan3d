using EngineNS.Bricks.Terrain.Grass;
using EngineNS.Graphics.Pipeline.Shader;
using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.Bricks.Terrain.CDLOD
{
    public class TtTerrainModifier : Graphics.Pipeline.Shader.IMeshModifier
    {
        public TtTerrainNode TerrainNode;
        public TtPatch Patch;
        public int Dimension = 64;
        // 本 mesh 是哪一级 LOD 的地形网格 (patch.TerrainMesh[LodLevel]), 与 Dimension 同源
        public int LodLevel = 0;
        public bool IsWater = false;

        public void Dispose()
        {

        }
        public string ModifierNameVS { get => "DoTerrainModifierVS"; }
        public string ModifierNamePS { get => null; }
        public RName SourceName
        {
            get
            {
                return RName.GetRName("shaders/Bricks/Terrain/TerrainCDLOD.cginc", RName.ERNameType.Engine);
            }
        }
        public unsafe NxRHI.FShaderCode* GetHLSLCode(string includeName, string includeOriName)
        {
            return (NxRHI.FShaderCode*)0;
        }
        public string GetUniqueText()
        {
            return "";
        }
        public NxRHI.EVertexStreamType[] GetNeedStreams()
        {
            return new NxRHI.EVertexStreamType[] { NxRHI.EVertexStreamType.VST_Position,
                NxRHI.EVertexStreamType.VST_Normal,
                NxRHI.EVertexStreamType.VST_UV,};
        }
        public Graphics.Pipeline.Shader.EPixelShaderInput[] GetPSNeedInputs()
        {
            return new EPixelShaderInput[] {
                EPixelShaderInput.PST_Normal,
                EPixelShaderInput.PST_UV,
                EPixelShaderInput.PST_ExtraUV,
                EPixelShaderInput.PST_SpecialData,
            };
        }
        public void Initialize(Graphics.Mesh.TtMaterialMesh materialMesh)
        {

        }
        public class TtMdfShaderBinder : NxRHI.TtShader.AuxShaderBinderIndexer<TtMdfShaderBinder>
        {
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
            public NxRHI.TtEffectBinder TextureSlotBuffer;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder HeightMapTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
            public NxRHI.TtEffectBinder Samp_HeightMapTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder HeightMapTextureArray;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder NormalMapTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder MaterialIdMapTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
            public NxRHI.TtEffectBinder Samp_NormalMapTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder MaterialIdTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
            public NxRHI.TtEffectBinder Samp_MaterialIdTexture;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder DiffuseTextureArray;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
            public NxRHI.TtEffectBinder Samp_DiffuseTextureArray;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder NormalTextureArray;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSampler))]
            public NxRHI.TtEffectBinder Samp_NormalTextureArray;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
            public NxRHI.TtEffectBinder cbPerPatch;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
            public NxRHI.TtEffectBinder cbPerTerrain;

            // ---- SVT 路径 (FEATURE_USE_SVT) ----
            // 页表与描述表全局唯一 (TtSvtManager), 物理页池按格式族分: 每族一张 Texture2DArray。
            // 新增一个 format 只需: ESvtPoolFamily 加枚举 + SvtCommon.cginc 加一张声明 + 这里加一行。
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

            // ---- SVT feedback (PS 缺页请求, 只有颜色池有) ----
            // Control 是 SRV (PS 只读帧戳), Scratch/Stamp 是 UAV (PS 写入)
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
            public NxRHI.TtEffectBinder SvtFeedbackControl;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtBuffer))]
            public NxRHI.TtEffectBinder SvtFeedbackScratch;
            [NxRHI.TtShader.TtShaderVar(VarType = typeof(NxRHI.TtSrView))]
            public NxRHI.TtEffectBinder SvtFeedbackStamp;
        }
        [ThreadStatic]
        private static Profiler.TimeScope mScopeOnDrawCall;
        private static Profiler.TimeScope ScopeOnDrawCall
        {
            get
            {
                if (mScopeOnDrawCall == null)
                    mScopeOnDrawCall = new Profiler.TimeScope(typeof(TtTerrainMdfQueue), nameof(OnDrawCall));
                return mScopeOnDrawCall;
            }
        }
        /// <summary>诊断日志一次性开关: 每种 (policy, 队列类型) 组合各打一条, 用来区分颜色 pass / 阴影 pass 的 texId 来路</summary>
        static readonly HashSet<string> sSvtPassLogged = new HashSet<string>();
        public void OnBuildDrawCall(Graphics.Pipeline.TtRenderPolicy policy, NxRHI.TtGraphicDraw drawcall, Graphics.Mesh.TtRenderMesh.TtAtom atom)
        {

        }
        public unsafe void OnDrawCall(TtMdfQueueBase mdfQueue1, NxRHI.ICommandList cmd, NxRHI.TtGraphicDraw drawcall, Graphics.Pipeline.TtRenderPolicy policy, Graphics.Mesh.TtRenderMesh.TtAtom atom)
        {
            bool bUseSVT = TtEngine.Instance.Config.Feature_UseSVT;
            using (new Profiler.TimeScopeHelper(ScopeOnDrawCall))
            {
                var effectBinder = drawcall.Effect.GetTypedBindIndexer<TtMdfShaderBinder>();
                var shaderProg = drawcall.mCoreObject.GetGraphicsEffect();

                if (bUseSVT)
                {
                    BindSvtResources(drawcall, effectBinder, shaderProg, policy, mdfQueue1);
                }
                else
                {
                    var pat = Patch;
                    if (IsWater)
                    {
                        drawcall.BindSRV(effectBinder.HeightMapTexture, pat.Level.WaterHMapSRV);
                    }
                    else
                    {
                        drawcall.BindSRV(effectBinder.HeightMapTexture, pat.Level.HeightMapSRV);
                    }
                    drawcall.BindSRV(effectBinder.NormalMapTexture, pat.Level.NormalMapSRV);
                    drawcall.BindSRV(effectBinder.MaterialIdTexture, Patch.Level.MaterialIdMapSRV);

                    pat.SureCBuffer(drawcall.mCoreObject.GetGraphicsEffect(), ref pat.PatchCBuffer);
                    if (effectBinder.cbPerPatch != null)
                    {
                        var coreBinder = Graphics.Pipeline.TtCoreShaderBinder.TtPerTerrainPatchCBufferVarIndexer.Instance;
                        var terrain = pat.Level.GetTerrainNode();

                        pat.PatchCBuffer.SetValue(coreBinder.StartPosition, in pat.StartPosition);
                        // 读渲染侧快照 + 钳制防御, 与 SetInstanceData 同源 (不读逻辑侧 CurrentLOD)
                        int lodCbuf = pat.RenderLOD >= pat.TerrainMesh.Length ? pat.TerrainMesh.Length - 1 : pat.RenderLOD;
                        pat.PatchCBuffer.SetValue(coreBinder.CurrentLOD, lodCbuf);                        
                        
                        //pat.TexUVOffset.X = (Patch.XInLevel * 64.0f) / 1024.0f;
                        //pat.TexUVOffset.Y = (Patch.ZInLevel * 64.0f) / 1024.0f;

                        //pat.TexUVOffset.X = (Patch.XInLevel * pat.Level.GetTerrainNode().PatchSize) / pat.Level.GetTerrainNode().LevelSize;
                        //pat.TexUVOffset.Y = (Patch.ZInLevel * pat.Level.GetTerrainNode().PatchSize) / pat.Level.GetTerrainNode().LevelSize;

                        pat.TexUVOffset.X = ((float)Patch.XInLevel / (float)pat.Level.GetTerrainNode().PatchSide);
                        pat.TexUVOffset.Y = ((float)Patch.ZInLevel / (float)pat.Level.GetTerrainNode().PatchSide);

                        pat.PatchCBuffer.SetValue(coreBinder.TexUVOffset, in pat.TexUVOffset);

                        // plain 路径本来就从 cbPerPatch 取参数, shader 端不看这个开关,
                        // 但仍显式写 0, 避免与 SVT 路径复用同一份 PatchCBuffer 时留下残留态。
                        pat.PatchCBuffer.SetValue(coreBinder.UsePatchRVTParams, (uint)0);

                        drawcall.BindCBV(effectBinder.cbPerPatch, pat.PatchCBuffer);
                    }
                    drawcall.BindCBV(effectBinder.cbPerTerrain, TerrainNode.TerrainCBuffer);
                }
                
                drawcall.BindSampler(effectBinder.Samp_HeightMapTexture, policy.ClampState);// TtEngine.Instance.GfxDevice.SamplerStateManager.DefaultState.mCoreObject);                
                drawcall.BindSampler(effectBinder.Samp_NormalMapTexture, policy.ClampState);// TtEngine.Instance.GfxDevice.SamplerStateManager.DefaultState.mCoreObject);
                drawcall.BindSampler(effectBinder.Samp_MaterialIdTexture, policy.ClampPointState);

                var srv = TerrainNode.TerrainMaterialIdManager.DiffuseTextureArraySRV;
                drawcall.BindSRV(effectBinder.DiffuseTextureArray, srv);
                drawcall.BindSampler(effectBinder.Samp_DiffuseTextureArray, TtEngine.Instance.GfxDevice.SamplerStateManager.DefaultState);

                srv = TerrainNode.TerrainMaterialIdManager.NormalTextureArraySRV;
                drawcall.BindSRV(effectBinder.NormalTextureArray, srv);
                drawcall.BindSampler(effectBinder.Samp_NormalTextureArray, TtEngine.Instance.GfxDevice.SamplerStateManager.DefaultState);
            }
        }

        /// <summary>
        /// SVT 路径绑定: 全局页表 + 描述表 + 每格式族一张页池数组, 外加 cbPerTerrain/cbPerPatch。
        /// 页内寻址全部在 shader (SvtCommon.cginc) 里做, 这里只负责把 texId 传下去
        /// (texId 是全局编号, 同时是页表 slice 与描述表下标)。
        /// </summary>
        void BindSvtResources(NxRHI.TtGraphicDraw drawcall, TtMdfShaderBinder effectBinder,
            NxRHI.IGraphicsEffect shaderProg, Graphics.Pipeline.TtRenderPolicy policy, TtMdfQueueBase mdfQueue1)
        {
            var pat = Patch;
            var svt = TtEngine.Instance.SvtManager;

            // 未就绪 (首帧资源未建) 时宁可不绑, 也不能绑 null (BindSRV 会断言)
            if (svt.IsReady)
            {
                drawcall.BindSRV(effectBinder.SvtPageTable, svt.PageTableSrv);
                drawcall.BindSRV(effectBinder.SvtDescs, svt.Descs.Srv);

                // feedback 三件套: 未就绪时不绑。shader 仍会走 SVT_RequestPage,
                // 但未绑定的 SRV 读回 0 / 未绑定的 UAV 写入被丢弃, 只是这一帧不收集请求,
                // 不会破坏画面 (页仍由 CPU patch 矩形请求拖着)。
                var fb = svt.Feedback;
                if (fb != null && fb.IsReady)
                {
                    drawcall.BindSRV(effectBinder.SvtFeedbackControl, fb.Control.Srv);
                    drawcall.BindUAV(effectBinder.SvtFeedbackScratch, fb.Scratch.Uav);
                    drawcall.BindUAV(effectBinder.SvtFeedbackStamp, fb.StampUav);
                }
            }

            var r16Pool = svt.FindFamilyPool(Bricks.VirtualTexture.ESvtPoolFamily.R16F);
            if (r16Pool != null && r16Pool.IsReady)
                drawcall.BindSRV(effectBinder.SvtPoolR16F, r16Pool.PageArraySrv);
            var rgba8Pool = svt.FindFamilyPool(Bricks.VirtualTexture.ESvtPoolFamily.RGBA8);
            if (rgba8Pool != null && rgba8Pool.IsReady)
                drawcall.BindSRV(effectBinder.SvtPoolRGBA8, rgba8Pool.PageArraySrv);
            var bc1Pool = svt.FindFamilyPool(Bricks.VirtualTexture.ESvtPoolFamily.BC1);
            if (bc1Pool != null && bc1Pool.IsReady && effectBinder.SvtPoolBC1 != null)
                drawcall.BindSRV(effectBinder.SvtPoolBC1, bc1Pool.PageArraySrv);
            var bc3Pool = svt.FindFamilyPool(Bricks.VirtualTexture.ESvtPoolFamily.BC3);
            if (bc3Pool != null && bc3Pool.IsReady && effectBinder.SvtPoolBC3 != null)
                drawcall.BindSRV(effectBinder.SvtPoolBC3, bc3Pool.PageArraySrv);
            var bc5Pool = svt.FindFamilyPool(Bricks.VirtualTexture.ESvtPoolFamily.BC5);
            if (bc5Pool != null && bc5Pool.IsReady && effectBinder.SvtPoolBC5 != null)
                drawcall.BindSRV(effectBinder.SvtPoolBC5, bc5Pool.PageArraySrv);
            var bc7Pool = svt.FindFamilyPool(Bricks.VirtualTexture.ESvtPoolFamily.BC7);
            if (bc7Pool != null && bc7Pool.IsReady && effectBinder.SvtPoolBC7 != null)
                drawcall.BindSRV(effectBinder.SvtPoolBC7, bc7Pool.PageArraySrv);
            drawcall.BindSampler(effectBinder.Samp_SvtLinear, policy.ClampState);
            drawcall.BindSampler(effectBinder.Samp_SvtPoint, policy.ClampPointState);

            if (TerrainNode.TerrainCBuffer == null)
            {
                var coreBinder = Graphics.Pipeline.TtCoreShaderBinder.TtPerTerrainCBufferVarIndexer.Instance;
                coreBinder.UpdateFieldVar(shaderProg, "cbPerTerrain");
                TerrainNode.TerrainCBuffer = TtEngine.Instance.GfxDevice.RenderContext.CreateCBV(coreBinder.Binder.mCoreObject);
            }
            drawcall.BindCBV(effectBinder.cbPerTerrain, TerrainNode.TerrainCBuffer);

            // 双来路: 走 instancing 时参数在 FVSInstanceData,
            // 否则 (无 TtGpuCullingNode 的 policy) 由 cbPerPatch 传参并置 UsePatchRVTParams = 1
            if ((mdfQueue1 is TtTerrainInstanceMdfQueue) == false && effectBinder.cbPerPatch != null)
            {
                pat.SureCBuffer(shaderProg, ref pat.PatchCBuffer);
                var patchBinder = Graphics.Pipeline.TtCoreShaderBinder.TtPerTerrainPatchCBufferVarIndexer.Instance;
                pat.PatchCBuffer.SetValue(patchBinder.StartPosition, in pat.StartPosition);
                int lodCbuf = pat.RenderLOD >= pat.TerrainMesh.Length ? pat.TerrainMesh.Length - 1 : pat.RenderLOD;
                pat.PatchCBuffer.SetValue(patchBinder.CurrentLOD, lodCbuf);

                pat.TexUVOffset.X = ((float)pat.XInLevel / (float)pat.Level.GetTerrainNode().PatchSide);
                pat.TexUVOffset.Y = ((float)pat.ZInLevel / (float)pat.Level.GetTerrainNode().PatchSide);
                pat.PatchCBuffer.SetValue(patchBinder.TexUVOffset, in pat.TexUVOffset);

                var heightTex = (IsWater && pat.Level.WaterHMap != null)
                    ? pat.Level.GetWaterHeightmapSVT() : pat.Level.GetHeightmapSVT();
                pat.PatchCBuffer.SetValue(patchBinder.UsePatchRVTParams, (uint)1);
                pat.PatchCBuffer.SetValue(patchBinder.HeightMapTexID, GetSvtTexId(heightTex));
                pat.PatchCBuffer.SetValue(patchBinder.NormalMapTexID, GetSvtTexId(pat.Level.GetNormalmapSVT()));
                pat.PatchCBuffer.SetValue(patchBinder.MaterialIdTexID, GetSvtTexId(pat.Level.GetMaterialIdSVT()));
                drawcall.BindCBV(effectBinder.cbPerPatch, pat.PatchCBuffer);
            }

            // 诊断日志: 每种 (policy, 队列类型) 各打一条, 看颜色 pass 与阴影 pass 的 texId 来路是否一致。
            // TtTerrainInstanceMdfQueue 的 Patch 可能为 null, 且 GetXxxSVT() 内部还可能
            // 因为渲染期 Level.Level 为 null 而报错 —— 整段必须包 try 且全部空安全,
            // 否则诊断日志本身会把当帧剩下的 render action 全丢掉 (ThreadRender 的 catch 在外层)。
            bool instDiag = mdfQueue1 is TtTerrainInstanceMdfQueue;
            string passKey;
            try { passKey = $"{policy?.RPolicyName?.Name ?? "null"}|{(instDiag ? "inst" : "direct")}"; }
            catch { passKey = $"?|{(instDiag ? "inst" : "direct")}"; }
            if (sSvtPassLogged.Count < 16 && sSvtPassLogged.Add(passKey))
            {
                try
                {
                    uint hDbg = 0, nDbg = 0, mDbg = 0;
                    string patchDbg = "null";
                    if (pat != null)
                    {
                        hDbg = GetSvtTexId(pat.Level.GetHeightmapSVT());
                        nDbg = GetSvtTexId(pat.Level.GetNormalmapSVT());
                        mDbg = GetSvtTexId(pat.Level.GetMaterialIdSVT());
                        patchDbg = $"{pat.XInLevel},{pat.ZInLevel} of L{pat.Level.Level?.LevelX},{pat.Level.Level?.LevelZ} lod={pat.RenderLOD}";
                    }
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Info,
                        $"TerrainSVT: pass {passKey} patch={patchDbg} texIds h={hDbg} n={nDbg} m={mDbg} " +
                        $"paramSource={(instDiag ? "instance" : "cbPerPatch")} svtReady={svt.IsReady} side={(pat?.Level?.GetTerrainNode() != null ? pat.Level.GetTerrainNode().PatchSide : 0)}");
                }
                catch (Exception dbgEx)
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                        $"TerrainSVT: pass diag probe failed ({passKey}): {dbgEx.Message}");
                }
            }
        }

        /// <summary>
        /// texId 是全局编号 (页表 slice + 描述表下标)。登记失败时回落 0:
        /// slice 0 永远是合法 slice, 不会越界读描述表。
        /// </summary>
        static uint GetSvtTexId(Bricks.VirtualTexture.TtSvtTexture tex)
        {
            return tex == null ? 0u : tex.TexId;
        }
        public static void SetInstanceData(Graphics.Mesh.TtRenderMesh mesh, Bricks.Terrain.CDLOD.TtTerrainMdfQueue mdfQueue, ref Graphics.Pipeline.Shader.FVSInstanceData instance)
        {
            var cb =  mesh.PerMeshCBuffer;
            //var matrix = cb.GetMatrix(Graphics.Pipeline.TtCoreShaderBinder.TtPerMeshCBufferVarIndexer.Instance.WorldMatrix);

            // Position 不再从 cbuffer 取: batch 化后该 mesh 可能不被单独绘制, 其 cbuffer 的 WorldMatrix
            // 不保证在 CameraOffset 变化后被刷新(陈旧基准会表现为整个 batch 持续错位)。
            // 改为直接用 mesh 绝对世界位置减当前 CameraOffset 重算, 与 Patch.StartPosition / cull AABB 同源。
            //var world = mdfQueue.Patch.TerrainNode.GetWorld();
            //instance.Position = (mesh.WorldLocation - world.CameraOffset).ToSingleVector3();
            //instance.Scale = matrix.Scale;// mdfQueue.Patch.StartPosition;
            //instance.Quat = matrix.Rotation;
            instance.Position = Vector3.Zero;
            instance.Scale = Vector3.One;
            instance.Quat = Quaternion.Identity;
            instance.HitProxyId = cb.GetValue<uint>(Graphics.Pipeline.TtCoreShaderBinder.TtPerMeshCBufferVarIndexer.Instance.HitProxyId);

            var patch = mdfQueue.Patch;
            // 读渲染侧快照 (帧内稳定, 与 OnGatherVisibleMeshes_OnRenderThread 选网格同源);
            // 钳制保留作防御: 哨兵/越界不能裸出引擎, 否则 shader 算 morph/法线会整块渲染成黑色
            uint lodForShader = patch.RenderLOD >= patch.TerrainMesh.Length
                ? (uint)(patch.TerrainMesh.Length - 1) : (uint)patch.RenderLOD;
            if (TtEngine.Instance.Config.Feature_UseSVT)
            {
                if (mdfQueue.TerrainModifier.IsWater && patch.Level.WaterHMap != null)
                    instance.UserData.X = GetSvtTexId(patch.Level.GetWaterHeightmapSVT());
                else
                    instance.UserData.X = GetSvtTexId(patch.Level.GetHeightmapSVT());
                instance.UserData.Y = GetSvtTexId(patch.Level.GetNormalmapSVT());
                instance.UserData.Z = GetSvtTexId(patch.Level.GetMaterialIdSVT());
            }
            else
            {
                // plain Texture2D 路径直接采绑定的 SRV, 不靠 texId 定位页表
                instance.UserData.X = 0;
                instance.UserData.Y = 0;
                instance.UserData.Z = 0;
            }
            instance.UserData.W = lodForShader;

            instance.UserData2.X = CoreSDK.AsUInt32(patch.StartPosition.X);
            instance.UserData2.Y = CoreSDK.AsUInt32(patch.StartPosition.Y);
            instance.UserData2.Z = CoreSDK.AsUInt32(patch.StartPosition.Z);

            Vector2 TexUVOffset;
            TexUVOffset.X = ((float)patch.XInLevel / (float)patch.Level.GetTerrainNode().PatchSide);
            TexUVOffset.Y = ((float)patch.ZInLevel / (float)patch.Level.GetTerrainNode().PatchSide);
            instance.UserData2.W = CoreSDK.AsUInt32(TexUVOffset.X);
            instance.Scale_Pad = CoreSDK.AsUInt32(TexUVOffset.Y);
            //instance.Quat.X = mdfQueue.Patch.TexUVOffset.X;
            //instance.Quat.Y = mdfQueue.Patch.TexUVOffset.Y;
            //instance.PointLightIndices.X = CoreSDK.AsUInt32(mdfQueue.Patch.TexUVOffset.X);
            //instance.PointLightIndices.Y = CoreSDK.AsUInt32(mdfQueue.Patch.TexUVOffset.Y);
        }
    }
    public class TtTerrainMdfQueue : Graphics.Pipeline.Shader.TtMdfQueue1<TtTerrainModifier>
    {
        public TtPatch Patch
        {
            get
            {
                return TerrainModifier.Patch;
            }
        }
        public override void CopyFrom(TtMdfQueueBase mdf)
        {
            base.CopyFrom(mdf);
            TerrainModifier.Patch = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.Patch;
            TerrainModifier.TerrainNode = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.TerrainNode;
            TerrainModifier.Dimension = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.Dimension;
            TerrainModifier.LodLevel = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.LodLevel;
            TerrainModifier.IsWater = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.IsWater;
        }
        public TtTerrainModifier TerrainModifier
        {
            get => this.Modifiers[0] as TtTerrainModifier;
        }
        // 本 mdfQueue 所在 mesh 是哪一级 LOD 的地形网格 (patch.TerrainMesh[LodLevel])
        public int LodLevel
        {
            get => TerrainModifier.LodLevel;
            set => TerrainModifier.LodLevel = value;
        }
    }
    public class TtTerrainInstanceMdfQueue : Graphics.Pipeline.Shader.TtMdfQueue2<TtTerrainModifier, Graphics.Mesh.Modifier.TtInstanceModifier>
    {
        public override void CopyFrom(TtMdfQueueBase mdf)
        {
            base.CopyFrom(mdf);
            TerrainModifier.Patch = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.Patch;
            TerrainModifier.TerrainNode = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.TerrainNode;
            TerrainModifier.Dimension = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.Dimension;
            TerrainModifier.LodLevel = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.LodLevel;
            TerrainModifier.IsWater = (mdf as TtTerrainInstanceMdfQueue).TerrainModifier.IsWater;
        }
        public TtTerrainModifier TerrainModifier
        {
            get => this.Modifiers[0] as TtTerrainModifier;
        }
        // 本 mdfQueue 所在 mesh 是哪一级 LOD 的地形网格 (patch.TerrainMesh[LodLevel])
        public int LodLevel
        {
            get => TerrainModifier.LodLevel;
            set => TerrainModifier.LodLevel = value;
        }
        public Graphics.Mesh.Modifier.TtInstanceModifier InstanceModifier
        {
            get => this.Modifiers[1] as Graphics.Mesh.Modifier.TtInstanceModifier;
        }
    }

}
