using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using EngineNS.Bricks.Bake;
using NUnit.Framework;
using ProjectCooker;
using ProjectCooker.Command;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerEndToEndTests
{
    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_e2e_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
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

    [Test]
    public void ResolveWorkerPath_ExplicitAndAuto_ReturnsExistingExe()
    {
        var explicitExe = Path.Combine(FindRepoRoot(), "binaries", EngineNS.Editor.TtTitanBuildOutput.GetAssemblyTargetFramework(), "TitanBaker.exe");
        Assert.That(File.Exists(explicitExe), Is.True, $"TitanBaker.exe missing at {explicitExe}");

        Assert.That(TtBakerJobRunner.ResolveWorkerPath(explicitExe), Is.EqualTo(Path.GetFullPath(explicitExe)));
        var auto = TtBakerJobRunner.ResolveWorkerPath(null);
        Assert.That(File.Exists(auto), Is.True);
        Assert.That(Path.GetFileNameWithoutExtension(auto), Is.EqualTo("TitanBaker"));
    }

    [Test]
    public void ResolveWorkerPath_MissingExplicit_Throws()
    {
        Assert.Throws<FileNotFoundException>(() => TtBakerJobRunner.ResolveWorkerPath(Path.Combine(Path.GetTempPath(), "no_such_titan_baker.exe")));
    }

    [Test]
    public void RunSyntheticJob_WritesFilesRunsWorkerAndValidatesResult()
    {
        var dir = TempDir();
        try
        {
            var outcome = TtBakerJobRunner.RunSyntheticJob(dir);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.ExitCode, Is.EqualTo(0));
                Assert.That(outcome.ScenePath, Is.EqualTo(Path.Combine(Path.GetFullPath(dir), "scene.baker")));
                Assert.That(outcome.RequestPath, Is.EqualTo(Path.Combine(Path.GetFullPath(dir), "request.baker")));
                Assert.That(outcome.ResultPath, Is.EqualTo(Path.Combine(Path.GetFullPath(dir), "result.baker")));
                Assert.That(File.Exists(outcome.ScenePath), Is.True);
                Assert.That(File.Exists(outcome.RequestPath), Is.True);
                Assert.That(File.Exists(outcome.ResultPath), Is.True);
                Assert.That(outcome.Result.JobName, Is.EqualTo(TtBakerJobRunner.SyntheticJobName));
                Assert.That(outcome.Result.RayResults.Count, Is.EqualTo(3));
                Assert.That(outcome.StdOut, Does.Contain("rays=3"));
            });

            // 结果文件用引擎侧（非别名 worker）编解码再读一遍，确认跨程序集布局一致
            var container = BakerContainer.Load(outcome.ResultPath, BakerContract.KindResult);
            container.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
            var result = BakerSceneCodec.ResultFromContainer(container);
            TtBakerJobRunner.ValidateSyntheticResult(result);

            // 场景/request 文件也应是引擎侧能读回的合法容器
            var scene = BakerSceneCodec.SceneFromContainer(BakerContainer.Load(outcome.ScenePath, BakerContract.KindScene));
            Assert.That(scene.Geometries.Count, Is.EqualTo(1));
            Assert.That(scene.Instances.Count, Is.EqualTo(2));
            // 重定心：第一个实例世界原点 (1000,0,0) - WorldOriginOffset(1000,0,0) => 局部 (0,0,0)
            Assert.That(scene.Instances[0].Transform.Origin.X, Is.EqualTo(0));
            Assert.That(scene.Instances[1].Transform.Origin.X, Is.EqualTo(10));
            Assert.That(scene.Lights[0].Position.X, Is.EqualTo(3));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunSyntheticJob_OverwritesStaleResultFile()
    {
        var dir = TempDir();
        try
        {
            var stale = Path.Combine(dir, "result.baker");
            File.WriteAllBytes(stale, new byte[] { 1, 2, 3, 4 });
            var outcome = TtBakerJobRunner.RunSyntheticJob(dir);
            Assert.That(outcome.ExitCode, Is.EqualTo(0));
            TtBakerJobRunner.ValidateSyntheticResult(outcome.Result);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunJob_BadSceneHash_FailsWithWorkerMessage()
    {
        var dir = TempDir();
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");

            var scene = new BakerScene { Name = "bad_hash" };
            scene.Geometries.Add(new BakerGeometry
            {
                Name = "tri",
                Positions = new[] { new BakerVec3(0, 0, 0), new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0) },
                Indices = new uint[] { 0, 1, 2 },
            });
            scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
            var sceneContainer = BakerSceneCodec.ToContainer(scene);
            sceneContainer.ExporterHash = BakerContract.ExporterHash + 7;
            sceneContainer.Save(scenePath);

            var request = new BakerBakeRequest { JobName = "bad_hash", TaskKind = EBakerTaskKind.RayProbe };
            request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(0.25f, 0.25f, 1), new BakerVec3(0, 0, -1)));
            BakerSceneCodec.ToContainer(request).Save(requestPath);

            var ex = Assert.Throws<InvalidOperationException>(() => TtBakerJobRunner.RunJob(scenePath, requestPath, dir));
            Assert.That(ex.Message, Does.Contain("hash mismatch"));
            Assert.That(File.Exists(Path.Combine(dir, "result.baker")), Is.False);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunJob_MissingInputFile_ThrowsFileNotFound()
    {
        var dir = TempDir();
        try
        {
            Assert.Throws<FileNotFoundException>(() => TtBakerJobRunner.RunJob(Path.Combine(dir, "nope.baker"), Path.Combine(dir, "req.baker"), dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void ValidateSyntheticResult_DetectsCorruption()
    {
        var ok = new BakerBakeResult { JobName = TtBakerJobRunner.SyntheticJobName, TaskKind = EBakerTaskKind.RayProbe, Seed = 1 };
        ok.RayResults.Add(new BakerRayResult
        {
            Hit = true, T = 1, InstanceIndex = 0, GeometryIndex = 0, TriangleIndex = 0,
            Position = new BakerVec3(0.25f, 0.25f, 0), Normal = new BakerVec3(0, 0, 1), UV = new BakerVec2(0.25f, 0.25f),
        });
        ok.RayResults.Add(new BakerRayResult
        {
            Hit = true, T = 1, InstanceIndex = 1, GeometryIndex = 0, TriangleIndex = 0,
            Position = new BakerVec3(10.25f, 0.25f, 0), Normal = new BakerVec3(0, 0, 1),
        });
        ok.RayResults.Add(new BakerRayResult { Hit = false });
        Assert.DoesNotThrow(() => TtBakerJobRunner.ValidateSyntheticResult(ok));

        var bad = new BakerBakeResult { JobName = TtBakerJobRunner.SyntheticJobName, TaskKind = EBakerTaskKind.RayProbe, Seed = 1 };
        bad.RayResults.Add(new BakerRayResult { Hit = false });
        Assert.Throws<InvalidOperationException>(() => TtBakerJobRunner.ValidateSyntheticResult(bad));
        Assert.Throws<InvalidOperationException>(() => TtBakerJobRunner.ValidateSyntheticResult(null));
    }

    [Test]
    public void BakeCommand_DispatchedThroughTitanCMDProgram_ReturnsZero()
    {
        var dir = TempDir();
        try
        {
            var programType = typeof(TtCommandExecutionPolicy).Assembly.GetType("ProjectCooker.Program");
            Assert.That(programType, Is.Not.Null);
            var execute = programType.GetMethod("ExecuteCommandAsync", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(execute, Is.Not.Null);

            var args = new[] { "JobDir=" + dir };
            var task = (Task<int>)execute.Invoke(null, new object[] { "Bake", args });
            Assert.That(task.Wait(60000), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(task.Result, Is.EqualTo(0));
                Assert.That(File.Exists(Path.Combine(dir, "result.baker")), Is.True);
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void BakeCommandType_ExistsAndHasExpectedShape()
    {
        var commandType = typeof(TtCommandExecutionPolicy).Assembly.GetType("ProjectCooker.Command.TtBaker");
        Assert.That(commandType, Is.Not.Null);
        var execute = commandType.GetMethod("ExecuteCommand");
        Assert.That(execute?.ReturnType, Is.EqualTo(typeof(EngineNS.Thread.Async.TtTask<int>)));
    }
}
