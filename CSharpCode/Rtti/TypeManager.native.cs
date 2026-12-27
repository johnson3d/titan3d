using System;

namespace EngineNS.Rtti
{
    public partial class TtTypeDescManager
    {
        [NativeCallable]
        internal static unsafe void* CreateManagedObject(sbyte* name, Support.TtAnyValue* args, int count, int kind)
        {
            if (CoreSDK.OverrideCreateManagedObject is { } callback)
                return callback(name, args, count, kind);
            var className = System.Runtime.InteropServices.Marshal.PtrToStringAnsi((IntPtr)name);

            var typeDesc = TtTypeDesc.TypeOf(className);
            if (typeDesc == null)
                return (void*)0;

            object[] createArg = null;
            if (count > 0)
            {
                createArg = new object[count];
                for (int i = 0; i < count; i++)
                {
                    createArg[i] = Rtti.TtNativeCoreProvider.BoxValue(ref args[i]);
                }
            }

            var obj = CreateInstance(typeDesc, createArg);
            var gcHandle = System.Runtime.InteropServices.GCHandle.Alloc(obj, (System.Runtime.InteropServices.GCHandleType)kind);
            return System.Runtime.InteropServices.GCHandle.ToIntPtr(gcHandle).ToPointer();
        }

        [NativeCallable]
        internal static unsafe void FreeManagedObjectGCHandle(void* handle)
        {
            if (CoreSDK.OverrideFreeManagedObjectGCHandle is { } callback)
            {
                callback(handle);
                return;
            }
            TtNativeBinder.FreeHandle((nint)handle);
        }

        [NativeCallable]
        internal static unsafe void* GetManagedObjectFromGCHandle(void* handle)
        {
            if (CoreSDK.OverrideGetManagedObjectFromGCHandle is { } callback)
                return callback(handle);
            return handle;
        }
    }
}
