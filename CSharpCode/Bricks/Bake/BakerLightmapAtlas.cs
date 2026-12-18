using System;
using System.Collections.Generic;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// 引擎侧 lightmap atlas 采样器（纯 C#，不依赖引擎运行时）：
    /// 把场景实例的三角形按 UV0 光栅化到 W×H 图集，为每个被覆盖的 texel 生成采样位置与法线（场景局部空间）。
    /// 约定：texel (X,Y) 的采样 UV = ((X+0.5)/W, (Y+0.5)/H)，PNG 第 0 行对应 Y=0；
    ///       UV 重叠时先遍历到的三角形优先；缺少 UV0、变换退化或 AcceptShadow=false 的实例被跳过。
    /// </summary>
    public static class BakerLightmapAtlas
    {
        const float BaryEpsilon = 1e-4f;

        public static List<BakerLightmapTexel> Rasterize(BakerScene scene, uint width, uint height)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            new BakerLightmapDesc { Width = width, Height = height }.Validate();
            scene.Validate();

            int w = (int)width;
            int h = (int)height;
            var covered = new bool[w * h];
            var texels = new List<BakerLightmapTexel>();

            for (int instIdx = 0; instIdx < scene.Instances.Count; instIdx++)
            {
                var inst = scene.Instances[instIdx];
                if (!inst.AcceptShadow)
                    continue;
                var geo = scene.Geometries[(int)inst.GeometryIndex];
                if (geo.UVs.Length == 0 || geo.UVs.Length != geo.Positions.Length)
                    continue;
                if (!inst.Transform.TryInvert(out var inverse))
                    continue;

                int triCount = geo.Indices.Length / 3;
                for (int tri = 0; tri < triCount; tri++)
                {
                    uint i0 = geo.Indices[tri * 3];
                    uint i1 = geo.Indices[tri * 3 + 1];
                    uint i2 = geo.Indices[tri * 3 + 2];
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
                    int minX = Math.Max(0, (int)Math.Floor(minU * w - 0.5f));
                    int maxX = Math.Min(w - 1, (int)Math.Ceiling(maxU * w - 0.5f));
                    int minY = Math.Max(0, (int)Math.Floor(minV * h - 0.5f));
                    int maxY = Math.Min(h - 1, (int)Math.Ceiling(maxV * h - 0.5f));
                    if (minX > maxX || minY > maxY)
                        continue;

                    var p0 = geo.Positions[i0];
                    var p1 = geo.Positions[i1];
                    var p2 = geo.Positions[i2];
                    bool hasNormals = geo.Normals.Length == geo.Positions.Length;
                    var n0 = hasNormals ? geo.Normals[i0] : default;
                    var n1 = hasNormals ? geo.Normals[i1] : default;
                    var n2 = hasNormals ? geo.Normals[i2] : default;
                    var faceNormal = BakerMath.Cross(BakerMath.Sub(p1, p0), BakerMath.Sub(p2, p0));

                    for (int y = minY; y <= maxY; y++)
                    {
                        float pv = (y + 0.5f) / h;
                        for (int x = minX; x <= maxX; x++)
                        {
                            int linear = y * w + x;
                            if (covered[linear])
                                continue;
                            float pu = (x + 0.5f) / w;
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

                            var worldPos = inst.Transform.TransformPoint(localPos);
                            // 法线按逆转置变换（与 tracer 一致），再归一化
                            var worldNormal = new BakerVec3(
                                BakerMath.Dot(inverse.AxisX, localNormal),
                                BakerMath.Dot(inverse.AxisY, localNormal),
                                BakerMath.Dot(inverse.AxisZ, localNormal));
                            worldNormal = BakerMath.Normalize(worldNormal);
                            if (!BakerMath.IsFinite(worldPos) || BakerMath.LengthSq(worldNormal) <= 0.5f)
                                continue;

                            covered[linear] = true;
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

            // 按图集行优先排序，保证 worker 请求与结果顺序稳定
            texels.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return texels;
        }

        const int ChartPadding = 2;

        sealed class Chart
        {
            public int InstanceIndex;
            public int GeometryIndex;
            public BakerTransform Transform;
            public BakerTransform Inverse;
            public List<int> Triangles;
            public float MinU;
            public float MinV;
            public float MaxU;
            public float MaxV;
            public int Px;
            public int Py;
            public int Pw;
            public int Ph;
        }

        struct PackEntry
        {
            public int ChartIndex;
            public int Pw;
            public int Ph;
        }

        struct PackRect
        {
            public int X;
            public int Y;
            public int W;
            public int H;
        }

        /// <summary>
        /// 按实例子集做 lightmap 图集光栅化（自动 UV chart 拆分 + 打包）：
        /// 按顶点索引连通性把每个实例的 UV0 拆成独立 chart，统一缩放并 shelf packing 到 W×H 图集，
        /// 解决多实例/多面共享 [0,1]² 时的重叠覆盖问题。返回按 Y 再 X 排序的 texel 列表（场景局部空间）。
        /// </summary>
        public static List<BakerLightmapTexel> RasterizeNode(BakerScene scene, IReadOnlyList<int> instanceIndices, uint width, uint height)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            if (instanceIndices == null)
                throw new ArgumentNullException(nameof(instanceIndices));
            new BakerLightmapDesc { Width = width, Height = height }.Validate();
            scene.Validate();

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

            var charts = BuildCharts(scene, selected);
            if (charts.Count == 0)
                return texels;

            int w = (int)width;
            int h = (int)height;
            if (!PackCharts(charts, w, h, out double scale))
                return texels;

            var covered = new bool[w * h];
            for (int c = 0; c < charts.Count; c++)
            {
                var geo = scene.Geometries[charts[c].GeometryIndex];
                RasterizeChart(charts[c], geo, w, h, scale, covered, texels);
            }

            texels.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return texels;
        }

        static bool IsFiniteUv(BakerVec2 uv)
        {
            return !float.IsNaN(uv.X) && !float.IsInfinity(uv.X) && !float.IsNaN(uv.Y) && !float.IsInfinity(uv.Y);
        }

        static List<Chart> BuildCharts(BakerScene scene, List<int> selected)
        {
            var charts = new List<Chart>();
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

                int vertexCount = geo.Positions.Length;
                var parent = new int[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                    parent[i] = i;
                int Find(int x)
                {
                    while (parent[x] != x)
                    {
                        parent[x] = parent[parent[x]];
                        x = parent[x];
                    }
                    return x;
                }
                void Union(int a, int b)
                {
                    int ra = Find(a);
                    int rb = Find(b);
                    if (ra != rb)
                        parent[rb] = ra;
                }

                int triCount = geo.Indices.Length / 3;
                var validTriangles = new List<int>(triCount);
                for (int tri = 0; tri < triCount; tri++)
                {
                    int i0 = (int)geo.Indices[tri * 3];
                    int i1 = (int)geo.Indices[tri * 3 + 1];
                    int i2 = (int)geo.Indices[tri * 3 + 2];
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
                    validTriangles.Add(tri);
                    Union(i0, i1);
                    Union(i0, i2);
                }
                if (validTriangles.Count == 0)
                    continue;

                var byRoot = new Dictionary<int, Chart>();
                var chartOrder = new List<Chart>();
                for (int t = 0; t < validTriangles.Count; t++)
                {
                    int tri = validTriangles[t];
                    int i0 = (int)geo.Indices[tri * 3];
                    int root = Find(i0);
                    if (!byRoot.TryGetValue(root, out var chart))
                    {
                        chart = new Chart
                        {
                            InstanceIndex = instIdx,
                            GeometryIndex = geoIdx,
                            Transform = inst.Transform,
                            Inverse = inverse,
                            Triangles = new List<int>(),
                            MinU = float.MaxValue,
                            MinV = float.MaxValue,
                            MaxU = float.MinValue,
                            MaxV = float.MinValue,
                        };
                        byRoot.Add(root, chart);
                        chartOrder.Add(chart);
                    }
                    chart.Triangles.Add(tri);
                    var uv0 = geo.UVs[i0];
                    var uv1 = geo.UVs[(int)geo.Indices[tri * 3 + 1]];
                    var uv2 = geo.UVs[(int)geo.Indices[tri * 3 + 2]];
                    chart.MinU = Math.Min(chart.MinU, Math.Min(uv0.X, Math.Min(uv1.X, uv2.X)));
                    chart.MaxU = Math.Max(chart.MaxU, Math.Max(uv0.X, Math.Max(uv1.X, uv2.X)));
                    chart.MinV = Math.Min(chart.MinV, Math.Min(uv0.Y, Math.Min(uv1.Y, uv2.Y)));
                    chart.MaxV = Math.Max(chart.MaxV, Math.Max(uv0.Y, Math.Max(uv1.Y, uv2.Y)));
                }

                for (int c = 0; c < chartOrder.Count; c++)
                {
                    var chart = chartOrder[c];
                    double du = chart.MaxU - chart.MinU;
                    double dv = chart.MaxV - chart.MinV;
                    if (du <= 1e-9 || dv <= 1e-9)
                        continue;
                    charts.Add(chart);
                }
            }
            return charts;
        }

        static bool PackCharts(List<Chart> charts, int width, int height, out double scale)
        {
            scale = 0.0;
            // 极小图集（<4*padding）时缩小 padding，避免完全无法打包
            int pad = Math.Min(ChartPadding, Math.Min(width, height) / 4);
            int usableW = width - pad * 2;
            int usableH = height - pad * 2;
            if (usableW <= 0 || usableH <= 0)
                return false;

            double maxScale = double.MaxValue;
            for (int i = 0; i < charts.Count; i++)
            {
                double du = charts[i].MaxU - charts[i].MinU;
                double dv = charts[i].MaxV - charts[i].MinV;
                maxScale = Math.Min(maxScale, Math.Min(usableW / du, usableH / dv));
            }
            if (maxScale <= 0.0)
                return false;

            PackRect[] best = null;
            double lo = 0.0;
            double hi = maxScale;
            for (int iter = 0; iter < 48; iter++)
            {
                double mid = (lo + hi) * 0.5;
                if (TryPack(charts, width, height, pad, mid, out var layout))
                {
                    lo = mid;
                    best = layout;
                }
                else
                {
                    hi = mid;
                }
            }
            if (best == null || lo <= 0.0)
                return false;
            for (int i = 0; i < charts.Count; i++)
            {
                charts[i].Px = best[i].X;
                charts[i].Py = best[i].Y;
                charts[i].Pw = best[i].W;
                charts[i].Ph = best[i].H;
            }
            scale = lo;
            return true;
        }

        static bool TryPack(List<Chart> charts, int width, int height, int pad, double scale, out PackRect[] layout)
        {
            int n = charts.Count;
            layout = null;
            var entries = new PackEntry[n];
            for (int i = 0; i < n; i++)
            {
                double du = charts[i].MaxU - charts[i].MinU;
                double dv = charts[i].MaxV - charts[i].MinV;
                int pw = Math.Max(1, (int)Math.Ceiling(du * scale));
                int ph = Math.Max(1, (int)Math.Ceiling(dv * scale));
                if (pw + pad * 2 > width || ph + pad * 2 > height)
                    return false;
                entries[i] = new PackEntry { ChartIndex = i, Pw = pw, Ph = ph };
            }
            Array.Sort(entries, (a, b) =>
            {
                if (a.Ph != b.Ph)
                    return b.Ph.CompareTo(a.Ph);
                if (a.Pw != b.Pw)
                    return b.Pw.CompareTo(a.Pw);
                return a.ChartIndex.CompareTo(b.ChartIndex);
            });

            var rects = new PackRect[n];
            int x = pad;
            int y = pad;
            int shelfHeight = 0;
            for (int i = 0; i < n; i++)
            {
                var e = entries[i];
                if (x + e.Pw + pad > width)
                {
                    y += shelfHeight + pad;
                    x = pad;
                    shelfHeight = 0;
                }
                if (y + e.Ph + pad > height)
                    return false;
                rects[e.ChartIndex] = new PackRect { X = x, Y = y, W = e.Pw, H = e.Ph };
                x += e.Pw + pad;
                if (e.Ph > shelfHeight)
                    shelfHeight = e.Ph;
            }
            layout = rects;
            return true;
        }

        static void RasterizeChart(Chart chart, BakerGeometry geo, int w, int h, double scale, bool[] covered, List<BakerLightmapTexel> texels)
        {
            bool hasNormals = geo.Normals.Length == geo.Positions.Length;
            int chartMaxX = chart.Px + chart.Pw - 1;
            int chartMaxY = chart.Py + chart.Ph - 1;

            for (int t = 0; t < chart.Triangles.Count; t++)
            {
                int tri = chart.Triangles[t];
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

                int minX = Math.Max(chart.Px, chart.Px + (int)Math.Floor((minU - chart.MinU) * scale - 0.5));
                int maxX = Math.Min(chartMaxX, chart.Px + (int)Math.Ceiling((maxU - chart.MinU) * scale - 0.5));
                int minY = Math.Max(chart.Py, chart.Py + (int)Math.Floor((minV - chart.MinV) * scale - 0.5));
                int maxY = Math.Min(chartMaxY, chart.Py + (int)Math.Ceiling((maxV - chart.MinV) * scale - 0.5));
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
                    float pv = (float)(chart.MinV + (y + 0.5 - chart.Py) / scale);
                    for (int x = minX; x <= maxX; x++)
                    {
                        int linear = y * w + x;
                        if (covered[linear])
                            continue;
                        float pu = (float)(chart.MinU + (x + 0.5 - chart.Px) / scale);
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

                        var worldPos = chart.Transform.TransformPoint(localPos);
                        // 法线按逆转置变换（与 tracer 一致），再归一化
                        var worldNormal = new BakerVec3(
                            BakerMath.Dot(chart.Inverse.AxisX, localNormal),
                            BakerMath.Dot(chart.Inverse.AxisY, localNormal),
                            BakerMath.Dot(chart.Inverse.AxisZ, localNormal));
                        worldNormal = BakerMath.Normalize(worldNormal);
                        if (!BakerMath.IsFinite(worldPos) || BakerMath.LengthSq(worldNormal) <= 0.5f)
                            continue;

                        covered[linear] = true;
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
    }
}
