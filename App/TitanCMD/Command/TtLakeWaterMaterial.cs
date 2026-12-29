using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using EngineNS;
using EngineNS.Bricks.CodeBuilder.ShaderNode;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Control;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Var;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.IO;

namespace ProjectCooker.Command
{
    /// <summary>
    /// LakeWaterMat 子命令: 以 tutorials/water/swewater.material 的材质图为蓝本,
    /// fork 出 lake 专用的水面材质 (默认 tutorials/water/lake_water.material),
    /// 并把 DynamicSrvName 改成 lake 自己的高度图 SRV 名、给 water_shine 的未连线参数挂常量节点覆盖默认值。
    ///
    /// 用法: TitanCMD ExeCmd=LakeWaterMat [Src=...] [Asset=...] [Srv=SWELakeHeightMap] [DetailSrv=...] [DetailSize=512] [DetailSeed=12345]
    ///        [SimRes=...] [Domain=...]
    ///        [Scale=20] [Strength=0.48] [Flow1=0.04] [Flow2=0.07] [Distort=0.025]
    ///        [Deep=0.04,0.20,0.30] [Shallow=0.16,0.48,0.56] [Rough=0.075] [Spec=0.30] [Depth=1.2]
    /// DetailSrv 可选: 替换细法线贴图; 默认用本命令程序化生成的 tutorials/water/lake_detail_n.srv
    /// (512px 可平铺多频波纹法线, 解析求导无锯齿)。旧的 128px lake_n.srv 放大后近景有块状油膜感,
    /// t_water_n.srv / water004_n_norm.srv 带明显的卷曲/裂纹纹路, 都不如自制波纹干净。
    /// 注意: water_shine 输出的是世界空间法线, 必须继承源材质的 NormalMode(Normal),
    /// 否则新建材质默认 NormalMap 会把世界法线当切线空间法线解码, 细法线全部失效。
    /// SimRes/Domain 可选: swe_utility 的 SimResolution/DomainSize 入参在图里接的是同一个常量 WaterSize=128;
    /// 场景节点用别的域(如 Ocean: SimResolution=192, DomainSize=3600)时必须分别覆盖, 否则
    /// worldStep=DomainSize/SimResolution 错配会把高度梯度放大几十倍, 近景出现巨大的等高线状法线。
    /// </summary>
    class TtLakeWaterMaterial : TtCookCommand
    {
        const string DefaultSrc = "tutorials/water/swewater.material";
        const string DefaultAsset = "tutorials/water/lake_water.material";
        const string DefaultSrv = "SWELakeHeightMap";
        const string DefaultDetailSrv = "tutorials/water/lake_detail_n.srv";

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            try
            {
                var srcName = FindArgument(args, "Src=");
                if (string.IsNullOrEmpty(srcName)) srcName = DefaultSrc;
                var assetName = FindArgument(args, "Asset=");
                if (string.IsNullOrEmpty(assetName)) assetName = DefaultAsset;
                var srvName = FindArgument(args, "Srv=");
                if (string.IsNullOrEmpty(srvName)) srvName = DefaultSrv;

                var srcRn = RName.GetRName(srcName, RName.ERNameType.Game);
                var rn = RName.GetRName(assetName, RName.ERNameType.Game);
                Console.WriteLine($"LakeWaterMat: src={srcRn} asset={rn} srv={srvName}");

                var srcMat = await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(srcRn);
                if (srcMat == null || string.IsNullOrEmpty(srcMat.GraphXMLString))
                {
                    Console.Error.WriteLine($"LakeWaterMat: source material {srcRn} missing or empty GraphXMLString");
                    return 1;
                }
                var graph = LoadGraphFromXML(srcMat, srcMat.GraphXMLString);
                Console.WriteLine($"LakeWaterMat: loaded src graph nodes={graph.Nodes.Count} linkers={graph.Linkers.Count}");

                // 1) dynamic heightmap SRV name
                foreach (var n in graph.Nodes)
                {
                    var tex = n as Texture2D;
                    if (tex == null || !tex.IsDynamic)
                        continue;
                    Console.WriteLine($"LakeWaterMat: dynamic texture node {tex.Name} srv '{tex.DynamicSrvName}' -> '{srvName}'");
                    tex.DynamicSrvName = srvName;
                }

                // 1.5) detail normal texture override (non-dynamic Texture2D)
                var detailSrv = FindArgument(args, "DetailSrv=");
                if (string.IsNullOrEmpty(detailSrv))
                {
                    detailSrv = DefaultDetailSrv;
                    // 默认走程序化波纹法线: 每次重新生成并覆盖, 保证与参数(DetailSize/DetailSeed)一致
                    var detailSize = FindInt(args, "DetailSize=", 512);
                    var detailSeed = FindInt(args, "DetailSeed=", 12345);
                    var genRn = RName.GetRName(DefaultDetailSrv, RName.ERNameType.Game);
                    var rms = 0.0;
                    var genOk = SaveDetailNormalSrv(genRn, detailSize, detailSeed, out rms);
                    Console.WriteLine($"LakeWaterMat: generated detail normal {genRn} {detailSize}px seed={detailSeed} slopeRms={rms:F3} ok={genOk}");
                    if (!genOk)
                    {
                        Console.Error.WriteLine("LakeWaterMat: generate detail normal failed");
                        return 1;
                    }
                }
                if (!string.IsNullOrEmpty(detailSrv))
                {
                    var detailRn = RName.GetRName(detailSrv, RName.ERNameType.Game);
                    // 先把目标 SRV 加载好: Texture2D.AssetName setter 内部异步加载 TextureSRV,
                    // 若未预先缓存, 立即序列化时 getter 仍会返回旧的 TextureSRV.AssetName
                    var detailAsset = await detailRn.GetAsset<EngineNS.NxRHI.TtSrView>();
                    Console.WriteLine($"LakeWaterMat: detail srv loaded={detailAsset != null} {detailSrv}");
                    if (detailAsset == null)
                    {
                        Console.Error.WriteLine($"LakeWaterMat: load detail srv failed {detailSrv}");
                        return 1;
                    }
                    bool replaced = false;
                    foreach (var n in graph.Nodes)
                    {
                        var tex = n as Texture2D;
                        if (tex == null || tex.IsDynamic)
                            continue;
                        Console.WriteLine($"LakeWaterMat: detail texture node {tex.Name} '{tex.AssetName}' -> '{detailRn}'");
                        tex.AssetName = detailRn;
                        Console.WriteLine($"LakeWaterMat: detail texture node {tex.Name} now '{tex.AssetName}'");
                        replaced = true;
                    }
                    if (!replaced)
                    {
                        Console.Error.WriteLine("LakeWaterMat: detail texture node not found");
                        return 1;
                    }
                }

                // 1.8) optional swe_utility domain override (SimResolution / DomainSize are both wired to WaterSize=128 in src)
                var simRes = FindFloat(args, "SimRes=", 0.0f);
                var domain = FindFloat(args, "Domain=", 0.0f);
                if (simRes > 0.0f || domain > 0.0f)
                {
                    CallNode util = null;
                    foreach (var n in graph.Nodes)
                    {
                        var c = n as TtCallMaterialFunctionNode;
                        if (c == null)
                            continue;
                        var fn = c.FunctionName?.Name ?? "";
                        if (fn.Contains("swe_utility"))
                        {
                            util = c;
                            break;
                        }
                    }
                    if (util == null)
                    {
                        Console.Error.WriteLine("LakeWaterMat: swe_utility call node not found");
                        return 1;
                    }
                    if (simRes > 0.0f)
                        LinkFloat(graph, util, "SimResolution", simRes, -520, -450);
                    if (domain > 0.0f)
                        LinkFloat(graph, util, "DomainSize", domain, -520, -380);
                }

                // 2) locate water_shine call node
                CallNode shine = null;
                foreach (var n in graph.Nodes)
                {
                    var c = n as TtCallMaterialFunctionNode;
                    if (c == null)
                        continue;
                    var fn = c.FunctionName?.Name ?? "";
                    if (fn.Contains("water_shine"))
                    {
                        shine = c;
                        break;
                    }
                }
                if (shine == null)
                {
                    Console.Error.WriteLine("LakeWaterMat: water_shine call node not found");
                    return 1;
                }
                Console.WriteLine($"LakeWaterMat: water_shine node={shine.Name} inputs={shine.Inputs.Count} outputs={shine.Outputs.Count}");

                // 3) link constant nodes to unlinked params
                LinkFloat(graph, shine, "DetailNormalScale", FindFloat(args, "Scale=", 20.0f), -520, -180);
                LinkFloat(graph, shine, "DetailNormalStrength", FindFloat(args, "Strength=", 0.48f), -520, -110);
                LinkFloat(graph, shine, "FlowSpeed1", FindFloat(args, "Flow1=", 0.04f), -520, -40);
                LinkFloat(graph, shine, "FlowSpeed2", FindFloat(args, "Flow2=", 0.07f), -520, 30);
                LinkFloat(graph, shine, "FlowDistortion", FindFloat(args, "Distort=", 0.025f), -520, 100);
                LinkFloat(graph, shine, "WaterRoughness", FindFloat(args, "Rough=", 0.075f), -520, 170);
                LinkFloat(graph, shine, "WaterSpecular", FindFloat(args, "Spec=", 0.30f), -520, 240);
                LinkFloat(graph, shine, "WaterMetallic", FindFloat(args, "Metal=", 0.0f), -520, 310);
                LinkFloat(graph, shine, "DepthScale", FindFloat(args, "Depth=", 1.2f), -520, 380);
                LinkVec3(graph, shine, "DeepWaterColor", FindVec3(args, "Deep=", new Vector3(0.04f, 0.20f, 0.30f)), -520, 450);
                LinkVec3(graph, shine, "ShallowWaterColor", FindVec3(args, "Shallow=", new Vector3(0.16f, 0.48f, 0.56f)), -520, 520);

                // ---- serialize + save ----
                var xmlDoc = new XmlDocument();
                var xmlRoot = xmlDoc.CreateElement("Root", xmlDoc.NamespaceURI);
                xmlDoc.AppendChild(xmlRoot);
                SerializerHelper.WriteObjectMetaFields(xmlDoc, xmlRoot, graph);
                var xmlText = TtFileManager.GetXmlText(xmlDoc);

                var material = TtEngine.Instance.AssetMetaManager.NewAsset<TtMaterial>(rn);
                if (material == null)
                {
                    var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rn);
                    if (ameta != null)
                        material = await ameta.GetAsset() as TtMaterial;
                    if (material == null)
                    {
                        Console.Error.WriteLine($"LakeWaterMat: {rn} exists but load failed");
                        return 1;
                    }
                    Console.WriteLine($"LakeWaterMat: overwrite existing asset {rn}");
                }
                material.GraphXMLString = xmlText;
                material.AssetName = rn;
                // 继承源材质的渲染选项: 尤其是 NormalMode, swewater 输出世界空间法线用的是 Normal
                material.NormalMode = srcMat.NormalMode;
                material.DecalMode = srcMat.DecalMode;
                material.IsFlowMapTangent = srcMat.IsFlowMapTangent;
                material.RenderLayer = srcMat.RenderLayer;
                material.AlphaTest = srcMat.AlphaTest;
                material.ShadingMode = srcMat.ShadingMode;
                if (srcMat.UserDefines != null)
                    material.UserDefines = new List<string>(srcMat.UserDefines);
                material.SaveAssetTo(rn);

