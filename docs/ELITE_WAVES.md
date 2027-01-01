# 精英出怪编排（elite_waves）

`elite_waves` 是 PvZ.NET MOD 版的独立官方玩法 MOD，用于把普通出怪中的一部分转化为其他 MOD 已注册的精英僵尸原型。

- **MOD Id**：`elite_waves`
- **当前版本**：1.0.0
- **源码**：[Mods/Official/Tools/elite_waves](../Mods/Official/Tools/elite_waves/)
- **默认配置**：[config.json](../Mods/Official/Tools/elite_waves/config.json)

> `elite_waves` 只负责**出怪编排**，不并入 `add_all`，也不向 `add_all` 添加任何 API，自身不注册任何精英原型。精英原型完全由内容 MOD（例如 `elite_forms`、`add_all` 兼容的原型注册）提供。

> 内容 MOD 可以在自己的代码中直接声明精英出怪关卡，见下方「在代码中注册允许池」。

---

## 两种出怪系统

在游戏内 **MOD 菜单 → 精英出怪编排** 中切换，默认使用系统 1。

### 系统 1：按波次编排

适合想让精英出现得更有节奏、点数分布更均衡的玩法。

- 每一波以该波原版僵尸点数预算为基准，乘上可选的倍率（默认 **1/3**，向下取整）作为本波精英点数预算；若注册了 `ModLevelSpawnApi.SetPointsFormula` / `SetWavePointsFormula` 的精英点数公式，则先对该预算做一次相对变换（可引用 `x`、`wave`、`t` 等，日志中显示 `budgetBeforeFormula`）。若 `ModLevelSpawnApi.SetWavePoints` 为该波显式指定了精英点数，则最后直接使用该值作为本波预算（日志 `ratio=explicit`），覆盖公式结果并跳过比例/倍率与跨波小数余量。
- 从本关允许且 `ZombieWeight > 0` 的精英池中抽选，只转化**本波计划里确实会出现的基础原型**，且转化数量不会超过该原型本波计划出怪数。
- **按父基础原型身份匹配（不仅看动画底模 ZombieType）**：无 `ParentArchetypeId` 的精英只从对应原版 `ZombieType` 槽位转化；声明了 `ParentArchetypeId` 的子精英（例如挂在 `new.snow_pea` 下的植物僵尸精英，即使身体底模是普通僵尸 `base=0`）只从其父链根自定义原型自身的槽位/实例转化，绝不占用或转化普通原版僵尸槽位；反过来原版精英也不会把自定义基础原型僵尸转成普通原版精英。选卡预告回调只传原版类型，因此只匹配无自定义父原型的精英。
- 系统 1 抽选为**按注册固定权重 `ZombieWeight` 加权随机**（在基础原型本波仍有可用名额的候选中加权；普通模式只在剩余精英预算可负担的候选中加权）。系统 1 不按精英点数做反比，仍按 `ElitePoints` 扣预算；`ZombieWeight <= 0` 的精英解析池时剔除、绝不参与。
- **关卡开始时一次性预编排整关**：`LevelStarted` 时按所有波次的点数/预算/倍率/公式/允许池一次抽取候选精英名单并写入对应出怪槽位（宿主 `mModWaveArchetypes`）；随后对每个保留的预定精英槽位，按槽位顺序调用宿主中立的槽位规划扩展 `ModWavePlanExtensions.RunSlotPlanners`，由各 MOD 自行决定是否申报额外消耗/写入附件。`WaveStarted` 不再临时随机选怪；出怪时由 `Board.SpawnZombieWave` 直接生成预定精英原型（`IsPreselectedEliteWaveZombie`），其他 MOD 可按宿主槽位附件自行应用预先确定的效果。`ModWaveApi.GetWaveZombiePlan / GetWaveArchetypePlan`、选卡预告与关卡存档都会包含这些预定精英；读档从槽位计划与宿主槽位附件恢复，不重新抽取。
- **按槽位匹配，不再按行贪心**：每个预选精英占用一个基础原型匹配的出怪槽位；实际出怪与被替换的槽位一一对应，不依赖该僵尸出生在哪一行（行仍由原版随机决定）。因此精英数量/类型在关卡入口即确定，不会因行分布而少转化。
- **槽位规划扩展与精英共同竞争同一笔预算**：候选精英匹配槽位后，按实际出怪槽位顺序逐只处理。每只精英先预留自身 `ElitePoints`，剩余共享预算交给宿主 `ModWavePlanExtensions` 按注册优先级依次调用各 MOD 规划器；规划器可申报额外消耗（`TryClaimBudget`）并写入本槽位附件。若前面规划器的额外消耗已使剩余预算不足以支付后面候选精英的自身点数，则该候选被取消（槽位恢复原基础原型），不会透支；因此**规划扩展的额外消耗可能挤掉后续预定精英**。相邻规划器的可用总容量为 `自身点数 + 当前剩余共享预算`（由 `ModWaveSlotPlanContext.CurrentPointsCapacity` 提供）。无限制模式仍允许超支，此时不再因预算取消候选。该规则取代此前“先整体预留全部精英、扩展只能用剩余预算”的精英优先模型。
- **法术预抽通过宿主中立扩展完成（不耦合具体 MOD）**：`elite_waves` 只认识宿主 `ModWavePlanExtensions` 契约，不引用/不反射 MagicLib 或任何具体规划器。MagicLib 若加载，会向宿主注册槽位规划器：系统1 对每个预定精英槽位按自身规则预抽法术，把结果作为自己 Owner 的槽位附件写入宿主（随棋盘存档持久化），并申报 `max(0, 累计费用 - 精英点数)` 额外消耗。宿主按 wave+slot 提供出怪槽位身份与附件读取；MagicLib 出怪时读取自己的附件直接绑定，不重抽/不重复扣费。绑定阶段仍会执行既有法术合成规则（例如同时抽到尸界唤生+小鬼闹市会合成为僵尸闹市），属于预抽集合的确定性结果。未被预定的普通槽位不在关卡入口预抽，仍按原运行期逻辑处理；系统2仍逐只出怪随机。旧版预编排存档（无规划附件）读档后仍回退为运行期抽取。
- **不改变本波僵尸总数与出怪节奏**。
- 预算无法继续支付任何可出场精英时，剩余点数直接弃置，不会结转到下一波。正常模式下本波「预定精英自身点数之和 + 槽位规划扩展额外消耗」不超过预算；扩展竞争导致的候选取消以实际槽位计划为准。
- **无限制出精英怪**（默认关）：开启后，当随机抽中的精英点数超过剩余预算时，仍会直接入选并结束本波精英选择（允许超支）。
- **未预先确定的动态僵尸改用系统 2**：系统 1 只对关卡开始时已写入波次槽位计划的预定出怪生效；关卡进行中不经过该初始波次计划、由其他来源动态出现的僵尸（如墓碑升起、泳池/天空额外空投、精英/第三方召唤物、额外追加生成等 `AddZombieInRow`）不占用系统 1 预编排槽位与预算，而是按系统 2 的随机规则处理（每只 1/N 概率、只抽基础原型一致的允许精英）。计划波次内的蹦极投放、雪橇替代等仍属于系统 1 预定出怪，按预算表执行。

