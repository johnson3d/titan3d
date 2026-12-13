# GPU-Driven 渲染架构 — Instance 与 GpuCulling 现状与规划

> **状态**: 现状架构描述 + 演进规划
> **代码归属**: `CSharpCode/Grapics/Mesh/Modifier/InstanceModifier.cs`、`CSharpCode/Grapics/Pipeline/GpuCullingNode.cs`、`CSharpCode/Bricks/Terrain/CDLOD/`（地形消费端）
> **相关文档**: `Documents/Architecture/AtlasGI.md`、`Documents/Coding/CodingGuidelines.md` §1.4 (Bindless)

---

## 1. 总览

TitanEngine 的 GPU-Driven 体系目前覆盖 **绘制合并 (batching)** 与 **GPU 剔除 (culling)** 两层，
剔除与 LOD 选择仍在 CPU 完成（`TtCpuCullingNode` 视锥剔除 + 各系统的 CPU 侧 LOD 分配），
整体属于"半 GPU-Driven"：

```
CPU:  TtCpuCullingNode (视锥剔除) ──► VisibleMeshes 列表
                                          │
GPU:  TtGpuCullingNode.Tick               │  条目被替换为 batch 占位 (EDrawMode.Instance)
      ├─ Culling(): 合并 + push instance ─┘
      ├─ InstanceCulling compute: 逐 instance 视锥/遮挡剔除 → 压缩写 DrawClusters + indirect args
      └─ Commit(): batch mesh 只推一次 drawcall (DrawIndexedInstanced / indirect)
```

核心思想：**同 hash（同几何 + 同材质）的 N 个可见对象合并为 1 个 batch mesh，
对象差异（世界变换、LOD、材质参数）打包成 per-instance 的 `FVSInstanceData`
放入 StructuredBuffer，VS 端按 InstanceId 索引**。

---

## 2. 数据通路

### 2.1 Instance 数据: FVSInstanceData + TtInstanceBufferSSBO

- `FVSInstanceData` (`Pipeline/Shader`): per-instance 参数包。除通用的
  Position/Scale/Quat/HitProxyId 外，通过 `UserData / UserData2 / Scale_Pad`
  两组 uint4 槽位承载系统自定义数据——地形的用法见 §3.3。
- `TtInstanceBufferSSBO` (`InstanceModifier.cs`): CPU→GPU instance 缓冲。
  - `InstanceBuffer`: `TtCpu2GpuBuffer<FVSInstanceData>`，绑定 VS 为
    `VSInstanceDataArray` SRV；
  - `InstanceBoundingBuffer`（可选）: `FCullBounding` 数组，供 GPU cull 用；
  - `ResetInstance()` 每帧清零计数 → `PushInstance()` 累加 → `Flush2GPU` 上传。
- `TtInstanceModifier`: 挂在 `TtMdfQueue2` 第二位的 mesh modifier
  （`DoInstancingModifierVS`），VS 内通过 `GetInstanceData(input)` 按 InstanceId
  拉取 instance 数据；`OnDrawCall` 里设置 `drawcall.DrawInstance = NumOfInstance`
  并绑定 instance SRV。若 modifier 挂了 `GpuDrivenData` 则走 indirect args 绑定。

### 2.2 GPU 剔除: TtGpuDrivenData

`TtGpuDrivenData`（`InstanceModifier.cs`）负责 batch 的 GPU 侧剔除：

- `FDrawArgs`: indirect draw 参数（每 SubMesh 一项，含 offset）；
- `DrawArgsBuffer`: UAV，cull compute 用 `InterlockedAdd` 把可见 instance 数
  累加进对应 arg 的 InstanceCount 槽位（"单 arg + instance 压缩"模式，与
  VGDag 远景地形的 cull 同一范式，不受 DX12 arg 项数 1024 上限约束）；
