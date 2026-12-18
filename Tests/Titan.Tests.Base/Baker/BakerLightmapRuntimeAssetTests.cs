using EngineNS.Bricks.Bake;
using EngineNS.IO;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerLightmapRuntimeAssetTests
{
    [Test]
    public void GetRuntimeAssetSlug_TakesLeafWithoutExtension()
    {
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("tutorials/gi/cornell/cornell.scene"), Is.EqualTo("cornell"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug(@"tutorials\gi\Cornell\MyScene.Scene"), Is.EqualTo("myscene"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("cornell.scene"), Is.EqualTo("cornell"));
    }

    [Test]
    public void GetRuntimeAssetSlug_SanitizesIllegalCharacters()
    {
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("a b/c-d/e_f.G"), Is.EqualTo("e_f"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("scene@v1"), Is.EqualTo("scene_v1"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("中文.scene"), Is.EqualTo("__"));
    }

    [Test]
    public void GetRuntimeAssetSlug_EmptyFallsBackToScene()
    {
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug(null), Is.EqualTo("scene"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug(""), Is.EqualTo("scene"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("   "), Is.EqualTo("scene"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("tutorials/gi/"), Is.EqualTo("scene"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetSlug("..."), Is.EqualTo("__"));
    }

    [Test]
    public void GetRuntimeAssetSlug_TruncatesToMaxLength()
    {
        var longName = new string('a', 200) + ".scene";
        var slug = BakerLightmapRuntimeAsset.GetRuntimeAssetSlug(longName);
        Assert.That(slug, Is.EqualTo(new string('a', BakerLightmapRuntimeAsset.MaxSlugLength)));
    }

    [Test]
    public void GetRuntimeAssetName_ProducesLightmapSrvPath()
    {
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetName("tutorials/gi/cornell/cornell.scene"), Is.EqualTo("lightmap/cornell.srv"));
        Assert.That(BakerLightmapRuntimeAsset.GetRuntimeAssetName(null), Is.EqualTo("lightmap/scene.srv"));
    }

    [Test]
    public void GetAtlasJsonPath_AppendsSuffix()
    {
        Assert.That(BakerLightmapRuntimeAsset.GetAtlasJsonPath(@"d:\titanengine\cache\bake\runtime\lightmap\cornell.srv"),
            Is.EqualTo(@"d:\titanengine\cache\bake\runtime\lightmap\cornell.srv.atlas.json"));
        Assert.That(BakerLightmapRuntimeAsset.GetAtlasJsonPath(null), Is.Null);
        Assert.That(BakerLightmapRuntimeAsset.GetAtlasJsonPath(""), Is.Null);
    }

    [Test]
    public void RuntimeAssetName_CompatibleWithRuntimeRName()
    {
        var assetName = BakerLightmapRuntimeAsset.GetRuntimeAssetName("tutorials/gi/cornell/cornell.scene");
        var rn = RName.GetRName(assetName, RName.ERNameType.Runtime);
        Assert.That(rn, Is.Not.Null);
        Assert.That(rn.Name, Is.EqualTo(assetName));
        Assert.That(rn.RNameType, Is.EqualTo(RName.ERNameType.Runtime));
        Assert.That(rn.ToString(), Is.EqualTo("lightmap/cornell.srv:Runtime"));
        var parsed = RName.ParseFrom(rn.ToString());
        Assert.That(parsed, Is.Not.Null);
        Assert.That(parsed.Name, Is.EqualTo(assetName));
        Assert.That(parsed.RNameType, Is.EqualTo(RName.ERNameType.Runtime));
    }
}
