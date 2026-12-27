# Linear Algebra（SM6.10）用法

本文说明在本引擎里使用 **D3D12 Linear Algebra**（`D3D12_FEATURE_LINEAR_ALGEBRA_SUPPORT`，feature 77）的完整链路：能力前置、引擎配置、shader 编写规则、数据读写与回读校验、排障清单。

一句话定位：**本引擎矩阵能力的正式名称是 Linear Algebra（`dx::linalg`，SM6.10 + feature 77）；CoopVec / Cooperative Vector 是已被取代的旧接口，仓库里既不用这个名字也没有对应代码**。旧接口只能做"每个线程一个向量乘一个 thread 作用域矩阵"（走普通 ALU 的点积）；Linear Algebra 在此基础上补上了 **`MatrixScope::Wave` 的矩阵-矩阵乘**，这一步才真正落到硬件矩阵单元（NVIDIA Tensor Core / Intel XMX / AMD matrix core）。新代码一律写 `dx::linalg`，命名一律用 LinearAlgebra / LinAlg（`DX12LinAlg.*`、`EnableLinearAlgebra`、`TT_LINALG`）。仓库里目前唯一的生产级使用者是 **NTC（神经纹理压缩）的 GPU 解码**，本文所有示例都取自它。

参考实现只有一份，就是 NTC 的 GPU 解码链路。它同时是可判定的正确性测试：节点自己做一遍 CPU 参考解码，把 GPU 写回的中间结果逐元素比对。

| 角色 | 路径 |
|---|---|
| 解码库（标量后端 + Wave 后端） | [enginecontent/Shaders/Ntc/NtcCommon.cginc](../../enginecontent/Shaders/Ntc/NtcCommon.cginc) |
| compute 入口 | [enginecontent/Shaders/Ntc/NtcProbe.cginc](../../enginecontent/Shaders/Ntc/NtcProbe.cginc) |
| C# 节点（CPU 参考解码 + GPU 回读校验） | [CSharpCode/Grapics/Pipeline/Common/Post/NtcProbeNode.cs](../../CSharpCode/Grapics/Pipeline/Common/Post/NtcProbeNode.cs) |
| 教程场景 | `content/tutorials/ntc/ntc_test.scene` + `ntc.rpolicy` |
| linalg 头 | [enginecontent/Shaders/Inc/dx/linalg.h](../../enginecontent/Shaders/Inc/dx/linalg.h) |

NTC 的形状选择正好覆盖 Wave matmul 的全部约束：`16x16x16` F16、一个 wave 解 16 个像素、三层 MLP 串行、每层的结果都要经 groupshared 往返一次（累加器布局与 A 布局不同）。

---

## 1. DX12 运行时与能力检测

### 普通 DX12

默认关闭 `EnableLinearAlgebra`。Windows x64 工程通过 `Microsoft.Direct3D.D3D12` NuGet 包部署正式版 Agility SDK，版本由 [Directory.Packages.props](../../Directory.Packages.props) 固定。构建和发布时保留应用目录下的 `D3D12/D3D12Core.dll` 和配套的 `D3D12/d3d12SDKLayers.dll`。系统提供 `d3d12.dll`，无需修改 Windows 或打开开发者模式。

启动时，`TtGpuSystem` 从应用目录解析 SDK 路径及版本。`NxInitStableDx12Sdk` 在启用调试层和创建设备前调用 `ID3D12SDKConfiguration1::CreateDeviceFactory` 和 `ID3D12DeviceFactory::ApplyToGlobalState`。如果正式版缺失或加载失败，引擎记录警告并继续使用默认运行时。进程内只选择一次运行时，切换到预览版需要重启。

`FGpuDeviceCaps.MaxShaderModelMajor/Minor` 记录实际设备报告的最高 Shader Model。DXIL 先取配置中的默认目标，单个 Shader 可用 `SM=6_5` 等元数据覆盖，再按设备上限截断。编译目标和 `CP_SM_major/minor` 宏保持一致。默认目标和设备上限都参与 Effect 缓存键，无需手动清理缓存。排查时查看启动日志中的 `Agility SDK`、`maximum Shader Model` 和 `DXIL Shader Model` 三项。

### Linear Algebra 预览版

