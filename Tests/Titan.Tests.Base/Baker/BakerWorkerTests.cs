extern alias TitanBaker;
using System;
using System.IO;
using EngineNS.Bricks.Bake;
using NUnit.Framework;
using TB = TitanBaker::EngineNS.Bricks.Bake;
using TBW = TitanBaker::EngineNS.Bricks.Bake.Worker;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerWorkerTests
{
    static TB.BakerGeometry Triangle(string name = "tri")
    {
        return new TB.BakerGeometry
        {
            Name = name,
            Positions = new[]
            {
                new TB.BakerVec3(0, 0, 0),
                new TB.BakerVec3(1, 0, 0),
                new TB.BakerVec3(0, 1, 0),
            },
            Normals = new[]
            {
                new TB.BakerVec3(0, 0, 1),
                new TB.BakerVec3(0, 0, 1),
                new TB.BakerVec3(0, 0, 1),
            },
            UVs = new[]
            {
                new TB.BakerVec2(0, 0),
                new TB.BakerVec2(1, 0),
                new TB.BakerVec2(0, 1),
            },
            Indices = new uint[] { 0, 1, 2 },
        };
    }

    static TB.BakerTransform Translate(float x, float y, float z)
    {
        return new TB.BakerTransform(
            new TB.BakerVec3(1, 0, 0), new TB.BakerVec3(0, 1, 0), new TB.BakerVec3(0, 0, 1),
            new TB.BakerVec3(x, y, z));
    }

    static TB.BakerScene SceneWith(TB.BakerGeometry geo, params TB.BakerTransform[] transforms)
    {
        var scene = new TB.BakerScene { Name = "worker_test" };
        scene.Geometries.Add(geo);
        for (int i = 0; i < transforms.Length; i++)
            scene.Instances.Add(new TB.BakerInstance { GeometryIndex = 0, Transform = transforms[i] });
        return scene;
    }

    [Test]
    public void Tracer_SingleTriangle_ReturnsHitPositionNormalUV()
    {
        var tracer = new TBW.BakerTracer(SceneWith(Triangle(), TB.BakerTransform.Identity));
        var hit = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 0, 100));

        Assert.Multiple(() =>
        {
            Assert.That(hit.Hit, Is.True);
            Assert.That(hit.T, Is.EqualTo(1.0f).Within(1e-4f));
            Assert.That(hit.InstanceIndex, Is.EqualTo(0u));
            Assert.That(hit.GeometryIndex, Is.EqualTo(0u));
            Assert.That(hit.TriangleIndex, Is.EqualTo(0u));
            Assert.That(hit.Position.X, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(hit.Position.Y, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(hit.Position.Z, Is.EqualTo(0.0f).Within(1e-4f));
            Assert.That(hit.Normal.Z, Is.EqualTo(1.0f).Within(1e-4f));
            Assert.That(hit.UV.X, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(hit.UV.Y, Is.EqualTo(0.25f).Within(1e-4f));
        });
    }

    [Test]
    public void Tracer_MissAndTRangeClipping()
    {
        var tracer = new TBW.BakerTracer(SceneWith(Triangle(), TB.BakerTransform.Identity));

        var miss = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(2, 2, 1), new TB.BakerVec3(0, 0, -1), 0, 100));
        Assert.Multiple(() =>
        {
            Assert.That(miss.Hit, Is.False);
            Assert.That(miss.T, Is.EqualTo(100f));
            Assert.That(miss.InstanceIndex, Is.EqualTo(uint.MaxValue));
        });

        var tooFar = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 0, 0.5f));
        Assert.That(tooFar.Hit, Is.False);

        var tooNear = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 1.5f, 100));
        Assert.That(tooNear.Hit, Is.False);

        var inside = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 0.5f, 1.5f));
        Assert.That(inside.Hit, Is.True);
    }

    [Test]
    public void Tracer_MultipleInstances_ReturnsNearestHit()
    {
        var scene = SceneWith(Triangle(), Translate(0, 0, 2), Translate(0, 0, 0));
        var tracer = new TBW.BakerTracer(scene);
        var hit = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 5), new TB.BakerVec3(0, 0, -1), 0, 100));
        Assert.Multiple(() =>
        {
            Assert.That(hit.Hit, Is.True);
            Assert.That(hit.InstanceIndex, Is.EqualTo(0u));
            Assert.That(hit.T, Is.EqualTo(3.0f).Within(1e-4f));
            Assert.That(hit.Position.Z, Is.EqualTo(2.0f).Within(1e-4f));
        });
    }

    [Test]
    public void Tracer_TransformedInstance_AppliesRotationScaleAndNormalTransform()
    {
        // 绕 Z 轴 90 度旋转：(x,y) -> (-y,x)
        var rotated = new TB.BakerTransform(
            new TB.BakerVec3(0, 1, 0),
            new TB.BakerVec3(-1, 0, 0),
            new TB.BakerVec3(0, 0, 1),
            new TB.BakerVec3(0, 0, 0));
        var tracer = new TBW.BakerTracer(SceneWith(Triangle(), rotated));
        // 世界点 (-0.25, 0.25, 0) 对应局部 (0.25, 0.25, 0)
        var hit = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(-0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 0, 100));
        Assert.Multiple(() =>
        {
            Assert.That(hit.Hit, Is.True);
            Assert.That(hit.Position.X, Is.EqualTo(-0.25f).Within(1e-4f));
            Assert.That(hit.Position.Y, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(hit.Normal.Z, Is.EqualTo(1.0f).Within(1e-4f));
            Assert.That(hit.UV.X, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(hit.UV.Y, Is.EqualTo(0.25f).Within(1e-4f));
        });

        // 非均匀缩放 (2,1,3) + 平移 (5,0,0)
        var scaled = new TB.BakerTransform(
            new TB.BakerVec3(2, 0, 0),
            new TB.BakerVec3(0, 1, 0),
            new TB.BakerVec3(0, 0, 3),
            new TB.BakerVec3(5, 0, 0));
        var scaledTracer = new TBW.BakerTracer(SceneWith(Triangle(), scaled));
        var scaledHit = scaledTracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(5.5f, 0.25f, 10), new TB.BakerVec3(0, 0, -1), 0, 100));
        Assert.Multiple(() =>
        {
            Assert.That(scaledHit.Hit, Is.True);
            Assert.That(scaledHit.T, Is.EqualTo(10.0f).Within(1e-4f));
            Assert.That(scaledHit.Position.X, Is.EqualTo(5.5f).Within(1e-4f));
            Assert.That(scaledHit.Normal.Z, Is.EqualTo(1.0f).Within(1e-4f));
        });
    }

    [Test]
    public void Tracer_DegenerateInstanceTransform_IsSkipped()
    {
        var degenerate = new TB.BakerTransform(
            new TB.BakerVec3(1, 0, 0),
            new TB.BakerVec3(2, 0, 0),
            new TB.BakerVec3(0, 0, 1),
            new TB.BakerVec3(0, 0, 0));
        var tracer = new TBW.BakerTracer(SceneWith(Triangle(), degenerate));
        var hit = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 0, 100));
        Assert.That(hit.Hit, Is.False);
    }

    [Test]
    public void Tracer_BackFaceHit_FlipsNormalTowardRay()
    {
        var tracer = new TBW.BakerTracer(SceneWith(Triangle(), TB.BakerTransform.Identity));
        var hit = tracer.Intersect(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, -1), new TB.BakerVec3(0, 0, 1), 0, 100));
        Assert.Multiple(() =>
        {
            Assert.That(hit.Hit, Is.True);
            Assert.That(hit.Normal.Z, Is.EqualTo(-1.0f).Within(1e-4f));
        });
    }

    [Test]
    public void Tracer_GridMesh_ExhaustiveBvhLookups()
    {
        // 6x6 单元网格（72 个三角形）覆盖 BVH 递归划分；每格中心垂直射线命中且 UV 正确
        const int N = 6;
        var geo = new TB.BakerGeometry { Name = "grid" };
        int side = N + 1;
        geo.Positions = new TB.BakerVec3[side * side];
        geo.UVs = new TB.BakerVec2[side * side];
        for (int y = 0; y <= N; y++)
        {
            for (int x = 0; x <= N; x++)
            {
                int idx = y * side + x;
                geo.Positions[idx] = new TB.BakerVec3(x, y, 0);
                geo.UVs[idx] = new TB.BakerVec2((float)x / N, (float)y / N);
            }
        }
        var indices = new System.Collections.Generic.List<uint>();
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                uint i0 = (uint)(y * side + x);
                uint i1 = (uint)(y * side + x + 1);
                uint i2 = (uint)((y + 1) * side + x + 1);
                uint i3 = (uint)((y + 1) * side + x);
                indices.Add(i0); indices.Add(i1); indices.Add(i2);
                indices.Add(i0); indices.Add(i2); indices.Add(i3);
            }
        }
        geo.Indices = indices.ToArray();

        var tracer = new TBW.BakerTracer(SceneWith(geo, TB.BakerTransform.Identity));
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                var ray = new TB.BakerProbeRay(
                    new TB.BakerVec3(x + 0.5f, y + 0.5f, 3),
                    new TB.BakerVec3(0, 0, -1),
                    0, 100);
                var hit = tracer.Intersect(ray);
                Assert.That(hit.Hit, Is.True, $"cell ({x},{y}) should hit");
                Assert.That(hit.T, Is.EqualTo(3.0f).Within(1e-4f));
                Assert.That(hit.Position.X, Is.EqualTo(x + 0.5f).Within(1e-4f));
                Assert.That(hit.Position.Y, Is.EqualTo(y + 0.5f).Within(1e-4f));
                Assert.That(hit.UV.X, Is.EqualTo((x + 0.5f) / N).Within(1e-4f));
                Assert.That(hit.UV.Y, Is.EqualTo((y + 0.5f) / N).Within(1e-4f));
            }
        }
    }

    [Test]
    public void Tracer_TraceAll_ValidatesTaskKindAndCopiesHeader()
    {
        var tracer = new TBW.BakerTracer(SceneWith(Triangle(), TB.BakerTransform.Identity));
        var request = new TB.BakerBakeRequest { JobName = "job-all", TaskKind = TB.EBakerTaskKind.RayProbe, Seed = 99 };
        request.ProbeRays.Add(new TB.BakerProbeRay(new TB.BakerVec3(0.25f, 0.25f, 1), new TB.BakerVec3(0, 0, -1), 0, 100));
        request.ProbeRays.Add(new TB.BakerProbeRay(new TB.BakerVec3(4, 4, 1), new TB.BakerVec3(0, 0, -1), 0, 100));

        var result = tracer.TraceAll(request);
        Assert.Multiple(() =>
        {
            Assert.That(result.JobName, Is.EqualTo("job-all"));
            Assert.That(result.Seed, Is.EqualTo(99u));
            Assert.That(result.TaskKind, Is.EqualTo(TB.EBakerTaskKind.RayProbe));
            Assert.That(result.RayResults.Count, Is.EqualTo(2));
            Assert.That(result.RayResults[0].Hit, Is.True);
            Assert.That(result.RayResults[1].Hit, Is.False);
        });

        var unsupported = new TB.BakerBakeRequest { TaskKind = TB.EBakerTaskKind.AO };
        Assert.Throws<NotSupportedException>(() => tracer.TraceAll(unsupported));
    }

    [Test]
    public void SelfTest_Run_ReturnsTrue()
    {
        Assert.That(TBW.BakerSelfTest.Run(), Is.True);
    }

    [Test]
    public void App_CommandLineFlags_ReturnExpectedExitCodes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TBW.BakerWorkerApp.Run(new[] { "--selftest" }), Is.EqualTo(0));
            Assert.That(TBW.BakerWorkerApp.Run(new[] { "--version" }), Is.EqualTo(0));
            Assert.That(TBW.BakerWorkerApp.Run(Array.Empty<string>()), Is.EqualTo(2));
            Assert.That(TBW.BakerWorkerApp.Run(new[] { "--scene", "a" }), Is.EqualTo(2));
        });
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EngineAll.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found");
    }

    static BakerScene MakeEngineScene()
    {
        var scene = new BakerScene { Name = "job_scene", WorldOriginOffset = new BakerVec3(0, 0, 0) };
        scene.Geometries.Add(new BakerGeometry
        {
            Name = "tri",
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
        });
        scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
        return scene;
    }

    static BakerBakeRequest MakeEngineRequest()
    {
        var request = new BakerBakeRequest { JobName = "job01", TaskKind = EBakerTaskKind.RayProbe, Seed = 5 };
        request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(0.25f, 0.25f, 1), new BakerVec3(0, 0, -1), 0, 100));
        request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(3, 3, 1), new BakerVec3(0, 0, -1), 0, 100));
        return request;
    }

    [Test]
    public void WorkerApp_RunJob_EndToEndFilesWrittenByEngineCodec()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_worker_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            var resultPath = Path.Combine(dir, "result.baker");
            BakerSceneCodec.ToContainer(MakeEngineScene()).Save(scenePath);
            BakerSceneCodec.ToContainer(MakeEngineRequest()).Save(requestPath);

            int exit = TBW.BakerWorkerApp.Run(new[] { "--scene", scenePath, "--request", requestPath, "--result", resultPath });
            Assert.That(exit, Is.EqualTo(0));
            Assert.That(File.Exists(resultPath), Is.True);

            var resultContainer = BakerContainer.Load(resultPath, BakerContract.KindResult);
            resultContainer.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
            var result = BakerSceneCodec.ResultFromContainer(resultContainer);
            Assert.Multiple(() =>
            {
                Assert.That(result.JobName, Is.EqualTo("job01"));
                Assert.That(result.Seed, Is.EqualTo(5u));
                Assert.That(result.RayResults.Count, Is.EqualTo(2));
                Assert.That(result.RayResults[0].Hit, Is.True);
                Assert.That(result.RayResults[0].T, Is.EqualTo(1.0f).Within(1e-4f));
                Assert.That(result.RayResults[0].Position.X, Is.EqualTo(0.25f).Within(1e-4f));
                Assert.That(result.RayResults[0].Normal.Z, Is.EqualTo(1.0f).Within(1e-4f));
                Assert.That(result.RayResults[1].Hit, Is.False);
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void WorkerApp_RunJob_HashMismatchRejectedWithoutResult()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_worker_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            var resultPath = Path.Combine(dir, "result.baker");

            var badScene = BakerSceneCodec.ToContainer(MakeEngineScene());
            badScene.ExporterHash = BakerContract.ExporterHash + 1;
            badScene.Save(scenePath);
            BakerSceneCodec.ToContainer(MakeEngineRequest()).Save(requestPath);

            Assert.That(() => TBW.BakerWorkerApp.RunJob(scenePath, requestPath, resultPath),
                Throws.Exception.With.Message.Contains("hash mismatch"));
            Assert.That(TBW.BakerWorkerApp.Run(new[] { $"--scene={scenePath}", $"--request={requestPath}", $"--result={resultPath}" }), Is.EqualTo(1));
            Assert.That(File.Exists(resultPath), Is.False);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void WorkerApp_RunJob_UnsupportedTaskKindRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_worker_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            var resultPath = Path.Combine(dir, "result.baker");
            BakerSceneCodec.ToContainer(MakeEngineScene()).Save(scenePath);
            var request = MakeEngineRequest();
            request.TaskKind = EBakerTaskKind.AO;
            BakerSceneCodec.ToContainer(request).Save(requestPath);

            Assert.That(() => TBW.BakerWorkerApp.RunJob(scenePath, requestPath, resultPath),
                Throws.TypeOf<NotSupportedException>());
            Assert.That(File.Exists(resultPath), Is.False);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void WorkerExecutable_SelfTestViaProcess_ExitsZero()
    {
        var exe = Path.Combine(FindRepoRoot(), "binaries", EngineNS.Editor.TtTitanBuildOutput.GetAssemblyTargetFramework(), "TitanBaker.exe");
        Assert.That(File.Exists(exe), Is.True, $"TitanBaker.exe not found at {exe}");

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe,
            Arguments = "--selftest",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = System.Diagnostics.Process.Start(psi);
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.That(process.WaitForExit(30000), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(process.ExitCode, Is.EqualTo(0), string.IsNullOrEmpty(stderr) ? stdout : stderr);
            Assert.That(stdout, Does.Contain("OK"));
        });
    }
}
