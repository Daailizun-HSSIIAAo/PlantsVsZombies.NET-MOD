# 僵尸语义 API（ModZombieApi / 类型化视图）

`Lawn.Modding.ModZombieApi` 把 MOD 常用的宿主僵尸扩展操作收敛为受控入口，并提供
`ModSceneApi.TryGetZombieView`（以及植物/子弹同名入口），让事件参数中的 `object` 实体
无需反射即可读写常用语义字段。它替代的是原先分散在 MOD 里的
`GetField/SetField/Invoke` 代码，而不是新增另一套伤害或状态管线。

## 1. 从事件参数取得视图

```csharp
using Lawn.Modding;

ModLevelEventApi.ZombieUpdated += (s, e) =>
{
    if (!ModSceneApi.TryGetZombieView(e.Zombie, out ModZombieView z)) return;
    // 只读语义属性，无需反射内部枚举
    if (z.IsInPhase("PHASE_POLEVAULTER_IN_VAULT")) return;
    int done = z.VaultCompletedCount;
};
```

- `TryGetZombieView(object, out ModZombieView)`：O(1)，不查棋盘；死亡/非僵尸返回 `false`。
- `TryGetPlantView` / `TryGetProjectileView`：对应植物/子弹的同类入口。
- 同一 `ModZombieView` 也可从 `ModSceneApi.GetZombies / GetZombiesInRow / GetZombiesNear` 获取。

## 2. 只读语义属性（ModZombieView）

| 属性 | 含义 |
|---|---|
| `Phase` / `PhaseName` / `IsInPhase(name)` | 宿主 `ZombiePhase` 整数值、阶段名（如 `PHASE_POLEVAULTER_POST_VAULT`）及不用区分大小写的判断 |
| `IsEating` / `IsDeadOrDying` | 是否正在啃咬 / 是否处于死亡或濒死流程 |
| `IsMovementLocked` | 当前是否被 `ModZombieApi.SetMovementLocked` 锁定行走 |
| `BiteRateMultiplier` | 当前啃咬速率倍率（宿主 `mModBiteRateMultiplier`） |
| `VaultCompletedCount` | 已完成的撑杆翻越次数 |
| `ExtraPoleVaultsRemaining` | 尚待装填的额外翻越充能 |
| `NextPoleVaultBonusDistance` | 下一次翻越额外距离（设计像素，额外翻越为 160） |
| `LastVaultedPlant` | 最近翻越的植物视图；没有或已死亡时为无效视图 |
| `HasHelm` / `HelmType` / `HelmHealth` / `HelmMaxHealth` | 原生 helm（路障/铁桶等）当前状态；写操作使用 `ModZombieApi.SetHelm / ClearHelm` |
| `IsSilentRowSwitchActive` | 是否处于 `TryStartSilentRowSwitch` 启动且尚未结束的静默行切换会话中 |

原有的 `Health / MaxHealth / Row / X / VelocityX / ArchetypeId / IsElite / IsChilled` 等属性保持不变。

## 3. 写操作（ModZombieApi）

### 3.1 行走锁定

```csharp
ModZombieApi.SetMovementLocked(z, true);   // 阻止 UpdateZombieWalking 的位移
ModZombieApi.SetMovementLocked(z, false);  // 当前 MOD 解除自己的锁定
```

- 按调用方 Owner 叠加：MOD A 与 MOD B 同时锁定时，只有两者都解除后僵尸才恢复行走。
- 只影响行走位移，不自动修改动画、啃咬或速度字段；需要站定动画/清速度时由调用方配合
  `ModEntityAnimationApi`、`ModAnimTrackApi` 或状态效果完成。
- Owner 卸载/热重载时自动释放该 Owner 的锁定，无需在 `OnModUnloading` 手写清理。

### 3.2 其他操作