                // ---- self check ----
                var hlsl = material.HLSLCode ?? "";
                var srcCode = material.SourceCode?.TextCode ?? "";
                var okNormalMode = srcCode.Contains("#define MTL_NORMAL_MODE MTL_NORMAL\n") || srcCode.Contains("#define MTL_NORMAL_MODE MTL_NORMAL\r");
                var okSrv = hlsl.Contains(srvName) || xmlText.Contains(srvName);
                var hasVar = hlsl.Contains("lake_WaterRoughness") && hlsl.Contains("lake_DeepWaterColor");
                var okDomain = (simRes <= 0.0f || hlsl.Contains("lake_SimResolution")) &&
                               (domain <= 0.0f || hlsl.Contains("lake_DomainSize"));
                Console.WriteLine($"LakeWaterMat: saved hlslLen={hlsl.Length} srvOk={okSrv} constVarsInHlsl={hasVar} okDomain={okDomain} normalMode={material.NormalMode} okNormalMode={okNormalMode}");

                var cacheRoot = TtEngine.Instance.FileManager.GetRoot(TtFileManager.ERootDir.Cache);
                var outDir = cacheRoot + "lake_water/";
                TtFileManager.SureDirectory(outDir);
                TtFileManager.WriteAllText(outDir + "lake_water_graph.xml", xmlText);
                TtFileManager.WriteAllText(outDir + "lake_water_hlsl.hlsl", hlsl);
                Console.WriteLine($"LakeWaterMat: wrote {outDir}lake_water_graph.xml / lake_water_hlsl.hlsl");

