using System;
using System.Collections.Generic;
using EngineNS.Bricks.Bake;
using EngineNS.GamePlay;
using EngineNS.GamePlay.Scene;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerExporterTests
{
    const float Tolerance = 1e-4f;

    static void AssertVec3(in BakerVec3 actual, float x, float y, float z, float tolerance = Tolerance)
    {
        var a = actual;
        Assert.Multiple(() =>
        {
            Assert.That(a.X, Is.EqualTo(x).Within(tolerance));
            Assert.That(a.Y, Is.EqualTo(y).Within(tolerance));
            Assert.That(a.Z, Is.EqualTo(z).Within(tolerance));
        });
    }

    static void AssertVec3(in Vector3 actual, float x, float y, float z, float tolerance = Tolerance)
    {
        var a = actual;
        Assert.Multiple(() =>
        {
            Assert.That(a.X, Is.EqualTo(x).Within(tolerance));
            Assert.That(a.Y, Is.EqualTo(y).Within(tolerance));
            Assert.That(a.Z, Is.EqualTo(z).Within(tolerance));
        });
    }

    static FTransform MakeTransform(double px, double py, double pz, float sx, float sy, float sz, Quaternion quat)
    {
        return FTransform.CreateTransform(new DVector3(px, py, pz), new Vector3(sx, sy, sz), quat);
    }

    static TtPlacement MakePlacement(in FTransform transform)
    {
        var placement = new TtPlacement();
        placement.SetTransform(transform);
        placement.mAbsTransform = transform;
        return placement;
    }

    static TtScene MakeEmptyScene(string name = "UnitTestScene")
    {
        var scene = new TtScene();
        scene.NodeData = new TtSceneData
        {
            Name = name,
            Placement = MakePlacement(FTransform.Identity),
        };
        return scene;
    }

    [Test]
    public void ToBakerTransform_Identity_MatchesIdentity()
    {
        var result = TtBakeSceneExporter.ToBakerTransform(FTransform.Identity);
        AssertVec3(result.AxisX, 1, 0, 0);
        AssertVec3(result.AxisY, 0, 1, 0);
        AssertVec3(result.AxisZ, 0, 0, 1);
        AssertVec3(result.Origin, 0, 0, 0);
    }

    [Test]
    public void ToBakerTransform_ScaleAndTranslation_MapsAxesAndOrigin()
    {
        var transform = MakeTransform(10, 20, 30, 2, 3, 4, Quaternion.Identity);
        var result = TtBakeSceneExporter.ToBakerTransform(transform);
        AssertVec3(result.AxisX, 2, 0, 0);
        AssertVec3(result.AxisY, 0, 3, 0);
        AssertVec3(result.AxisZ, 0, 0, 4);
        AssertVec3(result.Origin, 10, 20, 30);

        // 本地点 (1, 1, 1) -> 原点 + 三轴之和
        var point = result.TransformPoint(new BakerVec3(1, 1, 1));
        AssertVec3(point, 12, 23, 34);
    }

    [Test]
    public void ToBakerTransform_QuarterTurnAroundZ_MatchesEngineTransformPosition()
    {
        var quat = Quaternion.RotationAxis(Vector3.UnitZ, MathHelper.PI * 0.5f);
        var transform = MakeTransform(3, -4, 5, 1, 1, 1, quat);
        var result = TtBakeSceneExporter.ToBakerTransform(transform);

        var local = new BakerVec3(1, 0, 0);
        var converted = result.TransformPoint(local);
        var expected = transform.TransformPosition(new DVector3(1, 0, 0)).ToSingleVector3();
        AssertVec3(converted, expected.X, expected.Y, expected.Z);
    }

    [Test]
    public void ToBakerTransform_ArbitraryRotationAndScale_MatchesEngineTransformPosition()
    {
        var axis = new Vector3(1, 2, 3);
        axis.Normalize();
        var quat = Quaternion.RotationAxis(axis, 0.7f);
        var transform = MakeTransform(-100.5, 42.25, 7.75, 1.5f, 2.5f, 0.75f, quat);
        var converted = TtBakeSceneExporter.ToBakerTransform(transform);

        var probes = new[]
        {
            new DVector3(1.5, -2.25, 3.75),
            new DVector3(-8.0, 0.5, 2.0),
            new DVector3(0.0, 0.0, 0.0),
        };
        foreach (var probe in probes)
        {
            var local = new BakerVec3((float)probe.X, (float)probe.Y, (float)probe.Z);
            var actual = converted.TransformPoint(local);
            var expected = transform.TransformPosition(probe).ToSingleVector3();
            AssertVec3(actual, expected.X, expected.Y, expected.Z);
        }
    }

    [Test]
    public void ToBakerTransform_NegativeScale_ReflectsAxis()
    {
        var transform = MakeTransform(0, 0, 0, -1, 1, 1, Quaternion.Identity);
        var result = TtBakeSceneExporter.ToBakerTransform(transform);
        AssertVec3(result.AxisX, -1, 0, 0);
        Assert.That(result.Determinant, Is.LessThan(0));
    }

    [Test]
    public void CreatePointLight_ConvertsFields()
    {
        var light = TtBakeSceneExporter.CreatePointLight(
            new DVector3(1, 2, 3), new Vector3(0.25f, 0.5f, 0.75f), 42.5f, 100.0f, 1.5f);

        Assert.Multiple(() =>
        {
            Assert.That(light.Kind, Is.EqualTo(EBakerLightKind.Point));
            Assert.That(light.Intensity, Is.EqualTo(42.5f));
            Assert.That(light.Range, Is.EqualTo(100.0f));
            Assert.That(light.SourceRadius, Is.EqualTo(1.5f));
            Assert.That(light.InnerConeCos, Is.EqualTo(1.0f));
            Assert.That(light.OuterConeCos, Is.EqualTo(-1.0f));
        });
        AssertVec3(light.Position, 1, 2, 3);
        AssertVec3(light.Color, 0.25f, 0.5f, 0.75f);
    }

    [Test]
    public void CreateSpotLight_IdentityTransform_PointsAlongEngineForwardAndComputesConeCos()
    {
        var transform = MakeTransform(5, 6, 7, 1, 1, 1, Quaternion.Identity);
        var light = TtBakeSceneExporter.CreateSpotLight(transform, Vector3.One, 2.0f, 30.0f, 30.0f, 60.0f);

        Assert.Multiple(() =>
        {
            Assert.That(light.Kind, Is.EqualTo(EBakerLightKind.Spot));
            Assert.That(light.Intensity, Is.EqualTo(2.0f));
            Assert.That(light.Range, Is.EqualTo(30.0f));
            Assert.That(light.InnerConeCos, Is.EqualTo((float)System.Math.Cos(System.Math.PI / 6.0)).Within(Tolerance));
            Assert.That(light.OuterConeCos, Is.EqualTo((float)System.Math.Cos(System.Math.PI / 3.0)).Within(Tolerance));
        });
        AssertVec3(light.Position, 5, 6, 7);
        AssertVec3(light.Direction, 0, 0, 1);
    }

    [Test]
    public void CreateSpotLight_RotatedTransform_UsesQuaternionRotatedUnitZ()
    {
        var quat = Quaternion.RotationAxis(new Vector3(0, 1, 0), MathHelper.PI * 0.25f);
        var transform = MakeTransform(0, 0, 0, 1, 1, 1, quat);
        var light = TtBakeSceneExporter.CreateSpotLight(transform, Vector3.One, 1.0f, 10.0f, 0.0f, 45.0f);

        var expected = Quaternion.RotateVector3(in quat, in Vector3.UnitZ);
        AssertVec3(light.Direction, expected.X, expected.Y, expected.Z);
        Assert.That(BakerMath.Length(light.Direction), Is.EqualTo(1.0f).Within(Tolerance));
    }

    [Test]
    public void CreateDirectionalLight_NormalizesAndFallsBackOnZero()
    {
        var light = TtBakeSceneExporter.CreateDirectionalLight(
            new Vector3(0, -2, 0), new Vector3(1, 0.9f, 0.8f), 3.0f);
        Assert.Multiple(() =>
        {
            Assert.That(light.Kind, Is.EqualTo(EBakerLightKind.Directional));
            Assert.That(light.Intensity, Is.EqualTo(3.0f));
            Assert.That(light.Range, Is.EqualTo(0.0f));
        });
        AssertVec3(light.Direction, 0, -1, 0);
        AssertVec3(light.Color, 1, 0.9f, 0.8f);

        var zero = TtBakeSceneExporter.CreateDirectionalLight(Vector3.Zero, Vector3.One, 1.0f);
        AssertVec3(zero.Direction, 0, 0, -1);
    }

    [Test]
    public void BuildGeometry_ConvertsArrays()
    {
        var positions = new List<Vector3>
        {
            new Vector3(0, 0, 0),
            new Vector3(1, 0, 0),
            new Vector3(0, 1, 0),
        };
        var normals = new List<Vector3>
        {
            new Vector3(0, 0, 1),
            new Vector3(0, 0, 1),
            new Vector3(0, 0, 1),
        };
        var uvs = new List<Vector2>
        {
            new Vector2(0, 0),
            new Vector2(1, 0),
            new Vector2(0, 1),
        };
        var indices = new uint[] { 0, 1, 2 };

        var geometry = TtBakeSceneExporter.BuildGeometry("tri", positions, normals, uvs, indices);

        Assert.Multiple(() =>
        {
            Assert.That(geometry.Name, Is.EqualTo("tri"));
            Assert.That(geometry.VertexCount, Is.EqualTo(3));
            Assert.That(geometry.TriangleCount, Is.EqualTo(1));
            Assert.That(geometry.Normals.Length, Is.EqualTo(3));
            Assert.That(geometry.UVs.Length, Is.EqualTo(3));
            Assert.That(geometry.Indices, Is.EqualTo(new uint[] { 0, 1, 2 }));
        });
        AssertVec3(geometry.Positions[1], 1, 0, 0);
        AssertVec3(geometry.Normals[0], 0, 0, 1);
        Assert.That(geometry.UVs[2].Y, Is.EqualTo(1.0f));
    }

    [Test]
    public void BuildGeometry_AllowsMissingNormalsAndUvs()
    {
        var positions = new List<Vector3> { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) };
        var geometry = TtBakeSceneExporter.BuildGeometry("tri", positions, null, null, new uint[] { 0, 1, 2 });
        Assert.Multiple(() =>
        {
            Assert.That(geometry.Normals.Length, Is.EqualTo(0));
            Assert.That(geometry.UVs.Length, Is.EqualTo(0));
        });
    }

    [Test]
    public void BuildGeometry_RejectsInvalidInputs()
    {
        var positions = new List<Vector3> { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) };
        Assert.Throws<ArgumentNullException>(() =>
            TtBakeSceneExporter.BuildGeometry("tri", null, null, null, new uint[0]));
        Assert.Throws<ArgumentNullException>(() =>
            TtBakeSceneExporter.BuildGeometry("tri", positions, null, null, null));
        Assert.Throws<BakerFormatException>(() =>
            TtBakeSceneExporter.BuildGeometry("tri", positions, null, null, new uint[] { 0, 1, 9 }));
        Assert.Throws<BakerFormatException>(() =>
            TtBakeSceneExporter.BuildGeometry("tri", positions, null, null, new uint[] { 0, 1 }));
        Assert.Throws<BakerFormatException>(() =>
            TtBakeSceneExporter.BuildGeometry("tri", positions, new List<Vector3> { Vector3.Zero }, null, new uint[] { 0, 1, 2 }));
        Assert.Throws<BakerFormatException>(() =>
            TtBakeSceneExporter.BuildGeometry("tri", positions, null, new List<Vector2> { Vector2.Zero }, new uint[] { 0, 1, 2 }));
    }

    [Test]
    public void IsUsableLightmapUV_AcceptsNonOverlappingQuad()
    {
        var uvs = new Vector2[]
        {
            new Vector2(0, 0),
            new Vector2(1, 0),
            new Vector2(1, 1),
            new Vector2(0, 1),
        };
        var indices = new uint[] { 0, 1, 2, 0, 2, 3 };
        Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(uvs, indices), Is.True);
    }

    [Test]
    public void IsUsableLightmapUV_RejectsInvalidOrOverlappingLayout()
    {
        var valid = new Vector2[]
        {
            new Vector2(0, 0),
            new Vector2(1, 0),
            new Vector2(1, 1),
            new Vector2(0, 1),
        };
        var quadIndices = new uint[] { 0, 1, 2, 0, 2, 3 };
        Assert.Multiple(() =>
        {
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(null, quadIndices), Is.False);
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(valid, null), Is.False);
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(valid, new uint[] { 0, 1 }), Is.False);
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(valid, new uint[] { 0, 1, 9 }), Is.False);
            // 全零/退化
            var zero = new Vector2[] { new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0) };
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(zero, new uint[] { 0, 1, 2 }), Is.False);
            // 越界/NaN
            var outside = new Vector2[] { new Vector2(0, 0), new Vector2(1.2f, 0), new Vector2(0, 1) };
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(outside, new uint[] { 0, 1, 2 }), Is.False);
            var nan = new Vector2[] { new Vector2(0, 0), new Vector2(float.NaN, 0), new Vector2(0, 1) };
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(nan, new uint[] { 0, 1, 2 }), Is.False);
            // 两个 [0,1] 面重叠 -> UV 总面积 2 > 1.05
            var overlapVerts = new Vector2[8];
            for (int i = 0; i < 4; i++)
            {
                overlapVerts[i] = valid[i];
                overlapVerts[i + 4] = valid[i];
            }
            var overlapIndices = new uint[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
            Assert.That(TtBakeSceneExporter.IsUsableLightmapUV(overlapVerts, overlapIndices), Is.False);
        });
    }

    [Test]
    public void Export_NullScene_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => TtBakeSceneExporter.Export(null));
    }

    [Test]
    public void Export_SceneWithLights_ConvertsAndRecenters()
    {
        var scene = MakeEmptyScene("LightScene");

        var point = new TtPointLightNode();
        point.NodeData = new TtPointLightNode.TtLightNodeData
        {
            // TtPointLightNode.OnAbsTransformChanged 会用 Placement.Scale.X 回写 Radius。
            Placement = MakePlacement(MakeTransform(1001, 2, 3, 12, 1, 1, Quaternion.Identity)),
            Color = new Vector3(1.0f, 0.5f, 0.25f),
            Intensity = 3.5f,
            Radius = 12.0f,
        };
        scene.Children.Add(point);

        var spotQuat = Quaternion.RotationAxis(new Vector3(0, 1, 0), MathHelper.PI * 0.5f);
        var spot = new TtSpotLightNode();
        spot.NodeData = new TtSpotLightNode.TtSpotLightNodeData
        {
            Placement = MakePlacement(MakeTransform(1002, 4, 5, 1, 1, 1, spotQuat)),
            Color = new Vector3(0.8f, 0.9f, 1.0f),
            Intensity = 2.0f,
            Radius = 20.0f,
            InnerConeAngle = 20.0f,
            OuterConeAngle = 40.0f,
        };
        scene.Children.Add(spot);

        var sun = new TtSunNode();
        var sunData = new TtSunNode.TtSunNodeData
        {
            Placement = MakePlacement(FTransform.Identity),
        };
        sunData.DirectionLight.SunLightColor = new Vector3(1.0f, 0.9f, 0.8f);
        sunData.DirectionLight.SunLightIntensity = 4.0f;
        sun.NodeData = sunData;
        // 赋值 NodeData 时 TtSunNode.OnAbsTransformChanged 会按 Placement 重算 Direction，
        // 因此在其后再设置一个非单位方向，顺带验证导出器的归一化。
        sunData.DirectionLight.Direction = new Vector3(0, -2, 0);
        scene.Children.Add(sun);

        var baked = TtBakeSceneExporter.Export(scene, new BakerVec3(1000, 0, 0));

        Assert.Multiple(() =>
        {
            Assert.That(baked.Name, Is.EqualTo("LightScene"));
            Assert.That(baked.WorldOriginOffset.X, Is.EqualTo(1000.0f));
            Assert.That(baked.Geometries.Count, Is.EqualTo(0));
            Assert.That(baked.Instances.Count, Is.EqualTo(0));
            Assert.That(baked.Lights.Count, Is.EqualTo(3));
            Assert.That(baked.Lights[0].Kind, Is.EqualTo(EBakerLightKind.Point));
            Assert.That(baked.Lights[0].Intensity, Is.EqualTo(3.5f));
            Assert.That(baked.Lights[0].Range, Is.EqualTo(12.0f));
            Assert.That(baked.Lights[1].Kind, Is.EqualTo(EBakerLightKind.Spot));
            Assert.That(baked.Lights[1].InnerConeCos, Is.EqualTo((float)System.Math.Cos(20.0 * System.Math.PI / 180.0)).Within(Tolerance));
            Assert.That(baked.Lights[1].OuterConeCos, Is.EqualTo((float)System.Math.Cos(40.0 * System.Math.PI / 180.0)).Within(Tolerance));
            Assert.That(baked.Lights[2].Kind, Is.EqualTo(EBakerLightKind.Directional));
            Assert.That(baked.Lights[2].Intensity, Is.EqualTo(4.0f));
        });
        // 重定心：世界坐标减 WorldOriginOffset
        AssertVec3(baked.Lights[0].Position, 1, 2, 3);
        AssertVec3(baked.Lights[0].Color, 1.0f, 0.5f, 0.25f);
        AssertVec3(baked.Lights[1].Position, 2, 4, 5);
        var expectedSpotDir = Quaternion.RotateVector3(in spotQuat, in Vector3.UnitZ);
        AssertVec3(baked.Lights[1].Direction, expectedSpotDir.X, expectedSpotDir.Y, expectedSpotDir.Z);
        // 方向光只归一化方向，不随 WorldOriginOffset 平移
        AssertVec3(baked.Lights[2].Direction, 0, -1, 0);
        AssertVec3(baked.Lights[2].Color, 1.0f, 0.9f, 0.8f);
    }

    [Test]
    public void Export_NodesWithoutMeshAreSkipped_AndTraversalIsRecursive()
    {
        var scene = MakeEmptyScene("SkipScene");

        // TtMeshNodeData 字段初始化会触发 Rtti.TtTypeDescManager（需要原生 Core.Window），
        // 这里用基类 TtNodeData 模拟"有 Placement 但没有 MaterialMesh"的节点。
        var meshNode = new TtMeshNode();
        meshNode.NodeData = new TtNodeData
        {
            Name = "EmptyMesh",
            Placement = MakePlacement(MakeTransform(1, 2, 3, 1, 1, 1, Quaternion.Identity)),
        };
        scene.Children.Add(meshNode);

        var instanceNode = new TtInstanceMeshNode();
        var instanceData = new TtInstanceMeshNode.TtInstanceMeshNodeData
        {
            Placement = MakePlacement(FTransform.Identity),
        };
        instanceData.InstanceTransforms.Add(MakeTransform(10, 0, 0, 1, 1, 1, Quaternion.Identity));
        instanceNode.NodeData = instanceData;
        scene.Children.Add(instanceNode);

        // 嵌套子节点中的灯光应被递归导出；缺 Placement 的节点应被跳过。
        var nestedPoint = new TtPointLightNode();
        nestedPoint.NodeData = new TtPointLightNode.TtLightNodeData
        {
            Placement = MakePlacement(MakeTransform(7, 8, 9, 1, 1, 1, Quaternion.Identity)),
            Color = Vector3.One,
            Intensity = 1.0f,
            Radius = 5.0f,
        };
        meshNode.Children.Add(nestedPoint);

        var noPlacement = new TtPointLightNode();
        noPlacement.NodeData = new TtPointLightNode.TtLightNodeData
        {
            Color = Vector3.One,
            Intensity = 1.0f,
            Radius = 5.0f,
        };
        scene.Children.Add(noPlacement);

        var baked = TtBakeSceneExporter.Export(scene);

        Assert.Multiple(() =>
        {
            Assert.That(baked.Name, Is.EqualTo("SkipScene"));
            Assert.That(baked.Geometries.Count, Is.EqualTo(0));
            Assert.That(baked.Instances.Count, Is.EqualTo(0));
            Assert.That(baked.Lights.Count, Is.EqualTo(1));
            Assert.That(baked.Lights[0].Kind, Is.EqualTo(EBakerLightKind.Point));
        });
        AssertVec3(baked.Lights[0].Position, 7, 8, 9);
    }

    static TtPointLightNode MakePointLightNode(double x, double y, double z)
    {
        var node = new TtPointLightNode();
        node.NodeData = new TtPointLightNode.TtLightNodeData
        {
            Placement = MakePlacement(MakeTransform(x, y, z, 1, 1, 1, Quaternion.Identity)),
            Color = Vector3.One,
            Intensity = 1.0f,
            Radius = 5.0f,
        };
        return node;
    }

    [Test]
    public void IsNodeVisibleForExport_RespectsStylesAndHierarchy()
    {
        var scene = MakeEmptyScene();
        var visible = MakePointLightNode(1, 0, 0);
        visible.Parent = scene;

        var selfInvisible = MakePointLightNode(2, 0, 0);
        selfInvisible.Parent = scene;
        selfInvisible.SetStyle(TtNode.ENodeStyles.SelfInvisible);
        var selfInvisibleChild = MakePointLightNode(3, 0, 0);
        selfInvisibleChild.Parent = selfInvisible;

        var transient = MakePointLightNode(4, 0, 0);
        transient.Parent = scene;
        transient.SetStyle(TtNode.ENodeStyles.Transient);
        var transientChild = MakePointLightNode(5, 0, 0);
        transientChild.Parent = transient;

        var childrenInvisible = MakePointLightNode(6, 0, 0);
        childrenInvisible.Parent = scene;
        childrenInvisible.SetStyle(TtNode.ENodeStyles.ChildrenInvisible);
        var hiddenChild = MakePointLightNode(7, 0, 0);
        hiddenChild.Parent = childrenInvisible;

        var editorHidden = MakePointLightNode(8, 0, 0);
        editorHidden.Parent = scene;
        editorHidden.IsEditorVisible = false;
        var editorHiddenChild = MakePointLightNode(9, 0, 0);
        editorHiddenChild.Parent = editorHidden;

        Assert.Multiple(() =>
        {
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(null), Is.False);
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(visible), Is.True);
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(selfInvisible), Is.False);
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(selfInvisibleChild), Is.True, "SelfInvisible 只跳过自身");
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(transient), Is.False);
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(transientChild), Is.False, "Transient 子树跳过");
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(childrenInvisible), Is.True, "ChildrenInvisible 不影响自身");
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(hiddenChild), Is.False);
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(editorHidden), Is.False);
            Assert.That(TtBakeSceneExporter.IsNodeVisibleForExport(editorHiddenChild), Is.False);
        });
    }

    [Test]
    public void Export_SkipsHiddenTransientAndEditorHiddenNodes()
    {
        var scene = MakeEmptyScene("VisibilityScene");

        var visible = MakePointLightNode(0, 0, 0);
        visible.Parent = scene;

        var selfInvisible = MakePointLightNode(1, 0, 0);
        selfInvisible.Parent = scene;
        selfInvisible.SetStyle(TtNode.ENodeStyles.SelfInvisible);

        var transientParent = MakePointLightNode(2, 0, 0);
        transientParent.Parent = scene;
        transientParent.SetStyle(TtNode.ENodeStyles.Transient);
        var transientChild = MakePointLightNode(3, 0, 0);
        transientChild.Parent = transientParent;

        var childrenInvisibleParent = MakePointLightNode(4, 0, 0);
        childrenInvisibleParent.Parent = scene;
        childrenInvisibleParent.SetStyle(TtNode.ENodeStyles.ChildrenInvisible);
        var hiddenChild = MakePointLightNode(5, 0, 0);
        hiddenChild.Parent = childrenInvisibleParent;

        var editorHidden = MakePointLightNode(6, 0, 0);
        editorHidden.Parent = scene;
        editorHidden.IsEditorVisible = false;

        var baked = TtBakeSceneExporter.Export(scene);

        // childrenInvisibleParent 自身可见，应导出；其余被过滤
        Assert.That(baked.Lights.Count, Is.EqualTo(2));
        AssertVec3(baked.Lights[0].Position, 0, 0, 0);
        AssertVec3(baked.Lights[1].Position, 4, 0, 0);
    }
}
