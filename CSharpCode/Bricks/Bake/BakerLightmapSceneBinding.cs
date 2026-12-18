using System.Collections.Generic;
using EngineNS.GamePlay.Scene;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// 把一次 lightmap 烘焙结果回写到导出节点的 TtNodeLightmapSettings：
    /// 场景图集 Runtime RName + 每个 (子网格, 节点内实例序号) 的 UV 仿射。
    /// 纯数据操作，不依赖渲染运行时，便于单测。
    /// </summary>
    public static class BakerLightmapSceneBinding
    {
        static int CountDistinctSubMeshes(int[] subMeshIndices, int count)
        {
            if (subMeshIndices == null || count <= 0)
                return 0;
            var seen = new HashSet<int>();
            int limit = count < subMeshIndices.Length ? count : subMeshIndices.Length;
            for (int i = 0; i < limit; i++)
                seen.Add(subMeshIndices[i]);
            return seen.Count;
        }

        /// <summary>
        /// 按 outcome.SceneAtlas.Cells 回写。atlasRName 为空时不覆盖已有 AtlasRName。
        /// 返回成功写入的 cell 数量。
        /// </summary>
        public static int Apply(TtBakeSceneExporter.BakerExportResult exported, BakerLightmapSceneOutcome outcome, string atlasRName)
        {
            if (exported == null || outcome == null || outcome.SceneAtlas == null)
                return 0;
            var cells = outcome.SceneAtlas.Cells;
            if (cells == null || cells.Count == 0)
                return 0;

            var cleared = new HashSet<TtNodeLightmapSettings>();
            int applied = 0;
            for (int ci = 0; ci < cells.Count; ci++)
            {
                var cell = cells[ci];
                if (cell == null)
                    continue;
                if (cell.NodeIndex < 0 || cell.NodeIndex >= exported.Nodes.Count)
                    continue;
                var exportNode = exported.Nodes[cell.NodeIndex];
                if (exportNode == null || exportNode.SourceNode == null)
                    continue;
                var settings = (exportNode.SourceNode.NodeData as TtMeshBaseData)?.Lightmap;
                if (settings == null)
                    continue;

                int slot = -1;
                var instanceIndices = exportNode.InstanceIndices;
                if (instanceIndices != null)
                {
                    for (int s = 0; s < instanceIndices.Length; s++)
                    {
                        if (instanceIndices[s] == cell.InstanceIndex)
                        {
                            slot = s;
                            break;
                        }
                    }
                }
                if (slot < 0)
                    continue;
                var subMeshIndices = exportNode.InstanceSubMeshIndices;
                if (subMeshIndices == null || slot >= subMeshIndices.Length)
                    continue;
                int geometryCount = CountDistinctSubMeshes(subMeshIndices, instanceIndices.Length);
                if (geometryCount <= 0)
                    continue;
                int subMeshIndex = subMeshIndices[slot];
                // 导出顺序为：每个实例依次导出全部有效 submesh，因此 slot / geometryCount 即节点内实例序号。
                int localInstanceIndex = slot / geometryCount;

                if (cleared.Add(settings))
                {
                    if (!string.IsNullOrEmpty(atlasRName))
                        settings.AtlasRName = atlasRName;
                    settings.Cells.Clear();
                }
                settings.SetCell(subMeshIndex, localInstanceIndex,
                    cell.UvScaleU, cell.UvScaleV, cell.UvBiasU, cell.UvBiasV);
                applied++;
            }
            return applied;
        }
    }
}
