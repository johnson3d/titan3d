#pragma once
#include <cstdint>
#include <cstring>
#define VNEW new
namespace EngineNS {
    struct FRttiStruct {};
    template<class T, class R> R VReturnValueMarshal(T value)
    {
        static_assert(sizeof(T) == sizeof(R));
        R result;
        std::memcpy(&result, &value, sizeof(R));
        return result;
    }
    template<class T> T VGetTypeDefault() { return T(); }
}
template<class T> EngineNS::FRttiStruct* GetClassObject() { return nullptr; }