### 系统 2：随机出怪

适合“每一只怪都有机会变异”的玩法。

- 没有点数预算。
- 凡是通过 `AddZombieInRow` 出场的僵尸都会参与判定，包括波次出怪、墓碑升起、蹦极、空投、小游戏特殊出怪以及各种召唤物。
- 每只僵尸按 **1/N** 概率尝试精英化（默认 **1/5**）。
- 命中后只从**基础原型与该僵尸一致**的允许精英中抽选（自定义原型僵尸只匹配其父链根自定义原型相同的子精英；纯原版僵尸只匹配无自定义父原型的精英）。
- 精英原型注册字段 `ZombieWeight` 为固定默认权重（默认 1000）：解析允许池时 `ZombieWeight <= 0` 的精英会被剔除，不进入精英池。
- 系统2命中后抽选权重为 `ZombieWeight / ElitePoints`：例如固定权重均为1000时，1点权重1000、2点500、4点250；可用不同 `ZombieWeight` 调整不同精英的稀有度。0 点精英按分母1处理（权重=ZombieWeight）。
- 不允许出精英时保持普通，不消耗任何补偿。
- 系统 1 启用时的动态僵尸回退也使用这一随机规则（日志标记 `系统2 命中/系统1动态怪`），不影响系统 1 预编排状态；纯系统 2 模式下所有 `AddZombieInRow` 出场僵尸仍全部参与。

