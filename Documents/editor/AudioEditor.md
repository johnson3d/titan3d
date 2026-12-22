# 音频资产与编辑器（SoundWave / SoundCue / SoundAttenuation）

本页把音频系统的三类资产及其编辑器放在一起说明，并给出在 C# 中加载、播放、控制这些资产的示例。
源码位置：

- 资产与运行时：`CSharpCode/Bricks/Audio/`（`TtSoundWave.cs`、`TtSoundCue.cs`、`TtSoundAttenuation.cs`、`TtAudioManager.cs`、`TtAudioMixer.cs`、`TtPcmData.cs`）
- 编辑器：`CSharpCode/Editor/Forms/SoundWaveEditor.cs`、`SoundCueEditor.cs`、`SoundAttenuationEditor.cs`
- 批量导入命令：`Module/TitanCMD/Command/TtAudioAssets.cs`

## 1. 三类资产的关系

| 资产 | 扩展名 | 作用 | 序列化 |
|------|--------|------|--------|
| `TtSoundWave` | `.soundwave` | 单份解码后的 PCM 波形 + 默认播放参数（默认总线、音量、音高、循环区、衰减引用） | 自定义二进制 TSW1（头 + int16 交错 PCM） |
| `TtSoundCue` | `.soundcue` | 一组带权重的 `SoundWave` 变体，加 Cue 级音量/音高倍率与随机抖动；表现层只认 Cue 名，每次触发随机挑一个变体 | 引擎 xnd |
| `TtSoundAttenuation` | `.soundattenuation` | 3D 声音的距离-增益衰减曲线（参数曲线或点曲线） | 引擎 xnd |

关系：

```
SoundCue ──(Variants[i].Sound)──▶ SoundWave ──(AttenuationName)──▶ SoundAttenuation
   │                                 │
   └──── 表现层触发播放 PlayCue ──────┴──▶ TtAudioManager ──▶ TtAudioMixer（64 voice，5 条总线）
```

- 一次性、随机化、带抖动的声音（点击、脚步、爆炸等）用 **SoundCue → SoundWave 变体**。
- 背景音乐、环境声等需要无缝循环的整段声音直接用 **SoundWave**（配置 `bLoop` 与循环区）。
- 3D 定位播放的声音在 **SoundWave** 的 `AttenuationName` 上挂 **SoundAttenuation**；也可以播放时通过 `TtAudioPlayDesc.Attenuation` 直接指定。

tutorials 下已有一组示例资产（`content/tutorials/audio/`）：

```
tutorials/audio/
  attenuation/default_3d.soundattenuation   3D 衰减：对数，InnerRadius=1，FalloffDistance=20
  cue/ui_click.soundcue                     click_001..005 加权随机变体 + 音量/音高抖动
  wave/click_001.soundwave ...              由 .ogg 导入的 SoundWave
  source/kenney_interface-sounds/*.ogg      CC0 源音频
```

## 2. 创建与导入资产

- **新建空白资产**：ContentBrowser 空白处右键 → `Audio/SoundWave`、`Audio/SoundCue`、`Audio/SoundAttenuation`。
- **导入源音频**：把 `.wav` / `.ogg` / `.mp3` / `.flac` 拖入 ContentBrowser，`TtSoundWave.ImportAttribute` 会解码成 `.soundwave` 并生成 `.ameta`。
- **AI 生成音效入口**：主菜单 `工具 → AI Sound Effects (ElevenLabs)` 打开在线提示词音效页面；生成的音频下载到 `content/tutorials/audio/source/` 后可走批量导入。
- **命令行批量导入**（TitanCMD）：

```
TitanCMD.exe CookCfg=content/config/engineconfig_windows_cook.jscfg ExeCmd=AudioAssets
            [Source=tutorials/audio/source/kenney_interface-sounds/]
```

  该命令把源目录的 `.ogg` 解码成 `wave/*.soundwave`，同时重建 `default_3d.soundattenuation` 与 `ui_click.soundcue`，可重复执行，结束后回读校验。

双击资产图标即可打开对应编辑器。

## 3. 编辑器通用约定

三个编辑器都实现 `IAssetEditor` / `IRootForm`，共用以下约定：

