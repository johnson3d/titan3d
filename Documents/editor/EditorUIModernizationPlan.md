# TitanEngine Editor UI Modernization Plan

## 1. 目标与原则

保留 TitanEngine 现有的 C# + C++ + Dear ImGui + NxRHI 架构，通过系统性的设计规范重构与公共 UI 组件升级，让编辑器在视觉质感、信息密度、图标统一性和交互反馈上达到并超越现代商业引擎 / GPUI 风格编辑器。

核心设计原则如下：

1. **中性暗色层级，语义色克制**：大面积采用无色偏中性深灰（`#101010` ~ `#2A2A2A`），用明度阶梯区分底板、面板、工具栏、控件与悬浮层；仅在选中状态、运行操作、资产类型标识和告警级别使用有色相的语义色。
2. **统一矢量图标语言**：减少对老旧位图贴图集（`icons/icons.srv`）的依赖，以 FreeType 全字号合并图标字体 + 统一线宽（1.35px ~ 1.5px）的 `ImDrawList` 矢量绘制图标替代，保证任意 DPI 下边缘锐利。
3. **公共组件先行，全编辑器收益**：优先升级 `UIProxy` 层与高频共享面板（`StyleConfig`、`BaseRenderer`、`Button`、`Toolbar`、`SearchBar`、`Panel`、`CollapsingHeader`、`ContentBrowser`、`IAssetMeta`、`WorldOutliner`、`PropertyGrid`、`TimelineControl`、`LogWatcher`），让所有资产编辑器自动获得一致的视觉升级。
4. **可切换主题预设**：默认启用现代中性暗色 `StudioDark`，同时保留 `TitanSlateDark`（原蓝灰暗色）和 `GraphiteDark` 预设，可在 Inspector / EditorSettings 中实时切换。

## 2. 现状问题诊断（基于源码审计）

| 模块 | 现有问题 | 代码位置 |
|---|---|---|
| 全局配色 | `StyleConfig` 偏蓝灰（`#0F1115` / `#181C22` / `#202933`），滚动条偏粗（13px），缺少主题预设与可读 `#RRGGBB` 构造器 | `CSharpCode/ImGui/UIProxy/StyleConfig.cs` |
| 字体与图标 | `fa-solid-900.ttf` 仅合并进 `Font_15px`，`Font_13px` / `Font_18px` 无法直接渲染图标；缺少统一的图标常量与矢量图标库 | `CSharpCode/ImGui/Slate/BaseRenderer.cs` |
| 按钮与工具栏 | `CustomButton.ToolButton` 和 `ToggleButton` 只改文字颜色，无悬停/激活圆角底色与边框；`ToolbarSeparator` 为顶天立地硬线；`ToolbarIconButtonProxy` 按下会向下跳动 2px | `CSharpCode/ImGui/UIProxy/Button.cs`, `Toolbar.cs` |
| 搜索栏 | `SearchBarProxy` 依赖旧位图放大镜，圆角过大（12px），无输入内容一键清空按钮 | `CSharpCode/ImGui/UIProxy/SearchBar.cs` |
| 内容浏览器 | `IAssetMeta.OnDraw` 用硬编码 `0xff383838` 覆盖了 `ContentBrowser.DrawAssetTileBackground` 画好的现代卡片，还给缩略图画亮绿粗框；名字硬截断 11 字符；`FolderView` 使用 `Font_18px` 导致目录树字号失衡 | `CSharpCode/Base/IO/IAssetMeta.cs`, `ContentBrowser.cs`, `FolderView.cs` |
| 主框架与状态栏 | 主编辑器顶部缺少项目/后端/主题状态徽标，底部缺少全局状态栏（快捷面板开关、当前选中对象、FPS、渲染后端） | `CSharpCode/Editor/MainEditorApplication.cs`, `EditorMenu.cs` |
| 场景大纲 | 缺少顶部搜索过滤栏、表头信息与右侧淡化类型标签 | `CSharpCode/Editor/Forms/WorldOutliner.cs` |
| 场景编辑器与视口 HUD | 工具栏 `Open Macross` 使用刺眼纯绿，下拉框直接暴露 `TtSceneEditorInteractiveMode` 类名前缀，视口 Gizmo 按钮零散悬空缺少半透明玻璃托盘 | `CSharpCode/Editor/Forms/SceneEditor.cs`, `CSharpCode/GamePlay/Axis.cs` |
| 属性面板 | 分类头无 hover 反馈与细节层次，`IsReadOnly` 复选框挤在搜索栏上方，头部按钮与搜索栏对齐松散 | `CSharpCode/ImGui/Controls/PropertyGrid/PGRenderer.cs` |
| 动画编辑器与时间轴 | `AnimationClipEditor.DrawToolBar` 未接入 `Toolbar` 容器，缺少播放控制条；`TimelineControl` 播放头和选中框偏荧光色 | `CSharpCode/Editor/Forms/AnimationClipEditor.cs`, `TimelineControl.cs` |
| 日志窗口 | 过滤开关为老式复选框，缺少带语义色点的胶囊过滤标签与统一工具栏底板 | `CSharpCode/ImGui/Controls/LogWatcher.cs` |