### 生成僵尸的精英化三态策略（`ModZombieElitePolicy`）

宿主 `Lawn.Modding.ModSpawnApi` / `Board.AddZombieInRow` / `ModContentRegistry` 与 `ModLevelFlowContext` 的生成 API 支持为单次生成指定精英化策略，默认值为 `MayBeElite = 0`（保持既有行为）：

| 策略值 | 含义 | `elite_waves` 行为 |
|---|---|---|
| `MayBeElite = 0` | 可能为精英 | 系统 1 直接按关卡开始时预编排的槽位生成预定精英（普通槽位保持普通，不再运行时转化）；系统 2 按 1/N 概率随机转换 |
| `MustBeElite = 1` | 必为精英 | 忽略 1/N 概率，直接由系统 2 池确定性强制抽选同基础原型/同根的可用精英（仍检查行可生成性与基础原型匹配），日志 `[强制精英] ... chance=forced`；若没有可用精英则保持普通并写告警 |
| `MustNotBeElite = 2` | 必为非精英 | 跳过精英转化并保持普通；仍执行 `PostSpawnHooks`（`ConvertedToElite=false`）。系统 1 的预定精英槽位已由槽位计划直接生成精英原型，普通槽位不会被运行时转化 |

- 策略在 `ModSpawnApi.OnSpawning` 的 `ModZombieSpawningEventArgs.ElitePolicy` 中可见且可改写，最终值传入 `Board.AddZombieInRow` 并记录在 `Zombie` 上，`ZombieAdded` 事件参数 `ModZombieEventArgs.ElitePolicy` 可读取该值；僵尸回收 `Reset` 时恢复默认。
- 我是僵尸模式等 `elite_waves` 整体禁用场景在策略处理前直接返回。
- 预览/UI 僵尸跳过转化的规则仍保留：`MustNotBeElite` 时不做预览转化，`MayBeElite`/`MustBeElite` 按预览路径处理且不触发玩法 `PostSpawnHooks`。

### 适用范围

- **我是僵尸（I, Zombie）**：完全禁用，不会精英化。
- **有关卡波次的关卡**：跟随 MOD 菜单中配置的系统。
- **无波次关卡**（例如砸罐子等）：默认采用系统 2；如果没有对应的允许精英或没有僵尸出场，则不产生效果。

---

## 关卡允许池 `config.json`

放在 `Mods/elite_waves/config.json`。默认配置为空允许池（`defaultAllowed: []`、`rules: []`），此时不会出精英；只有配置进允许池且已由内容 MOD 注册的精英才会出场。

```json
{
  "defaultAllowed": [],
  "rules": [
    {
      "adventure": [1, 2, 3, 4, 5],
      "allowed": ["my_mod.elite_guardian", "my_mod.elite_runner"]
    },
    {
      "gamemode": ["GAMEMODE_SCARY_POTTER_1"],
      "allowed": ["my_mod.elite_guardian"]
    },
    {
      "customLevelId": "my_mod.adv_snow_trial",
      "allowed": ["my_mod.elite_summoner"]
    }
  ]
}
```

上例中的 `my_mod.*` 仅为占位示例，需要替换为实际内容 MOD 注册的精英原型 Id。

### 规则匹配

一条规则可以同时写多个字段，多个字段之间是 **AND**；多条规则可以同时命中同一关，`allowed` 取**并集并按 id 去重**。

| 字段 | 类型 | 匹配条件 |
|---|---|---|
| `adventure` | 整数数组，值域 1–50 | 当前为冒险模式或 QuickPlay 1–50，且当前关卡号在数组中 |
| `gamemode` | 字符串数组 | 与当前 `GameMode` 枚举名精确匹配（例如 `GAMEMODE_ADVENTURE`、`GAMEMODE_SCARY_POTTER_1`） |
| `customLevelId` | 字符串 | 与当前自定义关卡 id 精确匹配（由 `ModLevelRegistry` 注册的关卡） |
| `allowed` | 字符串数组，必填 | 该规则允许出场的僵尸原型 id 列表 |

