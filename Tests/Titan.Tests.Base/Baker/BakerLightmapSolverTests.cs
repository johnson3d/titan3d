extern alias TitanBaker;
using System;
using System.IO;
using EngineNS.Bricks.Bake;
using NUnit.Framework;
using TB = TitanBaker::EngineNS.Bricks.Bake;
using TBW = TitanBaker::EngineNS.Bricks.Bake.Worker;

namespace EngineNS.Tests.Baker;

/// <summary>Worker 直接光 lightmap 求解（LightmapDirect）的数值断言。</summary>
[TestFixture]
public class BakerLightmapSolverTests
{
    static TB.BakerGeometry QuadXZ(float y, float halfSize)
    {
        return new TB.BakerGeometry
        {
            Name = "quad_xz",
            Positions = new[]
            {
                new TB.BakerVec3(-halfSize, y, -halfSize),
                new TB.BakerVec3(halfSize, y, -halfSize),
                new TB.BakerVec3(halfSize, y, halfSize),
                new TB.BakerVec3(-halfSize, y, halfSize),
            },
            Normals = new[]
            {
                new TB.BakerVec3(0, 1, 0),
                new TB.BakerVec3(0, 1, 0),
                new TB.BakerVec3(0, 1, 0),
                new TB.BakerVec3(0, 1, 0),
            },
            UVs = new[]
            {
                new TB.BakerVec2(0, 1),
                new TB.BakerVec2(0, 0),
                new TB.BakerVec2(1, 0),
                new TB.BakerVec2(1, 1),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    static TB.BakerScene FloorScene(params TB.BakerLight[] lights)
    {
        var scene = new TB.BakerScene { Name = "lm_scene" };
        scene.Geometries.Add(QuadXZ(0, 5));
        scene.Instances.Add(new TB.BakerInstance { GeometryIndex = 0, Transform = TB.BakerTransform.Identity });
        for (int i = 0; i < lights.Length; i++)
            scene.Lights.Add(lights[i]);
        return scene;
    }

    static TBW.BakerDirectLightSolver MakeSolver(TB.BakerScene scene)
    {
        return new TBW.BakerDirectLightSolver(scene, new TBW.BakerTracer(scene));
    }

    static TB.BakerVec3 IrradianceAt(TB.BakerScene scene, TB.BakerVec3 pos, TB.BakerVec3 normal, float bias = 0.01f)
    {
        return MakeSolver(scene).ShadeTexel(pos, normal, bias);
    }

    static void AssertVec(TB.BakerVec3 actual, float ex, float ey, float ez, float tol = 1e-4f)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.X, Is.EqualTo(ex).Within(tol), "X");
            Assert.That(actual.Y, Is.EqualTo(ey).Within(tol), "Y");
            Assert.That(actual.Z, Is.EqualTo(ez).Within(tol), "Z");
        });
    }

    [Test]
    public void Directional_FacingFloor_ReturnsIntensity()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Directional,
            Direction = new TB.BakerVec3(0, -1, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 2.0f,
        });
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(irr, 2.0f, 2.0f, 2.0f);
    }

    [Test]
    public void Directional_TiltedLight_AppliesNormalCosineAndColor()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Directional,
            Direction = TB.BakerMath.Normalize(new TB.BakerVec3(1, -1, 0)),
            Color = new TB.BakerVec3(1.0f, 0.5f, 0.25f),
            Intensity = 1.0f,
        });
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        float cos = (float)(1.0 / System.Math.Sqrt(2.0));
        AssertVec(irr, cos, cos * 0.5f, cos * 0.25f);
    }

    [Test]
    public void Directional_BackFacingNormal_ReturnsZero()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Directional,
            Direction = new TB.BakerVec3(0, -1, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 5.0f,
        });
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, -1, 0));
        AssertVec(irr, 0, 0, 0);
    }

    [Test]
    public void Directional_Occluder_BlocksShadow()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Directional,
            Direction = new TB.BakerVec3(0, -1, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 3.0f,
        });
        scene.Geometries.Add(QuadXZ(1, 5));
        scene.Instances.Add(new TB.BakerInstance { GeometryIndex = 1, Transform = TB.BakerTransform.Identity });

        // 遮挡板只覆盖 x,z in [-5,5]：板下方被遮挡，板外(6,0,0)向上无遮挡
        var blocked = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(blocked, 0, 0, 0);

        var lit = IrradianceAt(scene, new TB.BakerVec3(6, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(lit, 3.0f, 3.0f, 3.0f);
    }

    [Test]
    public void Directional_NonCasterOccluder_DoesNotBlockShadow()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Directional,
            Direction = new TB.BakerVec3(0, -1, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 3.0f,
        });
        scene.Geometries.Add(QuadXZ(1, 5));
        // IsCastShadow=false 的遮挡板不参与阴影射线，但 RayProbe 仍应命中它
        scene.Instances.Add(new TB.BakerInstance
        {
            GeometryIndex = 1,
            Transform = TB.BakerTransform.Identity,
            CastShadow = false,
            AcceptShadow = true,
        });

        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(irr, 3.0f, 3.0f, 3.0f);

        var ray = new TB.BakerProbeRay(new TB.BakerVec3(0, 0.5f, 0), new TB.BakerVec3(0, 1, 0), 0.0f, 10.0f);
        Assert.That(new TBW.BakerTracer(scene).Intersect(ray).Hit, Is.True);
    }

    [Test]
    public void Point_InverseSquareWithRangeWindow()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Point,
            Position = new TB.BakerVec3(0, 2, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 8.0f,
            Range = 10.0f,
        });
        // d=2 => 1/d^2 = 0.25；窗口 (1-(2/10)^4)^2 = 0.99680256
        float expected = 8.0f / 4.0f * 0.99680256f;
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(irr, expected, expected, expected, 1e-4f);
    }

    [Test]
    public void Point_RangeCutoff_AndUnlimitedRange()
    {
        var cut = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Point,
            Position = new TB.BakerVec3(0, 5, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 8.0f,
            Range = 5.0f,
        });
        AssertVec(IrradianceAt(cut, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0)), 0, 0, 0);

        var unlimited = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Point,
            Position = new TB.BakerVec3(0, 5, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 8.0f,
            Range = 0.0f,
        });
        // Range<=0 不做截断也不乘窗口：8 / 25 = 0.32
        AssertVec(IrradianceAt(unlimited, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0)), 0.32f, 0.32f, 0.32f);
    }

    [Test]
    public void Point_Occluder_BlocksShadow()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Point,
            Position = new TB.BakerVec3(0, 2, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 8.0f,
            Range = 0.0f,
        });
        scene.Geometries.Add(QuadXZ(1, 5));
        scene.Instances.Add(new TB.BakerInstance { GeometryIndex = 1, Transform = TB.BakerTransform.Identity });
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(irr, 0, 0, 0);
    }

    static TB.BakerLight MakeSpot()
    {
        const float rad = (float)(System.Math.PI / 180.0);
        return new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Spot,
            Position = new TB.BakerVec3(0, 3, 0),
            Direction = new TB.BakerVec3(0, -1, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 1.0f,
            Range = 0.0f,
            InnerConeCos = (float)System.Math.Cos(10.0 * rad),
            OuterConeCos = (float)System.Math.Cos(30.0 * rad),
        };
    }

    [Test]
    public void Spot_Center_FullIntensityInverseSquare()
    {
        var scene = FloorScene(MakeSpot());
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        float expected = 1.0f / 9.0f; // d=3, cos=1, 在 inner cone 内
        AssertVec(irr, expected, expected, expected, 1e-4f);
    }

    [Test]
    public void Spot_ConeEdges_OuterZeroAndSmoothFalloffBetween()
    {
        const float rad = (float)(System.Math.PI / 180.0);
        var scene = FloorScene(MakeSpot());
        var normal = new TB.BakerVec3(0, 1, 0);

        // 40 度 > outer(30 度) => 0
        float d40 = 3.0f * (float)System.Math.Tan(40.0 * rad);
        AssertVec(IrradianceAt(scene, new TB.BakerVec3(d40, 0, 0), normal), 0, 0, 0);

        // 20 度在 inner(10)/outer(30) 之间：smoothstep 衰减
        float d20 = 3.0f * (float)System.Math.Tan(20.0 * rad);
        var irr20 = IrradianceAt(scene, new TB.BakerVec3(d20, 0, 0), normal);
        float cos20 = (float)System.Math.Cos(20.0 * rad);
        float cos10 = (float)System.Math.Cos(10.0 * rad);
        float cos30 = (float)System.Math.Cos(30.0 * rad);
        float k = (cos20 - cos30) / (cos10 - cos30);
        float smooth = k * k * (3.0f - 2.0f * k);
        float dist = 3.0f / cos20;
        float expected = smooth * (1.0f / (dist * dist)) * cos20;
        AssertVec(irr20, expected, expected, expected, 1e-4f);
        Assert.That(irr20.Y, Is.GreaterThan(0.0f));
        Assert.That(irr20.Y, Is.LessThan(1.0f / 9.0f));

        // 背面（光指向上，采样点在其下方）=> 0
        var flipped = MakeSpot();
        flipped.Direction = new TB.BakerVec3(0, 1, 0);
        var backScene = FloorScene(flipped);
        AssertVec(IrradianceAt(backScene, new TB.BakerVec3(0, 0, 0), normal), 0, 0, 0);
    }

    [Test]
    public void MultipleLights_SumLinear()
    {
        var scene = FloorScene(
            new TB.BakerLight
            {
                Kind = TB.EBakerLightKind.Directional,
                Direction = new TB.BakerVec3(0, -1, 0),
                Color = new TB.BakerVec3(1, 1, 1),
                Intensity = 1.0f,
            },
            new TB.BakerLight
            {
                Kind = TB.EBakerLightKind.Point,
                Position = new TB.BakerVec3(0, 4, 0),
                Color = new TB.BakerVec3(1, 0, 0),
                Intensity = 16.0f,
                Range = 0.0f,
            });
        // 方向光 (1,1,1) + 点光 d=4 => 16/16=1 只贡献 R=(1,0,0)
        var irr = IrradianceAt(scene, new TB.BakerVec3(0, 0, 0), new TB.BakerVec3(0, 1, 0));
        AssertVec(irr, 2.0f, 1.0f, 1.0f, 1e-4f);
    }

    [Test]
    public void TraceAll_LightmapDirect_OutputsTexelCoordinatesInOrder()
    {
        var scene = FloorScene(new TB.BakerLight
        {
            Kind = TB.EBakerLightKind.Directional,
            Direction = new TB.BakerVec3(0, -1, 0),
            Color = new TB.BakerVec3(1, 1, 1),
            Intensity = 1.0f,
        });
        var request = new TB.BakerBakeRequest
        {
            JobName = "lm",
            TaskKind = TB.EBakerTaskKind.LightmapDirect,
            Seed = 3,
            Lightmap = new TB.BakerLightmapDesc { Width = 2, Height = 2, RayBias = 0.01f },
        };
        request.LightmapTexels.Add(new TB.BakerLightmapTexel
        {
            X = 1, Y = 0,
            Position = new TB.BakerVec3(0, 0, 0),
            Normal = new TB.BakerVec3(0, 1, 0),
        });
        request.LightmapTexels.Add(new TB.BakerLightmapTexel
        {
            X = 0, Y = 1,
            Position = new TB.BakerVec3(0, 0, 0),
            Normal = new TB.BakerVec3(0, -1, 0),
        });

        var result = new TBW.BakerTracer(scene).TraceAll(request);
        Assert.Multiple(() =>
        {
            Assert.That(result.JobName, Is.EqualTo("lm"));
            Assert.That(result.TaskKind, Is.EqualTo(TB.EBakerTaskKind.LightmapDirect));
            Assert.That(result.Seed, Is.EqualTo(3u));
            Assert.That(result.LightmapResults.Count, Is.EqualTo(2));
            Assert.That(result.LightmapResults[0].X, Is.EqualTo(1u));
            Assert.That(result.LightmapResults[0].Y, Is.EqualTo(0u));
            Assert.That(result.LightmapResults[0].Irradiance.Y, Is.EqualTo(1.0f).Within(1e-4f));
            Assert.That(result.LightmapResults[1].X, Is.EqualTo(0u));
            Assert.That(result.LightmapResults[1].Y, Is.EqualTo(1u));
            Assert.That(result.LightmapResults[1].Irradiance.Y, Is.EqualTo(0.0f).Within(1e-4f));
        });
    }

    static BakerScene MakeEngineLightmapScene()
    {
        var scene = new BakerScene { Name = "job_lm_scene" };
        scene.Geometries.Add(new BakerGeometry
        {
            Name = "floor",
            Positions = new[]
            {
                new BakerVec3(-2, 0, -2),
                new BakerVec3(2, 0, -2),
                new BakerVec3(2, 0, 2),
                new BakerVec3(-2, 0, 2),
            },
            Normals = new[]
            {
                new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0),
            },
            UVs = new[]
            {
                new BakerVec2(0, 1), new BakerVec2(0, 0), new BakerVec2(1, 0), new BakerVec2(1, 1),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        });
        scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
        scene.Lights.Add(new BakerLight
        {
            Kind = EBakerLightKind.Directional,
            Direction = new BakerVec3(0, -1, 0),
            Color = new BakerVec3(1, 0.5f, 0.25f),
            Intensity = 2.0f,
        });
        return scene;
    }

    static BakerBakeRequest MakeEngineLightmapRequest()
    {
        var request = new BakerBakeRequest
        {
            JobName = "lm_e2e",
            TaskKind = EBakerTaskKind.LightmapDirect,
            Seed = 11,
            Lightmap = new BakerLightmapDesc { Width = 2, Height = 2, RayBias = 0.01f },
        };
        request.LightmapTexels.Add(new BakerLightmapTexel
        {
            X = 0, Y = 0,
            Position = new BakerVec3(0, 0, 0),
            Normal = new BakerVec3(0, 1, 0),
        });
        request.LightmapTexels.Add(new BakerLightmapTexel
        {
            X = 1, Y = 1,
            Position = new BakerVec3(1, 0, 1),
            Normal = new BakerVec3(0, 1, 0),
        });
        return request;
    }

    [Test]
    public void WorkerApp_RunJob_LightmapDirect_EndToEndFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_lm_worker_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            var resultPath = Path.Combine(dir, "result.baker");
            BakerSceneCodec.ToContainer(MakeEngineLightmapScene()).Save(scenePath);
            BakerSceneCodec.ToContainer(MakeEngineLightmapRequest()).Save(requestPath);

            int exit = TBW.BakerWorkerApp.Run(new[] { "--scene", scenePath, "--request", requestPath, "--result", resultPath });
            Assert.That(exit, Is.EqualTo(0));
            Assert.That(File.Exists(resultPath), Is.True);

            var resultContainer = BakerContainer.Load(resultPath, BakerContract.KindResult);
            resultContainer.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
            var result = BakerSceneCodec.ResultFromContainer(resultContainer);
            Assert.Multiple(() =>
            {
                Assert.That(result.JobName, Is.EqualTo("lm_e2e"));
                Assert.That(result.TaskKind, Is.EqualTo(EBakerTaskKind.LightmapDirect));
                Assert.That(result.Seed, Is.EqualTo(11u));
                Assert.That(result.RayResults.Count, Is.EqualTo(0));
                Assert.That(result.LightmapResults.Count, Is.EqualTo(2));
                Assert.That(result.LightmapResults[0].X, Is.EqualTo(0u));
                Assert.That(result.LightmapResults[0].Y, Is.EqualTo(0u));
                Assert.That(result.LightmapResults[0].Irradiance.X, Is.EqualTo(2.0f).Within(1e-4f));
                Assert.That(result.LightmapResults[0].Irradiance.Y, Is.EqualTo(1.0f).Within(1e-4f));
                Assert.That(result.LightmapResults[0].Irradiance.Z, Is.EqualTo(0.5f).Within(1e-4f));
                Assert.That(result.LightmapResults[1].X, Is.EqualTo(1u));
                Assert.That(result.LightmapResults[1].Y, Is.EqualTo(1u));
                Assert.That(result.LightmapResults[1].Irradiance.X, Is.EqualTo(2.0f).Within(1e-4f));
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void WorkerApp_RunJob_UnsupportedTaskKindStillRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_lm_worker_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            var resultPath = Path.Combine(dir, "result.baker");
            BakerSceneCodec.ToContainer(MakeEngineLightmapScene()).Save(scenePath);
            var request = MakeEngineLightmapRequest();
            request.TaskKind = EBakerTaskKind.GI;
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
}
