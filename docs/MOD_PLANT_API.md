# 植物属性覆盖 / 交互豁免 / 植物变身 / 原版植物生成 API

植物侧 API 的完整参考。共同约定（与 `ModSeedPacketStatsRegistry` 一致）：

- owner 作用域：注册在 `ModContext.Activate` / MOD 入口上下文中进行，`ModOwner` 决定归属；Id 支持 `owner:local` 或本地名（自动补 owner 前缀），foreign 前缀拒绝。
- `Priority` 降序、同优先级后注册胜出；同卡种仅胜出条目生效（字段不跨条目合并——想覆盖多项属性请在一条注册里填全）。
- 热重载 / 卸载按 owner 自动清理（`ModLoader` 清理步骤「植物属性」「植物交互」）。
- 未注册任何覆盖时，原版热路径以单个 `HasAny` bool 短路，行为与原版完全等价。

## 1. ModPlantStatsRegistry（植物属性覆盖）

`Lawn.Modding.ModPlantStatsRegistry.Register(ModPlantStatsOverride)`，按卡种（`SeedType` 枚举值，含自定义植物种子）覆盖：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种，必填（`>= 0`） |
| `Health` | int? | 血量；最大血量同步为同值。负值拒绝 |
| `LaunchRate` | int? | 生产/攻击间隔，与 `PlantDefinition.mLaunchRate` 同基准（100≈1 秒；原版向日葵 2500≈25 秒）。负值拒绝 |
| `SunCoinType` | int? | 单一生产币种（`CoinType` 枚举值，除 `COIN_NONE` 哨兵外的所有类型均合法：阳光币、金币、植物卡片/种子包、礼物、奖杯等）。与 `SunCoinTypes` 同时设置时以列表为准。**两者均未设置时该卡种的生产覆盖不生效**（避免原版默认币种语义歧义），Health/LaunchRate 仍生效；越界值或 `COIN_NONE` 注册即拒绝 |
| `SunCoinTypes` | int[]? | 候选生产币种列表（非空，每项须为除 `COIN_NONE` 外的合法 `CoinType`）。设置后每次掉落按 `SunCoinWeights`（缺省等概率）随机选一种；适合"产出中/大阳光随机"等。空数组、含非法值/`COIN_NONE` 注册即拒绝 |
| `SunCoinWeights` | int[]? | 候选币种权重（必须与 `SunCoinTypes` 等长且每项 `> 0`；缺省等概率）。单独设置（无 `SunCoinTypes`）注册即拒绝 |
| `SunDropCount` | int? | 每次生产的掉落个数（须 `>= 1`，缺省 1；设置时必须同时设置 `SunCoinType` 或 `SunCoinTypes`）。非正值或缺少币种注册即拒绝；多候选币种时逐颗独立随机 |
| `FirstProductionIntervalMin` / `FirstProductionIntervalMax` | int? | 首次产出倒计时范围（初始化时写入 `mLaunchCounter`，单位同 `mLaunchCounter`，100≈1 秒）；单边设置时双边取同值。须 `>= 0` 且下限 `<=` 上限 |
| `ProductionIntervalMin` / `ProductionIntervalMax` | int? | 后续产出间隔范围（每次产出后写入 `mLaunchCounter`）；单边设置时双边取同值。须 `>= 0` 且下限 `<=` 上限 |
| `VolleyShots` | int? | 动画驱动多发植物的每次齐射弹丸数（1~64；当前接入机枪射手）。`null` 沿用原版（机枪 4 发）；越界拒绝 |
| `ExtraShotAtLaunchCounter` | int? | 额外发射时机：`mLaunchCounter` 等于该值且 `> 0` 时追加一次同目标射击；`0` 关闭额外发射；`null` 沿用原版（猫尾草 50、双发/裂荚 25）。负值拒绝 |
| `Priority` | int | 优先级，默认 0 |

上述可覆盖字段至少填一项，否则注册被拒。`Unregister(id)` 只允许注销调用方自己的注册（传入 `其他owner:local` 会被拒绝）。

### 原版缝

1. **初始化缝**：`Plant.PlantInitialize` 末尾（`mPlantMaxHealth = mPlantHealth` 同步之前）。`Health` 覆盖写入 `mPlantHealth`、`LaunchRate` 覆盖 `mLaunchRate` 并按新间隔重新播种 `mLaunchCounter`（首轮即生效）；随后 `FirstProductionIntervalMin/Max` 覆盖 `mLaunchCounter`（首次产出倒计时，优先于 `LaunchRate` 重播种）；优先于原版全部特殊分支（含 Big Time 模式坚果/向日葵/金盏花血量翻倍、地刺王 450 等）。
2. **生产缝**：`Plant.UpdateProductionPlant` 的产出时刻。命中（该卡种设置了 `SunCoinType` 或 `SunCoinTypes`）时，整个基础掉落链被替换为 `SunDropCount` 次 `Board.AddCoin`：逐颗按候选币种列表与权重随机选择（支持全部非 `COIN_NONE` 的 `CoinType`，包括植物卡片/种子包类金币）。本次产出后按 `ProductionIntervalMin/Max` 重置 `mLaunchCounter`（后续间隔）；`ModEvents.PlantProducedSun` 的 `BonusSunDrops` 追加掉落与 Big Time 模式附加仍叠加在其上。未命中走原版 `SEED_SUNSHROOM` / `SEED_SUNFLOWER` / `SEED_MARIGOLD` 分支。
3. **齐射缝**：`Plant.UpdateShooting` 的机枪射手分支。`VolleyShots = 4` 或未注册时沿用原版 tick（`mShootingCounter` 为 18/35/51/68）；其他发数在 18~98 之间均匀取 `VolleyShots` 个 tick（6 发 → 18/34/50/66/82/98），每 tick 调一次 `Fire`，弹丸仍走原版豌豆管线（伤害、防具、火炬转换均复用）。当前只接入机枪射手；其他动画驱动多发植物暂未使用该字段。
4. **额外发射缝**：`Plant.UpdateShooter` 的额外射击时机。命中 `ExtraShotAtLaunchCounter` 覆盖时：`0` 跳过原版额外射击块；`>0` 仅在 `mLaunchCounter == 该值` 追加一次同目标 `FindTargetAndFire`。未注册时走原版（猫尾草 `mLaunchCounter == 50`、双发/裂荚 `== 25`）。典型用途：猫尾草 `ExtraShotAtLaunchCounter = 0` + `LaunchRate = 75` → 一次一发、0.75 秒攻速。

### 存档语义

植物血量/间隔随植物存档序列化（`Plant.WriteToStream`/`ReadFromStream` 既有字段）：覆盖在植物**生成时**生效；存档读档后恢复存档值，不会重复覆盖。卡槽侧（费用/冷却）仍见 `ModSeedPacketStatsRegistry`。

### 查询 / 清理

`HasAny`（热路径短路）、`ApplyInitStats(Plant)` / `ApplyInitProductionCounter(Plant)` / `ApplyPostProductionCounter(Plant)`（原版初始化/生产缝用）、`TryGetSunDrop(Plant, out CoinType, out int)`（单币种便捷查询）、`TryGetSunDropPlan(Plant, out int[] coinTypes, out int[] weights, out int dropCount)` / `PickSunCoin(int[] coinTypes, int[] weights)`（多币种生产缝用）、`ShouldFireVolleyShot(Plant, int shootingCounter)`（齐射缝用）、`TryGetExtraShotCounter(Plant, out int)`（额外发射缝用）、`TryGetHealth(int seedType, out int)`、`GetEffectiveOverride(int seedType)`、`GetOverride(string id)`、`GetOverrides()`、`Unregister(string id)`、`UnregisterByOwner(string ownerId)`。

### 示例