没有命中任何规则时使用 `defaultAllowed`；默认配置为空数组，即该关不出精英。

### 优先级（最高层）：其他 MOD 的按关卡精英类型覆盖

`ModLevelSpawnApi.SetEliteTypes(levelKey, eliteIds, priority)` 可以为任意关卡（包括其他 MOD 的自定义关卡）覆盖精英允许池；普通出怪可用 `SetAllowedZombieTypes` 自定义本关原版加权随机允许表，或用 `SetWaveZombiePlan(s)` 直接指定每波完整出怪列表（顺序/数量/重复次数）。同一字段多条贡献按 `Priority` 大者优先、同优先级后注册者优先。此层**替换**下面所有来源，清除后自动回落到下一层。完整 API、普通出怪类型/允许表/精确波次列表覆盖及上下文键规则见 [LEVEL_SPAWN_API.md](LEVEL_SPAWN_API.md)。

```csharp
// 其他 MOD 修改自定义关卡的精英类型（无需是该关卡 Owner）
ModLevelSpawnApi.SetEliteTypes("other_mod.elite_trial", new[] { "my_mod.elite_captain" }, priority: 10);
ModLevelSpawnApi.ClearEliteTypes("other_mod.elite_trial");
```

### 次高层：自定义关卡自己的允许精英白名单

自定义关卡可以直接声明"本关允许哪些精英"，优先级高于精英怪自身的允许规则、`config.json` 规则以及 `defaultAllowed`。解析顺序：

1. **`ModLevelSpawnApi.SetEliteTypes` 生效的按关卡覆盖**（任意 MOD；最高优先级，替换下面全部来源）。
2. **自定义关卡自己声明了 `AllowedEliteIds`（非 null）且没有更高优先级的 `SetEliteTypes` 覆盖**：只使用这份白名单，**替换而不是合并**其它来源；即使精英自身规则只在别的关卡/模式生效，只要关卡白名单列出了它的原型 Id 就可在本关出现；未列出的精英即使自身规则命中或属于默认池也不会出现。
   - 显式空数组 = 本关禁止所有精英（同样覆盖其它规则/默认池，便于做无精英的特殊关）。
3. 关卡未声明（`AllowedEliteIds == null`）：保持原来的 `config.json` / `EliteWavesApi` 规则匹配，命中多条取并集。
4. 仍无规则命中：`config.json defaultAllowed` 与 `EliteWavesApi.RegisterDefaultAllowed` 合并兜底。

白名单只提供允许池，仍由 `elite_waves` 的系统1/系统2规则抽取；尚未注册/未激活的精英 Id 在解析池时跳过；只允许关卡所属 MOD 设置或清除白名单。

```csharp
// 方式 A：注册关卡时直接声明（null/省略=不覆盖，沿用普通规则）
ModLevelRegistry.Register(new ModLevelDefinition
{
    Id = "my_mod.elite_trial",
    Name = "精英试炼",
    Category = ModLevelCategory.MiniGame,
    TemplateGameMode = 0,
    AllowedEliteIds = new[] { "elite_forms.elite_summoner", "my_mod.elite_captain" }
});

// 方式 B：关卡注册后由所属 MOD 设置（列表去重、保存快照，后续修改传入数组不影响已注册值）
ModLevelRegistry.RegisterAllowedElites("my_mod.elite_trial", "my_mod.elite_captain");

// 显式空列表：本关禁止所有精英
ModLevelRegistry.RegisterAllowedElites("my_mod.elite_trial");

// 清除关卡覆盖，恢复精英自身规则/config/default 的正常解析
ModLevelRegistry.ClearAllowedElites("my_mod.elite_trial");

// 只读查询：true 表示该关有白名单覆盖（ids 可为空数组），false 表示未声明/关卡不存在
string[] allowedForLevel;
bool declared = ModLevelRegistry.TryGetAllowedEliteIdsForLevel("my_mod.elite_trial", out allowedForLevel);
```

