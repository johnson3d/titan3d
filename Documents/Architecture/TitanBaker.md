# TitanBaker：独立离线光追烘焙服务

> 状态维护规则：每完成一个 Step，同步勾选本文件的步骤状态表并随该 Step 的提交一起入库。
> 分支：`TitanBaker`；约束：每步修改+新增文件 ≤ 10、每步单独编译且单元测试通过、每步一次 commit。

## 1. 目标与边界

参考 UE Lightmass（Export → 独立 Solver 进程 → Import），为 TitanEngine 提供独立的烘焙/光追服务进程 `TitanBaker`：

- 引擎侧只负责**导出场景快照 + 任务请求**，不承担光追求解。
- 独立 worker 进程读取 `*.baker` 文件、执行光追任务、写出结果 `*.baker` 文件，可充分利用多核 CPU（后续可接 Embree / DXR）。
- 本迭代（**M0：契约与可运行骨架**）聚焦“契约稳定 + 端到端可跑通的最小光追闭环”，不做完整 lightmap 成品管线。

### M0 关键决策

1. **三份契约文件**：`Request`（任务：probe 射线 / 直接光 / AO 等）、`Scene`（几何、实例、灯光、材质 flags）、`Result`（射线命中 / 辐照度等），统一使用 `BakerContainer` 二进制容器（小端、section 表、8 字节对齐 payload）。
2. **跨进程共享源码而非程序集**：契约文件 `CSharpCode/Bricks/Bake/BakerContract.cs` 不依赖引擎运行时，由引擎工程（projitems）与独立 worker 工程（`App/CodeTools/TitanBaker`）共同 `Compile Include`，保证两侧二进制布局零漂移。任何布局变更必须递增 `BakerContract.ContractVersion`。
3. **M0 worker 用独立 C# 控制台工程**：仓库原生 exe 接入成本高（vcxproj + Mac 源清单），先用无引擎依赖的 C# 工程实现 BVH + Möller–Trumbore 的 CPU 参考实现；后续换 Embree / DXR 原生后端时保持同一 CLI 与文件契约不变。
4. **版本配套**：`ExporterHash` / `SolverHash` 为手工递增常量，导出端与求解器语义变化时同步修改；结果导入前校验，不匹配即拒绝复用。

## 2. M0 细粒度步骤与状态

| Step | 内容 | 状态 | 提交 | 验收 |
| --- | --- | --- | --- | --- |
| Step 0 | 计划文档落盘与登记 + 修复基线测试编译缺口（`ResolveNativeConfiguration`） | 已完成 | 9e0cddefb | `Titan.Tests.Base` 可编译 |
| Step 1 | 契约容器与二进制 IO：`BakerContainer` + `BakerBinReader/Writer` + NUnit 单测 | 已完成 | 54498d2f3 | `dotnet test --filter BakerContract` 通过 |
| Step 2 | 场景/任务数据模型：几何、实例、灯光、request/result 模型与序列化，几何去重与 WorldOriginOffset re-center | 已完成 | 292a66063 | `--filter BakerModel` 通过 |
| Step 3 | 独立 worker 工程 `App/CodeTools/TitanBaker`：CLI、BVH、光线求交（含实例变换）、`--selftest`，接入构建脚本与测试 | 已完成 | 288111a29 | worker 单测 + `--selftest` 通过 |
| Step 4 | TitanCMD `ExeCmd=Bake`：落盘合成 job → 拉起 worker → 读回并校验 result | 已完成 | e2e3258bb | `--filter BakerEndToEnd` 通过 |
| Step 5 | 场景导出器 `TtBakeSceneExporter`：引擎场景节点 → Bake 场景模型（变换/灯光/网格转换可纯测；材质 flags 留到 M2） | 已完成 | bc8977377 | `--filter BakerExporter` 通过 |
| Step 6 | 收尾：质量门禁检查（LP64 guard、layout guard、EngineConfig、Mac 源清单、sln 解析/登记 `TitanBaker.csproj`）、文档状态回填与总结 | 已完成 | 本次提交 | LP64 / EngineConfig / Mac cmake / sln 解析退出码 0；`--filter Baker` 全部通过；BuildScriptLayout.Tests 仅剩基线预存问题（见下方备注） |

已知基线问题（非本迭代引入）：`BuildScript/tests/BuildScriptLayout.Tests.ps1` 报告 `BuildScript/setup_ml_python.ps1` 位于 BuildScript 根目录；该文件由 main 的机器学习提交 `a27d5d97b` 引入，本迭代未改动该脚本，留待其 owner 迁移到功能子目录并同步 sln 与注释引用。

### 每步执行约束

