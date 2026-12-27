# Titan NativeBinder 双向绑定实施计划

## 兼容目标

保留手写 C# 的调用、构造、属性、继承、委托及注销方式。允许修改生成代码和引擎内部的 C++ 回调上下文。生成器分别针对各目标平台构建，原生库与托管程序集必须成对发布。

## 实施顺序与验收

1. 在 CppWeavingTools 收集 ABI 描述，按稳定次序生成分类型函数表、注册函数和唯一入口 Titan_BindApi。保留旧后端供对照，测试签名错配必须在首次调用前失败。
2. 迁移方法、字段、构造、析构、RTTI 和 Cast，显式处理字符串、布尔值、指针包装及结构体。用现有工程检查调用点兼容，并核查原生导出。
3. 生成反向静态入口、全局回调槽及实例上下文，验证多实例、闭包、替换、空值注销、GC 和异常。没有上下文的外部 ABI 允许保留委托桥接。
4. 支持 C# 声明驱动的 ManagedApi 和 SV_CSImplement 代理，验证 C++ 调用 C# 及虚函数分发。对 Windows x64、Android arm64 和 macOS arm64 分别跑构建、启动及退出测试，再比较同一配置下的体积、符号及调用耗时。

## 发布条件

每次更改 ABI 都重新生成两端。任何平台未通过整库验证时保留旧后端。不得通过禁用校验、吞掉绑定错误或永久持有回调掩盖兼容性问题。

## 生成与使用

默认后端为 `FunctionPointer`。沿用 `GenGlueCode.bat` 或项目的代码生成目标。在 `codegen/<Platform>/NativeBinder` 下可以查看以下文件。

| 文件 | 用途 |
| --- | --- |
| TitanBinder.cpp2cs.cpp | 汇集本模块内的类型表，导出 Titan_BindApi |
| TitanBinder.cpp2cs.cs | 绑定入口、类型表指针、托管函数表和与签名对应的回调 |
| TitanManaged.h | 提供给 C++ 的托管函数声明和内联调用包装 |
| BinderManifest.json | 对照两端声明、布局、字段偏移、枚举宽度和槽位顺序 |

用 `CppWeavingTools` 的 `BindingBackend=PInvoke` 参数或仅对当前构建进程设置 `TITAN_BINDING_BACKEND=PInvoke` 可做旧后端对照。切换后应显式重跑生成器并重编两端，避免复用增量构建的旧输出。旧后端仍用 P/Invoke 调用原生函数，不提供虚函数代理。存在 `NativeCallable` 声明时，两个后端都会生成托管函数表。首次使用前调用 `TtNativeBinder.EnsureBound()` 可显式触发表的安装。

生成器按完整类型名和重载限定名做序数排序。双方校验目标平台对应的清单指纹、指针宽度及表大小。DLL/SO 在托管绑定存续期间必须保持加载。首次绑定时 C++ 复制 ManagedApi，拒绝同一模块被不同的托管表覆盖。当前不支持将该表所在的程序集卸载后再热绑定。

### 手写运行时与字符串生命周期

在 `CSharpCode/Base/TtNativeBinder.cs` 中维护 UTF-8 缓冲区、异常上报和回调句柄。它与生成的绑定表组成同一个分部类。修改这些策略只需重编托管工程。业务代码继续传入 `string`，生成的封装按以下方式使用指针。

```csharp
using var text = new TtNativeBinder.Utf8(value);
NativeCall(text.Pointer);
```

普通字符串优先使用 `Utf8` 自带的 256 字节栈缓冲区，其中 1 字节留给结束符。最多 85 个 UTF-16 代码单元一定能放下，86 至 255 个先计算实际 UTF-8 字节数。超过 255 字节才调用 `Marshal.StringToCoTaskMemUTF8` 和 `Marshal.FreeCoTaskMem`。`null` 对应空指针，空字符串对应只有结束符的缓冲区。显式指定的 `ICustomMarshaler` 负责自己的分配和清理。

缓冲区属于调用处的 `ref struct` 局部变量。不要在构造函数里用 `stackalloc` 后把指针传出去，构造函数返回后那块内存就失效了。请用 `using var` 保持变量存活，避免复制，原生端要长期持有内容时须复制字符串。

