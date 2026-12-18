using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using EngineNS.NxRHI;

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// .vms 的 UV 叠层数据：把 VST_UV / VST_ExtraUV 的 xy 按网格三角形展开成纹理空间顶点列表，
    /// 供 TtTextureViewer 直接绘制在打开纹理的 [0,1] 区域上核对布局。
    /// </summary>
    public sealed class TtUvOverlayMeshData
    {
        public int VertexCount;
        public int SourceTriangleCount;
        public bool HasUVStream;
        public bool HasExtraUVStream;
        /// <summary>ExtraUV 的包围盒（跳过退化三角形，与 BakerLightmapSceneLayout 的 bbox 规则一致），用于匹配 atlas cell。</summary>
        public bool HasExtraUVBounds;
        public Vector2 ExtraUVMin;
        public Vector2 ExtraUVMax;
        /// <summary>每三个 Vector2 构成一个三角形；null 表示该通道无可用数据。</summary>
        public Vector2[] UVTriangles;
        public Vector2[] ExtraUVTriangles;

        public int UVTriangleCount => UVTriangles != null ? UVTriangles.Length / 3 : 0;
        public int ExtraUVTriangleCount => ExtraUVTriangles != null ? ExtraUVTriangles.Length / 3 : 0;
    }

    /// <summary>
    /// TextureViewer 的 UV 叠层工具：读取 VMS 顶点流、把 UV 映射到屏幕矩形并生成绘制数据。
    /// 纯数据部分（BuildTriangleUVs / MapUvToScreen / CalcOverlaySampleStride）不依赖 native 与 ImGui，可单测。
    /// </summary>
    public static unsafe class TtTextureViewerUvOverlay
    {
        /// <summary>单帧最多绘制的三角形数；超过时按 stride 抽样，避免超大 mesh 拖慢 ImGui 绘制。</summary>
        public const int DefaultMaxDrawTriangles = 20000;

        /// <summary>比较两个 RName 是否指向同一资产；RName 无值相等重载，不能直接用 ==/!= 判断选择结果是否变化。</summary>
        public static bool IsSameRName(RName a, RName b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a == null || b == null)
                return false;
            return a.RNameType == b.RNameType && string.Equals(a.Address, b.Address, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>UV(0..1, 左上原点) 映射到图像的屏幕矩形：uv=(0,0) 对应 imageMin，uv=(1,1) 对应 imageMin+imageSize。</summary>
        public static Vector2 MapUvToScreen(in Vector2 uv, in Vector2 imageMin, in Vector2 imageSize)
        {
            return new Vector2(imageMin.X + uv.X * imageSize.X, imageMin.Y + uv.Y * imageSize.Y);
        }

        public static int CalcOverlaySampleStride(int triangleCount, int maxTriangles)
        {
            if (triangleCount <= 0 || maxTriangles <= 0 || triangleCount <= maxTriangles)
                return 1;
            return (triangleCount + maxTriangles - 1) / maxTriangles;
        }

        public static int CalcDrawnTriangleCount(int triangleCount, int maxTriangles)
        {
            if (triangleCount <= 0)
                return 0;
            int stride = CalcOverlaySampleStride(triangleCount, maxTriangles);
            return (triangleCount + stride - 1) / stride;
        }

        /// <summary>
        /// 按索引把顶点 UV 展开成每三角形 3 个点的数组；跳过越界索引与 NaN/Inf 顶点。
        /// 不裁剪 [0,1] 之外的 UV（绘制阶段靠矩形 clip 裁掉）。
        /// </summary>
        public static Vector2[] BuildTriangleUVs(IReadOnlyList<Vector2> vertexUV, IReadOnlyList<uint> indices)
        {
            if (vertexUV == null || indices == null || indices.Count < 3)
                return Array.Empty<Vector2>();
            int vertexCount = vertexUV.Count;
            var result = new List<Vector2>(indices.Count);
            for (int t = 0; t + 2 < indices.Count; t += 3)
            {
                uint i0 = indices[t];
                uint i1 = indices[t + 1];
                uint i2 = indices[t + 2];
                if (i0 >= vertexCount || i1 >= vertexCount || i2 >= vertexCount)
                    continue;
                var uv0 = vertexUV[(int)i0];
                var uv1 = vertexUV[(int)i1];
                var uv2 = vertexUV[(int)i2];
                if (!IsFinite(uv0) || !IsFinite(uv1) || !IsFinite(uv2))
                    continue;
                result.Add(uv0);
                result.Add(uv1);
                result.Add(uv2);
            }
            return result.Count == 0 ? Array.Empty<Vector2>() : result.ToArray();
        }

        private static bool IsFinite(Vector2 v)
        {
            return !float.IsNaN(v.X) && !float.IsInfinity(v.X) && !float.IsNaN(v.Y) && !float.IsInfinity(v.Y);
        }

        /// <summary>
        /// 从已加载的 MeshDataProvider 提取 UV 叠加数据；调用方负责 provider 的生命周期。
        /// 索引收集规则与 TtBakeSceneExporter.TryBuildGeometryFromProvider 一致：有 atom 时按 atom 的
        /// StartIndex/NumPrimitives，无 atom 时按从 0 开始的 PrimitiveNumber 个三角形。
        /// </summary>
        public static TtUvOverlayMeshData Extract(Graphics.Mesh.TtMeshDataProvider provider)
        {
            if (provider == null || !provider.mCoreObject.IsValidPointer)
                return null;
            var core = provider.mCoreObject;
            int vertexCount = (int)core.VertexNumber;
            if (vertexCount <= 0)
                return null;

            var data = new TtUvOverlayMeshData();
            data.VertexCount = vertexCount;

            if (!TryGatherIndices(provider, vertexCount, out var indices) || indices.Count < 3)
                return data;
            data.SourceTriangleCount = indices.Count / 3;

            var uvBlob = core.GetStream(EVertexStreamType.VST_UV);
            if (uvBlob.IsValidPointer)
            {
                var pUV = (Vector2*)uvBlob.GetData();
                if (pUV != null)
                {
                    var vertexUV = new Vector2[vertexCount];
                    for (int i = 0; i < vertexCount; i++)
                        vertexUV[i] = pUV[i];
                    data.UVTriangles = BuildTriangleUVs(vertexUV, indices);
                    data.HasUVStream = true;
                }
            }

            var extraUVBlob = core.GetStream(EVertexStreamType.VST_ExtraUV);
            if (extraUVBlob.IsValidPointer)
            {
                var pExtraUV = (Vector4*)extraUVBlob.GetData();
                if (pExtraUV != null)
                {
                    var vertexUV = new Vector2[vertexCount];
                    for (int i = 0; i < vertexCount; i++)
                        vertexUV[i] = new Vector2(pExtraUV[i].X, pExtraUV[i].Y);
                    data.ExtraUVTriangles = BuildTriangleUVs(vertexUV, indices);
                    data.HasExtraUVStream = true;
                    if (CalcTriangleUVBounds(data.ExtraUVTriangles, out var extraMin, out var extraMax))
                    {
                        data.HasExtraUVBounds = true;
                        data.ExtraUVMin = extraMin;
                        data.ExtraUVMax = extraMax;
                    }
                }
            }
            return data;
        }

        private static bool TryGatherIndices(Graphics.Mesh.TtMeshDataProvider provider, int vertexCount, out List<uint> indices)
        {
            indices = new List<uint>();
            var core = provider.mCoreObject;
            var idxBlob = core.GetIndices();
            if (!idxBlob.IsValidPointer)
                return false;
            byte* pIndices = (byte*)idxBlob.GetData();
            if (pIndices == null)
                return false;
            bool isIndex32 = provider.IsIndex32;
            uint atomCount = core.GetAtomNumber();
            if (atomCount == 0)
            {
                uint triCount = core.GetPrimitiveNumber();
                return AppendTriangleRange(indices, pIndices, isIndex32, vertexCount, 0, triCount);
            }
            for (uint a = 0; a < atomCount; a++)
            {
                var atom = core.GetAtom(a, 0);
                if (atom == null)
                    continue;
                if (!AppendTriangleRange(indices, pIndices, isIndex32, vertexCount, atom->m_StartIndex, atom->m_NumPrimitives))
                    return false;
            }
            return true;
        }

        private static bool AppendTriangleRange(List<uint> outIndices, byte* pIndices, bool isIndex32, int vertexCount, uint startIndex, uint numPrimitives)
        {
            for (uint t = 0; t < numPrimitives; t++)
            {
                long baseIndex = (long)startIndex + (long)t * 3;
                int i0, i1, i2;
                if (isIndex32)
                {
                    int* pi = (int*)pIndices;
                    i0 = pi[baseIndex + 0];
                    i1 = pi[baseIndex + 1];
                    i2 = pi[baseIndex + 2];
                }
                else
                {
                    ushort* pi = (ushort*)pIndices;
                    i0 = pi[baseIndex + 0];
                    i1 = pi[baseIndex + 1];
                    i2 = pi[baseIndex + 2];
                }
                if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= vertexCount || i1 >= vertexCount || i2 >= vertexCount)
                    return false;
                outIndices.Add((uint)i0);
                outIndices.Add((uint)i1);
                outIndices.Add((uint)i2);
            }
            return true;
        }

        /// <summary>
        /// 计算 UV 三角形列表的包围盒（跳过退化三角形，与 BakerLightmapSceneLayout.BuildPlans 的 bbox 规则一致）。
        /// </summary>
        public static bool CalcTriangleUVBounds(IReadOnlyList<Vector2> triangles, out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            if (triangles == null)
                return false;
            int triCount = triangles.Count / 3;
            for (int t = 0; t < triCount; t++)
            {
                int b = t * 3;
                var uv0 = triangles[b];
                var uv1 = triangles[b + 1];
                var uv2 = triangles[b + 2];
                if (!IsFinite(uv0) || !IsFinite(uv1) || !IsFinite(uv2))
                    continue;
                float e1x = uv1.X - uv0.X;
                float e1y = uv1.Y - uv0.Y;
                float e2x = uv2.X - uv0.X;
                float e2y = uv2.Y - uv0.Y;
                if (Math.Abs(e1x * e2y - e1y * e2x) < 1e-12f)
                    continue;
                min.X = Math.Min(min.X, Math.Min(uv0.X, Math.Min(uv1.X, uv2.X)));
                max.X = Math.Max(max.X, Math.Max(uv0.X, Math.Max(uv1.X, uv2.X)));
                min.Y = Math.Min(min.Y, Math.Min(uv0.Y, Math.Min(uv1.Y, uv2.Y)));
                max.Y = Math.Max(max.Y, Math.Max(uv0.Y, Math.Max(uv1.Y, uv2.Y)));
            }
            return min.X <= max.X;
        }

        /// <summary>
        /// 解析 lightmap atlas 旁路 metadata JSON（&lt;srv&gt;.atlas.json）。
        /// 非法/空内容返回 null，不抛异常。
        /// </summary>
        public static TtUvOverlayAtlasMeta ParseAtlasMeta(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        return null;
                    var meta = new TtUvOverlayAtlasMeta
                    {
                        Version = GetJsonInt(root, "version"),
                        Scene = GetJsonString(root, "scene"),
                        Width = (uint)Math.Max(0, GetJsonInt(root, "width")),
                        Height = (uint)Math.Max(0, GetJsonInt(root, "height")),
                        TexelCount = GetJsonInt(root, "texelCount"),
                    };
                    if (root.TryGetProperty("cells", out var cells) && cells.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in cells.EnumerateArray())
                        {
                            if (c.ValueKind != JsonValueKind.Object)
                                continue;
                            meta.Cells.Add(new TtUvOverlayAtlasCell
                            {
                                NodeName = GetJsonString(c, "nodeName"),
                                NodeIndex = GetJsonInt(c, "nodeIndex"),
                                InstanceIndex = GetJsonInt(c, "instanceIndex"),
                                GeometryIndex = GetJsonInt(c, "geometryIndex"),
                                CellX = (uint)Math.Max(0, GetJsonInt(c, "cellX")),
                                CellY = (uint)Math.Max(0, GetJsonInt(c, "cellY")),
                                CellW = (uint)Math.Max(0, GetJsonInt(c, "cellW")),
                                CellH = (uint)Math.Max(0, GetJsonInt(c, "cellH")),
                                AtlasWidth = (uint)Math.Max(0, GetJsonInt(c, "atlasWidth")),
                                AtlasHeight = (uint)Math.Max(0, GetJsonInt(c, "atlasHeight")),
                                UvMinU = GetJsonFloat(c, "uvMinU"),
                                UvMinV = GetJsonFloat(c, "uvMinV"),
                                UvMaxU = GetJsonFloat(c, "uvMaxU"),
                                UvMaxV = GetJsonFloat(c, "uvMaxV"),
                                UvScaleU = GetJsonFloat(c, "uvScaleU"),
                                UvScaleV = GetJsonFloat(c, "uvScaleV"),
                                UvBiasU = GetJsonFloat(c, "uvBiasU"),
                                UvBiasV = GetJsonFloat(c, "uvBiasV"),
                                Exposure = GetJsonFloat(c, "exposure"),
                                TexelCount = GetJsonInt(c, "texelCount"),
                            });
                        }
                    }
                    return meta;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string GetJsonString(JsonElement obj, string name)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString() ?? string.Empty;
            return string.Empty;
        }

        private static int GetJsonInt(JsonElement obj, string name)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v))
                return v;
            return 0;
        }

        private static float GetJsonFloat(JsonElement obj, string name)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var v))
                return (float)v;
            return 0.0f;
        }

        /// <summary>mesh ExtraUV → atlas UV 的每 cell 仿射映射（与材质 LightmapSampleNode 一致）。</summary>
        public static Vector2 TransformAtlasUv(Vector2 uv, TtUvOverlayAtlasCell cell)
        {
            if (cell == null)
                return uv;
            return new Vector2(uv.X * cell.UvScaleU + cell.UvBiasU, uv.Y * cell.UvScaleV + cell.UvBiasV);
        }

        /// <summary>
        /// 按 ExtraUV bbox 匹配 cell：cell.uvMin/uvMax 记录该实例网格 ExtraUV 的 bbox，
        /// 同一 VMS 被多个实例引用时会匹配到多个 cell。
        /// </summary>
        public static int[] MatchAtlasCells(TtUvOverlayAtlasMeta meta, Vector2 extraMin, Vector2 extraMax, float epsilon = 1e-4f)
        {
            if (meta == null || meta.Cells == null || meta.Cells.Count == 0)
                return Array.Empty<int>();
            var result = new List<int>();
            for (int i = 0; i < meta.Cells.Count; i++)
            {
                var c = meta.Cells[i];
                if (Math.Abs(c.UvMinU - extraMin.X) <= epsilon &&
                    Math.Abs(c.UvMinV - extraMin.Y) <= epsilon &&
                    Math.Abs(c.UvMaxU - extraMax.X) <= epsilon &&
                    Math.Abs(c.UvMaxV - extraMax.Y) <= epsilon)
                {
                    result.Add(i);
                }
            }
            return result.Count == 0 ? Array.Empty<int>() : result.ToArray();
        }

        /// <summary>
        /// 决定绘制哪些 cell：requestedIndex >= 0 时只画该 cell（越界返回空）；否则画匹配集合（空则不画）。
        /// </summary>
        public static int[] ResolveAtlasCellIndices(TtUvOverlayAtlasMeta meta, IReadOnlyList<int> matchedIndices, int requestedIndex)
        {
            if (meta == null || meta.Cells == null || meta.Cells.Count == 0)
                return Array.Empty<int>();
            if (requestedIndex >= 0)
            {
                if (requestedIndex >= meta.Cells.Count)
                    return Array.Empty<int>();
                return new[] { requestedIndex };
            }
            if (matchedIndices == null || matchedIndices.Count == 0)
                return Array.Empty<int>();
            var list = new List<int>(matchedIndices.Count);
            for (int i = 0; i < matchedIndices.Count; i++)
            {
                int idx = matchedIndices[i];
                if (idx >= 0 && idx < meta.Cells.Count && !list.Contains(idx))
                    list.Add(idx);
            }
            return list.Count == 0 ? Array.Empty<int>() : list.ToArray();
        }

        /// <summary>atlas 模式总三角形数 = 每 cell 三角形数 × 绘制 cell 数。</summary>
        public static long CalcAtlasTotalTriangles(int triangleCount, int cellCount)
        {
            if (triangleCount <= 0 || cellCount <= 0)
                return 0;
            return (long)triangleCount * cellCount;
        }

        /// <summary>atlas 模式的抽样步长；总三角形数超上限时每个 cell 用同一 stride 抽样。</summary>
        public static int CalcAtlasOverlayStride(int triangleCount, int cellCount, int maxTriangles)
        {
            long total = CalcAtlasTotalTriangles(triangleCount, cellCount);
            if (total <= 0 || maxTriangles <= 0 || total <= maxTriangles)
                return 1;
            return (int)((total + maxTriangles - 1) / maxTriangles);
        }

        public static long CalcAtlasDrawnTriangles(int triangleCount, int cellCount, int maxTriangles)
        {
            long total = CalcAtlasTotalTriangles(triangleCount, cellCount);
            if (total <= 0)
                return 0;
            int stride = CalcAtlasOverlayStride(triangleCount, cellCount, maxTriangles);
            return (total + stride - 1) / stride;
        }

        /// <summary>
        /// atlas 模式下不同 cell 用不同颜色区分（同一 VMS 在本场景多个实例上会有多个 cell）；
        /// 返回 ImGui 的 ABGR 颜色值（0xAABBGGRR），alpha 可指定。
        /// </summary>
        public static uint GetAtlasCellColor(int cellIndex, byte alpha = 0xFF)
        {
            uint rgb;
            switch (((cellIndex % 6) + 6) % 6)
            {
                case 0: rgb = 0x0000A0FF; break; // 橙
                case 1: rgb = 0x00FFFF00; break; // 青
                case 2: rgb = 0x00FF00FF; break; // 品红
                case 3: rgb = 0x0000FF80; break; // 黄绿
                case 4: rgb = 0x00FF8080; break; // 蓝紫
                default: rgb = 0x0000FFFF; break; // 黄
            }
            return ((uint)alpha << 24) | rgb;
        }

        /// <summary>atlas cell 的图上标签："[idx] NodeName#instanceIndex"。</summary>
        public static string FormatAtlasCellLabel(int cellIndex, TtUvOverlayAtlasCell cell)
        {
            if (cell == null)
                return string.Empty;
            var name = string.IsNullOrWhiteSpace(cell.NodeName) ? "<unnamed>" : cell.NodeName;
            return $"[{cellIndex}] {name}#{cell.InstanceIndex}";
        }
    }

    /// <summary>.srv.atlas.json 中单个实例 cell 的 atlas 映射（字段与 BakerLightmapSceneLayout 写出的 metadata 一致）。</summary>
    public sealed class TtUvOverlayAtlasCell
    {
        public string NodeName = string.Empty;
        public int NodeIndex;
        public int InstanceIndex;
        public int GeometryIndex;
        public uint CellX;
        public uint CellY;
        public uint CellW;
        public uint CellH;
        public uint AtlasWidth;
        public uint AtlasHeight;
        public float UvMinU;
        public float UvMinV;
        public float UvMaxU;
        public float UvMaxV;
        public float UvScaleU;
        public float UvScaleV;
        public float UvBiasU;
        public float UvBiasV;
        public float Exposure;
        public int TexelCount;
    }

    /// <summary>lightmap atlas 旁路 metadata（&lt;srv&gt;.atlas.json）的解析结果。</summary>
    public sealed class TtUvOverlayAtlasMeta
    {
        public int Version;
        public string Scene = string.Empty;
        public uint Width;
        public uint Height;
        public int TexelCount;
        public List<TtUvOverlayAtlasCell> Cells = new List<TtUvOverlayAtlasCell>();
    }

    /// <summary>TextureViewer 左侧 UV 叠层面板的编辑对象（走属性网格以复用 RName 资产选择器）。</summary>
    public class TtTextureViewerUvOverlaySettings
    {
        [Browsable(false)]
        public TtTextureViewer Owner = null;

        [Rtti.Meta("")]
        [Category("UV Overlay")]
        [RName.PGRName(FilterExts = Graphics.Mesh.TtMeshPrimitives.AssetExt)]
        public RName MeshAsset { get; set; }

        /// <summary>叠加原始 UV（VST_UV），绿色线框。</summary>
        [Rtti.Meta("")]
        [Category("UV Overlay")]
        public bool ShowUV { get; set; } = true;

        /// <summary>叠加 lightmap/extra UV（VST_ExtraUV），橙色线框。</summary>
        [Rtti.Meta("")]
        [Category("UV Overlay")]
        public bool ShowExtraUV { get; set; } = false;

        /// <summary>打开的是 lightmap atlas 资产（旁路有 .srv.atlas.json）时，按匹配 cell 的 UVScale/UVBias 把 ExtraUV 映射到图集对应位置。</summary>
        [Rtti.Meta("")]
        [Category("UV Overlay")]
        public bool UseAtlasExtraUV { get; set; } = true;

        /// <summary>atlas 模式下绘制 cell 边界矩形。</summary>
        [Rtti.Meta("")]
        [Category("UV Overlay")]
        public bool ShowAtlasCellRect { get; set; } = true;

        /// <summary>atlas 模式下指定 cell 下标（对应 .srv.atlas.json 的 cells 数组）；-1 = 自动匹配当前 VMS 的所有 cell。</summary>
        [Rtti.Meta("")]
        [Category("UV Overlay")]
        public int AtlasCellIndex { get; set; } = -1;

        [Rtti.Meta("")]
        [Category("UV Overlay")]
        public string Status => Owner != null ? Owner.GetUvOverlayStatusText() : "";

        [TtUvOverlayReloadButton(ButtonText = "Reload VMS")]
        [Category("UV Overlay")]
        public bool Reload
        {
            get => false;
            set { }
        }
    }

    public class TtUvOverlayReloadButton : EGui.Controls.PropertyGrid.TtButtonAttribute
    {
        protected override void OnButtonClick(in EditorInfo info)
        {
            var settings = info.ObjectInstance as TtTextureViewerUvOverlaySettings;
            settings?.Owner?.ReloadUvOverlay();
        }
    }
}
