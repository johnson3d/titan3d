using System;
using System.Collections.Generic;

namespace EngineNS.Bricks.Bake
{
    /// <summary>契约内基础向量运算（不依赖引擎 Math 类型）。</summary>
    public static class BakerMath
    {
        public static BakerVec3 Add(BakerVec3 a, BakerVec3 b) => new BakerVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static BakerVec3 Sub(BakerVec3 a, BakerVec3 b) => new BakerVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static BakerVec3 Mul(BakerVec3 a, float s) => new BakerVec3(a.X * s, a.Y * s, a.Z * s);
        public static BakerVec3 AddScaled(BakerVec3 a, BakerVec3 b, float s) => new BakerVec3(a.X + b.X * s, a.Y + b.Y * s, a.Z + b.Z * s);
        public static float Dot(BakerVec3 a, BakerVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static BakerVec3 Cross(BakerVec3 a, BakerVec3 b)
            => new BakerVec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static float LengthSq(BakerVec3 a) => Dot(a, a);
        public static float Length(BakerVec3 a) => (float)Math.Sqrt(Dot(a, a));

        public static BakerVec3 Normalize(BakerVec3 a)
        {
            float len = Length(a);
            if (len <= 1e-20f)
                return new BakerVec3(0, 0, 0);
            float inv = 1.0f / len;
            return new BakerVec3(a.X * inv, a.Y * inv, a.Z * inv);
        }

        public static bool IsFinite(BakerVec3 v)
            => !float.IsNaN(v.X) && !float.IsInfinity(v.X)
            && !float.IsNaN(v.Y) && !float.IsInfinity(v.Y)
            && !float.IsNaN(v.Z) && !float.IsInfinity(v.Z);
    }

    /// <summary>
    /// 仿射变换：point = Origin + x*AxisX + y*AxisY + z*AxisZ。
    /// 列向量为三个基轴，支持旋转/缩放/平移。
    /// </summary>
    public struct BakerTransform
    {
        public BakerVec3 AxisX;
        public BakerVec3 AxisY;
        public BakerVec3 AxisZ;
        public BakerVec3 Origin;

        public BakerTransform(BakerVec3 axisX, BakerVec3 axisY, BakerVec3 axisZ, BakerVec3 origin)
        {
            AxisX = axisX;
            AxisY = axisY;
            AxisZ = axisZ;
            Origin = origin;
        }

        public static BakerTransform Identity => new BakerTransform(
            new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1), new BakerVec3(0, 0, 0));

        public BakerVec3 TransformPoint(BakerVec3 p)
        {
            return new BakerVec3(
                Origin.X + p.X * AxisX.X + p.Y * AxisY.X + p.Z * AxisZ.X,
                Origin.Y + p.X * AxisX.Y + p.Y * AxisY.Y + p.Z * AxisZ.Y,
                Origin.Z + p.X * AxisX.Z + p.Y * AxisY.Z + p.Z * AxisZ.Z);
        }

        public BakerVec3 TransformVector(BakerVec3 v)
        {
            return new BakerVec3(
                v.X * AxisX.X + v.Y * AxisY.X + v.Z * AxisZ.X,
                v.X * AxisX.Y + v.Y * AxisY.Y + v.Z * AxisZ.Y,
                v.X * AxisX.Z + v.Y * AxisY.Z + v.Z * AxisZ.Z);
        }

        public BakerTransform WithOriginOffset(BakerVec3 offset)
        {
            return new BakerTransform(AxisX, AxisY, AxisZ, BakerMath.Sub(Origin, offset));
        }

        public float Determinant => BakerMath.Dot(AxisX, BakerMath.Cross(AxisY, AxisZ));

        /// <summary>求逆变换；退化矩阵返回 false。</summary>
        public bool TryInvert(out BakerTransform inverse)
        {
            float det = Determinant;
            if (Math.Abs(det) <= 1e-20f)
            {
                inverse = Identity;
                return false;
            }
            // 行向量为 AxisX/AxisY/AxisZ（逻辑上的列），逆矩阵的行 = 原矩阵列的叉积 / det
            var c0 = BakerMath.Cross(AxisY, AxisZ);
            var c1 = BakerMath.Cross(AxisZ, AxisX);
            var c2 = BakerMath.Cross(AxisX, AxisY);
            float invDet = 1.0f / det;
            var invAxisX = new BakerVec3(c0.X * invDet, c1.X * invDet, c2.X * invDet);
            var invAxisY = new BakerVec3(c0.Y * invDet, c1.Y * invDet, c2.Y * invDet);
            var invAxisZ = new BakerVec3(c0.Z * invDet, c1.Z * invDet, c2.Z * invDet);
            var invOrigin = BakerMath.Mul(new BakerVec3(
                BakerMath.Dot(c0, Origin),
                BakerMath.Dot(c1, Origin),
                BakerMath.Dot(c2, Origin)), -invDet);
            inverse = new BakerTransform(invAxisX, invAxisY, invAxisZ, invOrigin);
            return true;
        }
    }

