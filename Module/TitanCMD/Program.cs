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

        static int Main(string[] args)
        {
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
                return 1;
            }
            finally
            {
                if (TtEngine.Instance != null)
                {
                    TtEngine.Instance.FinalCleanup();
                }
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
                case "CookServer":
                    // 常驻 cook worker, 供编辑器侧 CookManager 派活, 行为见 Command.TtCookServer
                    return await new Command.TtCookServer().ExecuteCommand(args);
                case "RunTests":
                    return await new Command.TtRunTests().ExecuteCommand(args);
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
                case "macross-patch":
                    return await new Command.TtMacrossPatch().ExecuteCommand(args);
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

        static int Run(string[] args)
        {
            IsRun = true;
            var mBin = System.IO.Directory.GetCurrentDirectory();
            var engineRoot = ResolveEngineRoot(mBin);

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
            Console.WriteLine($"NativeDLL={nativeConfig}");
            EngineNS.TtNativeWindow.SetDllDirectoryA(engineRoot + "/binaries/" + nativeConfig);

            if (Config!=null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].StartsWith("AssetType="))
                    {
                        args[i] = "AssetType=" + Config.CookAssetType;
                        break;
                    }
                }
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
            
            var cfgFile = TtCookCommand.FindArgument(args, TtCookCommand.Param_CookCfg);
            if (!TtCommandExecutionPolicy.IsEngineConfigurationAvailable(cfgFile))
            {
                Console.Error.WriteLine($"Engine configuration does not exist: {cfgFile}");
                return 1;
            }
            //var cfgFile = @"F:\titan3d\content\EngineConfigForCook.cfg";
            //EngineNS.UEngine.UGfxDeviceType = typeof(EngineNS.Graphics.Pipeline.UGfxDeviceConsole);
            var task = EngineNS.TtEngine.StartEngine(new EngineNS.TtEngine(args), cfgFile, false);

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
                    commandTask = ExecuteCommandAsync(cmd, args);
                }

                if (commandTask != null && commandTask.IsCompleted)
                {
                    exitCode = commandTask.GetAwaiter().GetResult();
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
