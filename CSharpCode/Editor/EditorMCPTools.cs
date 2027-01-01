using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using TTrace = EngineNS.Profiler.Trace;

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
            file = ResolveTraceFile(file);
            if (string.IsNullOrEmpty(file))
                return "no .ttrace file specified and none found under cache/tracer";
            if (System.IO.File.Exists(file) == false)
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
            var loadErrMsg = LoadTraceFrames(file, out var traceFile, out var loaded, out var loadWarn);
            if (loadErrMsg != null)
                return loadErrMsg;
            file = traceFile;

            var frame = PickTraceFrame(loaded, int.MinValue, frameSel, out var frameIdx, out var pickErr);
            if (frame == null)
                return pickErr;

            long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;
            long frameDur = frame.DurationMicroSecond;
            bool useGpu = channel.Equals("gpu", StringComparison.OrdinalIgnoreCase);
            bool useAll = channel.Equals("all", StringComparison.OrdinalIgnoreCase);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"file: {file}");
            if (loadWarn != null)
                sb.AppendLine("partial: " + loadWarn);
            sb.AppendLine($"frame {frame.FrameIndex} [idx {frameIdx}/{loaded.Count - 1}]  cpuFrame={frameDur / 1000.0:0.000} ms  channel={channel}");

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
                        int matched = 0;
                        foreach (var r in rows)
                        {
                            long gap = r.Start - prevEnd;
                            prevEnd = r.End > prevEnd ? r.End : prevEnd;
                            if (minGapUS > 0 && gap < minGapUS && firstRow == false)
                                continue;
                            matched++;
                            if (shown >= limit)
                                continue;
                            sb.AppendLine($"  +{r.Start / 1000.0,10:0.000} ms  dur {(r.End - r.Start) / 1000.0,8:0.000} ms  gap {gap / 1000.0,9:0.000} ms  {r.Name}");
                            shown++;
                            firstRow = false;
                        }
                        if (matched > shown)
                            sb.AppendLine($"  ... {matched - shown} more events truncated");
                    }
                }
            }
            return sb.ToString();
        }

        // ---------- ttrace 分析公用 ----------
        // trace_frames / trace_cpu / trace_gpu / trace_aggregate 直接读 .ttrace, 不依赖主线程活着:
        // 文件缺省时取 cache/tracer 下最新的 .ttrace, 不经过 RunOnMainAndWait。

        struct FTraceLane
        {
            public string Name;
            public TTrace.ETraceChannel Channel;
            public TTrace.TtTraceEvent[] Events;
            public int Count;
        }

        struct FTraceFrameSummary
        {
            public long CpuUS;
            public long StartUS;
            public int GpuEvents;
            public int CpuEvents;
            public int CpuLanes;
            public long GpuBusyUS;
            public long GpuSpanUS;
            public long GpuFirstUS;
            public long GpuLastUS;
            public string TopGpu;
            public long TopGpuUS;
        }

        struct FTraceAggRow
        {
            public string Name;
            public int Count;
            public long TotalUS;
            public long MaxUS;
            public long MinUS;
            public long SelfTotalUS;
            public long SelfMaxUS;
            public long FirstStartUS;
        }

        struct FTraceGpuEvt
        {
            public string Name;
            public long StartUS;
            public long DurUS;
            public int Depth;
        }

        static string ResolveTraceFile(string file)
        {
            if (string.IsNullOrEmpty(file) == false)
                return file;
            string dir = null;
            if (TtEngine.Instance != null)
            {
                try { dir = TTrace.TtTraceFile.GetRecordDir(); }
                catch { dir = null; }
            }
            if (string.IsNullOrEmpty(dir) || System.IO.Directory.Exists(dir) == false)
            {
                // 引擎还没初始化时按进程工作目录兜底: MainEditor 的 cwd 在 binaries/net10.0
                foreach (var cand in new[] { "cache/tracer", "../cache/tracer", "../../cache/tracer", "../../../cache/tracer" })
                {
                    var full = System.IO.Path.GetFullPath(cand);
                    if (System.IO.Directory.Exists(full)) { dir = full; break; }
                }
            }
            if (string.IsNullOrEmpty(dir) || System.IO.Directory.Exists(dir) == false)
                return null;
            string newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (var one in System.IO.Directory.GetFiles(dir, "*" + TTrace.TtTraceFile.Extension))
            {
                var t = System.IO.File.GetLastWriteTimeUtc(one);
                if (t > newestTime) { newestTime = t; newest = one; }
            }
            return newest;
        }

        static string LoadTraceFrames(string fileArg, out string file, out List<TTrace.TtFrame> loaded, out string warn)
        {
            file = ResolveTraceFile(fileArg);
            loaded = null;
            warn = null;
            if (string.IsNullOrEmpty(file))
                return "no .ttrace file specified and none found under cache/tracer";
            if (System.IO.File.Exists(file) == false)
                return "file not found: " + file;
            string loadErr;
            if (TTrace.TtTraceFile.Load(file, out loaded, out loadErr) == false)
                return "load failed: " + loadErr;
            if (loaded.Count == 0)
                return "file has no frames: " + file + (string.IsNullOrEmpty(loadErr) ? "" : " (" + loadErr + ")");
            if (string.IsNullOrEmpty(loadErr) == false)
                warn = loadErr;
            return null;
        }

        /// <summary>
        /// 帧选择: index = 文件内顺序(0 起, 负数从尾部算 -1 = 最后一帧); frame = TtFrame.FrameIndex; 都不传取最后一帧。
        /// </summary>
        static TTrace.TtFrame PickTraceFrame(List<TTrace.TtFrame> loaded, int indexSel, int frameSel, out int foundIndex, out string err)
        {
            err = null;
            foundIndex = -1;
            if (indexSel != int.MinValue)
            {
                int idx = indexSel < 0 ? loaded.Count + indexSel : indexSel;
                if (idx < 0 || idx >= loaded.Count)
                {
                    err = $"index {indexSel} out of range, file has {loaded.Count} frames";
                    return null;
                }
                foundIndex = idx;
                return loaded[idx];
            }
            if (frameSel != int.MinValue && frameSel >= 0)
            {
                for (int i = 0; i < loaded.Count; i++)
                {
                    if (loaded[i].FrameIndex == frameSel)
                    {
                        foundIndex = i;
                        return loaded[i];
                    }
                }
                err = $"frame {frameSel} not found, file has {loaded.Count} frames [{loaded[0].FrameIndex}..{loaded[loaded.Count - 1].FrameIndex}]";
                return null;
            }
            foundIndex = loaded.Count - 1;
            return loaded[foundIndex];
        }

        static void CollectTraceLanes(TTrace.TtFrame frame, TTrace.ETraceChannel channel, List<FTraceLane> lanes)
        {
            lanes.Clear();
            foreach (var ch in frame.Channels)
            {
                foreach (var act in ch.Actions)
                {
                    var evAct = act as TTrace.TtEventStreamAction;
                    if (evAct == null || evAct.Channel != channel)
                        continue;
                    foreach (var stream in evAct.Streams)
                    {
                        if (stream.Events == null || stream.Count <= 0)
                            continue;
                        lanes.Add(new FTraceLane
                        {
                            Name = stream.Name ?? "",
                            Channel = evAct.Channel,
                            Events = stream.Events,
                            Count = Math.Min(stream.Count, stream.Events.Length),
                        });
                    }
                }
            }
        }

        /// <summary>逐帧摘要: cpuFrame、GPU 区间并集/跨度、事件数、按名字合计最大的 GPU pass</summary>
        static FTraceFrameSummary SummarizeTraceFrame(TTrace.TtFrame frame, List<FTraceLane> scratch)
        {
            var s = new FTraceFrameSummary();
            s.CpuUS = frame.DurationMicroSecond;
            s.StartUS = frame.StartTimeMicroSecond;
            long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;

            CollectTraceLanes(frame, TTrace.ETraceChannel.Gpu, scratch);
            var gpu = new List<(string Name, long Start, long End)>();
            for (int li = 0; li < scratch.Count; li++)
            {
                var lane = scratch[li];
                for (int k = 0; k < lane.Count; k++)
                {
                    var ev = lane.Events[k];
                    if (ev.NameId < 0 || ev.DurUS < 0)
                        continue;
                    long st = ev.StartUS - frameBase;
                    gpu.Add((TTrace.TtTraceNameTable.GetName(ev.NameId), st, st + ev.DurUS));
                }
            }
            s.GpuEvents = gpu.Count;
            if (gpu.Count > 0)
            {
                gpu.Sort((a, b) => a.Start.CompareTo(b.Start));
                s.GpuFirstUS = gpu[0].Start;
                long last = long.MinValue;
                long s0 = gpu[0].Start, e0 = gpu[0].End;
                var byName = new Dictionary<string, long>();
                for (int i = 0; i < gpu.Count; i++)
                {
                    var g = gpu[i];
                    if (g.End > last) last = g.End;
                    if (i > 0)
                    {
                        if (g.Start > e0) { s.GpuBusyUS += e0 - s0; s0 = g.Start; e0 = g.End; }
                        else if (g.End > e0) e0 = g.End;
                    }
                    long acc;
                    byName.TryGetValue(g.Name, out acc);
                    byName[g.Name] = acc + (g.End - g.Start);
                }
                s.GpuBusyUS += e0 - s0;
                s.GpuLastUS = last;
                s.GpuSpanUS = last - s.GpuFirstUS;
                foreach (var kv in byName)
                {
                    if (kv.Value > s.TopGpuUS) { s.TopGpuUS = kv.Value; s.TopGpu = kv.Key; }
                }
            }

            CollectTraceLanes(frame, TTrace.ETraceChannel.Cpu, scratch);
            for (int li = 0; li < scratch.Count; li++)
            {
                var lane = scratch[li];
                int valid = 0;
                for (int k = 0; k < lane.Count; k++)
                {
                    var ev = lane.Events[k];
                    if (ev.NameId < 0 || ev.DurUS < 0)
                        continue;
                    valid++;
                }
                if (valid > 0) { s.CpuLanes++; s.CpuEvents += valid; }
            }
            return s;
        }

        static string FormatTraceStatMS(List<long> vals)
        {
            if (vals.Count == 0)
                return "n/a";
            vals.Sort();
            double sum = 0;
            for (int i = 0; i < vals.Count; i++)
                sum += vals[i];
            int p95 = Math.Min(vals.Count - 1, (int)(vals.Count * 0.95));
            return $"avg={sum / vals.Count / 1000.0:0.000} min={vals[0] / 1000.0:0.000} p50={vals[vals.Count / 2] / 1000.0:0.000} p95={vals[p95] / 1000.0:0.000} max={vals[vals.Count - 1] / 1000.0:0.000}";
        }

        /// <summary>
        /// 逐帧总表: 一帧一行(文件内顺序 / FrameIndex / 起始偏移 / cpuFrame / fps / gpuBusy / gpuSpan / 事件数 / top GPU pass),
        /// 附带全文件均值与分位数。先从这里定位异常帧, 再拿 index 去 trace_cpu / trace_gpu 下钻。
        /// topBy=cpu|gpuBusy|gpuSpan 时按该列降序取前 count 帧。
        /// </summary>
        static string ToolTraceFrames(JsonElement args)
        {
            string fileArg = null;
            int from = 0;
            int count = 60;
            string topBy = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    fileArg = f.GetString();
                if (args.TryGetProperty("from", out var fr) && fr.ValueKind == JsonValueKind.Number)
                    from = fr.GetInt32();
                if (args.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number)
                    count = Math.Clamp(c.GetInt32(), 1, 1000);
                if (args.TryGetProperty("topBy", out var tb) && tb.ValueKind == JsonValueKind.String)
                    topBy = (tb.GetString() ?? "").Trim().ToLowerInvariant();
            }
            var err = LoadTraceFrames(fileArg, out var file, out var loaded, out var warn);
            if (err != null)
                return err;

            var scratch = new List<FTraceLane>();
            var sums = new FTraceFrameSummary[loaded.Count];
            for (int i = 0; i < loaded.Count; i++)
                sums[i] = SummarizeTraceFrame(loaded[i], scratch);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("file: " + file);
            sb.AppendLine($"frames={loaded.Count}  FrameIndex [{loaded[0].FrameIndex}..{loaded[loaded.Count - 1].FrameIndex}]" + (warn != null ? "  partial: " + warn : ""));
            sb.AppendLine("t = start offset vs first frame; fps = 1e6/delta(start); gpuBusy = union of GPU pass intervals; gpuSpan = lastEnd-firstStart");
            sb.AppendLine();

            var order = new List<int>();
            if (topBy == "cpu" || topBy == "gpubusy" || topBy == "gpuspan")
            {
                for (int i = 0; i < loaded.Count; i++)
                    order.Add(i);
                if (topBy == "cpu") order.Sort((a, b) => sums[b].CpuUS.CompareTo(sums[a].CpuUS));
                else if (topBy == "gpubusy") order.Sort((a, b) => sums[b].GpuBusyUS.CompareTo(sums[a].GpuBusyUS));
                else order.Sort((a, b) => sums[b].GpuSpanUS.CompareTo(sums[a].GpuSpanUS));
                if (order.Count > count)
                    order.RemoveRange(count, order.Count - count);
                sb.AppendLine($"--- top {order.Count} frames by {topBy} ---");
            }
            else
            {
                int start = from < 0 ? Math.Max(0, loaded.Count + from) : from;
                if (start >= loaded.Count)
                    return $"from={from} out of range, file has {loaded.Count} frames";
                int end = Math.Min(loaded.Count, start + count);
                for (int i = start; i < end; i++)
                    order.Add(i);
                sb.AppendLine($"--- frames [{start}..{end - 1}] ---");
            }

            sb.AppendLine(" [idx] frame     t(ms) cpuFrame(ms)    fps   gpuBusy(ms) gpuSpan(ms) first(ms) last(ms) gpuEv cpuEv/lanes topGpu(total ms)");
            long t0 = loaded[0].StartTimeMicroSecond;
            for (int oi = 0; oi < order.Count; oi++)
            {
                int i = order[oi];
                var s = sums[i];
                double fps = 0;
                if (i + 1 < loaded.Count)
                {
                    long dt = loaded[i + 1].StartTimeMicroSecond - loaded[i].StartTimeMicroSecond;
                    if (dt > 0) fps = 1000000.0 / dt;
                }
                string head = $"[{i,4}] {loaded[i].FrameIndex,5} {(s.StartUS - t0) / 1000.0,9:0.000} {s.CpuUS / 1000.0,12:0.000} {fps,6:0.0}";
                if (s.GpuEvents == 0)
                    sb.AppendLine($"{head}           -           -          -         -      0 {s.CpuEvents,5}/{s.CpuLanes,-2} -");
                else
                    sb.AppendLine($"{head} {s.GpuBusyUS / 1000.0,12:0.000} {s.GpuSpanUS / 1000.0,11:0.000} {s.GpuFirstUS / 1000.0,9:0.000} {s.GpuLastUS / 1000.0,8:0.000} {s.GpuEvents,5} {s.CpuEvents,5}/{s.CpuLanes,-2} {s.TopGpu}({s.TopGpuUS / 1000.0:0.000})");
            }

            var cpuVals = new List<long>(loaded.Count);
            var busyVals = new List<long>();
            var spanVals = new List<long>();
            double fpsSum = 0, fpsMin = double.MaxValue, fpsMax = 0;
            int fpsN = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                var s = sums[i];
                cpuVals.Add(s.CpuUS);
                busyVals.Add(s.GpuBusyUS);
                spanVals.Add(s.GpuSpanUS);
                if (i + 1 < loaded.Count)
                {
                    long dt = loaded[i + 1].StartTimeMicroSecond - loaded[i].StartTimeMicroSecond;
                    if (dt > 0)
                    {
                        double fps = 1000000.0 / dt;
                        fpsSum += fps;
                        fpsN++;
                        if (fps < fpsMin) fpsMin = fps;
                        if (fps > fpsMax) fpsMax = fps;
                    }
                }
            }
            sb.AppendLine();
            sb.AppendLine("=== summary (all frames) ===");
            sb.AppendLine($"cpuFrame ms: {FormatTraceStatMS(cpuVals)}");
            sb.AppendLine($"gpuBusy  ms: {FormatTraceStatMS(busyVals)}");
            sb.AppendLine($"gpuSpan  ms: {FormatTraceStatMS(spanVals)}");
            if (fpsN > 0)
                sb.AppendLine($"fps: avg={fpsSum / fpsN:0.0} min={fpsMin:0.0} max={fpsMax:0.0}");
            double wallMS = (loaded[loaded.Count - 1].EndTimeMicroSecond - loaded[0].StartTimeMicroSecond) / 1000.0;
            double avgDelta = loaded.Count > 1 ? (loaded[loaded.Count - 1].StartTimeMicroSecond - loaded[0].StartTimeMicroSecond) / 1000.0 / (loaded.Count - 1) : 0;
            sb.AppendLine($"wall: {wallMS:0.000} ms, avgFrameDelta={avgDelta:0.000} ms");
            return sb.ToString();
        }

        /// <summary>
        /// 单帧 CPU 细节: 每条 CPU 泳道(线程)给出有效事件数/起止跨度/忙碌并集, 再按 scope 名字聚合
        /// inclusive 与 self(独占, 直接子事件扣减后)的总耗时、平均、最大、次数与首次出现位置。
        /// mode=list 时按时间顺序带层级缩进平铺; snapshot=1 附带帧内的 TtCpuFrameProfilerAction 快照(含源码位置/调用者)。
        /// 参数: file(可选, 缺省最新), index(文件内顺序, -1=末帧) / frame(FrameIndex),
        /// mode=agg|list, lane(泳道名子串), filter(scope 名子串), minDurUS, top, limit, maxDepth, snapshot。
        /// </summary>
        static string ToolTraceCpu(JsonElement args)
        {
            string fileArg = null;
            int indexSel = int.MinValue, frameSel = int.MinValue;
            string mode = "agg", laneFilter = null, nameFilter = null;
            long minDurUS = 0;
            int top = 30, limit = 200, maxDepth = -1;
            bool snapshot = false;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    fileArg = f.GetString();
                if (args.TryGetProperty("index", out var ix) && ix.ValueKind == JsonValueKind.Number)
                    indexSel = ix.GetInt32();
                if (args.TryGetProperty("frame", out var fr) && fr.ValueKind == JsonValueKind.Number)
                    frameSel = fr.GetInt32();
                if (args.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String)
                    mode = (m.GetString() ?? "agg").Trim().ToLowerInvariant();
                if (args.TryGetProperty("lane", out var l) && l.ValueKind == JsonValueKind.String)
                    laneFilter = l.GetString();
                if (args.TryGetProperty("filter", out var fl) && fl.ValueKind == JsonValueKind.String)
                    nameFilter = fl.GetString();
                if (args.TryGetProperty("minDurUS", out var md) && md.ValueKind == JsonValueKind.Number)
                    minDurUS = Math.Clamp(md.GetInt64(), 0, 100000000);
                if (args.TryGetProperty("top", out var tp) && tp.ValueKind == JsonValueKind.Number)
                    top = Math.Clamp(tp.GetInt32(), 1, 500);
                if (args.TryGetProperty("limit", out var lm) && lm.ValueKind == JsonValueKind.Number)
                    limit = Math.Clamp(lm.GetInt32(), 1, 4000);
                if (args.TryGetProperty("maxDepth", out var dp) && dp.ValueKind == JsonValueKind.Number)
                    maxDepth = Math.Clamp(dp.GetInt32(), -1, 64);
                if (args.TryGetProperty("snapshot", out var sn))
                {
                    if (sn.ValueKind == JsonValueKind.True) snapshot = true;
                    else if (sn.ValueKind == JsonValueKind.Number) snapshot = sn.GetInt32() != 0;
                }
            }
            var err = LoadTraceFrames(fileArg, out var file, out var loaded, out var warn);
            if (err != null)
                return err;
            var frame = PickTraceFrame(loaded, indexSel, frameSel, out var frameIdx, out err);
            if (frame == null)
                return err;
            long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;
            long cpuFrameUS = frame.DurationMicroSecond;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("file: " + file);
            if (warn != null)
                sb.AppendLine("partial: " + warn);
            sb.AppendLine($"frame {frame.FrameIndex} [idx {frameIdx}/{loaded.Count - 1}]  cpuFrame={cpuFrameUS / 1000.0:0.000} ms  mode={mode}" +
                (string.IsNullOrEmpty(laneFilter) ? "" : $"  lane~\"{laneFilter}\"") +
                (string.IsNullOrEmpty(nameFilter) ? "" : $"  filter~\"{nameFilter}\""));
            sb.AppendLine();

            var lanes = new List<FTraceLane>();
            CollectTraceLanes(frame, TTrace.ETraceChannel.Cpu, lanes);
            int shownLanes = 0;
            for (int li = 0; li < lanes.Count; li++)
            {
                var lane = lanes[li];
                if (string.IsNullOrEmpty(laneFilter) == false && lane.Name.IndexOf(laneFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                int n = lane.Count;
                var events = lane.Events;
                var valid = new bool[n];
                var depth = new byte[n];
                var selfUS = new long[n];
                int validCount = 0;
                long minStart = long.MaxValue, maxEnd = long.MinValue;
                for (int k = 0; k < n; k++)
                {
                    ref var ev = ref events[k];
                    if (ev.NameId < 0 || ev.DurUS < 0)
                        continue;
                    valid[k] = true;
                    selfUS[k] = ev.DurUS;
                    validCount++;
                    long st = ev.StartUS - frameBase;
                    long en = st + ev.DurUS;
                    if (st < minStart) minStart = st;
                    if (en > maxEnd) maxEnd = en;
                }
                if (validCount == 0)
                    continue;

                // 父一定先于子写入: 直接子事件的时长从父的 self 里扣掉; 深度沿 ParentId 链数有效祖先
                var spans = new List<(long Start, long End)>(validCount);
                for (int k = 0; k < n; k++)
                {
                    if (valid[k] == false)
                        continue;
                    ref var ev = ref events[k];
                    int pid = ev.ParentId;
                    if (pid >= 0 && pid < k && valid[pid])
                        selfUS[pid] -= ev.DurUS;
                    int d = 0;
                    int p = pid;
                    int guard = 0;
                    while (p >= 0 && p < k && guard < 64)
                    {
                        if (valid[p])
                            d++;
                        p = events[p].ParentId;
                        guard++;
                    }
                    depth[k] = (byte)Math.Min(d, 255);
                    long st = ev.StartUS - frameBase;
                    spans.Add((st, st + ev.DurUS));
                }
                long selfSum = 0;
                for (int k = 0; k < n; k++)
                {
                    if (valid[k] == false)
                        continue;
                    if (selfUS[k] < 0)
                        selfUS[k] = 0;
                    selfSum += selfUS[k];
                }
                spans.Sort((a, b) => a.Start.CompareTo(b.Start));
                long busyUS = 0;
                {
                    long s0 = spans[0].Start, e0 = spans[0].End;
                    for (int i = 1; i < spans.Count; i++)
                    {
                        var sp = spans[i];
                        if (sp.Start > e0) { busyUS += e0 - s0; s0 = sp.Start; e0 = sp.End; }
                        else if (sp.End > e0) e0 = sp.End;
                    }
                    busyUS += e0 - s0;
                }

                shownLanes++;
                sb.AppendLine($"--- lane [{lane.Name}] valid={validCount} span=+{minStart / 1000.0:0.000}..+{maxEnd / 1000.0:0.000} ({(maxEnd - minStart) / 1000.0:0.000} ms) busy={busyUS / 1000.0:0.000} ms selfSum={selfSum / 1000.0:0.000} ms ---");

                if (mode == "list")
                {
                    var order = new List<int>(validCount);
                    for (int k = 0; k < n; k++)
                    {
                        if (valid[k] == false) continue;
                        if (events[k].DurUS < minDurUS) continue;
                        if (maxDepth >= 0 && depth[k] > maxDepth) continue;
                        if (string.IsNullOrEmpty(nameFilter) == false &&
                            TTrace.TtTraceNameTable.GetName(events[k].NameId).IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        order.Add(k);
                    }
                    order.Sort((a, b) =>
                    {
                        int c = events[a].StartUS.CompareTo(events[b].StartUS);
                        if (c != 0) return c;
                        return events[b].DurUS.CompareTo(events[a].DurUS);
                    });
                    sb.AppendLine($"  rows={order.Count}  limit={limit}  minDur={minDurUS / 1000.0:0.000} ms" + (maxDepth >= 0 ? $"  maxDepth={maxDepth}" : ""));
                    int shown = Math.Min(order.Count, limit);
                    for (int oi = 0; oi < shown; oi++)
                    {
                        int k = order[oi];
                        ref var ev = ref events[k];
                        long st = ev.StartUS - frameBase;
                        string nm = TTrace.TtTraceNameTable.GetName(ev.NameId);
                        string indent = new string(' ', Math.Min((int)depth[k], 32) * 2);
                        sb.AppendLine($"  +{st / 1000.0,9:0.000} ms  dur {ev.DurUS / 1000.0,8:0.000}  self {selfUS[k] / 1000.0,8:0.000}  {indent}{nm}");
                    }
                    if (order.Count > shown)
                        sb.AppendLine($"  ... {order.Count - shown} more rows truncated");
                }
                else
                {
                    var agg = new Dictionary<string, FTraceAggRow>();
                    for (int k = 0; k < n; k++)
                    {
                        if (valid[k] == false) continue;
                        ref var ev = ref events[k];
                        if (ev.DurUS < minDurUS) continue;
                        string nm = TTrace.TtTraceNameTable.GetName(ev.NameId);
                        if (string.IsNullOrEmpty(nameFilter) == false && nm.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        long st = ev.StartUS - frameBase;
                        FTraceAggRow row;
                        if (agg.TryGetValue(nm, out row) == false)
                            row = new FTraceAggRow { Name = nm, FirstStartUS = st, MinUS = long.MaxValue };
                        row.Count++;
                        row.TotalUS += ev.DurUS;
                        if (ev.DurUS > row.MaxUS) row.MaxUS = ev.DurUS;
                        if (ev.DurUS < row.MinUS) row.MinUS = ev.DurUS;
                        row.SelfTotalUS += selfUS[k];
                        if (selfUS[k] > row.SelfMaxUS) row.SelfMaxUS = selfUS[k];
                        if (st < row.FirstStartUS) row.FirstStartUS = st;
                        agg[nm] = row;
                    }
                    var rows = new List<FTraceAggRow>(agg.Values);
                    rows.Sort((a, b) => b.SelfTotalUS.CompareTo(a.SelfTotalUS));
                    sb.AppendLine($"  by name: shown={Math.Min(top, rows.Count)}/{rows.Count}  sorted by self(exclusive)  minDur={minDurUS / 1000.0:0.000} ms");
                    sb.AppendLine("      self(ms)   self%  selfAvg  selfMax |    incl(ms)  inclAvg  inclMax | count   first(ms)  name");
                    int shown = Math.Min(top, rows.Count);
                    for (int i = 0; i < shown; i++)
                    {
                        var r = rows[i];
                        double pct = cpuFrameUS > 0 ? 100.0 * r.SelfTotalUS / cpuFrameUS : 0;
                        sb.AppendLine($"  {r.SelfTotalUS / 1000.0,11:0.000} {pct,6:0.0}% {r.SelfTotalUS / r.Count / 1000.0,8:0.000} {r.SelfMaxUS / 1000.0,8:0.000} | {r.TotalUS / 1000.0,11:0.000} {r.TotalUS / r.Count / 1000.0,8:0.000} {r.MaxUS / 1000.0,8:0.000} | {r.Count,-5} {r.FirstStartUS / 1000.0,10:0.000}  {r.Name}");
                    }
                    if (rows.Count > shown)
                        sb.AppendLine($"  ... {rows.Count - shown} more names truncated (raise top)");
                }
                sb.AppendLine();
            }
            if (shownLanes == 0)
            {
                sb.AppendLine("(no CPU lanes matched)");
                sb.AppendLine();
            }

            if (snapshot)
            {
                TTrace.TtCpuFrameProfilerAction prof = null;
                foreach (var ch in frame.Channels)
                {
                    foreach (var act in ch.Actions)
                    {
                        if (act is TTrace.TtCpuFrameProfilerAction p)
                            prof = p;
                    }
                }
                sb.AppendLine("=== cpu profiler snapshot (rolling TimeScopeManager window carried in frame; AvgTime/MaxTime in us) ===");
                if (prof == null)
                {
                    sb.AppendLine("(TtCpuFrameProfilerAction not present in this frame)");
                }
                else
                {
                    foreach (var th in prof.Threads)
                    {
                        if (string.IsNullOrEmpty(laneFilter) == false && (th.ThreadName ?? "").IndexOf(laneFilter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        var srows = new List<EngineNS.Profiler.TtRpcProfiler.RpcProfilerData.ScopeInfo>();
                        foreach (var sc in th.Scopes)
                        {
                            if (sc.AvgTime <= 0)
                                continue;
                            string sn = string.IsNullOrEmpty(sc.ShowName) ? sc.Name : sc.ShowName;
                            if (string.IsNullOrEmpty(nameFilter) == false && (sn ?? "").IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            srows.Add(sc);
                        }
                        srows.Sort((a, b) => b.AvgTime.CompareTo(a.AvgTime));
                        sb.AppendLine($"--- thread [{th.ThreadName}] scopes={srows.Count}(of {th.Scopes.Count}) ---");
                        int shown = Math.Min(top, srows.Count);
                        for (int i = 0; i < shown; i++)
                        {
                            var sc = srows[i];
                            string callers = "";
                            if (sc.Callers != null && sc.Callers.Length > 0)
                            {
                                var cb = new System.Text.StringBuilder();
                                for (int ci = 0; ci < sc.Callers.Length && ci < 3; ci++)
                                {
                                    if (ci > 0) cb.Append(", ");
                                    cb.Append(sc.Callers[ci].Key).Append(':').Append(sc.Callers[ci].Value.ToString("0.000"));
                                }
                                callers = "  callers=[" + cb + "]";
                            }
                            sb.AppendLine($"  avg {sc.AvgTime / 1000.0,9:0.000} ms  hit {sc.AvgHit,4}  max {sc.MaxTime / 1000.0,9:0.000} ms  {sc.SourceFile}:{sc.SourceLine}  {(string.IsNullOrEmpty(sc.ShowName) ? sc.Name : sc.ShowName)}{callers}");
                        }
                        if (srows.Count > shown)
                            sb.AppendLine($"  ... {srows.Count - shown} more scopes truncated");
                    }
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// 单帧 GPU 细节: gpuBusy/gpuSpan/overlap + 按 pass 名聚合(total/avg/max/min/count/first) +
        /// 时间轴(mode=timeline 或 both, 带 gap 和嵌套缩进) + 最大的空洞 + 跨帧结束提示。
        /// 与 render_perf_report(GPU scope 的 EMA) 不同, 这里读的是 ttrace 中每个 pass 的精确时间戳。
        /// 参数: file(可选), index / frame, mode=agg|timeline|both, filter(pass 名子串), minDurUS, top, limit,
        /// gapsTop, gapThresholdUS。
        /// </summary>
        static string ToolTraceGpu(JsonElement args)
        {
            string fileArg = null;
            int indexSel = int.MinValue, frameSel = int.MinValue;
            string mode = "agg", nameFilter = null;
            long minDurUS = 0;
            int top = 30, limit = 300;
            int gapsTop = 8;
            long gapThresholdUS = 100;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    fileArg = f.GetString();
                if (args.TryGetProperty("index", out var ix) && ix.ValueKind == JsonValueKind.Number)
                    indexSel = ix.GetInt32();
                if (args.TryGetProperty("frame", out var fr) && fr.ValueKind == JsonValueKind.Number)
                    frameSel = fr.GetInt32();
                if (args.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String)
                    mode = (m.GetString() ?? "agg").Trim().ToLowerInvariant();
                if (args.TryGetProperty("filter", out var fl) && fl.ValueKind == JsonValueKind.String)
                    nameFilter = fl.GetString();
                if (args.TryGetProperty("minDurUS", out var md) && md.ValueKind == JsonValueKind.Number)
                    minDurUS = Math.Clamp(md.GetInt64(), 0, 100000000);
                if (args.TryGetProperty("top", out var tp) && tp.ValueKind == JsonValueKind.Number)
                    top = Math.Clamp(tp.GetInt32(), 1, 500);
                if (args.TryGetProperty("limit", out var lm) && lm.ValueKind == JsonValueKind.Number)
                    limit = Math.Clamp(lm.GetInt32(), 1, 4000);
                if (args.TryGetProperty("gapsTop", out var gt) && gt.ValueKind == JsonValueKind.Number)
                    gapsTop = Math.Clamp(gt.GetInt32(), 0, 100);
                if (args.TryGetProperty("gapThresholdUS", out var gth) && gth.ValueKind == JsonValueKind.Number)
                    gapThresholdUS = Math.Clamp(gth.GetInt64(), 0, 100000000);
            }
            var err = LoadTraceFrames(fileArg, out var file, out var loaded, out var warn);
            if (err != null)
                return err;
            var frame = PickTraceFrame(loaded, indexSel, frameSel, out var frameIdx, out err);
            if (frame == null)
                return err;
            long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;
            long cpuFrameUS = frame.DurationMicroSecond;

            var lanes = new List<FTraceLane>();
            CollectTraceLanes(frame, TTrace.ETraceChannel.Gpu, lanes);
            var all = new List<FTraceGpuEvt>();
            int rawCount = 0;
            for (int li = 0; li < lanes.Count; li++)
            {
                var lane = lanes[li];
                int n = lane.Count;
                var events = lane.Events;
                var valid = new bool[n];
                for (int k = 0; k < n; k++)
                {
                    ref var ev = ref events[k];
                    valid[k] = ev.NameId >= 0 && ev.DurUS >= 0;
                }
                for (int k = 0; k < n; k++)
                {
                    if (valid[k] == false) continue;
                    ref var ev = ref events[k];
                    int d = 0, p = ev.ParentId, guard = 0;
                    while (p >= 0 && p < k && guard < 64)
                    {
                        if (valid[p]) d++;
                        p = events[p].ParentId;
                        guard++;
                    }
                    long st = ev.StartUS - frameBase;
                    all.Add(new FTraceGpuEvt { Name = TTrace.TtTraceNameTable.GetName(ev.NameId), StartUS = st, DurUS = ev.DurUS, Depth = d });
                }
                rawCount += n;
            }
            all.Sort((a, b) =>
            {
                int c = a.StartUS.CompareTo(b.StartUS);
                if (c != 0) return c;
                return b.DurUS.CompareTo(a.DurUS);
            });

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("file: " + file);
            if (warn != null)
                sb.AppendLine("partial: " + warn);
            sb.AppendLine($"frame {frame.FrameIndex} [idx {frameIdx}/{loaded.Count - 1}]  cpuFrame={cpuFrameUS / 1000.0:0.000} ms  mode={mode}" +
                (string.IsNullOrEmpty(nameFilter) ? "" : $"  filter~\"{nameFilter}\""));
            sb.AppendLine();
            if (all.Count == 0)
            {
                sb.AppendLine($"no GPU events (lanes={lanes.Count}, raw={rawCount}, all invalid or unfinished)");
                return sb.ToString();
            }

            long firstUS = all[0].StartUS;
            long lastUS = long.MinValue;
            long sumDurUS = 0;
            var gaps = new List<FGpuGap>();
            if (firstUS > 0)
                gaps.Add(new FGpuGap { StartUS = 0, DurUS = firstUS, Prev = "(frame start)", Next = all[0].Name });
            long coverEnd = all[0].StartUS + all[0].DurUS;
            string coverName = all[0].Name;
            long busyUS = 0;
            long bs = all[0].StartUS, be = coverEnd;
            for (int i = 0; i < all.Count; i++)
            {
                var g = all[i];
                long st = g.StartUS;
                long en = st + g.DurUS;
                sumDurUS += g.DurUS;
                if (en > lastUS) lastUS = en;
                if (i > 0)
                {
                    if (st > be) { busyUS += be - bs; bs = st; be = en; }
                    else if (en > be) be = en;
                    if (st > coverEnd)
                    {
                        gaps.Add(new FGpuGap { StartUS = coverEnd, DurUS = st - coverEnd, Prev = coverName, Next = g.Name });
                        coverEnd = en;
                        coverName = g.Name;
                    }
                    else if (en > coverEnd)
                    {
                        coverEnd = en;
                        coverName = g.Name;
                    }
                }
            }
            busyUS += be - bs;
            long spanUS = lastUS - firstUS;
            long windowEnd = cpuFrameUS > coverEnd ? cpuFrameUS : coverEnd;
            if (coverEnd < windowEnd)
                gaps.Add(new FGpuGap { StartUS = coverEnd, DurUS = windowEnd - coverEnd, Prev = coverName, Next = "(frame end)" });
            gaps.Sort((a, b) => b.DurUS.CompareTo(a.DurUS));

            int maxDepth = 0;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Depth > maxDepth) maxDepth = all[i].Depth;
            long overlapUS = sumDurUS - busyUS;

            sb.AppendLine($"gpu: events={all.Count}  busy={busyUS / 1000.0:0.000} ms ({(cpuFrameUS > 0 ? 100.0 * busyUS / cpuFrameUS : 0):0.0}% of cpuFrame)  span={spanUS / 1000.0:0.000} ms  first=+{firstUS / 1000.0:0.000}  last=+{lastUS / 1000.0:0.000}");
            sb.AppendLine($"     sumPasses={sumDurUS / 1000.0:0.000} ms  overlap={overlapUS / 1000.0:0.000} ms  gapsInSpan={(spanUS - busyUS) / 1000.0:0.000} ms  maxDepth={maxDepth}  lanes={lanes.Count}");
            if (overlapUS > 0)
                sb.AppendLine("     note: overlap > 0 means passes overlap in time (nested/async queues or patched timestamps)");
            if (coverEnd > cpuFrameUS && cpuFrameUS > 0)
                sb.AppendLine($"     note: gpu work extends {(coverEnd - cpuFrameUS) / 1000.0:0.000} ms past cpu frame end");
            sb.AppendLine();

            if (gapsTop > 0)
            {
                sb.AppendLine($"--- top gaps (>= {gapThresholdUS / 1000.0:0.000} ms, top {gapsTop}) ---");
                int shownG = 0;
                for (int i = 0; i < gaps.Count && shownG < gapsTop; i++)
                {
                    var g = gaps[i];
                    if (g.DurUS < gapThresholdUS)
                        break;
                    sb.AppendLine($"  at +{g.StartUS / 1000.0,9:0.000} ms  dur {g.DurUS / 1000.0,8:0.000} ms  {g.Prev}  ->  {g.Next}");
                    shownG++;
                }
                if (shownG == 0)
                    sb.AppendLine("  (none)");
                sb.AppendLine();
            }

            if (mode == "agg" || mode == "both")
            {
                var agg = new Dictionary<string, FTraceAggRow>();
                for (int i = 0; i < all.Count; i++)
                {
                    var g = all[i];
                    if (g.DurUS < minDurUS) continue;
                    if (string.IsNullOrEmpty(nameFilter) == false && g.Name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    FTraceAggRow row;
                    if (agg.TryGetValue(g.Name, out row) == false)
                        row = new FTraceAggRow { Name = g.Name, FirstStartUS = g.StartUS, MinUS = long.MaxValue };
                    row.Count++;
                    row.TotalUS += g.DurUS;
                    if (g.DurUS > row.MaxUS) row.MaxUS = g.DurUS;
                    if (g.DurUS < row.MinUS) row.MinUS = g.DurUS;
                    if (g.StartUS < row.FirstStartUS) row.FirstStartUS = g.StartUS;
                    agg[g.Name] = row;
                }
                var rows = new List<FTraceAggRow>(agg.Values);
                rows.Sort((a, b) => b.TotalUS.CompareTo(a.TotalUS));
                sb.AppendLine($"--- passes by name: shown={Math.Min(top, rows.Count)}/{rows.Count}  sorted by total  minDur={minDurUS / 1000.0:0.000} ms ---");
                sb.AppendLine("     total(ms)  %busy   avg(ms)  max(ms)  min(ms)  count  first(ms)  name");
                int shown = Math.Min(top, rows.Count);
                for (int i = 0; i < shown; i++)
                {
                    var r = rows[i];
                    double pct = busyUS > 0 ? 100.0 * r.TotalUS / busyUS : 0;
                    sb.AppendLine($"  {r.TotalUS / 1000.0,11:0.000} {pct,6:0.0}% {r.TotalUS / r.Count / 1000.0,8:0.000} {r.MaxUS / 1000.0,8:0.000} {r.MinUS / 1000.0,8:0.000} {r.Count,6} {r.FirstStartUS / 1000.0,10:0.000}  {r.Name}");
                }
                if (rows.Count > shown)
                    sb.AppendLine($"  ... {rows.Count - shown} more names truncated (raise top)");
                sb.AppendLine();
            }

            if (mode == "timeline" || mode == "both")
            {
                var rows = new List<FTraceGpuEvt>(all.Count);
                for (int i = 0; i < all.Count; i++)
                {
                    var g = all[i];
                    if (g.DurUS < minDurUS) continue;
                    if (string.IsNullOrEmpty(nameFilter) == false && g.Name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    rows.Add(g);
                }
                sb.AppendLine($"--- timeline: rows={rows.Count} (limit={limit}) ---");
                long prevEnd = 0;
                int shown = Math.Min(rows.Count, limit);
                for (int i = 0; i < shown; i++)
                {
                    var g = rows[i];
                    long gap = g.StartUS - prevEnd;
                    long en = g.StartUS + g.DurUS;
                    if (en > prevEnd) prevEnd = en;
                    string indent = new string(' ', Math.Min(g.Depth, 32) * 2);
                    sb.AppendLine($"  +{g.StartUS / 1000.0,10:0.000} ms  dur {g.DurUS / 1000.0,8:0.000} ms  gap {gap / 1000.0,9:0.000} ms  {indent}{g.Name}");
                }
                if (rows.Count > shown)
                    sb.AppendLine($"  ... {rows.Count - shown} more rows truncated (raise limit)");
            }
            return sb.ToString();
        }

        struct FTraceAggTotal
        {
            public string Name;
            public long Count;
            public long TotalUS;
            public long SelfTotalUS;
            public long MaxUS;
            public long MinUS;
            public long SelfMaxUS;
            public long MaxFrameUS;
            public int MaxFrameIdx;
        }

        /// <summary>
        /// 跨帧聚合: 对指定帧范围按名字汇总 GPU pass / CPU scope 的总耗时、每帧平均、单次最大、
        /// 最差帧及其帧号。用于把 render_perf_report 的 EMA 拆成"哪几帧峰值、平均每帧到底多少"。
        /// 参数: file(可选), channel=gpu|cpu|all, from(默认 0, 负数为从尾倒数),
        /// count(默认 0=全部), lane(CPU 泳道名子串), filter(名字子串), top, minTotalUS。
        /// </summary>
        static string ToolTraceAggregate(JsonElement args)
        {
            string fileArg = null;
            string channel = "all";
            int from = 0;
            int count = 0;
            string laneFilter = null, nameFilter = null;
            int top = 30;
            long minTotalUS = 0;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    fileArg = f.GetString();
                if (args.TryGetProperty("channel", out var ch) && ch.ValueKind == JsonValueKind.String)
                    channel = (ch.GetString() ?? "all").Trim().ToLowerInvariant();
                if (args.TryGetProperty("from", out var fr) && fr.ValueKind == JsonValueKind.Number)
                    from = fr.GetInt32();
                if (args.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number)
                    count = Math.Clamp(c.GetInt32(), 0, 100000);
                if (args.TryGetProperty("lane", out var l) && l.ValueKind == JsonValueKind.String)
                    laneFilter = l.GetString();
                if (args.TryGetProperty("filter", out var fl) && fl.ValueKind == JsonValueKind.String)
                    nameFilter = fl.GetString();
                if (args.TryGetProperty("top", out var tp) && tp.ValueKind == JsonValueKind.Number)
                    top = Math.Clamp(tp.GetInt32(), 1, 500);
                if (args.TryGetProperty("minTotalUS", out var mt) && mt.ValueKind == JsonValueKind.Number)
                    minTotalUS = Math.Clamp(mt.GetInt64(), 0, 100000000);
            }
            bool wantGpu = channel == "all" || channel == "gpu";
            bool wantCpu = channel == "all" || channel == "cpu";
            if (wantGpu == false && wantCpu == false)
                return $"unknown channel \"{channel}\", use gpu|cpu|all";
            var err = LoadTraceFrames(fileArg, out var file, out var loaded, out var warn);
            if (err != null)
                return err;
            int start = from < 0 ? Math.Max(0, loaded.Count + from) : from;
            if (start >= loaded.Count)
                return $"from={from} out of range, file has {loaded.Count} frames";
            int end = count > 0 ? Math.Min(loaded.Count, start + count) : loaded.Count;
            int frameCount = end - start;

            var gpuAgg = new Dictionary<string, FTraceAggTotal>();
            var cpuAgg = new Dictionary<string, FTraceAggTotal>();
            var lanes = new List<FTraceLane>();
            for (int fi = start; fi < end; fi++)
            {
                var frame = loaded[fi];
                long frameBase = frame.StartTimeMicroSecond - frame.TraceBaseUS;
                if (wantGpu)
                {
                    CollectTraceLanes(frame, TTrace.ETraceChannel.Gpu, lanes);
                    var perFrame = new Dictionary<string, long>();
                    for (int li = 0; li < lanes.Count; li++)
                    {
                        var lane = lanes[li];
                        for (int k = 0; k < lane.Count; k++)
                        {
                            ref var ev = ref lane.Events[k];
                            if (ev.NameId < 0 || ev.DurUS < 0) continue;
                            string nm = TTrace.TtTraceNameTable.GetName(ev.NameId);
                            if (string.IsNullOrEmpty(nameFilter) == false && nm.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            FTraceAggTotal row;
                            if (gpuAgg.TryGetValue(nm, out row) == false)
                                row = new FTraceAggTotal { Name = nm, MinUS = long.MaxValue };
                            row.Count++;
                            row.TotalUS += ev.DurUS;
                            row.SelfTotalUS += ev.DurUS;
                            if (ev.DurUS > row.MaxUS) row.MaxUS = ev.DurUS;
                            if (ev.DurUS < row.MinUS) row.MinUS = ev.DurUS;
                            gpuAgg[nm] = row;
                            long acc;
                            perFrame.TryGetValue(nm, out acc);
                            perFrame[nm] = acc + ev.DurUS;
                        }
                    }
                    foreach (var kv in perFrame)
                    {
                        var row = gpuAgg[kv.Key];
                        if (kv.Value > row.MaxFrameUS)
                        {
                            row.MaxFrameUS = kv.Value;
                            row.MaxFrameIdx = frame.FrameIndex;
                        }
                        gpuAgg[kv.Key] = row;
                    }
                }
                if (wantCpu)
                {
                    CollectTraceLanes(frame, TTrace.ETraceChannel.Cpu, lanes);
                    var perFrame = new Dictionary<string, long>();
                    for (int li = 0; li < lanes.Count; li++)
                    {
                        var lane = lanes[li];
                        if (string.IsNullOrEmpty(laneFilter) == false && lane.Name.IndexOf(laneFilter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        int n = lane.Count;
                        var events = lane.Events;
                        var valid = new bool[n];
                        var selfUS = new long[n];
                        for (int k = 0; k < n; k++)
                        {
                            ref var ev = ref events[k];
                            if (ev.NameId < 0 || ev.DurUS < 0) continue;
                            valid[k] = true;
                            selfUS[k] = ev.DurUS;
                        }
                        for (int k = 0; k < n; k++)
                        {
                            if (valid[k] == false) continue;
                            ref var ev = ref events[k];
                            int pid = ev.ParentId;
                            if (pid >= 0 && pid < k && valid[pid])
                                selfUS[pid] -= ev.DurUS;
                        }
                        for (int k = 0; k < n; k++)
                        {
                            if (valid[k] == false) continue;
                            ref var ev = ref events[k];
                            if (selfUS[k] < 0) selfUS[k] = 0;
                            string nm = TTrace.TtTraceNameTable.GetName(ev.NameId);
                            if (string.IsNullOrEmpty(nameFilter) == false && nm.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            FTraceAggTotal row;
                            if (cpuAgg.TryGetValue(nm, out row) == false)
                                row = new FTraceAggTotal { Name = nm, MinUS = long.MaxValue };
                            row.Count++;
                            row.TotalUS += ev.DurUS;
                            row.SelfTotalUS += selfUS[k];
                            if (ev.DurUS > row.MaxUS) row.MaxUS = ev.DurUS;
                            if (ev.DurUS < row.MinUS) row.MinUS = ev.DurUS;
                            if (selfUS[k] > row.SelfMaxUS) row.SelfMaxUS = selfUS[k];
                            cpuAgg[nm] = row;
                            long acc;
                            perFrame.TryGetValue(nm, out acc);
                            perFrame[nm] = acc + selfUS[k];
                        }
                    }
                    foreach (var kv in perFrame)
                    {
                        var row = cpuAgg[kv.Key];
                        if (kv.Value > row.MaxFrameUS)
                        {
                            row.MaxFrameUS = kv.Value;
                            row.MaxFrameIdx = frame.FrameIndex;
                        }
                        cpuAgg[kv.Key] = row;
                    }
                }
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("file: " + file);
            if (warn != null)
                sb.AppendLine("partial: " + warn);
            sb.AppendLine($"frames [{start}..{end - 1}] of {loaded.Count} ({frameCount} frames)  channel={channel}" +
                (string.IsNullOrEmpty(laneFilter) ? "" : $"  lane~\"{laneFilter}\"") +
                (string.IsNullOrEmpty(nameFilter) ? "" : $"  filter~\"{nameFilter}\""));
            sb.AppendLine();

            if (wantGpu)
            {
                var rows = new List<FTraceAggTotal>();
                foreach (var kv in gpuAgg)
                {
                    if (kv.Value.TotalUS < minTotalUS) continue;
                    rows.Add(kv.Value);
                }
                rows.Sort((a, b) => b.TotalUS.CompareTo(a.TotalUS));
                sb.AppendLine($"=== GPU passes by name: shown={Math.Min(top, rows.Count)}/{rows.Count}  sorted by total ===");
                sb.AppendLine("      total(ms) avg/frame  maxFrame(idx)    maxEv    minEv   count cnt/frame  name");
                int shown = Math.Min(top, rows.Count);
                for (int i = 0; i < shown; i++)
                {
                    var r = rows[i];
                    sb.AppendLine($"  {r.TotalUS / 1000.0,12:0.000} {r.TotalUS / 1000.0 / frameCount,9:0.000} {r.MaxFrameUS / 1000.0,10:0.000}({r.MaxFrameIdx,-5}) {r.MaxUS / 1000.0,8:0.000} {r.MinUS / 1000.0,8:0.000} {r.Count,7} {r.Count / (double)frameCount,8:0.00}  {r.Name}");
                }
                if (rows.Count > shown)
                    sb.AppendLine($"  ... {rows.Count - shown} more names truncated (raise top)");
                sb.AppendLine();
            }

            if (wantCpu)
            {
                var rows = new List<FTraceAggTotal>();
                foreach (var kv in cpuAgg)
                {
                    if (kv.Value.SelfTotalUS < minTotalUS) continue;
                    rows.Add(kv.Value);
                }
                rows.Sort((a, b) => b.SelfTotalUS.CompareTo(a.SelfTotalUS));
                sb.AppendLine($"=== CPU scopes by name: shown={Math.Min(top, rows.Count)}/{rows.Count}  sorted by self(exclusive) ===");
                sb.AppendLine("    selfTotal  self/frm  selfMaxEv  inclTotal  incl/frm  inclMaxEv  maxFrameSelf(idx)   count cnt/frame  name");
                int shown = Math.Min(top, rows.Count);
                for (int i = 0; i < shown; i++)
                {
                    var r = rows[i];
                    sb.AppendLine($"  {r.SelfTotalUS / 1000.0,11:0.000} {r.SelfTotalUS / 1000.0 / frameCount,8:0.000} {r.SelfMaxUS / 1000.0,9:0.000} {r.TotalUS / 1000.0,11:0.000} {r.TotalUS / 1000.0 / frameCount,8:0.000} {r.MaxUS / 1000.0,9:0.000} {r.MaxFrameUS / 1000.0,10:0.000}({r.MaxFrameIdx,-5}) {r.Count,7} {r.Count / (double)frameCount,8:0.00}  {r.Name}");
                }
                if (rows.Count > shown)
                    sb.AppendLine($"  ... {rows.Count - shown} more names truncated (raise top)");
            }
            return sb.ToString();
        }

        // ---------- rvt_layer_probe (RVT 已删除, 仅保留占位) ----------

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
        /// 旧的 RVT atlas 回读探针。RVT 路径已在 P5 收口时删除,
        /// 现在只做地形/level 存在性检查并返回迁移提示。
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

            // RVT atlas/slot 已随 RVT 路径删除; SVT 侧看 TtEngine.Instance.SvtManager.GetPoolStatLine()
            // 或日志里的 "SvtFeedback:" 统计行诊断。
            return $"level({levelX},{levelZ}) RVT path removed in P5: check TtSvtManager.GetPoolStatLine() or the SvtFeedback log line";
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

        // ---------- plugin_tool_schemas ----------

        /// <summary>
        /// 以 JSON 返回插件侧工具注册表(名字/说明/参数), 供 MCP bridge 生成本地 tools/list。
        /// plugin_tools 只有 "name: description" 文本, 参数类型和必填信息在 TtMCPToolDefinition.Parameters 里。
        /// </summary>
        static string ToolPluginToolSchemas(JsonElement args)
        {
            var plugin = Bricks.AIGC.TtMCPPlugin.FindMCPPlugin();
            if (plugin == null)
                return "{\"error\":\"MCPServer plugin not loaded\",\"tools\":[]}";
            var list = new List<object>();
            foreach (var tool in plugin.ListTools())
            {
                var parameters = new List<object>();
                foreach (var p in tool.Parameters)
                {
                    parameters.Add(new
                    {
                        name = p.Name,
                        type = p.Type,
                        description = p.Description,
                        required = p.Required,
                    });
                }
                list.Add(new
                {
                    name = tool.Name,
                    description = tool.Description,
                    returnDescription = tool.ReturnDescription,
                    parameters,
                });
            }
            return JsonSerializer.Serialize(new { count = list.Count, tools = list });
        }

        // ---------- policy_node_prop ----------

        /// <summary>
        /// 读写 RenderPolicy 里某个 RenderGraphNode 的属性 (CloudRenderScale / OutputScaleFactor / Enable …)。
        /// 作用: 在同一次运行里换参数再量 GPU 耗时, 不用每轮都重编。value 不给就只读。
        /// node 传 "*" 时列出所有节点类型与 Enable, 用来找准确的类型名子串。
        /// node 传 "@policy" 时读写 policy 自身的属性 (EnableSSR / EnableGI / EnableAO / EnableDecal …)。
        /// args: node(节点类型短名子串 / "@policy", 如 "ReSTIRGI"), prop(属性名), value(可选), scene(可选)
        /// </summary>
        static bool TryConvertPolicyPropValue(JsonElement value, Type pt, out object newValue, out string error)
        {
            error = null;
            newValue = null;
            try
            {
                if (pt == typeof(float)) newValue = (float)value.GetDouble();
                else if (pt == typeof(double)) newValue = value.GetDouble();
                else if (pt == typeof(int)) newValue = value.GetInt32();
                else if (pt == typeof(bool)) newValue = value.GetBoolean();
                else if (pt == typeof(string)) newValue = value.GetString();
                else if (pt.IsEnum) newValue = Enum.Parse(pt, value.GetString(), true);
                else newValue = Convert.ChangeType(value.GetRawText(), pt);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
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
                if (policy == null && TtEngine.Instance.GameInstance != null)
                {
                    // PIE 渲染策略挂在 GameInstance.WorldViewportSlate 上, 不在 AssetEditorManager 里
                    var pieVp = TtEngine.Instance.GameInstance.WorldViewportSlate;
                    if (pieVp?.RenderPolicy != null)
                    {
                        policy = pieVp.RenderPolicy;
                        owner = $"PIE:{pieVp.Title}";
                    }
                }
                if (policy == null) { result = "no render policy (no scene editor / asset editor / PIE with RenderPolicy)"; return; }
                if (listOnly)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"policy = {owner}\n");
                    sb.Append($"  features: Lights={policy.EnableLocalLights} AO={policy.EnableAO} GI={policy.EnableGI} Decal={policy.EnableDecal} SSR={policy.EnableSSR} Denoise={policy.EnableDenoise}\n");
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
                if (string.Equals(nodeFilter, "@policy", StringComparison.OrdinalIgnoreCase))
                {
                    var pi = policy.GetType().GetProperty(propName,
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (pi == null || pi.CanRead == false)
                    {
                        result = $"policy has no readable property '{propName}'";
                        return;
                    }
                    object oldValue = pi.GetValue(policy);
                    if (hasValue == false || pi.CanWrite == false)
                    {
                        result = $"[{owner}] policy.{propName} = {oldValue}";
                        return;
                    }
                    if (TryConvertPolicyPropValue(value, pi.PropertyType, out var newValue, out var convertErr) == false)
                    {
                        result = $"cannot convert value for policy.{propName}: {convertErr}";
                        return;
                    }
                    pi.SetValue(policy, newValue);
                    result = $"[{owner}] policy.{propName}: {oldValue} -> {pi.GetValue(policy)}";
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
                    if (TryConvertPolicyPropValue(value, pi.PropertyType, out newValue, out var convertErr) == false)
                    {
                        result = $"cannot convert value for {type.Name}.{propName}: {convertErr}";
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

        // ---------- pie ----------

        static volatile int mPieOpState = 0; // 0=idle 1=running 2=done 3=failed
        static string mPieOpError = null;

        /// <summary>
        /// 走和 PIE Controller 的 Play 按钮完全相同的链路启动 PIE:
        /// 投到 Logic 线程设置 PlayMode=PlayerInEditor 并 await StartPlayInEditor,
        /// 网络线程轮询状态标志等 BeginPlay 返回。
        /// args: action(start|stop|status, 默认 start), macross(资产名, 省略用 Config.PlayGameName), ds(可选)
        /// </summary>
        static string ToolPie(JsonElement args)
        {
            string action = "start";
            string macross = null;
            bool startDS = false;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String)
                    action = (a.GetString() ?? "start").Trim().ToLowerInvariant();
                if (args.TryGetProperty("macross", out var m) && m.ValueKind == JsonValueKind.String)
                    macross = m.GetString();
                if (string.IsNullOrEmpty(macross) && args.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    macross = n.GetString();
                if (args.TryGetProperty("ds", out var ds) && (ds.ValueKind == JsonValueKind.True || ds.ValueKind == JsonValueKind.False))
                    startDS = ds.GetBoolean();
            }
            if (GetMainEditor() == null)
                return "main editor application not ready";

            if (action == "status")
            {
                var gi = TtEngine.Instance.GameInstance;
                if (gi == null)
                    return $"pie: not running playMode={TtEngine.Instance.PlayMode}";
                return $"pie: running title={gi.WorldViewportSlate?.Title} playMode={TtEngine.Instance.PlayMode}";
            }

            if (action == "stop")
            {
                if (TtEngine.Instance.GameInstance == null)
                    return $"pie: not running (playMode={TtEngine.Instance.PlayMode})";
                var stopErr = RunOnMainAndWait(() => TtEngine.Instance.PIEModule.EndPlayInEditor(), 120000);
                if (stopErr != null)
                    return "pie stop failed: " + stopErr;
                // 视口销毁/程序集卸载有些在后续帧完成, 稍等一下再报状态
                var swStop = System.Diagnostics.Stopwatch.StartNew();
                while (TtEngine.Instance.GameInstance != null && swStop.ElapsedMilliseconds < 30000)
                    System.Threading.Thread.Sleep(50);
                if (TtEngine.Instance.GameInstance != null)
                    return $"pie: stop pending (GameInstance still alive) playMode={TtEngine.Instance.PlayMode}";
                return $"pie: stopped playMode={TtEngine.Instance.PlayMode}";
            }

            if (action != "start")
                return $"unknown action '{action}' (use start|stop|status)";

            if (TtEngine.Instance.GameInstance != null)
                return $"pie: already running title={TtEngine.Instance.GameInstance.WorldViewportSlate?.Title}";

            RName target;
            if (string.IsNullOrEmpty(macross))
                target = TtEngine.Instance.Config.PlayGameName;
            else if (macross.Contains(':'))
                target = RName.ParseFrom(macross);
            else
                target = RName.GetRName(macross);
            if (target == null || string.IsNullOrEmpty(target.Name))
                return "pie: no macross (pass macross=xxx.macross:Game or set Config.PlayGameName)";

            mPieOpError = null;
            mPieOpState = 1;
            TtEngine.Instance.EventPoster.RunOn(async (state) =>
            {
                try
                {
                    TtEngine.Instance.PlayMode = EPlayMode.PlayerInEditor;
                    var ret = await TtEngine.Instance.PIEModule.StartPlayInEditor(TtEngine.Instance.GfxDevice.SlateApplication, target, startDS);
                    if (ret == false)
                    {
                        TtEngine.Instance.PIEModule.EndPlayInEditor();
                        TtEngine.Instance.PlayMode = EPlayMode.Editor;
                        mPieOpError = $"StartPlayInEditor returned false: {target}";
                        mPieOpState = 3;
                    }
                    else
                    {
                        mPieOpState = 2;
                    }
                    return ret;
                }
                catch (Exception ex)
                {
                    mPieOpError = ex.ToString();
                    mPieOpState = 3;
                    return false;
                }
            }, Thread.Async.EAsyncTarget.Logic);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (mPieOpState == 1)
            {
                if (sw.ElapsedMilliseconds > 120000)
                    return $"pie start timed out: {target}";
                System.Threading.Thread.Sleep(50);
            }
            if (mPieOpState != 2)
                return "pie start failed: " + (mPieOpError ?? "unknown");
            // BeginPlay 返回后游戏视口挂到 Slate 还要一两帧
            System.Threading.Thread.Sleep(500);
            var game = TtEngine.Instance.GameInstance;
            if (game == null)
                return $"pie: start returned ok but GameInstance is null ({target})";
            return $"pie: running {target} title={game.WorldViewportSlate?.Title} playMode={TtEngine.Instance.PlayMode}";
        }

        // ---------- open_asset / select_scene_node / focus_panel / set_theme ----------

        static volatile int mAssetOpenState = 0;
        static string mAssetOpenError = null;

        static async Thread.Async.TtTask OpenAssetAsync(string assetName, RName.ERNameType rnameType)
        {
            try
            {
                var rname = RName.GetRName(assetName, rnameType);
                var ameta = TtEngine.Instance.AssetMetaManager.GetAssetMeta(rname);
                if (ameta == null)
                {
                    mAssetOpenError = $"asset meta not found: {rname}";
                    mAssetOpenState = 3;
                    return;
                }
                var type = Rtti.TtTypeDesc.TypeOf(ameta.TypeStr)?.SystemType;
                var attrs = type?.GetCustomAttributes(typeof(Editor.TtAssetEditorAttribute), false);
                if (attrs == null || attrs.Length == 0)
                {
                    mAssetOpenError = $"no TtAssetEditorAttribute on type: {ameta.TypeStr}";
                    mAssetOpenState = 3;
                    return;
                }
                var editorAttr = attrs[0] as Editor.TtAssetEditorAttribute;
                var ok = await TtAssetEditorManager.TryOpenEditor(editorAttr.EditorType, rname, null, true);
                if (!ok)
                {
                    mAssetOpenError = $"TryOpenEditor returned false for {rname}";
                    mAssetOpenState = 3;
                    return;
                }
                TtMainEditorApplication.NeedFocusWindowName = rname.Name;
                mAssetOpenState = 2;
            }
            catch (Exception ex)
            {
                mAssetOpenError = ex.ToString();
                mAssetOpenState = 3;
            }
        }

        static string ToolOpenAsset(JsonElement args)
        {
            string name = null;
            string scope = "Game";
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    name = n.GetString();
                if (args.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String)
                    scope = t.GetString();
            }
            if (string.IsNullOrEmpty(name))
                return "missing required arg: name";
            if (GetMainEditor() == null)
                return "main editor application not ready";
            if (!Enum.TryParse<RName.ERNameType>(scope, true, out var rnameType))
                rnameType = RName.ERNameType.Game;

            mAssetOpenError = null;
            mAssetOpenState = 1;
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                OpenAssetAsync(name, rnameType).AddWaitTask();
                return true;
            }, Thread.Async.EAsyncTarget.Main);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (mAssetOpenState == 1)
            {
                if (sw.ElapsedMilliseconds > 60000)
                    return $"open_asset timed out: {name}";
                System.Threading.Thread.Sleep(50);
            }
            if (mAssetOpenState != 2)
                return $"open_asset failed: {mAssetOpenError ?? "unknown"}";
            System.Threading.Thread.Sleep(350);
            return $"asset opened: {name}:{rnameType}";
        }

        static GamePlay.Scene.TtNode FindNodeByName(GamePlay.Scene.TtNode root, string targetName)
        {
            if (root == null)
                return null;
            if (string.Equals(root.NodeName, targetName, StringComparison.OrdinalIgnoreCase))
                return root;
            for (int i = 0; i < root.Children.Count; i++)
            {
                var found = FindNodeByName(root.Children[i], targetName);
                if (found != null)
                    return found;
            }
            return null;
        }

        static string ToolSelectSceneNode(JsonElement args)
        {
            string nodeName = null;
            string sceneName = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("node", out var n) && n.ValueKind == JsonValueKind.String)
                    nodeName = n.GetString();
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String)
                    sceneName = s.GetString();
            }
            if (string.IsNullOrEmpty(nodeName))
                return "missing required arg: node";

            string result = null;
            var err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { result = "no open scene editor"; return; }
                var target = FindNodeByName(se.PreviewViewport?.World?.Root, nodeName);
                if (target == null) { result = $"node not found: {nodeName}"; return; }
                se.PreviewViewport.OnHitproxySelectedMulti(true, target);
                TtMainEditorApplication.NeedFocusPanelName = EGui.UIProxy.DockProxy.GetDockWindowName("NodeDetails", se.DockKeyClass);
                result = $"selected node: {target.NodeName} ({target.GetType().Name})";
            }, 10000);
            return err ?? result;
        }

        static string ToolFocusPanel(JsonElement args)
        {
            string windowName = null;
            string panelName = null;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("window", out var w) && w.ValueKind == JsonValueKind.String)
                    windowName = w.GetString();
                if (args.TryGetProperty("panel", out var p) && p.ValueKind == JsonValueKind.String)
                    panelName = p.GetString();
            }
            var err = RunOnMainAndWait(() =>
            {
                if (!string.IsNullOrEmpty(windowName))
                    TtMainEditorApplication.NeedFocusWindowName = windowName;
                if (!string.IsNullOrEmpty(panelName))
                {
                    var active = GetMainEditor()?.AssetEditorManager?.CurrentActiveEditor?.GetRootForm();
                    if (active != null && active.DockKeyClass.m_ClassId != 0)
                        TtMainEditorApplication.NeedFocusPanelName = EGui.UIProxy.DockProxy.GetDockWindowName(panelName, active.DockKeyClass);
                    else
                        TtMainEditorApplication.NeedFocusPanelName = panelName;
                }
            }, 5000);
            return err ?? $"focused window={windowName ?? "-"} panel={panelName ?? "-"}";
        }

        static string ToolSetTheme(JsonElement args)
        {
            string presetName = null;
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("preset", out var p) && p.ValueKind == JsonValueKind.String)
                presetName = p.GetString();
            if (string.IsNullOrEmpty(presetName) || !Enum.TryParse<EGui.UIProxy.ETitanThemePreset>(presetName, true, out var preset))
                return "invalid preset; expected StudioDark | GraphiteDark | TitanSlateDark";
            var err = RunOnMainAndWait(() =>
            {
                EGui.UIProxy.StyleConfig.Instance.ThemePreset = preset;
            }, 5000);
            return err ?? $"theme set to {preset}";
        }

        // ---------- capture_viewport_png / set_camera ----------

        static unsafe string ToolCaptureViewportPng(JsonElement args)
        {
            string sceneName = null;
            string outPath = null;
            bool saveSnap = false;
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String)
                    sceneName = s.GetString();
                if (args.TryGetProperty("output", out var o) && o.ValueKind == JsonValueKind.String)
                    outPath = o.GetString();
                if (args.TryGetProperty("save_snap", out var ss) && ss.ValueKind == JsonValueKind.True)
                    saveSnap = true;
            }
            if (string.IsNullOrWhiteSpace(outPath))
                outPath = IO.TtFileManager.CombinePath(TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Cache), "mcp_viewport.png");

            NxRHI.TtSrView srv = null;
            RName snapAssetName = null;
            IO.IAssetMeta snapMeta = null;
            string err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { err = "no open scene editor"; return; }
                srv = se.PreviewViewport?.RenderPolicy?.GetFinalShowRSV();
                if (srv == null) { err = "viewport final RSV is null"; return; }
                if (saveSnap && se.AssetName != null)
                {
                    snapAssetName = se.AssetName;
                    snapMeta = se.GetAsset()?.GetAMeta();
                    TtSnapshot.Save(snapAssetName, snapMeta, srv);
                }
            }, 10000);
            if (err != null)
                return err;

            IO.TtFileManager.SureDirectory(IO.TtFileManager.GetParentPathName(outPath));
            var rc = TtEngine.Instance.GfxDevice.RenderContext;
            var tex = srv.GetTexture();
            var fenceDesc = new NxRHI.FFenceDesc();
            fenceDesc.m_InitValue = 0;
            var fence = rc.CreateFence(in fenceDesc, "mcp_capture");
            var cpDraw = rc.CreateCopyDraw();
            var readable = tex.CreateReadable(rc.mCoreObject, 0, cpDraw.mCoreObject);

            TtEngine.Instance.GfxDevice.RenderQueue.QueueCmd((NxRHI.TtRCmdQueue queue, ref NxRHI.FRCmdInfo info) =>
            {
                using (var cmd = new NxRHI.FTransientCmd(NxRHI.EQueueType.QU_Default, "MCP.CaptureViewport"))
                {
                    cmd.CmdList.PushGpuDraw(cpDraw.mCoreObject);
                }
                rc.GpuQueue.IncreaseSignal(fence);
                cpDraw.Dispose();
                cpDraw = null;
            }, "MCP Copy Viewport");

            fence.Wait(1);
            var done = new System.Threading.ManualResetEventSlim(false);
            var gpuDataBlob = new Support.TtBlobObject();
            var bufferData = new Support.TtBlobObject();
            TtEngine.Instance.GfxDevice.RenderQueue.QueueCmd((NxRHI.TtRCmdQueue queue, ref NxRHI.FRCmdInfo info) =>
            {
                readable.FetchGpuData(rc.mCoreObject, 0, (IBlobObject)gpuDataBlob.mCoreObject);
                readable.Dispose();
                NxRHI.ITexture.BuildImage2DBlob((IBlobObject)bufferData.mCoreObject, (IBlobObject)gpuDataBlob.mCoreObject, tex.Desc);
                done.Set();
            }, "MCP Fetch Viewport");
            if (!done.Wait(15000))
                return "capture_viewport_png fetch timed out";

            byte* pPixelData = (byte*)bufferData.mCoreObject.GetData();
            if (pPixelData == (byte*)0)
                return "capture_viewport_png returned empty pixel data";
            var pBitmapDesc = (NxRHI.FPixelDesc*)pPixelData;
            pPixelData += sizeof(NxRHI.FPixelDesc);
            int w = (int)pBitmapDesc->Width;
            int h = (int)pBitmapDesc->Height;
            var image = StbImageSharp.TtMemImage.FromResult(pPixelData, w, h,
                StbImageSharp.ColorComponents.RedGreenBlueAlpha, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            using (var fs = new System.IO.FileStream(outPath, System.IO.FileMode.Create, System.IO.FileAccess.Write))
            {
                var writer = new StbImageWriteSharp.ImageWriter();
                writer.WritePng(image.Data, image.Width, image.Height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, fs);
            }
            return $"captured {w}x{h} -> {outPath}";
        }

        static string ToolSetCamera(JsonElement args)
        {
            string sceneName = null;
            DVector3 pos = new DVector3(0, 1.8, -2.5);
            DVector3 lookAt = new DVector3(0, 2.0, 8.0);
            if (args.ValueKind == JsonValueKind.Object)
            {
                if (args.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.String)
                    sceneName = s.GetString();
                if (args.TryGetProperty("pos", out var p) && p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 3)
                    pos = new DVector3(p[0].GetDouble(), p[1].GetDouble(), p[2].GetDouble());
                if (args.TryGetProperty("look_at", out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() == 3)
                    lookAt = new DVector3(l[0].GetDouble(), l[1].GetDouble(), l[2].GetDouble());
            }
            string result = null;
            var err = RunOnMainAndWait(() =>
            {
                var se = FindSceneEditor(sceneName);
                if (se == null) { result = "no open scene editor"; return; }
                se.PreviewViewport?.CameraController?.Camera?.LookAtLH(in pos, in lookAt, in Vector3.Up);
                result = $"camera set pos=({pos.X:F2},{pos.Y:F2},{pos.Z:F2}) lookAt=({lookAt.X:F2},{lookAt.Y:F2},{lookAt.Z:F2})";
            }, 5000);
            return err ?? result;
        }

        public static void RegisterAndStartup()
        {
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("open_scene", ToolOpenScene);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("open_asset", ToolOpenAsset);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("select_scene_node", ToolSelectSceneNode);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("focus_panel", ToolFocusPanel);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("set_theme", ToolSetTheme);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("capture_viewport_png", ToolCaptureViewportPng);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("set_camera", ToolSetCamera);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("pie", ToolPie);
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
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_frames", ToolTraceFrames);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_cpu", ToolTraceCpu);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_gpu", ToolTraceGpu);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("trace_aggregate", ToolTraceAggregate);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("plugin_tool", ToolPluginTool);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("plugin_tools", ToolPluginTools);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("plugin_tool_schemas", ToolPluginToolSchemas);
            Bricks.AIGC.TtEngineMCPServer.RegisterTool("policy_node_prop", ToolPolicyNodeProp);
            Bricks.AIGC.TtEngineMCPServer.Startup(18118);   // 8818 被系统 http.sys 占用
        }
    }
}
