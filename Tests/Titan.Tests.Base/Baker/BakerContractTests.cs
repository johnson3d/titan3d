using System;
using System.IO;
using EngineNS.Bricks.Bake;
using NUnit.Framework;

namespace EngineNS.Tests.Baker;

[TestFixture]
public class BakerContractTests
{
    static byte[] MakeSection(uint type, params byte[] extra)
    {
        var writer = new BakerBinWriter();
        writer.WriteU32(type);
        for (int i = 0; i < extra.Length; i++)
            writer.WriteU8(extra[i]);
        return writer.ToArray();
    }

    [Test]
    public void Container_RoundTrip_PreservesHeaderAndSections()
    {
        var src = new BakerContainer(BakerContract.KindScene, 7, 9);
        var tasks = MakeSection(0x1111, 1, 2, 3);
        var meta = MakeSection(0x2222, 4, 5);
        src.AddSection(BakerContract.SectionRequestTasks, tasks);
        src.AddSection(BakerContract.SectionSceneMeta, meta);

        var bytes = src.Serialize();

        var round = BakerContainer.Parse(bytes);
        Assert.Multiple(() =>
        {
            Assert.That(round.Version, Is.EqualTo(BakerContract.ContractVersion));
            Assert.That(round.Kind, Is.EqualTo(BakerContract.KindScene));
            Assert.That(round.ExporterHash, Is.EqualTo(7u));
            Assert.That(round.SolverHash, Is.EqualTo(9u));
            Assert.That(round.Sections.Count, Is.EqualTo(2));
            Assert.That(round.RequireSection(BakerContract.SectionRequestTasks), Is.EqualTo(tasks));
            Assert.That(round.RequireSection(BakerContract.SectionSceneMeta), Is.EqualTo(meta));
            Assert.That(round.GetSection(0xDEAD), Is.Null);
        });
        round.ValidateCompatibility(7, 9);
    }

    [Test]
    public void Container_Empty_SectionTable_RoundTrips()
    {
        var src = new BakerContainer(BakerContract.KindRequest);
        var bytes = src.Serialize();
        Assert.That(bytes.Length, Is.GreaterThanOrEqualTo(24));

        var round = BakerContainer.Parse(bytes);
        Assert.Multiple(() =>
        {
            Assert.That(round.Kind, Is.EqualTo(BakerContract.KindRequest));
            Assert.That(round.Sections.Count, Is.EqualTo(0));
            Assert.That(round.GetSection(BakerContract.SectionProbeRays), Is.Null);
        });
    }

    [Test]
    public void Container_AddDuplicateSection_Throws()
    {
        var c = new BakerContainer(BakerContract.KindResult);
        c.AddSection(BakerContract.SectionRayResults, new byte[] { 1 });
        Assert.Throws<BakerFormatException>(() => c.AddSection(BakerContract.SectionRayResults, new byte[] { 2 }));
    }

    [Test]
    public void Container_RequireMissingSection_Throws()
    {
        var c = new BakerContainer(BakerContract.KindResult);
        Assert.Throws<BakerFormatException>(() => c.RequireSection(BakerContract.SectionLights));
    }

