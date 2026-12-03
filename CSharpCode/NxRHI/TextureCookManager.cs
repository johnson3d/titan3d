using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using EngineNS.IO;
using StbImageSharp;
using System;
using System.IO;

namespace EngineNS.NxRHI
{
    /// <summary>
    /// Static manager for cooked texture cache under Cache/CookedAssets/texture/.
    /// Each platform produces its own file: {GUID}.dxt, {GUID}.astc, {GUID}.etc2
    /// so switching preview platform doesn't invalidate existing cooked data.
    /// New .srv files store only raw source data ("RawSource" node).
    /// This manager handles cooking (BC/ASTC/ETC2 compression) on demand
    /// and provides the loading path for GetTexture.
    /// </summary>
    public static class TtTextureCookManager
    {
        private const string RawSourceNodeName = "RawSource";
        private const string CookedTimestampAttr = "SourceTimestamp";
        private const string CookedFingerprintAttr = "CookFingerprint";
        private const string TextureSubDir = "texture";

        /// <summary>
        /// cook 规则的版本号。SelectDxtFormat / SelectEtc2Format / SelectAstcFormat 的选择规则
        /// 有改动时必须 +1, 否则同扩展名下的旧 cooked 会被继续当作有效缓存 (文件没改, 时间戳没变),
        /// 表现为「改了配置但没生效」。
        /// </summary>
        private const int CookRuleVersion = 2;

        #region Path & Validation

        /// <summary>
        /// Get the platform-specific file extension for cooked textures.
        /// </summary>
        private static string GetPlatformExtension()
        {
            var config = TtEngine.Instance.GfxDevice.Config;
            switch (config.TextureAssetCompressType)
            {
                case Graphics.Pipeline.TtGfxDeviceConfig.ETextureAssetCompressType.DXT:
                    return ".dxt";
                case Graphics.Pipeline.TtGfxDeviceConfig.ETextureAssetCompressType.ASTC:
                    return ".astc";
                case Graphics.Pipeline.TtGfxDeviceConfig.ETextureAssetCompressType.ETC2:
                    return ".etc2";
                default:
                    return ".raw";
            }
        }

        /// <summary>
        /// Get the cooked texture directory path (Cache/cookedassets/texture/).
        /// </summary>
        private static string GetCookedTextureDir()
        {
            var cacheRoot = TtEngine.Instance.FileManager.GetPath(
                TtFileManager.ERootDir.Cache, TtFileManager.ESystemDir.CookedAssets);
            return cacheRoot + TextureSubDir + "/";
        }

        /// <summary>
        /// Get the cooked cache file path for a given asset GUID and current platform.
        /// Example: Cache/cookedassets/texture/a1b2c3d4e5f6...{32hex}.dxt
        /// </summary>
        public static string GetCookedPath(Guid assetId)
        {
            return GetCookedTextureDir() + assetId.ToString("N") + GetPlatformExtension();
        }

        /// <summary>
        /// Read back the .srv Desc and summarize it, for auditing what the migration preserved
        /// (original pixel format / bit depth are what the re-compress decision is based on).
        /// </summary>
        public static string DescribeSourceDesc(RName srvAsset)
        {
            if (srvAsset == null || !TtFileManager.FileExists(srvAsset.Address))
                return null;

            using (var xnd = TtXndHolder.LoadXnd(srvAsset.Address))
            {
                if (xnd == null)
                    return null;
                var desc = TtTextureHelper.LoadPictureDesc(xnd.RootNode);
                if (desc == null)
                    return "no Desc";
                return $"Format={desc.Format} Compress={desc.CompressFormat} {desc.Width}x{desc.Height} mips={desc.MipLevel} " +
                       $"bits={desc.BitNumRed}/{desc.BitNumGreen}/{desc.BitNumBlue}/{desc.BitNumAlpha} " +
                       $"normal={desc.IsNormal} hdr={desc.IsHdr()} raw={HasRawSource(xnd.RootNode)}";
            }
        }

        /// <summary>
        /// Read back the cooked file's Desc and summarize it, for migration/verification reporting.
        /// Returns null when the cooked file is missing or unreadable.
        /// </summary>
        public static string DescribeCooked(RName srvAsset)
        {
            var cookedPath = GetCookedPath(srvAsset);
            if (cookedPath == null || !TtFileManager.FileExists(cookedPath))
                return null;

            using (var xnd = TtXndHolder.LoadXnd(cookedPath))
            {
                if (xnd == null)
                    return null;
                var desc = TtTextureHelper.LoadPictureDesc(xnd.RootNode);
                if (desc == null)
                    return null;
                return $"{desc.CompressFormat} {desc.Width}x{desc.Height} mips={desc.MipLevel} {new FileInfo(cookedPath).Length}B";
            }
        }