若改用内存池，在 `Utf8` 的构造函数和 `Dispose` 中配对租借与归还，容量按 UTF-8 字节数加一个结束符计算。多参数、回调重入和并发调用需要各自独立且地址稳定的缓冲区。

### 从 C# 定义供 C++ 调用的方法

在 CSharpCode 目录下新增以 `.native.cs` 结尾的文件。引擎工程自动收集这类文件。CppWeavingTools 在原生生成阶段用 Roslyn 读取声明，C++ 编译前即可获得头文件。非标准源码目录可通过 `ManagedSources=<dir>` 指定。

```csharp
namespace EngineNS;

public static class MathBridge
{
    [NativeCallable("Twice")]
    public static int Multiply(int value) => 2 * value;
}
```

```cpp
#include "TitanManaged.h"

// 在第一次成功绑定后调用
if (TitanManaged::TryGet())
{
    int result = TitanManaged::Twice(21);
}
```

在使用回调的 `.cpp` 中直接包含 `"TitanManaged.h"`。Windows 的 MSBuild 和 Android、Mac 的 CMake 工程都把当前平台的 NativeBinder 目录加入了头文件搜索路径。VS 中可用 Ctrl+, 搜索文件名或按 F12 跳到定义。避免在预编译头或生成器扫描的头文件里引入它，首次生成时该文件可能还不存在。绑定完成前调用内联包装会触发 `std::abort()`，初始化阶段先用 `TryGet()` 判断。

方法必须是顶层非泛型类型的 public 或 internal 静态非泛型方法。接口名在模块内唯一，重载需使用不同别名。支持 C# 内置固定宽度整数、nint、nuint、float、double、bool、原生指针、EngineNS.Vector2 以及 void 返回。bool 过边界时编码成单字节。结构体指针按 `void*` 传递，生成的 C# 入口恢复声明类型。类型名须能从 `EngineNS` 命名空间解析，建议使用全名。Vector2 按值传递，C++ 对应 `TitanManaged::Float2`，由两个连续的 float 组成。第三方回调的参数或返回类型不同时，在 C++ 端按实际函数签名做转换。

不要在条件编译块里放平台各异的 NativeCallable 声明。请在方法体内部做条件编译。需要字符串时自行约定 UTF-8 指针长度和所有权。生成入口捕获托管异常并报告，返回值回退到默认值。调用方需自行定义错误码语义。

### 固定服务

- [NativeCoreProvider.native.cs](../CSharpCode/Rtti/NativeCoreProvider.native.cs) 提供 10 个列表、数组、句柄和属性操作。[CsBinder.cpp](../NativeCode/Base/csharp/CsBinder.cpp) 在初始化时发布函数表，清理时停止接受新调用。已取得表的调用可以继续完成。销毁托管运行时前仍需等使用方结束。
- [TypeManager.native.cs](../CSharpCode/Rtti/TypeManager.native.cs) 提供创建托管对象、查找和释放句柄的 3 个入口。它们独立于 NativeCore 的启停，允许清理期间释放已有句柄。
- [CoreSDK.Callbacks.cs](../CSharpCode/Rtti/CoreSDK.Callbacks.cs) 保留原有 13 个 C# 设置方法和委托类型。默认实现无需创建或注册委托。显式设置后只在托管侧替换对应服务，传 null 禁用该项。初始化和清理 NativeCore 时会清除该组 10 项的覆盖。原先的 C++ 设置方法已移除。
- [DockWindowSDL.native.cs](../CSharpCode/Bricks/WindowSDL/DockWindowSDL.native.cs) 提供 21 个 SDL 回调。每个 ImGui 上下文单独安装两个剪贴板回调。启用多视口时再一次性安装 14 个平台回调和 5 个渲染回调。业务显式替换的剪贴板委托仍通过原属性传入。

### 回调与生命周期

句柄入口由 [TtNativeBinder.native.cs](../CSharpCode/Base/TtNativeBinder.native.cs) 的两个 `[NativeCallable]` 声明生成。C++ 通过 `TitanManaged::RetainHandle(handle)` 获取指向同一对象的新强句柄，原句柄仍由原持有者管理。空句柄或目标已被回收的弱句柄返回 0。每个非零新句柄都要由接收方释放一次，C++ 用 `TitanManaged::ReleaseHandle(handle)`，托管侧读回委托用 `TakeTarget<T>`。

