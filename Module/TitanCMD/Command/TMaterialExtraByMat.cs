using System;
using System.Collections.Generic;
using EngineNS;
using EngineNS.Bricks.CodeBuilder.ShaderNode;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Control;
using EngineNS.Bricks.CodeBuilder.ShaderNode.Var;
using EngineNS.Graphics.Pipeline.Shader;

namespace ProjectCooker.Command
{
    /// <summary>
    /// ExtraByMat 子命令: 验证"按材质 handle 读扩展数据"这条闭环。
    ///
    /// 图结构:
    ///   TtMaterialExtraUintByMatNode --Value--> SvtSampleTexIdNode --rgb--> Output."Albedo "
    /// 即 "材质 handle -> 材质扩展数据 -> SVT texId -> 采样", 一个节点把整条间接寻址串起来。
    ///
    /// 自检分四步:
    ///   1) HLSL 文本: 出现 GetMaterialExtraUintByMat(handle, offset) 且 include 了 MaterialExtraData.cginc;
    ///   1b) handle 表 CPU 自检: 分配稳定 / 帧推进后 LRU 回收 / 旧 handle 失效 / 被淘汰者收到通知;
    ///   2) 真正的 PS 编译(TtDeferredOpaque + TtMdfStaticMesh, 不需要 RHI 设备):
    ///      证明 cginc 里的槽位区 / header / generation 校验在编译器下真的能过;
    ///   3) 磁盘回读: 反序列化后重新 codegen 仍出现同一入口。
    ///
    /// 用法: TitanCMD ExeCmd=ExtraByMat [Asset=...] [MatIndex=0] [Offset=0] [Slots=5] [NoCompile=1]
    /// </summary>
    class TtMaterialExtraByMat : TtCookCommand
    {
        const string DefaultAsset = "tutorials/material/mtl_extra_bymat.material";

        public override async EngineNS.Thread.Async.TtTask<int> ExecuteCommand(string[] args)
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            var assetName = FindArgument(args, "Asset=");
            if (string.IsNullOrEmpty(assetName))
                assetName = DefaultAsset;
            // 默认哨兵: 图里不接 handle 时回落 cbPerMaterial 窗口, 教学图直接能看到本材质的 albedo
            var matIndex = ParseUInt(FindArgument(args, "MatIndex="), TtMaterialExtraDataTable.InvalidHandle);
            var offset = ParseUInt(FindArgument(args, "Offset="), 0);
            var skipCompile = TtTextureToRawSource.IsSwitchOn(FindArgument(args, "NoCompile="));
            var slots = (int)ParseUInt(FindArgument(args, "Slots="), 5);

            var rn = RName.GetRName(assetName, RName.ERNameType.Game);
            Console.WriteLine($"ExtraByMat: {rn} matIndex={matIndex} offset={offset}");

            var method = TtEngine.Instance.MaterialMethodManager.GetMethod("SVT_SampleAndRequestTexId");
            if (method == null)
            {
                Console.Error.WriteLine("ExtraByMat: method SVT_SampleAndRequestTexId 未登记");
                return 1;
            }

            // ---- 建图 ----
            var graph = new TtMaterialGraph()
            {
                AssetName = rn,
                GraphName = "MaterialExtraByMatTutorial",
            };
            var output = TtMaterialOutput.NewNode(graph);
            graph.AddNode(output);

            var byMatNode = new TtMaterialExtraUintByMatNode()
            {
                UserData = graph,
                MatIndex = matIndex,
                Offset = offset,
                Position = new Vector2(-420, 0),
            };
            graph.AddNode(byMatNode);

            var svtNode = new SvtSampleTexIdNode()
            {
                UserData = graph,
                PoolFamily = ESvtSamplePool.Auto,
                Position = new Vector2(-160, -20),
            };
            svtNode.MethodDeclString = method.GetMethodDeclareString(true);
            graph.AddNode(svtNode);