- `CullingBuffer`: 剔除后压缩的可见 instance 数据（替代原始 instance 数组绑定）；
- `InstanceCulling(modifier, cmd, policy)`: 三个 compute pass——
  Setup（写 args 初值）→ Cull（逐 instance 测试，绑 `cbPerCamera` +
  `InstanceDataArray` + 可选 `InstanceBoundingArray`，输出 `CullInstanceDataArray`
  与 indirect args）→ Flush。
- 启用条件：batch mesh 上 `GpuDrivenData != null` **且** 引擎配置
  `Feature_UseGpuCulling`（Engine.cs，默认 true）。关闭时合批照旧（PushInstance
  保留），但跳过剔除 compute，绘制端走 `TtInstanceBufferSSBO.OnDrawCall` 的
  else 分支：`DrawInstance = NumOfInstance` 直绘 CPU 侧 InstanceBuffer。

### 2.3 消费端跳过机制（防重复绘制）

`TtGpuCullingNode.Tick → Culling()` 遍历 `VisibleMeshes`，命中三类 batch 之一时
**原地替换条目**：`visibleMeshes[i] = new FVisibleMesh { Mesh = 原mesh, DrawMode = EDrawMode.Instance }`。
所有遍历 VisibleMeshes 的下游节点（DeferredBasePassNode / BasePassNode /
ForwordNode / SdfForwordNode / HitproxyNode / ShadowMapNode / AdvanceShadowShading）
都有统一守卫：

```csharp
if (i.DrawMode == FVisibleMesh.EDrawMode.Instance)
    continue;
```

batch 的 draw 由 `GpuCullingNode.Commit()` 单独推（每个 batch 一次）。
**新增任何遍历 VisibleMeshes 的渲染节点都必须带这个守卫**，否则 batch 对象会被画两遍。

---

## 3. 三类 Batch

`TtGpuCullingNode.Culling()` 按下列顺序探测 MdfQueue 类型（均可在节点属性上开关）：

| 顺序 | 开关 | MdfQueue | Batch 类 | 用途 |
|---|---|---|---|---|
| 1 | `EnableInstanceMeshCulling` | `TtMdfInstanceStaticMesh` | `TtInstanceStaticMeshBatch` | 已自带 instance modifier 的静态实例（植被等），复用其 instance buffer |
| 2 | `EnableStaticMeshBatch`（默认 false） | `TtMdfStaticMesh` | `TtStaticMeshBatch` | 普通静态 mesh 合批，per-mesh WorldMatrix 转 instance |
| 3 | `EnableTerrainBatch`（默认 true）且 `Feature_UseSVT` | `TtTerrainMdfQueue` | `TtTerrainMeshBatch` | CDLOD 地形 patch 合批 |

- **Batch hash**: 同一 `SubMesh + 材质/MdfQueue 特征` 的对象进同一个 batch
  （`MeshBatchHash`），batch 懒创建后复用。
- **Instance push**: 每 SubMesh 逐个 push `FVSInstanceData`；地形额外 push
  `FCullBounding`（patch AABB 减去 CameraOffset）供 GPU 剔除。

### 3.1 前置条件与退化路径

- `TtGpuCullingNode` 未挂进 policy，或 `Feature_UseSVT == false`：
  地形条目不做 batch，由下游逐 mesh 逐 patch 正常绘制（非 instancing），
  此时 shader 端 `TerrainCDLOD.cginc` 走 `cbPerPatch` cbuffer 传参
  （`UsePatchRVTParams = 1`），见 `TtTerrainModifier.OnDrawCall` 的分支。
- 两条路径 shader 端共用同一组 `Get*` 帮助函数，按 `UsePatchRVTParams` 与
  cbuffer 默认值自动分流。

### 3.2 已知限制

- **阴影不投影**：ShadowMapNode / AdvanceShadowShading 对 `EDrawMode.Instance`
  条目 `continue`，batch 的 draw 不会推到 shadow map——batch 后的对象不出影
  （地形本身主视口多数情况下可接受，但 `IsAcceptShadow` 语义在 batch 路径失效）。
- **per-policy 缓冲**：`InstanceBuffers` 每帧 `ResetInstance` 一次；同帧多个
  policy / 多个 vis 采集会互相覆盖，当前依赖"batch 只发生在主视口 policy"这一
  事实前提，扩展时需 per-policy 分桶。
