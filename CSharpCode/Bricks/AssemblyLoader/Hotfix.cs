using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace EngineNS.Hotfix
{
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class TtHotfixableAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class TtHotfixAttribute(Type hostType, string methodName) : Attribute
    {
        public Type HostType { get; } = hostType;
        public string MethodName { get; } = methodName;
        public bool AutoInstall { get; set; } = true;
        // 补丁编译后由 Weaver 写入。调用方只声明目标类型与方法名。
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public string MethodId { get; set; }
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public string HostMvid { get; set; }
    }

    public sealed class TtHotfixManager : IDisposable
    {
        private sealed class TtPatchContext(Assembly host) : AssemblyLoadContext(isCollectible: true)
        {
            protected override Assembly Load(AssemblyName name)
            {
                if (name.Name == host.GetName().Name)
                    return host;
                if (name.Name == typeof(TtHotfixAttribute).Assembly.GetName().Name)
                    return typeof(TtHotfixAttribute).Assembly;
                // 编辑器里同名 GameProject 可能有多个版本。依赖也须走当前宿主的解析路径。
                return GetLoadContext(host).LoadFromAssemblyName(name);
            }
        }

        private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        private sealed record TtBinding(FieldInfo Slot, Delegate Callback);

        private sealed class TtPackage(Type table, Action<object> publish, AssemblyLoadContext context)
        {
            public AssemblyLoadContext Context { get; } = context;
            public Dictionary<MethodInfo, TtBinding> Bindings { get; } = new();
            public HashSet<MethodInfo> Active { get; private set; } = new();

            // 只在切换时重建快照，已发布的表可能仍被其他线程使用。
            public void Publish(HashSet<MethodInfo> active)
            {
                object snapshot = active.Count == 0 ? null : RuntimeHelpers.GetUninitializedObject(table);
                foreach (var target in active)
                {
                    var binding = Bindings[target];
                    binding.Slot.SetValue(snapshot, binding.Callback);
                }
                publish(snapshot);
                Active = active;
            }

            public MethodInfo Find(Type type, string name, Type[] parameterTypes)
            {
                MethodInfo result = null;
                foreach (var method in Bindings.Keys)
                {
                    if (method.DeclaringType != type || method.Name != name ||
                        (parameterTypes != null && !method.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameterTypes)))
                        continue;
                    if (result != null)
                        throw new AmbiguousMatchException($"Multiple patches for {type.FullName}.{name}. Specify the host parameter types.");
                    result = method;
                }
                return result;
            }
        }

        private readonly Dictionary<Assembly, TtPackage> mInstalled = new();
        private bool mDisposed;

        public event Action<Assembly> HostLoaded;
        internal void OnHostLoaded(Assembly host)
        {
            try
            {
                HostLoaded?.Invoke(host);
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
        }

        /// <summary>
        /// 传入来自可信发布配置的 SHA256。补丁拥有进程的全部权限，禁止从补丁目录自行读取信任值。
        /// 每个宿主只保留一个完整补丁包，安装失败保留原来的版本。
        /// </summary>
        public int Install(Assembly host, string patchPath, string trustedSha256)
            => Install(host, patchPath, trustedSha256, autoInstall: true);

        /// <summary>返回初始启用的方法数。autoInstall 为 false 时只加载和验证，等待逐个启用。</summary>
        public int Install(Assembly host, string patchPath, string trustedSha256, bool autoInstall)
        {
            var bytes = File.ReadAllBytes(patchPath);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(trustedSha256)))
                throw new InvalidDataException("Hotfix SHA256 mismatch.");
            using var stream = new MemoryStream(bytes, writable: false);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var clr = pe.PEHeaders.CorHeader;
            if (clr == null || !clr.Flags.HasFlag(CorFlags.ILOnly) || clr.ManagedNativeHeaderDirectory.Size != 0)
                throw new InvalidDataException("Hotfix must be a pure IL assembly.");
            using var symbols = OpenPatchSymbols(pe, patchPath);
            stream.Position = 0;
            var table = host.GetType("Titan.Generated.<HotfixTable>", throwOnError: true);
            var publish = table.GetMethod("Publish").CreateDelegate<Action<object>>();
            var context = new TtPatchContext(host);
            var package = new TtPackage(table, publish, context);
            AssemblyLoadContext previous = null;
            var active = new HashSet<MethodInfo>();
            var slots = new HashSet<FieldInfo>();
            try
            {
                var patch = context.LoadFromStream(stream, symbols);
                foreach (var type in patch.GetTypes())
                foreach (var method in type.GetMethods(Declared))
                {
                    var marker = method.GetCustomAttribute<TtHotfixAttribute>();
                    if (marker == null)
                        continue;
                    if (marker.HostType.Assembly != host || !Guid.TryParse(marker.HostMvid, out var mvid) ||
                        mvid != host.ManifestModule.ModuleVersionId)
                        throw new InvalidDataException($"Hotfix MVID mismatch for {host.FullName}. Rebuild the patch with HotfixWeaver.");
                    var slot = table.GetField("M_" + marker.MethodId, BindingFlags.NonPublic | BindingFlags.Instance);
                    if (slot == null || !slots.Add(slot))
                        throw new InvalidDataException($"Unknown or duplicate hotfix method {marker.MethodId}.");
                    var invoke = slot.FieldType.GetMethod("Invoke");
                    if (!method.IsStatic || method.ContainsGenericParameters || method.ReturnType != invoke.ReturnType ||
                        !Parameters(method).SequenceEqual(Parameters(invoke)))
                        throw new InvalidDataException($"Hotfix signature mismatch: {method} expected {invoke}.");
                    var target = ResolveTarget(marker, invoke);
                    if (!package.Bindings.TryAdd(target, new TtBinding(slot, method.CreateDelegate(slot.FieldType))))
                        throw new InvalidDataException($"Duplicate hotfix for {target}.");
                    if (autoInstall && marker.AutoInstall)
                        active.Add(target);
                }
                if (package.Bindings.Count == 0)
                    throw new InvalidDataException("No [TtHotfix] methods in patch.");

                lock (mInstalled)
                {
                    ObjectDisposedException.ThrowIf(mDisposed, this);
                    if (mInstalled.TryGetValue(host, out var old))
                        previous = old.Context;
                    package.Publish(active);
                    mInstalled[host] = package;
                }
            }
            catch
            {
                context.Unload();
                throw;
            }
            previous?.Unload();
            return active.Count;
        }

        // 只读补丁旁的同名符号，避免使用 DLL 中记录的构建机路径或上一次构建的 PDB。
        private static MemoryStream OpenPatchSymbols(PEReader pe, string patchPath)
        {
            foreach (var extension in new[] { ".pdb", ".tpdb" })
            {
                var path = Path.ChangeExtension(patchPath, extension);
                if (!File.Exists(path))
                    continue;
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(bytes, writable: false));
                    var header = provider.GetMetadataReader().DebugMetadataHeader
                        ?? throw new BadImageFormatException("Missing Portable PDB header.");
                    var id = new BlobContentId(header.Id);
                    if (pe.ReadDebugDirectory().Any(e => e.IsPortableCodeView && e.Stamp == id.Stamp &&
                        pe.ReadCodeViewDebugDirectoryData(e).Guid == id.Guid))
                        return new MemoryStream(bytes, writable: false);
                    System.Diagnostics.Trace.TraceWarning($"Ignoring mismatched hotfix symbols: {path}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
                {
                    System.Diagnostics.Trace.TraceWarning($"Cannot read hotfix symbols {path}: {ex.Message}");
                }
            }
            return null;
        }

        private static MethodInfo ResolveTarget(TtHotfixAttribute marker, MethodInfo invoke)
        {
            // 使用宿主声明的参数做开关索引，实例方法的补丁首参 self 不属于重载签名。
            var signature = Parameters(invoke).ToArray();
            var matches = marker.HostType.GetMethods(Declared).Where(m =>
                m.Name == marker.MethodName && m.ReturnType == invoke.ReturnType &&
                m.IsDefined(typeof(TtHotfixableAttribute), false) &&
                (m.IsStatic || signature.Length > 0 && signature[0] == (marker.HostType, false, false)) &&
                Parameters(m).SequenceEqual(signature.Skip(m.IsStatic ? 0 : 1))).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Expected one hotfix target for {marker.HostType.FullName}.{marker.MethodName}.");
            return matches[0];
        }

        private static IEnumerable<(Type, bool, bool)> Parameters(MethodInfo method) =>
            method.GetParameters().Select(p => (p.ParameterType, p.IsIn, p.IsOut));

        /// <summary>即使所有函数均已关闭，宿主仍可能持有已加载的补丁包。</summary>
        public bool HasPackage(Assembly host)
        {
            lock (mInstalled)
                return mInstalled.ContainsKey(host);
        }

        public bool Install(Type hostType, string methodName, Type[] parameterTypes = null)
            => AccessMethod(hostType, methodName, parameterTypes, true);

        public bool Uninstall(Type hostType, string methodName, Type[] parameterTypes = null)
            => AccessMethod(hostType, methodName, parameterTypes, false);

        public bool IsInstalled(Type hostType, string methodName, Type[] parameterTypes = null)
            => AccessMethod(hostType, methodName, parameterTypes, null);

        private bool AccessMethod(Type type, string name, Type[] parameterTypes, bool? enabled)
        {
            ArgumentNullException.ThrowIfNull(type);
            ArgumentException.ThrowIfNullOrEmpty(name);
            lock (mInstalled)
            {
                ObjectDisposedException.ThrowIf(mDisposed, this);
                if (!mInstalled.TryGetValue(type.Assembly, out var package))
                    return false;
                var target = package.Find(type, name, parameterTypes);
                if (target == null)
                    return false;
                bool current = package.Active.Contains(target);
                if (enabled == null)
                    return current;
                if (current == enabled)
                    return true;
                var next = new HashSet<MethodInfo>(package.Active);
                if (enabled.Value)
                    next.Add(target);
                else
                    next.Remove(target);
                package.Publish(next);
                return true;
            }
        }

        public bool Uninstall(Assembly host)
        {
            if (host == null)
                return false;
            AssemblyLoadContext context;
            lock (mInstalled)
            {
                if (!mInstalled.Remove(host, out var old))
                    return false;
                old.Publish(new HashSet<MethodInfo>());
                context = old.Context;
            }
            context.Unload();
            return true;
        }

        public void Dispose()
        {
            Assembly[] hosts;
            lock (mInstalled)
            {
                mDisposed = true;
                HostLoaded = null;
                hosts = mInstalled.Keys.ToArray();
            }
            foreach (var host in hosts)
                Uninstall(host);
        }
    }
}

namespace EngineNS
{
    partial class TtEngine
    {
        public Hotfix.TtHotfixManager HotfixManager { get; } = new();
    }
}