    /// <summary>场景中的一份网格数据（顶点 + 索引三角形列表）。</summary>
    public sealed class BakerGeometry
    {
        public string Name = string.Empty;
        public BakerVec3[] Positions = Array.Empty<BakerVec3>();
        public BakerVec3[] Normals = Array.Empty<BakerVec3>();
        public BakerVec2[] UVs = Array.Empty<BakerVec2>();
        public uint[] Indices = Array.Empty<uint>();

        public int VertexCount => Positions.Length;
        public int TriangleCount => Indices.Length / 3;

        /// <summary>数据合法性检查，非法抛 BakerFormatException。</summary>
        public void Validate()
        {
            if (Indices.Length % 3 != 0)
                throw new BakerFormatException($"Geometry '{Name}' index count {Indices.Length} is not a multiple of 3");
            if (Normals.Length != 0 && Normals.Length != Positions.Length)
                throw new BakerFormatException($"Geometry '{Name}' normal count {Normals.Length} != vertex count {Positions.Length}");
            if (UVs.Length != 0 && UVs.Length != Positions.Length)
                throw new BakerFormatException($"Geometry '{Name}' uv count {UVs.Length} != vertex count {Positions.Length}");
            for (int i = 0; i < Indices.Length; i++)
            {
                if (Indices[i] >= (uint)Positions.Length)
                    throw new BakerFormatException($"Geometry '{Name}' index {Indices[i]} out of range (vertices={Positions.Length})");
            }
        }

        /// <summary>用于几何去重的 64 位签名（不含 Name）。</summary>
        public ulong ComputeSignature()
        {
            ulong h = 1469598103934665603UL;
            void Mix(uint v)
            {
                h ^= v;
                h *= 1099511628211UL;
            }
            Mix((uint)Positions.Length);
            Mix((uint)Normals.Length);
            Mix((uint)UVs.Length);
            Mix((uint)Indices.Length);
            for (int i = 0; i < Positions.Length; i++)
            {
                Mix((uint)BitConverter.SingleToInt32Bits(Positions[i].X));
                Mix((uint)BitConverter.SingleToInt32Bits(Positions[i].Y));
                Mix((uint)BitConverter.SingleToInt32Bits(Positions[i].Z));
            }
            for (int i = 0; i < Normals.Length; i++)
            {
                Mix((uint)BitConverter.SingleToInt32Bits(Normals[i].X));
                Mix((uint)BitConverter.SingleToInt32Bits(Normals[i].Y));
                Mix((uint)BitConverter.SingleToInt32Bits(Normals[i].Z));
            }
            for (int i = 0; i < UVs.Length; i++)
            {
                Mix((uint)BitConverter.SingleToInt32Bits(UVs[i].X));
                Mix((uint)BitConverter.SingleToInt32Bits(UVs[i].Y));
            }
            for (int i = 0; i < Indices.Length; i++)
                Mix(Indices[i]);
            return h;
        }