                var loaded = await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(rn);
                var loadedSrc = loaded?.SourceCode?.TextCode ?? "";
                var okReload = loaded != null && loadedSrc.Length > 0;
                Console.WriteLine($"LakeWaterMat: reload from disk={loaded != null} srcLen={loadedSrc.Length}");
                if (!okSrv || !hasVar || !okReload || !okNormalMode || !okDomain)
                {
                    Console.Error.WriteLine("LakeWaterMat: self check FAILED");
                    return 1;
                }
                Console.WriteLine("LakeWaterMat: OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"LakeWaterMat: exception {ex}");
                return 1;
            }
        }

        static TtMaterialGraph LoadGraphFromXML(TtMaterial owner, string xmlString)
        {
            var graph = new TtMaterialGraph();
            var xml = TtFileManager.LoadXmlFromString(xmlString);
            if (xml != null)
            {
                var node = xml.LastChild as XmlElement;
                object pThis = graph;
                SerializerHelper.ReadObjectMetaFields(owner, node, ref pThis, null);
            }
            return graph;
        }

        static void LinkFloat(TtMaterialGraph graph, CallNode call, string pinName, float value, float x, float y)
        {
            var pin = call.FindPinIn(pinName);
            if (pin == null)
            {
                Console.Error.WriteLine($"LakeWaterMat: pin '{pinName}' not found on {call.Name}");
                return;
            }
            var node = new VarDimF1()
            {
                UserData = graph,
                Name = "lake_" + pinName,
                Label = pinName,
                Value = value,
                Position = new Vector2(x, y),
            };
            graph.AddNode(node);
            graph.AddLink(node.OutX, pin, true);
            Console.WriteLine($"LakeWaterMat: link float {pinName}={value.ToString(CultureInfo.InvariantCulture)}");
        }

