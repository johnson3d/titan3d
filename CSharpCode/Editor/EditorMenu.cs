using EngineNS.Macross;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EngineNS.EGui.Controls.PropertyGrid;
using EngineNS.EGui.UIProxy;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace EngineNS.Editor
{
    /// <summary>将同步 static void 方法注册到主菜单，例如 [TtEditorMenu("Test/Lake Hotfix")]。</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class TtEditorMenuAttribute(string path) : Attribute
    {
        public string Path { get; } = path;
    }

    [PGNoCategory]
    public sealed class TtEditorMenuArguments : IPropertyCustomization
    {
        private readonly ParameterInfo[] mParameters;
        private readonly object[] mValues;
        internal MethodInfo Method { get; }
        public string Path { get; }
        public bool IsPropertyVisibleDirty { get; set; }

        internal TtEditorMenuArguments(MethodInfo method, string path)
        {
            Method = method;
            Path = path;
            mParameters = method.GetParameters();
            mValues = new object[mParameters.Length];
            foreach (var p in mParameters)
            {
                var type = p.ParameterType;
                mValues[p.Position] = p.HasDefaultValue && p.DefaultValue != DBNull.Value && p.DefaultValue != Missing.Value
                    ? p.DefaultValue : type == typeof(string) ? string.Empty : type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }

        public void GetProperties(ref CustomPropertyDescriptorCollection collection, bool parentIsValueType)
        {
            foreach (var p in mParameters)
            {
                var desc = PropertyCollection.PropertyDescPool.QueryObjectSync();
                desc.Name = p.Name;
                desc.DisplayOrder = p.Position;
                desc.PropertyType = Rtti.TtTypeDesc.TypeOf(p.ParameterType) ?? new Rtti.TtTypeDesc { SystemType = p.ParameterType };
                desc.ObjectInstance = this;
                desc.IsBrowsable = true;
                collection.Add(desc);
            }
        }

        private ParameterInfo GetParameter(string name) =>
            Array.Find(mParameters, p => p.Name == name) ?? throw new ArgumentException($"Unknown menu parameter: {name}", nameof(name));

        public object GetPropertyValue(string propertyName) => mValues[GetParameter(propertyName).Position];

        public void SetPropertyValue(string propertyName, object value)
        {
            var p = GetParameter(propertyName);
            mValues[p.Position] = Support.TConvert.ToObject(p.ParameterType, value);
        }

        internal void Invoke() => Method.Invoke(null, mValues);
    }

    /// <summary>由编辑器实例持有。只在程序集集合变化时重建自己添加的菜单项。</summary>
    public sealed class TtEditorMenuRegistry(List<MenuItemProxy> menus)
    {
        // 菜单不能持有可卸载插件的 MethodInfo。通过弱键缓存扫描结果，点击时才解析方法。
        private sealed record Entry(string[] Path, int Token);
        private readonly ConditionalWeakTable<Assembly, List<Entry>> mCache = new();
        private readonly List<WeakReference<Assembly>> mSources = new();
        private readonly List<(IList Parent, MenuItemProxy Item)> mAdded = new();
        public TtEditorMenuArguments Pending { get; private set; }

        private static List<Entry> Scan(Assembly assembly)
        {
            var entries = new List<Entry>();
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            foreach (var type in types)
            {
                if (type == null)
                    continue;
                // 插件可能缺少可选依赖，单个类型解析失败不应阻断其余菜单注册。
                try { ScanType(type, entries); }
                catch (Exception ex) when (ex is TypeLoadException or System.IO.FileNotFoundException or System.IO.FileLoadException or BadImageFormatException)
                {
                    Warn($"Cannot scan editor menus on {type.FullName}: {ex.Message}");
                }
            }
            return entries;
        }

        private static void ScanType(Type type, List<Entry> entries)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var method in type.GetMethods(flags))
            {
                if (!method.IsDefined(typeof(TtEditorMenuAttribute), false))
                    continue;
                var path = method.GetCustomAttribute<TtEditorMenuAttribute>().Path?.Split('/', StringSplitOptions.TrimEntries);
                if (path == null || path.Any(string.IsNullOrEmpty) || method.ContainsGenericParameters ||
                    method.IsAbstract || method.ReturnType != typeof(void) ||
                    method.IsDefined(typeof(AsyncStateMachineAttribute), false) ||
                    method.GetParameters().Any(p => string.IsNullOrEmpty(p.Name) || p.ParameterType.IsByRef ||
                        p.ParameterType.IsByRefLike || p.ParameterType.IsPointer || p.ParameterType.IsFunctionPointer))
                {
                    Warn($"Invalid static void menu command: {type.FullName}.{method.Name}");
                    continue;
                }
                entries.Add(new Entry(path, method.MetadataToken));
            }
        }

        public void Sync(IReadOnlyList<Assembly> assemblies)
        {
            if (assemblies.Count == mSources.Count)
            {
                int i = 0;
                while (i < assemblies.Count && mSources[i].TryGetTarget(out var previous) && previous == assemblies[i])
                    i++;
                if (i == assemblies.Count)
                    return;
            }

            if (Pending != null && !assemblies.Contains(Pending.Method.Module.Assembly))
                Cancel();
            for (int i = mAdded.Count - 1; i >= 0; i--)
            {
                var (parent, item) = mAdded[i];
                if (item.SubMenus.Count == 0)
                    parent.Remove(item);
            }
            mAdded.Clear();
            mSources.Clear();
            foreach (var assembly in assemblies)
            {
                var source = new WeakReference<Assembly>(assembly);
                mSources.Add(source);
                foreach (var entry in mCache.GetValue(assembly, Scan))
                    Register(source, entry);
            }
        }

        private void Register(WeakReference<Assembly> source, Entry entry)
        {
            IList parent = menus;
            for (int i = 0; i < entry.Path.Length; i++)
            {
                string label = TtLocalization.Tr(entry.Path[i]);
                var item = parent.OfType<MenuItemProxy>().FirstOrDefault(m => m.MenuName == label);
                bool leaf = i == entry.Path.Length - 1;
                if (item != null && (leaf || item.Action != null && item.SubMenus.Count == 0))
                {
                    Warn($"Duplicate editor menu path: {string.Join("/", entry.Path)}");
                    return;
                }
                if (item == null)
                {
                    item = new MenuItemProxy { MenuName = label, IsTopMenuItem = i == 0 };
                    mAdded.Add((parent, item));
                    parent.Add(item);
                }
                if (leaf)
                    item.Action = (_, _) => Select(source, entry);
                parent = item.SubMenus;
            }
        }

        private void Select(WeakReference<Assembly> source, Entry entry)
        {
            try
            {
                if (!source.TryGetTarget(out var assembly))
                    return;
                var method = (MethodInfo)assembly.ManifestModule.ResolveMethod(entry.Token);
                var args = new TtEditorMenuArguments(method, string.Join(" / ", entry.Path));
                if (method.GetParameters().Length == 0)
                    args.Invoke();
                else
                    Pending = args;
            }
            catch (Exception ex) { Report(ex); }
        }

        public void Cancel() => Pending = null;

        public void Confirm()
        {
            var args = Pending;
            Pending = null;
            try { args?.Invoke(); }
            catch (Exception ex) { Report(ex); }
        }

        private static void Warn(string text) =>
            Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Warning, text);

        private static void Report(Exception ex) =>
            Profiler.Log.WriteException(ex is TargetInvocationException { InnerException: not null } ? ex.InnerException : ex);
    }

    /// <summary>
    /// Manages the "Plugins" main menu. Plugins that implement
    /// <see cref="Bricks.AssemblyLoader.IPluginMenu"/> are automatically
    /// collected after plugin loading and drawn as sub-menus.
    /// Owned by <see cref="TtMainEditorApplication"/>.
    /// </summary>
    public class TtPluginMenuManager
    {
        private readonly List<Bricks.AssemblyLoader.IPluginMenu> mMenuProviders = new();
        private int mLastPluginCount = -1;

        public void RegisterMenuProvider(Bricks.AssemblyLoader.IPluginMenu provider)
        {
            if (!mMenuProviders.Contains(provider))
                mMenuProviders.Add(provider);
        }

        public void UnregisterMenuProvider(Bricks.AssemblyLoader.IPluginMenu provider)
        {
            mMenuProviders.Remove(provider);
        }

        /// <summary>
        /// Re-scan loaded plugin modules when the count changes (new plugin loaded / hot-reload).
        /// </summary>
        private void SyncFromPluginModules()
        {
            var manager = TtEngine.Instance?.PluginModuleManager;
            if (manager == null)
                return;

            int currentCount = manager.PluginModules.Count;
            if (currentCount == mLastPluginCount)
                return;
            mLastPluginCount = currentCount;

            foreach (var kv in manager.PluginModules)
            {
                var plugin = kv.Value.GetPluginObject<Bricks.AssemblyLoader.IPlugin>();
                if (plugin is Bricks.AssemblyLoader.IPluginMenu pluginMenu && !mMenuProviders.Contains(pluginMenu))
                    mMenuProviders.Add(pluginMenu);
            }
        }

        public unsafe void DrawPluginsMenu()
        {
            SyncFromPluginModules();

            if (mMenuProviders.Count == 0)
                return;

            if (ImGuiAPI.BeginMenu(TtLocalization.Tr("Plugins"), true))
            {
                for (int i = 0; i < mMenuProviders.Count; i++)
                {
                    var provider = mMenuProviders[i];
                    if (ImGuiAPI.BeginMenu(provider.PluginMenuName, true))
                    {
                        provider.OnDrawPluginMenu();
                        ImGuiAPI.EndMenu();
                    }
                }
                ImGuiAPI.EndMenu();
            }
        }
    }

    public class TtRenderDocFrameCountMenuItem : EGui.UIProxy.IUIProxyBase
    {
        public void Cleanup() { }
        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            await Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }
        public unsafe bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            ImGuiAPI.Text(TtLocalization.Tr("Frames:"));
            ImGuiAPI.SameLine(0, 4);
            ImGuiAPI.SetNextItemWidth(120);
            int frameCount = Math.Max(1, TtEngine.Instance.EditorInstance.RenderDocCaptureFrameCount);
            // step=0 让 InputInt 走纯 InputText 分支。带 step 时 ImGui 会在右侧画 +/- 两个按钮,
            // 按钮边长按 GetFrameHeight() 算(高 DPI 下约 50px), 两个按钮加间距就吃光了 ItemWidth,
            // 文本区只剩 1~3px, 表现为"输入框空白"。
            if (ImGuiAPI.InputInt("##CapFrames", ref frameCount, 0, 0, ImGuiInputTextFlags_.ImGuiInputTextFlags_CharsDecimal))
            {
                TtEngine.Instance.EditorInstance.RenderDocCaptureFrameCount = Math.Max(1, frameCount);
            }
            return false;
        }
    }

    /// <summary>
    /// 抓帧后是否立即用 RenderDoc UI 打开 rdc 的开关(菜单里的 check)。
    /// 直接读写 CmdQueue.OpenRenderDocAfterCapture: 真实值只有这一份,
    /// MCP 等自动化入口会临时置 false(不弹 UI), 每帧从字段重读才能避免菜单显示与实际脱节。
    /// </summary>
    public class TtRenderDocOpenAfterCaptureMenuItem : EGui.UIProxy.IUIProxyBase
    {
        public void Cleanup() { }
        public async System.Threading.Tasks.Task<bool> Initialize()
        {
            await Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }
        public unsafe bool OnDraw(in ImDrawList drawList, in Support.TtAnyPointer drawData)
        {
            var queue = TtEngine.Instance.GfxDevice?.RenderQueue;
            if (queue == null)
                return false;
            bool open = queue.OpenRenderDocAfterCapture;
            if (ImGuiAPI.Checkbox(TtLocalization.Tr("Open RDC After Capture"), ref open))
            {
                queue.OpenRenderDocAfterCapture = open;
            }
            return false;
        }
    }

    public partial class TtMainEditorApplication
    {
#if DEBUG && PWindow
        // 显式传入构建摘要时，在编辑器首次绘制主菜单后运行一次相同的测试。
        private string mLakeTestHash = TtEngine.FindArgument(Environment.GetCommandLineArgs(), "TestLakeHotfix=");

        [TtEditorMenu("Test/Lake Hotfix")]
        static void TestLakeHotfix() => RunLakeHotfix();

        [TtEditorMenu("Test/Lake Hotfix...")]
        static void TestLakeHotfixWithParameters(int patchedCalls = 1, string expectedSha256 = "")
        {
            if (patchedCalls < 1 || patchedCalls > 100)
                throw new ArgumentOutOfRangeException(nameof(patchedCalls), "Expected 1 to 100 calls.");
            RunLakeHotfix(string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim(), patchedCalls);
        }

        static void RunLakeHotfix(string buildHash = null, int patchedCalls = 1)
        {
            static void Log(string text) => EngineNS.Profiler.Log.WriteLine<EngineNS.Profiler.TtCoreGategory>(
                EngineNS.Profiler.ELogTag.Info, $"[LakeFix] {text}");

            try
            {
                var engine = TtEngine.Instance;
                var manager = engine.HotfixManager;
                // Macross 按需加载，重编译后必须重新取得当前程序集和类型。
                _ = engine.MacrossModule.AssemblyDesc;
                var host = engine.MacrossModule.TryGetAssembly()
                    ?? throw new InvalidOperationException("GameProject is not loaded. Run Tools > CompileMacross first.");
                if (manager.HasPackage(host))
                    throw new InvalidOperationException("GameProject already has a patch. Test skipped to keep it installed.");

                var engineRoot = engine.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource);
                var patch = System.IO.Path.Combine(engineRoot, "intermediate", "csharp", "App",
                    "GameProject.Patch", "bin", "Debug", TtEngine.DotNetVersion, "GameProject.Patch.dll");
                if (!System.IO.File.Exists(patch))
                    throw new System.IO.FileNotFoundException($"Build GameProject.Patch in Debug first: {patch}");
                // 仅手动菜单信任本地 Debug 构建产物。启动参数触发时必须使用传入的摘要。
                var hash = buildHash ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(patch)));
                var type = host.GetType("NS_tutorials.water.lake", throwOnError: true);
                const string method = nameof(EngineNS.GamePlay.Scene.TtSceneMacrossBase.InitializeMacrossNodePropertyValues);
                using var lake = (EngineNS.GamePlay.Scene.TtSceneMacrossBase)Activator.CreateInstance(type);

                Log($"Installing {patch} into GameProject {host.ManifestModule.ModuleVersionId}");
                manager.Install(host, patch, hash);
                try
                {
                    if (manager.IsInstalled(type, method))
                        throw new InvalidOperationException("LakeFix must have AutoInstall = false.");
                    Log("1. Original");
                    lake.InitializeMacrossNodePropertyValues();

                    if (!manager.Install(type, method))
                        throw new InvalidOperationException("LakeFix was not found in the patch.");
                    Log("2. Patched");
                    for (int i = 0; i < patchedCalls; ++i)
                        lake.InitializeMacrossNodePropertyValues();

                    if (!manager.Uninstall(type, method) || manager.IsInstalled(type, method))
                        throw new InvalidOperationException("Failed to disable LakeFix.");
                    Log("3. Original after rollback");
                    lake.InitializeMacrossNodePropertyValues();
                }
                finally
                {
                    manager.Uninstall(host);
                }
                Log("Test complete. Patch unloaded.");
            }
            catch (Exception ex)
            {
                EngineNS.Profiler.Log.WriteLine<EngineNS.Profiler.TtCoreGategory>(EngineNS.Profiler.ELogTag.Error,
                    $"[LakeFix] {ex}");
            }
        }
