#pragma once
#include "../../../NativeCode/Base/csharp/ManagedCallback.h"
#ifdef __REF_CLANG__
#define TR_CLASS(...) __attribute__((annotate(#__VA_ARGS__)))
#else
#define TR_CLASS(...)
#endif
#define TR_FUNCTION TR_CLASS
#define TR_MEMBER TR_CLASS
#define TR_CALLBACK TR_CLASS

namespace EngineNS
{
    struct Opaque;
    struct TR_CLASS(SV_LayoutStruct = 4) Pair
    {
        int X;
        int Y;
    };

    TR_CALLBACK(SV_CallConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)
    typedef int (*Transform)(int value);
    class TR_CLASS(SV_Dispose = delete self) Probe
    {
        inline static Transform transform = nullptr;
    public:
        Probe(int start) : Value(start) {}
        int Value;
        static Pair MakePair(int x, int y) { return {x, y}; }
        static int Add(int a, int b) { return a + b; }
        static int Add(int a) { return a + 1; }
        static bool Invert(bool b) { return !b; }
        static int Utf8Length(const char* str)
        {
            if (!str) return -1;
            int n = 0;
            while (str[n]) ++n;
            return n;
        }
        static bool Utf8Pair(const char* first, const char* second)
        {
            return first && second && std::strcmp(first, "first") == 0 &&
                std::strcmp(second, "second") == 0;
        }
        static void SetTransform(Transform callback) { transform = callback; }
        static int Invoke(int value) { return transform ? transform(value) : -1; }

        TR_MEMBER(SV_NoBind)
        TitanBinding::ManagedCallback<int(int)> ManagedAction;
        TR_MEMBER(SV_ManagedContext = ManagedAction)
        int (*Action)(int arg) = nullptr;
        int (*Plain)(int arg) = nullptr;
        bool (*CheckOpaque)(Opaque*, bool) = nullptr;
        void (*Wrapped)(Probe*, int) = nullptr;

        void SelectNative(int offset)
        {
            if (offset == 1)
                Plain = [](int value) { return value + 1; };
            else
                Plain = [](int value) { return value + 2; };
            Action = Plain;
            CheckOpaque = [](Opaque* p, bool value) { return p != nullptr && value; };
            Wrapped = [](Probe* self, int value) { self->Value = value; };
        }
        bool SameAddress() { return Plain == Action; }

        int Run(int value)
        {
            auto fn = ManagedAction.Acquire();
            return fn ? (*fn)(value) : -1;
        }
        static int CallManaged(int value);
        static bool CheckManagedVector();
        static void* RetainManaged(void* handle);
        static void ReleaseManaged(void* handle);
    };
    class TR_CLASS(SV_CSImplement=true) Visitor
    {
    public:
        virtual ~Visitor() = default;
        TR_FUNCTION(SV_CSImplement=true)
        virtual int Evaluate(int value) = 0;
        void Release() { delete this; }
    };
}