- 每步只允许 ≤ 10 个修改/新增文件（文档状态回填计入当前步骤文件数）。
- 每步验证命令（在仓库根执行，需带 `-c safe.directory=D:/titanengine` 的 git 约定）：
  - 单测：`dotnet test Tests/Titan.Tests.Base/Titan.Tests.Base.csproj --filter "<Filter>" -v minimal /p:SolutionDir=d:\titanengine\ /p:TitanRoot=d:\titanengine\`
  - 编译：同上（`dotnet test` 会先构建依赖的 `Engine.Window` / `TitanCMD` / `Titan.Tests.Base`）。
- 每步完成后：更新本文件状态表 → 提交（commit message：`TitanBaker Step N: <摘要>`）。

## 3. 契约预览（v3）

容器布局（全部小端）：

```
header(24) : magic "TBKF"(0x464B4254) | version u32 | kind u32 | exporterHash u32 | solverHash u32 | sectionCount u32
table      : sectionCount * 24 bytes { type u32, reserved u32, offset u64, size u64 }
padding    : 8 字节对齐
payload    : 各 section 原始字节
```

- `Kind`：`Request=1` / `Scene=2` / `Result=3`
- `Section`：RequestTasks=1、ProbeRays=2、SceneMeta=3、Geometries=4、Instances=5、Lights=6、ResultMeta=7、RayResults=8、LightmapDesc=9、LightmapTexels=10、LightmapIrradiances=11
- 任务类型 `EBakerTaskKind`：RayProbe / DirectLight / AO / GI / ReflectionProbe / SHProbe / SDF / LightmapDirect(7)
- 灯光类型 `EBakerLightKind`：Directional / Point / Spot
- v2 变更：新增 `LightmapDirect` 任务；Request 新增 `LightmapDesc`（Width/Height/RayBias）+ `LightmapTexels`（图集 X/Y + 采样点 Position + Normal，与场景同局部空间），Result 新增 `LightmapIrradiances`（图集 X/Y + float RGB 辐照度）。`ContractVersion`/`ExporterHash`/`SolverHash` 均递增为 2；LightmapDirect 编码/解码会校验图集尺寸上限（8192）、texel 不越界、位置/法线/辐照度有限，v1 文件被拒绝。
- v3 变更：`BakerInstance` 新增 `CastShadow`/`AcceptShadow` 标志（Instances section 每个实例写入 1 字节 flags：bit0=CastShadow、bit1=AcceptShadow，保留位非零即拒绝），阴影求交只被 `CastShadow=true` 的实例遮挡（RayProbe 仍命中全部实例）；`ContractVersion`/`ExporterHash`/`SolverHash` 均递增为 3，v1/v2 文件被拒绝。

## 4. 后续里程碑（不在本轮执行范围内）

- **M1 直接光 / AO**：多 task 分片、相机/灯光可见性、面积采样、确定性种子。
- **M2 材质通道化**：沿用 `material_to_texture.rpolicy` 经验，新增 MRT F16 的材质 GBuffer 抓取（albedo/normal/roughness/emissive 分离、线性化），替换单张 8bit 混色输出。
- **M3 GI / 探针**：路径追踪或辐照度缓存、SH / 探针溢出与消费者接入。
- **M4 原生后端**：Embree CPU 与 DXR GPU 后端，保持 CLI 与文件契约不变。
- **M5 调度**：多 worker 队列、进度/取消、缓存失效策略。

## 5. M1：TtScene → BakerScene 与最小 lightmap 闭环

目标：在 `content/tutorials/lightbacker/` 建立测试场景，打通「引擎 TtScene 资产 → BakerScene → worker 直接光求解 → lightmap 输出」的最小链路（只做直接光，不含间接光）。

### M1 关键决策（默认值）

1. 内容目录：`content/tutorials/lightbacker/`；教程文档：`Documents/tutorials/lightbacker.md`。
2. 首个验证场景：先以现有 `tutorials/gi/cornell/cornell.scene` 验证导出链路，再用 TitanCMD 程序化生成 lightbacker 专用最小场景（平面 + 光源）。
3. 首个 lightmap：网格 UV0、单张 atlas（默认 64×64）、结果内部保留 float 辐照度，输出 8bit RGB PNG 便于检查。
4. LightmapDirect 直接光语义（worker 参考实现）：输出辐照度 E = Σ L·cosθ（不除 π、不乘 albedo）；Directional/Spot 的 Direction 为光线前进方向（场景点指向光源 L = -Direction）；Point/Spot 为平方反比衰减，Range > 0 时叠加窗口 (1-(d/R)^4)^2 且 d≥R 截断；Spot 在 Inner/OuterConeCos 间 smoothstep 衰减；阴影为硬阴影（阴影射线起点沿法线偏移 RayBias）。
5. lightmap 出图约定：引擎侧按 UV0 把三角形光栅化到 W×H 图集，texel (X,Y) 采样 UV=((X+0.5)/W,(Y+0.5)/H)，PNG 第 0 行对应 Y=0，UV 重叠先遍历优先，缺少 UV0 或变换退化的实例跳过；出图 radiance = E/π × Exposure，做 sRGB 伽马 1/2.2 编码为 8bit RGB PNG，未覆盖 texel 为黑色。

### M1 细粒度步骤与状态

| Step | 内容 | 状态 | 提交 | 验收 |
| --- | --- | --- | --- | --- |
| Step 7 | 打通 `TtScene` → `BakerScene`：`ExeCmd=Bake SceneAsset=` 引擎内加载场景资产 → 导出落盘 `scene.baker`（给了 `Request=` 则继续跑 worker）；导出器补齐 `TtPrimitiveMeshNode`（`RenderMesh.MaterialMesh` + `Placement.AbsTransform`） | 已完成 | 771ac67a8 | 编译通过 + Baker 单测 64/64 + TitanCMD 实测 cornell：`geometries=2 vertices=703 triangles=1008 instances=4 lights=1` |
| Step 8 | 新建 `content/tutorials/lightbacker/` 测试场景（TitanCMD `ExeCmd=BakeSceneGen` 程序化创建 `floor.vms` + `lightbacker.scene`，走 `SaveAssetTo`） | 已完成 | f398b034f | `ExeCmd=BakeSceneGen` 生成 `content/tutorials/lightbacker/{floor.vms,floor.vms.ameta,lightbacker.scene*}`；Step 7 导出实测 `geometries=1 vertices=4 triangles=2 instances=1 lights=1`，落盘 `cache/bake/lightbacker/scene.baker` |
| Step 9 | 契约 v2：新增 `LightmapDirect` 任务（texel 采样输入 + 辐照度输出），递增 `ContractVersion`/`ExporterHash`/`SolverHash` | 已完成 | 0d663016d | 契约往返单测：新增 `BakerLightmapContractTests` 8 项，`--filter Baker` 72/72 通过 |
| Step 10 | Worker 直接光求解：方向/点/聚光 + 阴影射线 + 法线余弦，输出 texel 辐照度 | 已完成 | 15b7eea5d | `BakerDirectLightSolver` 接入 `BakerTracer.TraceAll`；新增 `BakerLightmapSolverTests` 13 项（余弦/颜色/逆面/遮挡/逆平方+Range 窗口/聚光锥/多灯相加/端到端文件往返），`--filter Baker` 85/85 通过（含 `--selftest`） |
| Step 11 | lightmap 出图与一键闭环：`ExeCmd=Bake SceneAsset=... Lightmap=` 生成 PNG + 教程文档 `Documents/tutorials/lightbacker.md` | 已完成 | dc328ca8f | 新增 `BakerLightmapAtlas`/`BakerLightmapImage`（UV0 光栅化 + 辐照度转 RGB8 + 最小 PNG 编码）/`TtBakerJobRunner.RunLightmapDirect` 与 `Lightmap=/AtlasSize=/Exposure=` 参数；新增 `BakerLightmapPipelineTests` 13 项，`--filter Baker` 98/98 通过；TitanCMD 实测 lightbacker：`size=64x64 texels=4096`，产出 `cache/bake/lightbacker/lightmap.png`（64x64 RGB8 PNG） |
| Step 12 | 收尾：质量门禁、文档状态回填与总结 | 已完成 | 444705dbd | LP64 guard 退出码 0、`NativeLongTypes.Tests` 通过、`EngineConfigLayout.Tests` PASS、`dotnet sln list` 退出码 0（含 `TitanBaker.csproj`/`TitanCMD.csproj`）；`BuildScriptLayout.Tests` 仅剩 baseline `setup_ml_python.ps1` 问题；`--filter Baker` 98/98 全绿 |
| Step 13 | 引擎侧统一 lightmap 作业 `BakerLightmapJob`（worker 定位/进程执行/LightmapDirect 端到端），`TtBakerJobRunner` 改为委托复用 | 已完成 | d445402a1 | 新增 `BakerLightmapJob.cs` 并登记 `Bake.projitems`；`TtBakerJobRunner.ResolveWorkerPath/RunJob/RunLightmapDirect` 委托（保持原有异常与输出语义）；新增 5 项 `BakerLightmapJob` 测试，`--filter Baker` 103/103 通过 |
| Step 14 | SceneEditor 烘焙入口：工具栏 `Bake Lightmap` 按钮、顶层 `Bake` 菜单（Bake Lightmap / Bake Panel）、`Bake` 面板（AtlasSize/Exposure/Bake/状态/Open Folder），UI 线程导出场景 + 后台线程跑 `BakerLightmapJob` | 已完成 | 69be35d8b | 新增 `SceneEditor_Bake.cs` 并登记 `Editor.projitems`；`SceneEditor.cs` 接入菜单/工具栏/停靠/绘制；`Engine.Window` 编译成功（38 既存警告，无新增） |
| Step 15 | 收尾：编辑器入口文档补充、质量门禁与总结 | 已完成 | 本次提交 | `Engine.Window` 编译通过；LP64 guard / `NativeLongTypes.Tests` / `EngineConfigLayout.Tests` / `dotnet sln list` 通过；`--filter Baker` 103/103 全绿；`lightbacker.md` 补充编辑器 Bake 入口说明 |
| Step 16 | 节点级 lightmap 参数与自动 UV chart 布局：新增 `TtNodeLightmapSettings`（`Enabled/AtlasSize/Exposure`）挂 `TtNodeData.Lightmap` 并序列化；`TtBakeSceneExporter.ExportWithNodes` 输出节点→实例映射与参数快照；`BakerLightmapAtlas.RasterizeNode` 按顶点索引连通性拆 chart、统一缩放 + shelf packing（padding=2）解决多实例/多面 UV 重叠 | 已完成 | 178fae67a | 新增 `BakerLightmapLayoutTests` 7 项（六面盒体 6 chart 各自覆盖、共享几何多实例各自布局、子集实例、空选择、无 UV、非法参数、设置默认值），`--filter Baker` 110/110 通过 |
| Step 17 | 按节点分批烘焙 `BakerLightmapJob.RunPerNode`：每节点独立图集/曝光、输出 `nodes/<安全节点名_序号>/{request.baker,result.baker,lightmap.png}`；禁用节点跳过，单节点失败（非法参数/0 texel/worker 异常）记录 `Error` 不中断其他节点；极小图集自适应缩小 padding | 已完成 | 9b3259b1f | 新增 `BakerLightmapPerNodeTests` 5 项（双节点独立出图与曝光差异、单节点失败隔离、0 texel 不中断、目录名净化、非法参数），`--filter Baker` 115/115 通过 |
| Step 18 | SceneEditor Bake 面板按节点改造：每节点 `Enabled/AtlasSize/Exposure` 编辑（绑定 `NodeData.Lightmap`）、按节点结果列表（完成/跳过/失败与原因）、`Open PNG`/`Open Folder` 系统打开与面板内嵌预览（StbImageSharp 解码 + 瞬态 SRV，切换/重新烘焙/Dispose 时释放）；教程与文档更新 | 已完成 | fb16542f5 | `Engine.Window` 编译成功（38 既存警告，无新增）；`--filter Baker` 115/115 全绿；`lightbacker.md` 更新节点参数/输出目录/内嵌预览说明 |
| Step 19 | TitanCMD `ExeCmd=Bake SceneAsset=... Lightmap=` 切到按节点烘焙：`TtBakerSceneExport` 改用 `ExportWithNodes` 携带节点映射与参数，CLI 逐节点构建 `BakerLightmapNodeSettings`（显式 `AtlasSize=/Exposure=` 才覆盖节点设置），调用 `BakerLightmapJob.RunPerNode` 并汇总每节点输出；cornell 场景实测验证 | 已完成 | 本次提交 | `TitanCMD` 编译通过；cornell 实测每节点输出非黑 PNG（布局/亮度按节点独立） |
| Step 20 | SceneEditor 节点 lightmap 设置迁入 NodeDetails：移除 Bake 面板逐节点参数列表（改为提示）；NodeDetails 顶部为所选可烘焙节点提供 `Open Baked PNG` / `Open Output Folder` / `Preview`；Bake 面板 `Open Output Folder` 常驻并新增磁盘已有产出列表（`Existing Bake Outputs`）；`BakerLightmapJob.GetNodeDirNamePrefix` 用于从磁盘定位节点产物 | 已完成 | 本次提交 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 115/115 全绿；`lightbacker.md` 更新 NodeDetails 参数与产物打开说明 |
| Step 21 | 烘焙参数下沉到网格节点数据：`Lightmap` 从 `TtNodeData` 移到新基类 `TtMeshBaseData`（`TtMeshNodeData` / `TtPrimitiveMeshNodeData` / `TtInstanceMeshNodeData` 继承）；`Lightmap` 属性分别挂到 `TtMeshNode` / `TtPrimitiveMeshNode` / `TtInstanceMeshNode`（非网格节点不再显示）；`TtBakeSceneExporter` 从 `TtMeshBaseData` 读取参数 | 已完成 | 0c00a4265 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 116/116 全绿；`lightbacker.md` 更新节点数据归属说明 |
| Step 22 | 契约 v3：`BakerInstance` 新增 `CastShadow`/`AcceptShadow` 标志（显式无参构造默认 `true`，codec 写入/校验 flags 字节），`BakerSceneBuilder.AddInstance` 透传标志；`BakerTracer` 新增 `IntersectShadow`，阴影射线只被 `CastShadow=true` 的实例遮挡；`ContractVersion`/`ExporterHash`/`SolverHash` 递增为 3，拒绝 v1/v2 文件 | 已完成 | a6ff9d569 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 118/118 全绿（新增实例 flags 往返/Builder 透传与 `CastShadow=false` 不遮挡阴影测试） |
| Step 23 | 导出器/图集/编辑器遵循节点设置：新增 `TtBakeSceneExporter.IsNodeVisibleForExport`（跳过 `Transient` 子树、`SelfInvisible`、祖先 `ChildrenInvisible`、编辑器隐藏及其后代）；网格节点 `IsCastShadow`/`IsAcceptShadow` 透传实例，仅 `IsAcceptShadow=true` 的节点进入 lightmap 目标列表，两者均 false 的网格不导出；`BakerLightmapAtlas.Rasterize/RasterizeNode` 跳过 `AcceptShadow=false` 实例；`SceneEditor_Bake.IsBakeableNode` 对齐 | 已完成 | 本次提交 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 122/122 全绿；`lightbacker`/`cornell` 场景实测导出实例数不变（1 / 4）；`lightbacker.md` 补充节点参与规则 |
| Step 24 | 修复原生 `FMeshDataProvider::BuildLightMap`（xatlas MIT）：按输出 `xref` 重映射全部顶点流、重建索引缓冲（32 位溢出自动切换）、同步 `VertexNumber/PrimitiveNumber/IsIndex32/StreamTypes` 与 AABB，uv 归一化写入 `VST_ExtraUV(x=u,y=v,z=w=0)`；配置 `fixWinding=true`、padding=2、bilinear | 已完成 | 01e278fa8 | 原生 `Core.Window` 编译通过；`Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 122/122 全绿 |
| Step 25 | 导出器自动确保 lightmap UV：优先读取 `VST_ExtraUV.xy`（xnd 属性 `ExtraUV`），用 `IsUsableLightmapUV` 校验（有限/[0,1]范围/非退化/UV 面积与无重叠）；缺失或无效时调用 `FMeshDataProvider::BuildLightMap`（xatlas 自动展 UV + 打包）并 `ToMesh` 回写 `TtMeshPrimitives`，清除失效 Meshlets 后 `SaveAssetTo` 落盘 `.vms`；`Export`/`ExportWithNodes` 新增可选 `BakerExportOptions` | 已完成 | 本次提交 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 124/124 全绿（新增 `IsUsableLightmapUV` 2 项）；TitanCMD 实测 lightbacker：`floor.vms` 写回 `ExtraUV` 流（641→760 字节）、`scene.baker` UV 为不重叠四角布局、二次烘焙不再改写文件（幂等） |
| Step 26 | xatlas 焊接容差修复与回退误判启发式：`FMeshDataProvider::BuildLightMap` 按 AABB 对角线设置相对 `meshDecl.epsilon`（`diag*1e-5`，下限 `1e-6`）强制走 BVH 容差焊接，修复非索引 triangle soup 共享角点无法合并导致 UV 面积利用率极低；回退 `IsUsableLightmapUV` 中误拒 xatlas 合法 ExtraUV 的 triangle-soup 启发式；更新 `box.vms`/`box.vms.ameta`（6 等面积 chart 布局 + 一致 hash） | 已完成 | 本次提交 | 原生 `Core.Window` + `Engine.Window` 编译通过；`--filter Baker` 124/124 全绿；TitanCMD cornell 实测 `box.vms` 由 7 chart/面积 0.4724 变为 6 chart/面积约 0.6522（理论最优 0.667），`sphere.vms` 1 component/0.9087 不受影响；`box.vms` SHA256 与 `box.vms.ameta` AssetFiles Hash 一致 |

