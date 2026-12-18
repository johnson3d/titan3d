using System;
using System.Collections.Generic;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// 模型与 BakerContainer section 之间的二进制编解码。
    /// 与 BakerContract.cs 一样不依赖引擎运行时，引擎侧与独立 worker 共同链接。
    /// 布局变更必须同步递增 BakerContract.ContractVersion。
    /// </summary>
    public static class BakerSceneCodec
    {
        const int MaxElementCount = 1 << 24;
        const byte InstanceFlagCastShadow = 1 << 0;
        const byte InstanceFlagAcceptShadow = 1 << 1;

        // ---------- Scene ----------

        public static BakerContainer ToContainer(BakerScene scene)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            scene.Validate();
            var container = new BakerContainer(BakerContract.KindScene);
            container.AddSection(BakerContract.SectionSceneMeta, EncodeSceneMeta(scene));
            container.AddSection(BakerContract.SectionGeometries, EncodeGeometries(scene.Geometries));
            container.AddSection(BakerContract.SectionInstances, EncodeInstances(scene.Instances));
            container.AddSection(BakerContract.SectionLights, EncodeLights(scene.Lights));
            return container;
        }

        public static BakerScene SceneFromContainer(BakerContainer container)
        {
            if (container == null)
                throw new ArgumentNullException(nameof(container));
            var scene = new BakerScene();
            DecodeSceneMeta(container.RequireSection(BakerContract.SectionSceneMeta), scene);
            DecodeGeometries(container.RequireSection(BakerContract.SectionGeometries), scene.Geometries);
            DecodeInstances(container.RequireSection(BakerContract.SectionInstances), scene.Instances);
            DecodeLights(container.RequireSection(BakerContract.SectionLights), scene.Lights);
            scene.Validate();
            return scene;
        }

        static byte[] EncodeSceneMeta(BakerScene scene)
        {
            var w = new BakerBinWriter();
            w.WriteString(scene.Name);
            w.WriteVec3(scene.WorldOriginOffset);
            return w.ToArray();
        }

        static void DecodeSceneMeta(byte[] data, BakerScene scene)
        {
            var r = new BakerBinReader(data);
            scene.Name = r.ReadString();
            scene.WorldOriginOffset = r.ReadVec3();
        }

        static byte[] EncodeGeometries(List<BakerGeometry> geometries)
        {
            var w = new BakerBinWriter();
            w.WriteU32((uint)geometries.Count);
            for (int i = 0; i < geometries.Count; i++)
            {
                var g = geometries[i];
                w.WriteString(g.Name);
                w.WriteU32((uint)g.Positions.Length);
                for (int j = 0; j < g.Positions.Length; j++)
                    w.WriteVec3(g.Positions[j]);
                w.WriteU32((uint)g.Normals.Length);
                for (int j = 0; j < g.Normals.Length; j++)
                    w.WriteVec3(g.Normals[j]);
                w.WriteU32((uint)g.UVs.Length);
                for (int j = 0; j < g.UVs.Length; j++)
                    w.WriteVec2(g.UVs[j]);
                w.WriteU32((uint)g.Indices.Length);
                for (int j = 0; j < g.Indices.Length; j++)
                    w.WriteU32(g.Indices[j]);
            }
            return w.ToArray();
        }

        static void DecodeGeometries(byte[] data, List<BakerGeometry> outGeometries)
        {
            var r = new BakerBinReader(data);
            int count = ReadCount(r, "geometries");
            for (int i = 0; i < count; i++)
            {
                var g = new BakerGeometry();
                g.Name = r.ReadString();
                int posCount = ReadCount(r, "positions");
                g.Positions = new BakerVec3[posCount];
                for (int j = 0; j < posCount; j++)
                    g.Positions[j] = r.ReadVec3();
                int normCount = ReadCount(r, "normals");
                g.Normals = new BakerVec3[normCount];
                for (int j = 0; j < normCount; j++)
                    g.Normals[j] = r.ReadVec3();
                int uvCount = ReadCount(r, "uvs");
                g.UVs = new BakerVec2[uvCount];
                for (int j = 0; j < uvCount; j++)
                    g.UVs[j] = r.ReadVec2();
                int idxCount = ReadCount(r, "indices");
                g.Indices = new uint[idxCount];
                for (int j = 0; j < idxCount; j++)
                    g.Indices[j] = r.ReadU32();
                outGeometries.Add(g);
            }
        }

        static byte[] EncodeInstances(List<BakerInstance> instances)
        {
            var w = new BakerBinWriter();
            w.WriteU32((uint)instances.Count);
            for (int i = 0; i < instances.Count; i++)
            {
                w.WriteU32(instances[i].GeometryIndex);
                byte flags = 0;
                if (instances[i].CastShadow) flags |= InstanceFlagCastShadow;
                if (instances[i].AcceptShadow) flags |= InstanceFlagAcceptShadow;
                w.WriteU8(flags);
                WriteTransform(w, instances[i].Transform);
            }
            return w.ToArray();
        }

        static void DecodeInstances(byte[] data, List<BakerInstance> outInstances)
        {
            var r = new BakerBinReader(data);
            int count = ReadCount(r, "instances");
            for (int i = 0; i < count; i++)
            {
                var inst = new BakerInstance();
                inst.GeometryIndex = r.ReadU32();
                byte flags = r.ReadU8();
                if ((flags & 0xFC) != 0)
                    throw new BakerFormatException($"Unknown baker instance flags 0x{flags:X2}");
                inst.CastShadow = (flags & InstanceFlagCastShadow) != 0;
                inst.AcceptShadow = (flags & InstanceFlagAcceptShadow) != 0;
                inst.Transform = ReadTransform(r);
                outInstances.Add(inst);
            }
        }

        static byte[] EncodeLights(List<BakerLight> lights)
        {
            var w = new BakerBinWriter();
            w.WriteU32((uint)lights.Count);
            for (int i = 0; i < lights.Count; i++)
            {
                var l = lights[i];
                w.WriteU32((uint)l.Kind);
                w.WriteVec3(l.Position);
                w.WriteVec3(l.Direction);
                w.WriteVec3(l.Color);
                w.WriteF32(l.Intensity);
                w.WriteF32(l.Range);
                w.WriteF32(l.InnerConeCos);
                w.WriteF32(l.OuterConeCos);
                w.WriteF32(l.SourceRadius);
            }
            return w.ToArray();
        }

        static void DecodeLights(byte[] data, List<BakerLight> outLights)
        {
            var r = new BakerBinReader(data);
            int count = ReadCount(r, "lights");
            for (int i = 0; i < count; i++)
            {
                var l = new BakerLight();
                uint kind = r.ReadU32();
                if (kind > (uint)EBakerLightKind.Spot)
                    throw new BakerFormatException($"Unknown baker light kind {kind}");
                l.Kind = (EBakerLightKind)kind;
                l.Position = r.ReadVec3();
                l.Direction = r.ReadVec3();
                l.Color = r.ReadVec3();
                l.Intensity = r.ReadF32();
                l.Range = r.ReadF32();
                l.InnerConeCos = r.ReadF32();
                l.OuterConeCos = r.ReadF32();
                l.SourceRadius = r.ReadF32();
                outLights.Add(l);
            }
        }

        static void WriteTransform(BakerBinWriter w, BakerTransform t)
        {
            w.WriteVec3(t.AxisX);
            w.WriteVec3(t.AxisY);
            w.WriteVec3(t.AxisZ);
            w.WriteVec3(t.Origin);
        }

        static BakerTransform ReadTransform(BakerBinReader r)
        {
            var axisX = r.ReadVec3();
            var axisY = r.ReadVec3();
            var axisZ = r.ReadVec3();
            var origin = r.ReadVec3();
            return new BakerTransform(axisX, axisY, axisZ, origin);
        }

        // ---------- Request ----------

        public static BakerContainer ToContainer(BakerBakeRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            request.Validate();
            var container = new BakerContainer(BakerContract.KindRequest);
            container.AddSection(BakerContract.SectionRequestTasks, EncodeRequestMeta(request));
            container.AddSection(BakerContract.SectionProbeRays, EncodeProbeRays(request.ProbeRays));
            if (request.TaskKind == EBakerTaskKind.LightmapDirect)
            {
                container.AddSection(BakerContract.SectionLightmapDesc, EncodeLightmapDesc(request.Lightmap));
                container.AddSection(BakerContract.SectionLightmapTexels, EncodeLightmapTexels(request.LightmapTexels));
            }
            return container;
        }

        public static BakerBakeRequest RequestFromContainer(BakerContainer container)
        {
            if (container == null)
                throw new ArgumentNullException(nameof(container));
            var request = new BakerBakeRequest();
            var r = new BakerBinReader(container.RequireSection(BakerContract.SectionRequestTasks));
            request.JobName = r.ReadString();
            uint kind = r.ReadU32();
            if (kind > (uint)EBakerTaskKind.LightmapDirect)
                throw new BakerFormatException($"Unknown baker task kind {kind}");
            request.TaskKind = (EBakerTaskKind)kind;
            request.Seed = r.ReadU32();
            var rr = new BakerBinReader(container.RequireSection(BakerContract.SectionProbeRays));
            int count = ReadCount(rr, "probe rays");
            for (int i = 0; i < count; i++)
            {
                var ray = new BakerProbeRay();
                ray.Origin = rr.ReadVec3();
                ray.Direction = rr.ReadVec3();
                ray.TMin = rr.ReadF32();
                ray.TMax = rr.ReadF32();
                request.ProbeRays.Add(ray);
            }
            if (request.TaskKind == EBakerTaskKind.LightmapDirect)
            {
                DecodeLightmapDesc(container.RequireSection(BakerContract.SectionLightmapDesc), request.Lightmap);
                DecodeLightmapTexels(container.RequireSection(BakerContract.SectionLightmapTexels), request.LightmapTexels);
            }
            request.Validate();
            return request;
        }

        static byte[] EncodeRequestMeta(BakerBakeRequest request)
        {
            var w = new BakerBinWriter();
            w.WriteString(request.JobName);
            w.WriteU32((uint)request.TaskKind);
            w.WriteU32(request.Seed);
            return w.ToArray();
        }

        static byte[] EncodeProbeRays(List<BakerProbeRay> rays)
        {
            var w = new BakerBinWriter();
            w.WriteU32((uint)rays.Count);
            for (int i = 0; i < rays.Count; i++)
            {
                w.WriteVec3(rays[i].Origin);
                w.WriteVec3(rays[i].Direction);
                w.WriteF32(rays[i].TMin);
                w.WriteF32(rays[i].TMax);
            }
            return w.ToArray();
        }

        static byte[] EncodeLightmapDesc(BakerLightmapDesc desc)
        {
            var w = new BakerBinWriter();
            w.WriteU32(desc.Width);
            w.WriteU32(desc.Height);
            w.WriteF32(desc.RayBias);
            return w.ToArray();
        }

        static void DecodeLightmapDesc(byte[] data, BakerLightmapDesc desc)
        {
            var r = new BakerBinReader(data);
            desc.Width = r.ReadU32();
            desc.Height = r.ReadU32();
            desc.RayBias = r.ReadF32();
        }

        static byte[] EncodeLightmapTexels(List<BakerLightmapTexel> texels)
        {
            var w = new BakerBinWriter();
            w.WriteU32((uint)texels.Count);
            for (int i = 0; i < texels.Count; i++)
            {
                var t = texels[i];
                w.WriteU32(t.X);
                w.WriteU32(t.Y);
                w.WriteVec3(t.Position);
                w.WriteVec3(t.Normal);
            }
            return w.ToArray();
        }

        static void DecodeLightmapTexels(byte[] data, List<BakerLightmapTexel> outTexels)
        {
            var r = new BakerBinReader(data);
            int count = ReadCount(r, "lightmap texels");
            for (int i = 0; i < count; i++)
            {
                var t = new BakerLightmapTexel();
                t.X = r.ReadU32();
                t.Y = r.ReadU32();
                t.Position = r.ReadVec3();
                t.Normal = r.ReadVec3();
                outTexels.Add(t);
            }
        }

        // ---------- Result ----------

        public static BakerContainer ToContainer(BakerBakeResult result)
        {
            if (result == null)
                throw new ArgumentNullException(nameof(result));
            if (result.TaskKind == EBakerTaskKind.LightmapDirect)
            {
                for (int i = 0; i < result.LightmapResults.Count; i++)
                {
                    if (!BakerMath.IsFinite(result.LightmapResults[i].Irradiance))
                        throw new BakerFormatException($"Lightmap irradiance {i} is not finite");
                }
            }
            var container = new BakerContainer(BakerContract.KindResult);
            var meta = new BakerBinWriter();
            meta.WriteString(result.JobName);
            meta.WriteU32((uint)result.TaskKind);
            meta.WriteU32(result.Seed);
            meta.WriteU32((uint)result.RayResults.Count);
            container.AddSection(BakerContract.SectionResultMeta, meta.ToArray());

            var data = new BakerBinWriter();
            data.WriteU32((uint)result.RayResults.Count);
            for (int i = 0; i < result.RayResults.Count; i++)
            {
                var rr = result.RayResults[i];
                data.WriteU32(rr.Hit ? 1u : 0u);
                data.WriteF32(rr.T);
                data.WriteU32(rr.InstanceIndex);
                data.WriteU32(rr.GeometryIndex);
                data.WriteU32(rr.TriangleIndex);
                data.WriteVec3(rr.Position);
                data.WriteVec3(rr.Normal);
                data.WriteVec2(rr.UV);
            }
            container.AddSection(BakerContract.SectionRayResults, data.ToArray());
            if (result.TaskKind == EBakerTaskKind.LightmapDirect)
                container.AddSection(BakerContract.SectionLightmapIrradiances, EncodeLightmapIrradiances(result.LightmapResults));
            return container;
        }

        static byte[] EncodeLightmapIrradiances(List<BakerLightmapIrradiance> irradiances)
        {
            var w = new BakerBinWriter();
            w.WriteU32((uint)irradiances.Count);
            for (int i = 0; i < irradiances.Count; i++)
            {
                var ir = irradiances[i];
                w.WriteU32(ir.X);
                w.WriteU32(ir.Y);
                w.WriteVec3(ir.Irradiance);
            }
            return w.ToArray();
        }

        static void DecodeLightmapIrradiances(byte[] data, List<BakerLightmapIrradiance> outIrradiances)
        {
            var r = new BakerBinReader(data);
            int count = ReadCount(r, "lightmap irradiances");
            for (int i = 0; i < count; i++)
            {
                var ir = new BakerLightmapIrradiance();
                ir.X = r.ReadU32();
                ir.Y = r.ReadU32();
                ir.Irradiance = r.ReadVec3();
                outIrradiances.Add(ir);
            }
        }

        public static BakerBakeResult ResultFromContainer(BakerContainer container)
        {
            if (container == null)
                throw new ArgumentNullException(nameof(container));
            var result = new BakerBakeResult();
            var meta = new BakerBinReader(container.RequireSection(BakerContract.SectionResultMeta));
            result.JobName = meta.ReadString();
            uint kind = meta.ReadU32();
            if (kind > (uint)EBakerTaskKind.LightmapDirect)
                throw new BakerFormatException($"Unknown baker task kind {kind}");
            result.TaskKind = (EBakerTaskKind)kind;
            result.Seed = meta.ReadU32();
            int expectedCount = ReadCount(meta, "result meta ray count");

            var r = new BakerBinReader(container.RequireSection(BakerContract.SectionRayResults));
            int count = ReadCount(r, "ray results");
            if (count != expectedCount)
                throw new BakerFormatException($"Baker result ray count mismatch: meta={expectedCount}, data={count}");
            for (int i = 0; i < count; i++)
            {
                var rr = new BakerRayResult();
                rr.Hit = r.ReadU32() != 0;
                rr.T = r.ReadF32();
                rr.InstanceIndex = r.ReadU32();
                rr.GeometryIndex = r.ReadU32();
                rr.TriangleIndex = r.ReadU32();
                rr.Position = r.ReadVec3();
                rr.Normal = r.ReadVec3();
                rr.UV = r.ReadVec2();
                result.RayResults.Add(rr);
            }
            if (result.TaskKind == EBakerTaskKind.LightmapDirect)
                DecodeLightmapIrradiances(container.RequireSection(BakerContract.SectionLightmapIrradiances), result.LightmapResults);
            return result;
        }

        static int ReadCount(BakerBinReader r, string label)
        {
            uint count = r.ReadU32();
            if (count > MaxElementCount)
                throw new BakerFormatException($"Baker {label} count out of range: {count}");
            return (int)count;
        }
    }
}
