using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;
using EngineNS;
using EngineNS.Animation.RootMotion;
using EngineNS.Animation.SceneNode;
using EngineNS.Bricks.CodeBuilder.ShaderNode;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Operator;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Var;
using EngineNS.GamePlay;
using EngineNS.GamePlay.Scene;
using EngineNS.Graphics.Mesh;
using EngineNS.Graphics.Pipeline;
using EngineNS.Graphics.Pipeline.Shader;
using EngineNS.IO;
using EngineNS.NxRHI;
using EngineNS.Rtti;
using EngineNS.Thread.Async;

namespace ProjectCooker.Command
{
    /// <summary>
    /// ShowcaseSceneGen 子命令：程序化生成教程展示场景：
    ///   - content/tutorials/tidemark/tidemark.scene (Vault 07 industrial floodgate chamber)
    ///   - content/tutorials/signal/signal.scene     (Sci-Fi circular portal character bay)
    /// Generates high-resolution PBR textures (.srv), materials (.uminst), multi-material meshes (.vms/.ums),
    /// and native Titan .scene assets with lighting, atmosphere, and hero camera framing.
    ///
    /// 用法: TitanCMD ExeCmd=ShowcaseSceneGen [Target=all|tidemark|signal]
    /// </summary>
    class TtShowcaseSceneGen : TtCookCommand
    {
        public override async TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            var target = FindArgument(args, "Target=");
            if (string.IsNullOrWhiteSpace(target))
                target = "all";
            try
            {
                var summary = await BuildAsync(target);
                Console.WriteLine($"ShowcaseSceneGen OK:\n{summary}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ShowcaseSceneGen failed: {ex}");
                return 1;
            }
        }

        public static async TtTask<string> BuildAsync(string target = "all")
        {
            var sb = new StringBuilder();
            var mode = (target ?? "all").Trim().ToLowerInvariant();
            if (mode == "all" || mode == "tidemark")
            {
                var res = await BuildTidemarkSceneAsync();
                sb.AppendLine(res);
            }
            if (mode == "all" || mode == "signal")
            {
                var res = await BuildSignalSceneAsync();
                sb.AppendLine(res);
            }
            return sb.ToString().Trim();
        }

        #region Texture & Material Helpers

        struct PbrTexSet
        {
            public RName Diffuse;
            public RName Normal;
            public RName Mra; // R=AO, G=Roughness, B=Metallic
        }

