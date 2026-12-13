# SVT — 统一稀疏虚拟纹理：加载 / 激活 / 使用全链路

> **状态**: 已落地 (P0~P5 完成)。地形 height / waterheight / normal / materialid 四张
> 程序化图已迁到 SVT；材质贴图可通过 `.srv` 的 `IsSvt` 开关自动登记进 BC 池（§3.2.1）。
> `Feature_UseSVT` 关闭时退回 plain `Texture2D` 直采。
> **范围**: `CSharpCode/Bricks/VirtualTexture/` + `CSharpCode/NxRHI/SvtTileFile.cs` +
> `enginecontent/Shaders/Bricks/VirtualTexture/` + `Bricks/Terrain/CDLOD/`。
> **上位文档**: `GpuDriven.md` §5.4（摘要 + 已知边界）、`CodingGuidelines.md` §13（所有权规则）。
> **本文回答的问题**: 一张纹理从磁盘到 GPU 采样中间经过什么；GPU 怎么发现"哪张纹理的哪个页"
> 缺了；缺页请求怎么变成一次 tile 上传；上传/淘汰/页表回写的时序在哪。

---

## 0. 一句话与名词表

一句话：**SVT 不用硬件虚拟纹理，而是"单 mip 物理页池 + R32_UINT 页表 + 手工间接采样"**。
shader 采样时先查页表拿物理格号，未驻留就把 `(texId, mip, pageX, pageY)` 写进请求 buffer；
CPU 隔几帧把请求读回来，按页从 `.svtile`（静态）或源纹理（动态）拷 tile 进池，再回写页表。

| 名词 | 含义 | 代码 |
|---|---|---|
| 池 `TtSvtPool` | 一 format 一张物理页池，所有成员共享；池再按**格式族**（`ESvtPoolFamily`：RGBA8/R16F/BC1/BC3/BC5/BC7…）索引，因为 shader 每族只声明一张 `Texture2DArray` | `SvtPool.cs` |
| 成员 `TtSvtTexture` | 池内一张虚拟纹理，占页表一个 slice | `SvtPool.cs` |
| `texId` | 成员在池内的序号，**同时是页表 slice 号、`SvtDescs` 下标** | 三条恒等式 |
| 页 / page | `(mip, tx, ty)` 的格子，格宽 `TileSize` texel | — |
| tile | 实际存盘/拷贝的像素块，边长 `TileSize + Border*2` | `.svtile` |
| `phys` | 池内物理格号（线性），`physX = phys % TilesPerRow` | 页表存的值 |
| `PageNotResident` | `0xFFFFFFFF`，页表里表示缺页 | 两侧同值 |
| 描述表 `SvtDescs` | `StructuredBuffer<FSvtDesc>`，一条成员一项 | `FSvtDesc` |

`texId` 的三条恒等式（改任何一条都要同步三处）：

1. `FSvtDesc.Slice == texId`（页表 ArraySlice）；
2. `DescBuffer` 第 `texId` 项 == 该成员描述（`PushData` 顺序追加）；
3. terrain 的 patch 参数 `HeightMapTexID / NormalMapTexID / MaterialIdTexID`
   （或 instancing 的 `FVSInstanceData.UserData.xyz`）就是 `texId`。

---

## 1. 磁盘侧：资产与 cook 产物

### 1.1 三种文件

| 文件 | 内容 | 读取方式 |
|---|---|---|
| `xxx.srv` | 原始贴图资产（XND 描述 + 源图引用） | 资产系统 |
| `cache/cookedassets/texture/{AssetId:N}.dxt` | cooked 整图，逐 mip 的 BC 块 | `TtXndHolder.LoadXnd` 整文件 |
| `cache/cookedassets/svtile/{AssetId:N}.svtile` | 按页切好的 tile + 页号索引 | **按页 `TtRes2Memory`（F2M）窗口读取** |

`.svtile` 必须独立于 `.dxt`：`.dxt` 是整文件 XND 解析，做不到按页随机读。

`.svtile` 的读**不走 System.IO**：`TtSvtileReader` 用 `TtRes2Memory`（C++ 的 F2M）打开，
与 `.srv/.dxt` 同一条资源入口——OS 文件 / apk / mounted tpak 由平台实现决定，
所以资产被打包后（System.IO 读不到）依然能读。每次取一段是
`GetMemory(offset,size)` → `Ptr` 的一次 seek+read 窗口 → `Marshal.Copy` → `Free`，
header(128B) 与 index 在打开时各读一次并常驻托管内存，tile 按页偏移再读。
写盘仍是 cook 期宿主行为，但前后必须夹 `TtRes2Memory.OnBefore/AfterWriteFile`，
否则已开着的 F2M 会继续供应旧切片、甚至用旧句柄挡住重写。

### 1.2 `.svtile` 布局（`SvtTileFile.cs`）

```
[Header 128B][Tile0][Tile1]...[TileN-1][Index uint64 × N]
```

- 头字段：`Magic "SVT1" / Version / Format / TileSize / Border / MipCount / TexW / TexH /
  TileColsX[16] / TileColsY[16] / DataOffset / IndexOffset / IndexCount / TileBytes /
  RowBytes / TileRows / BlockBytes / Flags(bit0=BC, bit1=sRGB)`。
- **页号（线性）**：`pageId = MipBase(mip) + ty * TileColsX[mip] + tx`，
  `MipBase(mip) = Σ 前序 mip 的 tile 数`（`EncodePage / DecodePage`）。
- 每 tile 定长 `TileBytes = align(RowBytes * TileRows, 64)`，所以索引只是冗余校验 + 变长预留。
- 只接受 **BC 压缩**格式（`BlockBytes != 0`），且 `TileSize % 4 == 0`、`Border % 4 == 0`（块对齐）。

### 1.3 cook 期切片（`TtSvtileWriter`）

**只转录不重压**：从 cooked `.dxt` 的 `DxtMips/Face0/DxtMip{n}` 读整图块字节，
按 tile 块网格切片 → 写盘，保证 `.svtile` 与 `.dxt` 逐字节一致。

border 的来源就是切片时**向外多取一圈**：

```
blockX0 = tx * (TileSize/4) - Border/4
blockY0 = ty * (TileSize/4) - Border/4
```

越界处 `BuildTile` 按 block 做 clamp 复制（`sx<0 → 0`，`sx>=cols → cols-1`），
所以 tile 自带 tile 内可用的 clamp-to-edge 边缘，跨页 bilinear 不会采到邻格。

入口：`TitanCMD svtile`（`Module/TitanCMD/Command/TSvtile.cs`）→
`TtTextureCookManager.CookSvtile`（缺 `.dxt` 时先 `Cook`）。

写完后会做一次**回读自检**：引擎进程里（`TtRes2Memory.Available`）用运行时同一条读取路径
（`TtSvtileReader` → F2M）把每页读回来和刚切出的字节逐字节比对。这样切片错误、
`OnAfterWriteFile` 没让 F2M 失效（重 cook 后仍读到旧切片）都会当场让 cook 失败，
而不是等到运行期才表现为洋红/错图。纯托管单测没有 F2M，跳过这一步。

### 1.4 复用与失效（`TtTextureCookManager.IsSvtileValid`）

同时满足才复用：① `.svtile` 能被读开（走 F2M，打包资产也算）；② `.svtile` 不早于 `.dxt`（仅宿主文件系统可比，打包后跳过）；
③ 头里的 `TileSize / Border` 与本次请求一致；
④ 头里的 `Format / TexW / TexH / MipCount` 与 cooked desc 一致。
运行时若打不开，`TtSvtPool.AddTexture` 会**就地补一次 cook**再重试（编辑器即点即用）。

---

