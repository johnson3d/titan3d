using System;
using System.IO;
using EngineNS.Bricks.Bake;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

/// <summary>契约 v3：LightmapDirect 任务（texel 采样输入 + float 辐照度输出）与实例阴影标志的往返与校验。</summary>
[TestFixture]
public class BakerLightmapContractTests
{
    static BakerBakeRequest MakeLightmapRequest()
    {
        var request = new BakerBakeRequest
        {
            JobName = "lm_job",
            TaskKind = EBakerTaskKind.LightmapDirect,
            Seed = 7,
            Lightmap = new BakerLightmapDesc
            {
                Width = 4,
                Height = 2,
                RayBias = 0.01f,
            },
        };
        request.LightmapTexels.Add(new BakerLightmapTexel
        {
            X = 0,
            Y = 1,
            Position = new BakerVec3(1.5f, 0, -2.25f),
            Normal = new BakerVec3(0, 1, 0),
        });
        request.LightmapTexels.Add(new BakerLightmapTexel
        {
            X = 3,
            Y = 0,
            Position = new BakerVec3(-4, 0.5f, 8),
            Normal = new BakerVec3(0.6f, 0.8f, 0),
        });
        return request;
    }

    [Test]
    public void Request_LightmapDirect_RoundTrip_PreservesDescAndTexels()
    {
        var src = MakeLightmapRequest();
        var container = BakerSceneCodec.ToContainer(src);

        Assert.Multiple(() =>
        {
            Assert.That(container.Version, Is.EqualTo(BakerContract.ContractVersion));
            Assert.That(container.ExporterHash, Is.EqualTo(BakerContract.ExporterHash));
            Assert.That(container.SolverHash, Is.EqualTo(BakerContract.SolverHash));
            Assert.That(container.GetSection(BakerContract.SectionLightmapDesc), Is.Not.Null);
            Assert.That(container.GetSection(BakerContract.SectionLightmapTexels), Is.Not.Null);
        });

        var loaded = BakerSceneCodec.RequestFromContainer(BakerContainer.Parse(container.Serialize()));
        Assert.Multiple(() =>
        {
            Assert.That(loaded.JobName, Is.EqualTo("lm_job"));
            Assert.That(loaded.TaskKind, Is.EqualTo(EBakerTaskKind.LightmapDirect));
            Assert.That(loaded.Seed, Is.EqualTo(7u));
            Assert.That(loaded.Lightmap.Width, Is.EqualTo(4u));
            Assert.That(loaded.Lightmap.Height, Is.EqualTo(2u));
            Assert.That(loaded.Lightmap.RayBias, Is.EqualTo(0.01f));
            Assert.That(loaded.LightmapTexels.Count, Is.EqualTo(2));
            Assert.That(loaded.LightmapTexels[0].X, Is.EqualTo(0u));
            Assert.That(loaded.LightmapTexels[0].Y, Is.EqualTo(1u));
            Assert.That(loaded.LightmapTexels[0].Position.X, Is.EqualTo(1.5f));
            Assert.That(loaded.LightmapTexels[0].Position.Z, Is.EqualTo(-2.25f));
            Assert.That(loaded.LightmapTexels[0].Normal.Y, Is.EqualTo(1f));
            Assert.That(loaded.LightmapTexels[1].X, Is.EqualTo(3u));
            Assert.That(loaded.LightmapTexels[1].Position.X, Is.EqualTo(-4f));
            Assert.That(loaded.LightmapTexels[1].Normal.X, Is.EqualTo(0.6f));
            Assert.That(loaded.LightmapTexels[1].Normal.Y, Is.EqualTo(0.8f));
        });
    }

    [Test]
    public void Request_LightmapDirect_ValidationRejectsBadInput()
    {
        // 图集尺寸为 0
        var zeroSize = MakeLightmapRequest();
        zeroSize.Lightmap = new BakerLightmapDesc { Width = 0, Height = 2 };
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(zeroSize));