```csharp
// 示例：高坚果 4000 血；向日葵一次产 50 阳光（大阳光）
ModPlantStatsRegistry.Register(new ModPlantStatsOverride
{
    Id = "tallnut_bulk",
    SeedType = (int)SeedType.SEED_TALLNUT,
    Health = 4000,
});
ModPlantStatsRegistry.Register(new ModPlantStatsOverride
{
    Id = "sunflower_50",
    SeedType = (int)SeedType.SEED_SUNFLOWER,
    SunCoinType = (int)CoinType.COIN_LARGESUN,
});
// 示例：金盏花每次随机产 50/75 阳光；首轮 3~12.5 秒，后续 23.5~25 秒
ModPlantStatsRegistry.Register(new ModPlantStatsOverride
{
    Id = "marigold_50_75",
    SeedType = (int)SeedType.SEED_MARIGOLD,
    SunCoinTypes = new int[] { (int)CoinType.COIN_SUN, (int)CoinType.COIN_LARGESUN },
    FirstProductionIntervalMin = 300,
    FirstProductionIntervalMax = 1250,
    ProductionIntervalMin = 2350,
    ProductionIntervalMax = 2500,
});
// 示例：机枪射手一次齐射 6 发
ModPlantStatsRegistry.Register(new ModPlantStatsOverride
{
    Id = "gatling_6shot",
    SeedType = (int)SeedType.SEED_GATLINGPEA,
    VolleyShots = 6,
});
```

## 2. ModPlantInteractionRegistry（植物交互豁免）

`Lawn.Modding.ModPlantInteractionRegistry.Register(ModPlantInteractionOverride)`。与 `ModGridZombieInteraction`（格位物品，"选择性启用"语义）相反，这里每个位表示"**该交互不作用于此植物**"：

| 位 | 语义 | 对应原版交互 |
| --- | --- | --- |
| `VehicleCrush` | 车辆碾压豁免 | 冰车 ZAMBONI / 雪橇 BOBSLED / 投石车底盘 CATAPULT 的 `ATTACKTYPE_DRIVE_OVER` 碾压 |
| `GargantuarSmash` | 巨人砸毁豁免 | 巨人 GARGANTUAR / 红眼 REDEYE_GARGANTUAR 的 `ATTACKTYPE_CHEW` 砸毁 |
| `CatapultTarget` | 投石车索敌豁免 | 投石车 `FindCatapultTarget` 按列选顶部植物 |
| `BossFireCrush` | Boss 火球豁免 | Boss 火球行碾压（`SquishAllInSquare` + `ATTACKTYPE_DRIVE_OVER`） |

### 位映射（引擎侧自动）

| 攻击类型 | 僵尸类型 | 映射位 |
| --- | --- | --- |
| `ATTACKTYPE_DRIVE_OVER` | ZAMBONI / BOBSLED / CATAPULT | `VehicleCrush` |
| `ATTACKTYPE_DRIVE_OVER` | BOSS | `BossFireCrush` |
| `ATTACKTYPE_CHEW` | GARGANTUAR / REDEYE_GARGANTUAR | `GargantuarSmash` |
| 其余组合 | — | `None`（保持原版） |

### 原版缝

1. `Zombie.SquishAllInSquare`（统一碾压入口，覆盖载具碾压 / 巨人砸毁 / Boss 火球三个调用方）：豁免植物被跳过，不计入 `mPlantsEaten`。
2. `Zombie.FindCatapultTarget`：顶部植物豁免 `CatapultTarget` 的列不成为篮球目标（`ZombieCatapultFire` 找不到该列植物时改砸格位障碍或原地投掷）。

未注册时两条缝均 `HasAny` 短路。僵尸侧格位障碍（土壁等）的交互仍走 `ModGridItemCombatApi`，互不影响。

### 示例（高坚果强化）

```csharp
ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride
{
    Id = "tallnut_crush",
    SeedType = (int)SeedType.SEED_TALLNUT,
    IgnoreMask = ModPlantInteraction.VehicleCrush | ModPlantInteraction.CatapultTarget,
});
```

## 3. SpawnVanillaPlantAt / SpawnVanillaPlant（原版植物生成）

`ModContentRegistry.SpawnVanillaPlantAt(object theBoard, int theRow, int theCol, int theSeedType, int theImitaterType = 0, int theEntryFormIndex = -1)`，便捷重载 `SpawnVanillaPlant(theBoard, theRow, theCol, theSeedType)`。镜像 `SpawnVanillaZombieAt` 的宽松语义：

- 走 `Board.AddPlant`：经过 `ModHooks.AddPlant` 可取消前缀、播放种植效果、计入挑战/成就统计。
- **不扣阳光、不校验格位占用与水域/花盆规则**——调用方应自行校验棋盘规则（与僵尸侧生成 API 同语义）。
- 种子类型须在 `SEED_PEASHOOTER..NUM_SEED_TYPES-1`；棋盘为空、类型非法、或 AddPlant 钩子取消时返回 `null`。
- 行/列夹取到棋盘活动范围（`ActiveGridRows` / `ActiveGridCols`），与 `SpawnVanillaZombieAt` 的行夹取同口径。
- 返回生成的 `Plant`（object），失败为 `null`。

```csharp
Plant p = ModContentRegistry.SpawnVanillaPlant(board, theRow: 2, theCol: 5, theSeedType: (int)SeedType.SEED_WALLNUT) as Plant;
```

## 4. ModPlantTransformRegistry（植物变身）

`Lawn.Modding.ModPlantTransformRegistry.Register(ModPlantTransformOverride)`：按卡种注册"残血阈值 → 变身目标"规则。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 触发源卡种（含自定义植物种子），必填 |
| `TransformToSeedType` | int | 变身目标卡种（写入 `mSeedType`），必填；须为已注册的有效植物种子（原版有效卡种或已注册自定义植物），且不能与 `SeedType` 相同；无效目标或自变身注册即拒绝 |
| `HealthThreshold` | int | 触发阈值（默认触发条件）：实际血量 ≤ 该值且 > 0 时变身。必须 > 0；设置 `ShouldTransform` 后该条件被谓词替代 |
| `ShouldTransform` | `Func<ModPlantTransformContext, bool>` | 自定义触发谓词（可选）：设置后**替代**阈值条件，伤害管道缝每次掉血事件评估一次，返回 true 触发。只在掉血缝评估（不做 per-tick/生成触发）；异常隔离（视为不触发） |
| `OnTransform` | `Action<ModPlantTransformContext>` | 自定义变身回调（可选）：规则命中后、默认动作**之前**调用，可否决/覆盖/定制（见下）；异常隔离（默认动作仍执行） |
| `Priority` | int | 优先级，默认 0 |

委托字段在注册时缓存（注册后修改定义对象字段不生效，更新请重新 Register）；谓词与回调均在规则 owner 的 `ModContext` 下调用。

### 自定义触发与变身动作

`ModPlantTransformContext` 是谓词/回调的上下文，只读快照由引擎填充，可写字段在回调返回后由引擎生效：

| 字段 | 方向 | 语义 |
| --- | --- | --- |
| `Plant` | 读 | 植物实体（`Lawn.Plant`，internal 类型——字段级访问用反射或公开门面，如 `ModEntityAnimationApi` 各方法均接受 object） |
| `Rule` | 读 | 触发本次评估的规则注册项 |
| `Health` / `HealthBefore` / `LastDamage` | 读 | 当前血量（结算后）/ 本次伤害前血量 / 本次伤害值（headless 直接调用 TryTransform 时后两者为 0） |
| `SeedType` | 读 | 当前卡种（规则源卡种） |
| `Cancel` | 写 | 否决本次变身（默认动作不执行，植物保持当前卡种/状态） |
| `TargetSeedType` | 写 | 覆盖变身目标（默认规则 `TransformToSeedType`；负值或无效种子回退规则目标，规则目标也无效时不执行变身） |
| `ResetToNotReady` | 写 | 是否重置 `mState` 为 `STATE_NOTREADY`（默认 true）；false 保持当前状态 |

典型定制：谓词实现"非血量条件"（如 `ctx.LastDamage >= 500` 只响应大伤害）；回调在变身前换外观（`ModEntityAnimationApi.SetBodyAnimation(ctx.Plant, ...)`）、按条件否决（`ctx.Cancel = true`）或改成其他目标卡种。谓词与回调可同设：共享同一上下文实例，谓词先评估（false 则回调不执行）。

### 原版缝（统一伤害管道）