## 2. 运行时对象

### 2.1 所有权链

```
TtEngine (partial, SvtManager.cs 文件尾)
  └─ TtSvtManager       首次访问 lazy 创建, RegFinalCleanupAction 随引擎 Dispose
       ├─ PageTable / PageTableSrv / Descs / Feedback   全局唯一 (全进程一份)
       ├─ List<TtSvtTexture> mTextures                  texId = 全局下标 (0..511)
       ├─ Dictionary<EPixelFormat, TtSvtPool>           一 format 一池 (池只拥有物理页数组)
       ├─ TtSvtPool[] mFamilyPools                      族 → 池 (shader 按族绑定; 同族第二个池后者胜)
       │    └─ TtSvtTexture[]                          本池成员 (只做 LRU / 预算 / 上传)
       │         ├─ TtSvtileReader  (静态成员, 持有 FileStream)
       │         └─ ITexture SrcTexture (动态成员, 归调用方所有, 池不释放)
       └─ List<RName> mPendingSrv                       待登记 srv 队列 (加载线程入队, Tick 消费)
```

不入单件、不挂 `ITickable`：每帧由**需要 SVT 的渲染节点**显式调
`TtEngine.Instance.SvtManager.Tick()`（`CodingGuidelines.md` §13）。

### 2.2 池内资源

| 资源 | 归属 | 规格 | 说明 |
|---|---|---|---|
| `PageTable` | **manager 全局** | `R32_UINT Texture2DArray`，`MaxPageGrid² × MaxTexIds`（32×32×512），`PageMipCount=6` 级 mip | 值 = `phys`；`0xFFFFFFFF` = 缺页。R32_UINT 只能 `Load`，不能采样 |
| `PageTableSrv` | manager 全局 | `ST_Texture2DArray` | slice = 全局 `texId`，subRes = `mip * MaxTexIds + texId` |
| `Descs` | manager 全局 | `TtCpu2GpuBuffer<FSvtDesc>`，`BFT_SRV` | 下标 = 全局 `texId`，登记后 `Flush2GPU(null)` 立即生效 |
| `Feedback` | manager 全局 | Control(SRV) / Scratch(UAV) / Stamp(UAV) | 只有 PS 采样点会写；详见 §5.4 |
| `PageArray` | 每 format 一池 | `Texture2DArray`，`PoolEdge² × Layers`，**单 mip** | 每层 `TilesPerRow² = 256` 个 `TileEdge²` 格。禁用硬件 mip：跨 tile 边界降采样会污染邻页 |
| `PageArraySrv` | 每 format 一池 | `ST_Texture2DArray` | 采样端默认 `Samp_SvtLinear`（clamp） |

CPU 侧镜像：

| 字段 | 归属 | 作用 |
|---|---|---|
| `mCpuPageTable[mip][texId*W*W + y*W + x]` | manager | 页表镜像（上传源 + 驻留判断），`W = MaxPageGrid >> mip` |
| `mPageTableDirty[mip*MaxTexIds + texId]` | manager | 该 `(mip, texId)` 需要对 GPU 重传 |
| `mTileOwner[phys]` / `mTileLastUse[phys]` | 池 | 物理格占用者 key（`texId/mip/tx/ty` 打包）/ LRU 时间戳 |
| `mFreeTiles`（栈） | 池 | 空闲物理格 |
| `mRequests` + `mRequestOrder` | manager | 请求去重集合 + 入队顺序 |

### 2.3 容量推导（`CreateGpuResources`）

```
tileBytes  = align(TileEdge * rowBytes, 64)      // rowBytes = TileEdge * bpp (动态) 或头里的 RowBytes (静态)
layerBytes = tileBytes * LayerTiles                 // LayerTiles = 256 格/层
Layers     = clamp(poolMB * 1MB / layerBytes, 1, MaxLayers=64)
Capacity   = Layers * LayerTiles                    // 物理格总数
PoolEdge   = TilesPerRow * TileEdge = 16 * 136 = 2176
```

地形实测（tile 128 + border 4 → `TileEdge = 136`，`layerBytes` = 36992B/73984B × 256）：

| 池 | 格式 | 预算 | tileBytes | layerBytes | Layers | Capacity | 池尺寸 |
|---|---|---|---|---|---|---|---|
| `HeightmapSvtPool` | `PXF_R16_FLOAT` | 64 MB | 36 992 B | 9 469 952 B | 7 | 1792 | 2176×2176×7 |
| `ColorSvtPool` | `PXF_R8G8B8A8_UNORM` | 128 MB | 73 984 B | 18 939 904 B | 7 | 1792 | 2176×2176×7 |

（`floor` 取整：64 MiB / 9.03 MiB = 7.08 → 7 层；两池恰好都是 7 层。）

页表 mip 链：`PageMipCount = 6`（`1 + log2(MaxPageGrid = 32)`，全局常量）。
静态成员的 mip 数超过 6 时夹紧到 6（更粗层级共用最后一级）；动态成员只有 mip0。

---

## 3. 加载与激活

### 3.1 开关：一处配置、两侧分支

`TtEngine.Config.Feature_UseSVT`（默认 `false`，`Base/Engine.cs`）：

- **C# 侧** 十余处 `if (Config.Feature_UseSVT)`：建池、srv 自动登记、成员登记、请求、Tick、绑定、编辑后重灌；
- **shader 侧** 由 `GpuDevice` 把全局宏 `FEATURE_USE_SVT=1` 加进 `GlobalEnvDefines`
  （仅当 `caps.IsSupportSSBO_VS`——SVT 依赖 VS 里读 `StructuredBuffer<FSvtDesc>`），
  `TerrainCDLOD.cginc` 内 `#if defined(FEATURE_USE_SVT)` 切 SVT / plain 两条采样。

也就是说：**SVT 的"激活"是一次全局宏置换，运行期不能逐节点开关**。

### 3.2 两条登记路径

| 路径 | 页数据来源 | 现在谁在用 |
|---|---|---|
| **动态成员** | 运行期 GPU 纹理 → 按页 GPU→GPU 拷贝（要求未压缩、同 format） | 地形四张程序化图（渲染产物，`FamilyOf` → RGBA8 / R16F 族） |
| **静态成员** | cooked `.svtile`（只含 BC 块）→ 按页读盘上传 | `TtSrViewAMeta.IsSvt = true` 的 `.srv` 贴图（材质贴图，BC1/BC3/BC5/BC7 族） |

两条路径由**格式**天然分开：`.svtile` 只写 BC 块压缩，`CopyTextureRegion` 只认未压缩同格式，
所以「未压缩 → 动态 / BC → 静态」不是可选项而是物理约束。

#### 3.2.1 srv 资产的自动登记（`IsSvt`）

`.srv` 的 `.ameta`（`TtSrViewAMeta`）上有一个属性面板可见的开关 `IsSvt`：

```
（编辑器）贴图资产属性 → SVT → IsSvt = true
  └─ .srv.ameta 落盘 IsSvt
（运行时）贴图首次加载 → TextureManager.GetTexture 完成 → SvtManager.RegisterSrvAssetIfMarked(rn)
  ├─ ameta.IsSvt == false / Feature_UseSVT 关闭 → 什么都不做
  └─ ameta.IsSvt == true → RegisterSrvAsset(rn)（只入队, 任意线程安全）
Tick()（渲染线程）
  └─ ProcessPendingSrv()
      └─ RegisterSrvAssetNow(rn)
          ├─ LoadEffectivePictureDesc（没有就先 Cook）
          ├─ FamilyOf(format)；非 BC → 告警 "svtile 只接受 BC" 并放弃
          ├─ GetOrCreatePool(format, SrvPoolSizeMB(=64))
          └─ pool.AddTexture(rn, streaming:true, forceResidentMips:0)   // 不预驻留, 靠 PS feedback
              └─ 缺 .svtile 时先 CookSvtile 再打开（编辑器即点即用）
```

