using System;
using EngineNS;
using EngineNS.Bricks.CodeBuilder.ShaderNode;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Control;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Var;
using EngineNS.Graphics.Pipeline.Shader;

namespace ProjectCooker.Command
{
    /// <summary>
    /// SvtMaterial 子命令: 程序化生成一张"使用 SVT"的验证材质, 并做一次存盘/回读自检。
    ///
    /// 图结构 (与材质编辑器里手搭的完全一致):
    ///   Var.Texture2D(IsVirtual=true) --texture--> SvtSampleNode --rgb--> Output."Albedo "
    /// SvtSampleNode.PoolFamily 决定编译期选池入口:
    ///   Auto → SVT_SampleAndRequest
    ///   BC1/BC3/BC5/BC7 → SVT_SampleAndRequest_BC1|BC3|BC5|BC7
    /// 默认 Auto: 池族必须和 srv 真实的 cooked 格式一致 (例如 mtl_texture0.srv 是 BC1),
    /// 写错族会从错误的池采样 —— 格式不确定就用 Auto, 运行期按 FSvtDesc.PoolFamily 选。
    /// 自检: SaveAssetTo 内部的 GenMateralGraphCode 走的正是 GraphXMLString 反序列化出来的图,
    /// 所以 HLSLCode 里出现对应入口名 = 序列化/反序列化/节点枚举/后端函数名解析 全链路 OK。
    ///
    /// TexId=1 时换一条路径: 不挂 Texture2D 资产节点, 首参由 TtMaterialExtraUintNode
    /// (GetMaterialExtraUint(offset), cbPerMaterial 扩展数据)直接喂 texId:
    ///   TtMaterialExtraUintNode --Value--> SvtSampleTexIdNode --rgb--> Output."Albedo "
    /// 验证的是“离线已知 texId 直接采样”: HLSL 入口名不变 (节点把 C# 占位名的 TexId 尾缀去掉了),
    /// GetMaterialExtraUint 来自 MaterialExtraData.cginc。
    ///
    /// 用法: TitanCMD ExeCmd=SvtMaterial
    ///        [Asset=tutorials/material/svt_sample.material] [Tex=tutorials/material/mtl_texture0.srv]
    ///        [Pool=BC1|BC3|BC5|BC7|Auto] [TexId=1] [Svt=1]
    /// </summary>
    class TtSvtMaterial : TtCookCommand
    {
        const string DefaultAsset = "tutorials/material/svt_sample.material";
        const string DefaultTexIdAsset = "tutorials/material/svt_texid_sample.material";
        const string DefaultTex = "tutorials/material/mtl_texture0.srv";

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var useTexId = TtTextureToRawSource.IsSwitchOn(FindArgument(args, "TexId="));
            var assetName = FindArgument(args, "Asset=");
            if (string.IsNullOrEmpty(assetName))
                assetName = useTexId ? DefaultTexIdAsset : DefaultAsset;
            var texName = FindArgument(args, "Tex=");
            if (string.IsNullOrEmpty(texName))
                texName = DefaultTex;
            var pool = ParsePool(FindArgument(args, "Pool="));

            var rn = RName.GetRName(assetName, RName.ERNameType.Game);
            var texRn = RName.GetRName(texName, RName.ERNameType.Game);
            Console.WriteLine($"SvtMaterial: {rn} tex={texRn} pool={pool} texIdMode={useTexId}");

            var methodName = useTexId ? "SVT_SampleAndRequestTexId" : "SVT_SampleAndRequest";
            var method = TtEngine.Instance.MaterialMethodManager.GetMethod(methodName);
            if (method == null)
            {
                Console.Error.WriteLine($"SvtMaterial: method {methodName} not found (HLSLMethod 未登记?)");
                return 1;
            }

            // ---- 建图 ----
            var graph = new TtMaterialGraph()
            {
                AssetName = rn,
                GraphName = "SvtTutorial",
            };
            var output = TtMaterialOutput.NewNode(graph);
            graph.AddNode(output);

