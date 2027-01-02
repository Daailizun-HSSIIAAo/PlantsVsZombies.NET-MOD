# 植物状态效果 API（`ModStatusRegistry` 双实体）

`ModStatusRegistry` 现在同时支持 **Zombie 与 Plant**，签名保持 `object` 实体参数兼容旧调用。

## 定义扩展

```csharp
ModStatusDefinition def = new ModStatusDefinition
{
    Id = "my_mod:frost_slow",
    Name = "霜缚迟缓",
    TargetEntity = ModStatusTarget.Plant, // Zombie / Plant / Both(默认,旧定义兼容)
    DurationTicks = 420,
    MaxStacks = 1,
    StackMode = ModStatusStackMode.Refresh,

    SpeedMultiplier = 0.5f, // 植物：作用速率(0=抑制,0.5=半速,>1=加速)；僵尸：移动速度
    DamagePerTick = 0,      // DoT（双实体，走统一伤害管线）
    HealPerTick = 0,        // 植物专属：周期回复，封顶 mPlantMaxHealth
    DamageReduction = 0f,   // 植物专属 0..1：对非 StatusEffect 伤害减伤，多状态取最强 max
    TickIntervalTicks = 50, // DamagePerTick>0 或 HealPerTick>0 且<=0 时默认50
    ApplyChill = false,     // 僵尸专属，植物忽略
    TintR = 150, TintG = 210, TintB = 255
};
ModStatusRegistry.RegisterStatus(def);
```

校验：`HealPerTick >= 0`；`DamageReduction` 必须为 `0..1` 有限数；其余既有校验不变。

## 索敌 / 无视 标志位

`ModStatusDefinition` 提供一组"能否索敌 / 是否被索敌无视"标志位，由宿主在索敌入口查询激活状态判定，不修改实体持久字段；与速度/伤害等数值字段正交，可单独或组合使用。标志位按实体类型在对应索敌入口查询，施加到错误实体类型时天然无效果（如 `IgnoredByZombieTargeting` 施加到僵尸不会让植物无视它）：

| 标志位 | 目标实体 | 语义 | 原版缝 |
| --- | --- | --- | --- |
| `BlocksPlantTargeting` | 植物 | 植物无法索敌/开火（混乱类）：选不到僵尸目标 | `Plant.FindTargetZombie` 顶部返回 null；`PlantCharmSystem` 同步跳过 |
| `BlocksZombieTargeting` | 僵尸 | 僵尸无法索敌（混乱类）：选不到任何植物目标（不啃食/不碾压/不放梯/不越过），与植物侧对称 | `Zombie.FindPlantTarget` 顶部返回 null |
| `IgnoredByZombieTargeting` | 植物 | 植物被僵尸索敌无视（躲藏/隐匿类）：僵尸选植物目标时跳过该植物（不啃食、不碾压，径直走过） | `Zombie.CanTargetPlant` 返回 false（`FindPlantTarget` 与 `CheckSquish` 共用此闸门） |
| `IgnoredByPlantTargeting` | 僵尸 | 僵尸被植物索敌无视（无形/不可选中类）：植物选僵尸目标时跳过该僵尸（不开火、不啃咬） | `Plant.FindTargetZombie` 循环内跳过 |

对应只读查询（经 `HasActiveFlag` 统一判定，实体无激活状态或无运行时表时快速短路）：

```csharp
ModStatusRegistry.IsPlantTargetingBlocked(plant);    // 植物无法索敌（既有）
ModStatusRegistry.IsZombieTargetingBlocked(zombie);  // 僵尸无法索敌（新增，与上行对称）
ModStatusRegistry.IsIgnoredByZombieTargeting(plant); // 植物被僵尸索敌无视（新增）
ModStatusRegistry.IsIgnoredByPlantTargeting(zombie); // 僵尸被植物索敌无视（新增）
```

典型用途：胆小菇躲藏时施加 `IgnoredByZombieTargeting` → 僵尸径直走过不啃食（连炮灰都当不了）；混乱/魅惑反类状态用 `BlocksPlantTargeting` / `BlocksZombieTargeting`；报纸僵尸无敌帧、无形/不可选中类僵尸用 `IgnoredByPlantTargeting` 让植物无法选中。注意：`IgnoredByPlantTargeting` 只过滤"植物主动索敌"（开火/啃咬的目标选择），不拦截已飞行中的弹道命中；如需弹道级无敌需另配合弹道穿透/命中过滤。