登记点放在 `TextureManager.GetTexture` 的**首次加载**分支（而不是只看 `TtSrViewAMeta.GetAsset`）：
材质取贴图走 `TextureManager` / `RName.GetAsset` 两条路，`GetTexture` 是它们的汇合点。

线程模型：加载发生在 AsyncIO 线程，建池/建 GPU 资源只能在渲染线程 →
`RegisterSrvAsset` 只做 `lock` 入队，真正的活留给 `Tick`。
`Tick` 的调用点有两处：地形渲染节点（`Terrain.UpdateSVT_OnRenderThread`）与
材质绑定（`TtSvtMaterialBinding.Bind`，纯材质场景没有地形也必须推进驻留；同帧去重）。

材质节点拿 texId：`Material.UpdateSvtTextureUniforms` 用资产名 `TryGetTexId` 回填
`cbPerMaterial.SvtTexId_<VarName>`；查不到（还没 Tick 过 / 登记失败）就不写，CBuffer 保持 0。

### 3.3 地形路径的完整启动链

```
TtTerrainSystem.Initialize(terrainMaterial, mipLevel)          Terrain.cs:31
 ├─ HeightmapSvtPool = SvtManager.GetOrCreateDynamicPool(PXF_R16_FLOAT, 64)
 ├─ ColorSvtPool     = SvtManager.GetOrCreateDynamicPool(PXF_R8G8B8A8_UNORM, 128)
 └─ feedback 由 manager 统一持有 (全局一份), 不再逐池开启
```

此时池只是"参数对象"，GPU 资源还没建。首批资源由**第一个成员登记**触发：

```
（每个可见 patch 每帧都会摸到 setter）
TerrainLevel.GetHeightmapSVT / GetNormalmapSVT / GetMaterialIdSVT ……   TerrainLevel.cs:251+
 └─ EnsureSvtMembers()                                  // 热路径提前返回, 不构造字符串
     └─ RegisterSvtMember(ref member, pool, srv, debugName)             TerrainLevel.cs:199
         ├─ member 已存在且同池: 源没换 → 直接返回; 换了 → pool.ReplaceDynamicSource(...)
         └─ 首次: pool.AddDynamicTexture(srv, name, streaming:true, out msg)   SvtPool.cs:390
             └─ AddDynamicTextureCore                                    SvtPool.cs:406
                 ├─ 校验: 池 format == 源 format; 未压缩 (BytesPerTexel != 0)
                 ├─ 去重: SrcOwner 相同 → 复用; 同名同尺寸 → 接管 (level 卸载重建)
                 ├─ grid = ceil(size / TileSize)，必须 ≤ 32
                 ├─ 首成员: CreateGpuResources(...)                      // 建本 format 的 PageArray + CPU 镜像
                 ├─ SvtManager.RegisterTexture: 分配全局 texId
                 ├─   Descs.PushData(new FSvtDesc{ Slice = texId, PoolFamily, ... }); Flush2GPU(null)
                 ├─   该 texId 的整条 mip 链页表置 PageNotResident 并上传
                 └─ 返回 tex
         └─ pool.PreloadMember(tex)                        // 不走每帧预算, 一次灌满 mip0 全部页
```

**首帧全驻留**是故意的：PS feedback 要 2~3 帧后才建立，先让画面不出现洋红。
颜色池一个 level 的两张图（normal + idmap）各 `ceil(1024/128)² = 8×8 = 64` 页，
预载 128 页 ≈ 9.5 MB；高度池同理。

### 3.4 登记侧不变量

1. **同池同格式**：`CopyTextureRegion` 是物理字节拷贝，格式不一致直接 `COPYTEXTUREREGION_FORMATMISMATCH`；
2. **动态成员只支持未压缩格式**（`BytesPerTexel` 白名单），BC 不能 `AddDynamicTexture`；
3. **页网格 ≤ `MaxPageGrid = 32`**，即该池单张纹理最大 `32 × TileSize`；
4. **同一成员重登记不新增 slice**：走 `ReplaceDynamicSource`（换拷贝源 + `ResyncMember` 重灌已驻留页），
   否则每次地形编辑重建 SRV 都会吃掉一个 texId，512 格很快耗尽；
5. **尺寸不能变**：`ReplaceDynamicSource` 遇到宽高变化会告警并保留旧源（页网格会变，当前池不支持）。

### 3.5 地形编辑后的重灌

雕刻/材质笔刷改了源纹理内容 → `TerrainEdit.MarkHeightmapSvtDirty / MarkNormalmapSvtDirty`、
`TerrainMaterialEdit.MarkMaterialIdSvtDirty` → `pool.ResyncMember(tex)`：
只重灌**已驻留**的页（未驻留的下次 `EnsurePage` 自然拿到新内容），走一次 `FTransientCmd(QU_Transfer)`。

---

## 4. 每帧驱动顺序（渲染线程）

```
TerrainNode.OnGatherVisibleMeshes_OnRenderThread                      TerrainNode.cs:1174+
 ├─ FrustumCull → VisiblePatches
 ├─ foreach patch: patch.RequestSvtPages_OnRenderThread()             Patch.cs:138
 │     └─ Level.RequestSvtPages(u0,v0,u1,v1)   // patch 的 level-UV 矩形
 │         └─ 4 × pool.RequestRect(member, u0,v0,u1,v1, mip:0)        // CPU 侧页请求
 ├─ Terrain.UpdateSVT_OnRenderThread()                                Terrain.cs:88
 │     └─ TtEngine.Instance.SvtManager.Tick()      // 按 CurrentTickFrame 去重, 一帧只跑一次
 │         └─ foreach pool: pool.Tick()                               SvtPool.cs:763
 └─ …之后才记录地形的 drawcall（绑定 + 采样 + feedback 写入）
```

**Tick 在 draw 之前**，所以本帧补进来的页当帧就能被看到（上传走 `FTransientCmd(QU_Transfer)`）。
纯材质场景没有地形节点，由 `TtSvtMaterialBinding.Bind` 调 `Tick()`（同帧去重，地形已跑过就是 no-op）。

`TtSvtManager.Tick()` 的固定 7 步：

0. `ProcessPendingSrv()` —— 消费新加载的 `IsSvt` srv（建池/AddTexture），**必须在 `mPools.Count` 判断之前**：
   纯材质场景首帧可能刚建出第一个池；
1. `Feedback?.TickOnRenderThread(this)` —— **必须在处理请求之前**：
   把上一轮异步回读的缺页灌进请求表，同帧就能进预算；
2. 无请求时：只把脏页表刷一遍（淘汰会标脏），返回；
3. 请求按 **mip 降序**排序（粗 mip 优先，祖先页先就位 → 回落画面不出现大片缺页）；
4. 逐请求 `pool.EnsurePage(...)`，**预算按池算**（每池 `MaxUploadPerTick = 32` 页/帧；
   一个池用满不影响另一个池）；超预算的请求**留到下一帧**（CPU 侧可能只请求一次，不能丢）；
5. 全部页上传、页表回写共用一次 `FTransientCmd(QU_Transfer, "SvtUpload")`；
6. `FlushPageTable(cmd)` —— 只重传脏的 `(mip, texId)` slice，不做整片重传。

`TtSvtFeedback.TickOnRenderThread` 内部顺序（见 §5.4）：
`EnsureInit → DrainInbox → (每 120 帧打统计) → SubmitResolveAndReset → ScheduleFetch`。

---

