using System;
using System.Collections.Generic;
using System.IO;
using EngineNS.Bricks.Bake;

namespace ProjectCooker.Command
{
    /// <summary>
    /// TitanCMD ExeCmd=Bake 使用的作业执行器（不依赖引擎启动，便于单测）：
    /// 1) 合成或指定 scene/request 落盘为 *.baker；
    /// 2) 拉起独立 TitanBaker worker 进程；
    /// 3) 读回 result 并校验版本哈希与内容。
    /// </summary>
    public static class TtBakerJobRunner
    {
        public const string SyntheticJobName = "baker_synthetic";

        public sealed class BakerJobOutcome
        {
            public string WorkerPath;
            public string JobDir;
            public string ScenePath;
            public string RequestPath;
            public string ResultPath;
            public int ExitCode;
            public string StdOut;
            public string StdErr;
            public BakerBakeResult Result;
        }

        /// <summary>定位 TitanBaker worker（与编辑器共用 BakerLightmapJob 的查找规则）。</summary>
        public static string ResolveWorkerPath(string explicitPath)
        {
            return BakerLightmapJob.ResolveWorkerPath(explicitPath);
        }

        /// <summary>执行一个已有 scene/request 文件的烘焙作业，结果写到 resultDir/result.baker。</summary>
        public static BakerJobOutcome RunJob(string scenePath, string requestPath, string resultDir, string workerPath = null, int timeoutMs = 30000)
        {
            var job = BakerLightmapJob.RunWorker(scenePath, requestPath, resultDir, workerPath, timeoutMs);
            return new BakerJobOutcome
            {
                WorkerPath = job.WorkerPath,
                JobDir = job.JobDir,
                ScenePath = job.ScenePath,
                RequestPath = job.RequestPath,
                ResultPath = job.ResultPath,
                ExitCode = job.ExitCode,
                StdOut = job.StdOut,
                StdErr = job.StdErr,
                Result = job.Result,
            };
        }

        /// <summary>
        /// LightmapDirect 闭环：场景 UV0 光栅化到图集 → 写 scene/request.baker → 跑 worker → 读回 float 辐照度 → 输出 RGB8 PNG。
        /// 不依赖引擎运行时（只依赖契约与纯 C# 工具），可直接单测。
        /// </summary>
        public sealed class BakerLightmapOutcome
        {
            public string JobDir;
            public string ScenePath;
            public string RequestPath;
            public string ResultPath;
            public string LightmapPath;
            public string WorkerPath;
            public uint Width;
            public uint Height;
            public float Exposure;
            public int TexelCount;
            public BakerJobOutcome Job;
        }

        public static BakerLightmapOutcome RunLightmapDirect(BakerScene scene, string jobDir, string lightmapPath, uint atlasSize, float exposure, string workerPath = null, int timeoutMs = 60000)
        {
            var outcome = BakerLightmapJob.Run(scene, new BakerLightmapJobOptions
            {
                AtlasSize = atlasSize,
                Exposure = exposure,
                JobDir = jobDir,
                LightmapPath = lightmapPath,
                WorkerPath = workerPath,
                TimeoutMs = timeoutMs,
            });
            return new BakerLightmapOutcome
            {
                JobDir = outcome.JobDir,
                ScenePath = outcome.ScenePath,
                RequestPath = outcome.RequestPath,
                ResultPath = outcome.ResultPath,
                LightmapPath = outcome.LightmapPath,
                WorkerPath = outcome.WorkerPath,
                Width = outcome.Width,
                Height = outcome.Height,
                Exposure = outcome.Exposure,
                TexelCount = outcome.TexelCount,
                Job = new BakerJobOutcome
                {
                    WorkerPath = outcome.Job.WorkerPath,
                    JobDir = outcome.Job.JobDir,
                    ScenePath = outcome.Job.ScenePath,
                    RequestPath = outcome.Job.RequestPath,
                    ResultPath = outcome.Job.ResultPath,
                    ExitCode = outcome.Job.ExitCode,
                    StdOut = outcome.Job.StdOut,
                    StdErr = outcome.Job.StdErr,
                    Result = outcome.Job.Result,
                },
            };
        }

