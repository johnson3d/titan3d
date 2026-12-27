using System;
using System.Runtime.InteropServices;
using EngineNS;

namespace EngineNS.Profiler
{
    // The standalone probe captures callback errors without loading the engine.
    internal static class Log
    {
        internal static void WriteException(Exception error) => Console.Error.WriteLine(error);
    }
}

namespace EngineNS.Rtti
{
    // Generated Debug wrappers alias SuppressGC to the engine's no-op attribute.
    public sealed class TtDummyAttribute : Attribute { }
}

namespace EngineNS
{
    public interface IPtrType { IntPtr NativePointer { get; set; } }
    public class AuxPtrType<T> { public T mCoreObject; }
    public unsafe struct FRttiStruct { public FRttiStruct(void* value) { } }
    public static class CoreSDK { public const string CoreModule = "Probe.dll"; }
}

sealed class Derived : I_Visitor
{
    public override int Evaluate(int value) => value + 17;
}

static unsafe class Program
{
    static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("NativeBinder check failed");
    }

    static void Attach(Probe p, int offset)
    {
        p.Action = n => n + offset;
    }

    sealed class TestMarshaler : ICustomMarshaler
    {
        public int Allocations, Releases;
        public IntPtr MarshalManagedToNative(object value)
        {
            Allocations++;
            return Marshal.StringToCoTaskMemUTF8("custom-" + value);
        }
        public void CleanUpNativeData(IntPtr pointer)
        {
            Releases++;
            Marshal.FreeCoTaskMem(pointer);
        }
        public void CleanUpManagedData(object value) => throw new NotSupportedException();
        public object MarshalNativeToManaged(IntPtr pointer) => throw new NotSupportedException();
        public int GetNativeDataSize() => -1;
    }

    static void CheckStrings()
    {
        Check(Probe.Utf8Length("胶水") == 6 && Probe.Utf8Length(null) == -1 && Probe.Utf8Length("") == 0);
        Check(Probe.Utf8Pair("first", "second"));
        // UTF-16 length alone cannot distinguish the two sides of the byte boundary.
        foreach (var text in new[] { "", new string('胶', 85), new string('胶', 85) + "a",
                                    new string('胶', 86), new string('a', 251) + "🌏", new string('a', 252) + "🌏" })
        {
            using var buffer = new TtNativeBinder.Utf8(text);
            var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
            Check(buffer.UsesInlineBuffer == (bytes < TtNativeBinder.Utf8.InlineCapacity));
            var pointer = buffer.Pointer;
            GC.Collect();
            Check(pointer == buffer.Pointer && pointer[bytes] == 0);
            Check(Marshal.PtrToStringUTF8((nint)pointer) == text);
            Check(Probe.Utf8Length(text) == bytes);
        }
        foreach (int length in new[] { 255, 256, 257, 1024, 65536 })
        {
            Check(Probe.Utf8Length(new string('X', length)) == length);
            var text = new string('胶', length) + "🌏";
            Check(Probe.Utf8Length(text) == 3 * length + 4);
            using var buffer = new TtNativeBinder.Utf8(text);
            Check(Marshal.PtrToStringUTF8((nint)buffer.Pointer) == text);
        }

        var custom = new TestMarshaler();
        using (var empty = new TtNativeBinder.Utf8(null, custom))
            Check(empty.Pointer == null);
        using (var buffer = new TtNativeBinder.Utf8("value", custom))
            Check(!buffer.UsesInlineBuffer && Marshal.PtrToStringUTF8((nint)buffer.Pointer) == "custom-value");
        Check(custom.Allocations == 1 && custom.Releases == 1);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference RetainThroughNative(out nint retained)
    {
        var target = new object();
        var handle = TtNativeBinder.CreateHandle(target);
        retained = (nint)Probe.RetainManaged((void*)handle);
        Check(retained != 0 && retained != handle && ReferenceEquals(target, TtNativeBinder.GetTarget<object>(retained)));
        Probe.ReleaseManaged((void*)handle);
        return new WeakReference(target);
    }

    static void CheckHandleExports()
    {
        Check(Probe.RetainManaged(null) == null);
        Probe.ReleaseManaged(null);
        var weak = RetainThroughNative(out var retained);
        GC.Collect();
        Check(weak.IsAlive);
        Probe.ReleaseManaged((void*)retained);
        GC.Collect();
        Check(!weak.IsAlive);
    }

    static void CheckNativeCallbacks()
    {
        var a = Probe.CreateInstance(0);
        var b = Probe.CreateInstance(0);
        try
        {
            Check(a.Plain == null && a.Action == null);
            a.SelectNative(1);
            b.SelectNative(2);
            var first = a.Plain;
            Check(ReferenceEquals(first, a.Plain));
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
                Check(ReferenceEquals(first, a.Plain));
            Check(GC.GetAllocatedBytesForCurrentThread() == before);
            var second = b.Plain;
            Check(first(10) == 11 && second(10) == 12 && a.Action(10) == 11);
            a.Plain = second;
            Check(!a.SameAddress() && a.Plain(10) == 12);
            a.Plain = first;
            Check(a.SameAddress());
            a.Wrapped(b, 42);
            Check(b.Value == 42);
            Check(a.CheckOpaque((void*)1, true) && !a.CheckOpaque(null, true) && !a.CheckOpaque((void*)1, false));
            a.Action = n => n * 4;
            Check(a.Action(10) == 40);
            a.Action = null;
            Check(a.Action(10) == 11);
            Probe.FDelegate_Plain managed = static value => value * 3;
            a.Plain = managed;
            Check(a.Plain(10) == 30);
            a.Plain = null;
            GC.KeepAlive(managed);
            Check(a.Plain == null && first(10) == 11);
        }
        finally { a.Dispose(); b.Dispose(); }
    }

    static void Main()
    {
        var dll = NativeLibrary.Load(System.IO.Path.Combine(AppContext.BaseDirectory, CoreSDK.CoreModule));
        var bind = (delegate* unmanaged[Cdecl]<ulong, uint, uint, uint, void*, void**, int>)
            NativeLibrary.GetExport(dll, "Titan_BindApi");
        void* invalid = null;
        TtNativeBinder.ManagedApi reverse = default;
        Check(bind(0, (uint)sizeof(void*), (uint)sizeof(TtNativeBinder.NativeApi),
            (uint)sizeof(TtNativeBinder.ManagedApi), &reverse, &invalid) == -1 && invalid == null);
        Check(Probe.Add(4, 8) == 12 && Probe.Add(4) == 5 && Probe.Invert(false) && !Probe.Invert(true));
        CheckStrings();
        var pair = Probe.MakePair(31, 42);
        Check(pair.X == 31 && pair.Y == 42);
        Check(Probe.CallManaged(12) == 24);
        Check(Probe.CheckManagedVector());
        CheckHandleExports();
        CheckNativeCallbacks();
        Probe.SetTransform(n => n * 3);
        Check(Probe.Invoke(9) == 27);
        Probe.SetTransform(n => n + 2);
        Check(Probe.Invoke(9) == 11);
        var stderr = Console.Error;
        var log = new System.IO.StringWriter();
        Console.SetError(log);
        try
        {
            Probe.SetTransform(_ => throw new InvalidOperationException("callback exception test"));
            Check(Probe.Invoke(9) == 0 && log.ToString().Contains("callback exception test"));
        }
        finally { Console.SetError(stderr); }
        Probe.SetTransform(null);
        Check(Probe.Invoke(9) == -1);
        var a = Probe.CreateInstance(3);
        var b = Probe.CreateInstance(5);
        Check(a.Value == 3 && b.Value == 5);
        a.Value = 99;
        Check(a.Value == 99);
        Attach(a, 15);
        Attach(b, 25);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Check(a.Run(7) == 22 && b.Run(7) == 32 && a.Action(9) == 24);
        a.Action = n => { a.Action = null; return n; };
        Check(a.Run(8) == 8 && a.Run(8) == -1 && a.Action == null);
        a.Dispose();
        b.Dispose();
        var proxy = new Derived();
        Check(proxy.mCoreObject.Evaluate(2) == 19);
        proxy.mCoreObject.Release();
        GC.KeepAlive(proxy);
        Console.WriteLine("NativeBinder round trip passed.");
    }
}