## 5. GPU 侧：谁产生请求、请求的是什么

### 5.1 采样即寻址（没有硬件 VT）

`SVT_SampleMip(d, pixelMip0, mip, samp)`（内部函数，对外只用 `SVT_Sample / SVT_SampleLevel`）：

```
page   = clamp(floor(pixelMip0 * 2^-mip / TileTexels), 0, grid(mip)-1)
phys   = SvtPageTable.Load(int4(page, d.Slice, mip))      // ← 只有这一次间接寻址
未命中 → 逐级上溯 (mip-1, page>>1)；全链都没有 → SVT_MISS_COLOR(洋红)
hit    → local   = pixelMip0 * 2^-hitMip - hitPage * TileTexels
         poolPos = cell * TileEdge + Border + local          // cell 由 phys 解出
         return SvtPoolR16F/RGBA8/BCn.SampleLevel(samp, poolPos / PoolEdge, 0)   // 族由 d.PoolFamily 或编译期入口决定
```

要点：

- **池是单 mip**，采样永远 `SampleLevel(..., 0)`；mip 是 shader 用 `ddx/ddy` 手工算的，
  再用"两级 lerp"（`SVT_Sample`）模拟 trilinear；
- `local` 已是"相对页左边缘的连续像素坐标"，texel 中心就是 `i+0.5`，**不能再加 0.5**；
- 加 `Border` 后采样点落在 tile 的 payload+border 区域内，配合 clamp sampler，
  bilinear 的 4 个 tap 不会踩到相邻物理格；
- 页表值 `0xFFFFFFFF` 兼具"缺页标记"和"请求触发条件"。

### 5.2 请求里的"哪张纹理"从哪来

shader 全程用 `texId`（= 页表 slice）定位成员，`texId` 由 drawcall 参数传入，两条来路
（由 `cbPerPatch.UsePatchRVTParams` 区分，是 cbuffer 常量，无分叉开销）：

| 来路 | 场景 | 字段 |
|---|---|---|
| `cbPerPatch` 直传 | 无 `TtGpuCullingNode` 的 policy（如 `deferred_simple`） | `HeightMapTexID / NormalMapTexID / MaterialIdTexID` |
| `FVSInstanceData` | 走 instancing（`TtTerrainInstanceMdfQueue`） | `UserData.x = height(或 water) / y = normal / z = materialid`，`UserData.w = LOD` |

C# 侧填值：`TerrainMdfQueue.BindSvtResources`（cbPerPatch）与
`SetInstanceData`（instance），都来自 `Level.GetXxxSVT().TexId`，登记失败时回落 `0`
（slice 0 永远合法）。

### 5.3 缺页 → 请求写入（`SVT_RequestPage(texId, uv)`）

三件套（`SvtFeedbackControl / SvtFeedbackScratch / SvtFeedbackStamp`）与 `SvtPageTable` 同级
声明在 `SvtCommon.cginc`，**调用方不再透传**：VT 只 include 一个文件，请求就一句
`SVT_RequestPage(texId, uv)`。

```hlsl
void SVT_RequestPage(uint texId, float2 uv)
{
    FSvtDesc d = SvtDescs[texId];
    page = SVT_PixelToPage(d, uv * TexSize);                       // mip0 页
    if (SVT_LoadPage(d, 0, page) != 0xFFFFFFFF) return;            // ① 已驻留, 早退

    stampNow = SvtFeedbackControl.Load(0);                        // ② 本帧帧戳
    InterlockedExchange(SvtFeedbackStamp[uint3((uint2)page, d.Slice)], stampNow, prev);
    if (prev == stampNow) return;                                  //    同帧同页只入列一次

    slot = SvtFeedbackScratch.InterlockedAdd(0, 1);               // ③ 追加 (容量 1024)
    if (slot >= SVT_FEEDBACK_CAPACITY) return;
    off = 4 + slot*16;
    SvtFeedbackScratch.Store(off+0, texId);                        // ④ 这就是"哪张纹理"
    SvtFeedbackScratch.Store(off+4, 0);                            //    mip: 地形只请求 mip0
    SvtFeedbackScratch.Store(off+8, page.x);
    SvtFeedbackScratch.Store(off+12, page.y);
}
```

`SvtFeedbackControl` 在 PS 侧是只读 `ByteAddressBuffer`；Reset CS 另有一个 `SvtFeedbackControlRW`
写视图（见 `SvtResolve.cginc`）——同一次编译里同名不能声明成两种类型。未绑定三件套时
SRV 读回 0 / UAV 写入被丢弃，只是这一帧不收集请求，不破坏画面。

调用点只有一处：**PS 的 `GetMaterialId(uv, texId)`**（`TerrainCDLOD.cginc:166`）。

为什么只有 PS 有 feedback：

- `GetMaterialId` 每个像素被调 **4 次**（diffuse/normal 各取 4 个 UV 偏移角点），
  stamp 帧戳去重把 4 次压成最多 1 条，否则 1080p 一帧就能顶穿 1024 容量；
- **VS 不能写 UAV**，且 `SVT_TerrainHeight`（VS 采样高度）没有 `ddx/ddy`，
  所以高度/waterheight/normal 的驻留完全由 §4 的 **CPU patch 矩形请求**保证；
- feedback **全局一份**（`TtSvtManager.Feedback`，`EnsureGpuResources` 时 lazy 建），
  不按池开：`SVT_RequestPage` 里的页表查询用全局名 `SvtPageTable`，成员按 `FSvtDesc.PoolFamily`
  自己找池，所以一条请求链天然跨池。

### 5.4 请求如何回到 CPU（`SvtFeedback.cs`）

缓冲布局（全部 raw / ByteAddress 视图，与 shader 逐字节一致）：

```
Control   [0] = 帧戳（Reset 每帧 +1，PS 读出来做 stamp 值）
Scratch   [0] = 计数；4 + slot*16 起每项 TexId/Mip/PageX/PageY      （PS 写）
OutList   与 Scratch 同尺寸                                          （回读源）
StampTable  R32_UINT Texture2DArray 32×32×MaxTexIds(=512)，值 = 最近请求帧戳
```

容量 `SVT_FEEDBACK_CAPACITY = 1024`，`Scratch/OutList` 各 `1 + 1024*4` 个 uint，
建缓冲时**必须零初始化**（否则 `scratch[0]` 是随机大数，resolve 会去拷一片垃圾请求）。

渲染线程每帧：

1. `DrainInbox(owner)`：把上一轮异步回读的 `(texId,mip,px,py)` 逐个 `owner.RequestPage(...)`；
2. `Resolve` dispatch（`CS_SvtFeedbackResolve`，`ceil(1024/64)=16` groups）：
   `Scratch → OutList`，按容量截断；
3. `Reset` dispatch（`CS_SvtFeedbackResetScratch`，1 group）：`Control[0]++`、`Scratch[0]=0`。
   **必须在 resolve 之后**，反过来会丢掉上一帧请求；
4. `ScheduleFetch()`：`mFetchInflight` 守卫 + `mFetchDelay` 隔帧，
   避免同帧读抢在自己提交的 resolve 前面；`AsyncFetchGpuData(OutList)` 成功后把
   `count` 与每项入 `mInbox`（`ConcurrentQueue`）。

从"PS 写一条请求"到"落成上传请求"约 **3 帧**（写在第 N 帧的 draw 里：
第 N+1 帧 Tick 时 resolve，N+2 发起异步读，N+3 drain 并进预算）。
这就是为什么地形不能只靠 feedback——首帧和 VS 采样都得有 CPU 矩形请求兜底。

---

## 6. 从请求到 tile 上传

### 6.1 `RequestPage`（CPU，幂等）

