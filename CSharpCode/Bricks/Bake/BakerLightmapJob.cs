using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using EngineNS.GamePlay.Scene;

namespace EngineNS.Bricks.Bake
{
    /// <summary>一次 worker 进程作业的运行结果（scene/request 已落盘，result 已读回）。</summary>
    public sealed class BakerWorkerJobOutcome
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

    /// <summary>lightmap 直接光作业参数。</summary>
    public sealed class BakerLightmapJobOptions
    {
        public uint AtlasSize = (uint)TtNodeLightmapSettings.DefaultAtlasSize;
        public float Exposure = BakerLightmapImage.DefaultExposure;
        public float RayBias = 1e-3f;
        public string JobDir;          // null/empty => cache/bake/lightmap（相对当前目录）
        public string LightmapPath;    // null/empty => JobDir/lightmap.png
        public string WorkerPath;      // null/empty => 自动查找 TitanBaker[.exe]
        public string JobName;         // null/empty => scene.Name（再空则 lightmap_direct）
        public int TimeoutMs = 60000;
    }

    /// <summary>一次 lightmap 直接光作业的完整产物。</summary>
    public sealed class BakerLightmapJobOutcome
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
        public BakerWorkerJobOutcome Job;
    }

    /// <summary>按节点烘焙时的单节点参数（实例索引 + 该节点独立图集/曝光设置）。</summary>
    public sealed class BakerLightmapNodeSettings
    {
        public string Name;
        public int[] InstanceIndices = Array.Empty<int>();
        public bool Enabled = true;
        public uint AtlasSize = (uint)TtNodeLightmapSettings.DefaultAtlasSize;
        public float Exposure = BakerLightmapImage.DefaultExposure;
    }

    /// <summary>单节点 lightmap 烘焙结果。</summary>
    public sealed class BakerLightmapNodeResult
    {
        public string Name;
        public string NodeDir;
        public string RequestPath;
        public string ResultPath;
        public string LightmapPath;
        public string WorkerPath;
        public uint Width;
        public uint Height;
        public float Exposure;
        public int TexelCount;
        public byte[] Rgb8;      // 节点图集 RGB8 像素（供场景图集合成）
        public readonly List<BakerLightmapCell> Cells = new List<BakerLightmapCell>();
        public bool Skipped;     // Enabled=false，未参与烘焙
        public bool Succeeded;
        public string Error;
        public BakerWorkerJobOutcome Job;
    }

    /// <summary>按节点烘焙的多节点结果。</summary>
    public sealed class BakerLightmapSceneOutcome
    {
        public string JobDir;
        public string ScenePath;
        public readonly List<BakerLightmapNodeResult> Nodes = new List<BakerLightmapNodeResult>();
        public BakerLightmapSceneAtlasResult SceneAtlas;
    }

    /// <summary>
    /// lightmap 直接光一键作业（引擎侧与 TitanCMD/编辑器共用同一份实现）：
    /// 场景 UV0 光栅化到图集 → 写 scene/request.baker → 拉起独立 TitanBaker worker → 读回 float 辐照度 → 输出 RGB8 PNG。
    /// 只依赖契约与纯 C# 工具，不依赖引擎运行时（Run(TtScene) 重载除外：仅负责先调用导出器）。
    /// </summary>
    public static class BakerLightmapJob
    {
        /// <summary>定位 TitanBaker worker：显式路径优先；否则在调用方同目录及仓库托管产物目录下查找。</summary>
        public static string ResolveWorkerPath(string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath))
            {
                if (!File.Exists(explicitPath))
                    throw new FileNotFoundException($"TitanBaker worker not found: {explicitPath}", explicitPath);
                return Path.GetFullPath(explicitPath);
            }

            var candidates = new List<string>();
            var tfm = EngineNS.Editor.TtTitanBuildOutput.GetAssemblyTargetFramework();
            void AddCandidates(string dir)
            {
                if (string.IsNullOrEmpty(dir))
                    return;
                candidates.Add(Path.Combine(dir, "TitanBaker.exe"));
                candidates.Add(Path.Combine(dir, "TitanBaker"));
                if (!string.IsNullOrEmpty(tfm))
                    candidates.Add(Path.Combine(dir, "binaries", tfm, "TitanBaker.exe"));
            }
            AddCandidates(AppContext.BaseDirectory);
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var info = new DirectoryInfo(start);
                for (int i = 0; i < 8 && info != null; i++, info = info.Parent)
                    AddCandidates(info.FullName);
            }
            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            throw new FileNotFoundException("TitanBaker.exe not found; build App/CodeTools/TitanBaker or pass Worker=<path>");
        }

        /// <summary>执行一个已有 scene/request 文件的烘焙作业，结果写到 resultDir/result.baker。</summary>
        public static BakerWorkerJobOutcome RunWorker(string scenePath, string requestPath, string resultDir, string workerPath = null, int timeoutMs = 30000)
        {
            if (string.IsNullOrEmpty(scenePath))
                throw new ArgumentException("Scene path is empty", nameof(scenePath));
            if (string.IsNullOrEmpty(requestPath))
                throw new ArgumentException("Request path is empty", nameof(requestPath));
            if (!File.Exists(scenePath))
                throw new FileNotFoundException($"Scene file not found: {scenePath}", scenePath);
            if (!File.Exists(requestPath))
                throw new FileNotFoundException($"Request file not found: {requestPath}", requestPath);

            var dir = string.IsNullOrEmpty(resultDir) ? Path.Combine("cache", "bake", "job") : resultDir;
            dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(dir);

            var resolvedWorker = ResolveWorkerPath(workerPath);
            var fullScene = Path.GetFullPath(scenePath);
            var fullRequest = Path.GetFullPath(requestPath);
            var resultPath = Path.Combine(dir, "result.baker");
            if (File.Exists(resultPath))
                File.Delete(resultPath);

            var psi = new ProcessStartInfo
            {
                FileName = resolvedWorker,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--scene");
            psi.ArgumentList.Add(fullScene);
            psi.ArgumentList.Add("--request");
            psi.ArgumentList.Add(fullRequest);
            psi.ArgumentList.Add("--result");
            psi.ArgumentList.Add(resultPath);

            string stdout;
            string stderr;
            int exitCode;
            using (var process = new Process { StartInfo = psi })
            {
                if (!process.Start())
                    throw new InvalidOperationException($"Failed to start TitanBaker worker: {resolvedWorker}");
                var outTask = process.StandardOutput.ReadToEndAsync();
                var errTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(timeoutMs))
                {
                    try { process.Kill(true); } catch { }
                    throw new TimeoutException($"TitanBaker worker timed out after {timeoutMs} ms: {resolvedWorker}");
                }
                stdout = outTask.GetAwaiter().GetResult();
                stderr = errTask.GetAwaiter().GetResult();
                exitCode = process.ExitCode;
            }

            if (exitCode != 0 || !File.Exists(resultPath))
            {
                throw new InvalidOperationException(
                    $"TitanBaker worker failed (exit={exitCode}, resultExists={File.Exists(resultPath)}): {stderr.Trim()} {stdout.Trim()}".Trim());
            }

            var container = BakerContainer.Load(resultPath, BakerContract.KindResult);
            container.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
            var result = BakerSceneCodec.ResultFromContainer(container);

            return new BakerWorkerJobOutcome
            {
                WorkerPath = resolvedWorker,
                JobDir = dir,
                ScenePath = fullScene,
                RequestPath = fullRequest,
                ResultPath = resultPath,
                ExitCode = exitCode,
                StdOut = stdout,
                StdErr = stderr,
                Result = result,
            };
        }

        /// <summary>对已导出的 BakerScene 执行 LightmapDirect 直接光烘焙并写出 PNG。</summary>
        public static BakerLightmapJobOutcome Run(BakerScene scene, BakerLightmapJobOptions options = null)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            options ??= new BakerLightmapJobOptions();

            var dir = string.IsNullOrEmpty(options.JobDir) ? Path.Combine("cache", "bake", "lightmap") : options.JobDir;
            dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(dir);

            var desc = new BakerLightmapDesc
            {
                Width = options.AtlasSize,
                Height = options.AtlasSize,
                RayBias = options.RayBias,
            };
            desc.Validate();
            if (float.IsNaN(options.Exposure) || float.IsInfinity(options.Exposure) || options.Exposure < 0.0f)
                throw new ArgumentOutOfRangeException(nameof(options), $"Invalid exposure {options.Exposure}");
            if (options.TimeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), $"Invalid timeout {options.TimeoutMs}");

            var texels = BakerLightmapAtlas.Rasterize(scene, desc.Width, desc.Height);
            if (texels.Count == 0)
                throw new InvalidOperationException($"Lightmap rasterization covered 0 texels (atlas={desc.Width}x{desc.Height}); check mesh UV0");

            var jobName = !string.IsNullOrEmpty(options.JobName)
                ? options.JobName
                : (string.IsNullOrEmpty(scene.Name) ? "lightmap_direct" : scene.Name);
            var request = new BakerBakeRequest
            {
                JobName = jobName,
                TaskKind = EBakerTaskKind.LightmapDirect,
                Seed = 1,
                Lightmap = desc,
            };
            request.LightmapTexels.AddRange(texels);

            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            BakerSceneCodec.ToContainer(scene).Save(scenePath);
            BakerSceneCodec.ToContainer(request).Save(requestPath);

            var job = RunWorker(scenePath, requestPath, dir, options.WorkerPath, options.TimeoutMs);
            if (job.Result.TaskKind != EBakerTaskKind.LightmapDirect)
                throw new InvalidOperationException($"Lightmap result task kind mismatch: {job.Result.TaskKind}");

            var rgb = BakerLightmapImage.BuildRgb8(desc, job.Result.LightmapResults, options.Exposure);
            var pngPath = string.IsNullOrEmpty(options.LightmapPath) ? Path.Combine(dir, "lightmap.png") : Path.GetFullPath(options.LightmapPath);
            BakerLightmapImage.SaveRgb8Png(pngPath, desc.Width, desc.Height, rgb);

            return new BakerLightmapJobOutcome
            {
                JobDir = dir,
                ScenePath = scenePath,
                RequestPath = requestPath,
                ResultPath = job.ResultPath,
                LightmapPath = pngPath,
                WorkerPath = job.WorkerPath,
                Width = desc.Width,
                Height = desc.Height,
                Exposure = options.Exposure,
                TexelCount = texels.Count,
                Job = job,
            };
        }

        /// <summary>
        /// 按节点分批烘焙：每个启用节点用自己的实例子集与独立图集/曝光参数，
        /// 每实例一个 cell（UV bbox 归一化仿射映射）布局后各自输出 nodes/&lt;节点目录&gt;/lightmap.png；禁用节点跳过，
        /// 单节点失败（非法参数/0 texel/worker 异常）记录到 Error 不中断其他节点；
        /// 全部节点完成后把成功节点图集合成场景级 scene_lightmap.png 与 scene_lightmap.json（outcome.SceneAtlas）。
        /// </summary>
        public static BakerLightmapSceneOutcome RunPerNode(BakerScene scene, IReadOnlyList<BakerLightmapNodeSettings> nodes, BakerLightmapJobOptions options = null)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            if (nodes == null)
                throw new ArgumentNullException(nameof(nodes));
            options ??= new BakerLightmapJobOptions();
            if (options.TimeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), $"Invalid timeout {options.TimeoutMs}");
            scene.Validate();

            var dir = string.IsNullOrEmpty(options.JobDir) ? Path.Combine("cache", "bake", "lightmap") : options.JobDir;
            dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(dir);

            var scenePath = Path.Combine(dir, "scene.baker");
            BakerSceneCodec.ToContainer(scene).Save(scenePath);

            var outcome = new BakerLightmapSceneOutcome
            {
                JobDir = dir,
                ScenePath = scenePath,
            };
            string baseJobName = !string.IsNullOrEmpty(options.JobName)
                ? options.JobName
                : (string.IsNullOrEmpty(scene.Name) ? "lightmap_direct" : scene.Name);
            string resolvedWorker = null;

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                string nodeName = node?.Name ?? string.Empty;
                var nodeDir = Path.Combine(dir, "nodes", SanitizeNodeDirName(nodeName, i));
                var nodeResult = new BakerLightmapNodeResult
                {
                    Name = nodeName,
                    NodeDir = nodeDir,
                    Exposure = BakerLightmapImage.DefaultExposure,
                };
                outcome.Nodes.Add(nodeResult);

                if (node == null)
                {
                    nodeResult.Error = "Node settings is null";
                    continue;
                }
                if (!node.Enabled)
                {
                    nodeResult.Skipped = true;
                    continue;
                }

                try
                {
                    var desc = new BakerLightmapDesc
                    {
                        Width = node.AtlasSize,
                        Height = node.AtlasSize,
                        RayBias = options.RayBias,
                    };
                    desc.Validate();
                    if (float.IsNaN(node.Exposure) || float.IsInfinity(node.Exposure) || node.Exposure < 0.0f)
                        throw new ArgumentOutOfRangeException(nameof(nodes), $"Invalid exposure {node.Exposure}");
                    nodeResult.Width = desc.Width;
                    nodeResult.Height = desc.Height;
                    nodeResult.Exposure = node.Exposure;

                    var texels = BakerLightmapSceneLayout.RasterizeNode(
                        scene, i, nodeName, node.InstanceIndices ?? Array.Empty<int>(), desc.Width, out var layout);
                    if (texels.Count == 0)
                        throw new InvalidOperationException($"Lightmap rasterization covered 0 texels (atlas={desc.Width}x{desc.Height})");
                    desc.Width = layout.Width;
                    desc.Height = layout.Height;
                    desc.Validate();
                    nodeResult.Width = layout.Width;
                    nodeResult.Height = layout.Height;
                    nodeResult.TexelCount = texels.Count;
                    nodeResult.Cells.AddRange(layout.Cells);
                    foreach (var cell in nodeResult.Cells)
                        cell.Exposure = node.Exposure;

                    Directory.CreateDirectory(nodeDir);
                    var request = new BakerBakeRequest
                    {
                        JobName = string.IsNullOrEmpty(nodeName) ? $"{baseJobName}/node_{i}" : $"{baseJobName}/{nodeName}",
                        TaskKind = EBakerTaskKind.LightmapDirect,
                        Seed = 1,
                        Lightmap = desc,
                    };
                    request.LightmapTexels.AddRange(texels);

                    var requestPath = Path.Combine(nodeDir, "request.baker");
                    BakerSceneCodec.ToContainer(request).Save(requestPath);

                    resolvedWorker ??= ResolveWorkerPath(options.WorkerPath);
                    var job = RunWorker(scenePath, requestPath, nodeDir, resolvedWorker, options.TimeoutMs);
                    if (job.Result.TaskKind != EBakerTaskKind.LightmapDirect)
                        throw new InvalidOperationException($"Lightmap result task kind mismatch: {job.Result.TaskKind}");

                    var rgb = BakerLightmapImage.BuildRgb8(desc, job.Result.LightmapResults, node.Exposure);
                    var pngPath = Path.Combine(nodeDir, "lightmap.png");
                    BakerLightmapImage.SaveRgb8Png(pngPath, desc.Width, desc.Height, rgb);

                    nodeResult.RequestPath = requestPath;
                    nodeResult.ResultPath = job.ResultPath;
                    nodeResult.LightmapPath = pngPath;
                    nodeResult.WorkerPath = job.WorkerPath;
                    nodeResult.Job = job;
                    nodeResult.Rgb8 = rgb;
                    nodeResult.Succeeded = true;
                }
                catch (Exception ex)
                {
                    nodeResult.Error = ex.Message;
                    nodeResult.Succeeded = false;
                }
            }

            var sceneName = string.IsNullOrEmpty(scene.Name) ? baseJobName : scene.Name;
            var sceneAtlas = BakerLightmapSceneLayout.BuildSceneAtlas(sceneName, outcome.Nodes);
            if (sceneAtlas != null)
            {
                var sceneAtlasPng = Path.Combine(dir, "scene_lightmap.png");
                BakerLightmapImage.SaveRgb8Png(sceneAtlasPng, sceneAtlas.Width, sceneAtlas.Height, sceneAtlas.Rgb8);
                sceneAtlas.PngPath = sceneAtlasPng;
                var sceneAtlasMeta = Path.Combine(dir, "scene_lightmap.json");
                File.WriteAllText(sceneAtlasMeta, sceneAtlas.MetaJson);
                sceneAtlas.MetaPath = sceneAtlasMeta;
                outcome.SceneAtlas = sceneAtlas;
            }
            return outcome;
        }

        /// <summary>节点输出子目录名前缀（形如 "&lt;安全节点名&gt;_"），用于从磁盘定位某节点的烘焙产物。</summary>
        public static string GetNodeDirNamePrefix(string name)
        {
            var probe = SanitizeNodeDirName(name, 0);
            var idx = probe.LastIndexOf('_');
            return idx >= 0 ? probe.Substring(0, idx + 1) : probe;
        }

        static string SanitizeNodeDirName(string name, int index)
        {
            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(name))
            {
                for (int i = 0; i < name.Length && sb.Length < 48; i++)
                {
                    char c = name[i];
                    if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                        sb.Append(c);
                    else
                        sb.Append('_');
                }
            }
            if (sb.Length == 0)
                sb.Append("node");
            sb.Append('_');
            sb.Append(index);
            return sb.ToString();
        }

        /// <summary>对引擎场景直接执行 lightmap 直接光烘焙：先导出 BakerScene，再走 Run(BakerScene)。</summary>
        public static BakerLightmapJobOutcome Run(TtScene scene, BakerLightmapJobOptions options = null)
        {
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));
            var bakerScene = TtBakeSceneExporter.Export(scene);
            return Run(bakerScene, options);
        }
    }
}
