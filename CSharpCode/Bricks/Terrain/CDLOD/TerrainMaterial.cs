using System;
using System.Collections.Generic;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using static EngineNS.NxRHI.TtSrView;

namespace EngineNS.Bricks.Terrain.CDLOD
{
    public partial class UTerrainMaterialId : IO.BaseSerializer
    {
        public override string ToString()
        {
            var result = "";
            if (TexDiffuse != null)
                result += TexDiffuse.Name + TexDiffuse.RNameType.ToString();
            if (TexNormal != null)
                result += TexNormal.Name + TexNormal.RNameType.ToString();
            result += TransitionRange;
            result += NullPlantDensity;
            foreach(var i in Plants)
            {
                result += i.ToString();
            }
            //foreach(var i in Grasses)
            //{
            //    result += i.ToString();
            //}
            return result;
        }

        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName TexDiffuse { get; set; }
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName TexNormal { get; set; }
        [Rtti.Meta("")]
        public float TransitionRange { get; set; } = 5.0f;

        List<UTerrainPlant> mPlants = new List<UTerrainPlant>();
        [Rtti.Meta("",Order = 1)]
        public List<UTerrainPlant> Plants 
        {
            get => mPlants;
            set
            {
                mPlants = value;
                UpdateTotalPlantDensity();
            }
        }
        int mTotalPlantDensity;
        public int TotalPlantDensity 
        {
            get => mTotalPlantDensity;
            set
            {
                UpdateTotalPlantDensity();
            }
        }
        public void UpdateTotalPlantDensity()
        {
            lock (Plants)
            {
                mTotalPlantDensity = 0;
                if (Plants.Count > 0)
                {
                    mTotalPlantDensity = NullPlantDensity;
                    foreach (var i in Plants)
                    {
                        mTotalPlantDensity += i.Density;
                    }

                    Plants.Sort((x, y) =>
                    {
                        return x.Density.CompareTo(y.Density);
                    });
                }
            }
        }
        int mNullPlantDensity = 100000;
        [Rtti.Meta("",Order = 0)]
        public int NullPlantDensity 
        {
            get => mNullPlantDensity;
            set
            {
                mNullPlantDensity = value;
                UpdateTotalPlantDensity();
            }
        }
        //List<UTerrainGrass> mGrasses = new List<UTerrainGrass>();
        //[Rtti.Meta("")]
        //public List<UTerrainGrass> Grasses
        //{
        //    get => mGrasses;
        //    set
        //    {
        //        mGrasses = value;
        //        UpdateTotalGrassDensity();
        //    }
        //}
        //int mTotalGrassDensity;
        //public int TotalGrassDensity
        //{
        //    get => mTotalGrassDensity;
        //    set
        //    {
        //        mTotalGrassDensity = value;
        //        UpdateTotalGrassDensity();
        //    }
        //}
        //public void UpdateTotalGrassDensity()
        //{
        //    lock(Grasses)
        //    {
        //        mTotalGrassDensity = 0;
        //        if(Grasses.Count > 0)
        //        {
        //            mTotalGrassDensity = NullGrassDensity;
        //            foreach(var i in Grasses)
        //            {
        //                mTotalGrassDensity += i.Density;
        //            }

        //            Grasses.Sort((x, y) =>
        //            {
        //                return x.Density.CompareTo(y.Density);
        //            });
        //        }
        //    }
        //}
        //int mNullGrassDensity = 10;
        //[Rtti.Meta("")]
        //public int NullGrassDensity
        //{
        //    get => mNullGrassDensity;
        //    set
        //    {
        //        mNullGrassDensity = value;
        //        UpdateTotalGrassDensity();
        //    }
        //}
        [Rtti.Meta("")]
        public int GetRandomPlant(int rdValue)
        {
            rdValue = rdValue % TotalPlantDensity;
            if (rdValue < NullPlantDensity)
                return -1;
            int curTotal = NullPlantDensity;
            for (int i = 0; i < Plants.Count; i++)
            {
                curTotal += Plants[i].Density;
                if (rdValue < curTotal)
                    return i;
            }
            return -1;
        }