`AddAll.Levels` 门面同样提供 `RegisterAllowedElites(levelId, params string[] eliteIds)`、`ClearAllowedElites(levelId)`、`TryGetAllowedElites(levelId, out ids)`。同 Id 重新注册关卡时按新定义的 `AllowedEliteIds` 替换（新定义省略/null 会清除旧白名单）；关卡所属 MOD 卸载/热重载会一并清理。

### 校验与回退

- `allowed` 中尚未注册的 id 会被跳过并写入日志。
- 原型未激活、或 `ElitePoints < 0` 的条目会被剔除并记日志。
- `config.json` 不存在、不是合法 JSON、包含未知字段/错误类型/非法枚举名/未知 GameMode 等错误时，**整体按“无允许池”降级**（该关不出精英），错误写入日志，不会崩溃。
- 单独安装 `elite_waves` 而不安装任何内容 MOD 时，由于没有已注册的精英原型，关卡不会出精英；需先安装提供精英原型的内容 MOD 再配置允许池。
- 修改配置后可在 MOD 菜单点击「重新加载精英配置文件」，或重启游戏生效；MOD 菜单也可查看当前关卡允许池与最近一波结果。

---

## 在代码中注册允许池（开发者 API）

内容 MOD 无需修改全局 `config.json`，可在自己的 `OnModLoaded` 中通过引擎公开 API `Lawn.Modding.EliteWavesApi` 声明**自己注册的精英**在哪些关卡出场。两种来源（`config.json` 与代码规则）会合并：只要任一规则命中，就将命中的全部允许 Id 取并集去重。若其他 MOD 使用 `ModLevelSpawnApi.SetEliteTypes` 或自定义关卡声明了自己的 `AllowedEliteIds`，则以更高优先级覆盖（见上节），此时不再合并这些规则。

### 声明单个精英

```csharp
using Lawn;
using Lawn.Modding;

public static class MyEliteMod
{
    public static void OnModLoaded(ModInfo info)
    {
        // 先用 ModContentRegistry.RegisterZombieArchetype 或 AddAll 构建器注册原型
        // ...

        // 冒险模式 / QuickPlay 的 1、2、3 关允许出现
        EliteWavesApi.RegisterAllowed("my_mod.elite_guardian", adventure: new[] { 1, 2, 3 });

        // 任意匹配此 GameMode 枚举名的关卡允许出现
        EliteWavesApi.RegisterAllowed("my_mod.elite_guardian",
            gameModes: new[] { "GAMEMODE_CHALLENGE_BEGHOULED" });

        // 自己的自定义关卡（由 ModLevelRegistry 注册的关卡 id）允许出现
        EliteWavesApi.RegisterAllowed("my_mod.elite_guardian",
            customLevelIds: new[] { "my_mod.level_1", "my_mod.level_2" });
    }
}
```

### 一条规则多个精英 / 多条件 AND

```csharp
// 同一规则中 adventure + customLevelIds 同时满足才命中（AND）
EliteWavesApi.RegisterRule(
    "my_mod.final_pool",                         // 规则 id：同 MOD 内重复注册会覆盖旧规则
    new[] { "my_mod.elite_a", "my_mod.elite_b" }, // 允许多个精英 Id
    adventure: new[] { 5 },
    customLevelIds: new[] { "my_mod.level_5" });
```

- 一条规则内同时写 `adventure`、`gameModes`、`customLevelIds` 时，各字段条件为 **AND**。
- 多次调用 `RegisterAllowed` / 注册多条规则时，命中结果取 **并集并按 Id 去重**。
- `EliteWavesApi.RegisterRule` 同一 Owner 内相同 `ruleId` 会覆盖旧规则；不同 MOD 的规则互不冲突。
- `EliteWavesApi.RegisterAllowed(...)` 每次调用创建独立规则；自动按调用方程序集归属 Owner。

### 全局兜底（可选）

```csharp
// 当没有任何 config/code 规则命中时，与 config.json 的 defaultAllowed 合并作为兜底池
EliteWavesApi.RegisterDefaultAllowed("my_mod.elite_rookie");
```

### 归属与清理

