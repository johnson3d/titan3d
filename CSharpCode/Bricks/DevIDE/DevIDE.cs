using EngineNS.Bricks.AIGC;
using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.Bricks.DevIDE
{
    public abstract class TtDevIDEPlugin : AssemblyLoader.IPlugin
    {
        public virtual void OnLoadedPlugin()
        {

        }
        public virtual void OnUnloadPlugin()
        {

        }
        public abstract bool OpenFileAtLine(string filePath, int lineNumber);

        // 使用外部轻量编辑器打开并跳转：优先 VSCode，未安装时回退到 notepad（仅打开文件）。
        // 与 OpenFileAtLine（Visual Studio）区分为两个独立的跳转操作。
        public virtual bool OpenFileAtLineExternal(string filePath, int lineNumber) => false;

        public static TtDevIDEPlugin FindDevIDEPlugin(string pluginName = "VisualStudioPlugin")
        {
            var serverPlugin = TtEngine.Instance.PluginModuleManager.GetPluginModule(pluginName);
            if (serverPlugin != null)
            {
                return serverPlugin.GetPluginObject<TtDevIDEPlugin>();
            }
            return null;
        }

        /// <summary>
        /// 打开源码文件：默认优先使用 VS Code；未安装时依次回退到已运行的 DevIDE 插件（如 Visual Studio）
        /// 与操作系统默认的源码关联 IDE（ShellExecute），最后回退到记事本。
        /// </summary>
        public static bool OpenFileInIDE(string filePath, int lineNumber = 1, bool preferVSCode = true)
        {
            if (string.IsNullOrEmpty(filePath))
                return false;

            string fullPath;
            try
            {
                fullPath = System.IO.Path.GetFullPath(filePath);
            }
            catch
            {
                fullPath = filePath;
            }

            if (!System.IO.File.Exists(fullPath))
                return false;

            int line = Math.Max(1, lineNumber);
            if (preferVSCode)
            {
                if (OpenFileWithVSCode(fullPath, line))
                    return true;
                var plugin = FindDevIDEPlugin();
                if (plugin != null && plugin.OpenFileAtLine(fullPath, line))
                    return true;
            }
            else
            {
                var plugin = FindDevIDEPlugin();
                if (plugin != null && plugin.OpenFileAtLine(fullPath, line))
                    return true;
                if (OpenFileWithVSCode(fullPath, line))
                    return true;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true,
                });
                return true;
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "notepad.exe",
                        Arguments = $"\"{fullPath}\"",
                        UseShellExecute = true,
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    Profiler.Log.WriteException(ex);
                }
            }

            return false;
        }

        public static bool OpenFileWithVSCode(string filePath, int lineNumber = 1)
        {
            if (string.IsNullOrEmpty(filePath))
                return false;

            var codeExe = FindVSCodeExecutable();
            if (string.IsNullOrEmpty(codeExe))
                return false;

            if (OperatingSystem.IsWindows())
                filePath = filePath.Replace('/', '\\');

            try
            {
                bool isCmdShim = codeExe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                 codeExe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                string args = lineNumber > 0 ? $"--goto \"{filePath}:{lineNumber}\"" : $"\"{filePath}\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = codeExe,
                    Arguments = args,
                    UseShellExecute = true,
                    WindowStyle = isCmdShim
                        ? System.Diagnostics.ProcessWindowStyle.Hidden
                        : System.Diagnostics.ProcessWindowStyle.Normal,
                });
                return true;
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return false;
            }
        }

        public static string FindVSCodeExecutable()
        {
            var candidates = new List<string>();
            if (OperatingSystem.IsWindows())
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrEmpty(local))
                {
                    candidates.Add(System.IO.Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"));
                    candidates.Add(System.IO.Path.Combine(local, "Programs", "Microsoft VS Code Insiders", "Code - Insiders.exe"));
                }
                if (!string.IsNullOrEmpty(pf))
                {
                    candidates.Add(System.IO.Path.Combine(pf, "Microsoft VS Code", "Code.exe"));
                    candidates.Add(System.IO.Path.Combine(pf, "Microsoft VS Code Insiders", "Code - Insiders.exe"));
                }
                if (!string.IsNullOrEmpty(pfx86))
                {
                    candidates.Add(System.IO.Path.Combine(pfx86, "Microsoft VS Code", "Code.exe"));
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                candidates.Add("/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code");
                candidates.Add("/usr/local/bin/code");
            }

            foreach (var c in candidates)
            {
                if (System.IO.File.Exists(c))
                    return c;
            }

            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (var dir in pathEnv.Split(System.IO.Path.PathSeparator))
                {
                    try
                    {
                        var d = dir.Trim();
                        if (d.Length == 0)
                            continue;

                        if (OperatingSystem.IsWindows())
                        {
                            var directExe = System.IO.Path.Combine(d, "Code.exe");
                            if (System.IO.File.Exists(directExe))
                                return directExe;

                            var cmd = System.IO.Path.Combine(d, "code.cmd");
                            if (System.IO.File.Exists(cmd))
                            {
                                // ...\Microsoft VS Code\bin\code.cmd -> 优先直接拉起上层 GUI Code.exe，避免弹 cmd 黑框
                                var parentGuiExe = System.IO.Path.GetFullPath(System.IO.Path.Combine(d, "..", "Code.exe"));
                                return System.IO.File.Exists(parentGuiExe) ? parentGuiExe : cmd;
                            }

                            var insidersCmd = System.IO.Path.Combine(d, "code-insiders.cmd");
                            if (System.IO.File.Exists(insidersCmd))
                            {
                                var parentInsidersExe = System.IO.Path.GetFullPath(System.IO.Path.Combine(d, "..", "Code - Insiders.exe"));
                                return System.IO.File.Exists(parentInsidersExe) ? parentInsidersExe : insidersCmd;
                            }
                        }
                        else
                        {
                            var bin = System.IO.Path.Combine(d, "code");
                            if (System.IO.File.Exists(bin))
                                return bin;
                        }
                    }
                    catch
                    {
                    }
                }
            }

#if PWindow
            if (OperatingSystem.IsWindows())
            {
                var regExe = TryFindVSCodeFromWindowsRegistry();
                if (!string.IsNullOrEmpty(regExe))
                    return regExe;
            }
#endif
            return null;
        }

#if PWindow
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static string TryFindVSCodeFromWindowsRegistry()
        {
            string[] subKeys =
            {
                @"Software\Classes\Applications\Code.exe\shell\open\command",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Code.exe",
            };

            foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                foreach (var subKey in subKeys)
                {
                    try
                    {
                        using var key = root.OpenSubKey(subKey);
                        var raw = key?.GetValue(null) as string;
                        if (string.IsNullOrWhiteSpace(raw))
                            continue;
                        var trimmed = raw.Trim();
                        string exePath;
                        if (trimmed.StartsWith('"'))
                        {
                            int endQuote = trimmed.IndexOf('"', 1);
                            if (endQuote <= 1)
                                continue;
                            exePath = trimmed.Substring(1, endQuote - 1);
                        }
                        else
                        {
                            int space = trimmed.IndexOf(' ');
                            exePath = space > 0 ? trimmed.Substring(0, space) : trimmed;
                        }
                        if (System.IO.File.Exists(exePath))
                            return exePath;
                    }
                    catch
                    {
                    }
                }
            }
            return null;
        }
#endif
    }
}