        /// <summary>构造确定性的合成小场景（含 WorldOriginOffset 重定心、双实例、命中/未命中混合射线），跑完整 worker 闭环。</summary>
        public static BakerJobOutcome RunSyntheticJob(string jobDir, string workerPath = null, int timeoutMs = 30000)
        {
            var dir = string.IsNullOrEmpty(jobDir) ? Path.Combine("cache", "bake", "selftest") : jobDir;
            dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(dir);

            // 世界坐标远偏移 1000，验证实例/灯光重定心后局部坐标落在原点附近
            var builder = new BakerSceneBuilder
            {
                WorldOriginOffset = new BakerVec3(1000, 0, 0),
            };
            var geo = new BakerGeometry
            {
                Name = "synthetic_tri",
                Positions = new[]
                {
                    new BakerVec3(0, 0, 0),
                    new BakerVec3(1, 0, 0),
                    new BakerVec3(0, 1, 0),
                },
                Normals = new[]
                {
                    new BakerVec3(0, 0, 1),
                    new BakerVec3(0, 0, 1),
                    new BakerVec3(0, 0, 1),
                },
                UVs = new[]
                {
                    new BakerVec2(0, 0),
                    new BakerVec2(1, 0),
                    new BakerVec2(0, 1),
                },
                Indices = new uint[] { 0, 1, 2 },
            };
            uint geoIndex = builder.AddGeometry(geo);
            builder.AddInstance(geoIndex, new BakerTransform(
                new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1),
                new BakerVec3(1000, 0, 0)));
            builder.AddInstance(geoIndex, new BakerTransform(
                new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1),
                new BakerVec3(1010, 0, 0)));
            builder.AddLight(new BakerLight
            {
                Kind = EBakerLightKind.Point,
                Position = new BakerVec3(1003, 4, 5),
                Color = new BakerVec3(1, 1, 1),
                Intensity = 10,
                Range = 50,
            });