```
mip 钳到 PageMipCount-1；越界 page 直接丢
页已驻留 → 返回（feedback 每帧重复报同一批缺页，没有这个短路会白跑预算）
mRequests.Add(key) 成功才入 mRequestOrder 并 StatRequests++
key = (texId<<40) | (mip<<32) | (ty<<16) | tx      // 16 位页号, 32×32 足够
```

### 6.2 `EnsurePage(cmd, tex, mip, tx, ty, fillAncestors)`

```
已驻留 → 只刷新 mTileLastUse, 返回 false
fillAncestors && mip > 0 → 递归 (mip-1, tx>>1, ty>>1)   // 祖先先就位, StatAncestorFills++
phys = AllocTile()                                        // 失败 → 放弃本页
UploadTile(...) 失败 → 归还 phys
成功 → 页表槽写 phys、`Owner.MarkPageTableDirty(mip, texId)`、`mTileOwner[phys] = key`、StatUploads++
```

`AllocTile`：优先弹 `mFreeTiles`；空了就线性扫 `Capacity` 个格子做 **LRU 淘汰**——
把被淘汰页在页表里标回 `PageNotResident`、`Owner.MarkPageTableDirty(该页 mip, texId)`、`StatEvictions++`。
池容量是几千格，单帧最多淘汰 32 次，线性扫可接受。

### 6.3 `UploadTile` 两条数据源

**静态成员**（`.svtile`）：

```
pageId = hdr.EncodePage(mip, tx, ty) → Reader.ReadTile(pageId)      // 同步 FileStream seek + read
PageArray.UpdateGpuData(cmd, subRes=layer, p, footprint)
   fp.X = physX * TileEdge; fp.Y = physY * TileEdge; fp.Width = fp.Height = TileEdge
   fp.RowPitch = hdr.RowBytes; fp.TotalSize = RowBytes * TileRows
```

当前是**渲染线程同步读盘**（单帧 ≤ 32 页）；将来要挪到 AsyncIO 的话，
`ReadTile` 是唯一的落点。`.svtile` 的 `RowBytes/TileRows/BlockBytes` 在 `AddTexture` 时
已与池建立的一致性校验（`tileBytes / blockBytes` 不匹配直接拒绝）。

**动态成员**（`UploadTileFromSource`）：只支持 `mip == 0`，其余层级靠采样端祖先回落。

```
源矩形 = 页矩形向外扩 Border:  ox = tx*TileSize - Border, oy = ty*TileSize - Border
SplitClampedAxis 把 [ox, ox+TileEdge) 按 [0, srcW) 切成最多 3 段（左真实 / 中真实 / 右外推）
→ 最多 3×3 = 9 块; 外推段只取 1 列(行)源, 逐列(行)复制成相同边界值 → clamp-to-edge
每块一次 ICopyDraw(CDM_Texture2Texture).Commit
```

两条硬约束：

1. **必须走 `ICopyDraw`，不能直接 `cmd.CopyTextureRegion`**：只有 `ICopyDraw::Commit`
   会插 `GRS_CopyDst / GRS_CopySrc` 子资源状态转换，直接调会让池纹理留在旧状态，
   D3D12 直接断言；
2. **越界 box 不能交给 D3D12**（未定义行为），所以按 clamp 拆分；
   内部页只有 1 块，只有纹理四边的页才会拆成多块。

### 6.4 页表回写（`FlushPageTable` → `UploadPageTableMip`）

```
subRes = mip * MaxTexIds + texId                  // MipLevels>1 时的标准公式
只上传该成员自己的网格: gridW = max(1, 32 >> mip)，从 CPU 镜像取 texId 起始的 gridW² 个格
footprint: X=0, Y=0, Width=Height=gridW, RowPitch=gridW*4, TotalSize=gridW²*4
```

页表本身很小（32×32×4B/slice = 4KB），所以"整片重传自己的网格"成本可控；
网格外的区域采样端按 `grid` 钳制，永远不会读到。

### 6.5 驻留统计与验收

`TtSvtFeedback` 每 120 帧打一行：

```
SvtFeedback: feedback fetched=.. applied=.. lastFetch=.. lastApply=.. pending=..
             resident=../<两池容量之和> poolUploads=.. lastTick=.. evictions=.. texIds=../512
```

闭环判据：`fetched > 0 → applied > 0 → resident 增长`；
全驻留时 `fetched = 0` 是正常的（`SVT_RequestPage` 第一步就早退）。
统计入口：`TtEngine.Instance.SvtManager.GetPoolStatLine()`（日志 / 编辑器共用同一批计数）。

---

## 7. 采样端细节（`SvtCommon.cginc`）

> 下文 `_Xxx` 后缀是**池族**：`_R16F / _RGBA8`（地形渲染产物）与 `_BC1 / _BC3 / _BC5 / _BC7`（材质贴图）。
> 表中为省版面只展开 `_R16F / _RGBA8`，BCn 组同名同参，由 `SVT_DEFINE_POOL_FAMILY` 批量生成（§7.1）。

| 函数 | 用途 |
|---|---|
| `SVT_Sample(texId, uv[, samp])` | 自动 mip + 两级 lerp（依赖 `ddx/ddy`，只能在 2×2 quad 内、非发散分支调用）；单入口，池运行期选 |
| `SVT_SampleLevel(texId, uv, mip, samp)` | 指定 mip（VS / 调试 / 探针用，不含导数）；单入口，池运行期选 |
| `SVT_SampleLevel_R16F / _RGBA8(texId, uv, mip, samp, missColor)` | **编译期选池**的指定 mip 采样（正式路径首选） |
| `SVT_Sample_R16F / _RGBA8(texId, uv[, samp, missColor])` | **编译期选池**的完整采样（自动 mip + 两级 lerp；材质节点 `PoolFamily` 非 Auto 时生成） |
| `SVT_SampleMip_R16F / _RGBA8(d, pixelMip0, mip, samp, missColor)` | **编译期选池**的单级采样 + 祖先回落 |
| `SVT_SampleMipOr / SVT_SampleMip(d, pixelMip0, mip, samp)` | 内部：单级采样 + 祖先回落，按 `PoolFamily` 派发；**分支清单必须与 `SVT_DEFINE_POOL_FAMILY` 同步**，漏一族会让 `Auto` 入口对该族恒返回洋红（与页是否驻留无关） |
| `SVT_SamplePoolAt(pool, ...)` / `SVT_SampleMipOrPool(pool, ...)` | 内部内核：池数组当形参，内部**没有** `PoolFamily` 分支 |
| `SVT_SampleFamily(_R16F/_RGBA8/_BCn)` | 内部：已命中 `(phys,hitMip,hitPage)` 后取 tile |
| `SVT_TerrainHeight(texId, uv, mip)` | 高度池采样（VS，mip 恒 0，R16F 族） |
| `SVT_TerrainNormal(texId, uv, mip)` | 法线采样（VS，RGBA8 族） |
| `SVT_TerrainMaterialId(texId, uv)` | 材质 id 采样（RGBA8 族 + 点采样） |
| `SVT_TerrainColor(texId, uv, mip, samp)` | 调试用：池不固定，走运行期选池版 |
| `SVT_RequestPage(texId, uv)` | 缺页请求（仅 PS；三件套自持于本头，无需透传） |
| `SVT_SampleAndRequest(texId, uv[, samp, missColor])` | 采样 + 登记缺页（材料图 / 自动流送） |
| `SVT_SampleAndRequest_R16F / _RGBA8(...)` | **编译期选池**的采样 + 登记缺页（材质节点选族时生成） |
| `SVT_Sample / SVT_SampleAndRequest(..., out float3 rgb, out float a)` | 材料采样节点入口（out 约定同 `Sample2D`；材质图节点接 `Var.Texture2D`，codegen 自动换成 texId） |

