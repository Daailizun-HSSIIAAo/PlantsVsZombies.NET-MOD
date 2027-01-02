# Mod 系统 API 概览

本文只列出公开 API 及用途，不介绍具体调用方式。除特别说明外，类型均位于 `Lawn.Modding` 命名空间；数据定义、事件参数、句柄和枚举等配套类型不单独展开。

## 核心与运行支撑（Core）

| API | 功能 |
|---|---|
| `ModLoader` / `ModInfo` / `ModLoadResult` | MOD 发现、依赖加载、卸载、加载结果与诊断信息 |
| `ModContext` / `ModOwner` | 当前 MOD 身份与归属上下文，供注册、回调和资源隔离识别来源 |
| `ModEvents` | 宿主生命周期、逻辑帧、UI 绘制、键盘等全局事件总线 |
| `ModProfileEvents` | 原版玩家档案加载、保存、切换等生命周期事件 |
| `ModHotReloader` | 已加载 MOD 的热重载与失败恢复；`HotRestart` 一次性卸载全部非 shared MOD 并按磁盘当前配置重载（管理器应用后调用；shared 契约变更返回需完整重启，见 `CheckSharedHotRestartBlocker`） |
| `ModConfigRegistry` | MOD 在配置面板中声明配置项（开关、选择、数值等） |
| `ModServiceRegistry` | 面向跨 MOD 协作的服务契约注册、发现与优先级选择 |
| `ModBehaviorGraphApi` | 共享行为图服务门面（`IModBehaviorGraphService`）：校验并执行行为图 JSON；当前提供方为 magic_edition，示例消费者见 `Mods/Samples/GraphServiceDemo`。详见 [MOD_BEHAVIOR_GRAPH_API.md](MOD_BEHAVIOR_GRAPH_API.md) |
| `ModOwnedRuntimeSettings` | 按 Owner 隔离的运行时设置快照，随卸载清理 |
| `ModHooks` | 原版关键方法的前置/后置 Hook 及参数改写入口 |
| `ModDynamicHooks` | 动态通用 Hook 桥接与调用参数访问 |
| `ModKeyMap` | 平台按键名与原版 `KeyCode` 的映射 |
| `ModLayoutConfig` | MOD 可声明的少量布局扩展参数（如额外卡槽数） |

## 模组生态（打包、数据层、管理器、存档指纹）

完整说明（清单字段、`content.json` 表结构、覆盖合并、CLI、管理器/档案、存档指纹与迁移）见 [MOD_ECOSYSTEM_GUIDE.md](MOD_ECOSYSTEM_GUIDE.md)。

| API | 功能 |
|---|---|
| `ModApiVersionPolicy` / `ModManifestSchema` | `apiVersion` 主/次版本兼容规则与错误信息；清单模式 `schemaVersion`、已知字段、JSON 深度/文件数/体积/PNG 尺寸上限 |
| `ModContentHasher` / `ModPackageValidator` / `ModPackager` | 内容哈希（排除 `contentHash`/`enabled`/`order`）、目录/ZIP dry-run 校验（路径安全、重复、大小、JSON 深度、PNG、依赖版本、清单字段、内容表）与打包 |
| `ModPackageCli` | 命令行：`--mod-init <data\|resource\|code>`、`--mod-pack`、`--mod-validate`、`--mod-manager <list\|import\|uninstall\|enable\|disable\|move-up\|move-down\|apply\|profile-*>` |
| `ModDataContentLoader` / `ModTextRegistry` | 宿主级 `content.json` 声明式内容表（植物/子弹/僵尸/种子/地图/关卡/表现/资源/文本）→ 既有注册器；跨命名空间覆盖合并（对象合并、`null` 删除、列表/标量替换、后加载者胜）、字段白名单/范围/引用校验与整 MOD 回滚；`Mods/<id>/assets` 声明资源、locale 与文本覆盖规则 |
| `ModDataContentLoader.ValidateDocumentJson` | 内容文档 dry-run 校验（无注册副作用） |
| `ModSaveContentFingerprint` | 存档内容指纹：协议/游戏版本/基础内容版本 + 玩法相关 MOD（代码或含玩法定义的数据 MOD；纯资源/表现 MOD 排除）的有序 `id/version/digest/kind`；读写校验、差异明细与旧档兼容 |
| `ModManagerService` / `ModManagerUI` | 游戏内 MOD 管理器：`Mods/Import` 导入 ZIP、同 ID 更新、卸载、启停、上移/下移、应用（磁盘写盘后由 `ModHotReloader.HotRestart` 热重启生效；shared 契约变更提示完整重启）、多玩家档案（`Mods/.manager/mod_profiles.json`）、待应用队列 `pending.json`（失败保留可重试）、按 ID+哈希共享归档 `archives/`、无引用归档清理、加载失败 `[Error]` 详情 |
| `ModEcosystemSelfTest` | `--mod-verify` 内置自检（非公开 API） |

