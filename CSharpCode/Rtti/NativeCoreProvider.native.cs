using System;
using System.Collections;

namespace EngineNS.Rtti
{
    public partial class TtNativeCoreProvider
    {
        [NativeCallable]
        internal static unsafe int NativeCoreListGetCount(void* listHandle)
        {
            if (CoreSDK.OverrideNativeCoreListGetCount is { } callback)
                return callback(listHandle);
            var lst = ObjectFromGCHandle<IList>((IntPtr)listHandle);
            return lst?.Count ?? 0;
        }

        [NativeCallable]
        internal static unsafe void NativeCoreListAdd(void* listHandle, Support.TtAnyValue* v)
        {
            if (CoreSDK.OverrideNativeCoreListAdd is { } callback)
            {
                callback(listHandle, v);
                return;
            }
            var lst = ObjectFromGCHandle<IList>((IntPtr)listHandle);
            if (lst == null || v == null)
                return;
            lst.Add(BoxValue(ref *v));
        }

        [NativeCallable]
        internal static unsafe void NativeCoreListClear(void* listHandle)
        {
            if (CoreSDK.OverrideNativeCoreListClear is { } callback)
            {
                callback(listHandle);
                return;
            }
            var lst = ObjectFromGCHandle<IList>((IntPtr)listHandle);
            lst?.Clear();
        }

        [NativeCallable]
        internal static unsafe void NativeCoreListRemoveAt(void* listHandle, int index)
        {
            if (CoreSDK.OverrideNativeCoreListRemoveAt is { } callback)
            {
                callback(listHandle, index);
                return;
            }
            var lst = ObjectFromGCHandle<IList>((IntPtr)listHandle);
            if (lst == null || index < 0 || index >= lst.Count)
                return;
            lst.RemoveAt(index);
        }

        [NativeCallable]
        internal static unsafe void NativeCoreListGetValue(void* listHandle, int index, Support.TtAnyValue* v)
        {
            if (CoreSDK.OverrideNativeCoreListGetValue is { } callback)
            {
                callback(listHandle, index, v);
                return;
            }
            var lst = ObjectFromGCHandle<IList>((IntPtr)listHandle);
            if (lst == null || v == null || index < 0 || index >= lst.Count)
                return;
            UnboxObject(lst[index], v);
        }

        [NativeCallable]
        internal static unsafe void* NativeCoreArrayPinElementAddress(void* arrayHandle, int index)
        {
            if (CoreSDK.OverrideNativeCoreArrayPinElementAddress is { } callback)
                return callback(arrayHandle, index);
            var array = ObjectFromGCHandle<Array>((IntPtr)arrayHandle);
            if (array == null || index < 0 || index >= array.Length)
                return null;
            return System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(array, index).ToPointer();
        }

        [NativeCallable]
        internal static unsafe void* NativeCorePinGCHandle(void* objectHandle)
        {
            if (CoreSDK.OverrideNativeCorePinGCHandle is { } callback)
                return callback(objectHandle);
            if (objectHandle == null)
                return null;
            var handle = System.Runtime.InteropServices.GCHandle.FromIntPtr((IntPtr)objectHandle);
            var pinHandle = System.Runtime.InteropServices.GCHandle.Alloc(handle.Target, System.Runtime.InteropServices.GCHandleType.Pinned);
            return System.Runtime.InteropServices.GCHandle.ToIntPtr(pinHandle).ToPointer();
        }

        [NativeCallable]
        internal static unsafe void NativeCoreFreeGCHandle(void* pinnedHandle)
        {
            if (CoreSDK.OverrideNativeCoreFreeGCHandle is { } callback)
            {
                callback(pinnedHandle);
                return;
            }
            if (pinnedHandle == null)
                return;
            var handle = System.Runtime.InteropServices.GCHandle.FromIntPtr((IntPtr)pinnedHandle);
            handle.Free();
        }

        [NativeCallable]
        internal static unsafe void NativeCoreGetPropertyValue(void* hostHandle, sbyte* propName, Support.TtAnyValue* outValue)
        {
            if (CoreSDK.OverrideNativeCoreGetPropertyValue is { } callback)
            {
                callback(hostHandle, propName, outValue);
                return;
            }
            if (hostHandle == null || propName == null || outValue == null)
                return;
            var handle = System.Runtime.InteropServices.GCHandle.FromIntPtr((IntPtr)hostHandle);
            if (handle.Target == null)
                return;
            var name = MarshalPtrAnsi(propName);
            var prop = handle.Target.GetType().GetProperty(name);
            if (prop == null)
                return;
            var propValue = prop.GetValue(handle.Target);
            if (propValue == null)
                return;

            UnboxObject(propValue, outValue);
        }

        [NativeCallable]
        internal static unsafe void NativeCoreSetPropertyValue(void* hostHandle, sbyte* propName, Support.TtAnyValue* v)
        {
            if (CoreSDK.OverrideNativeCoreSetPropertyValue is { } callback)
            {
                callback(hostHandle, propName, v);
                return;
            }
            if (hostHandle == null || propName == null || v == null)
                return;
            var handle = System.Runtime.InteropServices.GCHandle.FromIntPtr((IntPtr)hostHandle);
            if (handle.Target == null)
                return;
            var name = MarshalPtrAnsi(propName);
            var prop = handle.Target.GetType().GetProperty(name);
            if (prop == null)
                return;
            var value = BoxValue(ref *v);
            prop.SetValue(handle.Target, value);
        }
    }
}