- **HitProxy**：per-instance `HitProxyId` 字段存在，但 batch 路径的拾取
  （per-instance 命中）未验证/未打通。

---

## 4. 地形 (CDLOD) 作为最大消费方

### 4.1 现有 instancing 数据布局

patch 参数全部打包进 `FVSInstanceData`（`TtTerrainModifier.SetInstanceData`）：

| 字段 | 内容 |
|---|---|
| Position / Scale / Quat | PerMeshCBuffer WorldMatrix 的分解（含 CameraOffset 高精度修正） |
| UserData.X | Heightmap RVT UniqueTexID（水面 patch 换 WaterHMap 的） |
| UserData.Y / Z | Normalmap / MaterialId RVT UniqueTexID |
| UserData.W | patch CurrentLOD |
| UserData2.XYZ | patch StartPosition（float 位模式） |
| UserData2.W / Scale_Pad | TexUVOffset.xy |

VS 端 `TerrainCDLOD.cginc` 的六个 `Get*`（GetStartPosition / GetCurrentLOD /
GetTexUVOffset / GetHeightMapTexID / ...）直接从 `GetInstanceData(input)` 读取，
CDLOD 顶点 morph（MorphRange 在 cbPerTerrain，TerrainNode 级）照常工作。

### 4.2 现状的浪费

- 每个 patch 仍持有 `TerrainMesh[LOD] + WireFrameTerrainMesh[LOD] + WaterMesh[LOD]`
  共 3×LOD 个 `TtRenderMesh` wrapper（各自 MdfQueue / PerMeshCBuffer /
  GpuDrivenData），虽然 VMS 几何是共享的，wrapper 数量 = patch 数 × 3 × LOD。
- 每帧采集仍是"逐 patch AddVisibleMesh → Culling 里查表合并"——先撒出去再收回来。

### 4.3 规划：静态共享 batch（已在方案评审中）

1. `TtTerrainSystem` 持有共享 mesh：3 类 × LOD 份（共约 3×6=18 个），
   MdfQueue 用 `UTerrainInstanceMdfQueue`（TtMdfQueue2<TtTerrainModifier,
   TtInstanceModifier>），`TerrainModifier` 只引用 TerrainNode 不引用具体 patch。
2. patch 瘦身为纯数据（CurrentLOD / AABB / StartPosition / TexUVOffset）；
   `TtPatch.OnGatherVisibleMeshes` 不再 AddVisibleMesh，只按 `(LOD, 类型)`
   登记到 TerrainNode 的 per-policy 可见集合。
3. `TtTerrainNode.OnGatherVisibleMeshes` 末尾按桶 push instance 并
   AddVisibleMesh 共享 mesh——drawcall 数从 "patch数×3" 降到 "3×LOD×可见档位"，
   wrapper 内存从 O(patch数) 降到 O(1)。
4. 需要解决：per-policy instance 缓冲分桶（主视口 + shadow 双采集互踩）、
   非 RVT 路径回退保留、共享 mesh 不投影的取舍。

### 4.4 规划：GPU-Driven LOD 与剔除

演进到完整 GPU-Driven 的步骤（依赖 4.3 的 instance 数据先行）：

1. **LOD 分配下沉 compute**：`UpdateLODAssignment` 的分圈逻辑改为 compute
   （patch AABB + 相机距离 → 写 instance 的 CurrentLOD），CPU 只按阈值同步
   结果或完全不再读回（消费端全在 GPU）。
2. **视锥剔除下沉**：已有 `FCullBounding` 通路，地形 patch 天然可用；
   配合 HZB 遮挡剔除（`TtGpuCullingNode` 已有 HzbPinIn 预留）。
3. **indirect 绘制**：cull 压缩 + `DrawIndexedInstancedIndirect`，
   复用 `TtGpuDrivenData` 现成三段式。