- **布局**：左侧 `Left` 属性面板；右侧主工作面板（`Waveform` / `Variants` / `Curve`）；右下 `History` 历史面板。停靠结构首次打开时自动布局，之后可拖动。
- **工具栏**：`Save`、`Reload`、各编辑器自己的预览/编辑按钮，以及 `Undo` / `Redo`（支持 Ctrl+Z / Ctrl+Y）。
- **工作副本**：打开编辑器时调用 `await AssetName.CreateAsset<T>()` 从磁盘加载一份**全新独立实例**，不经过对应的 Manager 缓存。所有修改只作用于这份副本，未保存关闭编辑器不会影响磁盘文件，也不会影响运行时已缓存的实例。
- **保存**：`Save` 依次执行 `Asset.SaveAssetTo(AssetName)` 写盘并更新 `.ameta`，然后调用对应 Manager 的 `ReloadSoundWave` / `ReloadSoundCue` / `ReloadSoundAttenuation` 刷新运行时缓存（仅当该资产已被缓存时从磁盘重读并替换；未缓存则不做任何事）。
- **Reload**：从磁盘重读一份替换编辑器的副本并清空历史，不触碰运行时缓存。
- **撤销/重做**：属性面板字段修改通过 `TtPropertyGrid.HistoryHost` 接入 `TtEditorHistory`；SoundWave 的裁剪操作是一条命名 Undo 命令（`Trim SoundWave`）。
- **保存点**：保存后历史面板的 `*` 标记清除，表示当前副本与磁盘一致。

资产元数据（`IAssetMeta`）对每个音频资产都区分两种加载语义，C# 层可直接使用：

| 调用 | 行为 |
|------|------|
| `rname.GetAsset<T>()` / `Manager.GetXxx(name)` | 返回 Manager 缓存中的**单例**；未缓存时先从磁盘加载再缓存 |
| `rname.CreateAsset<T>()` / `Manager.CreateXxx(name)` | 每次从磁盘加载一个**全新独立实例**，不写入缓存（编辑器与工具使用） |
| `Manager.GetXxxSync(name)` | 主线程同步取：已缓存直接返回，否则同步读盘并缓存（运行时 3D 播放用） |
| `Manager.ReloadXxx(name)` | 仅当资产已缓存时重读磁盘并替换缓存条目，供保存后的缓存刷新 |

## 4. SoundWave 编辑器

![SoundWave Editor](AudioEditor/SoundWaveEditor.png)

### 4.1 左侧属性面板

- **Playback**
  - `DefaultBus`：默认总线（`Master/Music/SFX/Voice/UI`）。`PlayWave` 不传 `desc` 时使用它。
  - `DefaultVolume` / `DefaultPitch`：资产默认音量与音高，播放时会乘到 `TtAudioPlayDesc.Volume/Pitch` 上。
- **Loop**
  - `bLoop`：资产默认是否循环。
  - `LoopStartFrame` / `LoopEndFrame`：循环区（帧，`LoopEndFrame` 不含；`0` 表示到末尾）。实际使用的区间会被钳制到 `[0, FrameCount]`，见 `EffectiveLoopStartFrame` / `EffectiveLoopEndFrame`。
- **Attenuation**
  - `AttenuationName`：引用的 `.soundattenuation` 资产（属性面板按扩展名过滤，可点 `F` 定位、`<` 返回）。

### 4.2 波形面板

标题栏显示：

- `SampleRate` / `Channels` / `Frames` / `Duration` / `Peak`
- 当前循环区（`Loop region`）、资产 `bLoop` 状态、`Preview Loop` 状态
- 操作提示行

按钮：

| 按钮 | 说明 |
|------|------|
| `Reset Loop` | 把 `LoopStartFrame` / `LoopEndFrame` 清零（恢复整段） |
| `Normalize` | 把 PCM 峰值归一化到 0.99（作用于编辑器副本，需 Save 才落盘） |
| `Trim to Selection` | 有选区时出现：把 PCM 裁剪到选区 `[start, end)`，循环区按裁剪后坐标映射（完全落在选区外则重置），生成一条 `Trim SoundWave` Undo 命令 |
| `Clear Selection` | 有选区时出现：清除选区 |

波形画布交互：

