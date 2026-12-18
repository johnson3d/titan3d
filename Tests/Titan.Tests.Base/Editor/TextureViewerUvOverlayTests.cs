using System;
using System.Collections.Generic;
using EngineNS.Editor.Forms;
using NUnit.Framework;

namespace EngineNS.Tests.Editor;

[TestFixture]
public class TextureViewerUvOverlayTests
{
    [Test]
    public void MapUvToScreen_UsesTopLeftOriginAndImageSize()
    {
        var imageMin = new Vector2(10, 20);
        var imageSize = new Vector2(200, 100);

        var uv0 = new Vector2(0, 0);
        var uv1 = new Vector2(1, 1);
        var uvMid = new Vector2(0.25f, 0.5f);

        var p0 = TtTextureViewerUvOverlay.MapUvToScreen(in uv0, in imageMin, in imageSize);
        var p1 = TtTextureViewerUvOverlay.MapUvToScreen(in uv1, in imageMin, in imageSize);
        var pMid = TtTextureViewerUvOverlay.MapUvToScreen(in uvMid, in imageMin, in imageSize);

        Assert.That(p0, Is.EqualTo(new Vector2(10, 20)));
        Assert.That(p1, Is.EqualTo(new Vector2(210, 120)));
        Assert.That(pMid, Is.EqualTo(new Vector2(60, 70)));
    }

    [Test]
    public void CalcOverlaySampleStride_CapsDrawCountWhenOverBudget()
    {
        const int max = TtTextureViewerUvOverlay.DefaultMaxDrawTriangles;
        Assert.That(TtTextureViewerUvOverlay.CalcOverlaySampleStride(0, max), Is.EqualTo(1));
        Assert.That(TtTextureViewerUvOverlay.CalcOverlaySampleStride(-5, max), Is.EqualTo(1));
        Assert.That(TtTextureViewerUvOverlay.CalcOverlaySampleStride(100, max), Is.EqualTo(1));
        Assert.That(TtTextureViewerUvOverlay.CalcOverlaySampleStride(max, max), Is.EqualTo(1));
        Assert.That(TtTextureViewerUvOverlay.CalcOverlaySampleStride(max + 1, max), Is.EqualTo(2));
        Assert.That(TtTextureViewerUvOverlay.CalcOverlaySampleStride(45000, 20000), Is.EqualTo(3));

        Assert.That(TtTextureViewerUvOverlay.CalcDrawnTriangleCount(0, max), Is.EqualTo(0));
        Assert.That(TtTextureViewerUvOverlay.CalcDrawnTriangleCount(100, max), Is.EqualTo(100));
        Assert.That(TtTextureViewerUvOverlay.CalcDrawnTriangleCount(45000, 20000), Is.EqualTo(15000));
    }

