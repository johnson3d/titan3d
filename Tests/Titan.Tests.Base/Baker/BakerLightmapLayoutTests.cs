using System;
using System.Collections.Generic;
using EngineNS.Bricks.Bake;
using EngineNS.GamePlay.Scene;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

/// <summary>按节点自动 UV chart 布局的 lightmap 图集光栅化测试。</summary>
[TestFixture]
public class BakerLightmapLayoutTests
{
    static BakerGeometry MakeBox()
    {
        var positions = new List<BakerVec3>();
        var normals = new List<BakerVec3>();
        var uvs = new List<BakerVec2>();
        var indices = new List<uint>();

        void AddFace(BakerVec3 normal, BakerVec3 a, BakerVec3 b, BakerVec3 c, BakerVec3 d)
        {
            uint baseIdx = (uint)positions.Count;
            positions.Add(a);
            positions.Add(b);
            positions.Add(c);
            positions.Add(d);
            var n = BakerMath.Normalize(normal);
            for (int i = 0; i < 4; i++)
                normals.Add(n);
            // 六个面都使用 [0,1]²，模拟常见盒体/基础网格 UV 全重叠的情况
            uvs.Add(new BakerVec2(0, 0));
            uvs.Add(new BakerVec2(1, 0));
            uvs.Add(new BakerVec2(1, 1));
            uvs.Add(new BakerVec2(0, 1));
            indices.Add(baseIdx);
            indices.Add(baseIdx + 1);
            indices.Add(baseIdx + 2);
            indices.Add(baseIdx);
            indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 3);
        }

        AddFace(new BakerVec3(0, 1, 0), new BakerVec3(-1, 1, -1), new BakerVec3(-1, 1, 1), new BakerVec3(1, 1, 1), new BakerVec3(1, 1, -1));
        AddFace(new BakerVec3(0, -1, 0), new BakerVec3(-1, -1, -1), new BakerVec3(1, -1, -1), new BakerVec3(1, -1, 1), new BakerVec3(-1, -1, 1));
        AddFace(new BakerVec3(1, 0, 0), new BakerVec3(1, -1, -1), new BakerVec3(1, 1, -1), new BakerVec3(1, 1, 1), new BakerVec3(1, -1, 1));
        AddFace(new BakerVec3(-1, 0, 0), new BakerVec3(-1, -1, -1), new BakerVec3(-1, -1, 1), new BakerVec3(-1, 1, 1), new BakerVec3(-1, 1, -1));
        AddFace(new BakerVec3(0, 0, 1), new BakerVec3(-1, -1, 1), new BakerVec3(1, -1, 1), new BakerVec3(1, 1, 1), new BakerVec3(-1, 1, 1));
        AddFace(new BakerVec3(0, 0, -1), new BakerVec3(-1, -1, -1), new BakerVec3(-1, 1, -1), new BakerVec3(1, 1, -1), new BakerVec3(1, -1, -1));