## 3. 设计令牌规范（Studio Dark 默认主题）

| 角色 | Hex (RGB) | 用途 |
|---|---|---|
| Base / Canvas | `#111111` | 主窗口底层背景、Dock 空背景、标题栏底色 |
| Surface / Panel | `#181818` | 面板主背景、激活标签页 |
| Surface Subtle | `#141414` | 目录树、资产区底板、缩略图井底 |
| Surface Elevated | `#202020` | 工具栏、分类头、弹出菜单底色 |
| Control | `#262626` | 按钮、输入框、下拉框默认背景 |
| Control Hover | `#303030` | 控件悬停背景 |
| Control Active | `#3A3A3A` | 控件按下背景 |
| Border Subtle | `#2B2B2B` | 面板边线、表格细线、分割线 |
| Border Strong | `#404040` | 控件悬停边框、重点分界 |
| Accent Primary | `#1668B8` | 选中高亮、激活开关底色、聚焦边框 |
| Accent Hover | `#2B82D9` | 主强调色悬停、激活页签顶部细线 |
| Text Primary | `#DCDCDC` | 正文、标题 |
| Text Secondary | `#989898` | 辅助信息、类型名、次级图标 |
| Text Disabled | `#666666` | 禁用项、占位符 |
| Semantic Green | `#52B86A` | 运行/播放、动画资产标识、保存就绪 |
| Semantic Amber | `#D99B38` | 警告、文件夹、材质资产标识 |
| Semantic Red | `#E05252` | 错误、删除、播放头 |
| Semantic Cyan | `#48B8C8` | 纹理/媒体资产标识 |
| Semantic Purple | `#9D78E8` | Macross/脚本/渲染管线标识 |

## 4. 分阶段实施路线

### Phase 1：设计令牌、主题预设、字体与矢量图标基础层
- [x] `StyleConfig.cs`：新增 `Rgb/Rgba` 辅助构造器、中性 `StudioDark` 默认配色、`ETitanThemePreset` 主题预设切换（`StudioDark` / `TitanSlateDark` / `GraphiteDark`）、精细圆角/间距/10px 细滚动条与按钮/卡片令牌。
- [x] `BaseRenderer.cs`：将 `fa-solid-900.ttf` 图标字体统一合并至所有文本字号槽位（`Font_15px` / `Font_13px` / `Font_Bold_13px` / `Font_18px`），调整图标比例与垂直居中偏移。
- [x] `EditorIcons.cs`（新建并登记至 `ImGui.projitems`）：提供统一的 FontAwesome 6 字符常量与高清晰度 `ImDrawList` 矢量图标绘制工具（放大镜、清除叉、文件夹、齿轮、过滤漏斗、前进/后退、播放/暂停/步进/停止、保存/撤销/重做、状态勾等）。

### Phase 2：核心公共控件（UIProxy）现代化
- [x] `Button.cs`：升级 `CustomButton.ToolButton`（圆角悬停/按下胶囊底板与边框，支持图标前缀与禁用态）、`CustomButton.ToggleButton`（激活蓝底高亮胶囊）、新增 `AccentButton`。
- [x] `Toolbar.cs`：统一 36px 工具栏高度与底部 1px 细分割线；`ToolbarIconButtonProxy` 改为现代圆角悬停反馈并去掉按下跳动；`ToolbarSeparator` 改为内缩 16px 垂线。
- [x] `SearchBar.cs`：改用矢量放大镜图标、4px 圆角边框、聚焦高亮与输入非空时的右侧一键清空 `×` 按钮。
- [x] `Panel.cs` 与 `CollapsingHeader.cs`：优化停靠面板与激活窗口顶部/边缘高亮细线，为折叠头增加悬停底色与左侧微指示条。
- [x] `EditorUndoUtils.cs`：接入图标 + 禁用状态（不可撤销/重做时自动灰化，悬停显示提示）。