## 运行时 API

```csharp
ModStatusRegistry.ApplyStatus(entity, "my_mod:frost_slow", -1, 1, source);
ModStatusRegistry.RemoveStatus(entity, "my_mod:frost_slow");
ModStatusRegistry.HasStatus(entity, "my_mod:frost_slow");
ModStatusRegistry.GetStatusStacks(entity, "my_mod:frost_slow");
ModStatusRegistry.GetStatusRemainingTicks(entity, "my_mod:frost_slow");
ModStatusRegistry.GetActiveStatusIds(entity);
ModStatusRegistry.ClearStatuses(entity);
```

- `TargetEntity` 不符时 `ApplyStatus` 返回 `false` 并记日志。
- 植物作用速率经 Board 植物更新循环同构多次 `plant.Update()` 实现：`0` = 抑制（不开火/不产阳光/动画冻结），`0.5` 按帧累积减半，`2` 每帧更新两次；上限4。
- 植物 DoT 经 `ModPlantDamageApi.Damage(..., ModPlantDamageKind.StatusEffect, 状态Id, ...)`，受 `PlantTakingDamage` 订阅者异常隔离与取消语义保护。
- 植物 DoT 默认不触发受击白闪（周期效果非单次命中）；可通过 `ModPlantDamageApi.Damage(plant, amount, ModPlantDamageKind.StatusEffect, true)` 显式开启。其它伤害种类统一入口默认同步原版白色受击闪光，`Damage(plant, amount, false)` 可静默，事件可将 `ctx.ShowHitEffect` 置 false。
- 减伤在 `PlantTakingDamage` 事件之后结算；`ModPlantDamageContext.DamageReductionApplied` 记录实际适用比例；DoT（`StatusEffect`）穿透减伤。
- 着色为每帧幂重算 `形态色 × 状态色`，不会逐帧累乘变暗；到期/移除后下一帧还原形态色（无形态色则白色）。头等附件同步刷新。
- 状态为对局内临时效果，不写入原版存档；`mPlantHealth`/`mPlantMaxHealth` 变化随原版植物存档保存。

## 状态事件

```csharp
ModStatusEvents.StatusApplied += (entity, statusId, stacks, source) => { };
ModStatusEvents.StatusExpired += (entity, statusId) => { };
ModStatusEvents.StatusRemoved += (entity, statusId) => { };
```

- `StatusApplied`：施加成功且层数结算后（僵尸/植物均触发）。
- `StatusExpired`：持续时间自然归零并移除。
- `StatusRemoved`：`RemoveStatus` / `ClearStatuses` / 状态定义注销或被 owner 卸载后由 tick 管线移除。
- 逐订阅者异常隔离，与 `ModEvents` 一致。

## 只读视图

`ModPlantView` 与 `ModZombieView` 都提供：

```csharp
HasStatus(id)
GetStatusStacks(id)
GetStatusRemainingTicks(id)
GetActiveStatusIds()
```

`AddAll.Status(...)` 构建器新增 `.Target(ModStatusTarget)`、`.HealPerTick(amount, everyTicks)`、`.DamageReduction(ratio)`。

## 示例 MOD

[`Mods/Samples/PlantStatusDemo`](../Mods/Samples/PlantStatusDemo)（id `plant_status_demo`，仅作为 GitHub 示例，默认不部署）：

- 注册植物专属减速状态 `plant_status_demo:frost_slow`：持续 420 tick、`SpeedMultiplier=0.5`、蓝色着色。
- 注册新植物「霜铃花」`plant_status_demo:frost_bell`：视觉复用寒冰射手，每 600 tick 通过 `ModSceneApi.ForEachPlant` 找到同行左右两格内的其它植物并 `ApplyStatus` 施加迟缓。
- 使用：种下霜铃花，并在同行附近种攻击/产阳光植物；被减速植物开火、产阳光、动画速率降为半速并呈蓝色，到期自动恢复。霜铃花不减速自己。
