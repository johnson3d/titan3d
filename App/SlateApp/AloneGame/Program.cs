using System.Reflection;
using AloneGame;

class Program
{
    
    [STAThreadAttribute]
    static void Main(string[] args)
    {
        var root = EngineNS.TtEngine.FindArgument(args, "EngineRoot=");
        // native 集只认 cache/config/engine.jscfg（与构建侧同源），命令行的 NativeDLL= 一律忽略
        var nativeDllName = EngineNS.TtEngine.ResolveNativeDllName(root);
        var NativeDLL = EngineNS.IO.TtFileManager.CombinePath(root, "binaries/" + nativeDllName);
        if (!EngineNS.IO.TtFileManager.FileExists(NativeDLL + "/Core.Window.dll"))
        {
            EngineNS.TtNativeWindow.MessageBoxA(0, $"{NativeDLL}: not found native dll, please compile Core.Window project", "Titan3D", 0);
            return;
        }
        EngineNS.TtNativeWindow.SetDllDirectoryA(NativeDLL);

        var cfg = EngineNS.TtEngine.FindArgument(args, "config=");
        if (cfg == null)
        {
            EngineNS.TtNativeWindow.MessageBoxA(0, "config is null", "Titan3D", 0);
        }
        Console.WriteLine($"Config={cfg}");

        var forceRenderDoc = EngineNS.TtEngine.FindArgument(args, "ForceRenderDoc=");
        if (forceRenderDoc == "1" || string.Equals(forceRenderDoc, "true", StringComparison.OrdinalIgnoreCase))
        {
            var renderDoc = EngineNS.IO.TtFileManager.CombinePath(root, "3rd/native/renderdoc/bin/renderdoc.dll");
            // 抓帧文件与 MainEditor 保持一致: <root>/cache/renderdoc/titan_<时间>_<序号>.rdc
            var captureDir = System.IO.Path.Combine(root, "cache", "renderdoc");
            System.IO.Directory.CreateDirectory(captureDir);
            EngineNS.IRenderDocTool.GetInstance().InitRenderDoc(renderDoc, captureDir + "/");
        }

        var engine = new EngineNS.TtEngine(args);
        var patch = EngineNS.TtEngine.FindArgument(args, "HotfixDll=");
        if (!string.IsNullOrEmpty(patch))
        {
            var sha256 = EngineNS.TtEngine.FindArgument(args, "HotfixSha256=");
            var host = EngineNS.TtEngine.FindArgument(args, "HotfixHost=") ?? "GameProject";
            engine.HotfixManager.HostLoaded += assembly =>
            {
                if (assembly.GetName().Name == host)
                {
                    int count = engine.HotfixManager.Install(assembly, patch, sha256);
                    Console.WriteLine($"Hotfix installed: {host}, {count} methods");
                }
            };
        }
        var task = EngineNS.TtEngine.StartEngine(engine, cfg, false);

        while (true)
        {
            if (EngineNS.TtEngine.Instance.Tick() == false)
            {
                break;
            }
        }

        EngineNS.TtEngine.Instance.FinalCleanup();
    }
}
