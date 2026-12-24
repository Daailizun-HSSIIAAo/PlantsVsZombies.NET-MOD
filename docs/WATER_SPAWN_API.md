# 水路（泳池行）出怪支持 API（ModPoolSpawnApi）

`Lawn.Modding.ModPoolSpawnApi` 允许 MOD 为**原版 `ZombieType`**、**自定义僵尸原型**或**精英原型**开放泳池行生成（出怪选行与进入泳池判定同步生效）。

默认不改变任何原版规则：原版仍只有普通、路障、铁桶、旗帜、潜水、海豚、植物头等既有类型可在泳池行生成；其它原版类型默认不能进入泳池行。MOD 自定义/精英原型默认沿用其宿主基础类型的规则。

自定义格子/行属性还可以按行进一步限制可生成的僵尸并覆盖默认允许/禁止策略，详见 [WORLD_EXTENSION_API.md](WORLD_EXTENSION_API.md) 的 `ModGridApi` / `ModGridSpawnApi`。两套规则独立叠加：一个候选必须同时通过水路/陆地规则、所在行所有自定义属性规则以及原版地形限制。

## 1. 原版僵尸支持水路生成

```csharp
// 允许原版坚果墙僵尸进入泳池行并在水里游泳
ModPoolSpawnApi.AllowVanillaZombieInPool(ZombieType.ZOMBIE_WALLNUT_HEAD);

// 允许原本不能下水的某原版类型，并只让它出现在泳池行
ModPoolSpawnApi.SetVanillaZombiePoolSupport(
    ZombieType.ZOMBIE_SQUASH_HEAD,
    allowInPool: true,
    poolOnly: true);

// 显式禁止某个原本可下水的原版类型进入泳池（清除规则后恢复原版）
ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_NORMAL, allowInPool: false);
ModPoolSpawnApi.ClearVanillaRule(ZombieType.ZOMBIE_NORMAL);
```

- `allowInPool=true`：`Board.RowCanHaveZombieType`/`PickRowForNewZombie` 允许分配到泳池行；`Zombie.CheckForPool` 允许该类型进入泳池游泳/涉水状态。
- `poolOnly=true`（必须同时 `allowInPool=true`）：拒绝分配到非泳池行；原版生存模式随机池也会把它视为泳池专属类型。泳池行的波次限制（前 5 波除非泳池专属）仍遵循原版。
- `allowInPool=false`：对原本可下水的类型显式禁用泳池行；清除本 MOD 规则后恢复下层 MOD 规则或原版能力表。

## 2. 自定义僵尸 / 精英怪支持水路生成

```csharp
// 注册后使用本地 Id（自动补全 owner:）或完整 owner:local
int id = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
{
    Id = "water_walker",
    Name = "水路步行者",
    BaseZombieType = (int)ZombieType.ZOMBIE_SQUASH_HEAD, // 宿主原本不能下水也可以
    // ...
});

ModPoolSpawnApi.AllowArchetypeInPool("water_walker");

// 精英/派生原型：可单独设置；未设置时沿 ParentArchetypeId 继承最近祖先的规则
ModPoolSpawnApi.SetArchetypePoolSupport("elite.water_boss", allowInPool: true, poolOnly: true);

// 也支持数字原型 Id（内部按稳定命名空间 Id 保存）
ModPoolSpawnApi.AllowArchetypeInPool(id);

// 清除本 MOD 对该原型的直接规则（恢复父链继承或宿主基础类型规则）
ModPoolSpawnApi.ClearArchetypeRule("water_walker");
```

- 按原型 Id 的规则优先于父链继承；父链规则优先于宿主 `BaseZombieType` 的原版/覆盖规则。
- 规则作用于自然波次（原版出怪、`ModWaveApi` 自定义预算池）以及按原型生成的出生行选择；`PoolOnly=true` 时不会分到陆地行。
- 官方 `elite_waves` 的系统1、系统2及选卡精英预告已接入 `CanArchetypeSpawnInRow(board, archetypeId, row)`：系统2先按实际出怪行过滤候选再掷概率，系统1遇到当前行不匹配的队首会保留并寻找队列中匹配的精英，预告按预告行过滤。开发者自己的精英转化逻辑也可调用该公开行适配查询。
- 显式按坐标召唤（如 `ModContentRegistry.SpawnZombie(board,row,id)` / `ModContentRegistry.SpawnZombieAt(...)`）仍按调用者指定的行生成，不重新选行。
- 对于自定义宿主基础类型原本不属于泳池可进入类型时，`allowInPool=true` 会同时让该原型可进入泳池状态（`mInPool`）并走对应重动画游泳逻辑；是否显示持门/手臂/泳圈等美术仍由开发者重动画定义决定，引擎不做兜底。`PoolOnly` 只影响自然生成选行，不改变水面以外的特殊行为。

## 3. 优先级、查询与生命周期

- 同一目标（原版类型或原型 Id）多条规则：`priority` 大者生效；同优先级后注册者生效。
- 规则自动归属于调用 API 的 MOD Owner，随热重载/卸载/提交失败回滚自动清理（`RemoveByOwner` 由 `ModLoader` 调度），不会污染其它 MOD。
- 查询：
  - `TryGetEffectiveVanillaRule(ZombieType, out ModPoolSpawnRule)`：某原版类型是否有直接覆盖；
  - `TryGetEffectiveArchetypeRule(int archetypeId, out ModPoolSpawnRule)`：包含父链继承后的有效规则；
  - `CanArchetypeSpawnInRow(board, archetypeId, row)`：某自定义/精英原型按有效规则和原版行限制能否生成在指定行；
  - `GetRules()`：全部直接注册规则快照。
- 资源/美术限制仍由开发者负责：原版非泳池可进入类型的重动画可能没有 `anim_swim`/`Zombie_duckytube`；允许进水路后若缺少对应轨道，会按当前重动画自然播放，需要开发者用轨道规则或资源覆盖补齐。
