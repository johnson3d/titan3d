namespace EngineNS
{
    internal static unsafe partial class TtNativeBinder
    {
        // The caller owns the new strong handle. A dead weak reference cannot be retained.
        [NativeCallable("RetainHandle")]
        internal static nint Retain(nint handle)
        {
            var target = handle == 0 ? null : GetTarget<object>(handle);
            return target == null ? 0 : CreateHandle(target);
        }

        [NativeCallable("ReleaseHandle")]
        internal static void Release(nint handle) => FreeHandle(handle);
    }
}