开启 `EnableLinearAlgebra` 会跳过正式版加载流程。当前的预览版路径要求以下四项条件，缺少任何一项都会终止初始化。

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
- C# 侧 `TtGpuDevice.DeviceCaps.IsSupportLinearAlgebra` 为真时，[GpuDevice.cs](../../CSharpCode/NxRHI/GpuDevice.cs) 会注入全局 define **`TT_LINALG=1`**。shader 里可以用它分流，但 `enginecontent/Shaders/` 下目前没有任何 shader 用这个 define —— NTC 走的是更保险的一条：用 `__SHADER_TARGET_MINOR >= 10` 守卫（`NtcCommon.cginc` 里的 `NTC_WAVE_BACKEND`），达不到 6.10 的编译单元自动退到标量后端，C# 侧再靠 `shading.IsReady` 挡住 dispatch。

---

## 3. Shader 编写规则

### 3.1 必须是 SM6.10，且必须开优化

`dx::linalg.h` 自身有 `__SHADER_TARGET_MINOR >= 10` 的守卫。用 entry 级 Meta 指定 SM 和优化模式：

```hlsl
/**Meta Begin:(CS_NtcProbeMain)
SM=6_10
OPT=O3
Meta End:(CS_NtcProbeMain)**/
[numthreads(DispatchX, DispatchY, DispatchZ)]
void CS_NtcProbeMain(uint3 Dtid : SV_DispatchThreadID, uint Lane : SV_GroupIndex)
```

- Meta 挂在 entry 上就行，文件可以是 `.compute` 也可以是 `.cginc`：`NtcProbe.cginc` 就是被 `TtComputeShadingEnv.CodeName` 直接引用、`MainName` 指到 `CS_NtcProbeMain` 的。
- `SM=` 的格式是 `主_次`（内部按 `_` 切开拼成 `cs_6_10`）；不写时跟随项目全局 `ShaderModelMajor/Minor`。
- `OPT=` 可选 `Default/Debug/O0/O1/O2/O3`。**不写时跟随全局配置**：全局是 Debug 会被翻成 `-Od`（`SOT_DisableOptimizations`）。
- **`-Od` 会让 linalg shader 编译出"Matrix 留在 alloca 里"的 DXIL，preview core 的 6.10 后端拒绝这种 DXIL**，表现为 `CreateComputePipelineState` 返回 `E_OUTOFMEMORY (0x8007000E)`。所以任何用 `dx::linalg` 的 entry 都要显式 `OPT=O3`，不要依赖全局配置。

### 3.2 先决定作用域，再决定能做什么

`Matrix<ComponentType, M, N, MatrixUse, MatrixScope>`：

| Scope | 谁持有数据 | 能做的事 | 走什么单元 |
|---|---|---|---|
| `MatrixScope::Thread` | 每线程一份 | 只有 `Load` + `Multiply(Matrix, vector)` / `MultiplyAdd` / `InterlockedAccumulate` | 普通 ALU（**本仓库没有使用者**：NTC 的逐 texel 后端是纯标量循环，连 `Matrix` 都不建） |
| `MatrixScope::Wave` | 整个 wave 协作持有一个 tile | `Multiply<OutTy,ATy,BTy,M,N,K>(matA, matB)` 得到 Accumulator | **硬件矩阵单元（Tensor Core）** |
| `MatrixScope::ThreadGroup` | 一个 group 持有一个 tile | 同上，按 group 协作 | 视后端实现 |

要"真正用到 Tensor Core"，只有 `Wave`（或 `ThreadGroup`）作用域的 **矩阵×矩阵** 这一条路；`Thread` 作用域的"矩阵×向量"仍然是标量 ALU 展开。

### 3.3 数据类型：先按 F16 来

- 用 `ComponentType::F16`。消费级 NVIDIA 上 **F32 变体是 NOT_SUPPORTED**（没有 TF32 通路），拿不到 tier 之外的任何好处。
- `16x16x16` 是最稳的 shape（正好命中"wave 16x16x16 matmul"算子）。NTC 的网络宽度就是按它定死的：`NTC_K = NTC_HIDDEN = 16`，W1/W2 是 16×16，W3 也是 16×16 但只有前 3 列是真输出（其余补零、乘出来丢掉）—— **不要为"只有 3 个输出通道"另找 shape**。
- `Multiply<ComponentType::F16, ComponentType::F16, ComponentType::F16, 16, 16, 16>(matA, matB)` 返回 `Matrix<F16, 16, 16, Accumulator, Wave>`，三层串起来就是 `NtcMlpWave` 的三段 `Multiply`。
- 累加器是 F16，所以**矩阵乘本身在 F16 上积累**，喂进去的量必须是 F16 能表达的范围。NTC 的偏置与 ReLU 刻意放在 groupshared 上按 `float` 做（`NtcApplyBiasInPlace`：读 half → 加 float 偏置 → ReLU → 存回 half），否则三层下来误差会累积到肉眼可见。校验阈值也是按这个事实定的：latent `2e-3`、rgb `3e-3`。

