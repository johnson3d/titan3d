# GameProject 与插件的方法级热修复

.NET 11 客户端使用同一个 CoreCLR 加载宿主和补丁。Macross 生成器只写标记，普通 C# 也使用 [TtHotfixable]。所有入口均由 [HotfixWeaver](../../CSharpCode/Bricks/AssemblyLoader/HotfixWeaver.cs) 在 Roslyn 编译后、Crossgen2 发布前插入。

## 构建和归档

在 Windows 仓库根目录执行以下命令。先按正常流程完成引擎与插件构建。

```powershell
.\BuildGame.bat
dotnet publish App/SlateApp/AloneGame -c Release -r win-x64 --self-contained false -o intermediate/hotfix-publish
```

- 编辑器编译与 GameBuilder 直接调用 Weaver。插件和引擎工程通过 [TitanHotfix.targets](../../BuildScript/msbuild/TitanHotfix.targets) 处理实现程序集。引用程序集没有插桩。
- **每个发版都要保存已织入的宿主 DLL 和编译补丁所需的依赖 DLL**。后续编译可能覆盖本地产物。Weaver 直接从发版 DLL 读取方法、槽位和 MVID，不生成额外的热更清单。
- AloneGame 的 Release + RID 发布启用 ReadyToRun，禁用 NativeAOT 和裁剪。默认插件清单匹配 Windows AloneGame 配置及其 Inventory 依赖。改游戏配置时同步调整项目内的 `TitanGameAssembly`。启动时仍需原生库、插件描述文件与游戏资源。
- 发布版从应用目录按路径加载宿主，编辑器保留可回收的程序集上下文。发布包内只有宿主和依赖参与 Crossgen2，补丁单独编译和交付。

## 标记可替换方法

```csharp
[EngineNS.Hotfix.TtHotfixable]
public void ClickItem(Inventory.TtInventory targetInventory, short index)
{
    SwapItem = targetInventory.SwapItem(SwapItem, index);
}
```

示例见 [Survivor 的 GameMode](../../Plugins/Game/Survivor/GameMode.cs)。支持类的实例方法、虚方法、重写方法、静态方法、重载和 ref/out/in。泛型方法、泛型宿主、结构体实例方法、接口方法、异步状态机、迭代器和引用返回等不受支持，显式标记会导致编译失败。只有当前编译中带标记的方法可被替换。旧版生成的 Macross 脚本需要重新生成或将旧入口改为标记。

## 编写和验证补丁

补丁是引用已发版程序集的独立 C# 静态方法。用 typeof 指定声明类型，用 nameof 指定目标方法。实例方法增加首参 self，静态方法不增加首参。其余参数和返回类型必须一致。不要调用 self 上同一个已打补丁的方法，否则会递归。不能直接访问私有字段、增加宿主字段或改变类型布局。

工程自带 [LakeFix.cs](../../App/GameProject.Patch/LakeFix.cs)。完成宿主构建后，直接编译补丁工程即可。这个示例设置了 `AutoInstall = false`，整包安装后需要按下文的单函数开关手动启用。下次执行 lake 的初始化方法时，控制台会输出场景根节点的子节点数。

```powershell
$pub = (Resolve-Path intermediate/hotfix-publish).Path
dotnet build App/GameProject.Patch -c Release "-p:TitanHotfixHostDir=$pub" -o intermediate/game-patch
```

单独编译外部补丁可追加 `"-p:TitanHotfixSource=$src"`，其中 `$src` 为补丁源码的绝对路径。指定该参数会排除内置的 lake 示例。

Weaver 在编译后读取 TitanHotfixHostDir 下的发版 DLL，按声明类型、方法名、返回值和参数匹配唯一重载，核对插桩入口并写入方法 ID 和宿主 MVID。每个补丁包只能针对一个宿主。需要锁定版本时，可额外传入 `-p:TitanHotfixMvid=<预期 MVID>`。当指向新版本的发版目录时，应重新构建补丁。

例如，上面的补丁方法叫 `Initialize`，Weaver 使用的却是宿主签名 `instance System.Void NS_tutorials.water.lake::InitializeMacrossNodePropertyValues()`。宿主和补丁共用同一套计算规则，对签名的 UTF-8 字节计算 SHA-256，取前 16 字节转成大写十六进制。方法签名相同的不同发版仍由 MVID 区分。

旧的手填 ID 补丁需要改成上述写法并重新编译。若编译报告匹配到 0 个方法，先检查发版 DLL 中的标记、实例首参、返回类型及 `ref/out/in`。若同时匹配到多个方法，构建会失败，需在宿主中消除歧义后重新发版。

构建输出包含 HotfixDll 和 HotfixSha256。工程会引用发版目录下的 .All.dll 和当前平台插件。额外依赖需增加指向发版 DLL 的 Reference，设置 Private=false。

## 调试补丁

开发时把上面的构建命令改为 `-c Debug`，将同一次构建输出的 `GameProject.Patch.dll` 和 `GameProject.Patch.pdb` 放在同一目录。把 Visual Studio 附加到游戏进程，在补丁源码上设置断点，安装补丁并启用目标方法后触发调用。

安装时按同名 `.pdb`、`.tpdb` 的顺序查找匹配的 Portable PDB，符号读入内存后立即释放文件。缺失、损坏或版本不匹配的符号会被跳过，补丁仍可运行。补装符号后需要重新安装补丁包，单函数开关不会重新读盘。发布时可以省略符号文件。