## 棋盘操作（Board）

### 世界与原生交互（Board/World）

| API | 功能 |
|---|---|
| `ModSceneQuery` | 当前棋盘、阳光、波次、游戏模式等轻量只读状态 |
| `ModSceneApi` | 植物/僵尸/子弹的只读视图与受控动作（伤害、治疗、状态、移除等） |
| `ModZombieApi` | 僵尸语义操作：Owner 叠加行走锁定、啃咬倍率、停止进食、刷新动画、撑杆额外翻越充能、原生 helm 外观/数值、静默多 tick 行切换会话、立即安全换行、轨道位置与主体/行走动画；`ModSceneApi.TryGetZombieView` 可把事件参数 `object` 转为类型化视图。详见 [MOD_ZOMBIE_API.md](MOD_ZOMBIE_API.md) |
| `ModNativeWorldApi` | 原版世界门面：设计像素与格位换算、墓碑/坑洞等障碍、原版金币/格位物品/小推车识别与移除 |
| `ModDebugApi` | 作弊标志、阳光、清怪、解锁等调试状态访问 |
| `ModMapRegistry` | 自定义地图注册、地形/行列/背景元数据及原版关卡地图替换 |
| `ModMapSlopeApi` | 读取地图坡度、单格垂直偏移及几何信息 |
| `ModGridApi` | 在棋盘格/行上注册和读写自定义布尔或整数属性 |
| `ModGridItemApi` | 注册自定义格位物品（机关、墓碑、装饰等）及行为回调 |
| `ModCoinApi` | 注册自定义金币/阳光类投射物及运动、收集、自绘行为 |

### 关卡与出怪编排（Board/Level、Board/Spawn）

| API | 功能 |
|---|---|
| `ModLevelRegistry` | 注册冒险/独立关卡、关卡元数据、预览规则与入口 |
| `ModLevelEventApi` | 关卡流程与实体事件：开局、胜负、关卡对象、僵尸/植物/子弹/阳光/金币等 |
| `ModLevelFlowApi` | 关卡流程上下文及流程结算辅助入口 |
| `ModLevelFeatureApi` | 为棋盘挂接带回调的关卡功能组件 |
| `ModLevelTraitsApi` | 声明原版胜负、小推车等关卡特性和行为覆盖 |
| `ModWaveApi` | 波次计划、逐波僵尸/精英列表、点数与总数覆盖 |
| `EliteWavesApi` | 声明精英原型可在哪些关卡/模式出现的允许池贡献 |
| `ModLevelSpawnApi` | 按关卡覆盖普通僵尸类型与精英允许表 |
| `ModGraveModeRegistry` | 坟墓模式：旗波后长墓碑、每旗波墓碑钻僵尸 |
| `ModWhackAZombieRegistry` | 锤僵尸模式：开局等待 + 每钻墓事件最少两墓碑 |
| `ModSpawnTimingRegistry` | 出怪时序/无限制出怪：2秒开局 + 门槛豁免 + 允许超支 |
| `ModSpawnApi` | 僵尸创建前注入：修改类型、行、来源或取消生成 |
| `ModGridSpawnApi` | 按自定义格子属性行配置允许/禁止哪些僵尸出怪 |
| `ModPoolSpawnApi` | 配置原版/自定义原型是否可走水路或仅限泳池行 |
| `ModVanillaZombieSummonApi` | 扩展的僵尸召唤选项：候选精英原型、权重、精英概率 |

### 实体、战斗与存档（Board/Entities、Combat、Persistence）