- **左键单击波形**：设置预览起点（`Preview start`），播放中的语音会跳到该位置。
- **Preview Loop 勾选时**：显示绿色循环区底色和两条橙色循环把手，拖动把手修改 `LoopStartFrame` / `LoopEndFrame`；松开时若正在预览会自动重新开始。资产 `bLoop` 打开时也会绘制循环区，但只有勾选工具栏 `Loop`（`Preview Loop`）才能拖把手。
- **Shift + 左键拖拽**：拉出橙色裁剪选区，下方状态行显示 `Selection: [start, end] frames (时长)`。选区宽度 ≤ 1 帧视为误点并自动清空。
- **播放进度**：预览播放时用蓝色竖线显示当前位置；波形上用绿色包络绘制，时间刻度在短音频下自动切换到 ms 标注。

工具栏还有 `Play / Stop`（预览播放）和 `Loop`（预览循环开关）。预览播放直接走 `TtAudioManager.PlayWave(SoundWave, desc)`，并设置 `IgnoreWaveLoop = true`，按 `SoundWave.bLoop`/循环区与 `Preview Loop` 组合决定是否循环；第一次预览时若 SDL 输出未打开会自动 `StartOutput()`。

> **关于短音效的 Loop 提示**：当预览循环选区短于 0.1 秒时，界面会用黄色提示"每秒重复 N 次，听起来像蜂鸣"，并建议改用 SoundCue 做变体。一次性音效（点击、确认音等）不要打开 `bLoop`。

![SoundWave Editor Trim](AudioEditor/SoundWaveEditorTrim.png)

上图是 `close_001.soundwave` 选中一段区域并执行 `Trim to Selection` 后的状态：`Frames` 变为 2178、标题栏 `History` 出现 `1: Trim SoundWave *`，磁盘文件尚未改写，直到点 `Save`。

保存 `SoundWave` 时会同时刷新 `.ameta` 的 `RefAssetRNames`（即 `AttenuationName` 引用）。

## 5. SoundCue 编辑器

![SoundCue Editor](AudioEditor/SoundCueEditor.png)

### 5.1 左侧属性面板（Cue 级参数）

- `VolumeMultiplier`：Cue 级音量倍率。
- `VolumeJitter`：音量随机抖动幅度（±比例，`0` 为不抖动）。
- `PitchMultiplier`：Cue 级音高倍率。
- `PitchJitter`：音高随机抖动幅度（±比例）。

变体列表 `Variants` 带 `Browsable(false)`，不在左侧属性面板中出现，而是由右侧面板管理。

### 5.2 右侧 Variants 面板

标题行统计：`Variants`（变体总数）、`Pickable`（可拾取数：`Sound != null && Weight > 0`）、`Total weight`。没有任何可拾取变体时出现黄色警告，提示 `PlayCue` 不会发声。预览时显示当前播放位置和结果消息。

按钮：

| 按钮 | 说明 |
|------|------|
| `Add Variant` | 在列表末尾添加一个空变体并选中 |
| `Duplicate` | 复制当前选中变体的 `Sound/Weight/VolumeScale/PitchScale` 并追加 |
| `Remove Selected` | 删除当前选中变体 |
| `Play Selected` | 用该变体单独试听（叠加 Cue 的倍率，不叠加抖动） |

变体列表每行显示 `#序号  波形路径  w=权重  vol=音量缩放  pitch=音高缩放`；不可拾取的变体带 `[not pickable]` 标记。行尾有 `Play` 和 `X`（删除）小按钮。

下方 `Selected variant` 区域用独立的属性面板编辑选中变体：

- `Sound`：引用的 `.soundwave`（按扩展名过滤选择）。
- `Weight`：加权随机选中的权重，必须 > 0 且 `Sound` 非空才可被拾取。
- `VolumeScale` / `PitchScale`：该变体额外的音量/音高缩放。

工具栏：

- `Play Cue` / `Stop`：按整条 Cue 试听——按权重随机挑一个变体，叠加 Cue 倍率与随机抖动；直接播放编辑器里**当前编辑中的 Cue 实例**（`TtAudioManager.PlayCue(TtSoundCue)`），未保存的修改也能试听，不会写进 `SoundCueManager` 缓存。
- `Play Selected`：单独试听选中变体。

播放时的计算规则（`TtAudioManager.PlayCue` + `TtSoundCue.PickVariant`）：

