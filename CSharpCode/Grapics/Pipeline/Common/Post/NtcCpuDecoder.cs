using System;
using System.Threading.Tasks;
using EngineNS.NxRHI;

namespace EngineNS.Graphics.Pipeline.Common.Post
{
    /// <summary>
    /// NTC 的 CPU 解码器: 把 .ntc 资产解成一张 R8G8B8A8 的普通纹理, 供 TextureViewer 直接显示,
    /// 不需要 GPU 管线, 也不需要渲染策略。
    ///
    /// 数值路径与 Shaders/Ntc/NtcCommon.cginc 的标量后端、以及 TtNtcProbeNode 的 CPU 参考解码一致:
    ///   1. 每级 latent 先按 BC4 解块(端点 + 3bit 索引查表), 再双线性
    ///      —— 顺序是"解块 -> 插值", 与硬件采 BC4 一致, 反过来数值不同
    ///   2. 各级插值结果按级顺序拼接, 过三层全连接, 前两层 LeakyReLU(0.01), 输出层 sigmoid
    ///   3. 多通道输出里只取 ChannelBase 起的 3 个当 RGB
    ///   4. 输出值本来就与 .srv 同在 sRGB 编码域, 直接 *255 落成 UNORM, 不做任何 gamma 转换
    /// </summary>
    public static class TtNtcCpuDecoder
    {
        private const int Bc4Block = 4;
        private const int Bc4Bytes = 8;

