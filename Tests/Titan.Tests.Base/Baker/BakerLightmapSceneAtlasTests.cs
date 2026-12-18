using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using EngineNS.Bricks.Bake;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

/// <summary>每实例 cell 的 lightmap 布局与场景级图集合成（BakerLightmapSceneLayout）。</summary>
[TestFixture]
public class BakerLightmapSceneAtlasTests
{
    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_scene_atlas_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static BakerGeometry QuadUV(float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1)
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
                new BakerVec2(u0, v0), new BakerVec2(u1, v0), new BakerVec2(u1, v1), new BakerVec2(u0, v1),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    static BakerScene MakeScene(int instanceCount, BakerGeometry geo = null)
    {
        var scene = new BakerScene { Name = "scene_atlas" };
        scene.Geometries.Add(geo ?? QuadUV());
        for (int i = 0; i < instanceCount; i++)
        {
            scene.Instances.Add(new BakerInstance
            {
                GeometryIndex = 0,
                Transform = new BakerTransform(new BakerVec3(1, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1), new BakerVec3(i * 10, 1, 0)),
            });
        }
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
    public void RasterizeNode_NormalizesUvBoundsIntoCell()
    {
        var scene = MakeScene(1, QuadUV(0, 1, 2, 3));
        var texels = BakerLightmapSceneLayout.RasterizeNode(scene, 0, "Quad", new[] { 0 }, 8, out var layout);

        Assert.Multiple(() =>
        {
            Assert.That(layout.Width, Is.EqualTo(8u));
            Assert.That(layout.Height, Is.EqualTo(8u));
            Assert.That(layout.Cells.Count, Is.EqualTo(1));
            Assert.That(texels.Count, Is.EqualTo(36), "8x8 cell 去掉 1 texel 边界后内容区 6x6 全部覆盖");
        });

        var cell = layout.Cells[0];
        Assert.Multiple(() =>
        {
            Assert.That(cell.NodeName, Is.EqualTo("Quad"));
            Assert.That(cell.NodeIndex, Is.EqualTo(0));
            Assert.That(cell.InstanceIndex, Is.EqualTo(0));
            Assert.That(cell.GeometryIndex, Is.EqualTo(0));
            Assert.That(cell.CellX, Is.EqualTo(0u));
            Assert.That(cell.CellY, Is.EqualTo(0u));
            Assert.That(cell.CellW, Is.EqualTo(8u));
            Assert.That(cell.CellH, Is.EqualTo(8u));
            Assert.That(cell.AtlasWidth, Is.EqualTo(8u));
            Assert.That(cell.AtlasHeight, Is.EqualTo(8u));
            Assert.That(cell.UvMinU, Is.EqualTo(0f));
            Assert.That(cell.UvMinV, Is.EqualTo(1f));
            Assert.That(cell.UvMaxU, Is.EqualTo(2f));
            Assert.That(cell.UvMaxV, Is.EqualTo(3f));
            Assert.That(cell.UvScaleU, Is.EqualTo(6f / (8f * 2f)).Within(1e-6f));
            Assert.That(cell.UvScaleV, Is.EqualTo(6f / (8f * 2f)).Within(1e-6f));
            Assert.That(cell.UvBiasU, Is.EqualTo(1f / 8f).Within(1e-6f));
            Assert.That(cell.UvBiasV, Is.EqualTo(1f / 8f - 1f * (6f / 16f)).Within(1e-6f));
            Assert.That(cell.TexelCount, Is.EqualTo(36));
        });

        // 仿射映射：网格 UV bbox 两角映射到 cell 内容区（像素 1..6 的边界，即 1/8 .. 7/8）
        Assert.That(cell.UvMinU * cell.UvScaleU + cell.UvBiasU, Is.EqualTo(1f / 8f).Within(1e-6f));
        Assert.That(cell.UvMaxU * cell.UvScaleU + cell.UvBiasU, Is.EqualTo(7f / 8f).Within(1e-6f));
        Assert.That(cell.UvMinV * cell.UvScaleV + cell.UvBiasV, Is.EqualTo(1f / 8f).Within(1e-6f));
        Assert.That(cell.UvMaxV * cell.UvScaleV + cell.UvBiasV, Is.EqualTo(7f / 8f).Within(1e-6f));

        foreach (var t in texels)
        {
            Assert.That(t.X, Is.InRange(1u, 6u));
            Assert.That(t.Y, Is.InRange(1u, 6u));
        }
    }

    [Test]
    public void RasterizeNode_NonSquareUvBoundsScaleUniformlyAndCenter()
    {
        // UV bbox 4x1，8x8 cell 去掉 1 texel 边界后内容区 6x6：长边铺满 6 texel，短边等比 1.5 texel 居中。
        var scene = MakeScene(1, QuadUV(0, 0, 4, 1));
        var texels = BakerLightmapSceneLayout.RasterizeNode(scene, 0, "Quad", new[] { 0 }, 8, out var layout);

        var cell = layout.Cells[0];
        Assert.Multiple(() =>
        {
            Assert.That(cell.UvScaleU, Is.EqualTo(cell.UvScaleV).Within(1e-6f), "U/V 等比缩放，不拉伸");
            Assert.That(cell.UvScaleU, Is.EqualTo(1.5f / 8f).Within(1e-6f));
            Assert.That(cell.UvBiasU, Is.EqualTo(1f / 8f).Within(1e-6f));
            Assert.That(cell.UvBiasV, Is.EqualTo(3.25f / 8f).Within(1e-6f));
            // 仿射映射：U 铺满内容区 1/8..7/8，V 居中于 3.25/8..4.75/8（中心 0.5）
            Assert.That(cell.UvMinU * cell.UvScaleU + cell.UvBiasU, Is.EqualTo(1f / 8f).Within(1e-6f));
            Assert.That(cell.UvMaxU * cell.UvScaleU + cell.UvBiasU, Is.EqualTo(7f / 8f).Within(1e-6f));
            Assert.That(cell.UvMinV * cell.UvScaleV + cell.UvBiasV, Is.EqualTo(3.25f / 8f).Within(1e-6f));
            Assert.That(cell.UvMaxV * cell.UvScaleV + cell.UvBiasV, Is.EqualTo(4.75f / 8f).Within(1e-6f));
            Assert.That(cell.TexelCount, Is.EqualTo(12), "6 列 x 2 行覆盖");
        });

        foreach (var t in texels)
        {
            Assert.That(t.X, Is.InRange(1u, 6u));
            Assert.That(t.Y, Is.InRange(3u, 4u));
        }
    }

    [Test]
    public void RasterizeNode_MultipleInstancesGetSeparateCells()
    {
        var scene = MakeScene(3);
        var texels = BakerLightmapSceneLayout.RasterizeNode(scene, 1, "Boxes", new[] { 0, 1, 2 }, 4, out var layout);

        Assert.Multiple(() =>
        {
            Assert.That(layout.Width, Is.EqualTo(8u), "3 个 4x4 cell 需要 2x2 网格 -> 8x8");
            Assert.That(layout.Height, Is.EqualTo(8u));
            Assert.That(layout.Cells.Count, Is.EqualTo(3));
            Assert.That(texels.Count, Is.EqualTo(12), "每 cell 内容区 2x2 = 4 texel");
        });

        var expectedRects = new (uint X, uint Y)[] { (0, 0), (4, 0), (0, 4) };
        for (int i = 0; i < 3; i++)
        {
            var cell = layout.Cells[i];
            Assert.Multiple(() =>
            {
                Assert.That(cell.InstanceIndex, Is.EqualTo(i));
                Assert.That(cell.NodeName, Is.EqualTo("Boxes"));
                Assert.That(cell.NodeIndex, Is.EqualTo(1));
                Assert.That(cell.CellX, Is.EqualTo(expectedRects[i].X));
                Assert.That(cell.CellY, Is.EqualTo(expectedRects[i].Y));
                Assert.That(cell.CellW, Is.EqualTo(4u));
                Assert.That(cell.CellH, Is.EqualTo(4u));
                Assert.That(cell.UvScaleU, Is.EqualTo(2f / (8f * 1f)).Within(1e-6f));
                Assert.That(cell.UvScaleV, Is.EqualTo(2f / (8f * 1f)).Within(1e-6f));
                Assert.That(cell.UvBiasU, Is.EqualTo((expectedRects[i].X + 1) / 8f).Within(1e-6f));
                Assert.That(cell.UvBiasV, Is.EqualTo((expectedRects[i].Y + 1) / 8f).Within(1e-6f));
                Assert.That(cell.TexelCount, Is.EqualTo(4));
            });
        }

        // 每个 cell 的 texel 只落在自己的内容区，且位置来自对应实例
        var inCell = new int[3];
        foreach (var t in texels)
        {
            int cell = -1;
            for (int i = 0; i < 3; i++)
            {
                uint minX = expectedRects[i].X + 1, maxX = expectedRects[i].X + 2;
                uint minY = expectedRects[i].Y + 1, maxY = expectedRects[i].Y + 2;
                if (t.X >= minX && t.X <= maxX && t.Y >= minY && t.Y <= maxY)
                {
                    cell = i;
                    break;
                }
            }
            Assert.That(cell, Is.GreaterThanOrEqualTo(0), $"texel ({t.X},{t.Y}) 必须落在某个 cell 内容区");
            inCell[cell]++;
            Assert.That(t.Position.X, Is.InRange(cell * 10 - 1.0001f, cell * 10 + 1.0001f), "texel 位置对应实例索引");
        }
        Assert.That(inCell, Is.EqualTo(new[] { 4, 4, 4 }));
    }

    [Test]
    public void BuildSceneAtlas_PacksNodeBlocksAndCompositesUvTransform()
    {
        var nodeA = new BakerLightmapNodeResult
        {
            Name = "A",
            Width = 4,
            Height = 4,
            Exposure = 2.0f,
            TexelCount = 4,
            Succeeded = true,
            Rgb8 = new byte[4 * 4 * 3],
        };
        for (int i = 0; i < nodeA.Rgb8.Length; i += 3)
        {
            nodeA.Rgb8[i] = 10;
            nodeA.Rgb8[i + 1] = 20;
            nodeA.Rgb8[i + 2] = 30;
        }
        nodeA.Cells.Add(new BakerLightmapCell
        {
            NodeName = "A",
            NodeIndex = 0,
            InstanceIndex = 0,
            GeometryIndex = 0,
            CellX = 0,
            CellY = 0,
            CellW = 4,
            CellH = 4,
            AtlasWidth = 4,
            AtlasHeight = 4,
            UvMinU = 0,
            UvMinV = 0,
            UvMaxU = 1,
            UvMaxV = 1,
            UvScaleU = 0.5f,
            UvScaleV = 0.5f,
            UvBiasU = 0.25f,
            UvBiasV = 0.25f,
            Exposure = 2.0f,
            TexelCount = 4,
        });

        var nodeB = new BakerLightmapNodeResult
        {
            Name = "B",
            Width = 8,
            Height = 8,
            Exposure = 0.5f,
            TexelCount = 16,
            Succeeded = true,
            Rgb8 = new byte[8 * 8 * 3],
        };
        for (int i = 0; i < nodeB.Rgb8.Length; i += 3)
        {
            nodeB.Rgb8[i] = 40;
            nodeB.Rgb8[i + 1] = 50;
            nodeB.Rgb8[i + 2] = 60;
        }
        nodeB.Cells.Add(new BakerLightmapCell
        {
            NodeName = "B",
            NodeIndex = 1,
            InstanceIndex = 0,
            GeometryIndex = 0,
            CellX = 0,
            CellY = 0,
            CellW = 8,
            CellH = 8,
            AtlasWidth = 8,
            AtlasHeight = 8,
            UvMinU = 0,
            UvMinV = 0,
            UvMaxU = 1,
            UvMaxV = 1,
            UvScaleU = 1.0f,
            UvScaleV = 1.0f,
            UvBiasU = 0.0f,
            UvBiasV = 0.0f,
            Exposure = 0.5f,
            TexelCount = 16,
        });

        var skipped = new BakerLightmapNodeResult
        {
            Name = "Skipped",
            Skipped = true,
        };

        var atlas = BakerLightmapSceneLayout.BuildSceneAtlas("test_scene", new[] { nodeA, nodeB, skipped });
        Assert.That(atlas, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(atlas.SceneName, Is.EqualTo("test_scene"));
            Assert.That(atlas.Width, Is.EqualTo(16u), "8x8 块 + 4x4 块在 8x8 放不下 -> 16x16");
            Assert.That(atlas.Height, Is.EqualTo(16u));
            Assert.That(atlas.Cells.Count, Is.EqualTo(2));
            Assert.That(atlas.TexelCount, Is.EqualTo(20));
        });

        // shelf 打包：按高度降序，B(8x8) 在 (0,0)，A(4x4) 在 (8,0)；Cells 保持节点顺序（A、B）
        BakerLightmapCell cellA = null, cellB = null;
        foreach (var c in atlas.Cells)
        {
            if (c.NodeName == "A")
                cellA = c;
            else if (c.NodeName == "B")
                cellB = c;
        }
        Assert.That(cellA, Is.Not.Null);
        Assert.That(cellB, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(cellB.NodeName, Is.EqualTo("B"));
            Assert.That(cellB.CellX, Is.EqualTo(0u));
            Assert.That(cellB.CellY, Is.EqualTo(0u));
            Assert.That(cellB.AtlasWidth, Is.EqualTo(16u));
            Assert.That(cellB.UvScaleU, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(cellB.UvScaleV, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(cellB.UvBiasU, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(cellB.UvBiasV, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(cellB.Exposure, Is.EqualTo(0.5f));

            Assert.That(cellA.NodeName, Is.EqualTo("A"));
            Assert.That(cellA.CellX, Is.EqualTo(8u));
            Assert.That(cellA.CellY, Is.EqualTo(0u));
            Assert.That(cellA.AtlasWidth, Is.EqualTo(16u));
            Assert.That(cellA.CellW, Is.EqualTo(4u));
            Assert.That(cellA.UvScaleU, Is.EqualTo(0.5f * 4f / 16f).Within(1e-6f));
            Assert.That(cellA.UvScaleV, Is.EqualTo(0.5f * 4f / 16f).Within(1e-6f));
            Assert.That(cellA.UvBiasU, Is.EqualTo((0.25f * 4f + 8f) / 16f).Within(1e-6f));
            Assert.That(cellA.UvBiasV, Is.EqualTo((0.25f * 4f + 0f) / 16f).Within(1e-6f));
            Assert.That(cellA.Exposure, Is.EqualTo(2.0f));
        });

        // 像素拷贝：B 在 (0,0)，A 在 (8,0)
        int Idx(int x, int y, int c) => (y * 16 + x) * 3 + c;
        Assert.Multiple(() =>
        {
            Assert.That(atlas.Rgb8[Idx(0, 0, 0)], Is.EqualTo((byte)40));
            Assert.That(atlas.Rgb8[Idx(0, 0, 2)], Is.EqualTo((byte)60));
            Assert.That(atlas.Rgb8[Idx(7, 7, 1)], Is.EqualTo((byte)50));
            Assert.That(atlas.Rgb8[Idx(8, 0, 0)], Is.EqualTo((byte)10));
            Assert.That(atlas.Rgb8[Idx(11, 3, 1)], Is.EqualTo((byte)20));
            Assert.That(atlas.Rgb8[Idx(12, 0, 0)], Is.EqualTo((byte)0), "块外像素保持黑色");
        });

        // metadata JSON 可解析且字段与结果一致
        Assert.That(atlas.MetaJson, Is.Not.Null.And.Not.Empty);
        using (var doc = JsonDocument.Parse(atlas.MetaJson))
        {
            var root = doc.RootElement;
            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("scene").GetString(), Is.EqualTo("test_scene"));
                Assert.That(root.GetProperty("width").GetUInt32(), Is.EqualTo(16u));
                Assert.That(root.GetProperty("height").GetUInt32(), Is.EqualTo(16u));
                Assert.That(root.GetProperty("texelCount").GetInt32(), Is.EqualTo(20));
                Assert.That(root.GetProperty("cells").GetArrayLength(), Is.EqualTo(2));
                JsonElement first = default, second = default;
                var cells = root.GetProperty("cells");
                for (int i = 0; i < cells.GetArrayLength(); i++)
                {
                    var nodeName = cells[i].GetProperty("nodeName").GetString();
                    if (nodeName == "A")
                        first = cells[i];
                    else if (nodeName == "B")
                        second = cells[i];
                }
                Assert.That(first.GetProperty("nodeName").GetString(), Is.EqualTo("A"));
                Assert.That(first.GetProperty("cellX").GetUInt32(), Is.EqualTo(8u));
                Assert.That(first.GetProperty("uvScaleU").GetDouble(), Is.EqualTo(0.125).Within(1e-6));
                Assert.That(second.GetProperty("nodeName").GetString(), Is.EqualTo("B"));
                Assert.That(second.GetProperty("cellW").GetUInt32(), Is.EqualTo(8u));
            });
        }
    }

