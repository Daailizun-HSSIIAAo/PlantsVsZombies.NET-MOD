# PvZ.NET MOD 系统（P0）

> **当前架构**：原独立 `elite_forms_api` 已并入官方 `add_all`（`shared: true`，纯开发者 API/薄门面/委托适配器，不含任何具体内容）；原先写在 `add_all` 里的具体植物/子弹/僵尸/统计/卡槽配置已全部抽到示例 MOD `add_all_demo`（`Mods\Samples\AddAllDemo`，依赖 `add_all`），`elite_forms` 示例也改为依赖 `add_all`。下文末尾保留各阶段扩展记录，实际字段与 API 以当前源码和 `docs/` 为准。

## 结构

```
Mods\
├── README.md                  本文件
├── Official\                  官方外置 MOD 源码
│   ├── modMenu\               MOD 菜单面板（F9；纯事件驱动，不打补丁）
│   ├── addAll\                官方开发者 API（add_all，shared 纯契约/构建器/薄门面）
│   ├── addAllKit\             编译期工具包（行为配方/数据包/日志/配置/存储，随消费者部署）
│   ├── cheatDebug\            作弊调试（需作弊模式）
│   ├── elite_waves\           精英出怪编排（系统1 预算配平 / 系统2 概率）
│   ├── extraLevels\           自定义关卡、原版入口扩展与自定义入口
│   ├── headTuner\             动画部件可视化调节器（可拖动面板）
│   └── stageDebug\            关卡波次/精英点数/法术绑定调试输出（进入关卡与每波实际出怪）
└── Samples\                   示例与自检 MOD 源码（开发用，默认不部署）
    ├── AddAllDemo\            内容示例：植物/子弹/僵尸/多形态（依赖 add_all）
    ├── AddAllP0SelfTest\      API 契约自检（p0_selftest）
    ├── AnimTrackDemo\         动画轨道控制示例
    ├── ArmorDemo\             MOD 防具示例
    ├── ArtFxDemo\             美术/粒子/音频/重动画示例
    ├── ContentPackDemo\       JSON 内容包示例（v1）
    ├── CustomMapDemo\         自定义地图/场景示例
    ├── CustomWorldDemo\       自定义世界扩展示例
    ├── DataContentDemo\       无 DLL 纯数据内容示例（data_content_demo：content.json + art/assets）
    ├── EliteFormsDemo\        精英与多形态示例（依赖 add_all）
    ├── PlantStatusDemo\       植物状态效果示例
    ├── PlantZombiePlus\       植物僵尸精英与自定义头部动画示例
    ├── SeedPacketStyleDemo\   种子包背景样式示例
    ├── SpellUIDemo\           保留式 ModPanel UI 示例
    ├── SunflowerBoost\        向日葵产量翻倍（纯事件驱动示例）
    ├── ZombieDamageLog\       僵尸伤害日志（补丁示例）
    ├── PrepatchProbe\         Android 构建期预补丁探针
    ├── HotHooksDemo\          运行时 ModHooks 委托示例
    ├── AutoHooksDemo\         自动全量 Hook 桥示例
    └── GraphServiceDemo\      非 Magic 内容包消费共享 BehaviorGraph 服务并注册 Board 菜单入口示例
```

运行时 MOD 目录在**游戏执行目录**下：`<LAWN.exe 所在目录>\Mods\<modId>\`。
用 `tools\build_mod_samples.ps1` 构建官方 MOD 与示例（modmenu 最先构建，保证注册 API 先于其它 MOD 可用）并部署到该位置；默认仅部署 6 个官方运行 MOD，加 `-IncludeSamples` 才构建部署示例；无 DLL 示例 `DataContentDemo` 始终随脚本部署到两端 `Mods\data_content_demo\`。
模组生态系统见 [docs/MOD_ECOSYSTEM_GUIDE.md](../docs/MOD_ECOSYSTEM_GUIDE.md)（打包/校验 CLI、纯数据 `content.json`、覆盖合并、管理器与玩家档案、存档内容指纹）。

Android 端 MOD 根目录为应用外部文件目录：`/sdcard/Android/data/net.mnjs.pvzcsharp.mod/files/Mods/<modId>/`（MOD 版包名 `net.mnjs.pvzcsharp.mod`）
（不可用时回落应用内部目录）。用 `tools\deploy_mods_android.ps1` 构建产物一键推送到设备并重启应用。

## mod.json

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` | 是 | 唯一标识，须与部署目录名一致 |
| `name` | 否 | 显示名 |
| `version` | 否 | 版本号 |
| `assembly` | 否 | 入口 DLL，默认取目录内第一个非 Harmony 的 dll |
| `order` | 否 | 加载顺序（小者优先），默认 0 |
| `enabled` | 否 | 是否启用，默认 true |
| `patchClasses` | 否 | 仅应用列出的补丁类（默认扫描全部 `[HarmonyPatch]`） |
| `author` | 否 | 作者，显示在 MOD 详情页与列表标签 |
| `description` | 否 | 具体描述，显示在 MOD 详情页（自动折行） |
| `dependencies` | 否 | 必选依赖的 MOD id 列表：字符串数组 `["mod_id"]` 或对象数组 `[{"mod":"mod_id"}]` / `[{"id":"mod_id"}]`。缺失/禁用的必选依赖会导致本 MOD 不加载；按拓扑顺序先加载依赖 |
| `optionalDependencies` | 否 | 可选依赖列表（格式同 `dependencies`）：存在且启用时尽量先加载，并允许本 MOD 解析其 `shared` API 程序集；缺失/禁用/加载失败不影响本 MOD 加载 |
| `shared` | 否 | 是否为可供其他 MOD 直接引用的共享 API 程序集（加载到默认 ALC，唯一实例），默认 false |
| `interactions` | 否 | 联动 MOD 列表：字符串数组 `["mod_id"]` 或对象数组 `[{"mod":"mod_id","desc":"说明"}]`（`desc`/`description` 均可）。也接受别名键 `linkedMods`。显示在详情页「联动」行 |
| `schemaVersion` | 否 | 模式版本，当前支持 `1`（缺省按 1；更高值报错） |
| `apiVersion` | 否 | 所需 MOD API 版本 `主.次`，宿主当前 `1.0`；主版本必须相同、次版本不得高于宿主（同主版本较低次版本仅警告） |
| `contentHash` | 否 | 包内容哈希 `sha256:<64 hex>`，由 `--mod-pack` 写入；加载器/校验器会校验，篡改报 `contentHash 不匹配` |
| `locale` | 否 | 默认语言/区域（如 `zh-CN`、`en-US`）；最后一个声明 locale 的启用 MOD 决定默认语言 |
| `entry` | 否 | 可选入口 DLL 的相对路径（包内安全相对路径，`.dll`） |
| `content` | 否 | 声明式内容文件相对路径（缺省若目录内有 `content.json` 自动识别） |

> `interactions` / `linkedMods` 仅用于详情页「联动」展示；`optionalDependencies` 与可选 API 的调用方式详见 [OPTIONAL_DEPENDENCIES.md](../docs/OPTIONAL_DEPENDENCIES.md)。

## 模组生态（纯数据 MOD / 管理器 / 打包 CLI）

- **无 DLL 纯数据/纯资源 MOD**：`mod.json` 不写 `assembly`，只提供 `content.json`（或仅 `assets/`）。加载器不创建 ALC、不要求 DLL；`content.json` 由宿主数据层解析并转成 `ModContentRegistry` 等既有注册器。纯资源 MOD 可复用 `ResourcePacks`（系统级资源包）体系，二者边界见指南。
- **示例**：`Mods\Samples\DataContentDemo`（id `data_content_demo`）含 1 张美术图、2 植物（冰霜豌豆/阳光花）、1 子弹、1 僵尸、种子包样式、文本与资源，全程无 C#。
- **打包/校验/模板 CLI**（在游戏执行目录运行）：
  - `LAWN.exe --mod-init data|resource|code <目录> [id] [显示名]`
  - `LAWN.exe --mod-validate <目录|ZIP> [--no-deps]`
  - `LAWN.exe --mod-pack <源目录> <输出.zip>`（校验并计算 `contentHash`，打包后自校验）