            SvtSampleNode svtNode;
            if (useTexId)
            {
                // texId 源: cbPerMaterial 的扩展数据窗口 (offset 就是 Details 里配的那个)
                var texIdNode = new TtMaterialExtraUintNode()
                {
                    UserData = graph,
                    Position = new Vector2(-420, 0),
                };
                graph.AddNode(texIdNode);

                svtNode = new SvtSampleTexIdNode()
                {
                    UserData = graph,
                    PoolFamily = pool,
                    Position = new Vector2(-160, -20),
                };
                svtNode.MethodDeclString = method.GetMethodDeclareString(true);
                graph.AddNode(svtNode);

                graph.AddLink(texIdNode, "Value", svtNode, "texture");
            }
            else
            {
                // IsVirtual: 这个纹理只贡献 cbPerMaterial 的 texId 字段, 不进普通 SRV 表
                var texNode = new Texture2D()
                {
                    UserData = graph,
                    Name = "SvtTex",
                    AssetName = texRn,
                    IsVirtual = true,
                    Position = new Vector2(-420, 0),
                };
                graph.AddNode(texNode);

                svtNode = new SvtSampleNode()
                {
                    UserData = graph,
                    PoolFamily = pool,
                    Position = new Vector2(-160, -20),
                };
                svtNode.MethodDeclString = method.GetMethodDeclareString(true);
                graph.AddNode(svtNode);

                graph.AddLink(texNode, "texture", svtNode, "texture");
            }
            graph.AddLink(svtNode, "rgb", output, "Albedo ");

            // ---- 序列化图 + 存盘 ----
            var xml = new System.Xml.XmlDocument();
            var xmlRoot = xml.CreateElement("Root", xml.NamespaceURI);
            xml.AppendChild(xmlRoot);
            EngineNS.IO.SerializerHelper.WriteObjectMetaFields(xml, xmlRoot, graph);
            var xmlText = EngineNS.IO.TtFileManager.GetXmlText(xml);

            var material = TtEngine.Instance.AssetMetaManager.NewAsset<TtMaterial>(rn);
            if (material == null)
            {
                // 资产已存在 (重复执行): 取既有实例覆写
                var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rn);
                if (ameta != null)
                    material = await ameta.GetAsset() as TtMaterial;
                if (material == null)
                {
                    Console.Error.WriteLine($"SvtMaterial: {rn} 已存在但加载失败");
                    return 1;
                }
                Console.WriteLine($"SvtMaterial: 覆写已存在的资产 {rn}");
            }
            material.GraphXMLString = xmlText;
            material.AssetName = rn;
            material.SaveAssetTo(rn);

            // ---- 自检 1: 保存后重新 codegen 出来的 HLSL ----
            var hlsl = material.HLSLCode ?? "";
            var expectEntry = "SVT_SampleAndRequest" + SuffixOf(pool) + "(";
            var okEntry = hlsl.Contains(expectEntry);
            // texId 的来源: 资产节点走 cbPerMaterial 的 SvtTexId_ 字段, uint 节点走扩展数据
            var okTexId = useTexId ? hlsl.Contains("GetMaterialExtraUint(") : hlsl.Contains("SvtTexId_SvtTex");
            var okUv = hlsl.Contains("input.vUV");
            // C# 占位名 (带 TexId 尾缀) 不能作为函数调用泄漏到 HLSL, 否则说明入口名没还原。
            // 只查 "名字 + (": codegen 的局部变量名 (tmp_r_SVT_SampleAndRequestTexId_<hash>)
            // 天然含占位名, 不属于泄漏。
            var okNoLeak = !hlsl.Contains("SVT_SampleAndRequestTexId" + SuffixOf(pool) + "(");
            Console.WriteLine($"SvtMaterial: hlsl entry({expectEntry})={okEntry} texIdSrc={okTexId} uv={okUv} noLeak={okNoLeak}");

            // ---- 自检 2: 从磁盘回读 (XND → LoadXnd → UpdateShaderCode) ----
            var loaded = await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(rn);
            var loadedSrc = loaded?.SourceCode?.TextCode ?? "";
            var okReload = loadedSrc.Contains(expectEntry);
            Console.WriteLine($"SvtMaterial: reload from disk={loaded != null} entry={okReload}");

