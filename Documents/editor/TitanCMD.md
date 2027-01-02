# TitanCMD 命令行工具

`TitanCMD.exe` 是 TitanEngine 的离线命令行入口（工程位于 `App/TitanCMD`，产物输出到 `binaries`），
用于在不开编辑器 GUI 的情况下执行资产批处理、烘焙、测试、服务进程启动等操作。

## 目录

- [通用参数](#通用参数)
- [命令生命周期](#命令生命周期)
- [命令一览](#命令一览)
- [命令详情](#命令详情)
  - [SaveAsLastest](#saveaslastest)
  - [Cook](#cook)
  - [TextureToRawSource](#texturetorousource)
  - [svtile](#svtile)
  - [AudioAssets](#audioassets)
  - [RunTests](#runtests)
  - [MakeSln](#makesln)
  - [LoadPlugin / StartRobot / StartRootServer / StartLoginServer / StartLevelServer / StartGateServer](#loadplugin--startrobot--startrootserver--startloginserver--startlevelserver--startgateserver)
  - [StartDS](#startds)
  - [eval](#eval)
- [扩展新命令](#扩展新命令)
- [注意事项](#注意事项)

## 通用参数

所有命令共用的命令行参数（`Key=Value` 形式，顺序无关）：

| 参数 | 必填 | 说明 |
|---|---|---|
| `CookCfg=` | 否 | 引擎配置文件（`.jscfg`）路径。为空时使用默认配置；路径写了但文件不存在会直接报错退出（返回 1） |
| `ExeCmd=` | 是 | 要执行的命令名，见[命令一览](#命令一览)。未知命令打印 `Unknown ExeCmd` 并返回 2 |
| `ExtraCmd=` | 否 | 指定一个数字 N，程序启动时会从标准输入再读取 N 行，逐行追加到参数列表中（用于命令行长度受限或脚本拼接场景） |
| `NativeDLL=` | 否 | native 库配置：`debug` 或 `release`（默认 `release`）。若未在命令行指定，会读取 `cache/config/engine.jscfg` 中缓存的 `NativeDll` 值 |

> `eval` 是例外：它不启动引擎，因此不读 `CookCfg=`、不认 `NativeDLL=`、也不处理 `ExtraCmd=`，
> 只认 ExeCmd 与自己的参数（见 [eval](#eval)）。

典型调用（工作目录必须为 `binaries` 或 `binaries/net11.0`，程序以当前目录推导引擎根路径）：

```bat
TitanCMD.exe CookCfg=..\..\content\config\engineconfig_windows_alonegame.jscfg ExeCmd=Cook AssetType=Scene
```

## 命令生命周期

命令是否常驻由 `TtCommandExecutionPolicy.IsServiceCommand` 决定（见 `UCookSettings.cs`）：

- **一次性命令（one-shot）**：执行完自动向引擎投递退出消息，进程结束。返回码 = 命令的返回值。
- **服务命令（service）**：执行完后进程保持运行（引擎主循环继续 Tick），直到外部终止。
  当前服务命令：`StartDS`、`LoadPlugin`、`StartRobot`、`StartRootServer`、`StartLoginServer`、
  `StartLevelServer`、`StartGateServer`、`CookServer`。

> `CookServer` 是个例外：它虽然属于 service 命令（为了让引擎主循环在等活期间继续 Tick，地形 bake
> 的续体链靠 `Tick` 推进），但它的存活期就是那个 job 循环本身。因此它**自己**在收摊前调
> `TtEngine.Instance.PostQuitMessage()` 退出（见 `Command\CookServer.cs`），否则光靠
> `IsServiceCommand` 返回 true 会让进程永远空转。

另有一类**引擎无关命令**：`eval` 在 `Program.Main` 里于引擎启动前直接派发，既不 Tick 主循环也不加载
native 库，连 `engine.jscfg` 都不读。因此它不受“工作目录必须是 `binaries`”与 `NativeDLL=` 的约束，
可以在仓库根直接执行；返回码就是进程退出码，不需要 `IsServiceCommand` 登记。

## 命令一览

| 命令 | 类型 | 用途 |
|---|---|---|
| `SaveAsLastest` | one-shot | 按资产类型批量重新加载并保存资产（升级资产格式到最新） |
| `Cook` | one-shot | 按资产类型批量 cook，或 cook 单个指定资产（产出缓存侧派生数据） |
| `TextureToRawSource` | one-shot | 把老格式 `.srv`（PngMips/DxtMips/HdrMips）就地升级为新格式（RawSource），并按当前平台 cook |
| `svtile` | one-shot | 把 cooked `.dxt` 的 BC 块按 (tileSize,border) 切成 `cache/cookedassets/svtile/{AssetId}.svtile`，供 SVT 按页 seek |
| `AudioAssets` | one-shot | 把 `content/tutorials/audio/source` 里的音效源导入为 `.soundwave`/`.soundcue`/`.soundattenuation`（含 `.ameta`） |
| `ImportMesh` | one-shot | 把外部模型源（glb/gltf/fbx 等）headless 导入为 `.vms`/`.ums`/`.uminst`/`.srv`（含 `.ameta`），与编辑器 ContentBrowser 导入同链路 |
| `CookServer` | service | 常驻 cook worker，从 stdin 收 `[TITAN-COOK]` 指令逐 job 干活并向 stdout 回报进度（供编辑器 CookManager 派活） |
| `CookAudit` | one-shot | 只体检不干活：打印 asset-type 表与每个类型扫到的资产数（与 `Cook` / 编辑器菜单同一枚举逻辑） |
| `RunTests` | one-shot | 运行引擎单元测试并输出 JUnit 报告 |
| `MakeSln` | one-shot | 占位命令（直接返回 0） |
| `LoadPlugin` | service | 加载 `SourceGit` 插件 |
| `StartRobot` | service | 加载 `ClientRobot` 插件 |
| `StartRootServer` | service | 加载 `RootServer` 插件 |
| `StartLoginServer` | service | 加载 `LoginServer` 插件 |
| `StartLevelServer` | service | 加载 `LevelServer` 插件 |
| `StartGateServer` | service | 加载 `GateServer` 插件 |
| `StartDS` | service | 启动 Dedicated Server（仅 `PWindow` 编译配置，Windows 桌面） |
| `eval` | one-shot（引擎启动前派发） | 输出平台工程的求值模型 JSON（源清单/宏/include/指纹），供排查与脚本消费 |

## 命令详情

### SaveAsLastest

按资产类型批量加载资产并 `SaveAssetTo` 回写源文件，用于把存量资产升级到当前引擎格式。

```
ExeCmd=SaveAsLastest [AssetType=Scene+SrView+Material ...] [Blacklist=<黑名单文件>]
```

| 参数 | 说明 |
|---|---|
| `AssetType=` | 资产类型列表，`+` 分隔（如 `Scene+SrView`）。缺省时执行全部已注册类型 |
| `Blacklist=` | 黑名单文件路径（每行一个相对路径，`#` 开头为注释）。未指定时尝试读 DynConfig 的 `Blacklist` 配置 |

已专门实现的类型：`SrView`（纹图）、`UVAnim`、`UMS`（网格）、`VMS`（MeshPrimitive）、`Material`、
`MaterialInstance`、`Scene`、`Prefab`、`AnimationClip`、`UI`、`Macross`；其余类型走 `ProcAssets` 通用逻辑
（对每个 `.meta` 文件 `GetAsset` 后 `SaveAssetTo`）。

> **类型名取 `IAssetMeta.GetAssetTypeName()`，不是类名也不是扩展名**：纹图是 `SrView`（不是 `Texture`）、
> 网格是 `UMS`/`VMS`（不是 `Mesh`/`MeshPrimitive`）、材质实例是 `MaterialInstance`（不是 `MaterialInst`）。
> 写错名字不会报错，只会被当成“未知类型”跳过——不确定时先跑 [CookAudit](#cookaudit) 看这张表。
> 历史上 `TtEngineConfig.CookAssetType` 默认值里就藏着一批这种旧名字，导致默认批量 cook 从来没跑过纹图。

> `AssetType=` **显式指定时以命令行为准**；只有完全不给这个参数时才用 `cache/config/engine.jscfg` 里的
> `CookAssetType`（该配置为空时用代码里的默认类型表）回填。

### Cook

按资产类型批量 cook，或 cook 单个指定资产。与 `SaveAsLastest` 的本质区别：**cook 不回写资产源文件**，
只产出缓存侧派生数据（如场景内地形节点的 `.trlvl` 缓存与 VGDag 烘焙产物 `.trvgdag`）。

```
:: 批量：按类型 cook
ExeCmd=Cook AssetType=Scene+SrView [Blacklist=<黑名单文件>]

:: 单个：指定资产相对路径（优先于 AssetType，可带扩展名，自动在 Game/Engine root 下定位）
ExeCmd=Cook Asset=<相对路径>
```

| 参数 | 说明 |
|---|---|
| `AssetType=` | 资产类型列表，`+` 分隔（类型名规则同上节）。不给时用配置的 `CookAssetType` 回填 |
| `Asset=` | 单资产标识，形式见下方“资产标识写法”。给了此参数则跳过类型扫描，只 cook 该资产 |
| `Blacklist=` | 同 `SaveAsLastest` |

执行链路（类型无关的统一两段式）：

```
遍历资产（按类型批量扫 Game/Engine root，或按 Asset= 定位单个）
  → AssetMetaManager.GetAssetMeta(rn)     // 取该资产的 meta
  → await ameta.CreateAsset(world)        // 引擎物化（加载/实例化）
  → await ameta.CookAsset(asset, ctx)     // 引擎内实现具体 cook 逻辑（ctx = IO.TtCookContext）
```

各资产类型的 cook 内容全部实现于引擎侧对应 `TtXxxAMeta.CookAsset` 重写，命令层不含任何类型专有流程；
新增类型只需在引擎侧实现 `CookAsset`，本命令零改动。当前已实现：

- **SrView**（纹图，`TtSrViewAMeta.CookAsset`）：只对**新格式** `.srv`（含 `RawSource` 节点）生效，按当前平台压缩配置
  产出 `cache/cookedassets/texture/{AssetId}.dxt|etc2|astc|raw`。老格式 `.srv` 没有 `RawSource`，
  `Cook` 会直接返回 false，需先跑 [TextureToRawSource](#texturetorousource) 升级格式
- **Scene**（`TtSceneAMeta.CookAsset`）：取物化好的场景 → `IterateNodes` 收集全树节点快照 →
  逐节点调用 `TtNode.CookAsset()` 虚方法。默认实现直接返回 true；
  `TtTerrainNode` 重写后执行完整地形 cook：
  - PGC 程序化节点图 → 高度场 → `.trlvl` level 缓存
  - 每个 level 的地形 cluster DAG 烘焙（原生 Quark + 精确竖直误差，`TtQuarkTerrainBaker`）→ `.trvgdag` 落盘（缓存 hash 命中则跳过，重复 cook 幂等）
  - 等待期间每 10 秒输出一条进度心跳日志，避免无输出难以判断是否存活

返回码：0 全部成功；1 有失败（未知类型、`GetAssetMeta`/`CreateAsset`/`CookAsset` 失败）。

资产标识写法（`Asset=` 与 `CookServer` 的 `add.asset` 同一个形式）：相对 Game/Engine root、
**剥掉 `.ameta` 后剩下的那串**，例如 `utest/emptyscene.scene`、`tutorials/terrain/terrain_scene.scene`。
这不是随手选的：`AssetMetaManager` 的资产表由扫 `*.ameta` 建立，键就是该形式（见
`IAssetMeta.LoadAMeta`），批量分支也是用同一算法得到资产路径的，所以两条路必须认同一份身份。
判据也不能退化成“主文件是否存在”—— `Scene` 这类资产的名字其实是个**目录**
（目录里放 `nodes/`、`class_graph.dat` 与同名主文件），`FileExists` 走 `File.Exists`，对目录恒为 `false`。
驱动侧会额外兼容“主文件写法”（`utest/x.scene/x.scene` → 归一到父目录），但从资源管理器直接复制
得到的往往是这种冗长形式，提交侧应统一发规范形式。

实现主体在引擎侧 `CSharpCode\Base\IO\CookDriver.cs`（`TtCookDriver`），本命令只是参数解析的薄壳；
`CookServer` 与编辑器侧 CookManager 走的都是同一个 Driver，行为同源。

#### 首次拉取仓库后跑一次

新格式 `.srv` 只存平台无关的源图，平台压缩数据全部派生到 `cache/cookedassets/texture`。缓存缺失时首帧会
逐张同步 cook（每张 1~6 s），表现为进关卡时偶发卡顿。**刚 clone / 刚清过 `cache/` / 刚切了
`TextureAssetCompressType` 时，先跑一次全量贴图 cook**：

```bat
TitanCMD.exe CookCfg=..\..\content\config\engineconfig_windows_cook.jscfg ExeCmd=Cook AssetType=SrView
```

- cooked 按扩展名分平台（`.dxt` / `.etc2` / `.astc`），每个平台各跑一次，互不覆盖。
- 参考耗时：341 个资产、单线程逐张编码，约 20~25 分钟。
- 只想先热身一个目录或单张图，用 `Asset=` 逐个跑；想连转换一起做，用
  [TextureToRawSource](#texturetorousource)（它转完会顺手 cook）。
- 旧格式 `.srv`（无 `RawSource` 节点）不在本命令的 cook 范围内，先走一次
  [TextureToRawSource](#texturetorousource)。
- `AssetType=SrView` 是纹图的**唯一**正确写法（`Texture` 是历史旧名，会被当未知类型跳过）。
- **也可以在编辑器里做**：`Tools ▸ Cook Textures` / `Cook Scenes` / `Cook All`。菜单会把该分类下的
  资产一次性提交给 `TtCookManager` 的异步队列，真正干活的仍是常驻的 TitanCMD CookServer 子进程，
  与命令行走同一套 `TtCookDriver`；进度看 `Tools ▸ Cook Progress`。好处是不用离开编辑器、可以随时取消，
  代价是首次提交要等 worker 握手（起进程 + 加载引擎，几秒）。
  提交阶段就停下来时（没找到资产 / 全在当前批次里 / 抛异常）浮窗不会沉默：它会显示一句原因并在几秒后自动收起。

### CookAudit

只体检不干活：打印已注册的 asset-type 表，以及指定类型（缺省时用配置/默认类型表）在 Game + Engine 两个 root 下
扫到的资产数。枚举走的是与 `Cook` / 编辑器 `Tools ▸ Cook` 菜单完全相同的 `TtCookDriver.CollectAssetPaths`，
三者认同一批资产——所以它给出的数字就是“点菜单会提交多少个 job”。

```
:: 本机有哪些类型、各有多少资产可 cook
ExeCmd=CookAudit

:: 只看纹图与场景；ShowAssets=1 时逐个列路径
ExeCmd=CookAudit AssetType=SrView+Scene [ShowAssets=1] [Blacklist=...]
```

输出形如：

```
[audit] root Game = d:/titanengine/content/
[audit] root Engine = d:/titanengine/enginecontent/
[audit] 35 asset type(s) registered: SDFVolumeData, UI, ..., SrView, ..., Metadata
[audit] SrView: 341 asset(s)
[audit] Scene: 31 asset(s)
[audit] total 372 asset(s) across 2 type(s)
```

典型用途：菜单/命令“跑了但没反应”时先跑一次，看是**类型名写错**（会打 `unknown asset type`）、
**本机真的没资产**（数量为 0），还是资产其实都在（那问题在提交/worker 侧）。
返回码：0 = 所有指定类型均已知；1 = 含未知类型名。

### TextureToRawSource

把**老格式** `.srv`（`PngMips` / `DxtMips` / `HdrMips`）就地升级为**新格式**（`Desc` + `RawSource`），
并按当前平台的压缩配置顺带 cook 出 `cache/cookedassets/texture/{AssetId}.{dxt|etc2|astc|raw}`。

```
:: 全量：扫 Game + Engine 两个 root 下所有 *.srv
ExeCmd=TextureToRawSource

:: 单个资产
ExeCmd=TextureToRawSource Asset=utest/texture/t_cliff_04_n.srv

:: 只改 .srv 不 cook；或只打印 Desc（原始像素格式/位深/尺寸/mips/内嵌 EXR 精度）不落盘
ExeCmd=TextureToRawSource NoCook=1
ExeCmd=TextureToRawSource DumpDesc=1 [Asset=...]
```

| 参数 | 说明 |
|---|---|
| `Asset=` | 单资产相对路径（Game/Engine root 下自动定位）。缺省时扫描全部 |
| `Roots=` | 只扫这些目录，`;` 分隔（默认 Game + Engine） |
| `NoCook=` | `1` = 只重写 `.srv`，不生成 cooked 缓存 |
| `DumpDesc=` | `1` = 只输出每个 `.srv` 的 Desc 摘要，不转换不 cook |

为什么需要它：新格式 `.srv` 只存一张未压缩源图（`RawSource`），BC/ETC2/ASTC 等平台数据全部下沉到
`cache/cookedassets/texture`；老格式把压缩数据（`DxtMips`/`HdrMips`）留在 `.srv` 里，形成
“资产里既存平台数据、运行期又会按当前平台重新选格式”的双份状态。迁移后每个平台的贴图只有一个来源。

行为要点：

- **幂等**：已经是新格式的资产直接跳过，只补缺失/过期的 cooked，重复执行安全。
- **源图优先级**与运行时 `LoadUncompressImageLDR/HDR` 一致：同目录 `.png/.hdr/.exr` 兄弟文件 →
  `ameta.OriginImageAddress` 记录的原始路径 → `PngMips` → `DxtMips`（BC 解码）→ `HdrMips`。
  一个都解不出来时标记 `Skipped` 并**不动原文件**。
- **单图模型表达不了的一律跳过**（原文件逐字节不变）：cube（`CubeFaces>1` 或 `Face1` 节点）、
  3D（`Depth>1`）、以及只有 `ExrMips`（裸浮点像素，运行时直接读 `.srv` 不走 cooked）的 legacy 资产。
- **格式选择**读的是 `.srv` 里 `Desc` 记录的原始像素格式/位深，不是猜文件名：`BC5` → 继续 BC5（法线）、
  `BC4` → 单通道、`BC2`/带 alpha → BC3、`BC6H`/浮点 → BC6、非 4 倍数尺寸 → 不压缩（`TCF_None`）。
  该推导在**每次 cook** 时重新执行（`IsNormal` 这类语义不落在 `FPictureDesc` 里，写进 xnd 也会丢）。
- **有损代价**：没有独立源图的老资产只能把 BC 数据解成 RGBA 再存 PNG，相当二次编码，画质不会变好；
  想要原始质量请走重新导入（把源图放回 `OriginImageAddress` 指向的位置再跑本命令）。
- **HDR 的存储形态**：HDR 源图以 **OpenEXR（ZIP）** 内嵌（`SaveHdrToRawNode` → `WriteExrBytes`），
  编解码走 Jither.OpenEXR 的纯托管实现，Windows/macOS/Linux 行为一致，无原生库依赖。
  通道精度**自适应**：整图每个值都能被 half 逐比特表达就写 `HALF`（体积一半），否则写 `FLOAT`（无损）；
  RGBE / BC6H 解出的数据必然落在 `HALF`，真正的 f32 源（程序化 HDR、超 65504 的亮部、精细尾数）自动升到 `FLOAT`，
  不会再被静默截断。`DumpDesc=1` 的 `exr=` 字段可核对落盘精度（如 `exr=Half/ZIP/3ch`）。
  早期版本这类资产存的是 Radiance `.hdr`（RGBE + RLE），本命令会识别 `RawSource.Format == "HDR"`
  并原地重编码为 EXR，**不需要手工回滚或重新导入**，重跑一次全量即可完成升级。
  实测 6 张 2K 环境图（共 34.9 MB）压到 24.7 MB，省 29%；alpha 恒为 1 的 4 通道源图会自动降为 3 通道落盘。
- **无 `.srv.ameta` 的孤儿资产**拿不到 `AssetId`，转换会成功但报告
  `no .srv.ameta so the asset is not registered; cook skipped`；在编辑器里打开一次即可自愈。

返回码：0 = 无失败；1 = 有 `Failed`（含异常）。控制台逐资产打印结果，末尾汇总：

```
[srv] done: converted=303 alreadyNew=29 skipped=10 failed=0 in 1513s
[srv] cookedFormat TCF_BC3 = 170
```

跑完的核对口径：

```powershell
# 还是老格式的资产（预期只剩 cube/3D/ExrMips 那一小批，以及之后新导入的）
Get-ChildItem content,enginecontent -Recurse -Filter *.srv |
  Where-Object { -not ([IO.File]::ReadAllText($_.FullName)).Contains("RawSource") }

# cooked 产物数量（分母应该是 *.srv.ameta 而非 *.srv，孤儿 srv 本来就不参与 cook）
(Get-ChildItem cache\cookedassets\texture -File).Count
```

> 参考量级：343 个资产、Debug 原生库、单线程逐张编码，全量约 25 分钟。

### svtile

把 cooked `.dxt` 的 BC 块数据**按 tile 切进独立文件** `cache/cookedassets/svtile/{AssetId:N}.svtile`，
供 SVT（稀疏虚拟纹理）运行期按页 seek 上传。**只转录不重压**：读的就是 cook 阶段已经压好的块字节，
逐字节搬进 tile，因此 `.svtile` 与 `.dxt` 的像素内容完全一致，不引入二次编码损失。

```bat
:: 单个资产
ExeCmd=svtile Asset=utest/plant/fir_01_plant/t_fir_alba_bark_01_bc.srv

:: 全量（默认扫 Game + Engine 两个 root 下所有 *.srv），并改切片参数
ExeCmd=svtile TileSize=128 Border=4

:: 忽略已有产物强制重建
ExeCmd=svtile Asset=... Force=1
```

| 参数 | 默认 | 说明 |
|---|---|---|
| `Asset=` | 空 | 单资产相对路径（Game/Engine root 下自动定位）。缺省时扫描全部 |
| `Roots=` | Game + Engine | 只扫这些目录，`;` 分隔 |
| `TileSize=` | 128 | tile 载荷边长（texel），必须是 4 的倍数 |
| `Border=` | 4 | 四周 border 宽度（texel），必须是 4 的倍数 |
| `Force=` | 0 | `1` = 忽略 `IsSvtileValid` 直接重建 |

文件格式（128 字节定长小端头 + 定长页 + 页号索引）：

```
[Header 128B][tile * IndexCount][uint64 index * IndexCount]
```

| 头字段 | 说明 |
|---|---|
| magic / version | `"SVT1"`（0x31545653）/ 1，不匹配直接抛 `InvalidDataException` |
| format / texW / texH / mipCount | 源纹理的像素格式与尺寸/mip 数，用于与 cooked Desc 交叉校验 |
| tileSize / border | 切片参数 |
| tileColsX[16] / tileColsY[16] | 每个 mip 的横向/纵向 tile 数（u16 各 32B；非方形纹理两者不等） |
| dataOffset / indexOffset / indexCount | `128` / `128 + indexCount*tileBytes` / `Σ(colsX*colsY)` |
| tileBytes / rowBytes / tileRows | 每页定长字节；`rowBytes = (tileEdge/4)*blockBytes`，`tileRows = tileEdge/4`，`tileBytes = align(rowBytes*tileRows, 64)` |
| blockBytes / flags | BC1/BC4 = 8、其余 BC = 16；bit0 = 块压缩、bit1 = sRGB |

- `tileEdge = tileSize + border*2`（默认 136 texel）。BC 下即 34 块/行 × 34 行：默认 `tileBytes = align(34*34*16, 64) = 18496`。
- 页号：`pageId = MipBase(mip) + ty*tileColsX[mip] + tx`，其中 `MipBase(mip) = Σ_{i<mip} tileColsX[i]*tileColsY[i]`。
- border 越界区按 **clamp**（复制边缘块）填充；行尾对齐 padding 恒为 0。
- 有效性判据（`IsSvtileValid`）：头里的 tileSize/border/format/宽高/mip 数全部匹配，且 `.svtile` 落盘时间不早于 `.dxt`；否则重建。切片参数不进文件名，改参数后重跑会自动失效重建。
- 只接受 **BC 块压缩**：非 BC（`TCF_None` / ETC2 / ASTC）报 `no DxtMips ... svtile 只接受 BC` 并计入 `Failed`。
- `CookRuleVersion` 已升到 3（切片依赖 cooked desc 的 `MipSizes` / `BlockDimenstions` / `BlockSize`），老缓存会自动重 cook。

实测（BC3 1024x2048，8 mip）：

```
[svtile] Cooked  utest/plant/fir_01_plant/t_fir_alba_bark_01_bc.srv
         (PXF_BC3_UNORM 1024x2048 mips=8 tile=128+4*2 grid=8x16 block=16B row=544B rows=34 pages=174 tileBytes=18496)
[svtile] done: cooked=1 reused=0 failed=0 tile=128+4*2 in 1s
```

产物 `cache/cookedassets/svtile/598c63d330b74354a06803e8807fc0dd.svtile` = 3,219,824 B
（= `128 + 174*18496 + 174*8`）。二次运行走 `Reuse` 分支，并回读头摘要核对。

返回码：0 = 无失败；1 = 有 `Failed`（含异常）。

### CookServer

常驻 cook worker。启动后不退出，从 **stdin 逐行**收 `[TITAN-COOK]{json}` 指令，按 job 串行调
`TtCookDriver`，结果与进度以协议行写回 **stdout**。设计见 `Documents\editor\CookManager.md`。

```
TitanCMD.exe CookCfg=..\..\content\config\<cook 配置>.jscfg ExeCmd=CookServer [WorkerIdleSec=300 ...]
```

| 参数 | 默认 | 说明 |
|---|---|---|
| `WorkerIdleSec=` | 300 | 空闲（队列空且无在飞 job）多久后优雅退出；`<=0` 禁用 |
| `WorkerMaxJobs=` | 200 | 本进程跑多少个 job 后在批次边界主动退出，由提交侧重新拉起；`<=0` 不限 |
| `WorkerJobTimeout=` | 0 | 单 job 总时长上限秒数；`<=0` 不限（大地形全量 cook 可以合法地跑很久） |
| `WorkerStallSec=` | 600 | job 连续多少秒没有 stage/progress/artifact 上报就判定卡死并按超时取消；`<=0` 禁用。须大于单个 PGC 节点的最长耗时。`ExeCmd=Cook` 也认这个参数（计时器看门，判定后协作式取消） |
| `WorkerBeatSec=` | 10 | 心跳间隔秒数 |
| `CookCfg=` | — | 只用于算 `hello` 里的 `cfgHash`（配置内容 RIPEMD160），供提交侧拒绝不同配置共写 cache |

输入指令：`add`（`id`/`asset`/`type`/`force`）、`cancel`（`id`）、`flush`、`quit`（`reason`）。
输出消息：`hello`、`ready`、`idle`、`beat`、`job.begin`、`job.stage`、`job.progress`、`job.done`、
`job.error`、`stats`、`busy`、`quit`。完整字段表在 `CSharpCode\Base\IO\CookProtocol.cs`。

行为要点：

- **非协议行不算错误**：stdin 上不带哨兵的行会被当日志原文转写到 stderr；stdout 上引擎的人读日志与
  协议行混排，由提交侧按 `[TITAN-COOK]` 前缀分流。
- **退出时机分两档**：收到 `quit` 指令 = 把已接收的队列跑完再退（本意是"不再接新活"）；
  stdin 被关闭（提交侧进程没了）或达到 `WorkerMaxJobs=` = 在飞 job 跑完后立即退，
  **队列里未开工的 job 作废**。两种情形下提交侧都需按"没收到终态行的 job 重投"处理。
- **同一资产已在队/在飞则合并**，不重复跑；队列超 `512` 条则对该 `add` 回 `busy`。
- **取消是协作式的**：`cancel` 只置 `TtCookContext.RequestCancel()`，不使用 `CancelTask()`；
  超时或收到提交侧 cancel 后先置取消位，再给 `60s` 收尾宽限期，仍不收尾则判定引擎态不可信，补写终态行后以退出码 `1` 退场。
- **黑名单不参与**：黑名单是入队侧策略，worker 只接具体资产路径。

返回码：0 = 优雅退出（`idle` / `restart` / `manual` / `pipe`），1 = 致命错误（取消后 job 仍不收尾）。

手工冒烟（PowerShell，无需编辑器）。**工作目录必须是 `binaries`**：`CookCfg=` 是相对 cwd 的路径，
在其他目录下起会找不到配置。native 集不用手工处理：`Program.Run` 会按 `Core.Window.dll` 的实际位置
定位 `binaries\<NativeDll>` 并挂上 `DllImportResolver`，PATH 前置已不再需要。

```powershell
cd d:\GitHub\titanengine\binaries
$c = '[TITAN-COOK]'
$a = ($c + '{"v":1,"t":"add","id":1,"asset":"utest/emptyscene.scene","type":"Scene"}'),
     ($c + '{"v":1,"t":"add","id":2,"asset":"utest/nope/nope.scene","type":"Scene"}'),
     ($c + '{"v":1,"t":"flush"}'),
     ($c + '{"v":1,"t":"quit"}')
$a | .\net11.0\TitanCMD.exe "CookCfg=..\content\config\engineconfig_windows_cook.jscfg" `
    ExeCmd=CookServer NativeDLL=debug
```

`NativeDLL=` 选 `binaries\debug` 或 `binaries\release` 下的 native 集，应与当前托管产物同步选。
协议行混在引擎人读日志里，用前缀筛：`(Select-String -Path out.txt -Pattern "TITAN-COOK").Line`。

实测输出（2026-11-09，job 1 因当时驱动定位判据错而失败，序列本身完整）：

```
hello  proto=1 cfgHash=58_3E_… root=d:/github/titanengine/content/ types=[… "Scene" …] pid=70756
ready  queued=0
job.begin id=1 …
job.error id=1 kind=Asset elapsed=0.0059 …
ready  queued=1
job.begin id=2 asset=utest/nope/nope.scene
job.error id=2 kind=Asset message="asset not found in Game/Engine root: …" elapsed=0.0002
idle   queued=0
stats  done=0 failed=2 skipped=0 elapsed=0.0078
quit   reason=manual
```

期望：一个 `hello`（引擎就绪才发，紧随一行 `ready` 表示可接活），每 job 一行 `job.begin` 加若干
`job.stage`，最后得到 `job.done` / `job.error`（不存在的资产应为 `kind=Asset`）、一行 `stats`、一行 `quit`，
退出码 0。

### AudioAssets

把 `content/tutorials/audio/source/kenney_interface-sounds/` 下的 CC0 音效（Kenney Interface Sounds）解码并导入为引擎音频资产，
同时生成配套的 3D 衰减与 Cue：

- `tutorials/audio/attenuation/default_3d.soundattenuation`：对数衰减，内半径 1、衰减距离 20、Rolloff 1、MinGain 0；
- `tutorials/audio/wave/<name>.soundwave`（每个 `.ogg` 一份，含 `.ameta`）：`DefaultBus=UI`，`AttenuationName` 指向 `default_3d`，
  `SourceFile` 记录源相对路径；
- `tutorials/audio/cue/ui_click.soundcue`：`click_001..005` 等权变体，`VolumeJitter=0.1`、`PitchJitter=0.05`。

```
ExeCmd=AudioAssets [Source=tutorials/audio/source/kenney_interface-sounds/]
```

可重复执行：已存在的 `.ameta` 复用原 `AssetId`，内容与引用关系重新写盘；结束后逐个回读校验
（wave 帧数/总线/衰减引用、cue 变体与引用文件、attenuation 曲线取值），有任一失败返回 1。

### ImportMesh

把外部模型源文件（glb/gltf/fbx 等 Assimp 支持的格式）headless 导入为引擎资产，走与编辑器
ContentBrowser 导入相同的 `TtMeshPrimitives.ImportAttribute.ImportAndSaveMesh` 链路：

- 产出 `.vms`（MeshPrimitive）+ `.ums`（MaterialMesh，含 `MdfQueueType` 自描述）；
- 按 Assimp 场景材质创建 `.uminst`（基材质 = `TtMeshPrimitiveEditorConfig.ImportBaseMaterial`，默认
  `material/pbr.material`），内嵌贴图经 `TtSrView.ImportImage` 落盘为 `.srv`（`TexDiffuse`/`TexNormal`/`TexMRA`）；
- 每个产物同时写 `.ameta` 并注册进 `AssetMetaManager`；
- 结束后回读校验（`.ums` 可加载、材质引用的每个 `.srv` 实际存在、材质 `.ameta` 存在），任一失败返回 1。

```bat
TitanCMD.exe CookCfg=..\..\content\config\engineconfig_windows_cook.jscfg ExeCmd=ImportMesh ^
    Source=D:\abs\path\model.glb Dir=tutorials/common/character/ Name=model
```

| 参数 | 默认 | 说明 |
|---|---|---|
| `Source=` | — | 必填，源文件绝对路径 |
| `Dir=` | — | 必填，目标目录 RName（相对 Game root，自动转小写并补尾部 `/`） |
| `Name=` | 源文件纯名 | 资产名（决定 `.vms`/`.ums` 文件名） |
| `UnitScale=` | `1.0` | 导入单位缩放（米） |
| `AsStatic=` | `1` | 静态网格（`1`）还是带骨架网格（`0`，源文件含骨骼时生成 Skeleton 引用） |
| `Merge=` | `1` | 合并场景内所有 mesh 节点为单个 MeshPrimitive |
| `ApplyTransform=` | `1` | 把节点变换烘进顶点 |
| `JoinIdentical=` | `1` | 焊接重复顶点（以 Assimp `JoinIdenticalVertices` 重新导入） |
| `GenerateUMS=` | `1` | 生成 `.ums`（`0` 时只产 `.vms`，也就没有材质/贴图阶段与回读校验） |
| `Anim=` | `0` | `1` = 把源文件里的动画逐条存成 `.animclip`（需 `AsStatic=0`；多条动画时资产名加 `<Name>_` 前缀），并回读校验时长/通道数 |
| `AnimOnly=` | `0` | `1` = 跳过网格导入，只导入动画（需配合 `Anim=1`；此时单条动画资产名取源文件纯名，用于单独替换 `.animclip` 而不重写 `.vms`/`.ums`/贴图） |

默认参数与 BlenderImporter 插件的 `ApplySceneImportDefaults` 对齐。重复执行幂等：内容没变时不重写文件。
导入出的贴图为新格式 `.srv`，之后按需用 [Cook](#cook) 的 `Asset=` 逐个或 `AssetType=SrView` 批量 cook。

带蒙皮/动画的模型（如 Tripo 绑骨产出的 glb）必须传 `AsStatic=0 Merge=0`：合并路径不携带蒙皮权重，
非合并路径产出 `.skt` + 蒙皮版 `.vms/.ums`（`MdfQueueType=TtMdfSkinMesh`，`Skeleton` 指向同名 `.skt`）。
`Merge=0` 时引擎以 Assimp mesh 节点名作 `.vms/.ums` 资产名，只有一个 mesh 节点时命令会先把它改成 `Name=` 保
持资产名可控；`Anim=1` 时动画单位缩放跟随 `UnitScale`（不采用导入对话框的 0.01 默认值）。

### RunTests

运行引擎单元测试（`EngineNS.UnitTest.TtTestRunner`），输出 JUnit XML 报告。

```
ExeCmd=RunTests [Filter=<过滤串>] [ResultsDir=<输出目录>]
```

| 参数 | 说明 |
|---|---|
| `Filter=` | 测试过滤器（缺省空串，跑全部） |
| `ResultsDir=` | 报告输出目录（缺省 `TestResults`），报告为 `engine-tests.xml` |

返回码：0 无失败；1 存在失败用例。

### MakeSln

占位命令，直接返回 0，不做任何操作。

### LoadPlugin / StartRobot / StartRootServer / StartLoginServer / StartLevelServer / StartGateServer

服务型命令：加载对应插件后进程常驻（引擎主循环继续运行），用于启动网络服务端/机器人等长驻进程。

```
ExeCmd=LoadPlugin          :: 加载 SourceGit 插件
ExeCmd=StartRobot          :: 加载 ClientRobot 插件
ExeCmd=StartRootServer     :: 加载 RootServer 插件
ExeCmd=StartLoginServer    :: 加载 LoginServer 插件
ExeCmd=StartLevelServer    :: 加载 LevelServer 插件
ExeCmd=StartGateServer     :: 加载 GateServer 插件
```

### StartDS

启动 Dedicated Server（专用服务器），仅 Windows 桌面（`PWindow` 编译配置）可用；
非 Windows 平台执行会打印不支持提示并返回 -1。

```
ExeCmd=StartDS DS_Port=<端口>
```

| 参数 | 说明 |
|---|---|
| `DS_Port=` | 监听端口（uint16） |

服务型命令：启动成功后进程常驻。

### eval

输出平台工程在指定配置下的**求值模型**（`App/CodeTools/TitanProjectEval` 的求值结果）为 JSON：
源清单、模块清单、include 目录、宏、逐源文件宏、逐输入指纹。用于回答“某个 `.cpp` 为什么没进清单”、
“这个宏从哪来”、“这个目录为什么是 include”，不必配一次 CMake，更不必等 codegen。

```
ExeCmd=eval Project=Core.Mac/Core.Mac.vcxproj Platform=Mac [Configuration=Debug] [Json=out/model.json]
```

| 参数 | 必填 | 说明 |
|---|---|---|
| `Project=` | 是 | 平台工程路径，相对 `TitanRoot`，如 `Core.Android/Core.Android.vcxproj` |
| `Platform=` | 是 | `Mac` / `Android` / `Windows` |
| `Configuration=` | 否 | `Debug`（缺省）或 `Release` |
| `PlatformName=` | 否 | 工程条件里的平台名：`Windows` 缺省 `x64`，其余缺省 `ARM64` |
| `PlatformDir=` | 否 | 缺省 `Core.<Platform>`，只作为提示语与默认输出位置 |
| `Prefix=` | 否 | 缺省 `Platform` 的大写，决定 `TITAN_<PREFIX>_*` 变量名 |
| `ModulesFile=` | 否 | 平台模块文件（只含排除规则）；缺省 `<PlatformDir>/<Platform>Modules.cmake`，不存在就不用 |
| `Exclude=` | 否 | 源排除正则（CMake 语义），**可重复**；不按 `+` 拆分，正则里可以有 `+` |
| `Json=` | 否 | 输出路径（相对当前目录），缺省打到 stdout，`-` 同义 |
| `TitanRoot=` | 否 | 仓库根；缺省从当前目录向上找 `EngineAll.sln`，再退到 exe 所在目录 |

返回码：0 成功；1 参数错误或找不到仓库；2 求值失败（工程不存在、条件不支持、缺配置、未解析属性等）。

输出字段：`platform`、`platformDir`、`configuration`、`platformName`、`project`、`fingerprint`、
`inputs`、`inputHashes`、`modules`、`moduleDefines`、`moduleDirs`、`sources`、`includes`、`defines`、
`sourceDefines`（每行一条 `<源文件>|<配置>|<宏>`）。

行为要点：

- **引擎无关**：在 `Program.Main` 里于引擎启动前直接派发；不读 `engine.jscfg`、不加载 native 库，
  不要求工作目录是 `binaries`，也不认识 `CookCfg=` / `NativeDLL=`
- **只读**：不写 `generated/` 下的入库产物，也不动指纹；刷新入库产物只有
  `cmake -P Core.<Platform>/RefreshSources.cmake` 这一条路
- **stdout 只放结果**：不传 `Json=` 时 stdout 就是完整 JSON；传了就只打一行 `[eval] model: <路径>`。
  摘要（指纹/源数/模块数）一律走 stderr，便于管道直接吃 stdout
- **与真实构建同源**：和 CMake 源清单、codegen 头/宏/include 共用 `App/CodeTools/TitanProjectEval` 一份求值，
  所以结论不会与实际构建不一致

示例（仓库根；排除一个目录并落盘）：

```powershell
.\binaries\net11.0\TitanCMD.exe ExeCmd=eval Project=Core.Mac/Core.Mac.vcxproj Platform=Mac `
    Exclude="^NativeCode/Bricks/Canvas/" Json=intermediate/model_mac.json
```

## 扩展新命令

1. 在 `App/TitanCMD/Command/` 下新建处理器类，继承 `TtCookCommand`（或直接实现
   `async TtTask<int> ExecuteCommand(string[] args)`），文件名不加 `Tt`/`U` 等前缀，类名统一 `Tt` 前缀。
2. 在 `App/TitanCMD/Program.cs` 的 `ExecuteCommandAsync` switch 中补一个 `case "命令名":`，
   否则参数再正确也无人处理（未知命令返回 2）。
   > 如果新命令**不需要引擎**（纯构建期/文本处理），别加进 switch：仿 `Command/TtProjectEval.cs`，
   > 在 `Program.Main` 里于 `Run(args)` 之前用 `IsRequested` 派发。否则会被迫要求
   > `binaries` 工作目录、`NativeDLL` 与一份可启动的 `engine.jscfg`。
3. 若命令需要进程常驻，在 `TtCommandExecutionPolicy.IsServiceCommand` 中登记；否则默认 one-shot。
4. 参数解析复用基类工具：`FindArgument(args, "Key=")`（取单值）、`GetArguments(args, "Key=")`（取 `+` 分隔列表）、
   `Param_Types`/`Param_Blacklist`/`Param_Asset` 常量。
5. 本文件（`Documents/editor/TitanCMD.md`）补一行命令说明。

> `TitanCMD.csproj` 是 SDK-style 工程且未关闭默认文件收集，新增 `.cs` 文件自动参与编译，无需手工登记。

## 注意事项

- **工作目录**：程序以 `Directory.GetCurrentDirectory()` 推导引擎根与 `cache/config` 路径，
  通常在 `binaries`（或 `binaries/net11.0`）目录下执行；若在多级目录中，`CookCfg=` 请给相对该目录的正确路径。
  `eval` 不需要引擎，可在仓库根直接跑（根目录自动向上找 `EngineAll.sln`）。
- **引擎初始化完整**：TitanCMD 会完整启动引擎（含 GfxDevice），资产 cook 过程中材质/RVT 等 GPU 资源
  会照常创建 —— 保真但比纯 CPU 处理慢。
- **`AssetType=` 只在缺省时被回填**：显式传的值优先；不传才用 `engine.jscfg` 的 `CookAssetType`
  （为空时用 `TtEngineConfig` 的代码默认值）。
- **贴图 cooked 缓存**：产物在 `cache/cookedassets/texture/{AssetId}.{dxt|etc2|astc|raw}`，扩展名由
  `TextureAssetCompressType` 决定。有效性 = `SourceTimestamp`（`.srv` 最后修改时间）+ `CookFingerprint`
  （压缩类型 + 规则版本号），两个属性都没有的旧缓存会被当成过期重建一次。
  改动 `SelectDxtFormat`/`SelectEtc2Format`/`SelectAstcFormat` 的选型规则后必须把
  `TextureCookManager.CookRuleVersion` +1，否则同扩展名下的旧缓存会被继续当作有效。
- **原生库查找**：native 集只认 `cache/config/engine.jscfg` 里的 `NativeDll`（命令行 `NativeDLL=` 不生效）。
  目录由 `Program.ResolveNativeDir` 按“哪个目录里真有 `Core.Window.dll`”定（`<engineRoot>/binaries/<NativeDll>`
  或 `<engineRoot>/<NativeDll>`）——因为 `ResolveEngineRoot` 在 cwd=`binaries` 时会返回 `binaries` 自己，
  死拼 `binaries/<NativeDll>` 会得到 `binaries/binaries/debug`。
  注册方式用 per-assembly 的 `NativeLibrary.SetDllImportResolver`，**只接管 `Core.Window` 这一个裸名**，
  不动进程级加载器状态：`SetDefaultDllDirectories` 会清掉宿主按 deps.json 注册的
  `binaries/net11.0/runtimes/win-x64/native`，而 `SDL3.dll` 就在那里，清掉后长跑的 `CookServer`
  会在 `TtInputSystem.PullEvent` 抛 `DllNotFoundException('SDL3')`，退化成未处理异常后以 `0xC0000005` 退出。
  编辑器 spawn 的 worker 就踩这个坑：表现为“worker exited N times without progress”。
- **SDL3 走 deps.json，任何 exe 都不需要自带一份扁平的 `SDL3.dll`**：`SDL3.dll` 是标准的 NuGet 原生资产，
  只存在于 `<输出>/runtimes/win-<arch>/native/`（构建产物，不入库；`binaries/debug|release` 下不应也不需要放它），
  运行时由该 exe 的 `*.deps.json` 的 `runtimeTargets` 驱动，代码不插手。
  唯一的破坏源是 VS 隐式还原把 exe 的 assets 写成“只剩 ProjectReference”的退化形态 —— deps 随之丢掉
  `runtimeTargets`。`BuildScript\msbuild\TitanPackageAssetsGuard.targets` 里有一条“引擎闭包哨兵”：assets 里出现
  `Engine.Window/` 却不含 `ppy.SDL3-CS/` 就判定闭包丢了，构建时用 MSBuild 还原路径强制重还原；重还原后仍丢则
  直接报错（不会静静地生成一个运行时缺原生库的 exe）。这条判据覆盖了只声明 `PrivateAssets` 开发期包（TitanCMD 的
  SlnGen）因而前几种判据都看不出来的 exe。
  万一守卫失效，`Program.EnsureDepsNative` 会在启动时先报一行 `deps: SDL3.dll NOT registered …`，再从
  `runtimes/<rid>/native` 按绝对路径兜底拉进进程。所以 `cookworker.log` 里 `deps:` 那一行就是“deps 是否健康”的探针：
  显示 `registered` 就是正常路径，显示 `NOT registered` 就该去查 exe 工程的 assets / `TitanPackageAssetsGuard`。
- **worker 的 cwd / CookCfg 必须自校正**：引擎把 `cache/...`、`..\content\...` 全按“相对 binaries”解释，
  而编辑器 spawn worker 时传的是它自己的 cwd。cwd 一旦不是 binaries，`Program.NormalizeWorkingDir`
  会把 cwd 切到 `AppContext.BaseDirectory/..`（真有 `debug`/`release` 子目录才动手）；
  `CookCfg` 这种相对路径再由 `Program.ResolveCfgPath` 按“原路径 → `<repo>/content/config/<文件名>`”兜底。
  不处理的话表现为 `Engine configuration does not exist: …` → exit 1，或者按默认值重写配置时
  撞 `JsonException: A possible object cycle` → exit 1。
- **worker 排障看 `binaries/cache/cookworker.log`**：`Program.Diag` 会追写 pid/cwd/engineRoot/args/
  nativeDir/解析结果/cfgFile/致命异常。编辑器 spawn 的 worker 不在终端里，stderr 只能从面板日志区看，
  而启动期失败常常连协议行都来不及发，直接看这个文件最快。
- **不要用 `dotnet build` 直接编译引擎工程**：analyzer/source generator 加载引擎程序集会报
  Fatal error，构建请走仓库既定的构建脚本/VS。
