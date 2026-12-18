using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using EngineNS.Bricks.Bake;
using NUnit.Framework;
using ProjectCooker.Command;

namespace EngineNS.Tests.Baker;

/// <summary>lightmap 出图链路（UV0 光栅化 → worker → RGB8/PNG）测试。</summary>
[TestFixture]
public class BakerLightmapPipelineTests
{
    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_lm_pipeline_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static BakerGeometry QuadUV(float umin, float umax, float y = 0.0f)
    {
        return new BakerGeometry
        {
            Name = "quad",
            Positions = new[]
            {
                new BakerVec3(-1, y, -1),
                new BakerVec3(1, y, -1),
                new BakerVec3(1, y, 1),
                new BakerVec3(-1, y, 1),
            },
            Normals = new[]
            {
                new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 1, 0),
            },
            UVs = new[]
            {
                new BakerVec2(umin, 0), new BakerVec2(umax, 0), new BakerVec2(umax, 1), new BakerVec2(umin, 1),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    static BakerScene QuadScene(BakerGeometry geo, BakerTransform? transform = null, params BakerLight[] lights)
    {
        var scene = new BakerScene { Name = "lm_pipeline" };
        scene.Geometries.Add(geo);
        scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = transform ?? BakerTransform.Identity });
        if (lights != null)
            scene.Lights.AddRange(lights);
        return scene;
    }

    static BakerLight DownLight(float intensity = 2.0f, BakerVec3? color = null)
    {
        return new BakerLight
        {
            Kind = EBakerLightKind.Directional,
            Direction = new BakerVec3(0, -1, 0),
            Color = color ?? new BakerVec3(1, 1, 1),
            Intensity = intensity,
        };
    }

    static BakerLightmapTexel FindTexel(List<BakerLightmapTexel> texels, uint x, uint y)
    {
        for (int i = 0; i < texels.Count; i++)
        {
            if (texels[i].X == x && texels[i].Y == y)
                return texels[i];
        }
        throw new AssertionException($"texel ({x},{y}) not covered");
    }