### 7.1 编译期选池（`SVT_DEFINE_POOL_FAMILY`）

调用方在写采样点时就明确知道格式族（地形高度永远 R16F、法线/idmap 永远 RGBA8、
材质贴图是 BC 块压缩且具体哪种已知），这类位置不应该再付一次 `d.PoolFamily` 比较。
`SvtCommon.cginc` 末尾用宏生成三组**后缀版入口**：

```hlsl
SVT_DEFINE_POOL_FAMILY(RGBA8, SvtPoolRGBA8)   // 地形颜色/idmap
SVT_DEFINE_POOL_FAMILY(R16F,  SvtPoolR16F)    // 地形高度
SVT_DEFINE_POOL_FAMILY(BC1,   SvtPoolBC1)     // 材质贴图 (8B/块)
SVT_DEFINE_POOL_FAMILY(BC3,   SvtPoolBC3)     // 材质贴图 (color+alpha, 16B/块)
SVT_DEFINE_POOL_FAMILY(BC5,   SvtPoolBC5)     // 法线 (双通道, 16B/块)
SVT_DEFINE_POOL_FAMILY(BC7,   SvtPoolBC7)     // 高质量 color+alpha (16B/块)
// → SVT_SampleFamily_BC7 / SVT_SampleMip_BC7 / SVT_SampleLevel_BC7  (其余族同理)
SVT_DEFINE_POOL_FAMILY_SAMPLE(BC1)  / (BC3) / (BC5) / (BC7)
// → SVT_Sample_BCn(texId, uv[, samp, missColor])  —— 池编译期锁死
SVT_DEFINE_POOL_FAMILY_REQUEST(BC1) / (BC3) / (BC5) / (BC7)
// → SVT_SampleAndRequest_BCn(...)  —— 采样 + 登记缺页
```

材质图侧对应节点 `SvtSampleNode` 上的枚举
`ESvtSamplePool { Auto, SvtPoolBC1, SvtPoolBC3, SvtPoolBC5, SvtPoolBC7 }`：
`Auto` 生成无后缀入口（运行期按 `d.PoolFamily` 选池）；选族则生成上表的 `_BCn` 后缀入口，
每个像素少一次 `PoolFamily` 比较。节点通过覆盖 `CallNode.GetInvokeMethodName()` 改写调用名，
HLSL 后端只在未改写时才回落到 `[Meta(ShaderName)]` 的声明名。

**族必须与 srv 的 cooked 格式一致**：节点选了 `SvtPoolBC7` 而贴图实际 cook 成 BC1，
采样就会去 BC7 池找 texId，而该成员的数据在 BC1 池 → 整图采不到。格式不确定就用 `Auto`
（运行期按 `FSvtDesc.PoolFamily` 选）。实测 `tutorials/material/mtl_texture0.srv`
的 cooked 格式是 `PXF_BC1_UNORM`（BC1 族）。

材质枚举里**没有 RGBA8/R16F**：未压缩纹理不会大量存在、也不会拿来当 SVT 源，
未压缩更适合 RVT 这类渲染产物；地形那两张图仍用 RGBA8/R16F 族，但不经材质节点。

- 不用 HLSL 模板（`template<uint FAMILY>`）的理由：“模板 + 非类型参数”要 SM6.6 以上的 DXC 才稳，
  fxc（SM5.0）即便实参是编译期常量也不做真特化，分支照样生成；本工程 shader 要跑 fxc 兼容面。
  宏生成具名函数的**效果等价于手写 N 份**，但新增格式族仍只加一行。
- 运行期版（`SVT_Sample / SVT_SampleLevel / SVT_SampleMip / SVT_SampleFamily`）保留，给
  “只知道 texId、不知道族”的通用代码与调试路径。
- **新增一个格式族 = 四处**：C# `SvtDefine.cs` 的 `ESvtPoolFamily` 加枚举（自动注入成
  `ESvtPoolFamily_Xxx`）；`SvtCommon.cginc` 加一张 `Texture2DArray` 池声明；
  `SVT_DEFINE_POOL_FAMILY` / `SVT_DEFINE_POOL_FAMILY_SAMPLE` / `SVT_DEFINE_POOL_FAMILY_REQUEST`
  三个列表各加一行；**再给运行期选池的 `SVT_SampleFamily` 与 `SVT_SampleMipOr` 各补一个分支**。
  最后按需在 MDF / 材质绑定处加一行 `BindSRV`。

  漏掉 `SVT_SampleMipOr` 那个分支是个很难归因的坑：编译期族入口（`_BCn` 后缀）直接绑池不受影响，
  只有 `Auto`（材质节点默认）会走它，表现为该贴图整片洋红而页表、池、`texId` 全都正常。
- BC 按**具体格式**分族（BC1/BC3/BC5/BC7 无别名），因为它们是不同的 DXGI format，
  块字节数不同，不可能进同一张 `Texture2DArray`；同族第二个池会覆盖绑定并在日志里告警。
  BC2/BC4/BC6H 有族枚举但 shader 还没声明池（`IsFamilySamplable` 返回 false，建池告警）。

### 7.2 叶片验证：`TitanCMD ExeCmd=SvtMaterial`

`SvtMaterial [Asset=...] [Tex=...] [Pool=Auto|BC1|BC3|BC5|BC7] [Svt=1]` 程序化生成
`content/tutorials/material/svt_sample.material`：

```
Var.Texture2D(IsVirtual=true) --texture--> SvtSampleNode --rgb--> Output."Albedo "
```

`Pool=` 写进节点 `PoolFamily`（缺省 `Auto`）。存盘后自检两遍：

1. `Material.HLSLCode`（`SaveAssetTo` 内部由 `GraphXMLString` 反序列化后重新 codegen 的结果）
   含 `SVT_SampleAndRequest[_BC1|_BC3|_BC5|_BC7](`、`SvtTexId_SvtTex`、`input.vUV`；
2. 从磁盘 XND 回读的 `SourceCode.TextCode` 含同一入口名。

`Svt=1` 再加一遍**运行时登记**自检（命令不渲染，手动推一次 Tick）：

```
Tex 的 ameta.IsSvt = true → 落盘
  → texRn.GetAsset<TtSrView>()（走 TtSrViewAMeta.GetAsset）
  → SvtManager.Tick()
  → TryGetTexId(texRn) 非空
```

实测输出（`Pool=BC7 Svt=1`，`mtl_texture0.srv` 的真实格式是 BC1）：

```
SvtManager: created global page table 32x32x512 mips=6 descStride=32B feedback=on
SvtPool: created format=PXF_BC1_UNORM family=BC1 tile=128+4*2 tileBytes=9280B layers=28 capacity=7168 (64MB budget)
SvtPool: +tex0 tutorials/material/mtl_texture0.srv (PXF_BC1_UNORM 256x256 mips=6 grid=2x2)
SvtManager: +srv texId=0 tutorials/material/mtl_texture0.srv (PXF_BC1_UNORM 256x256 grid=2x2)
Svt=1: srv=True svtReady=True cookedFormat=PXF_BC1_UNORM texId=0 registered=True live=1
SvtMaterial: OK
```

四种 `Pool` 取值都应输出 `SvtMaterial: OK`、exit 0；中间产物在 `cache/svt/svt_sample_{graph.xml,hlsl}`。
这个命令覆盖的是 **序列化 → 节点枚举 → `GetInvokeMethodName` → HLSL 入口名** 全链路；
`Svt=1` 另外覆盖 **ameta 落盘 → 加载 → 入队 → Tick → 建池 → AddTexture → texId**。
`input.vUV` 能出现是因为 `TtMaterialOutput.GetVSNeedStreams/GetPSNeedInputs` 已把
`SvtSampleNode` 和 `Sample2DNode` 同等对待（未接 uv 引脚时默认用屏幕插值 uv，需要
`USE_VS_UV/USE_PS_UV`）。