| API | 功能 |
|---|---|
| `ModZombieBehaviour` / `ModPlantBehaviour` / `ModProjectileBehaviour` | 自定义实体行为基类及其上下文 |
| `ModProjectileTrajectory` | 自定义子弹轨迹/运动行为基类 |
| `ModVanillaObjectApi` | 给原版植物、僵尸、子弹绑定行为对象或注册行为优先级 |
| `ModPlantFormPoolDefinition` 等 | 植物多形态池与形态切换行为定义/结果类型 |
| `ModArmorRegistry` / `ModArmorApi` | 自定义防具定义、槽位、状态、伤害流程、损坏事件及查询/施加 API |
| `ModStatusRegistry` / `ModStatusEvents` | 通用持续状态注册、叠层、周期结算、目标过滤与状态变化事件；`ModStatusDefinition.Polarity` 显式区分 `Neutral / Buff / Debuff`。原版植物冰冻/黄油与僵尸冰冻减速/黄油/冰封（`pvz:core.*`）为内置 Debuff，僵尸原生效果以真实原版计数器为镜像，不重复结算或写入 MOD 存档段。另提供索敌/无视标志位 `BlocksPlantTargeting` / `BlocksZombieTargeting`（无法索敌）与 `IgnoredByZombieTargeting` / `IgnoredByPlantTargeting`（被索敌无视），分别缝在植物/僵尸索敌入口（详见 `PLANT_STATUS_API.md`） |
| `ModZombieDamageApi` | 僵尸受伤前置拦截/修正 |
| `ModPlantDamageApi` | 植物受伤前置拦截/修正 |
| `ModPlantCharmApi` | 宿主原生植物魅惑：`Charm / Restore / IsCharmed`；永久倒戈到僵尸阵营、紫色染色、全部植物动画水平镜像，并随原版棋盘存档保存。魅惑植物停止辅助能力并攻击普通植物，僵尸无视并穿过，玩家不可铲除。射手/投手使用反向真实弹道；食人花复用咬合/咀嚼/消化/吞咽状态，窝瓜复用观察/蓄力跃起/下落/尘土时序，玉米加农炮复用装填/发射状态并发射真实玉米炮弹；一次性植物沿用原版引信、爆炸粒子与音效。其余生产/支援/无对应目标的植物作为被动敌方承伤 |
| `ModGridItemCombatApi` / `CombatTarget` | 原生 `GridItem` 与 `ModGridItem` 统一战斗元数据：`Faction`（Neutral/Plant/Zombie）、`Destructible`、`TargetableByPlants`、`TargetableByZombies`、`BlocksZombieMovement`、`BlocksPlantProjectiles`、`BlocksZombieProjectiles`、`Health/MaxHealth`，每实例元数据随 MOD 存档 v5 持久化。`CombatTarget` 把僵尸、植物、原生及自定义格位物品统一为阵营/有效矩形/生命/受击入口，双向投射物阻断、植物无僵尸兜底索敌、原版火球/西瓜跨类型溅射均走该适配；状态效果仅作用于有状态语义的实体，不施加于物品。植物方实体土壁阻挡普通步行僵尸并承受原版帧伤，越障/碾压单位直接越过。 |
| `ModSaveApi` | 棋盘与实体的 MOD 自定义持久化键值数据 |
| `ModSaveEvents` | 棋盘存档/读档流程事件及数据迁入观察 |

### 模拟服务（Board/Simulation）

| API | 功能 |
|---|---|
| `ModRng` | 棋盘级确定性随机流：按 board + owner + streamId 稳定派生，支持 `NextInt / NextFloat / NextBool / Chance / Shuffle` 与状态存取；跨棋盘/流/owner 隔离，随存档恢复并支持热重载续接 |
| `ModScheduler` | 棋盘逻辑 tick 调度：`After / Every / Cancel / RemoveByOwner`；匿名任务不跨存档，具名任务以 taskId + 剩余 ticks 持久化，读档/热重载后重新注册同名任务即可延续；异常隔离、Owner 自动清理 |
| `ModState` | 结构化棋盘状态注册/存取：`Register<T> / Get / Set / TryGet / Remove / Reset`；每棋盘独立实例、Owner 隔离、自动随存读档保存恢复，支持版本迁移、异常回退与热重载重新注册恢复。详见 [MOD_SIMULATION_API.md](MOD_SIMULATION_API.md) |

### 棋盘表现（Board/Visuals）

| API | 功能 |
|---|---|
| `ModAnimTrackApi` | 运行时查询/播放/显隐/截断实体的重动画轨道、调速、换图、改色、变换与附件控制 |
| `ModEntityAnimationApi` | 运行时替换主体重动画、挂接附加动画、重套层与颜色/偏移设置 |
| `ModVisualBoundsApi` | 查询宿主原版动画/实体的视觉边界与脚底位置 |
| `ModWorldRenderOrderApi` | 按棋盘世界 z 顺序注册自定义绘制回调 |
| `ModWorldRenderLayer` | 棋盘渲染层刻度常量 |

