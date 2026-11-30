using System;
using EngineNS.NxRHI;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    public class TtNtcAssetAMeta : IO.IAssetMeta
    {
        public override string TypeExt
        {
            get => TtNtcAsset.AssetExt;
        }
        public override string GetAssetTypeName()
        {
            return "NTC";
        }
        public override Color4b GetBorderColor()
        {
            return new Color4b(64, 128, 220, 255);
        }
        public override async Thread.Async.TtTask<IO.IAsset> GetAsset(params object[] args)
        {
            return TtNtcAsset.LoadAsset(GetAssetName());
        }
        public override async Thread.Async.TtTask<IO.IAsset> CreateAsset(params object[] args)
        {
            return TtNtcAsset.LoadAsset(GetAssetName());
        }
        public override bool CanRefAssetType(IO.IAssetMeta ameta)
        {
            // NTC 只引用训练源纹理的 RName 字符串, 不产生资产级依赖
            return false;
        }
    }

    /// <summary>
    /// NTC(神经纹理压缩)资产.
    ///
    /// 磁盘格式是引擎标准的 xnd, 三个 attribute:
    ///   Desc    : 7 个 u32, 与 ntc_format.py 的 64 字节头同序
    ///   Latent  : latW*latH*latentCh 个 fp16 位模式, 行主序, texel 内通道连续
    ///   Weights : 832 个 fp16 位模式, 按 W1/W2/W3/b1/b2/b3 顺序拼接(WEIGHT_BYTES=1664)
    ///
    /// GPU 侧仍然消费 ntc_format.py 定义的连续 blob(头 + latent + weights), 由 BuildBlob() 现场拼出来,
    /// 所以 shader 与 CPU 参考解码都不用知道磁盘上是 xnd.
    /// </summary>
    [Rtti.Meta("")]
    [IO.AssetCreateMenu(MenuName = "NTC")]
    public partial class TtNtcAsset : IO.IAsset
    {
        public const string AssetExt = ".ntc";

        // ---- 与 Module/MachineLearning/NTC/ntc_format.py 逐字节一致的常量 ----
        public const int HeaderBytes = 64;
        public const int LatentAlign = 128;
        public const int WeightAlign = 128;
        public const int KPadded = 16;
        public const int Hidden = 16;
        public const int OutCh = 3;
        public const int LayerCount = 3;

        public const int OffMagic = 0;
        public const int OffVersion = 4;
        public const int OffFlags = 8;
        public const int OffTexW = 12;
        public const int OffTexH = 16;
        public const int OffLatW = 20;
        public const int OffLatH = 24;
        public const int OffLatentCh = 28;
        public const int OffKPadded = 32;
        public const int OffHidden = 36;
        public const int OffOutCh = 40;
        public const int OffLayerCount = 44;
        public const int OffLatentOff = 48;
        public const int OffLatentBytes = 52;
        public const int OffWeightOff = 56;
        public const int OffWeightBytes = 60;

        public const int WeightW1 = 0;
        public const int WeightW2 = 512;
        public const int WeightW3 = 1024;
        public const int WeightB1 = 1536;
        public const int WeightB2 = 1568;
        public const int WeightB3 = 1600;
        public const int WeightBytes = 1664;

        // ---- xnd 布局 ----
        private const string XndRootName = "TtNtcAsset";
        private const uint XndVersion = 1;
        private const string AttrDesc = "Desc";
        private const string AttrLatent = "Latent";
        private const string AttrWeights = "Weights";

        #region IAsset
        public string TypeExt { get => AssetExt; }

        [Rtti.Meta("")]
        public RName AssetName { get; set; }

        public IO.IAssetMeta CreateAMeta()
        {
            return new TtNtcAssetAMeta();
        }
        public IO.IAssetMeta GetAMeta()
        {
            return TtEngine.Instance.AssetMetaManager.GetAssetMeta(AssetName);
        }
        public void UpdateAMetaReferences(IO.IAssetMeta ameta)
        {
            ameta.RefAssetRNames.Clear();
        }
        #endregion

        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint FileVersion { get; set; } = 1;
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint Flags { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint TexW { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint TexH { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LatW { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LatH { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LatentCh { get; set; }

        /// <summary>latW*latH*latentCh 个 fp16 位模式.</summary>
        public ushort[] Latent;
        /// <summary>WeightBytes/2 个 fp16 位模式, 段内偏移见 WeightW1..WeightB3.</summary>
        public ushort[] Weights;

        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public float Bpp
        {
            get
            {
                if (LatW == 0 || LatH == 0)
                    return 0;
                var scale = TexW / (double)LatW;
                return (float)(LatentCh * 16.0 / (scale * scale));
            }
        }

        private static int AlignUp(int value, int alignment)
        {
            return (value + alignment - 1) / alignment * alignment;
        }

        /// <summary>
        /// 拼出 GPU/CPU 解码双方共用的连续 blob (头 64B + 128 对齐的 latent + 128 对齐的 weights).
        /// 与 ntc_format.build_ntc 的输出逐字节相同, shader 直接按字节偏移读.
        /// </summary>
        public byte[] BuildBlob()
        {
            if (Latent == null || Weights == null)
                return null;

            int latentOff = AlignUp(HeaderBytes, LatentAlign);
            int latentBytes = Latent.Length * sizeof(ushort);
            int weightOff = AlignUp(latentOff + latentBytes, WeightAlign);

            var blob = new byte[weightOff + WeightBytes];
            blob[OffMagic + 0] = (byte)'N';
            blob[OffMagic + 1] = (byte)'T';
            blob[OffMagic + 2] = (byte)'C';
            blob[OffMagic + 3] = (byte)'1';

            void U32(int ofs, uint v)
            {
                blob[ofs + 0] = (byte)(v & 0xFF);
                blob[ofs + 1] = (byte)((v >> 8) & 0xFF);
                blob[ofs + 2] = (byte)((v >> 16) & 0xFF);
                blob[ofs + 3] = (byte)((v >> 24) & 0xFF);
            }
            U32(OffVersion, FileVersion);
            U32(OffFlags, Flags);
            U32(OffTexW, TexW);
            U32(OffTexH, TexH);
            U32(OffLatW, LatW);
            U32(OffLatH, LatH);
            U32(OffLatentCh, LatentCh);
            U32(OffKPadded, KPadded);
            U32(OffHidden, Hidden);
            U32(OffOutCh, OutCh);
            U32(OffLayerCount, LayerCount);
            U32(OffLatentOff, (uint)latentOff);
            U32(OffLatentBytes, (uint)latentBytes);
            U32(OffWeightOff, (uint)weightOff);
            U32(OffWeightBytes, WeightBytes);

            Buffer.BlockCopy(Latent, 0, blob, latentOff, latentBytes);
            Buffer.BlockCopy(Weights, 0, blob, weightOff, WeightBytes);
            return blob;
        }

        /// <summary>从 ntc_format.build_ntc 产出的 blob 导入(训练脚本的产物就是它).</summary>
        public static TtNtcAsset FromBlob(byte[] data)
        {
            if (data == null || data.Length < HeaderBytes)
                throw new InvalidOperationException("NTC blob 太短");
            if (data[OffMagic + 0] != 'N' || data[OffMagic + 1] != 'T' ||
                data[OffMagic + 2] != 'C' || data[OffMagic + 3] != '1')
                throw new InvalidOperationException("不是 NTC1 文件");

            uint U32(int ofs) => (uint)(data[ofs] | (data[ofs + 1] << 8) | (data[ofs + 2] << 16) | (data[ofs + 3] << 24));

            var result = new TtNtcAsset();
            result.FileVersion = U32(OffVersion);
            result.Flags = U32(OffFlags);
            result.TexW = U32(OffTexW);
            result.TexH = U32(OffTexH);
            result.LatW = U32(OffLatW);
            result.LatH = U32(OffLatH);
            result.LatentCh = U32(OffLatentCh);

            int latentOff = (int)U32(OffLatentOff);
            int latentBytes = (int)U32(OffLatentBytes);
            int weightOff = (int)U32(OffWeightOff);

            if (latentOff + latentBytes > data.Length || weightOff + WeightBytes > data.Length)
                throw new InvalidOperationException("NTC 文件长度与头部声明不符");
            if (result.LatentCh == 0 || result.LatW == 0 || result.LatH == 0)
                throw new InvalidOperationException("NTC 头部尺寸非法");
            if (latentBytes != (int)(result.LatW * result.LatH * result.LatentCh) * sizeof(ushort))
                throw new InvalidOperationException("NTC latent 段长度与尺寸不符");

            result.Latent = new ushort[latentBytes / sizeof(ushort)];
            Buffer.BlockCopy(data, latentOff, result.Latent, 0, latentBytes);
            result.Weights = new ushort[WeightBytes / sizeof(ushort)];
            Buffer.BlockCopy(data, weightOff, result.Weights, 0, WeightBytes);
            return result;
        }

        public void SaveAssetTo(RName name)
        {
            var ameta = this.GetAMeta();
            if (ameta != null)
            {
                UpdateAMetaReferences(ameta);
                ameta.SaveAMeta(this);
            }

            using (var xnd = new IO.TtXndHolder(XndRootName, XndVersion, 0))
            {
                var root = xnd.RootNode;
                unsafe
                {
                    using (var attr = xnd.NewAttribute(AttrDesc, XndVersion, 0))
                    {
                        root.AddAttribute(attr);
                        using (var ar = attr.GetWriter((ulong)(7 * sizeof(uint))))
                        {
                            ar.Write(FileVersion);
                            ar.Write(Flags);
                            ar.Write(TexW);
                            ar.Write(TexH);
                            ar.Write(LatW);
                            ar.Write(LatH);
                            ar.Write(LatentCh);
                        }
                    }
                    WriteHalves(xnd, root, AttrLatent, Latent);
                    WriteHalves(xnd, root, AttrWeights, Weights);
                }
                xnd.SaveXnd(name.Address);
            }
            // xnd 本体的字节数就是 AddAssetFile 的 hash 源, 不登记的话内容管理/变更检测看不到这个文件
            var ameta2 = name.AMeta;
            if (ameta2 != null)
                ameta2.AddAssetFile(name.Address);
            TtEngine.Instance.SourceControlModule.AddFile(name.Address);
        }

        private static unsafe void WriteHalves(IO.TtXndHolder xnd, IO.TtXndNode root, string attrName, ushort[] data)
        {
            if (data == null || data.Length == 0)
                return;
            using (var attr = xnd.NewAttribute(attrName, XndVersion, 0))
            {
                root.AddAttribute(attr);
                int bytes = data.Length * sizeof(ushort);
                using (var ar = attr.GetWriter((ulong)(sizeof(int) + bytes)))
                {
                    int count = data.Length;
                    ar.WritePtr(&count, sizeof(int));
                    fixed (ushort* p = &data[0])
                    {
                        ar.WritePtr(p, bytes);
                    }
                }
            }
        }
        private static unsafe ushort[] ReadHalves(IO.TtXndNode root, string attrName)
        {
            var attr = root.TryGetAttribute(attrName);
            if (!attr.IsValidPointer)
                return null;
            using (var ar = attr.GetReader(null))
            {
                int count = 0;
                ar.ReadPtr(&count, sizeof(int));
                if (count <= 0)
                    return null;
                var result = new ushort[count];
                fixed (ushort* p = &result[0])
                {
                    ar.ReadPtr(p, count * sizeof(ushort));
                }
                return result;
            }
        }

        public static TtNtcAsset LoadAsset(RName name)
        {
            if (name == null)
                return null;
            var xnd = IO.TtXndHolder.LoadXnd(name.Address);
            if (xnd == null)
                return null;

            var result = new TtNtcAsset();
            result.AssetName = name;
            using (xnd)
            {
                var root = xnd.RootNode;
                var desc = root.TryGetAttribute(AttrDesc);
                if (!desc.IsValidPointer)
                    return null;
                unsafe
                {
                    using (var ar = desc.GetReader(result))
                    {
                        uint v = 0;
                        ar.ReadPtr(&v, sizeof(uint)); result.FileVersion = v;
                        ar.ReadPtr(&v, sizeof(uint)); result.Flags = v;
                        ar.ReadPtr(&v, sizeof(uint)); result.TexW = v;
                        ar.ReadPtr(&v, sizeof(uint)); result.TexH = v;
                        ar.ReadPtr(&v, sizeof(uint)); result.LatW = v;
                        ar.ReadPtr(&v, sizeof(uint)); result.LatH = v;
                        ar.ReadPtr(&v, sizeof(uint)); result.LatentCh = v;
                    }
                }
                result.Latent = ReadHalves(root, AttrLatent);
                result.Weights = ReadHalves(root, AttrWeights);
            }

            if (result.Latent == null || result.Weights == null)
                return null;
            var expect = (long)result.LatW * result.LatH * result.LatentCh;
            if (result.Latent.LongLength != expect || result.Weights.LongLength * sizeof(ushort) != WeightBytes)
                return null;
            return result;
        }
    }
}