| 方法 | 行为 |
|---|---|
| `SetBiteRateMultiplier(view, value)` | 设置啃咬速率倍率（1=正常，值域 0.1~100）；非法值返回 false 并保持原值 |
| `RefreshAnimationSpeed(view)` | 调用宿主 `UpdateAnimSpeed` 按当前移动/状态刷新行走动画速率 |
| `StopEating(view)` | 仅在正在进食时调用宿主 `StopEating` 并返回 true；常用于魅惑、换行或强制重新索敌 |
| `SetExtraPoleVaultCharges(view, count)` | 设置额外翻越待用充能（0~32）；0 可取消未装填的额外翻越 |
| `ArmExtraPoleVault(view)` | 确保至少 1 次充能后调用宿主 `ModArmExtraPoleVault`，装填下一次 +160 设计像素（2 格）翻越；无头/死亡时返回 false |
| `ClearExtraPoleVaultCharges(view)` | `SetExtraPoleVaultCharges(view, 0)` 的便捷别名 |
| `TryStartSilentRowSwitch(view, targetRow, holdTicks = 0)` | 启动宿主托管的静默多 tick 行切换会话；`holdTicks<=0` 使用原版 `GameConstants.YUCKI_HOLD_TIME`（168） |
| `CancelSilentRowSwitch(view)` | 取消进行中的会话，清除 yucky 借用状态并按需恢复启动前速度 |
| `IsSilentRowSwitchActive(view)` | 查询会话是否进行中（等价于视图 `IsSilentRowSwitchActive`） |
| `TryChangeRow(view, targetRow)` | 立即安全换行：停啃食、同步行列表/`mRow`/`mPosY`/`mX` 并刷新动画速度 |
| `SetHelm(view, type, health, maxHealth = -1)` | 设置原生 helm 数值及轨道外观（Pail→`anim_bucket` 可见、`anim_hair` 隐藏）；`type=NONE` 等价于 `ClearHelm` |
| `ClearHelm(view)` | 清空 helm 数值并隐藏对应 helm 轨道，原版僵尸恢复头发 |
| `TryGetHelm(view, out type, out health, out maxHealth)` | 读取原生 helm；无 helm 时返回 false |
| `RefreshHelmVisual(view)` | 按当前 helm 重申轨道可见性（原版会周期性重设轨道组，可每 tick 调用） |
| `TryGetTrackPosition(view, trackName, out x, out y)` | 读取本体重动画轨道在当前姿态下的设计像素坐标 |
| `PlayBodyAnimation(view, trackName, loopType = REANIM_LOOP, blendTicks = 0, animRate = 0)` | 等价宿主 `Zombie.PlayZombieReanim`：播放主体动画层并记录 `lastPlayedReanim*` |
| `StartWalkAnimation(view, blendTicks = 20)` | 等价宿主 `Zombie.StartWalkAnim(blendTicks)`：按当前阶段/地形恢复行走（泳池/梯子/报纸/跳舞等分支） |

`ArmExtraPoleVault` 成功时返回 true 并消耗 1 次充能，等价于：
`ExtraPoleVaultsRemaining = max(1, 当前值)`，再调用宿主 `ModArmExtraPoleVault`（该调用会设置
`NextPoleVaultBonusDistance=160`、进入 `PHASE_POLEVAULTER_PRE_VAULT` 并清除进食状态）。
充能不足、无头、濒死或调用失败时返回 false。

## 4. 与状态/伤害 API 的边界

- 行走锁定是即时布尔操作，适合“引导/站定/演出”等需要每 tick 维持的 stance；需要持续时长、
  叠层、存档、驱散的效果优先用 `ModStatusRegistry`（速度倍率、禁止索敌等）。
- 伤害、治疗、状态施加请继续使用 `ModZombieDamageApi`、`ModZombieView.Damage/Heal/ApplyStatus`。
- 没有暴露 `SetRow`、直接改阶段、直接改位置等高风险入口；这些操作需要同步维护动画、地形、
  碰撞和寻路状态，不能用一个字段写入代替。
- 本 API 不提供原始僵尸对象以外的权限扩展；它只减少对宿主私有字段的依赖，不构成安全沙箱。

## 4.1 静默行切换会话（原版大蒜/驱使换行语义）

`TryStartSilentRowSwitch` 把“借用原版 yuckyFace 停步 + 静默按住 + 到点换行”的整套时序放在宿主：

1. **启动**：校验目标是与当前行相邻、可出怪且水池属性相同（陆地↔陆地、水池↔水池）的行；若正在进食则停止进食并清空当前目标；记录启动前 `mVelX`，置 `mVelX=0` 并进入 `mYuckyFace` 借用状态（`mYuckyFaceCounter=0`、`mYuckySwitchRowsLate=false`、`mYuckyToRow=目标行`），并刷新一次动画速度让 `_ground` 行走动画真正冻结（原版进入大蒜反应时同样会刷新）。
2. **每个逻辑 tick**：宿主在棋盘僵尸更新循环结束后推进会话，把 `mYuckyFaceCounter` 压回 0、`mYuckySwitchRowsLate=false`、`mYuckyToRow=目标行`，因此原版 69tick 嫌弃脸/`FOLEY_YUCK` 分支永不触发，也不会让原版随机选行。
3. **到点完成**：到达 `holdTicks`（默认 168）后清除借用状态，先恢复行走动画（`StartWalkAnim(20)`），再维护 `Board.ZombieSwitchRow` + `Zombie.SetRow`，最后刷新动画速度；不直接改 `mPosY`，由原版行走逐帧平滑过道。
4. **中止**：若 `mYuckyFace` 被其它原版逻辑提前清除，会话安全结束并在速度仍为 0 时恢复启动前速度；僵尸死亡/回收时宿主自动丢弃会话。也可用 `CancelSilentRowSwitch` 显式取消。

会话状态由宿主按棋盘持有，MOD 不再自己数 tick、压字段或订阅 `ZombieUpdated`。`holdTicks` 允许 MOD 覆盖为自定义停顿长度；正常应使用默认值。

## 4.2 原生 helm 视觉