缝在 `ModPlantDamageApi.Apply`：扣血并写入 `HealthAfter` 之后检查。游戏内全部掉血路径（僵尸啃食、子弹/溅射命中、状态 DoT、特殊伤害）都走该管道（见 `ModPlantDamageApi` 头注释），因此缝是精确的——把血量打到阈值以下的**第一次伤害**即触发；秒杀类交互（巨人砸毁/载具碾压的 `SquishAllInSquare`）不扣血、不触发。

触发时引擎写 `mSeedType = TransformToSeedType`，同步目标定义的 `mSubclass`：Chomper 目标置 `STATE_READY`；樱桃炸弹/火爆辣椒目标置 `mDoSpecialCountdown=100`；其余目标默认重置为 `STATE_NOTREADY`（`SEED_SQUASH` 由此进入起跳前状态，随后 `UpdateSquash` 完整序列：索敌/判定框/1800 伤害/升空弧线/震屏尘土音效/死亡）。引擎每 tick 分派从下一 tick 起按新卡种进入目标状态机分支，MOD 零序列代码。变身后卡种已改变，同一植物不会再次触发（天然一次性）。

### 为什么必须在引擎缝内做

`Lawn.Plant` 是 internal——外部 MOD 程序集读不到 `mPlantHealth`/`mSeedType`，也无法写入。`PlantTakingDamage` 事件派发在扣血**之前**（`HealthAfter` 恒为 0 不可读），也不适合做阈值判定。因此检测与变身都在引擎缝内完成，MOD 只注册数据。

### 外观与 reanim

变身只改行为分派与判定框/伤害标志（均随 `mSeedType`）；不改卡槽与存档，也不立即替换主体 reanim。目标卡种的动画轨道若不在源卡种 reanim 上（如倭瓜的 `anim_jumpup`），`PlayBodyReanim` 经 `FindTrackIndex` **安全回退第 0 号轨道（默认层）**、不抛异常——植物保持自身外形完成全部代码驱动的运动/特效/音效（无姿势变化、有完整碾压效果）。需要外观变化时 MOD 另用 `ModEntityAnimationApi` 换动画。注意：植物存档只保存 `mSeedType`；变身后存档/读档会按目标卡种重建外观，与变身当时保持源外观不同。

### 示例（高坚果残血变身）

```csharp
ModPlantTransformRegistry.Register(new ModPlantTransformOverride
{
    Id = "tallnut_squash",
    SeedType = (int)SeedType.SEED_TALLNUT,
    TransformToSeedType = (int)SeedType.SEED_SQUASH,
    HealthThreshold = 300,
});
```

自定义触发 + 变身时换倭瓜外观（回调在默认动作前执行，可用 object 门面操作 internal 植物）：

```csharp
ModPlantTransformRegistry.Register(new ModPlantTransformOverride
{
    Id = "tallnut_squash_fx",
    SeedType = (int)SeedType.SEED_TALLNUT,
    TransformToSeedType = (int)SeedType.SEED_SQUASH,
    HealthThreshold = 300,
    // 只响应单次 ≥500 的大伤害（替代纯阈值条件）：
    ShouldTransform = ctx => ctx.LastDamage >= 500,
    OnTransform = ctx =>
    {
        // 变身前把主体动画换成倭瓜（外观定制；失败静默，不影响默认变身动作）：
        ModEntityAnimationApi.SetBodyAnimation(ctx.Plant, "squash");
    },
});
```

## 5. ModVanillaMechanicsRegistry（原版机制类改造）

单文件 `Modding/Board/Combat/ModVanillaMechanicsRegistry.cs` 集中定义多组互相独立的"原版机制类改造"缝，均与上述注册表同约定（owner 作用域、`owner:local` Id 归一化、`HasAny` 短路、按 owner 清理）。植物核心类型 `Lawn.Plant` / `Lawn.Zombie` 为 internal，故判定与改造都在引擎缝内完成，MOD 只注册数据。

### 5.1 ModGargantuarSmashRegistry（巨人砸击改造）

`Register(ModGargantuarSmashOverride)` 按卡种把巨人/红眼的砸击从"一击秒杀"改为"伤害结算"：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（含自定义植物种子），必填（`>= 0`） |
| `SmashDamage` | int? | 砸击对植物造成的伤害（替代原版一击秒杀）。**必填、非负** |
| `ReflectDamage` | int? | 每次砸击反伤巨人的血量；`null` 不反伤。非负 |
| `ReflectDamageFlags` | int? | 反伤 `TakeDamage` 标志（默认 `32U`）；须 `>= 0` |
| `SmashDamageFlags` | int? | 砸击植物时传给 `ModPlantDamageApi.Apply` 的标志（默认 `0U`）；须 `>= 0` |
| `TransformOnLethalSeedType` | int? | 致命一击的变身目标卡种：本次砸击会把植物打到血量≤0 时不死亡而是变身为此卡种（血量保持变身前正值）。`null`/负值表示致命时照常死亡。`>= -1` |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

**原版缝**：`Zombie.UpdateZombieGargantuar` 的 `PHASE_GARGANTUAR_SMASHING` 分支（覆盖普通+红眼巨人）。注册后：巨人按 `ReflectDamage` 反伤（`TakeDamage(x, ReflectDamageFlags ?? 32U)`）→ 植物按 `SmashDamage` 经 `ModPlantDamageApi.Apply(..., SmashDamageFlags ?? 0U)` 扣血（掉血≤0 由 `Plant.Update` 原生 `Die`）；致命（`当前血量 - SmashDamage <= 0`）且配置了 `TransformOnLethalSeedType` 则写 `mSeedType` + 重置 `STATE_NOTREADY`（血量保持变身前正值）。未注册卡种沿用原版分支（地刺王尖刺 `SpikeRockTakeDamage` / 其余 `SquishAllInSquare` 秒杀）。"致命一击"判定用注册时的原始 `SmashDamage` 比较（不预扣状态减伤）。

```csharp
// 示例：地刺王 16200 血受砸 1800（9 击）；高坚果受砸 1800、第 5 击致命变倭瓜
ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride
{
    Id = "spikerock_smash",
    SeedType = (int)SeedType.SEED_SPIKEROCK,
    SmashDamage = 1800,
    ReflectDamage = 20,
});
ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride
{
    Id = "tallnut_smash",
    SeedType = (int)SeedType.SEED_TALLNUT,
    SmashDamage = 1800,
    ReflectDamage = 20,
    TransformOnLethalSeedType = (int)SeedType.SEED_SQUASH,
});
```

### 5.2 ModMagnetTargetRegistry（磁力菇选目标过滤）

