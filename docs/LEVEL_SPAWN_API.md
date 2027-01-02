# 关卡出怪类型与精英类型修改 API（ModLevelSpawnApi）

`Lawn.Modding.ModLevelSpawnApi` 允许任意 MOD 为**指定关卡**覆盖两类内容，不要求修改者拥有该关卡，因此其他 MOD 也可以修改自定义关卡：

- **普通波次出怪类型**：
  - **本关允许出现的出怪表（原版加权随机候选 `mZombieAllowed`）**：`SetAllowedZombieTypes` / `ClearAllowedZombieTypes`
  - 类型轮转覆盖：`SetZombieTypes` / `ClearZombieTypes`
  - **直接指定每波完整出怪列表（顺序/数量/重复次数）**：`SetWaveZombiePlan` / `SetWaveZombiePlans` / `ClearWaveZombiePlan` / `ClearWaveZombiePlans`
- **精英怪类型（允许池）**：`SetEliteTypes` / `ClearEliteTypes`
- **逐波僵尸点数 / 精英点数与总波数**：`SetWavePoints` / `ClearWavePoints`、`SetWaveCount` / `ClearWaveCount`
- **点数公式（相对变换与波次曲线）**：`SetPointsFormula` / `SetWavePointsFormula` / `ClearPointsFormula` / `ClearWavePointsFormula`
- `ClearLevelOverride` 同时移除本 MOD 对该关卡的全部覆盖（允许出怪表、普通类型、精英类型、精确波次列表、逐波点数、点数公式、总波数）。

三种普通出怪修改方式的区别：

| API | 作用对象 | 是否改变原来随机结果 | 数量/顺序 |
|---|---|---|---|
| `SetAllowedZombieTypes` | 原版 `Board.mZombieAllowed` 加权随机候选表，规划前生效 | 是：原版仍从指定表按点数/权重随机抽取 | 保留原版各波随机数量与预算节奏 |
| `SetZombieTypes` | 已生成后的每波槽位轮转替换 | 否：原计划生成后替换类型 | 保留原计划槽位数，按 `(slot+wave)%n` 轮转 |
| `SetWaveZombiePlan(s)` | 直接替换某一波/多波完整列表 | 否：根本不使用随机结果 | 完全按你写的顺序、数量、重复次数 |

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

## 2A. 自定义本关允许出现的出怪表（原版加权随机池）

```csharp
// 自定义关卡（也可以是其他 MOD 的关卡）：本关原版随机选怪只允许 4 种类型
ModLevelSpawnApi.SetAllowedZombieTypes(
    "other_mod.elite_trial",
    new[]
    {
        (int)ZombieType.ZOMBIE_NORMAL,
        (int)ZombieType.ZOMBIE_TRAFFIC_CONE,
        (int)ZombieType.ZOMBIE_PAIL,
        (int)ZombieType.ZOMBIE_FOOTBALL
    },
    priority: 10);

// 原版冒险第 5 关
ModLevelSpawnApi.SetAllowedZombieTypes(
    ModLevelSpawnApi.AdventureLevelKey(5),
    new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_WALLNUT_HEAD });

// 清除本 MOD 的允许表覆盖，恢复低优先级覆盖或原版/模板的允许表
bool removed = ModLevelSpawnApi.ClearAllowedZombieTypes("other_mod.elite_trial");
```

真实语义：

- 在 `Board.PickZombieWaves()` 最开始、原版随机选怪之前，把 `Board.mZombieAllowed` 整表替换为你的允许列表。
- 原版继续用自己的加权随机算法按每波点数预算生成怪物：例如你允许普通/路障/铁桶/橄榄球，那么各波会按原版权重和点数从这 4 种里抽取，数量随预算变化，而不是每波固定轮转。
- 原版模板强制插入的预计划僵尸（旗手、引入怪、最终关大怪等）也会被过滤：不在允许表中的类型不会通过 `PutZombieInWave` 加入预计划波次。
- 被覆盖的关卡不再受原版首次冒险“该僵尸尚未解锁”关号/首波限制（仍受本波点数限制：某种类型点数不够时不会选它）。
- 允许列表只包含原版 `ZombieType` 整数 `0..NUM_ZOMBIE_TYPES-1`，自动去重保存副本；空数组=本关不允许任何普通预计划僵尸（各波为空；随机的 `PickZombieType` 会安全停止，不会死循环/崩溃）。
- 墓园随机出土 `PickGraveRisingZombieType` 在允许表覆盖时也从允许表中的原型按原版权重抽取；空表极端情况下保留普通僵尸作为动态墓碑兜底，不影响预计划波次为空。
- 被覆盖关卡跳过“模板所有可出僵尸都必须出现”的分布检查。
- 只影响本关预计划出怪和上述墓碑选型；中途脚本召唤/空投等动态生成仍由 `ModSpawnApi` 等机制控制。
- 与 `SetZombieTypes` / `SetWaveZombiePlan` 是独立字段：若同时使用，顺序为「允许表决定原版随机生成」→「宽类型轮转替换生成后的槽位」→「精确波次列表替换该波」。通常只想自定义允许表时只调用 `SetAllowedZombieTypes` 即可。

查询：

```csharp
int[] allowed; string owner;
ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(levelKey, out allowed, out owner);
ModLevelSpawnApi.TryGetAllowedZombieTypesForContext(gameMode, level, customLevelId, out allowed, out owner);
```

比较结果可见 `ModLevelSpawnApi.BuildAllowedZombieTable(allowed)`（内部自检用 bool[100]）。

## 2A-2. 关卡点数与精英点数倍率（自定义关卡 + 原版关卡）

通过 `ModLevelRegistry` 可分别为任意关卡设置两个独立倍率：

```csharp
// 自定义关卡（也可直接在 ModLevelDefinition 上设置两个字段）
ModLevelRegistry.Register(new ModLevelDefinition
{
    Id = "my_mod.plant_zombies_3", Name = "植物僵尸3", Category = ModLevelCategory.MiniGame,
    TemplateGameMode = (int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2,
    ZombiePointsMultiplier = 4f,   // 每波僵尸点数预算 ×4
    ElitePointsMultiplier = 4f     // 精英点数额外 ×4；与上面相乘后精英总点数倍率=16
});

// 注册项（支持自定义关卡 Id，也可覆盖其它 MOD 的自定义关卡）
ModLevelRegistry.RegisterPointMultipliers("my_mod.plant_zombies_3", 4f, 4f, priority: 10);

// 原版冒险 / QuickPlay 关号
ModLevelRegistry.RegisterPointMultipliers(ModLevelSpawnApi.AdventureLevelKey(5), 4f, 4f);

// 原版 GameMode
ModLevelRegistry.RegisterPointMultipliers(ModLevelSpawnApi.GameModeKey(GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2), 2f, 3f);

// 清除本 MOD 注册项（恢复低优先级或关卡自身字段/默认1倍）
bool removed = ModLevelRegistry.ClearPointMultipliers("my_mod.plant_zombies_3");

float z, e, effectiveElite; string owner;
ModLevelRegistry.TryGetEffectivePointMultipliersForContext(gameMode, level, customLevelId, out z, out e, out effectiveElite, out owner);
// z=僵尸点数倍率；e=注册的精英点数独立倍率；effectiveElite = z × e
```

语义：