- Owner 自动取调用 API 的 MOD 程序集；MOD 热重载/卸载时引擎自动移除该 MOD 注册的全部代码规则与全局兜底项。
- 原型可在注册规则之前或之后注册；允许池在 `LevelStarted`（以及每波/出怪时的空池重试）按当时已注册且活跃的原型解析。
- `adventure` 值域 `1..50`；`gameModes` 必须是有效的 `Lawn.GameMode` 枚举名字符串；空 Id、未知枚举、越界关号会在调用时抛 `ArgumentException` / `ArgumentOutOfRangeException`，便于开发期尽早发现错误。
- 代码规则只是贡献允许池；仍由 `elite_waves` 的系统1/系统2 规则决定如何选怪、概率与转化。如果 `elite_waves` 未加载，这些规则只被保存，不会产生实际出怪效果。
- 并提供只读查询用于调试：`EliteWavesApi.GetRules()`、`EliteWavesApi.GetAllowedIdsForContext(gameMode, level, customLevelId, out bool anyRuleMatched)`、`EliteWavesApi.GetDefaultAllowedIds()`、`EliteWavesApi.RemoveRule(ruleId)`、`EliteWavesApi.RemoveByOwner(ownerId)`。

> 示例：内容 MOD `my_mod` 注册精英 `my_mod.elite_guardian` 后调用 `EliteWavesApi.RegisterAllowed("my_mod.elite_guardian", adventure: new[] { 1, 2, 3 })`，进入冒险前 3 关时允许池即包含该精英；不需要用户改动 `Mods/elite_waves/config.json`。

---

## MOD 菜单设置

设置会自动保存到 `Mods/elite_waves/mod_config.ini`：

| 配置 | 可选值 | 默认 | 说明 |
|---|---|---|---|
| 精英出怪系统 | 系统1：按波次编排 / 系统2：随机出怪 | 系统1 | 有关卡波次时使用的系统（每关开始时解析；我是僵尸始终禁用） |
| 系统1 精英预算倍率 | `1/10`、`1/8`、`1/5`、`1/4`、`1/3`、`1/2`、`1/1`、`2/1` | `1/3` | 精英预算 = `floor(该波原版僵尸点数 × 倍率)` |
| 系统2 精英化概率 | `1/10`、`1/8`、`1/5`、`1/4`、`1/3`、`1/2` | `1/5` | 每只僵尸成为精英的概率 |
| 无限制出精英怪 | 开 / 关 | 关 | 仅系统1：超预算抽中的精英仍然入选并结束本波选怪 |

倍率/概率档位修改后下一次选怪/下一只出怪即应用；系统切换在下一关生效。

---

## 日志与排查

日志位于 `Mods/elite_waves/elite_waves_log.txt`（PC 为游戏执行目录下；Android 为应用 MOD 根目录下），同时输出到控制台/logcat：

- MOD 加载与 `config.json` 解析结果、允许池解析明细；
- 系统 1 关卡开始：`[预编排]` 每波原版点数、倍率、精英预算、计划槽位数、候选抽中列表、精英自身点数、槽位规划扩展额外消耗、剩余/结转小数；逐只记录 `槽位#N 精英 规划扩展额外消耗=X 预算剩余=Y`，以及因规划扩展额外消耗导致预算不足被取消的候选；整关写入槽位计划与宿主规划附件后记录完成摘要；
- 系统 1 每波：`[系统1 选怪/预编排]` 与 `[系统1 波次详情/预编排]`（直接读取关卡开始时的预定结果，不再重新随机；日志含 `plannedElite`、`plannerExtra`、`remaining`）；
- 系统 1 出怪：`[系统1 预定精英出怪]`（槽位直接生成的预定精英、行号、自身点数已计入预留、剩余可用预算；规划扩展的具体效果由各自 MOD 按宿主附件应用，不写入 elite_waves 日志）；
- 系统 2 每次命中：原类型、行号、目标精英、基础原型与概率；
- 三态策略日志：`[强制精英] ... chance=forced`、`[系统1 跳过精英/强制非精英]` 与无法强制精英时的告警；
- 无效配置与转化失败告警。

MOD 加载时会运行纯算法自检（不依赖棋盘），包括预算/数量上限、无限制超支、0 点精英、五行配平与偏斜弃置、系统2概率与权重、强制精英无视 1/N 且保留基底/行限制、配置匹配/非法回退、有效系统解析、代码规则/全局兜底/按 Owner 清理等（30 passed），结果写入同一日志。

