using System;
using System.IO;

namespace EngineNS.Bricks.Bake.Worker
{
    /// <summary>TitanBaker 独立 worker 命令行入口（不依赖引擎运行时）。</summary>
    public static class BakerWorkerApp
    {
        public static int Main(string[] args)
        {
            return Run(args);
        }

        public static int Run(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                PrintUsage();
                return 2;
            }
            if (HasFlag(args, "--selftest"))
            {
                bool ok = BakerSelfTest.Run();
                Console.WriteLine(ok ? "TitanBaker selftest: OK" : "TitanBaker selftest: FAILED");
                return ok ? 0 : 1;
            }
            if (HasFlag(args, "--version"))
            {
                Console.WriteLine($"TitanBaker contract v{BakerContract.ContractVersion} exporter={BakerContract.ExporterHash} solver={BakerContract.SolverHash}");
                return 0;
            }

            string scenePath = GetOption(args, "--scene");
            string requestPath = GetOption(args, "--request");
            string resultPath = GetOption(args, "--result");
            if (string.IsNullOrEmpty(scenePath) || string.IsNullOrEmpty(requestPath) || string.IsNullOrEmpty(resultPath))
            {
                PrintUsage();
                return 2;
            }

            try
            {
                var result = RunJob(scenePath, requestPath, resultPath);
                if (result.TaskKind == EBakerTaskKind.LightmapDirect)
                {
                    Console.WriteLine($"TitanBaker: job '{result.JobName}' texels={result.LightmapResults.Count} -> {resultPath}");
                    return 0;
                }
                int hits = 0;
                for (int i = 0; i < result.RayResults.Count; i++)
                {
                    if (result.RayResults[i].Hit)
                        hits++;
                }
                Console.WriteLine($"TitanBaker: job '{result.JobName}' rays={result.RayResults.Count} hits={hits} -> {resultPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"TitanBaker: error: {ex.Message}");
                return 1;
            }
        }

        /// <summary>读入 scene/request 文件，校验版本哈希，求解并原子写出 result 文件。</summary>
        public static BakerBakeResult RunJob(string scenePath, string requestPath, string resultPath)
        {
            var sceneContainer = BakerContainer.Load(scenePath, BakerContract.KindScene);
            sceneContainer.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
            var requestContainer = BakerContainer.Load(requestPath, BakerContract.KindRequest);
            requestContainer.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);

            var scene = BakerSceneCodec.SceneFromContainer(sceneContainer);
            var request = BakerSceneCodec.RequestFromContainer(requestContainer);
            var tracer = new BakerTracer(scene);
            var result = tracer.TraceAll(request);

            var resultContainer = BakerSceneCodec.ToContainer(result);
            resultContainer.ExporterHash = sceneContainer.ExporterHash;
            resultContainer.SolverHash = sceneContainer.SolverHash;
            resultContainer.Save(resultPath);
            return result;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string GetOption(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
                if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                    return args[i].Substring(name.Length + 1);
            }
            return null;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  TitanBaker --selftest");
            Console.WriteLine("  TitanBaker --version");
            Console.WriteLine("  TitanBaker --scene <scene.baker> --request <request.baker> --result <result.baker>");
        }
    }

    /// <summary>无外部依赖的自检：构造单位三角形 + 平移实例，检查命中/未命中/最近命中/UV。</summary>
    public static class BakerSelfTest
    {
        public static bool Run()
        {
            var geo = new BakerGeometry
            {
                Name = "selftest_tri",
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
            var shift = new BakerTransform(
                new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1),
                new BakerVec3(10, 0, 0));
            var scene = new BakerScene { Name = "selftest" };
            scene.Geometries.Add(geo);
            scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
            scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = shift });

            var tracer = new BakerTracer(scene);

            // 原点实例：从 z=1 沿 -z 射向 (0.25, 0.25, 0)
            var hit = tracer.Intersect(new BakerProbeRay(new BakerVec3(0.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 100));
            if (!hit.Hit || Math.Abs(hit.T - 1.0f) > 1e-4f || hit.InstanceIndex != 0)
                return false;
            if (Math.Abs(hit.Position.Z) > 1e-4f || Math.Abs(hit.UV.X - 0.25f) > 1e-4f || Math.Abs(hit.UV.Y - 0.25f) > 1e-4f)
                return false;
            if (Math.Abs(hit.Normal.Z - 1.0f) > 1e-4f)
                return false;

            // 平移实例：射向 (10.25, 0.25, 0)
            var shifted = tracer.Intersect(new BakerProbeRay(new BakerVec3(10.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 100));
            if (!shifted.Hit || shifted.InstanceIndex != 1 || Math.Abs(shifted.Position.X - 10.25f) > 1e-4f)
                return false;

            // 未命中
            var miss = tracer.Intersect(new BakerProbeRay(new BakerVec3(5, 5, 1), new BakerVec3(0, 0, -1), 0, 100));
            if (miss.Hit)
                return false;

            // t 范围裁剪
            var clipped = tracer.Intersect(new BakerProbeRay(new BakerVec3(0.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 0.5f));
            if (clipped.Hit)
                return false;

            // 全量任务往返
            var request = new BakerBakeRequest { JobName = "selftest_job", TaskKind = EBakerTaskKind.RayProbe, Seed = 7 };
            request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(0.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 100));
            request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(5, 5, 1), new BakerVec3(0, 0, -1), 0, 100));
            var result = tracer.TraceAll(request);
            if (result.RayResults.Count != 2 || !result.RayResults[0].Hit || result.RayResults[1].Hit)
                return false;

            // 容器编解码往返
            try
            {
                var sceneRound = BakerSceneCodec.SceneFromContainer(
                    BakerContainer.Parse(BakerSceneCodec.ToContainer(scene).Serialize()));
                if (sceneRound.Instances.Count != 2 || sceneRound.Geometries.Count != 1)
                    return false;
            }
            catch (Exception)
            {
                return false;
            }

            // LightmapDirect 直接光自检：三角形法线 +Z，方向光沿 -Z（前进方向）强度 2 => 辐照度 (2,2,2)
            try
            {
                var lmScene = new BakerScene { Name = "selftest_lm" };
                lmScene.Geometries.Add(geo);
                lmScene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
                lmScene.Lights.Add(new BakerLight
                {
                    Kind = EBakerLightKind.Directional,
                    Direction = new BakerVec3(0, 0, -1),
                    Color = new BakerVec3(1, 1, 1),
                    Intensity = 2.0f,
                });
                var lmTracer = new BakerTracer(lmScene);
                var lmRequest = new BakerBakeRequest
                {
                    JobName = "selftest_lm",
                    TaskKind = EBakerTaskKind.LightmapDirect,
                    Seed = 7,
                    Lightmap = new BakerLightmapDesc { Width = 1, Height = 1, RayBias = 0.01f },
                };
                lmRequest.LightmapTexels.Add(new BakerLightmapTexel
                {
                    X = 0,
                    Y = 0,
                    Position = new BakerVec3(0.25f, 0.25f, 0),
                    Normal = new BakerVec3(0, 0, 1),
                });
                var lmResult = lmTracer.TraceAll(lmRequest);
                if (lmResult.LightmapResults.Count != 1)
                    return false;
                var lmIrr = lmResult.LightmapResults[0].Irradiance;
                if (Math.Abs(lmIrr.X - 2.0f) > 1e-4f || Math.Abs(lmIrr.Y - 2.0f) > 1e-4f || Math.Abs(lmIrr.Z - 2.0f) > 1e-4f)
                    return false;
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }
    }
}