- **僵尸点数倍率 `ZombiePointsMultiplier`**：在 `Board.PickZombieWaves` / `ComputeWaveZombiePoints` 规划每波基础点数后、旗波预置与各模式倍率之前缩放每波 `ZombiePicker.mZombiePoints` 预算。原版随机选怪获得更多点数→更多/更强僵尸；`ModWaveApi.GetWaveZombiePoints` 返回缩放后的实际预算。只影响预计划点数预算，不改单个僵尸 `mZombieValue` 定义。
- **精英点数独立倍率 `ElitePointsMultiplier`**：与僵尸点数分开配置。
- **精英点数预算顺序**：先得到乘过僵尸点数倍率的 `scaledWavePoints = round(baseWavePoints × Z)`；再按系统1比例计算基础精英点数预算 `rawEliteBudget = scaledWavePoints × ratioNum / ratioDen`（使用浮点，不截断成0）；最后乘精英点数独立倍率 `E`：`exactBudget = rawEliteBudget × E + 上波小数余量`。因此**精英点数总预算倍率 = Z × E**（相对未乘倍率的原版预算），例如两者都设 4 时总预算 ×16：原始1点僵尸波基础点数为1 → 僵尸点数4 → 基础精英预算0.8 → 精英倍率后3.2，小数余量跨波累积并在读档时恢复，不再因 int 除法变成0。
- **精英造价保持原版 1/2/4 点**（`ElitePoints`、`BaseElitePoints` 均为原始注册点数，不乘 Z/E）；倍率只放大预算池，所以点数倍率真正转化为更多/更强精英，而不是同时抬高价格互相抵消。系统2权重使用注册固定权重 `ZombieWeight / ElitePoints`（原始精英点数作分母）；允许池解析时 `ZombieWeight <= 0` 的精英被剔除。
- 官方 `elite_waves` 已接入：允许池条目保留 `BaseElitePoints` 原始值，`ElitePoints` 为本关实际生效值（日志同时打印 basePoints/points 与倍率）；系统1预算/花费/行点数、系统2权重和日志全部使用生效值。
- 两倍率必须为非负有限数值（允许 0；NaN/Infinity/负数抛 `ArgumentException` 且旧设置不变）。支持小数，缩放采用四舍五入 `AwayFromZero` 并防 int 溢出。
- 同一 Owner+关卡键再次注册替换自己；不同 Owner 冲突时 `Priority` 大者胜，同 Priority 后注册者胜。优先顺序与出怪 API 一致：自定义关卡 Id > `pvz:adventure:<level>` > `pvz:mode:<GameMode>`。
- `UnregisterByOwner` 同时清理该 MOD 的自定义关卡字段生成的倍率项与手动注册项；未注册默认 1/1（总倍率1）。
- 倍率在进入/重开关卡生成波次计划时生效；已生成计划的当前盘不会回溯重算。
- 查询/缩放工具：`TryGetPointMultipliers(levelKey,...)`、`TryGetPointMultipliersForContext(...)`、`TryGetEffectivePointMultipliersForContext(...)`、`ScaleZombiePoints(base,Z)`；`ScaleElitePoints(base,Z,E)` 保留为纯数学倍率工具（`base × Z × E`），不再用于系统1精英造价。自检 **16 passed**。

## 2B. 生成后按类型轮转替换（SetZombieTypes）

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

### 直接替换完整出怪列表（推荐需要精确控制时）

如果不想按原版槽位数轮转，而是要**直接写出某一波实际生成的僵尸类型、顺序、数量和重复次数**，使用：

```csharp
// 第 0 波（索引从 0 开始）：严格按顺序生成 4 只僵尸，允许重复
ModLevelSpawnApi.SetWaveZombiePlan(
    "other_mod.elite_trial",   // 目标关卡键：自定义关卡 Id 或原版关卡键
    waveIndex: 2,              // 0 起始波次索引（0..99）
    new[]
    {
        (int)ZombieType.ZOMBIE_NORMAL,
        (int)ZombieType.ZOMBIE_TRAFFIC_CONE,
        (int)ZombieType.ZOMBIE_TRAFFIC_CONE,
        (int)ZombieType.ZOMBIE_PAIL
    },
    priority: 10);

// 一次性设置多波：plans[i] 对应第 i 波；null 表示该波不设置精确列表
ModLevelSpawnApi.SetWaveZombiePlans(
    "other_mod.elite_trial",
    new[]
    {
        new[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_PAIL }, // 第 0 波
        null,                                                                  // 第 1 波：回落宽类型轮转或原版计划
        new int[0],                                                            // 第 2 波：清空（不生成预计划僵尸）
        new[] { (int)ZombieType.ZOMBIE_GARGANTUAR, (int)ZombieType.ZOMBIE_IMP }
    },
    priority: 10);

// 清除本 MOD 的精确波次列表
bool removedOne = ModLevelSpawnApi.ClearWaveZombiePlan("other_mod.elite_trial", 2);
int removedAll = ModLevelSpawnApi.ClearWaveZombiePlans("other_mod.elite_trial");
```

规则：

- 数组顺序即生成顺序；重复元素不会被去重：`[CONE, CONE, PAIL]` 就是 3 只僵尸，其中 2 只路障。
- 每波精确列表长度 `0..49`（槽位数组另有终止槽）；空数组=该波没有预计划普通僵尸。
- 只接受原版 `ZombieType` 整数 `0..NUM_ZOMBIE_TYPES-1`；`null`、超 49、非法值、波次索引不在 `0..99` 都会抛异常且不修改旧规则。
- 波次索引是 **0 起始**，与 `ModWaveApi.GetWaveZombiePoints/GetWaveZombiePlan` 的 waveIndex 一致；关卡实际波数不足时超出部分自然不生效。
- 同一 MOD 对「同一关卡 + 同一波次」再次调用 `SetWaveZombiePlan` 替换自己的旧列表；不同 MOD 对同一波按 `Priority` 大者优先、同优先级后注册者优先。
- `SetWaveZombiePlans` 会整体替换此 MOD 在该关卡的全部旧精确波次表；数组中为 `null` 的波次不注册精确表。传入空数组 `new int[0][]` 可清空此 MOD 的全部精确波次表。
- **精确列表优先于 `SetZombieTypes` 的宽类型轮转**（波次级更具体，无论 Priority 高低）：对某一波，若有生效的精确列表就用它；否则若有生效的 `SetZombieTypes` 就轮转重写原计划；否则保留原版/模板计划。它们共存不冲突。
- 精确列表直接覆盖该波的原计划（包括旗手/特殊类型）；该关被覆盖的波不再需要满足原版“模板可出僵尸都出现”的分布检查；预算点数不重算。
- 只影响预计划的 `mZombiesInWave`；动态召唤/墓碑/空投等仍由 `ModSpawnApi` 等控制。
- 查询：

```csharp
int[] plan; string owner;
ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(levelKey, waveIndex, out plan, out owner);
ModLevelSpawnApi.TryGetWaveZombiePlanForContext(gameMode, level, customLevelId, waveIndex, out plan, out owner);
```

上下文匹配同样是 `自定义关卡 Id > pvz:adventure:<level> > pvz:mode:<GameMode>`。例如可以只给原版冒险第 5 关的第 2 波写精确列表，也可以给其他 MOD 的自定义关卡各波写完整列表。

