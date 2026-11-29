# Linear Algebra（SM6.10）用法

本文说明在本引擎里使用 **D3D12 Linear Algebra**（`D3D12_FEATURE_LINEAR_ALGEBRA_SUPPORT`，feature 77）的完整链路：能力前置、引擎配置、shader 编写规则、数据读写与回读校验、排障清单。

一句话定位：**本引擎矩阵能力的正式名称是 Linear Algebra（`dx::linalg`，SM6.10 + feature 77）；CoopVec / Cooperative Vector 是已被取代的旧实验接口，仓库里不再用这个名字**。旧接口只能做"每个线程一个向量乘一个 thread 作用域矩阵"（走普通 ALU 的点积）；Linear Algebra 在此基础上补上了 **`MatrixScope::Wave` 的矩阵-矩阵乘**，这一步才真正落到硬件矩阵单元（NVIDIA Tensor Core / Intel XMX / AMD matrix core）。新代码一律写 `dx::linalg`，命名一律用 LinearAlgebra / LinAlg（`DX12LinAlg.*`、`EnableLinearAlgebra`、`TT_LINALG`）。

参考实现（本仓库里唯一一份，且是可判定的正确性测试）：

| 角色 | 路径 |
|---|---|
| HLSL | [enginecontent/Shaders/ShadingEnv/Post/LinalgProbe.compute](../../enginecontent/Shaders/ShadingEnv/Post/LinalgProbe.compute) |
| C# 节点 | [CSharpCode/Grapics/Pipeline/Common/Post/LinalgProbeNode.cs](../../CSharpCode/Grapics/Pipeline/Common/Post/LinalgProbeNode.cs) |
| 教程场景 | `content/tutorials/coop_vector/coop_vector.scene` + `coopvect.rpolicy` |
| linalg 头 | [enginecontent/Shaders/Inc/dx/linalg.h](../../enginecontent/Shaders/Inc/dx/linalg.h) |

---

## 1. 能力前置（缺一不可）

Linear Algebra 是 **preview** 特性，四层门槛任何一层不满足都只能停在 SM6.9 / NOT_SUPPORTED：

| # | 条件 | 本引擎的落点 |
|---|---|---|
| 1 | **Windows 开发者模式打开** | 未开时 preview core 直接拒绝加载 |
| 2 | **Agility SDK preview core（版本 ≥ 请求的 SDKVersion）放在 exe 旁边** | 默认 `binaries/net10.0/3rd/native/dx12sdk/D3D12Core.dll`，要求 **722** |
| 3 | **进程绑定到该 core**（`ID3D12SDKConfiguration::SetSDKVersion`） | [DX12LinAlg.cpp](../../NativeCode/NextRHI/Dx12/DX12LinAlg.cpp) 的 `NxApplyDx12SdkRedirect` |
| 4 | **开启 experimental shader models**（`D3D12EnableExperimentalFeatures(D3D12ExperimentalShaderModels)`） | 同上，顺序固定 devmode → precheck → SetSDKVersion → EnableExperimentalFeatures |

几个必须知道的硬约束（都是实测踩出来的）：