            // 索引 -> 扩展数据(uint) -> SVT texId -> 颜色
            graph.AddLink(byMatNode, "Value", svtNode, "texture");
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
                var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rn);
                if (ameta != null)
                    material = await ameta.GetAsset() as TtMaterial;
                if (material == null)
                {
                    Console.Error.WriteLine($"ExtraByMat: {rn} 已存在但加载失败");
                    return 1;
                }
                Console.WriteLine($"ExtraByMat: 覆写已存在的资产 {rn}");
            }
            material.GraphXMLString = xmlText;
            material.AssetName = rn;
            // 索引本身是运行期对象, 这里给材质自己的扩展数据留两条数据方便人工核对
            material.SetMaterialExtraData(1u, 0u);
            material.SaveAssetTo(rn);

            // ---- 自检 1: HLSL 文本 ----
            var hlsl = material.HLSLCode ?? "";
            var okByMat = hlsl.Contains("GetMaterialExtraUintByMat(");
            var okInclude = hlsl.Contains("MaterialExtraData.cginc");
            var okEntry = hlsl.Contains("SVT_SampleAndRequest(");
            Console.WriteLine($"ExtraByMat: hlsl byMat={okByMat} include={okInclude} entry={okEntry}");

            // ---- 自检 1b: handle 表 CPU 自检 (稳定 / LRU 回收 / 代际失效) ----
            var okTable = CheckHandleTable(slots);

            // ---- 自检 2: 真编译 PS (不需要 RHI) ----
            var okCompile = true;
            if (skipCompile == false)
                okCompile = await CompilePS(material);

            // ---- 自检 3: 磁盘回读 ----
            var loaded = await TtEngine.Instance.GfxDevice.MaterialManager.GetMaterial(rn);
            var okReload = (loaded?.HLSLCode ?? "").Contains("GetMaterialExtraUintByMat(");
            Console.WriteLine($"ExtraByMat: reload={loaded != null} entry={okReload}");

            // ---- 中间产物落盘 ----
            var cacheRoot = TtEngine.Instance.FileManager.GetRoot(EngineNS.IO.TtFileManager.ERootDir.Cache);
            var outDir = cacheRoot + "svt/";
            EngineNS.IO.TtFileManager.SureDirectory(outDir);
            EngineNS.IO.TtFileManager.WriteAllText(outDir + "mtl_extra_bymat_graph.xml", xmlText);
            EngineNS.IO.TtFileManager.WriteAllText(outDir + "mtl_extra_bymat_hlsl.hlsl", hlsl);
            Console.WriteLine($"ExtraByMat: wrote {outDir}mtl_extra_bymat_graph.xml / _hlsl.hlsl");

            if (okByMat == false || okInclude == false || okEntry == false || okCompile == false || okReload == false || okTable == false)
            {
                Console.Error.WriteLine("ExtraByMat: 自检失败");
                return 1;
            }

            Console.WriteLine("ExtraByMat: OK");
            return 0;
        }

        /// <summary>
        /// 稳定 handle 的 CPU 自检, 用小表 (Slots 个槽位, 槽位 0 保留) 跑完一遍
        /// 分配 -> 重复取稳定 -> 帧推进后 LRU 回收 -> 旧 handle 失效 -> 被淘汰材质收到通知。
        /// 不需要 GPU 绘制, 但需要 GfxDevice (表构造时要建 buffer)。
        /// </summary>
        static bool CheckHandleTable(int maxSlots)
        {
            maxSlots = Math.Max(3, maxSlots);
            TtMaterialExtraDataTable tbl = null;
            try
            {
                tbl = new TtMaterialExtraDataTable(maxSlots);

                const long frame0 = 100;
                int usable = maxSlots - 1; // 槽位 0 保留, 让 handle 恒非 0
                var mats = new List<TtMaterial>();
                var handles = new List<uint>();
                for (int i = 0; i < usable; i++)
                {
                    var m = new TtMaterial();
                    m.SetMaterialExtraData((uint)(100 + i), (uint)i);
                    mats.Add(m);
                    handles.Add(tbl.AcquireHandle(m, frame0));
                }

                // 1) 分配: 每个材质一个非哨兵 handle, 槽位互不重复且都不是保留槽 0
                bool okAlloc = true;
                var usedSlots = new HashSet<uint>();
                for (int i = 0; i < usable; i++)
                {
                    if (handles[i] == TtMaterialExtraDataTable.InvalidHandle ||
                        mats[i].MaterialExtraDataHandle != handles[i])
                        okAlloc = false;
                    uint slot = handles[i] % TtMaterialExtraDataTable.SlotCount;
                    if (slot == 0 || usedSlots.Add(slot) == false)
                        okAlloc = false;
                }

                // 2) 稳定: 同一材质再取一次必须同一个 handle, 且不推进版本号
                uint stableVersion = mats[0].MaterialExtraDataHandleVersion;
                bool okStable = tbl.AcquireHandle(mats[0], frame0) == handles[0] &&
                                mats[0].MaterialExtraDataHandleVersion == stableVersion;

                // 3) 帧推进后再要一个新 handle: 最久没被绑定的 mats[1] 应被回收
                const long frame1 = frame0 + 1;
                uint versionOfEvicted = mats[1].MaterialExtraDataHandleVersion;
                tbl.AcquireHandle(mats[0], frame1); // 本帧在用, 不该被淘汰
                var newcomer = new TtMaterial();
                newcomer.SetMaterialExtraData(999u);
                uint hNew = tbl.AcquireHandle(newcomer, frame1);

                bool okRecycle = hNew != TtMaterialExtraDataTable.InvalidHandle &&
                                 mats[0].MaterialExtraDataHandle == handles[0] &&
                                 mats[1].MaterialExtraDataHandle == TtMaterialExtraDataTable.InvalidHandle &&
                                 mats[1].MaterialExtraDataHandleVersion == versionOfEvicted + 1;
                // 4) 接管槽位的 generation 必须递增: 旧 handle 在 shader 里校验不过, 只会读 0
                bool okGeneration = hNew % TtMaterialExtraDataTable.SlotCount == handles[1] % TtMaterialExtraDataTable.SlotCount &&
                                    hNew / TtMaterialExtraDataTable.SlotCount == handles[1] / TtMaterialExtraDataTable.SlotCount + 1;

                Console.WriteLine($"ExtraByMat: handle slots={maxSlots} alloc={okAlloc} stable={okStable} " +
                                  $"recycle={okRecycle} generation={okGeneration} h0=0x{handles[0]:X8} hNew=0x{hNew:X8}");
                return okAlloc && okStable && okRecycle && okGeneration;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"ExtraByMat: handle table threw {e.GetType().Name}: {e.Message}");
                return false;
            }
            finally
            {
                tbl?.Dispose();
            }
        }

        /// <summary>
        /// 用普通静态网格 + DeferredOpaque 的 PS 入口编译一次这个材质的 shader。
        /// 只编译不建 PSO, 不需要 RHI 设备, 也不会碰渲染管线。
        /// </summary>
        static async EngineNS.Thread.Async.TtTask<bool> CompilePS(TtMaterial material)
        {
            try
            {
                var shading = await EngineNS.Graphics.Pipeline.Shader.TtShadingEnv.CreateShadingEnv<EngineNS.Graphics.Pipeline.Deferred.TtDeferredOpaque>();
                if (shading == null)
                {
                    Console.Error.WriteLine("ExtraByMat: TtDeferredOpaque shading env 创建失败");
                    return false;
                }
                shading.IsOnlyBuildMode = true;

                var mdf = new EngineNS.Graphics.Mesh.TtMdfStaticMesh();
                mdf.Initialize(null);

                var defines = new EngineNS.NxRHI.TtShaderDefinitions();
                var permId = shading.CurrentPermutationId;
                shading.GetShaderDefines(permId, defines);

                var compiler = new EngineNS.Editor.ShaderCompiler.TtHLSLCompiler();
                compiler.MdfQueue = mdf;
                var desc = compiler.CompileShader(shading.CodeName.Address, "PS_Main", EngineNS.NxRHI.EShaderType.SDT_PixelShader,
                    shading, permId, material, typeof(EngineNS.Graphics.Mesh.TtMdfStaticMesh), defines, null, null, true);
                var ok = desc != null;
                Console.WriteLine($"ExtraByMat: compile PS={ok}");
                return ok;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"ExtraByMat: compile threw {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        static uint ParseUInt(string value, uint defaultValue)
        {
            if (string.IsNullOrEmpty(value))
                return defaultValue;
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (uint.TryParse(value.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out var hex))
                    return hex;
                return defaultValue;
            }
            if (uint.TryParse(value, out var v))
                return v;
            return defaultValue;
        }
    }
}