        static void LinkVec3(TtMaterialGraph graph, CallNode call, string pinName, Vector3 value, float x, float y)
        {
            var pin = call.FindPinIn(pinName);
            if (pin == null)
            {
                Console.Error.WriteLine($"LakeWaterMat: pin '{pinName}' not found on {call.Name}");
                return;
            }
            var node = new VarDimF3()
            {
                UserData = graph,
                Name = "lake_" + pinName,
                Label = pinName,
                Value = value,
                Position = new Vector2(x, y),
            };
            graph.AddNode(node);
            graph.AddLink(node.OutXYZ, pin, true);
            Console.WriteLine($"LakeWaterMat: link vec3 {pinName}=({value.X},{value.Y},{value.Z})");
        }

        static int FindInt(string[] args, string key, int defVal)
        {
            var v = FindArgument(args, key);
            if (string.IsNullOrEmpty(v))
                return defVal;
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
                return result;
            Console.Error.WriteLine($"LakeWaterMat: invalid {key}{v}, use default {defVal}");
            return defVal;
        }

        /// <summary>
        /// 程序化生成可平铺的湖面细波纹法线图, 存为 RawSource .srv + .ameta 并注册。
        /// 做法: 叠加若干随机方向/相位的整数波矢正弦波, 解析求导得到梯度场,
        /// 再归一化到目标斜率 rms (使纹理强度可控), 最后编码为切线空间法线 RGB (B=nz)。
        /// 整数波矢保证 512px 四边无缝衔接, 解析求导避免有限差分噪声。
        /// </summary>
        static bool SaveDetailNormalSrv(RName rn, int size, int seed, out double slopeRms)
        {
            slopeRms = 0;
            if (size < 64 || size > 2048 || (size & (size - 1)) != 0)
                size = 512;
            const int WaveCount = 128;
            var kx = new int[WaveCount];
            var ky = new int[WaveCount];
            var amp = new double[WaveCount];
            var phase = new double[WaveCount];
            uint state = (uint)seed * 2654435761u + 1u;
            double Rand()
            {
                state = state * 1664525u + 1013904223u;
                return ((state >> 8) & 0xFFFFFF) / (double)0x1000000;
            }
            for (int i = 0; i < WaveCount; i++)
            {
                // 偏高频率的细碎波纹: 低频谱太强时反射天空会在近景形成大块"地形等高线"感
                double freq = 6.0 + Math.Pow(Rand(), 1.2) * 40.0; // 6..46 cycles per tile
                double ang = Rand() * Math.PI * 2.0;
                int wx = (int)Math.Round(Math.Cos(ang) * freq);
                int wy = (int)Math.Round(Math.Sin(ang) * freq);
                if (wx == 0 && wy == 0)
                    wx = 1;
                double k = Math.Sqrt(wx * wx + wy * wy);
                kx[i] = wx;
                ky[i] = wy;
                // 振幅 ∝ k^-1.35: 坡度 ∝ k^-0.35, 高频细波占比明显
                amp[i] = Math.Pow(k, -1.35) * (0.55 + 0.45 * Rand());
                phase[i] = Rand() * Math.PI * 2.0;
            }

            var gx = new double[size * size];
            var gy = new double[size * size];
            for (int y = 0; y < size; y++)
            {
                double v = y / (double)size;
                for (int x = 0; x < size; x++)
                {
                    double u = x / (double)size;
                    double sx = 0.0, sy = 0.0;
                    for (int i = 0; i < WaveCount; i++)
                    {
                        double ph = 2.0 * Math.PI * (kx[i] * u + ky[i] * v) + phase[i];
                        double c = Math.Cos(ph) * amp[i] * 2.0 * Math.PI;
                        sx += c * kx[i];
                        sy += c * ky[i];
                    }
                    gx[y * size + x] = -sx;
                    gy[y * size + x] = -sy;
                }
            }
            double sum = 0.0;
            for (int i = 0; i < gx.Length; i++)
                sum += gx[i] * gx[i] + gy[i] * gy[i];
            double rms = Math.Sqrt(sum / (2.0 * gx.Length));
            const double targetSlope = 0.42;
            double scale = rms > 1e-9 ? targetSlope / rms : 1.0;
            slopeRms = targetSlope;

            var pixels = new byte[size * size * 3];
            for (int i = 0; i < gx.Length; i++)
            {
                double nx = gx[i] * scale;
                double ny = gy[i] * scale;
                double inv = 1.0 / Math.Sqrt(nx * nx + ny * ny + 1.0);
                nx *= inv;
                ny *= inv;
                double nz = inv;
                pixels[i * 3] = (byte)Math.Clamp((int)Math.Round((nx * 0.5 + 0.5) * 255.0), 0, 255);
                pixels[i * 3 + 1] = (byte)Math.Clamp((int)Math.Round((ny * 0.5 + 0.5) * 255.0), 0, 255);
                pixels[i * 3 + 2] = (byte)Math.Clamp((int)Math.Round((nz * 0.5 + 0.5) * 255.0), 0, 255);
            }
            return SaveSrvFromRgb(rn, size, size, pixels);
        }

