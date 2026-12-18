# lightbacker：最小直接光 lightmap 烘焙示例

本教程演示 TitanEngine 的离线烘焙最小闭环：把 `lightbacker` 测试场景导出为 Baker 场景文件，交给独立 worker 进程 `TitanBaker` 计算直接光辐照度，并输出一张 8bit RGB PNG lightmap。

> 适用范围：当前只做**直接光 + 硬阴影**（方向光 / 点光 / 聚光），不包含间接光、GI、材质 albedo 与降噪。

## 1. 场景资产

测试场景位于 `content/tutorials/lightbacker/`：

| 文件 | 说明 |
| --- | --- |
| `floor.vms` | 4 顶点、2 三角形的平面网格（UV0 覆盖整张 `[0,1]²`，法线朝上；烘焙导出时会自动生成 lightmap UV 并写回 `ExtraUV` 属性 xy） |
| `lightbacker.scene` | 场景资产：一个 `floor.vms` 实例 + 一盏方向光 |

若需要重建场景资产，可运行：

```powershell
TitanCMD.exe CookCfg=content\config\engineconfig_windows_cook.jscfg ExeCmd=BakeSceneGen
```

（在仓库 `binaries/` 目录下运行，可执行文件位于 `binaries/net10.0/TitanCMD.exe`。）

## 2. 一键烘焙 lightmap

在 `binaries/` 目录下运行：

```powershell
.\net10.0\TitanCMD.exe CookCfg=..\content\config\engineconfig_windows_cook.jscfg `
  ExeCmd=Bake SceneAsset=tutorials/lightbacker/lightbacker.scene `
  Lightmap=..\cache\bake\lightbacker
```

命令执行流程：

1. 引擎内加载 `.scene` 资产，经 `TtBakeSceneExporter.ExportWithNodes` 导出为 `cache/bake/scene/scene.baker`，同时得到每个可烘焙节点到实例子集的映射及其 `TtMeshBaseData.Lightmap` 参数（网格节点 NodeData）；导出构建几何前会确保每个网格具备 lightmap UV：优先使用 `VST_ExtraUV`（xnd 属性 `ExtraUV` 的 xy）并通过 `IsUsableLightmapUV` 校验；缺失或无效时调用 `FMeshDataProvider::BuildLightMap`（xatlas 自动展 UV，以固定方形分辨率 256 与 padding=4 不重叠打包到 `[0,1]²`，开启 bruteForce 紧凑排布；若放不下自动降低密度重试，保证单张方形图集）生成并写回 `.vms`（xatlas 可能按 chart seam 拆点并重建索引，旧 Meshlets 会被清除）；
2. `BakerLightmapJob.RunPerNode` 对每个启用节点用 `BakerLightmapSceneLayout.RasterizeNode` 按实例子集布局：每个实例分配一个 `AtlasSize×AtlasSize` 的 cell（四周留 1 texel 边界），将该实例网格 ExtraUV bbox 按长边等比缩放并居中放进 cell 内容区（保持 U/V texel 密度一致）并记录单一仿射映射（`atlasUV = meshUV * UVScale + UVBias`）；多个实例按 2 的幂倍增为方形网格排布；同时为每个被覆盖 texel 生成采样位置与法线；
3. 逐节点写 `request.baker`，拉起独立进程 `TitanBaker.exe` 求解直接光；
4. 读回 float 辐照度结果，经 `BakerLightmapImage` 转为 RGB8 并按 1/2.2 做 sRGB 编码，写出该节点的 PNG；
5. 全部节点完成后把成功节点图集块 shelf 打包成场景级 power-of-two 图集，在作业目录输出 `scene_lightmap.png` 与 `scene_lightmap.json`（记录每个实例 cell 的区段、UV 仿射变换、曝光与 texel 数）。

成功时会打印类似摘要：

```
Bake: exported sceneAsset=tutorials/lightbacker/lightbacker.scene name=tutorials/lightbacker/lightbacker.scene geometries=1 vertices=4 triangles=2 instances=1 lights=1
Bake: lightmap node=Floor path=...\nodes\Floor_0\lightmap.png size=64x64 texels=... exposure=1
Bake: lightmapRoot=...\cache\bake\lightbacker baked=1 skipped=0 failed=0
Bake: scene=...
```

输出目录（`Lightmap=` 的值；若以 `.png` 结尾则取其所在目录）结构：

- 根目录：`scene.baker`（全场景，用于遮挡）
- 每节点子目录 `nodes/<节点名（非法字符替换为 `_` 并截断）>_<序号>/`：`request.baker` / `result.baker` / `lightmap.png`

### 可选参数