### 逐波设置僵尸点数与精英点数（SetWavePoints / SetWaveCount）

```csharp
// 单波：第 0 波僵尸点数 12、精英点数 3；-1 表示该分量不覆盖
ModLevelSpawnApi.SetWavePoints("my_mod.custom_map", 0, 12, 3);
ModLevelSpawnApi.SetWavePoints("my_mod.custom_map", 1, -1, 5); // 只覆盖精英点数

// 批量：索引即波次（0 起始），长度即波数；数组可只给其中一个
ModLevelSpawnApi.SetWavePoints(
    "my_mod.custom_map",
    new[] { 2, 4, 8, 16 },       // 各波僵尸点数
    new[] { 0, 1, 2, 4 },        // 各波精英点数
    priority: 10);

// 空白模板等无原版波数定义的关卡可显式指定总波数（0..100）
ModLevelSpawnApi.SetWaveCount("my_mod.custom_map", 10);

// 清除
bool one = ModLevelSpawnApi.ClearWavePoints("my_mod.custom_map", 0);
int all = ModLevelSpawnApi.ClearWavePoints("my_mod.custom_map");
bool count = ModLevelSpawnApi.ClearWaveCount("my_mod.custom_map");
```

规则：

- **僵尸点数**：作为该波随机选怪的预算（等价于 `ModWaveApi.GetWaveZombiePoints` 的返回值），是最终生效的绝对覆盖，优先于点数公式、模式公式、旗波倍率与关卡点数倍率；在 `PickZombieWaves` 随机选怪前生效，因此 `SetAllowedZombieTypes` / `ModWaveApi.RegisterWavePlan` / 原版加权池都按这份预算抽怪。
- **精英点数**：直接作为官方 `elite_waves` 系统1 该波的精英预算，是最终生效的绝对覆盖，**不经过**点数公式、系统1比例与关卡精英倍率换算，也不累积跨波小数余量；系统2 仍按概率规则执行。可用 `ModWaveApi.GetWaveElitePoints(board, wave)` 查询（未覆盖返回 -1）。
- 两项独立：传 `-1` 表示保留引擎/精英系统原计算值，不能两项同时为 `-1`；`0` 是合法显式值（该波不刷普通怪 / 不出精英）。
- 取值 `-1` 或 `0..100000`，波次索引 `0..99`，总波数 `0..100`；非法输入抛异常且不修改旧规则。
- 同 Owner+关卡+波次再次调用覆盖旧值；不同 MOD 按 `Priority`、同优先级后注册胜出；批量设置会替换本 MOD 在该关卡的全部旧逐波点数覆盖。
- 查询：`TryGetEffectiveWavePoints(levelKey, waveIndex, out zombiePoints, out elitePoints, out owner)`、`TryGetWavePointsForContext(...)`、`TryGetEffectiveWaveCount` / `TryGetWaveCountForContext`。
- **空白模板自然出怪**：`ModLevelDefinition.BlankTemplate = true` 现在同样会走 `Board.PickZombieWaves` 规划自然波次，跳过原版/挑战关卡数据（`mZombieAllowed` 默认全 false，不自动塞旗波僵尸）；配合 `SetAllowedZombieTypes` + `SetWaveCount` + `SetWavePoints`（或 `SetWaveZombiePlans` / `ModWaveApi.RegisterWavePlan`）即可完整控制出怪。仅当 `SuppressZombieWaves = true` 时完全禁怪。选卡界面是否出现仍由 `SkipSeedSelection` / `BlankTemplate` 控制。

### 点数公式：相对变换与波次曲线（SetPointsFormula / SetWavePointsFormula）

不想为每一波写死绝对点数时，可用公式对**当前预算 x** 做相对变换，或直接让点数与波次挂钩：

```csharp
// 关卡级公式：所有波僵尸点数 ×4，精英点数 +2（可只填一个分量，另一个传 null）
ModLevelSpawnApi.SetPointsFormula("my_mod.custom_map", "*=4", "+=2");

// 与波次挂钩：第 w 波（0 起始）僵尸点数 = 10 + wave*3
ModLevelSpawnApi.SetPointsFormula("my_mod.custom_map", "10 + wave*3", null);

// 逐波覆盖关卡级：仅第 5 波使用自定义曲线
ModLevelSpawnApi.SetWavePointsFormula("my_mod.custom_map", 5, "x*(1+wave*0.2)", "wave1*2");

// 与 SetWavePoints 配合：公式先缩放原版预算，绝对覆盖最后生效
// 例如第 0 波钉死为 10（不受 *=4 影响），其余波按 *=4 缩放
ModLevelSpawnApi.SetPointsFormula("my_mod.custom_map", "*=4", null);
ModLevelSpawnApi.SetWavePoints("my_mod.custom_map", 0, 10, -1);

// 清除
bool one = ModLevelSpawnApi.ClearWavePointsFormula("my_mod.custom_map", 5);
bool all = ModLevelSpawnApi.ClearPointsFormula("my_mod.custom_map");

// 直接求值 / 对当前点数应用（调试与 elite_waves 等 MOD 使用）
int v = ModLevelSpawnApi.EvaluatePointsFormula("x*2+wave", 10, 3, 20); // 23
int transformed = ModLevelSpawnApi.ApplyWavePointsFormula(board, 3, 10, false);
```

支持的写法：

- 简写赋值：`*=4`、`+=10`、`-=2`、`/=2`、`%=3`，也接受 `zombiepoint *= 4`、`zombiePoints = wave*4`、`x*=4` 等前缀形式。
- 表达式运算符：`+ - * / % ( )`，支持一元正负号；常量支持小数。
- 变量：`x` / `p` / `zombiePoints` / `elitePoints`（当前点数）、`w` / `wave`（0 起始波次）、`wave1`（1 起始波次）、`n` / `waves`（总波数）、`t` / `progress`（进度 `w/(n-1)`，0..1）。
- 函数：`min(a,b)`、`max(a,b)`、`clamp(a,lo,hi)`、`abs(a)`、`floor(a)`、`ceil(a)`、`round(a)`。
- 结果四舍五入（AwayFromZero）到非负整数，溢出封顶 `int.MaxValue`，除零按 0 处理；公式长度上限 256、嵌套深度上限 16。纯算术解析，不执行 C# 代码、不使用反射/Emit。

生效规则：

- 在 `Board.PickZombieWaves` 与 `ComputeWaveZombiePoints`（以及 `elite_waves` 系统1 算出精英预算后）应用；因此 `ModWaveApi.GetWaveZombiePoints` 与真实选怪预算一致。
- 应用顺序：**原版/模板公式 → 关卡点数倍率 → 旗波与模式倍率 → 点数公式 → `SetWavePoints` 绝对覆盖**；因此公式作用于计算出的预算，而显式绝对覆盖是最后一步、不会被公式再缩放。
- 逐波公式（WaveIndex>=0）优先于关卡级公式（WaveIndex=-1）；同一级按 `Priority`、同优先级后注册胜出；上下文匹配顺序同第 1 节。
- 查询：`TryGetEffectivePointsFormula(levelKey, waveIndex, out zombieFormula, out eliteFormula, out owner)`、`TryGetPointsFormulaForContext(...)`；`GetRules()` 快照中包含规范化后的公式字符串。
- 与 `ModLevelRegistry.RegisterPointMultipliers` 的区别：后者是整关基础预算的常数倍率（早于旗波/模式倍率），公式则是作用于最终预算的通用算术变换，可按波次、进度或精英/僵尸分量分别定制。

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
    new[] { "my_mod.elite_guardian" });