### M2 计划：烘焙资产化、预览与材质手动采样（Step 27–30）

> 决策（本轮用户确认）：**暂不扩充 GBuffer**（新增 RT 是大事）。先把 lightmap 烘焙结果落成正确的运行时资产、可正确预览；再由材质新增采样节点让用户手动把烘焙贴图接到 Albedo/Emissive 上验证 lightmask 是否正确（会再被光照计算一次，非物理正确，仅用于验证）。验证通过后再决定 GBuffer 架构（最小方案：取 1 bit 存 shadow mask）。

关键约束：运行时材质只能对网格 `vExtraUV` 做一次仿射采样，因此 Step 28 把节点布局从“按 chart 拆包（每 chart 独立 scale/offset，不是单一仿射）”换成“每实例一个 cell + 网格 ExtraUV bbox 归一化仿射映射”（`atlasUV = meshUV * UVScale + UVBias`），并合成场景级图集与 metadata。因此要让材质能按网格 UV 采样到正确结果，仍然需要：

- 场景级 atlas 元数据记录每个节点/实例 cell 在图集中的子区与 UV 仿射变换（`UVScale`/`UVBias`），供材质采样节点手动填写或后续自动绑定。
- runtime `.srv` 必须带持久化 `.ameta`（`TtSrViewAMeta`，含 `AssetId`），因为 `TtTextureCookManager.GetCookedPath` / `TtSrView.LoadSrvMipmap` 依赖已注册的 ameta；而 `AssetMetaManager.LoadMetas()` 只扫描 Engine/Game/Cloud，Runtime 资产需要按需加载/注册路径。