1. 按 `Weight` 加权随机选一个 `Sound != null && Weight > 0` 的变体；权重全为 0 或都为空时返回 `null`，`PlayCue` 返回 `null` 不发声。
2. 音量 = `desc.Volume × Cue.VolumeMultiplier × Variant.VolumeScale × (1 ± Cue.VolumeJitter 均匀随机)`
3. 音高 = `desc.Pitch × Cue.PitchMultiplier × Variant.PitchScale × (1 ± Cue.PitchJitter 均匀随机)`（下限 0.05）
4. 最终交给 `PlayWave`，因此变体 `SoundWave` 的默认总线/默认音量/循环配置仍然生效。

## 6. SoundAttenuation 编辑器

![SoundAttenuation Editor](AudioEditor/SoundAttenuationEditor.png)

### 6.1 左侧属性面板（参数曲线）

- `Mode`：曲线形态
  - `Linear`：内半径内 1，外半径处线性降到 `MinGain`。
  - `Logarithmic`：`1 - log(1 + Rolloff·x) / log(1 + Rolloff)`，`Rolloff` 越大衰减越快。
  - `Inverse`：反比 `1 / (1 + Rolloff·(d/r - 1))` 并乘 `(1 - x)` 窗口，在 `FalloffDistance` 处收口到 `MinGain`。
- `InnerRadius`：内半径（米），距离不超过它时增益为 1。
- `FalloffDistance`：衰减距离；外半径 = `InnerRadius + FalloffDistance`，超出后只剩 `MinGain`。
- `Rolloff`：衰减曲线形状参数。
- `MinGain`：最小增益（`0..1`）。

点列表 `Points` 同样带 `Browsable(false)`，由右侧面板编辑。

### 6.2 右侧 Curve 面板

两种曲线模式，**点列表非空时点曲线覆盖参数曲线**：

**参数曲线模式（`Points` 为空）**

- 画布标题显示当前参数；青色竖线是内半径位置，橙色竖线是外半径位置。
- 可拖拽三个把手：
  - 青色方块（`InnerRadius`，只改 x）：调整内半径；外半径保持不变（`FalloffDistance = 外半径 - 内半径`）。
  - 橙色方块（外半径 corner，x/y 同时改）：x 改外半径（进而改 `FalloffDistance`），y 改 `MinGain`。
  - 绿色圆点（曲线中点，改 y）：按中点目标增益反解 `Rolloff`（非 `Linear` 模式且 `FalloffDistance > 0` 时显示）。
- 鼠标悬停有探针十字线，显示 `d=距离m  gain=增益`。

**点曲线模式（`Points` 非空）**

- 画布上每个控制点画成方块，画布标题变为 `Curve mode: Point list (N points)`。
- **双击画布空白处**：在鼠标对应的距离/增益处添加控制点。
- **拖拽控制点**：修改该点的 `Distance / Gain`，松开后按距离排序。
- **右键控制点**：删除该点。
- 下方 `Point Curve` 区域按钮：`Add Point`（在最后一个点距离 +1m 处按当前曲线采样增益添加，避免阶跃）、`Clear Points`（清空点，回到参数曲线模式）。
- 点列表可逐行用滑块编辑 `Distance` / `Gain`，或点 `Delete` 删除。

`Evaluate(distance)` 与曲线画布、`SampleCurve(maxDistance, sampleCount, outGains)` 完全一致；混音器在播放 3D voice 时会按点曲线最大距离（至少覆盖外半径）采样 64 段增益表（`TtAudioMixer.CurveResolution`）。点曲线模式下，点间做折线插值并钳制到 `[MinGain, 1]`。

> **撤销范围**：左侧属性面板的修改与 `Undo/Redo` 联动；画布上拖拽把手、拖点、双击加点等操作直接修改工作副本（与 SoundCue 变体增删一样），不产生历史步骤，保存前可通过 `Reload` 放弃全部改动。

## 7. C# 使用示例

以下代码默认：

```csharp
using EngineNS;
using EngineNS.Audio;
```

### 7.1 访问模块与加载资产

音频系统的全局状态都挂在 `TtEngine.Instance.AudioModule` 上（不使用静态单件）：

