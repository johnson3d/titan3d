using System;
using EngineNS.Bricks.Bake;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerModelTests
{
    static BakerGeometry MakeTriangle(string name = "tri")
    {
        return new BakerGeometry
        {
            Name = name,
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
    }

    static BakerScene MakeScene()
    {
        var scene = new BakerScene
        {
            Name = "test_scene",
            WorldOriginOffset = new BakerVec3(100, -50, 25),
        };
        scene.Geometries.Add(MakeTriangle("triA"));
        scene.Instances.Add(new BakerInstance
        {
            GeometryIndex = 0,
            Transform = new BakerTransform(
                new BakerVec3(1, 0, 0),
                new BakerVec3(0, 1, 0),
                new BakerVec3(0, 0, 1),
                new BakerVec3(10, 20, 30)),
            CastShadow = true,
            AcceptShadow = false,
        });
        scene.Lights.Add(new BakerLight
        {
            Kind = EBakerLightKind.Point,
            Position = new BakerVec3(1, 2, 3),
            Direction = new BakerVec3(0, -1, 0),
            Color = new BakerVec3(0.5f, 0.75f, 1.0f),
            Intensity = 42.5f,
            Range = 100.0f,
            InnerConeCos = 0.9f,
            OuterConeCos = 0.5f,
            SourceRadius = 2.5f,
        });
        return scene;
    }

    [Test]
    public void Transform_Identity_LeavesPointUnchanged()
    {
        var p = new BakerVec3(3, -4, 5);
        var result = BakerTransform.Identity.TransformPoint(p);
        Assert.Multiple(() =>
        {
            Assert.That(result.X, Is.EqualTo(3));
            Assert.That(result.Y, Is.EqualTo(-4));
            Assert.That(result.Z, Is.EqualTo(5));
        });
    }

    [Test]
    public void Transform_ScaleRotateTranslate_TransformsPointAndVector()
    {
        // 绕 Z 轴 90 度旋转，并把 X 轴放大 2 倍，原点偏移 (10, 20, 30)
        var t = new BakerTransform(
            new BakerVec3(0, 2, 0),
            new BakerVec3(-1, 0, 0),
            new BakerVec3(0, 0, 1),
            new BakerVec3(10, 20, 30));
        var p = t.TransformPoint(new BakerVec3(1, 1, 0));
        // 10 + 1*(0,2,0) + 1*(-1,0,0) = (9, 22, 30)
        Assert.Multiple(() =>
        {
            Assert.That(p.X, Is.EqualTo(9).Within(1e-4f));
            Assert.That(p.Y, Is.EqualTo(22).Within(1e-4f));
            Assert.That(p.Z, Is.EqualTo(30).Within(1e-4f));
        });
        var v = t.TransformVector(new BakerVec3(0, 0, 1));
        Assert.That(v.Z, Is.EqualTo(1).Within(1e-4f));
    }

    [Test]
    public void Transform_Invert_UndoesPointTransform()
    {
        var t = new BakerTransform(
            new BakerVec3(2, 0, 0),
            new BakerVec3(0, 0, 3),
            new BakerVec3(0, -1, 0),
            new BakerVec3(-5, 8, 2));
        Assert.That(t.TryInvert(out var inv), Is.True);
        var source = new BakerVec3(1.25f, -2.5f, 3.75f);
        var round = inv.TransformPoint(t.TransformPoint(source));
        Assert.Multiple(() =>
        {
            Assert.That(round.X, Is.EqualTo(source.X).Within(1e-4f));
            Assert.That(round.Y, Is.EqualTo(source.Y).Within(1e-4f));
            Assert.That(round.Z, Is.EqualTo(source.Z).Within(1e-4f));
        });
    }

    [Test]
    public void Transform_DegenerateInvert_ReturnsFalse()
    {
        var t = new BakerTransform(
            new BakerVec3(1, 0, 0),
            new BakerVec3(2, 0, 0),
            new BakerVec3(0, 0, 1),
            new BakerVec3(0, 0, 0));
        Assert.That(t.TryInvert(out _), Is.False);
    }

    [Test]
    public void Geometry_SignatureAndContentEquals_DetectIdentity()
    {
        var a = MakeTriangle("a");
        var b = MakeTriangle("b");
        var c = MakeTriangle("c");
        c.Positions = new[] { c.Positions[0], c.Positions[1], new BakerVec3(0, 2, 0) };

        Assert.Multiple(() =>
        {
            Assert.That(a.ComputeSignature(), Is.EqualTo(b.ComputeSignature()));
            Assert.That(a.ContentEquals(b), Is.True);
            Assert.That(a.ComputeSignature(), Is.Not.EqualTo(c.ComputeSignature()));
            Assert.That(a.ContentEquals(c), Is.False);
            Assert.That(a.ContentEquals(null), Is.False);
        });
    }

    [Test]
    public void Geometry_Validate_RejectsBadData()
    {
        var badIndex = MakeTriangle();
        badIndex.Indices = new uint[] { 0, 1, 9 };
        Assert.Throws<BakerFormatException>(() => badIndex.Validate());

        var badCount = MakeTriangle();
        badCount.Indices = new uint[] { 0, 1 };
        Assert.Throws<BakerFormatException>(() => badCount.Validate());

        var badNormals = MakeTriangle();
        badNormals.Normals = new[] { new BakerVec3(0, 0, 1) };
        Assert.Throws<BakerFormatException>(() => badNormals.Validate());
    }

    [Test]
    public void Scene_ContainerRoundTrip_PreservesAllFields()
    {
        var scene = MakeScene();
        var container = BakerSceneCodec.ToContainer(scene);
        var bytes = container.Serialize();
        var loaded = BakerSceneCodec.SceneFromContainer(BakerContainer.Parse(bytes));

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Name, Is.EqualTo(scene.Name));
            Assert.That(loaded.WorldOriginOffset.X, Is.EqualTo(100));
            Assert.That(loaded.WorldOriginOffset.Y, Is.EqualTo(-50));
            Assert.That(loaded.WorldOriginOffset.Z, Is.EqualTo(25));
            Assert.That(loaded.Geometries.Count, Is.EqualTo(1));
            Assert.That(loaded.Geometries[0].Name, Is.EqualTo("triA"));
            Assert.That(loaded.Geometries[0].Positions.Length, Is.EqualTo(3));
            Assert.That(loaded.Geometries[0].UVs[1].X, Is.EqualTo(1));
            Assert.That(loaded.Geometries[0].Indices, Is.EqualTo(new uint[] { 0, 1, 2 }));
            Assert.That(loaded.Instances.Count, Is.EqualTo(1));
            Assert.That(loaded.Instances[0].GeometryIndex, Is.EqualTo(0));
            Assert.That(loaded.Instances[0].Transform.Origin.Y, Is.EqualTo(20));
            Assert.That(loaded.Instances[0].CastShadow, Is.True);
            Assert.That(loaded.Instances[0].AcceptShadow, Is.False);
            Assert.That(loaded.Lights.Count, Is.EqualTo(1));
            Assert.That(loaded.Lights[0].Kind, Is.EqualTo(EBakerLightKind.Point));
            Assert.That(loaded.Lights[0].Intensity, Is.EqualTo(42.5f));
            Assert.That(loaded.Lights[0].Range, Is.EqualTo(100.0f));
            Assert.That(loaded.Lights[0].SourceRadius, Is.EqualTo(2.5f));
        });
    }

    [Test]
    public void Instance_DefaultFlagsAndBuilderFlags_Preserved()
    {
        var def = new BakerInstance { GeometryIndex = 0 };
        Assert.Multiple(() =>
        {
            Assert.That(def.CastShadow, Is.True);
            Assert.That(def.AcceptShadow, Is.True);
        });

        var scene = MakeScene();
        scene.Instances.Clear();
        scene.Instances.Add(new BakerInstance
        {
            GeometryIndex = 0,
            Transform = BakerTransform.Identity,
            CastShadow = false,
            AcceptShadow = false,
        });
        var loaded = BakerSceneCodec.SceneFromContainer(
            BakerContainer.Parse(BakerSceneCodec.ToContainer(scene).Serialize()));
        Assert.Multiple(() =>
        {
            Assert.That(loaded.Instances[0].CastShadow, Is.False);
            Assert.That(loaded.Instances[0].AcceptShadow, Is.False);
        });

        var builder = new BakerSceneBuilder();
        uint g0 = builder.AddGeometry(MakeTriangle());
        builder.AddInstance(g0, BakerTransform.Identity, castShadow: true, acceptShadow: false);
        builder.AddInstance(g0, BakerTransform.Identity, castShadow: false, acceptShadow: true);
        var built = builder.Build("flags");
        Assert.Multiple(() =>
        {
            Assert.That(built.Instances[0].CastShadow, Is.True);
            Assert.That(built.Instances[0].AcceptShadow, Is.False);
            Assert.That(built.Instances[1].CastShadow, Is.False);
            Assert.That(built.Instances[1].AcceptShadow, Is.True);
        });
    }

    [Test]
    public void Scene_InvalidInstanceReference_Rejected()
    {
        var scene = MakeScene();
        scene.Instances.Add(new BakerInstance { GeometryIndex = 5 });
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(scene));
    }

    [Test]
    public void Scene_TruncatedSection_Throws()
    {
        var scene = MakeScene();
        var container = BakerSceneCodec.ToContainer(scene);
        var geoSection = container.GetSection(BakerContract.SectionGeometries);
        var cut = new byte[geoSection.Length - 3];
        Array.Copy(geoSection, cut, cut.Length);
        container.Sections.RemoveAll(s => s.Type == BakerContract.SectionGeometries);
        container.AddSection(BakerContract.SectionGeometries, cut);
        var parsed = BakerContainer.Parse(container.Serialize());
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.SceneFromContainer(parsed));
    }

    [Test]
    public void RequestAndResult_ContainerRoundTrip_PreserveFields()
    {
        var request = new BakerBakeRequest
        {
            JobName = "job01",
            TaskKind = EBakerTaskKind.RayProbe,
            Seed = 12345,
        };
        request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(1, 2, 3), new BakerVec3(0, 0, -1), 0.01f, 1000f));
        request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(-4, -5, -6), new BakerVec3(1, 0, 0)));

        var requestLoaded = BakerSceneCodec.RequestFromContainer(
            BakerContainer.Parse(BakerSceneCodec.ToContainer(request).Serialize()));
        Assert.Multiple(() =>
        {
            Assert.That(requestLoaded.JobName, Is.EqualTo("job01"));
            Assert.That(requestLoaded.TaskKind, Is.EqualTo(EBakerTaskKind.RayProbe));
            Assert.That(requestLoaded.Seed, Is.EqualTo(12345u));
            Assert.That(requestLoaded.ProbeRays.Count, Is.EqualTo(2));
            Assert.That(requestLoaded.ProbeRays[0].Origin.Z, Is.EqualTo(3));
            Assert.That(requestLoaded.ProbeRays[0].Direction.Z, Is.EqualTo(-1));
            Assert.That(requestLoaded.ProbeRays[0].TMax, Is.EqualTo(1000f));
            Assert.That(requestLoaded.ProbeRays[1].Origin.X, Is.EqualTo(-4));
        });

        var result = BakerBakeResult.CreateFor(request);
        result.RayResults.Add(new BakerRayResult
        {
            Hit = true,
            T = 12.5f,
            InstanceIndex = 2,
            GeometryIndex = 1,
            TriangleIndex = 7,
            Position = new BakerVec3(0.25f, 0.5f, 0.75f),
            Normal = new BakerVec3(0, 0, 1),
            UV = new BakerVec2(0.1f, 0.9f),
        });
        result.RayResults.Add(new BakerRayResult { Hit = false, T = 1e30f });

        var resultLoaded = BakerSceneCodec.ResultFromContainer(
            BakerContainer.Parse(BakerSceneCodec.ToContainer(result).Serialize()));
        Assert.Multiple(() =>
        {
            Assert.That(resultLoaded.JobName, Is.EqualTo("job01"));
            Assert.That(resultLoaded.TaskKind, Is.EqualTo(EBakerTaskKind.RayProbe));
            Assert.That(resultLoaded.Seed, Is.EqualTo(12345u));
            Assert.That(resultLoaded.RayResults.Count, Is.EqualTo(2));
            Assert.That(resultLoaded.RayResults[0].Hit, Is.True);
            Assert.That(resultLoaded.RayResults[0].T, Is.EqualTo(12.5f));
            Assert.That(resultLoaded.RayResults[0].InstanceIndex, Is.EqualTo(2u));
            Assert.That(resultLoaded.RayResults[0].GeometryIndex, Is.EqualTo(1u));
            Assert.That(resultLoaded.RayResults[0].TriangleIndex, Is.EqualTo(7u));
            Assert.That(resultLoaded.RayResults[0].Position.Y, Is.EqualTo(0.5f));
            Assert.That(resultLoaded.RayResults[0].UV.Y, Is.EqualTo(0.9f));
            Assert.That(resultLoaded.RayResults[1].Hit, Is.False);
        });
    }

    [Test]
    public void Result_CountMismatch_Throws()
    {
        var result = new BakerBakeResult { JobName = "j" };
        result.RayResults.Add(new BakerRayResult { Hit = false });
        var c = BakerSceneCodec.ToContainer(result);
        var meta = new BakerBinWriter();
        meta.WriteString("j");
        meta.WriteU32((uint)EBakerTaskKind.RayProbe);
        meta.WriteU32(0u);
        meta.WriteU32(3u); // meta 声称 3 条，数据只有 1 条
        c.Sections.RemoveAll(s => s.Type == BakerContract.SectionResultMeta);
        c.AddSection(BakerContract.SectionResultMeta, meta.ToArray());
        var parsed = BakerContainer.Parse(c.Serialize());
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ResultFromContainer(parsed));
    }

    [Test]
    public void Builder_DedupesGeometryAndRecentersInstancesAndLights()
    {
        var builder = new BakerSceneBuilder
        {
            WorldOriginOffset = new BakerVec3(100, 0, 0),
        };
        uint g0 = builder.AddGeometry(MakeTriangle("a"));
        uint g1 = builder.AddGeometry(MakeTriangle("b"));
        Assert.That(g1, Is.EqualTo(g0));

        var other = MakeTriangle("other");
        other.Positions[2] = new BakerVec3(0, 3, 0);
        uint g2 = builder.AddGeometry(other);
        Assert.That(g2, Is.EqualTo(1));

        uint inst = builder.AddInstance(g0, new BakerTransform(
            new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1),
            new BakerVec3(110, 5, -3)));
        Assert.That(inst, Is.EqualTo(0u));

        builder.AddLight(new BakerLight
        {
            Kind = EBakerLightKind.Point,
            Position = new BakerVec3(103, 4, 5),
        });

        var scene = builder.Build("built");
        Assert.Multiple(() =>
        {
            Assert.That(scene.Name, Is.EqualTo("built"));
            Assert.That(scene.WorldOriginOffset.X, Is.EqualTo(100));
            Assert.That(scene.Geometries.Count, Is.EqualTo(2));
            Assert.That(scene.Instances.Count, Is.EqualTo(1));
            Assert.That(scene.Instances[0].Transform.Origin.X, Is.EqualTo(10));
            Assert.That(scene.Instances[0].Transform.Origin.Y, Is.EqualTo(5));
            Assert.That(scene.Instances[0].Transform.Origin.Z, Is.EqualTo(-3));
            Assert.That(scene.Lights.Count, Is.EqualTo(1));
            Assert.That(scene.Lights[0].Position.X, Is.EqualTo(3));
            Assert.That(scene.Lights[0].Position.Y, Is.EqualTo(4));
        });
    }

    [Test]
    public void Builder_InvalidInputs_Throw()
    {
        var builder = new BakerSceneBuilder();
        Assert.Throws<ArgumentNullException>(() => builder.AddGeometry(null));
        Assert.Throws<BakerFormatException>(() => builder.AddInstance(0, BakerTransform.Identity));
        Assert.Throws<ArgumentNullException>(() => builder.AddLight(null));
        var bad = MakeTriangle();
        bad.Indices = new uint[] { 0, 1, 5 };
        Assert.Throws<BakerFormatException>(() => builder.AddGeometry(bad));
    }
}