#endif

        public TtPluginMenuManager PluginMenuManager { get; } = new TtPluginMenuManager();

        private Thread.Async.TtTask<bool> InitializeEditorMenus()
        {
            InitMainMenu();
            return mCommandGrid.Initialize();
        }

        private void CleanupEditorMenus()
        {
            mEditorCommands?.Cancel();
            mCommandGrid.Target = null;
            mCommandGrid.Dispose();
        }

        List<EGui.UIProxy.MenuItemProxy> mMenuItems = new List<EGui.UIProxy.MenuItemProxy>();
        List<EGui.UIProxy.MenuItemProxy> mMenusToRemove = new List<EGui.UIProxy.MenuItemProxy>();
        List<EGui.UIProxy.MenuItemProxy> mMenusToAdd = new List<EGui.UIProxy.MenuItemProxy>();
        byte mDelayFrame = 0;
        public void AppendToMainMenu(params EGui.UIProxy.MenuItemProxy[] menus)
        {
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                mMenusToAdd.AddRange(menus);
                mDelayFrame = 2;
                return true;
            }, Thread.Async.EAsyncTarget.Main);
        }
        public void AppendToMainMenu(List<EGui.UIProxy.MenuItemProxy> menus)
        {
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                mMenusToAdd.AddRange(menus);
                mDelayFrame = 2;
                return true;
            }, Thread.Async.EAsyncTarget.Main);
        }
        public void RemoveFromMainMenu(params EGui.UIProxy.MenuItemProxy[] menus)
        {
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                mMenusToRemove.AddRange(menus);
                mDelayFrame = 2;
                return true;
            }, Thread.Async.EAsyncTarget.Main);
        }
        public void RemoveFromMainMenu(List<EGui.UIProxy.MenuItemProxy> menus)
        {
            TtEngine.Instance.EventPoster.RunOn((state) =>
            {
                mMenusToRemove.AddRange(menus);
                mDelayFrame = 2;
                return true;
            }, Thread.Async.EAsyncTarget.Main);
        }

        void TickToOperationMenus()
        {
            if (mDelayFrame > 0)
            {
                mDelayFrame--;
                return;
            }
            for (int i=0; i< mMenusToRemove.Count; i++)
            {
                if (mMenuItems.Contains(mMenusToRemove[i]))
                    mMenuItems.Remove(mMenusToRemove[i]);
                else
                {
                    for(int j=0; j<mMenuItems.Count; j++)
                    {
                        if (mMenuItems[j].MenuName == mMenusToRemove[i].MenuName)
                        {
                            mMenuItems[j].Eliminate(mMenusToRemove[i]);
                            break;
                        }
                    }
                }
            }
            mMenusToRemove.Clear();

            for (int i = 0; i < mMenusToAdd.Count; i++)
            {
                if (mMenuItems.Contains(mMenusToAdd[i]))
                    continue;

                bool hasSameName = false;
                for (int j = 0; j < mMenuItems.Count; j++)
                {
                    if (mMenuItems[j].MenuName == mMenusToAdd[i].MenuName)
                    {
                        hasSameName = true;
                        mMenuItems[j].Merge(mMenusToAdd[i]);
                        break;
                    }
                }
                if (!hasSameName)
                    mMenuItems.Add(mMenusToAdd[i]);
            }
            mMenusToAdd.Clear();
        }
        private TtEditorMenuRegistry mEditorCommands;
        private readonly List<System.Reflection.Assembly> mMenuAssemblies = new();
        private readonly EGui.Controls.PropertyGrid.TtPropertyGrid mCommandGrid = new() { PGName = "##EditorMenuParameters" };
        private bool mCommandDialogOpen;

        private void SyncEditorCommands()
        {
            var engine = TtEngine.Instance;
            var entry = System.Reflection.Assembly.GetEntryAssembly();
            if (entry != null && entry != typeof(TtMainEditorApplication).Assembly)
                mMenuAssemblies.Add(entry);
            mMenuAssemblies.Add(typeof(TtMainEditorApplication).Assembly);
            if (engine.MacrossModule.TryGetAssembly() is { } game)
                mMenuAssemblies.Add(game);
            foreach (var plugin in engine.PluginModuleManager.PluginModules.Values)
            {
                if (plugin.ModuleSate == Bricks.AssemblyLoader.EPluginModuleState.Loaded && plugin.UnsafeGetAssembly() is { } assembly)
                    mMenuAssemblies.Add(assembly);
            }
            try { mEditorCommands.Sync(mMenuAssemblies); }
            finally { mMenuAssemblies.Clear(); }
        }

        // 菜单 popup 结束后再打开模态窗口，避免点击穿透。退出时释放参数及其类型引用。
        private unsafe void DrawCommandDialog()
        {
            var pending = mEditorCommands?.Pending;
            if (pending == null && mCommandGrid.Target == null)
                return;
            string id = TtLocalization.Label("Command Parameters", "###EditorMenuParameters");
            if (pending != null && mCommandGrid.Target == null)
            {
                mCommandGrid.Target = pending;
                mCommandDialogOpen = true;
                ImGuiAPI.OpenPopup(id, ImGuiPopupFlags_.ImGuiPopupFlags_None);
            }
            var size = new Vector2(520, 300);
            ImGuiAPI.SetNextWindowSize(in size, ImGuiCond_.ImGuiCond_Appearing);
            bool confirm = false;
            if (ImGuiAPI.BeginPopupModal(id, ref mCommandDialogOpen, ImGuiWindowFlags_.ImGuiWindowFlags_None))
            {
                if (pending != null)
                {
                    ImGuiAPI.TextUnformatted(pending.Path);
                    ImGuiAPI.Separator();
                    var gridSize = new Vector2(0, -ImGuiAPI.GetFrameHeightWithSpacing() - 4);
                    if (ImGuiAPI.BeginChild("##Parameters", in gridSize, ImGuiChildFlags_.ImGuiChildFlags_None, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                        mCommandGrid.OnDraw(false, false, true);
                    ImGuiAPI.EndChild();
                    var buttonSize = new Vector2(100, 0);
                    confirm = ImGuiAPI.Button(TtLocalization.Tr("Execute"), in buttonSize);
                    ImGuiAPI.SameLine(0, -1);
                    if (ImGuiAPI.Button(TtLocalization.Tr("Cancel"), in buttonSize) ||
                        ImGuiAPI.IsKeyPressed(ImGuiKey.ImGuiKey_Escape, false))
                        mCommandDialogOpen = false;
                }
                if (confirm || !mCommandDialogOpen || pending == null)
                {
                    ImGuiAPI.CloseCurrentPopup();
                    mCommandDialogOpen = false;
                }
                ImGuiAPI.EndPopup();
            }
            if (!mCommandDialogOpen || !ImGuiAPI.IsPopupOpen(id, ImGuiPopupFlags_.ImGuiPopupFlags_None))
            {
                mCommandGrid.Target = null;
                mCommandGrid.ClearTargetCache();
                if (confirm)
                    mEditorCommands.Confirm();
                else
                    mEditorCommands.Cancel();
            }
        }

        private void DrawMainMenu()
        {
            if (mEditorCommands != null)
                SyncEditorCommands();
            if (ImGuiAPI.BeginMenuBar())
            {
                var drawList = ImGuiAPI.GetWindowDrawList();
                for (int i = 0; i < mMenuItems.Count; i++)
                {
                    mMenuItems[i].OnDraw(in drawList, in Support.TtAnyPointer.Default);
                }

                PluginMenuManager.DrawPluginsMenu();

                DrawMainMenuRightBadges(in drawList);

                ImGuiAPI.EndMenuBar();
            }
            DrawCommandDialog();
#if DEBUG && PWindow
            if (!string.IsNullOrEmpty(mLakeTestHash))
            {
                var hash = mLakeTestHash;
                mLakeTestHash = null;
                RunLakeHotfix(hash);
            }
#endif
        }
        private unsafe void DrawMainMenuRightBadges(in ImDrawList drawList)
        {
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            var themeLabel = EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Palette, cfg.ThemePreset.ToString());
            var projectLabel = $"{TtEngine.Instance.Config.ConfigName}  /  Titan";

            var themeSize = ImGuiAPI.CalcTextSize(themeLabel, false, -1);
            var projectSize = ImGuiAPI.CalcTextSize(projectLabel, false, -1);
            var pillW = themeSize.X + 16.0f;
            var totalRightW = projectSize.X + 14.0f + pillW + 8.0f;
            var avail = ImGuiAPI.GetContentRegionAvail().X;
            if (avail <= totalRightW + 12.0f)
                return;

            var cur = ImGuiAPI.GetCursorScreenPos();
            var barHeight = ImGuiAPI.GetFrameHeight();
            var rightStart = cur.X + avail - totalRightW;

            var projPos = new Vector2(rightStart, cur.Y + (barHeight - projectSize.Y) * 0.5f);
            drawList.AddText(in projPos, cfg.TextSecondaryColor, projectLabel, null);

            var pillMin = new Vector2(rightStart + projectSize.X + 12.0f, cur.Y + 2.0f);
            var pillH = Math.Max(16.0f, barHeight - 4.0f);
            var pillMax = new Vector2(pillMin.X + pillW, pillMin.Y + pillH);
            var pillSize = new Vector2(pillW, pillH);

            ImGuiAPI.SetCursorScreenPos(in pillMin);
            if (ImGuiAPI.InvisibleButton("##MainMenuThemeSwitch", in pillSize, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft))
            {
                cfg.CycleThemePreset();
            }
            bool hovered = ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None);
            var bg = hovered ? cfg.ToolbarButtonHoveredBg : cfg.ToolbarButtonBg;
            var border = hovered ? cfg.BorderActiveColor : cfg.BorderColor;
            drawList.AddRectFilled(in pillMin, in pillMax, bg, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in pillMin, in pillMax, border, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var themePos = new Vector2(pillMin.X + 8.0f, pillMin.Y + (pillH - themeSize.Y) * 0.5f);
            drawList.AddText(in themePos, hovered ? cfg.TextHoveredColor : cfg.TextColor, themeLabel, null);
            if (hovered)
                ImGuiAPI.SetTooltip(TtLocalization.Tr("Click to switch editor theme preset (StudioDark / GraphiteDark / TitanSlateDark)"));
        }

#if PWindow
        [DllImport("kernel32.dll")]
        static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
#endif
        public void InitMainMenu()
        {
            mMenuItems = new List<EGui.UIProxy.MenuItemProxy>()
            {
                new EGui.UIProxy.MenuItemProxy()
                {
                    MenuName = TtLocalization.Tr("File"),
                    IsTopMenuItem = true,
                    SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                    {
                        new EGui.UIProxy.NamedMenuSeparator()
                        {
                            Name = "OPEN",
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Load..."),
                            Shortcut = "Ctrl+L",
                            Icon = new EGui.UIProxy.ImageProxy()
                            {
                                ImageFile = RName.GetRName("icons/icons.srv", RName.ERNameType.Engine),
                                ImageSize = new Vector2(16, 16),
                                UVMin = new Vector2(140.0f/1024, 265.0f/1024),
                                UVMax = new Vector2(156.0f/1024, 281.0f/1024),
                            },
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                // Do sth
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Save..."),
                            Shortcut = "Ctrl+S",
                            Icon = new EGui.UIProxy.ImageProxy()
                            {
                                ImageFile = RName.GetRName("icons/icons.srv", RName.ERNameType.Engine),
                                ImageSize = new Vector2(16, 16),
                                UVMin = new Vector2(124.0f/1024, 305.0f/1024),
                                UVMax = new Vector2(140.0f/1024, 321.0f/1024),
                            },
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                // Do sth
                            },
                        },
                    },
                },
                new EGui.UIProxy.MenuItemProxy()
                {
                    MenuName = TtLocalization.Tr("Tools"),
                    IsTopMenuItem = true,
                    SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                    {
                        // 手动 cook: 引擎会在加载时按需同步/异步 cook, 这里只是编辑期主动烧缓存的入口
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Cook Textures"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                SubmitCookAssets("SrView");
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Cook Scenes"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                SubmitCookAssets("Scene");
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Cook All"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                SubmitCookAssets(null);
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Cook Manager"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mCookPanel.Visible = !mCookPanel.Visible;
                                item.Selected = mCookPanel.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Cook Progress"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mCookProgress.Visible = !mCookProgress.Visible;
                                item.Selected = mCookProgress.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("CompileMacross"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                var csFilesPath = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.Game);
                                var projectFile = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + TtEngine.Instance.EditorInstance.Config.GameProject;
                                var assemblyFile = TtEngine.Instance.FileManager.GetRoot(IO.TtFileManager.ERootDir.EngineSource) + TtEngine.Instance.EditorInstance.Config.GameAssembly;

                                if (TtMacrossModule.CompileGameProject(csFilesPath, projectFile, assemblyFile, TtEngine.Instance.CurrentPlatform))
                                {
                                    TtEngine.Instance.MacrossModule.ReloadAssembly(assemblyFile);
                                }
                                //var gameAssembly = TtEngine.Instance.FileManager.GetRoot(IO.FileManager.ERootDir.Root) + TtEngine.Instance.EditorInstance.Config.GameAssembly;

                                //TtEngine.Instance.MacrossModule.ReloadAssembly(gameAssembly);
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("PrintAttachmentPool"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                TtEngine.Instance.GfxDevice.AttachBufferManager.PrintCachedBuffer = true;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Cap"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                unsafe
                                {
#if PWindow
                                    var targetWindow = GetRenderDocTargetWindow();
                                    if (targetWindow == null)
                                    {
                                        Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Error,
                                            "RenderDoc 抓帧失败：找不到可呈现的焦点视口。");
                                        return;
                                    }
                                    IRenderDocTool.GetInstance().SetGpuDevice(TtEngine.Instance.GfxDevice.RenderContext.mCoreObject);
                                    IRenderDocTool.GetInstance().SetActiveWindow(targetWindow.HWindow.ToPointer());
#endif
                                    var frameCount = Math.Max(1, TtEngine.Instance.EditorInstance.RenderDocCaptureFrameCount);
                                    TtEngine.Instance.GfxDevice.RenderQueue.RemainingCaptureFrames = frameCount - 1;
                                    TtEngine.Instance.GfxDevice.RenderQueue.CaptureRenderDocFrame = true;
                                }
                            },
                        },
                        new TtRenderDocFrameCountMenuItem(),
                        new TtRenderDocOpenAfterCaptureMenuItem(),
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("CapMem"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                var save = PrevMemCapture;
                                PrevMemCapture = new EngineNS.Profiler.TtNativeMemCapture();
                                PrevMemCapture.CaptureNativeMemoryState();
                                if (save != null)
                                    PrevMemCapture.GetIncreaseTypes(save);

                                //TtEngine.Instance.EventPoster.RunOn((state)=>
                                //{
                                    //return true;
                                //}, Thread.Async.EAsyncTarget.Main);
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("ShowConsole"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                item.Selected = !item.Selected;
#if PWindow
                                var handle = GetConsoleWindow();
                                ShowWindow(handle, item.Selected ? 1 : 0);
#endif
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("OpenTracer"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                // 注意: 这条路径上的代码必须一直留在引擎线程上。
                                // 引擎的 async 续体只有在 TtContextThread.CurrentContext 非空时才会被排队
                                // (ContextThread.cs: if(e.ContinueThread != null) 否则静默丢弃)。一旦用 await Task.Delay
                                // 把控制权交给线程池, 后续 OpenTrace 的 await 就再也不会回来——现象是原生 log 已经
                                // connect success, 但 Enabled 永远 false, 一帧都发不出去。所以等待子进程启动交给 TickTracerLaunch 轮询。
                                Action action = async ()=>
                                {
                                    if (msTracerLaunching)
                                        return;     // 上一次启动还在等, 不要叠着再起一个
                                    if (await TtEngine.Instance.Tracer.OpenTrace())
                                        return;
                                    var apps = Process.GetProcessesByName("Tracer");
                                    if (apps.Length != 0)
                                    {
                                        Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Warning, $"Tracer server down!");
                                        return;
                                    }
                                    StartTracerProcess();
                                };
                                action();
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("CaptureTraceEvents"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                // 事件流量是快照通道的几十倍, 只能显式抓 N 帧, 抓满自停
                                TtEngine.Instance.Tracer.StartCapture();
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("StopCaptureTraceEvents"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                TtEngine.Instance.Tracer.StopCapture();
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("StartTraceRecord"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                // 对齐 UE 的 Trace.Start: 引擎进程自己开 trace writer 边跑边写,
                                // 不依赖 Tracer 是否连着
                                var tracer = TtEngine.Instance.Tracer;
                                if (tracer.StartRecord(null, out var err) == false)
                                {
                                    Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Warning, $"Trace record start failed: {err}");
                                    return;
                                }
                                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Trace recording -> {tracer.RecordFile}");
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("StopTraceRecord"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                var tracer = TtEngine.Instance.Tracer;
                                int frames = tracer.RecordedFrames;
                                var path = tracer.StopRecord();
                                if (string.IsNullOrEmpty(path))
                                {
                                    Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Warning, "Trace record is not running");
                                    return;
                                }
                                Profiler.Log.WriteLine<Profiler.TtCoreGategory>(Profiler.ELogTag.Info, $"Trace recorded {frames} frames -> {path}");
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("CloseTracer"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                TtEngine.Instance.Tracer.CloseTrace();
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("AI Sound Effects (ElevenLabs)"),
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                // 文本提示生成音效的在线入口; 生成后下载到 content/tutorials/audio/source,
                                // 再用 TitanCMD ExeCmd=AudioAssets 导入成 wave/cue/attenuation 资产
                                const string url = "https://elevenlabs.io/sound-effects";
                                if (!OpenExternalUrl(url))
                                {
                                    ImGuiAPI.SetClipboardText(url);
                                    Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Warning, "AI Sound Effects",
                                        $"Could not launch browser; copied {url} to clipboard");
                                }
                            },
                        },
                    },
                },
                new EGui.UIProxy.MenuItemProxy()
                {
                    MenuName = TtLocalization.Tr("Windows"),
                    IsTopMenuItem = true,
                    SubMenus = new List<EGui.UIProxy.IUIProxyBase>()
                    {
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("GC"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                System.GC.Collect();
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("ContentBrowser"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                ContentBrowser.Visible = !ContentBrowser.Visible;
                                var application = TtEngine.Instance.GfxDevice.SlateApplication as EngineNS.Editor.TtMainEditorApplication;
                                item.Selected = ContentBrowser.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("LogWatcher"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mLogWatcher.Visible = !mLogWatcher.Visible;
                                var application = TtEngine.Instance.GfxDevice.SlateApplication as EngineNS.Editor.TtMainEditorApplication;
                                item.Selected = mLogWatcher.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("CpuProfiler"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mCpuProfiler.Visible = !mCpuProfiler.Visible;
                                var application = TtEngine.Instance.GfxDevice.SlateApplication as EngineNS.Editor.TtMainEditorApplication;
                                //mCpuProfiler.DockId = application.CenterDockId;
                                item.Selected = mCpuProfiler.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("GpuProfiler"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mGpuProfiler.Visible = !mGpuProfiler.Visible;
                                var application = TtEngine.Instance.GfxDevice.SlateApplication as EngineNS.Editor.TtMainEditorApplication;
                                //mCpuProfiler.DockId = application.CenterDockId;
                                item.Selected = mGpuProfiler.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("AudioMixer"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mAudioMixerWindow.Visible = !mAudioMixerWindow.Visible;
                                item.Selected = mAudioMixerWindow.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("MemProfiler"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mMemProfiler.Visible = !mMemProfiler.Visible;
                                var application = TtEngine.Instance.GfxDevice.SlateApplication as EngineNS.Editor.TtMainEditorApplication;
                                item.Selected = mMemProfiler.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("MainInspector"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mMainInspector.Visible = !mMainInspector.Visible;
                                item.Selected = mMainInspector.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("MetaViewer"),
                            Selected = true,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mMetaViewer.Visible = !mMetaViewer.Visible;
                                item.Selected = mMetaViewer.Visible;
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("BrickManager"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mBrickManager.Visible = !mBrickManager.Visible;
                                item.Selected = mBrickManager.Visible;
                                if(mBrickManager.Visible)
                                {
                                    var task = mBrickManager.Initialize();
                                }
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("PIE Controller"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mPIEController.Visible = !mPIEController.Visible;
                                item.Selected = mPIEController.Visible;
                                if(mPIEController.Visible)
                                    TtEngine.Instance.TaskCollector.AddWaitTask(mPIEController.Initialize());
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Settings"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mEditorSettings.Visible = !mEditorSettings.Visible;
                                item.Selected = mEditorSettings.Visible;
                                if(mEditorSettings.Visible)
                                    TtEngine.Instance.TaskCollector.AddWaitTask(mEditorSettings.Initialize());
                            },
                        },
                        new EGui.UIProxy.MenuItemProxy()
                        {
                            MenuName = TtLocalization.Tr("Android Build"),
                            Selected = false,
                            Action = (EGui.UIProxy.MenuItemProxy item, Support.TtAnyPointer data)=>
                            {
                                mAndroidBuildPanel.Visible = !mAndroidBuildPanel.Visible;
                                item.Selected = mAndroidBuildPanel.Visible;
                                if(mAndroidBuildPanel.Visible)
                                    TtEngine.Instance.TaskCollector.AddWaitTask(mAndroidBuildPanel.Initialize());
                            },
                        },
                    },
                },
            };
            mEditorCommands = new TtEditorMenuRegistry(mMenuItems);
        }
    }
}