```csharp
var audioModule = TtEngine.Instance.AudioModule;
var audioMgr = audioModule.AudioManager;          // TtAudioManager：播放 API
var mixer = audioMgr.Mixer;                      // TtAudioMixer：总线/voice 混音
var waveMgr = audioModule.SoundWaveManager;      // TtSoundWaveManager
var cueMgr = audioModule.SoundCueManager;        // TtSoundCueManager
var attMgr = audioModule.AttenuationManager;     // TtSoundAttenuationManager

var cueName = RName.GetRName("tutorials/audio/cue/ui_click.soundcue"); // 默认 ERNameType.Game
var waveName = RName.GetRName("tutorials/audio/wave/close_001.soundwave");
var attName = RName.GetRName("tutorials/audio/attenuation/default_3d.soundattenuation");

// 运行期常用：取 Manager 缓存的单实例（未缓存时异步从磁盘加载并缓存）
TtSoundCue cue = await cueName.GetAsset<TtSoundCue>();
TtSoundWave wave = await waveName.GetAsset<TtSoundWave>();
TtSoundAttenuation att = await attName.GetAsset<TtSoundAttenuation>();
// 等价于 await audioModule.SoundCueManager.GetSoundCue(cueName) ...

// 主线程同步版：已缓存直接返回，否则同步读盘并缓存
TtSoundWave waveSync = waveMgr.GetSoundWaveSync(waveName);
TtSoundCue cueSync = cueMgr.GetSoundCueSync(cueName);
TtSoundAttenuation attSync = attMgr.GetSoundAttenuationSync(attName);

// 每次返回全新独立实例，不写入缓存（编辑器/离线工具用；改完存盘后再 ReloadXxx）
TtSoundWave workCopy = await waveName.CreateAsset<TtSoundWave>();
```

> `RName.GetAsset<T>()` / `CreateAsset<T>()` 要求该 RName 能在 `AssetMetaManager` 中找到有效的 `.ameta`；没有 `.ameta` 的裸文件请直接用 Manager 的 `GetXxx` / `CreateXxx`。

### 7.2 播放：2D / 3D / Cue / 异步

```csharp
var audio = TtEngine.Instance.AudioModule.AudioManager;

// A. 按 SoundCue 播放（最常用：加权随机变体 + 倍率 + 抖动）
TtAudioVoiceHandle hCue = audio.PlayCue(
    RName.GetRName("tutorials/audio/cue/ui_click.soundcue"));

// B. 按 SoundWave 播放，desc 传 null：使用 wave.DefaultBus / DefaultVolume / DefaultPitch / bLoop
TtAudioVoiceHandle hWave = audio.PlayWave(
    RName.GetRName("tutorials/audio/wave/close_001.soundwave"));

// C. 传 TtAudioPlayDesc 显式控制参数
var desc = new TtAudioPlayDesc()
{
    Bus = EAudioBus.SFX,        // 注意：传了 desc 后总线取 desc.Bus（默认 SFX），不再取 wave.DefaultBus
    Volume = 0.8f,              // 最终音量 = desc.Volume * wave.DefaultVolume * Cue倍率 * 变体缩放 * 抖动
    Pitch = 1.0f,               // 最终音高 = desc.Pitch  * wave.DefaultPitch  * Cue倍率 * 变体缩放 * 抖动
    Loop = false,               // wave.bLoop 为 true 时同样会循环；IgnoreWaveLoop=true 时只看这里
    Priority = 10,              // 64 个 voice 占满时，优先级低的先被顶掉
    FadeInSeconds = 0.05f,      // 淡入时长（默认 3ms 防爆音）
};
TtAudioVoiceHandle hCustom = audio.PlayWave(waveName, desc);

// D. 首次触发用异步版，避免主线程同步读盘卡顿
TtAudioVoiceHandle hAsync = await audio.PlayWaveAsync(waveName, new TtAudioPlayDesc()
{
    Bus = EAudioBus.Music,
});

// E. 播放一个内存中的 SoundCue 实例（不经过 SoundCueManager 缓存，编辑器预览即用此重载）
var tempCue = new TtSoundCue()
{
    VolumeMultiplier = 1.0f,
    VolumeJitter = 0.1f,
    PitchMultiplier = 1.0f,
    PitchJitter = 0.05f,
};
tempCue.Variants.Add(new TtSoundCueVariant()
{
    Sound = RName.GetRName("tutorials/audio/wave/click_001.soundwave"),
    Weight = 2.0f,
    VolumeScale = 1.0f,
    PitchScale = 1.0f,
});
TtAudioVoiceHandle hTemp = audio.PlayCue(tempCue);
```