### 3.4 布局与 stride：descriptor 和 groupshared 的单位不一样（最大的坑）

`NtcMlpWave` 里两种 Load 紧挨着出现，正好是这一节的现成例子：

```hlsl
// descriptor（ByteAddressBuffer）：StartOffset 和 Stride 都是【字节】
// 权重按 [k][n] 行主序存，一行 16 个 half = 32 字节
Matrix<...>::Load(NtcFile, M.WeightOffset + NTC_W1_OFS, kStrideBytes /* NTC_K * 2 */, MatrixLayout::RowMajor);

// groupshared 数组：StartIdx 和 Stride 都是【数组元素个数】
// 一行 16 个 half 元素
Matrix<...>::Load(GA, 0, kStrideElems /* NTC_K */, MatrixLayout::RowMajor);
```

这两个 API 只差这一点，但**传错不会编译报错**，只会让每行落到双倍间距上，中间那一半保持未初始化（groupshared 不保证清零），读回来就是一排垃圾值。所以 NTC 把两个常量并排写在函数开头（`kStrideBytes = NTC_K * 2`、`kStrideElems = NTC_K`），一眼就能看出谁用哪套单位。

其他布局要点：

- `RowMajor` / `ColMajor` 由 DXC 插入布局转换，CPU 端可以按行主序直接准备数据、直接把结果按行主序读回来比对。
- `MulOptimal` / `OuterProductOptimal` 是硬件最省转换的布局，但 **CPU 端必须按同样布局预排/解读数据**，不能直接当行主序矩阵看。`AccumulatorLayout()` 可以查询累加器偏好布局。
- descriptor 版 `Load/Store` 还有一个默认 `Align = 128`（要求 `StartOffset` 对齐），一般传 0 起始即可。
- F16 下 `ElementsPerScalar == 1`（开了 16 位类型时），groupshared 数组直接用 `half Arr[M*N]` 就行。NTC 用 `NTC_STORAGE_T` 包了一层：`__HLSL_ENABLE_16_BIT` 时是 `float16_t`、否则退化成 `float`，同一个函数在不支持 16 位的编译单元里也能编过。

### 3.5 Wave 作用域的调度约束

- **整个 wave 的控制流必须一致**：`Multiply`、`Store(groupshared, ...)` 之前不能有基于线程索引的 `return` 或分支。NTC 的写法是**根本不 return**：越界像素用 `min(px, TexW - 1)` 夹到边缘继续参与计算，只在最后写 UAV 时才判 `px < outW && py < outH`。
- **`Matrix::Get(index)` 的下标对 Wave 作用域要求 wave 内一致**，所以"每个线程读自己那一个元素"是做不到的，必须经 groupshared 中转 —— NTC 取回 RGB 就是这个模式：

```hlsl
// NtcMlpWave 末尾已经把末层结果 Store 进 GT
c3.Store(GT, 0, kStrideElems, MatrixLayout::RowMajor);
GroupMemoryBarrierWithGroupSync();
NtcApplyBiasInPlace(GT, NtcFile, M.WeightOffset + NTC_B3_OFS, Lane, false);
GroupMemoryBarrierWithGroupSync();

// 之后才允许每线程按自己的 row 读
float3 rgb = float3(GT[rowOfs + 0], GT[rowOfs + 1], GT[rowOfs + 2]);
```

- **一个 group 只放一个 wave**：`DispatchArg = (32,1,1)`（NVIDIA 是 32 lane）。NTC 让一个组负责一行 32 个像素、也就是两个 16 像素 tile；一个组只有一个 wave，两个 tile 不可能并行过 matmul，所以 `NtcMlpWave` 被调用两次、串行跑。组里若有第二个 wave，它也会执行同一段 `Store`，把前一个 wave 的结果覆盖掉。
- 每层之间的 `GroupMemoryBarrierWithGroupSync()` 一个都不能省：`Store` → barrier → 按元素加 bias/ReLU → barrier → 再 `Load` 成下一层的 A。