### Phase 3：主框架与高频核心面板重构
- [x] `MainEditorApplication.cs` + `EditorMenu.cs`：
  - 主菜单栏右侧增加项目名、渲染后端与主题快速切换入口。
  - 主窗口底部新增 26px 现代状态栏（`ContentBrowser` / `LogWatcher` 快捷开关、当前活动编辑器或选中节点、FPS / 帧耗时、NxRHI 后端与就绪徽标）。
- [x] `IAssetMeta.cs` + `ContentBrowser.cs` + `FolderView.cs`：
  - 移除 `IAssetMeta.OnDraw` 的硬编码 `0xff383838` 覆盖与刺眼亮绿边框，改为统一卡片体系（顶部 2px 资产类型语义色条、暗色圆角缩略图井、裁剪+省略号资产名、完整信息 Tooltip）。
  - 统一 `FolderView` 字号为 `Font_15px` 并使用精致矢量文件夹图标与清晰选中行高亮。
  - 优化内容浏览器面包屑导航与工具栏布局。
- [x] `WorldOutliner.cs`：新增顶部 `SearchBarProxy` 搜索过滤框（按名称或节点类型实时过滤）、`对象名称 / 类型` 列表头与右侧淡化节点类型标签。
- [x] `SceneEditor.cs` + `Axis.cs`：
  - 升级场景编辑器工具栏按钮图标、`Open Macross` 现代强调按钮、友好的交互模式显示名、激活胶囊式 CullFilter 开关。
  - 为三维视口悬浮 Gizmo 工具栏包裹半透明深色玻璃圆角托盘与分组分割线。
- [x] `PGRenderer.cs`：优化属性面板头部搜索栏与工具按钮垂直对齐、紧凑化 `IsReadOnly` 开关、美化分类折叠头与表格行层次。
- [x] `AnimationClipEditor.cs` + `TimelineControl.cs` + `LogWatcher.cs`：
  - 动画编辑器接入标准 `Toolbar` 容器与播放/暂停/单步/重置控制及 RootMotion 开关胶囊。
  - 时间轴重绘为现代暗色标尺、交替轨道、精致绯红播放头与圆角柔和通知区间条。
  - 日志窗口改用带语义色点的胶囊过滤标签与统一工具栏。

### Phase 4：长尾子编辑器与高阶视觉打磨（后续迭代）
- [x] 材质编辑器 / RenderPolicy 编辑器 / 节点图编辑器：用矢量圆角节点卡片 + 智能深色语义标题栏 + 顶部 2px 强调条替代白底旧贴图，升级连线为现代亮天蓝并统一画布网格与工具栏。
- [x] 视口与常用资产编辑器统一：升级 `ViewportSlate` 坐标轴与半透明 FPS 徽标、`RName` 资产选择器图标按钮、`MaterialInstanceEditor` / `MeshEditor` / `MeshPrimitiveEditor` / `TextureViewer` / `PreviewViewport` 工具栏，并重构 `TimelineControl` 动态行高与四分刻度标尺。
- [x] 编辑器 UI 自动化 MCP 工具：在 `EditorMCPTools` 新增 `open_asset`、`select_scene_node`、`focus_panel`、`set_theme`，支持无接触切换界面与实机抓图验证。
- [ ] 预览视口渐变暗棚环境与一键“重置默认布局”模板（后续可选扩展）。

## 5. 验证清单

1. `dotnet build App/MainEditor/MainEditor.csproj -c Debug --no-restore -p:SkipTitanCodeGen=true` 零错误通过。
2. 检查所有新增 C# 文件已正确登记到 `CSharpCode/ImGui/ImGui.projitems` 或 `CSharpCode/Editor/Editor.projitems`。
3. 检查所有 ImGui `PushStyleColor` / `PopStyleColor`、`PushStyleVar` / `PopStyleVar`、`PushFont` / `PopFont`、`PushClipRect` / `PopClipRect` 严格配对，无栈失衡风险。
4. 在编辑器中打开主界面、SceneEditor、ContentBrowser、WorldOutliner、PropertyGrid、AnimationClipEditor、LogWatcher，逐项核对中英文显示、悬停/选中状态、主题切换与交互无回归。
