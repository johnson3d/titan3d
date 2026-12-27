using System;
using System.IO;
using System.Runtime.InteropServices;
using EngineNS;
using EngineNS.NxRHI;
using EngineNS.Rtti;

// This test intentionally references the matching pair of built engine binaries.
// It exercises actual engine classes without starting the editor or GPU.
internal static unsafe class EngineSmoke
{
    private sealed class Effector : I_IEffector
    {
        public bool Called;
        public override void DoEffect(IEmitter emitter, IBaseParticleState* particle) => Called = true;
    }

    private static void Main(string[] args)
    {
        var path = Path.GetFullPath(args[0]);
        var dll = NativeLibrary.Load(path);
        NativeLibrary.SetDllImportResolver(typeof(CoreSDK).Assembly,
            (name, _, _) => name == CoreSDK.CoreModule ? dll : 0);
        if (!CoreSDK.IsLittleEndian() || CoreSDK.GetPixelFormatByteWidth(EPixelFormat.PXF_R8G8B8A8_UNORM) != 4)
            throw new InvalidOperationException("CoreSDK scalar ABI");
        int source = 42, target = 0;
        CoreSDK.MemoryCopy(&target, &source, sizeof(int));
        if (target != source) throw new InvalidOperationException("CoreSDK pointer ABI");

        CheckNativeCore();
        CheckImGuiCallbacks();
        CheckShaderCallback();
        using var effector = new Effector();
        effector.mCoreObject.DoEffect(default, null);
        if (!effector.Called) throw new InvalidOperationException("IEffector virtual callback");
        Console.WriteLine("Engine NativeBinder smoke test passed.");
    }

    // The existing C++ TtManagedObjectBridge::UnitTest creates a list and adds one matrix.
    public sealed class MatrixList : System.Collections.Generic.List<Matrix>
    {
        public static MatrixList Last;
        public MatrixList() => Last = this;
    }

    private static void CheckNativeCore()
    {
        const string list = "System.Collections.Generic.List<EngineNS.Matrix@EngineCore,>@Unknown";
        var service = new TtTypeDescManager.ServiceManager();
        service.Types.Add(list, new TtTypeDesc { SystemType = typeof(MatrixList) });
        service.Types.Add("EngineNS.Matrix@EngineCore", new TtTypeDesc { SystemType = typeof(Matrix) });
        service.Types.Add("EngineNS.Matrix[]@EngineCore", new TtTypeDesc { SystemType = typeof(Matrix[]) });
        var services = TtTypeDescManager.Instance.Services;
        services.Add(nameof(EngineSmoke), service);
        var bridge = new TtManagedObjectBridge();
        bridge.UnsafeCallConstructor();
        try
        {
            bridge.mCSFullName = VNameString.FromString(list);
            bridge.CreateManagedObject(null, 0, (int)GCHandleType.Normal);
            var address = bridge.GetManagedObject();
            if (address == null || GCHandle.FromIntPtr((nint)address).Target is not MatrixList)
                throw new InvalidOperationException("TypeManager create/get");
            bridge.FreeManagedObjectGCHandle();
            if (bridge.GetManagedObject() != null) throw new InvalidOperationException("TypeManager free");
            for (int i = 0; i < 2; i++)
            {
                MatrixList.Last = null;
                TtNativeCoreProvider.InitializeNativeCoreBridge();
                TtManagedObjectBridge.UnitTest();
                if (MatrixList.Last?.Count != 1) throw new InvalidOperationException("NativeCore list");
                int hits = 0;
                CoreSDK.SetNativeCoreListAddCallback((_, _) => ++hits);
                TtManagedObjectBridge.UnitTest();
                if (hits != 1 || MatrixList.Last?.Count != 0) throw new InvalidOperationException("NativeCore override");
                CoreSDK.SetNativeCoreListAddCallback(null);
                TtManagedObjectBridge.UnitTest();
                if (hits != 1 || MatrixList.Last?.Count != 0) throw new InvalidOperationException("NativeCore unregister");
                TtNativeCoreProvider.FinalCleanupNativeCoreBridge();
                MatrixList.Last = null;
                TtManagedObjectBridge.UnitTest();
                if (MatrixList.Last != null) throw new InvalidOperationException("NativeCore cleanup");
            }
        }
        finally
        {
            bridge.UnsafeCallDestructor();
            TtNativeCoreProvider.FinalCleanupNativeCoreBridge();
            services.Remove(nameof(EngineSmoke));
        }
    }

    private static void CheckImGuiCallbacks()
    {
        var context = ImGuiAPI.CreateContext(default);
        try
        {
            var io = ImGuiAPI.GetIO();
            var platform = ImGuiAPI.GetPlatformIO();
            ImGuiAPI.InstallSdlClipboardCallbacks(io);
            if (io.GetClipboardTextFn == null || io.SetClipboardTextFn == null || platform.Platform_CreateWindow != null)
                throw new InvalidOperationException("ImGui clipboard registration");
            ImGuiAPI.InstallSdlViewportCallbacks(platform);
            if (platform.Platform_CreateWindow == null || platform.Renderer_SwapBuffers == null)
                throw new InvalidOperationException("ImGui viewport registration");
            ImGuiViewport vp = default;
            platform.Platform_SetWindowSize(&vp, new Vector2(320, 240));
            var size = platform.Platform_GetWindowSize(&vp);
            if (size.X != 0 || size.Y != 0 || platform.Platform_GetWindowFocus(&vp))
                throw new InvalidOperationException("ImGui empty viewport");
        }
        finally { ImGuiAPI.DestroyContext(context); }
    }

    private static void CheckShaderCallback()
    {
        int hits = 0;
        var compiler = FShaderCompiler.CreateInstance();
        FShaderCompiler.FDelegate_FnGetShaderCodeStream callback = (name, source) =>
        {
            if (Marshal.PtrToStringUTF8((nint)name) == "着色器" && Marshal.PtrToStringUTF8((nint)source) == "src")
                ++hits;
            return null;
        };
        try
        {
            compiler.SetCallback(callback);
            GC.Collect();
            compiler.GetShaderCodeStream("着色器", "src");
            compiler.SetCallback(null);
            compiler.GetShaderCodeStream("着色器", "src");
            if (hits != 1) throw new InvalidOperationException($"Expected one shader callback, got {hits}");
        }
        finally
        {
            CoreSDK.IUnknown_Release(compiler.NativePointer.ToPointer());
            GC.KeepAlive(callback);
        }
    }
}