页表 mip 链有 6 级，但**动态成员只有 mip0**（源纹理每 mip 都要 GPU→GPU 拷，当前只实现 mip0），
所以地形一律 `mip = 0`：祖先回落链对动态成员是一条单级路径，不命中就是洋红。

idmap 必须**点采样**：分类值（材质下标）线性插值会抹出中间材质。

---

## 8. 绑定契约

同一套全局资源有两个绑定入口：地形走 `TerrainMdfQueue.BindSvtResources`，材质走
`TtSvtMaterialBinding.Bind`（在 `Material.OnDrawCall` 里，`UsedSvtTextures` 非空时调）：

| shader 全局名 | 来源 | 说明 |
|---|---|---|
| `SvtPageTable / SvtDescs` | `SvtManager.PageTableSrv / Descs.Srv` | manager 就绪才绑（`svt.IsReady`） |
| `SvtPoolR16F / SvtPoolRGBA8` | `SvtManager.FindFamilyPool(R16F/RGBA8)?.PageArraySrv` | **按族绑**；某族没建池就不绑 |
| `SvtPoolBC1 / SvtPoolBC3 / SvtPoolBC5 / SvtPoolBC7` | `SvtManager.FindFamilyPool(BCn)?.PageArraySrv` | 同上；材质贴图走这四族 |
| `SvtFeedbackControl / Scratch / Stamp` | `TtSvtManager.Feedback` | 全局一份；**未就绪不绑**：SRV 读回 0、UAV 写入丢弃，只影响这一帧收集不到请求，不破坏画面 |
| `Samp_SvtLinear` | `policy.ClampState` | 池内采样必须 clamp，采样点已钳在 tile 内 |
| `Samp_SvtPoint` | `policy.ClampPointState` | idmap |
| `cbPerTerrain / cbPerPatch` | 缓存 CBV | patch 参数（含 texId） |

同理，`drawcall.BindSRV(effectBinder.xxx, ...)` 之前先判 `pool.IsReady`：
**池没建好宁可不绑，也不能绑 null**（会断言）。

### 8.1 texId 哨兵：未登记必须显式洋红，不能落成 0

材质 shader（`SvtSampleNode` 生成的代码）没有 `FEATURE_USE_SVT` 降级分支，关特性/未登记时
仍然会调 `SVT_SampleAndRequest(texId, ...)`。所以 C# 侧回填的 texId 必须是三态：

| 状态 | CB 里的值 | shader 行为 |
|---|---|---|
| 已登记 | 真实 texId `[0, 512)` | 正常页表间接采样 |
| 未登记 / 已注销 / SVT 关闭 | `0xFFFFFFFF`（`TtMaterial.SvtTexIdInvalid` = `SVT_TEXID_INVALID`） | 所有 `SVT_Sample*` / `SVT_RequestPage` 入口直接返回 `SVT_MISS_COLOR`，**洋红** |

**为什么不能用 0 兜底**：0 是合法 texId。`SvtDescs[0]` 是一份从未写过的全零描述，
`GridW/GridH/MipCount` 全 0 会让 `SVT_GridSize` 退化成 `1×1`、page 恒 `(0,0)`；此时
页表纹理若还是未初始化内容（GPU 新资源通常读回 0），`0 != 0xFFFFFFFF` 就被当成
“驻留于 phys=0”，最终去采样一张空的/未绑定的池，`SampleLevel` 返回 0 ——
**屏上是黑块而不是洋红**，且日志全静默。抓帧只能看到 `SvtPageTable/SvtDescs` 被引用，
池整个被 DCE（因为原代码路径从未选中 BC 分支），极难归因。

回填时机：`Material.OnDrawCall` 在 `SvtManager.TexIdSerial` 变化时调
`UpdateSvtTextureUniforms`（按名字扫表是 O(512)，不能每个 drawcall 都跑）。

---

## 9. 三份数据契约

### 9.1 `FSvtDesc`（GPU 描述表元素）—— 自动生成，HLSL 端不手写

```
C#  SvtPool.cs : [TtShaderDefine(ShaderName = "FSvtDesc")] struct FSvtDesc { mTexW, mTexH, mMipCount, mSlice, mGridW, mGridH, mPoolFamily, mFlags }   // 32B
HLSL (编译期注入)  : struct FSvtDesc { TexW, TexH, MipCount, Slice, GridW, GridH, PoolFamily, Flags };
```

字段顺序 / 类型 / 名字的**唯一定义在 C# 端**，引擎在 shader 编译期反射该类型并注入
`GlobalDefine.cginc`（`ENGINE_PREPROCESSORTS_INC`）。规则：

- HLSL 端**禁止再写一份 `struct FSvtDesc` / `struct SvtDesc`**，只用注入的版本
  （`#include "../../Inc/GlobalDefine.cginc"` 已在 `SvtCommon.cginc` 顶部）；
- C# 字段带 `m` 前缀，HLSL 侧是剥掉 `m` 的裸名（`mGridW` → `d.GridW`）；
- 改字段只改 C#，然后**触发一次 shader 重编译**（动一下 .cginc 保存 / 重启编辑器）；
- `TileTexels` 不能叫 `TileSize`：`GpuSceneCommon.cginc` 里有 `#define TileSize 32`。

判据与反例见 `Documents/Coding/CodingGuidelines.md` §3.6。

### 9.2 feedback 缓冲

```
[0] 计数        ；4 + slot*16 ：TexId(4) Mip(4) PageX(4) PageY(4)
```

### 9.3 `.svtile` 头

见 §1.2；C# 侧 `TtSvtileHeader` 与读写器 `TtSvtileReader/Writer` 同文件。

---

## 10. 不变量与已知边界

**改动时必须保持的不变量**：

1. 池纹理**单 mip**，采样永远 `SampleLevel(...,0)`；硬件 mip 会跨 tile 边界污染；
2. 页表是 `R32_UINT`，**只能 `Load`**，不能采样/滤波；
3. `subRes = mip * MaxTexIds + texId`，且只上传该成员 `gridW²` 的网格；
4. 页表 `0xFFFFFFFF` = 缺页，两侧必须同值；
5. 动态成员：同 format、未压缩、宽高不可变、页网格 ≤ 32；
6. `SvtManager.Tick` **每帧一次**，且必须在记录地形 drawcall **之前**；
7. feedback 的 `Resolve → Reset` 顺序不能换；回读必须隔帧；
8. 任何新成员/新池都要在 `RegFinalCleanupAction` 链上，GPU 资源早于 `GfxDevice` 归还；
9. `texId == slice == DescBuffer 下标 == patch 参数`，三者同源。

**已知边界**（部分见 `GpuDriven.md` §5.4）：

- 材质贴图的自动登记已落地（§3.2.1），但**只收 BC**：未压缩 `.srv` 标了 `IsSvt` 会在
  `RegisterSrvAssetNow` 里告警并放弃（`.svtile` 只能转录 BC 块）；
- **同族只能一个池**：`AttachFamilyPool` 每族挂一个池，同族第二个 format 的池会覆盖前者并告警。
  BCn 分族后只有"同族同 format 不同预算"才会撞，实际不会发生；
- **BC2/BC4/BC6H 有族无池**：`ESvtPoolFamily` 有枚举，但 `SvtCommon.cginc` 没声明池、
  `IsFamilySamplable` 返 false，建池会告警；要用就先按 §7.1 的三处加；