4. **多 policy 分桶**：instance 缓冲与 cull 结果按 policy 隔离后，
   阴影 pass 才能独立消费地形 instance（顺带解决"地形不投影"限制）。

---

## 5. 相邻系统

### 5.1 远景地形 VGDag (cluster DAG)

`CSharpCode/Bricks/Terrain/CDLOD/VGDag/`：独立迷你 RenderPolicy + 乒乓双缓冲（原型，未接入主渲染）。
资产由原生 Quark 烘焙（`TtQuarkTerrainBaker`，误差为精确竖直 L∞，单位米）。
`VgDagCull.compute` 按 group 一致规则做 LOD 选择（`VgDagLod.cginc`：
`Proj(G_gen) <= tau < Proj(G_par)`，tau 为像素阈值）+ 视锥剔除 + `InterlockedAdd`
压缩写 DrawClusters 与 indirect args，一次 `DrawIndexedInstancedIndirect` 绘制全部可见
cluster；VS 端 `VgDagDrawModifier.cginc` 用 `vInstanceId` 拉 per-instance cluster、
`vVertexID` 读 cluster 自带索引（每 cluster ≤128 三角，dummy patch 384 顶点），
超出 IndexCount 的顶点塌缩为零面积三角形。
注意：`TtGpuBuffer<uint/int/float>` 一律按 raw 创建，HLSL 端必须用 `ByteAddressBuffer`。
主图里远景只是一个普通 opaque mesh 走正规 gbuffer 采集。
迷你 policy 的 prepare 节点必须经输出 pin `AddLinker` 到 ending 节点并设 `RootNode`
（否则 `BuildGraph` 直接返回、`NodeLayers` 为 null，Tick 时 NRE），单测
`UTest_TtQuarkTerrainDag` 用 `BuildPrepareGraph` 校验这一点并离线编译 4 个 VGDag compute shader。
未验证项：GPU 上实际运行、`VgDagDrawModifier.cginc` 的编译、迷你 policy 独立命令队列与主图之间没有显式 fence。

### 5.2 草地 (Grass)

`UTerrainGrassManager` 把草实例压到 8 字节 `FVSGrassData`，VS 端
`DoGrassModifierVS` 贴地；实例密度受 patch CurrentLOD 调制。属于
"CPU 生成 + GPU 贴地"的半 GPU-Driven 形态。

### 5.3 GpuShading (程序化生成)

`Grapics/Pipeline/GI` 之外的 `GpuTerrainShading.cs` 用 RenderGraph compute
节点做地形 PGC 生成侧（侵蚀 / FlowMap / 汇水迭代），与本文档的绘制侧
GPU-Driven 互补。

### 5.4 统一 SVT（页表 + feedback + cook 期 tile）

`CSharpCode/Bricks/VirtualTexture/`：地形 height/normal/idmap 与通用 `.srv`
共享同一套稀疏虚拟纹理调度。`Feature_UseSVT` 打开后地形走页表间接采样
（关闭则直采 plain `Texture2D`）。旧的 RVT 路径已在 P5 收口时删除。

> 全链路细节（资产/cook → 建池 → 每帧驱动 → GPU 请求写入 → 回读 → tile 上传 → 页表回写）
> 见 **[SVT.md](SVT.md)**，本节只保留摘要与已知边界。

调度器实例由 `TtEngine.Instance.SvtManager` 持有（首次访问创建，`RegFinalCleanupAction`
随引擎释放），**不是静态单件**——引擎内的全局状态统一挂在 `TtEngine` 上，见
`CodingGuidelines.md` §13。

**成员登记（没有资产类型）**：SVT 成员全部是运行期登记的「动态成员」——
`TtSvtPool.AddDynamicTexture(TtSrView)` 返回 `TtSvtTexture`，页数据由源纹理
GPU→GPU 按页拷贝（地形 height/normal/idmap 走这条）。旧的 `.svt` 资产类型与
资产编辑器（`TtSvtAsset` / `TtSvtAssetEditor`）已删除；静态 `.svtile` 读盘能力
（`TtSvtPool.AddTexture` + `TtSvtileReader`）保留为库入口，无生产调用者。cook 期
`TitanCMD svtile` 仍可把 cooked `.dxt` 的 BC 块按 tile 转录进
`cache/cookedassets/svtile/{AssetId:N}.svtile`，`CookRuleVersion = 3`。