`SetHelm` 同时维护 `mHasHelm/mHelmType/mHelmHealth/mHelmMaxHealth` 与对应轨道可见性：Pail 显示 `anim_bucket` 并隐藏 `anim_hair`（`HELMTYPE_TRAFFIC_CONE`、`HELMTYPE_FOOTBALL`、`HELMTYPE_DIGGER` 也按原版轨道处理）。耐久三段贴图由原版 `TakeHelmDamage/DropHelm` 管线维护，本 API 不覆盖受伤贴图。读档恢复时可用 `TryGetHelm` 读取现有耐久，再以 `SetHelm(view, type, health, 新上限)` 校正上限并重申外观；`RefreshHelmVisual` 用于每 tick 抵消原版绘制对轨道组的重设。

## 4.3 动画与轨道位置

- `TryGetTrackPosition` 返回设计像素坐标（与宿主 `Zombie.GetTrackPosition` 一致），可用于让喷火/弹道从躯干、头部等实际轨道位置发出；无效轨道的回退由调用方决定。
- `PlayBodyAnimation` 直接走宿主 `PlayZombieReanim`，因此会同步 `lastPlayedReanim*` 供读档重建，并按当前状态刷新动画速度；`animRate=0` 表示沿用当前原速。
- `StartWalkAnimation` 走宿主 `StartWalkAnim`，自动处理泳池/梯子/报纸/跳舞等分支并重掷步速；默认融合 20 帧。
- 这些入口只接受有效（未 `mDead`）视图；动画上下文缺失时安全返回 false，不抛出。

## 5. 僵尸属性覆盖（ModZombieStatsRegistry）

