using EngineNS.GamePlay.Scene;
using EngineNS.NxRHI;
using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.Bricks.Terrain.CDLOD
{
    public class TtTerrainSystem : IDisposable
    {
        public enum EShowMode
        {
            Normal,
            WireFrame,
            Both,
        }
        public EShowMode ShowMode { get; set; } = EShowMode.Normal;
        public bool IsShowWater { get; set; } = false;
        public Graphics.Pipeline.Shader.TtMaterial Material;
        public Graphics.Pipeline.Shader.TtMaterial WaterMaterial;
        public Graphics.Pipeline.Shader.TtMaterial WireFrameMaterial;
        /// <summary>高度池 (R16_FLOAT): height + water height 共用 (同格式同 tile 规格)</summary>
        public VirtualTexture.TtSvtPool HeightmapSvtPool;
        /// <summary>颜色池 (R8G8B8A8_UNORM): normal + material idmap 共用</summary>
        public VirtualTexture.TtSvtPool ColorSvtPool;
        public int MipLevels { get; set; } = 6;
        public Graphics.Mesh.TtMeshPrimitives[] GridMipLevels;

        public TtLayerManager LayerManager { get; } = new TtLayerManager();

        public async Thread.Async.TtTask<bool> Initialize(RName terrainMaterial, int mipLevel)
        {
            MipLevels = mipLevel;
            //Material = await TtEngine.Instance.GfxDevice.MaterialManager.CreateMaterial(RName.GetRName("material/SysDft.material", RName.ERNameType.Engine));
            Material = await terrainMaterial.CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            Material.IsEditingMaterial = false;

            if (TtEngine.Instance.Config.Feature_UseSVT)
            {
                // 一 format 一池 (Texture2DArray 只能一种 format)。tile 规格是全进程常量 (128+4),
                // 所以这里只传 format 与预算, 层数由预算整除得出。
                // 池预算按"每 level 四张 1024² 图全驻留 = 高度 64 页*37KB / 颜色 128 页*74KB"取,
                // 多余容量留给多 level 并行可见与 LRU 淘汰。
                HeightmapSvtPool = TtEngine.Instance.SvtManager.GetOrCreateDynamicPool(
                    EPixelFormat.PXF_R16_FLOAT, 64);
                ColorSvtPool = TtEngine.Instance.SvtManager.GetOrCreateDynamicPool(
                    EPixelFormat.PXF_R8G8B8A8_UNORM, 128);
                // feedback 由 manager 统一持有 (全局一份), 无需逐池开启
            }

            WireFrameMaterial = await RName.GetRName("material/sysdft_color.material", RName.ERNameType.Engine).CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            WireFrameMaterial.IsEditingMaterial = false;

            WaterMaterial = await RName.GetRName("utest/material/terrainwater.material").CreateAsset<Graphics.Pipeline.Shader.TtMaterial>();
            WaterMaterial.IsEditingMaterial = false;

            var rast = WireFrameMaterial.Rasterizer;
            rast.FillMode = NxRHI.EFillMode.FMD_WIREFRAME;
            WireFrameMaterial.Rasterizer = rast;

            GridMipLevels = new Graphics.Mesh.TtMeshPrimitives[mipLevel];
            for (int i = 0; i < GridMipLevels.Length; i++)
            {
                var size = (ushort)Math.Pow(2, GridMipLevels.Length - i - 1);

                GridMipLevels[i] = Graphics.Mesh.TtMeshDataProvider.MakeGridForTerrain(size, size).ToMesh();
            }
            //Parameters.SureMiplevels(mipLevel);
            //Parameters.LODLevelCount = mipLevel;
            //Parameters.VisibilityDistance = 128.0f;
            //Parameters.LODDistanceRatio = 0.6f;
            //Parameters.MorphStartRatio = 0.3f;

            return true;
        }
        public void Dispose()
        {
            // 未初始化 (Initialize 未走完/失败) 的实例 GridMipLevels 为 null, 直接返回
            if (GridMipLevels == null)
                return;
            for (int i = 0; i < GridMipLevels.Length; i++)
            {
                GridMipLevels[i].Dispose();
            }
            GridMipLevels = null;
        }        
        public void UpdateSVT_OnRenderThread()
        {
            Thread.TtContextThread.CheckOnRenderThread();
            // 页请求已由可见 patch 登记, 这里推进驻留闭环 (同一帧多处调用会被 manager 去重)
            TtEngine.Instance.SvtManager.Tick();
        }
    }
}
