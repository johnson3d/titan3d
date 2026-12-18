using EngineNS.EGui.Controls;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerContentBrowserRootVisibilityTests
{
    [Test]
    public void DefaultVisibleRoots_HideRuntime()
    {
        var defaults = FolderView.ParseVisibleRootTypesConfig(null);
        Assert.That(defaults, Is.EqualTo(new[]
        {
            RName.ERNameType.Game,
            RName.ERNameType.Engine,
            RName.ERNameType.Cloud,
        }));
        Assert.That(defaults, Does.Not.Contain(RName.ERNameType.Runtime));
        Assert.That(FolderView.DefaultVisibleRootTypes, Does.Not.Contain(RName.ERNameType.Runtime));
    }

    [Test]
    public void ParseVisibleRootTypesConfig_IgnoresUnknownAndNonRootTypes()
    {
        var parsed = FolderView.ParseVisibleRootTypesConfig(" runtime , Foo,Transient,Cloud,cloud, Game ");
        Assert.That(parsed, Is.EqualTo(new[]
        {
            RName.ERNameType.Game,
            RName.ERNameType.Cloud,
            RName.ERNameType.Runtime,
        }));
    }

    [Test]
    public void ParseVisibleRootTypesConfig_InvalidOrEmptyFallsBackToDefaults()
    {
        var expected = new[]
        {
            RName.ERNameType.Game,
            RName.ERNameType.Engine,
            RName.ERNameType.Cloud,
        };
        Assert.That(FolderView.ParseVisibleRootTypesConfig(""), Is.EqualTo(expected));
        Assert.That(FolderView.ParseVisibleRootTypesConfig("   "), Is.EqualTo(expected));
        Assert.That(FolderView.ParseVisibleRootTypesConfig("Foo,Transient,Count,Unkown"), Is.EqualTo(expected));
    }

    [Test]
    public void FormatVisibleRootTypesConfig_RoundTripsInCanonicalOrder()
    {
        var config = FolderView.FormatVisibleRootTypesConfig(new[]
        {
            RName.ERNameType.Runtime,
            RName.ERNameType.Game,
            RName.ERNameType.Cloud,
            RName.ERNameType.Transient,
        });
        Assert.That(config, Is.EqualTo("Game,Cloud,Runtime"));

        var parsed = FolderView.ParseVisibleRootTypesConfig(config);
        Assert.That(parsed, Is.EqualTo(new[]
        {
            RName.ERNameType.Game,
            RName.ERNameType.Cloud,
            RName.ERNameType.Runtime,
        }));
    }

    [Test]
    public void ToggleVisibleRootType_AllowsShowingRuntimeAndGuardsLastVisibleRoot()
    {
        var visible = new System.Collections.Generic.HashSet<RName.ERNameType>(FolderView.DefaultVisibleRootTypes);

        Assert.That(FolderView.ToggleVisibleRootType(visible, RName.ERNameType.Runtime, true), Is.True);
        Assert.That(visible, Does.Contain(RName.ERNameType.Runtime));
        Assert.That(FolderView.ToggleVisibleRootType(visible, RName.ERNameType.Transient, true), Is.False);

        Assert.That(FolderView.ToggleVisibleRootType(visible, RName.ERNameType.Game, false), Is.True);
        Assert.That(FolderView.ToggleVisibleRootType(visible, RName.ERNameType.Engine, false), Is.True);
        Assert.That(FolderView.ToggleVisibleRootType(visible, RName.ERNameType.Cloud, false), Is.True);
        // 只剩 Runtime 时不允许再隐藏最后一个根
        Assert.That(FolderView.ToggleVisibleRootType(visible, RName.ERNameType.Runtime, false), Is.False);
        Assert.That(visible, Is.EqualTo(new[] { RName.ERNameType.Runtime }));
    }
}
