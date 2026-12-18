using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using EngineNS.Bricks.Bake;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

/// <summary>按节点分批烘焙（RunPerNode）：每节点独立图集/曝光、禁用跳过、单节点失败隔离。</summary>
[TestFixture]
public class BakerLightmapPerNodeTests
{
    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_per_node_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static BakerGeometry QuadUV()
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
                new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0),
            },
            UVs = new[]
            {
                new BakerVec2(0, 0), new BakerVec2(1, 0), new BakerVec2(1, 1), new BakerVec2(0, 1),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    static BakerScene MakeScene(params BakerVec3[] instanceOrigins)
    {
        var scene = new BakerScene { Name = "per_node" };
        scene.Geometries.Add(QuadUV());
        foreach (var origin in instanceOrigins)
            scene.Instances.Add(new BakerInstance
            {
                GeometryIndex = 0,
                Transform = new BakerTransform(new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1), origin),
            });
        scene.Lights.Add(new BakerLight
        {
            Kind = EBakerLightKind.Directional,
            Direction = new BakerVec3(0, -1, 0),
            Color = new BakerVec3(1, 1, 1),
            Intensity = 2.0f,
        });
        return scene;
    }

    static byte ExpectedRgb(float irradiance, float exposure)
    {
        double radiance = irradiance / System.Math.PI * exposure;
        if (radiance <= 0)
            return 0;
        if (radiance >= 1)
            return 255;
        double srgb = System.Math.Pow(radiance, 1.0 / 2.2);
        return (byte)System.Math.Clamp((int)(srgb * 255.0 + 0.5), 0, 255);
    }

    static (uint Width, uint Height, byte[] Raw) ParsePng(byte[] png)
    {
        uint width = 0, height = 0;
        using var idat = new MemoryStream();
        int pos = 8;
        while (pos + 8 <= png.Length)
        {
            uint len = ((uint)png[pos] << 24) | ((uint)png[pos + 1] << 16) | ((uint)png[pos + 2] << 8) | png[pos + 3];
            string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            int dataStart = pos + 8;
            if (type == "IHDR")
            {
                width = ((uint)png[dataStart] << 24) | ((uint)png[dataStart + 1] << 16) | ((uint)png[dataStart + 2] << 8) | png[dataStart + 3];
                height = ((uint)png[dataStart + 4] << 24) | ((uint)png[dataStart + 5] << 16) | ((uint)png[dataStart + 6] << 8) | png[dataStart + 7];
            }
            else if (type == "IDAT")
            {
                idat.Write(png, dataStart, (int)len);
            }
            pos = dataStart + (int)len + 4;
        }
        using var output = new MemoryStream();
        using (var z = new ZLibStream(new MemoryStream(idat.ToArray()), CompressionMode.Decompress))
            z.CopyTo(output);
        return (width, height, output.ToArray());
    }

    static byte PixelR(byte[] raw, int width, int x, int y, int bpp = 3)
    {
        int rowStart = y * (1 + width * bpp);
        return raw[rowStart + 1 + x * bpp];
    }

    [Test]
    public void RunPerNode_BakesEachEnabledNodeSeparately()
    {
        var dir = TempDir();
        try
        {
            var scene = MakeScene(new BakerVec3(0, 1, 0), new BakerVec3(10, 1, 0));
            var nodes = new List<BakerLightmapNodeSettings>
            {
                new BakerLightmapNodeSettings { Name = "Floor", InstanceIndices = new[] { 0 }, AtlasSize = 8, Exposure = 1.0f },
                new BakerLightmapNodeSettings { Name = "Wall", InstanceIndices = new[] { 1 }, AtlasSize = 16, Exposure = 0.5f },
                new BakerLightmapNodeSettings { Name = "Skipped", InstanceIndices = new[] { 0 }, Enabled = false, AtlasSize = 8 },
            };

            var outcome = BakerLightmapJob.RunPerNode(scene, nodes, new BakerLightmapJobOptions { JobDir = dir });

            Assert.Multiple(() =>
            {
                Assert.That(outcome.JobDir, Is.EqualTo(Path.GetFullPath(dir)));
                Assert.That(File.Exists(outcome.ScenePath), Is.True);
                Assert.That(outcome.Nodes.Count, Is.EqualTo(3));
            });

            // 节点 0：Floor
            var floor = outcome.Nodes[0];
            var floorPng = Path.Combine(dir, "nodes", "Floor_0", "lightmap.png");
            Assert.Multiple(() =>
            {
                Assert.That(floor.Name, Is.EqualTo("Floor"));
                Assert.That(floor.Succeeded, Is.True);
                Assert.That(floor.Skipped, Is.False);
                Assert.That(floor.Error, Is.Null);
                Assert.That(floor.Width, Is.EqualTo(8u));
                Assert.That(floor.Height, Is.EqualTo(8u));
                Assert.That(floor.Exposure, Is.EqualTo(1.0f));
                Assert.That(floor.TexelCount, Is.EqualTo(36));
                Assert.That(floor.LightmapPath, Is.EqualTo(Path.GetFullPath(floorPng)));
                Assert.That(File.Exists(floorPng), Is.True);
                Assert.That(File.Exists(floor.RequestPath), Is.True);
                Assert.That(File.Exists(floor.ResultPath), Is.True);
                Assert.That(floor.WorkerPath, Is.Not.Null.And.Not.Empty);
                Assert.That(floor.Job.Result.TaskKind, Is.EqualTo(EBakerTaskKind.LightmapDirect));
            });

            // 单实例 cell 占满 8x8 图集，四周留 1 texel 边界，内容区 [1..6]x[1..6] 共 36 texel 全部覆盖
            var floorPngData = ParsePng(File.ReadAllBytes(floorPng));
            Assert.That(floorPngData.Width, Is.EqualTo(8u));
            Assert.That(floorPngData.Height, Is.EqualTo(8u));
            byte expectedFloor = ExpectedRgb(2.0f, 1.0f);
            Assert.Multiple(() =>
            {
                Assert.That(PixelR(floorPngData.Raw, 8, 2, 2), Is.EqualTo(expectedFloor), "covered texel");
                Assert.That(PixelR(floorPngData.Raw, 8, 0, 0), Is.EqualTo((byte)0), "uncovered texel");
            });

            // 节点 1：Wall（独立 atlas / exposure）
            var wall = outcome.Nodes[1];
            var wallPng = Path.Combine(dir, "nodes", "Wall_1", "lightmap.png");
            Assert.Multiple(() =>
            {
                Assert.That(wall.Succeeded, Is.True);
                Assert.That(wall.Width, Is.EqualTo(16u));
                Assert.That(wall.Height, Is.EqualTo(16u));
                Assert.That(wall.Exposure, Is.EqualTo(0.5f));
                Assert.That(wall.TexelCount, Is.EqualTo(196));
                Assert.That(wall.LightmapPath, Is.EqualTo(Path.GetFullPath(wallPng)));
                Assert.That(File.Exists(wallPng), Is.True);
            });
            var wallPngData = ParsePng(File.ReadAllBytes(wallPng));
            byte expectedWall = ExpectedRgb(2.0f, 0.5f);
            Assert.Multiple(() =>
            {
                Assert.That(wallPngData.Width, Is.EqualTo(16u));
                Assert.That(wallPngData.Height, Is.EqualTo(16u));
                Assert.That(PixelR(wallPngData.Raw, 16, 2, 2), Is.EqualTo(expectedWall));
                Assert.That(expectedWall, Is.Not.EqualTo(expectedFloor), "曝光不同应得到不同亮度");
            });

            // 节点 2：Skipped
            var skipped = outcome.Nodes[2];
            Assert.Multiple(() =>
            {
                Assert.That(skipped.Skipped, Is.True);
                Assert.That(skipped.Succeeded, Is.False);
                Assert.That(skipped.LightmapPath, Is.Null);
                Assert.That(File.Exists(Path.Combine(skipped.NodeDir, "lightmap.png")), Is.False);
            });

            // 每节点请求只包含自己的实例子集
            var floorReq = BakerSceneCodec.RequestFromContainer(BakerContainer.Load(floor.RequestPath, BakerContract.KindRequest));
            var wallReq = BakerSceneCodec.RequestFromContainer(BakerContainer.Load(wall.RequestPath, BakerContract.KindRequest));
            Assert.Multiple(() =>
            {
                Assert.That(floorReq.LightmapTexels.Count, Is.EqualTo(36));
                Assert.That(wallReq.LightmapTexels.Count, Is.EqualTo(196));
            });
            foreach (var t in floorReq.LightmapTexels)
                Assert.That(t.Position.X, Is.InRange(-1.0001f, 1.0001f), "Floor 只包含实例 0");
            foreach (var t in wallReq.LightmapTexels)
                Assert.That(t.Position.X, Is.InRange(9.0f, 11.0f), "Wall 只包含实例 1");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunPerNode_FailuresAreIsolatedPerNode()
    {
        var dir = TempDir();
        try
        {
            var scene = MakeScene(new BakerVec3(0, 1, 0), new BakerVec3(10, 1, 0));
            var nodes = new List<BakerLightmapNodeSettings>
            {
                new BakerLightmapNodeSettings { Name = "ValidA", InstanceIndices = new[] { 0 }, AtlasSize = 4 },
                new BakerLightmapNodeSettings { Name = "BadIndex", InstanceIndices = new[] { 99 }, AtlasSize = 4 },
                new BakerLightmapNodeSettings { Name = "BadAtlas", InstanceIndices = new[] { 0 }, AtlasSize = 0 },
                new BakerLightmapNodeSettings { Name = "ValidB", InstanceIndices = new[] { 1 }, AtlasSize = 4 },
                null,
            };

            var outcome = BakerLightmapJob.RunPerNode(scene, nodes, new BakerLightmapJobOptions { JobDir = dir });

            Assert.That(outcome.Nodes.Count, Is.EqualTo(5));
            Assert.Multiple(() =>
            {
                Assert.That(outcome.Nodes[0].Succeeded, Is.True);
                Assert.That(outcome.Nodes[1].Succeeded, Is.False);
                Assert.That(outcome.Nodes[1].Error, Does.Contain("out of range"));
                Assert.That(outcome.Nodes[2].Succeeded, Is.False);
                Assert.That(outcome.Nodes[2].Error, Is.Not.Null.And.Not.Empty);
                Assert.That(outcome.Nodes[3].Succeeded, Is.True);
                Assert.That(outcome.Nodes[4].Succeeded, Is.False);
                Assert.That(outcome.Nodes[4].Error, Does.Contain("null"));
            });
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunPerNode_ZeroTexels_RecordedAsErrorWithoutAborting()
    {
        var dir = TempDir();
        try
        {
            var noUv = new BakerGeometry
            {
                Name = "no_uv",
                Positions = new[] { new BakerVec3(0, 0, 0), new BakerVec3(1, 0, 0), new BakerVec3(0, 0, 1) },
                Indices = new uint[] { 0, 1, 2 },
            };
            var scene = new BakerScene { Name = "per_node_zero" };
            scene.Geometries.Add(noUv);
            scene.Geometries.Add(QuadUV());
            scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
            scene.Instances.Add(new BakerInstance { GeometryIndex = 1, Transform = BakerTransform.Identity });
            scene.Lights.Add(new BakerLight
            {
                Kind = EBakerLightKind.Directional,
                Direction = new BakerVec3(0, -1, 0),
                Intensity = 1.0f,
            });
            var nodes = new List<BakerLightmapNodeSettings>
            {
                new BakerLightmapNodeSettings { Name = "NoUv", InstanceIndices = new[] { 0 }, AtlasSize = 4 },
                new BakerLightmapNodeSettings { Name = "Ok", InstanceIndices = new[] { 1 }, AtlasSize = 4 },
            };

            var outcome = BakerLightmapJob.RunPerNode(scene, nodes, new BakerLightmapJobOptions { JobDir = dir });

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Nodes[0].Succeeded, Is.False);
                Assert.That(outcome.Nodes[0].Error, Does.Contain("0 texels"));
                Assert.That(outcome.Nodes[1].Succeeded, Is.True);
                Assert.That(File.Exists(outcome.Nodes[1].LightmapPath), Is.True);
            });
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunPerNode_SanitizesNodeDirectoryNames()
    {
        var dir = TempDir();
        try
        {
            var scene = MakeScene(new BakerVec3(0, 1, 0));
            var nodes = new List<BakerLightmapNodeSettings>
            {
                new BakerLightmapNodeSettings { Name = "A/B C", InstanceIndices = new[] { 0 }, Enabled = false },
                new BakerLightmapNodeSettings { Name = null, InstanceIndices = new[] { 0 }, Enabled = false },
            };
            var outcome = BakerLightmapJob.RunPerNode(scene, nodes, new BakerLightmapJobOptions { JobDir = dir });
            Assert.Multiple(() =>
            {
                Assert.That(Path.GetFileName(outcome.Nodes[0].NodeDir), Is.EqualTo("A_B_C_0"));
                Assert.That(Path.GetFileName(outcome.Nodes[1].NodeDir), Is.EqualTo("node_1"));
                Assert.That(BakerLightmapJob.GetNodeDirNamePrefix("A/B C"), Is.EqualTo("A_B_C_"));
                Assert.That(BakerLightmapJob.GetNodeDirNamePrefix(null), Is.EqualTo("node_"));
            });
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunPerNode_InvalidArguments_Throw()
    {
        var scene = MakeScene(new BakerVec3(0, 1, 0));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapJob.RunPerNode(null, new List<BakerLightmapNodeSettings>()));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapJob.RunPerNode(scene, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapJob.RunPerNode(
            scene,
            new List<BakerLightmapNodeSettings> { new BakerLightmapNodeSettings { Name = "A", InstanceIndices = new[] { 0 }, Enabled = false } },
            new BakerLightmapJobOptions { TimeoutMs = 0 }));
    }
}