- **游戏内 MOD 管理器**：主菜单原生「MOD 管理」按钮（加载失败时显示 `MOD 管理 [错误 N]`，不阻断启动）。支持把 ZIP 放入 `Mods\Import\` 导入、同 ID 更新、卸载、启用/禁用、上移/下移、应用（应用前确认并尽量保存当前关卡，应用后由 `ModHotReloader.HotRestart` **热重启生效**：卸载非 shared MOD 并按新启停/顺序重载；shared 契约变更需完整重启）、多玩家档案（`Mods\.manager\mod_profiles.json`）、失败保留 `pending.json` 可重试、按 `ID+哈希` 共享归档 `Mods\.manager\archives\<id>\<hash>.zip`。等价命令行：`--mod-manager list|import <zip> [--update]|uninstall|enable|disable|move-up|move-down|apply|profile-list|profile-create|profile-use|profile-delete`。
- **覆盖与合并**：`content.json` 条目 `id` 为 `其它命名空间:本地ID` 即修改已有定义（数据或 C# 注册定义）；对象逐字段合并、`null` 删除字段、列表/标量整体替换、后加载者胜；完整校验失败整 MOD 回滚。已注册 C# 定义仅允许白名单字段覆盖，卸载时恢复原值。
- **存档内容指纹（存档段 v7）**：记录协议/游戏版本、基础内容版本与玩法相关 MOD（代码或含玩法定义的数据 MOD；纯资源/表现 MOD 排除）的顺序/id/版本/哈希；读档不一致返回失败并给出差异，不得静默继续；旧档（无指纹）兼容。
- **自检**：`--mod-verify` 的「模组生态自检」覆盖/`apiVersion`/`contentHash`、打包校验与篡改、纯数据合并/null 删除/C# 覆盖/回滚/文本语言、存档指纹 v7、管理器导入/更新/启停/排序/档案/归档恢复/失败重试与 CLI 模板。详细文档见 [docs/MOD_ECOSYSTEM_GUIDE.md](../docs/MOD_ECOSYSTEM_GUIDE.md)。

## 编写 MOD（Mixin 式注入）

1. 新建 net10.0 类库，引用 `Lib.Harmony 2.4.3`（**ExcludeAssets="runtime"**，Harmony 由游戏侧提供，MOD 目录内不得放 `Lib.Harmony.dll`）。
2. 用 `Type.GetType("Lawn.XXX, LAWN")` 字符串解析 internal 目标类型；补丁方法 `__instance` 声明为 `object`。
3. `[HarmonyPatch]` + `[HarmonyPrefix]/[HarmonyPostfix]/[HarmonyTranspiler]` 声明注入点；目标方法可用静态 `TargetMethod()` 提供。
4. 产物 dll + mod.json 放入 `<游戏目录>\Mods\<id>\`。

## 事件系统（全局 / 局内分离）

事件总线按作用域拆成两套，职责互不重叠；均**逐个订阅者异常隔离**（异常计数写入 `mods_log.txt`，不影响其它订阅者与其它 MOD），无订阅者时零开销，卸载/热重载按 Owner 自动退订。

### 全局事件：`Lawn.Modding.ModEvents`

| 事件 | 参数 | 触发点 |
|---|---|---|
| `UpdateFrame` | `FrameCount` | 每逻辑帧（加载屏期间不触发） |
| `KeyPressed` | `KeyCode`(int)、`Handled` | 按键按下；PC 主循环键名轮询经 `ModKeyMap` 映射。订阅者置 `Handled=true` 可消费该键 |
| `UIDraw` | `Graphics`(object)、`GameTime` | 每帧 Widget 绘制之后、EndFrame 之前（覆盖层绘制窗口） |
| `ModsLoaded` | `Mods`(ModInfo 只读列表) | 全部 MOD 加载流程结束（含早退路径） |
| `ModUnloading` | `Mod`(旧 ModInfo) | 热重载：旧版本即将卸载（旧程序集仍可执行清理入口） |
| `ModReloaded` | `Mod`、`Success`、`Error` | 热重载完成（成功或失败） |

### 宿主存档 / 档案事件：`ModSaveEvents` / `ModProfileEvents`

| 事件 | 参数 | 触发点 |
|---|---|---|
| `ModSaveEvents.BoardSaving` / `BoardSaved` | `Board`、`Level`、`Buffer`（`BoardSaved` 含 `Success`） | `Board.SaveToFile` 序列化开始 / 返回前（含失败与异常） |
| `ModSaveEvents.BoardLoading` / `BoardLoaded` | `Board`、`Level`、`Buffer` | `Board.LoadFromFile` 入口 / `ApplyLoaded` 与 `nextId` 修复后、`LevelLoaded` 之前 |
| `ModProfileEvents.ProfileManagerLoaded` / `ProfileManagerSaved` | `Success`、`ProfileCount` | `ProfileMgr.Load` / `Save` 结束 |
| `ModProfileEvents.ProfileLoaded` / `ProfileSaved` | `Profile`、`PlayerId`、`Name`、`Success` | `PlayerInfo.LoadDetails` / `SaveDetails` 结束 |
| `ModProfileEvents.ProfileCreated` | `Profile`、`PlayerId`、`Name`、`ProfileCount` | `ProfileMgr.AddProfile` 后 |
| `ModProfileEvents.ProfileDeleting` / `ProfileDeleted` | `Profile`、`PlayerId`、`Name`（`ProfileDeleted` 含 `Success`） | 原版档案文件删除之前 / 之后 |
| `ModProfileEvents.ProfileRemoved` | `Profile`、`PlayerId`、`Name`、`Success`、`ProfileCount` | `ProfileMgr.DeleteProfile` 从档案表移除后 |
| `ModProfileEvents.ProfileRenamed` | `Profile`、`PlayerId`、`OldName`、`NewName`、`ProfileCount` | `ProfileMgr.RenameProfile` 后 |
| `ModProfileEvents.ActiveProfileChanged` | `OldProfile`、`Profile`、`OldPlayerId`、`PlayerId`、`OldName`、`Name` | `LawnApp.mPlayerInfo` 切换后 |

订阅同样自动绑定 Owner，卸载/热重载自动退订、异常逐个隔离；完整字段与示例见 [docs/MOD_HOST_EVENTS.md](../docs/MOD_HOST_EVENTS.md)。

### 局内事件：`Lawn.Modding.ModLevelEventApi`

支持强类型 C# event（`ModLevelEventApi.ZombieDied += ...`）与按关卡键过滤的 `On(levelKey, kind, ctx => ...)`（`levelKey` 可用 `ModLevelSpawnApi.AdventureLevelKey/GameModeKey` 或自定义地图 Id，`"*"` 表示全部关卡，按 `priority` 排序）。
上下文 `ModLevelFlowContext` 提供 `SpawnZombie / PlacePlant / GiveSun / ShowAdvice / Win / Lose` 动作；`PlantFired`、`ZombieDamaged`、`LawnMowerTriggered`、`CoinCollected` 支持 `Canceled=true` 取消原版行为（其中 `ZombieDamaged` 可改写 `IntA` 伤害与 `Flags` 伤害标志）。

| 事件 | 参数 | 触发点 |
|---|---|---|
| `LevelStarted` / `LevelLoaded` | `Board`、`Level` | `Board.StartLevel` 入口 / 读档完成 |
| `WaveStarted` / `WaveCleared` | `Board`、`Level`(=当前波次) | `Board.SpawnZombieWave` 入口 / 本波僵尸清空 |
| `LevelWon` / `LevelLost` | `Board`、`Level` | 关卡胜利结算 / 失败（`ZombiesWon`） |
| `SunChanged` | `OldSun`/`NewSun` | 阳光增减（AddSunMoney/TakeSunMoney） |
| `PlantAdded` / `PlantDied` / `PlantRemoved` / `PlantUpdated` | `Board`、`Plant`、`SeedType`、`Row`、`Col` | 种植 / 死亡 / 回收前 / 每帧更新后 |
| `PlantFired` | 同上 + `Weapon`、`ProjectileType` | 植物发射子弹前（可取消） |
| `PlantFormChanged` | `Plant`、旧/新形态序号、名称、机制说明 | 植物形态切换后 |
| `PlantProducedSun` | 植物事件参数 + `BonusSunDrops` | 植物产出阳光后（可控制额外掉落阳光数） |
| `ZombieAdded` / `ZombieDied` / `ZombieRemoved` / `ZombieUpdated` | `Board`、`Zombie`、`ZombieType`、`Row` | 刷出 / 死亡 / 回收前 / 每帧更新后 |
| `ZombieDamaged` | 同上 + `Damage`、`DamageFlags` | `Zombie.TakeDamage` 入口（可改伤害/取消） |
| `ProjectileAdded` / `ProjectileHit` / `ProjectileRemoved` / `ProjectileUpdated` | `Board`、`Projectile`、`ProjectileType`、`Row`、`FromZombie` | 发射 / 命中 / 回收前 / 每帧更新后 |
| `CoinAdded` / `CoinCollected` / `CoinRemoved` | `Board`、`Coin`、`CoinType`、`CoinMotion` | 金币产生 / 拾取计分前（可取消） / 回收前 |
| `LawnMowerTriggered` | `Board`、`Level`(`IntA`=行号) | 割草机触发前（可取消） |

### 关卡流程编排

- `ModLevelFlowApi.OnWave(levelKey, wave, phase, action)` / `OnEveryWave(...)`：按 `BeforeSpawn / AfterSpawn / Cleared` 阶段编排逐波事件。
- `ModLevelTraitsApi.SetTraits(levelKey, ModLevelTraits)`：一次声明关卡总体特性（自然阳光、割草机、选卡、出怪、铲子、原版胜负、速度倍率、开局阳光、`survive/kill/waves` 自定义胜利与 `time/plant` 自定义失败）。
- `ModLevelFeatureApi.Register(levelKey, IModLevelFeature)`：仿原版 `Challenge` 的自定义玩法钩子（`OnLevelStart / Update / Draw / MouseDown`（返回 `true` 拦截原版输入）/ `OnEvent / CheckWin / CheckLose`），可直接实现“锤僵尸”等新特性，无需改 `GameMode` 枚举。`ModLevelFeatureBase` / `ModLevelFeatureCallbacks` 提供便捷实现。

实体类型（`Lawn.Board`/`Plant`/`Zombie`/`Projectile`/`Coin`）在游戏程序集内是 `internal`，
因此事件参数里的实体引用以 `object` 暴露（与 `ModDrawEventArgs.Graphics` 同一约定）；枚举与坐标
在派发时已快照为 `int`/`uint`，回调里可直接安全使用。需要读写实体字段时请用反射
（参考 `ModSceneApi` / `ModVanillaObjectApi`，或 `Mods\Official\API\addAll\` 与示例 MOD）。
异常隔离计数分别位于 `ModEvents.IsolatedExceptionCount`、`ModLevelEventApi.IsolatedExceptionCount`、
`ModLevelFlowApi.IsolatedExceptionCount` 与 `ModLevelFeatureApi.IsolatedExceptionCount`。

> 每个实体每 tick 的 `*Updated` 事件在无订阅者时调用开销仅一次判空；若 MOD 订阅了它们，
> 请保持回调轻量（不要做文件 IO 或反射查找），重活放到 `UpdateFrame` 或节流处理。

### MOD 入口约定

程序集内任意 public 类型上的 `public static void OnModLoaded(Lawn.Modding.ModInfo)` 会在该 MOD 加载成功后被调用一次（异常隔离）。事件订阅、菜单注册都放在这里。

### 绘制门面（ModDrawApi）

`Sexy.Graphics`/`Resources` 等为 internal，MOD 编译期不可见。覆盖层绘制请用 `Lawn.Modding.ModDrawApi`（仅 public 类型签名）：`FillRect` / `DrawRect` / `DrawText` / `ScreenWidth` / `ScreenHeight`。调用点须处于帧内（`UIDraw` 事件已保证）。

**非关卡场景绘制选项（默认否）**：`ModUIApi.IsLevelScene()` 判定当前是否处于关卡场景（有棋盘且非禅境花园/智慧树/试玩/开场/水族馆）。以下三处绘制入口均提供 `DrawInNonLevelScenes` 选项，默认 `false`（仅关卡场景绘制与接收点击），需要跨场景显示的 MOD 显式设为 `true`：
- 全局自定义控件 `ModCustomWidget.DrawInNonLevelScenes`（`ModUIApi.AddCustomWidget(new ModCustomWidget { ... })`）；
- 世界绘制回调 `ModWorldRenderOrderApi.Register(id, zOrder, draw, drawInNonLevelScenes)`；
- 覆盖层订阅 `ModEvents.SubscribeUIDraw(handler, drawInNonLevelScenes)`（返回退订 Action；旧 `ModEvents.UIDraw` 事件保持全场景兼容行为）。

例如魔法版释放法术按钮为关卡内 HUD，默认不传给禅境花园等非关卡场景；`ModUIPopupMenu` 等跨场景浮层则显式开启该选项。

### MOD 面板体系（菜单 → 详情 两级界面，页面解耦）

MOD 内容按**两级界面**组织：一级 **MOD 菜单**只负责分类列表；二级 **MOD 详情**呈现该 MOD 的信息、配置与功能。
两个面板均由公共基类 `Lawn.ModPanelDialog` 派生，共享「分页 + 整行按钮」交互骨架（详情面板无搜索），
面板高度固定、不随内容增长。任何 MOD 在 `OnModLoaded` 里注册自己的菜单项与配置项：

```csharp
// 功能项（显示在该 MOD 详情面板的「功能」段）
Lawn.Modding.ModMenuRegistry.RegisterItem("my_mod", "我的功能开关", () => { /* 回调 */ });
Lawn.Modding.ModMenuRegistry.RegisterItem("my_mod.spawn", "召唤僵尸", () => { /* 游戏内功能 */ }, Lawn.Modding.ModMenuScope.InGame);
// 配置项（显示在该 MOD 详情面板的「配置」段，自动持久化到 Mods/<modId>/mod_config.ini）
Lawn.Modding.ModConfigRegistry.RegisterToggle("my_mod.flag", "我的开关", true);
Lawn.Modding.ModConfigRegistry.RegisterChoice("my_mod.mode", "我的模式", new[] { "快", "慢" }, 0);
```

官方 MOD **modMenu**（`Mods\Official\Tools\modMenu`，order=0 最先加载）负责注册官方菜单项与快捷键桥接；面板本体都在游戏侧。

**唯一入口按钮**（在游戏原版「选项/暂停菜单」`NewOptionsDialog` 中）：

- **「MOD 菜单」**（`id=200`）→ 打开 `ModMenuDialog`（纯 MOD 分类列表，点击某个 MOD 打开二级详情面板）。

原**「MOD 功能」**按钮（`id=201`）已删除：功能与配置不再是独立面板，统一由 MOD 菜单点击 MOD 名进入详情面板查看（见第 2 节）。

#### 1. 一级界面：MOD 菜单 `ModMenuDialog`（纯 MOD 分类列表）

- **列表页（纯分类页，自动分页）**：每个已加载 MOD 一个入口按钮（标签 `名称 | 作者`）。
  每页最多 4 项，标题 `MOD 菜单 | 选择模组 1/2`，第一页附一行全局概览（MOD/功能/配置总数）。
  **分类与内容严格分离**：列表页只放分类入口，翻页只在列表内进行，任何单个 MOD 的具体内容都不混入本面板。
- **点击任一 MOD → 打开二级界面「MOD 详情」面板**（见第 2 节），不再占用本菜单的页面。
- 搜索：按关键字过滤 MOD（匹配 id / 名称 / 作者 / 描述），结果**自动分页**（标题 `搜索: 关键字 1/2`，信息行显示匹配总数）；
  搜索结果中点击某个 MOD 打开它的详情面板，**搜索状态保留**（关闭详情后面板仍显示搜索结果）。

#### 2. 二级界面：MOD 详情 `ModDetailDialog`（单个 MOD 的信息 + 配置 + 功能）

- 入口：MOD 菜单列表页/搜索结果中点击某个 MOD（`DoModDetailDialog(modId)`）——MOD 内容的**唯一入口路径**。
- 面板内翻页分三段（仍属于同一 MOD 的二级界面，不跨 MOD）：
  - **概览页**（标题为 MOD 名）：版本 / ID / 作者、`description` 具体描述（自动折行，最多 2 行）、
    `dependencies` 依赖（逐项标注「已加载/未加载」）、`interactions` 联动（含说明）。
  - **配置段**（标题 `MOD 名 | 配置 1/2`）：该 MOD 登记的配置项（`ModConfigRegistry`），按钮前缀 `(设)`，
    点击即切换/循环并持久化到 `Mods/<modId>/mod_config.ini`，按钮标签实时刷新，底部显示「已切换」状态。
  - **功能段**（标题 `MOD 名 | 功能 1/2`）：该 MOD 登记的功能项（`ModMenuRegistry`），点击执行回调（异常隔离并在底部提示）。
    **作用域标记**：`ModMenuScope.InGame` 注册游戏内功能（前缀 `(内)`，如召唤僵尸/种植切换植物）；`ModMenuScope.Menu`（或不传）为全局/菜单功能（前缀 `(全)`，如热重载、日志统计）。
- 无内容的段不生成页面（没有配置项就没有配置段页）；两者都为空时概览页提示「该 MOD 暂无配置项与功能项。」
- 单个 MOD 的内容无需过滤，本面板**没有搜索按钮**（`ShowSearchButton=false`）；Esc / 关闭返回仍打开的 MOD 菜单。

#### 通用交互（菜单 / 详情面板一致；详情面板无搜索）

- **搜索**：仅 MOD 菜单有——每页顶部「Search: 点击输入」石头按钮（基类 `ShowSearchButton` 可关闭，详情面板即关闭），点击调起输入法（PC 直接键盘输入，Android 弹出软键盘），输入关键字实时过滤；回车完成输入，再点搜索按钮清除过滤。
- **分页**：单列整行按钮，每页固定最多 4 项（保证中文标签/前缀/配置值空间充足），底部一行「上一页 / 关闭 当前页/总页数 / 下一页」，到首页/末页对应按钮置灰；翻页只改变显示，不改变回调绑定。
- **按钮前缀不用方括号**：原版 `LawnStoneButton.SetLabel` 会把 `[xxx]` 当本地化 key，缺失时显示 `<Missing>`，故用 `(内)/(全)/(设)` 圆括号。
- 桌面端仍可用 **F9** 发起打开请求（可选快捷键，仅调 `ModMenuRegistry.RequestOpen()`，不参与绘制）；Esc/关闭按钮退出。关闭 MOD 详情面板后焦点自动交还仍打开的 MOD 菜单。
- 注册表 `ModMenuRegistry` 在游戏程序集内（默认上下文），跨 MOD 共享类型解析；modMenu.dll 只负责注册菜单项与快捷键桥接。
- modMenu 本身是事件系统示范：纯事件驱动、零 Harmony 补丁。

## MOD 配置（ModConfigRegistry）

MOD 可在 `OnModLoaded` 中通过 `Lawn.Modding.ModConfigRegistry` 登记自己的配置项，游戏侧自动把它们放入该 MOD 详情面板的配置段（`(设)` 前缀）：

```csharp
ModConfigItem auto = ModConfigRegistry.RegisterToggle("add_all.auto_spawn_spore", "自动生成孢子僵尸", true,
    value => { sAutoSpawn = value; });          // value 为变更后的值；按钮显示 “开/关”
sAutoSpawn = auto.BoolValue;                    // 首次加载时读取已持久化/默认值

ModConfigItem slots = ModConfigRegistry.RegisterChoice("add_all.extra_seed_slots", "额外卡槽数(下关生效)",
    new[] { "0", "1", "2", "3", "4", "5", "6" }, 3, idx => { /* 应用选项 */ });
sExtraSeedSlots = slots.IntValue;
```

- 点击 Toggle/Choice 按钮即切换并立即触发回调；值持久化到该 MOD 实际目录下的 `mod_config.ini`（通常即 `Mods\<modId>\mod_config.ini`；若 MOD 目录是本地化别名如 `Mods\魔法版`，则经 `ModLoader.GetModDirectory` 写入实际目录，不会另建 `Mods\<modId>` 目录），下次启动或热重载后自动沿用；
- 当前已接入的配置：
  - `add_all_demo`：`自动生成孢子僵尸`（开/关，实时控制新僵尸原型的定时生成）；`额外卡槽数`（任意非负整数，写入 `ModLayoutConfig.ExtraSeedSlots`，新棋盘生效；配置键沿用 `add_all.*` 兼容旧配置）；
  - `elite_forms`：`原版豌豆多形态`（开/关，实时切换原版豌豆射手是否启用三形态，关闭后回到原版豌豆逻辑）；`形态着色高亮`（开/关，关闭后形态显示原版白色）；
- 配置只影响对应 MOD 的专属功能，不修改原版设置项。

## 行为类（ModBehaviours，模仿原版 Plant / Zombie / Projectile 生命周期）

数据定义只写数值/外观；需要复杂机制时，把行为对象赋给定义的 `Behaviour` 字段（热重载按 Id 覆盖注册时一并替换）：

- **`ModZombieBehaviour`（Mixin/ModZombie）**：`OnSpawn(ctx)`、`OnUpdate(ctx)`、`OnTakeDamage(ctx, ref damage, ref flags)`（返回 true 取消受伤）、`OnDeath(ctx)`；
- **`ModPlantBehaviour`**：`OnInitialize(ctx)`、`OnTick(ctx)`（可用 `ctx.UseDefaultUpdate=false` 接管全部更新，或保留内建阳光/射击并追加逻辑）、`OnFire(ctx, ref projectileType, ref shots)`、`OnFormEnter`、`OnFormExit`、`OnClick`、`OnDie`；
- **`ModProjectileBehaviour`**：`OnInitialize(ctx)`、`OnUpdate(ctx)`、`OnImpact(ctx, targetZombie, ref damage)`、`OnPlantHit(ctx, plant, ref damage)`、`OnDie(ctx)`；
- 上下文按实例复用（`ConditionalWeakTable`），提供 `Timer/Timer2/CustomFloat/Data`、坐标/行/生命/速度等读写，以及 `SpawnZombieAt` / `SpawnZombieAtSelf` / `FireProjectile` / `ProduceSun` / `Heal` / `CountZombiesByArchetype`；
- 每个回调独立 try/catch 隔离，未绑定 `Behaviour` 时引擎仅判空走原路径；
- 当前分发覆盖上述声明周期的核心方法；原版内部辅助方法（如任意私有绘制细节）仍按“设计阶段先覆盖核心生命周期，再按方法逐步补”推进。

`elite_forms` 已加入首个行为类示例 **精英·唤尸者（4 点）**：`SummonerBehaviour : ModZombieBehaviour`
- `OnSpawn`：初始化每实例计时器并写日志；
- `OnUpdate`：每 240 tick 调 `ctx.SpawnZombieAtSelf(仆从原型)` 在**自己当前 X 同一行**召唤紫色「被召唤的孢子仆从」；按 `ctx.CountZombiesByArchetype` 限制同时最多 3 只，仆从原型独立注册（0 点、约 162 生命、速度 ×0.9）；
- `OnTakeDamage`：单次受伤封顶 120（仍正常结算）；
- `OnDeath`：写亡语日志。
MOD 菜单 `elite_forms` 页提供「召唤4点唤尸者(会召唤)」按钮。

## 热重载（ModHotReloader）

补丁型 MOD 无需重启游戏即可更新（PC 端完整支持；Android 端见下方边界）：

1. `ModLoader.LoadMods` 完成后自动启动 `ModHotReloader.StartWatching`，`FileSystemWatcher`
   监听 `Mods\` 下 `*.dll` / `mod.json` 的变更，去抖 500ms 后在游戏主线程（`UpdateFrame`）重载；
2. 也可调用 `ModHotReloader.ReloadMod("mod_id")`、`ModHotReloader.RequestReload("mod_id")`
   （下一逻辑帧执行）或 `ReloadAllLoadedMods()`；modMenu 面板内置「热重载已修改的 MOD」菜单项；
3. 卸载旧版本：派发 `ModUnloading` → 调用旧程序集可选的
   `public static void OnModUnloading(Lawn.Modding.ModInfo)` → PC 端 `Harmony.UnpatchAll(id)`
   → 自动移除该程序集订阅的全部 `ModEvents` 处理器与菜单项 → 注销状态并 `Unload` 可回收 ALC；
4. 加载新版本：重新读取 `mod.json` → 从内存流加载 dll（不锁定文件，可直接覆盖）→
   重新应用 Harmony 补丁 → 调用 `OnModLoaded` 入口 → GC 回收旧程序集 → 派发 `ModReloaded`。

**Android 边界**：Android 无法在运行时生成新 IL，补丁 IL 仍是构建期 `ModPrepatch` 注入。
注入的桥接调用按「程序集名｜类型名｜方法名」在运行时解析，因此热替换**保持补丁类型/方法名不变**
的新版本（修改补丁逻辑/常量）时，`PrepatchBridge.InvalidateAssembly` 清缓存后即调用新程序集方法，
实现补丁逻辑热更新；**新增或改名补丁目标仍需重跑 APK 管线**。事件型 MOD 两端均可完整热重载。

## 方案 A：通用运行时 Hook 注册表（ModHooks）

面向 Android 不能运行时生成 IL 的限制：在游戏源码的固定热扩展点预留通用 Prefix/Postfix 调用，
外部 MOD 在 `OnModLoaded` 里用公开 API 注册委托即可在**运行时生效/替换/卸载**。委托保存在游戏侧
`Lawn.Modding.ModHooks` 注册表，MOD 程序集不进入任何注入 IL 的编译期引用；新 MOD 只要使用已预留的
Hook 点，**无需重新构建 APK，也不需要 `[HarmonyPatch]` 或 Harmony 引用**，PC/Android 共用同一份 dll。

当前构建期固定 Hook 点（`Lawn.Modding.ModHookNames`）：

| Hook 点常量 | 名称 | 参数类型 | Prefix 可修改 | Postfix 可读结果 |
|---|---|---|---|---|
| `AddPlant` | `Board.AddPlant` | `ModAddPlantArgs` | `GridX`/`GridY`/`SeedType`/`ImitaterType`，或 `Canceled=true` 跳过种植（返回 null） | `Plant` |
| `AddCoin` | `Board.AddCoin` | `ModAddCoinArgs` | `X`/`Y`/`CoinType`/`CoinMotion`，或 `Canceled=true` 跳过生成（返回 null） | `Coin` |
| `AddProjectile` | `Board.AddProjectile` | `ModAddProjectileArgs` | `X`/`Y`/`RenderOrder`/`Row`/`ProjectileType`，或 `Canceled=true`（返回 null） | `Projectile` |
| `ZombieTakeDamage` | `Zombie.TakeDamage` | `ModTakeDamageArgs` | `Damage`/`DamageFlags`，或 `Canceled=true` 跳过本次伤害 | `Zombie`、`ZombieType` |
| `UpdateGameObjects` | `Board.UpdateGameObjects` | `ModUpdateGameObjectsArgs` | `Canceled=true` 跳过本 tick 物体更新 | `Level`（整轮更新结束后） |

所有参数类继承 `ModHookArgs`（`HookName`、`Instance`、`Canceled`），实体引用以 `object` 暴露。
注册示例：

```csharp
using Lawn.Modding;

