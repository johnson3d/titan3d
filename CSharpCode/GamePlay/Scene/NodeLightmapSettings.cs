using System.Collections.Generic;
using System.ComponentModel;

namespace EngineNS.GamePlay.Scene
{
    /// <summary>
    /// 单个 (子网格, 节点内实例序号) 的 lightmap UV 仿射：
    /// 渲染采样 UV = 网格 ExtraUV * (UvScaleU, UvScaleV) + (UvBiasU, UvBiasV)。
    /// </summary>
    [Rtti.Meta("")]
    public class TtNodeLightmapCell
        : IO.BaseSerializer
    {
        int mSubMeshIndex = 0;
        [Rtti.Meta("")]
        public int SubMeshIndex
        {
            get => mSubMeshIndex;
            set => mSubMeshIndex = value;
        }

        /// <summary>节点内的实例序号（0 开始；普通网格节点固定为 0）。</summary>
        int mInstanceIndex = 0;
        [Rtti.Meta("")]
        public int InstanceIndex
        {
            get => mInstanceIndex;
            set => mInstanceIndex = value;
        }

        float mUvScaleU = 1.0f;
        [Rtti.Meta("")]
        public float UvScaleU
        {
            get => mUvScaleU;
            set => mUvScaleU = value;
        }

        float mUvScaleV = 1.0f;
        [Rtti.Meta("")]
        public float UvScaleV
        {
            get => mUvScaleV;
            set => mUvScaleV = value;
        }

        float mUvBiasU = 0.0f;
        [Rtti.Meta("")]
        public float UvBiasU
        {
            get => mUvBiasU;
            set => mUvBiasU = value;
        }

        float mUvBiasV = 0.0f;
        [Rtti.Meta("")]
        public float UvBiasV
        {
            get => mUvBiasV;
            set => mUvBiasV = value;
        }

        public Vector2 UvScale => new Vector2(mUvScaleU, mUvScaleV);
        public Vector2 UvBias => new Vector2(mUvBiasU, mUvBiasV);
    }

    /// <summary>
    /// 网格节点级 lightmap 烘焙参数：每个可烘焙网格节点独立一份图集与曝光设置，
    /// 随网格节点 NodeData（TtMeshBaseData）序列化。旧场景资产缺失该字段时保留构造函数默认值。
    /// 烘焙完成后会把场景图集 Runtime RName 与每个 (子网格, 实例) 的 UV 仿射回写到本对象，
    /// 渲染提交阶段自动读取并绑定，材质图里无需手填。
    /// </summary>
    [Rtti.Meta("")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public class TtNodeLightmapSettings
        : IO.BaseSerializer
    {
        public const int DefaultAtlasSize = 128;
        public const float DefaultExposure = 1.0f;

        bool mEnabled = true;
        [Rtti.Meta("")]
        [Category("Lightmap")]
        public bool Enabled
        {
            get => mEnabled;
            set => mEnabled = value;
        }

        int mAtlasSize = DefaultAtlasSize;
        [Rtti.Meta("")]
        [Category("Lightmap")]
        public int AtlasSize
        {
            get => mAtlasSize;
            set => mAtlasSize = value;
        }

        float mExposure = DefaultExposure;
        [Rtti.Meta("")]
        [Category("Lightmap")]
        public float Exposure
        {
            get => mExposure;
            set => mExposure = value;
        }

        /// <summary>烘焙后写入的场景 lightmap 图集 Runtime RName 文本（例如 "lightmap/xxx.srv:Runtime"）。</summary>
        string mAtlasRName = string.Empty;
        [Rtti.Meta("")]
        [Category("Lightmap")]
        public string AtlasRName
        {
            get => mAtlasRName;
            set => mAtlasRName = value ?? string.Empty;
        }

        List<TtNodeLightmapCell> mCells = new List<TtNodeLightmapCell>();
        [Rtti.Meta("")]
        [Browsable(false)]
        public List<TtNodeLightmapCell> Cells
        {
            get
            {
                if (mCells == null)
                    mCells = new List<TtNodeLightmapCell>();
                return mCells;
            }
            set => mCells = value ?? new List<TtNodeLightmapCell>();
        }

        public TtNodeLightmapCell FindCell(int subMeshIndex, int instanceIndex)
        {
            var cells = mCells;
            if (cells == null)
                return null;
            for (int i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                if (c != null && c.SubMeshIndex == subMeshIndex && c.InstanceIndex == instanceIndex)
                    return c;
            }
            return null;
        }

        public void SetCell(int subMeshIndex, int instanceIndex, float uvScaleU, float uvScaleV, float uvBiasU, float uvBiasV)
        {
            var cell = FindCell(subMeshIndex, instanceIndex);
            if (cell == null)
            {
                cell = new TtNodeLightmapCell();
                Cells.Add(cell);
            }
            cell.SubMeshIndex = subMeshIndex;
            cell.InstanceIndex = instanceIndex;
            cell.UvScaleU = uvScaleU;
            cell.UvScaleV = uvScaleV;
            cell.UvBiasU = uvBiasU;
            cell.UvBiasV = uvBiasV;
        }

        public bool TryGetUVTransform(int subMeshIndex, int instanceIndex, out Vector2 uvScale, out Vector2 uvBias)
        {
            var cell = FindCell(subMeshIndex, instanceIndex);
            if (cell == null)
            {
                uvScale = Vector2.One;
                uvBias = Vector2.Zero;
                return false;
            }
            uvScale = cell.UvScale;
            uvBias = cell.UvBias;
            return true;
        }
    }
}
