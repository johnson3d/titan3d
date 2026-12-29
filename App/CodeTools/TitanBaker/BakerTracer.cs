using System;
using System.Collections.Generic;

namespace EngineNS.Bricks.Bake.Worker
{
    internal struct BakerAabb
    {
        public BakerVec3 Min;
        public BakerVec3 Max;

        public void Expand(BakerVec3 p)
        {
            Min.X = Math.Min(Min.X, p.X);
            Min.Y = Math.Min(Min.Y, p.Y);
            Min.Z = Math.Min(Min.Z, p.Z);
            Max.X = Math.Max(Max.X, p.X);
            Max.Y = Math.Max(Max.Y, p.Y);
            Max.Z = Math.Max(Max.Z, p.Z);
        }
    }

    /// <summary>
    /// M0 参考 CPU 光追实现：每个实例持有局部空间 BVH（中位数划分 + 叶子桶），
    /// 射线经实例逆变换进入局部空间求交（仿射变换保持参数 t 不变），
    /// 命中后把位置/法线/UV 变换回场景空间。线序遍历，尚未接 Embree/DXR。
    /// </summary>
    public sealed class BakerTracer
    {
        const int LeafTriangleCount = 4;
        const float RayEpsilon = 1e-6f;
        const float DetEpsilon = 1e-12f;

        private struct BvhNode
        {
            public BakerAabb Bounds;
            public int Left;
            public int Right;
            public int Start;
            public int Count; // >0 表示叶子
        }

        private sealed class InstanceContext
        {
            public uint InstanceIndex;
            public uint GeometryIndex;
            public BakerGeometry Geometry;
            public BakerTransform Transform;
            public BakerTransform Inverse;
            public bool Invertible;
            public bool CastShadow;
            public BvhNode[] Nodes;
            public int[] TriangleOrder;
        }

        private readonly BakerScene mScene;
        private readonly List<InstanceContext> mInstances = new List<InstanceContext>();

        public BakerTracer(BakerScene scene)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            scene.Validate();
            mScene = scene;
            for (int i = 0; i < scene.Instances.Count; i++)
            {
                var inst = scene.Instances[i];
                var geo = scene.Geometries[(int)inst.GeometryIndex];
                var ctx = new InstanceContext
                {
                    InstanceIndex = (uint)i,
                    GeometryIndex = inst.GeometryIndex,
                    Geometry = geo,
                    Transform = inst.Transform,
                    CastShadow = inst.CastShadow,
                };
                ctx.Invertible = inst.Transform.TryInvert(out ctx.Inverse);
                if (ctx.Invertible && geo.TriangleCount > 0)
                    BuildBvh(ctx);
                else
                    ctx.Nodes = Array.Empty<BvhNode>();
                mInstances.Add(ctx);
            }
        }

        private static void BuildBvh(InstanceContext ctx)
        {
            var geo = ctx.Geometry;
            int triCount = geo.TriangleCount;
            var order = new int[triCount];
            var centroids = new BakerVec3[triCount];
            for (int i = 0; i < triCount; i++)
            {
                order[i] = i;
                var p0 = geo.Positions[geo.Indices[i * 3]];
                var p1 = geo.Positions[geo.Indices[i * 3 + 1]];
                var p2 = geo.Positions[geo.Indices[i * 3 + 2]];
                centroids[i] = new BakerVec3((p0.X + p1.X + p2.X) / 3.0f, (p0.Y + p1.Y + p2.Y) / 3.0f, (p0.Z + p1.Z + p2.Z) / 3.0f);
            }
            var nodes = new List<BvhNode>(triCount * 2);
            BuildRecursive(geo, nodes, order, centroids, 0, triCount);
            ctx.Nodes = nodes.ToArray();
            ctx.TriangleOrder = order;
        }

