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
    ///   1. latent 双线性(uv 取像素中心, 与 shader 的 NtcSampleLatent 同一套坐标约定)
    ///   2. 三层 16x16 全连接, 前两层 ReLU, 输出层 sigmoid, 只取前 3 通道当 RGB
    ///   3. 输出值本来就与 .srv 同在 sRGB 编码域, 直接 *255 落成 UNORM, 不做任何 gamma 转换
    /// </summary>
    public static class TtNtcCpuDecoder
    {
        private const int K = TtNtcAsset.KPadded;      // 16
        private const int Hidden = TtNtcAsset.Hidden;  // 16
        private const int OutCh = TtNtcAsset.OutCh;    // 3
        private const int W1Count = K * K;
        private const int W2Count = Hidden * K;
        // 输出层也是 16 宽([hidden][16]), 只用前 3 列, 行距必须是 K 而不是 OutCh
        private const int W3Count = K * K;

        /// <summary>
        /// 解出整张纹理的 RGBA8 数据, 行主序, 每像素 4 字节。尺寸取自资产头里的 texW/texH。
        /// </summary>
        public static byte[] DecodeRgba8(TtNtcAsset asset)
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset));
            int texW = (int)asset.TexW;
            int texH = (int)asset.TexH;
            int latW = (int)asset.LatW;
            int latH = (int)asset.LatH;
            int latCh = (int)asset.LatentCh;
            if (texW <= 0 || texH <= 0 || latW <= 0 || latH <= 0 || latCh <= 0)
                throw new InvalidOperationException($"NTC 尺寸非法: tex={texW}x{texH} latent={latW}x{latH}x{latCh}");
            if (asset.Latent == null || asset.Weights == null)
                throw new InvalidOperationException("NTC 资产数据不完整");

            unsafe
            {
                // 权重/潜码先摊平成 float: 解码内核里只做乘法, 不能每像素再转一次 half
                var lat = new float[asset.Latent.Length];
                for (int i = 0; i < lat.Length; i++)
                    lat[i] = (float)BitConverter.UInt16BitsToHalf(asset.Latent[i]);

                fixed (ushort* pW = asset.Weights)
                {
                    var w1 = new float[W1Count];
                    var w2 = new float[W2Count];
                    var w3 = new float[W3Count];
                    var b1 = new float[K];
                    var b2 = new float[Hidden];
                    var b3 = new float[OutCh];
                    FillHalves(pW + TtNtcAsset.WeightW1 / 2, w1);
                    FillHalves(pW + TtNtcAsset.WeightW2 / 2, w2);
                    FillHalves(pW + TtNtcAsset.WeightW3 / 2, w3);
                    FillHalves(pW + TtNtcAsset.WeightB1 / 2, b1);
                    FillHalves(pW + TtNtcAsset.WeightB2 / 2, b2);
                    FillHalves(pW + TtNtcAsset.WeightB3 / 2, b3);

                    var rgba = new byte[(long)texW * texH * 4];
                    // 每行独立, 按行并行: 像素之间没有依赖, 权重只读
                    Parallel.For(0, texH, y =>
                    {
                        float* latent = stackalloc float[K];
                        float* h1 = stackalloc float[Hidden];
                        float* h2 = stackalloc float[Hidden];
                        float* outp = stackalloc float[OutCh];

                        long rowOfs = (long)y * texW * 4;
                        for (int x = 0; x < texW; x++)
                        {
                            SampleLatent(lat, texW, texH, latW, latH, latCh, x, y, latent);
                            Forward(w1, w2, w3, b1, b2, b3, latent, h1, h2, outp);

                            long o = rowOfs + (long)x * 4;
                            rgba[o + 0] = ToByte(outp[0]);
                            rgba[o + 1] = ToByte(outp[1]);
                            rgba[o + 2] = ToByte(outp[2]);
                            rgba[o + 3] = 255;
                        }
                    });
                    return rgba;
                }
            }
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

        private static unsafe void FillHalves(ushort* src, float[] dst)
        {
            for (int i = 0; i < dst.Length; i++)
                dst[i] = (float)BitConverter.UInt16BitsToHalf(src[i]);
        }

        /// <summary>与 NtcCommon.cginc 的 NtcSampleLatent 同序: 像素中心先归一化, 再按 -0.5 对齐到 texel 中心。</summary>
        private static unsafe void SampleLatent(float[] lat, int texW, int texH, int latW, int latH, int latCh,
            int px, int py, float* result)
        {
            double u = (px + 0.5) / texW;
            double v = (py + 0.5) / texH;
            double fx = u * latW - 0.5;
            double fy = v * latH - 0.5;

            int ix0 = (int)Math.Floor(fx);
            int iy0 = (int)Math.Floor(fy);
            double tx = fx - ix0;
            double ty = fy - iy0;

            int ix1 = ix0 + 1;
            int iy1 = iy0 + 1;
            ix0 = Math.Clamp(ix0, 0, latW - 1);
            iy0 = Math.Clamp(iy0, 0, latH - 1);
            ix1 = Math.Clamp(ix1, 0, latW - 1);
            iy1 = Math.Clamp(iy1, 0, latH - 1);

            int i00 = (iy0 * latW + ix0) * latCh;
            int i10 = (iy0 * latW + ix1) * latCh;
            int i01 = (iy1 * latW + ix0) * latCh;
            int i11 = (iy1 * latW + ix1) * latCh;

            for (int c = 0; c < K; c++)
            {
                // latent_ch 之外的通道在训练里就是 0, 不用采样
                if (c >= latCh)
                {
                    result[c] = 0;
                    continue;
                }
                double v00 = lat[i00 + c];
                double v10 = lat[i10 + c];
                double v01 = lat[i01 + c];
                double v11 = lat[i11 + c];
                double top = v00 + (v10 - v00) * tx;
                double bottom = v01 + (v11 - v01) * tx;
                result[c] = (float)(top + (bottom - top) * ty);
            }
        }

        /// <summary>三层 MLP: W 按 [k][n] 行主序存, 与训练脚本的 state_dict 布局一致。</summary>
        private static unsafe void Forward(float[] w1, float[] w2, float[] w3,
            float[] b1, float[] b2, float[] b3, float* latent, float* h1, float* h2, float* outp)
        {
            for (int n = 0; n < Hidden; n++)
            {
                float sum = b1[n];
                for (int k = 0; k < K; k++)
                    sum += latent[k] * w1[k * Hidden + n];
                h1[n] = sum > 0 ? sum : 0;
            }
            for (int n = 0; n < Hidden; n++)
            {
                float sum = b2[n];
                for (int k = 0; k < Hidden; k++)
                    sum += h1[k] * w2[k * Hidden + n];
                h2[n] = sum > 0 ? sum : 0;
            }
            for (int c = 0; c < OutCh; c++)
            {
                float sum = b3[c];
                for (int k = 0; k < Hidden; k++)
                    sum += h2[k] * w3[k * K + c];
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