| 参数 | 默认值 | 说明 |
| --- | --- | --- |
| `Lightmap=` | `JobDir` | 按节点烘焙输出根目录（若以 `.png` 结尾则取其所在目录）；给出即启用按节点烘焙 |
| `AtlasSize=` | 节点自身设置（默认 `128`） | 显式给出时覆盖所有节点的图集边长（`1..8192`，正方形） |
| `Exposure=` | 节点自身设置（默认 `1`） | 显式给出时覆盖所有节点的出图曝光系数（`≥ 0` 的有限值），只影响 PNG 亮度，不影响落盘的 float 辐照度 |
| `JobDir=` | `cache/bake/lightmap` | 仅导出 `scene.baker` 时的输出目录；给出 `Lightmap=` 时由其决定按节点输出根目录 |
| `Worker=` | 自动查找 | 显式指定 `TitanBaker.exe` 路径 |
| `TimeoutMs=` | `30000` | 单次 worker 超时（毫秒） |

`Lightmap=` 需要配合 `SceneAsset=` 使用，且不能与 `Request=` 同时给出。禁用节点（`TtMeshBaseData.Lightmap.Enabled = false`）会被跳过；单节点失败只记录该节点错误，不影响其他节点。

## 3. 在编辑器里烘焙（SceneEditor 入口）

用 MainEditor 打开任意场景（例如 `content/tutorials/lightbacker/lightbacker.scene`），SceneEditor 提供三处入口：

- 工具栏 `Bake Lightmap` 按钮（在 `Reload` 右侧）；
- 顶部菜单 `Bake → Bake Lightmap`（立即开始烘焙）与 `Bake → Bake Panel`（显示/隐藏面板）；
- `Windows` 菜单中的 `Bake Panel` 项。

每个 MeshNode（`TtMeshNode` / `TtPrimitiveMeshNode` / `TtInstanceMeshNode`）的 lightmap 参数在 `NodeDetails` 属性面板的 `Lightmap` 分类中设置（节点 `Lightmap` 属性转发到各自 NodeData 继承的 `TtMeshBaseData.Lightmap`）：

| 属性 | 说明 |
| --- | --- |
| `Enabled` | 是否参与烘焙（默认 `true`；关闭后该节点被跳过） |
| `AtlasSize` | 图集边长（`1..8192`，默认 `128`，正方形） |
| `Exposure` | 出图曝光系数（有限且 `≥ 0`，默认 `1`，只影响 PNG 亮度） |

`NodeDetails` 顶部还会显示当前选中可烘焙节点的 `Lightmap Bake Output` 区域：进度/状态（`Done` / `Skipped` / `Failed` / `Not baked yet`），以及 `Open Baked PNG`（系统查看器打开该节点 `lightmap.png`）、`Open Output Folder`（打开该节点输出目录，未烘焙时打开场景输出根目录）与 `Preview`（内嵌预览）。

`Bake` 面板（默认停靠在右下角）只负责触发烘焙与打开产物：

| 控件 | 说明 |
| --- | --- |
| `Bake Lightmap` | 按节点烘焙；运行期间显示 `Baking...` 且忽略重复触发 |
| `Open Output Folder` | 始终可用，打开本次（或当前场景）烘焙输出根目录 |
| 每节点结果 | 显示 `Done: WxH, texels=N, exposure=E`、`Skipped` 或 `Failed: <原因>`；成功节点提供 `Open PNG`（系统查看器打开）、`Open Folder`（打开节点输出目录）与 `Preview`（面板内嵌预览，使用瞬态纹理，关闭/重新烘焙/关闭编辑器时释放） |
| `Existing Bake Outputs` | 当前没有本次烘焙结果时扫描磁盘上 `nodes/*/lightmap.png` 列出的已有产出，同样提供 `Open PNG` / `Open Folder` / `Preview` |

烘焙流程：在 UI 线程用 `TtBakeSceneExporter.ExportWithNodes` 导出 `BakerScene` 以及每个节点到实例索引的映射与参数快照，再在后台线程调用与 TitanCMD 共用的 `BakerLightmapJob.RunPerNode`（每节点独立图集、自动 UV chart 布局、拉起 `TitanBaker.exe`、出图 PNG）；`Enabled=false` 的节点跳过，单节点失败仅记录在该节点结果中，不中断其他节点。

输出目录：`cache/bake/editor/<净化后的场景资产名>/`：

- 根目录：`scene.baker`（全场景，用于遮挡）
- 每节点子目录 `nodes/<节点名（非法字符替换为 `_` 并截断）>_<序号>/`：`request.baker` / `result.baker` / `lightmap.png`

## 4. 直接光语义与出图公式

Worker 侧计算的辐照度为：