        private static int BuildRecursive(BakerGeometry geo, List<BvhNode> nodes, int[] order, BakerVec3[] centroids, int start, int count)
        {
            var node = new BvhNode
            {
                Bounds = new BakerAabb
                {
                    Min = new BakerVec3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity),
                    Max = new BakerVec3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity),
                },
            };
            BakerVec3 centroidMin = node.Bounds.Min;
            BakerVec3 centroidMax = node.Bounds.Max;
            for (int i = start; i < start + count; i++)
            {
                int tri = order[i];
                var p0 = geo.Positions[geo.Indices[tri * 3]];
                var p1 = geo.Positions[geo.Indices[tri * 3 + 1]];
                var p2 = geo.Positions[geo.Indices[tri * 3 + 2]];
                node.Bounds.Expand(p0);
                node.Bounds.Expand(p1);
                node.Bounds.Expand(p2);
                var c = centroids[tri];
                centroidMin.X = Math.Min(centroidMin.X, c.X);
                centroidMin.Y = Math.Min(centroidMin.Y, c.Y);
                centroidMin.Z = Math.Min(centroidMin.Z, c.Z);
                centroidMax.X = Math.Max(centroidMax.X, c.X);
                centroidMax.Y = Math.Max(centroidMax.Y, c.Y);
                centroidMax.Z = Math.Max(centroidMax.Z, c.Z);
            }

            int nodeIndex = nodes.Count;
            nodes.Add(node);

            if (count <= LeafTriangleCount)
            {
                node.Start = start;
                node.Count = count;
                nodes[nodeIndex] = node;
                return nodeIndex;
            }

            float ex = centroidMax.X - centroidMin.X;
            float ey = centroidMax.Y - centroidMin.Y;
            float ez = centroidMax.Z - centroidMin.Z;
            int axis = 0;
            float extent = ex;
            if (ey > extent) { axis = 1; extent = ey; }
            if (ez > extent) { axis = 2; }

            Array.Sort(order, start, count, Comparer<int>.Create((a, b) =>
            {
                float ca = Axis(centroids[a], axis);
                float cb = Axis(centroids[b], axis);
                return ca.CompareTo(cb);
            }));

            int mid = count / 2;
            int left = BuildRecursive(geo, nodes, order, centroids, start, mid);
            int right = BuildRecursive(geo, nodes, order, centroids, start + mid, count - mid);
            node.Start = 0;
            node.Count = 0;
            node.Left = left;
            node.Right = right;
            nodes[nodeIndex] = node;
            return nodeIndex;
        }

        private static float Axis(BakerVec3 v, int axis)
        {
            if (axis == 0)
                return v.X;
            if (axis == 1)
                return v.Y;
            return v.Z;
        }

        /// <summary>按请求任务类型分派求解：RayProbe 探针射线 / LightmapDirect 直接光 lightmap。</summary>
        public BakerBakeResult TraceAll(BakerBakeRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (request.TaskKind == EBakerTaskKind.RayProbe)
            {
                var result = BakerBakeResult.CreateFor(request);
                for (int i = 0; i < request.ProbeRays.Count; i++)
                    result.RayResults.Add(Intersect(request.ProbeRays[i]));
                return result;
            }
            if (request.TaskKind == EBakerTaskKind.LightmapDirect)
            {
                var solver = new BakerDirectLightSolver(mScene, this);
                return solver.Bake(request);
            }
            throw new NotSupportedException($"TitanBaker does not support task kind {request.TaskKind}");
        }

        /// <summary>
        /// 场景求交：默认命中全部实例（用于 RayProbe）；castShadowOnly=true 时只命中 CastShadow 实例（用于阴影射线）。
        /// </summary>
        public BakerRayResult Intersect(BakerProbeRay ray, bool castShadowOnly = false)
        {
            var best = new BakerRayResult
            {
                Hit = false,
                T = ray.TMax,
                InstanceIndex = uint.MaxValue,
                GeometryIndex = uint.MaxValue,
                TriangleIndex = uint.MaxValue,
            };
            float bestT = ray.TMax;
            for (int i = 0; i < mInstances.Count; i++)
            {
                var ctx = mInstances[i];
                if (castShadowOnly && !ctx.CastShadow)
                    continue;
                if (!ctx.Invertible || ctx.Nodes.Length == 0)
                    continue;

                var localOrigin = ctx.Inverse.TransformPoint(ray.Origin);
                var localDir = ctx.Inverse.TransformVector(ray.Direction);

                if (!IntersectBvh(ctx, localOrigin, localDir, ray.TMin, bestT,
                        out float t, out int tri, out float u, out float v))
                    continue;

                var geo = ctx.Geometry;
                uint i0 = geo.Indices[tri * 3];
                uint i1 = geo.Indices[tri * 3 + 1];
                uint i2 = geo.Indices[tri * 3 + 2];
                var p0 = geo.Positions[i0];
                var p1 = geo.Positions[i1];
                var p2 = geo.Positions[i2];

                BakerVec3 localNormal;
                if (geo.Normals.Length == geo.Positions.Length)
                {
                    var w = 1.0f - u - v;
                    localNormal = new BakerVec3(
                        geo.Normals[i0].X * w + geo.Normals[i1].X * u + geo.Normals[i2].X * v,
                        geo.Normals[i0].Y * w + geo.Normals[i1].Y * u + geo.Normals[i2].Y * v,
                        geo.Normals[i0].Z * w + geo.Normals[i1].Z * u + geo.Normals[i2].Z * v);
                }
                else
                {
                    localNormal = BakerMath.Cross(BakerMath.Sub(p1, p0), BakerMath.Sub(p2, p0));
                }

                // 法线按逆转置变换（即 M^-T * n，分量等于逆矩阵各列与局部法线的点积）
                var normal = new BakerVec3(
                    BakerMath.Dot(ctx.Inverse.AxisX, localNormal),
                    BakerMath.Dot(ctx.Inverse.AxisY, localNormal),
                    BakerMath.Dot(ctx.Inverse.AxisZ, localNormal));
                normal = BakerMath.Normalize(normal);
                if (BakerMath.Dot(normal, ray.Direction) > 0.0f)
                    normal = BakerMath.Mul(normal, -1.0f);

                BakerVec2 uv = new BakerVec2(0, 0);
                if (geo.UVs.Length == geo.Positions.Length)
                {
                    var w = 1.0f - u - v;
                    uv = new BakerVec2(
                        geo.UVs[i0].X * w + geo.UVs[i1].X * u + geo.UVs[i2].X * v,
                        geo.UVs[i0].Y * w + geo.UVs[i1].Y * u + geo.UVs[i2].Y * v);
                }

                bestT = t;
                best.Hit = true;
                best.T = t;
                best.InstanceIndex = ctx.InstanceIndex;
                best.GeometryIndex = ctx.GeometryIndex;
                best.TriangleIndex = (uint)tri;
                best.Position = BakerMath.AddScaled(ray.Origin, ray.Direction, t);
                best.Normal = normal;
                best.UV = uv;
            }
            return best;
        }

        /// <summary>阴影射线求交：只命中 CastShadow=true 的实例（AcceptShadow=false 的纯遮挡体仍可投射阴影）。</summary>
        public BakerRayResult IntersectShadow(BakerProbeRay ray)
        {
            return Intersect(ray, true);
        }

        private static bool IntersectBvh(InstanceContext ctx, BakerVec3 orig, BakerVec3 dir, float tMin, float tMax,
            out float outT, out int outTri, out float outU, out float outV)
        {
            outT = tMax;
            outTri = -1;
            outU = 0;
            outV = 0;
            float bestT = tMax;
            var nodes = ctx.Nodes;
            var geo = ctx.Geometry;
            Span<int> stack = stackalloc int[64];
            int sp = 0;
            stack[sp++] = 0;
            while (sp > 0)
            {
                int ni = stack[--sp];
                var node = nodes[ni];
                if (!IntersectAabb(node.Bounds, orig, dir, tMin, bestT))
                    continue;
                if (node.Count > 0)
                {
                    for (int i = node.Start; i < node.Start + node.Count; i++)
                    {
                        int tri = ctx.TriangleOrder[i];
                        var v0 = geo.Positions[geo.Indices[tri * 3]];
                        var v1 = geo.Positions[geo.Indices[tri * 3 + 1]];
                        var v2 = geo.Positions[geo.Indices[tri * 3 + 2]];
                        if (IntersectTriangle(orig, dir, v0, v1, v2, tMin, bestT, out float t, out float u, out float v))
                        {
                            bestT = t;
                            outT = t;
                            outTri = tri;
                            outU = u;
                            outV = v;
                        }
                    }
                }
                else
                {
                    if (sp + 2 <= stack.Length)
                    {
                        stack[sp++] = node.Left;
                        stack[sp++] = node.Right;
                    }
                }
            }
            return outTri >= 0;
        }

        private static bool IntersectAabb(BakerAabb box, BakerVec3 orig, BakerVec3 dir, float tMin, float tMax)
        {
            if (!Slab(orig.X, dir.X, box.Min.X, box.Max.X, ref tMin, ref tMax))
                return false;
            if (!Slab(orig.Y, dir.Y, box.Min.Y, box.Max.Y, ref tMin, ref tMax))
                return false;
            if (!Slab(orig.Z, dir.Z, box.Min.Z, box.Max.Z, ref tMin, ref tMax))
                return false;
            return tMin <= tMax;
        }

        private static bool Slab(float orig, float dir, float min, float max, ref float tMin, ref float tMax)
        {
            if (Math.Abs(dir) < 1e-20f)
                return orig >= min && orig <= max;
            float inv = 1.0f / dir;
            float t1 = (min - orig) * inv;
            float t2 = (max - orig) * inv;
            if (t1 > t2)
            {
                float tmp = t1;
                t1 = t2;
                t2 = tmp;
            }
            if (t1 > tMin)
                tMin = t1;
            if (t2 < tMax)
                tMax = t2;
            return tMin <= tMax;
        }

        /// <summary>Möller–Trumbore（双面）。u 对应 v1 权重，v 对应 v2 权重。</summary>
        private static bool IntersectTriangle(BakerVec3 orig, BakerVec3 dir, BakerVec3 v0, BakerVec3 v1, BakerVec3 v2,
            float tMin, float tMax, out float t, out float u, out float v)
        {
            t = 0;
            u = 0;
            v = 0;
            var e1 = BakerMath.Sub(v1, v0);
            var e2 = BakerMath.Sub(v2, v0);
            var pvec = BakerMath.Cross(dir, e2);
            float det = BakerMath.Dot(e1, pvec);
            if (Math.Abs(det) < DetEpsilon)
                return false;
            float invDet = 1.0f / det;
            var tvec = BakerMath.Sub(orig, v0);
            u = BakerMath.Dot(tvec, pvec) * invDet;
            if (u < -RayEpsilon || u > 1.0f + RayEpsilon)
                return false;
            var qvec = BakerMath.Cross(tvec, e1);
            v = BakerMath.Dot(dir, qvec) * invDet;
            if (v < -RayEpsilon || u + v > 1.0f + RayEpsilon)
                return false;
            t = BakerMath.Dot(e2, qvec) * invDet;
            return t >= tMin && t <= tMax;
        }
    }
}
