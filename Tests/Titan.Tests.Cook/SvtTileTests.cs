using System;
using System.Collections.Generic;
using System.IO;
using EngineNS;
using EngineNS.NxRHI;

/// <summary>
/// .svtile 纯格式测试: 不读资产、不开引擎, 只用合成块数据验证头/索引/切片/clamp。
/// 断言风格与 CookStateTests 一致 (手写 Check + Case)。
/// </summary>
static class SvtTileTests
{
    static int mFailed;
    static string mCurrent = "";

    static void Check(bool cond, string what)
    {
        if (cond)
            Console.WriteLine($"  ok   {what}");
        else
        {
            Console.WriteLine($"  FAIL {what}   [{mCurrent}]");
            mFailed++;
        }
    }

    static void Case(string name, Action body)
    {
        mCurrent = name;
        Console.WriteLine($"CASE {name}");
        try
        {
            body();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  FAIL exception {ex.GetType().Name}: {ex.Message}   [{name}]");
            mFailed++;
        }
    }

    const int BlockBytes = 8; // BC1

    /// <summary>200x150 BC1 的 4 级 mip: 200x150,100x75,50x37,25x18</summary>
    static readonly int[] sMipW = { 200, 100, 50, 25 };
    static readonly int[] sMipH = { 150, 75, 37, 18 };

    static TtSvtileWriter.TtSvtileSourceDesc MakeDesc()
    {
        var src = new TtSvtileWriter.TtSvtileSourceDesc
        {
            Width = sMipW[0],
            Height = sMipH[0],
            Format = EPixelFormat.PXF_BC1_UNORM,
            BlockSize = BlockBytes,
            SRGB = false,
            MipSizes = new Vector3i[sMipW.Length],
            BlockDims = new Vector2i[sMipW.Length],
        };
        for (int i = 0; i < sMipW.Length; i++)
        {
            src.MipSizes[i] = new Vector3i(sMipW[i], sMipH[i], 0);
            src.BlockDims[i] = new Vector2i((sMipW[i] + 3) / 4, (sMipH[i] + 3) / 4);
        }
        return src;
    }

    static int BlockCols(int mip) => (sMipW[mip] + 3) / 4;
    static int BlockRows(int mip) => (sMipH[mip] + 3) / 4;

    /// <summary>每块 8 字节 = (bx, by, mip, 0x5A, 校验和, 0, 0, 0), 便于定位串块/错位</summary>
    static byte[] MakeMipData(int mip)
    {
        int cols = BlockCols(mip), rows = BlockRows(mip);
        var data = new byte[cols * rows * BlockBytes];
        for (int by = 0; by < rows; by++)
        {
            for (int bx = 0; bx < cols; bx++)
            {
                int off = (by * cols + bx) * BlockBytes;
                data[off + 0] = (byte)bx;
                data[off + 1] = (byte)by;
                data[off + 2] = (byte)mip;
                data[off + 3] = 0x5A;
                data[off + 4] = (byte)(bx + by + mip);
            }
        }
        return data;
    }

    static List<byte[]> MakeAllMipData()
    {
        var all = new List<byte[]>();
        for (int i = 0; i < sMipW.Length; i++)
            all.Add(MakeMipData(i));
        return all;
    }

