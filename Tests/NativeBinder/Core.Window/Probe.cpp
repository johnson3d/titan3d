#include "pch.h"
#include "Probe.h"
#include "TitanManaged.h"

int EngineNS::Probe::CallManaged(int value)
{
    return TitanManaged::Twice(value);
}
bool EngineNS::Probe::CheckManagedVector()
{
    Pair delta{3, -7};
    auto a = TitanManaged::Offset(&delta, {1.25f, -2.5f}, true);
    auto b = TitanManaged::Offset(&delta, {1.25f, -2.5f}, false);
    return a.x == 0.5f && a.y == -5.75f && b.x == 4.25f && b.y == -9.5f;
}
void* EngineNS::Probe::RetainManaged(void* handle)
{
    return reinterpret_cast<void*>(TitanManaged::RetainHandle(reinterpret_cast<intptr_t>(handle)));
}
void EngineNS::Probe::ReleaseManaged(void* handle)
{
    TitanManaged::ReleaseHandle(reinterpret_cast<intptr_t>(handle));
}