3D 定位播放：

```csharp
var att = TtEngine.Instance.AudioModule.AttenuationManager
    .GetSoundAttenuationSync(RName.GetRName("tutorials/audio/attenuation/default_3d.soundattenuation"));

var h3d = audio.PlayWave(
    RName.GetRName("tutorials/audio/wave/close_001.soundwave"),
    new TtAudioPlayDesc()
    {
        Bus = EAudioBus.SFX,
        Spatialized = true,                     // 只有 true 才启用 3D 衰减与声像
        Position = new Vector3(12.0f, 0.0f, -4.0f),
        Attenuation = att,                      // 不填时，若 wave.AttenuationName 非空会自动解析该资产
        Priority = 5,
    });
```

补充说明：

- `PlayWave` 的 `desc == null` 分支使用 `wave.DefaultBus`，其他数值参数仍按 `desc` 默认值（1.0）乘 `wave` 默认值；3D 位置/衰减需要通过 `desc` 指定。
- `PlayWave(wave, desc)` 会检查 `wave.PcmData != null`，空 PCM（损坏或空文件）返回 `null`。
- 衰减参数在 `Play` 时被拷贝进 voice（或采样进 voice 的 64 段曲线表）；**播放开始后再修改资产不会影响已发声的 voice**，需要 `handle.SetAttenuation(newAtt)` 或重新播放。
- 缓存刷新采用"重读并替换 Manager 字典条目"，正在播放的 voice 仍持有旧的 `PcmData.Samples` 数组，因此编辑器中保存 SoundWave 不会中断当前播放，后续新的 `PlayWave/PlayCue` 才会使用新内容。

### 7.3 播放句柄 `TtAudioVoiceHandle`

```csharp
TtAudioVoiceHandle handle = audio.PlayCue(cueName);
if (handle == null)
{
    // 没有可拾取的变体 / 输出不可用 / 资产加载失败
    return;
}

handle.Volume = 0.5f;                   // 0 静音，>1 放大
handle.Pitch = 1.25f;                   // 0.05 ~ 8
handle.Bus = EAudioBus.Voice;           // 播放中切总线
handle.PositionSeconds = 0.0;           // Seek 回开头
handle.Position = new Vector3(20, 0, 0); // 更新 3D 位置
handle.Priority = 100;                  // 调高优先级，避免被顶掉

handle.Pause();
handle.Resume();
handle.Stop(0.25f);                     // 淡出 0.25 秒后停止

bool playing = handle.IsPlaying;        // 状态：Stopped / Playing / Paused
bool active = handle.IsActive;          // 槽位仍属于本次播放（未被自然结束/顶掉/复用）

// 播完/被停止/被抢占时的回调：在主线程每帧 Tick 的 DrainEvents 阶段触发
handle.OnStopped = (h, reason) =>
{
    // reason: Finished / Stopped / Stolen / Disposed
    if (reason == EAudioStopReason.Finished)
    {
        // 例如播放列表自动下一首
    }
};
```

槽位回收后旧句柄的所有操作都是安全 no-op。混音器固定 64 个 voice，全部占用时抢占优先级最低（同优先级抢占最早开始的），被抢占者收到 `Stolen` 回调。

### 7.4 总线、音量、监听者

```csharp
var mixer = TtEngine.Instance.AudioModule.AudioManager.Mixer;

// 五条总线：Master / Music / SFX / Voice / UI
mixer.SetBaseVolume(EAudioBus.Music, 0.7f);   // 0 ~ 2
mixer.SetBaseMute(EAudioBus.SFX, false);
mixer.SetBaseSolo(EAudioBus.Voice, true);     // 任意非 Master 总线 solo 时，其余非 Master 总线静音
mixer.SetBaseSolo(EAudioBus.Voice, false);

// 音量区叠加的倍率（由 TtAudioVolumeNode 这类音量区每帧写），手动可用：
mixer.SetBusOverride(EAudioBus.SFX, 0.5f);
mixer.ClearBusOverrides();

// 监听者：默认每帧取第一个可见视口相机的位置/朝向；过场或测试可手动覆盖
var listener = new TtAudioListener()
{
    Position = new Vector3(0.0f, 1.7f, 0.0f),
    Forward = new Vector3(0.0f, 0.0f, 1.0f),
    Up = new Vector3(0.0f, 1.0f, 0.0f),
};
var audioMgr = TtEngine.Instance.AudioModule.AudioManager;
audioMgr.SetListener(listener);       // 设置后 Tick 不再从视口相机覆盖
// ...
audioMgr.ClearListenerOverride();     // 恢复跟随相机

// 调试/混音台可用读数
int voices = mixer.ActiveVoiceCount;
var peaks = new float[TtAudioMixer.BusCount];
mixer.GetBusPeaks(peaks);
float masterPeak = mixer.GetMasterPeak();
```