### 在 MainEditor 单步测试 LakeFix

1. 在 Windows 上构建 GameProject 后，执行 `dotnet build App/GameProject.Patch -c Debug`。保留默认输出目录，不指定 `-o`。
2. 在 [EditorMenu.cs 的 RunLakeHotfix](../../CSharpCode/Editor/EditorMenu.cs) 和 [LakeFix.Initialize](../../App/GameProject.Patch/LakeFix.cs) 设置断点，用 Debug 启动 MainEditor。
3. 点击 **Test → Lake Hotfix** 直接执行。也可以点击 **Test → Lake Hotfix...**，在属性面板中设置补丁调用次数 `patchedCalls`（默认 1，可填 1 到 100）和可选的 `expectedSha256`，然后点 **Execute**。摘要留空时使用本地 Debug 补丁的摘要。

这两个入口分别演示了用 `[TtEditorMenu]` 注册无参和带参的静态方法。测试在当前 GameProject 上安装补丁包，在同一实例上依次调用原方法、启用后的补丁、关闭后的原方法，最后卸载测试包。查看编辑器日志中的 `[LakeFix]`。测试只创建场景脚本实例，没有加载场景资源，因此 `Root` 为空是正常的。

菜单只用于手动测试受信任的本地 Debug 构建。也可以把构建输出的 `HotfixSha256` 值作为 `TestLakeHotfix=<SHA256>` 启动参数，编辑器初始化完成后会运行一次相同的测试。若 GameProject 已有补丁包，测试会跳过。重新编译 Macross 后需重新构建补丁，再点击菜单。

## 安装和撤销

本地验证可在 AloneGame 启动参数中传入 `HotfixDll=<绝对路径> HotfixSha256=<可信摘要> HotfixHost=GameProject`。插件使用程序集简单名，例如 `HotfixHost=Survivor.All`。生产环境应从可信的签名发布信息中取得摘要，不能把补丁旁的摘要当作授权。DLL 可以执行任意进程内代码。引擎不会自动执行缓存目录中的文件。

运行中也可以由游戏在安全时点安装整包。默认启用所有补丁方法，返回值是本次启用的方法数。补丁可以把实验功能的初始状态设为关闭。

```csharp
[EngineNS.Hotfix.TtHotfix(typeof(lake), nameof(lake.InitializeMacrossNodePropertyValues), AutoInstall = false)]
public static void Initialize(lake self) { /* 实验逻辑 */ }
```

```csharp
var engine = EngineNS.TtEngine.Instance;
var host = engine.MacrossModule.TryGetAssembly();
var manager = engine.HotfixManager;
int enabled = manager.Install(host, patchPath, trustedSha256);
// 如果希望整包从全关开始，改用下面这一行
// int enabled = manager.Install(host, patchPath, trustedSha256, autoInstall: false);
```

## 运行时单函数开关

宿主和补丁 DLL 中的代码都可以通过同一个管理器切换已加载的函数。下面的代码放在能引用宿主类型的代码中，例如补丁内的游戏逻辑。使用实际加载的宿主类型，编辑器重新编译后要重新获取类型。

```csharp
var manager = EngineNS.TtEngine.Instance.HotfixManager;
var type = typeof(lake);
const string method = nameof(lake.InitializeMacrossNodePropertyValues);
manager.Install(type, method);
bool enabled = manager.IsInstalled(type, method);
manager.Uninstall(type, method);
```

- 单函数开关只影响当前进程和当前宿主。关闭最后一个函数仍会保留补丁 DLL、委托和静态状态，可直接重新启用。调用 `manager.Uninstall(host)` 才会撤销整包并请求卸载。
- `Install` 和 `Uninstall` 找到函数并达到指定状态时返回 `true`，重复调用结果相同。未加载或未找到时返回 `false`。`IsInstalled` 仅在该函数已启用时返回 `true`。
- 补丁包内同名重载有多个时，省略参数类型会抛出 `AmbiguousMatchException`。可用 `manager.Install(typeof(Actor), nameof(Actor.Hit), new[] { typeof(int) })` 选择 `Hit(int)`，用 `Type.EmptyTypes` 选择无参重载。只填写宿主参数，省略 `self`，引用参数使用 `typeof(int).MakeByRefType()`。
- 开关按宿主程序集生效，对所有现有和新建实例生效。切换时发布新表，已在执行的调用可正常结束。业务状态不会随撤销回滚。线上需由游戏自己的授权逻辑决定何时调用这些 API。

每个程序集独立安装。运行时对整包校验文件、纯 IL 格式、MVID、方法 ID 和委托签名，包括初始关闭的方法。安装失败保留原来的表和开关状态。替换成功后，所有开关按新包的初始设置重置，未列入新包的方法恢复原逻辑。即使传入 `autoInstall: false`，成功加载新包也会撤销旧包。卸载由 GC 在引用释放后完成。

未安装时入口只读一次表并判空。命中后直接调用强类型委托。Windows 上纯 IL 通常由 JIT 执行。在禁止 JIT 的目标上，必须由带解释器的 CoreCLR 宿主支持动态加载及执行 IL，桌面发布无法验证该能力。MAUI iOS 尚未接入 Titan 引擎。

## 回归测试

```powershell
dotnet test Tests/Titan.Tests.Base --filter FullyQualifiedName~HotfixTests
```
