# 关卡出怪类型与精英类型修改 API（ModLevelSpawnApi）

`Lawn.Modding.ModLevelSpawnApi` 允许任意 MOD 为**指定关卡**覆盖两类内容，不要求修改者拥有该关卡，因此其他 MOD 也可以修改自定义关卡：

- **普通波次出怪类型**：`SetZombieTypes` / `ClearZombieTypes`
- **精英怪类型（允许池）**：`SetEliteTypes` / `ClearEliteTypes`
- `ClearLevelOverride` 同时移除本 MOD 对该关卡的两类覆盖。

普通类型与精英类型是**两个独立字段**：MOD A 改普通出怪、MOD B 改精英类型互不干扰；同一字段的多个贡献按优先级决定生效者。

## 1. 关卡键

规则以 `LevelKey` 定位关卡（不区分大小写）：

| 目标关卡 | LevelKey | 获取方式 |
|---|---|---|
| 自定义关卡（`ModLevelRegistry` 注册的任意 Category） | 关卡注册 Id，例如 `my_mod.elite_trial`、`other_mod.level_3` | 直接使用 `ModLevelDefinition.Id` |
| 原版冒险 / QuickPlay 第 N 关（1..50） | `pvz:adventure:<N>`，例如 `pvz:adventure:5` | `ModLevelSpawnApi.AdventureLevelKey(5)` |
| 原版其他 GameMode | `pvz:mode:<GameMode枚举名>`，例如 `pvz:mode:GAMEMODE_CHALLENGE_BEGHOULED` | `ModLevelSpawnApi.GameModeKey(GameMode.GAMEMODE_CHALLENGE_BEGHOULED)` |
| 当前棋盘 | 自动按自定义关卡 Id → 冒险/QuickPlay 关号键 → GameMode 键 | `ModLevelSpawnApi.GetLevelKeyForBoard(board)`（只读诊断） |

运行时匹配顺序（从高特异性到低）：

1. 当前自定义关卡注册 Id（仅自定义关卡）
2. `pvz:adventure:<level>`（冒险/QuickPlay 模式，包括以 QuickPlay 模板运行的自定义冒险关卡）
3. `pvz:mode:<GameMode>`（该模式全部关卡）

同一特异性层级内，再按 `Priority` 决定胜者。自定义关卡可直接用 Id 注册，不要求关卡已加载；解析时只按字符串匹配。

## 2. 修改普通波次出怪类型

```csharp
using Lawn;
using Lawn.Modding;

// 示例：让原版冒险第 5 关的预计划普通僵尸只用豌豆头僵尸、路障僵尸
ModLevelSpawnApi.SetZombieTypes(
    ModLevelSpawnApi.AdventureLevelKey(5),
    new[]
    {
        (int)ZombieType.ZOMBIE_PEA_HEAD,
        (int)ZombieType.ZOMBIE_TRAFFIC_CONE
    },
    priority: 10);
```

也支持修改自定义关卡（包括其它 MOD 注册的关卡）：

```csharp
ModLevelSpawnApi.SetZombieTypes("other_mod.elite_trial", new[]
{
    (int)ZombieType.ZOMBIE_NORMAL,
    (int)ZombieType.ZOMBIE_PAIL,
    (int)ZombieType.ZOMBIE_FOOTBALL
});
```

行为：

- 在 `Board.PickZombieWaves()` 完成原版/模板随机规划后应用，只重写每波**预计划**的僵尸类型，保留每波原有槽位数量，不重新计算/改变 `mWaveZombiePoints` 预算。
- 注册/修改后对**下一次生成波次计划或解析精英允许池**生效（通常在进入/重开该关卡时）；已经开始的关卡不会回溯改写当前 `mZombiesInWave`/已生成的精英池。
- 每个槽位按 `(slotIndex + waveIndex) % types.Length` 确定性轮转分配，方便稳定复现；同一个列表包含多种类型时各波都会混合出现。
- `types` 必须是有效的原版 `ZombieType` 整数值（`0 .. NUM_ZOMBIE_TYPES - 1`）；会自动去重、保留首次出现顺序；`ZOMBIE_INVALID`、负数、越界、`NUM_ZOMBIE_TYPES` 及以上抛 `ArgumentOutOfRangeException`，原规则不受影响。
- 传**空数组**是合法的显式覆盖：该关所有波次的预计划普通僵尸清空（适合完全由脚本/事件动态出怪的关卡）。预算仍保留，但不会随机生成普通怪。
- 覆盖包含旗手/特殊类型在内的所有预计划槽位；若需要保留旗手可自行把 `ZOMBIE_FLAG` 放入列表。被覆盖的关卡跳过原版“模板中所有可出僵尸必须出现”的分布检查。
- 只影响初始预计划名单（`ModWaveApi.GetWaveZombiePlan` 返回重写后的结果）；关卡中途的动态召唤、墓碑、空投等仍由 `ModSpawnApi` 等对应机制控制。
- `ModLevelSpawnApi.TryGetZombieTypesForContext(mode, level, customLevelId, out types, out winnerOwner)` 可查询最终生效结果。

## 3. 修改精英怪类型（允许池）

