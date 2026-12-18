using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace EngineNS.Bricks.Bake
{
    /// <summary>
    /// lightmap 出图工具（纯 C#，不依赖引擎运行时）：
    /// float 辐照度 → RGB8 像素（视图转换：漫反射 radiance = E/π * Exposure，再做 sRGB 伽马 1/2.2 编码）→ 最小 PNG 编码器。
    /// </summary>
    public static class BakerLightmapImage
    {
        public const float DefaultExposure = 1.0f;
        public const float DisplayGamma = 2.2f;

        static readonly uint[] sCrcTable = BuildCrcTable();

        /// <summary>把 texel 辐照度写入 W*H*3 的 RGB8 缓冲（未覆盖 texel 保持黑色背景）。</summary>
        public static byte[] BuildRgb8(BakerLightmapDesc desc, IReadOnlyList<BakerLightmapIrradiance> irradiances, float exposure = DefaultExposure)
        {
            if (desc == null)
                throw new ArgumentNullException(nameof(desc));
            if (irradiances == null)
                throw new ArgumentNullException(nameof(irradiances));
            desc.Validate();
            if (float.IsNaN(exposure) || float.IsInfinity(exposure) || exposure < 0.0f)
                throw new ArgumentOutOfRangeException(nameof(exposure), $"Invalid exposure {exposure}");

            var rgb = new byte[checked((int)(desc.Width * desc.Height * 3))];
            float invPi = 1.0f / (float)Math.PI;
            float scale = invPi * exposure;
            float invGamma = 1.0f / DisplayGamma;
            for (int i = 0; i < irradiances.Count; i++)
            {
                var ir = irradiances[i];
                if (ir.X >= desc.Width || ir.Y >= desc.Height)
                    continue;
                int offset = ((int)ir.Y * (int)desc.Width + (int)ir.X) * 3;
                rgb[offset] = EncodeChannel(ir.Irradiance.X, scale, invGamma);
                rgb[offset + 1] = EncodeChannel(ir.Irradiance.Y, scale, invGamma);
                rgb[offset + 2] = EncodeChannel(ir.Irradiance.Z, scale, invGamma);
            }
            return rgb;
        }

        static byte EncodeChannel(float irradiance, float scale, float invGamma)
        {
            if (float.IsNaN(irradiance) || float.IsInfinity(irradiance))
                return 0; // 非有限输入视为无效数据
            float radiance = irradiance * scale;
            if (!(radiance > 0.0f))
                return 0; // 0 / 负数 / NaN 一律输出黑色
            if (radiance >= 1.0f)
                return 255;
            float srgb = (float)Math.Pow(radiance, invGamma);
            int v = (int)(srgb * 255.0f + 0.5f);
            if (v <= 0)
                return 0;
            if (v >= 255)
                return 255;
            return (byte)v;
        }

        /// <summary>把 RGB8 像素编码为 PNG（8bit、color type 2、filter 0、zlib 压缩 IDAT）。</summary>
        public static byte[] EncodeRgb8Png(uint width, uint height, byte[] rgb)
        {
            if (width == 0 || height == 0)
                throw new ArgumentException($"Invalid PNG size {width}x{height}");
            if (rgb == null)
                throw new ArgumentNullException(nameof(rgb));
            if (width > int.MaxValue / 3 || height > int.MaxValue / (int)(width * 3 + 1))
                throw new ArgumentException($"PNG size {width}x{height} too large");
            int rowBytes = (int)width * 3;
            int expected = rowBytes * (int)height;
            if (rgb.Length != expected)
                throw new ArgumentException($"RGB buffer length {rgb.Length} != {expected}");

            var raw = new byte[(rowBytes + 1) * (int)height];
            for (int y = 0; y < (int)height; y++)
            {
                int dst = y * (rowBytes + 1);
                raw[dst] = 0; // filter type 0 (None)
                Buffer.BlockCopy(rgb, y * rowBytes, raw, dst + 1, rowBytes);
            }

            byte[] idat;
            using (var compressed = new MemoryStream())
            {
                using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true))
                {
                    z.Write(raw, 0, raw.Length);
                }
                idat = compressed.ToArray();
            }

            using (var ms = new MemoryStream())
            {
                ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);

                var ihdr = new byte[13];
                WriteBigEndian(ihdr, 0, width);
                WriteBigEndian(ihdr, 4, height);
                ihdr[8] = 8;  // bit depth
                ihdr[9] = 2;  // color type: truecolor RGB
                ihdr[10] = 0; // compression
                ihdr[11] = 0; // filter
                ihdr[12] = 0; // interlace
                WriteChunk(ms, "IHDR", ihdr, 0, ihdr.Length);
                WriteChunk(ms, "IDAT", idat, 0, idat.Length);
                WriteChunk(ms, "IEND", Array.Empty<byte>(), 0, 0);
                return ms.ToArray();
            }
        }

        /// <summary>把 RGB8 像素写为 PNG 文件（自动创建父目录）。</summary>
        public static void SaveRgb8Png(string path, uint width, uint height, byte[] rgb)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("PNG path is empty", nameof(path));
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(full, EncodeRgb8Png(width, height, rgb));
        }

        static void WriteChunk(Stream stream, string type, byte[] data, int offset, int count)
        {
            WriteBigEndian(stream, (uint)count);
            var typeBytes = Encoding.ASCII.GetBytes(type);
            stream.Write(typeBytes, 0, 4);
            if (count > 0)
                stream.Write(data, offset, count);
            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc(crc, typeBytes, 0, 4);
            if (count > 0)
                crc = UpdateCrc(crc, data, offset, count);
            WriteBigEndian(stream, crc ^ 0xFFFFFFFFu);
        }

        static void WriteBigEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        static void WriteBigEndian(Stream stream, uint value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        static uint UpdateCrc(uint crc, byte[] data, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                crc = sCrcTable[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