`Register(ModMagnetTargetOverride)` 注册头盔屏蔽位掩码（**并集语义**，不做同卡种单胜出仲裁）：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ExcludeHelmTypeMask` | int | 屏蔽的头盔类型位掩码：`1 << (int)HelmType` 的按位或。佩戴被屏蔽头盔的僵尸整体不进入磁力菇候选。与 `ExcludeZombieTypes` 至少填一项，`>= 0` |
| `ExcludeZombieTypes` | int[]? | 按僵尸类型整体屏蔽（`ZombieType` 枚举值数组，可选）；与 `ExcludeHelmTypeMask` 取并集。非空数组时允许 `ExcludeHelmTypeMask = 0`；元素须合法、数组不能为空 |
| `Priority` | int | 保留字段（过滤规则为并集语义、不参与裁决），默认 0 |

**原版缝**：`Plant.UpdateMagnetShroom` 的选目标循环（候选有效性检查之后、特殊阶段分支之前）。被屏蔽僵尸整体跳过——磁力菇转而锁定次近可吸目标，不会"空吸"。仅影响磁力菇（`SEED_MAGNETSHROOM`），金磁铁（`UpdateGoldMagnetShroom`）不受影响。未注册时 `HasAny` 短路。

```csharp
// 示例：磁力菇吸不走大爷（橄榄球僵尸）的头盔
ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride
{
    Id = "magnet_no_football",
    ExcludeHelmTypeMask = 1 << (int)HelmType.HELMTYPE_FOOTBALL,
});
```

### 5.3 ModChomperRegistry（大嘴花吞噬改造）

`Register(ModChomperOverride)` 按卡种改造大嘴花的吞噬规则与消化时间：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（大嘴花，含自定义植物种子），必填（`>= 0`） |
| `BiteInsteadOfSwallowZombieTypes` | int[] | "啃咬而不吞噬"的僵尸类型集合（`ZombieType` 枚举值数组）。命中的僵尸不被秒杀、改为造成 `BiteDamage` 啃咬伤害。`null` 沿用原版集合 `{巨人, 红眼巨人, 僵王}`。元素非负 |
| `BiteDamage` | int? | 啃咬而不吞噬时的单次伤害（默认 40，须 `>= 0`） |
| `DigestionCountdown` | int? | 消化倒计时初值（`STATE_CHOMPER_DIGESTING` 的 `mStateCountdown`），单位与引擎充能计数一致（100≈1 秒）。`null` 沿用原版 4000。设置时须 > 0 |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

**原版缝**：`Plant.UpdateChomper` 两处。① 吞噬规则（`STATE_CHOMPER_BITING` 倒计时结束）：注册了啃咬集合时按集合判定——命中→啃咬、未命中→吞噬；未注册或集合为 `null` 时沿用原版 `{巨人, 红眼巨人, 僵王}`。② 消化倒计时（进入 `STATE_CHOMPER_DIGESTING`）：`mStateCountdown` 初值取覆盖值，未注册时原版 4000。**三态语义**（关键）：`TryGetBiteInsteadOfSwallowTypes` 区分"改造定义了集合"与"无改造/集合为 null"——前者返回 `true`（调用方按集合判定，僵尸不在集合也不会误回退原版啃咬集合），后者返回 `false`（调用方沿用原版）。示例"前方 2.5 格"攻距属区域位掩码（`GetDamageRangeFlags`，大嘴花=9）改造，不在本缝范围。

```csharp
// 示例：大爷改啃咬 40/次、僵王改为可吞、消化 25 秒
ModChomperRegistry.Register(new ModChomperOverride
{
    Id = "chomper_football_boss",
    SeedType = (int)SeedType.SEED_CHOMPER,
    BiteInsteadOfSwallowZombieTypes = new int[]
    {
        (int)ZombieType.ZOMBIE_GARGANTUAR,
        (int)ZombieType.ZOMBIE_REDEYE_GARGANTUAR,
        (int)ZombieType.ZOMBIE_FOOTBALL,
    },
    DigestionCountdown = 2500,
});
```

### 5.4 ModSunShroomRegistry（阳光菇成长与产量）

`Register(ModSunShroomOverride)` 按卡种改造阳光菇的成长时间与状态相关产量：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（阳光菇，含自定义植物种子），必填（`>= 0`） |
| `GrowthCountdown` | int? | 幼苗期（`STATE_SUNSHROOM_SMALL`）成长倒计时初值，单位与引擎充能计数一致（100≈1 秒）。`null` 沿用原版 12000（120 秒）。设置时须 > 0 |
| `SmallSunCoinType` | int? | 幼苗期阳光币种（`CoinType` 枚举值）。`null` 沿用原版 `COIN_SMALLSUN`（15）。示例幼苗产 25 → `COIN_SUN` |
| `BigSunCoinType` | int? | 成熟期（`STATE_SUNSHROOM_BIG`）阳光币种（`CoinType` 枚举值）。`null` 沿用原版 `COIN_SUN`（25）。示例成熟产 50 → `COIN_LARGESUN` |
| `SmallSunDropCount` / `BigSunDropCount` | int? | 幼苗期/成熟期每次产出的阳光币数量（默认 1，须 `> 0`） |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

`GrowthCountdown / SmallSunCoinType / BigSunCoinType / SmallSunDropCount / BigSunDropCount` 至少填一项，否则注册被拒。

**原版缝**：两处。① **成长倒计时缝**：`Plant` 初始化阳光菇分支（`STATE_SUNSHROOM_SMALL` 的 `mStateCountdown = 12000` 之后），注册了 `GrowthCountdown` 覆盖时使用覆盖值。② **产量缝**：`Plant.UpdateProductionPlant` 的阳光菇掉落分支（`SEED_SUNSHROOM`），按植物当前状态（幼苗/成熟）经 `TryGetProductionCoin` 选币种。**状态独立回退**：某状态未设币种覆盖（`null`）时，该状态回退原版币种（幼苗 `COIN_SMALLSUN` / 成熟 `COIN_SUN`），不会被另一状态的覆盖误改；成长倒计时同理（只覆盖产量时成长时间不变）。未注册时 `HasAny` 短路。注意：本缝与 `ModPlantStatsRegistry` 的 `SunCoinType`（单币种、整链替换）互斥——若某卡种同时注册了两者，`TryGetSunDrop` 先命中、阳光菇状态分支不再执行。

```csharp
// 示例：阳光菇成长 90 秒、幼苗产 25、成熟产 50
ModSunShroomRegistry.Register(new ModSunShroomOverride
{
    Id = "sunshroom_growth",
    SeedType = (int)SeedType.SEED_SUNSHROOM,
    GrowthCountdown = 9000,
    SmallSunCoinType = (int)CoinType.COIN_SUN,
    BigSunCoinType = (int)CoinType.COIN_LARGESUN,
});
```

### 5.5 ModJalapenoRegistry（整行效果改造，火爆辣椒等）

`Register(ModJalapenoOverride)` 按卡种把火爆辣椒/自定义整行植物的效果数据化：默认仍可走原版灰烬即死；注册后改为伤害结算，并可按需配置行范围、伤害标志、冻结/减速/任意状态、清状态、梯子与倒伏植物开关。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（火爆辣椒，含自定义植物种子），必填（`>= 0`） |
| `Damage` | int | 对受影响僵尸造成的伤害，必填（`>= 0`）。替代原版"低于 1800 血即死、否则扣 1800"的灰烬即死；默认沿用灰烬伤害标志，可被 `DamageFlags` 覆盖 |
| `FreezeTicks` | int? | 伤害后仍存活的僵尸被冻结的时长（100≈1 秒）。`null` 或 `<= 0` 不冻结。设置时须 > 0 |
| `RowRange` | int | 效果波及的上下行数（0=仅当前行，1=上下各一行）；默认 0，负值拒绝 |
| `DamageFlags` | int? | 覆盖 `TakeDamage` 标志位（如 18=灰烬+溅射）；`null` 沿用防具优先归一后的灰烬标志；须 `>= 0` |
| `FreezeStatusId` | string | 冻结状态 Id（须已注册）；空/未设沿用 `ModStatusRegistry.ZombieFreezeStatusId` |
| `SlowTicks` | int? | 伤害后对幸存者追加的纯减速 tick（`ApplyChill`）；`null`/`<=0` 不施加；须 `> 0` |
| `StatusEffectId` | string | 伤害后对幸存者追加的任意已注册僵尸状态 Id；空 = 不施加 |
| `StatusDurationTicks` | int? | `StatusEffectId` 持续 tick；`null` 用状态定义默认时长，设置时须 `> 0` |
| `ClearColdEffects` | bool | 伤害前是否清除目标既有寒冷/冰封效果；默认 `false` |
| `DestroyLadders` | bool | 是否销毁受影响行上的梯子；默认 `true`（原版行为） |
| `AffectHostilePlants` | bool | 是否同时影响受影响行上倒戈到僵尸阵营的魅惑植物；默认 `true`（原版行为） |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

`SeedType`、`Damage` 必填；其余为可选扩展字段，未设置时保持原版火爆辣椒语义。

**原版缝**：`Plant.BurnRow`（火爆辣椒及使用该整行效果的卡种）。循环外查询一次配置（`ModJalapenoRegistry.HasAny` 短路热路径），按 `RowRange` 筛选受影响行（Boss 视为当前行），命中僵尸改走"可选清状态 → `TakeDamage(Damage, DamageFlags ?? 归一灰烬标志)` → 幸存者冻结/减速/任意状态"；未注册卡种沿用原版 `RemoveColdEffects()` + `ApplyBurn()`。梯子与倒伏植物分别由 `DestroyLadders` / `AffectHostilePlants` 控制；Boss 冰球按行范围清理。`FreezeStatusId` 与 `StatusEffectId` 允许任意已注册状态，不再绑定特定 95 玩法。

```csharp
// 示例：整行 1000 伤害 + 幸存者冻结 7 秒（火爆辣椒）
ModJalapenoRegistry.Register(new ModJalapenoOverride
{
    Id = "jalapeno_ice_blast",
    SeedType = (int)SeedType.SEED_JALAPENO,
    Damage = 1000,
    FreezeTicks = 700,
});
```

### 5.6 ModKernelPultRegistry（黄油命中效果改造）

`Register(ModKernelPultOverride)` 把玉米投手投出的黄油从“眩晕僵尸”改为“冰冻并减速僵尸”（全局配置——黄油投射物 `PROJECTILE_BUTTER` 唯一由玉米投手产生，故不区分卡种）：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `FreezeTicks` | int | 黄油命中后僵尸被冰冻的时长，单位与引擎充能计数一致（100≈1 秒）。必填、须 `> 0`。替代原版黄油眩晕（`mButteredCounter=400`）。原需求未给精确时长，占位 400（与原版黄油眩晕一致，待校准） |
| `FreezeStatusId` | string | 冻结状态 Id（须已注册）；空/未设沿用 `ModStatusRegistry.ZombieFreezeStatusId` |
| `SlowTicks` | int? | 冻结后追加的纯减速 tick（`ApplyChill`）；`null`/`<=0` 不施加；须 `> 0` |
| `StatusEffectId` | string | 命中后追加的任意已注册僵尸状态 Id；空 = 不施加 |
| `StatusDurationTicks` | int? | `StatusEffectId` 持续 tick；`null` 用状态定义默认时长，设置时须 `> 0` |
| `Priority` | int | 优先级，默认 0；全局仅胜出条目生效 |

`FreezeTicks` 必填且 `> 0`。

**原版缝**：`Projectile.DoImpact` 的黄油命中分支（`PROJECTILE_BUTTER`，玉米投手专属黄油；伤害仍按原版黄油结算）。循环外经 `ModKernelPultRegistry.HasAny` 短路热路径，命中僵尸改走“冰冻并减速”：施加原版僵尸冰冻镜像状态 `ModStatusRegistry.ApplyStatus(zombie, ZombieFreezeStatusId, FreezeTicks, 1, this)`（设冰冻定身 `mIceTrapCounter` 并附带减速 `mChilledCounter`，不重造冰冻轮子；与火爆辣椒冰爆 §5.5 共用同一镜像状态）；未注册时沿用原版 `theZombie.ApplyButter()`（眩晕）。注：冰冻镜像状态命中时经原版 `HitIceTrap` 附带少量冰霜伤害（与火爆辣椒冰爆一致）；“随防具机制改变攻击优先判定防具”属全局防具机制，另行批次处理。

```csharp
// 示例：玉米投手黄油——命中改为冰冻并减速（占位 4 秒，待校准）
ModKernelPultRegistry.Register(new ModKernelPultOverride
{
    Id = "kernelpult_butter_freeze",
    FreezeTicks = 400,
});
```

### 5.7 ModPotatoMineRegistry（土豆地雷出土与爆炸改造）

`Register(ModPotatoMineOverride)` 按卡种改造土豆地雷的出土（arming）时间与爆炸范围：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（土豆地雷，含自定义植物种子），必填（`>= 0`） |
| `EmergeCountdown` | int? | 出土（arming）倒计时初值，单位与引擎充能计数一致（100≈1 秒）。`STATE_NOTREADY` 期间 `mStateCountdown` 的初值，归零后钻出地面进入待击状态。`null` 沿用原版 1500（15 秒）。示例出土 10 秒 → 1000。设置时须 > 0 |
| `ExplosionRadius` | int? | 爆炸半径（像素）：取代原版 `KillAllZombiesInRadius` 的 60，以土豆地雷自身为中心、该半径圆内僵尸受伤害。`null` 沿用原版 60。示例与樱桃炸弹相同 → 115（约 1.5 格）。设置时须 > 0 |
| `ExplosionRowRange` | int? | 爆炸波及的上下行数（0=仅本行，1=本行及上下各一行）：取代原版 `KillAllZombiesInRadius` 的 0。`null` 沿用原版 0。示例波及相邻行 → 1。设置时须 >= 0 |
| `ExplosionDamage` | int? | 爆炸伤害（默认 1800，须 `>= 0`）；`null` 沿用原版 1800 |
| `ExplosionDamageFlags` | int? | 爆炸 `TakeDamage` 标志位；`null` 沿用防具优先归一的灰烬标志；须 `>= 0` |
| `DestroyLadders` | bool | 爆炸是否顺带销毁范围内梯子；默认 `true`（原版行为） |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

`SeedType` 必填非负；`EmergeCountdown / ExplosionRadius` 设置时须 > 0，`ExplosionRowRange` 设置时须 >= 0。三项均可选，某项未设（`null`）时该项回退原版默认。

**原版缝**：两处，互相独立、各自回退。① **出土倒计时缝**：`Plant` 初始化土豆地雷分支（`STATE_NOTREADY` 的 `mStateCountdown = 1500` 之后），经 `TryGetEmergeCountdown` 取出土倒计时，未注册或该字段未设时沿用原版 1500。② **爆炸范围缝**：`Plant.DoSpecial` 的土豆地雷爆炸分支（`PlaySample(SOUND_POTATO_MINE)` 之后），经 `TryGetExplosionConfig` 取半径/行范围/伤害/伤害标志/清梯子开关并传入 `KillAllZombiesInRadius`（该函数新增可选参数，原调用方默认保持 1800、归一灰烬标志、清梯子）；未注册或对应字段未设时沿用原版默认 60 / 0 / 1800 / 归一灰烬标志 / 清梯子。两处查询在 `HasAny` 短路时零开销。示例阳光 50 / 冷却 30s / 开局 20s 已在卡槽数值表（`ModSeedPacketStatsRegistry`）注册。注：灰烬标志默认仍经 `ModArmorPriorityRegistry.NormalizeAshFlags` 归一；具体梯子/灰烬行为可由上述字段独立配置。

```csharp
// 示例：土豆地雷出土 10 秒、爆炸半径与樱桃炸弹相同（115、波及相邻行）
ModPotatoMineRegistry.Register(new ModPotatoMineOverride
{
    Id = "potatomine_emerge_blast",
    SeedType = (int)SeedType.SEED_POTATOMINE,
    EmergeCountdown = 1000,
    ExplosionRadius = 115,
    ExplosionRowRange = 1,
});
```

### 5.8 ModScaredyShroomRegistry（胆小菇躲藏状态改造）

`Register(ModScaredyShroomOverride)` 按卡种把胆小菇从"躲藏后仍会被啃"改为"躲藏后僵尸无视"：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（胆小菇，含自定义植物种子），必填（`>= 0`） |
| `HideStatusId` | string | 躲藏期间施加给该植物的状态 Id，必填非空。须已注册且携带 `ModStatusDefinition.IgnoredByZombieTargeting = true`；引擎在胆小菇进入躲藏时施加、离开躲藏时移除 |
| `HideStatusDurationTicks` | int? | 躲藏状态施加时长（100≈1 秒）；`null` 沿用默认 `HideStatusDurationTicks`（离开躲藏时由状态机主动移除）；设置时须 `> 0` |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

`SeedType` 必填非负；`HideStatusId` 必填非空。

**原版缝**：`Plant.UpdateScaredyShroom` 的躲藏状态机（`STATE_READY` → `LOWERING` → `SCARED` → `RAISING` → `READY`）。进入躲藏（`READY`→`LOWERING`）时经 `TryGetHideStatusId` 取出状态 Id 并对该植物 `ApplyStatus`（时长取 `HideStatusDurationTicks` 字段覆盖或默认大额定值，实际由状态机在离开躲藏时移除）；离开躲藏（`RAISING`→`READY`）时 `RemoveStatus`。僵尸索敌缝 `Zombie.CanTargetPlant` 查到 `IgnoredByZombieTargeting` 标志即跳过此植物（不啃食、不碾压，径直走过；`FindPlantTarget` 与 `CheckSquish` 共用此闸门）。未注册卡种沿用原版（躲藏仍会被啃）。示例阳光/冷却与原版一致，不注册。注：该状态须由 MOD 自行注册（如 `my_mod:scaredy_hide_ignore`，`TargetEntity=Plant`、`IgnoredByZombieTargeting=true`）。

```csharp
// 示例：胆小菇躲藏时僵尸无视（先注册携带 IgnoredByZombieTargeting 的状态，再绑定卡种）
ModStatusRegistry.RegisterStatus(new ModStatusDefinition
{
    Id = "my_mod:scaredy_hide_ignore",
    Name = "示例·胆小菇躲藏被僵尸无视",
    TargetEntity = ModStatusTarget.Plant,
    DurationTicks = 1000000, // 引擎施加时覆盖为躲藏全程时长，离开躲藏即移除
    IgnoredByZombieTargeting = true
});
ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride
{
    Id = "scaredy_shroom",
    SeedType = (int)SeedType.SEED_SCAREDYSHROOM,
    HideStatusId = "my_mod:scaredy_hide_ignore",
});
```

### 5.9 ModPlantAttackRangeRegistry（植物攻击范围改造）

`Register(ModPlantAttackRangeOverride)` 按卡种改造植物的前方攻击范围（索敌距离）：

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `SeedType` | int | 目标卡种（含自定义植物种子），必填（`>= 0`） |
| `ForwardWidth` | int? | 前方攻击宽度（像素），可选。覆盖 `GetPlantAttackRect` 返回矩形的宽度（保留原版 `mX`/`mY`/`mHeight`）；`null` 沿用原版宽度；1 格 = 80 像素。设置时须 `> 0` |
| `XOffset` / `YOffset` | int? | 相对原版攻击矩形的 X/Y 偏移（像素，可负）；默认 0 |
| `Width` / `Height` | int? | 攻击矩形宽/高覆盖（像素）；`null` 保持原版；`Width` 与 `ForwardWidth` 同设时 `Width` 优先；设置时须 `> 0` |
| `Priority` | int | 优先级，默认 0；同卡种仅胜出条目生效 |

`SeedType` 必填非负；`ForwardWidth / Width / Height` 设置时须 `> 0`；`XOffset / YOffset` 可任意。任一项未设时该项保持原版几何。

**原版缝**：`Plant.GetPlantAttackRect` 公共包装器。先计算原版矩形（`GetVanillaPlantAttackRect`，保留各卡种原版几何），再按卡种经 `TryGetRectOverride`（X/Y 偏移 + 宽高，优先）或 `TryGetForwardWidth`（仅改宽度）查询覆盖。索敌缝 `FindTargetZombie` / `FindSquashTarget` 以 `GetRectOverlap(攻击矩形, 僵尸矩形)` 判定命中；范围伤害缝（大喷菇/忧郁菇/地刺的 `DoRowAreaDamage`）同样读取该矩形并保留原版同行判定。未注册卡种沿用原版矩形。典型用途：大嘴花 `ForwardWidth=200` → 前方 2.5 格；大喷菇 `ForwardWidth=900` → 正前方整行（棋盘宽 800 像素）；也可用 `XOffset/YOffset/Width/Height` 精确构造任意攻击矩形。

```csharp
// 示例：大嘴花攻击范围前方 2.5 格（2.5 × 80 = 200 像素）
ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride
{
    Id = "chomper_range",
    SeedType = (int)SeedType.SEED_CHOMPER,
    ForwardWidth = 200,
});
// 示例：大喷菇攻击整行（保留原版 mX+60 与同行判定）
ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride
{
    Id = "fume_row",
    SeedType = (int)SeedType.SEED_FUMESHROOM,
    ForwardWidth = 900,
});
```

### 5.10 ModBloverRegistry（三叶草增强改造）

`Register(ModBloverOverride)` 是「全局单一胜出」机制（与属性覆盖同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序 / 同优先级后注册胜、按 owner 清理），配置三叶草（`SEED_BLOVER`）使用时在原版效果（吹走气球僵尸 / 清雾 / 音效）之外追加的效果：全屏伤害、吹帽、额外吹走与额外减速。多条注册时仅优先级最高（同优先级后注册）者生效。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ScreenDamage` | int | 全屏伤害（`>= 0`；0 = 无伤害，默认）。示例为 50（2.5 颗豌豆）；走 `Zombie.TakeDamage` 原版管线（盾→盔→本体顺序，天然符合"植物攻击优先判定防具"；报纸暴怒无敌帧 / 玩偶匣爆弹免疫天然生效） |
| `ScreenDamageFlags` | int? | 全屏伤害的 `TakeDamage` 标志位（默认 0）；须 `>= 0` |
| `FogBlownTicks` | int | 迷雾吹散时长（逻辑 tick，`>= 0`；0 = 缺省沿用原版 4000 ≈ 40s）。示例 60s ≈ 6000 |
| `SlowTicks` | int | 减速时长（逻辑 tick，**必填 `> 0`**）。1000 = 原版豌豆冰冻减速时长（速度 ×0.4） |
| `RemoveConeHats` | bool | `true` = 吹掉场上所有僵尸的路障（交通锥）帽子 |
| `BlowAwayRules` | List | 额外吹走规则列表（`null`/空 = 无；气球僵尸由原版 `IsFlying` 覆盖，无需注册）。命中置 `mBlowingAway`（原版机制：每帧 +30 像素、x>850 时 `DieWithLoot`） |
| `SlowRules` | List | 额外减速规则列表（`null`/空 = 无）。走 `Zombie.ApplyChill(int ticks)`（`mChilledCounter` 机制、`CanBeChilled` 门控——出土 / 隧道中等状态被门控自然排除，符合"出土后"语义） |
| `Priority` | int | 优先级，默认 0；全局仅胜出条目生效 |

