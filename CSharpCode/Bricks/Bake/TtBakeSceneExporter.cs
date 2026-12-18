using System;
using System.Collections.Generic;
using EngineNS.GamePlay;
using EngineNS.GamePlay.Scene;
using EngineNS.Graphics.Mesh;
using EngineNS.NxRHI;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// 引擎场景 -> BakerScene 导出器。
    /// 纯转换函数（变换/灯光/原始网格数据）不依赖引擎运行时，可独立单测；
    /// Export 负责遍历 TtScene 节点树，经 BakerSceneBuilder 做几何去重与重定心。
    /// 节点样式语义：编辑器隐藏/Transient/SelfInvisible/祖先 ChildrenInvisible 不导出；
    /// 网格节点 IsCastShadow/IsAcceptShadow 透传到实例，仅 IsAcceptShadow=true 的节点作为 lightmap 目标；
    /// 材质 flags 留到 M2 材质通道化阶段，M0 只导出几何与光源。
    /// </summary>
    public static class TtBakeSceneExporter
    {
        #region 纯转换（可单测）
        public static BakerVec3 ToBakerVec3(Vector3 v)
        {
            return new BakerVec3(v.X, v.Y, v.Z);
        }

        public static BakerVec3 ToBakerVec3(DVector3 v)
        {
            return new BakerVec3((float)v.X, (float)v.Y, (float)v.Z);
        }

        public static BakerVec2 ToBakerVec2(Vector2 v)
        {
            return new BakerVec2(v.X, v.Y);
        }

        /// <summary>
        /// FTransform -> BakerTransform。
        /// 与 FTransform.TransformPosition 语义一致：point = position + quat * (scale * local)。
        /// </summary>
        public static BakerTransform ToBakerTransform(in FTransform transform)
        {
            return ToBakerTransform(in transform.mPosition, in transform.mScale, in transform.mQuat);
        }

        public static BakerTransform ToBakerTransform(in DVector3 position, in Vector3 scale, in Quaternion quat)
        {
            var localX = new Vector3(scale.X, 0.0f, 0.0f);
            var localY = new Vector3(0.0f, scale.Y, 0.0f);
            var localZ = new Vector3(0.0f, 0.0f, scale.Z);
            var axisX = Quaternion.RotateVector3(in quat, in localX);
            var axisY = Quaternion.RotateVector3(in quat, in localY);
            var axisZ = Quaternion.RotateVector3(in quat, in localZ);
            return new BakerTransform(ToBakerVec3(axisX), ToBakerVec3(axisY), ToBakerVec3(axisZ), ToBakerVec3(position));
        }

        public static float ConeAngleToCos(float degrees)
        {
            return (float)Math.Cos(degrees * Math.PI / 180.0);
        }

        public static BakerLight CreatePointLight(in DVector3 position, Vector3 color, float intensity, float radius, float sourceRadius = 0.0f)
        {
            return new BakerLight
            {
                Kind = EBakerLightKind.Point,
                Position = ToBakerVec3(position),
                Direction = new BakerVec3(0.0f, 0.0f, -1.0f),
                Color = ToBakerVec3(color),
                Intensity = intensity,
                Range = radius,
                InnerConeCos = 1.0f,
                OuterConeCos = -1.0f,
                SourceRadius = sourceRadius,
            };
        }

        /// <summary>
        /// 聚光灯方向与引擎 TtSpotLightNode.GetDirection 一致：旋转后的本地 +Z。
        /// 锥角参数为半角（度），转为 cos 存进契约。
        /// </summary>
        public static BakerLight CreateSpotLight(in DVector3 position, Vector3 direction, Vector3 color, float intensity, float radius, float innerConeAngleDeg, float outerConeAngleDeg, float sourceRadius = 0.0f)
        {
            var dir = NormalizeOrDefault(ToBakerVec3(direction), new BakerVec3(0.0f, 0.0f, 1.0f));
            return new BakerLight
            {
                Kind = EBakerLightKind.Spot,
                Position = ToBakerVec3(position),
                Direction = dir,
                Color = ToBakerVec3(color),
                Intensity = intensity,
                Range = radius,
                InnerConeCos = ConeAngleToCos(innerConeAngleDeg),
                OuterConeCos = ConeAngleToCos(outerConeAngleDeg),
                SourceRadius = sourceRadius,
            };
        }

        public static BakerLight CreateSpotLight(in FTransform transform, Vector3 color, float intensity, float radius, float innerConeAngleDeg, float outerConeAngleDeg, float sourceRadius = 0.0f)
        {
            var direction = Quaternion.RotateVector3(in transform.mQuat, in Vector3.UnitZ);
            return CreateSpotLight(transform.mPosition, direction, color, intensity, radius, innerConeAngleDeg, outerConeAngleDeg, sourceRadius);
        }

        public static BakerLight CreateDirectionalLight(Vector3 direction, Vector3 color, float intensity)
        {
            return new BakerLight
            {
                Kind = EBakerLightKind.Directional,
                Position = new BakerVec3(0.0f, 0.0f, 0.0f),
                Direction = NormalizeOrDefault(ToBakerVec3(direction), new BakerVec3(0.0f, 0.0f, -1.0f)),
                Color = ToBakerVec3(color),
                Intensity = intensity,
                Range = 0.0f,
                InnerConeCos = 1.0f,
                OuterConeCos = -1.0f,
                SourceRadius = 0.0f,
            };
        }

        private static BakerVec3 NormalizeOrDefault(BakerVec3 v, BakerVec3 fallback)
        {
            float len = BakerMath.Length(v);
            if (len <= 1e-12f)
                return fallback;
            return BakerMath.Mul(v, 1.0f / len);
        }

        /// <summary>
        /// 由原始网格数组构造 BakerGeometry；normals/uvs 允许为空（表示缺失）。
        /// 非法输入抛 ArgumentNullException / BakerFormatException。
        /// </summary>
        public static BakerGeometry BuildGeometry(string name, IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> uvs, IReadOnlyList<uint> indices)
        {
            if (positions == null)
                throw new ArgumentNullException(nameof(positions));
            if (indices == null)
                throw new ArgumentNullException(nameof(indices));

            int vertexCount = positions.Count;
            var geometry = new BakerGeometry
            {
                Name = name ?? string.Empty,
                Positions = new BakerVec3[vertexCount],
                Indices = new uint[indices.Count],
            };
            for (int i = 0; i < vertexCount; i++)
                geometry.Positions[i] = ToBakerVec3(positions[i]);
            for (int i = 0; i < indices.Count; i++)
                geometry.Indices[i] = indices[i];

            if (normals != null && normals.Count > 0)
            {
                if (normals.Count != vertexCount)
                    throw new BakerFormatException($"Geometry '{name}' normal count {normals.Count} != vertex count {vertexCount}");
                geometry.Normals = new BakerVec3[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                    geometry.Normals[i] = ToBakerVec3(normals[i]);
            }
            if (uvs != null && uvs.Count > 0)
            {
                if (uvs.Count != vertexCount)
                    throw new BakerFormatException($"Geometry '{name}' uv count {uvs.Count} != vertex count {vertexCount}");
                geometry.UVs = new BakerVec2[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                    geometry.UVs[i] = ToBakerVec2(uvs[i]);
            }

            geometry.Validate();
            return geometry;
        }

        /// <summary>
        /// 检查一组 lightmap UV 是否可直接用于烘焙：
        /// 全部有限且落在 [0,1]（容差 1e-3）、有非退化范围、三角形 UV 总面积 > 0 且 <= 1.05（超过说明重叠/越界）。
        /// </summary>
        public static bool IsUsableLightmapUV(IReadOnlyList<Vector2> uvs, IReadOnlyList<uint> indices)
        {
            const float boundsEps = 1e-3f;
            if (uvs == null || uvs.Count == 0 || indices == null || indices.Count < 3 || indices.Count % 3 != 0)
                return false;
            float minU = float.MaxValue, minV = float.MaxValue;
            float maxU = float.MinValue, maxV = float.MinValue;
            for (int i = 0; i < uvs.Count; i++)
            {
                var uv = uvs[i];
                if (float.IsNaN(uv.X) || float.IsInfinity(uv.X) || float.IsNaN(uv.Y) || float.IsInfinity(uv.Y))
                    return false;
                if (uv.X < -boundsEps || uv.X > 1.0f + boundsEps || uv.Y < -boundsEps || uv.Y > 1.0f + boundsEps)
                    return false;
                minU = Math.Min(minU, uv.X);
                maxU = Math.Max(maxU, uv.X);
                minV = Math.Min(minV, uv.Y);
                maxV = Math.Max(maxV, uv.Y);
            }
            if (maxU - minU < 1e-5f || maxV - minV < 1e-5f)
                return false;
            double uvAreaSum = 0.0;
            for (int t = 0; t < indices.Count; t += 3)
            {
                uint i0 = indices[t];
                uint i1 = indices[t + 1];
                uint i2 = indices[t + 2];
                if (i0 >= uvs.Count || i1 >= uvs.Count || i2 >= uvs.Count)
                    return false;
                var uv0 = uvs[(int)i0];
                var uv1 = uvs[(int)i1];
                var uv2 = uvs[(int)i2];
                double e1x = uv1.X - uv0.X;
                double e1y = uv1.Y - uv0.Y;
                double e2x = uv2.X - uv0.X;
                double e2y = uv2.Y - uv0.Y;
                uvAreaSum += Math.Abs(e1x * e2y - e1y * e2x) * 0.5;
            }
            return uvAreaSum > 1e-6 && uvAreaSum <= 1.05;
        }

        /// <summary>
        /// 从 TtMeshDataProvider 读取顶点流与 atom 索引区间，构造 BakerGeometry。
        /// preferLightmapUV=true 时优先使用 VST_ExtraUV（.vms 的 ExtraUV/LightmapUV）xy，缺少或布局无效时回退 VST_UV。
        /// 位置流/索引缺失、索引越界或三角形为空时返回 false。
        /// </summary>
        public static unsafe bool TryBuildGeometryFromProvider(TtMeshDataProvider provider, string name, out BakerGeometry geometry, bool preferLightmapUV = true)
        {
            geometry = null;
            if (provider == null || !provider.mCoreObject.IsValidPointer)
                return false;

            var core = provider.mCoreObject;
            int vertexCount = (int)core.VertexNumber;
            if (vertexCount <= 0)
                return false;

            var posBlob = core.GetStream(EVertexStreamType.VST_Position);
            if (!posBlob.IsValidPointer)
                return false;
            var pPos = (Vector3*)posBlob.GetData();
            if (pPos == null)
                return false;

            var norBlob = core.GetStream(EVertexStreamType.VST_Normal);
            var pNor = norBlob.IsValidPointer ? (Vector3*)norBlob.GetData() : null;
            var uvBlob = core.GetStream(EVertexStreamType.VST_UV);
            var pUV = uvBlob.IsValidPointer ? (Vector2*)uvBlob.GetData() : null;
            var extraUVBlob = core.GetStream(EVertexStreamType.VST_ExtraUV);
            var pExtraUV = extraUVBlob.IsValidPointer ? (Vector4*)extraUVBlob.GetData() : null;

            if (!TryGatherIndices(provider, vertexCount, out var indices))
                return false;
            if (indices.Count == 0)
                return false;

            var positions = new Vector3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                positions[i] = pPos[i];
            Vector3[] normals = null;
            if (pNor != null)
            {
                normals = new Vector3[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                    normals[i] = pNor[i];
            }
            Vector2[] uvs = null;
            if (preferLightmapUV && pExtraUV != null)
            {
                var lmUVs = new Vector2[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                    lmUVs[i] = new Vector2(pExtraUV[i].X, pExtraUV[i].Y);
                if (IsUsableLightmapUV(lmUVs, indices))
                    uvs = lmUVs;
            }
            if (uvs == null && pUV != null)
            {
                uvs = new Vector2[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                    uvs[i] = pUV[i];
            }

            geometry = BuildGeometry(name, positions, normals, uvs, indices);
            return true;
        }

        private static unsafe bool TryGatherIndices(TtMeshDataProvider provider, int vertexCount, out List<uint> indices)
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
                if (!AppendTriangleRange(indices, pIndices, isIndex32, vertexCount, 0, triCount))
                    return false;
            }
            else
            {
                for (uint a = 0; a < atomCount; a++)
                {
                    var atom = core.GetAtom(a, 0);
                    if (atom == null)
                        continue;
                    if (!AppendTriangleRange(indices, pIndices, isIndex32, vertexCount, atom->m_StartIndex, atom->m_NumPrimitives))
                        return false;
                }
            }
            return true;
        }

        private static unsafe bool HasUsableLightmapUV(TtMeshDataProvider provider)
        {
            if (provider == null || !provider.mCoreObject.IsValidPointer)
                return false;
            var core = provider.mCoreObject;
            int vertexCount = (int)core.VertexNumber;
            if (vertexCount <= 0)
                return false;
            var extraUVBlob = core.GetStream(EVertexStreamType.VST_ExtraUV);
            if (!extraUVBlob.IsValidPointer)
                return false;
            var pExtraUV = (Vector4*)extraUVBlob.GetData();
            if (pExtraUV == null)
                return false;
            if (!TryGatherIndices(provider, vertexCount, out var indices) || indices.Count == 0)
                return false;
            var uvs = new Vector2[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                uvs[i] = new Vector2(pExtraUV[i].X, pExtraUV[i].Y);
            return IsUsableLightmapUV(uvs, indices);
        }

        /// <summary>
        /// 确保网格具备可用于烘焙的 lightmap UV：已有合法 VST_ExtraUV 则保留；
        /// 否则用 xatlas（MIT）重新展 UV + 打包写入 VST_ExtraUV，并视选项写回 .vms。
        /// </summary>
        private static void EnsureLightmapUV(TtMeshPrimitives primitives, TtMeshDataProvider provider, BakerExportOptions options)
        {
            if (HasUsableLightmapUV(provider))
                return;
            float aspect = 0.0f; // 0 输出真实图集宽高比，UV 归一化到 [0,1]
            if (!provider.BuildLightMap(ref aspect))
                return;
            if (!provider.ToMesh(primitives))
                return;
            // 顶点已按 chart seam 拆分/重排，旧 meshlet 索引失效
            primitives.ClearMeshlets();
            if (options != null && !options.SaveGeneratedLightmapUV)
                return;
            if (primitives.AssetName == null)
                return;
            try
            {
                primitives.SaveAssetTo(primitives.AssetName);
            }
            catch (Exception e)
            {
                Profiler.Log.WriteException(e);
            }
        }

        private static unsafe bool AppendTriangleRange(List<uint> outIndices, byte* pIndices, bool isIndex32, int vertexCount, uint startIndex, uint numPrimitives)
        {
            if (pIndices == null)
                return false;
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
        #endregion

        #region 场景遍历
        /// <summary>导出结果中的单个可烘焙节点：实例索引列表 + 节点级 lightmap 参数快照。</summary>
        public sealed class BakerExportNode
        {
            public string Name = string.Empty;
            public TtNode SourceNode;
            public int[] InstanceIndices = Array.Empty<int>();
            /// <summary>与 <see cref="InstanceIndices"/> 平行的原始子网格索引（TtMaterialMesh.SubMeshes 下标）。</summary>
            public int[] InstanceSubMeshIndices = Array.Empty<int>();
            public bool LightmapEnabled = true;
            public uint LightmapAtlasSize = (uint)TtNodeLightmapSettings.DefaultAtlasSize;
            public float LightmapExposure = BakerLightmapImage.DefaultExposure;
        }

        sealed class BakerGeometryMapping
        {
            public uint[] GeometryIndices = Array.Empty<uint>();
            public int[] SubMeshIndices = Array.Empty<int>();
        }

        public sealed class BakerExportResult
        {
            public BakerScene Scene;
            public readonly List<BakerExportNode> Nodes = new List<BakerExportNode>();
        }

        public sealed class BakerExportOptions
        {
            /// <summary>导出几何时确保有可用 lightmap UV：优先读取 VST_ExtraUV，缺失/无效时用 xatlas 生成。</summary>
            public bool EnsureLightmapUV = true;
            /// <summary>新生成 lightmap UV 后是否通过 SaveAssetTo 写回 .vms。</summary>
            public bool SaveGeneratedLightmapUV = true;
        }

        /// <summary>
        /// 遍历场景节点树导出 BakerScene。geometryCache 可跨调用复用（按材质网格引用缓存几何索引）。
        /// 未加载到网格数据的节点会被跳过，不影响其余节点导出。
        /// </summary>
        public static BakerScene Export(TtScene scene, BakerVec3? worldOriginOffset = null, BakerExportOptions options = null)
        {
            return ExportWithNodes(scene, worldOriginOffset, options).Scene;
        }

        /// <summary>
        /// 判断节点是否参与烘焙导出：
        /// 编辑器隐藏（自身或祖先 IsEditorVisible=false）、自身 SelfInvisible、祖先 ChildrenInvisible、
        /// 自身或祖先带 Transient 的节点及其子树均不导出。
        /// </summary>
        public static bool IsNodeVisibleForExport(TtNode node)
        {
            if (node == null)
                return false;
            if (!node.IsEditorVisibleInHierarchy)
                return false;
            bool self = true;
            for (var cur = node; cur != null; cur = cur.Parent)
            {
                if (cur.HasStyle(TtNode.ENodeStyles.Transient))
                    return false;
                if (self)
                {
                    if (cur.HasStyle(TtNode.ENodeStyles.SelfInvisible))
                        return false;
                    self = false;
                }
                else if (cur.HasStyle(TtNode.ENodeStyles.ChildrenInvisible))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 同 Export，额外返回每个可烘焙节点到 BakerScene 实例索引的映射及其 lightmap 参数快照。
        /// </summary>
        public static BakerExportResult ExportWithNodes(TtScene scene, BakerVec3? worldOriginOffset = null, BakerExportOptions options = null)
        {
            if (options == null)
                options = new BakerExportOptions();
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));

            var builder = new BakerSceneBuilder();
            if (worldOriginOffset.HasValue)
                builder.WorldOriginOffset = worldOriginOffset.Value;

            var geometryCache = new Dictionary<TtMaterialMesh, BakerGeometryMapping>(ReferenceEqualityComparer.Instance);
            var nodes = new List<TtNode>();
            scene.IterateNodes((node, arg) =>
            {
                nodes.Add(node);
                return true;
            }, null);

            var result = new BakerExportResult();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (!IsNodeVisibleForExport(node))
                    continue;
                if (node is TtMeshNode meshNode)
                {
                    if (!meshNode.IsCastShadow && !meshNode.IsAcceptShadow)
                        continue;
                    var nodeInstances = new List<int>();
                    var nodeSubMeshes = new List<int>();
                    ExportMeshNode(builder, meshNode, geometryCache, nodeInstances, nodeSubMeshes, options);
                    if (meshNode.IsAcceptShadow)
                        AddExportNode(result, node, nodeInstances, nodeSubMeshes);
                }
                else if (node is TtPrimitiveMeshNode primitiveNode)
                {
                    if (!primitiveNode.IsCastShadow && !primitiveNode.IsAcceptShadow)
                        continue;
                    var nodeInstances = new List<int>();
                    var nodeSubMeshes = new List<int>();
                    ExportPrimitiveMeshNode(builder, primitiveNode, geometryCache, nodeInstances, nodeSubMeshes, options);
                    if (primitiveNode.IsAcceptShadow)
                        AddExportNode(result, node, nodeInstances, nodeSubMeshes);
                }
                else if (node is TtInstanceMeshNode instanceNode)
                {
                    if (!instanceNode.IsCastShadow && !instanceNode.IsAcceptShadow)
                        continue;
                    var nodeInstances = new List<int>();
                    var nodeSubMeshes = new List<int>();
                    ExportInstanceMeshNode(builder, instanceNode, geometryCache, nodeInstances, nodeSubMeshes, options);
                    if (instanceNode.IsAcceptShadow)
                        AddExportNode(result, node, nodeInstances, nodeSubMeshes);
                }
                else if (node is TtPointLightNode pointNode)
                {
                    ExportPointLight(builder, pointNode);
                }
                else if (node is TtSpotLightNode spotNode)
                {
                    ExportSpotLight(builder, spotNode);
                }
                else if (node is TtSunNode sunNode)
                {
                    ExportSunLight(builder, sunNode);
                }
            }

            string sceneName = scene.AssetName != null ? scene.AssetName.Name : (scene.NodeData != null ? scene.NodeData.Name : null);
            result.Scene = builder.Build(sceneName ?? string.Empty);
            return result;
        }

        private static void AddExportNode(BakerExportResult result, TtNode node, List<int> instanceIndices, List<int> subMeshIndices)
        {
            if (instanceIndices.Count == 0)
                return;
            var nodeData = node.NodeData;
            var settings = (nodeData as TtMeshBaseData)?.Lightmap;
            var exportNode = new BakerExportNode
            {
                Name = string.IsNullOrEmpty(nodeData?.Name) ? node.GetType().Name : nodeData.Name,
                SourceNode = node,
                InstanceIndices = instanceIndices.ToArray(),
                InstanceSubMeshIndices = subMeshIndices != null ? subMeshIndices.ToArray() : Array.Empty<int>(),
                LightmapEnabled = settings == null || settings.Enabled,
                LightmapAtlasSize = (uint)TtNodeLightmapSettings.DefaultAtlasSize,
                LightmapExposure = BakerLightmapImage.DefaultExposure,
            };
            if (settings != null)
            {
                if (settings.AtlasSize > 0)
                    exportNode.LightmapAtlasSize = (uint)Math.Min(settings.AtlasSize, (int)BakerLightmapDesc.MaxDimension);
                if (!float.IsNaN(settings.Exposure) && !float.IsInfinity(settings.Exposure) && settings.Exposure >= 0.0f)
                    exportNode.LightmapExposure = settings.Exposure;
            }
            result.Nodes.Add(exportNode);
        }

        private static BakerGeometryMapping GetOrBuildGeometryIndices(BakerSceneBuilder builder, TtMaterialMesh materialMesh, Dictionary<TtMaterialMesh, BakerGeometryMapping> cache, BakerExportOptions options)
        {
            if (materialMesh == null)
                return new BakerGeometryMapping();
            if (cache.TryGetValue(materialMesh, out var cached))
                return cached;

            var geometryIndices = new List<uint>();
            var subMeshIndices = new List<int>();
            var subMeshes = materialMesh.SubMeshes;
            if (subMeshes != null)
            {
                for (int i = 0; i < subMeshes.Count; i++)
                {
                    var primitives = subMeshes[i] != null ? subMeshes[i].Mesh : null;
                    if (primitives == null)
                        continue;
                    primitives.LoadMeshDataProvider().WaitCompleted();
                    var provider = primitives.MeshDataProvider;
                    if (provider == null)
                        continue;
                    if (options == null || options.EnsureLightmapUV)
                        EnsureLightmapUV(primitives, provider, options);
                    string geometryName = primitives.AssetName != null ? primitives.AssetName.Name : $"submesh_{i}";
                    if (TryBuildGeometryFromProvider(provider, geometryName, out var geometry))
                    {
                        geometryIndices.Add(builder.AddGeometry(geometry));
                        subMeshIndices.Add(i);
                    }
                }
            }
            var result = new BakerGeometryMapping
            {
                GeometryIndices = geometryIndices.ToArray(),
                SubMeshIndices = subMeshIndices.ToArray(),
            };
            cache[materialMesh] = result;
            return result;
        }

        private static void AddInstances(BakerSceneBuilder builder, BakerGeometryMapping mapping, BakerTransform transform, bool castShadow, bool acceptShadow, List<int> outInstanceIndices, List<int> outSubMeshIndices)
        {
            var geometryIndices = mapping.GeometryIndices;
            var subMeshIndices = mapping.SubMeshIndices;
            for (int i = 0; i < geometryIndices.Length; i++)
            {
                uint index = builder.AddInstance(geometryIndices[i], transform, castShadow, acceptShadow);
                outInstanceIndices?.Add((int)index);
                outSubMeshIndices?.Add(subMeshIndices[i]);
            }
        }

        private static void ExportMeshNode(BakerSceneBuilder builder, TtMeshNode meshNode, Dictionary<TtMaterialMesh, BakerGeometryMapping> cache, List<int> outInstanceIndices, List<int> outSubMeshIndices, BakerExportOptions options)
        {
            // 已并入 InstanceMeshNode 的 MeshNode 由实例节点统一导出，避免重复实例。
            if (meshNode.InstanceGroupNode != null)
                return;
            if (meshNode.Placement == null)
                return;
            var materialMesh = meshNode.MaterialMesh;
            if (materialMesh == null)
                return;

            var mapping = GetOrBuildGeometryIndices(builder, materialMesh, cache, options);
            if (mapping.GeometryIndices.Length == 0)
                return;
            AddInstances(builder, mapping, ToBakerTransform(meshNode.Placement.AbsTransform), meshNode.IsCastShadow, meshNode.IsAcceptShadow, outInstanceIndices, outSubMeshIndices);
        }

        private static void ExportPrimitiveMeshNode(BakerSceneBuilder builder, TtPrimitiveMeshNode primitiveNode, Dictionary<TtMaterialMesh, BakerGeometryMapping> cache, List<int> outInstanceIndices, List<int> outSubMeshIndices, BakerExportOptions options)
        {
            if (primitiveNode.Placement == null)
                return;
            // PrimitiveMeshNode 的几何来自 .vms，材质逐 Atom 绑定在 RenderMesh 上。
            var materialMesh = primitiveNode.RenderMesh?.MaterialMesh;
            if (materialMesh == null)
                return;

            var mapping = GetOrBuildGeometryIndices(builder, materialMesh, cache, options);
            if (mapping.GeometryIndices.Length == 0)
                return;
            AddInstances(builder, mapping, ToBakerTransform(primitiveNode.Placement.AbsTransform), primitiveNode.IsCastShadow, primitiveNode.IsAcceptShadow, outInstanceIndices, outSubMeshIndices);
        }

        private static void ExportInstanceMeshNode(BakerSceneBuilder builder, TtInstanceMeshNode instanceNode, Dictionary<TtMaterialMesh, BakerGeometryMapping> cache, List<int> outInstanceIndices, List<int> outSubMeshIndices, BakerExportOptions options)
        {
            var materialMesh = instanceNode.MaterialMesh;
            if (materialMesh == null)
                return;
            var mapping = GetOrBuildGeometryIndices(builder, materialMesh, cache, options);
            if (mapping.GeometryIndices.Length == 0)
                return;

            // 手动实例：渲染端直接按世界坐标使用 InstanceTransforms，不叠加节点自身 Placement。
            bool castShadow = instanceNode.IsCastShadow;
            bool acceptShadow = instanceNode.IsAcceptShadow;
            var data = instanceNode.NodeData as TtInstanceMeshNode.TtInstanceMeshNodeData;
            if (data != null && data.InstanceTransforms != null)
            {
                for (int i = 0; i < data.InstanceTransforms.Count; i++)
                    AddInstances(builder, mapping, ToBakerTransform(data.InstanceTransforms[i]), castShadow, acceptShadow, outInstanceIndices, outSubMeshIndices);
            }

            // 合并进实例组的 MeshNode：用各自节点的 AbsTransform 作为实例变换。
            var mergedNodes = instanceNode.MergedNodes;
            if (mergedNodes != null)
            {
                for (int i = 0; i < mergedNodes.Count; i++)
                {
                    var mergedNode = mergedNodes[i];
                    if (mergedNode == null || mergedNode.Placement == null)
                        continue;
                    AddInstances(builder, mapping, ToBakerTransform(mergedNode.Placement.AbsTransform), castShadow, acceptShadow, outInstanceIndices, outSubMeshIndices);
                }
            }
        }

        private static void ExportPointLight(BakerSceneBuilder builder, TtPointLightNode node)
        {
            var lightData = node.LightData;
            if (lightData == null || node.Placement == null)
                return;
            builder.AddLight(CreatePointLight(node.Placement.AbsTransform.mPosition, lightData.Color, lightData.Intensity, lightData.Radius));
        }

        private static void ExportSpotLight(BakerSceneBuilder builder, TtSpotLightNode node)
        {
            var lightData = node.LightData;
            if (lightData == null || node.Placement == null)
                return;
            builder.AddLight(CreateSpotLight(node.Placement.AbsTransform, lightData.Color, lightData.Intensity, lightData.Radius, lightData.InnerConeAngle, lightData.OuterConeAngle));
        }

        private static void ExportSunLight(BakerSceneBuilder builder, TtSunNode node)
        {
            if (!(node.NodeData is TtSunNode.TtSunNodeData sunData) || sunData.DirectionLight == null)
                return;
            var dirLight = sunData.DirectionLight;
            var direction = dirLight.Direction;
            bool degenerate = (direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z) <= 1e-12f;
            if (degenerate && node.Placement != null)
                direction = Quaternion.RotateVector3(in node.Placement.AbsTransform.mQuat, in Vector3.UnitX);
            builder.AddLight(CreateDirectionalLight(direction, dirLight.SunLightColor, dirLight.SunLightIntensity));
        }
        #endregion
    }
}