---

## 与内容 MOD 的配合

任何通过 `ModContentRegistry.RegisterZombieArchetype` 注册且 `IsActive` 的僵尸原型都可以进入允许池，只要：

- `ElitePoints >= 0`；
- `BaseZombieType` 填写对应原版 `ZombieType` 的整数值；实际转化匹配除有效基础 `ZombieType` 一致外，还要求自定义根父原型一致（无父原型精英 ↔ 原版僵尸；有自定义父原型精英 ↔ 该自定义父原型僵尸）。

转化使用 `ModContentRegistry.TransformZombie(zombie, archetypeId, preserveHealthPercent: true, clearStatuses: false)`，会保留位置/行号、映射生命百分比、重新着色并触发精英原型的 `OnSpawn` 及其行为逻辑。精英的周期攻击、召唤、受伤封顶、死亡效果等完全由原型定义/内容 MOD 的行为决定。

需要编写新的精英内容 MOD 时，可参考 [AddAll API 介绍](ADD_ALL_API.md) 与 [EliteFormsDemo](../Mods/Samples/EliteFormsDemo/EliteFormsMod.cs)。

> **原型外观补充**：`ModZombieArchetypeDefinition.TintA`（0~255，默认 255）与 `TintR/G/B` 一起作为原型着色应用，经 `Zombie.mModTintA` 在重动画绘制时按 alpha 相乘，可实现「几乎透明」等半透明精英；该 alpha 随原型着色/读档重套保留。原生防具除铁门/铁桶外也支持路障帽：`OriginalHelmType = HelmType.HELMTYPE_TRAFFIC_CONE`，`OriginalHelmHealth` 可覆盖原版 370（例如精英帽 740），转化/刷出时按原型重置帽血量并维护 CONE1/2/3 阶段贴图（详见 [MOD_ARMOR_API.md](MOD_ARMOR_API.md)）。

---

## 动态僵尸/精英点数与出怪后处理钩子（外部模组扩展）

### 1. 动态点数 API（宿主 `Lawn.Modding.ModContentRegistry`）

| API | 说明 |
|---|---|
| `ModZombieArchetypeDefinition.ZombiePointsProvider` | `Func<ModZombiePointContext, int>`：自定义普通僵尸原型动态点数；返回 `>=0` 覆盖静态 `ZombiePoints`，返回负数或抛异常回退静态值 |
| `ModZombieArchetypeDefinition.ElitePointsProvider` | `Func<ModZombiePointContext, int>`：原型/精英动态精英点数；返回 `>=0` 覆盖静态 `ElitePoints`，不影响精英身份分类 |
| `GetZombiePoints(int id, object board, int wave)` / `GetElitePoints(int id, object board, int wave)` | 按当前棋盘/波次实时解析原型点数（精英身份的 `GetZombiePoints` 恒为 0） |
| `RegisterVanillaZombiePointsProvider(ZombieType type, Func<ModZombiePointContext,int> cb, int priority = 0)` | 动态覆盖原版 `mZombieValue`：按 `priority` 降序、后注册优先逐个求值；回调返回负数或抛异常则顺延下一条，全部未采用时回退静态 `mZombieValue`。返回 token |
| `UnregisterVanillaZombiePointsProvider(int token)` / `ClearVanillaZombiePointsProvidersByOwner(string)` | 注销单个或按 MOD 归属清理（`ModContentRegistry.UnregisterByOwner` 也会自动清理该 Owner 的原版点数回调） |
| `GetVanillaZombiePoints(ZombieType t, object board, int wave[, int fallback])` | 查询原版类型当前生效点数；原生 `Board` 出怪选怪与预算扣减、`CutScene`、`ModWaveApi` 均已改走该方法 |
| `GetArchetypeIdOfZombie(object zombie)` | 返回僵尸实例当前绑定的自定义原型数字 Id（纯原版为 0） |

`ModZombiePointContext` 字段：`Board`（`object` 棋盘引用）、`ArchetypeId`、`BaseZombieType`、`IsVanillaZombie`、`ZombieType`、`Wave`、`GameMode`、`Level`。
精英身份分类始终按静态属性判定（不随动态点数在 0 上下跳动），`elite_waves` 在选池、选怪、转化与预告前会实时调用 `GetElitePoints` 刷新精英池点数，而非使用建池快照。