        /// <summary>
        /// Get the cooked cache file path for a given RName asset.
        /// </summary>
        public static string GetCookedPath(RName assetName)
        {
            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(assetName) as TtSrViewAMeta;
            if (ameta == null)
                return null;
            return GetCookedPath(ameta.AssetId);
        }

        /// <summary>
        /// Check if a valid cooked cache exists for the given .srv asset (current platform).
        /// Validates source timestamp to detect stale cache.
        /// </summary>
        public static bool IsCookValid(RName srvAsset)
        {
            var cookedPath = GetCookedPath(srvAsset);
            if (cookedPath == null || !TtFileManager.FileExists(cookedPath))
                return false;

            long srvTimestamp = GetSourceTimestamp(srvAsset.Address);

            using (var xnd = TtXndHolder.LoadXnd(cookedPath))
            {
                if (xnd == null)
                    return false;

                var tsAttr = xnd.RootNode.TryGetAttribute(CookedTimestampAttr);
                if (!tsAttr.IsValidPointer)
                    return false;
                long cachedTimestamp;
                using (var ar = tsAttr.GetReader(null))
                {
                    ar.Read(out cachedTimestamp);
                }
                if (cachedTimestamp != srvTimestamp)
                    return false;

                // 同一平台内改压缩规则不会改文件扩展名, 只能靠指纹失效;
                // 没有指纹的旧 cooked 一律当作过期(重建一次即可)。
                var fpAttr = xnd.RootNode.TryGetAttribute(CookedFingerprintAttr);
                if (!fpAttr.IsValidPointer)
                    return false;
                string cachedFingerprint;
                using (var ar = fpAttr.GetReader(null))
                {
                    ar.Read(out cachedFingerprint);
                }
                if (cachedFingerprint != ComputeFingerprint())
                    return false;
            }

            return true;
        }

        /// <summary>
        /// cooked 缓存的有效性指纹: 平台压缩类型 + 规则版本。
        /// 扩展名已经区分了平台 (dxt/astc/etc2 各一个文件), 指纹额外覆盖「同平台内改档位」。
        /// </summary>
        private static string ComputeFingerprint()
        {
            var config = TtEngine.Instance.GfxDevice == null ? null : TtEngine.Instance.GfxDevice.Config;
            if (config == null)
                return "unknown#" + CookRuleVersion;
            return config.TextureAssetCompressType + "#" + CookRuleVersion;
        }

        /// <summary>
        /// Check if the XND root node contains the new "RawSource" node (new format .srv).
        /// If not, this is an old-format .srv and should use legacy loading.
        /// </summary>
        public static bool HasRawSource(IO.TtXndNode rootNode)
        {
            var rawNode = rootNode.TryGetChildNode(RawSourceNodeName);
            return rawNode.IsValidPointer;
        }

        /// <summary>
        /// 补回不落在 FPictureDesc 里的语义 (IsNormal / 单通道)。
        /// Desc 只序列化 Format+CompressFormat+位宽, IsNormal 是 TtPicDesc 的 C# 属性、写入即丢,
        /// 所以每次 cook 都必须从 Desc 记录的原始像素/压缩格式反推一次;
        /// 否则法线贴图会被 SelectDxtFormat 当成普通图压成 BC1, 精度直接崩掉。
        /// </summary>
        public static void NormalizeLegacyDesc(TtSrView.TtPicDesc desc)
        {
            if (desc == null)
                return;

            // 老资产的 Format 可能是 UNKNOWN, 但 CompressFormat 还留着选型结果, 两者都当作依据
            if (desc.Format == EPixelFormat.PXF_BC5_UNORM ||
                desc.Format == EPixelFormat.PXF_BC5_SNORM ||
                desc.Format == EPixelFormat.PXF_BC5_TYPELESS ||
                desc.CompressFormat == ETextureCompressFormat.TCF_BC5)
            {
                desc.IsNormal = true;
            }

            // BC4 只存 R 通道, 不能被当成 RGBA 三通道去选格式
            if (desc.Format == EPixelFormat.PXF_BC4_UNORM ||
                desc.Format == EPixelFormat.PXF_BC4_SNORM ||
                desc.Format == EPixelFormat.PXF_BC4_TYPELESS ||
                desc.CompressFormat == ETextureCompressFormat.TCF_BC4)
            {
                desc.BitNumGreen = 0;
                desc.BitNumBlue = 0;
                desc.BitNumAlpha = 0;
            }
        }