| Step | 内容 | 状态 | 提交 | 验收 |
| --- | --- | --- | --- | --- |
| Step 27 | RName / FileManager 增加 Runtime 根：`ERNameType.Runtime`（Cloud 之后、Count 之前），`ESystemDir.BakeRuntime`（`cache/bake/runtime`），构造时建目录；`RName.GetAddress` 支持 Runtime；`GetRNameFromAbsPath` 优先匹配 runtime 根避免命中 Cache；`FileManager.GetRoot2` 支持 Runtime；补路径/类型单测；确认 Content Browser 不把 Runtime 显示为根目录 | 已完成 | 本次提交 | `--filter Baker` 129/129 全绿（新增 `BakerRuntimeRNameTests` 5 项：枚举顺序/名称规范化与类型保持/ParseFrom 往返/枚举名解析/无引擎 GetAddress 返回 null）；已确认 `FolderView`/`ContentBrowser` 根目录只遍历 Game/Engine/Cloud，Runtime 不显示 |
| Step 28 | 每实例 cell 的 lightmap 布局与场景图集合成（纯 C#）：新增 `BakerLightmapSceneLayout`（每实例一个 `AtlasSize×AtlasSize` cell、UV bbox 归一化仿射映射、四周 1 texel 边界防止线性采样串色、多实例 2 的幂倍增网格排布）；`BakerLightmapJob.RunPerNode` 切到新布局并记录每节点 `Rgb8` 与 `Cells`；全部节点完成后把成功节点块 shelf 打包成场景级 power-of-two 图集，输出 `scene_lightmap.png` + 确定性 `scene_lightmap.json`（每 cell 的最终 `uvScale/uvBias`、区段、曝光、texel 数）并挂到 `outcome.SceneAtlas`；保留旧 `BakerLightmapAtlas.RasterizeNode` 与既有测试 | 已完成 | 本次提交 | `Engine.Window`/`TitanCMD` 编译通过；`--filter Baker` 134/134 全绿（新增 `BakerLightmapSceneAtlasTests` 5 项，更新 `BakerLightmapPerNodeTests` 的 cell 布局 texel 数）；TitanCMD 实测 cornell 输出 `scene_lightmap.png`（64x64）与 `scene_lightmap.json`（1 cell / 2460 texel，含 UV 仿射映射） |
| Step 29 | 场景级 lightmap atlas `.srv` 资产化与预览：输出到 `cache/bake/runtime/lightmap/<scene>.srv`（`TtXndHolder("TtSrView")` + `SaveLdrToRawNode` + `SaveDescToNode` + `SaveXnd`），写/注册 `.srv.ameta` 并触发 Cook；`AssetMetaManager.LoadMetas` 支持扫描 Runtime 根；metadata JSON 写入 xnd 根属性/旁路 `.atlas.json`；SceneEditor / TitanCMD 对接并展示场景 atlas 预览与每实例 UV 变换 | 已完成 | 本次提交 | 新增 `BakerLightmapRuntimeAsset.cs`（slug/RName/`.srv`/`.ameta`/Cook）与 `BakerLightmapRuntimeAssetTests` 7 项，`Engine.Window`/`TitanCMD` 编译通过（0 错误），`--filter Baker` 141/141 全绿；TitanCMD 实测 cornell 生成 `cache/bake/runtime/lightmap/cornell.srv`、`.srv.ameta`（AssetName=Runtime,lightmap/cornell.srv）、`.srv.atlas.json` 与 cooked `.dxt`，`cooked=True` |
| Step 30 | 材质新增 Lightmap 采样节点：手动指定场景 atlas `.srv`，默认用 `input.vExtraUV`（叠加 `UVScale`/`UVBias`），注册 `UsedSrView`/`UsedSamplerStates`，`MaterialOutput.GetVSNeedStreams`/`GetPSNeedInputs` 请求 `VST_ExtraUV`/`PST_ExtraUV`，输出可接 Albedo/Emissive 验证 lightmask | 已完成 | 本次提交 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 148/148 全绿（新增 `BakerLightmapMaterialNodeTests` 7 项：方法元数据/名称唯一/节点默认值/Runtime `AssetRName` 解析/资产优先级/ExtraUV 流请求/SysFunction 入口）；用法：材质图 `Texture → SampleLightmap`，`AssetRName` 填 `lightmap/<scene>.srv:Runtime`，`UVScale`/`UVBias` 取 `<scene>.srv.atlas.json` 每实例 cell 的仿射参数，`rgb` 接 `Albedo`/`Emissive` 验证（`Linearize` 默认 true 按 1/2.2 解码落盘 gamma）；节点自动请求 `USE_VS_ExtraUV`/`USE_PS_ExtraUV`，采样入口为 `SysFunction.cginc` 的 `SampleLightmap`/`SampleLightmapLinear` |
| Step 31 | Runtime 根支持在 Content Browser 显示（默认隐藏）：`FolderView` 新增可配置可见根类型集合（Game/Engine/Cloud/Runtime，默认 Game/Engine/Cloud），持久化到 `DynConfigData`（`ContentBrowserVisibleRoots`）并阻止隐藏最后一个根；ContentBrowser 工具栏右上角新增齿轮设置图标与勾选弹窗，切换后同步两个 `FolderView`、回退被隐藏类型的当前目录/`GlobalFocusAsset` 并刷新扫描；`FolderView` 创建文件夹根名映射补 Runtime；Runtime `.srv` 重烘焙先锁定旧 AssetId、从 `AssetMetaManager` 注销旧 ameta（清 `RName.mAMeta`）、驱逐 `TtTextureManager` 旧缓存（新增 `EvictTexture`），写文件后重建/更新 `TtSrViewAMeta` 并保存+注册再 Cook | 已完成 | 本次提交 | `Engine.Window` 编译通过（0 错误，38 既存警告）；`--filter Baker` 153/153 全绿（新增 `BakerContentBrowserRootVisibilityTests` 5 项：默认隐藏 Runtime、解析忽略非法/非根类型、空值回退默认、序列化往返、切换及最后可见根保护）；配置项 `ContentBrowserVisibleRoots` 可在齿轮弹窗勾选显示哪些 `ERNameType`，设置落盘到 `cache/DynConfigData.dcd` |
| Step 32 | 烘焙结果自动回写节点：`TtNodeLightmapSettings` 新增 `AtlasRName` 与 `List<TtNodeLightmapCell> Cells`（按 `(SubMeshIndex, 节点内 InstanceIndex)` 存 `UvScaleU/V`/`UvBiasU/V`，提供 `SetCell`/`FindCell`/`TryGetUVTransform`）；`TtBakeSceneExporter.BakerExportNode` 新增 `SourceNode` 与平行的 `InstanceSubMeshIndices`（`GetOrBuildGeometryIndices` 缓存改 `BakerGeometryMapping` 同时记录原始 submesh 下标）；新增 `BakerLightmapSceneBinding.Apply` 在 runtime 资产保存成功后把场景图集 Runtime RName 与每 cell 仿射写回节点 `TtMeshBaseData.Lightmap`，SceneEditor Bake 持有本次导出结果并在 `EnsureBakeRuntimeAsset` 调用 | 已完成 | 本次提交 | `MainEditor`/`Engine.Window` 编译通过（0 错误，6 既存警告）；`--filter Baker` 156/156 全绿（新增 `BakerLightmapSceneBindingTests` 2 项：多实例×多 submesh 仿射与图集 RName 回写 + 旧 cell 清理/无效 cell 跳过；空图集名保留旧 AtlasRName） |
| Step 33 | 全自动 ShadowMask 采样基础设施：shader 侧新增 `CBuffer/VarBase_Lightmap.cginc`（`cbLightmap DX_BIND_B(6)`：`LightmapUVScaleBias`/`LightmapExtraData`），`SysFunction.cginc` 声明 `LightmapAtlasTexture`/`LightmapAtlasSamp`（`DX_AUTOBIND`）与 `SampleShadowMask(extraUV)`（图集采样后按 2.2 解码取 luminance），`DummyShading.GetReferValue` 引用两字段防裁剪，`InstancingModifier` 用 per-instance extra 对 `vsOut.vExtraUV` 做仿射变换（`LightmapExtraData.x = submeshIndex*4`）；C# 侧 `TtShaderBinderIndexer.cbLightmap`、`TtLightmapCBufferVarIndexer`（CoreShaderBinder 注册）、`TtMaterial.UseShadowMaskSample`、`TtRenderMesh.TtAtom.BindLightmapDrawCall` 在 drawcall 提交阶段自动绑定 atlas SRV/sampler 与 `cbLightmap`（普通网格按 `(SubMeshIndex,0)` 取 UV 仿射，实例网格 UV 走 extra），`TtInstanceMeshNode.BuildInstanceLightmapExtra` 把每实例每子网格 `[scaleU,scaleV,biasU,biasV]` 打包进 `PushInstance` extra | 已完成 | 915da9a0e + 本次提交 | `MainEditor` 编译通过（0 错误，38 既存警告）；`--filter Baker` 156/156 全绿 |
| Step 34 | 材质新增全自动 ShadowMask 采样节点：`ShadowMaskSampleNode`（不暴露手工纹理/UV 参数，默认采样 `input.vExtraUV`），`TtCoreMaterialShader.SampleShadowMask(Vector4 extraUV)` 占位与菜单 `Texture → SampleShadowMask`；`MaterialOutput.GetVSNeedStreams`/`GetPSNeedInputs` 纳入 `ShadowMaskSampleNode` 请求 ExtraUV 流；`TtMaterial` 在 `GenMateralGraphCode` 与 `LoadXnd` 扫描材质图自动维护 `UseShadowMaskSample` | 已完成 | 本次提交 | `MainEditor` 编译通过（0 错误）；`--filter Baker` 159/159 全绿（新增 3 项：`SampleShadowMask` 元数据、节点可无原生库创建、自动绑定 shader 约定断言；ExtraUV 流请求断言扩展） |
| Step 35 | ShadowMask 位写入改为材质级宏开关：`TtMaterialOutput.IsFieldPinLinked` 判断 Output pin（Trim 后名）是否已连线；`TtMaterial` 新增 `HasShadowMaskOutput`（`GenMateralGraphCode`/`LoadXnd` 自动维护，`LoadXnd` 改为图解析回填后再 `UpdateShaderCode`），`TtMaterialInstance` override 转发父材质；`UpdateShaderCode` 仅在已连线时生成 `#define MTL_USE_SHADOWMASK 1`，`DeferredBasePassPS.cginc` 用 `#if defined(MTL_USE_SHADOWMASK)` 包裹 `mtl.mShadowMask >= 0.5` 分支（保留 `RenderFlags_10Bit = MaterialRenderFlags | MeshRenderFlags` 基础赋值）；已确认 `DeferredDirLighting.cginc` 尚无读取 `ERenderFlags_ShadowMask`（仅 `DeferredCommon.cginc` 提供 `GBuffer.IsShadowMask()` 未被调用） | 已完成 | 本次提交 | `MainEditor` 编译通过（0 错误）；`--filter Baker` 161/161 全绿（新增 2 项：base pass 宏守卫断言、`HasShadowMaskOutput` 属性/实例转发/pin 连线判定） |
| Step 36 | 光照侧消费 ShadowMask bit：`DeferredDirLighting.cginc` 在 `output.RT0.a = 1.0h;` 之后、动态阴影 `#if ENV_EShadowMode` 之前增加 `GBuffer.IsShadowMask()` 快速路径，命中时直接 `ShadowValue = 0.0h`（与动态阴影做逻辑或，视作完全遮蔽）并 `output.RT0.a = 0.0h`，`else` 包住全部动态阴影/接触阴影计算以跳过阴影采样；覆盖 Csm/Advance/None 与 Csm/Advance 无动态阴影情况 | 已完成 | 本次提交 | `--filter Baker` 162/162 全绿（新增 1 项：DeferredDirLighting 消费 ShadowMask 断言：读取 `IsShadowMask()`、ShadowValue 置 0、位于动态阴影之前） |
| Step 37 | 修正 ShadowMask 消费方向：`SampleShadowMask` 返回图集亮度（亮=受光），base pass 写入 bit 的语义即“受光”，Step 36 将命中像素置 `ShadowValue = 0` 会把受光区压黑；改为与 ShadowValue 做逻辑或（命中 `GBuffer.IsShadowMask()` 时 `ShadowValue = 1.0h` 完全受光并跳过动态/接触阴影采样，不再置 `output.RT0.a = 0`） | 已完成 | 本次提交 | `--filter Baker` 162/162 全绿（更新 DeferredDirLighting 消费断言：命中置 `ShadowValue = 1.0h` 且 RT0.a 不标阴影） |
| Step 38 | ShadowMask 消费改为半亮近似 + 新增有效性位：`ERenderFlags.ShadowMaskValid = (1 << 3)`（保留位）由 base pass 在 `MTL_USE_SHADOWMASK` 守卫内置位（区分烘焙暗部与没连节点的普通材质），`DeferredCommon.cginc` 新增 `HasShadowMaskValid()`；`DeferredDirLighting.cginc` 去掉 if/else 包裹，改为 `BakedShadowValue = Valid ? (IsShadowMask() ? 1.0h : 0.5h) : 1.0h`，动态/接触阴影照常计算后在末尾 `ShadowValue = min(ShadowValue, BakedShadowValue)`（参照 UE `DeferredLightingCommon.ush` 的静态阴影因子 `PrecomputedShadowFactors` 与动态阴影组合思路，1-bit 下暗部保留半亮避免死黑） | 已完成 | 本次提交 | `--filter Baker` 162/162 全绿（更新消费断言：HasShadowMaskValid 门控、`? 1.0h : 0.5h`、末尾 min 合并、base pass 写入 Valid 位、enum 定义） |
| Step 39 | 明确 `IsShadowMask()` 语义为“处于烘焙阴影内”：base pass 写入条件从 `mtl.mShadowMask >= 0.5`（亮度=受光）改为 `< 0.5`（SampleShadowMask 图集亮度暗=烘焙阴影）；`DeferredDirLighting.cginc` 改为 `BakedShadowValue = (HasShadowMaskValid() && IsShadowMask()) ? 0.5h : 1.0h`（烘焙阴影内取天光级别的最淡阴影 0.5，阴影外不产生烘焙阴影），动态/接触阴影末尾仍 `ShadowValue = min(ShadowValue, BakedShadowValue)` 取更暗者合并 | 已完成 | 本次提交 | `--filter Baker` 162/162 全绿（更新断言：base pass `< 0.5` 写入、IsShadowMask 与 Valid 双门控置 0.5） |
| Step 40 | 烘焙阴影因子改为按天光强度计算：`DeferredDirLighting.cginc` 中 `BakedShadowValue` 不再写死 0.5，改为 `saturate(SkyIrr / max(SunIrr + SkyIrr, 1e-4h))`，其中 `SunIrr = dot(Cdir, LumWeights) * Idir * NoL`、`SkyIrr = dot(lerp(Cground, Csky, 0.5*N.y+0.5), LumWeights) * Ienv_light`（当前 shader 的天光强度即 `Csky/Cground * Idir*0.2`，`FDirLight.SkyLightIntensity` 未被填充）；天光越强阴影越淡、太阳越强阴影越深，阴影外仍为 1.0 | 已完成 | 本次提交 | `--filter Baker` 162/162 全绿（断言替换：SkyIrr/SunIrr 公式、不再存在写死 0.5） |