`Lawn.Modding.ModZombieStatsRegistry` 按僵尸类型覆盖初始化时的本体 / 头盔 / 盾牌 / 飞行物血量，是植物侧
`ModPlantStatsRegistry` 的僵尸镜像（同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序 / 同优先级后注册胜、
按 owner 清理）。植物核心类型 `Lawn.Zombie` 为 internal，故覆盖在引擎初始化缝内完成，MOD 只注册数据。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ZombieType` | int | 目标僵尸类型（`ZombieType` 枚举值，含自定义原型映射到的原版类型），必填（`>= 0`） |
| `BodyHealth` | int? | 本体血量覆盖（写入 `mBodyHealth`，`mBodyMaxHealth` 同步为同值）；`null` 不覆盖；非正值拒绝（0 血僵尸无意义且会破坏原版死亡流程） |
| `HelmHealth` | int? | 头盔血量覆盖（写入 `mHelmHealth`，如铁桶/路障/橄榄球头盔）；`null` 不覆盖；负值拒绝 |
| `ShieldHealth` | int? | 盾牌血量覆盖（写入 `mShieldHealth`，如报纸/铁门/梯子）；`null` 不覆盖；负值拒绝 |
| `FlyingHealth` | int? | 飞行物血量覆盖（写入 `mFlyingHealth`，如气球）；`null` 不覆盖；负值拒绝 |
| `Priority` | int | 优先级，默认 0；同僵尸类型仅胜出条目生效 |

四个血量字段至少提供一项，否则注册抛 `ArgumentException`。同一僵尸类型多条注册时仅胜出条目生效（null 字段不跨条目合并）——
想覆盖同一僵尸的多项属性请在一条注册里填全字段。

**原版缝**：`Zombie` 构造初始化末尾（`mBodyMaxHealth` 等同步前、LittleTrouble 血量缩放后）。命中注册则覆盖对应血量字段
（各自最大血量同步为同值），优先于原版全部特殊分支（如 LittleTrouble 模式血量 ÷4）；为 `null` 的项保持原版。未注册任何覆盖时
热路径以单个 `HasAny` bool 短路，行为与原版完全等价。僵尸血量随存档序列化：覆盖在生成时生效，读档后恢复存档值。

```csharp
// 示例：大爷（橄榄球）头盔 2800、舞王本体 1350、二爷（报纸）报纸 1200 + 本体 720
ModZombieStatsRegistry.Register(new ModZombieStatsOverride
{
    Id = "football_bulk",
    ZombieType = (int)ZombieType.ZOMBIE_FOOTBALL,
    HelmHealth = 2800,
});
```

## 6. 僵尸掉落阳光（ModZombieSunDropRegistry）

`Lawn.Modding.ModZombieSunDropRegistry` 是「全局单一胜出」机制（不按僵尸类型分桶）：配置僵尸真实战斗死亡时掉落阳光的
基础概率、币种与掉落模式，与属性覆盖同约定（owner 作用域、`owner:local` Id 归一化、`Priority` 降序 / 同优先级后注册胜、按 owner 清理），
但多条注册时仅优先级最高（同优先级后注册）者生效——全局只有一个胜出配置。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `DropChancePercent` | int? | 每次合格僵尸死亡掉落阳光的基础概率（0~100 整数百分比），必填；`0` 表示从不掉落 |
| `SunCoinType` | int? | 掉落币种（`CoinType` 枚举值，除 `COIN_NONE` 哨兵外的所有类型均合法：阳光币、金币、植物卡片/种子包、礼物、奖杯等）；`null` 沿用 `COIN_SUN`；越界值或 `COIN_NONE` 拒绝 |
| `DropAllSunSizes` | bool | `true` 时掉落大中小三个阳光各一个（忽略 `SunCoinType`）；`false`（默认）仅掉 `SunCoinType` 单枚 |
| `MinAdventureWorld` | int | 最低冒险世界门槛；`> 0` 时仅冒险模式且关卡世界号（引擎口径 `(mLevel-1)/10+1`，世界 2 ≈ 2-1 黑夜起）`>=` 此值才掉落；`<= 0`（默认）不门槛，全模式全关卡生效。一周目不单独门槛：全局僵尸特性，二周目同样生效。门槛在注册时快照进生效条目（同其它字段），修改定义对象不改变已生效配置 |
| `Priority` | int | 优先级，默认 0；全局仅胜出条目生效 |

`DropChancePercent` 必填（缺失或超出 `[0, 100]` 抛 `ArgumentException`）。

**原版缝**：`Zombie.DieNoLoot` 末尾（leader 清理后），门控 `giveAchievements` 且 `mFromWave` 非 `ZOMBIE_WAVE_UI` /
`ZOMBIE_WAVE_CUTSCENE` 且 `mBoard != null`（复用原版击杀计数的"真实战斗死亡"判定；`DieNoLoot(false)` 的清理 / UI / 预览 /
过场不触发）。命中配置、世界门槛通过（`MinAdventureWorld > 0` 时须冒险模式且世界号 `>=` 门槛；门槛先于掷骰、被挡不触达随机流）且掷骰通过（`RandomNumbers.NextNumber(100) < 概率`）则在僵尸位置生成阳光币，走原版掉落通道（收取 / 存档 / 上限沿用原版）：`DropAllSunSizes=true` 时 `Board.AddCoin` 大中小各一枚（`COIN_SMALLSUN` / `COIN_SUN` / `COIN_LARGESUN`），否则按 `SunCoinType` 生成单枚。
未注册任何配置时热路径以 `HasAny` 短路，不触达随机流，行为与原版完全等价。

```csharp
// 示例：从冒险一周目 2-1 起，所有僵尸按概率掉落大中小各一个阳光（共 150，占位 15%）
ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride
{
    Id = "zombie_sun_drop",
    DropChancePercent = 15,
    DropAllSunSizes = true,
    MinAdventureWorld = 2,
});
```

## 7. 报纸暴怒无敌（ModNewspaperRageRegistry）

`Lawn.Modding.ModNewspaperRageRegistry` 配置报纸僵尸暴怒（破报后）的无敌窗口时长，以及可选的暴怒速度 / 伤害倍率与破报后脆弱本体，与属性覆盖同约定
（owner 作用域、`owner:local` Id 归一化、`Priority` 降序 / 同优先级后注册胜、按 owner 清理），按僵尸类型分桶（同一类型仅胜出条目生效）。
当前引擎仅在报纸僵尸破报 / 暴怒分支触发，其它僵尸类型预留。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ZombieType` | int | 目标僵尸类型（`ZombieType` 枚举值），必填（`>= 0`） |
| `InvincibleTicks` | int | 破报后无敌窗口时长（逻辑 tick），必填（`> 0`）；硬控期间暂停倒计时 |
| `SpeedMultiplier` | float? | 暴怒后移动速度倍率（相对破报前阅读步速）；null/未设置 = 不修改（保持原版暴怒速度）。设置时须为 `> 0` 有限值 |
| `DamageMultiplier` | float? | 暴怒后啃咬伤害倍率（相对原版啃咬伤害）；null/未设置 = 不修改（保持原版）。设置时须为 `> 0` 有限值 |
| `FragileBodyHealth` | int? | 破报后脆弱本体血量；破报时本体高于此值则置为此值并写瞬态标志；null/未设置 = 不启用。设置时须 `> 0` |
| `RecoveredBodyHealth` | int? | 受击后硬化本体血量（示例值 720）；脆弱窗口内非致命单击先将本体硬化为此值再正常结算。设置时须 `> 0`；null = 不启用 |
| `Priority` | int | 优先级，默认 0；同僵尸类型仅胜出条目生效 |

`InvincibleTicks` 必填（`<= 0` 抛 `ArgumentException`）；`SpeedMultiplier` / `DamageMultiplier` 可选，设置时非正值 / 无穷 / NaN 抛
`ArgumentException`。逻辑 tick 换算：`LawnApp.UpdateFrames` 的累加器为 100 逻辑帧 / 60 绘制帧（绘制 ≈60fps 时逻辑 ≈100 tick/秒），
示例"无敌 1.61 秒"折算占位 ≈161 tick、待真机校准。 `FragileBodyHealth` / `RecoveredBodyHealth` 可选，设置时非正值抛 `ArgumentException`。

**原版缝**（均按僵尸类型查询、未注册时 `HasAny` 短路）：

无敌帧（三处）：