public static class MyMod
{
    private static readonly List<IDisposable> sSubs = new List<IDisposable>();

    public static void OnModLoaded(ModInfo info)
    {
        // Prefix：把僵尸受到的伤害翻倍（运行时热替换逻辑）
        sSubs.Add(ModHooks.AddPrefix<ModTakeDamageArgs>(ModHookNames.ZombieTakeDamage, args =>
        {
            args.Damage *= 2;
        }));
        // Postfix：观察植物产出的阳光
        sSubs.Add(ModHooks.AddPostfix<ModAddCoinArgs>(ModHookNames.AddCoin, args =>
        {
            if (args.CoinMotion == 2) { /* 植物产出，可基于 args.Coin 做附加逻辑 */ }
        }));
    }

    public static void OnModUnloading(ModInfo info)
    {
        foreach (IDisposable sub in sSubs) sub.Dispose();
        sSubs.Clear();
    }
}
```

语义与约束：
- 多订阅者按注册顺序调用，互不覆盖；每个处理器独立 try/catch，异常计入 `ModHooks.IsolatedExceptionCount`
  并写入 `mods_log.txt`，不影响其它处理器、原方法执行或游戏主循环；
- 无订阅者时调用点仅一次静态数组长度判断、不分配参数对象；有订阅者时每次调用分配一个小参数对象
  （热点路径请保持回调轻量）；
- 热重载：`ModHotReloader` 卸载旧版本时自动 `ModHooks.RemoveHandlersFromAssembly(旧程序集)`，
  新版本 `OnModLoaded` 重新注册即完成逻辑热替换；`IDisposable.Dispose()` 可随时主动注销；
- `GetSupportedHooks()` / `GetHandlerCount(hookName, isPrefix)` 可查询当前注册表；
- 边界：Hook 点集合是构建期固定的（当前 5 个），不能像 Harmony 那样事后给任意未预留方法注入 IL；
  需要新 Hook 点时在对应源码方法加 `ModHooks.RunXxxPrefix/Postfix` 调用并登记即可（改一次游戏本体，
  之后针对该点的所有 MOD 都能热加载）。若需要更强的语义（transpiler、任意方法、`__result` 引用回写），
  仍走构建期 `ModPrepatch` 传统补丁路线。
- 示例与回归：`Mods\Samples\HotHooksDemo` 使用 `ZombieTakeDamage` Prefix 把伤害乘以可配置倍率，并观察
  `AddPlant`/`AddCoin`/`AddProjectile`/`UpdateGameObjects` Postfix；PC `--mod-verify` 新增
  「通用 Hook(方案A) 自检」验证 Prefix 改参、异常隔离、Postfix 观察、Canceled 取消与 Dispose 注销。

## 自动全量 Hook 注入（tools\ModHooksGen → ModDynamicHooks）

在方案 A 的 5 个手写强类型 Hook 之外，`tools\ModHooksGen` 用 Cecil 扫描 `LAWN.dll` 全部类型（含嵌套类型），为所有「安全可注入」的
方法在入口注入动态 Prefix、每个正常 `ret` 前注入动态 Postfix（短分支自动加宽、原 ret 分支重定向到 Postfix 块），
并生成完整目录 `artifacts\mod_hooks_catalog.json`。PC 端的 DX / GL 工程已在 csproj 导入
`tools\ModHooksGen\DotNETPvZ.ModHooksGen.targets`，每次构建后自动对 `bin` 与 `obj` 的 `LAWN.dll` 原地注入
（以 `AssemblyMetadata("PvZHooksGen")` 标记跳过已注入 DLL）；Android 构建管线 `tools\build_android_patched.ps1`
会在 `ModPrepatch` 之后自动运行同一工具。手动调用方式仍可用于自定义构建：
`dotnet tools\ModHooksGen\bin\Release\net10.0\ModHooksGen.dll <LAWN.dll> --in-place --catalog artifacts\mod_hooks_catalog.json --deps <运行目录>`
（PC 注入后 `LAWN.exe --mod-verify` 会执行「自动全量 Hook(动态桥) 自检」验证前缀取消、后缀改写与 Dispose 恢复）。

运行时 MOD 只需按目录中的签名 key 注册（无需 Harmony、无需改 APK、可热重载）：

```csharp
using Lawn.Modding;
const string DamageKey = "Lawn.Zombie::TakeDamage(System.Int32,System.UInt32)";
const string ProductionKey = "Lawn.Plant::UpdateProductionPlant()";
ModDynamicHooks.AddPrefix(DamageKey, ctx => { ctx.Args[0] = System.Convert.ToInt32(ctx.Args[0]) * 2; });
ModDynamicHooks.AddPostfix(ProductionKey, ctx => { /* 每 tick 观察；ctx.Instance 为 Lawn.Plant */ });
```

- `ctx.Instance`：实例方法的 `this`（静态方法为 null）；`ctx.Args`：按声明顺序装箱的参数，Prefix 可修改并回写参数；
- `ctx.Canceled = true`（Prefix）：跳过原方法，返回类型默认值（引用 null、值类型 default(T)、void 直接 return）；
- `ctx.Result`（Postfix）：返回值（void 为 null），可改写为新值（类型需兼容）；
- 全部处理器逐个 try/catch 隔离（`ModDynamicHooks.IsolatedExceptionCount`）；热重载 `RemoveHandlersFromAssembly`
  自动清理旧程序集注册；查询用 `GetActiveHookCount()` / `GetHandlerCount(key, isPrefix)`；
- ID 由 key 的 FNV-1a 32bit 计算（`ModDynamicHooks.GetHookId(key)`），注入 IL 仅压入 int id；
  注入 IL 采用三级分发：① `HasAny` 静态字段（无订阅者时 2 条指令短路）→ ② `HookGate[id & 0xFFFF]`
  64KB 桶门表（`conv.u2 + ldelem.u1` 无调用短路，有订阅者时绝大多数方法在此返回）→ ③ `IsEnabled(id)`
  字典精确检查（仅桶开放/确有注册时才付出调用开销）。门表只置位不清零，精确性由 `IsEnabled` 兜底；
- **排除项**（自动跳过，catalog 不含）：构造器（含静态构造器）、泛型类型/泛型方法、接口/抽象/PInvoke/内部调用、
  值类型实例方法、byref/out/指针/函数指针/修饰符/泛型实例参数或返回值、含异常处理区（try/catch/finally）的方法、
  编译器生成类型/方法、async/迭代器状态机入口、`Lawn.Modding.*` 基础设施（避免桥递归）；
- 边界：注入集合是构建期固定的（本次 DX/GL 构建扫描 8958 个方法、注入 3482 个，数字随源码变动），新增 APK
  才包含新注入的方法；之后所有针对这些方法的 MOD 都可在运行时热加载/替换。含 try/catch 的关键方法仍可走
  手写 Hook 或传统 `ModPrepatch`。注入给每次调用增加 2~7 条无调用指令的门检开销（无订阅者 2 条、
  有订阅者且桶关闭 7 条）；仅当某方法确有处理器执行时才有装箱/参数数组分配开销。
- 示例 `Mods\Samples\AutoHooksDemo`（id `auto_hooks_demo`）：对 `Zombie.TakeDamage` Prefix 伤害 ×2、
  Postfix 观察 `Plant.UpdateProductionPlant` 每 tick 调用；PC `--mod-verify` 在检测到注入标记时执行
  「自动全量 Hook(动态桥) 自检」验证注入 IL 真实生效（Prefix 取消返回 default、Postfix 改写返回值、Dispose 后恢复）。

## 示例内容 MOD「新增全集」（add_all_demo）

源码 `Mods\Samples\AddAllDemo`（id `add_all_demo`，依赖纯 API `add_all`），产物部署到 `Mods\add_all_demo`；以下演示内容均通过公开 API 注册，`add_all` 本身不包含具体内容。

**已实现**
- **卡槽数扩充**：`OnModLoaded` 中设置 `Lawn.Modding.ModLayoutConfig.ExtraSeedSlots = N`（任意非负整数，无固定上限；示例默认 +3，可在配置中写 `{ "extraSeedSlots": 3 }` 或通过菜单选择 0~30 以上）。
  游戏侧真实扩容：`SeedBank.EnsureCapacity` 把固定 9 格数组扩到 `9+N`、棋盘初始化全部槽位、
  `GetNumSeedsInBank` 正常模式下追加 N、`GetSeedPacketPositionY` 对 >9 槽按屏幕高度自适应行距、
  选卡上限与卡槽绘制循环自动跟随 `mNumPackets`。热重载时 `OnModUnloading` 恢复为 0。
- **事件驱动对局统计/图鉴记录**：订阅植物新增/死亡/每 tick 更新、僵尸生成/受伤/死亡、
  子弹发射/命中、金币/阳光、关卡开始/胜负等事件，按关卡累计并写 `Mods\add_all\add_all_log.txt`；
  modMenu 中注册「新增全集：输出本关统计」菜单项。
- **真新增植物（2 种）**：通过 `ModContentRegistry.RegisterPlant` 注册，获得独立 SeedType 数值（100/101），
  直接出现在选卡界面并可种下：
  - **棱彩射手**（`add_all.prism_shooter`）：225 阳光 / 750 tick 冷却 / 300 生命，每 120 tick 发射一枚 45 伤害的「棱彩弹」；
  - **金辉阳光花**（`add_all.golden_bloom`）：75 阳光 / 500 tick 冷却 / 300 生命，每 1800 tick 产出 50 阳光（原版向日葵 2500 tick）。
- **真新增子弹（2 种）**：通过 `ModContentRegistry.RegisterProjectile` 注册独立 ProjectileType 数值（200/201）：
  - **棱彩弹**（植物阵营，星星视觉青色着色，45 伤害，命中僵尸结算伤害并触发命中事件）；
  - **腐蚀孢子**（僵尸阵营，星星视觉酸绿色着色，32 伤害，向左飞行，命中本行植物真实扣除植物生命）。
- **新僵尸原型「孢子投手僵尸」**：普通僵尸底子，生命 +60、速度 ×0.9，每 240 tick 向本行左侧存活植物投掷一枚腐蚀孢子；
  每关自动在第 2/4 行各生成一只（大约第 13 秒与后 20 秒），也可在 MOD 菜单进入「新增全集」详情的「功能」段点击
  「新增全集：召唤一只孢子投手僵尸」手动测试。

**边界（如实说明）**
- 新植物/子弹复用原版美术资源（通过 `VisualSeedType`/`VisualType`/着色区分），未新增独立图鉴条目与美术；
- 新僵尸以原版僵尸类型为底子叠加原型修正（不新增 ZombieType 枚举值），因此不参与原版波次权重抽取，由本 MOD 自动/手动生成；
- 地图格数扩展会牵涉绘制、寻路、出怪与存档格式，目前未改动；
- 选卡界面已支持自定义植物的滚动展示与点击选择，但随机选卡权重与原版图鉴未纳入自定义植物。

## 可扩展内容注册表（ModContentRegistry）

`Lawn.Modding.ModContentRegistry`（游戏侧公开 API）提供真正新增内容的能力，无需改动枚举定义：

| API | 说明 |
|---|---|
| `RegisterPlant(ModPlantDefinition)` | 注册新植物，返回自定义 SeedType 数值（>=100）；支持费用、冷却、生命、阳光产量/间隔、攻速/连发、子弹类型、选卡常驻 |
| `RegisterProjectile(ModProjectileDefinition)` | 注册新子弹，返回自定义 ProjectileType 数值（>=200）；支持伤害、视觉基线、植物/僵尸阵营、冰冻减速、着色 |
| `RegisterZombieArchetype(ModZombieArchetypeDefinition)` | 注册僵尸原型/精英怪，返回原型 Id；支持基础原版僵尸、精英点数、生命/速度修正、远程子弹与间隔、着色（`TintR/G/B` + 真透明度 `TintA`）与原生防具（铁门/铁桶/路障帽 `OriginalHelmType`/`OriginalHelmHealth`） |
| `RegisterPlantForms(seedType, params ModPlantFormDefinition[])` | 为植物登记多形态（同一 SeedType 多套数值与机制） |
| `SpawnZombie(board, row, archetypeId[, elitePolicy])` / `SpawnZombieAt(board, row, x, archetypeId[, elitePolicy])` / `ApplyZombieArchetype(zombie, id)` | 生成/套用僵尸原型（可从事件参数里的 Board 对象调用）；`elitePolicy` 取 `ModZombieElitePolicy`（`MayBeElite`/`MustBeElite`/`MustNotBeElite`） |
| `SpawnVanillaZombieAt(board, row, x, zombieType[, elitePolicy])` / `SpawnVanillaZombie(board, row, zombieType[, elitePolicy])` | 直接生成原版 `ZombieType`（不套自定义原型）并指定精英化策略 |
| `GetZombieArchetypes()` / `GetPlantDefinition` / `GetProjectileDefinition` | 查询已注册内容 |

引擎集成点：`Plant.GetPlantDefinition`/`DrawSeedType`、`LawnApp.HasSeedType`、选卡界面/种子包（按视觉基线绘制）、
`Plant.UpdateAbilities`（自定义植物统一由 `ModContentRegistry.TickPlant` 驱动形态行为）、`Plant.MouseDown`（点击切换形态）、
`Projectile.GetProjectileDef`/`Draw`/`GetDamageFlags`/`CheckForCollision`/`UpdateNormalMotion`、`Zombie.Update`（原型远程攻击）。未注册任何内容时各集成点开销近似零。

> 原型透明度与原生防具补充：`ModZombieArchetypeDefinition.TintA`（0~255，默认 255）在 `ApplyZombieArchetype` 写入 `Zombie.mModTintA`，`DrawReanim` 绘制时与 RGB 着色一起按 `mModTintA/255` 乘 alpha，支持真正的半透明外观（读档重套着色保留）。原生防具除铁门（`OriginalShieldType=SHIELDTYPE_DOOR`）与铁桶（`OriginalHelmType=HELMTYPE_PAIL`，1100）外，也支持路障帽 `OriginalHelmType=HELMTYPE_TRAFFIC_CONE`（默认血量 370，可按原型覆盖，如 740）；`ApplyNativeArmorOnArchetype` 在 `mHelmMaxHealth != OriginalHelmHealth` 或帽缺失/已损时重置帽血量，并以 CONE1/2/3 三段贴图 + `anim_cone`/`anim_hair` 轨道维护原版路障帽外观（详见 [docs/MOD_ARMOR_API.md](../docs/MOD_ARMOR_API.md)）。

> 子弹命中修复：自定义/形态子弹经 `Board.AddProjectile` 生成后必须有 `mDamageRangeFlags`（植物发射时继承
> `Plant.GetDamageRangeFlags`；自定义植物阵营子弹默认 1）。此前该值为 0，`FindCollisionTarget` 中
> `Zombie.EffectedByDamage(flags)` 全部拒绝，表现为“子弹穿过僵尸不掉血”；现已修复。

## 示例 MOD「精英与多形态」（elite_forms）

源码 `Mods\Samples\EliteFormsDemo`（id `elite_forms`，依赖 `add_all`），纯公共 API，无 Harmony/预补丁。

**精英怪注册（含精英点数）**
- 通过 `RegisterZombieArchetype` 注册，`ElitePoints` 作为原版式「精英点数/威胁值」注册元数据，供后续出现机制按点数编排；
  目前**不改变原版出怪波次**，出现机制留待后续设计；当前可在 MOD 菜单进入「精英与多形态」详情的「功能」段手动召唤测试，或由其它 MOD 按点数编排调用 `SpawnZombie`。
- 本 MOD 注册 2 种：
  - **精英·孢子统领**（3 点）：普通僵尸底子，生命 ×2.5 +200、速度 ×1.12，每 180 tick 发射 40 伤害「精英孢子弹」（紫色星星）；
  - **精英·疾行铁桶**（2 点）：铁桶僵尸底子，生命 ×1.8、速度 ×1.55（橙色着色）。

**植物多形态「百变星卉」**
- 新植物 `elite_forms.versatile_bloom`（独立 SeedType，150 阳光 / 600 tick 冷却，复用双发射手系美术并按形态着色）；
- 通过 `RegisterPlantForms` 登记 4 个可设计形态，**点击场上的百变星卉循环切换**（有切换冷却/阳光消耗时按键音提示不可切换）：

| 形态 | 阳光 | 攻速/机制 | 生命 | 切换冷却 | 切换阳光消耗 | 着色 |
|---|---|---|---|---|---|---|
| 暖阳形态 | 每 1500 tick 产 50 | 不攻击 | 300 | 0 | 0 | 暖黄 |
| 连珠形态 | — | 每 90 tick 三连发「星辉连弹」（24×3，专属子弹） | 300 | 300 tick | 0 | 亮绿 |
| 霜华形态 | — | 每 150 tick 发「霜月冰弹」（45 伤害 + 冰冻减速） | 450 | 450 tick | 25 | 冰蓝 |
| 磐石形态 | — | 不攻击 | 2000 | 600 tick | 50 | 岩灰 |

- 形态字段：`SunProduction`/`SunInterval`（阳光产量与周期）、`AttackInterval`（攻速）、`ShotsPerAttack`（连发）、
  `ProjectileType`、`MaxHealth`、`SwitchCooldown`（冷却）、`SwitchSunCost`（切换阳光消耗）、`TintR/G/B`、`Mechanic` 说明；
- 切换时按新旧生命上限等比换算当前生命、刷新配色与计时器，并派发 `ModEvents.PlantFormChanged`（含旧/新形态序号、名称、机制说明），
  MOD 可订阅它扩展额外机制；日志写 `Mods\elite_forms\elite_forms_log.txt` 并镜像到 logcat。
- **原版植物多形态（示例：豌豆射手）**：`RegisterPlantForms(0, ...)` 直接为原版 SeedType 0（豌豆射手）登记 3 个形态，
  不需要新 SeedType；场上所有原版豌豆射手都可通过点击循环切换，并用持久着色 + 不同子弹视觉区分：
  · **青翠形态**（默认）：单发普通豌豆（150 tick），青绿色着色；
  · **炎阳连珠形态**：每 90 tick 双发金色星辉连弹（24×2），金色着色，切换冷却 200 tick；
  · **霜月射手形态**：每 150 tick 霜月冰弹（45 伤害并冰冻），冰蓝色着色，生命 350，切换消耗 25 阳光、冷却 300 tick。
- **着色持久化**：原版 `Plant.UpdateReanimColor` 每帧会重置受击/升级闪光颜色；现已接入 `ModContentRegistry.ApplyPlantFormTint`，
  在每帧末尾重新套用当前形态着色并 `PropogateColorToAttachments()` 同步到头部/附件，因此形态配色不会被原版逻辑刷回白色。
- 真机验证辅助（均在 MOD 菜单对应模组详情的「功能」段内）：`测试:种植三种新植物` 直接在第 2 行第 1 列种棱彩射手、第 1 行第 1 列种金辉阳光花、
  第 2 行第 2 列种百变星卉、第 2 行第 3 列种原版豌豆射手，并立即把两种多形态植物切到下一形态（走与点击相同的切换逻辑）；`查看注册表并切换形态` 输出已注册精英/点数/形态，
  并把场上多形态植物切到下一形态（受冷却与阳光消耗校验）；`输出 Hook 注册统计` 为既有 HotHooksDemo 菜单项。

## Android 端支持

- MOD 加载管线与 PC 同一实现（`ModLoader` 全平台单实现）；MOD 根目录解析见上节。
- 加载日志镜像到 logcat（tag `PVZ-MOD`），同时写设备侧 `Mods\mods_log.txt`。
- 硬件键盘：Android 主循环轮询 `Keyboard.GetState()` 新按下键交给 `UpdateKeys`，
  故 `KeyPressed` 事件与 modMenu 在接硬件键盘（或模拟器键盘同步）时可用；合成按键事件可能被模拟器丢弃。
- **补丁型 MOD 在 Android 经构建期预补丁可用**：.NET for Android 无 `Reflection.Emit`，Harmony 运行时
  方法体重写在 Android 抛 `NotImplementedException`，故改用**构建期 Cecil 预补丁**：
  `tools\ModPrepatch`（Mono.Cecil）在构建 APK 前把补丁 IL 注入 `LAWN.dll`（bin/obj 两份），
  注入的 IL 不直接 call 补丁方法（JIT 编译期按名解析 MOD 程序集会早于 MOD 登记而失败），
  而是经游戏侧 `Lawn.Modding.PrepatchBridge` 在补丁真正执行的时刻反射调用；MOD 程序集由
  `ModLoader` 的解析钩子/回落链按名从设备 MOD 目录加载（隔离 ALC）。
  运行时 `ModLoader` 的 ANDROID 分支跳过 Harmony 阶段，仅在日志中标注"构建期预补丁"。
- **补丁型 MOD 新增/修改后必须重跑 `tools\build_android_patched.ps1`**（构建 → 预补丁 → 重打包 → 安装 →
  推送）才生效；**事件型 MOD（如 modMenu）不受此限制**，`tools\deploy_mods_android.ps1` 热推送即可。
- 预补丁支持的补丁子集：`[HarmonyPatch]` 静态类 + 静态 `TargetMethod()`、`[HarmonyPrefix]`/`[HarmonyPostfix]`、
  参数按名绑定、`__instance`（声明为 `object`）、prefix 返回 `bool` 跳过原方法；
  不支持 `__state`/`__original`/transpiler/finalizer/`__result` 引用回写（工具会明确报错）。
- 幂等：注入过的 `LAWN.dll` 带程序集级标记 `Lawn.Modding.PrepatchMarkerAttribute`，重复运行工具会跳过。
- 验证证据：logcat `PVZ-MOD` 加载行 + 探针 MOD 的 `PREPATCH-PROBE` 行（补丁 IL 在真机执行成功）。

## 自检与日志

- `--mod-verify`：给游戏进程加该命令行参数后只加载 MOD、应用补丁并运行内置自检，输出报告 `mod_verify_report.txt`（位于执行/输出目录），不启动游戏窗口。退出码 0=全部通过，2=有失败。美术/音频、重动画、原生对话框等自检行见 [ART_FX_AUDIO_API.md](../docs/ART_FX_AUDIO_API.md)。
- `mods_log.txt`（游戏目录）：每次启动的 MOD 加载明细。
- 单个 MOD 加载/运行失败被隔离，不会阻塞游戏启动。

## 已知限制（P0）

- Android 端补丁型 MOD 仅支持构建期预补丁子集（见上节），且新增补丁型 MOD 需重跑 APK 构建管线；
  事件型 MOD 可热推送。
- 热重载：PC 端补丁型/事件型 MOD 支持运行中卸载并重新加载；Android 端补丁逻辑热替换受上面的
  「保持补丁类型/方法名不变」边界限制，新增补丁目标仍需重跑 APK 管线。卸载入口可选，未实现时
  事件处理器与菜单项也会被游戏侧自动清理。
- MOD 目录内禁止携带 `Lib.Harmony.dll`（Harmony 必须全局单实例）。


## 深度解耦（外置官方 API / 真实依赖 / 共享契约）

- **MOD 菜单 UI 全部位于外置 modMenu**：`ModPanelDialog.cs / ModMenuDialog.cs / ModDetailDialog.cs` 源代码已迁出 LAWN，位于 `Mods\Official\Tools\modMenu\`；LAWN 只保留注册表 `ModMenuRegistry` 与通用打开/关闭/详情回调 `OpenHandler/CloseHandler/OpenDetailHandler`，`NewOptionsDialog` 按钮仅发打开请求。通过 `InternalsVisibleTo("modMenu")` 复用原版 UI 内部原语，不向普通 MOD 暴露 internal 类型。不加载 modMenu 时，游戏没有面板类型、绘制与交互代码。
- **真实 MOD 依赖（mod.json）**：`dependencies: ["mod_id"]` 不再是只展示的元数据。`ModLoader.ResolveLoadOrder` 按依赖拓扑排序；缺失/禁用的依赖使依赖方直接失败并记录错误；循环依赖标记失败；依赖失败时下游不会加载。
- **共享契约程序集**：mod.json `"shared": true` 的 MOD（官方 API）由 `AssemblyLoadContext.Default` 加载一次；依赖它的 MOD 在自己 ALC 中请求同名程序集时，按已允许的依赖白名单解析到默认上下文的**同一个 Assembly 实例**，公共类型身份一致。不声明依赖的 MOD 拿不到该共享程序集。
- **外置官方 API MOD**：`Mods\Official\eliteFormsApi`（id `elite_forms_api`，`shared: true`）仅提供 `EliteZombieApi`（创建/注册精英原型）与 `PlantFormApi`（多形态注册/定义）两个薄门面；API 程序集不含任何具体精英/形态/数值/美术，也不含任何行为实现（无召唤、默认产阳光、自动射击等）。
- **示例内容 MOD 改为普通依赖方**：`elite_forms` 已迁到 `Mods\Samples\EliteFormsDemo`，mod.json 声明 `dependencies: ["elite_forms_api"]`，csproj 通过 `ProjectReference` 编译期引用 API；示例内的 `EliteFormsBehaviours.cs` 自行实现 `PeriodicSummonBehaviour`、`AutoPlantFormBehaviour`、`PeriodicProjectileBehaviour` 等具体行为，API 只提供注册门面。其它第三方 MOD 同样可引用 API，或仅安装 API 而不安装示例内容。
- **联动**：mod.json `interactions` / 详情页联动展示保留；MOD 间运行时协作通过共享契约 API + 各自注册的内容/菜单/配置项完成，不需要互相硬引用实现 DLL。
- **边界**：`shared: true` 程序集进入默认上下文，当前不支持热卸载该共享 API 本身；修改 API 需重启游戏。普通依赖方事件型 MOD 仍按既有热重载机制处理。


### AddAll 与引擎默认行为彻底解耦

- LAWN 的 `TickPlant / TickZombie` 已**移除所有内置阳光生产、植物射击、僵尸远程投弹逻辑**：只负责冷却递减与调用 MOD 绑定的 `Behaviour.OnTick / OnUpdate`；未绑定行为的形态/原型不执行任何游戏机制。公开上下文补充 `HasZombieInRow / HasPlantToLeft / FireProjectile` 等通用查询与动作。
- `add_all` 的专有机制全部在 AddAllMod.dll 内实现：`PrismShooterBehaviour`（120 tick 单发棱彩弹）、`GoldenBloomBehaviour`（每 1800 tick 产 50 阳光）、`SporeThrowerBehaviour`（每 240 tick 向本行左侧植物投掷腐蚀孢子）；LAWN 不知道这些数值/规则，仅调用行为基类虚方法。
- API 程序集保持纯契约/薄门面，不包含任何具体行为；`EliteFormsDemo` 在自己的程序集内实现 `AutoPlantFormBehaviour`（按形态数据驱动阳光/射击）与 `PeriodicProjectileBehaviour`（周期远程 Zombie 行为），孢子统领、百变星卉四形态、原版豌豆三形态均绑定示例自己的行为对象，不再依赖 LAWN 内建默认更新。

## 扩展 API 与官方工具 MOD（卡槽/关卡/调试/作弊开关）

### 无上限卡槽与 UI 分页
- `ModLayoutConfig.ExtraSeedSlots` 取消 6 槽上限，可设任意非负整数（`MaxExtraSeedSlots=int.MaxValue`，仅受进程内存限制）；`add_all` 的配置项「额外卡槽数」可循环 0~30（`config.json` 可写入更大值，MOD 会按值扩展选项）；回调实时调用 `ModContentRegistry.ResizeSeedBankForLayout(board)` 同步当前棋盘。
- `SeedBank` 真实扩容 `mSeedPackets`，并在槽位超过 9 时**分页显示**：每页 9 个原尺寸卡包，底栏绘制 `< 当前页/总页数 >`，触屏点击左右半区翻页（由 `Board.MouseDown` 消费，不会误种植）；`SeedPacket.mIndex` 保持全局索引，卡片拾取/冷却逻辑不变。
- 选卡界面：扩展槽位数超过可用植物种类时，不再要求选满不可能的唯一植物数；选完所有可用植物即可开始，`CloseSeedChooser` 会把剩余槽位自动填充为已选种子的重复包，确保新增槽位真正装填可玩。随机选卡同样受有效选择数限制，不会死循环。

### 关卡新增 API（ModLevelRegistry）
- `Lawn.Modding.ModLevelRegistry.Register(ModLevelDefinition)`：`Id/Name/Category/TemplateGameMode/OnReady`；`Category` = `MiniGame / IZombie / Vasebreaker`，`TemplateGameMode` 复用对应原版模式规则，棋盘 `StartLevel` 完成后回调 `OnReady(object board)` 注入自定义内容（阳光、植物、僵尸等）。
- 原版 `MiniGamesWidget` 已接入自定义关卡：原版解锁卡片之后追加自定义卡片；`SetEntryPageSize(category, n)` 可把对应原版选关入口配置为每页 n 张的翻页模式（`0` 保持原版横向滚动），绘制页码与上一页/下一页点击区，`GameSelector` 同步滚动区高度。
- 示例 MOD `Mods\Samples\ExtraLevels`（id `extra_levels`）：注册 3 个迷你游戏 + 2 个我是僵尸 + 2 个砸罐子自定义关卡，并把三类入口设为每页 6 张翻页；关卡定制全部在 MOD 内通过 `OnReady` + 公开 API 实现。

### 作弊调试 API / 作弊模式开关
- `ModDebugApi`：`IsCheatModeEnabled / SetCheatMode`（对应原版选项「作弊模式」`mPlayerInfo.mHasUsedCheatKeys`）、`GetCoins/SetCoins`、`GetSun/SetSun`、`SetSunCap/GetSunCap`（阳光上限，进程级、按调用 MOD Owner 记录、卸载/热重载自动恢复原版 9990；引擎缝在 `Board.AddSunMoney` 读取生效上限钳制，与调试 `SetSun` 的 99990 即时钳制相互独立）、`WinLevel`、`KillAllZombies`、`UnlockAllShopItems`、`CurrentBoard`。
- `ModMenuRegistry.RegisterItem(id,label,callback, scope, requiresCheatMode)` 与 `ModConfigRegistry.RegisterToggle/RegisterChoice(..., requiresCheatMode)` 增加可选开关：为 true 时按钮前缀显示 `(需作弊)`，执行/切换前校验作弊模式已勾选，否则拒绝并提示「需要先在原版选项中勾选作弊模式」。
- 官方调试 MOD `Mods\Official\Tools\cheatDebug`（id `cheat_debug`）：功能含开启作弊模式、一键通关、清空全场僵尸、金币拉满、解锁全部商店物品与迷你游戏/解谜入口；配置含无限金币、无限阳光（开启时持续保持，均要求作弊模式）。


## 最新开发者 API 与系统扩展

### add_all 官方开发者 API（纯契约）与 add_all_demo 示例内容
- `Mods\Official\API\addAll`（id `add_all`，`shared=true`，`AddAllMod.dll`）合并原 `elite_forms_api`；只含 `PvZ.Modding.AddAll` 命名空间下的纯 API：`EliteZombieApi`、`PlantFormApi`、`AddAllContentApi`（植物/子弹/僵尸定义与注册快捷门面、`PlantBehaviour/ZombieBehaviour/ProjectileBehaviour` 委托适配器、统一植物伤害与受伤事件包装）。API 内不含任何具体棱彩射手/金辉阳光花/孢子投手等内容或行为实现。
- `Mods\Samples\AddAllDemo`（id `add_all_demo`，依赖 `add_all`）承载原 add_all 的全部具体内容：棱彩射手、金辉阳光花、棱彩弹、腐蚀孢子、孢子投手僵尸、周期召唤/射击行为、额外卡槽配置、对局统计日志；全部通过公开 API 注册，不依赖其它 MOD 的私有实现。
- `Mods\Samples\EliteFormsDemo` 的 `dependencies` 与 ProjectReference 改为 `add_all`，使用 `PvZ.Modding.AddAll` API。
- 构建脚本与部署目录已移除旧的 `elite_forms_api`；原 `Mods\Official\eliteFormsApi` 源目录已删除。

### 统一植物受伤函数
- `Lawn.Modding.ModPlantDamageApi.Damage(object plant, int amount[, ModPlantDamageKind kind, object source, uint flags])`：所有植物受伤的统一入口。真实扣血后默认同步触发原版白色受击闪光（`mEatenFlashCountdown` + 加色层，持续 `HitFlashTicks=25` tick，所有植物类型生效），便于确认命中。需要静默伤害时可调用 `Damage(plant, amount, false)`，完整重载末尾也可传 `theShowHitEffect=false`；指定 `ModPlantDamageKind.StatusEffect` 的周期 DoT 默认不闪，可用 `Damage(plant, amount, kind, true)` 显式打开。公开事件 `PlantTakingDamage` 接收 `ModPlantDamageContext`（`Plant/Source/Kind/Amount/DamageFlags/ShowHitEffect/Before/After/Cancelled`），订阅者可改伤害、改标志、置 `ShowHitEffect=false` 关闭闪光或 `Cancel()`；调用方显式 false 时不可被事件重新打开；取消/归零伤害不闪。逐订阅者异常隔离。
- LAWN 内部所有 `mPlantHealth` 扣减（僵尸啃食两处、植物子弹命中、僵尸阵营自定义子弹、孢子/普通子弹、钢刺地雷自伤等）已全部改为走该函数，不再有绕过统一管线的直接扣血。
- AddAll API 还提供 `AddAllContentApi.DamagePlant`、`OnPlantTakingDamage`、`RemovePlantTakingDamageHandler` 快捷入口。

### 卡槽只读查询 API
- 新增 `Lawn.Modding.ModSeedBankApi`：通过 `GetBank(board)` 获取 `ModSeedBankInfo`（槽数/容量、分页、当前页范围、传送带/槽机模式、当前选中槽），通过 `GetSlots` / `GetVisibleSlots` / `GetSlot` / `TryGetSlot` 取得 `ModCardSlotInfo` 数组或单槽视图；支持 `FindSlotIndex`、`FindSlots`、`FindSlotIndexByContentId`。
- `ModCardSlotInfo` 提供 `IsEmpty`、原始/有效 `SeedType`（模仿者解析目标）、`ContentId`/`DisplayName`、入场形态 `EntryFormIndex`/`EffectiveEntryFormIndex`/`DisplayFormNumber`、`IsActive`/`IsRefreshing`/`IsCoolingDown`/`CooldownTicksRemaining`/`IsReady`/`CanPickUp`、`IsSelected`、`IsVisible`/`IsOnCurrentPage`、`TimesUsed`、位置尺寸等只读信息。全部方法无副作用、支持传 null 取当前棋盘，无卡槽栏安全返回空/无效；被鼠标持有的卡不会被误判为冷却。详见 [CARD_SLOT_API.md](../docs/CARD_SLOT_API.md)。

### 新植物射击系统向原版看齐
- `ModPlantContext.FireProjectileFromMouth(int projectileType)`：按植物视觉基线自动计算与原版 `Plant.Fire` 一致的嘴部/发射口绝对偏移（动态读取豌豆头动画 `GetPeaHeadOffset`，也覆盖卷心菜/西瓜/香蒲/玉米/仙人掌等）并播放原版射击动画；不再让 MOD 手写像素偏移。
- `Plant.GetModProjectileLaunchOffset`、`Plant.PlayModShootingAnimation` 与 `ModPlantContext.PlayShootAnimation` 提供底层通用能力；自定义植物 `TickPlant` 返回后仍先执行原版 `UpdateShooting` 递减并恢复 idle，保证射击动画完整播放。
- `add_all_demo` 的 PrismShooterBehaviour 与 `elite_forms` 的 AutoPlantFormBehaviour 已改用 `FireProjectileFromMouth`，子弹高度与嘴部一致并带动画。

### 作弊调试 MOD 新功能（cheat_debug）
- 菜单新增「一键通关冒险模式(获得银向日葵)」：设置首通状态（`mFinishedAdventure=1` 银向日葵阶段）、解锁小游戏/解谜/生存模式入口并保存档案。
- 菜单新增「一键通过全部小游戏模式」：将全部 `GAMEMODE_CHALLENGE_*` 模式挑战记录设为通关并解锁入口。
- 配置新增（均要求先勾选作弊模式）：`后台运行(失焦继续，手动暂停仍有效)`（`ModDebugApi.RunInBackground`/`PreventPause` 仅让窗口失去焦点时不自动暂停、继续更新与音乐；手动/菜单/显式 `Board.Pause(true)` 仍正常暂停且暂停时不推进逻辑）、`自动收集(阳光/金币)`（每逻辑帧调用 `CollectAllCoins`）、`关卡加速`（1x/2x/4x/8x/20x，`ModDebugApi.SpeedMultiplier` 驱动 LawnApp 逻辑帧倍速）。

### 冒险模式关卡新增与奖励植物
- `ModLevelCategory.Adventure`：`ModLevelDefinition.AdventureTemplateLevel`（1~50，以原版 QuickPlay 对应关卡运行，复用原版布局/波次/美术且不污染主线进度），`RewardPlantSeedType`（SeedType int，首次通关自动解锁并持久化；支持商店植物与基础植物奖励位）。
- `ModLevelRegistry.EnableAdventureEntry = true` 后，主线通关时原版冒险按钮依次进入未通关的自定义冒险关卡，全部完成后回退原版；也可用菜单项直接 `LaunchCustomLevel(id)`。通关进度写入 `Mods/custom_level_progress.txt`，奖励通过 `LawnApp.HasSeedType` 的奖励解锁检查生效。
- `extra_levels` 示例新增 2 个冒险关卡（寒冰试炼奖励寒冰射手、连发试炼奖励双发射手）及对应菜单直达入口。

## P0 开发者 API 简化落地（add_all v2.1 + add_all_kit）

- API 使用介绍：[ADD_ALL_API.md](../docs/ADD_ALL_API.md)。
- `add_all`（`shared=true`，v2.1.0）仍是纯 API；新增：`AddAll.Content / AddAll.Levels / AddAll.Scene` 统一入口、`PlantHandle/ProjectileHandle/ZombieHandle` 类型化句柄、`PlantBuilder/ProjectileBuilder/ZombieBuilder/FormBuilder` 流式构建器（支持字符串 Id 互引）、引擎公开 Id 解析/查询/状态/摘要、完整委托适配器（含 ref 回调）、`AddAllApi.Version/Capabilities/EnsureApi` 与 `[assembly: AddAllRequiresApi(2,1)]` 加载前预检。
- `Mods\Official\API\addAllKit`（`AddAllKit.dll`，独立非 shared 工具包，随使用它的内容 MOD 部署并热重载）：`AddAllKit.Log / Config / Storage / Lifecycle / Verify / Behaviors`。行为配方含 `PeriodicFire/SunProducer/Summoner/DamageCap/Deathrattle/PeriodicProjectile/Compose`；Storage 按 owner（可选按玩家）JSON 原子存储；Config 薄封装复用 `ModConfigRegistry`；Logger 自带轮转/异常隔离；Lifecycle 接入引擎 `ModCleanupRegistry`；Verify 校验自有内容定义/引用与 API 能力。
- 所有权/生命周期：`ModContext` 在 OnModLoaded/OnModUnloading 压入作用域；门面/工具包保持真实调用方归属；内容注册记录 `OwnerId`，跨 owner 同 Id 直接拒绝；热重载按 owner 清空行为/委托与配置/菜单/关卡注册并软停用内容，数字 Id 保留供同 Id 重载复用；配置持久化文件保留。
- 示例：`add_all_demo` 已迁移到构建器/配方/Kit（日志 `AddAllKit.Verify: PASS`）；`elite_forms` 依赖 add_all 并使用 API；`extra_levels` 迁移至 `AddAll.Levels` 并声明依赖 add_all；`Mods\Samples\AddAllP0SelfTest`（`p0_selftest`，order 30）每次加载/热重载执行 108 项 P0/P1/P2 契约断言且不留下常驻内容。
- 脚手架：`pwsh -File tools\New-Mod.ps1 -Id my_mod -Name "我的模组" -WithKit` 生成可编译最小工程（csproj / mod.json / 带版本声明与 Lifecycle 骨架的入口 + 工具包引用/部署）。
- 构建脚本 `tools\build_mod_samples.ps1` 会把消费者输出目录里的额外库（如 `AddAllKit.dll`）随 MOD 目录一起部署。

## P1/P2 扩展落地（add_all v2.2 + add_all_kit + 资源/UI 门面）

按设计文档 §10：`add_all` API v2.2.0 新增统一僵尸伤害 `ModZombieDamageApi.Damage/ZombieTakingDamage`、公开只读实体视图 `ModSceneApi/ModPlantView/ModZombieView/ModProjectileView`（含 ForEach 零列表遍历与受控动作）、形态查询与 `SetForm`、出怪注入 `ModSpawnApi.OnSpawning`（可改类型/行/波次或取消）、`ModAlmanacRegistry` + 原版植物/僵尸图鉴画廊自动收录活跃自定义内容并显示自定义标题/描述、状态效果定义与构建器（`ModStatusRegistry` / `AddAll.Content.Status(...)`）、子弹数据字段 `SplashRadius/SplashDamage/PierceCount/LifetimeTicks/StatusEffectId`、僵尸变形 `TransformZombie`、关卡自定义入口 `ModLevelRegistry.RegisterEntry` / `AddAll.Levels.RegisterCustomEntry`（自动生成 MOD 菜单功能项，可配置 LevelId 或 OnActivate 自定义行为/作用域/需作弊模式）。`extra_levels` 已示范「自定义入口：直接进入阳光洪流」。

`add_all_kit` 新增 `AddAllKit.ContentPacks.LoadFromString / LoadFromFile(path,dryRun)` 数据包加载器（白名单配方、完整校验、dry-run、异常回滚）。`schemaVersion: 2` 在 v1 的 `projectiles/plants/zombies` 基础上新增 `art[]`、`particles[]`、`sounds[]` 三个数组（**不含重动画**，v1 仍兼容）；`schemaVersion: 1` 与 v2 的原有字段完全兼容。字段、默认值、引用规则与 dry-run/回滚语义见 [ART_FX_AUDIO_API.md](../docs/ART_FX_AUDIO_API.md)「资源 JSON 与 addAll 内容包」。新增官方示例 MOD `Mods\Samples\ContentPackDemo`（`content_pack_demo`，数据文件 `content_pack.json`：1 子弹 / 2 植物 / 1 僵尸原型，为 v1 示例），实际 PC/Android 日志均 `PASS (projectiles=1, plants=2, zombies=1)`。

**P1 美术/特效/音频/重动画/UI 门面已落地：** `ModArtRegistry`/`ModDrawApi`、`ModParticleRegistry`/`ModParticleApi`、`ModEffects`、`ModSoundRegistry`/`ModAudioApi`、`ModMusicApi`、`ModReanimRegistry`/`ModReanimApi`（原生管线 MOD 重动画 + 独立 `art/reanim/*.json` 配方）、`ModUIApi`/`ModDialogApi`（叠加控件与叠加模态框）、`ModNativeDialogApi`（原版 `LawnDialog` 外观的原生模态对话框）、`WidgetManager.TouchDrag`（原生控件拖动接缝）及按归属卸载清理均可用；示例 `Mods/Samples/ArtFxDemo` 已接入构建部署脚本。注册期严格校验文件存在性、格式、尺寸与帧整除，运行期失败写入 `mods_log.txt` 并安全降级。图鉴独立资源仍属于后续文档范围。用法见 [ART_FX_AUDIO_API.md](../docs/ART_FX_AUDIO_API.md) 与 [ADD_ALL_API.md](../docs/ADD_ALL_API.md)；`p0_selftest`、`content_pack_demo` 等既有示例保持独立。

**动画轨道控制门面已落地：** `ModAnimTrackApi`（显隐、渲染组分层、图像覆写、单轨/整体色、播放/变速/循环控制、附件挂接/脱离）与定义级 `ModTrackRule`（`ModZombieArchetypeDefinition.TrackRules` / `ModPlantDefinition.TrackRules`，刷出/种植/变形/读档后重施加）；示例 `Mods/Samples/AnimTrackDemo` 仅保留 GitHub 源码。用法见 [ANIM_TRACK_API.md](../docs/ANIM_TRACK_API.md)。

### 美术 / 特效 / 音频 / 重动画 / 界面 API 一览

详细字段、语义、生命周期与 C# 示例以 [ART_FX_AUDIO_API.md](../docs/ART_FX_AUDIO_API.md) 为准：

| API | 用途 | 关键入口 / 成员 |
| --- | --- | --- |
| `ModArtRegistry` / `ModDrawApi` | 自有图集（`Mods/<id>/art/images/`）注册与覆盖层绘制 | `RegisterArt(ModArtDefinition)`、`UnregisterArt`、`GetArtById`；`FillRect`、`DrawImage`、`DrawText`、`PushTransform` 等 |
| `ModParticleRegistry` / `ModParticleApi` | 原生引擎粒子配方（`ModParticleDefinition`、`ModParticleEmitter` 曲线） | `RegisterParticle`、`SpawnParticle`、`KillParticle`、`IsParticleAlive` |
| `ModEffects` | 轻量软件粒子、拖尾（不依赖引擎纹理） | `RegisterParticleEffect`、`PlayParticleEffect`、`StartTrailEffect`、`StopEffect`、`IsEffectAlive` |
| `ModSoundRegistry` / `ModAudioApi` / `ModMusicApi` | 音效（`art/sounds/`）与带淡入淡出的音乐（`art/music/`） | `RegisterSound`、`Play`、`StopAll`、`IsPlaying`；`LoadMusic`、`PlayMusic`、`StopMusic`、`PauseMusic` |
| `ModReanimRegistry` / `ModReanimApi` | 原生管线 MOD 重动画：C# 或 JSON 定义、播放、查询、结束、轨道附着 | `RegisterReanim`、`RegisterReanimFromJson`、`LoadReanimFiles`；`AddReanimById`、`TryGetReanim`、`KillReanim`、`AttachReanimToTrackById` |
| `ModUIApi` / `ModDialogApi` | 叠加控件（按钮/输入框/列表）与叠加模态框；输入优先于原生控件 | `AddButton`、`AddTextInput`、`AddList`、`SetWidgetVisible`、`RemoveWidget`；`OpenDialog`、`CloseDialog`、`CloseAllByOwner` |
| `ModNativeDialogApi` | 原版 `LawnDialog` 外观的原生模态对话框（6 个保留槽位、严格 LIFO、可拖动） | `Open(ModNativeDialogSpec)`、`Close`、`CloseAllByOwner`、`IsOpen`、`OpenCount` |
| `WidgetManager.TouchDrag` | 原生控件统一的拖动入口：overlay 未消费的 `TouchMoved` 做一次屏幕→局部坐标转换后投递给按下控件 | 原生控件与可拖动原生对话框使用；叠加 `ModUIApi` 控件不经过它（overlay 仍优先） |
| `AddAllKit.ContentPacks` | 声明式内容包：v1 子弹/植物/僵尸；v2 另加 `art[]` / `particles[]` / `sounds[]`（不含重动画） | `LoadFromFile(path, dryRun)`、`LoadFromString(json, dryRun, sourceName)`、`ContentPackResult` |

## MOD 防具（头饰与手持）

引擎公开 `Lawn.Modding` 的防具 API：`ModArmorRegistry.RegisterArmor` / `UnregisterArmor` / `GetArmorById` 注册两槽（`ModArmorSlot.Head` / `Hand`）的 `ModArmorDefinition`（`Health`、`States` 档位、`Visual`、`Stealable`、`BreakParticleId` / `BreakSoundId`、`Behaviour`），`ModArmorApi.Equip` / `EquipToSlot` / `GetArmor` / `GetArmorHealth` / `GetArmorStateIndex` / `SetArmorHealth` / `RemoveArmor` / `TrySteal` / `IsStealable` 管理场上实例，`ModArmorEvents` 提供 `ArmorEquipped`、`ArmorAbsorbed`、`ArmorStateChanged`、`ArmorBroken` 四个静态事件与 `ModArmorBehaviour` 回调（`OnEquip` / `OnStateChange` / `OnSteal` / `OnBreak`）。僵尸原型可用 `ArmorHeadId` / `ArmorHandId` 声明默认防具，`SpawnZombie` / `SpawnZombieAt` / `TransformZombie` 自动挂装（只补空槽，已有实例与当前血量保留）；走 `Zombie.TakeDamage` 的伤害结算顺序为 flying → 原版盾 → MOD Hand → 原版盔 → MOD Head → 本体。防具随存档自动保存/读档（`ModSavePersistence` 段 v3 专用防具尾，v2 旧档可读），无需注册 Save 回调。v1 限制（磁铁偷取不生成独立飞行物精灵、破粒子/音效只按注册资源 id 解析、无新公开动画门面、不拦截直接调用 `TakeHelmDamage` / `TakeShieldDamage` 的旧代码等）、存档与设计文档 §4.7 的差异以及完整可复制用法见 [docs/MOD_ARMOR_API.md](../docs/MOD_ARMOR_API.md)；可运行示例见 [ArmorDemo](Samples/ArmorDemo/README.md)。

## MOD 自定义地图 / 场景（ModMapRegistry）

引擎公开 `Lawn.Modding.ModMapRegistry`：`Register(ModMapDefinition)` 注册可复用地图，声明 `Columns`(1–12)、`Rows`(1–8)、按行优先的 `Cells`（`Grass` / `Pool` / `Roof` / `Dirt` / `None`）、`Backdrop`（白天/黑夜/泳池/浓雾/屋顶/屋顶 Boss）、可选 `RowHeight`(0=自动，30~120 设计像素，7 行以上按可见高度与坡度峰值自适应)、`EntityScale`(0=自动按 `RowHeight/100`，0.4~1.5 可显式指定，让植物/僵尸/子弹等场上对象与格子等比缩放)、`Slope`(每格垂直偏移)、`IsSandbox`(设为 false 启用选卡与波次调度) 与可选 `OnReady`，另有 `GetRowHeight(id)` / `GetEntityScale(id)` 查询实际生效值。注册自动附带不进入普通列表的隐藏空白关卡，`Launch(id)` 即可从 MOD 菜单或代码进入；`GetMap` / `TryGetMap` / `GetMaps` / `TryGetAppliedMap` 查询，`Unregister` / `UnregisterByOwner` 及热重载按 owner 清理。可另配 `BackgroundArtId` + `BackgroundFrameIndex` 使用已注册 MOD 美术覆盖整幅原生场景背景，加载失败自动回退主题背景。混合水陆行与每格贴图也不自动处理；完整字段、限制、兼容建议见 [docs/MOD_MAP_API.md](../docs/MOD_MAP_API.md)。可运行示例：[CustomMapDemo](Samples/CustomMapDemo/README.md)（9×6 草坪泳池与 7×5 窄屋顶）。

## MOD 种子包（卡片）背景样式（ModSeedPacketStyleRegistry）

引擎公开 `Lawn.Modding.ModSeedPacketStyleRegistry`：`Register(ModSeedPacketStyle)` 为 `SeedPacket.DrawSmallSeedPacket` 的标准小种子包注册自定义背景，用 `ArtId` + `FrameIndex` 指定图集美术，或用 `Draw` 在受限 `ModSeedPacketCanvas`（`FillRect` / `DrawRect` / `DrawArt`）上自绘。样式按 `Priority` 降序、同优先级后注册优先，可用 `SeedTypes`（原始 `PacketType`，Imitater 用 `SEED_IMITATER`）与 `Match(ModSeedPacketContext)` 筛选；上下文提供 `IsPurpleCard`、`IsImitater`、`IsUpgrade`、`IsCustomPlant`、`VisualSeedType`、`Grayness` 等。仅替换卡片本体背景，原生费用条、冷却/灰化遮罩、Imitater 绿色叠层和输入不受影响；成功后引擎叠加缓存植物头像，缺失/异常回退原生卡面。`ResolveStyle` / `CreateContext` / `GetStyle` / `TryGetStyle` / `GetStyles` / `Unregister`，热重载按 owner 清理。完整说明与边界见 [docs/MOD_SEED_PACKET_STYLE_API.md](../docs/MOD_SEED_PACKET_STYLE_API.md)；可运行示例：[SeedPacketStyleDemo](Samples/SeedPacketStyleDemo/README.md)（晴空图集普通卡、紫卡自绘与向日葵鎏金卡面）。

## 卡槽数值覆盖（ModSeedPacketStatsRegistry）

引擎公开 `Lawn.Modding.ModSeedPacketStatsRegistry`（与背景样式注册表同目录同约定）：`Register(ModSeedPacketStatsOverride)` 按卡种覆盖卡槽数值——`SunCost`（阳光费用，0=免费卡）、`CooldownRefreshTime`（使用后卡牌冷却）、`InitialRefreshTime`（开局冷却，0=开局即用），三项至少填一项、为 null 的项保持原版；冷却单位与 `Plant.GetRefreshTime` 返回值的引擎充能计数一致（原版参考：豌豆/向日葵 750，坚果/土豆雷/魅惑菇/高坚果 3000，樱桃/寒冰菇/毁灭/辣椒 5000）。覆盖在 `Plant.GetCost` / `Plant.GetRefreshTime` / `SeedPacket.SetPacketType` 入口全局生效（卡槽费用条、购买校验 `Board.GetCurrentPlantCost`、选卡界面都读覆盖值，优先于原版全部特殊分支）；Imitater 跟随被模仿卡种的覆盖，支持自定义植物种子值；同卡种多条注册按 `Priority` 降序、同优先级后注册胜出，仅胜出条目生效（null 字段不跨条目合并）。`TryGetSunCost` / `TryGetCooldownRefreshTime` / `TryGetInitialRefreshTime` / `GetEffectiveSunCost` / `GetEffectiveRefreshTime` / `GetOverride` / `GetOverrides` / `Unregister` / `UnregisterByOwner` 查询与清理，`HasAny` 供原版缝热路径短路；未注册时行为与原版完全等价，热重载按 owner 自动清理。完整字段、生效点与自检说明见 [docs/MOD_SEED_PACKET_STYLE_API.md](../docs/MOD_SEED_PACKET_STYLE_API.md) 的「卡槽数值覆盖 API」章节。

## 植物属性覆盖 / 交互豁免 / 植物变身 / 原版机制改造 / 原版植物生成（ModPlantStatsRegistry / ModPlantInteractionRegistry / ModPlantTransformRegistry / ModVanillaMechanicsRegistry / SpawnVanillaPlant）

引擎公开多组植物侧 API，全部与卡槽数值注册表同约定（owner 作用域、`owner:local` Id 归一化、`Priority` 降序且同优先级后注册胜出、仅胜出条目生效、热重载按 owner 自动清理、`HasAny` 短路原版热路径，未注册时行为与原版完全等价）：

- **植物属性覆盖 `Lawn.Modding.ModPlantStatsRegistry`**：`Register(ModPlantStatsOverride)` 按卡种覆盖——`Health`（血量，最大血量同步同值）、`LaunchRate`（生产/攻击间隔，与 `PlantDefinition.mLaunchRate` 同基准，100≈1 秒）、`SunCoinType` / `SunCoinTypes` + `SunCoinWeights` + `SunDropCount`（生产币种与每次掉落个数，缺省 1；单币种或候选列表逐颗加权随机，均为除 `COIN_NONE` 外任意 `CoinType`，含阳光币、金币、植物卡片/种子包、礼物等；未设置币种时该卡种生产覆盖不生效）、`FirstProductionIntervalMin/Max`（首轮产出倒计时）、`ProductionIntervalMin/Max`（后续产出间隔）、`VolleyShots`（动画驱动多发植物每次齐射弹丸数，当前接入机枪射手）、`ExtraShotAtLaunchCounter`（额外发射时机：`0` 关闭、`>0` 在对应 `mLaunchCounter` 追加一次同目标射击，未设置沿用原版）。血量/间隔/首轮倒计时缝在 `Plant.PlantInitialize` 末尾（最大血量同步前，优先于 Big Time 翻倍等原版全部特殊分支）；生产缝在 `Plant.UpdateProductionPlant`（整个基础掉落链替换为候选币种逐颗随机 × 个数，产出后按后续间隔重置倒计时；`BonusSunDrops` 追加与 Big Time 附加仍叠加其上）；齐射缝在 `Plant.UpdateShooting` 机枪分支（4 发沿用原版 tick，其他发数在 18~98 间均匀分布）；额外发射缝在 `Plant.UpdateShooter`（命中覆盖时替换原版猫尾草 50 / 双发·裂荚 25 时机）。植物血量/间隔随植物存档序列化：覆盖在生成时生效，读档恢复存档值。Imitater 按生效 `mSeedType` 匹配，自定义植物种子值同样支持。查询与清理：`TryGetHealth` / `ApplyInitProductionCounter` / `ApplyPostProductionCounter` / `TryGetSunDropPlan` / `ShouldFireVolleyShot` / `TryGetExtraShotCounter` / `GetEffectiveOverride` / `GetOverride` / `GetOverrides` / `Unregister` / `UnregisterByOwner`。
- **植物交互豁免 `Lawn.Modding.ModPlantInteractionRegistry`**：`ModGridZombieInteraction`（格位物品）是"选择性启用"语义，而已种植物默认参与全部原版交互，故本注册表采用相反的"豁免掩码"语义：`Register(ModPlantInteractionOverride)` 按卡种注册要忽略的交互——`VehicleCrush`（冰车/雪橇/投石车车辆碾压）、`GargantuarSmash`（巨人/红眼砸毁）、`CatapultTarget`（投石车篮球索敌）、`BossFireCrush`（Boss 火球行碾压）。缝：`Zombie.SquishAllInSquare`（统一碾压入口，豁免植物被跳过且不计入 `mPlantsEaten`）与 `Zombie.FindCatapultTarget`（豁免列不成为篮球目标）；未映射的攻击类型+僵尸类型组合保持原版行为。典型用途：高坚果注册 `VehicleCrush | CatapultTarget` → 无视冰车/雪橇碾压与投石车篮球。
- **植物变身 `Lawn.Modding.ModPlantTransformRegistry`**：`Register(ModPlantTransformOverride)` 按卡种注册"残血阈值 → 变身目标"规则（`SeedType` 源卡种、`TransformToSeedType` 目标卡种、`HealthThreshold` 阈值须 >0）。缝在统一伤害管道 `ModPlantDamageApi.Apply` 扣血之后：游戏内全部掉血（啃食/子弹/DoT/特殊伤害）都走该管道，实际血量落入 `(0, 阈值]` 即变身——写 `mSeedType` + 重置 `STATE_NOTREADY`，引擎每 tick 分派下一 tick 起原生跑目标卡种状态机（如倭瓜完整碾压序列），MOD 零序列代码；变身后卡种已改变、天然一次性，秒杀类交互（不扣血）不触发。规则可定制：`ShouldTransform` 自定义谓词替代阈值条件（每次掉血评估，如只响应大伤害）、`OnTransform` 自定义回调在默认动作前执行（`ctx.Cancel` 否决 / `ctx.TargetSeedType` 覆盖目标 / `ctx.ResetToNotReady` 关闭状态重置 / 读血量快照 / 经 object 门面换外观；异常隔离）。因 `Lawn.Plant` 为 internal（外部 MOD 读不到血量/卡种），检测与变身必须在引擎缝内完成。变身不改主体 reanim（目标动画轨道缺失时 `PlayBodyReanim` 安全回退默认层），外观变化另用 `ModEntityAnimationApi`。典型用途：高坚果阈值 300 → `SEED_SQUASH`。
- **原版机制类改造 `Lawn.Modding.ModVanillaMechanicsRegistry`**（单文件集中定义九组互相独立的缝，均与上述注册表同约定）：
  - **巨人砸击 `ModGargantuarSmashRegistry`**：`Register(ModGargantuarSmashOverride)` 按卡种把巨人/红眼的砸击从"一击秒杀"改为"伤害结算"——`SeedType` 目标卡种、`SmashDamage`（必填非负，替代秒杀的每击伤害）、`ReflectDamage`（可选，每次砸击反伤巨人血量）、`TransformOnLethalSeedType`（可选，致命一击不死亡而是变身为此卡种、血量保持变身前正值）。缝在 `Zombie.UpdateZombieGargantuar` 的 `PHASE_GARGANTUAR_SMASHING` 分支：注册后巨人按 `ReflectDamage` 反伤、植物按 `SmashDamage` 经 `ModPlantDamageApi` 扣血（掉血≤0 由 `Plant.Update` 原生 `Die`），致命且配置变身则写 `mSeedType` + 重置 `STATE_NOTREADY`；未注册卡种沿用原版分支（地刺王尖刺 `SpikeRockTakeDamage` / 其余 `SquishAllInSquare` 秒杀）。"致命一击"判定用注册时的原始 `SmashDamage` 与植物当前血量比较（不预扣状态减伤）。典型用途：地刺王 `SmashDamage=1800 / ReflectDamage=20`（16200÷1800=9 击，与原版 450÷50=9 击同节奏）；高坚果 `SmashDamage=1800 / ReflectDamage=20 / TransformOnLethalSeedType=SEED_SQUASH`（硬吃 4 击后第 5 击致命变倭瓜，修复原版"砸死不触发倭瓜"bug）。
  - **磁力菇选目标 `ModMagnetTargetRegistry`**：`Register(ModMagnetTargetOverride)` 注册头盔屏蔽位掩码 `ExcludeHelmTypeMask`（必填 >0，`1 << (int)HelmType` 的按位或；多条注册按位取并集、不做同卡种单胜出仲裁）。缝在 `Plant.UpdateMagnetShroom` 的选目标循环：佩戴被屏蔽头盔的僵尸整体不进入候选（磁力菇转而锁定次近可吸目标，不会"空吸"）。仅影响磁力菇（`SEED_MAGNETSHROOM`），金磁铁（`UpdateGoldMagnetShroom`）不受影响。典型用途：屏蔽 `HELMTYPE_FOOTBALL` → 磁力菇吸不走大爷（橄榄球僵尸）的头盔。
  - **大嘴花吞噬 `ModChomperRegistry`**：`Register(ModChomperOverride)` 按卡种改造大嘴花的吞噬规则——`SeedType` 目标卡种、`BiteInsteadOfSwallowZombieTypes`（可选，`ZombieType` 枚举值数组，"啃咬而不吞噬"的僵尸集合；`null` 沿用原版 `{巨人, 红眼巨人, 僵王}`）、`DigestionCountdown`（可选，消化倒计时初值，100≈1 秒；`null` 沿用原版 4000）。缝在 `Plant.UpdateChomper`：吞噬规则处命中集合→啃咬（`TakeDamage(40)` 不吞噬）、未命中→吞噬；消化处 `STATE_CHOMPER_DIGESTING` 的 `mStateCountdown` 初值取覆盖值。三态语义：定义集合→按集合判定（僵尸不在集合也不会误回退原版）、集合为 `null`→沿用原版集合、未注册→原版。典型用途：`{巨人, 红眼巨人, 橄榄球}` → 大爷改啃咬 40/次、僵王改为可吞；`DigestionCountdown=2500` → 消化 25 秒。
  - **阳光菇成长产量 `ModSunShroomRegistry`**：`Register(ModSunShroomOverride)` 按卡种改造阳光菇的成长时间与状态相关产量——`SeedType` 目标卡种、`GrowthCountdown`（可选，幼苗期成长倒计时初值，100≈1 秒；`null` 沿用原版 12000=120 秒）、`SmallSunCoinType` / `BigSunCoinType`（可选，幼苗期 / 成熟期阳光币种 `CoinType` 枚举值；`null` 分别沿用原版 `COIN_SMALLSUN`=15 / `COIN_SUN`=25）。缝在两处：① `Plant` 初始化阳光菇分支的成长倒计时（`STATE_SUNSHROOM_SMALL` 的 `mStateCountdown`）；② `Plant.UpdateProductionPlant` 的阳光菇掉落分支按当前状态选币种。某状态未设币种覆盖时该状态回退原版（不会误改）。典型用途：`GrowthCountdown=9000`（成长 90 秒）+ 幼苗 `COIN_SUN`（25）/ 成熟 `COIN_LARGESUN`（50）。
  - **火爆辣椒冰爆 `ModJalapenoRegistry`**：`Register(ModJalapenoOverride)` 按卡种把火爆辣椒从"灰烬即死"改为"伤害结算 + 幸存者冰冻"——`SeedType` 目标卡种、`Damage`（必填非负，替代原版"低于 1800 血即死、否则扣 1800"的每击伤害，沿用原版火爆辣椒灰烬伤害通道 `TakeDamage(18U)` 标志）、`FreezeTicks`（可选，伤害后仍存活的僵尸被冰冻的时长，100≈1 秒；`null` 或 `<=0` 表示不冰冻）。缝在 `Plant.BurnRow`（火爆辣椒专属）：循环外查询一次配置（`HasAny` 短路热路径），命中行僵尸改走"伤害结算 → 幸存者冰冻"，未注册卡种沿用原版 `RemoveColdEffects()` + `ApplyBurn()` 灰烬即死；冰冻复用原版僵尸冰冻镜像状态 `ModStatusRegistry.ZombieFreezeStatusId`（不重造冰冻轮子）。典型用途：`Damage=1000 / FreezeTicks=700` → 对本行僵尸造成 1000 伤害、幸存者冰冻 7 秒（比寒冰菇长）。注："灰烬判定"（无视防具）属全局防具机制，另行批次处理。
  - **玉米投手黄油冰冻 `ModKernelPultRegistry`**：`Register(ModKernelPultOverride)` 全局配置（黄油投射物 `PROJECTILE_BUTTER` 唯一由玉米投手产生，故不区分卡种）——`FreezeTicks`（必填 > 0，黄油命中后僵尸被冰冻的时长，100≈1 秒，替代原版黄油眩晕 `mButteredCounter=400`）。缝在 `Projectile.DoImpact` 的 `PROJECTILE_BUTTER` 分支：循环外经 `HasAny` 短路热路径，命中僵尸改走"冰冻并减速"——施加原版僵尸冰冻镜像状态 `ModStatusRegistry.ApplyStatus(zombie, ZombieFreezeStatusId, FreezeTicks, 1, this)`（设冰冻定身 `mIceTrapCounter` 并附带减速 `mChilledCounter`，不重造冰冻轮子），未注册时沿用原版 `theZombie.ApplyButter()` 眩晕。典型用途：`FreezeTicks=400`（占位，与原版黄油眩晕时长一致，待校准）。注：冰冻镜像命中经原版 `HitIceTrap` 附带少量冰霜伤害（与火爆辣椒冰爆一致）；"随防具机制改变攻击优先判定防具"属全局防具机制，另行批次处理。
  - **土豆地雷出土爆炸 `ModPotatoMineRegistry`**：`Register(ModPotatoMineOverride)` 按卡种改造土豆地雷的出土时间与爆炸范围——`SeedType` 目标卡种、`EmergeCountdown`（可选，出土/arming 倒计时初值，100≈1 秒；`null` 沿用原版 1500=15 秒）、`ExplosionRadius`（可选，爆炸半径像素，取代原版 `KillAllZombiesInRadius` 的 60；`null` 沿用原版 60）、`ExplosionRowRange`（可选，爆炸波及的上下行数，0=仅本行；`null` 沿用原版 0）。缝在两处：① `Plant` 初始化土豆地雷分支的出土倒计时（`STATE_NOTREADY` 的 `mStateCountdown`）经 `TryGetEmergeCountdown` 选值；② `Plant.DoSpecial` 的爆炸 `KillAllZombiesInRadius` 经 `TryGetExplosionConfig` 取半径/行范围。某字段未设时该项回退原版（不会误改）。典型用途：`EmergeCountdown=1000 / ExplosionRadius=115 / ExplosionRowRange=1` → 出土 10 秒、爆炸半径与樱桃炸弹相同（115≈1.5 格）并波及相邻行。注："灰烬判定（炸掉梯子）/ 防具优先判定"属全局防具机制，另行批次处理。
  - **胆小菇躲藏无视 `ModScaredyShroomRegistry`**：`Register(ModScaredyShroomOverride)` 按卡种把胆小菇从"躲藏后仍会被啃"改为"躲藏后僵尸无视"——`SeedType` 目标卡种、`HideStatusId`（必填非空，躲藏期间施加给该植物的状态 Id，须已注册且携带 `ModStatusDefinition.IgnoredByZombieTargeting = true`）。缝在 `Plant.UpdateScaredyShroom` 的躲藏状态机：进入躲藏（`STATE_READY`→`LOWERING`）时对该植物施加此状态、离开躲藏（`RAISING`→`READY`）时移除；僵尸索敌缝（`Zombie.CanTargetPlant`）查到 `IgnoredByZombieTargeting` 标志即跳过此植物（不啃食、不碾压，径直走过）。未注册卡种沿用原版（躲藏仍会被啃）。典型用途：胆小菇 `HideStatusId=my_mod:scaredy_hide_ignore`（配套注册一个 `IgnoredByZombieTargeting=true` 的植物状态）→ 躲起来后僵尸径直走过不啃食。
  - **植物攻距 `ModPlantAttackRangeRegistry`**：`Register(ModPlantAttackRangeOverride)` 按卡种改造植物的前方攻击范围（索敌距离）——`SeedType` 目标卡种、`ForwardWidth`（可选，前方攻击宽度像素，覆盖 `GetPlantAttackRect` 返回矩形的宽度、保留原版 `mX`/`mY`/`mHeight`；`null` 沿用原版宽度；1 格 = 80 像素）。缝在 `Plant.GetPlantAttackRect` 公共包装器：先算原版矩形（`GetVanillaPlantAttackRect`），再按注册覆盖宽度；索敌缝 `FindTargetZombie` / `FindSquashTarget` 以 `GetRectOverlap(攻击矩形, 僵尸矩形)` 判定命中，加宽后植物可攻击更前方的僵尸；范围伤害缝（大喷菇/忧郁菇/地刺的 `DoRowAreaDamage`）同样读取该矩形并保留原版同行判定，因此扩宽到整行即"大喷菇整行穿透"。未注册卡种沿用原版矩形。典型用途：大嘴花 `ForwardWidth=200` → 前方 2.5 格（原版宽 40 像素 = 0.5 格），可吞食/啃咬前方 2.5 格内的僵尸；大喷菇 `ForwardWidth=900` → 正前方整行（棋盘宽 800 像素）。
  - **火炬树桩转换 `ModTorchwoodConversionRegistry`**：`Register(ModTorchwoodConversionOverride)` 按来源弹种注册经过火炬树桩时的转换——`FromProjectileType` → `ToProjectileType`（如 `PEA→SNOWPEA`、`SNOWPEA→ICEFIRE`），`ChillBypassArmorZombieTypes`（仅目标为 `PROJECTILE_ICEFIRE` 时可设）配置冰火豌豆可穿透完好防具减速的僵尸类型。缝在 `Projectile.PeaAboutToHitTorchwood`（仅拦截有规则的弹种）、`Plant.UpdateTorchwood`（命中规则则 `Projectile.ModConvertAtTorchwood`，同火炬 `mHitTorchwoodGridX` 去重，可链式多次转换）与 `Zombie.TakeShieldDamage`/`TakeHelmDamage`（冰火 bit6 + 例外表才可穿透防具减速；扶梯/三爷不在表内仍被挡）。冰火豌豆 `PROJECTILE_ICEFIRE` 为 40 伤害 + 减速、单目标直线弹，视觉复用火焰豌豆 reanim。未注册时保持原版。
  - **原版子弹调优 `ModProjectileTuningRegistry`**：`Register(ModProjectileTuningOverride)` 对原版 `ProjectileType` 做数据化改造——`ProjectileType` 目标弹种、`RequiredMotionType`（可选，按 `ProjectileMotion` 精确匹配，精确优先于通配）、`Damage` 伤害覆盖、`StraightenAfterAgeTicks`/`StraightenSpeedX`（`MOTION_STAR` 星形弹道变轨：约 2 格后改水平正前方并锁行）、`FrameDamagePerTick`/`FrameDamageTotal`/`FrameDamageMaxTargets`/`RetargetAfterTarget`（帧伤附着：每 tick 扣血、总预算、最多目标数、目标提前死亡后直行或重新追踪）。缝在 `Projectile.DoImpact`（伤害覆盖 / 帧伤附着）、`Projectile.UpdateNormalMotion`（星形变轨）、`Projectile.UpdateMotion`（帧伤每 tick 结算；预算耗尽/目标数达上限/目标消失都不销毁，解除附着后继续飞行至越界）。**全弹种越界剔除**统一在 `Projectile.Update` 末尾：每弹每 tick 一次轻量比较（右界生成时缓存），左右越界+非抛物线 Y 越过 0/600 即销毁；抛物线保留合法高空弧线安全边界（-1200/900）。典型用途：杨桃 40 伤害 + 48 tick 后改直线；仙人掌 `MOTION_STRAIGHT` 帧伤 1/64/3 目标；香蒲 `MOTION_HOMING` 帧伤 1/64/2 目标 + 再追踪。未注册时原版行为完全等价。
- **原版植物生成 `ModContentRegistry.SpawnVanillaPlantAt / SpawnVanillaPlant`**（镜像 `SpawnVanillaZombieAt`）：在指定行/列生成原版植物，走 `Board.AddPlant` 语义（经过 `ModHooks.AddPlant` 可取消前缀、播放种植效果、计入挑战/成就统计）；不扣阳光、不校验格位占用与水域/花盆规则——与僵尸侧同宽松语义，调用方应自行校验棋盘规则；种子类型须在 `SEED_PEASHOOTER..NUM_SEED_TYPES-1` 范围内，棋盘为空或种子类型非法返回 null，行/列夹取到活动范围。

字段明细、原版缝位置、映射表与自检说明见 [docs/MOD_PLANT_API.md](../docs/MOD_PLANT_API.md)。

僵尸侧属性覆盖另有 `Lawn.Modding.ModZombieStatsRegistry`（植物侧 `ModPlantStatsRegistry` 的镜像，同约定）：`Register(ModZombieStatsOverride)` 按僵尸类型覆盖初始化时的本体 / 头盔 / 盾牌 / 飞行物血量（`BodyHealth` / `HelmHealth` / `ShieldHealth` / `FlyingHealth` 至少一项，各自最大血量同步为同值）。缝在 `Zombie` 构造初始化末尾（`mBodyMaxHealth` 同步前、LittleTrouble 血量缩放后），优先于原版全部特殊分支；未注册时 `HasAny` 短路。典型用途：大爷（橄榄球）头盔 2800、舞王本体 1350、二爷（报纸）报纸 1200 + 本体 720。字段明细、原版缝与自检见 [docs/MOD_ZOMBIE_API.md](../docs/MOD_ZOMBIE_API.md)。

僵尸魅惑强化另有 `Lawn.Modding.ModZombieCharmRegistry`（按 `ZombieType` 分桶、特化优先于全局，同约定）：`Register(ModZombieCharmOverride)` 配置僵尸被魅惑（`Zombie.StartMindControlled`）瞬间的效果——`HealToFull`（回满本体与现存防具池）、`BodyHealthBonus` / `HelmHealthBonus` / `ShieldHealthBonus` / `FlyingHealthBonus`（本体与各现存血池分别加血）、`ClearChill`（解除减速，不清冰冻）、`ScaleMultiplier`（体型倍率）；`ZombieType=-1` 为全局条目、`>=0` 为特化条目。缝在 `StartMindControlled` 开头（舞王/伴舞早退前，重复魅惑不叠加）。典型用途：回满 + 各血池 +200 + 清减速 + 体型 ×1.3。字段明细、原版缝与自检见 [docs/MOD_ZOMBIE_API.md](../docs/MOD_ZOMBIE_API.md)。

僵尸掉落另有 `Lawn.Modding.ModZombieSunDropRegistry`（全局机制、单一胜出，与属性覆盖同约定）：`Register(ModZombieSunDropOverride)` 配置僵尸真实战斗死亡时掉落金币的基础概率（`DropChancePercent`，0~100 必填）、币种（`SunCoinType` 可选，缺省 `COIN_SUN`，除 `COIN_NONE` 外任意 `CoinType`，含植物卡片/种子包）与掉落模式（`DropAllSunSizes=true` 时掉落大中小三个阳光各一个）、冒险世界门槛（`MinAdventureWorld`，`> 0` 时仅冒险模式且关卡世界号（引擎口径 `(mLevel-1)/10+1`）`>=` 此值才掉落，`<= 0` 默认不门槛）。缝在 `Zombie.DieNoLoot` 末尾，门控 `giveAchievements` 且非 UI/过场波次（复用原版击杀计数门控），命中则按概率在僵尸位置 `Board.AddCoin`（`DropAllSunSizes=true` 时大中小各一枚阳光，否则 `SunCoinType` 单枚；走原版掉落通道，收取/存档/上限沿用原版）；未注册时 `HasAny` 短路（不触达随机流，原版行为完全等价）。多条注册仅优先级最高（同优先级后注册）者生效。典型用途：从冒险一周目 2-1 起（`MinAdventureWorld = 2`），所有僵尸按概率掉落大中小各一个阳光（共 150，占位 15%）。字段明细、原版缝与自检见 [docs/MOD_ZOMBIE_API.md](../docs/MOD_ZOMBIE_API.md)。

阳光数值另有 `Lawn.Modding.ModSunValueRegistry`（按币种分桶，与属性覆盖同约定）：`Register(ModSunValueOverride)` 覆盖一枚阳光币对应的阳光值——`CoinType` 目标币种（必填，仅 `COIN_SUN` / `COIN_SMALLSUN` / `COIN_LARGESUN` 三种阳光币种，其余币种注册即校验抛异常）、`Value` 覆盖后的阳光值（`> 0` 必填）。引擎两缝同源查询、未注册时 `HasAny` 短路回退原版（中25/小15/大50）：`Coin.GetSunValue`（阳光结算，Board/Challenge 收集入账）与 `ModNativeWorldApi.SunValue`（可收集物折算只读估算）。按币种分桶、同币种仅优先级最高（同优先级后注册）者生效；卸载按 owner 自动清理。原版掉落/生产通道（`Board.AddCoin` 等）不受影响，本注册表只改「一枚阳光币值多少阳光」，不改变掉落/生产行为本身。典型用途：小阳光 25 / 中阳光 50 / 大阳光 75。字段明细与自检见源码 `Modding/Board/Entities/ModPlantFeatureRegistries.cs` 与 `Modding/SelfTests/ModPlantFeatureSelfTests.cs`（headless 20 断言：注册校验 / 归属归一化 / 按币种分桶胜出 / 优先级仲裁 / 同优后注册胜 / 非阳光币种未命中 / 同实例换 Id / 注销与 owner 清理）。

报纸暴怒无敌另有 `Lawn.Modding.ModNewspaperRageRegistry`（按僵尸类型分桶，与属性覆盖同约定）：`Register(ModNewspaperRageOverride)` 配置报纸僵尸破报后无敌窗口的时长（`InvincibleTicks`，逻辑 tick，`> 0` 必填）。引擎三处缝均按僵尸类型查询、未注册时 `HasAny` 短路：`Zombie.DropShield` 报纸分支进入暴怒（`PHASE_NEWSPAPER_MADDENING`）时启动计时（瞬态字段 `mModNewspaperRageTicks`、不存档）、`Zombie.UpdatePlaying` 每逻辑 tick 递减（硬控冰冻 / 冰 Trap / 黄油眩晕期间暂停，被硬控则永远无敌）、`Zombie.TakeDamage` 在窗口内免疫一切伤害；大嘴花吞食 / 小推车碾压走 `DieWithLoot` 不经 `TakeDamage` 天然穿透，破报那一击的超额伤害仍正常结算（无敌计时在 `DropShield` 内、位于 `TakeDamage` 顶部免疫检查之后才置位）。逻辑 tick 换算约 100 tick/秒（100 逻辑帧 / 60 绘制帧）。典型用途：二爷破报后无敌 1.61 秒（占位 161 tick）、暴怒后速度 4×/伤害 2×。可选倍率字段 `SpeedMultiplier` / `DamageMultiplier`（null=不修改、保持原版）另接两处缝：`Zombie.PickRandomSpeed` 阅读期捕获阅读步速、暴怒相位按 倍率 × 阅读步速 重写 `mVelX`（未捕获阅读步速则安全降级为原版暴怒速度）；`Zombie.EatPlant` 暴怒相位（`PHASE_NEWSPAPER_MAD`）啃咬伤害 × `DamageMultiplier`。可选脆弱本体字段 `FragileBodyHealth` / `RecoveredBodyHealth`另接两处缝：`Zombie.DropShield` 破报时本体高于脆弱值则置为脆弱值并写瞬态标志 `mModNewspaperFragile`（不存档）；`Zombie.TakeDamage` 脆弱窗口内单击 ≤ 脆弱值先将本体硬化为硬化值再正常结算、单击 > 脆弱值经原版管线直接结算（秒杀；占位解读"先硬化后扣除"）；无敌窗口先经 `TakeDamage` 早退拦截伤害、脆弱标志跨无敌窗口持续；大嘴花 / 小推车走 `DieWithLoot` 不受影响。字段明细、原版缝与自检见 [docs/MOD_ZOMBIE_API.md](../docs/MOD_ZOMBIE_API.md)。

僵尸穿甲另有 `Lawn.Modding.ModZombiePierceRegistry`（按僵尸类型分桶，与属性覆盖同约定）：`Register(ModZombiePierceOverride)` 配置瞬间伤害阈值（`ThresholdDamage`，`> 0` 必填）——盾与盔同时在场、经正常护甲路由（护盾在场且未被 bit0 绕过）的瞬间伤害大于阈值时，盔连带打掉（`Zombie.TakeDamage` 盔血量清零后 `DropHelm`、盔不吸收伤害），溢出经原版管线直入本体（跳过 `TakeHelmDamage`）。缝在 MOD Hand 拆分与原版盔块之间；铁门已破（仅余盔）不触发（"连带打掉"绑定铁门在场，占位待校准）；未注册时 `HasAny` 短路（原版行为完全等价）。防具优先判定已由 `ModArmorPriorityRegistry` 全局实现（见下段），本 quirk 基于现行顺序吸收管线、在该全局机制下仍为例外。典型用途：三爷（桶钢门，`ZOMBIE_DOOR`+铁门+铁桶）阈值 1100——引擎本体 270，一键秒杀阈值 = 阈值 + 本体 = 1370（占位待校准）。字段明细、原版缝与自检见 [docs/MOD_ZOMBIE_API.md](../docs/MOD_ZOMBIE_API.md)。

防具优先判定另有 `Lawn.Modding.ModArmorPriorityRegistry`（全局机制、单一胜出，与属性覆盖同约定）：`Register(ModArmorPriorityOverride)` 提供两个 示例偏差开关——`BlockChillThroughIntactArmor`（被完好防具吸收的冰系伤害不对本体施加减速，缝 `Zombie.TakeHelmDamage`；盾原本无减速缝，黄油/辣椒冰爆/寒冰菇例外走直接状态路径不受影响）、`ArmorBlocksAshInstantKill`（灰烬/爆炸不再绕防具即死，改走伤害管线顺序吸收，缝 `Zombie.ApplyBurn` / `Board.KillAllZombiesInRadius`（theBurn=false）/ `Plant.BurnRow`（辣椒冰爆）；巨人/BOSS 本体 >= 1800 仍走原版 18U 早退路径）。引擎 `Zombie.TakeDamage` 既有顺序（飞→盾→Hand→盔→Head→本体）已符合二类 > 一类且顺序吸收在位，本注册表不改伤害顺序。未注册时 `HasAny` 短路（原版行为完全等价）。典型用途：`armor_priority`（完好防具阻减速 + 灰烬顺序吸收）；冰火豌豆<二爷>例外仍植物侧阻塞、僵尸攻击侧植物无防具槽（照录）。字段明细、原版缝与自检见 [docs/MOD_ZOMBIE_API.md](../docs/MOD_ZOMBIE_API.md)。

坟墓模式另有 `Lawn.Modding.ModGraveModeRegistry`（全局机制、单一胜出，与属性覆盖同约定）：`Register(ModGraveModeOverride)` 提供三个开关——`Enabled`（总开关，关闭时长墓与钻墓均不生效）、`GrowGraves`（第一面旗帜波后每小波长一个墓碑）、`RiseGraves`（每旗帜波场上每个长成墓碑各钻出一个僵尸），默认均 `true`。缝均在 `Board.SpawnZombieWave` 末尾：①旗波钻墓——`IsRiseEnabled() && IsFlagWave && ModGraveRiseAppliesToStage()` 时压制原版终波钻墓计数器（避免同一批墓碑重复钻出），`ModSpawnGraveModeRisers()` 遍历场上已长成墓碑各以 `ModPickGraveModeRiserType()` 生成普僵/路障/铁桶并 `RiseFromGrave`（沿用原版允许表与一周目解锁门控；墓碑钻后不销毁、可再钻）；关卡例外——泳池场景（含迷雾）与小游戏"植物僵尸"（`WAR_AND_PEAS`/`_2`）墓碑不钻僵尸。②小波长墓——`IsGrowEnabled() && 非旗波 && 本关已生成至少一面旗帜波`（`IsFlagWave` 为 `GetNumWavesPerFlag` 纯函数、现算不存档），`ModGrowOneGraveStone()` 于右侧5列随机选格 `CanAddGraveStoneAt` → `AddAGraveStone`；水里/左4列/占用格不长，上限（草坪/屋顶 25、泳池 20）由格位占用自然约束——长满即停、吞噬后复长；仅一波旗关卡自然不长（"一周目 1-7 首现"为关卡数据自然结果）。③珊瑚三人组/空降三人组每旗波——`IsRiseEnabled() && IsFlagWave && (StageHasRoof() || StageHasPool())` 时额外置 `mRiseFromGraveCounter = 210`，2 秒后由原版 `SpawnZombiesFromGraves` 在泳池/迷雾走 `SpawnZombiesFromPool`、屋顶走 `SpawnZombiesFromSky`（原版冻结抑制与允许表选型保留；屋顶同时墓碑钻出+空降）。`MasterEnabled` 静态总开关为"可以使用指令关闭"入口（占位；关闭后三人组回退仅终波）。未注册时 `HasAny` 短路（原版行为完全等价）。典型用途：`grave_mode`（三开关全 true）。字段明细、原版缝与自检见 [docs/LEVEL_SPAWN_API.md](../docs/LEVEL_SPAWN_API.md) §12。

锤僵尸模式另有 `Lawn.Modding.ModWhackAZombieRegistry`（全局机制、单一胜出，与属性覆盖同约定）：`Register(ModWhackAZombieOverride)` 提供两个开关——`OpeningWaitTicks`、`MinRiseGraves`，另有 `Enabled` 总开关（默认 `true`，关闭时两缝均回退原版）。关卡范围由引擎 `IsWhackAZombieLevel` 判定天然覆盖；墓碑钻后不销毁、可跨事件重复钻出，钻出类型沿用原版事件级概率表。未注册时 `HasAny` 短路（原版行为完全等价）。典型用途：`whack_a_zombie`（使用默认值）。字段明细、原版缝与自检见 [docs/LEVEL_SPAWN_API.md](../docs/LEVEL_SPAWN_API.md) §13。

出怪时序/无限制出怪另有 `Lawn.Modding.ModSpawnTimingRegistry`（全局机制、单一胜出，与属性覆盖同约定）：`Register(ModSpawnTimingOverride)` 提供三个开关——`OpeningDelayTicks`、`AllowAllWavesFromStart`（取消波次门槛 / **梦幻开局**：不设置部分僵尸的最小允许出现波次，`mFirstAllowedWave` 首波限制含生存无尽曲线折减不再阻选怪；缝 `Board.PickZombieType` 双分支 + `ModWaveApi` 统一选怪 minWave 构建）、`UnlimitedBudget`（无限制出怪/允许超支：预算上限不阻选怪、直接入选、预算转负即本波结束；缝 `Board.PickZombieType` + `ModWaveApi.TryPlanConfiguredWave` 成本检查，槽位上限与 INVALID break 双保险），另有 `Enabled` 总开关（默认 `true`，关闭时三缝均回退原版）。 例外天然满足：雪橇区/排山倒海/跳跳舞会/空袭等待由 `Challenge.StartLevel` 覆盖、教学关 2 与生存轮间分支不动、锤僵尸约 20 秒由 ModWhackAZombieRegistry 覆盖；出怪倍数 4× 由 ModLevelRegistry.RegisterPointMultipliers 完成。未注册时 `HasAny` 短路（原版行为完全等价）。典型用途：`spawn_timing`（使用默认值）。"出怪种类随机"沿用原版加权随机池。字段明细、原版缝与自检见 [docs/LEVEL_SPAWN_API.md](../docs/LEVEL_SPAWN_API.md) §14。

三叶草增强另有 `Lawn.Modding.ModBloverRegistry`（全局机制、单一胜出，与属性覆盖同约定）：`Register(ModBloverOverride)` 配置三叶草（`SEED_BLOVER`）使用时在原版效果（吹走气球僵尸 / 清雾 / 音效）之外追加的效果——`ScreenDamage` 全屏伤害、`FogBlownTicks` 迷雾吹散时长、`SlowTicks` 减速时长（必填 `> 0`，1000 = 原版豌豆冰冻时长，速度 ×0.4）、`RemoveConeHats` 吹断路障（交通锥）帽子、`BlowAwayRules` / `SlowRules` 规则列表（元素 `ModBloverZombieRule`：`ZombieType` 必填有效枚举值、`Phases` null/空 = 任意相位、`WhenBouncing` 追加 `IsBouncingPogo()` 条件、`LinkedSlowZombieType >= 0` 命中时联动减速该类型全部僵尸——舞王↔伴舞）。缝在 `Plant.DoSpecial` `SEED_BLOVER` 分支、原版 `BlowAwayFliers`（气球吹走/迷雾 4000/音效照旧）之后，`HasAny` 短路；吹走置 `mBlowingAway`（原版机制：每帧 +30 像素、x>850 `DieWithLoot`）、减速走 `Zombie.ApplyChill(int ticks)`（`mChilledCounter` 机制、`CanBeChilled` 门控——出土/隧道中等状态自然排除）。注册时深拷贝快照，注册后改原定义不影响已生效配置。多条注册仅优先级最高（同优先级后注册）者生效。典型用途：全屏 50 伤害 + 吹帽 + 迷雾 60s + 吹走（跳跳/撑杆跳起/海豚骑士/雪橇滑行/巨人扔出的小鬼）+ 减速（10 类特殊状态，伴舞联动舞王）。字段明细、原版缝与自检见 [docs/MOD_PLANT_API.md](../docs/MOD_PLANT_API.md) §5.10。

## 精英出怪编排（elite_waves）

独立官方玩法 MOD `Mods/Official/Tools/elite_waves`（id `elite_waves`）只消费其他 MOD 已注册的僵尸原型，提供两种精英出怪系统：系统1 在关卡开始时一次性预编排整关每波精英：精英写入出怪槽位，并调用宿主中立槽位规划扩展 `ModWavePlanExtensions`（如 Magic 预抽法术可在此申报额外消耗与槽位附件；扩展额外消耗与精英共同竞争同一预算，可能挤掉后续候选精英；均按每波原版僵尸点数预算/倍率/公式，可弃置余额、可无限制超支；不再 WaveStarted 临时选怪或按行贪心转化，实际出怪与预定槽位一致），系统2 按 1/N 概率对全部出怪来源判定并按 1/精英点数权重抽选基础原型一致的精英；我是僵尸完全排除。允许池由 `Mods/elite_waves/config.json` 按冒险关号 / GameMode / 自定义关卡 id 配置，内容 MOD 也可在代码中调用 `EliteWavesApi.RegisterAllowed / RegisterRule / RegisterDefaultAllowed` 直接为自己的精英声明出怪关卡（Owner 隔离、热重载自动清理）；**自定义关卡还可在 `ModLevelDefinition.AllowedEliteIds` 或 `ModLevelRegistry.RegisterAllowedElites(levelId, ...)` 声明本关自己的精英白名单（替换精英自身规则/config/default，空列表=本关禁精英，`ClearAllowedElites` 恢复普通规则；`AddAll.Levels` 同步提供门面）**；任意 MOD 还可用 `ModLevelSpawnApi.SetZombieTypes / SetEliteTypes` 按关卡键覆盖普通出怪类型与精英允许池（最高优先级、Priority 与同优先级后注册胜出、可跨 MOD 修改自定义关卡、Owner 卸载自动清理），详见 [LEVEL_SPAWN_API.md](../docs/LEVEL_SPAWN_API.md)；MOD 菜单可切换系统、预算倍率（默认 1/3）、随机概率（默认 1/5）与无限制开关；默认配置与完整说明见 [ELITE_WAVES.md](../docs/ELITE_WAVES.md)。新增只读引擎 API：`ModWaveApi.GetNumWaves / GetWaveZombiePoints / GetWaveZombiePlan` 与 `ModSceneQuery.GameMode`；预算在 `Board.PickZombieWaves` 规划时持久化，旧存档按同一公式懒重算。

## MOD 自定义数据存档（ModSaveApi）

引擎公开 `Lawn.Modding.ModSaveApi`：Board 与全部实体（Zombie/Plant/Projectile/Coin 及非 GameObject 的 LawnMower/GridItem）可按 owner/key/value(string) 写入自定义数据，游戏在原版存档点把追加的 MOD 数据段自动写入存档，读档时按实体持久化 id 自动还原并触发 `ModEvents.LevelLoaded`。写入/删除/清空严格 owner 隔离，读取与枚举全开放（任何 MOD 可读任意 owner）；单值≤64KB、单 owner 单载体≤256KB、单存档段≤1MB，超限/坏段/异常只记日志不影响原版存档；旧档兼容，原版字段与实体布局零改动。系统内置条目同时修复 Zombie 4 个 mMod* 字段与 Plant 4 个 mMod* 字段（精英原型/射击状态/植物形态与计时器）读档丢失，且读档后修复 `nextId`；卸载清内存保留存档数据，池化实体回收清空。使用方法与边界见 [MOD_SAVE_API.md](../docs/MOD_SAVE_API.md)；`elite_waves` 系统1已接入，让本波待转化队列与五行点数随存档恢复。

## 植物多形态切换体系

引擎统一提供 Form/Carrier/Scope/Trigger 语言：官方只内置三种——点击已种下的植物（原行为）、关卡外选卡界面长按卡牌选择带入形态、关卡内长按卡槽选择该槽下一次种下的入场形态（植物放下后不能再长按切换）；自动条件（生命/连击/阳光/波次/相邻等）不内置，第三方通过 `ModPlantFormSwitch.RequestSwitch / TrySwitchToNext` 自定义 triggerId 调用。选卡 EntryForm 经 SeedBank/SeedPacket 扩展格式持久化且种下时单向初始化为植物当前形态，运行时切换不回写卡槽；详见 [PLANT_FORM_SWITCHING.md](../docs/PLANT_FORM_SWITCHING.md)。

### 通用 FormPool 与精英系统1动态怪

- 多形态新增 `ModPlantFormPoolDefinition` 与 `ModContentRegistry.RegisterPlantFormPool`：`LoadoutForms` 限定选卡主形态池，`SeedBankChildren` 将每个主形态映射到关卡内卡槽可选的次形态池，`ClickGroups` 定义各次形态的点击分支循环组；未配置仍为旧版全形态扁平循环。详见 [PLANT_FORM_SWITCHING.md](../docs/PLANT_FORM_SWITCHING.md)。
- 精英出怪系统1仅处理 `SpawnZombieWave` 按关卡初始 `mZombiesInWave` 计划直接出场的僵尸；关卡中动态出现的未预定僵尸（召唤、墓碑、空投、额外生成等）自动改用系统2随机规则，不消耗系统1待转化队列与行点数；新增 `ModWaveApi.IsPredeterminedWaveSpawn` 查询标记。
- 非实战展示僵尸识别已入 MOD API：`ModWaveApi.IsNonGameplayZombie`（`mFromWave=-2` 关卡预览 / `-3` UI 展示，不含 `-1` 调试刷怪），另有 `GetZombieFromWave` / `IsCutscenePreviewZombie` / `IsUiDisplayZombie` 与 `ModZombieEventArgs`/`ModZombieView`/`ModZombieContext.IsNonGameplayZombie` 便捷属性。`elite_waves` 有意保留预览怪的系统2精英转化以展示精英外观（不消耗系统1队列/预算），但不触发 `PostSpawnHooks`；玩法型监听（自动施法/亡语/能量/击杀统计）应先用该 API 过滤，避免预览清场 `DieNoLoot` 时误触发。详见 `docs/LEVEL_SPAWN_API.md` 第 7 节。
- 生成僵尸三态精英策略：`ModZombieElitePolicy`（`MayBeElite=0`/`MustBeElite=1`/`MustNotBeElite=2`）已贯通 `Board.AddZombieInRow`、`ModSpawnApi.OnSpawning` 事件参数、`ModContentRegistry.SpawnZombie/SpawnZombieAt/SpawnVanillaZombieAt/SpawnVanillaZombie`、`ModLevelFlowContext.SpawnZombie` 与 `ModBehaviours` 上下文生成 API；`elite_waves` 对 `MustBeElite` 忽略 1/N 强制抽选匹配精英（无可用则告警保持普通），对 `MustNotBeElite` 跳过转化并丢弃系统1对应待转化队列项，`MayBeElite` 保持原行为。详见 `docs/LEVEL_SPAWN_API.md` 第 8 节与 `docs/ELITE_WAVES.md`。

## 联机示例 MOD（PvP / ZvZ / 合作）

官方联机示例位于 `Mods/Official/Multiplayer/`，只使用宿主公开的联机 SDK，不修改宿主规则代码：

- **PvpDemo（`mp_pvp_demo`）**：模式 `mp_pvp_demo:pvp_plants`，植物对植物 PvP（红/蓝两队植物玩家 + 观战，独立阳光与基地耐久，命令 `deploy`/`strike`/`ping`）。主菜单 MOD 菜单提供「创建房间（TCP 27015）/ 加入房间（127.0.0.1:27015）/ 离开 / 开关棋盘 HUD」。
- **ZvzDemo（`mp_zvz_demo`）**：模式 `mp_zvz_demo:zvz_zombies`，僵尸对僵尸 ZvZ（玩家默认即僵尸方，独立脑子与墓碑耐久，命令 `spawn`/`rush`/`ping`）。TCP 端口 27016；同样提供创建/加入/离开/开关 HUD。
- **CoopDemo（`mp_coop_demo`）**：2–4 名玩家共同操作同一局真实 PvZ 关卡（p1–p4 + 观战），提供两种模式：`mp_coop_demo:coop_board`（**房主权威**）与 `mp_coop_demo:coop_board_lockstep`（**棋盘确定性锁步**）。两者共用统一命令流（房主与客户端点击均被捕获为 `plant`/`shovel`/`collect` 语义命令，棋盘层失败回执 `command_result`/`mode_rejected`）、压缩原生棋盘快照（Deflate + Base64，`b2z:`）、`presence` 队友指针/手持卡、30 秒断线重连（`AutoReconnect`）、局域网自动发现（UDP 45231）与地址/端口设置面板（`mp_coop_demo.json`）。`coop_board` 用 `HostAuthoritative` 周期广播快照、客户端镜像冻结；`coop_board_lockstep` 用 `BoardLockstep`：开局/重连/中途加入/失配时才用快照，其余时间各端以同一随机种子按 tick 本地推进真实 Board 并执行同一命令流，每 25 tick 校验状态哈希，分歧自动快照重同步，支持对局中中途加入空闲玩家槽位（`AllowMidGameJoin`）。TCP 端口 27017。详见 `docs/MULTIPLAYER_API.md` 第 11、12、13 节。
- 真实 Board 合作的操作流程：所有玩家先进入同一关卡（如冒险 1-1，完成选卡并开始草坪）→ 房主「MOD 菜单 → 植物防御（Coop）→ 创建房间（房主权威）」或「联机合作·锁步：创建房间」→ 队友点对应“加入房间”（可先点“局域网房间列表”选房主流，或点“设置房间地址”填 IP/端口）→ 房主“开始对局”。客户端看到的不是 HUD 小游戏，而是原版真实关卡；房主与队友的点击都经统一命令流。房主权威模式不支持中途加入；锁步模式支持对局中从空闲玩家槽位加入。暂不覆盖玉米加农炮等特殊工具。
- **PvP / ZvZ** 仍保留棋盘内 **HUD**（`ModEvents.SubscribeUIDraw` + `ModDrawApi`，仅客户端表现、不进模拟哈希）：本机/远端玩家名字、队伍颜色、资源/基地、行动卡牌与费用、简化战场实体标记、Ready/暂停/观战/结果面板；HUD 右上角提供 **× 关闭按钮**，关闭后可从 MOD 菜单重新开启；开关只影响绘制，不影响模拟/结果。
- PvP/ZvZ 双开两个游戏进程即可体验完整链路（握手→大厅→自动准备→开局→命令同步→结算→HUD 结果）；可用 `tools/mp_probe.ps1` 运行双进程 TCP 探针与 PvP/ZvZ Loopback 示例验证（产物 `artifacts/mp_probe_*.txt`、`artifacts/mp_examples.txt`）。真实 Board Coop 由 `artifacts/board_probe_coop.py` 双进程 GUI 自动化验证（证据 `artifacts/boardtest/`、`mp_coop_board.log`）。
- **无头主机/客户端（MP-21）**：`--mp-headless-host`（默认占用观战槽作为专用主机，不占玩家槽）与 `--mp-headless-client`（自动 Ready、`--auto=cell:deploy|enemy:strike|enemy:rush|ping`）可在无窗口模式下由 1 个主机 + 2 个客户端完成对局；`tools/mp_headless.ps1` 一键启动并比对三端结果/哈希；`tools/package_headless_host.ps1` 生成可独立运行的 `artifacts/headless-host/` 目录与 zip。详见 [docs/MULTIPLAYER_API.md](../docs/MULTIPLAYER_API.md)。
- 框架与 API 文档见 [docs/MULTIPLAYER_API.md](../docs/MULTIPLAYER_API.md)。