实例回调读回时在 `Acquire()` 保护范围内调用 `RetainHandle`。注销或替换回调后，最后一个持有者销毁注册对象时才调用 `ReleaseHandle`。原生代理在析构时释放自己的弱句柄。三个调用点共用首次绑定时安装的反向函数表。

- 现有单委托静态 Set 方法保留原始 C# 委托类型。生成器按注册位置持有委托、生成 UnmanagedCallersOnly 静态入口，传 null 时注销。
- 引擎实例方法或字段可通过 `SV_ManagedContext = 原生槽位名` 绑定 `TitanBinding::ManagedCallback<签名>`。调用时以 Acquire 持有当前注册，在最后一次调用返回后释放旧句柄。IActionDraw 保留原有 Arg 语义。
- FShaderCompiler 使用 `SV_WeakCallback`。TtHLSLCompiler 的现有字段持有委托，弱句柄防止编译器与委托形成永久引用环。直接使用该接口时需要持有委托直到注销。
- SV_CSImplement 生成原生派生类和静态桥接入口。托管包装类拥有原生对象，原生对象保存弱句柄，C++ 持有额外引用时仍需要应用保持托管实现对象存活。
- 读取原生函数指针时，属性仍返回原有委托类型，空指针返回 null。生成的 `Invoke` 通过 `delegate* unmanaged[Cdecl]` 调用原地址，无需 `Marshal.GetDelegateForFunctionPointer`。原生代码的所有者要保证函数地址在调用期间有效。
- `NativeCallback<T>` 为每个委托类型缓存最近一个原生地址对应的委托。工厂使用 `static` lambda，未命中时才创建保存只读地址的对象和委托。地址切换不会改变先前取出的委托。将单个原生包装委托写回普通指针字段时直接复用原地址。
- 向不带上下文的外部 ABI 传入普通 C# 委托仍需 `Marshal.GetFunctionPointerForDelegate`。`GC.KeepAlive` 仅保证本次调用的生存期，原生长期保存时由业务持有委托直到注销。
- 只有明确标注 SV_SuppressGC 的短函数和简单标量字段在非 DEBUG 构建中跳过 GC 切换。禁止给可能回调托管代码、阻塞、获取锁或执行长任务的函数使用该标记。

## 可重复验证

在 x64 Visual Studio Developer PowerShell 中从仓库根目录运行下列命令。完整引擎烟雾测试使用已配套编译的 `binaries/release/Core.Window.dll` 和 `binaries/net10.0/Engine.Window.dll`。

```powershell
dotnet test Tests/Titan.Tests.CppWeaving/Titan.Tests.CppWeaving.csproj -c Release
cmake -P BuildScript/cmake/tests/titan_cmake_tests.cmake
./Tests/NativeBinder/Run.ps1
./Tests/NativeBinder/Run.ps1 -TestEngine
dumpbin /exports binaries/release/Core.Window.dll
```

独立测试生成并编译一个最小 DLL，覆盖版本拒绝、重载、布尔值、UTF-8、结构体返回、异常隔离、强制 GC、回调内注销、C# 主动导出和虚函数代理。原生回调测试覆盖地址切换、写回、空值、不透明指针和缓存预热后连续读取的托管分配。引擎烟雾测试直接调用完整二进制中的 CoreSDK、NativeCore、FShaderCompiler 和 IEffector，不启动编辑器或 GPU。

### Windows x64 Release 实测

使用同一仓库的两个生成后端、MSVC v145 和 .NET 10.0.405。比较的是原生 DLL 文件大小，未包含 PDB。

| 指标 | PInvoke | FunctionPointer |
| --- | ---: | ---: |
| DLL 字节数 | 13,346,304 | 13,033,472 |
| 总导出数 | 6,444 | 162 |
| TSDK_* 导出数 | 6,283 | 0 |
| NativeBinder 的 DllImport 声明数 | 6,143 | 1 |

原生 DLL 减少 312,832 字节，约 2.34%。其余 161 个原生导出保留。逐文件对比了 9,411 条已有 public、protected 和 internal 声明，未发现差异。调用开销仅在本机用 GetPixelFormatByteWidth 做了短函数抽测，不能据此推断引擎整体性能。Android、macOS 的 ABI、符号可见性和体积仍需目标平台构建验证。