- `Zombie.DropShield` 报纸分支进入 `PHASE_NEWSPAPER_MADDENING` 时，`TryGetInvincibleTicks` 命中则写入瞬态字段
  `mModNewspaperRageTicks`（不存档）。
- `Zombie.UpdatePlaying` 每逻辑 tick 递减 `mModNewspaperRageTicks`；硬控（`mChilledCounter` / `mIceTrapCounter` / `mButteredCounter`
  `> 0`，即冰冻 / 冰 Trap / 黄油眩晕）期间暂停递减——被硬控则永远无敌。
- `Zombie.TakeDamage` 在 `mModNewspaperRageTicks > 0` 时直接返回（免疫一切伤害）。大嘴花吞食 / 小推车碾压走
  `DieWithLoot→DieNoLoot`、不经 `TakeDamage`，天然无视无敌帧。破报那一击的超额伤害仍正常结算（无敌计时在 `DropShield` 内、
  位于 `TakeDamage` 顶部免疫检查之后才置位），符合"破报瞬间高伤可秒杀"的设计。

破报后脆弱本体：

- `Zombie.DropShield` 报纸分支：`TryGetFragileBody` 命中且本体高于脆弱值时置本体为脆弱值（示例值 270），并写瞬态标志 `mModNewspaperFragile`（不存档）。
- `Zombie.TakeDamage`（位于无敌窗口免疫检查之后）：脆弱窗口内单击 `<= 脆弱值` 且 `RecoveredBodyHealth > 本体` 时先将本体硬化为硬化值（示例值 720）再经原版管线正常结算；单击 `> 脆弱值` 时本体保持脆弱值经原版管线直接结算（秒杀）。占位解读：需求未明确伤害在硬化前还是硬化后扣除，取"先硬化后扣除"。无敌窗口先经 `TakeDamage` 早退拦截伤害、脆弱标志跨无敌窗口持续；大嘴花 / 小推车走 `DieWithLoot`、不经 `TakeDamage`，不受影响。

暴怒速度 / 伤害倍率（两处，均可选；未设置倍率时保持原版）：

- `Zombie.PickRandomSpeed`：阅读 / 行走期（非 `PHASE_NEWSPAPER_MAD` / `PHASE_NEWSPAPER_MADDENING` 且步速 `> 0`）在原型 `SpeedScale` 应用前把原始步速捕获到
  瞬态字段 `mModNewspaperReadingSpeed`；暴怒分支若 `TryGetSpeedMultiplier` 命中且已捕获阅读步速，则
  `mVelX = SpeedMultiplier × 阅读步速`，否则保持原版暴怒速度 `RandRangeFloat(0.89, 0.91)`（安全降级）。
- `Zombie.EatPlant`：暴怒相位（`PHASE_NEWSPAPER_MAD`）若 `TryGetDamageMultiplier` 命中，则本次啃咬伤害
  `= max(1, (int)(GameConstants.TICKS_BETWEEN_EATS × DamageMultiplier))`（上限截断防溢出），否则保持原版啃咬伤害。

```csharp
// 示例：二爷（报纸）破报后无敌帧（占位 1.61 秒 ≈ 161 tick）+ 暴怒后速度 4×/伤害 2× + 破报后脆弱本体 270/720
ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride
{
    Id = "newspaper_rage",
    ZombieType = (int)ZombieType.ZOMBIE_NEWSPAPER,
    InvincibleTicks = 161,
    SpeedMultiplier = 4f,
    DamageMultiplier = 2f,
    FragileBodyHealth = 270,
    RecoveredBodyHealth = 720
});
```

## 8. 僵尸穿甲（ModZombiePierceRegistry）