    [Test]
    public void BuildSceneAtlas_NoSucceededNodes_ReturnsNull()
    {
        var skipped = new BakerLightmapNodeResult { Name = "S", Skipped = true };
        var failed = new BakerLightmapNodeResult { Name = "F", Succeeded = false, Error = "bad" };
        Assert.That(BakerLightmapSceneLayout.BuildSceneAtlas("empty", new[] { skipped, failed }), Is.Null);
    }

    [Test]
    public void RunPerNode_WritesSceneAtlasPngAndMetadata()
    {
        var dir = TempDir();
        try
        {
            var scene = MakeScene(2);
            var nodes = new List<BakerLightmapNodeSettings>
            {
                new BakerLightmapNodeSettings { Name = "Floor", InstanceIndices = new[] { 0 }, AtlasSize = 8, Exposure = 1.0f },
                new BakerLightmapNodeSettings { Name = "Wall", InstanceIndices = new[] { 1 }, AtlasSize = 16, Exposure = 0.5f },
                new BakerLightmapNodeSettings { Name = "Skipped", InstanceIndices = new[] { 0 }, Enabled = false, AtlasSize = 8 },
            };

            var outcome = BakerLightmapJob.RunPerNode(scene, nodes, new BakerLightmapJobOptions { JobDir = dir });

            var atlas = outcome.SceneAtlas;
            Assert.That(atlas, Is.Not.Null);
            // Wall(16x16) 在 (0,0)，Floor(8x8) 在 (16,0)，场景图集 32x32
            Assert.Multiple(() =>
            {
                Assert.That(atlas.Width, Is.EqualTo(32u));
                Assert.That(atlas.Height, Is.EqualTo(32u));
                Assert.That(atlas.Cells.Count, Is.EqualTo(2));
                Assert.That(atlas.TexelCount, Is.EqualTo(196 + 36));
                Assert.That(atlas.PngPath, Is.EqualTo(Path.GetFullPath(Path.Combine(dir, "scene_lightmap.png"))));
                Assert.That(atlas.MetaPath, Is.EqualTo(Path.GetFullPath(Path.Combine(dir, "scene_lightmap.json"))));
                Assert.That(File.Exists(atlas.PngPath), Is.True);
                Assert.That(File.Exists(atlas.MetaPath), Is.True);
            });

            var png = ParsePng(File.ReadAllBytes(atlas.PngPath));
            Assert.Multiple(() =>
            {
                Assert.That(png.Width, Is.EqualTo(32u));
                Assert.That(png.Height, Is.EqualTo(32u));
                Assert.That(PixelR(png.Raw, 32, 2, 2), Is.EqualTo(ExpectedRgb(2.0f, 0.5f)), "Wall cell 内容区");
                Assert.That(PixelR(png.Raw, 32, 18, 2), Is.EqualTo(ExpectedRgb(2.0f, 1.0f)), "Floor cell 内容区（偏移 16）");
                Assert.That(PixelR(png.Raw, 32, 0, 0), Is.EqualTo((byte)0), "cell 边界 texel 不参与覆盖");
            });

            using (var doc = JsonDocument.Parse(File.ReadAllText(atlas.MetaPath)))
            {
                var root = doc.RootElement;
                Assert.That(root.GetProperty("scene").GetString(), Is.EqualTo("scene_atlas"));
                Assert.That(root.GetProperty("width").GetUInt32(), Is.EqualTo(32u));
                var cells = root.GetProperty("cells");
                Assert.That(cells.GetArrayLength(), Is.EqualTo(2));
                JsonElement floorCell = default, wallCell = default;
                for (int i = 0; i < cells.GetArrayLength(); i++)
                {
                    var name = cells[i].GetProperty("nodeName").GetString();
                    if (name == "Floor")
                        floorCell = cells[i];
                    else if (name == "Wall")
                        wallCell = cells[i];
                }
                Assert.That(floorCell.ValueKind, Is.EqualTo(JsonValueKind.Object));
                Assert.That(wallCell.ValueKind, Is.EqualTo(JsonValueKind.Object));
                Assert.Multiple(() =>
                {
                    Assert.That(wallCell.GetProperty("cellX").GetUInt32(), Is.EqualTo(0u));
                    Assert.That(wallCell.GetProperty("uvScaleU").GetDouble(), Is.EqualTo(14.0 * 16.0 / (16.0 * 32.0)).Within(1e-6));
                    Assert.That(floorCell.GetProperty("cellX").GetUInt32(), Is.EqualTo(16u));
                    Assert.That(floorCell.GetProperty("uvScaleU").GetDouble(), Is.EqualTo(6.0 * 8.0 / (8.0 * 32.0)).Within(1e-6));
                    Assert.That(floorCell.GetProperty("uvBiasU").GetDouble(), Is.EqualTo((0.125 * 8.0 + 16.0) / 32.0).Within(1e-6));
                    Assert.That(floorCell.GetProperty("uvBiasV").GetDouble(), Is.EqualTo((0.125 * 8.0 + 0.0) / 32.0).Within(1e-6));
                    Assert.That(floorCell.GetProperty("exposure").GetDouble(), Is.EqualTo(1.0).Within(1e-6));
                });
            }
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }
}