## 内容与资源注册（Content）

| API | 功能 |
|---|---|
| `ModContentRegistry` | 自定义植物、僵尸/精英原型、植物形态、子弹等核心内容定义与注册 |
| `ModEmptyType` | “零原版基线”空类型哨兵，完全由自定义外观/行为接管 |
| `ModAlmanacRegistry` | 自定义植物/僵尸的图鉴标题、描述覆盖或可见性 |
| `ModArtRegistry` | 文件化 MOD 美术图片注册与访问 |
| `ModFontRegistry` | MOD 字体（TTF/OTF、XNB 等）注册与覆盖 |
| `ModParticleRegistry` / `ModParticleApi` | 基于轨道关键帧的自定义原生粒子定义与运行时实例控制 |
| `ModSoundRegistry` / `ModAudioApi` | MOD 音效注册、播放与实例控制 |
| `ModMusicApi` | 短循环 MOD 音乐段、音量、循环与淡入淡出 |
| `ModReanimRegistry` / `ModReanimApi` | 自定义重动画注册（JSON/XNB/原始 reanim 等）、实例查询与生命周期 |
| `ModSeedPacketStyleRegistry` / `ModSeedPacketStyle` | 种子包背景样式、上下文、头像自定义规则及绘制画布 |
| `ModOfficialSeedPacketStyles` | 官方内置种子包背景主题常量 |

## UI 与呈现（UI、Rendering）

| API | 功能 |
|---|---|
| `ModUIApi` / `ModUITheme` / `ModPanel` | MOD 面板、主题、控件增删、可见性、输入、焦点与键位基础框架 |
| `ModUIWidgets` / `ModUIBuilder` | 按钮、列表、数据表、进度条、滑块、下拉、分段控件、折叠/滚动容器及链式构建、补间动画 |
| `ModDialogApi` | 通用 MOD 弹窗/对话框打开与关闭管理 |
| `ModUIPopupMenu`（`ModUIApi` 弹出菜单入口） | 自定义弹出菜单、勾选/单选/快捷键项；`ModPopupMenuStyle` 可为每个弹窗独立配置纯色或图片背景、圆角、描边、标题/正文/悬停/禁用文字颜色、勾选框配色，以及投影/光晕的颜色、扩散、浓度与偏移。背景图支持序列帧、颜色/透明度调制，以及拉伸铺满、等比适应、原始尺寸居中、平铺四种适配模式 |
| `ModNativeDialogApi` | 调用原版风格原生对话框与按钮 |
| `ModTextInputApi` / `ModClipboard` | MOD 文本框输入、IME/软键盘支持与剪贴板访问 |
| `ModMenuRegistry` | MOD 功能面板条目与子页面注册（由 modMenu 面板消费） |
| `ModBoardMenuApi` | Board 内功能菜单：入口位于释放法术按钮位置，支持 Action/Toggle/Choice/Slider/Submenu/Custom 按钮、3 行滚动列表与右侧二级配置面板；release_spell 由 magic_edition 注册。详见 [MOD_BOARD_MENU_API.md](MOD_BOARD_MENU_API.md) |
| `ModOptionsMenuApi` | 在原版主菜单/暂停选项面板按需注册附加按钮 |
| `ModAwardRegistry` / `ModAwardUnlockApi` | 获胜奖励页、奖励分类、一次性提交与解锁条件扩展 |
| `ModDrawApi` | UI 覆盖层绘制门面：图形、图片、文字、裁剪、颜色与局部变换 |
| `ModEffects` | 屏幕空间 MOD 粒子/轨迹特效定义与播放 |
| `ModDisplayApi` | 分辨率、全屏、缩放策略、宽屏适配开关（`WideScreenEnabled`/`SetWideScreen`）与运行时虚拟视口尺寸查询及显示设置变更事件 |
| `ModViewportApi` | MOD 视口扩展：`ExpandViewport`、`SetUiArea`、`UiAreaEdge`、`GetVisibleWorldRect`、`SetWorldView`、`Reset`（按 Owner 隔离并随卸载清理）；详见 [MOD_VIEWPORT_API.md](MOD_VIEWPORT_API.md) |

> 说明：`SelfTests/` 内为宿主内置自检代码，不属于对外 API；`ModSavePersistence`、`ModRendering`、`PrepatchBridge` 等为实现细节，也不列入公开门面。