`Lawn.Modding.ModZombiePierceRegistry` 配置「瞬间伤害连带打掉阈值」，与属性覆盖同约定（owner 作用域、`owner:local` Id 归一化、`Priority` 降序 / 同优先级后注册胜、
按 owner 清理），按僵尸类型分桶（同一类型仅胜出条目生效）。当前引擎仅在 `Zombie.TakeDamage` 护甲路由触发。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ZombieType` | int | 目标僵尸类型（`ZombieType` 枚举值），必填（`>= 0`） |
| `ThresholdDamage` | int | 瞬间伤害阈值，必填（`> 0`）；本次伤害 `>` 阈值时盔连带打掉。示例 = 1100（铁门血量） |
| `Priority` | int | 优先级，默认 0；同僵尸类型仅胜出条目生效 |

**原版缝**（按僵尸类型查询、未注册时 `HasAny` 短路），`Zombie.TakeDamage` 两处：

- 护盾块前捕获 armed 标志 `modPierceArmed`（护盾在场且未被 bit0 绕过，即本次伤害走正常护甲路由）。
- quirk 块位于 MOD Hand 拆分与原版盔块之间：`num > 0` 且盔在场且 armed 且 `TryGetThreshold` 命中且 `theDamage > 阈值` 时，
  先 `mHelmHealth = 0` 再 `DropHelm`（盔连带打掉、不吸收伤害，粒子/轨道处理沿用原版），溢出伤害经原版管线直入本体
  （跳过 `TakeHelmDamage`）。

占位注记：① 引擎本体 270，一键秒杀阈值按"阈值 + 本体"折算（示例阈值 1100 → 1370），待真机校准；
② "连带打掉"绑定铁门在场——铁门已破（仅余盔）不触发；③ 防具优先判定已由 §9 全局实现（ModArmorPriorityRegistry），本 quirk 基于现行顺序吸收
管线（飞→盾→Hand→盔→Head→本体），在该全局机制下仍为例外；④ 坚果保龄球例外归保龄球模式，不建模。

```csharp
// 示例：三爷（桶钢门）瞬间伤害 > 1100 连带打掉铁桶
ModZombiePierceRegistry.Register(new ModZombiePierceOverride
{
    Id = "door_bucket_pierce",
    ZombieType = (int)ZombieType.ZOMBIE_DOOR,
    ThresholdDamage = 1100
});
```

## 9. 防具优先判定（ModArmorPriorityRegistry）

防具优先判定（全局防具机制）：所有植物和僵尸的攻击优先判定防具（二类防具 > 一类防具），防具未被打破时无法攻击本体（包括灰烬植物）；但部分类型的攻击可直接对本体造成冰冻或减速（如玉米投手黄油、火爆辣椒冰爆、寒冰菇等）。二类防具 = 手持/盾牌类（铁门/报纸/梯子 + MOD Hand 槽），一类防具 = 穿戴/头盔类（铁桶/路障 + MOD Head 槽）。引擎 `Zombie.TakeDamage` 管线既有顺序（飞→盾→Hand→盔→Head→本体）已符合二类 > 一类，且顺序吸收（后池只接溢出）已在位——本注册表不改伤害顺序，只提供两处可选开关。与属性覆盖同约定（owner 作用域、`owner:local` Id 归一化、`Priority` 降序 / 同优先级后注册胜、按 owner 清理），全局单一胜出。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `BlockChillThroughIntactArmor` | bool | 被完好防具吸收的冰系伤害（bit2）不对本体施加减速，默认 `true`。缝：`Zombie.TakeHelmDamage`（盾原本无减速缝） |
| `ArmorBlocksAshInstantKill` | bool | 灰烬/爆炸不再绕防具即死，改走伤害管线顺序吸收，默认 `true`。缝：`Zombie.ApplyBurn` / `Board.KillAllZombiesInRadius`（theBurn=false）/ `Plant.BurnRow`（辣椒冰爆） |
| `Priority` | int | 优先级，默认 0；全局单一胜出（同优先级后注册胜） |

**原版缝**（全部 `HasAny` 短路，未注册时行为与原版完全等价）四处：

- `Zombie.TakeHelmDamage`：bit2 冰系伤害命中完好盔时，`IsChillBlocked()` 为真则跳过 `ApplyChill`（减速只在本体被击破盔溢出后、经 `TakeBodyDamage` bit2 缝施加）。
- `Zombie.ApplyBurn`：`IsAshInstantKillBlocked()` 为真时，本体 < 1800 的灰烬即死改走 `TakeDamage(1800, NormalizeAshFlags(18U))` 顺序吸收（巨人/BOSS 本体 >= 1800 仍走原版 18U 早退路径，不受影响）。
- `Board.KillAllZombiesInRadius`（theBurn=false，土豆地雷）：`NormalizeAshFlags(18U)` 去 bit1 溅射标记（保留 bit4 灰烬死标记），使盾/盔顺序吸收。
- `Plant.BurnRow`（辣椒冰爆）：同上 `NormalizeAshFlags` 归一（bit4 保留）。

占位注记：① 例外路径——玉米投手黄油（直接状态）、火爆辣椒冰爆（幸存者冰冻）、寒冰菇（`HitIceTrap` 直接）均不走 bit2 防具缝，天然不受开关影响；冰火豌豆类植物/状态若引擎侧尚未实现，则无法注册；② 本体存活于灰烬时不进入燃烧死亡相位、不清除冰冻/黄油状态；③ "僵尸的攻击优先判定防具"——引擎侧植物无防具槽，无对应缝。

```csharp
// 示例：防具优先判定（完好防具阻减速 + 灰烬顺序吸收）
ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride
{
    Id = "armor_priority",
    Name = "示例·防具优先判定",
    BlockChillThroughIntactArmor = true,
    ArmorBlocksAshInstantKill = true
});
```

## 10. 僵尸魅惑强化（ModZombieCharmRegistry）

95 版特性「魅惑菇强化」：僵尸被魅惑（`Zombie.StartMindControlled`）瞬间，回满血、本体与每个现存防具池加血、立刻解除减速、体型变大。
数值全部由 MOD 注册，引擎不硬编码。`Lawn.Modding.ModZombieCharmRegistry` 与属性覆盖同约定（owner 作用域、`owner:local` Id 归一化、
`Priority` 降序 / 同优先级后注册胜、快照重建、`HasAny` 短路、按 owner 清理），按「特化桶 + 全局桶」匹配：**特化条目优先于全局条目**。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ZombieType` | int | `-1`（默认）= 全局条目（所有僵尸）；`>= 0` = 特化条目（仅该 `ZombieType` 精确匹配）；`< -1` 抛 `ArgumentException` |
| `HealToFull` | bool | 魅惑时回满血：本体与每个现存防具池 `health = max`（含未加血项带来的提升）；默认 `false` |
| `BodyHealthBonus` | int | 本体池：`mBodyMaxHealth` 与 `mBodyHealth` 同时 `+` 此值；默认 0（不加）。负值拒绝 |
| `HelmHealthBonus` | int | 头盔池（`mHelmMaxHealth` / `mHelmHealth`）同时 `+` 此值；默认 0。负值拒绝 |
| `ShieldHealthBonus` | int | 盾牌/手持物池（`mShieldMaxHealth` / `mShieldHealth`）同时 `+` 此值；默认 0。负值拒绝 |
| `FlyingHealthBonus` | int | 飞行物池（`mFlyingMaxHealth` / `mFlyingHealth`）同时 `+` 此值；默认 0。负值拒绝 |
| `ClearChill` | bool | 仅清除减速（`mChilledCounter`）并刷新动画速度，**不**清冰 Trap（`mIceTrapCounter`）/ 黄油；默认 `false` |
| `ScaleMultiplier` | float? | 体型倍率（乘当前 `mScaleZombie`，结果上限 10）；`null` = 不修改。设置时须为 `(0, 10]` 内有限值 |
| `Priority` | int | 优先级，默认 0；同桶内降序，同优先级后注册胜；**不跨桶**比较（特化始终优先于全局） |