        static float Hash2(int x, int y, int seed)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= (h >> 16);
            return (h & 0x00FFFFFFu) / 16777215.0f;
        }

        static float PeriodicNoise(float u, float v, int gx, int gy, int seed)
        {
            float fx = u * gx;
            float fy = v * gy;
            int x0 = (int)MathF.Floor(fx);
            int y0 = (int)MathF.Floor(fy);
            float tx = fx - x0;
            float ty = fy - y0;
            tx = tx * tx * (3.0f - 2.0f * tx);
            ty = ty * ty * (3.0f - 2.0f * ty);

            int ix0 = ((x0 % gx) + gx) % gx;
            int iy0 = ((y0 % gy) + gy) % gy;
            int ix1 = (ix0 + 1) % gx;
            int iy1 = (iy0 + 1) % gy;

            float c00 = Hash2(ix0, iy0, seed);
            float c10 = Hash2(ix1, iy0, seed);
            float c01 = Hash2(ix0, iy1, seed);
            float c11 = Hash2(ix1, iy1, seed);

            float top = c00 + (c10 - c00) * tx;
            float bot = c01 + (c11 - c01) * tx;
            return top + (bot - top) * ty;
        }

        static float Fbm(float u, float v, int gx, int gy, int octaves, int seed)
        {
            float sum = 0.0f;
            float amp = 1.0f;
            float norm = 0.0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * PeriodicNoise(u, v, gx << i, gy << i, seed + i * 97);
                norm += amp;
                amp *= 0.5f;
            }
            return sum / norm;
        }

        static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255.0f + 0.5f), 0, 255);

        static RName SaveSrvFromRgba(string relPathNoExt, int width, int height, byte[] rgba, bool isSrgb, bool isNormal)
        {
            var rn = RName.GetRName(relPathNoExt + TtSrView.AssetExt, RName.ERNameType.Game);
            TtFileManager.SureDirectory(TtFileManager.GetParentPathName(rn.Address));

            var image = new StbImageSharp.TtMemImage();
            image.Width = width;
            image.Height = height;
            image.Comp = StbImageSharp.ColorComponents.RedGreenBlueAlpha;
            image.SourceComp = StbImageSharp.ColorComponents.RedGreenBlueAlpha;
            image.Data = rgba;

            var desc = new TtSrView.TtPicDesc();
            desc.Width = width;
            desc.Height = height;
            desc.sRGB = isSrgb;
            desc.IsNormal = isNormal;
            desc.MipLevel = 0;
            desc.DontCompress = false;
            desc.BitNumRed = 8;
            desc.BitNumGreen = 8;
            desc.BitNumBlue = 8;
            desc.BitNumAlpha = 8;

            using (var xnd = new TtXndHolder("EngineNS.NxRHI.TtSrView", 0, 0))
            {
                TtSrView.CookTextureTo(rn, xnd.RootNode.mCoreObject, image, desc);
                xnd.SaveXnd(rn.Address);
            }

            var ameta = rn.AMeta as TtSrViewAMeta ?? new TtSrViewAMeta();
            ameta.SetAssetName(rn);
            ameta.AssetId = IAssetMeta.AcquireAssetId(rn);
            ameta.TypeStr = TtTypeDesc.TypeOf(typeof(TtSrView)).TypeString;
            ameta.Description = "Procedural PBR texture for tutorial showcase\n";
            ameta.SaveAMeta((IAsset)null);
            TtEngine.Instance.AssetMetaManager.RegAsset(ameta);
            TtEngine.Instance.GfxDevice.TextureManager.EvictTexture(rn);
            return rn;
        }

        static byte[] HeightToNormalRgba(float[] height, int w, int h, float strength)
        {
            var outRgba = new byte[w * h * 4];
            float scaleX = strength * w / 256.0f;
            float scaleY = strength * h / 256.0f;
            for (int y = 0; y < h; y++)
            {
                int ym = (y - 1 + h) % h;
                int yp = (y + 1) % h;
                for (int x = 0; x < w; x++)
                {
                    int xm = (x - 1 + w) % w;
                    int xp = (x + 1) % w;
                    float dx = (height[y * w + xp] - height[y * w + xm]) * 0.5f;
                    float dy = (height[yp * w + x] - height[ym * w + x]) * 0.5f;
                    float nx = -dx * scaleX;
                    float ny = dy * scaleY;
                    float nz = 1.0f;
                    float inv = 1.0f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    int idx = (y * w + x) * 4;
                    outRgba[idx + 0] = ToByte(nx * inv * 0.5f + 0.5f);
                    outRgba[idx + 1] = ToByte(ny * inv * 0.5f + 0.5f);
                    outRgba[idx + 2] = ToByte(nz * inv * 0.5f + 0.5f);
                    outRgba[idx + 3] = 255;
                }
            }
            return outRgba;
        }

        delegate void PbrPixelEvaluator(float u, float v, int x, int y,
            out float r, out float g, out float b,
            out float ao, out float rough, out float metal, out float h);

        static PbrTexSet GeneratePbrTextures(string basePath, int size, float normalStrength,
            PbrPixelEvaluator evalPixel, Func<float, float, float> normalFlattenMask = null)
        {
            var diff = new byte[size * size * 4];
            var mra = new byte[size * size * 4];
            var hbuf = new float[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    evalPixel(u, v, x, y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float height);
                    int idx = (y * size + x) * 4;
                    diff[idx + 0] = ToByte(r);
                    diff[idx + 1] = ToByte(g);
                    diff[idx + 2] = ToByte(b);
                    diff[idx + 3] = 255;

                    mra[idx + 0] = ToByte(ao);
                    mra[idx + 1] = ToByte(rough);
                    mra[idx + 2] = ToByte(metal);
                    mra[idx + 3] = 255;

                    hbuf[y * size + x] = height;
                }
            }
            var norm = HeightToNormalRgba(hbuf, size, size, normalStrength);
            if (normalFlattenMask != null)
            {
                for (int y = 0; y < size; y++)
                {
                    float v = (y + 0.5f) / size;
                    for (int x = 0; x < size; x++)
                    {
                        float u = (x + 0.5f) / size;
                        float flat = Math.Clamp(normalFlattenMask(u, v), 0.0f, 1.0f);
                        if (flat <= 0.0f)
                            continue;
                        int idx = (y * size + x) * 4;
                        float nx = (norm[idx + 0] / 255.0f) * 2.0f - 1.0f;
                        float ny = (norm[idx + 1] / 255.0f) * 2.0f - 1.0f;
                        float nz = (norm[idx + 2] / 255.0f) * 2.0f - 1.0f;
                        nx *= (1.0f - flat);
                        ny *= (1.0f - flat);
                        nz = nz * (1.0f - flat) + flat;
                        float inv = 1.0f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                        norm[idx + 0] = ToByte(nx * inv * 0.5f + 0.5f);
                        norm[idx + 1] = ToByte(ny * inv * 0.5f + 0.5f);
                        norm[idx + 2] = ToByte(nz * inv * 0.5f + 0.5f);
                    }
                }
            }
            return new PbrTexSet
            {
                Diffuse = SaveSrvFromRgba(basePath + "_d", size, size, diff, true, false),
                Normal = SaveSrvFromRgba(basePath + "_n", size, size, norm, false, true),
                Mra = SaveSrvFromRgba(basePath + "_mra", size, size, mra, false, false),
            };
        }

        static async TtTask<TtMaterialInstance> CreateAndSavePbrMaterialAsync(string relPathNoExt, TtMaterial pbrBase, PbrTexSet tex)
        {
            var rn = RName.GetRName(relPathNoExt + TtMaterialInstance.AssetExt, RName.ERNameType.Game);
            TtFileManager.SureDirectory(TtFileManager.GetParentPathName(rn.Address));

            var mi = TtMaterialInstance.CreateMaterialInstance(pbrBase);
            mi.AssetName = rn;
            var srvD = mi.FindSRV("TexDiffuse");
            if (srvD != null) srvD.Value = tex.Diffuse;
            var srvN = mi.FindSRV("TexNormal");
            if (srvN != null) srvN.Value = tex.Normal;
            var srvM = mi.FindSRV("TexMRA");
            if (srvM != null) srvM.Value = tex.Mra;

            var ameta = rn.AMeta as TtMaterialInstanceAMeta ?? new TtMaterialInstanceAMeta();
            ameta.SetAssetName(rn);
            ameta.AssetId = IAssetMeta.AcquireAssetId(rn);
            ameta.TypeStr = TtTypeDesc.TypeOf(typeof(TtMaterialInstance)).TypeString;
            ameta.Description = "Procedural PBR MaterialInstance\n";
            TtEngine.Instance.AssetMetaManager.RegAsset(ameta);
            mi.SaveAssetTo(rn);
            await TtEngine.Instance.GfxDevice.MaterialInstanceManager.ReloadMaterialInstance(rn);
            return await rn.GetAsset<TtMaterialInstance>();
        }

        static async TtTask<TtMaterialInstance> CreateAndSaveEmissiveMaterialAsync(string relPathNoExt, TtMaterial unlitBase, Vector4 hdrColor, RName texOverride = null)
        {
            var rn = RName.GetRName(relPathNoExt + TtMaterialInstance.AssetExt, RName.ERNameType.Game);
            TtFileManager.SureDirectory(TtFileManager.GetParentPathName(rn.Address));

            var mi = TtMaterialInstance.CreateMaterialInstance(unlitBase);
            mi.AssetName = rn;
            var texSrv = mi.FindSRV("Texture_3223683071");
            if (texSrv != null)
                texSrv.Value = texOverride ?? RName.GetRName("texture/white.srv", RName.ERNameType.Engine);
            var colVar = mi.FindVar("color4_2");
            if (colVar != null)
                colVar.SetValue(in hdrColor);

            var ameta = rn.AMeta as TtMaterialInstanceAMeta ?? new TtMaterialInstanceAMeta();
            ameta.SetAssetName(rn);
            ameta.AssetId = IAssetMeta.AcquireAssetId(rn);
            ameta.TypeStr = TtTypeDesc.TypeOf(typeof(TtMaterialInstance)).TypeString;
            ameta.Description = "Procedural Emissive MaterialInstance\n";
            TtEngine.Instance.AssetMetaManager.RegAsset(ameta);
            mi.SaveAssetTo(rn);
            await TtEngine.Instance.GfxDevice.MaterialInstanceManager.ReloadMaterialInstance(rn);
            return await rn.GetAsset<TtMaterialInstance>();
        }

        static TtMaterialGraph LoadMaterialGraphFromXml(TtMaterial owner, string xmlString)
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

        static async TtTask<TtMaterial> CreateWetFloorBaseMaterialAsync(string relPathNoExt, TtMaterial pbrBase, float absSpecular = 0.42f)
        {
            var rn = RName.GetRName(relPathNoExt + TtMaterial.AssetExt, RName.ERNameType.Game);
            TtFileManager.SureDirectory(TtFileManager.GetParentPathName(rn.Address));

            var graph = LoadMaterialGraphFromXml(pbrBase, pbrBase.GraphXMLString);
            TtMaterialOutput outputNode = null;
            VarDimF3 mraVarNode = null;
            foreach (var n in graph.Nodes)
            {
                if (n is TtMaterialOutput mo)
                    outputNode = mo;
                else if (n is VarDimF3 vf3 && vf3.Name == "float3_2")
                    mraVarNode = vf3;
            }
            if (outputNode != null)
            {
                var specPin = outputNode.FindPinIn("AbsSpecular ");
                if (specPin != null && mraVarNode != null)
                {
                    // Compute gentle wetSpec = baseSpec + (1 - Rough) * deltaSpec so there is no sharp F0 jump / white outline ring at puddle borders
                    var floatType = TtTypeDesc.TypeOf(typeof(float));
                    var oneNode = new VarDimF1 { UserData = graph, Name = "wet_one", Label = "One", Value = 1.0f, Position = new Vector2(760, 420) };
                    var subNode = new SubNode { UserData = graph, LeftType = floatType, Position = new Vector2(880, 440) };
                    var baseNode = new VarDimF1 { UserData = graph, Name = "wet_base", Label = "BaseSpec", Value = 0.025f, Position = new Vector2(940, 370) };
                    var scaleNode = new VarDimF1 { UserData = graph, Name = "wet_spec", Label = "WetSpecDelta", Value = MathF.Max(0.0f, absSpecular - 0.025f), Position = new Vector2(940, 530) };
                    var mulNode = new MulNode { UserData = graph, LeftType = floatType, Position = new Vector2(1010, 460) };
                    var addNode = new AddNode { UserData = graph, LeftType = floatType, Position = new Vector2(1130, 440) };

                    graph.AddNode(oneNode);
                    graph.AddNode(subNode);
                    graph.AddNode(baseNode);
                    graph.AddNode(scaleNode);
                    graph.AddNode(mulNode);
                    graph.AddNode(addNode);

                    graph.AddLink(oneNode.OutX, subNode.Left, true);
                    graph.AddLink(mraVarNode.OutY, subNode.Right, true);
                    graph.AddLink(subNode.Result, mulNode.Left, true);
                    graph.AddLink(scaleNode.OutX, mulNode.Right, true);
                    graph.AddLink(baseNode.OutX, addNode.Left, true);
                    graph.AddLink(mulNode.Result, addNode.Right, true);
                    graph.AddLink(addNode.Result, specPin, true);
                }
                else if (specPin != null)
                {
                    var specNode = new VarDimF1
                    {
                        UserData = graph,
                        Name = "wet_spec",
                        Label = "AbsSpecular",
                        Value = absSpecular,
                        Position = new Vector2(820, 480),
                    };
                    graph.AddNode(specNode);
                    graph.AddLink(specNode.OutX, specPin, true);
                }
            }

            var xmlDoc = new XmlDocument();
            var xmlRoot = xmlDoc.CreateElement("Root", xmlDoc.NamespaceURI);
            xmlDoc.AppendChild(xmlRoot);
            SerializerHelper.WriteObjectMetaFields(xmlDoc, xmlRoot, graph);
            var xmlText = TtFileManager.GetXmlText(xmlDoc);

            var mat = TtEngine.Instance.AssetMetaManager.NewAsset<TtMaterial>(rn);
            if (mat == null)
            {
                var oldMeta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rn);
                if (oldMeta != null)
                    mat = await oldMeta.GetAsset() as TtMaterial;
            }
            mat.GraphXMLString = xmlText;
            mat.AssetName = rn;
            mat.NormalMode = pbrBase.NormalMode;
            mat.DecalMode = pbrBase.DecalMode;
            mat.IsFlowMapTangent = pbrBase.IsFlowMapTangent;
            mat.RenderLayer = pbrBase.RenderLayer;
            mat.AlphaTest = pbrBase.AlphaTest;
            mat.ShadingMode = pbrBase.ShadingMode;
            if (pbrBase.UserDefines != null)
                mat.UserDefines = new List<string>(pbrBase.UserDefines);
            mat.SaveAssetTo(rn);
            await TtEngine.Instance.GfxDevice.MaterialManager.ReloadMaterial(rn);
            return await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(rn);
        }

        static async TtTask<TtMaterial> CreateLightShaftBaseMaterialAsync(string relPathNoExt, TtMaterial unlitBase)
        {
            var rn = RName.GetRName(relPathNoExt + TtMaterial.AssetExt, RName.ERNameType.Game);
            TtFileManager.SureDirectory(TtFileManager.GetParentPathName(rn.Address));

            var mat = TtEngine.Instance.AssetMetaManager.NewAsset<TtMaterial>(rn);
            if (mat == null)
            {
                var oldMeta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rn);
                if (oldMeta != null)
                    mat = await oldMeta.GetAsset() as TtMaterial;
            }
            mat.GraphXMLString = unlitBase.GraphXMLString;
            mat.AssetName = rn;
            mat.NormalMode = unlitBase.NormalMode;
            mat.DecalMode = unlitBase.DecalMode;
            mat.IsFlowMapTangent = unlitBase.IsFlowMapTangent;
            mat.ShadingMode = unlitBase.ShadingMode;
            mat.AlphaTest = false;
            mat.RenderLayer = ERenderLayer.RL_Translucent;

            var rast = unlitBase.Rasterizer;
            rast.CullMode = ECullMode.CMD_NONE;
            mat.Rasterizer = rast;

            var ds = unlitBase.DepthStencil;
            ds.DepthEnable = 1;
            ds.DepthWriteMask = EDepthWriteMask.DSWM_ZERO;
            mat.DepthStencil = ds;

            var blend = unlitBase.Blend;
            var rt0 = new FRenderTargetBlendDesc();
            rt0.m_BlendEnable = 1;
            rt0.m_SrcBlend = EBlend.BLD_SRC_ALPHA;
            rt0.m_DestBlend = EBlend.BLD_ONE;
            rt0.m_BlendOp = EBlendOp.BLDOP_ADD;
            rt0.m_SrcBlendAlpha = EBlend.BLD_ZERO;
            rt0.m_DestBlendAlpha = EBlend.BLD_ONE;
            rt0.m_BlendOpAlpha = EBlendOp.BLDOP_ADD;
            rt0.m_RenderTargetWriteMask = 0x07;
            blend.RenderTarget0 = rt0;
            mat.Blend = blend;

            if (unlitBase.UserDefines != null)
                mat.UserDefines = new List<string>(unlitBase.UserDefines);
            mat.SaveAssetTo(rn);
            await TtEngine.Instance.GfxDevice.MaterialManager.ReloadMaterial(rn);
            return await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(rn);
        }

        #endregion

        #region Multi-Atom Procedural Mesh Builder

        sealed class MultiAtomMeshBuilder
        {
            readonly List<TtMaterialInstance> mMaterials = new List<TtMaterialInstance>();
            readonly List<TtMeshDataProvider> mBuckets = new List<TtMeshDataProvider>();

            public int AddMaterial(TtMaterialInstance mat)
            {
                int idx = mMaterials.Count;
                mMaterials.Add(mat);
                mBuckets.Add(null);
                return idx;
            }

            static TtMeshDataProvider CreateEmptyProvider()
            {
                var mdp = new TtMeshDataProvider();
                uint streams = (uint)((1 << (int)EVertexStreamType.VST_Position) |
                    (1 << (int)EVertexStreamType.VST_Normal) |
                    (1 << (int)EVertexStreamType.VST_Tangent) |
                    (1 << (int)EVertexStreamType.VST_Color) |
                    (1 << (int)EVertexStreamType.VST_UV));
                mdp.mCoreObject.Init(streams, true, 0);
                return mdp;
            }

            public void AddProvider(int matIdx, TtMeshDataProvider part, in Matrix transform)
            {
                if (part == null)
                    return;
                var bucket = mBuckets[matIdx];
                if (bucket == null)
                {
                    bucket = CreateEmptyProvider();
                    bucket.MergeFromMesh(part, in transform, true);
                    mBuckets[matIdx] = bucket;
                }
                else
                {
                    bucket.MergeFromMesh(part, in transform, true);
                }
            }

            public void AddBox(int matIdx, Vector3 center, Vector3 size)
            {
                AddBox(matIdx, center, size, Quaternion.Identity);
            }

            public void AddBox(int matIdx, Vector3 center, Vector3 size, Quaternion rot)
            {
                var part = TtMeshDataProvider.MakeBox(-size.X * 0.5f, -size.Y * 0.5f, -size.Z * 0.5f, size.X, size.Y, size.Z);
                var m = Matrix.RotationQuaternion(rot) * Matrix.Translate(center.X, center.Y, center.Z);
                AddProvider(matIdx, part, in m);
            }

            public void AddBoxTiled(int matIdx, Vector3 center, Vector3 size, float uvScaleU, float uvScaleV)
            {
                var part = TtMeshDataProvider.MakeBox(-size.X * 0.5f, -size.Y * 0.5f, -size.Z * 0.5f, size.X, size.Y, size.Z);
                uint num = part.mCoreObject.GetVertexNumber();
                for (uint i = 0; i < num; i++)
                {
                    var vtx = part.mCoreObject.GetVertex(i);
                    var uv = new Vector2(vtx.m_UV.X * uvScaleU, vtx.m_UV.Y * uvScaleV);
                    part.mCoreObject.SetVertex((int)i, in vtx.m_Position, in vtx.m_Normal, in uv, vtx.m_Color);
                }
                var m = Matrix.Translate(center.X, center.Y, center.Z);
                AddProvider(matIdx, part, in m);
            }

            public void AddLightBeamFan(int matIdx, Vector3 topCenter, Vector3 bottomCenter, float topWidth, float bottomWidth, int planes = 3)
            {
                var axis = bottomCenter - topCenter;
                float len = axis.Length();
                if (len < 1e-4f)
                    return;
                var dir = axis / len;
                var refUp = MathF.Abs(Vector3.Dot(dir, Vector3.UnitZ)) < 0.95f ? Vector3.UnitZ : Vector3.UnitX;
                var b1 = Vector3.Cross(dir, refUp);
                b1.Normalize();
                var b2 = Vector3.Cross(dir, b1);
                b2.Normalize();

                uint streams = (uint)((1 << (int)EVertexStreamType.VST_Position) |
                    (1 << (int)EVertexStreamType.VST_Normal) |
                    (1 << (int)EVertexStreamType.VST_Tangent) |
                    (1 << (int)EVertexStreamType.VST_Color) |
                    (1 << (int)EVertexStreamType.VST_UV));

                for (int p = 0; p < planes; p++)
                {
                    float ang = (float)(p * Math.PI / planes);
                    var widthDir = b1 * MathF.Cos(ang) + b2 * MathF.Sin(ang);
                    var normalDir = Vector3.Cross(widthDir, dir);
                    normalDir.Normalize();

                    var p0 = topCenter - widthDir * (topWidth * 0.5f);
                    var p1 = topCenter + widthDir * (topWidth * 0.5f);
                    var p2 = bottomCenter + widthDir * (bottomWidth * 0.5f);
                    var p3 = bottomCenter - widthDir * (bottomWidth * 0.5f);

                    var quad = new TtMeshDataProvider();
                    quad.mCoreObject.Init(streams, true, 1);
                    var n = normalDir;
                    var uv0 = new Vector2(0.0f, 0.0f);
                    var uv1 = new Vector2(1.0f, 0.0f);
                    var uv2 = new Vector2(1.0f, 1.0f);
                    var uv3 = new Vector2(0.0f, 1.0f);
                    quad.mCoreObject.AddVertex(in p0, in n, in uv0, 0xFFFFFFFF);
                    quad.mCoreObject.AddVertex(in p1, in n, in uv1, 0xFFFFFFFF);
                    quad.mCoreObject.AddVertex(in p2, in n, in uv2, 0xFFFFFFFF);
                    quad.mCoreObject.AddVertex(in p3, in n, in uv3, 0xFFFFFFFF);
                    quad.mCoreObject.AddTriangle(0, 1, 2);
                    quad.mCoreObject.AddTriangle(0, 2, 3);
                    quad.mCoreObject.CalcAABB();
                    var id = Matrix.Identity;
                    AddProvider(matIdx, quad, in id);
                }
            }

            public void AddCylinder(int matIdx, Vector3 p0, Vector3 p1, float r0, float r1, uint slices = 24)
            {
                var dir = p1 - p0;
                float len = dir.Length();
                if (len < 1e-4f)
                    return;
                dir /= len;
                var center = (p0 + p1) * 0.5f;
                var rot = RotationFromYTo(dir);
                var part = TtMeshDataProvider.MakeCylinder(r0, r1, len, slices, 1, 0xFFFFFFFF);
                var m = Matrix.RotationQuaternion(rot) * Matrix.Translate(center.X, center.Y, center.Z);
                AddProvider(matIdx, part, in m);
            }

            public void AddTorus(int matIdx, Vector3 center, float tubeR, float majorR, Quaternion rot, uint sides = 16, uint rings = 36)
            {
                var part = TtMeshDataProvider.MakeTorus(tubeR, majorR, sides, rings);
                var m = Matrix.RotationQuaternion(rot) * Matrix.Translate(center.X, center.Y, center.Z);
                AddProvider(matIdx, part, in m);
            }

            public void AddSphere(int matIdx, Vector3 center, float radius, uint slices = 18, uint stacks = 12)
            {
                var part = TtMeshDataProvider.MakeSphere(radius, slices, stacks, 0xFFFFFFFF);
                var m = Matrix.Translate(center.X, center.Y, center.Z);
                AddProvider(matIdx, part, in m);
            }

            public void AddSpokedWheel(int matIdx, Vector3 center, float outerR, float tubeR, float hubR, int spokeCount, Quaternion rot)
            {
                AddTorus(matIdx, center, tubeR, outerR, rot, 14, 32);
                var localAxis = Vector3.TransformNormal(Vector3.UnitZ, Matrix.RotationQuaternion(rot));
                AddCylinder(matIdx, center - localAxis * (tubeR * 1.4f), center + localAxis * (tubeR * 1.4f), hubR, hubR, 16);
                var rotMtx = Matrix.RotationQuaternion(rot);
                for (int i = 0; i < spokeCount; i++)
                {
                    float ang = (float)(i * Math.PI * 2.0 / spokeCount);
                    var radial = new Vector3(MathF.Cos(ang), MathF.Sin(ang), 0.0f);
                    var wDir = Vector3.TransformNormal(radial, rotMtx);
                    AddCylinder(matIdx, center + wDir * (hubR * 0.6f), center + wDir * (outerR - tubeR * 0.3f), tubeR * 0.65f, tubeR * 0.65f, 10);
                }
            }

            static Quaternion RotationFromYTo(Vector3 dir)
            {
                dir.Normalize();
                float dot = Vector3.Dot(Vector3.UnitY, dir);
                if (dot > 0.9999f)
                    return Quaternion.Identity;
                if (dot < -0.9999f)
                    return Quaternion.RotationAxis(Vector3.UnitX, MathF.PI);
                var axis = Vector3.Cross(Vector3.UnitY, dir);
                axis.Normalize();
                float angle = MathF.Acos(Math.Clamp(dot, -1.0f, 1.0f));
                return Quaternion.RotationAxis(axis, angle);
            }

            public RName SaveAsAssets(string relBaseNoExt, string description)
            {
                var combined = CreateEmptyProvider();
                var usedMaterials = new List<TtMaterial>();
                for (int i = 0; i < mBuckets.Count; i++)
                {
                    if (mBuckets[i] == null || mBuckets[i].mCoreObject.GetPrimitiveNumber() == 0)
                        continue;
                    combined.MergeFromMesh(mBuckets[i]);
                    usedMaterials.Add(mMaterials[i]);
                }
                combined.mCoreObject.CalcAABB();
                combined.mCoreObject.BuildTangent();

                var vmsName = RName.GetRName(relBaseNoExt + TtMeshPrimitives.AssetExt, RName.ERNameType.Game);
                var umsName = RName.GetRName(relBaseNoExt + TtMaterialMesh.AssetExt, RName.ERNameType.Game);
                TtFileManager.SureDirectory(TtFileManager.GetParentPathName(vmsName.Address));

                var prim = combined.ToMesh();
                prim.AssetName = vmsName;
                var vmsMeta = vmsName.AMeta as TtMeshPrimitivesAMeta ?? new TtMeshPrimitivesAMeta();
                vmsMeta.SetAssetName(vmsName);
                vmsMeta.AssetId = IAssetMeta.AcquireAssetId(vmsName);
                vmsMeta.TypeStr = TtTypeDesc.TypeOf(typeof(TtMeshPrimitives)).TypeString;
                vmsMeta.Description = description;
                vmsMeta.SaveAMeta(prim);
                TtEngine.Instance.AssetMetaManager.RegAsset(vmsMeta);
                prim.SaveAssetTo(vmsName);

                var matMesh = new TtMaterialMesh();
                matMesh.AssetName = umsName;
                matMesh.Initialize(new List<TtMeshPrimitives> { prim }, new List<List<TtMaterial>> { usedMaterials });
                var umsMeta = umsName.AMeta as TtMaterialMeshAMeta ?? new TtMaterialMeshAMeta();
                umsMeta.SetAssetName(umsName);
                umsMeta.AssetId = IAssetMeta.AcquireAssetId(umsName);
                umsMeta.TypeStr = TtTypeDesc.TypeOf(typeof(TtMaterialMesh)).TypeString;
                umsMeta.Description = description;
                TtEngine.Instance.AssetMetaManager.RegAsset(umsMeta);
                matMesh.SaveAssetTo(umsName);
                return umsName;
            }
        }

        #endregion

        #region Bitmap Stencil Helper ("07")

        static float SampleStencil07(float u, float v)
        {
            // Clean high-res industrial stencil "07" matching Vault 07 bunker signage
            float BoxMask(float x, float y, float x0, float y0, float x1, float y1)
                => (x >= x0 && x <= x1 && y >= y0 && y <= y1) ? 1.0f : 0.0f;

            // '0' in [0.08..0.45] x [0.12..0.88] with bold border stroke
            float zeroOuter = BoxMask(u, v, 0.08f, 0.12f, 0.45f, 0.88f);
            float zeroInner = BoxMask(u, v, 0.165f, 0.225f, 0.365f, 0.775f);
            float g0 = zeroOuter * (1.0f - zeroInner);

            // '7' in [0.54..0.91] x [0.12..0.88] with top bar + bold diagonal leg
            float sevenTop = BoxMask(u, v, 0.54f, 0.12f, 0.91f, 0.23f);
            float g7 = sevenTop;
            if (v >= 0.22f && v <= 0.88f)
            {
                float t = (v - 0.22f) / 0.66f;
                float cx = 0.845f - t * 0.22f;
                if (MathF.Abs(u - cx) <= 0.052f)
                    g7 = 1.0f;
            }
            return MathF.Max(g0, g7);
        }

        #endregion

        #region Scene 1: Tidemark (Vault 07 Industrial Floodgate Chamber)

        public static async TtTask<string> BuildTidemarkSceneAsync()
        {
            const string root = "tutorials/tidemark";
            var pbrBase = await RName.GetRName("material/pbr.material", RName.ERNameType.Engine).GetAsset<TtMaterial>();
            var unlitBase = await RName.GetRName("material/dft_unlit.material", RName.ERNameType.Engine).GetAsset<TtMaterial>();

            // 1. Procedural Weathered PBR Textures & Materials
            // Smooth dielectric F0 (0.025 dry -> 0.090 puddle) + wide damp apron so puddles blend organically into damp concrete without bright rim rings
            var pbrWetFloorBase = await CreateWetFloorBaseMaterialAsync($"{root}/mat/pbr_wetfloor", pbrBase, 0.090f);
            var floorTex = GeneratePbrTextures($"{root}/tex/floor_wet", 512, 3.0f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 6, 6, 4, 101);
                float n2 = Fbm(u, v, 16, 16, 3, 211);
                float puddle = Fbm(u, v, 3, 3, 3, 307);
                float envSuppress = Math.Clamp((puddle - 0.22f) * 5.5f, 0.0f, 1.0f);
                float dampMask = Math.Clamp((puddle - 0.26f) * 4.0f, 0.0f, 1.0f);
                dampMask = dampMask * dampMask * (3.0f - 2.0f * dampMask);
                float wetMask = Math.Clamp((puddle - 0.37f) * 5.5f, 0.0f, 1.0f);
                wetMask = wetMask * wetMask * (3.0f - 2.0f * wetMask);

                // Slab seams
                float gx = MathF.Min(u * 4.0f % 1.0f, 1.0f - (u * 4.0f % 1.0f));
                float gy = MathF.Min(v * 4.0f % 1.0f, 1.0f - (v * 4.0f % 1.0f));
                float seam = (gx < 0.014f || gy < 0.014f) ? 1.0f : 0.0f;

                float rustPatch = Math.Clamp((Fbm(u, v, 5, 5, 3, 409) - 0.58f) * 3.5f, 0.0f, 1.0f);
                float baseLum = 0.33f + n1 * 0.14f + n2 * 0.05f;
                r = baseLum * 1.04f + rustPatch * 0.15f;
                g = baseLum * 1.01f + rustPatch * 0.07f;
                b = baseLum * 0.97f;

                // Standing puddles darken concrete & go mirror-smooth (rough=0.015, flat normal) so SSR gleams clearly
                r *= (1.0f - dampMask * 0.28f - wetMask * 0.22f) * (1.0f - seam * 0.42f);
                g *= (1.0f - dampMask * 0.26f - wetMask * 0.20f) * (1.0f - seam * 0.42f);
                b *= (1.0f - dampMask * 0.22f - wetMask * 0.18f) * (1.0f - seam * 0.42f);
                float dryAo = 0.80f - seam * 0.36f - (1.0f - n1) * 0.14f;
                // Suppress AO ahead of the roughness drop so outdoor EnvSpec never forms a bright halo around puddle rims
                ao = dryAo * MathF.Pow(1.0f - envSuppress, 3.0f);
                rough = (0.76f * (1.0f - dampMask * 0.45f)) * (1.0f - wetMask) + 0.030f * wetMask + n2 * 0.06f * (1.0f - wetMask);
                metal = 0.03f + wetMask * 0.08f;
                // Keep concrete height continuous across puddle boundaries (avoid steep cliff normals around puddles);
                // the water surface itself is flattened cleanly via normalFlattenMask below.
                h = (n1 * 0.40f + n2 * 0.22f) - seam * 0.32f * (1.0f - wetMask * 0.45f);
            }, (u, v) =>
            {
                float puddle = Fbm(u, v, 3, 3, 3, 307);
                float wetMask = Math.Clamp((puddle - 0.37f) * 5.5f, 0.0f, 1.0f);
                return wetMask * wetMask * (3.0f - 2.0f * wetMask);
            });
            var matFloor = await CreateAndSavePbrMaterialAsync($"{root}/mat/floor_wet", pbrWetFloorBase, floorTex);

            var wallTex = GeneratePbrTextures($"{root}/tex/wall_bunker", 512, 3.2f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 6, 6, 4, 503);
                float drip = Fbm(u, v * 0.25f, 14, 3, 3, 613);
                float rib = MathF.Abs(MathF.Sin(u * MathF.PI * 20.0f));
                float seamY = MathF.Min(v * 2.0f % 1.0f, 1.0f - (v * 2.0f % 1.0f)) < 0.014f ? 1.0f : 0.0f;
                float grimeBottom = Math.Clamp((v - 0.68f) * 2.2f, 0.0f, 1.0f);
                float rustStreak = Math.Clamp((drip - 0.60f) * 2.6f, 0.0f, 1.0f);

                float c = 0.36f + n1 * 0.14f - grimeBottom * 0.11f - seamY * 0.09f;
                r = c * 0.95f + rustStreak * 0.12f;
                g = c * 1.03f + rustStreak * 0.05f;
                b = c * 1.00f;
                ao = 0.76f + rib * 0.24f - seamY * 0.40f;
                rough = 0.60f + n1 * 0.22f;
                metal = 0.10f;
                h = rib * 0.22f + n1 * 0.24f - seamY * 0.30f;
            });
            var matWall = await CreateAndSavePbrMaterialAsync($"{root}/mat/wall_bunker", pbrBase, wallTex);

            var wall07Tex = GeneratePbrTextures($"{root}/tex/wall_07", 512, 2.4f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 4, 701);
                float chip = Fbm(u, v, 20, 20, 3, 733);
                float stencil = SampleStencil07(u, v) * (chip > 0.20f ? 1.0f : 0.35f);
                float baseC = 0.34f + n1 * 0.12f;
                r = baseC * 0.95f * (1.0f - stencil) + (0.84f - n1 * 0.10f) * stencil;
                g = baseC * 1.02f * (1.0f - stencil) + (0.85f - n1 * 0.08f) * stencil;
                b = baseC * 0.99f * (1.0f - stencil) + (0.81f - n1 * 0.08f) * stencil;
                ao = 0.86f + n1 * 0.14f;
                rough = 0.58f + n1 * 0.18f;
                metal = 0.08f;
                h = n1 * 0.28f + stencil * 0.10f;
            });
            var matWall07 = await CreateAndSavePbrMaterialAsync($"{root}/mat/wall_07", pbrBase, wall07Tex);

            var vaultSteelTex = GeneratePbrTextures($"{root}/tex/vault_steel", 512, 3.6f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 6, 6, 4, 809);
                float n2 = Fbm(u, v, 20, 20, 3, 853);
                // Subtle localized rust grime rather than large red patches
                float rust = Math.Clamp((Fbm(u, v, 8, 8, 4, 887) - 0.62f) * 3.2f, 0.0f, 0.65f);
                // Rivet dots on 8x8 grid
                float rx = ((u * 8.0f) % 1.0f) - 0.5f;
                float ry = ((v * 8.0f) % 1.0f) - 0.5f;
                float rivet = (rx * rx + ry * ry) < 0.012f ? 1.0f : 0.0f;

                r = (0.20f + n1 * 0.12f) * (1.0f - rust) + (0.36f + n2 * 0.08f) * rust;
                g = (0.34f + n1 * 0.14f) * (1.0f - rust) + (0.24f + n2 * 0.06f) * rust;
                b = (0.43f + n1 * 0.15f) * (1.0f - rust) + (0.17f + n2 * 0.04f) * rust;
                ao = 0.82f + n1 * 0.18f;
                rough = 0.34f + rust * 0.36f + n2 * 0.14f;
                metal = 0.64f * (1.0f - rust * 0.55f);
                h = n1 * 0.25f + n2 * 0.12f + rivet * 0.42f;
            });
            var matVaultSteel = await CreateAndSavePbrMaterialAsync($"{root}/mat/vault_steel", pbrBase, vaultSteelTex);

            var hazardTex = GeneratePbrTextures($"{root}/tex/hazard_yellow", 512, 2.2f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float stripe = ((u * 5.0f + v * 5.0f) % 1.0f) < 0.56f ? 1.0f : 0.0f;
                float grime = Fbm(u, v, 10, 10, 4, 919);
                float chip = Math.Clamp((Fbm(u, v, 16, 16, 3, 953) - 0.68f) * 4.5f, 0.0f, 1.0f);
                float dirt = 0.78f + grime * 0.28f;
                r = (stripe > 0.5f ? 0.84f : 0.10f) * dirt * (1.0f - chip * 0.45f);
                g = (stripe > 0.5f ? 0.64f : 0.10f) * dirt * (1.0f - chip * 0.45f);
                b = (stripe > 0.5f ? 0.13f : 0.11f) * dirt * (1.0f - chip * 0.45f);
                ao = 0.84f + grime * 0.16f;
                rough = 0.36f + grime * 0.28f;
                metal = 0.22f + chip * 0.45f;
                h = grime * 0.20f + stripe * 0.06f - chip * 0.12f;
            });
            var matHazard = await CreateAndSavePbrMaterialAsync($"{root}/mat/hazard_yellow", pbrBase, hazardTex);

            var pipeRustTex = GeneratePbrTextures($"{root}/tex/pipe_rust", 512, 3.8f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 4, 1021);
                float n2 = Fbm(u, v, 24, 6, 3, 1061);
                float band = MathF.Sin(v * MathF.PI * 28.0f) * 0.5f + 0.5f;
                // Weathered oxidized industrial rust-brown (realistic, not saturated cherry red)
                r = 0.24f + n1 * 0.18f + n2 * 0.05f;
                g = 0.14f + n1 * 0.10f + n2 * 0.03f;
                b = 0.10f + n1 * 0.06f;
                ao = 0.76f + band * 0.24f;
                rough = 0.42f + n1 * 0.32f;
                metal = 0.58f - n1 * 0.20f;
                h = n1 * 0.35f + band * 0.18f;
            });
            var matPipeRust = await CreateAndSavePbrMaterialAsync($"{root}/mat/pipe_rust", pbrBase, pipeRustTex);

            var pipeTealTex = GeneratePbrTextures($"{root}/tex/pipe_teal", 512, 3.4f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 4, 1117);
                float rust = Math.Clamp((Fbm(u, v, 7, 7, 3, 1151) - 0.58f) * 3.5f, 0.0f, 0.80f);
                float rib = MathF.Sin(v * MathF.PI * 22.0f) * 0.5f + 0.5f;
                r = (0.16f + n1 * 0.09f) * (1.0f - rust) + 0.34f * rust;
                g = (0.34f + n1 * 0.13f) * (1.0f - rust) + 0.20f * rust;
                b = (0.41f + n1 * 0.15f) * (1.0f - rust) + 0.13f * rust;
                ao = 0.78f + rib * 0.22f;
                rough = 0.36f + rust * 0.38f + n1 * 0.16f;
                metal = 0.54f * (1.0f - rust * 0.5f);
                h = n1 * 0.28f + rib * 0.16f + rust * 0.14f;
            });
            var matPipeTeal = await CreateAndSavePbrMaterialAsync($"{root}/mat/pipe_teal", pbrBase, pipeTealTex);

            var pipeWhiteTex = GeneratePbrTextures($"{root}/tex/pipe_white", 512, 3.0f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 4, 1213);
                float wrap = MathF.Sin(v * MathF.PI * 32.0f) * 0.5f + 0.5f;
                float soot = Math.Clamp((n1 - 0.5f) * 1.4f, 0.0f, 1.0f);
                r = 0.72f - soot * 0.20f;
                g = 0.70f - soot * 0.21f;
                b = 0.65f - soot * 0.22f;
                ao = 0.82f + wrap * 0.18f;
                rough = 0.55f + n1 * 0.25f;
                metal = 0.12f;
                h = wrap * 0.25f + n1 * 0.20f;
            });
            var matPipeWhite = await CreateAndSavePbrMaterialAsync($"{root}/mat/pipe_white", pbrBase, pipeWhiteTex);

            var valveRedTex = GeneratePbrTextures($"{root}/tex/valve_red", 256, 2.6f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 3, 1301);
                float wear = Math.Clamp((n1 - 0.58f) * 3.8f, 0.0f, 1.0f);
                // Weathered industrial crimson-rust (grounded, not neon)
                r = 0.44f * (1.0f - wear * 0.38f) + 0.10f * n1;
                g = 0.13f + wear * 0.12f;
                b = 0.10f + wear * 0.10f;
                ao = 0.85f + n1 * 0.15f;
                rough = 0.34f + n1 * 0.28f;
                metal = 0.48f + wear * 0.32f;
                h = n1 * 0.25f;
            });
            var matValveRed = await CreateAndSavePbrMaterialAsync($"{root}/mat/valve_red", pbrBase, valveRedTex);

            var consoleYellowTex = GeneratePbrTextures($"{root}/tex/console_yellow", 512, 3.2f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 4, 1409);
                float corr = MathF.Sin(u * MathF.PI * 36.0f) * 0.5f + 0.5f;
                // Cleaner corrugated ochre-yellow steel with subtle bottom grime
                float rust = Math.Clamp((Fbm(u, v, 6, 6, 3, 1447) - 0.66f) * 3.0f, 0.0f, 0.55f);
                r = (0.74f - n1 * 0.10f) * (1.0f - rust) + 0.36f * rust;
                g = (0.59f - n1 * 0.10f) * (1.0f - rust) + 0.23f * rust;
                b = (0.19f - n1 * 0.05f) * (1.0f - rust) + 0.12f * rust;
                ao = 0.76f + corr * 0.24f;
                rough = 0.36f + rust * 0.34f + n1 * 0.14f;
                metal = 0.36f;
                h = corr * 0.42f + n1 * 0.16f;
            });
            var matConsoleYellow = await CreateAndSavePbrMaterialAsync($"{root}/mat/console_yellow", pbrBase, consoleYellowTex);

            var darkIronTex = GeneratePbrTextures($"{root}/tex/dark_iron", 256, 3.0f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 4, 1511);
                float c = 0.14f + n1 * 0.09f;
                r = c * 1.02f;
                g = c * 1.03f;
                b = c * 1.08f;
                ao = 0.78f + n1 * 0.22f;
                rough = 0.36f + n1 * 0.26f;
                metal = 0.72f;
                h = n1 * 0.30f;
            });
            var matDarkIron = await CreateAndSavePbrMaterialAsync($"{root}/mat/dark_iron", pbrBase, darkIronTex);

            var gaugeTex = GeneratePbrTextures($"{root}/tex/gauge_dial", 256, 1.5f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float dx = u - 0.5f;
                float dy = v - 0.5f;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float ang = MathF.Atan2(dy, dx);
                r = 0.88f; g = 0.86f; b = 0.80f;
                if (dist > 0.44f)
                {
                    r = 0.22f; g = 0.20f; b = 0.19f;
                }
                else if (dist > 0.34f && dist < 0.42f)
                {
                    float tick = MathF.Abs(MathF.Sin(ang * 12.0f));
                    if (tick > 0.92f) { r = 0.12f; g = 0.12f; b = 0.12f; }
                    else if (ang > -0.4f && ang < 0.8f) { r = 0.78f; g = 0.18f; b = 0.14f; }
                }
                // Needle pointing upper-right
                float needleLine = MathF.Abs(dx * 0.75f + dy * 0.66f);
                if (dist < 0.35f && needleLine < 0.018f && dx > -0.05f)
                {
                    r = 0.12f; g = 0.10f; b = 0.10f;
                }
                if (dist < 0.05f) { r = 0.22f; g = 0.16f; b = 0.12f; }
                ao = 1.0f;
                rough = 0.18f;
                metal = dist > 0.44f ? 0.85f : 0.05f;
                h = dist > 0.44f ? 0.6f : 0.1f;
            });
            var matGauge = await CreateAndSavePbrMaterialAsync($"{root}/mat/gauge_dial", pbrBase, gaugeTex);

            // Calibrated HDR emissive values so bloom reads cleanly without crushing auto-exposure
            var matEmissiveTube = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/emissive_tube", unlitBase, new Vector4(1.90f, 2.20f, 2.50f, 1.0f));
            var matEmissiveAmber = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/emissive_amber", unlitBase, new Vector4(1.42f, 0.82f, 0.24f, 1.0f));
            var matEmissiveCyan = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/emissive_cyan", unlitBase, new Vector4(0.85f, 1.65f, 2.20f, 1.0f));
            var matEmissiveRed = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/emissive_red", unlitBase, new Vector4(1.80f, 0.30f, 0.20f, 1.0f));

            // Volumetric Tyndall Light Shaft Texture & Additive Translucent Material Instances
            var shaftBase = await CreateLightShaftBaseMaterialAsync($"{root}/mat/light_shaft", unlitBase);
            const int beamTexSize = 256;
            var beamRgba = new byte[beamTexSize * beamTexSize * 4];
            for (int y = 0; y < beamTexSize; y++)
            {
                float v = (y + 0.5f) / beamTexSize;
                float fadeIn = MathF.Pow(Math.Clamp(v / 0.15f, 0.0f, 1.0f), 1.25f);
                float fadeOut = MathF.Pow(Math.Clamp(1.0f - v, 0.0f, 1.0f), 1.65f);
                for (int x = 0; x < beamTexSize; x++)
                {
                    float u = (x + 0.5f) / beamTexSize;
                    float edgeU = MathF.Pow(MathF.Max(0.0f, MathF.Sin(u * MathF.PI)), 2.6f);
                    float ray1 = Fbm(u, v * 0.08f, 4, 1, 2, 3101);
                    float ray2 = Fbm(u, v * 0.12f, 8, 2, 2, 3157);
                    float rays = 0.55f + 0.45f * Math.Clamp((ray1 * 0.65f + ray2 * 0.35f) * 1.4f - 0.15f, 0.0f, 1.0f);
                    float dust = 0.88f + 0.12f * Fbm(u, v, 6, 6, 3, 3209);
                    float alpha = Math.Clamp(edgeU * fadeIn * fadeOut * rays * dust, 0.0f, 1.0f);
                    int idx = (y * beamTexSize + x) * 4;
                    beamRgba[idx + 0] = 255;
                    beamRgba[idx + 1] = 255;
                    beamRgba[idx + 2] = 255;
                    beamRgba[idx + 3] = ToByte(alpha);
                }
            }
            var beamSrv = SaveSrvFromRgba($"{root}/tex/light_shaft", beamTexSize, beamTexSize, beamRgba, true, false);
            var matShaftCyan = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/shaft_cyan", shaftBase, new Vector4(0.34f, 0.76f, 1.02f, 0.55f), beamSrv);
            var matShaftAmber = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/shaft_amber", shaftBase, new Vector4(1.10f, 0.56f, 0.19f, 0.58f), beamSrv);
            var matShaftCool = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/shaft_cool", shaftBase, new Vector4(0.58f, 0.72f, 0.90f, 0.54f), beamSrv);

            // 2. Build Multi-Material Architectural Meshes

            // 2A. Chamber Shell (floor, grates, walls, "07" plaques, ceiling, trusses, light fixtures)
            var shell = new MultiAtomMeshBuilder();
            int sFloor = shell.AddMaterial(matFloor);
            int sWall = shell.AddMaterial(matWall);
            int sWall07 = shell.AddMaterial(matWall07);
            int sIron = shell.AddMaterial(matDarkIron);
            int sHazard = shell.AddMaterial(matHazard);
            int sTube = shell.AddMaterial(matEmissiveTube);
            int sAmber = shell.AddMaterial(matEmissiveAmber);
            int sCyan = shell.AddMaterial(matEmissiveCyan);

            // Main wet floor slab + side raised curbs + recessed metal drainage grates
            shell.AddBoxTiled(sFloor, new Vector3(0.0f, -0.10f, 2.0f), new Vector3(11.6f, 0.20f, 15.0f), 3.6f, 4.8f);
            // Crisp 3D slotted drainage grates & painted yellow safety lines flanking the wet concrete aisle
            for (int side = -1; side <= 1; side += 2)
            {
                float gx = side * 1.88f;
                shell.AddBox(sIron, new Vector3(gx - 0.30f, 0.012f, 2.0f), new Vector3(0.05f, 0.026f, 13.6f));
                shell.AddBox(sIron, new Vector3(gx + 0.30f, 0.012f, 2.0f), new Vector3(0.05f, 0.026f, 13.6f));
                for (float gz = -4.2f; gz <= 7.8f; gz += 0.16f)
                {
                    shell.AddBox(sIron, new Vector3(gx, 0.016f, gz), new Vector3(0.56f, 0.016f, 0.06f));
                }
                shell.AddBox(sHazard, new Vector3(gx - side * 0.39f, 0.009f, 2.0f), new Vector3(0.075f, 0.018f, 13.6f));
                shell.AddBox(sHazard, new Vector3(gx + side * 0.39f, 0.009f, 2.0f), new Vector3(0.075f, 0.018f, 13.6f));
            }

            // Enclosure walls + ceiling
            shell.AddBoxTiled(sWall, new Vector3(0.0f, 3.25f, 8.85f), new Vector3(11.8f, 6.7f, 0.35f), 3.0f, 2.0f);   // Back wall behind Vault 07
            shell.AddBoxTiled(sWall, new Vector3(-5.75f, 3.25f, 2.0f), new Vector3(0.35f, 6.7f, 14.6f), 4.0f, 2.0f);  // Left wall
            shell.AddBoxTiled(sWall, new Vector3(5.75f, 3.25f, 2.0f), new Vector3(0.35f, 6.7f, 14.6f), 4.0f, 2.0f);   // Right wall
            shell.AddBox(sWall, new Vector3(0.0f, 3.25f, -5.2f), new Vector3(11.8f, 6.7f, 0.35f));   // Rear wall behind camera
            shell.AddBox(sWall, new Vector3(0.0f, 6.55f, 2.0f), new Vector3(11.8f, 0.35f, 14.6f));   // Ceiling

            // Ceiling transverse structural steel I-beams
            for (float z = -3.0f; z <= 7.5f; z += 2.6f)
            {
                shell.AddBox(sIron, new Vector3(0.0f, 6.18f, z), new Vector3(11.2f, 0.32f, 0.24f));
                shell.AddBox(sIron, new Vector3(0.0f, 5.98f, z), new Vector3(11.2f, 0.07f, 0.42f));
            }

            // Twin "07" stencil plaques flanking the Vault 07 door
            shell.AddBox(sWall07, new Vector3(-3.55f, 3.85f, 8.64f), new Vector3(1.15f, 1.05f, 0.08f));
            shell.AddBox(sWall07, new Vector3(3.55f, 3.85f, 8.64f), new Vector3(1.15f, 1.05f, 0.08f));

            // Overhead fluorescent light housing & glowing bar above Vault 07
            shell.AddBox(sIron, new Vector3(0.10f, 5.56f, 8.10f), new Vector3(2.40f, 0.14f, 0.26f));
            shell.AddBox(sTube, new Vector3(0.10f, 5.45f, 8.08f), new Vector3(2.26f, 0.09f, 0.12f));

            // Left warm amber caged wall sconce
            shell.AddBox(sIron, new Vector3(-3.18f, 3.00f, 8.58f), new Vector3(0.46f, 0.68f, 0.16f));
            shell.AddBox(sAmber, new Vector3(-3.18f, 3.00f, 8.48f), new Vector3(0.32f, 0.50f, 0.10f));
            shell.AddBox(sIron, new Vector3(-3.18f, 3.00f, 8.42f), new Vector3(0.36f, 0.03f, 0.03f));
            shell.AddBox(sIron, new Vector3(-3.18f, 3.00f, 8.42f), new Vector3(0.03f, 0.54f, 0.03f));

            // Right cool cyan-white caged wall sconce
            shell.AddBox(sIron, new Vector3(3.26f, 3.00f, 8.58f), new Vector3(0.46f, 0.68f, 0.16f));
            shell.AddBox(sCyan, new Vector3(3.26f, 3.00f, 8.48f), new Vector3(0.32f, 0.50f, 0.10f));
            shell.AddBox(sIron, new Vector3(3.26f, 3.00f, 8.42f), new Vector3(0.36f, 0.03f, 0.03f));
            shell.AddBox(sIron, new Vector3(3.26f, 3.00f, 8.42f), new Vector3(0.03f, 0.54f, 0.03f));

            var umsShell = shell.SaveAsAssets($"{root}/mesh/chamber_shell", "Tidemark Vault 07 chamber shell\n");

            // 2B. Hero Vault 07 Circular Blast Door
            var vault = new MultiAtomMeshBuilder();
            int vSteel = vault.AddMaterial(matVaultSteel);
            int vIron = vault.AddMaterial(matDarkIron);
            int vHazard = vault.AddMaterial(matHazard);
            int vRed = vault.AddMaterial(matValveRed);
            int vRust = vault.AddMaterial(matPipeRust);

            var doorCenter = new Vector3(0.0f, 0.0f, 0.0f);
            // Heavy outer frame ring + recessed main steel disc
            vault.AddTorus(vSteel, doorCenter, 0.28f, 2.66f, Quaternion.Identity, 18, 48);
            vault.AddTorus(vIron, new Vector3(0, 0, -0.16f), 0.11f, 2.38f, Quaternion.Identity, 14, 48);
            vault.AddTorus(vSteel, new Vector3(0, 0, -0.18f), 0.08f, 1.56f, Quaternion.Identity, 12, 48);
            vault.AddCylinder(vSteel, new Vector3(0, 0, -0.10f), new Vector3(0, 0, 0.32f), 2.48f, 2.48f, 48);
            vault.AddCylinder(vIron, new Vector3(0, 0, -0.18f), new Vector3(0, 0, -0.06f), 0.82f, 0.88f, 32);

            // 24 perimeter rivets & alternating yellow/black outer hazard collar blocks
            for (int i = 0; i < 24; i++)
            {
                float a = (float)(i * Math.PI * 2.0 / 24.0);
                var qa = Quaternion.RotationAxis(Vector3.UnitZ, a);
                var bp = new Vector3(MathF.Cos(a) * 2.66f, MathF.Sin(a) * 2.66f, -0.26f);
                vault.AddCylinder(vIron, bp, bp + new Vector3(0, 0, 0.12f), 0.055f, 0.055f, 10);
                var rimBlock = new Vector3(MathF.Cos(a) * 2.38f, MathF.Sin(a) * 2.38f, -0.22f);
                vault.AddBox((i % 2 == 0) ? vHazard : vIron, rimBlock, new Vector3(0.20f, 0.24f, 0.14f), qa);
            }

            // 12 radial steel spokes + alternating yellow hazard clamp blocks around rim
            for (int i = 0; i < 12; i++)
            {
                float a = (float)(i * Math.PI * 2.0 / 12.0);
                var q = Quaternion.RotationAxis(Vector3.UnitZ, a);
                var spokeCenter = new Vector3(MathF.Cos(a) * 1.48f, MathF.Sin(a) * 1.48f, -0.18f);
                vault.AddBox(vIron, spokeCenter, new Vector3(1.48f, 0.14f, 0.14f), q);
                var blockCenter = new Vector3(MathF.Cos(a) * 1.98f, MathF.Sin(a) * 1.98f, -0.22f);
                vault.AddBox(vHazard, blockCenter, new Vector3(0.36f, 0.22f, 0.15f), q);
            }

            // Prominent red central 6-spoke wheel valve
            vault.AddCylinder(vIron, new Vector3(0, 0, -0.46f), new Vector3(0, 0, -0.14f), 0.13f, 0.17f, 18);
            vault.AddSpokedWheel(vRed, new Vector3(0, 0, -0.44f), 0.78f, 0.052f, 0.15f, 6, Quaternion.Identity);

            var umsVault = vault.SaveAsAssets($"{root}/mesh/vault_door", "Tidemark Vault 07 circular blast door\n");

            // 2C. Industrial Control Console Unit (reused Left & Right)
            var console = new MultiAtomMeshBuilder();
            int cYellow = console.AddMaterial(matConsoleYellow);
            int cIron = console.AddMaterial(matDarkIron);
            int cHazard = console.AddMaterial(matHazard);
            int cRed = console.AddMaterial(matValveRed);
            int cGauge = console.AddMaterial(matGauge);
            int cAmber = console.AddMaterial(matEmissiveAmber);
            int cRedGlow = console.AddMaterial(matEmissiveRed);

            // Base plinth + hazard strip
            console.AddBox(cIron, new Vector3(0, 0.42f, 0), new Vector3(0.92f, 0.84f, 0.86f));
            console.AddBox(cHazard, new Vector3(0, 0.88f, 0), new Vector3(0.96f, 0.10f, 0.90f));
            // Upper corrugated yellow cabinet + cap overhang
            console.AddBox(cYellow, new Vector3(0, 1.48f, 0), new Vector3(0.90f, 1.10f, 0.82f));
            console.AddBox(cYellow, new Vector3(0, 2.08f, 0), new Vector3(1.00f, 0.12f, 0.94f));
            // Front dark recessed control panel (facing -Z toward viewer)
            console.AddBox(cIron, new Vector3(0, 1.48f, -0.42f), new Vector3(0.72f, 0.86f, 0.06f));
            // Big red rotary switch knob + handle
            console.AddCylinder(cRed, new Vector3(0, 1.38f, -0.58f), new Vector3(0, 1.38f, -0.42f), 0.14f, 0.16f, 20);
            console.AddBox(cIron, new Vector3(0, 1.38f, -0.59f), new Vector3(0.24f, 0.055f, 0.05f), Quaternion.RotationAxis(Vector3.UnitZ, 0.45f));
            // Three top indicator buttons (1 glowing amber, 2 dark/red)
            console.AddSphere(cAmber, new Vector3(-0.20f, 1.76f, -0.46f), 0.055f, 12, 8);
            console.AddSphere(cRedGlow, new Vector3(0.0f, 1.76f, -0.46f), 0.045f, 12, 8);
            console.AddSphere(cIron, new Vector3(0.20f, 1.76f, -0.46f), 0.045f, 12, 8);
            // Bottom vent louver bar
            console.AddBox(cIron, new Vector3(0, 1.06f, -0.44f), new Vector3(0.54f, 0.10f, 0.04f));
            // Top caged glowing amber lantern
            console.AddBox(cIron, new Vector3(0.05f, 2.18f, -0.18f), new Vector3(0.28f, 0.08f, 0.28f));
            console.AddBox(cAmber, new Vector3(0.05f, 2.34f, -0.18f), new Vector3(0.20f, 0.26f, 0.20f));
            console.AddBox(cIron, new Vector3(0.05f, 2.50f, -0.18f), new Vector3(0.28f, 0.06f, 0.28f));
            // Pressure gauge on top-left pipe stem
            console.AddCylinder(cIron, new Vector3(-0.28f, 2.10f, -0.15f), new Vector3(-0.28f, 2.34f, -0.15f), 0.032f, 0.032f, 12);
            console.AddCylinder(cIron, new Vector3(-0.28f, 2.48f, -0.11f), new Vector3(-0.28f, 2.48f, -0.20f), 0.19f, 0.19f, 24);
            console.AddBox(cGauge, new Vector3(-0.28f, 2.48f, -0.21f), new Vector3(0.32f, 0.32f, 0.02f));

            var umsConsole = console.SaveAsAssets($"{root}/mesh/console_unit", "Tidemark industrial control console\n");

            // 2D. Yellow/Black Safety Handrails
            var rails = new MultiAtomMeshBuilder();
            int rHazard = rails.AddMaterial(matHazard);
            int rIron = rails.AddMaterial(matDarkIron);
            void AddRailRun(float x, float zStart, float zEnd)
            {
                float len = MathF.Abs(zEnd - zStart);
                float zMid = (zStart + zEnd) * 0.5f;
                // Top & mid horizontal yellow/black striped bars
                rails.AddCylinder(rHazard, new Vector3(x, 1.12f, zStart), new Vector3(x, 1.12f, zEnd), 0.042f, 0.042f, 14);
                rails.AddCylinder(rHazard, new Vector3(x, 0.62f, zStart), new Vector3(x, 0.62f, zEnd), 0.036f, 0.036f, 14);
                // Vertical posts + heavy dark footing blocks
                int postCount = Math.Max(2, (int)MathF.Ceiling(len / 1.55f) + 1);
                for (int i = 0; i < postCount; i++)
                {
                    float z = zStart + (zEnd - zStart) * (i / (float)(postCount - 1));
                    rails.AddBox(rIron, new Vector3(x, 0.11f, z), new Vector3(0.24f, 0.22f, 0.24f));
                    rails.AddCylinder(rHazard, new Vector3(x, 0.18f, z), new Vector3(x, 1.15f, z), 0.038f, 0.038f, 12);
                }
            }
            AddRailRun(-2.60f, -4.4f, 1.25f);
            AddRailRun(-2.60f, 2.55f, 7.60f);
            AddRailRun(2.60f, -4.4f, 2.40f);
            AddRailRun(2.60f, 3.70f, 7.60f);

            var umsRails = rails.SaveAsAssets($"{root}/mesh/handrails", "Tidemark yellow/black safety handrails\n");

            // 2E. Massive Layered Wall Pipes, Structural Columns & Red Wheel Valves
            var pipes = new MultiAtomMeshBuilder();
            int pRust = pipes.AddMaterial(matPipeRust);
            int pTeal = pipes.AddMaterial(matPipeTeal);
            int pWhite = pipes.AddMaterial(matPipeWhite);
            int pIron = pipes.AddMaterial(matDarkIron);
            int pRed = pipes.AddMaterial(matValveRed);

            void AddPipeWall(float side) // -1 = left, +1 = right
            {
                float baseX = side * 4.55f;
                // 4 massive horizontal pipe tiers
                (float y, float xOff, float rad, int mat)[] tiers = {
                    (1.15f, 0.20f, 0.34f, pRust),
                    (2.25f, 0.05f, 0.44f, pTeal),
                    (3.30f, 0.15f, 0.36f, pRust),
                    (4.15f, 0.35f, 0.22f, pWhite),
                };
                foreach (var t in tiers)
                {
                    float px = baseX - side * t.xOff;
                    pipes.AddCylinder(t.mat, new Vector3(px, t.y, -4.8f), new Vector3(px, t.y, 8.6f), t.rad, t.rad, 22);
                    for (float z = -3.6f; z <= 7.8f; z += 2.2f)
                    {
                        pipes.AddCylinder(pIron, new Vector3(px, t.y, z - 0.08f), new Vector3(px, t.y, z + 0.08f), t.rad * 1.15f, t.rad * 1.15f, 20);
                    }
                }
                // Small upper conduit bundle
                for (int k = 0; k < 3; k++)
                {
                    float px = baseX + side * 0.45f;
                    float py = 4.65f + k * 0.16f;
                    pipes.AddCylinder(pIron, new Vector3(px, py, -4.8f), new Vector3(px, py, 8.6f), 0.055f, 0.055f, 10);
                }
                // Vertical rusty H-beam structural columns
                float[] colZs = { -1.2f, 2.8f, 6.6f };
                foreach (float cz in colZs)
                {
                    pipes.AddBox(pRust, new Vector3(side * 3.72f, 3.15f, cz), new Vector3(0.32f, 6.3f, 0.32f));
                    pipes.AddBox(pIron, new Vector3(side * 3.72f, 0.12f, cz), new Vector3(0.48f, 0.24f, 0.48f));
                }
                // Prominent red wheel valves mounted on the mid-tier pipe facing inward
                var wheelRot = Quaternion.RotationAxis(Vector3.UnitY, side < 0 ? MathF.PI * 0.5f : -MathF.PI * 0.5f);
                float[] valveZs = { 0.45f, 4.90f };
                foreach (float vz in valveZs)
                {
                    float pipeX = baseX - side * 0.05f;
                    float wheelX = pipeX - side * 0.66f;
                    pipes.AddCylinder(pIron, new Vector3(pipeX, 2.25f, vz), new Vector3(wheelX, 2.25f, vz), 0.075f, 0.075f, 12);
                    pipes.AddSpokedWheel(pRed, new Vector3(wheelX, 2.25f, vz), 0.42f, 0.036f, 0.085f, 5, wheelRot);
                }
            }
            AddPipeWall(-1.0f);
            AddPipeWall(+1.0f);

            var umsPipes = pipes.SaveAsAssets($"{root}/mesh/pipe_walls", "Tidemark layered industrial pipe walls & valves\n");

            // 2F. Sweeping Overhead Ceiling Pipes, Cables & Exhaust Ducts
            var overhead = new MultiAtomMeshBuilder();
            int oRust = overhead.AddMaterial(matPipeRust);
            int oTeal = overhead.AddMaterial(matPipeTeal);
            int oIron = overhead.AddMaterial(matDarkIron);
            int oWhite = overhead.AddMaterial(matPipeWhite);

            // Sweeping segmented overhead pipe arcs across the top of the chamber
            for (int lane = 0; lane < 8; lane++)
            {
                float zStart = -1.2f + lane * 1.05f;
                float yDip = 5.28f + (lane % 3) * 0.18f;
                int mat = (lane == 1 || lane == 5) ? oTeal : ((lane == 2 || lane == 6) ? oRust : oIron);
                float rad = (lane == 1) ? 0.20f : (lane == 2 ? 0.15f : 0.065f);
                int segs = 12;
                Vector3 prev = Vector3.Zero;
                for (int s = 0; s <= segs; s++)
                {
                    float t = s / (float)segs;
                    float x = -4.6f + t * 9.2f;
                    float sag = MathF.Sin(t * MathF.PI) * (0.48f + (lane % 2) * 0.18f);
                    var pt = new Vector3(x, yDip + 0.52f - sag, zStart + MathF.Sin(t * MathF.PI) * 0.85f);
                    if (s > 0)
                        overhead.AddCylinder(mat, prev, pt, rad, rad, 14);
                    prev = pt;
                }
            }
            // Large angled vertical teal ventilation duct dropping from upper-right ceiling (signature detail from Image #1)
            overhead.AddCylinder(oTeal, new Vector3(2.9f, 6.5f, 3.8f), new Vector3(2.45f, 4.95f, 5.2f), 0.48f, 0.44f, 22);
            overhead.AddCylinder(oIron, new Vector3(2.48f, 5.02f, 5.13f), new Vector3(2.42f, 4.88f, 5.27f), 0.52f, 0.52f, 22);
            // Companion angled duct on upper-left
            overhead.AddCylinder(oTeal, new Vector3(-2.6f, 6.4f, 3.2f), new Vector3(-1.4f, 5.35f, 5.6f), 0.34f, 0.32f, 20);
            overhead.AddCylinder(oWhite, new Vector3(-4.2f, 5.6f, 0.0f), new Vector3(-1.8f, 5.8f, 7.2f), 0.16f, 0.16f, 16);

            var umsOverhead = overhead.SaveAsAssets($"{root}/mesh/ceiling_pipes", "Tidemark overhead ducts & cable bundles\n");

            // 2G. Volumetric Tyndall Light Shafts (overhead fluorescent, sconces, and angled upper beams)
            var shafts = new MultiAtomMeshBuilder();
            int shCool = shafts.AddMaterial(matShaftCool);
            int shAmber = shafts.AddMaterial(matShaftAmber);
            int shCyan = shafts.AddMaterial(matShaftCyan);

            // Overhead fluorescent light beam fan spilling softly down in front of the Vault 07 door
            shafts.AddLightBeamFan(shCool, new Vector3(0.05f, 5.32f, 7.65f), new Vector3(0.05f, 0.35f, 4.95f), 1.80f, 4.30f, 3);
            // Left warm amber sconce & upper-left diagonal Tyndall god-ray shafts (kept clear of the "07" plaque)
            shafts.AddLightBeamFan(shAmber, new Vector3(-3.18f, 2.95f, 8.05f), new Vector3(-2.25f, 0.15f, 5.35f), 0.42f, 2.10f, 3);
            shafts.AddLightBeamFan(shAmber, new Vector3(-3.85f, 5.65f, 1.85f), new Vector3(0.25f, 0.10f, 4.55f), 1.05f, 3.55f, 3);
            shafts.AddLightBeamFan(shAmber, new Vector3(-3.75f, 5.55f, -0.55f), new Vector3(-0.45f, 0.12f, 2.25f), 0.95f, 3.10f, 3);
            // Right cool cyan sconce & upper-right diagonal Tyndall shaft
            shafts.AddLightBeamFan(shCyan, new Vector3(3.26f, 2.95f, 8.05f), new Vector3(2.25f, 0.15f, 5.35f), 0.42f, 2.10f, 3);
            shafts.AddLightBeamFan(shCyan, new Vector3(3.75f, 5.65f, 2.15f), new Vector3(0.15f, 0.10f, 4.65f), 1.00f, 3.40f, 3);

            var umsShafts = shafts.SaveAsAssets($"{root}/mesh/light_shafts", "Tidemark volumetric Tyndall light shafts\n");

            // 2H. Industrial Hanging Pendant Lamp (pivot at ceiling mount (0,0,0) so rotation swings it like a pendulum)
            var pendant = new MultiAtomMeshBuilder();
            int plIron = pendant.AddMaterial(matDarkIron);
            int plBulb = pendant.AddMaterial(matEmissiveAmber);
            // Ceiling mount flange & swivel
            pendant.AddCylinder(plIron, new Vector3(0.0f, 0.0f, 0.0f), new Vector3(0.0f, -0.06f, 0.0f), 0.18f, 0.16f, 18);
            // Suspension rod
            pendant.AddCylinder(plIron, new Vector3(0.0f, -0.06f, 0.0f), new Vector3(0.0f, -1.96f, 0.0f), 0.024f, 0.024f, 12);
            // Socket cap + flared industrial shade
            pendant.AddCylinder(plIron, new Vector3(0.0f, -1.96f, 0.0f), new Vector3(0.0f, -2.10f, 0.0f), 0.10f, 0.10f, 18);
            pendant.AddCylinder(plIron, new Vector3(0.0f, -2.10f, 0.0f), new Vector3(0.0f, -2.32f, 0.0f), 0.12f, 0.44f, 24);
            // Glowing warm bulb tucked inside the shade
            pendant.AddSphere(plBulb, new Vector3(0.0f, -2.28f, 0.0f), 0.12f, 16, 12);
            var umsPendant = pendant.SaveAsAssets($"{root}/mesh/pendant_lamp", "Tidemark hanging industrial pendant lamp\n");

            // 3. Assemble Native TtScene
            var sceneRName = RName.GetRName($"{root}/tidemark{TtScene.AssetExt}", RName.ERNameType.Game);
            TtFileManager.SureDirectory(sceneRName.Address);

            var scene = await TtScene.BuildNewScene(TtTypeDesc.TypeOf(typeof(TtScene)), null, sceneRName, false);
            scene.NodeData.Name = "tidemark";
            scene.SceneData.UseInitialCamera = true;
            scene.SceneData.InitialCameraPosition = new DVector3(-0.24, 1.72, -4.15);
            scene.SceneData.InitialCameraLookAt = new DVector3(0.10, 2.14, 8.20);
            scene.SceneData.InitialCameraUp = Vector3.Up;
            scene.SceneData.HasSavedCullFilters = true;
            scene.SceneData.SavedCullFilters = 0;

            async TtTask<TtMeshNode> SpawnMesh(string name, RName ums, DVector3 pos, Quaternion rot, Vector3 scale)
            {
                var md = new TtMeshNode.TtMeshNodeData();
                md.Name = name;
                md.MeshName = ums;
                md.LightChannels = TtMaterial.ELightChannels.Channel1;
                var nd = await TtNode.SpawnNode<TtMeshNode>(scene, null, md, EBoundVolumeType.Box, typeof(TtPlacement));
                nd.Placement.SetTransform(in pos, in scale, in rot);
                nd.IsCastShadow = true;
                nd.IsAcceptShadow = true;
                return nd;
            }

            await SpawnMesh("ChamberShell", umsShell, DVector3.Zero, Quaternion.Identity, Vector3.One);
            await SpawnMesh("Vault07Door", umsVault, new DVector3(0.0, 2.48, 8.38), Quaternion.Identity, Vector3.One);
            var consoleLeft = await SpawnMesh("ConsoleLeft", umsConsole, new DVector3(-2.45, 0.0, 1.85), Quaternion.RotationAxis(Vector3.UnitY, 0.16f), Vector3.One);
            var consoleRight = await SpawnMesh("ConsoleRight", umsConsole, new DVector3(2.45, 0.0, 3.05), Quaternion.RotationAxis(Vector3.UnitY, -0.18f), Vector3.One);
            await SpawnMesh("Handrails", umsRails, DVector3.Zero, Quaternion.Identity, Vector3.One);
            await SpawnMesh("PipeWalls", umsPipes, DVector3.Zero, Quaternion.Identity, Vector3.One);
            await SpawnMesh("CeilingPipes", umsOverhead, DVector3.Zero, Quaternion.Identity, Vector3.One);

            var pendantNode = await SpawnMesh("PendantLamp", umsPendant, new DVector3(0.0, 6.38, 3.25), Quaternion.Identity, Vector3.One);
            pendantNode.BehaviorName = RName.GetRName("tutorials/tidemark/pendant_swing.cs", RName.ERNameType.Game);

            var shaftsData = new TtMeshNode.TtMeshNodeData { Name = "LightShafts", MeshName = umsShafts };
            var shaftsNode = await TtNode.SpawnNode<TtMeshNode>(scene, null, shaftsData, EBoundVolumeType.Box, typeof(TtPlacement));
            shaftsNode.Placement.SetTransform(DVector3.Zero, Vector3.One, Quaternion.Identity);
            shaftsNode.IsCastShadow = false;
            shaftsNode.IsAcceptShadow = false;
            shaftsNode.LightChannels = TtMaterial.ELightChannels.Channel1;

            // Dramatic Teal & Orange Industrial Lighting
            async TtTask SpawnPointLight(string name, DVector3 pos, Vector3 color, float intensity, float radius, bool castShadow = false, TtNode parent = null)
            {
                var ld = new TtPointLightNode.TtLightNodeData
                {
                    Name = name,
                    Color = color,
                    Intensity = intensity,
                    Radius = radius,
                    CastShadow = castShadow,
                    ShadowBias = 0.025f,
                    LightChannels = TtMaterial.ELightChannels.Channel1,
                };
                await TtPointLightNode.AddPointLightNode(scene.World, parent ?? scene, ld, pos);
            }

            await SpawnPointLight("Light_OverheadFluorescent", new DVector3(0.1, 4.95, 6.85), new Vector3(0.86f, 0.95f, 1.00f), 38.0f, 15.0f);
            await SpawnPointLight("Light_VaultFaceFill", new DVector3(0.0, 2.55, 5.20), new Vector3(0.72f, 0.86f, 0.96f), 30.0f, 13.0f);
            await SpawnPointLight("Light_LeftSconceWarm", new DVector3(-3.15, 3.15, 7.05), new Vector3(1.00f, 0.54f, 0.18f), 24.0f, 11.5f, true);
            await SpawnPointLight("Light_RightSconceCyan", new DVector3(3.20, 3.15, 7.05), new Vector3(0.40f, 0.82f, 1.00f), 26.0f, 11.5f, true);
            await SpawnPointLight("Light_ConsoleLeftAmber", new DVector3(0.05, 2.55, -0.18), new Vector3(1.00f, 0.58f, 0.22f), 15.0f, 10.0f, false, consoleLeft);
            await SpawnPointLight("Light_ConsoleRightAmber", new DVector3(0.05, 2.55, -0.18), new Vector3(1.00f, 0.62f, 0.26f), 14.0f, 10.0f, false, consoleRight);
            await SpawnPointLight("Light_PendantLamp", new DVector3(0.0, -2.46, 0.0), new Vector3(1.00f, 0.72f, 0.36f), 26.0f, 11.5f, true, pendantNode);
            await SpawnPointLight("Light_ForegroundAmberKey", new DVector3(-3.15, 3.55, -2.00), new Vector3(1.00f, 0.52f, 0.20f), 34.0f, 12.0f, true);
            await SpawnPointLight("Light_RightPipesTeal", new DVector3(3.15, 3.45, -1.20), new Vector3(0.34f, 0.76f, 0.98f), 32.0f, 12.0f, true);
            await SpawnPointLight("Light_FloorSheenWarm", new DVector3(-1.15, 1.55, -0.50), new Vector3(1.00f, 0.58f, 0.26f), 6.0f, 9.0f);
            await SpawnPointLight("Light_FloorSheenCyan", new DVector3(1.25, 1.55, 2.30), new Vector3(0.40f, 0.82f, 1.00f), 5.5f, 9.0f);

            // Balanced hemisphere ambient fill (SkyShading scales with SunLightIntensity * 0.2) + industrial haze
            var sunData = new TtSunNode.TtSunNodeData { Name = "SunAmbient" };
            sunData.DirectionLight.SunLightColor = new Vector3(0.36f, 0.44f, 0.52f);
            sunData.DirectionLight.SunLightIntensity = 1.65f;
            sunData.DirectionLight.SkyLightColor = new Vector3(0.50f, 0.60f, 0.70f);
            sunData.DirectionLight.GroundLightColor = new Vector3(0.36f, 0.30f, 0.24f);
            var sun = await TtNode.SpawnNode<TtSunNode>(scene, null, sunData, EBoundVolumeType.Box, typeof(TtPlacement));
            sun.Placement.Quat = Quaternion.RotationYawPitchRoll(0.4f, 0.8f, 0.0f);

            var fogData = new TtHeightFogNode.TtHeightFogNodeData
            {
                Name = "HeightFog",
                Enable = true,
                FogColor = new Color3f(0.07f, 0.11f, 0.14f),
                FogDensity = 0.017f,
                StartDistance = 2.2f,
                FogEnd = 28.0f,
                FogHeightFalloff = 0.08f,
                InscatterColor = new Color3f(0.92f, 0.60f, 0.30f),
            };
            await TtNode.SpawnNode<TtHeightFogNode>(scene, null, fogData, EBoundVolumeType.None, typeof(TtPlacement));

            // Register AMeta & Save Scene
            var tidemarkNodesDir = TtFileManager.CombinePath(sceneRName.Address, "nodes");
            if (System.IO.Directory.Exists(tidemarkNodesDir))
                System.IO.Directory.Delete(tidemarkNodesDir, true);
            var sceneMeta = sceneRName.AMeta as TtSceneAMeta ?? new TtSceneAMeta();
            sceneMeta.SetAssetName(sceneRName);
            sceneMeta.AssetId = IAssetMeta.AcquireAssetId(sceneRName);
            sceneMeta.TypeStr = TtTypeDesc.TypeOf(typeof(TtScene)).TypeString;
            sceneMeta.Description = "Tidemark Vault 07 industrial floodgate showcase scene\n";
            TtEngine.Instance.AssetMetaManager.RegAsset(sceneMeta);
            scene.SaveAssetTo(sceneRName);
            scene.DisposeWithChildren();

            return $"built {sceneRName}";
        }

        #endregion

        #region Scene 2: Signal (Sci-Fi Circular Portal Character Showcase Bay)

        public static async TtTask<string> BuildSignalSceneAsync()
        {
            const string root = "tutorials/signal";
            var pbrBase = await RName.GetRName("material/pbr.material", RName.ERNameType.Engine).GetAsset<TtMaterial>();
            var unlitBase = await RName.GetRName("material/dft_unlit.material", RName.ERNameType.Engine).GetAsset<TtMaterial>();

            // 1. Sleek Sci-Fi Metallic Materials + 1024x1024 Radial Tech-Ring Emissive Texture
            var panelTex = GeneratePbrTextures($"{root}/tex/scifi_panel", 512, 2.6f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 8, 8, 3, 2101);
                float gx = MathF.Min(u * 4.0f % 1.0f, 1.0f - (u * 4.0f % 1.0f));
                float gy = MathF.Min(v * 4.0f % 1.0f, 1.0f - (v * 4.0f % 1.0f));
                float seam = (gx < 0.012f || gy < 0.012f) ? 1.0f : 0.0f;
                float c = 0.34f + n1 * 0.08f - seam * 0.10f;
                r = c * 0.88f;
                g = c * 1.00f;
                b = c * 1.18f;
                ao = 1.0f - seam * 0.48f;
                rough = 0.30f + n1 * 0.14f;
                metal = 0.45f;
                h = 0.4f - seam * 0.32f + n1 * 0.08f;
            });
            var matPanel = await CreateAndSavePbrMaterialAsync($"{root}/mat/scifi_panel", pbrBase, panelTex);

            var darkTrimTex = GeneratePbrTextures($"{root}/tex/scifi_dark", 256, 2.0f, (float u, float v, int x, int y, out float r, out float g, out float b, out float ao, out float rough, out float metal, out float h) =>
            {
                float n1 = Fbm(u, v, 6, 6, 3, 2203);
                r = 0.17f + n1 * 0.06f;
                g = 0.21f + n1 * 0.07f;
                b = 0.27f + n1 * 0.08f;
                ao = 0.94f;
                rough = 0.24f + n1 * 0.12f;
                metal = 0.48f;
                h = n1 * 0.15f;
            });
            var matDark = await CreateAndSavePbrMaterialAsync($"{root}/mat/scifi_dark", pbrBase, darkTrimTex);

            // 1024x1024 Radial Sci-Fi Tech Dial Texture (cyan rings + amber/white radial tick marks)
            const int dialSize = 1024;
            var dialRgba = new byte[dialSize * dialSize * 4];
            for (int y = 0; y < dialSize; y++)
            {
                float dy = (y + 0.5f) / dialSize * 2.0f - 1.0f;
                for (int x = 0; x < dialSize; x++)
                {
                    float dx = (x + 0.5f) / dialSize * 2.0f - 1.0f;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float ang = MathF.Atan2(dy, dx);
                    if (ang < 0) ang += MathF.PI * 2.0f;

                    float r = 0.09f, g = 0.13f, b = 0.19f;
                    // Silky overhead cyan-white spotlight halo at 12 o'clock inside the deep slate disc
                    if (dist < 0.61f)
                    {
                        float topGlow = Math.Clamp(1.0f - MathF.Sqrt(dx * dx + (dy + 0.52f) * (dy + 0.52f)) * 1.05f, 0.0f, 1.0f);
                        topGlow = topGlow * topGlow;
                        r += topGlow * 0.36f;
                        g += topGlow * 0.58f;
                        b += topGlow * 0.72f;
                    }
                    // Concentric cyan tech rings
                    bool ring1 = MathF.Abs(dist - 0.615f) < 0.008f;
                    bool ring2 = MathF.Abs(dist - 0.855f) < 0.012f;
                    bool ring3 = MathF.Abs(dist - 0.945f) < 0.009f;
                    if (ring1 || ring2 || ring3)
                    {
                        r = 0.28f; g = 0.68f; b = 0.86f;
                    }
                    // Fine radial graduation tick marks between r=0.68..0.77
                    if (dist > 0.69f && dist < 0.78f)
                    {
                        float seg = (ang / (MathF.PI * 2.0f)) * 120.0f;
                        float frac = seg - MathF.Floor(seg);
                        int idxSeg = (int)MathF.Floor(seg);
                        if (frac < 0.24f)
                        {
                            bool isMajor = (idxSeg % 10 == 0);
                            if (isMajor || dist < 0.745f)
                            {
                                bool amber = (idxSeg % 7 == 0) || (idxSeg % 11 == 0);
                                if (amber) { r = 1.00f; g = 0.66f; b = 0.18f; }
                                else { r = 0.78f; g = 0.92f; b = 1.00f; }
                            }
                        }
                    }
                    // Outer segmented arc highlights
                    if (dist > 0.89f && dist < 0.925f)
                    {
                        float arcSeg = (ang / (MathF.PI * 2.0f)) * 16.0f;
                        float af = arcSeg - MathF.Floor(arcSeg);
                        int ai = (int)MathF.Floor(arcSeg);
                        if (af > 0.15f && af < 0.85f && (ai % 2 == 0))
                        {
                            r = 0.22f; g = 0.74f; b = 0.98f;
                        }
                    }

                    int idx = (y * dialSize + x) * 4;
                    dialRgba[idx + 0] = ToByte(r);
                    dialRgba[idx + 1] = ToByte(g);
                    dialRgba[idx + 2] = ToByte(b);
                    dialRgba[idx + 3] = 255;
                }
            }
            var dialSrv = SaveSrvFromRgba($"{root}/tex/portal_dial", dialSize, dialSize, dialRgba, true, false);
            // Calibrated emissive levels so radial ticks, gunmetal bays & hero soldier read crisply without blowout
            var matDial = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/portal_dial", unlitBase, new Vector4(0.86f, 0.92f, 1.00f, 1.0f), dialSrv);
            var matCyanGlow = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/glow_cyan", unlitBase, new Vector4(0.36f, 1.02f, 1.35f, 1.0f));
            var matAmberGlow = await CreateAndSaveEmissiveMaterialAsync($"{root}/mat/glow_amber", unlitBase, new Vector4(1.25f, 0.78f, 0.28f, 1.0f));

            // 2. Build Sci-Fi Showcase Bay Geometry
            var bay = new MultiAtomMeshBuilder();
            int bPanel = bay.AddMaterial(matPanel);
            int bDark = bay.AddMaterial(matDark);
            int bDial = bay.AddMaterial(matDial);
            int bCyan = bay.AddMaterial(matCyanGlow);
            int bAmber = bay.AddMaterial(matAmberGlow);

            // Floor & dark recessed pit
            bay.AddBox(bDark, new Vector3(0.0f, -0.12f, 0.5f), new Vector3(11.0f, 0.24f, 10.0f));
            // Circular turntable platform (base cylinder + illuminated radial dial plate + metallic bevel ring)
            var horizRot = Quaternion.RotationAxis(Vector3.UnitX, MathF.PI * 0.5f);
            bay.AddCylinder(bDark, new Vector3(0, 0.0f, 0), new Vector3(0, 0.22f, 0), 2.25f, 2.18f, 48);
            bay.AddTorus(bPanel, new Vector3(0, 0.22f, 0), 0.07f, 2.18f, horizRot, 14, 48);
            bay.AddTorus(bCyan, new Vector3(0, 0.23f, 0), 0.018f, 2.06f, horizRot, 10, 48);
            // Glossy turntable top + radial dial inlay
            bay.AddBox(bDial, new Vector3(0, 0.224f, 0), new Vector3(3.92f, 0.014f, 3.92f));
            bay.AddCylinder(bDark, new Vector3(0, 0.226f, 0), new Vector3(0, 0.234f, 0), 1.18f, 1.18f, 48);
            bay.AddTorus(bCyan, new Vector3(0, 0.236f, 0), 0.012f, 1.20f, horizRot, 10, 48);

            // Massive concentric circular portal backdrop at Z = 2.65
            var portalCenter = new Vector3(0.0f, 2.45f, 2.65f);
            bay.AddBox(bDark, new Vector3(0.0f, 2.8f, 2.90f), new Vector3(11.0f, 6.4f, 0.30f));
            bay.AddBox(bDial, new Vector3(0.0f, 2.45f, 2.70f), new Vector3(5.30f, 5.30f, 0.06f));
            bay.AddTorus(bPanel, new Vector3(0.0f, 2.45f, 2.56f), 0.20f, 2.62f, Quaternion.Identity, 16, 56);
            bay.AddTorus(bDark, new Vector3(0.0f, 2.45f, 2.48f), 0.12f, 2.24f, Quaternion.Identity, 14, 56);
            bay.AddTorus(bCyan, new Vector3(0.0f, 2.45f, 2.50f), 0.020f, 2.42f, Quaternion.Identity, 12, 56);
            bay.AddTorus(bCyan, new Vector3(0.0f, 2.45f, 2.52f), 0.016f, 1.66f, Quaternion.Identity, 10, 48);

            // Iconic curved radial ribbed metallic armor fins flanking the outer perimeter of the portal ring
            bay.AddTorus(bPanel, new Vector3(0.0f, 2.45f, 2.66f), 0.14f, 3.88f, Quaternion.Identity, 14, 56);
            bay.AddTorus(bDark, new Vector3(0.0f, 2.45f, 2.62f), 0.10f, 3.22f, Quaternion.Identity, 12, 56);
            for (int i = 0; i < 28; i++)
            {
                float a = (float)(i * Math.PI * 2.0 / 28.0);
                var q = Quaternion.RotationAxis(Vector3.UnitZ, a);
                var finCenter = new Vector3(MathF.Cos(a) * 3.28f, 2.45f + MathF.Sin(a) * 3.28f, 2.60f);
                bay.AddBox(bPanel, finCenter, new Vector3(1.22f, 0.15f, 0.26f), q);
                var innerRib = new Vector3(MathF.Cos(a) * 2.86f, 2.45f + MathF.Sin(a) * 2.86f, 2.48f);
                bay.AddBox(bDark, innerRib, new Vector3(0.26f, 0.08f, 0.16f), q);
            }

            // Flanking architectural angled side walls with ribs, steps, and warm-left / cool-right vertical light pillars
            for (int side = -1; side <= 1; side += 2)
            {
                float sx = side * 3.76f;
                bay.AddBox(bPanel, new Vector3(sx, 2.8f, 0.4f), new Vector3(0.55f, 6.2f, 6.2f));
                // Vertical dark metallic frame column framing the recessed light pillar
                bay.AddBox(bDark, new Vector3(side * 3.38f, 2.8f, -0.92f), new Vector3(0.22f, 5.6f, 0.24f));
                bay.AddBox(bDark, new Vector3(side * 3.38f, 2.8f, -0.22f), new Vector3(0.22f, 5.6f, 0.24f));
                // Stepped side catwalk + cyan trim strip
                bay.AddBox(bPanel, new Vector3(side * 2.92f, 0.22f, 0.4f), new Vector3(1.38f, 0.44f, 5.2f));
                bay.AddBox(bCyan, new Vector3(side * 2.28f, 0.45f, 0.4f), new Vector3(0.032f, 0.028f, 5.0f));
                bay.AddBox(bCyan, new Vector3(side * 2.88f, 0.45f, 0.4f), new Vector3(0.025f, 0.022f, 5.0f));
                // 3 signature floating horizontal metallic louver fins on lower side bay
                for (int k = 0; k < 3; k++)
                {
                    bay.AddBox(bPanel, new Vector3(side * 3.12f, 0.78f + k * 0.20f, 1.35f), new Vector3(0.76f, 0.055f, 0.36f));
                }
                // Sleek recessed vertical light strip (Warm Amber on Left, Cool Ice-Cyan on Right!)
                int glowMat = side < 0 ? bAmber : bCyan;
                bay.AddBox(glowMat, new Vector3(side * 3.42f, 2.65f, -0.57f), new Vector3(0.09f, 4.40f, 0.24f));
            }

            var umsBay = bay.SaveAsAssets($"{root}/mesh/signal_bay", "Signal sci-fi portal character showcase bay\n");

            // 3. Assemble Native TtScene
            var sceneRName = RName.GetRName($"{root}/signal{TtScene.AssetExt}", RName.ERNameType.Game);
            TtFileManager.SureDirectory(sceneRName.Address);
            var scene = await TtScene.BuildNewScene(TtTypeDesc.TypeOf(typeof(TtScene)), null, sceneRName, false);
            scene.NodeData.Name = "signal";
            scene.SceneData.UseInitialCamera = true;
            scene.SceneData.InitialCameraPosition = new DVector3(0.0, 1.34, -3.55);
            scene.SceneData.InitialCameraLookAt = new DVector3(0.0, 1.18, 0.60);
            scene.SceneData.InitialCameraUp = Vector3.Up;
            scene.SceneData.HasSavedCullFilters = true;
            scene.SceneData.SavedCullFilters = 0;

            var bayData = new TtMeshNode.TtMeshNodeData { Name = "SignalBay", MeshName = umsBay };
            var bayNode = await TtNode.SpawnNode<TtMeshNode>(scene, null, bayData, EBoundVolumeType.Box, typeof(TtPlacement));
            bayNode.Placement.SetTransform(DVector3.Zero, Vector3.One, Quaternion.Identity);
            bayNode.IsCastShadow = true;
            bayNode.IsAcceptShadow = true;

            // Hero Sci-Fi Armored Soldier (Belica at true meter scale + live combat-ready animation!)
            var belicaRName = RName.GetRName("project_factory/belica/belica.ums", RName.ERNameType.Game);
            if (RName.IsExist(belicaRName))
            {
                var heroData = new TtMeshNode.TtMeshNodeData { Name = "HeroSoldier", MeshName = belicaRName };
                var heroNode = await TtNode.SpawnNode<TtMeshNode>(scene, null, heroData, EBoundVolumeType.Box, typeof(TtPlacement));
                // Dynamic 3/4 aiming combat stance angled toward screen-left so weapon silhouette & face both read crisply
                heroNode.Placement.SetTransform(new DVector3(0.0, 0.235, 0.0), Vector3.One, Quaternion.RotationAxis(Vector3.UnitY, 0.58f));
                heroNode.IsCastShadow = true;
                heroNode.IsAcceptShadow = true;

                var animClipRName = RName.GetRName("project_factory/belica/animations/rmb_loop.animclip", RName.ERNameType.Game);
                if (!RName.IsExist(animClipRName))
                    animClipRName = RName.GetRName("project_factory/belica/animations/heroselect_idle.animclip", RName.ERNameType.Game);
                if (RName.IsExist(animClipRName))
                {
                    var animData = new TtSkeletonAnimPlayNode.TtSkeletonAnimPlayNodeData
                    {
                        Name = "HeroAnim",
                        AnimatinName = animClipRName,
                        RootMotionMode = ERootMotionMode.Ignore,
                    };
                    await TtSkeletonAnimPlayNode.AddSkeletonAnimPlayNode(
                        scene.World, heroNode, animData, EBoundVolumeType.Box, typeof(TtIdentityPlacement));
                }
            }

            async TtTask SpawnLight(string name, DVector3 pos, Vector3 color, float intensity, float radius)
            {
                var ld = new TtPointLightNode.TtLightNodeData { Name = name, Color = color, Intensity = intensity, Radius = radius };
                await TtPointLightNode.AddPointLightNode(scene.World, scene, ld, pos);
            }

            // Balanced studio portrait lighting: crisp rim highlights on white armor + rich wash on curved metallic side bays
            await SpawnLight("Light_TopPortalRim", new DVector3(0.0, 3.85, 1.45), new Vector3(0.58f, 0.86f, 1.00f), 11.0f, 11.0f);
            await SpawnLight("Light_LeftAmberKey", new DVector3(-2.95, 2.05, -0.65), new Vector3(1.00f, 0.62f, 0.24f), 12.5f, 9.5f);
            await SpawnLight("Light_RightCyanRim", new DVector3(2.95, 2.05, -0.65), new Vector3(0.30f, 0.82f, 1.00f), 13.5f, 9.5f);
            await SpawnLight("Light_FrontHeroFill", new DVector3(-0.35, 1.75, -2.90), new Vector3(0.86f, 0.91f, 0.98f), 4.0f, 8.5f);
            await SpawnLight("Light_LeftBayWash", new DVector3(-2.65, 2.55, 1.50), new Vector3(1.00f, 0.58f, 0.22f), 13.0f, 7.2f);
            await SpawnLight("Light_RightBayWash", new DVector3(2.65, 2.55, 1.50), new Vector3(0.28f, 0.78f, 1.00f), 13.0f, 7.2f);

            // Directional studio key light for crisp character shadow onto turntable + rich metallic IBL hemisphere
            var sigSunData = new TtSunNode.TtSunNodeData { Name = "StudioKeyLight" };
            sigSunData.DirectionLight.SunLightColor = new Vector3(0.76f, 0.84f, 0.94f);
            sigSunData.DirectionLight.SunLightIntensity = 1.10f;
            sigSunData.DirectionLight.SkyLightColor = new Vector3(0.42f, 0.52f, 0.66f);
            sigSunData.DirectionLight.GroundLightColor = new Vector3(0.24f, 0.22f, 0.22f);
            var sigSun = await TtNode.SpawnNode<TtSunNode>(scene, null, sigSunData, EBoundVolumeType.Box, typeof(TtPlacement));
            sigSun.Placement.Quat = Quaternion.RotationYawPitchRoll(-0.42f, 1.02f, 0.0f);

            var signalNodesDir = TtFileManager.CombinePath(sceneRName.Address, "nodes");
            if (System.IO.Directory.Exists(signalNodesDir))
                System.IO.Directory.Delete(signalNodesDir, true);
            var sceneMeta = sceneRName.AMeta as TtSceneAMeta ?? new TtSceneAMeta();
            sceneMeta.SetAssetName(sceneRName);
            sceneMeta.AssetId = IAssetMeta.AcquireAssetId(sceneRName);
            sceneMeta.TypeStr = TtTypeDesc.TypeOf(typeof(TtScene)).TypeString;
            sceneMeta.Description = "Signal sci-fi portal character showcase scene\n";
            TtEngine.Instance.AssetMetaManager.RegAsset(sceneMeta);
            scene.SaveAssetTo(sceneRName);
            scene.DisposeWithChildren();

            return $"built {sceneRName}";
        }

        #endregion
    }
}