### 3.6 引擎的 dispatch 语义：会过度 dispatch

`TtShadingEnv.SetDrawcallDispatch(node, policy, drawcall, w, h, z, ...)` 传的是**像素/元素数**，内部做 `SetDispatch(Roundup(w, DispatchArg.X), Roundup(h, DispatchArg.Y), Roundup(z, DispatchArg.Z))`；而 `DX12Drawcall::Commit` 直接把这个值当**组数**用（`cmdlist->Dispatch(mDispatchX, mDispatchY, mDispatchZ)`）。

结果：真正发射的线程数是"处理 `w×h` 所需线程数"的 `DispatchArg` 倍。NTC 是 `DispatchArg = (32,1,1)`、输出 `texW × texH`，所以组数是 `Roundup(texW, 32) × texH`，线程数再乘 32。因此坐标必须从**组索引**反推，而不是直接用 `Dtid`：

```hlsl
uint gx = Dtid.x / DispatchX;      // DispatchX 是 numthreads 的宏(=32)
uint gy = Dtid.y / DispatchY;
uint px = gx * DispatchX + Lane;    // Lane = SV_GroupIndex
uint py = gy;
```

- 写显存/写 UAV 的部分必须自己判边界（NTC：`px < outW && py < outH`），否则多出来的组会把同一片像素重复写。
- wave 作用域的矩阵操作放在边界判断**之前**，而且判断条件必须是**整组一致**的。NTC 只让 `(0,0)` 组写校验缓冲（`if (gx == 0 && gy == 0)`），这个条件不会让 wave 分叉。

---

## 4. 数据通路与 GPU 回读校验

完整的 NTC 解码通路：

```
.ntc 资产 ─BuildBlob─▶ TtCpu2GpuBuffer<uint> ─Flush2GPU─▶ ByteAddressBuffer NtcFile(t0)
   ─NtcLoadMeta + NtcSampleLatent(手写双线性)─▶ groupshared tile(行 = 像素, 列 = 16 通道)
   ─Matrix::Load(groupshared, 元素 stride)─▶ Matrix(Wave) ─Multiply─▶ Accumulator(Wave)
   ─Store(groupshared)─▶ bias + ReLU ─▶ (W1/W2 各一次) ─▶ 末层加 b3 ─▶ sigmoid
   ─▶ RWTexture2D Output(u0) + RWByteAddressBuffer Verify(u1)
   ─AsyncFetchGpuData─▶ CPU 逐元素比对
```

C# 侧要点：

