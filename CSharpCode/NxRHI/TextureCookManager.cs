using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using EngineNS.IO;
using StbImageSharp;
using System;
using System.Collections.Generic;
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
        private const string SvtileSubDir = "svtile";

        /// <summary>
        /// .svtile 默认切片参数: 128 载荷 + 4 texel border = 136 边长, BC 下 136/4=34 块对齐。
        /// </summary>
        public const uint DefaultSvtileSize = 128;
        public const uint DefaultSvtileBorder = 4;

        /// <summary>
        /// cook 规则的版本号。SelectDxtFormat / SelectEtc2Format / SelectAstcFormat 的选择规则
        /// 有改动时必须 +1, 否则同扩展名下的旧 cooked 会被继续当作有效缓存 (文件没改, 时间戳没变),
        /// 表现为「改了配置但没生效」。
        /// </summary>
        private const int CookRuleVersion = 3;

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
        /// .svtile 目录 (Cache/cookedassets/svtile/)。与 .dxt 同目录层级但独立子目录:
        /// .dxt 是整文件 XND 读, .svtile 需要按页 seek, 两者不能混。
        /// </summary>
        public static string GetCookedSvtileDir()
        {
            var cacheRoot = TtEngine.Instance.FileManager.GetPath(
                TtFileManager.ERootDir.Cache, TtFileManager.ESystemDir.CookedAssets);
            return cacheRoot + SvtileSubDir + "/";
        }

        /// <summary>
        /// 某资产的 .svtile 路径。切片参数不进文件名 (同一资产只保留一份当前参数的切片),
        /// 参数变化靠 IsSvtileValid 比对头字段失效重建。
        /// </summary>
        public static string GetCookedSvtilePath(Guid assetId)
        {
            return GetCookedSvtileDir() + assetId.ToString("N") + ".svtile";
        }

        public static string GetCookedSvtilePath(RName assetName)
        {
            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(assetName) as TtSrViewAMeta;
            if (ameta == null)
                return null;
            return GetCookedSvtilePath(ameta.AssetId);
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
                var exrInfo = DescribeEmbeddedExr(xnd.RootNode);
                return $"Format={desc.Format} Compress={desc.CompressFormat} {desc.Width}x{desc.Height} mips={desc.MipLevel} " +
                       $"bits={desc.BitNumRed}/{desc.BitNumGreen}/{desc.BitNumBlue}/{desc.BitNumAlpha} " +
                       $"normal={desc.IsNormal} hdr={desc.IsHdr()} raw={HasRawSource(xnd.RootNode)}" +
                       (exrInfo == null ? "" : $" exr={exrInfo}");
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
        /// legacy .srv 是否只把浮点像素存在 ExrMips/ExrMip{n} 里。
        /// 这类资产运行时直接读 .srv 上传原始浮点 (见 TtSrView.LoadExrTexture2DMipLevel),
        /// 不读 cooked; 再降一次压缩只会掉精度, 所以 cook 侧按“无需缓存”跳过。
        /// </summary>
        public static bool HasLegacyExrMips(IO.TtXndNode rootNode)
        {
            return rootNode != null && rootNode.TryGetChildNode("ExrMips").IsValidPointer;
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

        #region Svtile Cook

        /// <summary>
        /// .svtile 是否仍可复用: 切片参数 (tileSize/border) 与 cooked 产物的格式/尺寸/mip 数全部匹配,
        /// 且 svtile 不早于 .dxt 落盘 (防止 .dxt 重建后还拿旧切片)。
        /// 文件存在性/时间戳只在宿主文件系统上可比, 打包后的资产跳过时间戳检查。
        /// </summary>
        public static bool IsSvtileValid(RName srvAsset, uint tileSize, uint border)
        {
            var svtilePath = GetCookedSvtilePath(srvAsset);
            if (string.IsNullOrEmpty(svtilePath))
                return false;
            var cookedPath = GetCookedPath(srvAsset);
            if (cookedPath == null || !TtFileManager.FileExists(cookedPath))
                return false;
            if (TryGetLastWriteUtc(svtilePath, out var svtileTime) && TryGetLastWriteUtc(cookedPath, out var cookedTime) &&
                svtileTime < cookedTime)
                return false;

            try
            {
                using (var reader = new TtSvtileReader(svtilePath))
                {
                    var hdr = reader.Header;
                    if (hdr.TileSize != tileSize || hdr.Border != border)
                        return false;

                    using (var xnd = TtXndHolder.LoadXnd(cookedPath))
                    {
                        if (xnd == null)
                            return false;
                        var desc = TtTextureHelper.LoadPictureDesc(xnd.RootNode);
                        if (desc == null)
                            return false;
                        if (hdr.Format != desc.Format)
                            return false;
                        if (hdr.TexW != (uint)desc.Width || hdr.TexH != (uint)desc.Height)
                            return false;
                        if (hdr.MipCount != (uint)Math.Min(desc.MipLevel, TtSvtileHeader.MaxMips))
                            return false;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        /// <summary>宿主文件时间; 打包/挂载资源没有宿主时间 (或文件不存在) 时返回 false。</summary>
        private static bool TryGetLastWriteUtc(string path, out System.DateTime time)
        {
            time = default;
            try
            {
                if (!TtFileManager.FileExists(path))
                    return false;
                time = File.GetLastWriteTimeUtc(path);
                return time.Year > 1601;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 把 cooked .dxt 按 tile 切进 .svtile。步骤:
        /// 1) 保证 .dxt 有效 (无效则先 Cook);
        /// 2) 读 DxtMips/Face0/DxtMip{n} 的整图块字节;
        /// 3) 按 (tileSize, border) 切块 + 越界 clamp 复制, 写独立文件。
        /// 只转录不重压, 因此 .svtile 与 .dxt 像素逐字节一致。
        /// </summary>
        public static bool CookSvtile(RName srvAsset, uint tileSize, uint border, out string message)
        {
            message = null;
            var svtilePath = GetCookedSvtilePath(srvAsset);
            if (svtilePath == null)
            {
                message = "asset meta missing";
                return false;
            }

            if (!IsCookValid(srvAsset) && !Cook(srvAsset))
            {
                message = "texture cook failed";
                return false;
            }

            var cookedPath = GetCookedPath(srvAsset);
            TtSvtilePlan plan = null;
            var mipData = new List<byte[]>();
            try
            {
                using (var xnd = TtXndHolder.LoadXnd(cookedPath))
                {
                    if (xnd == null)
                    {
                        message = "cooked file unreadable";
                        return false;
                    }
                    var desc = TtTextureHelper.LoadPictureDesc(xnd.RootNode);
                    if (desc == null)
                    {
                        message = "cooked desc missing";
                        return false;
                    }

                    var dxtNode = xnd.RootNode.TryGetChildNode("DxtMips");
                    if (!dxtNode.IsValidPointer)
                    {
                        message = $"no DxtMips (compress={desc.CompressFormat}); svtile 只接受 BC";
                        return false;
                    }
                    var faceNode = dxtNode.TryGetChildNode("Face0");
                    if (!faceNode.IsValidPointer)
                    {
                        message = "DxtMips/Face0 missing";
                        return false;
                    }

                    var maxMips = Math.Min((int)desc.MipLevel, TtSvtileHeader.MaxMips);
                    for (int mip = 0; mip < maxMips; mip++)
                    {
                        var attr = faceNode.TryGetAttribute($"DxtMip{mip}");
                        if (attr.NativePointer == IntPtr.Zero)
                            break;
                        using (var ar = attr.GetReader(null))
                        {
                            ar.ReadNoSize(out byte[] data, (int)attr.GetReaderLength());
                            mipData.Add(data);
                        }
                    }
                    if (mipData.Count == 0)
                    {
                        message = "no DxtMip attribute found";
                        return false;
                    }

                    if (!TtSvtileWriter.TryBuildPlan(desc, tileSize, border, mipData.Count, out plan, out message))
                        return false;
                }

                TtFileManager.SureDirectory(GetCookedSvtileDir());
                if (!TtSvtileWriter.Write(svtilePath, plan, mipData, out message))
                    return false;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }

            message = plan.Header.Describe();
            return true;
        }

        /// <summary>只读回 .svtile 头摘要, 用于命令行核对产物。</summary>
        public static string DescribeSvtile(RName srvAsset)
        {
            var path = GetCookedSvtilePath(srvAsset);
            if (string.IsNullOrEmpty(path))
                return null;
            try
            {
                using (var reader = new TtSvtileReader(path))
                {
                    return reader.Header.Describe() + $" {reader.Length}B";
                }
            }
            catch (Exception ex)
            {
                return "unreadable: " + ex.Message;
            }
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

        /// <summary>
        /// 返回压缩 mip 数据所在的 xnd 路径。新 cook 格式的 .srv 只有 RawSource 源图,
        /// 没有 PngMips/DxtMips, 直接读 .srv 拿不到任何 mip; 这类资产按需同步 cook 一次后改读 cooked 文件,
        /// legacy 资产 (自带 PngMips/DxtMips) 直接返回自身路径。没有可用数据时返回 null。
        /// </summary>
        public static string GetMipsSourcePath(RName srvAsset)
        {
            if (srvAsset == null)
                return null;
            bool rawOnly = false;
            using (var xnd = TtXndHolder.LoadXnd(srvAsset.Address))
            {
                if (xnd == null)
                    return null;
                if (HasRawSource(xnd.RootNode) == false)
                    return srvAsset.Address;
                rawOnly = xnd.RootNode.TryGetChildNode("PngMips").IsValidPointer == false &&
                          xnd.RootNode.TryGetChildNode("DxtMips").IsValidPointer == false;
            }
            if (rawOnly == false)
                return srvAsset.Address;
            if (IsCookValid(srvAsset) == false && Cook(srvAsset) == false)
                return null;
            var cookedPath = GetCookedPath(srvAsset);
            if (string.IsNullOrEmpty(cookedPath) || TtFileManager.FileExists(cookedPath) == false)
                return null;
            return cookedPath;
        }

        /// <summary>
        /// 取"最终生效"的贴图描述: 源 .srv 的 Desc 里压缩格式/mip 尺寸对 RawSource 资产不可信
        /// (Format 可能是 UNKNOWN, MipSizes 为空), 只有 cook 产物里的 Desc 才是真正要上传的格式。
        /// </summary>
        public static TtSrView.TtPicDesc LoadEffectivePictureDesc(RName srvAsset)
        {
            var path = GetMipsSourcePath(srvAsset);
            if (path == null)
                return null;
            using (var xnd = TtXndHolder.LoadXnd(path))
            {
                if (xnd == null)
                    return null;
                return TtTextureHelper.LoadPictureDesc(xnd.RootNode);
            }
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
        /// 以 EXR(ZIP) 内嵌, 不再用 Radiance .hdr(RGBE+RLE): 动态范围不受 RGBE 的 8bit 尾数限制,
        /// 同尺寸通常也更小。通道精度由 <see cref="WriteExrBytes"/> 自适应: half 能无损表达就用 half,
        /// 否则落 FLOAT, 不丢精度。
        /// 早期资产(Format=HDR)由 ConvertSrvToRawSource 原地升级到这里。
        /// </summary>
        public static unsafe void SaveHdrToRawNode(EngineNS.XndNode parentNode, ImageResultFloat image)
        {
            var rawNode = parentNode.GetOrAddNode(RawSourceNodeName, 0, 0, true);

            // Store format indicator
            var fmtAttr = rawNode.GetOrAddAttribute("Format", 0, 0, true);
            using (var aw = fmtAttr.GetWriter(8))
            {
                aw.Write("EXR");
            }

            using (var memStream = new MemoryStream())
            {
                WriteExrBytes(image, memStream);
                var exrData = memStream.ToArray();

                var dataAttr = rawNode.GetOrAddAttribute("Data", 0, 0, true);
                using (var aw = dataAttr.GetWriter((ulong)exrData.Length))
                {
                    aw.WriteNoSize(exrData, exrData.Length);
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
        /// 把浮点图编码成 OpenEXR(ZIP) 字节流。
        /// 走 Jither.OpenEXR 的纯托管实现 —— 无原生库依赖, Windows/macOS/Linux 行为一致,
        /// 这是 HDR 源图改存 EXR 的跨平台前提。
        /// 通道布局与 LoadHdrFromRawNode("EXR" 分支) 对称: 3 通道写 RGB, 4 通道写 RGBA;
        /// 灰度/灰度+alpha 展开成 RGB(A) 后落盘 (与 SaveLdrToRawNode 的展开规则一致)。
        /// 通道精度自适应: 每个值都能被 half 精确表达就用 HALF(体积一半), 否则用 FLOAT(逐比特无损)。
        /// RGBE(8bit 尾数)/BC6H 解码出的数据一定落在 HALF; 真正的 f32 源(程序化 HDR、超 65504 的亮部、
        /// 精细尾数)会自动升到 FLOAT, 不会再被静默截断。
        /// </summary>
        public static unsafe void WriteExrBytes(ImageResultFloat image, Stream stream)
        {
            int outCh;
            float[] pixels;
            switch (image.Comp)
            {
                case ColorComponents.RedGreenBlueAlpha:
                    {
                        outCh = 4;
                        pixels = image.Data;
                        // HDR 环境图通常是解码时展开出来的恒 1 alpha, 落盘省掉 A 通道(体积 -25%)。
                        // cook 侧 SaveDxtMips_BcEncoder 对 3 通道源图已有兼容(按 Comp 取色)。
                        bool opaque = true;
                        for (int i = 3; i < pixels.Length; i += 4)
                        {
                            if (pixels[i] != 1.0f)
                            {
                                opaque = false;
                                break;
                            }
                        }
                        if (opaque)
                        {
                            var count = image.Width * image.Height;
                            var rgb = new float[count * 3];
                            for (int i = 0, s = 0, d = 0; i < count; i++, s += 4, d += 3)
                            {
                                rgb[d] = image.Data[s];
                                rgb[d + 1] = image.Data[s + 1];
                                rgb[d + 2] = image.Data[s + 2];
                            }
                            pixels = rgb;
                            outCh = 3;
                        }
                        break;
                    }
                case ColorComponents.RedGreenBlue:
                    outCh = 3;
                    pixels = image.Data;
                    break;
                case ColorComponents.GreyAlpha:
                    {
                        var count = image.Width * image.Height;
                        outCh = 4;
                        pixels = new float[count * 4];
                        for (int i = 0; i < count; i++)
                        {
                            var g = image.Data[i * 2];
                            pixels[i * 4] = g;
                            pixels[i * 4 + 1] = g;
                            pixels[i * 4 + 2] = g;
                            pixels[i * 4 + 3] = image.Data[i * 2 + 1];
                        }
                        break;
                    }
                default:
                    {
                        var count = image.Width * image.Height;
                        outCh = 3;
                        pixels = new float[count * 3];
                        for (int i = 0; i < count; i++)
                        {
                            var g = image.Data[i];
                            pixels[i * 3] = g;
                            pixels[i * 3 + 1] = g;
                            pixels[i * 3 + 2] = g;
                        }
                        break;
                    }
            }

            var names = outCh == 4 ? new[] { "R", "G", "B", "A" } : new[] { "R", "G", "B" };

            // 精度自适应: 全图都能用 half 精确表达就 HALF(体积一半), 否则 FLOAT(无损)
            bool useHalf = CanStoreExactInHalf(pixels);
            byte[] bytes;
            if (useHalf)
            {
                bytes = new byte[pixels.Length * 2];
                for (int i = 0; i < pixels.Length; i++)
                {
                    // EXR 像素为小端半精度。不能用 BitConverter.TryWriteBytes(Half):
                    // 本命名空间里 Half 解析到 EngineNS.Half, 找不到重载会静默写成全零。
                    var bits = BitConverter.HalfToUInt16Bits((System.Half)pixels[i]);
                    bytes[i * 2] = (byte)(bits & 0xFF);
                    bytes[i * 2 + 1] = (byte)(bits >> 8);
                }
            }
            else
            {
                // EXR 的 FLOAT 载荷就是小端原生 float; 目标平台均为小端, 整块拷即可
                bytes = new byte[pixels.Length * 4];
                Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
            }
            var dataType = useHalf ? Jither.OpenEXR.EXRDataType.Half : Jither.OpenEXR.EXRDataType.Float;

            var file = new Jither.OpenEXR.EXRFile();
            var part = new Jither.OpenEXR.EXRPart(new Jither.OpenEXR.Drawing.Bounds<int>(0, 0, image.Width, image.Height));
            part.Compression = Jither.OpenEXR.EXRCompression.ZIP;
            var channels = new Jither.OpenEXR.ChannelList();
            foreach (var name in names)
                channels.Add(new Jither.OpenEXR.Channel(name, dataType, Jither.OpenEXR.PerceptualTreatment.Linear));
            part.Channels = channels;
            file.AddPart(part);
            file.Write(stream);
            part.DataWriter.WriteInterleaved(bytes, names);
            file.Dispose();
        }

        /// <summary>
        /// 整幅图能否用 half 逐值无损表达。
        /// half 有 10bit 尾数、指数到 ±65504: RGBE(8bit 尾数) 与 BC6H 量化值永远落得下,
        /// 只有真 f32 数据(或超出 half 范围的亮部)才返回 false, 让落盘精度升到 FLOAT。
        /// </summary>
        static bool CanStoreExactInHalf(float[] pixels)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                var v = pixels[i];
                var h = (System.Half)v;
                if (float.IsNaN(v))
                {
                    if (System.Half.IsNaN(h) == false)
                        return false;
                    continue;
                }
                if ((float)h != v)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// RawSource 内嵌 EXR 的精度摘要 (通道类型/压缩方式), 没有内嵌 EXR 或解析失败返回 null。
        /// 用来核对 HDR 源究竟落在 half 还是 float —— 落盘规则见 <see cref="WriteExrBytes"/>。
        /// </summary>
        public static string DescribeEmbeddedExr(IO.TtXndNode rootNode)
        {
            if (rootNode == null)
                return null;
            var rawNode = rootNode.TryGetChildNode(RawSourceNodeName);
            if (!rawNode.IsValidPointer)
                return null;
            var dataAttr = rawNode.TryGetAttribute("Data");
            if (!dataAttr.IsValidPointer)
                return null;

            byte[] data;
            using (var ar = dataAttr.GetReader(null))
            {
                ar.ReadNoSize(out data, (int)dataAttr.GetReaderLength());
            }
            // 合法 EXR 的 magic 是 0x01312F76 (小端 76 2F 31 01), 其它载荷不是 EXR
            if (data == null || data.Length < 8)
                return null;
            if (data[0] != 0x76 || data[1] != 0x2F || data[2] != 0x31 || data[3] != 0x01)
                return null;

            try
            {
                using (var memStream = new MemoryStream(data))
                using (var file = new Jither.OpenEXR.EXRFile(memStream))
                {
                    if (file.Parts.Count == 0)
                        return null;
                    var part = file.Parts[0];
                    if (part.Channels.Count == 0)
                        return null;
                    return $"{part.Channels[0].Type}/{part.Compression}/{part.Channels.Count}ch";
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// RawSource 的 Format 取值 ("LDR" / "HDR" / "EXR"), 没有 RawSource 时返回 null。
        /// 迁移侧用它判断是否需要把早期的 Radiance .hdr 源升级成 EXR。
        /// </summary>
        public static string GetRawSourceFormat(IO.TtXndNode rootNode)
        {
            if (rootNode == null)
                return null;
            var raw = rootNode.TryGetChildNode(RawSourceNodeName);
            if (!raw.IsValidPointer)
                return null;
            var fmtAttr = raw.TryGetAttribute("Format");
            if (!fmtAttr.IsValidPointer)
                return null;
            string format;
            using (var ar = fmtAttr.GetReader(null))
            {
                ar.Read(out format);
            }
            return format;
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
                    try
                    {
                        var exrFile = new Jither.OpenEXR.EXRFile(memStream);
                        return TtSrView.LoadExrToImageFloat(exrFile);
                    }
                    catch (Exception ex)
                    {
                        // 载荷不是合法 EXR 时不要让异常打断整批 cook: 报清楚原因即可
                        Profiler.Log.WriteLine<Profiler.TtAssetGategory>(Profiler.ELogTag.Warning,
                            $"LoadHdrFromRawNode: EXR payload of {data.Length} bytes is not a valid EXR file ({ex.Message})");
                        return null;
                    }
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