        //public int GetRandomGrass(int rdValue)
        //{
        //    rdValue = rdValue % TotalGrassDensity;
        //    if (rdValue < NullGrassDensity)
        //        return -1;
        //    int curTotal = NullGrassDensity;
        //    for(int i=0; i < Grasses.Count; i++)
        //    {
        //        curTotal += Grasses[i].Density;
        //        if (rdValue < curTotal)
        //            return i;
        //    }
        //    return -1;
        //}
    }
    /// <summary>
    /// 地形材质贴图的场景级覆盖项, 按下标与 UTerrainMaterialIdManager.MaterialIdArray 对齐。
    /// RName 为 null 表示该槽沿用 PGC 图表里的原值。
    /// 只覆盖"表现"(贴图), 不覆盖"生成参数"(TransitionRange / Plants) —— 后者是 PGC 生成 ID 图与撒植被的输入,
    /// 且计入 TtMaterialIdMapNode.GetOutBufferHash, 改了会失效 level 缓存, 必须回 PGC 编辑器改。
    /// </summary>
    public partial class TtTerrainMaterialTextureOverride : IO.BaseSerializer
    {
        public override string ToString()
        {
            var result = "";
            if (TexDiffuse != null)
                result += TexDiffuse.Name;
            if (TexNormal != null)
                result += TexNormal.Name;
            return result;
        }
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName TexDiffuse { get; set; }
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = NxRHI.TtSrView.AssetExt)]
        public RName TexNormal { get; set; }
    }
    public class UTerrainMaterialIdManager : IO.BaseSerializer
    {
        [Rtti.Meta("")]
        public List<Terrain.CDLOD.UTerrainMaterialId> MaterialIdArray { get; set; } = new List<Terrain.CDLOD.UTerrainMaterialId>();
        /// <summary>
        /// 由宿主 TtTerrainNode 注入的场景级贴图覆盖 (见 TtTerrainNode.EnsureMaterialTextures)。
        /// manager 本体属于 PGC 图表节点, 这里只是让 BuildSRV 能取到"最终生效"的贴图;
        /// 不参与序列化, PGC 编辑器里预览时为 null, 取的就是图表原值。
        /// </summary>
        [System.ComponentModel.Browsable(false)]
        public IReadOnlyList<TtTerrainMaterialTextureOverride> TextureOverrides { get; set; }
        /// <summary>
        /// 取下标 idx 最终生效的 diffuse 贴图: 有场景覆盖用覆盖值, 否则用 PGC 图表里的原值。
        /// </summary>
        public RName GetEffectiveTexDiffuse(int idx)
        {
            var ov = (TextureOverrides != null && idx < TextureOverrides.Count) ? TextureOverrides[idx] : null;
            return ov?.TexDiffuse ?? MaterialIdArray[idx].TexDiffuse;
        }
        /// <summary>
        /// 取下标 idx 最终生效的 normal 贴图, 规则同 GetEffectiveTexDiffuse。
        /// </summary>
        public RName GetEffectiveTexNormal(int idx)
        {
            var ov = (TextureOverrides != null && idx < TextureOverrides.Count) ? TextureOverrides[idx] : null;
            return ov?.TexNormal ?? MaterialIdArray[idx].TexNormal;
        }
        public NxRHI.TtTexture DiffuseTextureArray;
        public NxRHI.TtTexture NormalTextureArray;
        public NxRHI.TtSrView DiffuseTextureArraySRV;
        public NxRHI.TtSrView NormalTextureArraySRV;
        public void Cleanup()
        {
            DiffuseTextureArraySRV?.Dispose();
            DiffuseTextureArraySRV = null;

            NormalTextureArraySRV?.Dispose();
            NormalTextureArraySRV = null;

            DiffuseTextureArray?.Dispose();
            DiffuseTextureArray = null;

            NormalTextureArray?.Dispose();
            NormalTextureArray = null;
        }
        public unsafe bool BuildSRV(NxRHI.ICommandList cmd)
        {
            Cleanup();

            if (MaterialIdArray.Count == 0)
                return false;
            // 整个贴图数组的尺寸 / 格式 / mip 数以下标 0 的 cook 产物为基准;
            // 旧实现硬编码 BC1, 与资产实际 cook 格式不符时整片跳过, 地形错贴图也查不出来 (plan P3 缺陷④)。
            var diffuseNames = new List<RName>(MaterialIdArray.Count);
            for (int i = 0; i < MaterialIdArray.Count; i++)
            {
                diffuseNames.Add(GetEffectiveTexDiffuse(i));
            }
            BuildTextureArray(cmd, "Diffuse", diffuseNames, out DiffuseTextureArray, out DiffuseTextureArraySRV);

            // 法线层: 下标 0 没有法线就整组不建 (沿用旧行为)
            var normalNames = new List<RName>(MaterialIdArray.Count);
            for (int i = 0; i < MaterialIdArray.Count; i++)
            {
                normalNames.Add(GetEffectiveTexNormal(i));
            }
            if (normalNames.Count > 0 && normalNames[0] != null)
            {
                BuildTextureArray(cmd, "Normal", normalNames, out NormalTextureArray, out NormalTextureArraySRV);
            }

            return DiffuseTextureArray != null;
        }

        /// <summary>
        /// 按"实际 cook 产物"建纹理数组并逐层上传。格式取层 0 的 Desc (不再硬编码 BC1);
        /// 尺寸/格式/mip 数与基准不符的层跳过并告警。
        /// </summary>
        private static unsafe void BuildTextureArray(NxRHI.ICommandList cmd, string role, List<RName> names,
            out NxRHI.TtTexture array, out NxRHI.TtSrView srv)
        {
            array = null;
            srv = null;
            if (names == null || names.Count == 0)
                return;
            var arrayDesc = NxRHI.TtTextureCookManager.LoadEffectivePictureDesc(names[0]);
            if (arrayDesc == null || arrayDesc.MipLevel <= 0)
            {
                Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                    $"TerrainMaterial.{role}: resolve picture desc failed, layer0={names[0]}");
                return;
            }

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            var desc = new NxRHI.FTextureDesc();
            desc.SetDefault();
            desc.Format = arrayDesc.Format;
            desc.Width = (uint)arrayDesc.Width;
            desc.Height = (uint)arrayDesc.Height;
            desc.MipLevels = (uint)arrayDesc.MipLevel;
            desc.ArraySize = (uint)names.Count;

            array = rc.CreateTexture(in desc);
            var srvDesc = new NxRHI.FSrvDesc();
            srvDesc.SetTexture2DArray();
            srvDesc.Format = desc.Format;
            srvDesc.Texture2DArray.ArraySize = desc.ArraySize;
            srvDesc.Texture2DArray.FirstArraySlice = 0;
            srvDesc.Texture2DArray.MipLevels = desc.MipLevels;
            srvDesc.Texture2DArray.MostDetailedMip = 0;
            srv = rc.CreateSRV(array, in srvDesc);

            for (int i = 0; i < names.Count; i++)
            {
                if (UploadArraySlice(cmd, array, i, names[i], arrayDesc, out var message) == false)
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning,
                        $"TerrainMaterial.{role}[{i}] {names[i]} -> {message}");
                }
            }
        }

        /// <summary>
        /// 把第 slice 层的贴图上传进纹理数组。返回 false 表示该层与数组基准不一致 (已给出原因)。
        /// </summary>
        private static unsafe bool UploadArraySlice(NxRHI.ICommandList cmd, NxRHI.TtTexture texArray, int slice, RName rn,
            TtPicDesc arrayDesc, out string message)
        {
            message = null;
            if (rn == null)
            {
                message = "texture name is null";
                return false;
            }
            var sliceDesc = NxRHI.TtTextureCookManager.LoadEffectivePictureDesc(rn);
            if (sliceDesc == null)
            {
                message = "picture desc load failed";
                return false;
            }
            if (sliceDesc.Width != arrayDesc.Width || sliceDesc.Height != arrayDesc.Height ||
                sliceDesc.MipLevel != arrayDesc.MipLevel || sliceDesc.Format != arrayDesc.Format)
            {
                message = $"mismatch {sliceDesc.Width}x{sliceDesc.Height} mip={sliceDesc.MipLevel} fmt={sliceDesc.Format}, " +
                          $"array {arrayDesc.Width}x{arrayDesc.Height} mip={arrayDesc.MipLevel} fmt={arrayDesc.Format}";
                return false;
            }
            if (arrayDesc.MipSizes.Count < arrayDesc.MipLevel ||
                (arrayDesc.BlockSize != 0 && arrayDesc.BlockDimenstions.Count < arrayDesc.MipLevel))
            {
                message = "mip size table incomplete";
                return false;
            }
            var mipDatas = NxRHI.TtSrView.LoadPixelMipLevels(rn, 0, sliceDesc);
            if (mipDatas == null || mipDatas.Length < arrayDesc.MipLevel)
            {
                message = "mip data unavailable";
                return false;
            }

            for (int j = 0; j < arrayDesc.MipLevel; j++)
            {
                var subRes = texArray.mCoreObject.GetSubResource((uint)j, (uint)slice, 0);
                var fp = new NxRHI.FSubResourceFootPrint();
                fp.SetDefault();
                fp.Format = arrayDesc.Format;
                fp.Width = (uint)arrayDesc.MipSizes[j].X;
                fp.Height = (uint)arrayDesc.MipSizes[j].Y;
                fp.Depth = 1;
                if (arrayDesc.BlockSize == 0)
                {
                    fp.RowPitch = (uint)arrayDesc.MipSizes[j].Z;
                }
                else
                {
                    fp.RowPitch = (uint)(arrayDesc.BlockDimenstions[j].X * arrayDesc.BlockSize);
                }
                fp.TotalSize = mipDatas[j].Size;
                texArray.UpdateGpuData(cmd, subRes, mipDatas[j].DataPointer, &fp);
            }
            return true;
        }
    }
}