音量区（可选）：实现 `ITtAudioVolumeZone`（`IsAudioVolumeEnabled`、`AudioVolumePriority`、`ComputeAudioInfluence(in DVector3 listenerPos)`、`GetAudioBusScale(EAudioBus bus)`），再 `audioMgr.RegisterVolumeZone(zone)` / `UnregisterVolumeZone(zone)`。每帧取影响度 > 0 且优先级最高的一个区，按 `1 + (target - 1) * influence` 对非 Master 总线做倍率缩放。

### 7.5 动画 Notify 入口

动画通知等"没有场景节点引用"的播放源，先用压栈上下文提供 3D 位置，再调 Notify 播放接口：

```csharp
var audio = TtEngine.Instance.AudioModule.AudioManager;

audio.PushNotifySource(position, forward, up);
try
{
    // spatialize=true 且上下文存在时以当前上下文位置做 3D 播放，否则 2D
    var h = audio.PlayNotifySound(
        RName.GetRName("tutorials/audio/wave/click_001.soundwave"),
        volume: 1.0f, pitch: 1.0f, bus: EAudioBus.SFX, spatialize: true);
}
finally
{
    audio.PopNotifySource();
}

// 首次播放避免同步读盘：
var hAsync = await audio.PlayNotifySoundAsync(
    RName.GetRName("tutorials/audio/wave/close_001.soundwave"), 1.0f, 1.0f, EAudioBus.SFX, true);
```

### 7.6 在代码中构造/保存资产

内存中直接构造衰减与 Cue（例如给 `TtAudioPlayDesc.Attenuation` 传临时曲线，或工具生成资产）：

```csharp
// 临时衰减对象（不必落盘）
var att = new TtSoundAttenuation()
{
    Mode = EAudioAttenuationMode.Logarithmic,
    InnerRadius = 2.0f,
    FalloffDistance = 18.0f,
    Rolloff = 1.0f,
    MinGain = 0.0f,
};
float g1 = att.Evaluate(1.0f);    // 内半径内 -> 1
float g2 = att.Evaluate(20.0f);   // 外半径（2+18）-> MinGain

// 点曲线：Points 非空时覆盖参数曲线
att.Points.Add(new TtAudioAttenuationPoint() { Distance = 0.0f, Gain = 1.0f });
att.Points.Add(new TtAudioAttenuationPoint() { Distance = 6.0f, Gain = 0.45f });
att.Points.Add(new TtAudioAttenuationPoint() { Distance = 20.0f, Gain = 0.0f });
float g3 = att.Evaluate(6.0f);    // ~0.45
// 采样成等距增益表
var gains = new float[64];
att.SampleCurve(20.0f, gains.Length, gains);
```

从源音频构造 SoundWave（`ImportFromSource` 支持 wav/ogg/mp3/flac，并读取源文件里的循环区间）：

```csharp
var wave = TtSoundWave.ImportFromSource("D:/audio/my_sound.ogg");
if (wave != null)
{
    wave.DefaultBus = EAudioBus.SFX;
    wave.DefaultVolume = 1.0f;
    wave.DefaultPitch = 1.0f;
    // 可直接播放内存实例；要落盘成资产请走 ContentBrowser 导入或参考 TtAudioAssets 创建 ameta 后 SaveAssetTo
    var h = TtEngine.Instance.AudioModule.AudioManager.PlayWave(wave);
}
```

程序化创建并保存资产的标准流程（参考 `Module/TitanCMD/Command/TtAudioAssets.cs`）：先准备/复用 `.ameta` 并 `AssetMetaManager.RegAsset`，设置 `TypeStr`、`AssetName`，再 `asset.SaveAssetTo(rname)`；需要让已运行的运行时立刻用上新内容时，再调用 `SoundWaveManager.ReloadSoundWave` / `SoundCueManager.ReloadSoundCue` / `AttenuationManager.ReloadSoundAttenuation`：