规则列表元素 `ModBloverZombieRule`：`ZombieType`（必填，有效枚举值）、`Phases`（`null`/空 = 任意相位）、`WhenBouncing`（`true` = 追加要求 `IsBouncingPogo()`，与相位 AND）、`LinkedSlowZombieType`（`-1` = 无；`>= 0` 时命中此规则同时减速该类型所有僵尸——舞王↔伴舞联动）。注册时深拷贝快照，注册后改原定义不影响已生效配置。

**原版缝**：`Plant.DoSpecial` `SEED_BLOVER` 分支、`BlowAwayFliers`（原版气球吹走 / 迷雾 4000 / 音效照旧）之后，`HasAny` 短路；命中后按 迷雾时长覆盖 → 全屏伤害 → 吹帽 → 额外吹走 → 额外减速（含联动减速）执行。未注册时行为与原版完全等价。

```csharp
// 示例：三叶草增强——全屏 50 伤害 + 吹帽 + 迷雾 60s + 额外吹走/减速名单
ModBloverRegistry.Register(new ModBloverOverride
{
    Id = "clover_enhanced",
    ScreenDamage = 50,
    FogBlownTicks = 6000,
    SlowTicks = 1000,
    RemoveConeHats = true,
    BlowAwayRules = new List<ModBloverZombieRule>
    {
        new ModBloverZombieRule { ZombieType = (int)ZombieType.ZOMBIE_POGO, WhenBouncing = true },
        new ModBloverZombieRule { ZombieType = (int)ZombieType.ZOMBIE_POLEVAULTER, Phases = new int[] { (int)ZombiePhase.PHASE_POLEVAULTER_IN_VAULT } },
    },
    SlowRules = new List<ModBloverZombieRule>
    {
        new ModBloverZombieRule { ZombieType = (int)ZombieType.ZOMBIE_BACKUP_DANCER, LinkedSlowZombieType = (int)ZombieType.ZOMBIE_DANCER },
    },
});
```

