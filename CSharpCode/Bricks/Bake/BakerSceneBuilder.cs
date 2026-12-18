using System;
using System.Collections.Generic;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// 引擎侧构造 BakeScene 的辅助类：
    /// - 几何按内容去重（相同顶点/索引只导出一次）；
    /// - 以 WorldOriginOffset 为局部原点对实例与灯光重定心，避免大世界浮点精度损失。
    /// </summary>
    public sealed class BakerSceneBuilder
    {
        private readonly Dictionary<ulong, List<int>> mGeometryBuckets = new Dictionary<ulong, List<int>>();
        private readonly BakerScene mScene = new BakerScene();

        public BakerVec3 WorldOriginOffset
        {
            get => mScene.WorldOriginOffset;
            set => mScene.WorldOriginOffset = value;
        }

        public IReadOnlyList<BakerGeometry> Geometries => mScene.Geometries;
        public IReadOnlyList<BakerInstance> Instances => mScene.Instances;
        public IReadOnlyList<BakerLight> Lights => mScene.Lights;

        /// <summary>加入一份几何，默认按内容去重，返回几何索引。</summary>
        public uint AddGeometry(BakerGeometry geometry, bool dedupe = true)
        {
            if (geometry == null)
                throw new ArgumentNullException(nameof(geometry));
            geometry.Validate();
            if (dedupe)
            {
                ulong sig = geometry.ComputeSignature();
                if (mGeometryBuckets.TryGetValue(sig, out var candidates))
                {
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        int idx = candidates[i];
                        if (mScene.Geometries[idx].ContentEquals(geometry))
                            return (uint)idx;
                    }
                }
                int newIndex = mScene.Geometries.Count;
                mScene.Geometries.Add(geometry);
                if (!mGeometryBuckets.TryGetValue(sig, out var list))
                {
                    list = new List<int>();
                    mGeometryBuckets[sig] = list;
                }
                list.Add(newIndex);
                return (uint)newIndex;
            }
            mScene.Geometries.Add(geometry);
            return (uint)(mScene.Geometries.Count - 1);
        }

        /// <summary>加入实例，平移分量按 WorldOriginOffset 重定心后存入；castShadow/acceptShadow 透传节点阴影设置。</summary>
        public uint AddInstance(uint geometryIndex, BakerTransform transform, bool castShadow = true, bool acceptShadow = true)
        {
            if (geometryIndex >= (uint)mScene.Geometries.Count)
                throw new BakerFormatException($"AddInstance geometry index {geometryIndex} out of range (geometries={mScene.Geometries.Count})");
            mScene.Instances.Add(new BakerInstance
            {
                GeometryIndex = geometryIndex,
                Transform = transform.WithOriginOffset(mScene.WorldOriginOffset),
                CastShadow = castShadow,
                AcceptShadow = acceptShadow,
            });
            return (uint)(mScene.Instances.Count - 1);
        }

        /// <summary>加入灯光，点/聚光位置按 WorldOriginOffset 重定心。</summary>
        public int AddLight(BakerLight light)
        {
            if (light == null)
                throw new ArgumentNullException(nameof(light));
            var copy = new BakerLight
            {
                Kind = light.Kind,
                Position = BakerMath.Sub(light.Position, mScene.WorldOriginOffset),
                Direction = light.Direction,
                Color = light.Color,
                Intensity = light.Intensity,
                Range = light.Range,
                InnerConeCos = light.InnerConeCos,
                OuterConeCos = light.OuterConeCos,
                SourceRadius = light.SourceRadius,
            };
            mScene.Lights.Add(copy);
            return mScene.Lights.Count - 1;
        }

        public BakerScene Build(string sceneName)
        {
            mScene.Name = sceneName ?? string.Empty;
            mScene.Validate();
            return mScene;
        }
    }
}