- **路径必须是相对 exe 的**，且以 `\` 结尾。传绝对路径时 `SetSDKVersion` 会返回 `S_OK`，随后 `D3D12CreateDevice` 永久失败（`0x887E0003`），且**不会**回退 inbox core。C# 侧的 `TtGfxDeviceConfig.LinearAlgebraSdkPath` 会被 `ToExeRelativeSdkPath` 统一转换。
- **必须在创建任何 D3D12 device 之前调用**，且参数列表要稳定：用不同列表重复调用会让已建 device 全部 `DEVICE_REMOVED`。绑定是进程级、一次性、不可回退的（`SetSDKVersion` 没有反操作），所以引擎对"已经用别的参数绑定过"的第二次请求直接拒绝（`LA_REDIRECT_ALREADY_APPLIED`）。
- 只绑定 core 但**不开** experimental shader models 时，feature 77 仍返回 NOT_SUPPORTED、`CheckFeatureSupport(SHADER_MODEL)` 停在 6.9，后面的 PSO 必然失败。
- 硬件 tier 由 `D3D12_FEATURE_DATA_LINEAR_ALGEBRA_SUPPORT`（feature 77，单字段 struct，少了 `NodeIndex`）查询，tier 值 `0x10` = `TIER_1_0`。**struct 尺寸/字段必须和 preview 头一致**，否则 `CheckFeatureSupport` 返回 `DEVICE_CHECKFEATURESUPPORT_MISMATCHED_DATA_SIZE`。
- 本引擎**不做隐式降级**：`EnableLinearAlgebra` 为真但任一层不满足（非 DX12 / 未开开发者模式 / core 缺失或过旧 / 硬件 tier 不支持）时，GpuSystem / GpuDevice 创建直接失败并打 Error 日志。

启动后检查这几行日志（`[LinAlg]` / `[DX12]` 前缀）：

```
[LinAlg] precheck: "...\3rd\native\dx12sdk\D3D12Core.dll" -> D3D12SDKVersion = 722
[LinAlg] D3D12 core bound: requested=722 actual=722 path="3rd\native\dx12sdk\"
[LinAlg] experimental shader models enabled (SM6.10 + feature 77 usable)
[DX12] LinearAlgebra(feature 77): hr=0x00000000 tier=0x10
```

---

## 2. 配置

**项目级开关**：`content/config/graphics.jscfg`

```json
{
  "IsReverseZ": true,
  "UseOctahedronNormal": true,
  "EnableLinearAlgebra": true
}
```

对应 `TtGfxDeviceConfig`（[GfxDevice.cs](../../CSharpCode/Grapics/Pipeline/GfxDevice.cs)）：

| 字段 | 默认值 | 说明 |
|---|---|---|
| `EnableLinearAlgebra` | `false` | 打开后 `FGpuSystemDesc.EnableLinearAlgebra=1`，触发 core 绑定 |
| `LinearAlgebraSdkVersion` | `722` | 请求版本，必须 ≤ core 自己导出的 `D3D12SDKVersion` |
| `LinearAlgebraSdkPath` | `3rd\native\dx12sdk\` | 可填相对 exe 的路径或绝对路径，初始化时统一转成 exe 相对形式 |

**能力查询与 shader 门控**：

- C++ 侧 `FGpuDeviceCaps.IsSupportLinearAlgebra` / `LinearAlgebraTier`（[DX12GpuDevice.cpp](../../NativeCode/NextRHI/Dx12/DX12GpuDevice.cpp) 的 `QueryDevice`）。
- C# 侧 `TtGpuDevice.DeviceCaps.IsSupportLinearAlgebra` 为真时，[GpuDevice.cs](../../CSharpCode/NxRHI/GpuDevice.cs) 会注入全局 define **`TT_LINALG=1`**。shader 里可以用它分流（注意：目前 `enginecontent/Shaders/` 下还没有任何 shader 用到这个 define，`LinalgProbe.compute` 是靠 `TtShadingEnv.IsReady` 在 C# 侧挡掉）。

---

## 3. Shader 编写规则

### 3.1 必须是 SM6.10，且必须开优化

`dx::linalg.h` 自身有 `__SHADER_TARGET_MINOR >= 10` 的守卫。用 entry 级 Meta 指定 SM 和优化模式：

```hlsl
/**Meta Begin:(CS_LinalgProbeMain)
SM=6_10
OPT=O3
Meta End:(CS_LinalgProbeMain)**/
[numthreads(DispatchX, DispatchY, DispatchZ)]
void CS_LinalgProbeMain(uint3 Dtid : SV_DispatchThreadID, uint Lane : SV_GroupIndex)
```

- `SM=` 的格式是 `主_次`（内部按 `_` 切开拼成 `cs_6_10`）；不写时跟随项目全局 `ShaderModelMajor/Minor`。
- `OPT=` 可选 `Default/Debug/O0/O1/O2/O3`。**不写时跟随全局配置**：全局是 Debug 会被翻成 `-Od`（`SOT_DisableOptimizations`）。
- **`-Od` 会让 linalg shader 编译出"Matrix 留在 alloca 里"的 DXIL，preview core 的 6.10 后端拒绝这种 DXIL**，表现为 `CreateComputePipelineState` 返回 `E_OUTOFMEMORY (0x8007000E)`。所以任何用 `dx::linalg` 的 entry 都要显式 `OPT=O3`，不要依赖全局配置。

### 3.2 先决定作用域，再决定能做什么

`Matrix<ComponentType, M, N, MatrixUse, MatrixScope>`：

| Scope | 谁持有数据 | 能做的事 | 走什么单元 |
|---|---|---|---|
| `MatrixScope::Thread` | 每线程一份 | 只有 `Load` + `Multiply(Matrix, vector)` / `MultiplyAdd` / `InterlockedAccumulate` | 普通 ALU（相当于旧 Cooperative Vector 的点积用法） |
| `MatrixScope::Wave` | 整个 wave 协作持有一个 tile | `Multiply<OutTy,ATy,BTy,M,N,K>(matA, matB)` 得到 Accumulator | **硬件矩阵单元（Tensor Core）** |
| `MatrixScope::ThreadGroup` | 一个 group 持有一个 tile | 同上，按 group 协作 | 视后端实现 |

要"真正用到 Tensor Core"，只有 `Wave`（或 `ThreadGroup`）作用域的 **矩阵×矩阵** 这一条路；`Thread` 作用域的"矩阵×向量"仍然是标量 ALU 展开。

### 3.3 数据类型：先按 F16 来

- 用 `ComponentType::F16`。消费级 NVIDIA 上 **F32 变体是 NOT_SUPPORTED**（没有 TF32 通路），拿不到 tier 之外的任何好处。
- `16x16x16` 是最稳的 shape（正好命中"wave 16x16x16 matmul"算子）。改 shape 前先确认驱动/后端支持。
- `Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16, 16, 16, 16>(matA, matB)` 返回 `Matrix<F16, 16, 16, Accumulator, Wave>`；累加器用 F16 时，**参与运算的值要能精确表达**（本文参考实现用 ±2 以内的小整数，和正好落在 `[-80, 80]`，所以能和 CPU 双精度参考做零误差比对）。

### 3.4 布局与 stride：descriptor 和 groupshared 的单位不一样（最大的坑）

```hlsl
// descriptor（ByteAddressBuffer / RWByteAddressBuffer）：StartOffset 和 Stride 都是【字节】
matA = Matrix<...>::Load(MatrixA, 0, 32, MatrixLayout::RowMajor);  // 16 个 half = 32 字节
matC.Store(MatrixC, 0, 32, MatrixLayout::RowMajor);