        #endregion

        #region Cook

        /// <summary>
        /// Cook a texture asset: read raw source from .srv, compress per current platform config,
        /// and save to platform-specific cooked file.
        /// </summary>
        public static bool Cook(RName srvAsset)
        {
            var cookedPath = GetCookedPath(srvAsset);
            if (cookedPath == null)
                return false;

            TtSrView.TtPicDesc desc = null;
            bool isHdr = false;
            TtMemImage ldrImage = null;
            ImageResultFloat hdrImage = null;

            // Load raw source from .srv
            using (var xnd = TtXndHolder.LoadXnd(srvAsset.Address))
            {
                if (xnd == null)
                    return false;

                desc = TtTextureHelper.LoadPictureDesc(xnd.RootNode);
                if (desc == null)
                    return false;

                // IsNormal 等 C# 侧语义不随 Desc 落地, 读回后必须重新推导, 否则法线会掉成 BC1
                NormalizeLegacyDesc(desc);

                var rawNode = xnd.RootNode.TryGetChildNode(RawSourceNodeName);
                if (!rawNode.IsValidPointer)
                    return false;

                isHdr = desc.IsHdr();

                if (isHdr)
                {
                    hdrImage = LoadHdrFromRawNode(rawNode);
                    if (hdrImage == null)
                        return false;
                }
                else
                {
                    ldrImage = LoadLdrFromRawNode(rawNode);
                    if (ldrImage == null)
                        return false;
                }
            }

            // Determine compression format
            desc.CompressFormat = TtSrView.SelectCompressFormat(desc);

            // Ensure output directory exists
            TtFileManager.SureDirectory(GetCookedTextureDir());

            // Write cooked data
            using (var xnd = new TtXndHolder("CookedTexture", 0, 0))
            {
                if (isHdr)
                {
                    TtSrView.CookTextureTo(srvAsset, xnd.RootNode.mCoreObject, hdrImage, desc);
                }
                else
                {
                    TtSrView.CookTextureTo(srvAsset, xnd.RootNode.mCoreObject, ldrImage, desc);
                }

                // Write source timestamp for cache invalidation
                long srvTimestamp = GetSourceTimestamp(srvAsset.Address);
                var tsAttr = xnd.RootNode.mCoreObject.GetOrAddAttribute(CookedTimestampAttr, 0, 0, true);
                using (var aw = tsAttr.GetWriter(8))
                {
                    aw.Write(srvTimestamp);
                }

                // 记录 cook 指纹, 同平台内改压缩规则时靠它失效 (见 CookRuleVersion)
                var fpAttr = xnd.RootNode.mCoreObject.GetOrAddAttribute(CookedFingerprintAttr, 0, 0, true);
                using (var aw = fpAttr.GetWriter(128))
                {
                    aw.Write(ComputeFingerprint());
                }

                xnd.SaveXnd(cookedPath);
            }

            return true;
        }

        /// <summary>
        /// Async version of Cook for background processing.
        /// </summary>
        public static async Thread.Async.TtTask<bool> CookAsync(RName srvAsset)
        {
            return await TtEngine.Instance.EventPoster.Post((state) =>
            {
                return Cook(srvAsset);
            }, Thread.Async.EAsyncTarget.AsyncIO);
        }

        #endregion

        #region Load

        /// <summary>
        /// Load a GPU texture from the cooked file. Uses the same loading path
        /// as LoadTexture2DMipLevel but from the cooked XND.
        /// </summary>
        public static unsafe TtTexture LoadFromCooked(RName srvAsset, int mipLevel, out TtSrView.TtPicDesc outDesc)
        {
            outDesc = null;
            var cookedPath = GetCookedPath(srvAsset);
            if (cookedPath == null || !TtFileManager.FileExists(cookedPath))
                return null;

            using (var xnd = TtXndHolder.LoadXnd(cookedPath))
            {
                if (xnd == null)
                    return null;

                outDesc = TtTextureHelper.LoadPictureDesc(xnd.RootNode);
                if (outDesc == null)
                    return null;

                if (mipLevel == -1 || mipLevel > outDesc.MipLevel)
                    mipLevel = outDesc.MipLevel;

                return TtSrView.LoadTexture2DMipLevel(srvAsset, xnd.RootNode, outDesc, mipLevel, null);
            }
        }

