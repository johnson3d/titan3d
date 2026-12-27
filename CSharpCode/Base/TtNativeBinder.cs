using System;
using System.Runtime.InteropServices;
using System.Text;

namespace EngineNS
{
    // The generated part supplies the ABI tables, binding entry and typed thunks.
    internal static unsafe partial class TtNativeBinder
    {
        // A native pointer read from a field must stay bound to that particular address.
        // Cache one immutable delegate per signature, without retaining every address ever seen.
        internal abstract class NativeCallback<T> where T : Delegate
        {
            protected readonly nint Address;
            protected NativeCallback(nint address) => Address = address;

            private static T last;

            internal static T FromPointer(nint address, Func<nint, T> create)
            {
                if (address == 0)
                    return null;
                var cached = System.Threading.Volatile.Read(ref last);
                if (cached?.Target is NativeCallback<T> target && target.Address == address)
                    return cached;
                var callback = create(address);
                System.Threading.Volatile.Write(ref last, callback);
                return callback;
            }

            internal static nint ToPointer(T callback)
            {
                if (callback == null)
                    return 0;
                // Writing a native delegate back must preserve the original pointer.
                if (callback.HasSingleTarget && callback.Target is NativeCallback<T> target)
                    return target.Address;
                return Marshal.GetFunctionPointerForDelegate(callback);
            }
        }

        // Each argument owns its buffer until the native call returns. Do not copy
        // the owner or keep Pointer after Dispose, including across callbacks.
        internal ref struct Utf8
        {
            // The buffer belongs to the caller's stack frame. A stackalloc inside
            // the constructor would expire as soon as the constructor returned.
            internal const int InlineCapacity = 256;
            private fixed byte buffer[InlineCapacity];
            internal bool UsesInlineBuffer { readonly get; private set; }
            private byte* allocation;
            private readonly ICustomMarshaler custom;

            internal readonly byte* Pointer
            {
                get
                {
                    if (!UsesInlineBuffer)
                        return allocation;
                    fixed (byte* bytes = buffer)
                        return bytes;
                }
            }

            internal Utf8(string value, ICustomMarshaler custom = null)
            {
                this.custom = custom;
                UsesInlineBuffer = false;
                allocation = null;
                if (value == null)
                    return;
                if (custom != null)
                {
                    allocation = (byte*)custom.MarshalManagedToNative(value);
                    return;
                }

                // Each UTF-16 code unit needs 1..3 UTF-8 bytes. Only count in
                // the ambiguous range, avoiding a partial encode and a retry.
                const int payload = InlineCapacity - 1;
                if (value.Length <= payload / 3 ||
                    (value.Length <= payload && Encoding.UTF8.GetByteCount(value) <= payload))
                {
                    fixed (byte* bytes = buffer)
                    {
                        int written = Encoding.UTF8.GetBytes(value, new Span<byte>(bytes, payload));
                        bytes[written] = 0;
                        UsesInlineBuffer = true;
                        return;
                    }
                }
                allocation = (byte*)Marshal.StringToCoTaskMemUTF8(value);
            }

            public void Dispose()
            {
                UsesInlineBuffer = false;
                var address = (nint)allocation;
                if (address == 0)
                    return;

                allocation = null;
                if (custom == null)
                    Marshal.FreeCoTaskMem(address);
                else
                    custom.CleanUpNativeData(address);
            }
        }

        internal static void Report(Exception error)
        {
            try 
            { 
                EngineNS.Profiler.Log.WriteException(error);
            }
            catch { /* Reporting must never unwind through a native stack. */ }
        }

        internal static nint CreateHandle(object target, GCHandleType kind = GCHandleType.Normal)
            => GCHandle.ToIntPtr(GCHandle.Alloc(target, kind));

        internal static T GetTarget<T>(nint handle) where T : class
            => GCHandle.FromIntPtr(handle).Target as T;

        internal static void FreeHandle(nint handle)
        {
            if (handle != 0)
                GCHandle.FromIntPtr(handle).Free();
        }

        // Read callbacks return a temporary strong reference, never the original handle.
        internal static T TakeTarget<T>(nint handle) where T : class
        {
            try { return GetTarget<T>(handle); }
            finally { FreeHandle(handle); }
        }
    }
}