至少提供一项有效效果（`HealToFull` / `ClearChill` / `ScaleMultiplier` / 任一加血项 `> 0`），否则 `Register` 抛 `ArgumentException`；
`Id` 缺失 / 畸形、他人 owner 前缀、负加血项、非法 `ScaleMultiplier`（0、负数、NaN、无穷、`> 10`）同样抛 `ArgumentException`（`null` 定义抛 `ArgumentNullException`）。

**匹配与优先级**（`GetEffectiveOverride(int zombieType)` / 内部 `ApplyOnCharm` 同口径）：

1. 先查特化桶（`ZombieType == zombieType` 精确匹配）：同类型内 `Priority` 降序、同优先级后注册胜；
2. 未命中则回退全局桶（`ZombieType == -1`）：同桶内 `Priority` 降序、同优先级后注册胜；
3. **特化条目优先于全局条目**，不受 `Priority` 影响；两者皆无返回 `null`（查询 `-1` 即取全局条目）。
4. 未注册任何条目时 `HasAny == false`，魅惑缝直接短路，行为与原版完全等价。

**原版缝**：

- `Zombie.StartMindControlled` 开头记录 `bool wasMindControlled = this.mMindControlled;`，保留原逻辑（含 `mMindControlled = true`、
  `mBoard.mEverHadMindControlledZombie`、`mLastPortalX = -1`）；在 `mMindControlled = true` 之后、`ZOMBIE_DANCER` / `ZOMBIE_BACKUP_DANCER`
  的 early return 之前，仅当 `!wasMindControlled` 调用 `ModZombieCharmRegistry.ApplyOnCharm(this)`。因此**舞王与伴舞同样生效**，
  重复魅惑（已在魅惑状态）不叠加。
- `ApplyOnCharm` 一次性应用效果，不做动画/粒子：
  1. **加血**：对本体与每个「现存」防具池（`max > 0` 或 `health > 0`），先 `max += bonus; health += bonus;`（`bonus == 0` 跳过），
     若 `HealToFull` 再 `health = max`；池不存在（`max <= 0` 且 `health <= 0`，如无头盔/盾牌/飞行物）则不加、不创建。
  2. **清减速**：仅当 `mChilledCounter > 0` 时清零；有 `mApp`/`mBoard` 时调用 `UpdateAnimSpeed()` 刷新动画速度，
     headless/未入盘对象（无 `mApp`/`mBoard`）安全跳过调用（计数仍清零）。不清 `mIceTrapCounter` / 黄油，避免把冰冻硬控误当减速。
  3. **体型**：`mScaleZombie = min(10f, 基准 × ScaleMultiplier)`，基准 = `mScaleZombie > 0 ? mScaleZombie : 1f`
     （未初始化/headless 对象的 `mScaleZombie` 可能为 0）；结果上限 10。
- **清理**：`ModLoader` 卸载/热重载清理链在「僵尸属性」步之后新增「僵尸魅惑强化」步：
  `ModZombieCharmRegistry.UnregisterByOwner(theOwnerId)`。注销与 `GetOverride` 均做 owner 校验，显式传入他人完整 Id 不能越权删除。