            // ---- 把中间产物落盘, 方便人工核对 ----
            var cacheRoot = TtEngine.Instance.FileManager.GetRoot(EngineNS.IO.TtFileManager.ERootDir.Cache);
            var outDir = cacheRoot + "svt/";
            EngineNS.IO.TtFileManager.SureDirectory(outDir);
            var fileTag = useTexId ? "svt_texid_sample" : "svt_sample";
            EngineNS.IO.TtFileManager.WriteAllText(outDir + fileTag + "_graph.xml", xmlText);
            EngineNS.IO.TtFileManager.WriteAllText(outDir + fileTag + "_hlsl.hlsl", hlsl);
            Console.WriteLine($"SvtMaterial: wrote {outDir}{fileTag}_graph.xml / {fileTag}_hlsl.hlsl");

            if (okEntry == false || okTexId == false || okUv == false || okNoLeak == false || okReload == false)
            {
                Console.Error.WriteLine("SvtMaterial: 自检失败");
                return 1;
            }

            // ---- 自检 3 (Svt=1): srv 标记 IsSvt → 加载 → SvtManager 自动登记 → texId 非空 ----
            // 命令行不渲染, 没有地形节点推 Tick, 这里手动推一次驻留闭环。
            if (TtTextureToRawSource.IsSwitchOn(FindArgument(args, "Svt=")))
            {
                if (await VerifySrvAutoRegister(texRn) == false)
                    return 1;
            }

            Console.WriteLine("SvtMaterial: OK");
            return 0;
        }

        /// <summary>
        /// 端到端验证材质贴图的自动登记链路:
        /// ameta.IsSvt 落盘 → GetAsset(走 TtSrViewAMeta.GetAsset) → RegisterSrvAsset 入队
        /// → Tick 在渲染线程消费 → BC 池 AddTexture (缺 .svtile 会先 cook) → 全局 texId 可查。
        /// </summary>
        static async EngineNS.Thread.Async.TtTask<bool> VerifySrvAutoRegister(RName texRn)
        {
            TtEngine.Instance.Config.Feature_UseSVT = true;
            var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(texRn) as EngineNS.NxRHI.TtSrViewAMeta;
            if (ameta == null)
            {
                Console.Error.WriteLine($"Svt=1: {texRn} 没有 TtSrViewAMeta (不是 .srv?)");
                return false;
            }
            ameta.IsSvt = true;
            ameta.SaveAMeta((EngineNS.IO.IAsset)null);

            var srv = await texRn.GetAsset<EngineNS.NxRHI.TtSrView>();
            var svt = TtEngine.Instance.SvtManager;
            svt.Tick();
            var okTexId = svt.TryGetTexId(texRn, out var texId);
            var desc = EngineNS.NxRHI.TtTextureCookManager.LoadEffectivePictureDesc(texRn);
            var fmtDesc = desc != null ? desc.Format.ToString() : "?";
            Console.WriteLine($"Svt=1: srv={srv != null} svtReady={svt.IsReady} cookedFormat={fmtDesc} " +
                              $"texId={texId} registered={okTexId} live={svt.LiveTextureCount}");
            if (okTexId == false)
            {
                Console.Error.WriteLine("Svt=1: srv 未登记进 SvtManager (看上面的 Warning: cook/format 原因)");
                return false;
            }
            return true;
        }

        static ESvtSamplePool ParsePool(string value)
        {
            if (string.IsNullOrEmpty(value))
                return ESvtSamplePool.Auto;
            if (value.Equals("BC1", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("SvtPoolBC1", StringComparison.OrdinalIgnoreCase))
                return ESvtSamplePool.SvtPoolBC1;
            if (value.Equals("BC3", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("SvtPoolBC3", StringComparison.OrdinalIgnoreCase))
                return ESvtSamplePool.SvtPoolBC3;
            if (value.Equals("BC5", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("SvtPoolBC5", StringComparison.OrdinalIgnoreCase))
                return ESvtSamplePool.SvtPoolBC5;
            if (value.Equals("BC7", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("SvtPoolBC7", StringComparison.OrdinalIgnoreCase))
                return ESvtSamplePool.SvtPoolBC7;
            return ESvtSamplePool.Auto;
        }

        static string SuffixOf(ESvtSamplePool pool)
        {
            switch (pool)
            {
                case ESvtSamplePool.SvtPoolBC1: return "_BC1";
                case ESvtSamplePool.SvtPoolBC3: return "_BC3";
                case ESvtSamplePool.SvtPoolBC5: return "_BC5";
                case ESvtSamplePool.SvtPoolBC7: return "_BC7";
                default: return "";
            }
        }
    }
}