**全局件（`TtSvtManager`，全进程一份）**：

| 资源 | 规格 | 说明 |
|---|---|---|
| `PageTable` | `R32_UINT Texture2DArray`，32×32×512，6 级 mip | 值 = 池内线性物理格号 `phys`；`PageNotResident = 0xFFFFFFFF` |
| `Descs` | `FSvtDesc` 数组（`TtCpu2GpuBuffer`） | 下标 = 全局 texId，shader 侧 `SvtDescs[texId]` |

**池（每 format 一张 `TtSvtPool`）**：

| 资源 | 规格 | 说明 |
|---|---|---|
| `PageArray` | `Texture2DArray`，单 mip，每层 2176² = 16×16 个 136² 格 | 层数由预算推出（64MB/128MB 预算 → 7 层）；单 mip 是因为硬件 mip 会跨 tile 边界污染 |
| `PageArraySrv` | `ST_Texture2DArray` | 按格式族绑到 `SvtPoolR16F / SvtPoolRGBA8` |

CPU 侧：manager 维护页表镜像（每 mip 一张）+ 脏位；池维护 `mTileOwner` 占用表 +
LRU（`AllocTile` 线性扫 `mTileLastUse` 淘汰，`StatEvictions++`）+ 空闲格栈。
上传预算 `MaxUploadPerTick = 32` 页/帧/**池**，请求按 mip 降序排序，超预算留到下一帧；
页表只按脏的 `(mip, texId)` slice 重传（`subRes = mip * 512 + texId`）。

**采样（`SvtCommon.cginc`）**：运行期选池版 `SVT_Sample(texId, uv[, samp])` /
`SVT_SampleLevel(texId, uv, mip, samp)`；**知道格式族的调用方用编译期选池版**
`SVT_SampleLevel_R16F/_RGBA8`、`SVT_SampleMip_R16F/_RGBA8`、`SVT_SampleFamily_R16F/_RGBA8`
（由 `SVT_DEFINE_POOL_FAMILY(FAMILY, POOL)` 宏生成，池数组编译期绑死、无 `PoolFamily` 分支）。
内部 `SVT_SampleMipOrPool(pool, ...)` 先查页表（`SVT_LoadPage`），
未驻留逐级上溯祖先页（避免首帧/远处平板），命中后 `SVT_SamplePoolAt(pool, ...)`
把层内格号翻成 `(cellX, cellY)` 再取样；运行期版只是在这里按
`FSvtDesc.PoolFamily` 分派到 `SvtPoolR16F / SvtPoolRGBA8` 两个常量版本；
tile 自带 Border 圈，一次 `SampleLevel` 就完成跨页 bilinear，无需拼角点。
全链未命中回退 `missColor`（默认 `SVT_MISS_COLOR` 洋红）。地形只请求 mip0。
不用 HLSL 模板而用宏的理由：`template<uint FORMAT>` + 非类型参数要 SM6.6 以上的 DXC 才稳，
fxc（SM5.0）即便实参是编译期常量也不真特化；宏生成具名函数效果等价且新增族只加一行。

**feedback（`SvtFeedback.cs` + `SvtResolve.cginc`）**：PS 在 `GetMaterialId`
里调 `SVT_RequestPage` 写请求到 `RWByteAddressBuffer Scratch`：
`[0]`=计数，`4 + slot*16` 起每项 `TexId/Mip/PageX/PageY`，容量
`SVT_FEEDBACK_CAPACITY = 1024`。`SvtFeedbackStamp`（`R32_UINT Texture2DArray`
32×32×N）存帧戳做同帧同页去重（`InterlockedExchange`），页已驻留即早退。
每帧顺序固定为：

1. `Resolve` dispatch（上一帧 scratch → `OutList`，16 groups）；
2. `Reset` dispatch（清 scratch + 帧戳 `+1`）——必须在 resolve 之后，
   反过来会丢掉上一帧请求；
3. **隔帧** `AsyncFetchGpuData(OutList)` —— 同帧读会抢在 resolve 之前；
   回读的项逐个 `manager.RequestPage` 落成上传。

**地形两个池**：`HeightmapSvtPool`（`PXF_R16_FLOAT`，64MB）成员
`SvtHeight_` / `SvtWater_`，`ColorSvtPool`（`PXF_R8G8B8A8_UNORM`，128MB）成员
`SvtNormal_` / `SvtMtlId_`，每 level 各一，texId 全局递增登记（同源自动去重复用）。
feedback 由 manager 全局持有，绑定经 `TerrainMdfQueue.BindSvtResources` 的
`SvtFeedbackControl / Scratch / Stamp` 三个 binder 完成。

**验收口径**：日志 `SvtFeedback: {GetStatLine()} resident=../.. poolUploads=..
evictions=.. dispatches=..` 每 120 帧一行；`fetched>0 → applied>0 →
resident 增长` 是闭环判据，`fetched=0` 且 `resident` 已满说明全驻留短路生效。

**已知边界（P5 遗留，暂未迁移）**：地形材质层（`UTerrainMaterialIdManager`
的 diffuse/normal `Texture2DArray`）仍走阵列直采，没有进 SVT 成员。原因：

1. `TtSvtManager.mPools` 只按 format 分池（每族 shader 只声明一张池数组），
   无法为“地形材质”单独开一组成员组；
2. 池没有成员摘除 API，场景级贴图覆盖（`TtTerrainMaterialTextureOverride`）
   重建时会泄漏成员直到进程退出；
3. 层贴图是 BC 格式，而 `AddDynamicTexture` 只支持未压缩格式，失败层
   做不了 1×1 占位，`texId == 材质下标` 的对齐会被打破；
4. 页表 mip 链上限 `PageMipCount <= 6` 且没有 aniso，直接替换会让远处地形
   比现状更早触发 mip 钳制 / 失去各向异性过滤，需要单独做画质评估。

后续若要推进，先补「按 owner 分组的成员组 + 成员摘除 + 材质下标→texId 映射
buffer」，再替换 shader 里 `GetTerrainDiffuse / GetTerrainNormal` 的阵列采样。

---

## 6. 演进路线汇总

| 阶段 | 内容 | 依赖 |
|---|---|---|
| P0（已完成） | FVSInstanceData + TtInstanceModifier + GpuCullingNode 三类 batch + GPU instance culling | — |
| P1 | 地形静态共享 batch（§4.3）：wrapper 内存 O(patch数)→O(1)，drawcall O(patch数×3)→O(3×LOD) | per-policy instance 分桶 |
| P2 | 地形 LOD 分配 + 视锥/遮挡剔除下沉 compute，indirect 绘制 | P1 的 instance 数据形态 |
| P3 | 阴影/多视口 instance 消费（地形投影）、HitProxy per-instance 拾取 | P1/P2 |
| P4 | 与 VGDag 远景 cluster 路径统一 instance/cull 基建 | P2 |
| SVT（已完成） | 统一稀疏虚拟纹理（§5.4）：页表间接采样 + PS feedback + cook 期 `.svtile`；地形 height/normal/idmap 迁移，开关 `Feature_UseSVT` | — |

**设计不变量（改动时必须保持）**：

1. 下游遍历 VisibleMeshes 必须跳过 `EDrawMode.Instance` 条目；
2. batch 的 instance push 必须在 `TtGpuCullingNode` Tick（采集消费点）之后、
   Commit 之前完成，且每帧先 Reset；
3. instance buffer 的 flush 点与数据写入收敛在同一处，不在消费端补 flush
   （RVT 槽表同款教训）；
4. 新增 per-instance 参数只能占用 `UserData/UserData2/Scale_Pad` 空余槽位，
   改布局需同步 shader `GetInstanceData` 消费端。
