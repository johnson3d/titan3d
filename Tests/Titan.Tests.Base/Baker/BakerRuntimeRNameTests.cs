using System;
using EngineNS.IO;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerRuntimeRNameTests
{
    [Test]
    public void RuntimeType_IsDeclaredBeforeCount()
    {
        Assert.That((int)RName.ERNameType.Runtime, Is.EqualTo((int)RName.ERNameType.Cloud + 1));
        Assert.That((int)RName.ERNameType.Count, Is.EqualTo((int)RName.ERNameType.Runtime + 1));
        Assert.That((int)TtFileManager.ESystemDir.BakeRuntime, Is.EqualTo((int)TtFileManager.ESystemDir.CookedAssets + 1));
        Assert.That((int)TtFileManager.ESystemDir.Count, Is.EqualTo((int)TtFileManager.ESystemDir.BakeRuntime + 1));
    }

    [Test]
    public void GetRName_Runtime_NormalizesNameAndKeepsType()
    {
        var rn = RName.GetRName("Lightmap\\Cornell", RName.ERNameType.Runtime);
        Assert.That(rn, Is.Not.Null);
        Assert.That(rn.Name, Is.EqualTo("lightmap/cornell"));
        Assert.That(rn.RNameType, Is.EqualTo(RName.ERNameType.Runtime));
        Assert.That(rn.ToString(), Is.EqualTo("lightmap/cornell:Runtime"));
    }

    [Test]
    public void ParseFrom_Runtime_RoundTrips()
    {
        var rn = RName.ParseFrom("lightmap/cornell.srv:Runtime");
        Assert.That(rn, Is.Not.Null);
        Assert.That(rn.Name, Is.EqualTo("lightmap/cornell.srv"));
        Assert.That(rn.RNameType, Is.EqualTo(RName.ERNameType.Runtime));
    }

    [Test]
    public void ToEnumValue_Runtime_ResolvesByName()
    {
        var value = (RName.ERNameType)Support.TConvert.ToEnumValue(typeof(RName.ERNameType), "Runtime");
        Assert.That(value, Is.EqualTo(RName.ERNameType.Runtime));
    }

    [Test]
    public void GetAddress_RuntimeWithoutEngine_ReturnsNull()
    {
        Assert.That(RName.GetAddress(RName.ERNameType.Runtime, "lightmap/cornell.srv"), Is.Null);
    }
}