    static string TempDir()
    {
        // 写 workspace 内 (测试 exe 旁边) 的临时目录: 沙箱只允许写工作区
        var root = Path.Combine(Path.GetDirectoryName(typeof(SvtTileTests).Assembly.Location) ?? ".", "svtile_tmp");
        var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void CaseHeaderAndIndex()
    {
        var desc = MakeDesc();
        Check(TtSvtileWriter.TryBuildPlan(desc, 128, 4, sMipW.Length, out var plan, out var msg), "build plan ok: " + msg);
        var hdr = plan.Header;
        Check(hdr.TileSize == 128 && hdr.Border == 4, "tile params kept");
        Check(hdr.TileEdge == 136 && hdr.TileRows == 34, "tile edge = 128+4*2 = 136 texels = 34 blocks");
        Check(hdr.RowBytes == 34 * BlockBytes, "rowBytes = 34 blocks * 8B");
        Check(hdr.TileBytes % 64 == 0, "tileBytes 64B aligned");
        Check(hdr.TileBytes == TtSvtileWriter.Align((uint)(hdr.RowBytes * hdr.TileRows), 64), "tileBytes = align(rowBytes*tileRows,64)");

        // 200x150 -> 2x2 tile / 其余 mip -> 1x1
        Check(hdr.TileColsX[0] == 2 && hdr.TileColsY[0] == 2, "mip0 grid = 2x2");
        Check(hdr.TileColsX[1] == 1 && hdr.TileColsY[1] == 1 &&
              hdr.TileColsX[2] == 1 && hdr.TileColsY[2] == 1 &&
              hdr.TileColsX[3] == 1 && hdr.TileColsY[3] == 1, "mip1..3 grid = 1x1");
        Check(hdr.IndexCount == 7, "indexCount = 4+1+1+1 = 7");
        Check(hdr.DataOffset == 128, "data starts right after header");
        Check(hdr.IndexOffset == 128 + (ulong)hdr.IndexCount * hdr.TileBytes, "index offset follows tiles");
        Check(hdr.BlockBytes == BlockBytes && hdr.IsBlock && !hdr.IsSRGB, "flags/blockBytes");
    }

    static void CasePageEncoding()
    {
        var desc = MakeDesc();
        TtSvtileWriter.TryBuildPlan(desc, 128, 4, sMipW.Length, out var plan, out _);
        var hdr = plan.Header;

        Check(hdr.EncodePage(0, 0, 0) == 0, "page(mip0,0,0)=0");
        Check(hdr.EncodePage(0, 1, 0) == 1, "page(mip0,1,0)=1");
        Check(hdr.EncodePage(0, 0, 1) == hdr.TileColsX[0], "page(mip0,0,1)=tileColsX0");
        Check(hdr.EncodePage(1, 0, 0) == 4, "mip base of mip1 = 4 tiles of mip0");

        var okAll = true;
        for (int mip = 0; mip < hdr.MipCount; mip++)
        {
            for (uint ty = 0; ty < hdr.TileColsY[mip]; ty++)
            {
                for (uint tx = 0; tx < hdr.TileColsX[mip]; tx++)
                {
                    var page = hdr.EncodePage(mip, tx, ty);
                    if (!hdr.DecodePage(page, out var dm, out var dx, out var dy))
                        okAll = false;
                    else if (dm != mip || dx != tx || dy != ty)
                        okAll = false;
                }
            }
        }
        Check(okAll, "encode/decode page round trip");
        Check(!hdr.DecodePage(hdr.IndexCount, out _, out _, out _), "page beyond indexCount rejected");
    }

    static void CaseWriteReadRoundTrip()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "a.svtile");
        try
        {
            var desc = MakeDesc();
            Check(TtSvtileWriter.TryBuildPlan(desc, 128, 4, sMipW.Length, out var plan, out var msg), "plan: " + msg);
            var allMip = MakeAllMipData();
            Check(TtSvtileWriter.Write(path, plan, allMip, out msg), "write ok: " + msg);
            Check(new FileInfo(path).Length == (long)(plan.Header.IndexOffset + (ulong)plan.Header.IndexCount * 8),
                "file length = indexOffset + indexCount*8");

            // 本测试不起引擎, F2M 不可用: 直接把字节交给 reader (与运行时同一条解析/取页路径)
            using (var reader = new TtSvtileReader(File.ReadAllBytes(path), path))
            {
                var hdr = reader.Header;
                Check(reader.Length == (ulong)new FileInfo(path).Length, "reader length = file length");
                Check(hdr.TileSize == 128 && hdr.Border == 4 && hdr.MipCount == 4, "header round trip");
                var index = reader.ReadIndex();
                Check(index.Length == hdr.IndexCount, "index length matches");
                var stepOk = true;
                for (uint i = 0; i < index.Length; i++)
                {
                    if (index[i] != hdr.DataOffset + (ulong)i * hdr.TileBytes)
                        stepOk = false;
                }
                Check(stepOk, "index entries are dataOffset + i*tileBytes");

                // 逐页对比: tile 内 block (bx,by) 应等于源 block clamp(tx*32+bx-1, ty*32+by-1)
                bool contentOk = true;
                string firstBad = null;
                for (int mip = 0; mip < hdr.MipCount && contentOk; mip++)
                {
                    var src = allMip[mip];
                    int cols = BlockCols(mip), rows = BlockRows(mip);
                    for (uint ty = 0; ty < hdr.TileColsY[mip] && contentOk; ty++)
                    {
                        for (uint tx = 0; tx < hdr.TileColsX[mip] && contentOk; tx++)
                        {
                            var tile = reader.ReadTile(mip, tx, ty);
                            if (tile == null)
                            {
                                contentOk = false;
                                firstBad = $"mip{mip}({tx},{ty}) read null";
                                break;
                            }
                            foreach (var (bx, by) in new[] { (0, 0), (1, 1), (16, 16), (32, 32), (33, 33), (0, 33), (33, 0) })
                            {
                                int sx = (int)tx * 32 + bx - 1;
                                int sy = (int)ty * 32 + by - 1;
                                sx = Math.Clamp(sx, 0, cols - 1);
                                sy = Math.Clamp(sy, 0, rows - 1);
                                int srcOff = (sy * cols + sx) * BlockBytes;
                                int dstOff = (by * hdr.RowBytes) + bx * BlockBytes;
                                for (int k = 0; k < BlockBytes; k++)
                                {
                                    if (tile[dstOff + k] != src[srcOff + k])
                                    {
                                        contentOk = false;
                                        firstBad = $"mip{mip} tile({tx},{ty}) blk({bx},{by}) byte{k}: {tile[dstOff + k]} != {src[srcOff + k]}";
                                        break;
                                    }
                                }
                                if (!contentOk)
                                    break;
                            }
                        }
                    }
                }
                Check(contentOk, "tile payload matches source blocks (clamped)" + (firstBad == null ? "" : " -> " + firstBad));

                // 尾部 padding 必须是 0 (tileBytes > rowBytes*tileRows 时)
                var size = (int)hdr.TileBytes;
                var padOk = true;
                if (size > hdr.RowBytes * hdr.TileRows)
                {
                    var t0 = reader.ReadTile(0);
                    for (int i = hdr.RowBytes * hdr.TileRows; i < size; i++)
                    {
                        if (t0[i] != 0)
                            padOk = false;
                    }
                }
                Check(padOk, "alignment padding stays zero");
                Check(reader.ReadTile(hdr.IndexCount) == null, "out-of-range page returns null");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void CaseClampAtEdges()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "b.svtile");
        try
        {
            var desc = MakeDesc();
            TtSvtileWriter.TryBuildPlan(desc, 128, 4, sMipW.Length, out var plan, out _);
            var allMip = MakeAllMipData();
            Check(TtSvtileWriter.Write(path, plan, allMip, out var msg), "write: " + msg);
            using (var reader = new TtSvtileReader(File.ReadAllBytes(path), path))
            {
                var hdr = reader.Header;
                // mip3 = 25x18 -> 7x5 blocks; tile 只有 1 个, border 区应复制边缘块
                var tile = reader.ReadTile(3, 0, 0);
                var src = allMip[3];
                int cols = BlockCols(3), rows = BlockRows(3);
                var edgeOk = true;
                for (int by = 0; by < hdr.TileRows; by++)
                {
                    for (int bx = 0; bx < hdr.RowBytes / BlockBytes; bx++)
                    {
                        int sx = Math.Clamp(bx - 1, 0, cols - 1);
                        int sy = Math.Clamp(by - 1, 0, rows - 1);
                        int srcOff = (sy * cols + sx) * BlockBytes;
                        int dstOff = by * hdr.RowBytes + bx * BlockBytes;
                        for (int k = 0; k < BlockBytes; k++)
                        {
                            if (tile[dstOff + k] != src[srcOff + k])
                                edgeOk = false;
                        }
                    }
                }
                Check(edgeOk, "small mip tile is fully clamp-replicated");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void CaseRejectsBadInput()
    {
        var desc = MakeDesc();
        Check(!TtSvtileWriter.TryBuildPlan(desc, 130, 4, 4, out _, out var m1), "non-multiple-of-4 tileSize rejected: " + m1);
        Check(!TtSvtileWriter.TryBuildPlan(desc, 128, 3, 4, out _, out var m2), "non-multiple-of-4 border rejected: " + m2);
        Check(!TtSvtileWriter.TryBuildPlan(desc, 128, 4, 0, out _, out var m3), "mipCount 0 rejected: " + m3);

        var uncom = MakeDesc();
        uncom.BlockSize = 0;
        Check(!TtSvtileWriter.TryBuildPlan(uncom, 128, 4, 4, out _, out var m4), "uncompressed desc rejected: " + m4);

        var dir = TempDir();
        var path = Path.Combine(dir, "bad.svtile");
        try
        {
            File.WriteAllBytes(path, new byte[128]);
            var threw = false;
            try
            {
                using (new TtSvtileReader(File.ReadAllBytes(path), path)) { }
            }
            catch (InvalidDataException)
            {
                threw = true;
            }
            Check(threw, "bad magic rejected by reader");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    public static int Run()
    {
        mFailed = 0;
        Console.WriteLine("=== SvtTile format tests ===");
        Case("S1 header/index/mip grid", CaseHeaderAndIndex);
        Case("S2 page id encode/decode", CasePageEncoding);
        Case("S3 write/read round trip", CaseWriteReadRoundTrip);
        Case("S4 border clamp on small mip", CaseClampAtEdges);
        Case("S5 invalid input rejected", CaseRejectsBadInput);
        return mFailed;
    }
}
