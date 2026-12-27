namespace EngineNS
{
    // Source compatibility for callers that replace the built-in services. The normal path
    // allocates no delegates. Explicit Set...(null) disables the slot until reinitialization.
    public unsafe partial struct CoreSDK
    {
        public delegate void* FDelegate_FCreateManagedObject(sbyte* arg0, Support.TtAnyValue* arg1, int arg2, int arg3);
        public delegate void FDelegate_FFreeManagedObjectGCHandle(void* arg0);
        public delegate void* FDelegate_FGetManagedObjectFromGCHandle(void* arg0);
        public delegate int FDelegate_FNativeCoreListGetCount(void* arg0);
        public delegate void FDelegate_FNativeCoreListAdd(void* arg0, Support.TtAnyValue* arg1);
        public delegate void FDelegate_FNativeCoreListRemoveAt(void* arg0, int arg1);
        public delegate void FDelegate_FNativeCoreListGetValue(void* arg0, int arg1, Support.TtAnyValue* arg2);
        public delegate void* FDelegate_FNativeCoreArrayPinElementAddress(void* arg0, int arg1);
        public delegate void FDelegate_FNativeCoreGetPropertyValue(void* arg0, sbyte* arg1, Support.TtAnyValue* arg2);

        internal static volatile FDelegate_FCreateManagedObject OverrideCreateManagedObject;
        internal static volatile FDelegate_FFreeManagedObjectGCHandle OverrideFreeManagedObjectGCHandle;
        internal static volatile FDelegate_FGetManagedObjectFromGCHandle OverrideGetManagedObjectFromGCHandle;
        internal static volatile FDelegate_FNativeCoreListGetCount OverrideNativeCoreListGetCount;
        internal static volatile FDelegate_FNativeCoreListAdd OverrideNativeCoreListAdd;
        internal static volatile FDelegate_FFreeManagedObjectGCHandle OverrideNativeCoreListClear;
        internal static volatile FDelegate_FNativeCoreListRemoveAt OverrideNativeCoreListRemoveAt;
        internal static volatile FDelegate_FNativeCoreListGetValue OverrideNativeCoreListGetValue;
        internal static volatile FDelegate_FNativeCoreArrayPinElementAddress OverrideNativeCoreArrayPinElementAddress;
        internal static volatile FDelegate_FGetManagedObjectFromGCHandle OverrideNativeCorePinGCHandle;
        internal static volatile FDelegate_FFreeManagedObjectGCHandle OverrideNativeCoreFreeGCHandle;
        internal static volatile FDelegate_FNativeCoreGetPropertyValue OverrideNativeCoreGetPropertyValue;
        internal static volatile FDelegate_FNativeCoreGetPropertyValue OverrideNativeCoreSetPropertyValue;

        public static void SetCreateManagedObjectFunction(FDelegate_FCreateManagedObject fn)
            => OverrideCreateManagedObject = fn ?? (static (_, _, _, _) => null);
        public static void SetFreeManagedObjectGCHandle(FDelegate_FFreeManagedObjectGCHandle fn)
            => OverrideFreeManagedObjectGCHandle = fn ?? (static (_) => {});
        public static void SetGetManagedObjectFromGCHandle(FDelegate_FGetManagedObjectFromGCHandle fn)
            => OverrideGetManagedObjectFromGCHandle = fn ?? (static (_) => null);
        public static void SetNativeCoreListGetCountCallback(FDelegate_FNativeCoreListGetCount fn)
            => OverrideNativeCoreListGetCount = fn ?? (static (_) => 0);
        public static void SetNativeCoreListAddCallback(FDelegate_FNativeCoreListAdd fn)
            => OverrideNativeCoreListAdd = fn ?? (static (_, _) => {});
        public static void SetNativeCoreListClearCallback(FDelegate_FFreeManagedObjectGCHandle fn)
            => OverrideNativeCoreListClear = fn ?? (static (_) => {});
        public static void SetNativeCoreListRemoveAtCallback(FDelegate_FNativeCoreListRemoveAt fn)
            => OverrideNativeCoreListRemoveAt = fn ?? (static (_, _) => {});
        public static void SetNativeCoreListGetValueCallback(FDelegate_FNativeCoreListGetValue fn)
            => OverrideNativeCoreListGetValue = fn ?? (static (_, _, _) => {});
        public static void SetNativeCoreArrayPinElementAddressCallback(FDelegate_FNativeCoreArrayPinElementAddress fn)
            => OverrideNativeCoreArrayPinElementAddress = fn ?? (static (_, _) => null);
        public static void SetNativeCorePinGCHandleCallback(FDelegate_FGetManagedObjectFromGCHandle fn)
            => OverrideNativeCorePinGCHandle = fn ?? (static (_) => null);
        public static void SetNativeCoreFreeGCHandleCallback(FDelegate_FFreeManagedObjectGCHandle fn)
            => OverrideNativeCoreFreeGCHandle = fn ?? (static (_) => {});
        public static void SetNativeCoreGetPropertyValueCallback(FDelegate_FNativeCoreGetPropertyValue fn)
            => OverrideNativeCoreGetPropertyValue = fn ?? (static (_, _, _) => {});
        public static void SetNativeCoreSetPropertyValueCallback(FDelegate_FNativeCoreGetPropertyValue fn)
            => OverrideNativeCoreSetPropertyValue = fn ?? (static (_, _, _) => {});

        internal static void ResetNativeCoreOverrides()
        {
            OverrideNativeCoreListGetCount = null;
            OverrideNativeCoreListAdd = null;
            OverrideNativeCoreListClear = null;
            OverrideNativeCoreListRemoveAt = null;
            OverrideNativeCoreListGetValue = null;
            OverrideNativeCoreArrayPinElementAddress = null;
            OverrideNativeCorePinGCHandle = null;
            OverrideNativeCoreFreeGCHandle = null;
            OverrideNativeCoreGetPropertyValue = null;
            OverrideNativeCoreSetPropertyValue = null;
        }
    }
}
