#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace CSharpReflectionTools
{
    // 执行段：只做 RTTI 注册与元数据生成，不调用 PreInitEngine，也不创建图形设备。
    static class DataCopyerGenerator
    {
        const string HeaderPrefix = "//Gen by engine DataCopyerHash=";

        // 轻量增量检查：只比对文件内容与 state，不加载引擎与插件程序集。
        public static int Check(ReflectionHostOptions options, IReadOnlyList<PluginAssembly> plugins)
        {
            var reason = StaleReason(options, plugins);
            if (reason == null)
            {
                Console.WriteLine("DataCopyer: up to date");
                return 0;
            }
            Console.WriteLine("DataCopyer: stale - " + reason);
            return 1;
        }

        static string? StaleReason(ReflectionHostOptions options, IReadOnlyList<PluginAssembly> plugins)
        {
            var generated = options.GeneratedFile;
            if (!File.Exists(generated)) return "缺少 " + generated;
            if (new FileInfo(generated).Length == 0) return "生成文件为空 " + generated;
            string firstLine;
            using (var reader = new StreamReader(generated))
                firstLine = reader.ReadLine() ?? "";
            if (!firstLine.StartsWith(HeaderPrefix, StringComparison.Ordinal)) return "生成文件头部无效 " + generated;

            var expectedReferences = string.Concat(plugins.Select(p => p.Path + "\n"));
            if (!File.Exists(options.ReferencesFile) || File.ReadAllText(options.ReferencesFile) != expectedReferences)
                return "插件引用清单缺失或过期 " + options.ReferencesFile;

            var previous = DataCopyerState.Load(options.StateFile);
            if (previous == null) return "缺少增量状态 " + options.StateFile;

            var current = DataCopyerState.Create(options, plugins);
            if (!previous.SameInputs(current)) return "引擎、插件或构建输入已变化";
            if (previous.Hash == "" || previous.Hash != firstLine.Substring(HeaderPrefix.Length).Trim())
                return "生成文件哈希与状态不一致";
            if (previous.GeneratedSha256 != DataCopyerState.Sha256(generated))
                return "生成文件内容与状态不一致";
            return null;
        }

        public static int Run(ReflectionHostOptions options, Assembly engine, IReadOnlyList<(PluginAssembly Plugin, Assembly Assembly)> plugins)
        {
            var actual = typeof(EngineNS.TtEngine).Assembly;
            if (actual != engine || !string.Equals(Path.GetFullPath(actual.Location), options.EngineAssembly, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"EngineNS 类型来自 {actual.Location}，不是父构建传入的 {options.EngineAssembly}");

            var root = options.TitanRoot.Replace('\\', '/') + "/";
            RegisterEngineAssemblies(engine);
            foreach (var (plugin, assembly) in plugins)
            {
                EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly(null, assembly);
                RegisterPluginTypeAliases(plugin.Name, assembly);
                Console.WriteLine($"DataCopyer: Registered plugin assembly {plugin.Name}={Path.GetFileName(plugin.Path)}");
            }
            Console.WriteLine($"Modules={string.Join(",", new[] { "EngineCore" }.Concat(plugins.Select(p => p.Plugin.Name)))}");
            LoadMetas(root);

            var hash = EngineNS.Bricks.DataCopyer.TtDataCopyer.CalcVersionHash();
            var code = EngineNS.Bricks.DataCopyer.TtDataCopyer.GenCode(hash);
            if (string.IsNullOrEmpty(code))
                throw new InvalidOperationException("DataCopyer 生成结果为空，拒绝覆盖 " + options.GeneratedFile);
            var generatedChanged = WriteTextIfChanged(options.GeneratedFile, code);
            var references = string.Concat(plugins.Select(p => p.Plugin.Path + "\n"));
            var referencesChanged = WriteTextIfChanged(options.ReferencesFile, references);
            Console.WriteLine($"DataCopyer: VersionHash={hash}");
            Console.WriteLine(generatedChanged ? $"DataCopyer: Wrote {options.GeneratedFile}" : $"DataCopyer: {options.GeneratedFile} unchanged");

            var current = DataCopyerState.Create(options, plugins.Select(p => p.Plugin).ToList());
            current.Hash = hash.ToString();
            current.GeneratedSha256 = DataCopyerState.Sha256(options.GeneratedFile);

            // The caller is already building DataCopyer.All. Do not recursively
            // launch another build or record a successful assembly before it exists.
            if (options.SourcesOnly)
            {
                // 记录源码与输入身份供 CheckOnly 判定增量；产物 Mvid 留空，
                // 完整阶段仍会因 Output 不匹配而重建 DataCopyer.All。
                current.Output = new AssemblyIdentity { Path = options.DataCopyerAssembly };
                current.Save(options.StateFile);
                Console.WriteLine("DataCopyer: Sources updated");
                return 0;
            }

            var previous = DataCopyerState.Load(options.StateFile);
            var output = AssemblyIdentity.Read(options.DataCopyerAssembly);
            var upToDate = !options.Force && !generatedChanged && !referencesChanged && options.IsDataCopyerDescriptorCurrent()
                && previous != null && previous.SameInputs(current)
                && previous.Hash == current.Hash && previous.GeneratedSha256 == current.GeneratedSha256
                && output.Mvid != "" && output.SameAs(previous.Output);
            if (upToDate)
            {
                Console.WriteLine("DataCopyer: Build skipped");
                Console.WriteLine("DataCopyer:Finished");
                return 0;
            }

            // 构建失败时不能留下旧的成功记录。
            if (File.Exists(options.StateFile)) File.Delete(options.StateFile);
            if (BuildDataCopyer(options) != 0)
            {
                Console.Error.WriteLine("DataCopyer: 构建失败 " + options.DataCopyerProject);
                return 1;
            }
            current.Output = AssemblyIdentity.Read(options.DataCopyerAssembly);
            if (!options.IsDataCopyerDescriptorCurrent())
            {
                Console.Error.WriteLine("DataCopyer: 构建后缺少或未正确部署插件描述符 " + Path.Combine(options.PluginDirectory, "DataCopyer.plugin"));
                return 1;
            }
            if (current.Output.Mvid == "")
            {
                Console.Error.WriteLine("DataCopyer: 构建后缺少 " + options.DataCopyerAssembly);
                return 1;
            }
            current.Save(options.StateFile);
            Console.WriteLine("DataCopyer:Finished");
            return 0;
        }

        static void RegisterEngineAssemblies(Assembly engine)
        {
            EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly(null, engine);
            foreach (var name in new[] { "System.Private.CoreLib", "System.Runtime" })
            {
                var system = EngineNS.Rtti.TtTypeDescManager.Instance.FindAssemblyInCurrentDomain(name);
                if (system != null)
                    EngineNS.Rtti.TtTypeDescManager.Instance.InitAssembly(null, system);
            }
        }

        static void RegisterPluginTypeAliases(string moduleName, Assembly assembly)
        {
            EngineNS.Rtti.TtTypeDescManager.Instance.InterateTypes(typeDesc =>
            {
                if (typeDesc?.SystemType?.Assembly != assembly)
                    return;
                var typeString = typeDesc.TypeString;
                if (string.IsNullOrEmpty(typeString))
                    return;
                var index = typeString.LastIndexOf('@');
                if (index < 0)
                    return;
                EngineNS.Rtti.TtTypeDescManager.Instance.NameAliasTypes[typeString.Substring(0, index + 1) + moduleName] = typeDesc;
            });
        }

        // 全量扫描引擎与游戏的历史 metadata，最后不按模块过滤构建。
        static void LoadMetas(string root)
        {
            var manager = EngineNS.Rtti.TtClassMetaManager.Instance;
            manager.MetaRoot = root + "enginecontent/metadata";
            foreach (var metaRoot in new[] { root + "enginecontent/metadata", root + "content/metadata" })
            {
                if (!Directory.Exists(metaRoot))
                    continue;
                foreach (var typedesc in Directory.EnumerateFiles(metaRoot, "typedesc.txt", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
                {
                    var text = File.ReadAllText(typedesc);
                    EngineNS.Rtti.TtClassMeta.TypeDescText(text.Replace("\r", ""), out var readModule, out var typeName);
                    if (string.IsNullOrEmpty(readModule) || string.IsNullOrEmpty(typeName))
                        continue;
                    var type = EngineNS.Rtti.TtTypeDesc.TypeOf(typeName, out _);
                    if (type == null)
                    {
                        Console.WriteLine($"DataCopyer: Skip unresolved type {typeName}");
                        continue;
                    }
                    if (!manager.Metas.TryGetValue(typeName, out var meta))
                    {
                        meta = new EngineNS.Rtti.TtClassMeta(type);
                        manager.Metas[typeName] = meta;
                    }
                    meta.LoadClass(Path.GetDirectoryName(typedesc)!.Replace('\\', '/'));
                }
            }
            manager.BuildMeta();
            Console.WriteLine($"DataCopyer: Loaded {manager.Metas.Count} metas");
        }

        static bool WriteTextIfChanged(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (File.Exists(file) && File.ReadAllText(file) == text)
                return false;
            // 先写临时文件再原子替换，避免写入中途异常时把现有生成物截断为空。
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                File.Move(temp, file, true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return true;
        }

        // 子构建显式关闭源码生成与反射阶段，并通过普通引用消费父构建的真实引擎。
        static int BuildDataCopyer(ReflectionHostOptions options)
        {
            Console.WriteLine($"DataCopyer: Build {options.DataCopyerProject}");
            var dotnet = Environment.ProcessPath;
            if (dotnet == null || !Path.GetFileNameWithoutExtension(dotnet).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
            var start = new ProcessStartInfo(dotnet)
            {
                WorkingDirectory = options.TitanRoot, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in new[]
            {
                "build", options.DataCopyerProject, "-c", options.Configuration, "--nologo",
                "-p:TitanRoot=" + options.TitanRoot + Path.DirectorySeparatorChar,
                "-p:TitanPlatform=" + options.Platform,
                "-p:TitanEngineAssemblyPath=" + options.EngineAssembly,
                "-p:OutDir=" + Path.GetDirectoryName(options.DataCopyerAssembly) + Path.DirectorySeparatorChar,
                "-p:TtOutputBasePath=" + Path.GetDirectoryName(options.DataCopyerAssembly) + Path.DirectorySeparatorChar,
                "-p:SkipTitanCodeGen=true", "-p:SkipTitanDataCopyerGen=true", "-p:HotReloadEnabled=false"
            })
                start.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            return process.ExitCode;
        }
    }
}