// groupshared 数组：StartIdx 和 Stride 都是【数组元素个数】
matC.Store(gProbeTile, 0, 16, MatrixLayout::RowMajor);             // 一行 16 个 half 元素
```

这两个 API 只差这一点，但**传错不会编译报错**，只会让每行落到双倍间距上，中间那一半保持未初始化（groupshared 不保证清零），读回来就是一排垃圾值。本文参考实现第一版就踩了这个坑：段 0（descriptor 直写）全对、段 1（groupshared 中转）整片错。

其他布局要点：

- `RowMajor` / `ColMajor` 由 DXC 插入布局转换，CPU 端可以按行主序直接准备数据、直接把结果按行主序读回来比对。
- `MulOptimal` / `OuterProductOptimal` 是硬件最省转换的布局，但 **CPU 端必须按同样布局预排/解读数据**，不能直接当行主序矩阵看。`AccumulatorLayout()` 可以查询累加器偏好布局。
- descriptor 版 `Load/Store` 还有一个默认 `Align = 128`（要求 `StartOffset` 对齐），一般传 0 起始即可。
- F16 下 `ElementsPerScalar == 1`（开了 16 位类型时），groupshared 数组直接用 `half Arr[M*N]` 就行。

### 3.5 Wave 作用域的调度约束

- **整个 wave 的控制流必须一致**：`Multiply`、`matC.Store(...)` 之前不能有基于 `SV_DispatchThreadID`/像素坐标的 `return` 或分支。参考实现把像素守卫放在所有 wave 操作之后。
- **`Matrix::Get(index)` 的下标对 Wave 作用域要求 wave 内一致**，所以"每个线程读自己那一个元素"是做不到的，必须经 groupshared 中转：

```hlsl
groupshared half gProbeTile[256];
matC.Store(gProbeTile, 0, 16, MatrixLayout::RowMajor);   // 整个 wave 协作写入
GroupMemoryBarrierWithGroupSync();
half v = gProbeTile[row * 16 + col];                     // 之后才允许按线程下标读
```

- **一个 group 只放一个 wave**：`DispatchArg = (32,1,1)`（NVIDIA 是 32 lane）。如果一组里有第二个 wave，它也会执行 `matC.Store(gProbeTile, ...)`，把前一个 wave 的结果覆盖掉（内容一样，但交错执行时 groupshared 语义就不再是"一份完整结果"）。

### 3.6 引擎的 dispatch 语义：会过度 dispatch

`TtShadingEnv.SetDrawcallDispatch(node, policy, drawcall, w, h, z, ...)` 传的是**像素/元素数**，内部做 `SetDispatch(Roundup(w, DispatchArg.X), Roundup(h, DispatchArg.Y), Roundup(z, DispatchArg.Z))`；而 `DX12Drawcall::Commit` 直接把这个值当**组数**用（`cmdlist->Dispatch(mDispatchX, mDispatchY, mDispatchZ)`）。

结果：实际线程数是"处理 `w×h` 所需线程数"的 `DispatchArg` 倍（例如 `32×1×1` + 512×512 输出 → 512×512 个组、16384×512 线程）。因此：

- shader **必须**自己用 `SV_DispatchThreadID` 守卫写显存/写 UAV 的部分；
- 但 wave 作用域的矩阵操作要放在守卫**之前**（每个 wave 都要一致地跑完）；
- 想"只有一个组写回 buffer"就用按组一致的判断，例如 `bool bWriterGroup = Dtid.x < DispatchX && Dtid.y < DispatchY;`（`DispatchX` 是 `numthreads` 的宏，即 32）。

---

## 4. 数据通路与 GPU 回读校验

完整的数据通路（本文参考实现）：

```
TtCpu2GpuBuffer<uint> (A/B, F16 打包) ─Flush2GPU─▶ ByteAddressBuffer(t0/t1)
        ─Matrix::Load(RowMajor)─▶ Matrix(Wave) ─Multiply─▶ Matrix(Accumulator,Wave)
        ─Matrix::Store─▶ RWByteAddressBuffer(u0) ─AsyncFetchGpuData─▶ CPU 逐元素比对
