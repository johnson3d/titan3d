using System;
using System.IO;
using System.Text;

namespace EngineNS.Bricks.Bake
{
    /// <summary>运行时 lightmap 资产（cache/bake/runtime/lightmap/&lt;scene&gt;.srv）的写入结果。</summary>
    public sealed class BakerLightmapRuntimeAssetResult
    {
        public string AssetName;       // "lightmap/<scene>.srv"
        public string RNameText;       // "lightmap/<scene>.srv:Runtime"
        public string Address;         // .srv 绝对/工作目录路径
        public string AMetaPath;       // .srv.ameta
        public string AtlasJsonPath;   // .srv.atlas.json（旁路 metadata）
        public string CookedPath;      // cooked 缓存路径
        public bool Cooked;
        public uint Width;
        public uint Height;
        public int TexelCount;
        public string Error;
    }

    /// <summary>
    /// 场景级 lightmap atlas 资产化：把 BakerLightmapSceneAtlasResult 写成 Runtime RName 下的 .srv（RawSource + Desc + metadata JSON 根属性），
    /// 写 .srv.ameta（TtSrViewAMeta，AssetId 沿用已有值）并触发平台 Cook。TitanCMD 与 SceneEditor 共用。
    /// 场景名/slug 映射为纯 C# 逻辑，可脱离引擎单测。
    /// </summary>
    public static class BakerLightmapRuntimeAsset
    {
        public const string LightmapDir = "lightmap";
        public const string SrvExt = ".srv";
        public const string AtlasJsonExt = ".atlas.json";
        public const string MetaJsonAttrName = "BakerAtlasMeta";
        public const int MaxSlugLength = 64;

        /// <summary>
        /// 场景资产名（如 "tutorials/gi/cornell/cornell.scene"）→ 运行时 lightmap slug（"cornell"）：
        /// 取最后一段、去扩展名、转小写、非法字符替换为 '_'、超长截断；为空时回退 "scene"。
        /// </summary>
        public static string GetRuntimeAssetSlug(string sceneAssetName)
        {
            if (string.IsNullOrWhiteSpace(sceneAssetName))
                return "scene";
            var path = sceneAssetName.Replace('\\', '/').Trim();
            int slash = path.LastIndexOf('/');
            var file = slash >= 0 ? path.Substring(slash + 1) : path;
            int dot = file.LastIndexOf('.');
            if (dot > 0)
                file = file.Substring(0, dot);

            var sb = new StringBuilder();
            for (int i = 0; i < file.Length && sb.Length < MaxSlugLength; i++)
            {
                char c = char.ToLowerInvariant(file[i]);
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                    sb.Append(c);
                else
                    sb.Append('_');
            }
            return sb.Length == 0 ? "scene" : sb.ToString();
        }

        /// <summary>场景资产名 → Runtime RName 名称（"lightmap/&lt;slug&gt;.srv"）。</summary>
        public static string GetRuntimeAssetName(string sceneAssetName)
        {
            return LightmapDir + "/" + GetRuntimeAssetSlug(sceneAssetName) + SrvExt;
        }

        /// <summary>.srv 路径 → 旁路 atlas metadata JSON 路径（"&lt;srv&gt;.atlas.json"）。</summary>
        public static string GetAtlasJsonPath(string srvAddress)
        {
            return string.IsNullOrEmpty(srvAddress) ? null : srvAddress + AtlasJsonExt;
        }

