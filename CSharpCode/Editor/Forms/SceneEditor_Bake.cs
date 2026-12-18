using System;
using System.Collections.Generic;
using EngineNS.Bricks.Bake;

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// SceneEditor 的直接光 lightmap 烘焙入口：
    /// 工具栏按钮 / Bake 菜单 / Bake 面板。场景导出必须在 UI 线程执行（节点树与资产加载不是线程安全的），
    /// 导出得到纯数据 BakerScene 后再丢到后台线程跑 BakerLightmapJob.RunPerNode（与 TitanCMD 共用同一份实现）。
    /// 每个可烘焙网格节点拥有独立参数（TtMeshBaseData.Lightmap）与独立 PNG 输出，可打开或内嵌预览。
    /// 后台结果通过 volatile 字段回传 UI，不引入任何静态单件。
    /// </summary>
    public partial class TtSceneEditor
    {
        enum EBakeStage
        {
            Idle,
            Running,
            Succeeded,
            Failed,
        }

        EGui.UIProxy.MenuItemProxy mBakeShow = new EGui.UIProxy.MenuItemProxy()
        {
            MenuName = TtLocalization.Tr("Bake Panel"),
            Selected = false,
            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data) =>
            {
                item.Selected = !item.Selected;
            },
        };

        volatile EBakeStage mBakeStage = EBakeStage.Idle;
        volatile string mBakeMessage = "";
        volatile string mBakeDetails = "";
        volatile BakerLightmapSceneOutcome mBakeOutcome = null;
        bool mBakeFocusPending = false;

        // UI 线程的 runtime lightmap 资产保存状态（每个 outcome 只保存一次）
        BakerLightmapSceneOutcome mBakeRuntimeAssetOutcome = null;
        BakerLightmapRuntimeAssetResult mBakeRuntimeAsset = null;
        string mBakeRuntimeAssetError = null;
        // 本次烘焙的节点映射，供 runtime 资产保存成功后回写 lightmap 图集 RName 与 UV 仿射
        TtBakeSceneExporter.BakerExportResult mBakeExported = null;

        // 磁盘上已有产出（nodes/<dir>/lightmap.png）的缓存，避免每帧枚举目录
        struct BakeDiskOutput
        {
            public string Name;
            public string NodeDir;
            public string LightmapPath;
        }
        readonly List<BakeDiskOutput> mBakeDiskOutputs = new List<BakeDiskOutput>();
        string mBakeDiskOutputsDir = null;

        // 内嵌预览持有的瞬态纹理（UI 线程创建/释放）
        NxRHI.TtSrView mBakePreviewSrv = null;
        NxRHI.TtTexture mBakePreviewTex = null;
        string mBakePreviewPath = null;
        int mBakePreviewWidth = 0;
        int mBakePreviewHeight = 0;

        static string SanitizeBakeDirName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "scene";
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                var c = chars[i];
                if (c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    chars[i] = '_';
            }
            return new string(chars);
        }

        string GetBakeOutputDir()
        {
            if (Scene == null)
                return null;
            var cacheRoot = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cache);
            var outDir = IO.TtFileManager.CombinePath(cacheRoot, "bake/editor");
            var sceneDirName = SanitizeBakeDirName(AssetName != null ? AssetName.Name : "scene");
            return IO.TtFileManager.CombinePath(outDir, sceneDirName);
        }

        static string GetBakeNodeName(GamePlay.Scene.TtNode node)
        {
            if (node == null)
                return string.Empty;
            var name = node.NodeData != null ? node.NodeData.Name : null;
            return string.IsNullOrEmpty(name) ? node.GetType().Name : name;
        }

        static bool IsBakeableNode(GamePlay.Scene.TtNode node)
        {
            if (node == null || !TtBakeSceneExporter.IsNodeVisibleForExport(node) || !node.IsAcceptShadow)
                return false;
            if (node is GamePlay.Scene.TtMeshNode meshNode)
                return meshNode.InstanceGroupNode == null && meshNode.Placement != null && meshNode.MaterialMesh != null;
            if (node is GamePlay.Scene.TtPrimitiveMeshNode primitiveNode)
                return primitiveNode.Placement != null && primitiveNode.RenderMesh?.MaterialMesh != null;
            if (node is GamePlay.Scene.TtInstanceMeshNode instanceNode)
                return instanceNode.MaterialMesh != null;
            return false;
        }

        static void OpenWithShell(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception)
            {
            }
        }

        void ReleaseBakePreview()
        {
            if (mBakePreviewSrv != null)
            {
                mBakePreviewSrv.FreeTextureHandle();
                mBakePreviewSrv = null;
            }
            if (mBakePreviewTex != null)
                CoreSDK.DisposeObject(ref mBakePreviewTex);
            mBakePreviewPath = null;
            mBakePreviewWidth = 0;
            mBakePreviewHeight = 0;
        }

        void LoadBakePreview(string path, string name)
        {
            ReleaseBakePreview();
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
                return;
            try
            {
                StbImageSharp.TtMemImage image;
                using (var fs = System.IO.File.OpenRead(path))
                    image = StbImageSharp.TtMemImage.FromStream(fs, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                if (image == null || image.Width <= 0 || image.Height <= 0)
                    return;
                var srv = Graphics.Pipeline.Common.Post.TtNtcCpuDecoder.CreateSrvFromRgba(
                    image.Data, image.Width, image.Height,
                    RName.GetRName($"bake/{SanitizeBakeDirName(name ?? "lightmap")}.png", RName.ERNameType.Transient), out var tex);
                if (srv == null)
                    return;
                mBakePreviewSrv = srv;
                mBakePreviewTex = tex;
                mBakePreviewPath = path;
                mBakePreviewWidth = image.Width;
                mBakePreviewHeight = image.Height;
            }
            catch (Exception e)
            {
                mBakeDetails = "Preview failed: " + e.Message;
            }
        }

        /// <summary>UI 线程调用：导出当前场景（含每节点参数快照），随后在后台线程按节点执行 lightmap 直接光烘焙。</summary>
        public void StartLightmapBake()
        {
            if (mBakeStage == EBakeStage.Running)
                return;
            if (Scene == null)
                return;

            mBakeShow.Selected = true;
            mBakeFocusPending = true;
            ReleaseBakePreview();

            BakerScene bakerScene;
            List<BakerLightmapNodeSettings> nodeSettings;
            BakerLightmapJobOptions options;
            try
            {
                var outDir = GetBakeOutputDir();
                if (string.IsNullOrEmpty(outDir))
                {
                    mBakeDetails = "";
                    mBakeOutcome = null;
                    mBakeMessage = TtLocalization.Tr("No scene to bake");
                    mBakeStage = EBakeStage.Failed;
                    return;
                }
                IO.TtFileManager.SureDirectory(outDir);
                mBakeDiskOutputsDir = null;

                var exported = TtBakeSceneExporter.ExportWithNodes(Scene);
                mBakeExported = exported;
                nodeSettings = new List<BakerLightmapNodeSettings>(exported.Nodes.Count);
                for (int i = 0; i < exported.Nodes.Count; i++)
                {
                    var en = exported.Nodes[i];
                    nodeSettings.Add(new BakerLightmapNodeSettings
                    {
                        Name = en.Name,
                        InstanceIndices = en.InstanceIndices,
                        Enabled = en.LightmapEnabled,
                        AtlasSize = en.LightmapAtlasSize,
                        Exposure = en.LightmapExposure,
                    });
                }
                if (nodeSettings.Count == 0)
                {
                    mBakeDetails = "";
                    mBakeOutcome = null;
                    mBakeMessage = TtLocalization.Tr("No bakeable mesh nodes in scene");
                    mBakeStage = EBakeStage.Failed;
                    return;
                }

                mBakeDetails = "";
                mBakeOutcome = null;
                mBakeMessage = TtLocalization.Tr("Exporting scene...");
                mBakeStage = EBakeStage.Running;

                bakerScene = exported.Scene;
                options = new BakerLightmapJobOptions
                {
                    JobDir = outDir,
                    TimeoutMs = 120000,
                };
            }
            catch (Exception e)
            {
                mBakeDetails = "";
                mBakeOutcome = null;
                mBakeMessage = "Export failed: " + e.Message;
                mBakeStage = EBakeStage.Failed;
                return;
            }

            mBakeMessage = TtLocalization.Tr("Baking lightmap...");
            System.Threading.Tasks.Task.Run(() => RunLightmapBake(bakerScene, nodeSettings, options));
        }

        void RunLightmapBake(BakerScene scene, List<BakerLightmapNodeSettings> nodes, BakerLightmapJobOptions options)
        {
            try
            {
                var outcome = BakerLightmapJob.RunPerNode(scene, nodes, options);
                int ok = 0, failed = 0, skipped = 0;
                string worker = "";
                for (int i = 0; i < outcome.Nodes.Count; i++)
                {
                    var nr = outcome.Nodes[i];
                    if (nr == null)
                        continue;
                    if (nr.Succeeded)
                    {
                        ok++;
                        if (string.IsNullOrEmpty(worker))
                            worker = nr.WorkerPath ?? "";
                    }
                    else if (nr.Skipped)
                    {
                        skipped++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                var details = $"scene: {outcome.ScenePath}\noutput: {outcome.JobDir}";
                if (!string.IsNullOrEmpty(worker))
                    details += $"\nworker: {worker}";
                mBakeDetails = details;
                mBakeOutcome = outcome;
                mBakeMessage = $"Done: {ok} baked, {skipped} skipped, {failed} failed";
                mBakeStage = ok == 0 && failed > 0 ? EBakeStage.Failed : EBakeStage.Succeeded;
            }
            catch (Exception e)
            {
                mBakeDetails = "";
                mBakeOutcome = null;
                mBakeMessage = "Bake failed: " + e.Message;
                mBakeStage = EBakeStage.Failed;
            }
        }

        void RefreshBakeDiskOutputs(string outDir)
        {
            mBakeDiskOutputs.Clear();
            mBakeDiskOutputsDir = outDir;
            if (string.IsNullOrEmpty(outDir))
                return;
            var nodesDir = System.IO.Path.Combine(outDir, "nodes");
            if (!System.IO.Directory.Exists(nodesDir))
                return;
            string[] dirs;
            try
            {
                dirs = System.IO.Directory.GetDirectories(nodesDir);
            }
            catch (Exception)
            {
                return;
            }
            System.Array.Sort(dirs, StringComparer.Ordinal);
            for (int i = 0; i < dirs.Length; i++)
            {
                var png = System.IO.Path.Combine(dirs[i], "lightmap.png");
                if (!System.IO.File.Exists(png))
                    continue;
                mBakeDiskOutputs.Add(new BakeDiskOutput
                {
                    Name = System.IO.Path.GetFileName(dirs[i]),
                    NodeDir = dirs[i],
                    LightmapPath = png,
                });
            }
        }

        void DrawExistingBakeOutputs()
        {
            var outDir = GetBakeOutputDir();
            if (mBakeDiskOutputsDir != outDir)
                RefreshBakeDiskOutputs(outDir);
            if (mBakeDiskOutputs.Count == 0)
                return;
            ImGuiAPI.Separator();
            if (!ImGuiAPI.CollapsingHeader(TtLocalization.Tr("Existing Bake Outputs"), ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_DefaultOpen))
                return;
            for (int i = 0; i < mBakeDiskOutputs.Count; i++)
            {
                var entry = mBakeDiskOutputs[i];
                if (i > 0)
                    ImGuiAPI.Separator();
                ImGuiAPI.TextUnformatted(entry.Name);
                if (ImGuiAPI.Button($"Open PNG##bake_disk_open_{i}", in Vector2.Zero))
                    OpenWithShell(entry.LightmapPath);
                ImGuiAPI.SameLine(0, -1);
                if (ImGuiAPI.Button($"Open Folder##bake_disk_dir_{i}", in Vector2.Zero))
                    OpenWithShell(entry.NodeDir);
                ImGuiAPI.SameLine(0, -1);
                bool previewing = mBakePreviewPath == entry.LightmapPath;
                if (ImGuiAPI.Button((previewing ? "Close Preview" : "Preview") + $"##bake_disk_preview_{i}", in Vector2.Zero))
                {
                    if (previewing)
                        ReleaseBakePreview();
                    else
                        LoadBakePreview(entry.LightmapPath, entry.Name);
                }
            }
        }

        bool TryResolveNodeBakeOutput(GamePlay.Scene.TtNode node, out string pngPath, out string nodeDir, out string status)
        {
            pngPath = null;
            nodeDir = null;
            status = null;
            if (node == null)
                return false;
            var nodeName = GetBakeNodeName(node);

            var outcome = mBakeOutcome;
            if (outcome != null)
            {
                for (int i = 0; i < outcome.Nodes.Count; i++)
                {
                    var nr = outcome.Nodes[i];
                    if (nr == null || nr.Name != nodeName)
                        continue;
                    nodeDir = nr.NodeDir;
                    if (nr.Skipped)
                        status = TtLocalization.Tr("Skipped (lightmap disabled)");
                    else if (!nr.Succeeded)
                        status = "Failed: " + (nr.Error ?? "unknown");
                    else if (!string.IsNullOrEmpty(nr.LightmapPath) && System.IO.File.Exists(nr.LightmapPath))
                    {
                        pngPath = nr.LightmapPath;
                        status = $"Done: {nr.Width}x{nr.Height}, texels={nr.TexelCount}, exposure={nr.Exposure}";
                    }
                    return true;
                }
            }

            var outDir = GetBakeOutputDir();
            if (string.IsNullOrEmpty(outDir))
                return false;
            var nodesDir = System.IO.Path.Combine(outDir, "nodes");
            if (!System.IO.Directory.Exists(nodesDir))
                return false;
            var prefix = BakerLightmapJob.GetNodeDirNamePrefix(nodeName);
            string[] dirs;
            try
            {
                dirs = System.IO.Directory.GetDirectories(nodesDir);
            }
            catch (Exception)
            {
                return false;
            }
            System.Array.Sort(dirs, StringComparer.Ordinal);
            for (int i = 0; i < dirs.Length; i++)
            {
                if (!System.IO.Path.GetFileName(dirs[i]).StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                if (nodeDir == null)
                    nodeDir = dirs[i];
                var png = System.IO.Path.Combine(dirs[i], "lightmap.png");
                if (System.IO.File.Exists(png))
                {
                    nodeDir = dirs[i];
                    pngPath = png;
                    status = TtLocalization.Tr("Baked on disk");
                    return true;
                }
            }
            status = TtLocalization.Tr("Not baked yet");
            return nodeDir != null;
        }

        protected void DrawNodeDetailsBakeOutputs()
        {
            var selected = mWorldOutliner != null ? mWorldOutliner.SelectedNodes : null;
            if (selected == null || selected.Count != 1)
                return;
            var node = selected[0];
            if (!IsBakeableNode(node))
                return;

            var nodeName = GetBakeNodeName(node);
            TryResolveNodeBakeOutput(node, out var pngPath, out var nodeDir, out var status);
            ImGuiAPI.TextUnformatted(TtLocalization.Tr("Lightmap Bake Output"));
            if (!string.IsNullOrEmpty(status))
                ImGuiAPI.TextUnformatted(status);
            if (!string.IsNullOrEmpty(pngPath))
            {
                if (ImGuiAPI.Button("Open Baked PNG##node_lightmap_open_png", in Vector2.Zero))
                    OpenWithShell(pngPath);
                ImGuiAPI.SameLine(0, -1);
            }
            if (ImGuiAPI.Button("Open Output Folder##node_lightmap_open_dir", in Vector2.Zero))
            {
                var dir = !string.IsNullOrEmpty(nodeDir) ? nodeDir : GetBakeOutputDir();
                if (!string.IsNullOrEmpty(dir))
                {
                    IO.TtFileManager.SureDirectory(dir);
                    OpenWithShell(dir);
                }
            }
            if (!string.IsNullOrEmpty(pngPath))
            {
                ImGuiAPI.SameLine(0, -1);
                bool previewing = mBakePreviewPath == pngPath;
                if (ImGuiAPI.Button((previewing ? "Close Preview" : "Preview") + "##node_lightmap_preview", in Vector2.Zero))
                {
                    if (previewing)
                        ReleaseBakePreview();
                    else
                        LoadBakePreview(pngPath, nodeName);
                }
                if (mBakePreviewPath == pngPath)
                    DrawBakePreview();
            }
            ImGuiAPI.Separator();
        }

        void EnsureBakeRuntimeAsset(BakerLightmapSceneOutcome outcome)
        {
            if (outcome == null || outcome == mBakeRuntimeAssetOutcome)
                return;
            mBakeRuntimeAssetOutcome = outcome;
            mBakeRuntimeAsset = null;
            mBakeRuntimeAssetError = null;
            var atlas = outcome.SceneAtlas;
            if (atlas == null)
                return;
            try
            {
                var sceneName = !string.IsNullOrEmpty(atlas.SceneName) ? atlas.SceneName : (AssetName != null ? AssetName.Name : "scene");
                mBakeRuntimeAsset = BakerLightmapRuntimeAsset.SaveToRuntime(atlas, sceneName);
                if (mBakeRuntimeAsset != null && !string.IsNullOrEmpty(mBakeRuntimeAsset.RNameText))
                {
                    BakerLightmapSceneBinding.Apply(mBakeExported, outcome, mBakeRuntimeAsset.RNameText);
                }
            }
            catch (Exception e)
            {
                mBakeRuntimeAssetError = e.Message;
            }
        }

        void DrawSceneAtlasResults(BakerLightmapSceneOutcome outcome)
        {
            var atlas = outcome.SceneAtlas;
            if (atlas == null)
                return;
            ImGuiAPI.Separator();
            ImGuiAPI.TextUnformatted(TtLocalization.Tr("Scene Lightmap Atlas"));
            ImGuiAPI.TextUnformatted($"{atlas.Width}x{atlas.Height}, cells={atlas.Cells.Count}, texels={atlas.TexelCount}");
            if (ImGuiAPI.Button("Open Atlas PNG##bake_atlas_open_png", in Vector2.Zero))
                OpenWithShell(atlas.PngPath);
            ImGuiAPI.SameLine(0, -1);
            if (ImGuiAPI.Button("Open Atlas JSON##bake_atlas_open_json", in Vector2.Zero))
                OpenWithShell(atlas.MetaPath);
            ImGuiAPI.SameLine(0, -1);
            bool previewing = mBakePreviewPath == atlas.PngPath;
            if (ImGuiAPI.Button((previewing ? "Close Preview" : "Preview") + "##bake_atlas_preview", in Vector2.Zero))
            {
                if (previewing)
                    ReleaseBakePreview();
                else
                    LoadBakePreview(atlas.PngPath, "scene_lightmap");
            }
            var runtimeAsset = mBakeRuntimeAsset;
            if (runtimeAsset != null)
            {
                ImGuiAPI.TextUnformatted($"Runtime asset: {runtimeAsset.RNameText} ({runtimeAsset.Width}x{runtimeAsset.Height}), cooked={runtimeAsset.Cooked}");
                ImGuiAPI.TextUnformatted($"  srv: {runtimeAsset.Address}");
                if (!string.IsNullOrEmpty(runtimeAsset.AMetaPath))
                    ImGuiAPI.TextUnformatted($"  ameta: {runtimeAsset.AMetaPath}");
                if (!string.IsNullOrEmpty(runtimeAsset.CookedPath))
                    ImGuiAPI.TextUnformatted($"  cooked: {runtimeAsset.CookedPath}");
                if (!string.IsNullOrEmpty(runtimeAsset.Error))
                    ImGuiAPI.TextUnformatted("  warning: " + runtimeAsset.Error);
                if (ImGuiAPI.Button("Open SRV Folder##bake_atlas_open_srv", in Vector2.Zero))
                    OpenWithShell(System.IO.Path.GetDirectoryName(runtimeAsset.Address));
            }
            else if (!string.IsNullOrEmpty(mBakeRuntimeAssetError))
            {
                ImGuiAPI.TextUnformatted("Runtime asset failed: " + mBakeRuntimeAssetError);
            }
            for (int i = 0; i < atlas.Cells.Count; i++)
            {
                var cell = atlas.Cells[i];
                ImGuiAPI.Separator();
                ImGuiAPI.TextUnformatted($"{cell.NodeName}#{cell.InstanceIndex} (node={cell.NodeIndex}, geometry={cell.GeometryIndex})");
                ImGuiAPI.TextUnformatted($"  rect=({cell.CellX},{cell.CellY}) {cell.CellW}x{cell.CellH}, texels={cell.TexelCount}, exposure={cell.Exposure}");
                ImGuiAPI.TextUnformatted($"  uvScale=({cell.UvScaleU},{cell.UvScaleV}), uvBias=({cell.UvBiasU},{cell.UvBiasV})");
            }
        }

        void DrawBakeResults(BakerLightmapSceneOutcome outcome)
        {
            if (outcome == null)
                return;

            DrawSceneAtlasResults(outcome);
            for (int i = 0; i < outcome.Nodes.Count; i++)
            {
                var nr = outcome.Nodes[i];
                if (nr == null)
                    continue;
                string displayName = string.IsNullOrEmpty(nr.Name) ? $"node_{i}" : nr.Name;
                ImGuiAPI.Separator();
                ImGuiAPI.TextUnformatted(displayName);
                if (nr.Skipped)
                {
                    ImGuiAPI.TextUnformatted(TtLocalization.Tr("Skipped"));
                    continue;
                }
                if (!nr.Succeeded)
                {
                    ImGuiAPI.TextUnformatted("Failed: " + (nr.Error ?? "unknown"));
                    continue;
                }
                ImGuiAPI.TextUnformatted($"Done: {nr.Width}x{nr.Height}, texels={nr.TexelCount}, exposure={nr.Exposure}");
                if (ImGuiAPI.Button($"Open PNG##bake_open_{i}", in Vector2.Zero))
                    OpenWithShell(nr.LightmapPath);
                ImGuiAPI.SameLine(0, -1);
                if (ImGuiAPI.Button($"Open Folder##bake_dir_{i}", in Vector2.Zero))
                    OpenWithShell(nr.NodeDir);
                ImGuiAPI.SameLine(0, -1);
                bool previewing = mBakePreviewPath == nr.LightmapPath;
                if (ImGuiAPI.Button((previewing ? "Close Preview" : "Preview") + $"##bake_preview_{i}", in Vector2.Zero))
                {
                    if (previewing)
                        ReleaseBakePreview();
                    else
                        LoadBakePreview(nr.LightmapPath, displayName);
                }
            }
        }

        void DrawBakePreview()
        {
            var srv = mBakePreviewSrv;
            if (srv == null)
                return;
            var texRef = new ImTextureRef();
            texRef.m__TexID = (ulong)srv.GetTextureHandle();
            if (texRef.m__TexID == 0)
                return;

            ImGuiAPI.Separator();
            ImGuiAPI.TextUnformatted($"Preview: {mBakePreviewPath} ({mBakePreviewWidth}x{mBakePreviewHeight})");
            const float maxSize = 256.0f;
            float w = mBakePreviewWidth;
            float h = mBakePreviewHeight;
            float scale = maxSize / System.Math.Max(w, h);
            var size = new Vector2(w * scale, h * scale);
            var min = ImGuiAPI.GetCursorScreenPos();
            var max = min + size;
            var uv1 = Vector2.Zero;
            var uv2 = Vector2.One;
            var drawlist = ImGuiAPI.GetWindowDrawList();
            drawlist.AddImage(texRef, in min, in max, in uv1, in uv2, 0xFFFFFFFF);
            ImGuiAPI.Dummy(in size);
        }

        protected void DrawBakePanel()
        {
            if (!mBakeShow.Selected)
            {
                mBakeFocusPending = false;
                return;
            }

            if (mBakeFocusPending)
            {
                ImGuiAPI.SetNextWindowFocus();
                mBakeFocusPending = false;
            }

            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Bake", ref mBakeShow.Selected, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Direct light lightmap per node (auto UV charts -> TitanBaker -> PNG)"));
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Per-node Lightmap settings (Enabled / AtlasSize / Exposure) are edited in NodeDetails -> Lightmap."));
                ImGuiAPI.Separator();

                var running = mBakeStage == EBakeStage.Running;
                if (running)
                    ImGuiAPI.TextUnformatted(TtLocalization.Tr("Baking..."));
                else if (ImGuiAPI.Button(TtLocalization.Tr("Bake Lightmap"), in Vector2.Zero))
                    StartLightmapBake();
                ImGuiAPI.SameLine(0, -1);
                if (ImGuiAPI.Button(TtLocalization.Tr("Open Output Folder"), in Vector2.Zero))
                {
                    var outcome = mBakeOutcome;
                    var outDir = outcome != null && !string.IsNullOrEmpty(outcome.JobDir) ? outcome.JobDir : GetBakeOutputDir();
                    if (!string.IsNullOrEmpty(outDir))
                    {
                        IO.TtFileManager.SureDirectory(outDir);
                        OpenWithShell(outDir);
                    }
                }

                ImGuiAPI.Separator();
                var message = mBakeMessage;
                if (!string.IsNullOrEmpty(message))
                    ImGuiAPI.TextUnformatted(message);
                var details = mBakeDetails;
                if (!string.IsNullOrEmpty(details))
                {
                    ImGuiAPI.TextUnformatted(details);
                    ImGuiAPI.Separator();
                }
                var outcomeNow = mBakeOutcome;
                if (outcomeNow != null)
                {
                    EnsureBakeRuntimeAsset(outcomeNow);
                    DrawBakeResults(outcomeNow);
                }
                else
                    DrawExistingBakeOutputs();
                DrawBakePreview();
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
    }
}