```

C# 侧要点：

- **上传**：`TtCpu2GpuBuffer<uint>`（`BFT_SRV`），两个 half 打包进一个 uint（`BitConverter.HalfToUInt16Bits`），`Clear()` + `PushData()` 之后 `Flush2GPU(cmd)`。`Flush2GPU` 不是 Bind 系列，可以放在 `Tick`。
- **结果 buffer**：`TtGpuBuffer<uint>.SetSize(256, null, BFT_UAV|BFT_SRV)`，`uint/int/float` 会按 raw buffer 建视图，shader 端声明为 `RWByteAddressBuffer` 正好对应。
- **回读**：`ResultBuffer.GpuBuffer.AsyncFetchGpuData(0, blob.mCoreObject)`（注意参数是 `IBlobObject`，要传 `TtBlobObject.mCoreObject`）。返回的 blob **前 8 字节是 `RowPitch` + `DepthPitch`，真数据从 `+8` 开始**。
- **不能同帧读**：`policy.CommitCommandList` 只是把 cmdlist 排到帧末统一提交，而 `AsyncFetchGpuData` 内部的 copy 是立即提交的，同帧读会抢在 dispatch 之前。参考实现隔 2 帧才发读请求，失败最多重试 3 次。
- **绑定时机**：所有 `BindSrv/BindUav/BindCbv` 必须写在 `ShadingEnv.OnDrawCall` 里（`Tick` 里只 `Flush2GPU` + `SetDrawcallDispatch` + `PushGpuDraw`），详见 [CodingGuidelines.md](../Coding/CodingGuidelines.md) §1。
- **effect 未就绪要挡掉**：device 没开 LinearAlgebra/SM6.10 时 effect 编不出来（`CurrentEffect == null`），先判 `shading.IsReady`，否则 `SetDrawcallDispatch` 会拿 null effect 装 drawcall。

校验通过时日志（`TtLinalgProbeNode`）：

```
TtLinalgProbeNode: first dispatch submitted, main=CS_LinalgProbeMain size=512x512 fmt=PXF_R8G8B8A8_UNORM
TtLinalgProbeNode: C=A*B verified on GPU (16x16x16 F16 wave matmul), 256+256 elems, max|err|=0 (buffer path + groupshared path)
```

失败时会打印两段各自的错误数与逐行 dump（`sec0` = descriptor 直写，`sec1` = groupshared 中转）。参考矩阵是秩 1 构造，**C 的每一行在数学上都是常数**，所以 dump 里 `uniform=n` 就说明布局/stride 出了问题，能一眼看出是哪一段。

---

## 5. 排障清单

| 现象 | 原因 | 处理 |
|---|---|---|
| GpuSystem 创建失败，日志 `core binding failed: no-dev-mode` | Windows 开发者模式没开 | 设置 → 系统 → 开发者选项 → 开发人员模式 |
| `la_redirect_bad_path` / `SetSDKVersion` 返回 S_OK 但 `D3D12CreateDevice` 报 `0x887E0003` | 传了绝对路径 | 改成相对 exe 的路径（引擎会自己转） |
| `core-too-old` | `LinearAlgebraSdkVersion` > core 导出的 `D3D12SDKVersion` | 降 `LinearAlgebraSdkVersion` 或换更新的 preview core |
| `[LinAlg] ... experimental shader models enabled` 之后 tier 仍 `0x00` | 驱动/硬件没有 tier 1.0 | 换驱动（≥ 620.12）或换卡 |
| PSO 创建失败 `E_OUTOFMEMORY (0x8007000E)` | shader 用了 `-Od`（或没写 `OPT=`，全局是 Debug） | entry Meta 加 `OPT=O3` |
| shader 编译报 `__SHADER_TARGET_MINOR` 相关错误 | SM < 6.10 | entry Meta 加 `SM=6_10` |
| GPU 结果和 CPU 差一片，且某一段"隔行有数据、中间是垃圾" | groupshared 版 `Store/Load` 的 Stride 按字节传了 | 按**元素个数**传（一行元素数） |
| 图像只有一条横带 / 大片未写入 | wave 操作前的守卫提前 `return`，或把守卫写到了 wave 操作之前 | 守卫放到 wave 操作之后 |
| 回读全 0 | 同帧读（dispatch 还没提交） | 隔 1~2 帧再读，失败重试 |
| 回读数据整体偏移 | 忘了 blob 头 8 字节（RowPitch/DepthPitch） | 从 `+8` 开始读 |

---

## 6. 实测记录（用于判断"应该能跑"）

本机（RTX 3050 Ti Laptop，驱动支持 SM6.10）上的探查结果：

| 适配器 | LinearAlgebraTier | 最高 shader model |
|---|---|---|
| NVIDIA GeForce RTX 3050 Ti Laptop | `0x10` TIER_1_0 | 6.10 |
| Intel UHD Graphics | `0x00` NOT_SUPPORTED | 6.8 |
| Microsoft Basic Render Driver | `0x00` NOT_SUPPORTED | 6.8 |

在 RTX 3050 Ti 上，参考实现的 `16x16x16` F16 wave matmul 与 CPU 双精度参考 **零误差一致**（两条路径各 256 个元素）：

- 段 0：`Matrix::Store(RWByteAddressBuffer, 0, 32, RowMajor)` 直写 → 证明 buffer→Matrix→Tensor Core→buffer 主通路；
- 段 1：`Matrix::Store(gProbeTile, 0, 16, RowMajor)` + barrier + 逐线程写回 → 证明 groupshared 中转路径。

同一台机器上 Intel 核显拿不到 tier，`EnableLinearAlgebra=true` 会直接让 device 创建失败 —— 这是刻意的行为，不做静默降级。