        /// <summary>
        /// Full load path for new-format .srv: check cache → cook if needed → load from cache.
        /// Returns the created TtTexture, or null on failure.
        /// </summary>
        public static unsafe TtTexture LoadOrCook(RName srvAsset, IO.TtXndNode srvRootNode, int mipLevel, out TtSrView.TtPicDesc outDesc)
        {
            outDesc = null;

            // Try loading from existing valid cache
            if (IsCookValid(srvAsset))
            {
                var tex = LoadFromCooked(srvAsset, mipLevel, out outDesc);
                if (tex != null)
                    return tex;
            }

            // Cache miss or invalid — cook now (synchronous on first load)
            if (!Cook(srvAsset))
                return null;

            return LoadFromCooked(srvAsset, mipLevel, out outDesc);
        }

        #endregion

        #region Raw Source I/O

        /// <summary>
        /// Save raw LDR image data to the "RawSource" node in a .srv XND (native node).
        /// Stores as PNG-encoded bytes for lossless compression.
        /// </summary>
        public static unsafe void SaveLdrToRawNode(EngineNS.XndNode parentNode, TtMemImage image)
        {
            var rawNode = parentNode.GetOrAddNode(RawSourceNodeName, 0, 0, true);

            // Store format indicator
            var fmtAttr = rawNode.GetOrAddAttribute("Format", 0, 0, true);
            using (var aw = fmtAttr.GetWriter(8))
            {
                aw.Write("LDR");
            }

            // Store as PNG bytes (lossless, good compression)
            using (var memStream = new MemoryStream())
            {
                // WritePng 的 components 必须与 Data 的真实通道数一致, 否则长度校验直接抛异常;
                // 而灰度 / 灰度+alpha 的源图在 cook 侧要的是 RGB(A), 这里一并展开。
                var pixels = image.Data;
                StbImageWriteSharp.ColorComponents comp;
                switch (image.Comp)
                {
                    case ColorComponents.RedGreenBlueAlpha:
                        comp = StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha;
                        break;
                    case ColorComponents.RedGreenBlue:
                        comp = StbImageWriteSharp.ColorComponents.RedGreenBlue;
                        break;
                    case ColorComponents.GreyAlpha:
                        {
                            var count = image.Width * image.Height;
                            pixels = new byte[count * 4];
                            for (int i = 0; i < count; i++)
                            {
                                var g = image.Data[i * 2];
                                pixels[i * 4] = g;
                                pixels[i * 4 + 1] = g;
                                pixels[i * 4 + 2] = g;
                                pixels[i * 4 + 3] = image.Data[i * 2 + 1];
                            }
                            comp = StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha;
                            break;
                        }
                    default:
                        {
                            var count = image.Width * image.Height;
                            pixels = new byte[count * 3];
                            for (int i = 0; i < count; i++)
                            {
                                var g = image.Data[i];
                                pixels[i * 3] = g;
                                pixels[i * 3 + 1] = g;
                                pixels[i * 3 + 2] = g;
                            }
                            comp = StbImageWriteSharp.ColorComponents.RedGreenBlue;
                            break;
                        }
                }
                var writer = new StbImageWriteSharp.ImageWriter();
                writer.WritePng(pixels, image.Width, image.Height, comp, memStream);
                var pngData = memStream.ToArray();

                var dataAttr = rawNode.GetOrAddAttribute("Data", 0, 0, true);
                using (var aw = dataAttr.GetWriter((ulong)pngData.Length))
                {
                    aw.WriteNoSize(pngData, pngData.Length);
                }

                // Store dimensions for quick access without decoding
                var dimAttr = rawNode.GetOrAddAttribute("Dimensions", 0, 0, true);
                using (var aw = dimAttr.GetWriter(16))
                {
                    aw.Write(image.Width);
                    aw.Write(image.Height);
                    aw.Write((int)comp);   // 写实际落盘的通道数, 不是解码时的 Comp
                }
            }
        }