- 材质节点选的族**必须与 srv cooked 格式一致**，不一致会从错误池采样（§7.1）；
  不确定就用 `Auto`；
- 地形材质层（`TtTerrainMaterialIdManager` 的 diffuse/normal `Texture2DArray`）仍走阵列直采：
  format 分池无法给"地形材质"单独开成员组、池没有成员摘除 API、BC 不能 `AddDynamicTexture`、
  页表 mip ≤ 6 且无 aniso。把它们搬进 SVT 的采样/节点侧已就绪（`SVT_Sample` 节点接 `Var.Texture2D`、自动 texId），
  缺的是三件前置能力：**owner 分组（按系统/材质组开池） + 成员摘除（换图不重启） + 材质下标→texId 映射 buffer**；
- srv 自动登记只在**首次加载**时检查 `IsSvt`：先加载后改标志需重新加载 / 手动 `RegisterSrvAsset`；
- `.svtile` 读盘在渲染线程同步做（单帧 ≤ 32 页，经 F2M 的 seek+read 窗口，不再走 System.IO）；
- 无硬件 sparse residency / tiled resource，全部靠页表 + 手工间接；
- 池 mip 链上限 6 级，纹理 mip 更多时采样端钳到最后一层。

---

## 11. 排障索引

| 症状 | 先看什么 |
|---|---|
| 整片洋红 | 池没建/没绑（`SvtPool: created` 日志）；`FindFamilyPool` 没绑上 `SvtPoolR16F/RGBA8/BCn`；页表全 `0xFFFFFFFF`；`texId` 越界到空 slice |
| 材质贴图洋红但地形正常 | srv 的 `ameta.IsSvt` 是否 true；日志有无 `SvtManager: +srv texId=`；材质节点 `PoolFamily` 与 srv cooked 格式是否同族；`TryGetTexId` 拿到后 material uniform 是否回填 |
| **材质黑块而不是洋红** | texId 落成 0（合法值）→ `SvtDescs[0]` 全零 → 页表读到 0 被当“驻留 phys=0” → 采样空池返回 0。先看 `cbPerMaterial.SvtTexId_*` 是否为哨兵 `0xFFFFFFFF`（§8.1）；再看当前 `.jscfg` 有没有 `Feature_UseSVT: true`（编辑器直接用的 `engineconfig_windows_dx12.jscfg` 已打开；关掉时 srv 不登记，texId 只能是哨兵） |
| 材质整片洋红但族/页表/池全对，且只有 `Pool=Auto` 出现 | `SvtCommon.cginc` 的 `SVT_SampleMipOr` 缺该族分支（§7.1），补上即可；用 `_BCn` 后缀入口可绕过 |
| 近处清晰、远处平板 | 祖先页没补上（`fillAncestors`/`StatAncestorFills`）；页表 mip 链被钳制 |
| 局部洋红方块 | 该页被 LRU 淘汰后没有重新请求（CPU patch 矩形是否每帧都跑） |
| feedback 一直 `fetched=0` | 三件套没绑（`fb.IsReady`）；shader 未编译完（首帧日志）；页全驻留（正常） |
| `applied>0` 但 `resident` 不涨 | 上传失败：`UploadTileFromSource` 的 copy draw 状态/格式；`.svtile` 版本失效 |
| 地形静止后仍在反复上传 | `RequestRect` 的 UV 矩形每帧都覆盖新页（patch 视锥/UV 偏移算错） |
| 退出时崩溃 / Device Removed | 池没挂到 `TtEngine` 的 `FinalCleanupAction`（见 `CodingGuidelines.md` §13） |
| D3D12 断言在 copy | 动态成员上传绕过了 `ICopyDraw`（缺状态转换） |
| `.svtile` 读出来全是 0 / 旧内容 | 写盘没夹 `TtRes2Memory.OnBefore/AfterWriteFile`（F2M 缓存与句柄没失效）；或 `TtRes2Memory.Available=false`（引擎没 InitF2MManager） |

面板/日志统计：`SvtManager.GetPoolStatLine()`；
日志：`SvtPool: created` / `SvtPool: +dyn` / `TerrainSVT: +...` / `SvtFeedback: created` /
`SvtFeedback: first non-zero fetch` / 每 120 帧统计行。

---

## 12. 新系统接入 SVT 的最小清单

1. `TtEngine.Instance.SvtManager.GetOrCreateDynamicPool(format, poolSizeMB)`（一 format 一池）；
2. 登记成员：`pool.AddDynamicTexture(TtTexture 或 TtSrView, debugName, streaming, out msg)`
   —— 或静态 `.svtile` 走 `pool.AddTexture(.srv, streaming, forceResidentMips, out msg)`，
   记下返回成员的 `TexId`（全局编号）。**资产级接口**：给 `.srv` 的 ameta 标 `IsSvt=true`，
   加载后自动进对应 BC 池（§3.2.1），无需写代码；
3. 每帧请求：CPU 侧 `pool.RequestRect(tex, u0,v0,u1,v1)`（可见区域）或让 PS 走 `SVT_RequestPage`；
4. 每帧推进：`TtEngine.Instance.SvtManager.Tick()`（渲染线程，一帧一次；内部已包含 feedback 读回）；
5. shader：**只 include 一个文件** `#include "Bricks/VirtualTexture/SvtCommon.cginc"`——
   页表 / 描述表 / 页池 / 两个采样器 / feedback 三件套都在这个头里与 `SvtPageTable` 同级声明，
   调用方不再写任何资源声明；C# 侧仍按名字绑（按族绑，见 `TerrainMdfQueue.BindSvtResources`）。
   采样入口三选一：**知道格式族就用编译期版**（`SVT_SampleLevel_R16F / _RGBA8` 等，见 §7.1）；
   不知道族用运行期版 `SVT_Sample(texId, uv[, samp])` / `SVT_SampleLevel(texId, uv, mip, samp)`；
   PS 里要自动流送用 `SVT_SampleAndRequest(texId, uv)`。新格式族只在 `SVT_DEFINE_POOL_FAMILY` 列表加一行；
5b. 材质图：`Texture` 菜单下 `SVT_Sample` / `SVT_SampleAndRequest` 节点——**和 `Sample2D` 一样接 `Var.Texture2D`，用了即代表这张图走 SVT**。
   连线时该纹理节点被自动标 `IsVirtual`：不再登记 `Texture2D` SRV，生成的代码用 `cbPerMaterial` 的 `uint SvtTexId_<VarName>` 代替 SRV；
   运行期 `Material.UpdateSvtTextureUniforms()` 按资产名 `SvtManager.TryGetTexId` 回填实际 texId（texId 运行期分配、会随流式变）。global 资源（页表/描述表/每族页池/采样器/feedback 三件套）由 `Material.OnDrawCall` 在 `UsedSvtTextures` 非空时经 `TtSvtMaterialBinding.Bind` 绑定（与 `TerrainMdfQueue.BindSvtResources` 同源，逐个 binder 判空）。节点 `PoolFamily` 选 `SvtPoolBC1/BC3/BC5/BC7` 时 codegen 生成 `SVT_Sample_BCn`/`SVT_SampleAndRequest_BCn` 这类编译期后缀入口（见 §7.1，**族必须与 srv cooked 格式一致**），`Auto` 仍走运行期选池版。HLSL 由 `[TtMaterialShader(Include=...)]` 自动拉入 `SvtCommon.cginc`；
6. 源纹理改动后 `pool.ResyncMember(tex)` / 换源 `pool.ReplaceDynamicSource(tex, srv)`；
7. 不需要自己 Dispose：池与成员随 `TtEngine` 在 FinalCleanup 阶段释放。