            var scene = builder.Build(SyntheticJobName);
            var request = new BakerBakeRequest
            {
                JobName = SyntheticJobName,
                TaskKind = EBakerTaskKind.RayProbe,
                Seed = 1,
            };
            // 场景局部坐标（世界 - WorldOriginOffset）：两个实例分别位于 x=0 与 x=10
            request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(0.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 100));
            request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(10.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 100));
            request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(50, 50, 1), new BakerVec3(0, 0, -1), 0, 100));

            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            BakerSceneCodec.ToContainer(scene).Save(scenePath);
            BakerSceneCodec.ToContainer(request).Save(requestPath);

            var outcome = RunJob(scenePath, requestPath, dir, workerPath, timeoutMs);
            ValidateSyntheticResult(outcome.Result);
            return outcome;
        }

        /// <summary>校验合成作业结果内容；不符抛 InvalidOperationException。</summary>
        public static void ValidateSyntheticResult(BakerBakeResult result)
        {
            if (result == null)
                throw new InvalidOperationException("Synthetic result is null");
            if (result.JobName != SyntheticJobName)
                throw new InvalidOperationException($"Synthetic job name mismatch: {result.JobName}");
            if (result.TaskKind != EBakerTaskKind.RayProbe || result.Seed != 1)
                throw new InvalidOperationException($"Synthetic request meta mismatch: kind={result.TaskKind}, seed={result.Seed}");
            if (result.RayResults.Count != 3)
                throw new InvalidOperationException($"Synthetic ray count mismatch: {result.RayResults.Count}");

            var hit0 = result.RayResults[0];
            if (!hit0.Hit || hit0.InstanceIndex != 0 || hit0.GeometryIndex != 0 || hit0.TriangleIndex != 0 ||
                Math.Abs(hit0.T - 1.0f) > 1e-3f ||
                Math.Abs(hit0.Position.X - 0.25f) > 1e-3f || Math.Abs(hit0.Position.Y - 0.25f) > 1e-3f || Math.Abs(hit0.Position.Z) > 1e-3f ||
                Math.Abs(hit0.UV.X - 0.25f) > 1e-3f || Math.Abs(hit0.UV.Y - 0.25f) > 1e-3f ||
                Math.Abs(hit0.Normal.Z - 1.0f) > 1e-3f)
                throw new InvalidOperationException($"Synthetic ray[0] mismatch: hit={hit0.Hit} inst={hit0.InstanceIndex} t={hit0.T} pos={hit0.Position} uv={hit0.UV}");

            var hit1 = result.RayResults[1];
            if (!hit1.Hit || hit1.InstanceIndex != 1 || hit1.GeometryIndex != 0 ||
                Math.Abs(hit1.T - 1.0f) > 1e-3f ||
                Math.Abs(hit1.Position.X - 10.25f) > 1e-3f || Math.Abs(hit1.Position.Y - 0.25f) > 1e-3f)
                throw new InvalidOperationException($"Synthetic ray[1] mismatch: hit={hit1.Hit} inst={hit1.InstanceIndex} t={hit1.T} pos={hit1.Position}");

            var miss = result.RayResults[2];
            if (miss.Hit)
                throw new InvalidOperationException("Synthetic ray[2] should miss");
        }
    }

    /// <summary>
    /// 引擎侧场景资产导出：加载 .scene 资产 → TtBakeSceneExporter.Export → 落盘 scene.baker。
    /// 只能在引擎启动后的命令里调用（依赖 RName / TtWorld / TtSceneManager）。
    /// </summary>
    public static class TtBakerSceneExport
    {
        public sealed class BakerSceneExportOutcome
        {
            public string SceneAsset;
            public string ScenePath;
            public BakerScene Scene;
            public List<TtBakeSceneExporter.BakerExportNode> Nodes;
        }

        public static async EngineNS.Thread.Async.TtTask<BakerSceneExportOutcome> ExportSceneAsset(string sceneAsset, string jobDir)
        {
            if (string.IsNullOrEmpty(sceneAsset))
                throw new ArgumentException("SceneAsset is empty", nameof(sceneAsset));

            var rn = EngineNS.RName.GetRName(sceneAsset);
            var world = new EngineNS.GamePlay.TtWorld(null);
            await world.InitWorld();
            EngineNS.GamePlay.Scene.TtScene scene = null;
            try
            {
                scene = await rn.GetAsset<EngineNS.GamePlay.Scene.TtScene>(world);
                if (scene == null)
                    throw new InvalidOperationException($"Load scene asset failed: {sceneAsset}");

                var exported = TtBakeSceneExporter.ExportWithNodes(scene);
                var bakerScene = exported.Scene;
                var dir = string.IsNullOrEmpty(jobDir) ? Path.Combine("cache", "bake", "scene") : jobDir;
                dir = Path.GetFullPath(dir);
                Directory.CreateDirectory(dir);
                var scenePath = Path.Combine(dir, "scene.baker");
                BakerSceneCodec.ToContainer(bakerScene).Save(scenePath);

                return new BakerSceneExportOutcome
                {
                    SceneAsset = sceneAsset,
                    ScenePath = scenePath,
                    Scene = bakerScene,
                    Nodes = exported.Nodes,
                };
            }
            finally
            {
                scene?.DisposeWithChildren();
                world.Dispose();
            }
        }
    }

    /// <summary>
    /// Bake 子命令：TitanCMD ExeCmd=Bake [JobDir=...] [SceneAsset=...] [Lightmap=[dir]] [AtlasSize=128] [Exposure=1] [Scene=... Request=...] [Worker=...] [TimeoutMs=...]
    /// - SceneAsset=：引擎内加载 .scene 资产 → 导出 scene.baker
    ///   - 给 Lightmap=[dir]：按节点烘焙（BakerLightmapJob.RunPerNode），每节点独立图集/曝光，输出到 [dir]/nodes/&lt;节点目录&gt;/lightmap.png
    ///   - 给 Request=：用已有 request.baker 拉起 worker
    ///   - 都未给：仅导出 scene.baker
    /// - Scene= + Request=：直接用已有 *.baker 跑 worker
    /// - 否则跑合成 job：落盘 scene/request → 拉起 TitanBaker.exe → 读回校验 result
    /// </summary>
    class TtBaker : TtCookCommand
    {
        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var jobDir = FindArgument(args, "JobDir=");
            var worker = FindArgument(args, "Worker=");
            var timeoutMs = FindIntArgument(args, "TimeoutMs=", 30000);
            var scene = FindArgument(args, "Scene=");
            var request = FindArgument(args, "Request=");
            var sceneAsset = FindArgument(args, "SceneAsset=");
            var lightmapArg = FindArgument(args, "Lightmap=");
            var atlasArg = FindArgument(args, "AtlasSize=");
            bool hasAtlasArg = atlasArg != null;
            var atlasSize = (uint)FindIntArgument(args, "AtlasSize=", EngineNS.GamePlay.Scene.TtNodeLightmapSettings.DefaultAtlasSize);
            float exposure = BakerLightmapImage.DefaultExposure;
            var exposureArg = FindArgument(args, "Exposure=");
            bool hasExposureArg = !string.IsNullOrEmpty(exposureArg);
            if (hasExposureArg)
            {
                if (!float.TryParse(exposureArg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out exposure) ||
                    float.IsNaN(exposure) || float.IsInfinity(exposure) || exposure < 0.0f)
                {
                    Console.Error.WriteLine($"Bake: invalid Exposure={exposureArg}");
                    return 1;
                }
            }

            try
            {
                if (lightmapArg != null && string.IsNullOrEmpty(sceneAsset))
                {
                    Console.Error.WriteLine("Bake: Lightmap= 需要配合 SceneAsset= 使用");
                    return 1;
                }
                if (lightmapArg != null && !string.IsNullOrEmpty(request))
                {
                    Console.Error.WriteLine("Bake: Lightmap= 与 Request= 不能同时给出");
                    return 1;
                }
                if (lightmapArg != null && hasAtlasArg && (atlasSize == 0 || atlasSize > BakerLightmapDesc.MaxDimension))
                {
                    Console.Error.WriteLine($"Bake: invalid AtlasSize={atlasSize} (expected 1..{BakerLightmapDesc.MaxDimension})");
                    return 1;
                }

                TtBakerJobRunner.BakerJobOutcome outcome;
                if (!string.IsNullOrEmpty(sceneAsset))
                {
                    if (!string.IsNullOrEmpty(scene))
                    {
                        Console.Error.WriteLine("Bake: SceneAsset= 与 Scene= 不能同时给出");
                        return 1;
                    }
                    var exported = await TtBakerSceneExport.ExportSceneAsset(sceneAsset, jobDir);
                    int vertices = 0;
                    int triangles = 0;
                    for (int i = 0; i < exported.Scene.Geometries.Count; i++)
                    {
                        var g = exported.Scene.Geometries[i];
                        vertices += g.Positions.Length;
                        triangles += g.Indices.Length / 3;
                    }
                    Console.WriteLine($"Bake: exported sceneAsset={sceneAsset} name={exported.Scene.Name} geometries={exported.Scene.Geometries.Count} vertices={vertices} triangles={triangles} instances={exported.Scene.Instances.Count} lights={exported.Scene.Lights.Count}");
                    Console.WriteLine($"Bake: scene={exported.ScenePath}");
                    if (lightmapArg != null)
                    {
                        var lmDir = lightmapArg;
                        if (lmDir.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            lmDir = Path.GetDirectoryName(lmDir);
                        if (string.IsNullOrEmpty(lmDir))
                            lmDir = string.IsNullOrEmpty(jobDir) ? Path.Combine("cache", "bake", "lightmap") : jobDir;
                        var nodeSettings = new List<BakerLightmapNodeSettings>();
                        for (int i = 0; i < exported.Nodes.Count; i++)
                        {
                            var en = exported.Nodes[i];
                            var ns = new BakerLightmapNodeSettings
                            {
                                Name = en.Name,
                                InstanceIndices = en.InstanceIndices,
                                Enabled = en.LightmapEnabled,
                                AtlasSize = hasAtlasArg ? atlasSize : en.LightmapAtlasSize,
                                Exposure = hasExposureArg ? exposure : en.LightmapExposure,
                            };
                            nodeSettings.Add(ns);
                        }
                        if (nodeSettings.Count == 0)
                        {
                            Console.Error.WriteLine("Bake: no bakeable mesh nodes in scene");
                            return 1;
                        }
                        var lmOutcome = BakerLightmapJob.RunPerNode(exported.Scene, nodeSettings, new BakerLightmapJobOptions
                        {
                            JobDir = lmDir,
                            WorkerPath = worker,
                            TimeoutMs = timeoutMs,
                        });
                        int ok = 0, skipped = 0, failed = 0;
                        for (int i = 0; i < lmOutcome.Nodes.Count; i++)
                        {
                            var nr = lmOutcome.Nodes[i];
                            if (nr == null) continue;
                            if (nr.Succeeded)
                            {
                                ok++;
                                Console.WriteLine($"Bake: lightmap node={nr.Name} path={nr.LightmapPath} size={nr.Width}x{nr.Height} texels={nr.TexelCount} exposure={nr.Exposure.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                            }
                            else if (nr.Skipped)
                            {
                                skipped++;
                                Console.WriteLine($"Bake: lightmap node={nr.Name} skipped");
                            }
                            else
                            {
                                failed++;
                                Console.Error.WriteLine($"Bake: lightmap node={nr.Name} failed: {nr.Error}");
                            }
                        }
                        Console.WriteLine($"Bake: lightmapRoot={lmOutcome.JobDir} baked={ok} skipped={skipped} failed={failed}");
                        Console.WriteLine($"Bake: scene={lmOutcome.ScenePath}");
                        var sceneAtlas = lmOutcome.SceneAtlas;
                        if (sceneAtlas != null)
                        {
                            Console.WriteLine($"Bake: sceneAtlas png={sceneAtlas.PngPath} json={sceneAtlas.MetaPath} size={sceneAtlas.Width}x{sceneAtlas.Height} cells={sceneAtlas.Cells.Count} texels={sceneAtlas.TexelCount}");
                            for (int i = 0; i < sceneAtlas.Cells.Count; i++)
                            {
                                var cell = sceneAtlas.Cells[i];
                                Console.WriteLine($"Bake: sceneAtlas cell[{i}] node={cell.NodeName} nodeIndex={cell.NodeIndex} instance={cell.InstanceIndex} geometry={cell.GeometryIndex} rect={cell.CellX},{cell.CellY},{cell.CellW},{cell.CellH} uvScale={cell.UvScaleU.ToString(System.Globalization.CultureInfo.InvariantCulture)},{cell.UvScaleV.ToString(System.Globalization.CultureInfo.InvariantCulture)} uvBias={cell.UvBiasU.ToString(System.Globalization.CultureInfo.InvariantCulture)},{cell.UvBiasV.ToString(System.Globalization.CultureInfo.InvariantCulture)} exposure={cell.Exposure.ToString(System.Globalization.CultureInfo.InvariantCulture)} texels={cell.TexelCount}");
                            }
                            try
                            {
                                var runtimeAsset = BakerLightmapRuntimeAsset.SaveToRuntime(sceneAtlas, exported.Scene.Name);
                                Console.WriteLine($"Bake: runtime srv={runtimeAsset.AssetName} rname={runtimeAsset.RNameText} address={runtimeAsset.Address} ameta={runtimeAsset.AMetaPath} cooked={runtimeAsset.Cooked} cookedPath={runtimeAsset.CookedPath} atlasJson={runtimeAsset.AtlasJsonPath}");
                                if (!string.IsNullOrEmpty(runtimeAsset.Error))
                                    Console.Error.WriteLine($"Bake: runtime asset warning: {runtimeAsset.Error}");
                            }
                            catch (Exception ex)
                            {
                                Console.Error.WriteLine($"Bake: runtime asset failed: {ex.Message}");
                                return 1;
                            }
                        }
                        return (ok == 0 && failed > 0) ? 1 : 0;
                    }
                    if (string.IsNullOrEmpty(request))
                        return 0;
                    outcome = TtBakerJobRunner.RunJob(exported.ScenePath, request, jobDir, worker, timeoutMs);
                }
                else if (!string.IsNullOrEmpty(scene) || !string.IsNullOrEmpty(request))
                {
                    if (string.IsNullOrEmpty(scene) || string.IsNullOrEmpty(request))
                    {
                        Console.Error.WriteLine("Bake: Scene= 和 Request= 必须同时给出");
                        return 1;
                    }
                    outcome = TtBakerJobRunner.RunJob(scene, request, jobDir, worker, timeoutMs);
                }
                else
                {
                    outcome = TtBakerJobRunner.RunSyntheticJob(jobDir, worker, timeoutMs);
                }

                int hits = 0;
                for (int i = 0; i < outcome.Result.RayResults.Count; i++)
                {
                    if (outcome.Result.RayResults[i].Hit)
                        hits++;
                }
                Console.WriteLine($"Bake: OK job={outcome.Result.JobName} rays={outcome.Result.RayResults.Count} hits={hits}");
                Console.WriteLine($"Bake: scene={outcome.ScenePath}");
                Console.WriteLine($"Bake: request={outcome.RequestPath}");
                Console.WriteLine($"Bake: result={outcome.ResultPath}");
                Console.WriteLine($"Bake: worker={outcome.WorkerPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Bake: {ex.Message}");
                return 1;
            }
        }
    }
}