    [Test]
    public void BuildTriangleUVs_ExpandsIndexedTrianglesInOrder()
    {
        var vertexUV = new[]
        {
            new Vector2(0, 0),
            new Vector2(1, 0),
            new Vector2(0, 1),
            new Vector2(0.5f, 0.5f),
        };
        var indices = new List<uint> { 0, 1, 2, 1, 3, 2 };

        var tris = TtTextureViewerUvOverlay.BuildTriangleUVs(vertexUV, indices);

        Assert.That(tris, Is.EqualTo(new[]
        {
            new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1),
            new Vector2(1, 0), new Vector2(0.5f, 0.5f), new Vector2(0, 1),
        }));
    }

    [Test]
    public void BuildTriangleUVs_SkipsOutOfRangeIndicesAndNonFiniteUVs()
    {
        var vertexUV = new[]
        {
            new Vector2(0, 0),
            new Vector2(1, 0),
            new Vector2(0, 1),
            new Vector2(float.NaN, 0.5f),
            new Vector2(float.PositiveInfinity, 0.25f),
        };
        // 三角形1: 索引越界 → 跳过
        // 三角形2: 含 NaN → 跳过
        // 三角形3: 含 +Inf → 跳过
        // 三角形4: 合法 → 保留
        // 尾部多出的两个索引不构成三角形 → 忽略
        var indices = new List<uint>
        {
            0, 1, 9,
            0, 1, 3,
            0, 4, 2,
            2, 0, 1,
            0, 1,
        };

        var tris = TtTextureViewerUvOverlay.BuildTriangleUVs(vertexUV, indices);

        Assert.That(tris, Is.EqualTo(new[]
        {
            new Vector2(0, 1), new Vector2(0, 0), new Vector2(1, 0),
        }));
    }

    [Test]
    public void BuildTriangleUVs_KeepsOutOfUnitRangeUVsForClipRect()
    {
        var vertexUV = new[]
        {
            new Vector2(-0.5f, 1.5f),
            new Vector2(1.25f, -0.25f),
            new Vector2(0.5f, 0.5f),
        };
        var indices = new List<uint> { 0, 1, 2 };

        var tris = TtTextureViewerUvOverlay.BuildTriangleUVs(vertexUV, indices);

        Assert.That(tris.Length, Is.EqualTo(3));
        Assert.That(tris[0], Is.EqualTo(new Vector2(-0.5f, 1.5f)));
        Assert.That(tris[1], Is.EqualTo(new Vector2(1.25f, -0.25f)));
    }

    [Test]
    public void BuildTriangleUVs_InvalidArgumentsReturnEmpty()
    {
        Assert.That(TtTextureViewerUvOverlay.BuildTriangleUVs(null, new List<uint> { 0, 1, 2 }), Is.Empty);
        Assert.That(TtTextureViewerUvOverlay.BuildTriangleUVs(new[] { new Vector2(0, 0) }, null), Is.Empty);
        Assert.That(TtTextureViewerUvOverlay.BuildTriangleUVs(new[] { new Vector2(0, 0) }, new List<uint> { 0, 1 }), Is.Empty);
    }

    [Test]
    public void IsSameRName_ComparesByAddressAndType()
    {
        Assert.That(TtTextureViewerUvOverlay.IsSameRName(null, null), Is.True);
        Assert.That(TtTextureViewerUvOverlay.IsSameRName(null, RName.GetRName("mesh/base/box.vms")), Is.False);

        var rn1 = RName.GetRName("mesh/base/box.vms", RName.ERNameType.Engine);
        var rn2 = RName.GetRName("mesh/base/box.vms", RName.ERNameType.Engine);
        var rnOtherType = RName.GetRName("mesh/base/box.vms", RName.ERNameType.Game);
        Assert.That(TtTextureViewerUvOverlay.IsSameRName(rn1, rn2), Is.True);
        Assert.That(TtTextureViewerUvOverlay.IsSameRName(rn1, rnOtherType), Is.False);
    }

    const string SampleAtlasJson = @"{
  ""version"": 1,
  ""scene"": ""cornell"",
  ""width"": 1024,
  ""height"": 1024,
  ""texelCount"": 123,
  ""cells"": [
    {
      ""nodeName"": ""Floor"",
      ""nodeIndex"": 0,
      ""instanceIndex"": 1,
      ""geometryIndex"": 2,
      ""cellX"": 0,
      ""cellY"": 0,
      ""cellW"": 512,
      ""cellH"": 512,
      ""atlasWidth"": 1024,
      ""atlasHeight"": 1024,
      ""uvMinU"": 0.1,
      ""uvMinV"": 0.2,
      ""uvMaxU"": 0.9,
      ""uvMaxV"": 0.8,
      ""uvScaleU"": 0.5625,
      ""uvScaleV"": 0.25,
      ""uvBiasU"": 0.001,
      ""uvBiasV"": 0.002,
      ""exposure"": 1.5,
      ""texelCount"": 99
    },
    {
      ""nodeName"": ""Box"",
      ""nodeIndex"": 3,
      ""instanceIndex"": 4,
      ""geometryIndex"": 5,
      ""cellX"": 512,
      ""cellY"": 512,
      ""cellW"": 512,
      ""cellH"": 512,
      ""atlasWidth"": 1024,
      ""atlasHeight"": 1024,
      ""uvMinU"": 0.25,
      ""uvMinV"": 0.25,
      ""uvMaxU"": 0.75,
      ""uvMaxV"": 0.75,
      ""uvScaleU"": 0.5,
      ""uvScaleV"": 0.5,
      ""uvBiasU"": 0.5,
      ""uvBiasV"": 0.5,
      ""exposure"": 1.0,
      ""texelCount"": 24
    }
  ]
}";

    [Test]
    public void ParseAtlasMeta_ReadsCellsAndFields()
    {
        var meta = TtTextureViewerUvOverlay.ParseAtlasMeta(SampleAtlasJson);

        Assert.That(meta, Is.Not.Null);
        Assert.That(meta.Version, Is.EqualTo(1));
        Assert.That(meta.Scene, Is.EqualTo("cornell"));
        Assert.That(meta.Width, Is.EqualTo(1024u));
        Assert.That(meta.Height, Is.EqualTo(1024u));
        Assert.That(meta.TexelCount, Is.EqualTo(123));
        Assert.That(meta.Cells.Count, Is.EqualTo(2));

        var c0 = meta.Cells[0];
        Assert.That(c0.NodeName, Is.EqualTo("Floor"));
        Assert.That(c0.NodeIndex, Is.EqualTo(0));
        Assert.That(c0.InstanceIndex, Is.EqualTo(1));
        Assert.That(c0.GeometryIndex, Is.EqualTo(2));
        Assert.That(c0.CellX, Is.EqualTo(0u));
        Assert.That(c0.CellY, Is.EqualTo(0u));
        Assert.That(c0.CellW, Is.EqualTo(512u));
        Assert.That(c0.CellH, Is.EqualTo(512u));
        Assert.That(c0.AtlasWidth, Is.EqualTo(1024u));
        Assert.That(c0.AtlasHeight, Is.EqualTo(1024u));
        Assert.That(c0.UvMinU, Is.EqualTo(0.1f));
        Assert.That(c0.UvMinV, Is.EqualTo(0.2f));
        Assert.That(c0.UvMaxU, Is.EqualTo(0.9f));
        Assert.That(c0.UvMaxV, Is.EqualTo(0.8f));
        Assert.That(c0.UvScaleU, Is.EqualTo(0.5625f));
        Assert.That(c0.UvScaleV, Is.EqualTo(0.25f));
        Assert.That(c0.UvBiasU, Is.EqualTo(0.001f));
        Assert.That(c0.UvBiasV, Is.EqualTo(0.002f));
        Assert.That(c0.Exposure, Is.EqualTo(1.5f));
        Assert.That(c0.TexelCount, Is.EqualTo(99));

        var c1 = meta.Cells[1];
        Assert.That(c1.NodeName, Is.EqualTo("Box"));
        Assert.That(c1.CellX, Is.EqualTo(512u));
        Assert.That(c1.UvScaleU, Is.EqualTo(0.5f));
        Assert.That(c1.UvBiasV, Is.EqualTo(0.5f));
    }

    [Test]
    public void ParseAtlasMeta_InvalidInputReturnsNull()
    {
        Assert.That(TtTextureViewerUvOverlay.ParseAtlasMeta(null), Is.Null);
        Assert.That(TtTextureViewerUvOverlay.ParseAtlasMeta(""), Is.Null);
        Assert.That(TtTextureViewerUvOverlay.ParseAtlasMeta("   "), Is.Null);
        Assert.That(TtTextureViewerUvOverlay.ParseAtlasMeta("not json"), Is.Null);
        Assert.That(TtTextureViewerUvOverlay.ParseAtlasMeta("[]"), Is.Null);
        Assert.That(TtTextureViewerUvOverlay.ParseAtlasMeta("{}"), Is.Not.Null);
    }

    [Test]
    public void TransformAtlasUv_AppliesCellAffine()
    {
        var cell = new TtUvOverlayAtlasCell
        {
            UvScaleU = 2.0f,
            UvScaleV = 0.5f,
            UvBiasU = 0.1f,
            UvBiasV = 0.25f,
        };

        var transformed = TtTextureViewerUvOverlay.TransformAtlasUv(new Vector2(0.25f, 0.4f), cell);

        Assert.That(transformed.X, Is.EqualTo(0.6f).Within(1e-5f));
        Assert.That(transformed.Y, Is.EqualTo(0.45f).Within(1e-5f));

        var uv = new Vector2(0.3f, 0.7f);
        Assert.That(TtTextureViewerUvOverlay.TransformAtlasUv(uv, null), Is.EqualTo(uv));
    }

    [Test]
    public void MatchAtlasCells_MatchesByExtraUVBounds()
    {
        var meta = TtTextureViewerUvOverlay.ParseAtlasMeta(SampleAtlasJson);

        var matchedFloor = TtTextureViewerUvOverlay.MatchAtlasCells(meta, new Vector2(0.1f, 0.2f), new Vector2(0.9f, 0.8f));
        Assert.That(matchedFloor, Is.EqualTo(new[] { 0 }));

        // 容差内的微小差异仍视为同一 bbox
        var matchedBox = TtTextureViewerUvOverlay.MatchAtlasCells(meta, new Vector2(0.25005f, 0.25f), new Vector2(0.75f, 0.74995f));
        Assert.That(matchedBox, Is.EqualTo(new[] { 1 }));

        var noMatch = TtTextureViewerUvOverlay.MatchAtlasCells(meta, new Vector2(0, 0), new Vector2(1, 1));
        Assert.That(noMatch, Is.Empty);

        // 同一 VMS 被多个实例引用（bbox 相同）时返回多个 cell
        var shared = new TtUvOverlayAtlasMeta();
        shared.Cells.Add(new TtUvOverlayAtlasCell { UvMinU = 0, UvMinV = 0, UvMaxU = 1, UvMaxV = 1 });
        shared.Cells.Add(new TtUvOverlayAtlasCell { UvMinU = 0, UvMinV = 0, UvMaxU = 1, UvMaxV = 1 });
        var matchedShared = TtTextureViewerUvOverlay.MatchAtlasCells(shared, new Vector2(0, 0), new Vector2(1, 1));
        Assert.That(matchedShared, Is.EqualTo(new[] { 0, 1 }));
    }

    [Test]
    public void ResolveAtlasCellIndices_SelectsRequestedOrMatched()
    {
        var meta = TtTextureViewerUvOverlay.ParseAtlasMeta(SampleAtlasJson);
        var matched = new[] { 0 };

        Assert.That(TtTextureViewerUvOverlay.ResolveAtlasCellIndices(meta, matched, -1), Is.EqualTo(new[] { 0 }));
        Assert.That(TtTextureViewerUvOverlay.ResolveAtlasCellIndices(meta, matched, 1), Is.EqualTo(new[] { 1 }));
        Assert.That(TtTextureViewerUvOverlay.ResolveAtlasCellIndices(meta, matched, 2), Is.Empty);
        Assert.That(TtTextureViewerUvOverlay.ResolveAtlasCellIndices(meta, Array.Empty<int>(), -1), Is.Empty);
        Assert.That(TtTextureViewerUvOverlay.ResolveAtlasCellIndices(meta, new[] { 1, 1, 9 }, -1), Is.EqualTo(new[] { 1 }));
        Assert.That(TtTextureViewerUvOverlay.ResolveAtlasCellIndices(null, matched, -1), Is.Empty);
    }

    [Test]
    public void CalcTriangleUVBounds_SkipsDegenerateTriangles()
    {
        var tris = new[]
        {
            // 退化三角形（三点共线）不参与 bbox
            new Vector2(0, 0), new Vector2(2, 2), new Vector2(4, 4),
            // 合法三角形
            new Vector2(0.2f, 0.3f), new Vector2(0.8f, 0.3f), new Vector2(0.2f, 0.7f),
        };

        var ok = TtTextureViewerUvOverlay.CalcTriangleUVBounds(tris, out var min, out var max);

        Assert.That(ok, Is.True);
        Assert.That(min, Is.EqualTo(new Vector2(0.2f, 0.3f)));
        Assert.That(max, Is.EqualTo(new Vector2(0.8f, 0.7f)));

        Assert.That(TtTextureViewerUvOverlay.CalcTriangleUVBounds(null, out _, out _), Is.False);
        Assert.That(TtTextureViewerUvOverlay.CalcTriangleUVBounds(Array.Empty<Vector2>(), out _, out _), Is.False);
        Assert.That(TtTextureViewerUvOverlay.CalcTriangleUVBounds(new[] { new Vector2(0, 0), new Vector2(1, 1), new Vector2(2, 2) }, out _, out _), Is.False);
    }

    [Test]
    public void CalcAtlasOverlayStride_AndDrawn_CapsTotal()
    {
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasTotalTriangles(0, 3), Is.EqualTo(0L));
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasTotalTriangles(100, 0), Is.EqualTo(0L));
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasTotalTriangles(100, 3), Is.EqualTo(300L));

        Assert.That(TtTextureViewerUvOverlay.CalcAtlasOverlayStride(100, 3, 20000), Is.EqualTo(1));
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasDrawnTriangles(100, 3, 20000), Is.EqualTo(300L));

        // 10000 * 5 = 50000 > 20000 → stride = 3，绘制 ceil(50000 / 3) = 16667
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasOverlayStride(10000, 5, 20000), Is.EqualTo(3));
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasDrawnTriangles(10000, 5, 20000), Is.EqualTo(16667L));

        Assert.That(TtTextureViewerUvOverlay.CalcAtlasOverlayStride(0, 3, 20000), Is.EqualTo(1));
        Assert.That(TtTextureViewerUvOverlay.CalcAtlasDrawnTriangles(0, 3, 20000), Is.EqualTo(0L));
    }

    [Test]
    public void GetAtlasCellColor_IsDistinctPerCellAndAppliesAlpha()
    {
        Assert.That(TtTextureViewerUvOverlay.GetAtlasCellColor(0), Is.EqualTo(0xFF00A0FFu));
        Assert.That(TtTextureViewerUvOverlay.GetAtlasCellColor(1), Is.Not.EqualTo(TtTextureViewerUvOverlay.GetAtlasCellColor(0)));
        Assert.That(TtTextureViewerUvOverlay.GetAtlasCellColor(0), Is.EqualTo(TtTextureViewerUvOverlay.GetAtlasCellColor(6)));
        Assert.That(TtTextureViewerUvOverlay.GetAtlasCellColor(-1), Is.EqualTo(TtTextureViewerUvOverlay.GetAtlasCellColor(5)));
        Assert.That(TtTextureViewerUvOverlay.GetAtlasCellColor(0, 0xC0), Is.EqualTo(0xC000A0FFu));
    }

    [Test]
    public void FormatAtlasCellLabel_UsesIndexNodeNameAndInstance()
    {
        var cell = new TtUvOverlayAtlasCell { NodeName = "Floor", InstanceIndex = 3 };
        Assert.That(TtTextureViewerUvOverlay.FormatAtlasCellLabel(2, cell), Is.EqualTo("[2] Floor#3"));

        var unnamed = new TtUvOverlayAtlasCell { NodeName = "", InstanceIndex = 0 };
        Assert.That(TtTextureViewerUvOverlay.FormatAtlasCellLabel(0, unnamed), Is.EqualTo("[0] <unnamed>#0"));

        Assert.That(TtTextureViewerUvOverlay.FormatAtlasCellLabel(0, null), Is.EqualTo(""));
    }
}