        public bool ContentEquals(BakerGeometry other)
        {
            if (other == null)
                return false;
            if (Positions.Length != other.Positions.Length ||
                Normals.Length != other.Normals.Length ||
                UVs.Length != other.UVs.Length ||
                Indices.Length != other.Indices.Length)
                return false;
            for (int i = 0; i < Positions.Length; i++)
            {
                if (Positions[i].X != other.Positions[i].X ||
                    Positions[i].Y != other.Positions[i].Y ||
                    Positions[i].Z != other.Positions[i].Z)
                    return false;
            }
            for (int i = 0; i < Normals.Length; i++)
            {
                if (Normals[i].X != other.Normals[i].X ||
                    Normals[i].Y != other.Normals[i].Y ||
                    Normals[i].Z != other.Normals[i].Z)
                    return false;
            }
            for (int i = 0; i < UVs.Length; i++)
            {
                if (UVs[i].X != other.UVs[i].X || UVs[i].Y != other.UVs[i].Y)
                    return false;
            }
            for (int i = 0; i < Indices.Length; i++)
            {
                if (Indices[i] != other.Indices[i])
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 场景实例：几何引用 + 变换 + 阴影参与标志。
    /// 显式无参构造把 CastShadow/AcceptShadow 默认设为 true，兼容直接 new 构造的测试与调用方；
    /// default(BakerInstance) 仍为全零。
    /// </summary>
    public struct BakerInstance
    {
        public uint GeometryIndex;
        public BakerTransform Transform;
        public bool CastShadow;
        public bool AcceptShadow;

        public BakerInstance()
        {
            GeometryIndex = 0;
            Transform = default;
            CastShadow = true;
            AcceptShadow = true;
        }
    }

    public sealed class BakerLight
    {
        public EBakerLightKind Kind = EBakerLightKind.Directional;
        public BakerVec3 Position;
        public BakerVec3 Direction = new BakerVec3(0, 0, -1);
        public BakerVec3 Color = new BakerVec3(1, 1, 1);
        public float Intensity = 1.0f;
        public float Range = 0.0f;       // Point/Spot：衰减半径；Directional 忽略
        public float InnerConeCos = 1.0f; // Spot
        public float OuterConeCos = -1.0f;
        public float SourceRadius = 0.0f;
    }

    /// <summary>导出的场景快照（坐标以 WorldOriginOffset 为局部原点，避免大世界浮点精度损失）。</summary>
    public sealed class BakerScene
    {
        public string Name = string.Empty;
        public BakerVec3 WorldOriginOffset = new BakerVec3(0, 0, 0);
        public readonly List<BakerGeometry> Geometries = new List<BakerGeometry>();
        public readonly List<BakerInstance> Instances = new List<BakerInstance>();
        public readonly List<BakerLight> Lights = new List<BakerLight>();

        public void Validate()
        {
            for (int i = 0; i < Geometries.Count; i++)
                Geometries[i].Validate();
            for (int i = 0; i < Instances.Count; i++)
            {
                if (Instances[i].GeometryIndex >= (uint)Geometries.Count)
                    throw new BakerFormatException($"Instance {i} references geometry {Instances[i].GeometryIndex} out of range (geometries={Geometries.Count})");
            }
        }
    }

    /// <summary>一条待求交的探针射线，方向应为单位向量。</summary>
    public struct BakerProbeRay
    {
        public BakerVec3 Origin;
        public BakerVec3 Direction;
        public float TMin;
        public float TMax;

        public BakerProbeRay(BakerVec3 origin, BakerVec3 direction, float tMin = 0.0f, float tMax = 1e30f)
        {
            Origin = origin;
            Direction = direction;
            TMin = tMin;
            TMax = tMax;
        }
    }

    /// <summary>lightmap 图集参数（仅 LightmapDirect 任务使用）。</summary>
    public sealed class BakerLightmapDesc
    {
        public const uint MaxDimension = 8192;
        public uint Width = 0;
        public uint Height = 0;
        public float RayBias = 1e-3f; // 阴影射线起点沿法线偏移，避免自相交

        public void Validate()
        {
            if (Width == 0 || Height == 0 || Width > MaxDimension || Height > MaxDimension)
                throw new BakerFormatException($"Invalid lightmap size {Width}x{Height}");
            if (float.IsNaN(RayBias) || float.IsInfinity(RayBias) || RayBias < 0.0f)
                throw new BakerFormatException($"Invalid lightmap ray bias {RayBias}");
        }
    }

    /// <summary>一个 lightmap texel 的采样信息：图集坐标 + 采样点/法线（与场景同局部空间）。</summary>
    public struct BakerLightmapTexel
    {
        public uint X;
        public uint Y;
        public BakerVec3 Position;
        public BakerVec3 Normal;
    }

    /// <summary>一个 lightmap texel 的辐照度结果（float RGB，已含余弦项）。</summary>
    public struct BakerLightmapIrradiance
    {
        public uint X;
        public uint Y;
        public BakerVec3 Irradiance;
    }

    /// <summary>烘焙任务请求（当前支持 RayProbe 探针射线与 LightmapDirect 直接光 lightmap）。</summary>
    public sealed class BakerBakeRequest
    {
        public string JobName = string.Empty;
        public EBakerTaskKind TaskKind = EBakerTaskKind.RayProbe;
        public uint Seed = 0;
        public readonly List<BakerProbeRay> ProbeRays = new List<BakerProbeRay>();
        public BakerLightmapDesc Lightmap = new BakerLightmapDesc();
        public readonly List<BakerLightmapTexel> LightmapTexels = new List<BakerLightmapTexel>();

        /// <summary>数据合法性检查，非法抛 BakerFormatException。</summary>
        public void Validate()
        {
            if (TaskKind != EBakerTaskKind.LightmapDirect)
                return;
            if (Lightmap == null)
                throw new BakerFormatException("LightmapDirect request missing lightmap desc");
            Lightmap.Validate();
            for (int i = 0; i < LightmapTexels.Count; i++)
            {
                var t = LightmapTexels[i];
                if (t.X >= Lightmap.Width || t.Y >= Lightmap.Height)
                    throw new BakerFormatException($"Lightmap texel {i} ({t.X},{t.Y}) out of atlas {Lightmap.Width}x{Lightmap.Height}");
                if (!BakerMath.IsFinite(t.Position) || !BakerMath.IsFinite(t.Normal))
                    throw new BakerFormatException($"Lightmap texel {i} has non-finite position/normal");
            }
        }
    }

    public struct BakerRayResult
    {
        public bool Hit;
        public float T;
        public uint InstanceIndex;
        public uint GeometryIndex;
        public uint TriangleIndex;
        public BakerVec3 Position;
        public BakerVec3 Normal;
        public BakerVec2 UV;
    }

    public sealed class BakerBakeResult
    {
        public string JobName = string.Empty;
        public EBakerTaskKind TaskKind = EBakerTaskKind.RayProbe;
        public uint Seed = 0;
        public readonly List<BakerRayResult> RayResults = new List<BakerRayResult>();
        public readonly List<BakerLightmapIrradiance> LightmapResults = new List<BakerLightmapIrradiance>();

        public static BakerBakeResult CreateFor(BakerBakeRequest request)
        {
            return new BakerBakeResult
            {
                JobName = request.JobName,
                TaskKind = request.TaskKind,
                Seed = request.Seed,
            };
        }
    }
}