// 空数组：本关禁止所有精英（覆盖关卡自身白名单/规则/config/default）
ModLevelSpawnApi.SetEliteTypes("other_mod.elite_trial", new string[0]);
```

行为：

- `EliteTypes` 是僵尸原型命名空间 Id 列表（例如 `my_mod.elite_guardian`、`my_mod.elite_runner`）；不是普通 `ZombieType` 数值。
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
ModLevelSpawnApi.ClearWavePoints(levelKey);    // 逐波点数（另有 ClearWavePoints(key, waveIndex)）
ModLevelSpawnApi.ClearWaveCount(levelKey);     // 总波数
ModLevelSpawnApi.ClearLevelOverride(levelKey); // 同时清除本 MOD 全部覆盖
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

- 「关卡出怪/精英类型修改 API 自检」**70 passed**：关卡键/非法键、允许出怪表 bool 映射与空表禁用、字段独立、优先级与同优先级后注册胜出、去重/快照隔离、无效输入原子拒绝、空列表禁用、Clear 与 Owner 清理、上下文 `自定义Id > 冒险关号 > GameMode`、其他 MOD 覆盖自定义关卡精英白名单并恢复、普通波次计划确定性重写、精确每波列表顺序/重复数量/快照/优先级/批量设置/回退/清除，逐波僵尸/精英点数与总波数覆盖、批量与上下文解析，以及点数公式简写/赋值语法/波次与进度变量/数学函数/非法公式拒绝/逐波优先/叠加与清理等。
- 「自定义地图 API 自检」**68 passed**：含 M61/M61a 空白模板自然出怪与 `SuppressZombieWaves` 抑制语义。
- 「自定义关卡精英白名单优先级自检」12 passed 与官方 `elite_waves` 自有自检保持通过。

## 7. 自定义原型预算选怪（ModWaveApi）

`ModLevelSpawnApi` 允许出怪表只能选原版 `ZombieType` 枚举；要让 MOD 注册的自定义**普通基础原型**进入按僵尸点数消耗的随机选怪，使用 `ModWaveApi.RegisterWavePlan`（按自定义关卡 `LevelKey` 生效）。**随机原型池只抽基础原型，绝不抽精英原型；僵尸点数 `ZombiePoints` 与精英点数 `ElitePoints` 分开，不求和、不重复扣费。**

```csharp
ModWaveApi.RegisterWavePlan(new ModWavePlanDefinition {
    Id = "mini3_point_budget",
    LevelKey = "plant_zombie_plus.plant_zombies_3",
    Priority = 0,
    IncludeVanillaPool = true,       // 原版 mZombieAllowed 池也参与统一僵尸预算，花费 mZombieValue、权重大致沿用原版
    Options = new List<ModWaveZombieOption> {
        new ModWaveZombieOption { ArchetypeId = "plant_zombie_plus:new.snow_pea", MinWave = 0 },          // Weight 默认0：读取原型 ZombieWeight=1600
        new ModWaveZombieOption { ArchetypeId = "plant_zombie_plus:new.winter_melon_pult", MinWave = 7 }, // ZombieWeight=800
        // 只能填普通基础原型（ElitePoints=0 且无父级）；填精英原型会被忽略
    }
});
```

- **每波预算**：`Board.PickZombieWaves` 中原版公式（及旗波/模式倍率、`ModLevelDefinition.ZombiePointsMultiplier`）得出的 `ZombiePicker.mZombiePoints`，在旗波预置普通/旗帜后剩余的预算进入统一选怪。
- **点数不重复**：`ZombiePoints` 只属于普通基础原型；精英形态（`ElitePoints > 0` 或有父级）的 `ZombiePoints = 0`，`ModContentRegistry.GetZombiePoints(eliteId)` 返回0，不继承基础点数。`ElitePoints` 是精英升级的独立消耗，只在精英系统单独的精英预算中扣除。
- **基础花费**：自定义基础原型 = `ModContentRegistry.GetZombiePoints(id)`；`ModWaveApi.GetCustomZombieWaveCost(id)` 对基础原型返回该值（例：寒冰射手2、双发3、卷心菜3、玉米4、西瓜5、冰西瓜6），对精英形态返回0（不是随机候选）。
- **默认权重与候选过滤**：每个注册原型新增 `ZombieWeight`（默认1000，AddAll `.ZombieWeight(n)`，查询 `ModContentRegistry.GetZombieWeight(id)` / `ModZombieView.ZombieWeight`）。`ModWaveZombieOption.Weight <= 0`（默认0）时使用原型注册的 `ZombieWeight`；显式正数可覆盖单条规则权重；有效权重<=0 的原型不进入随机原型池。候选项 `MinWave <= wave <= MaxWave(-1不限)` 且 `Cost <= 剩余预算`；按有效权重加权随机抽取，扣预算直到预算不足或槽位满50。原版候选权重仍取 `mPickWeight`，同样受 `mZombieAllowed`、`mFirstAllowedWave` 约束（若使用 `ModLevelSpawnApi.SetAllowedZombieTypes` 自定义覆盖表，则原版解锁波次限制不再生效）。
- **出怪与独立精英升级**：`SpawnZombieWave` 遇到自定义计划槽位时调用 `AddZombieFromWaveArchetype`，在 `ZombieAdded` 广播前套用普通基础或精英原型（含原生防具/动画/Behaviour）。`elite_waves` 系统1 在关卡开始时一次性预编排整关精英并写入槽位计划（`SetWaveArchetypePlan`），出怪直接生成预定精英，不再运行时按行贪心转化；`GetWaveVanillaZombiePlan(board,wave)` 包含原版槽位与自定义基础原型槽位，仅跳过已经是精英形态的槽位，`IsPreselectedEliteWaveZombie(zombie)` 可判断预定精英。`IsPreselectedCustomWaveZombie(zombie)` 可用于判断任意已规划自定义原型。
- **查询与存档**：`GetWaveZombiePlan(board,wave)` 返回槽位宿主 `ZombieType`（自定义/精英槽为占位基础类型）；`GetWaveArchetypePlan(board,wave)` 返回平行数组，0=原版槽位，正值=自定义普通基础原型或预定精英原型数字 Id；`GetActiveWavePlanId(board)` 查询当前生效规则。自定义/精英槽位计划以命名空间原型 Id 写入引擎 MOD 存档段，读档后自动恢复。`ModWaveApi.SetWaveArchetypePlan(board, wave, archetypes, persist=true)` 可写入整波槽位计划（0=原版槽位，>0=已激活原型 Id，非法输入不修改原计划）；`SaveWaveArchetypePlan(board)` 可批量写入后统一持久化。

### 僵尸来源与“非实战展示僵尸”判断（ModWaveApi）

原版僵尸 `mFromWave` 除了正常波次索引（`>=0`）外还有几个特殊负值：`-1` 调试刷怪（真实参战）、`-2` 关卡预览（`CutScene` 街头预告 `ZOMBIE_WAVE_CUTSCENE`）、`-3` UI 展示（`ZOMBIE_WAVE_UI`）、`-4` 进屋胜利僵尸。MOD API 提供：

| API | 说明 |
| --- | --- |
| `ModWaveApi.GetZombieFromWave(zombie)` | 返回原始 `mFromWave`；非僵尸对象返回 `int.MinValue` |
| `ModWaveApi.IsCutscenePreviewZombie(zombie)` | 是否关卡预览僵尸（`mFromWave == -2`，常量 `ModWaveApi.FromWaveCutscenePreview`） |
| `ModWaveApi.IsUiDisplayZombie(zombie)` | 是否 UI 展示僵尸（`mFromWave == -3`，常量 `ModWaveApi.FromWaveUi`） |
| `ModWaveApi.IsNonGameplayZombie(zombie)` | 是否非关卡实战展示单位（`-2` 或 `-3`；**不含 `-1` 调试刷怪**，`null`/非僵尸返回 `false`） |

便捷属性：`ModZombieEventArgs.IsNonGameplayZombie`、`ModZombieView.IsNonGameplayZombie`、`ModZombieContext.IsNonGameplayZombie`（内部均调 `ModWaveApi.IsNonGameplayZombie`）。

**使用约定**：
- 关卡预览怪 `AddZombieInRow(..., ZOMBIE_WAVE_CUTSCENE)` 同样会广播 `ZombieAdded`，同样可被 `Behaviour.OnSpawn`、原型转化等命中；**允许转化预览怪的原型/外观以提供出怪预览**（`elite_waves` 即有意保留预览怪转化）。
- 预览结束时原版 `Board.RemoveCutsceneZombies` 会对所有 `mFromWave=-2` 僵尸调用 `DieNoLoot(false)`，这会派发 `ZombieDied` / 受伤与死亡回调。因此自动施法、法术绑定、亡语、派系能量、击杀统计等**玩法逻辑**（以及 `elite_waves` 的 `PostSpawnHooks`）应当先用 `ModWaveApi.IsNonGameplayZombie` 过滤，否则会在刚开局时误触发亡语召唤或虚增奖励。
- **自动僵尸预览**：选卡界面右侧预告由 `CutScene.PlaceStreetZombies` 直接读取 `Board.mModWaveArchetypes` 实际计划槽位统计会出的自定义普通原型（不再把占位宿主重复算作原版僵尸），按与其它预告僵尸相同的比例放置并继续经 `EliteWavesApi.ResolvePreviewElite` 做系统2权重精英预览；无需再写 `ModLevelDefinition.PreviewZombieArchetypeIds` 或调用 `RegisterPreviewZombies`。旧的额外预览注册 API 保留兼容，但已由实际计划自动展示的 Id 不重复放置。
- **清理**：`UnregisterWavePlan(id)` / `ClearWavePlansByOwner(owner)`；样例自检新增规则注册、基础花费、精英不携带僵尸点数、基础/精英默认权重及自动预览不依赖手动注册断言（示例自检 117 passed）。

## 8. 生成僵尸的精英化三态策略

`Lawn.Modding.ModZombieElitePolicy` 为单次僵尸生成指定精英化策略，默认值 `MayBeElite = 0` 保持旧行为：

| 枚举值 | 含义 |
|---|---|
| `MayBeElite = 0` | 可能为精英：系统1按关卡入口预编排的槽位计划（预定精英直接生成，普通槽位不变）或系统2概率决定 |
| `MustBeElite = 1` | 必为精英：`elite_waves` 忽略概率，强制抽选同基础原型/同根且当前行可生成的精英；无可用精英时保持普通并告警 |
| `MustNotBeElite = 2` | 必为非精英：跳过全部精英转化，系统 1 已排队精英项会被丢弃且不扣预算 |

- **宿主原版生成入口**：`Board.AddZombieInRow(ZombieType, row, fromWave, ModZombieElitePolicy)`；三参数重载转发 `MayBeElite`。
- **事件**：`ModSpawnApi.OnSpawning` 收到的 `ModZombieSpawningEventArgs.ElitePolicy` 可读可改，修改后的值生效；`ModLevelEventApi.ZombieAdded` 的 `ModZombieEventArgs.ElitePolicy` 返回该僵尸最终携带的策略值，`Zombie.Reset` 时恢复默认。
- **公开生成 API**：
  - `ModLevelFlowContext.SpawnZombie(..., ModZombieElitePolicy policy = MayBeElite)`
  - `ModContentRegistry.SpawnZombie / SpawnZombieAt` 的策略重载
  - `ModContentRegistry.SpawnVanillaZombieAt(board, row, pixelX, zombieType, policy = MayBeElite)` / `SpawnVanillaZombie(board, row, zombieType, policy = MayBeElite)`：直接生成原版僵尸（不套自定义原型）并指定策略
  - `ModBehaviours` 的僵尸/植物上下文生成重载，以及 `SpawnVanillaZombieAt` 辅助方法
- **`elite_waves` 语义**：`MustNotBeElite` 不转化但仍执行 `PostSpawnHooks`；`MustBeElite` 走系统 2 强制抽选（日志 `[强制精英] ... chance=forced`），同样执行 `PostSpawnHooks`；`MayBeElite` 保持系统 1/2 原有逻辑；禁用模式（如我是僵尸）在策略处理前返回。详情见 [ELITE_WAVES.md](ELITE_WAVES.md)。

## 9. 原版僵尸召唤扩展选项：精英库 / 权重 / 精英概率

除原有 `ModZombieElitePolicy` 三态外，`ModVanillaZombieSummonApi` 为「召唤原版僵尸」提供自定义精英选择：

```csharp
using Lawn.Modding;