```csharp
// 让自定义关卡只允许指定精英原型出现（可以是任何 MOD 注册的精英）
ModLevelSpawnApi.SetEliteTypes("other_mod.elite_trial", new[]
{
    "elite_forms.elite_summoner",
    "my_mod.elite_captain"
}, priority: 20);

// 原版冒险第 12 关只允许某个精英
ModLevelSpawnApi.SetEliteTypes(
    ModLevelSpawnApi.AdventureLevelKey(12),
    new[] { "elite_waves.demo_bucket" });

// 空数组：本关禁止所有精英（覆盖关卡自身白名单/规则/config/default）
ModLevelSpawnApi.SetEliteTypes("other_mod.elite_trial", new string[0]);
```

行为：

- `EliteTypes` 是僵尸原型命名空间 Id 列表（例如 `elite_waves.demo_cone`、`my_mod.elite_guardian`）；不是普通 `ZombieType` 数值。
- 列表自动 Trim、不区分大小写去重、保存副本；空字符串 Id 抛 `ArgumentException` 且不修改旧规则。
- 该列表是 `elite_waves` 的**最高优先级允许池**：只要某关卡生效了 `SetEliteTypes`（包括空数组），就替换关卡自身 `AllowedEliteIds`、精英自身 `EliteWavesApi.RegisterAllowed/RegisterRule`、`elite_waves/config.json` 与 `defaultAllowed`，不做并集。
- 仍只决定“允许哪些精英”；具体是否出怪、何时出怪、选哪只仍由 `elite_waves` 的系统1/系统2与预算/概率规则决定。未注册、已停用、非精英或无有效点数的原型在解析池时照常跳过。
- **其他 MOD 可以修改自定义关卡**：不检查关卡 Owner；关卡自身可用 `ModLevelRegistry.RegisterAllowedElites` 声明默认白名单，其他 MOD 调用 `ModLevelSpawnApi.SetEliteTypes(customLevelId,...)` 可覆盖它；清除后恢复关卡自身白名单，再清除/未声明才回落到精英规则与 config。
- `EliteWavesApi.GetAllowedIdsForContext(...)` 已同步：优先返回 `ModLevelSpawnApi` 精英覆盖（`anyRuleMatched=true`），其次才是关卡自身 `AllowedEliteIds`，再后是原规则/default。

## 4. 优先级、更新与清理

- 每个 MOD 对「同一关卡 + 同一字段」只有一条贡献；再次调用对应 `Set...` 会替换自己的旧值并更新注册顺序。
- 同一字段多条贡献：**`Priority` 数值大的胜出**；`Priority` 相同则**较晚注册/更新的胜出**。普通类型与精英类型分别比较，互不影响。
- `Priority` 可为任意 `int`，默认 `0`。
- 清除本 MOD 的贡献：

```csharp
ModLevelSpawnApi.ClearZombieTypes(levelKey);   // 返回是否移除了本 MOD 的普通类型覆盖
ModLevelSpawnApi.ClearEliteTypes(levelKey);
ModLevelSpawnApi.ClearLevelOverride(levelKey); // 同时清除两者
```

清除后自动由次高优先级的其它 MOD 贡献、或关卡/原版/精英自身规则接管。

- `ModLevelSpawnApi.RemoveByOwner("my_mod")` 移除指定 Owner 的全部贡献；MOD 热重载/卸载时 `ModLoader` 自动调用。
- 查询与诊断：

```csharp
ModLevelSpawnRule[] all = ModLevelSpawnApi.GetRules(); // 快照；每条仅 ZombieTypes 或 EliteTypes 之一非 null
int[] zombieTypes; string zombieOwner;
bool hasZ = ModLevelSpawnApi.TryGetEffectiveZombieTypes(levelKey, out zombieTypes, out zombieOwner);
string[] eliteTypes; string eliteOwner;
bool hasE = ModLevelSpawnApi.TryGetEffectiveEliteTypes(levelKey, out eliteTypes, out eliteOwner);
```

`GetRules` / `TryGetEffective*` 返回新数组副本，修改它们不会影响注册表。

## 5. 精英允许池完整优先级

对当前关卡解析精英允许池时：

1. `ModLevelSpawnApi.SetEliteTypes` 生效的按关卡覆盖（任意 MOD，最高优先级，可覆盖自定义关卡自身白名单）
2. 自定义关卡自身 `ModLevelDefinition.AllowedEliteIds`（非 null 生效，空数组=禁精英）
3. 未声明时：`elite_waves/config.json` 与 `EliteWavesApi` 规则命中取并集
4. 仍无命中：`config.json defaultAllowed` + `RegisterDefaultAllowed` 兜底

## 6. 自检

PC `LAWN.exe --mod-verify`：

- 「关卡出怪/精英类型修改 API 自检」**22 passed**：关卡键/非法键、普通与精英字段独立、优先级与同优先级后注册胜出、去重/快照隔离、无效输入原子拒绝、空列表禁用、Clear 与 Owner 清理、上下文 `自定义Id > 冒险关号 > GameMode`、其他 MOD 覆盖自定义关卡精英白名单并恢复、普通波次计划确定性重写等。
- 「自定义关卡精英白名单优先级自检」12 passed 与官方 `elite_waves` 自有自检保持通过。