        // 尺寸超过上限
        var tooBig = MakeLightmapRequest();
        tooBig.Lightmap = new BakerLightmapDesc { Width = BakerLightmapDesc.MaxDimension + 1, Height = 2 };
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(tooBig));

        // texel 越出图集
        var outOfAtlas = MakeLightmapRequest();
        outOfAtlas.LightmapTexels.Add(new BakerLightmapTexel
        {
            X = 4,
            Y = 0,
            Position = new BakerVec3(0, 0, 0),
            Normal = new BakerVec3(0, 1, 0),
        });
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(outOfAtlas));

        // 非有限采样点
        var nanPos = MakeLightmapRequest();
        nanPos.LightmapTexels.Add(new BakerLightmapTexel
        {
            X = 1,
            Y = 0,
            Position = new BakerVec3(float.NaN, 0, 0),
            Normal = new BakerVec3(0, 1, 0),
        });
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(nanPos));

        // 缺失 desc
        var nullDesc = MakeLightmapRequest();
        nullDesc.Lightmap = null;
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(nullDesc));
    }

    [Test]
    public void Request_LightmapDirect_MissingSection_RejectedOnDecode()
    {
        var container = BakerSceneCodec.ToContainer(MakeLightmapRequest());
        container.Sections.RemoveAll(s => s.Type == BakerContract.SectionLightmapDesc);
        var parsed = BakerContainer.Parse(container.Serialize());
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.RequestFromContainer(parsed));

        var container2 = BakerSceneCodec.ToContainer(MakeLightmapRequest());
        container2.Sections.RemoveAll(s => s.Type == BakerContract.SectionLightmapTexels);
        var parsed2 = BakerContainer.Parse(container2.Serialize());
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.RequestFromContainer(parsed2));
    }

    [Test]
    public void Result_LightmapDirect_RoundTrip_PreservesIrradiances()
    {
        var request = MakeLightmapRequest();
        var result = BakerBakeResult.CreateFor(request);
        result.LightmapResults.Add(new BakerLightmapIrradiance
        {
            X = 0,
            Y = 1,
            Irradiance = new BakerVec3(0.25f, 0.5f, 0.75f),
        });
        result.LightmapResults.Add(new BakerLightmapIrradiance
        {
            X = 3,
            Y = 0,
            Irradiance = new BakerVec3(0, 0, 0),
        });

        var container = BakerSceneCodec.ToContainer(result);
        Assert.That(container.GetSection(BakerContract.SectionLightmapIrradiances), Is.Not.Null);

        var loaded = BakerSceneCodec.ResultFromContainer(BakerContainer.Parse(container.Serialize()));
        Assert.Multiple(() =>
        {
            Assert.That(loaded.JobName, Is.EqualTo("lm_job"));
            Assert.That(loaded.TaskKind, Is.EqualTo(EBakerTaskKind.LightmapDirect));
            Assert.That(loaded.Seed, Is.EqualTo(7u));
            Assert.That(loaded.RayResults.Count, Is.EqualTo(0));
            Assert.That(loaded.LightmapResults.Count, Is.EqualTo(2));
            Assert.That(loaded.LightmapResults[0].X, Is.EqualTo(0u));
            Assert.That(loaded.LightmapResults[0].Y, Is.EqualTo(1u));
            Assert.That(loaded.LightmapResults[0].Irradiance.X, Is.EqualTo(0.25f));
            Assert.That(loaded.LightmapResults[0].Irradiance.Y, Is.EqualTo(0.5f));
            Assert.That(loaded.LightmapResults[0].Irradiance.Z, Is.EqualTo(0.75f));
            Assert.That(loaded.LightmapResults[1].X, Is.EqualTo(3u));
            Assert.That(loaded.LightmapResults[1].Irradiance.Y, Is.EqualTo(0f));
        });
    }

    [Test]
    public void Result_LightmapDirect_RejectsNonFiniteAndMissingSection()
    {
        var request = MakeLightmapRequest();
        var bad = BakerBakeResult.CreateFor(request);
        bad.LightmapResults.Add(new BakerLightmapIrradiance
        {
            X = 0,
            Y = 0,
            Irradiance = new BakerVec3(float.PositiveInfinity, 0, 0),
        });
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ToContainer(bad));

        var good = BakerBakeResult.CreateFor(request);
        good.LightmapResults.Add(new BakerLightmapIrradiance { X = 1, Y = 0, Irradiance = new BakerVec3(1, 1, 1) });
        var container = BakerSceneCodec.ToContainer(good);
        container.Sections.RemoveAll(s => s.Type == BakerContract.SectionLightmapIrradiances);
        var parsed = BakerContainer.Parse(container.Serialize());
        Assert.Throws<BakerFormatException>(() => BakerSceneCodec.ResultFromContainer(parsed));
    }

    [Test]
    public void RayProbe_RequestAndResult_DoNotEmitLightmapSections()
    {
        var request = new BakerBakeRequest { JobName = "probe_only", TaskKind = EBakerTaskKind.RayProbe };
        request.ProbeRays.Add(new BakerProbeRay(new BakerVec3(0, 0, 1), new BakerVec3(0, 0, -1)));
        var requestContainer = BakerSceneCodec.ToContainer(request);
        Assert.Multiple(() =>
        {
            Assert.That(requestContainer.GetSection(BakerContract.SectionLightmapDesc), Is.Null);
            Assert.That(requestContainer.GetSection(BakerContract.SectionLightmapTexels), Is.Null);
        });

        var result = BakerBakeResult.CreateFor(request);
        result.RayResults.Add(new BakerRayResult { Hit = false, T = 10 });
        var resultContainer = BakerSceneCodec.ToContainer(result);
        Assert.That(resultContainer.GetSection(BakerContract.SectionLightmapIrradiances), Is.Null);

        // 默认 desc（未设置尺寸）不应影响 RayProbe 往返
        var loaded = BakerSceneCodec.RequestFromContainer(BakerContainer.Parse(requestContainer.Serialize()));
        Assert.That(loaded.TaskKind, Is.EqualTo(EBakerTaskKind.RayProbe));
    }

    [Test]
    public void Container_OldVersionRejected()
    {
        // 契约 v3 必须拒绝 v1/v2 文件（版本校验先于哈希校验）
        var container = new BakerContainer(BakerContract.KindRequest);
        container.AddSection(BakerContract.SectionRequestTasks, new byte[12]);
        var bytes = container.Serialize();
        BitConverter.GetBytes(1u).CopyTo(bytes, 4);
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(bytes));
        BitConverter.GetBytes(2u).CopyTo(bytes, 4);
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(bytes));
    }

    [Test]
    public void LightmapRequest_SaveAndLoad_RoundTripsThroughFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_lm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "request.baker");
            BakerSceneCodec.ToContainer(MakeLightmapRequest()).Save(path);
            var container = BakerContainer.Load(path, BakerContract.KindRequest);
            container.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
            var loaded = BakerSceneCodec.RequestFromContainer(container);
            Assert.That(loaded.LightmapTexels.Count, Is.EqualTo(2));
            Assert.That(loaded.Lightmap.Width, Is.EqualTo(4u));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