var options = new ModVanillaZombieSpawnOptions
{
    EliteChance = 1f, // 0~1：<=0 必为非精英，>=1 必为精英，中间值按概率
};
options.AddElite("magic_edition:normal_zombie_elite2", 1f) // 精英库条目：内容 Id 或数字原型 Id + 权重
       .AddElite("magic_edition:normal_zombie_elite1", 3f);
// 可选：确定式随机源（返回 [0,1)），自检/脚本可注入；不设则用宿主内置随机
// options.NextUnit = () => 0.5;

object z = ModContentRegistry.SpawnVanillaZombieAt(board, row, pixelX, (int)ZombieType.ZOMBIE_NORMAL, options);
// 或 ModContentRegistry.SpawnVanillaZombie(board, row, zombieType, options)（像素 X 默认 0）
```

- **`ModVanillaZombieSpawnOptions`**：`ElitePolicy`（精英库为空时回退旧三态，默认 `MayBeElite`）、`ElitePool`（`List<ModVanillaZombieEliteEntry>`，可用 `AddElite(...)`/`ClearElitePool()`）、`EliteChance`（精英概率，默认 `1f`）、`NextUnit`（可选随机源）。
- **`ModVanillaZombieEliteEntry`**：`ArchetypeId`（数字原型 Id，>0 优先）或 `ArchetypeKey`（内容 Id，如 `magic_edition:normal_zombie_elite2`）二选一，`Weight` 默认 1。权重非正/NaN/无穷大的条目被忽略；候选还须存在、已激活、且最终基础类型与本次召唤的原版 `zombieType` 一致。
- **`ModVanillaZombieSummonApi.TryPickEliteArchetype(options, zombieType, out archetypeId)`**：纯选择逻辑（不生成僵尸），便于自检/预览。先按 `EliteChance` 掷概率（概率失败保持非精英），命中后在有效候选中按权重加权选 1 个；概率命中但精英库无有效候选时返回 false（保持非精英，不会改用默认池）。
- **生成时序**：`SpawnVanillaZombieAt/SpawnVanillaZombie` 的 `options` 重载在命中精英时，会在 `Board.AddZombieInRow(..., theForcedModArchetypeId)` 广播 `ZombieAdded` / `elite_waves` `PostSpawnHooks` **之前**套用好选中的精英原型，因此该实例后续仍会正常触发出怪后处理（如魔法版为精英抽取并绑定法术），且不会被 `elite_waves` 默认池再次随机改写（内部传 `MustNotBeElite`）。未命中/无有效候选则生成原版非精英僵尸。
- **兼容性**：原有 `SpawnVanillaZombieAt/SpawnVanillaZombie(..., ModZombieElitePolicy)` 重载语义不变；仅当传入 `ModVanillaZombieSpawnOptions` 且 `ElitePool` 非空时启用自定义精英库/权重/概率。宿主 `Board.AddZombieInRow(ZombieType,row,fromWave,policy,int forcedModArchetypeId)` 为其底层入口。

## 10. 原型真透明度与原生防具（路障帽）补充

- **透明度**：`ModZombieArchetypeDefinition.TintA`（`int`，0~255，默认 255）随 `TintR/G/B` 一起由 `ApplyZombieArchetype` 应用到僵尸 `Zombie.mModTintA`，`Zombie.DrawReanim` 在原型着色分支按 `mModTintA / 255` 乘 alpha；`mModTintA` 在 `Zombie.Reset` 重置为 255，随原型着色重套（读档/变形）保留，可实现半透明/几乎透明原型。
- **原生防具**：`ModZombieArchetypeDefinition.OriginalHelmType` 支持 `HelmType.HELMTYPE_PAIL`（原版铁桶，默认 1100）与 `HelmType.HELMTYPE_TRAFFIC_CONE`（原版路障帽，默认 370）；`OriginalHelmHealth` 可按原型覆盖（如精英路障帽 740）。`ApplyZombieArchetype` 会按原型重置 `mHelmType/mHelmHealth/mHelmMaxHealth/mHasHelm`（即使基底原版路障已初始化 370 血量），`RestoreNativeArmorAfterLoad` 与 `MaintainNativeArmorVisuals` 维护 CONE1/2/3 耐久阶段贴图及 `anim_cone`（隐藏 `anim_hair`）轨道；详见 [MOD_ARMOR_API.md](MOD_ARMOR_API.md)。

## 11. 波次槽位预编排扩展（ModWavePlanExtensions）

供“出怪编排方”与“希望在出怪前预先决定槽位附加效果/费用的 MOD”解耦协作的宿主中立扩展点。`elite_waves` 系统 1 是首个调用方；MagicLib 法术预抽是首个规划器。**双方均只依赖宿主契约，不互相引用或反射内部类型。**

```csharp
using Lawn.Modding;