### 1.1 关卡预览 / UI 展示僵尸的转化与隔离

- `CutScene` 街头预告僵尸（`mFromWave = -2`）与 UI 展示僵尸（`mFromWave = -3`）均属于 `ModWaveApi.IsNonGameplayZombie`（详见 `LEVEL_SPAWN_API.md` 第 7 节）。
- **预览转化**：系统1 预编排的精英已在波次槽位计划中，`CutScene` 会直接按预定精英原型生成预告，`PreviewEliteResolver` 不再替换这些已预定精英；未被预定的普通/自定义原型仍可由 `PreviewEliteResolver` 按系统2规则提供随机精英外观预览。`OnZombieAdded` 对非实战预览/UI 僵尸保留系统2 `ApplySystem2ToZombie` 分支（已预定的精英预览直接跳过），不消耗系统1预算。
- **不触发玩法后处理**：非实战僵尸不执行 `RunPostSpawnHooks`（`RunPostSpawnHooks` 入口与 `EliteWavesPostSpawnHooks` 调用前均有 `ShouldRunPostSpawnHooks` 拦截），避免给预览怪挂上自动施法等战斗逻辑。预览结束时原版 `RemoveCutsceneZombies` 会对它们统一 `DieNoLoot`，订阅 `ZombieDied` 等事件的 MOD 应使用 `ModWaveApi.IsNonGameplayZombie`（或 `e.IsNonGameplayZombie`）过滤。

### 2. `elite_waves` 出怪后处理钩子（`EliteWaves.EliteWavesPostSpawnHooks`）

供外部模组（如魔法版 `MagicLib` 的僵尸抽法术子模块）在 `elite_waves` 完成本只怪的转化后做**仅作用于该僵尸实例**的强化，无需编译期引用 `EliteWavesMod.dll`（可反射调用 `Register`）：

```csharp
IDisposable handle = EliteWavesPostSpawnHooks.Register(ctxObj => {
    // ctxObj 为 EliteWavesPostSpawnContext；返回要扣的本波精英预算点数（仅系统1生效，系统2忽略返回值）
    return 0;
});
// handle.Dispose() 即注销
```

`EliteWavesPostSpawnContext` 属性：`Board`、`Zombie`、`Row`、`Wave`、`SystemKind`（`1`=系统1波次怪，`2`=系统2出怪及系统1下的非预定动态怪）、`ConvertedToElite`、`BaseZombieType`、`InitialArchetypeId`、`FinalArchetypeId`、`RemainingBudget`、`RemainingZombieBudget`、`ZombiePointsSpent`。预规划附件不放入本上下文；需要读取的 MOD 使用宿主 `ModWaveApi.GetPlannedSlotIndex(zombie)` + `ModWavePlanExtensions.TryGetAttachment(board, wave, slot, ownerId)`。

- **联合预编排、预算与持久化**：系统 1 在关卡开始时逐槽位调用宿主规划器，把「精英自身点数 + 各规划器申报的额外消耗」全部计入本波计划并预留；`sWaveEliteBudgetRemaining` 初值为扣除全部预规划成本后的剩余预算（旧档无附件时重建为 `PoolPointsBudget - Spent`）。预定精英出怪时只记录行点数，不再为规划期间已申报的成本重复扣费；规划器附件由宿主按 `wave:slot` 持久化，读档自动恢复，出怪时按槽位读取。其他监听者仍可从 `RemainingBudget` 中申报扣费；若某槽位被特殊逻辑替换/未生成，其附件与已申报成本保留在计划中但不退款。总额满足 预定精英自身点数之和 + 规划扩展额外消耗 <= 本波精英总预算（无限制模式允许超支）。预算扣费**不会**混入 `sRowPoints`。
- **系统 2 特例**：`SystemKind == 2` 时 `elite_waves` 忽略钩子返回扣费（供外部模组按「不考虑精英点数、直接临时抽取」处理）。
- 多个回调按注册 token 升序依次调用，单个回调异常隔离记 `elite_waves_log.txt` 警告，不影响出怪主流程。