## 联机框架（Multiplayer，默认关闭）

| API | 功能 |
|---|---|
| `ModMultiplayer` | 联机 SDK 门面：`RegisterMode/TryRegisterMode`、`RegisterTransport`、`RegisterSyncModel`、`StartHost/Connect`、`GetRegisteredModes/GetTransportIds/GetSyncModelIds`、`ComputeContentDigest`、`ReplayRecord`、`CaptureBoardModState/RestoreBoardModState`、`GetActiveSessions` |
| `MultiplayerSession` | 会话状态机（Created/Lobby/Loading/Running/Paused/Frozen/Ended/Closed）、大厅/槽位/Ready/开始、命令提交与反馈、固定 tick、暂停恢复、快照重同步、断线重连、比赛记录；`SyncModel` 可选 `host_authoritative`（客户端仅应用每 tick 快照） |
| `MultiplayerModeDefinition` / `MultiplayerSlotDefinition` / `MultiplayerModeCallbacks` / `MultiplayerModeContext` | 模式定义与回调：槽位/队伍/阵营、命令声明与校验、`OnSessionStart/OnTick/OnCommand`、`CaptureState/RestoreState/ComputeStateHash/OnMatchEnded`、`EndMatch`、`SendEvent` |
| `MultiplayerMatchState`（`Players`/`Entities`/`Rng`） | 每玩家独立 KV、实体生成与伤害/敌我关系（阵营覆盖→队伍覆盖→默认）、确定性 `MultiplayerRng` |
| `IMultiplayerTransport` / `IMultiplayerConnection` / `IMultiplayerSyncModel` | 自定义传输（Id `<owner>:<name>`）与同步模型接口；内置 `loopback`/`tcp`、`HostOrderedReplicated`、`HostAuthoritative` 与 `BoardLockstep`（棋盘确定性锁步，`IMultiplayerStartSnapshotModel`：开局/重连/中途加入/失配才用快照，其余按 tick 本地推进；`MultiplayerSessionConfig.AllowMidGameJoin` 控制中途加入） |
| `MultiplayerProtocol` / `MultiplayerEnvelope` / `MultiplayerContentStamp` | 协议 `pvz-mp/1` 信封/帧/JSON 校验/内容握手指纹 |
| `CommandResult` / `ReportCommandResult` / `CurrentCommandGlobalSeq`、`SendPresence` / `PresenceReceived` | 命令结果回执（`command_result`，失败码 `mode_rejected`）与表现层存在感通道（指针/手持卡，不参与模拟与哈希）；`MultiplayerSession` 与 `MultiplayerModeContext` 均提供 |
| `MultiplayerLanDiscovery` / `MultiplayerLanBeacon` / `MultiplayerLanBrowser` | 局域网房间发现：UDP 广播信标（默认 45231）与监听器，返回 `MultiplayerLanRoom{Address,Payload,LastSeenMs}` 列表（4 秒过期） |
| `ModBoardCoopRuntime` | 真实 Board 合作辅助：原生快照捕获/应用与 `EncodeSnapshotBytes/TryDecodeSnapshot`（Deflate `b2z:`，兼容 `b1:`）；镜像端与房主端的点击拦截（`EnableMirror`/`EnableHostInputCapture`/`IsInputCaptured`）、`GetSelection`/`RefreshLocalCursor` 与 `ClientAction` 语义命令事件 |

完整说明（协议消息与拒绝码、SDK 用法、三种同步模型 `HostOrderedReplicated`/`HostAuthoritative`/`BoardLockstep` 与快照/重连/中途加入、命令结果回执与存在感通道、局域网发现、确定性随机流与呈现流隔离、示例 HUD、真实 Board 联机、无头主机与打包、自检/双进程/无头探针、ADR 与限制）见 [MULTIPLAYER_API.md](MULTIPLAYER_API.md) 与 [ADR_联机框架决策记录.md](<D:/PlantsVsZombies.NET/localDocs/ADR_联机框架决策记录.md>)。官方示例：`Mods/Official/Multiplayer/PvpDemo`（`mp_pvp_demo:pvp_plants`，HUD 示例）、`ZvzDemo`（`mp_zvz_demo:zvz_zombies`，HUD 示例）、`CoopDemo`（`mp_coop_demo:coop_board` 房主权威快照 / `mp_coop_demo:coop_board_lockstep` 棋盘确定性锁步，真实 Board 合作 2–4 人，见 MULTIPLAYER_API 第 11 节）。