    static void AssertVec(BakerVec3 actual, float ex, float ey, float ez, float tol = 1e-4f)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.X, Is.EqualTo(ex).Within(tol), "X");
            Assert.That(actual.Y, Is.EqualTo(ey).Within(tol), "Y");
            Assert.That(actual.Z, Is.EqualTo(ez).Within(tol), "Z");
        });
    }

    static byte ExpectedRgb(float irradiance, float exposure = 1.0f)
    {
        double radiance = irradiance / System.Math.PI * exposure;
        if (radiance <= 0)
            return 0;
        if (radiance >= 1)
            return 255;
        double srgb = System.Math.Pow(radiance, 1.0 / 2.2);
        int v = (int)(srgb * 255.0 + 0.5);
        return (byte)System.Math.Clamp(v, 0, 255);
    }

    // ---------------- BakerLightmapAtlas ----------------

    [Test]
    public void Rasterize_FullQuad_CoversAllTexelsWithInterpolatedPosition()
    {
        var scene = QuadScene(QuadUV(0, 1));
        var texels = BakerLightmapAtlas.Rasterize(scene, 4, 4);
        Assert.That(texels.Count, Is.EqualTo(16));

        // 排序：按 Y 再按 X
        for (int i = 0; i < texels.Count; i++)
        {
            Assert.That(texels[i].X, Is.EqualTo((uint)(i % 4)));
            Assert.That(texels[i].Y, Is.EqualTo((uint)(i / 4)));
        }

        // texel (X,Y) 采样 UV=((X+0.5)/4,(Y+0.5)/4)；UV(u,v) -> local (-1+2u, 0, -1+2v)
        var t00 = FindTexel(texels, 0, 0);
        AssertVec(t00.Position, -0.75f, 0.0f, -0.75f);
        AssertVec(t00.Normal, 0.0f, 1.0f, 0.0f);

        var t33 = FindTexel(texels, 3, 3);
        AssertVec(t33.Position, 0.75f, 0.0f, 0.75f);
        AssertVec(t33.Normal, 0.0f, 1.0f, 0.0f);
    }

    [Test]
    public void Rasterize_PartialUV_CoversOnlyMappedRegion()
    {
        var scene = QuadScene(QuadUV(0.0f, 0.5f));
        var texels = BakerLightmapAtlas.Rasterize(scene, 4, 4);
        Assert.That(texels.Count, Is.EqualTo(8));
        foreach (var t in texels)
            Assert.That(t.X, Is.LessThan(2u), "only u in [0,0.5] should be covered");

        // X=1 => u=0.375；UV u∈[0,0.5] 映射到 local x∈[-1,1] => x = -1 + 4*0.375 = 0.5
        var t10 = FindTexel(texels, 1, 1);
        Assert.That(t10.Position.X, Is.EqualTo(0.5f).Within(1e-4f));
        // Y=1 => v=0.375 => local z = -1 + 2*0.375 = -0.25
        Assert.That(t10.Position.Z, Is.EqualTo(-0.25f).Within(1e-4f));
    }

    [Test]
    public void Rasterize_InstanceTransform_AppliesPointAndInverseTransposeNormal()
    {
        // 绕 Z 轴旋转 90 度 + 平移：local (x,y,z) -> origin + x*AxisX + y*AxisY + z*AxisZ
        var transform = new BakerTransform(
            new BakerVec3(0, 1, 0),
            new BakerVec3(-1, 0, 0),
            new BakerVec3(0, 0, 1),
            new BakerVec3(10, 2, 3));
        var scene = QuadScene(QuadUV(0, 1), transform);
        var texels = BakerLightmapAtlas.Rasterize(scene, 2, 2);
        Assert.That(texels.Count, Is.EqualTo(4));

        // texel (0,0): u=0.25,v=0.25 => local(-0.5,0,-0.5)
        var t00 = FindTexel(texels, 0, 0);
        AssertVec(t00.Position, 10.0f, 2.0f - 0.5f, 3.0f - 0.5f);
        // local normal (0,1,0) => world AxisY = (-1,0,0)
        AssertVec(t00.Normal, -1.0f, 0.0f, 0.0f);
    }

    [Test]
    public void Rasterize_OverlappingUV_FirstInstanceWins()
    {
        var scene = new BakerScene { Name = "overlap" };
        scene.Geometries.Add(QuadUV(0, 1, 0.0f));
        scene.Geometries.Add(QuadUV(0, 1, 5.0f));
        scene.Instances.Add(new BakerInstance { GeometryIndex = 0, Transform = BakerTransform.Identity });
        scene.Instances.Add(new BakerInstance { GeometryIndex = 1, Transform = BakerTransform.Identity });

        var texels = BakerLightmapAtlas.Rasterize(scene, 2, 2);
        Assert.That(texels.Count, Is.EqualTo(4));
        foreach (var t in texels)
            Assert.That(t.Position.Y, Is.EqualTo(0.0f).Within(1e-4f), "second overlapping instance must not overwrite first");
    }

    [Test]
    public void Rasterize_MissingUVOrDegenerateTransform_Skipped()
    {
        var noUv = new BakerGeometry
        {
            Name = "no_uv",
            Positions = new[]
            {
                new BakerVec3(0, 0, 0), new BakerVec3(1, 0, 0), new BakerVec3(0, 0, 1),
            },
            Indices = new uint[] { 0, 1, 2 },
        };
        var scene = QuadScene(noUv);
        Assert.That(BakerLightmapAtlas.Rasterize(scene, 4, 4).Count, Is.EqualTo(0));

        var degenerate = new BakerTransform(
            new BakerVec3(0, 0, 0), new BakerVec3(0, 1, 0), new BakerVec3(0, 0, 1), new BakerVec3(1, 2, 3));
        var scene2 = QuadScene(QuadUV(0, 1), degenerate);
        Assert.That(BakerLightmapAtlas.Rasterize(scene2, 4, 4).Count, Is.EqualTo(0));
    }

    [Test]
    public void Rasterize_InvalidAtlasSize_Throws()
    {
        var scene = QuadScene(QuadUV(0, 1));
        Assert.Throws<BakerFormatException>(() => BakerLightmapAtlas.Rasterize(scene, 0, 4));
        Assert.Throws<BakerFormatException>(() => BakerLightmapAtlas.Rasterize(scene, 4, BakerLightmapDesc.MaxDimension + 1));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapAtlas.Rasterize(null, 4, 4));
    }

    // ---------------- BakerLightmapImage ----------------

    [Test]
    public void BuildRgb8_AppliesPiScaleExposureGammaAndBlackBackground()
    {
        var desc = new BakerLightmapDesc { Width = 2, Height = 2 };
        var irr = new List<BakerLightmapIrradiance>
        {
            // (0,0): radiance = π/π * 1 = 1 -> 255
            new BakerLightmapIrradiance { X = 0, Y = 0, Irradiance = new BakerVec3((float)System.Math.PI, (float)System.Math.PI, (float)System.Math.PI) },
            // (1,0): radiance = (π/4)/π = 0.25，仅 R 通道
            new BakerLightmapIrradiance { X = 1, Y = 0, Irradiance = new BakerVec3((float)(System.Math.PI / 4.0), 0, 0) },
            // (0,1): 负值/NaN -> 黑
            new BakerLightmapIrradiance { X = 0, Y = 1, Irradiance = new BakerVec3(-5, float.NaN, float.PositiveInfinity) },
            // (1,1) 未覆盖 -> 黑
        };

        var rgb = BakerLightmapImage.BuildRgb8(desc, irr);
        Assert.That(rgb.Length, Is.EqualTo(2 * 2 * 3));

        // (0,0)
        Assert.That(rgb[0], Is.EqualTo((byte)255));
        Assert.That(rgb[1], Is.EqualTo((byte)255));
        Assert.That(rgb[2], Is.EqualTo((byte)255));

        // (1,0): R=pow(0.25,1/2.2)*255≈136；G/B=0
        byte rExpected = ExpectedRgb((float)(System.Math.PI / 4.0));
        Assert.That(rgb[3], Is.EqualTo(rExpected));
        Assert.That(rgb[4], Is.EqualTo((byte)0));
        Assert.That(rgb[5], Is.EqualTo((byte)0));

        // (0,1) 与未覆盖的 (1,1) 全黑
        Assert.That(rgb[6], Is.EqualTo((byte)0));
        Assert.That(rgb[7], Is.EqualTo((byte)0));
        Assert.That(rgb[8], Is.EqualTo((byte)0));
        Assert.That(rgb[9], Is.EqualTo((byte)0));
        Assert.That(rgb[10], Is.EqualTo((byte)0));
        Assert.That(rgb[11], Is.EqualTo((byte)0));

        // Exposure=2 时 (1,0) radiance 翻倍
        var rgb2 = BakerLightmapImage.BuildRgb8(desc, irr, 2.0f);
        Assert.That(rgb2[3], Is.EqualTo(ExpectedRgb((float)(System.Math.PI / 4.0), 2.0f)));
        Assert.That(rgb2[3], Is.GreaterThan(rgb[3]));
    }

    [Test]
    public void BuildRgb8_InvalidExposure_Throws()
    {
        var desc = new BakerLightmapDesc { Width = 1, Height = 1 };
        var empty = new List<BakerLightmapIrradiance>();
        Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapImage.BuildRgb8(desc, empty, -1.0f));
        Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapImage.BuildRgb8(desc, empty, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapImage.BuildRgb8(desc, empty, float.PositiveInfinity));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapImage.BuildRgb8(null, empty));
    }

    struct ParsedPng
    {
        public uint Width;
        public uint Height;
        public byte BitDepth;
        public byte ColorType;
        public byte[] RawScanlines;
    }

    static uint Crc32(byte[] data, int offset, int count)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < count; i++)
        {
            crc ^= data[offset + i];
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    static uint ReadBE(byte[] b, int o)
        => ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];

    static ParsedPng ParsePng(byte[] png)
    {
        var sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Assert.That(png.Length, Is.GreaterThan(8));
        for (int i = 0; i < 8; i++)
            Assert.That(png[i], Is.EqualTo(sig[i]), "PNG signature");

        var parsed = new ParsedPng();
        bool sawIhdr = false, sawIend = false;
        using var idatStream = new MemoryStream();
        int pos = 8;
        while (pos < png.Length)
        {
            uint len = ReadBE(png, pos);
            string type = Encoding.ASCII.GetString(png, pos + 4, 4);
            int dataStart = pos + 8;
            Assert.That(dataStart + (int)len + 4, Is.LessThanOrEqualTo(png.Length), $"chunk {type} truncated");
            uint storedCrc = ReadBE(png, dataStart + (int)len);
            uint calcCrc = Crc32(png, pos + 4, 4 + (int)len);
            Assert.That(storedCrc, Is.EqualTo(calcCrc), $"CRC mismatch in chunk {type}");

            if (type == "IHDR")
            {
                Assert.That(len, Is.EqualTo(13));
                parsed.Width = ReadBE(png, dataStart);
                parsed.Height = ReadBE(png, dataStart + 4);
                parsed.BitDepth = png[dataStart + 8];
                parsed.ColorType = png[dataStart + 9];
                Assert.That(png[dataStart + 10], Is.EqualTo((byte)0), "compression");
                Assert.That(png[dataStart + 11], Is.EqualTo((byte)0), "filter");
                Assert.That(png[dataStart + 12], Is.EqualTo((byte)0), "interlace");
                sawIhdr = true;
            }
            else if (type == "IDAT")
            {
                idatStream.Write(png, dataStart, (int)len);
            }
            else if (type == "IEND")
            {
                Assert.That(len, Is.EqualTo(0u));
                sawIend = true;
            }
            pos = dataStart + (int)len + 4;
        }

        Assert.That(pos, Is.EqualTo(png.Length), "trailing bytes after IEND");
        Assert.That(sawIhdr && sawIend, Is.True);
        Assert.That(idatStream.Length, Is.GreaterThan(0));

        var compressed = idatStream.ToArray();
        using var decompressed = new MemoryStream();
        using (var z = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress))
            z.CopyTo(decompressed);
        parsed.RawScanlines = decompressed.ToArray();
        return parsed;
    }

    [Test]
    public void EncodeRgb8Png_ProducesValidChunksAndRoundTripsPixels()
    {
        var rgb = new byte[]
        {
            255, 0, 0,    0, 255, 0,
            0, 0, 255,    10, 20, 30,
        };
        var png = BakerLightmapImage.EncodeRgb8Png(2, 2, rgb);
        var parsed = ParsePng(png);
        Assert.That(parsed.Width, Is.EqualTo(2u));
        Assert.That(parsed.Height, Is.EqualTo(2u));
        Assert.That(parsed.BitDepth, Is.EqualTo((byte)8));
        Assert.That(parsed.ColorType, Is.EqualTo((byte)2));

        // 每行 1 字节 filter(0) + 3*W 像素
        Assert.That(parsed.RawScanlines.Length, Is.EqualTo(2 * (1 + 6)));
        for (int y = 0; y < 2; y++)
        {
            int rowStart = y * 7;
            Assert.That(parsed.RawScanlines[rowStart], Is.EqualTo((byte)0), "filter type");
            for (int i = 0; i < 6; i++)
                Assert.That(parsed.RawScanlines[rowStart + 1 + i], Is.EqualTo(rgb[y * 6 + i]));
        }
    }

    [Test]
    public void EncodeRgb8Png_InvalidArguments_Throw()
    {
        Assert.Throws<ArgumentException>(() => BakerLightmapImage.EncodeRgb8Png(0, 2, new byte[0]));
        Assert.Throws<ArgumentException>(() => BakerLightmapImage.EncodeRgb8Png(2, 0, new byte[0]));
        Assert.Throws<ArgumentNullException>(() => BakerLightmapImage.EncodeRgb8Png(2, 2, null));
        Assert.Throws<ArgumentException>(() => BakerLightmapImage.EncodeRgb8Png(2, 2, new byte[11]));
    }

    [Test]
    public void SaveRgb8Png_CreatesDirectoryAndWritesFile()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "sub", "nested", "out.png");
            var rgb = new byte[] { 1, 2, 3 };
            BakerLightmapImage.SaveRgb8Png(path, 1, 1, rgb);
            Assert.That(File.Exists(path), Is.True);
            var parsed = ParsePng(File.ReadAllBytes(path));
            Assert.That(parsed.Width, Is.EqualTo(1u));
            Assert.That(parsed.Height, Is.EqualTo(1u));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---------------- TtBakerJobRunner.RunLightmapDirect ----------------

    [Test]
    public void RunLightmapDirect_FloorWithDirectionalLight_WritesPngWithExpectedPixels()
    {
        var dir = TempDir();
        try
        {
            var scene = QuadScene(QuadUV(0, 1), null, DownLight(2.0f));
            var pngPath = Path.Combine(dir, "out", "lightmap.png");
            var outcome = TtBakerJobRunner.RunLightmapDirect(scene, dir, pngPath, 4, 1.0f);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Width, Is.EqualTo(4u));
                Assert.That(outcome.Height, Is.EqualTo(4u));
                Assert.That(outcome.TexelCount, Is.EqualTo(16));
                Assert.That(outcome.LightmapPath, Is.EqualTo(Path.GetFullPath(pngPath)));
                Assert.That(File.Exists(outcome.ScenePath), Is.True);
                Assert.That(File.Exists(outcome.RequestPath), Is.True);
                Assert.That(File.Exists(outcome.ResultPath), Is.True);
                Assert.That(File.Exists(pngPath), Is.True);
                Assert.That(outcome.Job.Result.TaskKind, Is.EqualTo(EBakerTaskKind.LightmapDirect));
                Assert.That(outcome.Job.Result.LightmapResults.Count, Is.EqualTo(16));
                Assert.That(outcome.Job.StdOut, Does.Contain("texels=16"));
            });

            var parsed = ParsePng(File.ReadAllBytes(pngPath));
            Assert.That(parsed.Width, Is.EqualTo(4u));
            Assert.That(parsed.Height, Is.EqualTo(4u));
            Assert.That(parsed.RawScanlines.Length, Is.EqualTo(4 * (1 + 12)));

            // E=(2,2,2)，radiance=2/π
            byte expected = ExpectedRgb(2.0f);
            for (int y = 0; y < 4; y++)
            {
                int rowStart = y * 13;
                Assert.That(parsed.RawScanlines[rowStart], Is.EqualTo((byte)0));
                for (int x = 0; x < 4; x++)
                {
                    int p = rowStart + 1 + x * 3;
                    Assert.That(parsed.RawScanlines[p], Is.EqualTo(expected), $"R({x},{y})");
                    Assert.That(parsed.RawScanlines[p + 1], Is.EqualTo(expected), $"G({x},{y})");
                    Assert.That(parsed.RawScanlines[p + 2], Is.EqualTo(expected), $"B({x},{y})");
                }
            }
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RunLightmapDirect_NoCoveredTexels_Throws()
    {
        var dir = TempDir();
        try
        {
            var noUv = new BakerGeometry
            {
                Name = "no_uv",
                Positions = new[]
                {
                    new BakerVec3(0, 0, 0), new BakerVec3(1, 0, 0), new BakerVec3(0, 0, 1),
                },
                Indices = new uint[] { 0, 1, 2 },
            };
            var scene = QuadScene(noUv, null, DownLight());
            var ex = Assert.Throws<InvalidOperationException>(() =>
                TtBakerJobRunner.RunLightmapDirect(scene, dir, Path.Combine(dir, "lightmap.png"), 4, 1.0f));
            Assert.That(ex.Message, Does.Contain("0 texels"));
            Assert.That(File.Exists(Path.Combine(dir, "lightmap.png")), Is.False);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    // ---------------- BakerLightmapJob（编辑器/TitanCMD 共用） ----------------

    [Test]
    public void BakerLightmapJob_Run_DefaultOutput_WritesPngUnderJobDir()
    {
        var dir = TempDir();
        try
        {
            var scene = QuadScene(QuadUV(0, 1), null, DownLight(2.0f));
            var outcome = BakerLightmapJob.Run(scene, new BakerLightmapJobOptions
            {
                AtlasSize = 4,
                JobDir = dir,
            });

            var expectedPng = Path.Combine(Path.GetFullPath(dir), "lightmap.png");
            Assert.Multiple(() =>
            {
                Assert.That(outcome.JobDir, Is.EqualTo(Path.GetFullPath(dir)));
                Assert.That(outcome.LightmapPath, Is.EqualTo(expectedPng));
                Assert.That(outcome.Width, Is.EqualTo(4u));
                Assert.That(outcome.Height, Is.EqualTo(4u));
                Assert.That(outcome.TexelCount, Is.EqualTo(16));
                Assert.That(outcome.Exposure, Is.EqualTo(BakerLightmapImage.DefaultExposure));
                Assert.That(outcome.Job.Result.TaskKind, Is.EqualTo(EBakerTaskKind.LightmapDirect));
                Assert.That(outcome.Job.StdOut, Does.Contain("texels=16"));
                Assert.That(File.Exists(expectedPng), Is.True);
                Assert.That(File.Exists(outcome.ScenePath), Is.True);
                Assert.That(File.Exists(outcome.RequestPath), Is.True);
                Assert.That(File.Exists(outcome.ResultPath), Is.True);
            });

            // 请求名默认取 scene.Name
            var request = BakerSceneCodec.RequestFromContainer(BakerContainer.Load(outcome.RequestPath, BakerContract.KindRequest));
            Assert.That(request.JobName, Is.EqualTo("lm_pipeline"));

            var expected = ExpectedRgb(2.0f, BakerLightmapImage.DefaultExposure);
            var parsed = ParsePng(File.ReadAllBytes(expectedPng));
            Assert.That(parsed.Width, Is.EqualTo(4u));
            Assert.That(parsed.Height, Is.EqualTo(4u));
            for (int y = 0; y < 4; y++)
            {
                int rowStart = y * 13;
                for (int x = 0; x < 4; x++)
                {
                    int p = rowStart + 1 + x * 3;
                    Assert.That(parsed.RawScanlines[p], Is.EqualTo(expected), $"R({x},{y})");
                    Assert.That(parsed.RawScanlines[p + 1], Is.EqualTo(expected), $"G({x},{y})");
                    Assert.That(parsed.RawScanlines[p + 2], Is.EqualTo(expected), $"B({x},{y})");
                }
            }
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void BakerLightmapJob_Run_JobNameOverrideAndCustomLightmapPath()
    {
        var dir = TempDir();
        try
        {
            var scene = QuadScene(QuadUV(0, 1), null, DownLight(1.0f));
            var pngPath = Path.Combine(dir, "out", "custom.png");
            var outcome = BakerLightmapJob.Run(scene, new BakerLightmapJobOptions
            {
                AtlasSize = 2,
                Exposure = 1.0f,
                JobDir = dir,
                LightmapPath = pngPath,
                JobName = "custom_job",
            });

            Assert.Multiple(() =>
            {
                Assert.That(outcome.LightmapPath, Is.EqualTo(Path.GetFullPath(pngPath)));
                Assert.That(File.Exists(pngPath), Is.True);
                Assert.That(outcome.TexelCount, Is.EqualTo(4));
                Assert.That(outcome.Exposure, Is.EqualTo(1.0f));
                Assert.That(outcome.Job.Result.JobName, Is.EqualTo("custom_job"));
            });
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void BakerLightmapJob_Run_NoCoveredTexels_Throws()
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
            var scene = QuadScene(noUv, null, DownLight());
            var ex = Assert.Throws<InvalidOperationException>(() => BakerLightmapJob.Run(scene, new BakerLightmapJobOptions { AtlasSize = 4, JobDir = dir }));
            Assert.That(ex.Message, Does.Contain("0 texels"));
            Assert.That(File.Exists(Path.Combine(dir, "lightmap.png")), Is.False);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void BakerLightmapJob_Run_InvalidOptions_Throw()
    {
        var dir = TempDir();
        try
        {
            var scene = QuadScene(QuadUV(0, 1), null, DownLight());
            Assert.Throws<BakerFormatException>(() => BakerLightmapJob.Run(scene, new BakerLightmapJobOptions { AtlasSize = 0, JobDir = dir }));
            Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapJob.Run(scene, new BakerLightmapJobOptions { AtlasSize = 4, Exposure = float.NaN, JobDir = dir }));
            Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapJob.Run(scene, new BakerLightmapJobOptions { AtlasSize = 4, Exposure = -1.0f, JobDir = dir }));
            Assert.Throws<ArgumentOutOfRangeException>(() => BakerLightmapJob.Run(scene, new BakerLightmapJobOptions { AtlasSize = 4, TimeoutMs = 0, JobDir = dir }));
            Assert.Throws<ArgumentNullException>(() => BakerLightmapJob.Run((BakerScene)null));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public void BakerLightmapJob_RunWorker_MissingInputs_Throw()
    {
        var dir = TempDir();
        try
        {
            var scenePath = Path.Combine(dir, "scene.baker");
            var requestPath = Path.Combine(dir, "request.baker");
            Assert.Throws<ArgumentException>(() => BakerLightmapJob.RunWorker(null, requestPath, dir));
            Assert.Throws<ArgumentException>(() => BakerLightmapJob.RunWorker(scenePath, null, dir));
            Assert.Throws<FileNotFoundException>(() => BakerLightmapJob.RunWorker(scenePath, requestPath, dir));
            File.WriteAllBytes(scenePath, new byte[] { 1, 2, 3 });
            Assert.Throws<FileNotFoundException>(() => BakerLightmapJob.RunWorker(scenePath, requestPath, dir));
            Assert.Throws<FileNotFoundException>(() => BakerLightmapJob.ResolveWorkerPath(Path.Combine(dir, "no_such_worker.exe")));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }
}
