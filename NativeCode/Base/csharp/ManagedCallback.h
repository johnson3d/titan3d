#pragma once
#include <cstdint>
#include <memory>
#include <atomic>

namespace TitanBinding
{
    // A call pins the registration until it returns, even if a callback
    // unregisters itself or another thread releases the owner's slot.
    template<typename Signature> class ManagedCallback;

    template<typename R, typename... Args>
    class ManagedCallback<R(Args...)>
    {
    public:
        using Function = R (*)(intptr_t, Args...);
        using Release = void (*)(intptr_t);

        struct Registration
        {
            intptr_t context;
            Function invoke;
            Release release;
            Registration(intptr_t h, Function fn, Release cleanup)
                : context(h), invoke(fn), release(cleanup) {}
            Registration(const Registration&) = delete;
            ~Registration() { release(context); }
            R operator()(Args... args) const { return invoke(context, args...); }
        };

        std::shared_ptr<Registration> Acquire() const
        {
#if defined(__cpp_lib_atomic_shared_ptr)
            return current.load();
#else
            return std::atomic_load(&current);
#endif
        }

        void Set(intptr_t h = 0, Function fn = nullptr, Release cleanup = nullptr)
        {
            std::shared_ptr<Registration> next;
            if (fn) next = std::make_shared<Registration>(h, fn, cleanup);
#if defined(__cpp_lib_atomic_shared_ptr)
            current.store(std::move(next));
#else
            std::atomic_store(&current, std::move(next));
#endif
        }
    private:
#if defined(__cpp_lib_atomic_shared_ptr)
        std::atomic<std::shared_ptr<Registration>> current;
#else
        std::shared_ptr<Registration> current;
#endif
    };
}