        return new BakerGeometry
        {
            Name = "box",
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            UVs = uvs.ToArray(),
            Indices = indices.ToArray(),
        };
    }

    static BakerGeometry MakeQuad()
    {
        return new BakerGeometry
        {
            Name = "quad",
            Positions = new[]
            {
                new BakerVec3(-1, 0, -1),
                new BakerVec3(1, 0, -1),
                new BakerVec3(1, 0, 1),
                new BakerVec3(-1, 0, 1),
            },
            Normals = new[]
            {
                new BakerVec3(0, 1, 0),
                new BakerVec3(0, 1, 0),
                new BakerVec3(0, 1, 0),
                new BakerVec3(0, 1, 0),
            },
            UVs = new[]
            {
                new BakerVec2(0, 0),
                new BakerVec2(1, 0),
                new BakerVec2(1, 1),
                new BakerVec2(0, 1),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    static BakerScene MakeScene(BakerGeometry geo, params BakerVec3[] instanceOrigins)
    {
        var scene = new BakerScene { Name = "layout" };
        scene.Geometries.Add(geo);
        foreach (var origin in instanceOrigins)
            scene.Instances.Add(new BakerInstance
            {
                GeometryIndex = 0,
                Transform = new BakerTransform(new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1), origin),
            });
        return scene;
    }

    static void AssertUniqueAndSorted(List<BakerLightmapTexel> texels, uint width, uint height)
    {
        var seen = new HashSet<(uint, uint)>();
        uint prevX = 0, prevY = 0;
        for (int i = 0; i < texels.Count; i++)
        {
            var t = texels[i];
            Assert.That(t.X, Is.LessThan(width), "X in range");
            Assert.That(t.Y, Is.LessThan(height), "Y in range");
            Assert.That(seen.Add((t.X, t.Y)), Is.True, $"duplicate texel ({t.X},{t.Y})");
            if (i > 0)
            {
                bool ordered = t.Y > prevY || (t.Y == prevY && t.X > prevX);
                Assert.That(ordered, Is.True, $"texels not sorted at index {i}");
            }
            prevX = t.X;
            prevY = t.Y;
        }
    }

    [Test]
    public void RasterizeNode_BoxSixOverlappingUVFaces_SeparatesIntoDistinctRegions()
    {
        var scene = MakeScene(MakeBox(), new BakerVec3(0, 0, 0));
        var texels = BakerLightmapAtlas.RasterizeNode(scene, new[] { 0 }, 64, 64);

        AssertUniqueAndSorted(texels, 64, 64);

        // 六个面各占独立 chart，每个面应有数百 texel
        int posX = 0, negX = 0, posY = 0, negY = 0, posZ = 0, negZ = 0;
        foreach (var t in texels)
        {
            var n = t.Normal;
            if (n.X > 0.9f)
            {
                posX++;
                Assert.That(t.Position.X, Is.EqualTo(1.0f).Within(1e-3f), "+X face position");
            }
            else if (n.X < -0.9f)
            {
                negX++;
                Assert.That(t.Position.X, Is.EqualTo(-1.0f).Within(1e-3f), "-X face position");
            }
            else if (n.Y > 0.9f)
            {
                posY++;
                Assert.That(t.Position.Y, Is.EqualTo(1.0f).Within(1e-3f), "+Y face position");
            }
            else if (n.Y < -0.9f)
            {
                negY++;
                Assert.That(t.Position.Y, Is.EqualTo(-1.0f).Within(1e-3f), "-Y face position");
            }
            else if (n.Z > 0.9f)
            {
                posZ++;
                Assert.That(t.Position.Z, Is.EqualTo(1.0f).Within(1e-3f), "+Z face position");
            }
            else if (n.Z < -0.9f)
            {
                negZ++;
                Assert.That(t.Position.Z, Is.EqualTo(-1.0f).Within(1e-3f), "-Z face position");
            }
            else
            {
                Assert.Fail($"unexpected normal {n.X},{n.Y},{n.Z}");
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(posX, Is.GreaterThan(250));
            Assert.That(negX, Is.GreaterThan(250));
            Assert.That(posY, Is.GreaterThan(250));
            Assert.That(negY, Is.GreaterThan(250));
            Assert.That(posZ, Is.GreaterThan(250));
            Assert.That(negZ, Is.GreaterThan(250));
        });
    }

    [Test]
    public void RasterizeNode_TwoInstancesSharingGeometry_EachInstanceGetsOwnRegion()
    {
        var scene = MakeScene(MakeQuad(), new BakerVec3(0, 1, 0), new BakerVec3(10, 1, 0));
        var texels = BakerLightmapAtlas.RasterizeNode(scene, new[] { 0, 1 }, 64, 64);

        AssertUniqueAndSorted(texels, 64, 64);
        int left = 0, right = 0;
        foreach (var t in texels)
        {
            Assert.That(t.Position.Y, Is.EqualTo(1.0f).Within(1e-3f));
            Assert.That(t.Position.Z, Is.InRange(-1.0001f, 1.0001f));
            if (t.Position.X < 5.0f)
                left++;
            else
                right++;
        }
        Assert.Multiple(() =>
        {
            Assert.That(left, Is.GreaterThan(500));
            Assert.That(right, Is.GreaterThan(500));
            Assert.That(left, Is.EqualTo(right), "两个实例几何相同应获得相同 texel 数");
        });
    }

    [Test]
    public void RasterizeNode_OnlySelectedInstancesAreIncluded()
    {
        var scene = MakeScene(MakeQuad(), new BakerVec3(0, 1, 0), new BakerVec3(10, 1, 0), new BakerVec3(20, 1, 0));
        var texels = BakerLightmapAtlas.RasterizeNode(scene, new[] { 1 }, 32, 32);

        Assert.That(texels.Count, Is.GreaterThan(0));
        foreach (var t in texels)
        {
            Assert.That(t.Position.X, Is.InRange(9.0f, 11.0f), "只应包含实例 1 的采样点");
        }
    }

    [Test]
    public void RasterizeNode_EmptySelection_ReturnsEmpty()
    {
        var scene = MakeScene(MakeQuad(), new BakerVec3(0, 0, 0));
        var texels = BakerLightmapAtlas.RasterizeNode(scene, Array.Empty<int>(), 16, 16);
        Assert.That(texels.Count, Is.EqualTo(0));
    }

    [Test]
    public void RasterizeNode_MissingUV_ReturnsEmpty()
    {
        var geo = MakeQuad();
        geo.UVs = Array.Empty<BakerVec2>();
        var scene = MakeScene(geo, new BakerVec3(0, 0, 0));
        var texels = BakerLightmapAtlas.RasterizeNode(scene, new[] { 0 }, 16, 16);
        Assert.That(texels.Count, Is.EqualTo(0));
    }

    [Test]
    public void RasterizeNode_InvalidArguments_Throws()
    {
        var scene = MakeScene(MakeQuad(), new BakerVec3(0, 0, 0));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapAtlas.RasterizeNode(null, new[] { 0 }, 8, 8));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapAtlas.RasterizeNode(scene, null, 8, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapAtlas.RasterizeNode(scene, new[] { -1 }, 8, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapAtlas.RasterizeNode(scene, new[] { 99 }, 8, 8));
        Assert.Throws<BakerFormatException>(() => BakerLightmapAtlas.RasterizeNode(scene, new[] { 0 }, 0, 8));
    }

    [Test]
    public void NodeLightmapSettings_Defaults()
    {
        var settings = new TtNodeLightmapSettings();
        Assert.Multiple(() =>
        {
            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.AtlasSize, Is.EqualTo(TtNodeLightmapSettings.DefaultAtlasSize));
            Assert.That(settings.Exposure, Is.EqualTo(TtNodeLightmapSettings.DefaultExposure));
        });
    }

    [Test]
    public void LightmapSettings_LivesOnMeshNodeDataOnly()
    {
        Assert.That(typeof(TtNodeData).GetProperty("Lightmap"), Is.Null);
        Assert.That(typeof(TtNode).GetProperty("Lightmap"), Is.Null);
        Assert.That(typeof(TtMeshBaseData).GetProperty("Lightmap"), Is.Not.Null);
        Assert.That(typeof(TtMeshNode.TtMeshNodeData).GetProperty("Lightmap"), Is.Not.Null);
        Assert.That(typeof(TtPrimitiveMeshNode.TtPrimitiveMeshNodeData).GetProperty("Lightmap"), Is.Not.Null);
        Assert.That(typeof(TtInstanceMeshNode.TtInstanceMeshNodeData).GetProperty("Lightmap"), Is.Not.Null);

        var instanceData = new TtInstanceMeshNode.TtInstanceMeshNodeData();
        var instanceNode = new TtInstanceMeshNode();
        instanceNode.NodeData = instanceData;
        instanceData.Lightmap.Enabled = false;
        instanceData.Lightmap.AtlasSize = 128;
        instanceData.Lightmap.Exposure = 2.5f;
        Assert.Multiple(() =>
        {
            Assert.That(instanceNode.Lightmap, Is.SameAs(instanceData.Lightmap));
            Assert.That(instanceNode.Lightmap.Enabled, Is.False);
            Assert.That(instanceNode.Lightmap.AtlasSize, Is.EqualTo(128));
            Assert.That(instanceNode.Lightmap.Exposure, Is.EqualTo(2.5f));
        });
    }

    [Test]
    public void Rasterize_SkipsInstancesWithAcceptShadowFalse()
    {
        var scene = MakeScene(MakeQuad(), new BakerVec3(0, 1, 0), new BakerVec3(10, 1, 0));
        // 先遍历的实例 0 被禁用：若未跳过会占满整个 UV0，挤出实例 1
        var disabled = scene.Instances[0];
        disabled.AcceptShadow = false;
        scene.Instances[0] = disabled;

        var texels = BakerLightmapAtlas.Rasterize(scene, 32, 32);

        Assert.That(texels.Count, Is.GreaterThan(0));
        foreach (var t in texels)
            Assert.That(t.Position.X, Is.InRange(9.0f, 11.0f), "只应包含 AcceptShadow=true 的实例 1");
    }

    [Test]
    public void RasterizeNode_SkipsInstancesWithAcceptShadowFalse()
    {
        var scene = MakeScene(MakeQuad(), new BakerVec3(0, 1, 0), new BakerVec3(10, 1, 0));
        var disabled = scene.Instances[1];
        disabled.AcceptShadow = false;
        scene.Instances[1] = disabled;

        var texels = BakerLightmapAtlas.RasterizeNode(scene, new[] { 0, 1 }, 64, 64);

        Assert.That(texels.Count, Is.GreaterThan(0));
        foreach (var t in texels)
            Assert.That(t.Position.X, Is.InRange(-1.0001f, 1.0001f), "AcceptShadow=false 的实例不应进入图集");
    }
}
