using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using EngineNS.IO;

namespace EngineNS.NxRHI
{
    /// <summary>
    /// .svtile 头 (128 字节定长, 小端)。
    /// 线性页号 = MipBase(mip) + ty * TileCols[mip] + tx, 与 Plan 的 pageId 契约一致。
    /// 文件布局: [Header 128B][Tiles * IndexCount][Index uint64 * IndexCount]。
    /// 每个 tile 定长 TileBytes = align(RowBytes * TileRows, 64), 因此 index 只是冗余校验 + 未来变长预留。
    /// </summary>
    public sealed class TtSvtileHeader
    {
        public const int MaxMips = 16;
        public const uint Magic = 0x31545653; // "SVT1" little-endian
        public const uint CurrentVersion = 1;
        public const int HeaderBytes = 128;

        public uint Version = CurrentVersion;
        public EPixelFormat Format = EPixelFormat.PXF_UNKNOWN;
        public uint TileSize = 128;
        public uint Border = 4;
        public uint MipCount;
        public uint TexW;
        public uint TexH;
        /// <summary>每个 mip 的横向/纵向 tile 数 (非方形纹理两者不等)</summary>
        public readonly ushort[] TileColsX = new ushort[MaxMips];
        public readonly ushort[] TileColsY = new ushort[MaxMips];
        public ulong DataOffset = HeaderBytes;
        public ulong IndexOffset;
        public uint IndexCount;
        public uint TileBytes;
        /// <summary>一个 tile 一行的字节数: BC = 该行块数 * BlockBytes</summary>
        public ushort RowBytes;
        /// <summary>一个 tile 的行数: BC = 该列块数</summary>
        public ushort TileRows;
        /// <summary>0 表示非块压缩 (当前未支持, 只写 BC)</summary>
        public byte BlockBytes;
        /// <summary>bit0 = 块压缩, bit1 = sRGB</summary>
        public byte Flags;

        public bool IsBlock => (Flags & 1) != 0;
        public bool IsSRGB => (Flags & 2) != 0;
        /// <summary>tile 实际边长 (含 border)</summary>
        public uint TileEdge => TileSize + Border * 2;
        /// <summary>tile 载荷边长 (去 border), 即虚拟纹理网格步长</summary>
        public uint PayloadEdge => TileSize;

        public uint MipBase(int mip)
        {
            uint b = 0;
            for (int i = 0; i < mip && i < MaxMips; i++)
                b += (uint)TileColsX[i] * TileColsY[i];
            return b;
        }

        public int MipTileCount(int mip) => TileColsX[mip] * TileColsY[mip];

        /// <summary>页号 → (mip, tx, ty); 越界返回 false</summary>
        public bool DecodePage(uint pageId, out int mip, out uint tx, out uint ty)
        {
            uint baseAcc = 0;
            for (int i = 0; i < MipCount && i < MaxMips; i++)
            {
                var n = (uint)MipTileCount(i);
                if (pageId < baseAcc + n)
                {
                    var local = pageId - baseAcc;
                    mip = i;
                    tx = local % TileColsX[i];
                    ty = local / TileColsX[i];
                    return true;
                }
                baseAcc += n;
            }
            mip = -1;
            tx = ty = 0;
            return false;
        }

        public uint EncodePage(int mip, uint tx, uint ty)
        {
            return MipBase(mip) + ty * TileColsX[mip] + tx;
        }