```csharp
var name = RName.GetRName("tutorials/audio/attenuation/my_att.soundattenuation");
var attAsset = new TtSoundAttenuation()
{
    AssetName = name,
    Mode = EAudioAttenuationMode.Linear,
    InnerRadius = 1.0f,
    FalloffDistance = 10.0f,
    MinGain = 0.0f,
};
attAsset.SaveAssetTo(name);   // 写盘；ameta 存在时同步更新 ameta 的 AssetFiles/TypeStr
TtEngine.Instance.AudioModule.AttenuationManager.ReloadSoundAttenuation(name);
```

> 音频输出由 `TtAudioModule.Initialize` 在 Game/Editor 模式下自动 `StartOutput()`；若 `audioMgr.IsOutputOpen` 为 `false`，先看 `audioMgr.OutputLastError` / `audioMgr.OutputDriverName`，或手动 `audioMgr.StartOutput()`。模块 `TickLogic` 排在动画(1)/Sequencer(3)之后（Order=4），每帧更新监听者与音量区并派发 `OnStopped` 回调，不由渲染帧率驱动。

### 7.7 编辑器同款写法：工作副本 + 存盘 + 刷新缓存

新增资产编辑器或工具时沿用同一套契约：

```csharp
// OpenEditor：拿独立工作副本，不污染 Manager 缓存
var source = await name.CreateAsset<TtSoundWave>();
if (source == null)
    source = await TtEngine.Instance.AudioModule.SoundWaveManager.CreateSoundWave(name);
if (source == null)
    return false;
source.AssetName = name;

// ... 修改 working copy ...

// Save：写盘并刷新运行时缓存
source.SaveAssetTo(name);
TtEngine.Instance.AudioModule.SoundWaveManager.ReloadSoundWave(name);
```

## 8. 常见问题与注意点

- **一次点击发出"噪声/蜂鸣"**：在极短（如 148ms）的 SoundWave 上打开了 `bLoop`，循环每秒重复十几次。一次性音效不要开 `bLoop`，需要多样化就包成 SoundCue 变体；SoundWave 编辑器在循环区短于 0.1 秒时会给出黄色提示。
- **SoundCue 点了没声**：检查 `Variants` 中至少有一个 `Sound != null && Weight > 0` 的变体（编辑器顶部会显示 `Pickable` 数量并在为 0 时警告）；变体引用的 SoundWave 必须存在且 `PcmData` 非空。
- **3D 衰减不生效**：`TtAudioPlayDesc.Spatialized` 必须为 `true`，并提供 `Position`；衰减取 `desc.Attenuation`，为空时回退到 `wave.AttenuationName`，两者都为空时使用混音器内置默认参数（内半径 1、衰减距离 20、对数、`MinGain=0`）。
- **传了 desc 后总线变了**：`PlayWave(wave, desc)` 中只要 `desc != null`，总线就取 `desc.Bus`（字段默认 `EAudioBus.SFX`），不再读 `wave.DefaultBus`。想沿用资产默认总线就传 `null`，或显式写 `Bus = wave.DefaultBus`。
- **修改了资产但运行时还是旧声音**：通过非编辑器途径写盘后，需要手动调用对应 Manager 的 `ReloadSoundXxx` 刷新已缓存条目；没有缓存时下次 `GetAsset` 会自然读到新文件。
- **编辑器未保存关闭后重开仍是旧内容**：这是设计行为——编辑器改的是 `CreateAsset` 得到的独立副本，只有 `Save` 才写盘；需要放弃修改可以点 `Reload` 或直接关闭编辑器页签。
- **声音被莫名截断**：固定 64 个 voice，超出时抢占优先级最低/同优先级最早开始的 voice；重要声音请设置更高的 `Priority`，被抢占的句柄会收到 `EAudioStopReason.Stolen`。
- **Save 的写入范围**：`Save` 写资产文件与 `.ameta`（`SourceControlModule.AddFile` 也会被调用，受版本控制跟踪）；`Normalize`、`Trim`、循环区、Cue 变体、衰减曲线等改动都只在点 `Save` 后才落盘。