已知占位：蹦极僵尸移动在原版早退，减速对其无实效；小鬼被巨人扔出的投掷曲线可能覆写 `mPosX`，吹走为尽力呈现。

### 5.11 ModTorchwoodConversionRegistry（火炬树桩弹道转换）

`Register(ModTorchwoodConversionOverride)` 按来源弹种配置经过火炬树桩（`SEED_TORCHWOOD`）时的弹种转换。与属性覆盖同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序且同优先级后注册胜、按 `FromProjectileType` 分桶仅胜出条目生效、按 owner 清理、`HasAny` 短路。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `FromProjectileType` | int | 来源弹种（`ProjectileType` 枚举值），必填且合法 |
| `ToProjectileType` | int | 目标弹种（`ProjectileType` 枚举值），必填、合法且不能与来源相同 |
| `ChillBypassArmorZombieTypes` | int[]? | 仅目标为 `PROJECTILE_ICEFIRE` 时可设置：冰火豌豆命中这些 `ZombieType` 时，即使防具完好也施加/刷新减速；多条规则的列表取并集；不传/空数组 = 无例外；含非法僵尸类型注册即拒绝 |
| `Priority` | int | 优先级，默认 0 |

**引擎缝**：

1. `Projectile.PeaAboutToHitTorchwood`：注册表 `HasAny` 时，只有存在转换规则的当前弹种才会被火炬树桩拦截（否则直接穿过）；保留 `mHitTorchwoodGridX != plant.mPlantCol` 的同火炬去重。未注册时退回原版（仅 PEA/SNOWPEA/僵尸心灵控制豌豆拦截）。
2. `Plant.UpdateTorchwood`：`HasAny` 时按 `TryGetConversion(当前弹种)` 命中则调用 `Projectile.ModConvertAtTorchwood` 切换弹种并接管 `mHitTorchwoodGridX`；未命中规则的弹种穿过。未注册时走原版（PEA→FIREBALL、SNOWPEA→PEA）。
3. `Projectile.ModConvertAtTorchwood`：切换弹种、挂对应视觉（目标 FIREBALL/ICEFIRE 挂火焰豌豆 reanim；SNOWPEA 挂冰豌豆拖尾；其余仅切换），同一火炬格只触发一次；因此规则可链式（PEA 经 1 火炬 → SNOWPEA，再经下一个火炬 → ICEFIRE）。
4. 冰火豌豆 `PROJECTILE_ICEFIRE`：新弹种（追加在枚举末尾，不改变既有值）基础伤害 40，`GetDamageFlags` 置 bit2（冰冻减速）与 bit6（冰火标记）；`Zombie.TakeShieldDamage` / `TakeHelmDamage` 仅在 bit6 且 `IsChillBypassAllowed(zombieType)` 为真时，允许穿透完好盾/盔施加/刷新减速（其余仍遵循 `ModArmorPriorityRegistry.BlockChillThroughIntactArmor`）。`IsChillBypassAllowed` 对所有活动规则的例外列表取并集。