    [Test]
    public void Container_BadMagic_Throws()
    {
        var bytes = new BakerContainer(BakerContract.KindRequest).Serialize();
        bytes[0] ^= 0xFF;
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(bytes));
    }

    [Test]
    public void Container_UnsupportedVersion_Throws()
    {
        var bytes = new BakerContainer(BakerContract.KindRequest).Serialize();
        // version 位于 offset 4
        BitConverter.GetBytes(BakerContract.ContractVersion + 1).CopyTo(bytes, 4);
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(bytes));
    }

    [Test]
    public void Container_HashMismatch_Throws()
    {
        var c = new BakerContainer(BakerContract.KindScene, BakerContract.ExporterHash, BakerContract.SolverHash);
        c.AddSection(BakerContract.SectionSceneMeta, new byte[] { 42 });
        var round = BakerContainer.Parse(c.Serialize());

        round.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash);
        Assert.Throws<BakerFormatException>(() => round.ValidateCompatibility(BakerContract.ExporterHash + 1, BakerContract.SolverHash));
        Assert.Throws<BakerFormatException>(() => round.ValidateCompatibility(BakerContract.ExporterHash, BakerContract.SolverHash + 1));
    }

    [Test]
    public void Container_Truncated_Throws()
    {
        var c = new BakerContainer(BakerContract.KindScene);
        c.AddSection(BakerContract.SectionSceneMeta, MakeSection(1, 1, 2, 3, 4, 5, 6, 7));
        var bytes = c.Serialize();

        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(Array.Empty<byte>()));
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(null));
        var shortBytes = new byte[20];
        Array.Copy(bytes, shortBytes, shortBytes.Length);
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(shortBytes));
    }

    [Test]
    public void Container_SectionOffsetOutOfBounds_Throws()
    {
        var c = new BakerContainer(BakerContract.KindScene);
        c.AddSection(BakerContract.SectionSceneMeta, new byte[] { 1, 2, 3, 4 });
        var bytes = c.Serialize();
        // 手工把 section offset 改大到文件外
        ulong badOffset = (ulong)bytes.Length + 64;
        BitConverter.GetBytes(badOffset).CopyTo(bytes, 24 + 8);
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(bytes));
    }

    [Test]
    public void Container_DuplicateSectionTypeInFile_Throws()
    {
        // 直接构造一个含两条重复 section 表的非法文件
        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
        {
            bw.Write(BakerContract.Magic);
            bw.Write(BakerContract.ContractVersion);
            bw.Write(BakerContract.KindScene);
            bw.Write(1u);
            bw.Write(1u);
            bw.Write(2u); // count
            int payload = 24 + 2 * 24;
            bw.Write(BakerContract.SectionSceneMeta);
            bw.Write(0u);
            bw.Write((ulong)payload);
            bw.Write(0UL);
            bw.Write(BakerContract.SectionSceneMeta);
            bw.Write(0u);
            bw.Write((ulong)payload);
            bw.Write(0UL);
        }
        Assert.Throws<BakerFormatException>(() => BakerContainer.Parse(ms.ToArray()));
    }

    [Test]
    public void Container_SaveAndLoad_AtomicAndKindChecked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_baker_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "job.baker");
            var c = new BakerContainer(BakerContract.KindRequest);
            c.AddSection(BakerContract.SectionRequestTasks, new byte[] { 9, 8, 7 });
            c.Save(path);

            Assert.That(File.Exists(path), Is.True);
            Assert.That(File.Exists(path + ".tmp"), Is.False);

            var loaded = BakerContainer.Load(path, BakerContract.KindRequest);
            Assert.That(loaded.RequireSection(BakerContract.SectionRequestTasks), Is.EqualTo(new byte[] { 9, 8, 7 }));
            Assert.Throws<BakerFormatException>(() => BakerContainer.Load(path, BakerContract.KindResult));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void BinWriterReader_RoundTrip_AllTypes()
    {
        var w = new BakerBinWriter();
        w.WriteU32(0xDEADBEEF);
        w.WriteI32(-12345);
        w.WriteF32(3.25f);
        w.WriteU8(0xA5);
        w.WriteString("TitanBaker-中文");
        w.WriteVec3(new BakerVec3(1.5f, -2.5f, 3.5f));
        w.WriteVec2(new BakerVec2(-0.25f, 0.75f));
        var bytes = w.ToArray();

        var r = new BakerBinReader(bytes);
        Assert.Multiple(() =>
        {
            Assert.That(r.ReadU32(), Is.EqualTo(0xDEADBEEFu));
            Assert.That(r.ReadI32(), Is.EqualTo(-12345));
            Assert.That(r.ReadF32(), Is.EqualTo(3.25f));
            Assert.That(r.ReadU8(), Is.EqualTo((byte)0xA5));
            Assert.That(r.ReadString(), Is.EqualTo("TitanBaker-中文"));
            var v3 = r.ReadVec3();
            Assert.That(v3.X, Is.EqualTo(1.5f));
            Assert.That(v3.Y, Is.EqualTo(-2.5f));
            Assert.That(v3.Z, Is.EqualTo(3.5f));
            var v2 = r.ReadVec2();
            Assert.That(v2.X, Is.EqualTo(-0.25f));
            Assert.That(v2.Y, Is.EqualTo(0.75f));
            Assert.That(r.Remaining, Is.EqualTo(0));
        });
    }

    [Test]
    public void BinReader_TruncatedReads_Throw()
    {
        var r = new BakerBinReader(new byte[] { 1, 2 });
        Assert.Throws<BakerFormatException>(() => r.ReadU32());
        Assert.Throws<BakerFormatException>(() => r.ReadVec3());

        var w = new BakerBinWriter();
        w.WriteU32(100); // 声称 100 字节的字符串但内容不足
        var bad = w.ToArray();
        var r2 = new BakerBinReader(bad);
        Assert.Throws<BakerFormatException>(() => r2.ReadString());
    }
}
