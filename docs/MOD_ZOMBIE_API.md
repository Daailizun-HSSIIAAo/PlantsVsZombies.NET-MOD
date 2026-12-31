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

## 5. 自检

`--mod-verify` 包含“僵尸语义 API 自检”：覆盖事件原始对象→视图转换、死亡/空对象拒绝、
阶段与翻越属性读取、Owner 叠加行走锁定、啃咬倍率边界、额外翻越充能设置与清空、
无头时 `ArmExtraPoleVault` 拒绝、未进食时 `StopEating` 返回 false、原生 helm 设置/清除/读取、
轨道位置与主体/行走动画、静默多 tick 行切换的启动、阈值压制、到点完成、外部清除中止与取消、
立即安全换行与非法目标拒绝。真实站定/喷火、翻越落点与血雾治疗由魔法版真机压测探针覆盖。
