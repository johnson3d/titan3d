using System;
using System.Collections.Generic;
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
    /// NTC(神经纹理压缩)资产, 格式 v2.
    ///
    /// 磁盘格式是引擎标准的 xnd, 三个 attribute:
    ///   Desc    : 128 字节头 + levelCount*16 字节级表, 与 ntc_format.py 的布局逐字节相同
    ///   Latent  : 各级 BC4 字节流按级顺序拼接(级内通道优先), 长度 = 头里的 LatentBytes
    ///   Weights : fp16 权重流, 长度 = 头里的 WeightBytes
    ///
    /// GPU 侧仍然消费 ntc_format.py 定义的连续 blob, 由 BuildBlob() 按头里的偏移现场拼出来。
    /// 磁盘上的分段只是为了让资产可在编辑器里检视, 不代表 GPU 的读取方式。
    ///
    /// 与 v1 的差别: latent 从裸 fp16 改为 BC4 块压缩(码率 1/4), 单级改多级金字塔,
    /// 输出通道从固定 3 改为可变。v1 文件遇到 NTC1 magic 会直接报错要求重新导出。
    /// </summary>
    [Rtti.Meta("")]
    [IO.AssetCreateMenu(MenuName = "NTC")]
    public partial class TtNtcAsset : IO.IAsset
    {
        public const string AssetExt = ".ntc";

        // ---- 与 Module/MachineLearning/NTC/ntc_format.py 逐字节一致的常量 ----
        public const int HeaderBytes = 128;
        public const int LevelEntryBytes = 16;
        public const int LatentAlign = 128;
        public const int WeightAlign = 128;
        public const int MaxLevels = 8;             // levelTable 的数组上界, 只用于 UI 显示

        public const int OffMagic = 0;
        public const int OffVersion = 4;
        public const int OffFlags = 8;
        public const int OffTexW = 12;
        public const int OffTexH = 16;
        public const int OffOutCh = 20;
        public const int OffInCh = 24;
        public const int OffKPadded = 28;
        public const int OffHidden = 32;
        public const int OffLayerCount = 36;
        public const int OffLevelCount = 40;
        public const int OffLevelTableOff = 44;
        public const int OffLatentOff = 48;
        public const int OffLatentBytes = 52;
        public const int OffWeightOff = 56;
        public const int OffWeightBytes = 60;

        public const uint MagicV2 = 0x3243544E;     // 'NTC2' 小端

        // ---- xnd 布局 ----
        private const string XndRootName = "TtNtcAsset";
        private const uint XndVersion = 2;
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

        #region 头字段
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint FileVersion { get; set; } = 2;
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
        /// <summary>解码输出的通道数(一套材质的 RGB+N+mask...), 由训练时输入的图决定。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint OutCh { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint InCh { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint KPadded { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint Hidden { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LayerCount { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LevelCount { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LevelTableOff { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LatentOffset { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint LatentBytes { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint WeightOffset { get; set; }
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public uint WeightBytes { get; set; }
        #endregion

        /// <summary>128 字节头 + levelCount*16 字节级表, 原样保存以便 BuildBlob 直接拷贝。</summary>
        public byte[] Desc;
        /// <summary>各级 BC4 字节流按级顺序拼接。</summary>
        public byte[] Latent;
        /// <summary>fp16 权重流。</summary>
        public byte[] Weights;

        /// <summary>每级 latent 的降采样倍率, 仅用于显示。</summary>
        [System.ComponentModel.Browsable(false)]
        public List<uint> LevelScales { get; } = new List<uint>();

        /// <summary>每通道每像素的比特数(含 decoder 权重, 摊到全部输出通道)。</summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public float Bpp
        {
            get
            {
                if (TexW == 0 || TexH == 0 || OutCh == 0 || Latent == null)
                    return 0;
                long bits = (long)Latent.Length * 8 + (Weights != null ? (long)Weights.Length * 8 : 0);
                return (float)(bits / (double)(TexW * TexH * OutCh));
            }
        }

        [Rtti.Meta("")]
        [System.ComponentModel.Category("NTC")]
        [System.ComponentModel.ReadOnly(true)]
        public string LatentSummary
        {
            get
            {
                if (LevelScales.Count == 0)
                    return "-";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < LevelScales.Count; i++)
                {
                    if (i > 0)
                        sb.Append(',');
                    sb.Append(LevelScales[i]);
                }
                return sb.ToString();
            }
        }

        public static int AlignUp(int value, int alignment)
        {
            return (value + alignment - 1) / alignment * alignment;
        }

        /// <summary>
        /// 拼出 GPU/CPU 解码双方共用的连续 blob。
        /// 与 ntc_format.build_ntc 的输出逐字节相同, shader 直接按字节偏移读。
        /// Desc 里已经带了正确的 latent/weight 偏移, 所以这里只做三段拼接。
        /// </summary>
        public byte[] BuildBlob()
        {
            if (Desc == null || Latent == null || Weights == null)
                return null;
            if (Desc.Length < HeaderBytes)
                return null;

            int latentOff = (int)BitConverter.ToUInt32(Desc, OffLatentOff);
            int weightOff = (int)BitConverter.ToUInt32(Desc, OffWeightOff);
            if (latentOff < Desc.Length || weightOff < latentOff)
                return null;

            var blob = new byte[weightOff + Weights.Length];
            Buffer.BlockCopy(Desc, 0, blob, 0, Desc.Length);
            Buffer.BlockCopy(Latent, 0, blob, latentOff, Math.Min(Latent.Length, blob.Length - latentOff));
            Buffer.BlockCopy(Weights, 0, blob, weightOff, Math.Min(Weights.Length, blob.Length - weightOff));
            return blob;
        }

        /// <summary>从 ntc_format.build_ntc 产出的 blob 导入(训练脚本的产物就是它)。</summary>
        public static TtNtcAsset FromBlob(byte[] data)
        {
            if (data == null || data.Length < HeaderBytes)
                throw new InvalidOperationException("NTC blob 太短");
            uint magic = BitConverter.ToUInt32(data, OffMagic);
            if (magic == 0x3143544E)                    // 'NTC1'
                throw new InvalidOperationException("这是 v1 格式的 .ntc, 已不再支持; 请用新版 train_ntc.py 重新导出");
            if (magic != MagicV2)
                throw new InvalidOperationException($"不是 NTC2 文件 (magic=0x{magic:X8})");

            uint U32(int ofs) => BitConverter.ToUInt32(data, ofs);

            var result = new TtNtcAsset();
            result.FileVersion = U32(OffVersion);
            result.Flags = U32(OffFlags);
            result.TexW = U32(OffTexW);
            result.TexH = U32(OffTexH);
            result.OutCh = U32(OffOutCh);
            result.InCh = U32(OffInCh);
            result.KPadded = U32(OffKPadded);
            result.Hidden = U32(OffHidden);
            result.LayerCount = U32(OffLayerCount);
            result.LevelCount = U32(OffLevelCount);
            result.LevelTableOff = U32(OffLevelTableOff);
            result.LatentOffset = U32(OffLatentOff);
            result.LatentBytes = U32(OffLatentBytes);
            result.WeightOffset = U32(OffWeightOff);
            result.WeightBytes = U32(OffWeightBytes);

            if (result.FileVersion != 2)
                throw new InvalidOperationException($"NTC 头版本 {result.FileVersion} != 2");
            if (result.TexW == 0 || result.TexH == 0 || result.OutCh == 0 || result.LevelCount == 0)
                throw new InvalidOperationException("NTC 头部尺寸非法");
            if (result.LevelCount > MaxLevels)
                throw new InvalidOperationException($"NTC 级数 {result.LevelCount} 超过上限 {MaxLevels}");

            int descBytes = (int)result.LevelTableOff + (int)result.LevelCount * LevelEntryBytes;
            if (descBytes > data.Length)
                throw new InvalidOperationException("NTC 级表越界");
            if (result.LatentOffset + result.LatentBytes > data.Length ||
                result.WeightOffset + result.WeightBytes > data.Length)
                throw new InvalidOperationException("NTC 文件长度与头部声明不符");

            result.Desc = new byte[descBytes];
            Buffer.BlockCopy(data, 0, result.Desc, 0, descBytes);
            result.Latent = new byte[result.LatentBytes];
            Buffer.BlockCopy(data, (int)result.LatentOffset, result.Latent, 0, (int)result.LatentBytes);
            result.Weights = new byte[result.WeightBytes];
            Buffer.BlockCopy(data, (int)result.WeightOffset, result.Weights, 0, (int)result.WeightBytes);

            for (int i = 0; i < result.LevelCount; i++)
            {
                int baseOfs = (int)result.LevelTableOff + i * LevelEntryBytes;
                result.LevelScales.Add(BitConverter.ToUInt32(result.Desc, baseOfs));
            }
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
                    WriteBytes(xnd, root, AttrDesc, Desc);
                    WriteBytes(xnd, root, AttrLatent, Latent);
                    WriteBytes(xnd, root, AttrWeights, Weights);
                }
                xnd.SaveXnd(name.Address);
            }
            // xnd 本体的字节数就是 AddAssetFile 的 hash 源, 不登记的话内容管理/变更检测看不到这个文件
            var ameta2 = name.AMeta;
            if (ameta2 != null)
                ameta2.AddAssetFile(name.Address);
            TtEngine.Instance.SourceControlModule.AddFile(name.Address);
        }

        // 不能用 AuxReader.Read(out byte[]): 它的 UInt16 长度前缀上限 64KB, 装不下几百 KB 的 latent
        private static unsafe void WriteBytes(IO.TtXndHolder xnd, IO.TtXndNode root, string attrName, byte[] data)
        {
            if (data == null || data.Length == 0)
                return;
            using (var attr = xnd.NewAttribute(attrName, XndVersion, 0))
            {
                root.AddAttribute(attr);
                int bytes = data.Length;
                using (var ar = attr.GetWriter((ulong)(sizeof(int) + bytes)))
                {
                    ar.WritePtr(&bytes, sizeof(int));
                    fixed (byte* p = &data[0])
                    {
                        ar.WritePtr(p, bytes);
                    }
                }
            }
        }

        private static unsafe byte[] ReadBytes(IO.TtXndNode root, string attrName)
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
                var result = new byte[count];
                fixed (byte* p = &result[0])
                {
                    ar.ReadPtr(p, count);
                }
                return result;
            }
        }

        /// <summary>
        /// 上一次 LoadAsset 失败的原因。调用方在拿到 null 后把它拼进日志: "加载失败" 本身
        /// 没有任何可操作信息, 而最常见的失败是**旧版 v1 资产**(需要通过 Viewport 重新导入),
        /// 必须让用户一眼看出来。不抛异常是因为加载发生在每帧轮询的路径上。
        /// </summary>
        public static string LastLoadError { get; private set; }

        private static TtNtcAsset LoadFail(string reason)
        {
            LastLoadError = reason;
            return null;
        }

        public static TtNtcAsset LoadAsset(RName name)
        {
            LastLoadError = null;
            if (name == null)
                return LoadFail("未指定资产名");
            var xnd = IO.TtXndHolder.LoadXnd(name.Address);
            if (xnd == null)
                return LoadFail($"xnd 不存在或无法打开: {name.Address}");

            var result = new TtNtcAsset();
            result.AssetName = name;
            using (xnd)
            {
                var root = xnd.RootNode;
                result.Desc = ReadBytes(root, AttrDesc);
                result.Latent = ReadBytes(root, AttrLatent);
                result.Weights = ReadBytes(root, AttrWeights);
            }
            if (result.Desc == null || result.Latent == null || result.Weights == null)
                return LoadFail("xnd 缺少 Desc/Latent/Weights 属性");
            if (result.Desc.Length < HeaderBytes)
                return LoadFail($"Desc 只有 {result.Desc.Length} 字节, 短于头部 {HeaderBytes}");

            uint U32(int ofs) => BitConverter.ToUInt32(result.Desc, ofs);
            uint magic = U32(OffMagic);
            if (magic != MagicV2)
            {
                return LoadFail(magic == 0x3143544E
                    ? "这是 v1 格式的 .ntc 资产, 已不再支持; 用新版 train_ntc.py 重新导出, 再在 TextureViewer 里导入"
                    : $"不是 NTC2 资产 (magic=0x{magic:X8})");
            }
            result.FileVersion = U32(OffVersion);
            result.Flags = U32(OffFlags);
            result.TexW = U32(OffTexW);
            result.TexH = U32(OffTexH);
            result.OutCh = U32(OffOutCh);
            result.InCh = U32(OffInCh);
            result.KPadded = U32(OffKPadded);
            result.Hidden = U32(OffHidden);
            result.LayerCount = U32(OffLayerCount);
            result.LevelCount = U32(OffLevelCount);
            result.LevelTableOff = U32(OffLevelTableOff);
            result.LatentOffset = U32(OffLatentOff);
            result.LatentBytes = U32(OffLatentBytes);
            result.WeightOffset = U32(OffWeightOff);
            result.WeightBytes = U32(OffWeightBytes);

            int descBytes = (int)result.LevelTableOff + (int)result.LevelCount * LevelEntryBytes;
            if (result.Desc.Length < descBytes)
                return LoadFail($"级表越过 Desc: {descBytes} > {result.Desc.Length}");
            if (result.Latent.Length != result.LatentBytes)
                return LoadFail($"latent {result.Latent.Length} != 头部声明 {result.LatentBytes}");
            if (result.Weights.Length != result.WeightBytes)
                return LoadFail($"weights {result.Weights.Length} != 头部声明 {result.WeightBytes}");
            if (result.LevelCount > MaxLevels)
                return LoadFail($"级数 {result.LevelCount} 超过上限 {MaxLevels}");

            for (int i = 0; i < result.LevelCount; i++)
            {
                int baseOfs = (int)result.LevelTableOff + i * LevelEntryBytes;
                if (baseOfs + LevelEntryBytes > result.Desc.Length)
                    return LoadFail($"第 {i} 级表项越界");
                result.LevelScales.Add(BitConverter.ToUInt32(result.Desc, baseOfs));
            }
            return result;
        }
    }
}