        /// <summary>
        /// 把场景图集写成 Runtime 资产：.srv（RawSource PNG 像素 + Desc + BakerAtlasMeta 根属性）、旁路 .atlas.json、
        /// .srv.ameta 并注册到 AssetMetaManager，最后尝试 Cook（Cook 失败只记录在结果 Error 中，不影响资产落盘）。
        /// 需要引擎已启动（TtEngine.Instance != null）；硬错误抛异常。
        /// </summary>
        public static BakerLightmapRuntimeAssetResult SaveToRuntime(BakerLightmapSceneAtlasResult atlas, string sceneAssetName)
        {
            if (atlas == null)
                throw new ArgumentNullException(nameof(atlas));
            if (atlas.Width == 0 || atlas.Height == 0 || atlas.Rgb8 == null || atlas.Rgb8.Length < (long)atlas.Width * atlas.Height * 3)
                throw new ArgumentException($"Invalid scene atlas pixels ({atlas.Width}x{atlas.Height}, bytes={(atlas.Rgb8 == null ? 0 : atlas.Rgb8.Length)})", nameof(atlas));
            if (TtEngine.Instance == null)
                throw new InvalidOperationException("TtEngine is not initialized; runtime lightmap asset requires engine context");

            var assetName = GetRuntimeAssetName(string.IsNullOrEmpty(sceneAssetName) ? atlas.SceneName : sceneAssetName);
            var rn = RName.GetRName(assetName, RName.ERNameType.Runtime);
            if (string.IsNullOrEmpty(rn.Address))
                throw new InvalidOperationException($"Runtime RName has no address: {assetName}");

            var result = new BakerLightmapRuntimeAssetResult
            {
                AssetName = rn.Name,
                RNameText = rn.ToString(),
                Address = rn.Address,
                Width = atlas.Width,
                Height = atlas.Height,
                TexelCount = atlas.TexelCount,
            };

            var metaJson = atlas.MetaJson ?? string.Empty;
            var assetMetaManager = TtEngine.Instance.AssetMetaManager;
            // 覆盖前先锁定旧 AssetId（注册表优先，其次磁盘 .ameta），重烘焙沿用同一 Id，cooked 路径与引用不漂移。
            var assetId = IO.IAssetMeta.AcquireAssetId(rn);
            var ameta = assetMetaManager.GetAssetMeta(rn) as NxRHI.TtSrViewAMeta;
            // 覆盖旧 .srv 前先从 AssetMetaManager 注销（RNameAssets / Assets 两字典都清理），避免登记表与磁盘不一致或残留幽灵条目。
            assetMetaManager.RemoveAMeta(rn);
            rn.mAMeta = null;
            // 已加载的旧 TtSrView 也要驱逐，否则后续采样会继续命中旧贴图缓存。
            TtEngine.Instance.GfxDevice?.TextureManager?.EvictTexture(rn);
            IO.TtFileManager.SureDirectory(IO.TtFileManager.GetParentPathName(rn.Address));

            using (var xnd = new IO.TtXndHolder("TtSrView", 0, 0))
            {
                var image = new StbImageSharp.TtMemImage
                {
                    Width = (int)atlas.Width,
                    Height = (int)atlas.Height,
                    SourceComp = StbImageSharp.ColorComponents.RedGreenBlue,
                    Comp = StbImageSharp.ColorComponents.RedGreenBlue,
                    Data = atlas.Rgb8,
                };
                NxRHI.TtTextureCookManager.SaveLdrToRawNode(xnd.RootNode.mCoreObject, image);

                var desc = new NxRHI.TtSrView.TtPicDesc();
                desc.Desc.SetDefault();
                desc.Width = (int)atlas.Width;
                desc.Height = (int)atlas.Height;
                desc.Depth = 0;
                desc.CubeFaces = 1;
                desc.MipLevel = 0;
                desc.BitNumRed = 8;
                desc.BitNumGreen = 8;
                desc.BitNumBlue = 8;
                desc.BitNumAlpha = 0;
                desc.DontCompress = false;
                // 与落盘 PNG 字节一致（BuildRgb8 已做 1/2.2 gamma 编码），预览所见即所得；线性化策略留给材质节点阶段决定。
                desc.sRGB = false;
                NxRHI.TtTextureHelper.SaveDescToNode(xnd.RootNode.mCoreObject, desc);

                if (!string.IsNullOrEmpty(metaJson))
                {
                    var metaAttr = xnd.RootNode.mCoreObject.GetOrAddAttribute(MetaJsonAttrName, 0, 0, true);
                    using (var aw = metaAttr.GetWriter((ulong)(4 + metaJson.Length * sizeof(char))))
                    {
                        aw.Write(metaJson);
                    }
                }
                xnd.SaveXnd(rn.Address);
            }

            var atlasJsonPath = GetAtlasJsonPath(rn.Address);
            File.WriteAllText(atlasJsonPath, metaJson);
            result.AtlasJsonPath = atlasJsonPath;

            if (ameta == null)
            {
                ameta = new NxRHI.TtSrViewAMeta();
            }
            ameta.SetAssetName(rn);
            ameta.AssetStatus = IO.IAssetMeta.EAssetStatus.Valid;
            ameta.AssetId = assetId;
            ameta.TypeStr = Rtti.TtTypeDesc.TypeOf(typeof(NxRHI.TtSrView)).TypeString;
            ameta.Description = $"Runtime lightmap atlas ({atlas.Width}x{atlas.Height}, cells={atlas.Cells.Count}, texels={atlas.TexelCount})\n";
            ameta.OriginImageAddress = !string.IsNullOrEmpty(atlas.PngPath) ? atlas.PngPath : rn.Address;
            ameta.IsSvt = false;
            ameta.AddAssetFile(rn.Address);
            ameta.SaveAMeta(rn.Address + IO.IAssetMeta.MetaExt);
            if (!assetMetaManager.RegAsset(ameta))
                throw new InvalidOperationException($"Failed to register runtime asset metadata: {rn}");
            rn.mAMeta = ameta;
            result.AMetaPath = rn.Address + IO.IAssetMeta.MetaExt;

            try
            {
                result.Cooked = NxRHI.TtTextureCookManager.Cook(rn);
                result.CookedPath = NxRHI.TtTextureCookManager.GetCookedPath(rn);
                if (!result.Cooked && string.IsNullOrEmpty(result.Error))
                    result.Error = "Texture cook returned false (see log)";
            }
            catch (Exception ex)
            {
                result.Cooked = false;
                result.Error = "Texture cook failed: " + ex.Message;
            }

            TtEngine.Instance.SourceControlModule?.AddFile(rn.Address, true);
            return result;
        }
    }
}