```csharp
// 示例：95 版魅惑菇强化——魅惑回满、本体与各防具池 +200、清减速、体型 ×1.3（全局）
ModZombieCharmRegistry.Register(new ModZombieCharmOverride
{
    Id = "charm_mushroom_boost",
    Name = "魅惑菇强化",
    HealToFull = true,
    BodyHealthBonus = 200,
    HelmHealthBonus = 200,
    ShieldHealthBonus = 200,
    FlyingHealthBonus = 200,
    ClearChill = true,
    ScaleMultiplier = 1.3f
});

// 仅对普通僵尸特化（特化条目优先于全局条目，与 Priority 无关）
ModZombieCharmRegistry.Register(new ModZombieCharmOverride
{
    Id = "charm_normal_only",
    ZombieType = (int)ZombieType.ZOMBIE_NORMAL,
    Priority = -10,
    HealToFull = true,
    BodyHealthBonus = 200
});
```

## 11. 自检

`--mod-verify` 包含“僵尸语义 API 自检”、“僵尸属性覆盖 API 自检”（`ModZombieStatsSelfTest`，headless：注册校验 / 归属归一化 /
优先级与同优后注册胜 / 同实例换 Id / 自定义僵尸类型 / owner 清理 / 初始化缝 BodyHealth·HelmHealth·ShieldHealth·FlyingHealth
命中与原版回退、null 字段不跨条目合并）、“僵尸掉落阳光 API 自检”（`ModZombieSunDropSelfTest`，headless：注册校验 / 归属归一化 /
单一胜出优先级仲裁与同优后注册胜 / 币种覆盖与缺省 / DropAllSunSizes 三阳光各一 / `MinAdventureWorld` 门槛字段（记录 / 缺省 0 / 负值不拒绝） / 同实例换 Id / 注销与 owner 清理 / 死亡缝查询端 `TryGetDropConfig`；
因是全局共享注册表，仲裁用例用高于其它 owner 的优先级确保本自检胜出，不假设注册表为空）与“报纸暴怒配置 API 自检”
（`ModNewspaperRageSelfTest`，headless：注册校验 / 归属归一化 / 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理 / 破报缝查询端 `TryGetInvincibleTicks`、暴怒速度/伤害倍率查询端 `TryGetSpeedMultiplier` / `TryGetDamageMultiplier`、脆弱本体查询端 `TryGetFragileBody` 的命中 / 缺省 / 未注册、倍率非正/无穷/NaN 与脆弱/硬化值非正校验、共 41 断言；因与其它 MOD 共享注册表，断言用独立测试僵尸类型 9991+，不假设注册表为空）、“僵尸穿甲配置 API 自检”（`ModZombiePierceSelfTest`，headless：注册校验 / 归属归一化 / 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理 / 穿甲缝查询端 `TryGetThreshold` 的命中 / 缺省 / 未注册、阈值非正值校验、共 24 断言；因与其它 MOD 共享注册表，断言用独立测试僵尸类型 9971-9979，不假设注册表为空）、“防具优先判定 API 自检”（`ModArmorPrioritySelfTest`，headless：注册校验 / 归属归一化 / 默认开关 / 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理 / `IsChillBlocked`·`IsAshInstantKillBlocked`·`NormalizeAshFlags` 的命中 / 关闭 / 非灰烬标志保留、共 32 断言；因与其它 MOD 共享注册表，仲裁用高于其它 owner 的优先级确保本自检胜出、清理只查本 owner，不假设注册表为空）、“僵尸魅惑强化 API 自检”（`ModZombieCharmSelfTest`，headless：注册校验（null / 缺 Id / 畸形 Id / 他人 owner / `ZombieType < -1` / 负加血项 / 非法 Scale / 无任何效果）/ 归属归一化与 `HasAny` / 特化桶与全局桶的局部·全局匹配与特化优先 / 优先级与同优后注册胜 / 同实例换 Id / `Unregister`·`UnregisterByOwner` 与 owner 隔离 / `ApplyOnCharm` 对 headless Zombie 的本体与各防具池加血+回满、缺失池不创建、清减速且保留冰 Trap、清减速在无 `mApp`/`mBoard` 时安全、`mScaleZombie=0` 按 1 基准与结果上限 10、仅 `HealToFull`、全局回退与特化优先、清理后失效，共 52 断言；因与其它 MOD 共享注册表，断言用独立测试僵尸类型 9981-9990 与高优先级、清理只查本 owner 与专用 other owner，并断言最终 `HasAny == false`）。
僵尸语义 API 自检覆盖事件原始对象→视图转换、死亡/空对象拒绝、阶段与翻越属性读取、Owner 叠加行走锁定、啃咬倍率边界、
额外翻越充能设置与清空、无头时 `ArmExtraPoleVault` 拒绝、未进食时 `StopEating` 返回 false、原生 helm 设置/清除/读取、
轨道位置与主体/行走动画、静默多 tick 行切换的启动、阈值压制、到点完成、外部清除中止与取消、
立即安全换行与非法目标拒绝。真实站定/喷火、翻越落点、血雾治疗、实际掷骰掉落与破报无敌/硬控暂停/伤害免疫/暴怒速度伤害倍率应用由魔法版真机压测探针覆盖。
