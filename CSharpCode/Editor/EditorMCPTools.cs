using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;

namespace EngineNS.Editor
{
    /// <summary>
    /// 缂栬緫鍣ㄤ晶鐨?MCP 宸ュ叿闆? 鎵撳紑鍦烘櫙 / 鍦板舰 Level goto / Level 鐘舵€佹煡璇€?
    /// 鎵€鏈夊伐鍏峰唴閮ㄩ兘鍒囧洖涓荤嚎绋嬫墽琛? MCP 缃戠粶绾跨▼杞绛夊緟瀹屾垚鏍囧織銆?
    /// </summary>
    public static class TtEditorMCPTools
    {
        class FSyncCall
        {
            public Action Action;
            public Exception Error;
            public volatile bool Done;
        }

        /// <summary>
        /// 鎶婂伐鍏锋姇鍒颁富绾跨▼鎵ц骞剁瓑寰呭畬鎴?鎴栬秴鏃?, 杩斿洖 null 琛ㄧず鎴愬姛, 鍚﹀垯涓洪敊璇弿杩般€?
        /// </summary>
        static string RunOnMainAndWait(Action action, int timeoutMs = 120000)
        {
            var call = new FSyncCall { Action = action };
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                try
                {
                    call.Action();
                }
                catch (Exception ex)
                {
                    call.Error = ex;
                }
                call.Done = true;
                return true;
            }, Thread.Async.EAsyncTarget.Main);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (call.Done == false)
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                    return $"main-thread call timed out after {timeoutMs}ms";
                System.Threading.Thread.Sleep(10);
            }
            if (call.Error != null)
                return call.Error.Message;
            return null;
        }

        static TtMainEditorApplication GetMainEditor()
        {
            return TtEngine.Instance.GfxDevice.SlateApplication as TtMainEditorApplication;
        }

        static Forms.TtSceneEditor FindSceneEditor(string sceneName)
        {
            Forms.TtSceneEditor result = null;
            // OpenedEditors 鍙兘鐢变富绾跨▼閬嶅巻(涓荤嚎绋嬩細鍚屾椂澧炲垹), 椤荤敱涓荤嚎绋嬮棴鍖呰皟鐢?
            var mainEditor = GetMainEditor();
            if (mainEditor == null)
                return null;
            var editors = mainEditor.AssetEditorManager.OpenedEditors;
            for (int i = editors.Count - 1; i >= 0; i--)
            {
                if (editors[i] is Forms.TtSceneEditor se)
                {
                    if (string.IsNullOrEmpty(sceneName) || se.AssetName.ToString().Contains(sceneName, StringComparison.OrdinalIgnoreCase))
                    {
                        result = se;
                        break;
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// 取一份可用作实验的渲染策略。优先 TtSceneEditor, 没有再退到别的资产编辑器
        /// (TtMeshEditor 的预览窗口也有自己的 policy, 打开 UMS/材质时 GI 之类就跑在它上面)。
        /// 只在主线程调用。
        /// </summary>
        static Graphics.Pipeline.TtRenderPolicy FindRenderPolicy(string sceneName, out string owner)
        {
            owner = null;
            var se = FindSceneEditor(sceneName);
            if (se != null)
            {
                owner = $"TtSceneEditor:{se.AssetName}";
                return se.PreviewViewport?.RenderPolicy;
            }

            var mainEditor = GetMainEditor();
            if (mainEditor == null)
                return null;
            var editors = mainEditor.AssetEditorManager.OpenedEditors;
            for (int i = editors.Count - 1; i >= 0; i--)
            {
                var ed = editors[i];
                if (ed == null)
                    continue;
                var type = ed.GetType();
                var assetNamePi = type.GetProperty("AssetName", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                var assetName = assetNamePi?.GetValue(ed)?.ToString();
                if (string.IsNullOrEmpty(sceneName) == false
                    && (assetName == null || assetName.Contains(sceneName, StringComparison.OrdinalIgnoreCase) == false))
                    continue;
                var pi = type.GetProperty("RenderPolicy", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (pi == null || pi.CanRead == false)
                    continue;
                if (pi.GetValue(ed) is not Graphics.Pipeline.TtRenderPolicy policy || policy == null)
                    continue;
                owner = $"{type.Name}:{assetName}";
                return policy;
            }
            return null;
        }

        static Bricks.Terrain.CDLOD.TtTerrainNode FindTerrainNode(GamePlay.Scene.TtNode root)
        {
            if (root == null)
                return null;
            if (root is Bricks.Terrain.CDLOD.TtTerrainNode terrain)
                return terrain;
            foreach (var child in root.Children)
            {
                var found = FindTerrainNode(child);
                if (found != null)
                    return found;
            }
            return null;
        }

        // ---------- renderdoc_capture ----------

        static bool mRenderDocInited = false;
        /// <summary>
        /// 使用启动期初始化的 in-app API；外部注入时由 native 复用已加载模块。
        /// Vulkan capture layer 必须在 instance 创建前启用，不能依靠此处的延迟加载。
        /// </summary>
        static unsafe bool EnsureRenderDocInited()
        {
#if PWindow
            var targetWindow = GetMainEditor()?.GetRenderDocTargetWindow();
            if (targetWindow == null)
                return false;

            var doc = IRenderDocTool.GetInstance();
            if (mRenderDocInited == false)
            {
                var renderDocPath = Graphics.Pipeline.TtGfxDevice.GetRenderDocPath(TtEngine.Instance);
                var captureTemplate = Graphics.Pipeline.TtGfxDevice.GetRenderDocCaptureDirectory(TtEngine.Instance) + "/";
                doc.InitRenderDoc(renderDocPath, captureTemplate);
                mRenderDocInited = true;
            }
            // 每次抓帧都重新绑定，避免复用上一次焦点 viewport 的 HWND。
            doc.SetGpuDevice(TtEngine.Instance.GfxDevice.RenderContext.mCoreObject);
            doc.SetActiveWindow(targetWindow.HWindow.ToPointer());
            return true;
#else
            return false;
#endif
        }

        static string ToolRenderDocCapture(JsonElement args)
        {
            string tag = "mcp";
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("tag", out var t) && t.ValueKind == JsonValueKind.String)
                tag = t.GetString();
            int frames = 1;
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("frames", out var f) && f.ValueKind == JsonValueKind.Number)
                frames = Math.Max(1, f.GetInt32());
            if (GetMainEditor() == null)
                return "main editor application not ready";

            var before = TtEngine.Instance.GfxDevice.RenderQueue.LastCaptureFile;
            string initErr = null;
            var err = RunOnMainAndWait(() =>
            {
                try
                {
                    if (EnsureRenderDocInited() == false)
                        throw new InvalidOperationException("no focused or recently active renderable viewport for RenderDoc capture");
                    var q = TtEngine.Instance.GfxDevice.RenderQueue;
                    q.OpenRenderDocAfterCapture = false; // 自动化抓帧不弹 UI
                    q.CaptureTagName = tag;
                    q.RemainingCaptureFrames = frames - 1;
                    q.CaptureRenderDocFrame = true;
                }
                catch (Exception ex)
                {
                    initErr = ex.ToString();
                }
            }, 5000);
            if (err != null)
                return err;
            if (initErr != null)
                return initErr;

            // 抓帧是跨帧异步的, 轮询等 LastCaptureFile 变化 (最多 10s)
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 10000)
            {
                var now = TtEngine.Instance.GfxDevice.RenderQueue.LastCaptureFile;
                if (now != null && now != before)
                    return $"captured: cache/renderdoc/{now}";
                System.Threading.Thread.Sleep(50);
            }
            return "capture timeout (no new rdc within 10s)";
        }

        // ---------- open_scene ----------

        static volatile int mSceneOpenState = 0; // 0=idle 1=running 2=done 3=failed
        static string mSceneOpenError = null;

        static async Thread.Async.TtTask OpenSceneAsync(string sceneName)
        {
            try
            {
                var rname = RName.GetRName(sceneName);
                var ok = await TtAssetEditorManager.TryOpenEditor(typeof(Forms.TtSceneEditor), rname, null, false);
                if (ok == false)
                {
                    mSceneOpenError = "TryOpenEditor returned false";
                    mSceneOpenState = 3;
                    return;
                }
                mSceneOpenState = 2;
            }
            catch (Exception ex)
            {
                mSceneOpenError = ex.ToString();
                mSceneOpenState = 3;
            }
        }

        static string ToolOpenScene(JsonElement args)
        {
            string name = null;
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                name = n.GetString();
            if (string.IsNullOrEmpty(name))
                return "missing required arg: name";
            if (GetMainEditor() == null)
                return "main editor application not ready";

            // 已打开同名场景则直接成功(主线程查询)
            string existed = null;
            RunOnMainAndWait(() =>
            {
                var se0 = FindSceneEditor(name);
                if (se0 != null)
                    existed = se0.AssetName.ToString();
            }, 10000);
            if (existed != null)
                return $"scene already open: {existed}";

            mSceneOpenError = null;
            mSceneOpenState = 1;
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                var _ = OpenSceneAsync(name);
                return true;
            }, Thread.Async.EAsyncTarget.Main);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (mSceneOpenState == 1)
            {
                if (sw.ElapsedMilliseconds > 120000)
                    return $"open_scene timed out: {name}";
                System.Threading.Thread.Sleep(50);
            }
            if (mSceneOpenState != 2)
                return $"open_scene failed: {mSceneOpenError ?? "unknown"}";

            // 鍐嶇瓑涓€鎷嶈 Scene 鎸傚埌 viewport world 涓?
            System.Threading.Thread.Sleep(500);
            var se = FindSceneEditor(name);
            if (se == null)
                return $"scene editor created but not found: {name}";
            return $"scene opened: {se.AssetName}";
        }

        /// <summary>
        /// 涓荤嚎绋嬫煡鎵惧満鏅紪杈戝櫒閲岀殑 TtTerrainNode; 澶辫触鏃惰繑鍥為敊璇弿杩般€?
        /// </summary>
        static Bricks.Terrain.CDLOD.TtTerrainNode FindTerrainOnMain(string sceneName, out string error)
        {
            Bricks.Terrain.CDLOD.TtTerrainNode terrain = null;
            string err = null;   // lambda 不能捕获 out 参数, 先用局部变量接
            err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { err = "no open scene editor found"; return; }
                var world = se.PreviewViewport.World;
                if (world?.Root == null) { err = "scene editor world not ready"; return; }
                terrain = FindTerrainNode(world.Root);
                if (terrain == null)
                    err = "no TtTerrainNode in scene";
            });
            error = err;
            if (err != null)
                return null;
            return terrain;
        }

        // ---------- goto_level ----------

        static string ToolGotoLevel(JsonElement args)
        {
            int levelX = 0, levelZ = 0;
            string sceneName = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("levelX", out var x)) levelX = x.GetInt32();
                if (args.TryGetProperty("levelZ", out var z)) levelZ = z.GetInt32();
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String) sceneName = s.GetString();
            }
            // 编辑器 world/terrain 查找必须在主线程
            Bricks.Terrain.CDLOD.TtTerrainNode terrain = null;
            string err = null;
            err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { err = "no open scene editor found"; return; }
                var world = se.PreviewViewport.World;
                if (world?.Root == null) { err = "scene editor world not ready"; return; }
                terrain = FindTerrainNode(world.Root);
                if (terrain == null)
                    err = "no TtTerrainNode in scene";
            });
            if (err != null)
                return err;
            if (terrain == null)
                return "no TtTerrainNode in scene";

            bool gotoOk = false;
            err = RunOnMainAndWait(() =>
            {
                gotoOk = Bricks.Terrain.CDLOD.TtTerrainLevelGridEditor.GotoLevel(terrain, levelX, levelZ);
            });
            if (err != null)
                return $"goto_level failed: {err}";
            if (gotoOk == false)
                return $"goto_level({levelX},{levelZ}) returned false (bad index or node not ready), see TerrainLevelGrid logs";
            return $"goto_level({levelX},{levelZ}) ok";
        }

        // ---------- set_terrain_batch ----------

        static string ToolSetTerrainBatch(JsonElement args)
        {
            bool enabled = false;
            string sceneName = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("enabled", out var e))
                    enabled = e.GetBoolean();
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String)
                    sceneName = s.GetString();
            }
            string result = null;
            var err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { result = "no open scene editor found"; return; }
                var policy = se.PreviewViewport?.RenderPolicy;
                if (policy == null) { result = "scene editor render policy not ready"; return; }
                var node = policy.FindNode<Graphics.Pipeline.TtGpuCullingNode>();
                if (node == null) { result = "no TtGpuCullingNode in policy"; return; }
                node.EnableTerrainBatch = enabled;
                result = $"EnableTerrainBatch={node.EnableTerrainBatch} (policy={policy.ToString()})";
            });
            return err ?? result;
        }

        // ---------- get_level_states ----------

        static string ToolGetLevelStates(JsonElement args)
        {
            string sceneName = null;
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String)
                sceneName = s.GetString();
            var terrain = FindTerrainOnMain(sceneName, out var findError);
            if (terrain == null)
                return findError;
            if (terrain.Levels == null)
                return "terrain Levels array is null";

            var lines = new List<string>
            {
                $"terrain={terrain.NodeId} levels={terrain.Levels.GetLength(0)}x{terrain.Levels.GetLength(1)} center=({terrain.ActiveCenterLevelIndex.X},{terrain.ActiveCenterLevelIndex.Y})",
            };
            for (int z = 0; z < terrain.Levels.GetLength(0); z++)
            {
                for (int x = 0; x < terrain.Levels.GetLength(1); x++)
                {
                    var level = terrain.Levels[z, x];
                    if (level == null)
                        continue;
                    var state = terrain.GetLevelDataState(level);
                    lines.Add($"({x},{z}) state={state} data={(level.LevelData != null ? "Y" : "N")}");
                }
            }
            return string.Join("\n", lines);
        }

        /// <summary>
        /// 鍦ㄧ紪杈戝櫒 InitializeApplication 闃舵璋冪敤: 娉ㄥ唽缂栬緫鍣ㄥ伐鍏峰苟鍚姩 MCP 鏈嶅姟銆?
        /// </summary>
        // ---------- level_height_stats ----------

        /// <summary>
        /// Read per-level CPU authoring heightmap (SourceHeightMap) stats, to tell
        /// whether a hand-painted hill disappeared at the data layer or only at the render path.
        /// </summary>
        static string ToolLevelHeightStats(JsonElement args)
        {
            int levelX = 0, levelZ = 0;
            string sceneName = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("levelX", out var x)) levelX = x.GetInt32();
                if (args.TryGetProperty("levelZ", out var z)) levelZ = z.GetInt32();
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String) sceneName = s.GetString();
            }
            var terrain = FindTerrainOnMain(sceneName, out var findError);
            if (terrain == null)
                return findError;
            if (terrain.Levels == null)
                return "terrain Levels array is null";
            if (levelZ < 0 || levelZ >= terrain.Levels.GetLength(0) || levelX < 0 || levelX >= terrain.Levels.GetLength(1))
                return $"level index ({levelX},{levelZ}) out of range";
            var level = terrain.Levels[levelZ, levelX];
            if (level == null)
                return $"level ({levelX},{levelZ}) is null";
            var ld = level.LevelData;
            if (ld == null)
                return $"level ({levelX},{levelZ}) LevelData is null, state={terrain.GetLevelDataState(level)}";
            var buf = ld.SourceHeightMap;
            if (buf == null)
                return $"level ({levelX},{levelZ}) SourceHeightMap is null (hollow shell)";

            float min = float.MaxValue, max = float.MinValue;
            double sum = 0;
            long count = 0;
            int argmaxX = -1, argmaxY = -1;
            for (int y = 0; y < buf.Height; y++)
            {
                for (int xx = 0; xx < buf.Width; xx++)
                {
                    float h = buf.GetPixel<float>(xx, y);
                    if (h < min) min = h;
                    if (h > max) { max = h; argmaxX = xx; argmaxY = y; }
                    sum += h;
                    count++;
                }
            }
            // texel -> world: level 原点 = (levelX*1024, levelZ*1024), GridSize=1 时 texel 即米
            var gridSize = terrain.GridSize;
            float worldMaxX = levelX * 1024f + argmaxX * gridSize;
            float worldMaxZ = levelZ * 1024f + argmaxY * gridSize;
            return $"level({levelX},{levelZ}) texels={count} min={min:0.###} max={max:0.###} mean={(sum / count):0.###} " +
                $"argmaxTexel=({argmaxX},{argmaxY}) argmaxWorld=({worldMaxX:0.#},{worldMaxZ:0.#}) " +
                $"encodeRange=[{ld.HeightMapMinHeight:0.#},{ld.HeightMapMaxHeight:0.#}] state={terrain.GetLevelDataState(level)} session={ld.IsInEditSession}";
        }

        // ---------- render_perf_report ----------

        /// <summary>
        /// GPU pass 耗时 + 体积云双 pass 状态的一次性快照。
        /// GPU 耗时来自 TtCommandList.BeginPass/EndPass 自动配对的 TtGpuScope(见 NxRHI/CommandList.cs),
        /// 所以这里只读不采样, 不会给被测管线增加开销。
        /// args: top(返回条数, 默认40), waitSeconds(先等多久让 EMA 稳定, 默认2), scene(可选)
        /// </summary>
        static string ToolRenderPerfReport(JsonElement args)
        {
            int top = 40;
            string sceneName = null;
            float waitSeconds = 2.0f;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("top", out var t) && t.ValueKind == JsonValueKind.Number)
                    top = Math.Clamp(t.GetInt32(), 1, 512);
                if (args.TryGetProperty("scene", out var sc) && sc.ValueKind == JsonValueKind.String)
                    sceneName = sc.GetString();
                if (args.TryGetProperty("waitSeconds", out var w) && w.ValueKind == JsonValueKind.Number)
                    waitSeconds = Math.Clamp((float)w.GetDouble(), 0.0f, 30.0f);
            }
            if (GetMainEditor() == null)
                return "main editor application not ready";

            // AvgTimeUS 是 EMA, 场景刚打开时样本太少读数会跳; 先让帧循环跑一会儿再取
            if (waitSeconds > 0.0f)
                System.Threading.Thread.Sleep((int)(waitSeconds * 1000.0f));

            // 真实帧率用 CurrentTickFrame 差分算: GPU scope 里有些 pass 会被记成 0(比如 RL_Opaque),
            // 光看它们是判断不出"卡在 GPU 还是 CPU"的
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ulong frameStart = TtEngine.Instance.CurrentTickFrame;
            System.Threading.Thread.Sleep(1000);
            sw.Stop();
            ulong frameEnd = TtEngine.Instance.CurrentTickFrame;
            double measuredFps = (frameEnd - frameStart) / Math.Max(sw.Elapsed.TotalSeconds, 1e-3);

            var mgr = TtEngine.Instance.ProfilerModule.GpuTimeScopeManager;
            var scopes = new List<NxRHI.TtGpuScope>();
            mgr.SnapshotScopes(scopes);
            scopes.Sort((a, b) => b.AvgTimeUS.CompareTo(a.AvgTimeUS));

            var sb = new System.Text.StringBuilder();
            double gpuTotal = 0.0;
            foreach (var s in scopes)
                gpuTotal += s.AvgTimeUS;
            sb.AppendLine($"=== frame === {measuredFps:0.0} fps ({1000.0 / Math.Max(measuredFps, 1e-3):0.00} ms/frame) " +
                          $"engineFPS={TtEngine.Instance.FPS:0.0} frames={frameEnd - frameStart} in {sw.Elapsed.TotalMilliseconds:0} ms " +
                          $"sumOfGpuScopes={gpuTotal / 1000.0:0.00} ms");
            sb.AppendLine($"=== GPU passes (avgUS / peakUS / lastUS, top {Math.Min(top, scopes.Count)} of {scopes.Count}) ===");
            int n = Math.Min(top, scopes.Count);
            for (int i = 0; i < n; i++)
            {
                var s = scopes[i];
                sb.AppendLine($"{s.AvgTimeUS,10:0.0} {s.PeakTimeUS,9} {s.TimeUS,9}  rec={s.RecordCount,-3} samples={s.SampleCount,-5} {s.Name}");
            }

            // VolumetricCloud 的诊断状态必须在主线程取(会碰 mesh / graph 节点)
            string cloudInfo = null;
            var err = RunOnMainAndWait(() =>
            {
                var editor = FindSceneEditor(sceneName);
                if (editor == null) { cloudInfo = "no open scene editor found"; return; }
                var policy = editor.PreviewViewport?.RenderPolicy;
                if (policy == null) { cloudInfo = "scene editor render policy not ready"; return; }
                var node = policy.FindNode<Bricks.FX.Weather.TtVolumetricCloudNode>(null, true);
                if (node == null) { cloudInfo = $"no TtVolumetricCloudNode in policy({policy})"; return; }
                cloudInfo = $"policy={policy} node={node.Name} {node.GetPassDebugInfo()}";
            }, 30000);
            sb.AppendLine("=== VolumetricCloud ===");
            sb.AppendLine(err ?? cloudInfo ?? "unknown");
            return sb.ToString();
        }

        // ---------- cpu_perf_report ----------

        /// <summary>
        /// 导出 CPU 侧 TimeScope 报表。与 render_perf_report 互补:
        /// 后者读 GpuTimeScopeManager(每 pass GPU 微秒), 本工具读 TimeScopeManager.AllThreadInstance
        /// (每个 CPU scope 平均每帧微秒)。定位"帧卡在 CPU 哪一段"必须用它, 光看 GPU pass 会漏掉
        /// 同步等待(swapchain fence / 队列排空 / spin)这类不计入 GPU scope 的空转。
        /// 字段单位: mAvgTime / mAvgTimePerHit 已由 native Update() 换算成微秒(见 vfxsampcounter.cpp),
        /// mAvgHit 是每帧平均调用次数。
        /// </summary>
        static string ToolCpuPerfReport(JsonElement args)
        {
            int top = 40;
            float waitSeconds = 1.0f;
            string filter = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("top", out var t) && t.ValueKind == JsonValueKind.Number)
                    top = Math.Clamp(t.GetInt32(), 1, 512);
                if (args.TryGetProperty("waitSeconds", out var w) && w.ValueKind == JsonValueKind.Number)
                    waitSeconds = Math.Clamp((float)w.GetDouble(), 0.0f, 30.0f);
                if (args.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.String)
                    filter = f.GetString();
            }
            if (GetMainEditor() == null)
                return "main editor application not ready";

            // mAvgTime 是按 m_AvgCounter 帧窗口滚动的, 刚打开场景时窗口里混着加载帧, 先跑一会儿
            if (waitSeconds > 0.0f)
                System.Threading.Thread.Sleep((int)(waitSeconds * 1000.0f));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            ulong frameStart = TtEngine.Instance.CurrentTickFrame;
            System.Threading.Thread.Sleep(1000);
            sw.Stop();
            ulong frameEnd = TtEngine.Instance.CurrentTickFrame;
            double measuredFps = (frameEnd - frameStart) / Math.Max(sw.Elapsed.TotalSeconds, 1e-3);

            System.Collections.Generic.List<Profiler.TimeScopeManager> managers;
            lock (Profiler.TimeScopeManager.AllThreadInstance)
                managers = new System.Collections.Generic.List<Profiler.TimeScopeManager>(Profiler.TimeScopeManager.AllThreadInstance);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"=== frame === {measuredFps:0.0} fps ({1000.0 / Math.Max(measuredFps, 1e-3):0.00} ms/frame) " +
                          $"engineFPS={TtEngine.Instance.FPS:0.0} threads={managers.Count}");
            if (filter != null)
                sb.AppendLine($"=== filter = \"{filter}\" ===");

            foreach (var mgr in managers)
            {
                var rows = new List<(string scope, long avgUS, int avgHit, long perHitUS)>();
                int totalScopes = 0;
                lock (mgr.ScopesLock)
                {
                    totalScopes = mgr.Scopes.Count;
                    foreach (var kv in mgr.Scopes)
                    {
                        var samp = kv.Value.mCoreObject;
                        if (samp.NativePointer == IntPtr.Zero)
                            continue;
                        long avg = samp.mAvgTime;
                        if (avg <= 0)
                            continue;
                        if (filter != null && kv.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        rows.Add((kv.Key, avg, samp.mAvgHit, samp.mAvgTimePerHit));
                    }
                }
                if (rows.Count == 0)
                    continue;
                rows.Sort((a, b) => b.avgUS.CompareTo(a.avgUS));

                double sumMS = 0.0;
                foreach (var r in rows)
                    sumMS += r.avgUS;
                sb.AppendLine($"--- thread [{mgr.ThreadName ?? "<null>"}] shown={Math.Min(top, rows.Count)}/{rows.Count} of {totalScopes} sumOfScopes={sumMS / 1000.0:0.000} ms ===");
                int n = Math.Min(top, rows.Count);
                for (int i = 0; i < n; i++)
                {
                    var r = rows[i];
                    sb.AppendLine($"{r.avgUS / 1000.0,10:0.000} ms  hit={r.avgHit, -4} perHit={r.perHitUS, 7} us  {r.scope}");
                }
            }
            return sb.ToString();
        }

        // ---------- gpu_queue_probe ----------

        /// <summary>
        /// 测 GPU 队列水位。往默认队列尾部插一次 Signal, 随后连续采样 CompletedValue,
        /// 得到 "GPU 距追上 CPU 还差多少" 的曲线。用于区分两种截然不同但表面都表现为
        /// "主线程卡在 fence" 的情况: ① GPU 真忙(complete 缓缓推进); ② 双方都空闲却互等
        /// (complete 早就到了 target, 那卡的就是别的东西)。
        /// GetExpectValue / GetCompletedValue 都是 D3D12 fence 原生值, 不受引擎 scope 影响。
        /// </summary>
        static string ToolGpuQueueProbe(JsonElement args)
        {
            int samples = 10;
            int intervalMs = 25;
            int warmupMs = 1500;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("samples", out var s) && s.ValueKind == JsonValueKind.Number)
                    samples = Math.Clamp(s.GetInt32(), 1, 200);
                if (args.TryGetProperty("intervalMs", out var iv) && iv.ValueKind == JsonValueKind.Number)
                    intervalMs = Math.Clamp(iv.GetInt32(), 0, 1000);
                if (args.TryGetProperty("warmupMs", out var w) && w.ValueKind == JsonValueKind.Number)
                    warmupMs = Math.Clamp(w.GetInt32(), 0, 10000);
            }
            if (GetMainEditor() == null)
                return "main editor application not ready";
            if (warmupMs > 0)
                System.Threading.Thread.Sleep(warmupMs);

            NxRHI.TtFence probe = null;
            string createErr = null;
            var err = RunOnMainAndWait(() =>
            {
                var fcDesc = new NxRHI.FFenceDesc();
                fcDesc.InitValue = 0;
                probe = TtEngine.Instance.GfxDevice.RenderContext.CreateFence(in fcDesc, "MCP.GpuQueueProbe");
                if (probe == null || probe.mCoreObject.NativePointer == IntPtr.Zero)
                    createErr = "CreateFence returned null";
            }, 30000);
            if (err != null)
                return err;
            if (createErr != null || probe == null)
                return createErr ?? "fence creation failed";

            var queue = TtEngine.Instance.GfxDevice.RenderContext.GpuQueue;
            var sb = new System.Text.StringBuilder();
            ulong beforeExpect = probe.ExpectValue;
            ulong target = queue.IncreaseSignal(probe, NxRHI.EQueueType.QU_Default);
            sb.AppendLine($"probe fence expect {beforeExpect} -> target {target} (Signal enqueued on QU_Default)");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            ulong last = 0;
            for (int i = 0; i < samples; i++)
            {
                ulong c = probe.CompletedValue;
                string delta = (i > 0 && c != last) ? $"  +{c - last}" : "";
                sb.AppendLine($"{sw.Elapsed.TotalMilliseconds,8:0.0} ms  completed={c,6}  lag={target - c,6}{delta}");
                last = c;
                if (intervalMs > 0 && i + 1 < samples)
                    System.Threading.Thread.Sleep(intervalMs);
            }
            sb.AppendLine($"final: completed={probe.CompletedValue} target={target} caughtUp={probe.CompletedValue >= target}");
            return sb.ToString();
        }

        // ---------- trace_record / trace_gpu_gaps ----------

        /// <summary>
        /// 控制 Tracer 的流式录制(落盘到 cache/tracer/*.ttrace)。录制自带采集, 不需要先单独开
        /// CaptureTraceEvents; start 之后引擎边跑边写, stop 收尾回填帧数。
        /// </summary>
        static string ToolTraceRecord(JsonElement args)
        {
            string action = "status";
            string reqPath = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String)
                    action = (a.GetString() ?? "").Trim().ToLowerInvariant();
                if (args.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String)
                    reqPath = p.GetString();
            }
            if (GetMainEditor() == null)
                return "main editor application not ready";
            var tracer = TtEngine.Instance.Tracer;
            if (tracer == null)
                return "tracer is null";

            if (action == "start")
            {
                string err = null;
                string file = null;
                var e = RunOnMainAndWait(() =>
                {
                    if (tracer.StartRecord(string.IsNullOrEmpty(reqPath) ? null : reqPath, out var err0) == false)
                        err = err0 ?? "StartRecord returned false";
                    else
                        file = tracer.RecordFile;
                }, 30000);
                if (e != null)
                    return e;
                return err != null ? ("start record failed: " + err) : ("recording -> " + file);
            }
            if (action == "stop")
            {
                string file = null;
                int frames = 0;
                var e = RunOnMainAndWait(() =>
                {
                    frames = tracer.RecordedFrames;
                    file = tracer.StopRecord();
                }, 120000);
                if (e != null)
                    return e;
                if (string.IsNullOrEmpty(file))
                    return "record is not running";
                return $"recorded {frames} frames -> {file}";
            }
            return $"recording={tracer.IsRecording} frames={tracer.RecordedFrames} file={tracer.RecordFile ?? tracer.LastRecordFile}";
        }

        struct FGpuGap
        {
            public long StartUS;
            public long DurUS;
            public string Prev;
            public string Next;
        }

        /// <summary>
        /// 读一份 .ttrace, 把 GPU 泳道的事件按 query 原始时间戳求区间并集, 得出 GPU 真正在干活的时长,
        /// 以及事件之间没被任何 pass 覆盖的空洞。引擎自带的 GPU scope 只记录 pass 自身的时长,
        /// pass 之间被屏障/提交间隙吃掉的时间它看不见, 这正是"30 个 pass 合计 9ms, 帧却 84ms"的差额来源。
        ///
        /// 空洞的两种成因可以直接区分:
        ///   - 夹在两个 pass 之间 => GPU 卡在 resource barrier / state transition / 队列内 Wait;
        ///   - 落在整段 GPU 工作之后    => 队列断粮, GPU 在等 CPU 提交下一批 cmdlist。
        ///
        /// 走的是 TtTraceFile.Load, 它会把文件里的名字表回填进当前进程的 TtTraceNameTable。
        /// 同一份文件本来就是本进程录的, 回填幂等; 换成别的进程录的文件才可能串名。
        /// </summary>
        static string ToolTraceGpuGaps(JsonElement args)
        {
            string file = null;
            int framesToScan = 3;
            int topGaps = 10;
            int gapThresholdUS = 300;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    file = f.GetString();
                if (args.TryGetProperty("frames", out var fr) && fr.ValueKind == JsonValueKind.Number)
                    framesToScan = Math.Clamp(fr.GetInt32(), 1, 200);
                if (args.TryGetProperty("topGaps", out var tg) && tg.ValueKind == JsonValueKind.Number)
                    topGaps = Math.Clamp(tg.GetInt32(), 1, 200);
                if (args.TryGetProperty("gapThresholdUS", out var gt) && gt.ValueKind == JsonValueKind.Number)
                    gapThresholdUS = Math.Clamp(gt.GetInt32(), 0, 1000000);
            }
            // 解析文件本来就是纯托管操作, 不要碰主线程: 主线程一旦不 pump (窗口被遮/停 tick),
            // RunOnMainAndWait 会一直等到超时, 这里的分析根本不需要引擎活着
            if (string.IsNullOrEmpty(file))
            {
                if (GetMainEditor() == null)
                    return "main editor application not ready";
                string recordDir = null;
                var dirErr = RunOnMainAndWait(() => { recordDir = EngineNS.Profiler.Trace.TtTraceFile.GetRecordDir(); }, 15000);
                if (dirErr != null)
                    return dirErr;
                if (System.IO.Directory.Exists(recordDir) == false)
                    return "record dir not found: " + recordDir;
                DateTime newest = DateTime.MinValue;
                foreach (var one in System.IO.Directory.GetFiles(recordDir, "*" + EngineNS.Profiler.Trace.TtTraceFile.Extension))
                {
                    var t = System.IO.File.GetLastWriteTimeUtc(one);
                    if (t > newest)
                    {
                        newest = t;
                        file = one;
                    }
                }
                if (string.IsNullOrEmpty(file))
                    return "no " + EngineNS.Profiler.Trace.TtTraceFile.Extension + " under " + recordDir;
            }
            else if (System.IO.File.Exists(file) == false)
                return "file not found: " + file;

            if (EngineNS.Profiler.Trace.TtTraceFile.Load(file, out var loaded, out var loadErr) == false)
                return "load failed: " + loadErr;
            if (loaded.Count == 0)
                return "file has no frames: " + file;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("file: " + file);
            int first = Math.Max(0, loaded.Count - framesToScan);
            sb.AppendLine($"frames={loaded.Count}, analysing [{first}, {loaded.Count - 1}]");
            sb.AppendLine();

            double sumFrame = 0, sumBusy = 0, sumIdle = 0, sumFirst = 0, sumLast = 0;
            int statFrames = 0;

            for (int fi = first; fi < loaded.Count; fi++)
            {
                var frame = loaded[fi];
                // 事件 StartUS 相对 capture 起点; 换算到"相对本帧起点"的微秒
                long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;
                long frameDur = frame.DurationMicroSecond;

                var gpu = new List<(string Name, long Start, long End)>();
                foreach (var ch in frame.Channels)
                {
                    foreach (var act in ch.Actions)
                    {
                        var evAct = act as EngineNS.Profiler.Trace.TtEventStreamAction;
                        if (evAct == null || evAct.Channel != EngineNS.Profiler.Trace.ETraceChannel.Gpu)
                            continue;
                        foreach (var stream in evAct.Streams)
                        {
                            var events = stream.Events;
                            if (events == null)
                                continue;
                            for (int k = 0; k < events.Length; k++)
                            {
                                var ev = events[k];
                                if (ev.NameId < 0 || ev.DurUS < 0)
                                    continue;
                                long s = ev.StartUS - frameBase;
                                gpu.Add((EngineNS.Profiler.Trace.TtTraceNameTable.GetName(ev.NameId), s, s + ev.DurUS));
                            }
                        }
                    }
                }

                sb.AppendLine($"--- frame {frame.FrameIndex} ---");
                if (gpu.Count == 0)
                {
                    sb.AppendLine($"  cpuFrame={frameDur / 1000.0:0.000} ms, no GPU events (lane missing or all discarded)");
                    sb.AppendLine();
                    continue;
                }

                gpu.Sort((x, y) => x.Start.CompareTo(y.Start));
                long gpuFirst = gpu[0].Start;
                long gpuLast = long.MinValue;
                for (int i = 0; i < gpu.Count; i++)
                {
                    if (gpu[i].End > gpuLast)
                        gpuLast = gpu[i].End;
                }

                // 区间并集 = GPU 真正在干的时长; 顺带把未覆盖段记成空洞
                long busy = 0;
                {
                    long s0 = gpu[0].Start, e0 = gpu[0].End;
                    for (int i = 1; i < gpu.Count; i++)
                    {
                        var g = gpu[i];
                        if (g.Start > e0)
                        {
                            busy += e0 - s0;
                            s0 = g.Start;
                            e0 = g.End;
                        }
                        else if (g.End > e0)
                        {
                            e0 = g.End;
                        }
                    }
                    busy += e0 - s0;
                }

                var gaps = new List<FGpuGap>();
                if (gpu[0].Start > 0)
                    gaps.Add(new FGpuGap { StartUS = 0, DurUS = gpu[0].Start, Prev = "(frame start)", Next = gpu[0].Name });
                long coverEnd = gpu[0].End;
                string coverName = gpu[0].Name;
                for (int i = 1; i < gpu.Count; i++)
                {
                    var g = gpu[i];
                    if (g.Start > coverEnd)
                    {
                        gaps.Add(new FGpuGap { StartUS = coverEnd, DurUS = g.Start - coverEnd, Prev = coverName, Next = g.Name });
                        coverEnd = g.End;
                        coverName = g.Name;
                    }
                    else if (g.End > coverEnd)
                    {
                        coverEnd = g.End;
                        coverName = g.Name;
                    }
                }
                long windowEnd = frameDur > coverEnd ? frameDur : coverEnd;
                if (coverEnd < windowEnd)
                    gaps.Add(new FGpuGap { StartUS = coverEnd, DurUS = windowEnd - coverEnd, Prev = coverName, Next = "(frame end)" });
                gaps.Sort((x, y) => y.DurUS.CompareTo(x.DurUS));

                int shown = 0;
                foreach (var g in gaps)
                {
                    if (shown >= topGaps || g.DurUS < gapThresholdUS)
                        break;
                    sb.AppendLine($"  gap {g.StartUS / 1000.0,9:0.000} ms  dur {g.DurUS / 1000.0,9:0.000} ms   {g.Prev}  ->  {g.Next}");
                    shown++;
                }
                if (shown == 0)
                    sb.AppendLine($"  (no gap >= {gapThresholdUS / 1000.0:0.000} ms)");

                sb.AppendLine($"  cpuFrame={frameDur / 1000.0:0.000} ms  gpuEvents={gpu.Count}  gpuBusy={busy / 1000.0:0.000} ms ({100.0 * busy / (frameDur > 0 ? frameDur : 1):0.0}%)");
                sb.AppendLine($"  gpuFirst=+{gpuFirst / 1000.0:0.000} ms  gpuLast=+{gpuLast / 1000.0:0.000} ms  gpuSpan={(gpuLast - gpuFirst) / 1000.0:0.000} ms");
                if (coverEnd > frameDur)
                    sb.AppendLine($"  note: gpu work extends {(coverEnd - frameDur) / 1000.0:0.000} ms past cpu frame end");
                sb.AppendLine();

                sumFrame += frameDur;
                sumBusy += busy;
                sumIdle += windowEnd - busy;
                sumFirst += gpuFirst;
                sumLast += gpuLast;
                statFrames++;
            }

            if (statFrames > 0)
            {
                sb.AppendLine("=== summary ===");
                sb.AppendLine($"frames={statFrames}  avgCpuFrame={sumFrame / statFrames / 1000.0:0.000} ms  avgGpuBusy={sumBusy / statFrames / 1000.0:0.000} ms  avgNotCovered={sumIdle / statFrames / 1000.0:0.000} ms");
                sb.AppendLine($"avgGpuFirst=+{sumFirst / statFrames / 1000.0:0.000} ms  avgGpuLast=+{sumLast / statFrames / 1000.0:0.000} ms");
            }
            return sb.ToString();
        }

        /// <summary>
        /// 把某一帧的原始事件按开始时间平铺出来, 带 `距上一条结束的间隔`。trace_gpu_gaps 只给汇总,
        /// 定位"空洞到底夹在哪两个 pass 之间、中间有没有被漏录的事件"必须看这一份。
        /// channel: gpu / cpu / all, 也支持按泳道名子串过滤(例如 "Render")。
        /// </summary>
        static string ToolTraceEvents(JsonElement args)
        {
            string file = null;
            int frameSel = -1;          // -1 = 最后一帧; 否则按 TtFrame.FrameIndex 匹配
            string channel = "gpu";
            int limit = 400;
            long minGapUS = 0;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    file = f.GetString();
                if (args.TryGetProperty("frame", out var fr) && fr.ValueKind == JsonValueKind.Number)
                    frameSel = fr.GetInt32();
                if (args.TryGetProperty("channel", out var c) && c.ValueKind == JsonValueKind.String)
                    channel = (c.GetString() ?? "gpu").Trim();
                if (args.TryGetProperty("limit", out var lm) && lm.ValueKind == JsonValueKind.Number)
                    limit = Math.Clamp(lm.GetInt32(), 1, 4000);
                if (args.TryGetProperty("minGapUS", out var mg) && mg.ValueKind == JsonValueKind.Number)
                    minGapUS = Math.Clamp(mg.GetInt64(), 0, 100000000);
            }
            if (string.IsNullOrEmpty(file))
                return "file is required";
            if (System.IO.File.Exists(file) == false)
                return "file not found: " + file;
            if (EngineNS.Profiler.Trace.TtTraceFile.Load(file, out var loaded, out var loadErr) == false)
                return "load failed: " + loadErr;
            if (loaded.Count == 0)
                return "file has no frames: " + file;

            EngineNS.Profiler.Trace.TtFrame frame = null;
            if (frameSel < 0)
                frame = loaded[loaded.Count - 1];
            else
            {
                for (int i = 0; i < loaded.Count; i++)
                {
                    if (loaded[i].FrameIndex == frameSel) { frame = loaded[i]; break; }
                }
            }
            if (frame == null)
                return $"frame {frameSel} not found, file has {loaded.Count} frames [{loaded[0].FrameIndex}..{loaded[loaded.Count - 1].FrameIndex}]";

            long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;
            long frameDur = frame.DurationMicroSecond;
            bool useGpu = channel.Equals("gpu", StringComparison.OrdinalIgnoreCase);
            bool useAll = channel.Equals("all", StringComparison.OrdinalIgnoreCase);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"file: {file}");
            sb.AppendLine($"frame {frame.FrameIndex}  cpuFrame={frameDur / 1000.0:0.000} ms  channel={channel}");

            foreach (var ch in frame.Channels)
            {
                foreach (var act in ch.Actions)
                {
                    var evAct = act as EngineNS.Profiler.Trace.TtEventStreamAction;
                    if (evAct == null)
                        continue;
                    bool isGpuCh = evAct.Channel == EngineNS.Profiler.Trace.ETraceChannel.Gpu;
                    if (useGpu && !isGpuCh)
                        continue;
                    if (!useGpu && !useAll && evAct.Channel.ToString().IndexOf(channel, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    foreach (var stream in evAct.Streams)
                    {
                        var events = stream.Events;
                        if (events == null || stream.Count == 0)
                            continue;
                        var rows = new List<(string Name, long Start, long End, int Depth)>();
                        for (int k = 0; k < events.Length; k++)
                        {
                            var ev = events[k];
                            if (ev.NameId < 0 || ev.DurUS < 0)
                                continue;
                            long s = ev.StartUS - frameBase;
                            rows.Add((EngineNS.Profiler.Trace.TtTraceNameTable.GetName(ev.NameId), s, s + ev.DurUS, ev.ParentId));
                        }
                        if (rows.Count == 0)
                            continue;
                        rows.Sort((x, y) => x.Start.CompareTo(y.Start));

                        sb.AppendLine();
                        sb.AppendLine($"--- lane [{stream.Name}] channel={evAct.Channel} events={rows.Count} ---");
                        long prevEnd = 0;
                        bool firstRow = true;
                        int shown = 0;
                        foreach (var r in rows)
                        {
                            long gap = r.Start - prevEnd;
                            prevEnd = r.End > prevEnd ? r.End : prevEnd;
                            if (minGapUS > 0 && gap < minGapUS && firstRow == false)
                            {
                                shown++;
                                continue;
                            }
                            if (shown >= limit)
                                break;
                            sb.AppendLine($"  +{r.Start / 1000.0,10:0.000} ms  dur {(r.End - r.Start) / 1000.0,8:0.000} ms  gap {gap / 1000.0,9:0.000} ms  {r.Name}");
                            shown++;
                            firstRow = false;
                        }
                        if (rows.Count > limit)
                            sb.AppendLine($"  ... {rows.Count - limit} more events truncated");
                    }
                }
            }
            return sb.ToString();
        }

        // ---------- rvt_layer_probe ----------

        static float HalfToFloat(ushort h)
        {
            uint sign = (uint)(h >> 15) & 0x1;
            uint exp = (uint)(h >> 10) & 0x1f;
            uint man = (uint)(h & 0x3ff);
            uint bits;
            if (exp == 0)
            {
                if (man == 0) bits = sign << 31;
                else
                {
                    int e = -1;
                    do { man <<= 1; e++; } while ((man & 0x400) == 0);
                    man &= 0x3ff;
                    bits = (sign << 31) | ((uint)(127 - 15 - e) << 23) | (man << 13);
                }
            }
            else if (exp == 31)
                bits = (sign << 31) | (0xff << 23) | (man << 13);
            else
                bits = (sign << 31) | ((exp - 15 + 127) << 23) | (man << 13);
            return BitConverter.UInt32BitsToSingle(bits);
        }

        /// <summary>
        /// 回读 GPU 上 HeightmapRVT atlas 中指定 level 的那一层, 与 CPU 侧 SourceHeightMap
        /// 的 min/max 对比。GPU 层为空/全 0 而 CPU 有高度 => atlas copy 链丢失;
        /// 两者一致 => 问题在采样/槽表/解码链。
        /// </summary>
        static string ToolRvtLayerProbe(JsonElement args)
        {
            int levelX = 0, levelZ = 0;
            string sceneName = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("levelX", out var x)) levelX = x.GetInt32();
                if (args.TryGetProperty("levelZ", out var z)) levelZ = z.GetInt32();
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String) sceneName = s.GetString();
            }
            Bricks.Terrain.CDLOD.TtTerrainNode terrain = null;
            string err = null;
            err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { err = "no open scene editor found"; return; }
                var world = se.PreviewViewport.World;
                if (world?.Root == null) { err = "scene editor world not ready"; return; }
                terrain = FindTerrainNode(world.Root);
                if (terrain == null)
                    err = "no TtTerrainNode in scene";
            });
            if (err != null)
                return err;
            if (terrain.Levels == null)
                return "terrain Levels array is null";
            var level = terrain.Levels[levelZ, levelX];
            if (level?.LevelData == null)
                return $"level ({levelX},{levelZ}) has no LevelData";

            var srv = level.LevelData.HeightMapSRV;
            var rvt = srv?.Rvt;
            if (rvt == null)
                return "HeightMapSRV has no RVT registration (never RegRVT'd)";
            if (rvt.Slot == null)
                return $"rvt UniqueTexID={rvt.UniqueTexID} has NO slot (currently inactive)";
            var atlas = terrain.Terrain.HeightmapRVT.TextureSlotAllocator.TextureArray;
            if (atlas == null)
                return "atlas TextureArray is null";

            int arrayIndex = (int)rvt.Slot.ArrayIndex;
            uint mipLevels = (uint)terrain.Terrain.HeightmapRVT.TextureSlotAllocator.TexDesc.MipLevels;
            uint subResource = (uint)arrayIndex * mipLevels;

            float gpuMin = float.MaxValue, gpuMax = float.MinValue;
            string probeError = null;
            err = RunOnMainAndWait(() =>
            {
                try
                {
                    var blob = new Support.TtBlobObject();
                    if (NxRHI.TtSrView.FetchTextureSubresource(atlas.mCoreObject, (int)subResource, blob, out var fp) == false)
                    {
                        probeError = "FetchTextureSubresource failed";
                        return;
                    }
                    unsafe
                    {
                        var pData = (byte*)blob.DataPointer;
                        uint rowPitch = fp.RowPitch;
                        pData += sizeof(uint) + sizeof(uint);
                        int w = (int)fp.Width;
                        int h = (int)fp.Height;
                        for (int y = 0; y < h; y++)
                        {
                            ushort* row = (ushort*)(pData + (long)y * rowPitch);
                            for (int xx = 0; xx < w; xx++)
                            {
                                float v = HalfToFloat(row[xx]);
                                if (v < gpuMin) gpuMin = v;
                                if (v > gpuMax) gpuMax = v;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    probeError = ex.Message;
                }
            });
            if (err != null)
                return $"probe failed: {err}";
            if (probeError != null)
                return $"probe failed: {probeError}";

            var buf = level.LevelData.SourceHeightMap;
            float cpuMin = float.MaxValue, cpuMax = float.MinValue;
            for (int y = 0; y < buf.Height; y++)
                for (int xx = 0; xx < buf.Width; xx++)
                {
                    float v = buf.GetPixel<float>(xx, y);
                    if (v < cpuMin) cpuMin = v;
                    if (v > cpuMax) cpuMax = v;
                }

            // 诊断槽表维护链 (仅 CPU 侧, 不做 GPU 回读 —— DYNAMIC buffer CreateReadable 会崩进程)
            string slotInfo = null;
            RunOnMainAndWait(() =>
            {
                var slotBuf = terrain.Terrain.HeightmapRVT.TextureSlotBuffer;
                int n = (int)System.Math.Min(slotBuf.DataArray.Count, 8u);
                var sb = new System.Text.StringBuilder();
                sb.Append($"gpuBuffer={(slotBuf.GpuBuffer != null ? "OK" : "NULL")} srv={(slotBuf.Srv != null ? "OK" : "NULL")} cap={slotBuf.DataArray.Count}");
                for (int i = 0; i < n; i++)
                    sb.Append($" [{i}]={slotBuf.DataArray[i]}");
                slotInfo = sb.ToString();
            });

            string verdict;
            if (gpuMax < 0.001f && cpuMax > 0.5f)
                verdict = "GPU ATLAS LAYER IS EMPTY while CPU has heights => atlas copy chain lost the data (upload timing or copy source)";
            else if (Math.Abs(gpuMax - cpuMax) < 0.1f)
                verdict = "GPU atlas layer matches CPU data => sampling/slot/decode chain is the suspect";
            else
                verdict = $"GPU atlas differs from CPU => stale atlas content";
            return $"level({levelX},{levelZ}) slot={arrayIndex} texID={rvt.UniqueTexID} gpu[min={gpuMin:0.###},max={gpuMax:0.###}] cpu[min={cpuMin:0.###},max={cpuMax:0.###}] :: {verdict} | {slotInfo}";
        }

        // ---------- plugin_tool ----------

        /// <summary>
        /// 转发到 Plugins/AIGC/MCPServer 注册的那套工具 (capture_screenshot / set_camera_pose /
        /// get_camera_pose / execute_console_command / open_asset_editor ...)。那套工具的实现是
        /// 插件里的静态方法, 只是它自己的 HTTP 监听端口(8818)被 http.sys 占用没起来, 工具注册表
        /// 本身是活的, 所以这里直接走 InvokeTool, 不经过网络。
        /// args: name(工具名, 必填), args(该工具的参数对象, 可选)
        /// </summary>
        static string ToolPluginTool(JsonElement args)
        {
            string name = null;
            JsonElement callArgs = default;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                    name = nameEl.GetString();
                if (args.TryGetProperty("args", out var argsEl))
                    callArgs = argsEl;
            }
            if (string.IsNullOrEmpty(name))
                return "missing 'name'";

            var plugin = Bricks.AIGC.TtMCPPlugin.FindMCPPlugin();
            if (plugin == null)
                return "MCPServer plugin not loaded";

            // InvokeTool 内部用 Convert.ChangeType 转参数, JsonElement 转不了, 先摊平成 string/double/bool
            var call = new Dictionary<string, object>();
            if (callArgs.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in callArgs.EnumerateObject())
                {
                    switch (prop.Value.ValueKind)
                    {
                        case JsonValueKind.Number:
                            call[prop.Name] = prop.Value.GetDouble();
                            break;
                        case JsonValueKind.True:
                        case JsonValueKind.False:
                            call[prop.Name] = prop.Value.GetBoolean();
                            break;
                        case JsonValueKind.String:
                            call[prop.Name] = prop.Value.GetString();
                            break;
                        case JsonValueKind.Null:
                            break;
                        default:
                            call[prop.Name] = prop.Value.GetRawText();
                            break;
                    }
                }
            }

            try
            {
                var result = plugin.InvokeTool(name, call);
                return result.Success ? (result.Content ?? "null") : $"plugin tool '{name}' failed: {result.ErrorMessage}";
            }
            catch (Exception ex)
            {
                return $"plugin tool '{name}' threw: {ex.Message}";
            }
        }

        // ---------- plugin_tools ----------

        /// <summary>
        /// 列出 plugin_tool 能转发的工具名与说明(插件侧那份注册表)。
        /// </summary>
        static string ToolPluginTools(JsonElement args)
        {
            var plugin = Bricks.AIGC.TtMCPPlugin.FindMCPPlugin();
            if (plugin == null)
                return "MCPServer plugin not loaded";
            var sb = new System.Text.StringBuilder();
            foreach (var tool in plugin.ListTools())
                sb.AppendLine($"{tool.Name}: {tool.Description}");
            return sb.ToString();
        }

        // ---------- policy_node_prop ----------

        /// <summary>
        /// 读写 RenderPolicy 里某个 RenderGraphNode 的属性 (CloudRenderScale / OutputScaleFactor / Enable …)。
        /// 作用: 在同一次运行里换参数再量 GPU 耗时, 不用每轮都重编。value 不给就只读。
        /// node 传 "*" 时列出所有节点类型与 Enable, 用来找准确的类型名子串。
        /// args: node(节点类型短名子串, 如 "ReSTIRGI"), prop(属性名), value(可选), scene(可选)
        /// </summary>
        static string ToolPolicyNodeProp(JsonElement args)
        {
            string nodeFilter = null, propName = null, sceneName = null;
            JsonElement value = default;
            bool hasValue = false;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("node", out var n) && n.ValueKind == JsonValueKind.String)
                    nodeFilter = n.GetString();
                if (args.TryGetProperty("prop", out var p) && p.ValueKind == JsonValueKind.String)
                    propName = p.GetString();
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String)
                    sceneName = s.GetString();
                if (args.TryGetProperty("value", out var v))
                {
                    value = v;
                    hasValue = true;
                }
            }
            if (string.IsNullOrEmpty(nodeFilter))
                return "need 'node' (\"*\" to list nodes)";
            bool listOnly = nodeFilter == "*";
            if (listOnly == false && string.IsNullOrEmpty(propName))
                return "need 'node' and 'prop'";

            string result = null;
            var err = RunOnMainAndWait(() =>
            {
                var policy = FindRenderPolicy(sceneName, out var owner);
                if (policy == null) { result = "no render policy (no scene editor / asset editor with RenderPolicy)"; return; }
                if (listOnly)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"policy = {owner}\n");
                    foreach (var node in policy.GraphNodeList)
                    {
                        var type = node.GetType();
                        if (type.Name.IndexOf(nodeFilter, StringComparison.OrdinalIgnoreCase) < 0 && nodeFilter != "*")
                            continue;
                        sb.Append($"  {type.Name,-48} Enable={node.Enable,-5} IsUsed={node.IsUsed}\n");
                    }
                    result = sb.ToString();
                    return;
                }
                foreach (var node in policy.GraphNodeList)
                {
                    var type = node.GetType();
                    if (type.Name.IndexOf(nodeFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var pi = type.GetProperty(propName,
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (pi == null || pi.CanRead == false)
                    {
                        result = $"{type.Name} has no readable property '{propName}'";
                        return;
                    }
                    object oldValue = pi.GetValue(node);
                    if (hasValue == false || pi.CanWrite == false)
                    {
                        result = $"[{owner}] {type.Name}.{propName} = {oldValue}";
                        return;
                    }

                    object newValue;
                    try
                    {
                        var pt = pi.PropertyType;
                        if (pt == typeof(float)) newValue = (float)value.GetDouble();
                        else if (pt == typeof(double)) newValue = value.GetDouble();
                        else if (pt == typeof(int)) newValue = value.GetInt32();
                        else if (pt == typeof(bool)) newValue = value.GetBoolean();
                        else if (pt == typeof(string)) newValue = value.GetString();
                        else if (pt.IsEnum) newValue = Enum.Parse(pt, value.GetString(), true);
                        else newValue = Convert.ChangeType(value.GetRawText(), pt);
                    }
                    catch (Exception ex)
                    {
                        result = $"cannot convert value for {type.Name}.{propName}: {ex.Message}";
                        return;
                    }
                    pi.SetValue(node, newValue);
                    result = $"[{owner}] {type.Name}.{propName}: {oldValue} -> {pi.GetValue(node)}";
                    return;
                }
                result = $"no render graph node whose type name contains '{nodeFilter}'";
            }, 30000);
            return err ?? result ?? "unknown";
        }

        public static void RegisterAndStartup()
        {
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("open_scene", ToolOpenScene);
                        Bricks.AIGC.TtEngineMCPServer.RegisterTool("renderdoc_capture", ToolRenderDocCapture);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("goto_level", ToolGotoLevel);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("set_terrain_batch", ToolSetTerrainBatch);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("get_level_states", ToolGetLevelStates);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("level_height_stats", ToolLevelHeightStats);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("rvt_layer_probe", ToolRvtLayerProbe);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("render_perf_report", ToolRenderPerfReport);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("cpu_perf_report", ToolCpuPerfReport);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("gpu_queue_probe", ToolGpuQueueProbe);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_record", ToolTraceRecord);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_gpu_gaps", ToolTraceGpuGaps);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_events", ToolTraceEvents);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("plugin_tool", ToolPluginTool);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("plugin_tools", ToolPluginTools);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("policy_node_prop", ToolPolicyNodeProp);
            Bricks.AIGC.TtEngineMCPServer.Startup(18118);   // 8818 被系统 http.sys 占用
        }
    }
}