        /// <summary>
        /// Save raw HDR image data to the "RawSource" node in a .srv XND (native node).
        /// Stores as HDR-encoded bytes.
        /// </summary>
        public static unsafe void SaveHdrToRawNode(EngineNS.XndNode parentNode, ImageResultFloat image)
        {
            var rawNode = parentNode.GetOrAddNode(RawSourceNodeName, 0, 0, true);

            // Store format indicator
            var fmtAttr = rawNode.GetOrAddAttribute("Format", 0, 0, true);
            using (var aw = fmtAttr.GetWriter(8))
            {
                aw.Write("HDR");
            }

            // Store as HDR bytes
            using (var memStream = new MemoryStream())
            {
                var writer = new StbImageWriteSharp.ImageWriter();
                var writeComp = Bricks.ImageDecoder.UStbImageUtility.ConvertColorComponent(image.Comp);
                fixed (void* ptr = image.Data)
                {
                    writer.WriteHdr(ptr, image.Width, image.Height, writeComp, memStream);
                }
                var hdrData = memStream.ToArray();

                var dataAttr = rawNode.GetOrAddAttribute("Data", 0, 0, true);
                using (var aw = dataAttr.GetWriter((ulong)hdrData.Length))
                {
                    aw.WriteNoSize(hdrData, hdrData.Length);
                }
            }

            // Store dimensions
            var dimAttr = rawNode.GetOrAddAttribute("Dimensions", 0, 0, true);
            using (var aw = dimAttr.GetWriter(16))
            {
                aw.Write(image.Width);
                aw.Write(image.Height);
                aw.Write((int)image.Comp);
            }
        }

        /// <summary>
        /// Save raw EXR data (original file bytes) to the "RawSource" node (native node).
        /// </summary>
        public static unsafe void SaveExrToRawNode(EngineNS.XndNode parentNode, byte[] exrFileBytes, int width, int height)
        {
            var rawNode = parentNode.GetOrAddNode(RawSourceNodeName, 0, 0, true);

            var fmtAttr = rawNode.GetOrAddAttribute("Format", 0, 0, true);
            using (var aw = fmtAttr.GetWriter(8))
            {
                aw.Write("EXR");
            }

            var dataAttr = rawNode.GetOrAddAttribute("Data", 0, 0, true);
            using (var aw = dataAttr.GetWriter((ulong)exrFileBytes.Length))
            {
                aw.WriteNoSize(exrFileBytes, exrFileBytes.Length);
            }

            var dimAttr = rawNode.GetOrAddAttribute("Dimensions", 0, 0, true);
            using (var aw = dimAttr.GetWriter(16))
            {
                aw.Write(width);
                aw.Write(height);
                aw.Write(4); // RGBA
            }
        }

        /// <summary>
        /// Load LDR image from a RawSource XndNode (native).
        /// </summary>
        public static unsafe TtMemImage LoadLdrFromRawNode(EngineNS.XndNode rawNode)
        {
            var dataAttr = new EngineNS.XndAttribute(rawNode.TryGetAttribute("Data"));
            if (!dataAttr.IsValidPointer)
                return null;

            byte[] pngData;
            using (var ar = dataAttr.GetReader(null))
            {
                ar.ReadNoSize(out pngData, (int)dataAttr.GetReaderLength());
            }

            using (var memStream = new MemoryStream(pngData))
            {
                return TtMemImage.FromStream(memStream, ColorComponents.Default);
            }
        }

        /// <summary>
        /// Load HDR image from a RawSource XndNode (native).
        /// </summary>
        public static unsafe ImageResultFloat LoadHdrFromRawNode(EngineNS.XndNode rawNode)
        {
            var fmtAttr = new EngineNS.XndAttribute(rawNode.TryGetAttribute("Format"));
            if (!fmtAttr.IsValidPointer)
                return null;

            string format;
            using (var ar = fmtAttr.GetReader(null))
            {
                ar.Read(out format);
            }

            var dataAttr = new EngineNS.XndAttribute(rawNode.TryGetAttribute("Data"));
            if (!dataAttr.IsValidPointer)
                return null;

            byte[] data;
            using (var ar = dataAttr.GetReader(null))
            {
                ar.ReadNoSize(out data, (int)dataAttr.GetReaderLength());
            }

            if (format == "HDR")
            {
                using (var memStream = new MemoryStream(data))
                {
                    return ImageResultFloat.FromStream(memStream, ColorComponents.RedGreenBlueAlpha);
                }
            }
            else if (format == "EXR")
            {
                using (var memStream = new MemoryStream(data))
                {
                    var exrFile = new Jither.OpenEXR.EXRFile(memStream);
                    return TtSrView.LoadExrToImageFloat(exrFile);
                }
            }

            return null;
        }

        #endregion

        #region Helpers

        private static long GetSourceTimestamp(string filePath)
        {
            if (!File.Exists(filePath))
                return 0;
            return File.GetLastWriteTimeUtc(filePath).Ticks;
        }

        #endregion
    }
}