        /// <summary>
        /// 解出整张纹理的 RGBA8 数据, 行主序, 每像素 4 字节。尺寸取自资产头里的 texW/texH。
        /// </summary>
        public static byte[] DecodeRgba8(TtNtcAsset asset, int channelBase = 0)
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset));
            int texW = (int)asset.TexW;
            int texH = (int)asset.TexH;
            if (texW <= 0 || texH <= 0)
                throw new InvalidOperationException($"NTC 尺寸非法: tex={texW}x{texH}");
            if (asset.Latent == null || asset.Weights == null || asset.Desc == null)
                throw new InvalidOperationException("NTC 资产数据不完整");

            int kPad = (int)asset.KPadded;
            int hidden = (int)asset.Hidden;
            int outCh = (int)asset.OutCh;
            int outPad = Math.Max(16, (outCh + 15) / 16 * 16);
            int levelCount = (int)asset.LevelCount;

            unsafe
            {
                // 权重先摊平成 float: 解码内核里只做乘法, 不能每像素再转一次 half
                fixed (byte* pW = asset.Weights)
                {
                    var layout = WeightLayout(hidden, kPad, outPad);
                    var w1 = new float[layout.W1Count];
                    var w2 = new float[layout.W2Count];
                    var w3 = new float[layout.W3Count];
                    var b1 = new float[hidden];
                    var b2 = new float[hidden];
                    var b3 = new float[outPad];
                    FillHalves(pW + layout.W1, w1);
                    FillHalves(pW + layout.W2, w2);
                    FillHalves(pW + layout.W3, w3);
                    FillHalves(pW + layout.B1, b1);
                    FillHalves(pW + layout.B2, b2);
                    FillHalves(pW + layout.B3, b3);

                    var levels = new LevelInfo[levelCount];
                    for (int i = 0; i < levelCount; i++)
                        levels[i] = ReadLevel(asset, i, texW, texH);

                    var rgba = new byte[(long)texW * texH * 4];

                    // 每行独立, 按行并行: 像素之间没有依赖, 权重只读。
                    // 中间缓冲必须 **行内** 分配: 放到 Parallel.For 外面共用会造成多线程
                    // 同时写 latent/h1/h2/outp, 输出与单线程结果完全不同(实测 u8 最大误差 255)。
                    Parallel.For(0, texH, y =>
                    {
                        var latent = new float[kPad];
                        var h1 = new float[hidden];
                        var h2 = new float[hidden];
                        var outp = new float[outPad];
                        long rowOfs = (long)y * texW * 4;
                        for (int x = 0; x < texW; x++)
                        {
                            SamplePyramid(asset, levels, texW, texH, x, y, latent);
                            Forward(w1, w2, w3, b1, b2, b3, kPad, hidden, outPad,
                                    latent, h1, h2, outp);

                            long o = rowOfs + (long)x * 4;
                            for (int c = 0; c < 3; c++)
                            {
                                int ch = channelBase + c;
                                rgba[o + c] = (ch < outCh) ? ToByte(outp[ch]) : (byte)0;
                            }
                            rgba[o + 3] = 255;
                        }
                    });
                    return rgba;
                }
            }
        }

        private struct WeightOffsets
        {
            public int W1, W2, W3, B1, B2, B3;
            public int W1Count, W2Count, W3Count;
        }

        // 与 ntc_format.weight_layout 逐字段一致: 每段 128 对齐
        private static WeightOffsets WeightLayout(int hidden, int kPad, int outPad)
        {
            var r = new WeightOffsets();
            r.W1 = 0;
            r.W2 = TtNtcAsset.AlignUp(r.W1 + kPad * hidden * 2, TtNtcAsset.WeightAlign);
            r.W3 = TtNtcAsset.AlignUp(r.W2 + hidden * hidden * 2, TtNtcAsset.WeightAlign);
            r.B1 = TtNtcAsset.AlignUp(r.W3 + hidden * outPad * 2, TtNtcAsset.WeightAlign);
            r.B2 = TtNtcAsset.AlignUp(r.B1 + hidden * 2, TtNtcAsset.WeightAlign);
            r.B3 = TtNtcAsset.AlignUp(r.B2 + hidden * 2, TtNtcAsset.WeightAlign);
            r.W1Count = kPad * hidden;
            r.W2Count = hidden * hidden;
            r.W3Count = hidden * outPad;
            return r;
        }

        private struct LevelInfo
        {
            public int Scale, Ch, Bytes, Offset;
            public int LatW, LatH, BlockW, PlaneBytes;
        }

        private static LevelInfo ReadLevel(TtNtcAsset asset, int index, int texW, int texH)
        {
            int baseOfs = (int)asset.LevelTableOff + index * TtNtcAsset.LevelEntryBytes;
            var lv = new LevelInfo
            {
                Scale = (int)BitConverter.ToUInt32(asset.Desc, baseOfs + 0),
                Ch = (int)BitConverter.ToUInt32(asset.Desc, baseOfs + 4),
                Bytes = (int)BitConverter.ToUInt32(asset.Desc, baseOfs + 8),
                Offset = (int)BitConverter.ToUInt32(asset.Desc, baseOfs + 12),
            };
            lv.LatW = Math.Max(1, texW / Math.Max(1, lv.Scale));
            lv.LatH = Math.Max(1, texH / Math.Max(1, lv.Scale));
            lv.BlockW = (lv.LatW + Bc4Block - 1) / Bc4Block;
            int blockH = (lv.LatH + Bc4Block - 1) / Bc4Block;
            lv.PlaneBytes = lv.BlockW * blockH * Bc4Bytes;
            return lv;
        }

        /// <summary>
        /// 把 RGBA8 数据建一张 transient 纹理并返回其 SRV。
        /// tex 必须由调用方持有(而不是只留 SRV): SRV 不拥有纹理, 包装器被 GC 掉就等于原地释放了 GPU 资源。
        /// </summary>
        public static unsafe TtSrView CreateSrvFromRgba(byte[] rgba, int width, int height, RName assetName, out TtTexture tex)
        {
            tex = null;
            if (rgba == null || width <= 0 || height <= 0)
                return null;
            if (rgba.LongLength < (long)width * height * 4)
                return null;

            var texDesc = new FTextureDesc();
            texDesc.SetDefault();
            texDesc.Width = (uint)width;
            texDesc.Height = (uint)height;
            texDesc.MipLevels = 1;
            texDesc.Format = EPixelFormat.PXF_R8G8B8A8_UNORM;

            var data = new FMappedSubResource();
            data.RowPitch = (uint)(width * 4);
            data.DepthPitch = data.RowPitch * (uint)height;
            texDesc.InitData = &data;

            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            fixed (byte* pData = &rgba[0])
            {
                data.pData = pData;
                tex = rc.CreateTexture(in texDesc);
            }
            if (tex == null)
                return null;
            tex.SetDebugName(assetName != null ? assetName.ToString() : "NtcCpuDecode");

            var srvDesc = new FSrvDesc();
            srvDesc.SetTexture2D();
            srvDesc.Type = ESrvType.ST_Texture2D;
            srvDesc.Format = texDesc.Format;
            srvDesc.Texture2D.MipLevels = texDesc.MipLevels;
            var srv = rc.CreateSRV(tex, in srvDesc);
            if (srv == null)
            {
                CoreSDK.DisposeObject(ref tex);
                return null;
            }
            srv.AssetName = assetName;
            // CreateSRV 不会填 PicDesc, 而 TtSrView.Width/Height/Format 优先读它;
            // 不填就只能回落到 native desc, 查看器的 ImageSize 也就拿不到可靠尺寸.
            var pic = new TtSrView.TtPicDesc();
            pic.Width = width;
            pic.Height = height;
            pic.MipLevel = 1;
            pic.Format = texDesc.Format;
            pic.CubeFaces = 1;
            srv.PicDesc = pic;
            return srv;
        }

        private static unsafe void FillHalves(byte* src, float[] dst)
        {
            // 调用方保证 src 起点 2 字节对齐(权重段都是 128 对齐的)
            var halves = (ushort*)src;
            for (int i = 0; i < dst.Length; i++)
                dst[i] = (float)BitConverter.UInt16BitsToHalf(halves[i]);
        }

        // ---- BC4 ----
        // 与 NtcCommon.cginc 的 NtcBc4Level 逐位一致: 插值在整数域做, 最后才 /255
        private static float Bc4Level(int e0, int e1, int i)
        {
            if (e0 > e1)
            {
                if (i == 0) return e0 / 255f;
                if (i == 1) return e1 / 255f;
                int v = ((8 - i) * e0 + (i - 1) * e1) / 7;
                return v / 255f;
            }
            if (i == 0) return e0 / 255f;
            if (i == 1) return e1 / 255f;
            if (i == 6) return 0f;
            if (i == 7) return 1f;
            int v2 = ((6 - i) * e0 + (i - 1) * e1) / 5;
            return v2 / 255f;
        }

        private static float DecodeBc4Texel(byte[] plane, int planeOfs, int blockW, int x, int y)
        {
            int blockIdx = (y / Bc4Block) * blockW + (x / Bc4Block);
            int ofs = planeOfs + blockIdx * Bc4Bytes;
            int e0 = plane[ofs];
            int e1 = plane[ofs + 1];
            int local = (y & 3) * 4 + (x & 3);
            ulong bits = 0;
            for (int b = 0; b < 6; b++)
                bits |= (ulong)plane[ofs + 2 + b] << (8 * b);
            int idx = (int)((bits >> (3 * local)) & 7UL);
            return Bc4Level(e0, e1, idx);
        }

        /// <summary>
        /// 金字塔采样: 每级先解 BC4 再双线性, 结果按级顺序拼接。
        /// 与 NtcCommon.cginc 的 NtcSampleLatent 同序: 像素中心先归一化, 再按 -0.5 对齐到 texel 中心。
        /// </summary>
        private static void SamplePyramid(TtNtcAsset asset, LevelInfo[] levels,
            int texW, int texH, int px, int py, float[] latent)
        {
            Array.Clear(latent, 0, latent.Length);
            int kPad = latent.Length;
            int latentCh = (int)asset.InCh / Math.Max(1, levels.Length);

            double u = (px + 0.5) / texW;
            double v = (py + 0.5) / texH;

            for (int li = 0; li < levels.Length; li++)
            {
                var lv = levels[li];
                double fx = u * lv.LatW - 0.5;
                double fy = v * lv.LatH - 0.5;

                int ix0 = (int)Math.Floor(fx);
                int iy0 = (int)Math.Floor(fy);
                double tx = fx - ix0;
                double ty = fy - iy0;

                int ix1 = ix0 + 1;
                int iy1 = iy0 + 1;
                ix0 = Math.Clamp(ix0, 0, lv.LatW - 1);
                iy0 = Math.Clamp(iy0, 0, lv.LatH - 1);
                ix1 = Math.Clamp(ix1, 0, lv.LatW - 1);
                iy1 = Math.Clamp(iy1, 0, lv.LatH - 1);

                for (int c = 0; c < latentCh; c++)
                {
                    int outIdx = li * latentCh + c;
                    if (outIdx >= kPad || c >= lv.Ch)
                        continue;
                    // Latent 数组是独立从 blob 里切出来的, 所以级内偏移从 0 起算, 不再加 LatentOffset
                    int planeOfs = lv.Offset + c * lv.PlaneBytes;
                    double v00 = DecodeBc4Texel(asset.Latent, planeOfs, lv.BlockW, ix0, iy0);
                    double v10 = DecodeBc4Texel(asset.Latent, planeOfs, lv.BlockW, ix1, iy0);
                    double v01 = DecodeBc4Texel(asset.Latent, planeOfs, lv.BlockW, ix0, iy1);
                    double v11 = DecodeBc4Texel(asset.Latent, planeOfs, lv.BlockW, ix1, iy1);
                    double top = v00 + (v10 - v00) * tx;
                    double bottom = v01 + (v11 - v01) * tx;
                    latent[outIdx] = (float)(top + (bottom - top) * ty);
                }
            }
        }

        private static float Act(float v)
        {
            // 与 train_ntc.py / NtcCommon.cginc 的 LeakyReLU(0.01) 一致
            return v >= 0f ? v : v * 0.01f;
        }

        /// <summary>三层 MLP: W 按 [k][n] 行主序存, 与训练脚本的 state_dict 布局一致。</summary>
        private static void Forward(float[] w1, float[] w2, float[] w3,
            float[] b1, float[] b2, float[] b3,
            int kPad, int hidden, int outPad,
            float[] latent, float[] h1, float[] h2, float[] outp)
        {
            for (int n = 0; n < hidden; n++)
            {
                float sum = b1[n];
                for (int k = 0; k < kPad; k++)
                    sum += latent[k] * w1[k * hidden + n];
                h1[n] = Act(sum);
            }
            for (int n = 0; n < hidden; n++)
            {
                float sum = b2[n];
                for (int k = 0; k < hidden; k++)
                    sum += h1[k] * w2[k * hidden + n];
                h2[n] = Act(sum);
            }
            for (int c = 0; c < outPad; c++)
            {
                float sum = b3[c];
                for (int k = 0; k < hidden; k++)
                    sum += h2[k] * w3[k * outPad + c];
                outp[c] = 1.0f / (1.0f + MathF.Exp(-sum));
            }
        }

        private static byte ToByte(float v)
        {
            float f = v * 255.0f + 0.5f;
            if (f <= 0)
                return 0;
            if (f >= 255)
                return 255;
            return (byte)f;
        }
    }
}