        /// <summary>
        /// 把 RGB8 像素写成新格式 RawSource .srv (PNG 内嵌) + .srv.ameta 并注册到 AssetMetaManager。
        /// 写法与 BakerLightmapRuntimeAsset.SaveToRuntime / TtSrView 的 RawSource 转换路径一致。
        /// </summary>
        static bool SaveSrvFromRgb(RName rn, int width, int height, byte[] rgb)
        {
            var amm = TtEngine.Instance.AssetMetaManager;
            var assetId = EngineNS.IO.IAssetMeta.AcquireAssetId(rn);
            var oldMeta = amm.GetAssetMeta(rn) as EngineNS.NxRHI.TtSrViewAMeta;
            amm.RemoveAMeta(rn);
            rn.mAMeta = null;
            TtEngine.Instance.GfxDevice?.TextureManager?.EvictTexture(rn);
            EngineNS.IO.TtFileManager.SureDirectory(EngineNS.IO.TtFileManager.GetParentPathName(rn.Address));

            using (var xnd = new EngineNS.IO.TtXndHolder("TtSrView", 0, 0))
            {
                var image = new StbImageSharp.TtMemImage
                {
                    Width = width,
                    Height = height,
                    SourceComp = StbImageSharp.ColorComponents.RedGreenBlue,
                    Comp = StbImageSharp.ColorComponents.RedGreenBlue,
                    Data = rgb,
                };
                EngineNS.NxRHI.TtTextureCookManager.SaveLdrToRawNode(xnd.RootNode.mCoreObject, image);

                var desc = new EngineNS.NxRHI.TtSrView.TtPicDesc();
                desc.Desc.SetDefault();
                desc.Width = width;
                desc.Height = height;
                desc.Depth = 0;
                desc.CubeFaces = 1;
                desc.MipLevel = 0;
                desc.BitNumRed = 8;
                desc.BitNumGreen = 8;
                desc.BitNumBlue = 8;
                desc.BitNumAlpha = 0;
                desc.DontCompress = false;
                desc.sRGB = false;
                EngineNS.NxRHI.TtTextureHelper.SaveDescToNode(xnd.RootNode.mCoreObject, desc);
                xnd.SaveXnd(rn.Address);
            }

            var ameta = oldMeta ?? new EngineNS.NxRHI.TtSrViewAMeta();
            // 先挂回 rn.mAMeta 再序列化: RName 序列化时从 AMeta 取 AssetId,
            // 否则 ameta 里的 AssetName 会写成全 0 Guid 与 AssetId 不一致。
            rn.mAMeta = ameta;
            ameta.SetAssetName(rn);
            ameta.AssetStatus = EngineNS.IO.IAssetMeta.EAssetStatus.Valid;
            ameta.AssetId = assetId;
            ameta.TypeStr = EngineNS.Rtti.TtTypeDesc.TypeOf(typeof(EngineNS.NxRHI.TtSrView)).TypeString;
            ameta.Description = $"Procedural tileable water detail normal ({width}x{height})\n";
            ameta.OriginImageAddress = rn.ToString();
            ameta.IsSvt = false;
            ameta.AddAssetFile(rn.Address);
            ameta.SaveAMeta(rn.Address + EngineNS.IO.IAssetMeta.MetaExt);
            if (!amm.RegAsset(ameta))
                return false;
            return true;
        }

        static float FindFloat(string[] args, string key, float defVal)
        {
            var v = FindArgument(args, key);
            if (string.IsNullOrEmpty(v))
                return defVal;
            if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
                return result;
            Console.Error.WriteLine($"LakeWaterMat: invalid {key}{v}, use default {defVal}");
            return defVal;
        }

        static Vector3 FindVec3(string[] args, string key, Vector3 defVal)
        {
            var v = FindArgument(args, key);
            if (string.IsNullOrEmpty(v))
                return defVal;
            var parts = v.Split(',');
            if (parts.Length != 3)
            {
                Console.Error.WriteLine($"LakeWaterMat: invalid {key}{v}, use default");
                return defVal;
            }
            if (float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                return new Vector3(x, y, z);
            Console.Error.WriteLine($"LakeWaterMat: invalid {key}{v}, use default");
            return defVal;
        }
    }
}
