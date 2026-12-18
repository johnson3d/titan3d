using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// 一个实例在 lightmap 图集中的 cell 及其 UV 仿射映射（mesh ExtraUV → 图集 UV）：
    /// atlasUV = meshUV * UVScale + UVBias（U/V 各自独立）。
    /// 运行时材质只需按 mesh UV 做一次仿射采样即可命中该实例子区。
    /// </summary>
    public sealed class BakerLightmapCell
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
        public float Exposure = BakerLightmapImage.DefaultExposure;
        public int TexelCount;
    }

    /// <summary>单节点图集布局（每实例一个 cell）。</summary>
    public sealed class BakerLightmapNodeLayout
    {
        public uint Width;
        public uint Height;
        public readonly List<BakerLightmapCell> Cells = new List<BakerLightmapCell>();
    }

    /// <summary>场景级 lightmap 图集合成结果（节点图集块拼成一张大方图）。</summary>
    public sealed class BakerLightmapSceneAtlasResult
    {
        public string SceneName;
        public uint Width;
        public uint Height;
        public byte[] Rgb8;
        public string PngPath;
        public string MetaPath;
        public string MetaJson;
        public int TexelCount;
        public readonly List<BakerLightmapCell> Cells = new List<BakerLightmapCell>();
    }

    /// <summary>
    /// 运行时采样兼容的 lightmap 图集布局（纯 C#，不依赖引擎运行时）：
    /// 每实例分配一个 AtlasSize×AtlasSize 的 cell，把该实例网格 ExtraUV 的 bbox 等比缩放并居中放进 cell 内容区（四周留 1 texel 边界防止线性采样串色），
    /// 因此每个实例只有一个全局仿射变换（与运行时材质采样一致）；多个实例的 cell 以 2 的幂为倍数扩充方形图集网格排布；
    /// 场景图集再把各节点图集块作为 block 打包成方形 power-of-two 图集并复合 UV 变换、输出确定性 metadata JSON。
    /// </summary>
    public static class BakerLightmapSceneLayout
    {
        const float BaryEpsilon = 1e-4f;
        public const int CellPadding = 1;

        sealed class InstancePlan
        {
            public int InstanceIndex;
            public int GeometryIndex;
            public BakerTransform Transform;
            public BakerTransform Inverse;
            public readonly List<int> Triangles = new List<int>();
            public float MinU = float.MaxValue;
            public float MinV = float.MaxValue;
            public float MaxU = float.MinValue;
            public float MaxV = float.MinValue;
            public int CellX;
            public int CellY;
            public int ContentMinX;
            public int ContentMinY;
            public int ContentSize;
            public float ContentOffsetX;
            public float ContentOffsetY;
            public float TexelsPerUv;
            public float ScaleU;
            public float ScaleV;
            public float BiasU;
            public float BiasV;
            public int TexelCount;
        }

        struct BlockPlacement
        {
            public int X;
            public int Y;
            public int W;
            public int H;
        }

        static bool IsFiniteUv(BakerVec2 uv)
        {
            return !float.IsNaN(uv.X) && !float.IsInfinity(uv.X) && !float.IsNaN(uv.Y) && !float.IsInfinity(uv.Y);
        }

        /// <summary>
        /// 按实例子集做节点图集光栅化：每实例一个 cell，UV bbox 等比缩放居中后光栅化到该 cell 内容区。
        /// 输出节点图集尺寸、各 cell 的 UV 仿射变换与按 Y 再 X 排序的 texel 列表（场景局部空间）。
        /// 缺少 UV/变换退化/AcceptShadow=false/UV 退化的实例被跳过；实例索引越界抛 ArgumentOutOfRangeException。
        /// </summary>
        public static List<BakerLightmapTexel> RasterizeNode(
            BakerScene scene,
            int nodeIndex,
            string nodeName,
            IReadOnlyList<int> instanceIndices,
            uint atlasSize,
            out BakerLightmapNodeLayout layout)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            if (instanceIndices == null)
                throw new ArgumentNullException(nameof(instanceIndices));
            new BakerLightmapDesc { Width = atlasSize, Height = atlasSize }.Validate();
            scene.Validate();

            layout = new BakerLightmapNodeLayout { Width = atlasSize, Height = atlasSize };
            var selected = new List<int>();
            var seen = new HashSet<int>();
            for (int i = 0; i < instanceIndices.Count; i++)
            {
                int idx = instanceIndices[i];
                if (idx < 0 || idx >= scene.Instances.Count)
                    throw new ArgumentOutOfRangeException(nameof(instanceIndices), $"Instance index {idx} out of range (instances={scene.Instances.Count})");
                if (seen.Add(idx))
                    selected.Add(idx);
            }

            var texels = new List<BakerLightmapTexel>();
            if (selected.Count == 0)
                return texels;

            var plans = BuildPlans(scene, selected);
            if (plans.Count == 0)
                return texels;

            int tile = (int)atlasSize;
            int colsNeeded = (int)Math.Ceiling(Math.Sqrt(plans.Count));
            int mult = 1;
            while (mult < colsNeeded)
                mult <<= 1;
            long sideLong = (long)tile * mult;
            if (sideLong > BakerLightmapDesc.MaxDimension)
                throw new InvalidOperationException($"Node lightmap atlas {sideLong}x{sideLong} exceeds max dimension {BakerLightmapDesc.MaxDimension}");
            int side = (int)sideLong;
            layout.Width = (uint)side;
            layout.Height = (uint)side;

            int pad = tile >= 4 ? CellPadding : 0;
            int contentSize = tile - pad * 2;
            int cols = mult;

            for (int i = 0; i < plans.Count; i++)
            {
                var plan = plans[i];
                plan.CellX = (i % cols) * tile;
                plan.CellY = (i / cols) * tile;
                plan.ContentMinX = plan.CellX + pad;
                plan.ContentMinY = plan.CellY + pad;
                plan.ContentSize = contentSize;
                float du = plan.MaxU - plan.MinU;
                float dv = plan.MaxV - plan.MinV;
                // 按 bbox 长边等比缩放，短边居中留白：保持 U/V texel 密度一致，避免非方形 bbox 被拉伸。
                float texelsPerUv = contentSize / Math.Max(du, dv);
                plan.TexelsPerUv = texelsPerUv;
                plan.ContentOffsetX = plan.ContentMinX + (contentSize - du * texelsPerUv) * 0.5f;
                plan.ContentOffsetY = plan.ContentMinY + (contentSize - dv * texelsPerUv) * 0.5f;
                plan.ScaleU = texelsPerUv / side;
                plan.ScaleV = texelsPerUv / side;
                plan.BiasU = plan.ContentOffsetX / side - plan.MinU * plan.ScaleU;
                plan.BiasV = plan.ContentOffsetY / side - plan.MinV * plan.ScaleV;

                layout.Cells.Add(new BakerLightmapCell
                {
                    NodeName = nodeName ?? string.Empty,
                    NodeIndex = nodeIndex,
                    InstanceIndex = plan.InstanceIndex,
                    GeometryIndex = plan.GeometryIndex,
                    CellX = (uint)plan.CellX,
                    CellY = (uint)plan.CellY,
                    CellW = (uint)tile,
                    CellH = (uint)tile,
                    AtlasWidth = (uint)side,
                    AtlasHeight = (uint)side,
                    UvMinU = plan.MinU,
                    UvMinV = plan.MinV,
                    UvMaxU = plan.MaxU,
                    UvMaxV = plan.MaxV,
                    UvScaleU = plan.ScaleU,
                    UvScaleV = plan.ScaleV,
                    UvBiasU = plan.BiasU,
                    UvBiasV = plan.BiasV,
                    TexelCount = 0,
                });
            }

            var covered = new bool[side * side];
            for (int i = 0; i < plans.Count; i++)
            {
                var plan = plans[i];
                var geo = scene.Geometries[plan.GeometryIndex];
                RasterizePlan(plan, geo, side, covered, texels);
                layout.Cells[i].TexelCount = plan.TexelCount;
            }

            texels.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return texels;
        }

        static List<InstancePlan> BuildPlans(BakerScene scene, List<int> selected)
        {
            var plans = new List<InstancePlan>();
            for (int s = 0; s < selected.Count; s++)
            {
                int instIdx = selected[s];
                var inst = scene.Instances[instIdx];
                if (!inst.AcceptShadow)
                    continue;
                int geoIdx = (int)inst.GeometryIndex;
                var geo = scene.Geometries[geoIdx];
                if (geo.UVs.Length == 0 || geo.UVs.Length != geo.Positions.Length)
                    continue;
                if (!inst.Transform.TryInvert(out var inverse))
                    continue;

                var plan = new InstancePlan
                {
                    InstanceIndex = instIdx,
                    GeometryIndex = geoIdx,
                    Transform = inst.Transform,
                    Inverse = inverse,
                };
                int triCount = geo.Indices.Length / 3;
                for (int tri = 0; tri < triCount; tri++)
                {
                    var i0 = (int)geo.Indices[tri * 3];
                    var i1 = (int)geo.Indices[tri * 3 + 1];
                    var i2 = (int)geo.Indices[tri * 3 + 2];
                    var uv0 = geo.UVs[i0];
                    var uv1 = geo.UVs[i1];
                    var uv2 = geo.UVs[i2];
                    if (!IsFiniteUv(uv0) || !IsFiniteUv(uv1) || !IsFiniteUv(uv2))
                        continue;
                    float e1x = uv1.X - uv0.X;
                    float e1y = uv1.Y - uv0.Y;
                    float e2x = uv2.X - uv0.X;
                    float e2y = uv2.Y - uv0.Y;
                    float det = e1x * e2y - e1y * e2x;
                    if (Math.Abs(det) < 1e-12f)
                        continue;
                    plan.Triangles.Add(tri);
                    plan.MinU = Math.Min(plan.MinU, Math.Min(uv0.X, Math.Min(uv1.X, uv2.X)));
                    plan.MaxU = Math.Max(plan.MaxU, Math.Max(uv0.X, Math.Max(uv1.X, uv2.X)));
                    plan.MinV = Math.Min(plan.MinV, Math.Min(uv0.Y, Math.Min(uv1.Y, uv2.Y)));
                    plan.MaxV = Math.Max(plan.MaxV, Math.Max(uv0.Y, Math.Max(uv1.Y, uv2.Y)));
                }
                if (plan.Triangles.Count == 0)
                    continue;
                double du = plan.MaxU - plan.MinU;
                double dv = plan.MaxV - plan.MinV;
                if (du <= 1e-9 || dv <= 1e-9)
                    continue;
                plans.Add(plan);
            }
            return plans;
        }

        static void RasterizePlan(InstancePlan plan, BakerGeometry geo, int side, bool[] covered, List<BakerLightmapTexel> texels)
        {
            bool hasNormals = geo.Normals.Length == geo.Positions.Length;
            int contentMaxX = plan.ContentMinX + plan.ContentSize - 1;
            int contentMaxY = plan.ContentMinY + plan.ContentSize - 1;

            for (int t = 0; t < plan.Triangles.Count; t++)
            {
                int tri = plan.Triangles[t];
                int i0 = (int)geo.Indices[tri * 3];
                int i1 = (int)geo.Indices[tri * 3 + 1];
                int i2 = (int)geo.Indices[tri * 3 + 2];
                var uv0 = geo.UVs[i0];
                var uv1 = geo.UVs[i1];
                var uv2 = geo.UVs[i2];

                float e1x = uv1.X - uv0.X;
                float e1y = uv1.Y - uv0.Y;
                float e2x = uv2.X - uv0.X;
                float e2y = uv2.Y - uv0.Y;
                float det = e1x * e2y - e1y * e2x;
                if (Math.Abs(det) < 1e-12f)
                    continue;
                float invDet = 1.0f / det;

                float minU = Math.Min(uv0.X, Math.Min(uv1.X, uv2.X));
                float maxU = Math.Max(uv0.X, Math.Max(uv1.X, uv2.X));
                float minV = Math.Min(uv0.Y, Math.Min(uv1.Y, uv2.Y));
                float maxV = Math.Max(uv0.Y, Math.Max(uv1.Y, uv2.Y));

                int minX = Math.Max(plan.ContentMinX, (int)Math.Floor(plan.ContentOffsetX + (minU - plan.MinU) * plan.TexelsPerUv - 0.5f));
                int maxX = Math.Min(contentMaxX, (int)Math.Ceiling(plan.ContentOffsetX + (maxU - plan.MinU) * plan.TexelsPerUv - 0.5f));
                int minY = Math.Max(plan.ContentMinY, (int)Math.Floor(plan.ContentOffsetY + (minV - plan.MinV) * plan.TexelsPerUv - 0.5f));
                int maxY = Math.Min(contentMaxY, (int)Math.Ceiling(plan.ContentOffsetY + (maxV - plan.MinV) * plan.TexelsPerUv - 0.5f));
                if (minX > maxX || minY > maxY)
                    continue;

                var p0 = geo.Positions[i0];
                var p1 = geo.Positions[i1];
                var p2 = geo.Positions[i2];
                var n0 = hasNormals ? geo.Normals[i0] : default;
                var n1 = hasNormals ? geo.Normals[i1] : default;
                var n2 = hasNormals ? geo.Normals[i2] : default;
                var faceNormal = BakerMath.Cross(BakerMath.Sub(p1, p0), BakerMath.Sub(p2, p0));

                for (int y = minY; y <= maxY; y++)
                {
                    float pv = plan.MinV + (y + 0.5f - plan.ContentOffsetY) / plan.TexelsPerUv;
                    for (int x = minX; x <= maxX; x++)
                    {
                        int linear = y * side + x;
                        if (covered[linear])
                            continue;
                        float pu = plan.MinU + (x + 0.5f - plan.ContentOffsetX) / plan.TexelsPerUv;
                        float dx = pu - uv0.X;
                        float dy = pv - uv0.Y;
                        float w1 = (dx * e2y - dy * e2x) * invDet;
                        float w2 = (e1x * dy - e1y * dx) * invDet;
                        float w0 = 1.0f - w1 - w2;
                        if (w0 < -BaryEpsilon || w1 < -BaryEpsilon || w2 < -BaryEpsilon)
                            continue;
                        // 边界外推时钳制回三角形内并归一化，避免采样点/法线飘出表面
                        if (w0 < 0.0f) w0 = 0.0f;
                        if (w1 < 0.0f) w1 = 0.0f;
                        if (w2 < 0.0f) w2 = 0.0f;
                        float sum = w0 + w1 + w2;
                        if (sum <= 0.0f)
                            continue;
                        float invSum = 1.0f / sum;
                        w0 *= invSum;
                        w1 *= invSum;
                        w2 *= invSum;

                        var localPos = new BakerVec3(
                            p0.X * w0 + p1.X * w1 + p2.X * w2,
                            p0.Y * w0 + p1.Y * w1 + p2.Y * w2,
                            p0.Z * w0 + p1.Z * w1 + p2.Z * w2);
                        var localNormal = hasNormals
                            ? new BakerVec3(
                                n0.X * w0 + n1.X * w1 + n2.X * w2,
                                n0.Y * w0 + n1.Y * w1 + n2.Y * w2,
                                n0.Z * w0 + n1.Z * w1 + n2.Z * w2)
                            : faceNormal;

                        var worldPos = plan.Transform.TransformPoint(localPos);
                        // 法线按逆转置变换（与 tracer 一致），再归一化
                        var worldNormal = new BakerVec3(
                            BakerMath.Dot(plan.Inverse.AxisX, localNormal),
                            BakerMath.Dot(plan.Inverse.AxisY, localNormal),
                            BakerMath.Dot(plan.Inverse.AxisZ, localNormal));
                        worldNormal = BakerMath.Normalize(worldNormal);
                        if (!BakerMath.IsFinite(worldPos) || BakerMath.LengthSq(worldNormal) <= 0.5f)
                            continue;

                        covered[linear] = true;
                        plan.TexelCount++;
                        texels.Add(new BakerLightmapTexel
                        {
                            X = (uint)x,
                            Y = (uint)y,
                            Position = worldPos,
                            Normal = worldNormal,
                        });
                    }
                }
            }
        }

        /// <summary>
        /// 把成功节点结果合成场景级图集：节点 RGB8 块 shelf 打包到方形 power-of-two 图集，
        /// 每节点 cell 的 UV 仿射变换与位置按块偏移/图集缩放复合，并生成确定性 metadata JSON。
        /// 没有成功节点时返回 null。
        /// </summary>
        public static BakerLightmapSceneAtlasResult BuildSceneAtlas(string sceneName, IReadOnlyList<BakerLightmapNodeResult> nodes)
        {
            if (nodes == null)
                throw new ArgumentNullException(nameof(nodes));

            var blockIndices = new List<int>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var nr = nodes[i];
                if (nr == null || !nr.Succeeded || nr.Rgb8 == null || nr.Width == 0 || nr.Height == 0)
                    continue;
                if ((long)nr.Width * nr.Height * 3 > nr.Rgb8.Length)
                    continue;
                blockIndices.Add(i);
            }
            if (blockIndices.Count == 0)
                return null;

            int maxDim = 0;
            for (int i = 0; i < blockIndices.Count; i++)
            {
                var nr = nodes[blockIndices[i]];
                maxDim = Math.Max(maxDim, (int)Math.Max(nr.Width, nr.Height));
            }
            int side = 1;
            while (side < maxDim)
                side <<= 1;
            BlockPlacement[] placements;
            while (true)
            {
                if (side > BakerLightmapDesc.MaxDimension)
                    throw new InvalidOperationException($"Scene lightmap atlas {side}x{side} exceeds max dimension {BakerLightmapDesc.MaxDimension}");
                if (TryPackBlocks(nodes, blockIndices, side, out placements))
                    break;
                side <<= 1;
            }

            var result = new BakerLightmapSceneAtlasResult
            {
                SceneName = sceneName ?? string.Empty,
                Width = (uint)side,
                Height = (uint)side,
                Rgb8 = new byte[side * side * 3],
            };

            for (int bi = 0; bi < blockIndices.Count; bi++)
            {
                int nodeIdx = blockIndices[bi];
                var nr = nodes[nodeIdx];
                var p = placements[nodeIdx];
                int nw = (int)nr.Width;
                int nh = (int)nr.Height;
                for (int y = 0; y < nh; y++)
                {
                    Array.Copy(nr.Rgb8, y * nw * 3, result.Rgb8, ((p.Y + y) * side + p.X) * 3, nw * 3);
                }
                if (nr.Cells == null)
                    continue;
                for (int ci = 0; ci < nr.Cells.Count; ci++)
                {
                    var src = nr.Cells[ci];
                    var cell = new BakerLightmapCell
                    {
                        NodeName = src.NodeName,
                        NodeIndex = src.NodeIndex,
                        InstanceIndex = src.InstanceIndex,
                        GeometryIndex = src.GeometryIndex,
                        CellX = (uint)(src.CellX + p.X),
                        CellY = (uint)(src.CellY + p.Y),
                        CellW = src.CellW,
                        CellH = src.CellH,
                        AtlasWidth = (uint)side,
                        AtlasHeight = (uint)side,
                        UvMinU = src.UvMinU,
                        UvMinV = src.UvMinV,
                        UvMaxU = src.UvMaxU,
                        UvMaxV = src.UvMaxV,
                        UvScaleU = src.UvScaleU * nw / side,
                        UvScaleV = src.UvScaleV * nh / side,
                        UvBiasU = (src.UvBiasU * nw + p.X) / side,
                        UvBiasV = (src.UvBiasV * nh + p.Y) / side,
                        Exposure = nr.Exposure,
                        TexelCount = src.TexelCount,
                    };
                    result.Cells.Add(cell);
                    result.TexelCount += src.TexelCount;
                }
            }
            result.MetaJson = BuildMetaJson(result);
            return result;
        }

        static bool TryPackBlocks(IReadOnlyList<BakerLightmapNodeResult> nodes, List<int> blockIndices, int side, out BlockPlacement[] placements)
        {
            placements = new BlockPlacement[nodes.Count];
            var order = new List<int>(blockIndices);
            order.Sort((a, b) =>
            {
                var na = nodes[a];
                var nb = nodes[b];
                if (na.Height != nb.Height)
                    return nb.Height.CompareTo(na.Height);
                if (na.Width != nb.Width)
                    return nb.Width.CompareTo(na.Width);
                return a.CompareTo(b);
            });
            int x = 0;
            int y = 0;
            int shelfHeight = 0;
            for (int i = 0; i < order.Count; i++)
            {
                var nr = nodes[order[i]];
                int w = (int)nr.Width;
                int h = (int)nr.Height;
                if (w > side || h > side)
                    return false;
                if (x + w > side)
                {
                    y += shelfHeight;
                    x = 0;
                    shelfHeight = 0;
                }
                if (y + h > side)
                    return false;
                placements[order[i]] = new BlockPlacement { X = x, Y = y, W = w, H = h };
                x += w;
                if (h > shelfHeight)
                    shelfHeight = h;
            }
            return true;
        }

        static string FormatFloat(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        static string BuildMetaJson(BakerLightmapSceneAtlasResult result)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"version\": 1,\n");
            sb.Append("  \"scene\": \"").Append(EscapeJson(result.SceneName)).Append("\",\n");
            sb.Append("  \"width\": ").Append(result.Width).Append(",\n");
            sb.Append("  \"height\": ").Append(result.Height).Append(",\n");
            sb.Append("  \"texelCount\": ").Append(result.TexelCount).Append(",\n");
            sb.Append("  \"cells\": [");
            if (result.Cells.Count > 0)
                sb.Append("\n");
            for (int i = 0; i < result.Cells.Count; i++)
            {
                var c = result.Cells[i];
                sb.Append("    {\n");
                sb.Append("      \"nodeName\": \"").Append(EscapeJson(c.NodeName)).Append("\",\n");
                sb.Append("      \"nodeIndex\": ").Append(c.NodeIndex).Append(",\n");
                sb.Append("      \"instanceIndex\": ").Append(c.InstanceIndex).Append(",\n");
                sb.Append("      \"geometryIndex\": ").Append(c.GeometryIndex).Append(",\n");
                sb.Append("      \"cellX\": ").Append(c.CellX).Append(",\n");
                sb.Append("      \"cellY\": ").Append(c.CellY).Append(",\n");
                sb.Append("      \"cellW\": ").Append(c.CellW).Append(",\n");
                sb.Append("      \"cellH\": ").Append(c.CellH).Append(",\n");
                sb.Append("      \"atlasWidth\": ").Append(c.AtlasWidth).Append(",\n");
                sb.Append("      \"atlasHeight\": ").Append(c.AtlasHeight).Append(",\n");
                sb.Append("      \"uvMinU\": ").Append(FormatFloat(c.UvMinU)).Append(",\n");
                sb.Append("      \"uvMinV\": ").Append(FormatFloat(c.UvMinV)).Append(",\n");
                sb.Append("      \"uvMaxU\": ").Append(FormatFloat(c.UvMaxU)).Append(",\n");
                sb.Append("      \"uvMaxV\": ").Append(FormatFloat(c.UvMaxV)).Append(",\n");
                sb.Append("      \"uvScaleU\": ").Append(FormatFloat(c.UvScaleU)).Append(",\n");
                sb.Append("      \"uvScaleV\": ").Append(FormatFloat(c.UvScaleV)).Append(",\n");
                sb.Append("      \"uvBiasU\": ").Append(FormatFloat(c.UvBiasU)).Append(",\n");
                sb.Append("      \"uvBiasV\": ").Append(FormatFloat(c.UvBiasV)).Append(",\n");
                sb.Append("      \"exposure\": ").Append(FormatFloat(c.Exposure)).Append(",\n");
                sb.Append("      \"texelCount\": ").Append(c.TexelCount).Append("\n");
                sb.Append("    }");
                if (i + 1 < result.Cells.Count)
                    sb.Append(",");
                sb.Append("\n");
            }
            if (result.Cells.Count > 0)
                sb.Append("  ");
            sb.Append("]\n");
            sb.Append("}\n");
            return sb.ToString();
        }
    }
}