### M1 总结

- 链路已打通：`TtScene（lightbacker.scene）→ TtBakeSceneExporter → BakerScene → UV0 图集光栅化 → TitanBaker worker 直接光求解 → float 辐照度结果 → RGB8 PNG`。
- 新增测试：Step 7/8 导出器与场景生成、Step 9 契约 v2（8 项）、Step 10 直接光求解（13 项）、Step 11 出图链路（13 项）、Step 13 `BakerLightmapJob`（5 项）；`--filter Baker` 合计 103/103 通过。
- 编辑器入口（Step 13–15）：引擎侧 `BakerLightmapJob` 作为唯一实现，TitanCMD 与编辑器共用（避免两份逻辑漂移）；SceneEditor 工具栏 `Bake Lightmap` / 菜单 `Bake` / `Bake` 面板触发烘焙，UI 线程导出场景 + 后台线程执行，产物写到 `cache/bake/editor/<场景资产名（非法字符替换为 _）>/lightmap.png`（同目录含 scene/request/result.baker）；面板支持 Atlas Size / Exposure 调整与 Open Folder。
- 待后续里程碑：间接光/GI、材质 albedo/normal 通道化、lightmap 资产导入与材质消费、原生后端与多 worker 调度。
- 节点级烘焙（Step 16–21）：每个可烘焙网格节点数据（`TtMeshBaseData`，由 `TtMeshNodeData` / `TtPrimitiveMeshNodeData` / `TtInstanceMeshNodeData` 继承）的 `Lightmap` 独立保存 `Enabled/AtlasSize/Exposure`（在 NodeDetails 的 `Lightmap` 分类中编辑）；`RunPerNode` 按节点使用独立图集与自动 UV chart 布 局（解决多实例/基础网格 UV0 全为 [0,1]² 时单图集全黑的问题），输出到 `nodes/<节 点名>_<序号>/`；编辑器 NodeDetails 与 Bake 面板均可打开/预览对应节点的 PNG 与输出目录（含磁盘已有产出）。
