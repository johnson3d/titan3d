using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// TitanBaker（离线光追烘焙服务）契约 v3（实例新增 CastShadow/AcceptShadow 标志；阴影射线只被 CastShadow 实例遮挡）。
    /// 该文件不依赖引擎运行时，被引擎程序集（TitanEngine）与独立 worker 工程（App/CodeTools/TitanBaker）共同链接，
    /// 两侧读写同一份二进制布局，任何布局变更必须同步提升 ContractVersion。
    ///
    /// 容器文件（*.baker）：
    ///   header(24) : magic "TBKF" | version u32 | kind u32 | exporterHash u32 | solverHash u32 | sectionCount u32
    ///   table      : sectionCount * 24 bytes { type u32, reserved u32, offset u64, size u64 }
    ///   padding    : 8 字节对齐
    ///   payload    : 各 section 的原始字节
    /// 全部小端序。section offset 为相对文件起始的绝对偏移。
    /// </summary>
    public static class BakerContract
    {
        public const uint ContractVersion = 3;
        public const uint Magic = 0x464B4254; // little-endian "TBKF"

        // 文件种类
        public const uint KindRequest = 1;
        public const uint KindScene = 2;
        public const uint KindResult = 3;

        // section 类型
        public const uint SectionRequestTasks = 1;
        public const uint SectionProbeRays = 2;
        public const uint SectionSceneMeta = 3;
        public const uint SectionGeometries = 4;
        public const uint SectionInstances = 5;
        public const uint SectionLights = 6;
        public const uint SectionResultMeta = 7;
        public const uint SectionRayResults = 8;
        public const uint SectionLightmapDesc = 9;
        public const uint SectionLightmapTexels = 10;
        public const uint SectionLightmapIrradiances = 11;

        // 版本/求解器哈希（手工递增，变更语义时同步修改）
        public const uint ExporterHash = 3;
        public const uint SolverHash = 3;
    }

    public enum EBakerTaskKind : uint
    {
        RayProbe = 0,
        DirectLight = 1,
        AO = 2,
        GI = 3,
        ReflectionProbe = 4,
        SHProbe = 5,
        SDF = 6,
        LightmapDirect = 7,
    }

    public enum EBakerLightKind : uint
    {
        Directional = 0,
        Point = 1,
        Spot = 2,
    }

    /// <summary>契约内自带的 3D 向量（不依赖引擎 Math 类型，worker 可直接链接本文件）。</summary>
    public struct BakerVec3
    {
        public float X;
        public float Y;
        public float Z;

        public BakerVec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public override string ToString() => $"({X}, {Y}, {Z})";
    }

    public struct BakerVec2
    {
        public float X;
        public float Y;

        public BakerVec2(float x, float y) { X = x; Y = y; }
        public override string ToString() => $"({X}, {Y})";
    }

    public class BakerFormatException : Exception
    {
        public BakerFormatException(string message) : base(message) { }
    }

    /// <summary>容器内一个 section 的解析结果。</summary>
    public struct BakerSection
    {
        public uint Type;
        public byte[] Data;
    }

    /// <summary>
    /// 通用容器读写：负责 magic/version/kind/哈希校验与 section 表解析。
    /// </summary>
    public sealed class BakerContainer
    {
        public uint Version;
        public uint Kind;
        public uint ExporterHash;
        public uint SolverHash;
        public readonly List<BakerSection> Sections = new List<BakerSection>();

        public BakerContainer(uint kind, uint exporterHash = BakerContract.ExporterHash, uint solverHash = BakerContract.SolverHash)
        {
            Version = BakerContract.ContractVersion;
            Kind = kind;
            ExporterHash = exporterHash;
            SolverHash = solverHash;
        }

        public void AddSection(uint type, byte[] data)
        {
            for (int i = 0; i < Sections.Count; i++)
            {
                if (Sections[i].Type == type)
                    throw new BakerFormatException($"Duplicate baker section type {type}");
            }
            Sections.Add(new BakerSection { Type = type, Data = data ?? Array.Empty<byte>() });
        }

        public byte[] GetSection(uint type)
        {
            for (int i = 0; i < Sections.Count; i++)
            {
                if (Sections[i].Type == type)
                    return Sections[i].Data;
            }
            return null;
        }

        public byte[] RequireSection(uint type)
        {
            var data = GetSection(type);
            if (data == null)
                throw new BakerFormatException($"Missing baker section type {type}");
            return data;
        }

        public byte[] Serialize()
        {
            const int headerSize = 24;
            const int entrySize = 24;
            int tableSize = Sections.Count * entrySize;
            int payloadStart = headerSize + tableSize;
            int pad = (8 - (payloadStart % 8)) % 8;
            payloadStart += pad;

            int payloadSize = 0;
            for (int i = 0; i < Sections.Count; i++)
                payloadSize += Sections[i].Data.Length;

            var bytes = new byte[payloadStart + payloadSize];
            using (var ms = new MemoryStream(bytes, true))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                bw.Write(BakerContract.Magic);
                bw.Write(Version);
                bw.Write(Kind);
                bw.Write(ExporterHash);
                bw.Write(SolverHash);
                bw.Write((uint)Sections.Count);

                uint offset = (uint)payloadStart;
                for (int i = 0; i < Sections.Count; i++)
                {
                    bw.Write(Sections[i].Type);
                    bw.Write(0u);
                    bw.Write((ulong)offset);
                    bw.Write((ulong)Sections[i].Data.Length);
                    offset += (uint)Sections[i].Data.Length;
                }
                for (int i = 0; i < pad; i++)
                    bw.Write((byte)0);

                for (int i = 0; i < Sections.Count; i++)
                    bw.Write(Sections[i].Data);
            }
            return bytes;
        }

        public void Save(string path)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, Serialize());
            File.Move(tmp, path, true);
        }

        public static BakerContainer Parse(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 24)
                throw new BakerFormatException("Baker file too small for header");
            using (var ms = new MemoryStream(bytes, false))
            using (var br = new BinaryReader(ms, Encoding.UTF8, true))
            {
                uint magic = br.ReadUInt32();
                if (magic != BakerContract.Magic)
                    throw new BakerFormatException($"Bad baker magic 0x{magic:X8}");
                uint version = br.ReadUInt32();
                if (version != BakerContract.ContractVersion)
                    throw new BakerFormatException($"Unsupported baker contract version {version} (expected {BakerContract.ContractVersion})");
                var container = new BakerContainer(br.ReadUInt32(), br.ReadUInt32(), br.ReadUInt32());
                container.Version = version;
                uint count = br.ReadUInt32();
                if (count > 4096)
                    throw new BakerFormatException($"Baker section count out of range: {count}");

                long tableEnd = 24L + (long)count * 24L;
                if (tableEnd > bytes.Length)
                    throw new BakerFormatException("Baker section table exceeds file length");

                var seen = new HashSet<uint>();
                for (uint i = 0; i < count; i++)
                {
                    uint type = br.ReadUInt32();
                    br.ReadUInt32(); // reserved
                    ulong offset = br.ReadUInt64();
                    ulong size = br.ReadUInt64();
                    if (!seen.Add(type))
                        throw new BakerFormatException($"Duplicate baker section type {type}");
                    if (offset > (ulong)bytes.Length || size > (ulong)bytes.Length - offset)
                        throw new BakerFormatException($"Baker section {type} out of bounds (offset={offset}, size={size})");
                    var data = new byte[(int)size];
                    Buffer.BlockCopy(bytes, (int)offset, data, 0, (int)size);
                    container.Sections.Add(new BakerSection { Type = type, Data = data });
                }
                return container;
            }
        }

        public static BakerContainer Load(string path, uint? expectedKind = null)
        {
            var container = Parse(File.ReadAllBytes(path));
            if (expectedKind.HasValue && container.Kind != expectedKind.Value)
                throw new BakerFormatException($"Baker file kind mismatch: got {container.Kind}, expected {expectedKind.Value}");
            return container;
        }

        /// <summary>校验版本配套的哈希；不匹配说明导出端/求解器语义已变化，缓存或结果不可复用。</summary>
        public void ValidateCompatibility(uint expectedExporterHash, uint expectedSolverHash)
        {
            if (ExporterHash != expectedExporterHash || SolverHash != expectedSolverHash)
                throw new BakerFormatException($"Baker hash mismatch: file(E{ExporterHash}/S{SolverHash}) vs expected(E{expectedExporterHash}/S{expectedSolverHash})");
        }
    }

    /// <summary>小端序二进制读取辅助，对越界统一抛 BakerFormatException。</summary>
    public sealed class BakerBinReader
    {
        private readonly byte[] mData;
        private int mPos;

        public BakerBinReader(byte[] data)
        {
            mData = data ?? Array.Empty<byte>();
            mPos = 0;
        }

        public int Remaining => mData.Length - mPos;

        private void Require(int n)
        {
            if (n < 0 || mPos + n > mData.Length)
                throw new BakerFormatException("Unexpected end of baker payload");
        }

        public uint ReadU32() { Require(4); uint v = BitConverter.ToUInt32(mData, mPos); mPos += 4; return v; }
        public int ReadI32() { Require(4); int v = BitConverter.ToInt32(mData, mPos); mPos += 4; return v; }
        public float ReadF32() { Require(4); float v = BitConverter.ToSingle(mData, mPos); mPos += 4; return v; }
        public byte ReadU8() { Require(1); return mData[mPos++]; }
        public string ReadString()
        {
            uint len = ReadU32();
            if (len > (uint)Remaining)
                throw new BakerFormatException("Baker string length exceeds payload");
            var s = Encoding.UTF8.GetString(mData, mPos, (int)len);
            mPos += (int)len;
            return s;
        }

        public BakerVec3 ReadVec3()
        {
            float x = ReadF32();
            float y = ReadF32();
            float z = ReadF32();
            return new BakerVec3(x, y, z);
        }

        public BakerVec2 ReadVec2()
        {
            float x = ReadF32();
            float y = ReadF32();
            return new BakerVec2(x, y);
        }
    }

    public sealed class BakerBinWriter
    {
        private readonly MemoryStream mStream = new MemoryStream();
        private readonly BinaryWriter mWriter;

        public BakerBinWriter()
        {
            mWriter = new BinaryWriter(mStream, Encoding.UTF8, true);
        }

        public void WriteU32(uint v) => mWriter.Write(v);
        public void WriteI32(int v) => mWriter.Write(v);
        public void WriteF32(float v) => mWriter.Write(v);
        public void WriteU8(byte v) => mWriter.Write(v);
        public void WriteString(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s ?? string.Empty);
            mWriter.Write((uint)bytes.Length);
            if (bytes.Length > 0)
                mWriter.Write(bytes);
        }

        public void WriteVec3(BakerVec3 v)
        {
            mWriter.Write(v.X);
            mWriter.Write(v.Y);
            mWriter.Write(v.Z);
        }

        public void WriteVec2(BakerVec2 v)
        {
            mWriter.Write(v.X);
            mWriter.Write(v.Y);
        }

        public byte[] ToArray()
        {
            mWriter.Flush();
            return mStream.ToArray();
        }
    }
}
