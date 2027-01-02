using EngineNS;
using EngineNS.EGui.UIProxy;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ProjectCooker
{
    class Program
    {
#if PWindow
        [DllImport("kernel32.dll")]
        static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
#endif

        static bool IsRun = true;

        #region 运行诊断 (给"被别的进程 spawn 起来然后失败"的场景留证据)
        // 编辑器 spawn 的 CookServer 不在终端里, stderr 只能从面板的日志区看;
        // 而 DllNotFound 这类启动期失败往往连协议行都来不及发。所以把关键节点追写到
        // cache/cookworker.log, 事后能直接看到 cwd/参数/native 目录/完整异常。
        static System.IO.StreamWriter mDiag;
        static readonly object mDiagLock = new object();

        public static void Diag(string text)
        {
            var w = mDiag;
            if (w == null)
                return;
            lock (mDiagLock)
            {
                try { w.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {text}"); }
                catch { }
            }
        }

        static void SetupDiag(string engineRoot, string[] args)
        {
            try
            {
                var path = System.IO.Path.Combine(engineRoot, "cache", "cookworker.log");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                // 超过 4MB 就从空开始, 免得常驻流程把它写成巨型文件
                var append = System.IO.File.Exists(path) == false || new System.IO.FileInfo(path).Length < 4 * 1024 * 1024;
                mDiag = new System.IO.StreamWriter(path, append, System.Text.Encoding.UTF8) { AutoFlush = true };
            }
            catch { mDiag = null; return; }
            Diag($"=== pid={Environment.ProcessId} cwd={System.IO.Directory.GetCurrentDirectory()}");
            Diag($"engineRoot={engineRoot}");
            Diag($"args: {string.Join(" | ", args)}");
        }
        #endregion

        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Diag($"UNHANDLED {e.ExceptionObject}");
            };

            try
            {
                // eval 是纯构建期命令（求值 vcxproj/vcxitems，不开引擎、不读 engine.jscfg），
                // 在引擎启动前直接派发：不需要工作目录=binaries，也不需要 NativeDLL。
                if (Command.TtProjectEval.IsRequested(args))
                    return Command.TtProjectEval.Run(args);

                return Run(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Diag($"FATAL {ex}");
                return 1;
            }
            finally
            {
                if (TtEngine.Instance != null)
                {
                    // 启动失败/提前返回时 FinalCleanup 会撞上半初始化的 RHI (TtRCmdQueue.FlushExecute 空引用),
                    // 把原本的 exit 1 变成 0xC0000005, 进程退出时就看不到真正的错误码了。
                    try { TtEngine.Instance.FinalCleanup(); }
                    catch (Exception ex) { Diag($"FinalCleanup failed: {ex.Message}"); }
                }
                mDiag?.Dispose();
                mDiag = null;
            }
        }

        static async System.Threading.Tasks.Task<int> ExecuteCommandAsync(string cmd, string[] args)
        {
            switch (cmd)
            {
                case "SaveAsLastest":
                    return await new Command.TtSaveAsLastest().ExecuteCommand(args);
                case "Cook":
                    return await new Command.TtCookAsset().ExecuteCommand(args);
                case "TextureToRawSource":
                    // legacy .srv(PngMips/DxtMips/HdrMips) → 新格式(RawSource) 批量迁移, 并立即 cook
                    return await new Command.TtTextureToRawSource().ExecuteCommand(args);
                case "svtile":
                    // cooked .dxt 按 (tileSize,border) 切进 cache/cookedassets/svtile/*.svtile, 只转录不重压
                    return await new Command.TtSvtile().ExecuteCommand(args);
                case "LakeWaterMat":
                    // fork swewater.material 生成 lake 专用水面材质 (DynamicSrvName + water_shine 参数覆盖)
                    return await new Command.TtLakeWaterMaterial().ExecuteCommand(args);
                case "SvtMaterial":
                    // 程序化生成一张使用 SVT 的验证材质 (tutorials/material/svt_sample.material),
                    // 用来确认 SvtSampleNode.PoolFamily 的编译期选池入口全链路生效
                    return await new Command.TtSvtMaterial().ExecuteCommand(args);
                case "ExtraByMat":
                    // 验证"材质稳定索引 -> 材质扩展数据 -> SVT texId"闭环:
                    // 建图 + HLSL 断言 + 真编译 PS (不需要 RHI)
                    return await new Command.TtMaterialExtraByMat().ExecuteCommand(args);
                case "CookServer":
                    // 常驻 cook worker, 供编辑器侧 CookManager 派活, 行为见 Command.TtCookServer
                    return await new Command.TtCookServer().ExecuteCommand(args);
                case "CookAudit":
                    // 只体检不干活: 类型表 + 每个类型在 Game/Engine 下扫到的资产数 (与 Cook/菜单同一枚举逻辑)
                    return await new Command.TCookAudit().ExecuteCommand(args);
                case "RunTests":
                    return await new Command.TtRunTests().ExecuteCommand(args);
                case "AudioAssets":
                    // 导入 tutorials 音频源 -> .soundwave/.soundcue/.soundattenuation (+.ameta)
                    return await new Command.TtAudioAssets().ExecuteCommand(args);
                case "ImportMesh":
                    // headless 导入外部模型源 (glb/gltf/fbx) -> .vms/.ums/.uminst/.srv (+.ameta)
                    return await new Command.TtImportMesh().ExecuteCommand(args);
                case "Bake":
                    // TitanBaker 端到端：落盘 scene/request -> 拉起独立 worker -> 读回校验 result
                    return await new Command.TtBaker().ExecuteCommand(args);
                case "BakeSceneGen":
                    // TitanBaker 教程场景程序化生成：floor.vms + lightbacker.scene
                    return await new Command.TtBakeSceneGen().ExecuteCommand(args);
                case "ShowcaseSceneGen":
                    // 教程展示场景程序化生成：tutorials/tidemark 与 tutorials/signal
                    return await new Command.TtShowcaseSceneGen().ExecuteCommand(args);
                case "MakeSln":
                    return 0;
                case "StartDS":
#if PWindow
                    return await new Command.TtStartDS().ExecuteCommand(args);
#else
                    Console.WriteLine("StartDS is not supported on this platform (TcpServer/HPSocket closure missing).");
                    return -1;
#endif
                case "LoadPlugin":
                    TtEngine.Instance.PluginModuleManager.GetPluginModule("SourceGit")?.SureLoad();
                    return 0;
                case "StartRobot":
                    TtEngine.Instance.PluginModuleManager.GetPluginModule("ClientRobot")?.SureLoad();
                    return 0;
                case "StartRootServer":
                    TtEngine.Instance.PluginModuleManager.GetPluginModule("RootServer")?.SureLoad();
                    return 0;
                case "StartLoginServer":
                    TtEngine.Instance.PluginModuleManager.GetPluginModule("LoginServer")?.SureLoad();
                    return 0;
                case "StartLevelServer":
                    TtEngine.Instance.PluginModuleManager.GetPluginModule("LevelServer")?.SureLoad();
                    return 0;
                case "StartGateServer":
                    TtEngine.Instance.PluginModuleManager.GetPluginModule("GateServer")?.SureLoad();
                    return 0;
                // eval 不走这里：它是引擎无关命令，在 Main 里于引擎启动前派发（见 Command/TtProjectEval.cs）。
                default:
                    Console.Error.WriteLine($"Unknown ExeCmd: {cmd ?? "<null>"}");
                    return 2;
            }
        }

        /// <summary>
        /// 从当前工作目录往上找仓库根（含 cache/config/engine.jscfg 或 content/config），
        /// 兼容 cwd=binaries 与 cwd=binaries\net10.0 两种启动方式。
        /// </summary>
        static string ResolveEngineRoot(string binDir)
        {
            var dir = new System.IO.DirectoryInfo(System.IO.Path.GetFullPath(binDir));
            for (int i = 0; i < 3 && dir != null; i++, dir = dir.Parent)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "cache/config/engine.jscfg")) ||
                    System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "content/config")))
                {
                    return dir.FullName;
                }
            }
            return System.IO.Path.GetFullPath(binDir + "/..");
        }

        /// <summary>
        /// worker 的工作目录必须是 binaries：引擎把 `cache/...`、`..\content\...` 这类相对路径
        /// 都以 binaries 为基准（MainEditor 本身就是以它启动的）。编辑器 spawn 时传的是它自己的 cwd，
        /// 一旦不是 binaries，engine.jscfg / dynconfig 就会算到别处：轻则
        /// “Engine configuration does not exist”，重则按默认值重写配置时撞 Json 序列化循环 → exit 1。
        /// </summary>
        static void NormalizeWorkingDir()
        {
            try
            {
                // TitanCMD 在 binaries/<tfm>/ 下，上一层就是 binaries
                var binRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, ".."));
                if (System.IO.Directory.Exists(System.IO.Path.Combine(binRoot, "debug")) == false &&
                    System.IO.Directory.Exists(System.IO.Path.Combine(binRoot, "release")) == false)
                    return; // 别的部署布局，不干预

                var cwd = System.IO.Directory.GetCurrentDirectory();
                if (string.Equals(cwd.TrimEnd('\\'), binRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return;

                System.IO.Directory.SetCurrentDirectory(binRoot);
                Console.WriteLine($"WorkingDirectory: {cwd} -> {binRoot}");
                Diag($"cwd normalized: {cwd} -> {binRoot}");
            }
            catch (Exception ex)
            {
                Diag($"cwd normalize failed: {ex.Message}");
            }
        }

        /// <summary>
        /// CookCfg 在编辑器侧是相对路径（默认 `..\content\config\engineconfig_windows_cook.jscfg`，
        /// 意思是“相对 binaries”）。worker 继承的是编辑器自己的 cwd，不一定等于 binaries，
        /// 于是裸拼就解到 binaries\content\config 这种不存在的地方，然后走到
        /// “Engine configuration does not exist” → exit 1（面板只能看到 worker 秒退）。
        /// 所以：原始路径存在就用；否则按“仓库根/content/config/文件名”再试几个基准。
        /// </summary>
        static string ResolveCfgPath(string cfg, string engineRoot)
        {
            if (string.IsNullOrEmpty(cfg))
                return cfg;

            var candidates = new List<string>();
            void addCandidate(string p)
            {
                if (string.IsNullOrEmpty(p))
                    return;
                try { p = System.IO.Path.GetFullPath(p); } catch { return; }
                if (candidates.Exists(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)) == false)
                    candidates.Add(p);
            }

            addCandidate(cfg);
            if (System.IO.Path.IsPathRooted(cfg) == false)
            {
                addCandidate(System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), cfg));

                // 规范化到 <repo>/content/config/<文件名>：引擎根的上一级才是仓库根
                // （ResolveEngineRoot 在 cwd=binaries 时会返回 binaries 自己）。
                var fileName = System.IO.Path.GetFileName(cfg);
                foreach (var baseDir in new[] { engineRoot, System.IO.Path.GetFullPath(System.IO.Path.Combine(engineRoot, "..")) })
                {
                    addCandidate(System.IO.Path.Combine(baseDir, "content", "config", fileName));
                    addCandidate(System.IO.Path.Combine(baseDir, "..", "content", "config", fileName));
                }
            }

            foreach (var i in candidates)
            {
                if (System.IO.File.Exists(i))
                    return i;
            }
            return cfg;
        }

        // 引擎按裸名加载的原生模块里，只有 Core.Window.dll 是“deps.json 管不了”的：
        // 它是 codegen 的 [DllImport] 裸名，文件只存在于 binaries/<nativeConfig>，不是 NuGet 资产。
        // SDL3 则是标准的 package 原生资产（<appbase>/runtimes/win-<arch>/native），应当走 deps.json；
        // 只有 deps 退化（VS 隐式还原只写 ProjectReference、丢掉 runtimeTargets）时才需要兜底，
        // 见 EnsureDepsNative()。
        const string CoreModuleName = "Core.Window";
        static string[] mNativeProbeDirs = Array.Empty<string>();
        // 解析器每次 P/Invoke 都会进来，日志只留第一次，否则一次 cook 能刷出上千行
        static int mResolveLogged = 0;
        static int mResolveFailedLogged = 0;

        // 裸名统一成不带扩展名做大小写无关比较：
        // codegen 在不同平台下发出来的名字不完全一致（"Core.Window.dll" / "Core.Window"）
        static bool IsCoreModule(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            var bare = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
            return string.Equals(bare, CoreModuleName, StringComparison.OrdinalIgnoreCase);
        }

        static string RuntimesRid()
        {
            switch (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture)
            {
                case System.Runtime.InteropServices.Architecture.X64: return "win-x64";
                case System.Runtime.InteropServices.Architecture.X86: return "win-x86";
                case System.Runtime.InteropServices.Architecture.Arm64: return "win-arm64";
            }
            return null;
        }

        static string RuntimesNativeDir()
        {
            var rid = RuntimesRid();
            if (rid == null)
                return null;
            return System.IO.Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native");
        }

        static string DepsFilePath()
        {
            // 宿主实际消费的是启动 exe 的 deps（apphost 与 dotnet xxx.dll 两种入口同名）
            var name = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
            if (string.IsNullOrEmpty(name))
                return null;
            return System.IO.Path.Combine(AppContext.BaseDirectory, name + ".deps.json");
        }

        /// <summary>
        /// 确认 deps.json 里真的登记了某个原生资产的 runtimes/&lt;rid&gt;/native 条目。
        /// 退化形态（VS 隐式还原）的 deps 只剩 ProjectReference，运行时必找不到 SDL3。
        /// </summary>
        static bool DepsRegistersNative(string fileName, out string depsPath)
        {
            depsPath = DepsFilePath();
            if (string.IsNullOrEmpty(depsPath) || System.IO.File.Exists(depsPath) == false)
                return false;
            var rid = RuntimesRid();
            if (rid == null)
                return false;
            try
            {
                var text = System.IO.File.ReadAllText(depsPath);
                return text.IndexOf("runtimes/" + rid + "/native/" + fileName, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// SDL3 正常就该由 deps.json 驱动加载（引擎 Tick 里 TtInputSystem.PullEvent 用）。
        /// 但 exe 工程的 deps 会被 VS 隐式还原写成“只有 ProjectReference、没有 runtimeTargets”的退化形态，
        /// 那时运行时找不到 SDL3，长跑 worker 直接死在 Tick 里（DllNotFound → 0xC0000005 → 面板“不动了”）。
        /// 这里只做“体检 + 兜底”：
        ///   - deps 登记了 → 什么都不做，SDK 解析器照常走 deps 目录；
        ///   - deps 没登记 → 大声记一笔日志，再按绝对路径从 runtimes/&lt;rid&gt;/native 先拉进进程，
        ///     让 Cook 不至于因为一个构建期退化而彻底跑不了。
        /// </summary>
        static void EnsureDepsNative()
        {
            const string module = "SDL3.dll";
            if (DepsRegistersNative(module, out var depsPath))
            {
                Diag($"deps: {module} registered in {System.IO.Path.GetFileName(depsPath)}");
                return;
            }

            var rid = RuntimesRid();
            var hit = rid == null ? null : System.IO.Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", module);
            if (hit == null || System.IO.File.Exists(hit) == false)
            {
                Diag($"deps: {module} NOT registered in {depsPath} and no fallback copy under runtimes/; DllImport('SDL3') will fail");
                return;
            }

            Diag($"deps: {module} NOT registered in {depsPath} —— deps 退化了（VS 隐式还原？），兜底按绝对路径加载 {hit}");
            try
            {
                var handle = System.Runtime.InteropServices.NativeLibrary.Load(hit);
                Diag($"deps: {module} fallback -> {hit} (0x{handle.ToInt64():X})");
            }
            catch (Exception ex)
            {
                Diag($"deps: {module} fallback FAILED from {hit}: {ex.Message}");
            }
        }

        static void EnableNativeSearchPath(string nativeDir, string nativeConfig)
        {
            // 探测目录按优先级排：调用方算出来的最可信，再补上 exe 所在目录往上数的常见落点。
            // 只用于 Core.Window.dll（codegen 的裸名，deps.json 管不着）。
            var probes = new List<string>();
            void addProbe(string dir)
            {
                if (string.IsNullOrEmpty(dir))
                    return;
                string full;
                try { full = System.IO.Path.GetFullPath(dir); } catch { return; }
                if (probes.Exists(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase)) == false)
                    probes.Add(full);
            }
            addProbe(nativeDir);
            if (string.IsNullOrEmpty(nativeConfig) == false)
            {
                addProbe(System.IO.Path.Combine(AppContext.BaseDirectory, nativeConfig));
                addProbe(System.IO.Path.Combine(AppContext.BaseDirectory, "..", nativeConfig));
                addProbe(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", nativeConfig));
            }
            mNativeProbeDirs = probes.ToArray();
            Diag($"native probes: {string.Join(" ; ", mNativeProbeDirs)}");

            // deps 负责 SDL3，解析器只负责 Core.Window
            EnsureDepsNative();

            void attach(System.Reflection.Assembly asm)
            {
                if (asm == null || asm.IsDynamic)
                    return;
                try
                {
                    System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(asm, (name, _, _) =>
                    {
                        if (IsCoreModule(name) == false)
                            return IntPtr.Zero; // 其它裸名（含 SDL3）交给宿主默认查找（deps.json 驱动）
                        foreach (var dir in mNativeProbeDirs)
                        {
                            var full = System.IO.Path.Combine(dir, CoreModuleName + ".dll");
                            if (System.IO.File.Exists(full) == false)
                                continue;
                            if (System.Runtime.InteropServices.NativeLibrary.TryLoad(full, out var handle))
                            {
                                if (System.Threading.Interlocked.Exchange(ref mResolveLogged, 1) == 0)
                                    Diag($"native resolver: '{name}' -> {full}");
                                return handle;
                            }
                        }
                        if (System.Threading.Interlocked.Exchange(ref mResolveFailedLogged, 1) == 0)
                            Diag($"native resolver: '{name}' NOT FOUND in {string.Join(" ; ", mNativeProbeDirs)}");
                        return IntPtr.Zero;
                    });
                }
                catch (InvalidOperationException)
                {
                    // 该程序集已经注册过解析器：重复注册无效但也无害
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"native resolver on {asm.GetName().Name} failed: {ex.Message}");
                    Diag($"native resolver attach on {asm.GetName().Name} failed: {ex.Message}");
                }
            }

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                attach(asm);
            // codegen 的 binder 多数在引擎程序集里（已经加载），但插件程序集是后加载的
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => attach(e.LoadedAssembly);

            // 老式加载器路径：Core.Window.dll 自己的依赖（msvcp140 等）仍可能读 PATH
            var envPath = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(envPath) == false && envPath.IndexOf(nativeDir, StringComparison.OrdinalIgnoreCase) < 0)
                Environment.SetEnvironmentVariable("PATH", nativeDir + ";" + envPath);
        }

        // ResolveEngineRoot 在 cwd=binaries 时会返回 binaries 自己（那里也放了一份 cache/config/engine.jscfg），
        // 直接拼 "binaries/"+config 就变成 binaries/binaries/debug。所以按“哪个目录里真有 Core.Window.dll”来定，
        // 不靠猜层级。
        static string ResolveNativeDir(string engineRoot, string nativeConfig)
        {
            var candidates = new[]
            {
                System.IO.Path.Combine(engineRoot, "binaries", nativeConfig),
                System.IO.Path.Combine(engineRoot, nativeConfig),
            };
            foreach (var i in candidates)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(i, "Core.Window.dll")))
                    return System.IO.Path.GetFullPath(i);
            }
            return System.IO.Path.GetFullPath(candidates[0]);
        }

        static int Run(string[] args)
        {
            IsRun = true;
            var mBin = System.IO.Directory.GetCurrentDirectory();
            var engineRoot = ResolveEngineRoot(mBin);
            SetupDiag(engineRoot, args);
            NormalizeWorkingDir();

            var jsCode = EngineNS.IO.TtFileManager.ReadAllText(engineRoot + "/cache/config/engine.jscfg");
            EngineNS.TtEngineConfig Config = null;
            if (jsCode != null)
            {
                Config = EngineNS.IO.TtFileManager.LoadObjectFromJson<TtEngineConfig>(jsCode);
            }
            else
            {
                EngineNS.IO.TtFileManager.WriteAllText(engineRoot + "/cache/config/engine.jscfg", "{\"NativeDll\": \"release\"}");
            }

            // native 集只认 jscfg（cache/config/engine.jscfg 覆盖 > content/config/engineconfig_windows_dx12.jscfg），
            // 与构建侧 TitanNativeDll.props 同源；命令行里的 NativeDLL= 一律忽略，
            // 否则会出现「编到 release、却从 debug 加载」。
            var nativeConfig = EngineNS.TtEngine.ResolveNativeDllName(engineRoot);
            var nativeDir = ResolveNativeDir(engineRoot, nativeConfig);
            Console.WriteLine($"NativeDLL={nativeConfig}, NativeDir={nativeDir}");
            Diag($"nativeDir={nativeDir} exists={System.IO.Directory.Exists(nativeDir)} pathLen={Environment.GetEnvironmentVariable("PATH")?.Length ?? -1}");
            EngineNS.TtNativeWindow.SetDllDirectoryA(nativeDir);
            EnableNativeSearchPath(nativeDir, nativeConfig);

            if (Config != null)
            {
                // 只在调用方根本没给 AssetType= 时才用配置的默认类型表。
                // 反过来“显式传了就被配置覆盖”会让 `AssetType=SrView` 这类明确指定的命令白跑一遍别的类型,
                // 也从没符合过 CookAsset.cs 里“缺省时由 Program.Run 回填”的注释。
                bool hasTypeArg = false;
                foreach (var i in args)
                {
                    if (i.StartsWith("AssetType="))
                    {
                        hasTypeArg = true;
                        break;
                    }
                }
                if (hasTypeArg == false && string.IsNullOrEmpty(Config.CookAssetType) == false)
                    args = new List<string>(args) { "AssetType=" + Config.CookAssetType }.ToArray();
            }

#if PWindow
            var handle = GetConsoleWindow();
            ShowWindow(handle, 1);
#endif

            Console.WriteLine("Hello Titan");
            foreach(var arg in args)
            {
                Console.WriteLine(arg);
            }
            var extCmd = TtCookCommand.FindArgument(args, "ExtraCmd=");
            if (extCmd != null)
            {
                List<string> argList = new List<string>(args);
                Console.WriteLine($"Please input extra command: {extCmd}");
                var cmdNum = System.Convert.ToInt32(extCmd);
                for (int i = 0; i < cmdNum; i++)
                {
                    var tmpCmd = Console.ReadLine();
                    argList.Add(tmpCmd);
                }
                args = argList.ToArray();
            }
            
            var cfgFile = ResolveCfgPath(TtCookCommand.FindArgument(args, TtCookCommand.Param_CookCfg), engineRoot);
            if (!TtCommandExecutionPolicy.IsEngineConfigurationAvailable(cfgFile))
            {
                Console.Error.WriteLine($"Engine configuration does not exist: {cfgFile}");
                Diag($"cfg not found: {cfgFile} (cwd={System.IO.Directory.GetCurrentDirectory()}, engineRoot={engineRoot})");
                return 1;
            }
            Diag($"cfgFile={cfgFile}");
            //var cfgFile = @"F:\titan3d\content\EngineConfigForCook.cfg";
            //EngineNS.UEngine.UGfxDeviceType = typeof(EngineNS.Graphics.Pipeline.UGfxDeviceConsole);
            var task = EngineNS.TtEngine.StartEngine(new EngineNS.TtEngine(args), cfgFile, false);
            Diag("engine starting");

            var cmd = TtCookCommand.FindArgument(args, "ExeCmd=");
            var isServiceCommand = TtCommandExecutionPolicy.IsServiceCommand(cmd);
            System.Threading.Tasks.Task<int> commandTask = null;
            var commandStarted = false;
            var exitCode = 0;
            while (IsRun)
            {
                if (EngineNS.TtEngine.Instance.Tick() == false)
                {
                    if (!commandStarted || (!isServiceCommand && commandTask != null))
                        return 1;
                    break;
                }

                if (!commandStarted && task.IsCompleted)
                {
                    if (!task.GetAwaiter().GetResult())
                        return 1;

                    commandStarted = true;
                    Diag($"engine ok, command '{cmd}' begin");
                    commandTask = ExecuteCommandAsync(cmd, args);
                }

                if (commandTask != null && commandTask.IsCompleted)
                {
                    exitCode = commandTask.GetAwaiter().GetResult();
                    Diag($"command '{cmd}' done rc={exitCode}");
                    commandTask = null;
                    if (!isServiceCommand)
                    {
                        EngineNS.TtEngine.Instance.PostQuitMessage();
                        IsRun = false;
                    }
                }
            }

            return exitCode;
        }
    }
}