// 规划器注册（Owner 自动取调用方 MOD；返回句柄，Dispose/RemoveByOwner 注销）
IDisposable plan = ModWavePlanExtensions.RegisterSlotPlanner(ctx => {
    // ctx.Board / Wave / SlotIndex / ArchetypeId / BaseZombieType / ElitePoints
    // 共享预算初始为“编排方预留槽位自身点数后”的余额；后续规划器申报会实时缩减。
    int capacity = ctx.CurrentPointsCapacity; // = ElitePoints + ctx.SharedBudget.Remaining
    int extra = 0; // 例如预计算后超出精英自身点数的部分
    if (extra > 0 && !ctx.TryClaimBudget(extra)) return;
    ctx.SetPayload("{\"my\":\"plan\"}"); // 写入本 Owner 的槽位附件；持久化到棋盘存档
});
```

- **执行顺序**：`ModWavePlanExtensions.RunSlotPlanners(ModWaveSlotPlanContext)` 由编排方在关卡入口按实际槽位顺序调用；规划器按 `Priority` 从大到小、同优先级注册先后执行，异常互相隔离并写 `ModWave` 诊断日志；异常规划器本次申报的预算与附件由宿主回滚。
- **共享预算**：编排方先预留槽位自身 `ElitePoints`，余量放入 `SharedBudget`；规划器用 `TryClaimBudget(points)` 申报额外消耗。额度只减不增，`CurrentPointsCapacity` 随先前申报实时缩减；编排方以总申报额扣减本波预算，并据此决定后续候选是否还能保留（正常模式不透支）。
- **槽位附件与持久化**：`SetPayload(string)` 写入当前规划器 Owner 名下的附件（字符串，建议 JSON，上限 32KB）；宿主存入 `pvz:core.mod_wave` 的 `slot_plan_attachments_v1`，随棋盘存档保存/读档恢复。`GetAttachmentOwners(board,wave,slot)` 可查询某槽位已写入附件的 Owner。
- **预算元数据**：宿主同时记录每个槽位规划器申报的 `claimed` 额度；`GetSlotClaimedBudget(board,wave,slot)` / `GetWaveClaimedBudget(board,wave)` 可读取，出怪编排方读档重建「精英自身点数 + 规划扩展额外消耗」时无需依赖具体规划 MOD。
- **出怪读取**：`Board.SpawnZombieWave` 对自定义原型计划槽位（含预定精英）生成的僵尸记录真实槽位索引，`ModWaveApi.GetPlannedSlotIndex(zombie)` 返回该索引（原版计划槽位/动态生成/读档后既有僵尸返回 -1）；规划器出怪时用 `ModWavePlanExtensions.TryGetAttachment(board, wave, slot, ownerId, out payload)` 读取自己的附件。`wave` 为 0 起始波次，`slot` 为波次计划中的槽位索引。
- **清理**：编排方在新关卡/重新预编排/关卡结束时调用 `ModWavePlanExtensions.ClearSlotPlanAttachments(board)`；卸载可调用 `RemoveByOwner(ownerId)`。宿主读档不会重跑规划器，附件直接恢复。
- **兼容**：没有规划器或没有附件时，编排方按无额外消耗处理，效果 MOD 走各自运行期回退路径；不要求 `elite_waves` 与 `magic_edition` 同时安装。

## 12. 坟墓模式（ModGraveModeRegistry）

坟墓模式的引擎侧实现：第一面旗帜波后每小波长一个墓碑、每旗帜波墓碑钻出僵尸，采用原版隐藏小游戏《坟墓模式》机制；并在泳池/迷雾与屋顶关卡把珊瑚三人组/空降三人组从"仅终波"扩展为"每个旗帜波"。所有关卡（冒险/迷你/生存）均受此机制影响；仅一波旗帜的关卡自然不长。



- **注册**：`Lawn.Modding.ModGraveModeRegistry.Register(ModGraveModeOverride)`（全局机制、单一胜出，与其余注册表同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序且同优先级后注册胜出、`HasAny` 短路——未注册时行为与原版完全等价）：

```csharp
ModGraveModeRegistry.Register(new ModGraveModeOverride
{
    Id = "grave_mode",               // 注册后归一化为 owner:local
    Name = "示例·坟墓模式",
    Enabled = true,                     // 总开关：关闭时长墓与钻墓均不生效
    GrowGraves = true,                  // 第一面旗帜波后每小波长一个墓碑
    RiseGraves = true,                  // 每旗帜波场上每个长成墓碑各钻出一个僵尸
    Priority = 0
});
```

- **字段**：`Enabled` / `GrowGraves` / `RiseGraves` 默认均 `true`；全 `false` 条目等效 no-op（`HasAny` 仍为 true）。注册后修改定义对象字段不改变已生效配置，更新请重新 Register。

| 字段 | 默认 | 含义 |
|---|---|---|
| `Enabled` | `true` | 总开关，关闭后长墓与钻墓均不生效 |
| `GrowGraves` | `true` | 第一面旗帜波后，每过一个非旗波在右侧5列长一个墓碑 |
| `RiseGraves` | `true` | 每旗帜波场上每个长成墓碑各钻出一个普僵/路障/铁桶 |
| `Priority` | `0` | 优先级，数值越大越优先；同优先级后注册胜出 |

- **总开关**：`ModGraveModeRegistry.MasterEnabled`（静态，默认 `true`）——"可以使用指令关闭此机制"的入口；引擎调试按键系统未对 MOD 开放，置 `false` 后整个机制不生效（无论是否有注册条目），占位。
- **缝（两处，均在 `Board.SpawnZombieWave` 末尾）**：
  - **旗波钻墓**：`IsRiseEnabled() && IsFlagWave(本波) && ModGraveRiseAppliesToStage()` 时，由 `ModSpawnGraveModeRisers()` 遍历场上所有已长成（`mGridItemCounter >= 100`）墓碑，各以 `ModPickGraveModeRiserType()` 生成一个僵尸并 `RiseFromGrave`；本波实际钻出 ≥1 只时才压制原版终波钻墓计数器（`mRiseFromGraveCounter = 210` 不再置位，避免同一批墓碑重复钻出），钻出 0 只且非泳池/屋顶时保留原版终波流程。墓碑钻出后不销毁，下一旗帜波可再次钻出，被吞噬后格位释放、长墓恢复。钻出类型沿用原版 `PickGraveRisingZombieType` 约定——`ZombieDefinition.mPickWeight` 权重、一周目 `mStartingLevel` 解锁门控与本关 `mZombieAllowed` 允许表门控。
  - **珊瑚三人组 / 空降三人组（每旗波）**：`IsRiseEnabled() && IsFlagWave(本波) && (StageHasRoof() || StageHasPool())` 时，额外置 `mRiseFromGraveCounter = 210`（原版终波的 2 秒延迟）；210 tick 后原版 `SpawnZombiesFromGraves` 在泳池/迷雾走 `SpawnZombiesFromPool`（3 只鸭子救生圈普/路障/铁桶）、在屋顶走 `SpawnZombiesFromSky`（3 只蹦极空降普/路障/铁桶）。沿用原版 `mIceTrapCounter > 0` 抑制（寒冰菇仍可冻没三人组）与选型/允许表门控；屋顶旗波同时立即执行墓碑钻墓，二者叠加。`MasterEnabled`/`RiseGraves` 关闭后回退原版（仅终波）。
  - **小波长墓**：`IsGrowEnabled() && 非旗波 && ModGraveModePriorFlagWaveCount() >= 1`（本关已生成至少一面旗帜波；`IsFlagWave` 为 `GetNumWavesPerFlag` 纯函数，现算不存档）时 `ModGrowOneGraveStone()`：枚举右侧5列（`ActiveGridCols - 5` 起）全部通过 `CanAddGraveStoneAt` 的格位后均匀随机抽取一个 `AddAGraveStone`（不再固定次数重试，避免近满时仍有空位却漏长）。水里（仅认草地/高台）与占用/坑/梯子格不长；上限（草坪/屋顶 25、泳池 20）由格位占用自然约束——长满即停、吞噬后复长；仅一波旗的关卡自然不长（一周目 `mNumWaves < 10` 关卡仅一波旗，"一周目 1-7 首现"为关卡数据自然结果，不另加门控）。
- **关卡例外**：泳池场景（含迷雾，`StageHasPool`）与小游戏《植物僵尸》（`GAMEMODE_CHALLENGE_WAR_AND_PEAS` / `_2`）的墓碑不钻僵尸；钻墓不适用的关卡保留原版终波钻墓计数器。小游戏《坟墓危机》（`GRAVE_DANGER`）下，开启本机制后旗波钻墓与非旗波长墓由本机制统一接管，原 `Challenge` 的重复钻墓/额外随机长墓被跳过。
- **说明**：原版终波的珊瑚/空降三人组仍由同一 `SpawnZombiesFromGraves` 流程产生；开启本机制后每个旗帜波均调度，终波不会重复调度。屋顶终波即使没有可钻墓碑，也由本机制调度空降三人组。
- **清理与查询**：`GetEffectiveOverride` / `GetOverride` / `GetOverrides` / `Unregister` / `UnregisterByOwner`；卸载按 owner 自动清理（ModLoader 清理步"坟墓模式"）。
- **自检**：`ModGraveModeSelfTest`（headless，30 断言）：注册校验 / 归属归一化 / 默认开关 / `MasterEnabled` 总开关 / 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理 / `IsGrowEnabled` 与 `IsRiseEnabled` 命中与关闭语义。真实缝行为（小波右5列长墓、旗波钻墓类型与泳池/植物僵尸关卡例外）由局内行为覆盖。

## 13. 锤僵尸模式（ModWhackAZombieRegistry）

锤僵尸模式的引擎侧实现：开局约 20 秒等待 + 每次钻墓事件最少两个墓碑同时钻出。只影响冒险 2-5 与小游戏《锤僵尸》。



- **注册**：`Lawn.Modding.ModWhackAZombieRegistry.Register(ModWhackAZombieOverride)`（全局机制、单一胜出，与其余注册表同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序且同优先级后注册胜出、`HasAny` 短路——未注册时行为与原版完全等价）：

```csharp
ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride
{
    Id = "whack_a_zombie",            // 注册后归一化为 owner:local
    Name = "示例·锤僵尸模式",
    Enabled = true,                      // 总开关：关闭时开局等待与双墓碑钻出均回退原版
    MinRiseGraves = 2,                   // 每次钻墓事件的最少墓碑数（0 = 无下限；负值注册拒绝）
    OpeningWaitTicks = 2000,             // 开局等待 tick（<= 0 保持引擎默认 200 tick ≈2 秒）
    Priority = 0
});
```

- **字段**：`Enabled` 默认 `true`；关闭时两缝均回退原版。注册后修改定义对象字段不改变已生效配置，更新请重新 Register。

| 字段 | 默认 | 含义 |
|---|---|---|
| `Enabled` | `true` | 总开关，关闭后开局等待与钻墓下限均不生效 |
| `MinRiseGraves` | `2` | 每次钻墓事件的最少墓碑数 |
| `OpeningWaitTicks` | `2000` | 开局等待 tick |
| `Priority` | `0` | 优先级，数值越大越优先；同优先级后注册胜出 |

- **缝（两处，均 `HasAny` 短路）**：
  - **开局等待**：`Challenge.StartLevel` 锤僵尸分支原版 `mZombieCountDown = 200`（≈2 秒）；注册且 `Enabled` 时以 `OpeningWaitTicks` 替代。仅在新开局生效（存档直接恢复倒计时，不追溯进行中的关卡）；波次间隔（2000 tick）与后续波节奏不变。
  - **钻墓下限**：`Challenge.WhackAZombieSpawning` 原版 `num4` 基 1（概率驱动 2/3、终波 20）；注册且 `Enabled` 时先取下限（`num4` 不足 `MinRiseGraves` 时抬高），再受可用墓碑数封顶（不足 2 个时按实际数降级，0 = 本次不钻）。墓碑钻后不销毁、同一墓碑可跨事件重复钻出；钻出类型沿用原版事件级概率表（非终波事件内同类型、终波每墓重掷路障/铁桶）。
- **关卡范围**：引擎 `IsWhackAZombieLevel`（`GAMEMODE_CHALLENGE_WHACK_A_ZOMBIE` / 冒险 15 关即 2-5 / `GAMEMODE_QUICKPLAY_15`）天然覆盖，本注册表不做关卡门控。生存模式 2-5 随此机制改动为结构性改动（生存关卡小游戏化），归后续生存模式批次，本注册表不覆盖。
- **占位说明**：①"大约20秒"取 2000 tick 整（逻辑帧率≈100Hz，与波次间隔 2000 tick = 20 秒同基准）；②开局等待仅在新开局生效；③无 `MasterEnabled`。
- **清理与查询**：`GetEffectiveOverride` / `GetOverride` / `GetOverrides` / `Unregister` / `UnregisterByOwner`；卸载按 owner 自动清理（ModLoader 清理步"锤僵尸模式"）。
- **自检**：`ModWhackAZombieSelfTest`（headless，27 断言）：注册校验（含负 `MinRiseGraves` 拒绝）/ 归属归一化 / 默认值 / `ResolveMinRiseGraves` 与 `ResolveOpeningWaitTicks` 语义（默认值 / 自定义 / 零值 / 关闭）/ 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理。真实缝行为（开局等待、钻墓下限降级）由局内行为覆盖。

## 14. 出怪时序/无限制出怪（ModSpawnTimingRegistry）

出怪时序/无限制出怪的引擎侧实现：开局 2 秒后出怪 + 无限制出怪（取消波次门槛 + 允许超支）。用户确认口径："无限制出怪" = 取消波次门槛 + 允许超支；**"梦幻开局" = 不设置部分僵尸的最小允许出现波次**，由 `AllowAllWavesFromStart` 的 `mFirstAllowedWave` 豁免直接覆盖，不另建独立机制。出怪倍数 4×由 `ModLevelRegistry.RegisterPointMultipliers` 单独完成（见 §2A-2）。



- **注册**：`Lawn.Modding.ModSpawnTimingRegistry.Register(ModSpawnTimingOverride)`（全局机制、单一胜出，与其余注册表同约定：owner 作用域、`owner:local` Id 归一化、`Priority` 降序且同优先级后注册胜出、`HasAny` 短路——未注册时行为与原版完全等价）：

```csharp
ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride
{
    Id = "spawn_timing",              // 注册后归一化为 owner:local
    Name = "示例·出怪时序",
    Enabled = true,                      // 总开关：关闭时三缝均回退原版
    OpeningDelayTicks = 200,             // 开局首波倒计时（<= 0 保持引擎默认 1800 tick ≈18 秒）
    AllowAllWavesFromStart = true,       // 取消波次门槛：mFirstAllowedWave 首波限制不阻选怪
    UnlimitedBudget = true,              // 无限制出怪（允许超支）：预算上限不阻选怪
    Priority = 0
});
```

- **字段**：`Enabled` 默认 `true`；关闭时三缝均回退原版。`OpeningDelayTicks` 负值注册拒绝。注册后修改定义对象字段不改变已生效配置，更新请重新 Register。

| 字段 | 默认 | 含义 |
|---|---|---|
| `Enabled` | `true` | 总开关，关闭后开局延迟/门槛豁免/超支允许均不生效（回退原版） |
| `OpeningDelayTicks` | `200` | 开局首波倒计时 |
| `AllowAllWavesFromStart` | `true` | 取消波次门槛 / 梦幻开局：原版 `mFirstAllowedWave` 首波限制（含生存无尽曲线折减）不再阻选怪，开局即可出现全部已允许僵尸类型（用户口径"取消波次门槛"） |
| `UnlimitedBudget` | `true` | 无限制出怪（允许超支）：僵尸预算上限不阻选怪，直接入选、预算转负即本波结束（用户口径"允许超支"） |
| `Priority` | `0` | 优先级，数值越大越优先；同优先级后注册胜出 |

- **缝（三处，全部 `HasAny` 短路）**：
  - **开局延迟**：`Board.InitZombieWaves` 普通分支首波倒计时原版 `mZombieCountDown = 1800`（≈18 秒）；注册且 `Enabled` 且值 `> 0` 时以 `OpeningDelayTicks` 替代。 例外天然满足：雪橇区/排山倒海/跳跳舞会/空袭的等待由 `Challenge.StartLevel` 覆盖（晚于 InitZombieWaves 执行）；教学关 2（4998 tick）与生存轮间（600 tick）在上方分支、保持不动（占位）；锤僵尸约 20 秒由 `ModWhackAZombieRegistry` 覆盖。仅新开局生效（存档直接恢复倒计时，不追溯进行中的关卡）。
  - **波次门槛豁免**：`Board.PickZombieType` —— `AllowAllWavesFromStart` 开启时 `ZombieDefinition.mFirstAllowedWave` 首波限制（含生存无尽曲线折减）不再阻选怪；`ModWaveApi.BuildCandidates` 统一选怪路径的原版候选 `MinWave` 构建时置 0（自定义选项显式 `MinWave` 为作者意图，保留）。本关允许表与一周目关号解锁门控不受豁免影响（占位）。
  - **无限制出怪（允许超支）**：`UnlimitedBudget` 开启时预算上限（`theZombiePoints < cost`）不阻选怪——直接入选、`PutZombieInWave` 扣费至预算转负，`while (mZombiePoints > 0)` 主循环即结束本波（与 elite_waves 无限制模式"超支直接入选并结束本波"语义一致）；槽位上限 `GameConstants.MAX_ZOMBIES_IN_WAVE` 与 INVALID break 双保险，无死循环。缝：`Board.PickZombieType` 两分支成本检查（含自定义允许表分支） + `ModWaveApi.TryPlanConfiguredWave` 两处成本检查（权重累计与选择）。
- **"出怪种类随机"**：沿用原版加权随机池（`mPickWeight` 权重）；门槛豁免已满足"开局即可能出"语义，不单独建模（占位）。
- **清理与查询**：`GetEffectiveOverride` / `GetOverride` / `GetOverrides` / `Unregister` / `UnregisterByOwner`；卸载按 owner 自动清理（ModLoader 清理步"出怪时序"）。
- **自检**：`ModSpawnTimingSelfTest`（headless，27 断言）：注册校验（含负 `OpeningDelayTicks` 拒绝）/ 归属归一化 / 默认值 / `ResolveOpeningDelayTicks`、`IsAllWavesAllowedEnabled`、`IsUnlimitedBudgetEnabled` 语义（默认值 / 自定义 / 零值 / 关闭）/ 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理。真实缝行为（开局延迟、门槛豁免、超支终止）由局内行为覆盖。