        public void Write(Span<byte> dst)
        {
            if (dst.Length < HeaderBytes)
                throw new ArgumentException($"svtile header needs {HeaderBytes}B, got {dst.Length}B");
            var s = dst.Slice(0, HeaderBytes);
            int o = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), Magic); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), Version); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), (uint)Format); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), TileSize); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), Border); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), MipCount); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), TexW); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), TexH); o += 4;
            for (int i = 0; i < MaxMips; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(o), TileColsX[i]);
                o += 2;
            }
            for (int i = 0; i < MaxMips; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(o), TileColsY[i]);
                o += 2;
            }
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(o), DataOffset); o += 8;
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(o), IndexOffset); o += 8;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), IndexCount); o += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(o), TileBytes); o += 4;
            BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(o), RowBytes); o += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(o), TileRows); o += 2;
            s[o++] = BlockBytes;
            s[o++] = Flags;
            BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(o), 0);
        }

        public static TtSvtileHeader Read(ReadOnlySpan<byte> src)
        {
            if (src.Length < HeaderBytes)
                throw new InvalidDataException($"svtile header truncated ({src.Length}B < {HeaderBytes}B)");
            var s = src.Slice(0, HeaderBytes);
            int o = 0;
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            if (magic != Magic)
                throw new InvalidDataException($"not a svtile file (magic=0x{magic:X8})");
            var hdr = new TtSvtileHeader();
            hdr.Version = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            if (hdr.Version != CurrentVersion)
                throw new InvalidDataException($"unsupported svtile version {hdr.Version}");
            hdr.Format = (EPixelFormat)BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.TileSize = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.Border = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.MipCount = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.TexW = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.TexH = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            for (int i = 0; i < MaxMips; i++)
            {
                hdr.TileColsX[i] = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o));
                o += 2;
            }
            for (int i = 0; i < MaxMips; i++)
            {
                hdr.TileColsY[i] = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o));
                o += 2;
            }
            hdr.DataOffset = BinaryPrimitives.ReadUInt64LittleEndian(s.Slice(o)); o += 8;
            hdr.IndexOffset = BinaryPrimitives.ReadUInt64LittleEndian(s.Slice(o)); o += 8;
            hdr.IndexCount = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.TileBytes = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o)); o += 4;
            hdr.RowBytes = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o)); o += 2;
            hdr.TileRows = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o)); o += 2;
            hdr.BlockBytes = s[o++];
            hdr.Flags = s[o++];
            if (hdr.MipCount == 0 || hdr.MipCount > MaxMips)
                throw new InvalidDataException($"bad mipCount {hdr.MipCount}");
            return hdr;
        }

        public string Describe()
        {
            return $"{Format} {TexW}x{TexH} mips={MipCount} tile={TileSize}+{Border}*2 " +
                   $"grid={TileColsX[0]}x{TileColsY[0]} block={BlockBytes}B row={RowBytes}B rows={TileRows} " +
                   $"pages={IndexCount} tileBytes={TileBytes}";
        }
    }

    /// <summary>
    /// 一次 cook 的切片计划: 头 + 每个 mip 的 texel/block 尺寸 (以 cooked Desc 的 MipSizes / BlockDimenstions 为准,
    /// 缺失时才按 >> 推算), 写盘和校验共用, 避免两处各算一套尺寸。
    /// </summary>
    public sealed class TtSvtilePlan
    {
        public TtSvtileHeader Header;
        public int[] MipW;
        public int[] MipH;
        public int[] BlockCols;
        public int[] BlockRows;
    }

    /// <summary>
    /// .svtile 写盘。输入是 cooked .dxt 里逐 mip 的整图块压缩字节 (DxtMips/Face0/DxtMip{n}),
    /// 这里只做「按块对齐切片 + 越界 clamp 复制」, 不再压缩一次 —— 保证 .svtile 与 .dxt 像素完全一致。
    /// </summary>
    public static class TtSvtileWriter
    {
        public static uint Align(uint v, uint a)
        {
            return (v + a - 1) / a * a;
        }

        public static int MipDimension(int baseDim, int mip)
        {
            return Math.Max(1, baseDim >> mip);
        }

        public static int BlockCount(int dim)
        {
            return (dim + 3) / 4;
        }

        /// <summary>
        /// 与引擎原生类型解耦的输入描述: 只保留切片需要的字段,
        /// 便于纯格式单测直接构造 (不构造 TtPicDesc 就不会碰原生 Desc.SetDefault)。
        /// MipSizes / BlockDims 可缺省, 缺省时按 >> 推算。
        /// </summary>
        public struct TtSvtileSourceDesc
        {
            public EPixelFormat Format;
            public int Width;
            public int Height;
            /// <summary>BC 每块字节数 (8/16); &lt;=0 视为非块压缩</summary>
            public int BlockSize;
            public bool SRGB;
            public Vector3i[] MipSizes;
            public Vector2i[] BlockDims;
        }

        /// <summary>
        /// 由 cooked Desc 生成切片计划。mipCount 由调用方按实际存在的 DxtMip 数量决定。
        /// </summary>
        public static bool TryBuildPlan(TtSrView.TtPicDesc desc, uint tileSize, uint border, int mipCount,
            out TtSvtilePlan plan, out string message)
        {
            plan = null;
            message = null;
            if (desc == null)
            {
                message = "desc is null";
                return false;
            }
            if (desc.CubeFaces > 1 || desc.IsTexture3D)
            {
                message = "cube/3D texture is not supported by svtile";
                return false;
            }
            var src = new TtSvtileSourceDesc
            {
                Format = desc.Format,
                Width = desc.Width,
                Height = desc.Height,
                BlockSize = desc.BlockSize,
                SRGB = desc.sRGB,
                MipSizes = desc.MipSizes.ToArray(),
                BlockDims = desc.BlockDimenstions.ToArray(),
            };
            return TryBuildPlan(src, tileSize, border, mipCount, out plan, out message);
        }

        public static bool TryBuildPlan(TtSvtileSourceDesc src, uint tileSize, uint border, int mipCount,
            out TtSvtilePlan plan, out string message)
        {
            plan = null;
            TtSvtileHeader hdr = null;
            message = null;
            if (src.BlockSize <= 0)
            {
                message = $"not block compressed (format={src.Format}), svtile requires BC";
                return false;
            }
            if (tileSize == 0 || tileSize % 4 != 0)
            {
                message = $"tileSize {tileSize} must be a non-zero multiple of 4";
                return false;
            }
            if (border % 4 != 0)
            {
                message = $"border {border} must be a multiple of 4 (block aligned)";
                return false;
            }
            if (mipCount <= 0 || mipCount > TtSvtileHeader.MaxMips)
            {
                message = $"mipCount {mipCount} out of range [1,{TtSvtileHeader.MaxMips}]";
                return false;
            }
            if (src.Width <= 0 || src.Height <= 0)
            {
                message = $"bad size {src.Width}x{src.Height}";
                return false;
            }

            var blockBytes = (uint)src.BlockSize;
            var tileEdgeTexels = tileSize + border * 2;
            var rowBytes = tileEdgeTexels / 4 * blockBytes;
            var tileRows = tileEdgeTexels / 4;
            var tileBytes = Align(rowBytes * tileRows, 64);
            if (rowBytes > ushort.MaxValue || tileRows > ushort.MaxValue)
            {
                message = $"tile too large: rowBytes={rowBytes} tileRows={tileRows}";
                return false;
            }

            hdr = new TtSvtileHeader
            {
                Format = src.Format,
                TileSize = tileSize,
                Border = border,
                MipCount = (uint)mipCount,
                TexW = (uint)src.Width,
                TexH = (uint)src.Height,
                TileBytes = tileBytes,
                RowBytes = (ushort)rowBytes,
                TileRows = (ushort)tileRows,
                BlockBytes = (byte)blockBytes,
                Flags = (byte)(1 | (src.SRGB ? 2 : 0)),
            };

            plan = new TtSvtilePlan
            {
                Header = hdr,
                MipW = new int[mipCount],
                MipH = new int[mipCount],
                BlockCols = new int[mipCount],
                BlockRows = new int[mipCount],
            };

            uint indexCount = 0;
            for (int mip = 0; mip < mipCount; mip++)
            {
                var w = src.MipSizes != null && src.MipSizes.Length > mip ? src.MipSizes[mip].X : MipDimension(src.Width, mip);
                var h = src.MipSizes != null && src.MipSizes.Length > mip ? src.MipSizes[mip].Y : MipDimension(src.Height, mip);
                w = Math.Max(1, w);
                h = Math.Max(1, h);
                var bc = src.BlockDims != null && src.BlockDims.Length > mip && src.BlockDims[mip].X > 0
                    ? src.BlockDims[mip].X : BlockCount(w);
                var br = src.BlockDims != null && src.BlockDims.Length > mip && src.BlockDims[mip].Y > 0
                    ? src.BlockDims[mip].Y : BlockCount(h);
                plan.MipW[mip] = w;
                plan.MipH[mip] = h;
                plan.BlockCols[mip] = Math.Max(1, bc);
                plan.BlockRows[mip] = Math.Max(1, br);

                var cols = (uint)((w + (int)tileSize - 1) / (int)tileSize);
                var rows = (uint)((h + (int)tileSize - 1) / (int)tileSize);
                hdr.TileColsX[mip] = (ushort)Math.Max(1u, cols);
                hdr.TileColsY[mip] = (ushort)Math.Max(1u, rows);
                indexCount += (uint)hdr.MipTileCount(mip);
            }
            hdr.IndexCount = indexCount;
            hdr.DataOffset = TtSvtileHeader.HeaderBytes;
            hdr.IndexOffset = hdr.DataOffset + (ulong)indexCount * tileBytes;
            return true;
        }

        /// <summary>
        /// mipData[n] 必须是该 mip 紧凑块数据 (rowPitch = blockCols*BlockBytes, 无额外 padding)。
        /// </summary>
        public static bool Write(string path, TtSvtilePlan plan, IReadOnlyList<byte[]> mipData, out string message)
        {
            message = null;
            if (plan == null || plan.Header == null)
            {
                message = "plan is null";
                return false;
            }
            var hdr = plan.Header;
            if (mipData == null || mipData.Count < hdr.MipCount)
            {
                message = $"mip data count {(mipData == null ? 0 : mipData.Count)} < {hdr.MipCount}";
                return false;
            }

            var dir = TtFileManager.GetParentPathName(path);
            if (string.IsNullOrEmpty(dir) == false)
                TtFileManager.SureDirectory(dir);

            var tile = new byte[hdr.TileBytes];
            var index = new ulong[hdr.IndexCount];
            var written = new List<byte[]>((int)hdr.IndexCount);
            var headerBytes = new byte[TtSvtileHeader.HeaderBytes];
            hdr.Write(headerBytes);

            // 写盘仍是宿主侧行为 (cook 期), 但必须让 F2M 先释放旧句柄并清掉内容缓存:
            // 否则在线编辑器的 SvtPool 会继续从 F2M 读到旧切片, 甚至重写被句柄挡住
            TtRes2Memory.OnBeforeWriteFile(path);
            try
            {
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    fs.Write(headerBytes, 0, headerBytes.Length);
                    uint page = 0;
                    for (int mip = 0; mip < hdr.MipCount; mip++)
                    {
                        var src = mipData[mip];
                        int srcBlockCols = plan.BlockCols[mip];
                        int srcBlockRows = plan.BlockRows[mip];
                        int srcRowBytes = srcBlockCols * hdr.BlockBytes;
                        if (src == null || src.Length < srcRowBytes * srcBlockRows)
                        {
                            message = $"mip{mip} data too small: {(src == null ? 0 : src.Length)} < {srcRowBytes * srcBlockRows}";
                            return false;
                        }

                        int payloadBlocks = (int)(hdr.TileSize / 4);
                        int borderBlocks = (int)(hdr.Border / 4);
                        int tileBlocks = (int)hdr.TileRows;
                        for (uint ty = 0; ty < hdr.TileColsY[mip]; ty++)
                        {
                            for (uint tx = 0; tx < hdr.TileColsX[mip]; tx++)
                            {
                                Array.Clear(tile, 0, tile.Length);
                                int blockX0 = (int)tx * payloadBlocks - borderBlocks;
                                int blockY0 = (int)ty * payloadBlocks - borderBlocks;
                                BuildTile(src, srcRowBytes, srcBlockCols, srcBlockRows, blockX0, blockY0,
                                    tileBlocks, hdr.BlockBytes, hdr.RowBytes, tile);

                                index[page] = hdr.DataOffset + (ulong)page * hdr.TileBytes;
                                fs.Write(tile, 0, tile.Length);
                                written.Add((byte[])tile.Clone());
                                page++;
                            }
                        }
                    }
                    if (page != hdr.IndexCount)
                    {
                        message = $"page count mismatch {page} != {hdr.IndexCount}";
                        return false;
                    }

                    if ((ulong)fs.Position != hdr.IndexOffset)
                    {
                        message = $"data offset mismatch {fs.Position} != {hdr.IndexOffset}";
                        return false;
                    }
                    var indexBytes = new byte[index.Length * sizeof(ulong)];
                    for (int i = 0; i < index.Length; i++)
                        BinaryPrimitives.WriteUInt64LittleEndian(indexBytes.AsSpan(i * sizeof(ulong)), index[i]);
                    fs.Write(indexBytes, 0, indexBytes.Length);
                }
            }
            finally
            {
                TtRes2Memory.OnAfterWriteFile(path);
            }

            // 用运行时同一条读取路径 (TtRes2Memory) 把每页读回来比对: 既验证切片写盘正确,
            // 也验证 OnAfterWriteFile 真的让 F2M 失效 (否则重 cook 后编辑器仍读到旧切片)。
            // 纯托管工具 (单测) 没有 F2M, 跳过。
            if (TtRes2Memory.Available && !VerifyReadback(path, hdr, written, out message))
                return false;
            return true;
        }

        static bool VerifyReadback(string path, TtSvtileHeader hdr, List<byte[]> tiles, out string message)
        {
            message = null;
            try
            {
                using (var reader = new TtSvtileReader(path))
                {
                    if (reader.Header.IndexCount != (uint)tiles.Count || reader.Header.TileBytes != hdr.TileBytes)
                    {
                        message = $"verify: header mismatch pages={reader.Header.IndexCount} tileBytes={reader.Header.TileBytes}";
                        return false;
                    }
                    var buf = new byte[hdr.TileBytes];
                    for (int page = 0; page < tiles.Count; page++)
                    {
                        if (!reader.ReadTile((uint)page, buf))
                        {
                            message = $"verify: page {page} unreadable (F2M {reader.Length}B)";
                            return false;
                        }
                        var expect = tiles[page];
                        for (int i = 0; i < buf.Length; i++)
                        {
                            if (buf[i] == expect[i]) continue;
                            message = $"verify: page {page} byte {i} mismatch ({buf[i]:X2} != {expect[i]:X2})";
                            return false;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                message = "verify: " + e.Message;
                return false;
            }
            return true;
        }

        /// <summary>把一块 tile 区域从整图块数据里切出来, 越界按 clamp 复制边缘块。</summary>
        static void BuildTile(byte[] src, int srcRowBytes, int srcBlockCols, int srcBlockRows,
            int blockX0, int blockY0, int tileBlocks, int blockBytes, int dstRowBytes, byte[] dst)
        {
            for (int by = 0; by < tileBlocks; by++)
            {
                var sy = blockY0 + by;
                if (sy < 0) sy = 0;
                else if (sy >= srcBlockRows) sy = srcBlockRows - 1;
                var srcRowOff = sy * srcRowBytes;
                var dstRowOff = by * dstRowBytes;
                for (int bx = 0; bx < tileBlocks; bx++)
                {
                    var sx = blockX0 + bx;
                    if (sx < 0) sx = 0;
                    else if (sx >= srcBlockCols) sx = srcBlockCols - 1;
                    Buffer.BlockCopy(src, srcRowOff + sx * blockBytes, dst, dstRowOff + bx * blockBytes, blockBytes);
                }
            }
        }
    }

    /// <summary>
    /// .svtile 读盘。header + index 常驻, tile 按页偏移取一段。
    /// 底层是 TtRes2Memory(F2M), 与 .srv/.dxt 同一条资源入口: OS 文件 / apk / mounted tpak
    /// 由 C++ 侧按平台实现, 所以打包后的资产也读得到 (System.IO 读不到)。
    /// 同一 F2M 的 Ptr 窗口是串行的 (Ptr→Free 期间互斥), 不能同时持有两个窗口。
    /// </summary>
    public sealed class TtSvtileReader : IDisposable
    {
        TtRes2Memory mRes;
        /// <summary>非空 = 内存构造 (纯格式单测 / 已解包数据), 不走 F2M</summary>
        byte[] mBytes;
        TtSvtileHeader mHeader;
        ulong[] mIndex;
        ulong mLength;

        public TtSvtileHeader Header => mHeader;
        /// <summary>资源名 (F2M 路径, 或内存构造时传入的 debugName)</summary>
        public string Path { get; private set; }
        public ulong Length => mLength;

        public TtSvtileReader(string path)
        {
            Path = path;
            mRes = TtRes2Memory.CreateFromFile(path);
            if (mRes == null)
                throw new System.IO.IOException($"svtile unreadable (f2m={TtRes2Memory.Available}): {path}");
            try
            {
                mLength = mRes.mCoreObject.Length();
                ParseHeaderAndIndex();
            }
            catch
            {
                mRes.Dispose();
                mRes = null;
                throw;
            }
        }

        /// <summary>从内存字节构造: 不碰文件系统, 供纯格式单测/已入内存的数据使用。</summary>
        public TtSvtileReader(byte[] bytes, string debugName = null)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            Path = debugName;
            mBytes = bytes;
            mLength = (ulong)bytes.Length;
            ParseHeaderAndIndex();
        }

        void ParseHeaderAndIndex()
        {
            if (mLength == 0)
                throw new InvalidDataException($"svtile is empty: {Path}");
            var hdrBytes = new byte[TtSvtileHeader.HeaderBytes];
            if (!ReadAt(0, hdrBytes, hdrBytes.Length))
                throw new InvalidDataException($"svtile header unreadable: {Path}");
            mHeader = TtSvtileHeader.Read(hdrBytes);

            var indexBytes = (ulong)mHeader.IndexCount * sizeof(ulong);
            if (mHeader.IndexOffset + indexBytes > mLength)
                throw new InvalidDataException(
                    $"svtile index out of range: offset={mHeader.IndexOffset} count={mHeader.IndexCount} len={mLength}");
            var raw = new byte[(int)indexBytes];
            if (!ReadAt(mHeader.IndexOffset, raw, raw.Length))
                throw new InvalidDataException($"svtile index unreadable: {Path}");
            mIndex = new ulong[mHeader.IndexCount];
            for (int i = 0; i < mIndex.Length; i++)
                mIndex[i] = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(i * sizeof(ulong)));
        }

        /// <summary>把 [offset, offset+count) 拷到 dst[0..count)。</summary>
        bool ReadAt(ulong offset, byte[] dst, int count)
        {
            if (count < 0 || offset + (ulong)count > mLength)
                return false;
            if (mBytes != null)
            {
                Buffer.BlockCopy(mBytes, (int)offset, dst, 0, count);
                return true;
            }
            // 一次 Ptr 就是一次 seek+read; tryClearCache=false 让窗口内容留到下次命中,
            // 最终由 Dispose 里的 TryReleaseHolder 统一清掉
            using (var mem = mRes.GetMemory(offset, (ulong)count, false))
            {
                if (mem.Pointer == IntPtr.Zero || mem.Size < (ulong)count)
                    return false;
                Marshal.Copy(mem.Pointer, dst, 0, count);
            }
            return true;
        }

        public ulong[] ReadIndex()
        {
            return mIndex;
        }

        public bool ReadTile(uint pageId, byte[] dst)
        {
            if (pageId >= mHeader.IndexCount)
                return false;
            if (dst == null || dst.Length < mHeader.TileBytes)
                return false;
            return ReadAt(mIndex[pageId], dst, (int)mHeader.TileBytes);
        }

        public byte[] ReadTile(uint pageId)
        {
            var buf = new byte[mHeader.TileBytes];
            return ReadTile(pageId, buf) ? buf : null;
        }

        public byte[] ReadTile(int mip, uint tx, uint ty)
        {
            if (mip < 0 || mip >= mHeader.MipCount)
                return null;
            if (tx >= mHeader.TileColsX[mip] || ty >= mHeader.TileColsY[mip])
                return null;
            return ReadTile(mHeader.EncodePage(mip, tx, ty));
        }

        public void Dispose()
        {
            // TryReleaseHolder: ptrRef 归零后顺带清掉 F2M 的内容缓存, 下次重读拿新切片
            mRes?.Dispose();
            mRes = null;
            mBytes = null;
            mIndex = null;
        }
    }
}