```csharp
// 示例：95版冰炬树桩——豌豆→冰豌豆；冰豌豆→冰火豌豆（可直接减速二爷，扶梯/三爷仍被防具挡）
ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride
{
    Id = "torch_pea_to_snow",
    FromProjectileType = (int)ProjectileType.PROJECTILE_PEA,
    ToProjectileType = (int)ProjectileType.PROJECTILE_SNOWPEA,
});
ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride
{
    Id = "torch_snow_to_icefire",
    FromProjectileType = (int)ProjectileType.PROJECTILE_SNOWPEA,
    ToProjectileType = (int)ProjectileType.PROJECTILE_ICEFIRE,
    ChillBypassArmorZombieTypes = new int[] { (int)ZombieType.ZOMBIE_NEWSPAPER },
});
```

注意：`PeaAboutToHitTorchwood` 在 `HasAny` 时按"当前弹种是否有规则"决定是否拦截，因此若只注册 `SNOWPEA→ICEFIRE` 而希望 PEA 穿过，可不注册 PEA 规则；若注册了 PEA 规则则会拦截并转换。`PROJECTILE_ICEFIRE` 为单目标直线弹（不溅射、不移除减速），视觉复用火焰豌豆 reanim、命中粒子沿用冰豌豆溅射。

### 5.12 ModProjectileTuningRegistry（原版子弹调优：伤害/星形变轨/帧伤穿透）

`Register(ModProjectileTuningOverride)` 对原版 `ProjectileType` 做数据化调优，无需新增自定义弹种即可改造原版植物子弹。与属性覆盖同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序且同优先级后注册胜出、按 owner 清理、`HasAny` 短路。`ProjectileType` 必填；`Damage` / `StraightenAfterAgeTicks` / 帧伤配置至少一项。`RequiredMotionType` 可选：设置后仅匹配该 `ProjectileMotion`，未设置 = 任意弹道通配；同一弹种的精确弹道规则优先于通配规则（精确规则整体胜出，不与通配字段合并）。

| 字段 | 类型 | 语义 |
| --- | --- | --- |
| `ProjectileType` | int | 目标弹种（`ProjectileType` 枚举值），必填 |
| `RequiredMotionType` | int? | 可选：仅当子弹当前 `mMotionType` 匹配时生效；`null` = 通配 |
| `Damage` | int? | 基础伤害覆盖（`>= 0`）；`null` 沿用原版 `ProjectileDefinition.mDamage`。命中时经 `GetEffectiveDamage(弹种, 弹道, 原值)` 读取 |
| `LifetimeTicks` | int? | 弹体寿命上限（tick，`> 0`）：超过即销毁；`null` 不按寿命销毁 |
| `IgnoreZombieRow` | bool | `true` 时忽略发射行标记，按实际坐标跨行命中；默认 `false` |
| `AddDamageFlags` | int? | 命中时按位或进 `GetDamageFlags` 的伤害标志（如 `4`=冰冻减速 bit2、`16`=灰烬 bit4 或任意组合）；`null`/0 不改 |
| `Effects` | `List<ModProjectileEffectRule>`? | 命中僵尸后按顺序施加的任意状态列表；每条含 `StatusEffectId`（必填，须为已注册且 TargetEntity=Zombie/Both 的状态）、`DurationTicks`（可选 `>0`）、`Stacks`（可选 `>0`）、`ZombieTypes`（可选目标类型过滤）。空/null=无 |
| `StraightenAfterAgeTicks` | int? | `MOTION_STAR` 变轨弹龄（`> 0`）：达到后 `mVelY=0`、`mVelX=StraightenSpeedX`、`mRow` 锁定当前行并刷新影子高度；`null` 不变轨 |
| `StraightenSpeedX` | float? | 变轨后的水平速度（默认 3.33，须有限且 `> 0`）；设置时必须同时设置 `StraightenAfterAgeTicks` |
| `FrameDamagePerTick` | int? | 帧伤每 tick 伤害（必填 `> 0` 才启用帧伤）；`null` 不启用 |
| `FrameDamageTotal` | int? | 帧伤总预算（默认 64，须 `>= FrameDamagePerTick`）；预算耗尽后不再造成伤害/附着，但弹体不销毁，继续飞行直到越界 |
| `FrameDamageMaxTargets` | int? | 帧伤最多命中目标数（默认 1，范围 1~16） |
| `RetargetAfterTarget` | bool | 目标提前死亡且预算未尽时：`true` 重新追踪下一个目标（香蒲），`false` 保持直行继续穿透（仙人掌）；仅启用帧伤时有效 |
| `Priority` | int | 优先级，默认 0 |

**引擎缝**：