- **方向光**：`E = Color × Intensity × max(0, N·L)`，`L = -Direction`；
- **点光**：额外乘平方反比 `1/d²`；`Range > 0` 时乘窗口 `(1 - (d/R)^4)^2`，`d ≥ R` 截断为 0；
- **聚光**：`cosθ = dot(L, Direction)`，在 `OuterConeCos`（外锥）与 `InnerConeCos`（内锥）之间做 smoothstep 衰减；
- **阴影**：硬阴影，阴影射线起点沿法线偏移 `RayBias`（默认 `1e-3`）；只有 `IsCastShadow = true` 的实例会遮挡阴影射线，`RayProbe` 仍命中全部导出实例。

引擎侧出图时：

```
radiance = E / π × Exposure
pixel    = clamp(radiance, 0, 1)^(1/2.2) × 255
```

未被任何三角形覆盖的 texel 输出黑色。

## 5. lightmap 采样约定

- 节点级烘焙（`RunPerNode`）对每个节点的实例子集按顶点索引连通性把几何 UV（导出器优先填入 lightmap UV，缺失时回退 UV0）拆成独立 chart，统一缩放后 shelf packing 到节点自己的正方形图集（padding 2 texel；图集过小时自适应缩小 padding）；
- 每个 chart 内映射关系为 `u = MinU + (X - Px + 0.5) / scale`（V 同理），PNG 第 0 行对应 `Y = 0`，未被任何三角形覆盖的 texel 输出黑色；
- 缺少 UV（lightmap UV 与 UV0 均不可用，`UVs` 为空或数量不足）或实例变换退化的实例会被跳过；
- 图集坐标与采样点/法线均处于场景导出后的局部空间（已减 `WorldOriginOffset`）；
- 旧的单图集接口 `BakerLightmapAtlas.Rasterize` 保留用于兼容：它直接把所有实例按导出器提供的 UV（优先 lightmap UV）光栅化到 `W×H`，texel `(X,Y)` 采样 UV = `((X+0.5)/W, (Y+0.5)/H)`，UV 重叠时先遍历到的三角形优先。

## 6. 节点参与规则（可见性与阴影设置）

导出器 `TtBakeSceneExporter` 与编辑器可烘焙判断（`SceneEditor_Bake.IsBakeableNode`）遵循节点样式设置：

| 设置 | 未通过时的行为 |
| --- | --- |
| `Transient`（节点自身或其祖先） | 节点及整棵子树不导出（含灯光） |
| `SelfInvisible` | 仅跳过该节点自身，子节点仍按各自设置导出 |
| 祖先节点 `ChildrenInvisible` | 跳过该节点及其后代 |
| 编辑器隐藏（`IsEditorVisible = false`，沿父链生效） | 该节点及其后代不导出 |
| `IsCastShadow = false && IsAcceptShadow = false` | 网格节点不导出实例 |
| `IsAcceptShadow = false` | 网格节点不作为烘焙目标（不进入 `BakerExportNode` 列表、不参与图集光栅化）；若 `IsCastShadow = true`，实例仍导出用于遮挡 |
| `IsCastShadow = false` | 实例不遮挡阴影射线（`TitanBaker` 阴影求交跳过它） |

- 这些标志在网格节点（`TtMeshNode` / `TtPrimitiveMeshNode` / `TtInstanceMeshNode`）的 `Option` 分类或脚本中设置，经 Baker 契约 v3 的实例 flags 传给 worker；
- 编辑器 `NodeDetails` 中可烘焙判断同样要求节点通过可见性过滤且 `IsAcceptShadow = true`；
- 例如 `TtBakeSceneGen` 生成的 `Floor` 节点显式设置 `IsCastShadow = true; IsAcceptShadow = true;`。

## 7. 当前限制与后续计划

- 只支持直接光，暂无间接光 / GI / AO；
- 导出时自动生成并写回 lightmap UV（`VST_ExtraUV`/`ExtraUV`，基于 MIT 许可的 xatlas 自动展 UV + 打包）；已有合法 lightmap UV 会被保留并优先使用，无效时回退 UV0 并由 xatlas 重新生成；xatlas 输出的图集已按 UV seam 拆点，不再需要美术手动拆 UV seam；`BakerExportOptions.SaveGeneratedLightmapUV=false` 可禁止导出阶段写回 `.vms`；
- 输出 PNG 仅用于目视检查，尚无引擎侧 lightmap 资产导入与材质消费；
- 后续按 `Documents/Architecture/TitanBaker.md` 的里程碑推进：材质通道化（albedo/normal/roughness 等）、GI/探针、Embree/DXR 原生后端与多 worker 调度。