- **latent 双线性必须在网络之前**，这是 NTC 与 BC 的本质差别（BC 是先解码再硬件插值，NTC 是先插值再过网络）。shader 和 CPU 参考必须用同一套约定：`fx = uv.x * LatW - 0.5`、`i0 = floor(fx)`、`t = fx - i0`、两个下标 clamp 到 `[0, LatW-1]`（等价于 `grid_sample` 的 `padding_mode='border'`）。两侧差半个像素时不会报错，只表现为全图轻微模糊、PSNR 莫名低 2~3 dB。
- **上传**：整个 `.ntc` blob 一次上传（`TtCpu2GpuBuffer<uint>` + `BFT_SRV`，dword 补齐），shader 端声明成 `ByteAddressBuffer`，按字节偏移读头与权重，不需要 cbuffer。`Clear()` + `SetSize()` + `UpdateData()` 之后 `Flush2GPU(cmd)`；`Flush2GPU` 不是 Bind 系列，可以放在 `Tick`。
- **输出尺寸取 .ntc 头**：`BeforeTick` 里把 pin 的 `Width/Height` 改成资产里的 `texW/texH`。跟随上游是错的 —— shader 的 uv 就是用这两个数归一化的，尺寸大了越界像素全夹到边缘（右边一整片同色），小了只显示左上角一块。
- **两边同在 sRGB 编码域**：NTC 的输出由训练脚本 `load_target` 直接 `/255` 得到（没有 linear 化），对照 `.srv` 是 UNORM（硬件采样不解码），所以左右分屏直比即可。任何 `Linear2sRGB` / `sRGB2Linear` 都是多编码/多解码一次，实测 B 通道 52 → 124。
- **校验 buffer**：`TtGpuBuffer<uint>.SetSize(VerifyBytes / 4, ...)`，两段布局固定 —— 前 `1024` 字节是 `32 × 16` 个 half 的 latent，之后 `512` 字节是 `32 × float4` 的 RGB。这个布局在 `NtcProbe.cginc` 和 `NtcProbeNode.cs` 里各写一份，必须同步。
- **回读**：`VerifyBuffer.GpuBuffer.AsyncFetchGpuData(0, blob.mCoreObject)`（参数是 `IBlobObject`，要传 `TtBlobObject.mCoreObject`）。返回的 blob **前 8 字节是 `RowPitch` + `DepthPitch`，真数据从 `+8` 开始**。
- **不能同帧读**：`policy.CommitCommandList` 只是把 cmdlist 排到帧末统一提交，而 `AsyncFetchGpuData` 内部的 copy 是立即提交的，同帧读会抢在 dispatch 之前。NTC 隔 1~2 帧才发读请求，失败最多重试 3 次。
- **绑定时机**：所有 `BindSrv/BindUav/BindCbv` 必须写在 `ShadingEnv.OnDrawCall` 里（`Tick` 里只 `Flush2GPU` + `SetDrawcallDispatch` + `PushGpuDraw`），详见 [CodingGuidelines.md](../Coding/CodingGuidelines.md) §1。
- **effect 未就绪要挡掉**：device 没开 LinearAlgebra/SM6.10 时 effect 编不出来（`CurrentEffect == null`），先判 `shading.IsReady`，否则 `SetDrawcallDispatch` 会拿 null effect 装 drawcall。

校验通过时日志（`TtNtcProbeNode`）：

```
TtNtcProbeNode: first dispatch submitted, main=CS_NtcProbeMain size=512x512 tex=512x512 latent=64x64x8 bpp=2.00
TtNtcProbeNode: NTC decode verified on GPU (latent 32x16 + rgb 32x3, 3 layers 16x16x16 F16 wave matmul), max|err| latent=0 rgb=0
```

两段要分开看，这是这套校验最有价值的地方：

- **latent 段错**（阈值 `2e-3`）：插值/坐标约定不对，与 matmul 无关。dump 里 `got[c]` 与 `exp[c+1]` 对得上就是通道错位。
- **latent 对、rgb 段错**（阈值 `3e-3`）：权重布局/offset/激活错。NTC 的权重是 `[k][n]` 行主序（训练端 `Linear.weight` 是 `[out,in]`，导出时要转置），六段偏移 `W1/W2/W3/B1/B2/B3` 任一个错位都会让 rgb 全错而 latent 全对。

失败日志形如 `NTC mismatch: latent n/512 (max|err|=...), rgb n/96 (...)`；到第 3 次仍失败会 dump 前 2 个像素的 latent 与前 8 个像素的 rgb 分布。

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
| 右边一整片同色 / 只显示左上角一块 | 越界像素被 `return`，或输出尺寸跟随上游而不是 .ntc 头 | 越界像素夹到边缘继续算，输出尺寸取 `texW/texH` |
| latent 段对、rgb 段错 | 权重不是 `[k][n]` 行主序，或六段偏移/激活顺序错 | 导出时对 `Linear.weight` 转置，逐段核对偏移 |
| 对照 srv 那半屏整体偏亮一档（B 通道 52 → 124） | srv 里存的就是 sRGB 编码值，又套了一次 `Linear2sRGB` | 两边同域直比，不做任何 gamma 转换 |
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

在 RTX 3050 Ti 上，NTC 的三层 `16x16x16` F16 wave matmul 与 CPU 双精度参考在 `32 × (16 + 3)` 个值上逐一比对通过（差在 F16 累加的舍入量级，阈值 latent `2e-3` / rgb `3e-3`）：

- latent 段：验证手写双线性与训练脚本 `align_corners=False` 的像素中心约定一致；
- rgb 段：验证三层 matmul 的权重布局（`[k][n]`）、六段偏移与 bias/ReLU 顺序。

同一台机器上 Intel 核显拿不到 tier，`EnableLinearAlgebra=true` 会直接让 device 创建失败 —— 这是刻意的行为，不做静默降级。