1. **伤害缝**：`Projectile.DoImpact` 直接命中与 `Projectile.DoSplashDamage` 基础伤害计算处，读取 `GetEffectiveDamage(mProjectileType, mMotionType, 原版值)`；未注册/该规则未设 `Damage` 时返回原版值。
1b. **寿命/行/标志/附加效果缝**：`Projectile.Update` 读取 `LifetimeTicks` 到期销毁；`IgnoresZombieRowForCollision` 读取 `IgnoreZombieRow` 决定是否跨行命中；`GetDamageFlags` 按位或 `AddDamageFlags`；`Projectile.DoImpact`（直接命中/帧伤首次附着）与 `Projectile.DoSplashDamage`（每个溅射目标）在伤害结算后调用 `ModProjectileTuningRegistry.ApplyEffects`，对存活目标逐条 `ModStatusRegistry.ApplyStatus`（支持任意已注册状态、层数、时长与目标类型过滤）。
2. **星形变轨缝**：`Projectile.UpdateNormalMotion` 的 `MOTION_STAR` 分支。`TryGetStraighten(弹种, 弹道)` 命中后，当 `mProjectileAge >= StraightenAfterAgeTicks`，将 `mVelY` 归零、`mVelX` 设为 `StraightenSpeedX`（默认 3.33）、`mRow` 改为当前 Y 所在行并更新 `mShadowY`；随后按常规 `MOTION_STAR` 位移与碰撞检测。目标在变轨前飞出屏幕仍由原版越界检测销毁。
3. **帧伤缝**：`Projectile.DoImpact` 顶部（目标非空）→ `ModStickyTryHit`；`Projectile.UpdateMotion` 顶部 `mModStickyActive` → `ModStickyUpdate`。命中时弹体附着目标（不再走原版一次伤害），每 tick 经 `ModZombieDamageApi.Damage(z, tickDamage, Projectile, this, GetDamageFlags(z))` 扣血并累计预算。**帧伤弹唯一销毁条件是超出屏幕**：预算耗尽、命中目标数达上限、目标消失/死亡、无下一个目标均**不销毁**，预算/目标数限制只让弹体停止附着/停止造成伤害，解除附着后保持 `MOTION_STRAIGHT` 继续飞行直到越界。目标在预算未耗尽且未达目标上限时死亡：`RetargetAfterTarget=false` 保持直行（由正常碰撞寻找下一个目标），`true` 则 `MOTION_HOMING` 追踪最近存活僵尸（跳过魅惑/死亡/不可受击目标），到达后继续消耗剩余预算；无下一个目标时同样直行至越界。帧伤弹不存档运行时附着状态（读档回退为普通飞行弹）。

**全弹种越界剔除**：`Projectile.Update` 在 `UpdateMotion` 之后统一调用 `ModIsOffscreen()`（每弹每 tick 仅一次，热路径只有少量浮点比较；右界在 `ProjectileInitialize` 时缓存，不再每 tick 查询 `Board/ModMapRegistry`；原 `CheckForCollision` 的 X/星形 Y 重复检测已移除）：左右越界（`mPosX > 缓存的 WorldRightPixel+40` 或 `mPosX + mWidth < 0`）立即销毁；普通弹 `renderY = mPosY + mPosZ` 越过 `0` 或 `600` 销毁；抛物线弹（`MOTION_LOBBED`，含玉米加农炮/投篮高弧线）为避免误删合法空中弧线，仅在 `renderY < -1200` 或 `> 900` 时兜底销毁。附着中的帧伤弹同样经过该统一检查，越界即 `Die()`。

```csharp
// 示例：95版杨桃（40伤害 + 飞行约2格后改直线）
ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride
{
    Id = "starfruit_40_straight",
    ProjectileType = (int)ProjectileType.PROJECTILE_STAR,
    Damage = 40,
    StraightenAfterAgeTicks = 48,   // 48 tick × 3.33 ≈ 160px = 2 格
});
// 示例：仙人掌与香蒲共用 PROJECTILE_SPIKE，用弹道类型区分
ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride
{
    Id = "cactus_frame_pierce",
    ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE,
    RequiredMotionType = (int)ProjectileMotion.MOTION_STRAIGHT,
    FrameDamagePerTick = 1, FrameDamageTotal = 64, FrameDamageMaxTargets = 3,
});
ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride
{
    Id = "cattail_frame_homing",
    ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE,
    RequiredMotionType = (int)ProjectileMotion.MOTION_HOMING,
    FrameDamagePerTick = 1, FrameDamageTotal = 64, FrameDamageMaxTargets = 2,
    RetargetAfterTarget = true,
});
```

注意：`GetEffectiveOverride(int projectileType)` / `TryGetDamage(int, out)` / `TryGetFrameDamage(int, out...)` 等无弹道参数的查询只看通配规则；需要精确弹道规则时使用带 `motionType` 参数的重载（如 `GetEffectiveOverride(int, int)`、`TryGetFrameDamage(int, int, out...)`）。`ModProjectileTuningRegistry` 只作用于原版 `ProjectileType`（0..`NUM_PROJECTILES-1`）；自定义弹种仍走 `ModContentRegistry` 的 `ModProjectileDefinition`。

## 6. 自检

`--mod-verify` 报告中的对应自检（headless，`GetUninitializedObject` 构造实体、仅覆盖查询端与防御分支；真实种植/碾压/生产/吞噬全流程由局内行为覆盖）：

- 植物属性覆盖 API 自检（`ModPlantStatsSelfTest`，43 断言）：注册校验 / 归一化 / 优先级 / 同实例换 Id / 自定义种子 / owner 清理 / 两条缝查询端 / 多币种与权重 / 首次与后续生产间隔 / 齐射发数 / 额外发射时机。
- 植物交互豁免 API 自检（`ModPlantInteractionSelfTest`）：注册校验 / 位映射全组合 / 两条缝豁免判定 / 优先级 / 清理。
- 植物变身 API 自检（`ModPlantTransformSelfTest`）：注册校验 / 归一化 / 阈值边界与一次性 / 死株与空对象安全 / 优先级 / 清理 / 自定义谓词（替代阈值、异常隔离、上下文快照）/ 自定义回调（默认动作叠加、Cancel 否决、覆盖目标、关闭状态重置、异常隔离、谓词回调组合）。
- 原版机制改造 API 自检（`ModVanillaMechanicsSelfTest`，246 断言）：巨人砸击（含 `ReflectDamageFlags/SmashDamageFlags`） / 磁力菇（含 `ExcludeZombieTypes` 类型屏蔽与并集）/ 大嘴花（含 `BiteDamage`）/ 阳光菇（含状态相关 `SunDropCount`）/ 整行效果（`RowRange`、`DamageFlags`、`FreezeStatusId`、`SlowTicks`、`StatusEffectId` 等扩展快照）/ 黄油命中（`SlowTicks`、附加状态）/ 土豆地雷（`ExplosionDamage/Flags/DestroyLadders`）/ 胆小菇（`HideStatusDurationTicks`）/ 植物攻距（`XOffset/YOffset/Width/Height` 扩展矩形）的注册校验、回退、优先级与 owner 清理。
- 火炬树桩弹道转换 API 自检（`ModTorchwoodConversionSelfTest`，25 断言）：注册校验（null / 缺 Id / 他人 owner / 非法弹种 / 同源同目标 / 非 ICEFIRE 带例外表 / 非法僵尸类型）、归一化与查询、按源弹种分桶优先级与同优后注册胜、`TryGetConversion` 命中/未命中、`IsChillBypassAllowed` 例外表、同实例换 Id、`PROJECTILE_ICEFIRE` 伤害标记（bit2+bit6）与 SNOWPEA 对照、注销与 owner 清理；真实火炬重叠转换与防具减速由局内行为覆盖。
- 原版子弹调优 API 自检（`ModProjectileTuningSelfTest`，31 断言）：注册校验（含非法弹道类型/帧伤配置/寿命/附加效果/通配与精确弹道）、伤害覆盖、星形变轨配置、按弹道类型分别解析帧伤配置、精确弹道优先于通配、`LifetimeTicks/IgnoreZombieRow/AddDamageFlags/Effects` 扩展、同实例换 Id、注销与 owner 清理；真实星形变轨位移、帧伤逐帧扣血/穿透/再追踪与越界销毁由局内行为覆盖。
- 三叶草增强 API 自检（`ModBloverSelfTest`，27 断言）：注册校验（Id 形态 / `ScreenDamage` / `ScreenDamageFlags` / `SlowTicks` / `FogBlownTicks` / 规则 `ZombieType` 越界 / null 规则元素）、归一化、单一胜出优先级仲裁与同优后注册胜、快照隔离（深拷贝，注册后改原定义/规则/列表不可见）、同实例换 Id、注销与 owner 清理、缝查询端 `TryGetBloverConfig`。
- 原版植物生成 API 自检（`ModPlantSpawnSelfTest`）：参数防御性返回 null / 格位夹取数学。

注：各注册表自检的"未注册"负断言均使用专用自定义种子（190001 系），清理断言按 owner 作用域——独立于其他 MOD 已注册的规则，可与其他内容 MOD 共存运行。
