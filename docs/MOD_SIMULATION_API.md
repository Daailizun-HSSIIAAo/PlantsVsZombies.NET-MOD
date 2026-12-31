# MOD 棋盘模拟服务 API（ModRng / ModScheduler / ModState）

`Lawn.Modding.ModRng`、`Lawn.Modding.ModScheduler`、`Lawn.Modding.ModState` 提供棋盘级的确定性随机、逻辑 tick 调度与结构化状态持久化，替代 MOD 各自手写 `Random`、帧计数器和 JSON 存档键。三者都与宿主存读档、Owner 卸载和热重载生命周期自动集成。

- 命名空间：`Lawn.Modding`
- 主要文件：[ModRng.cs](../DotNETPvZ_Shared/Modding/Board/Simulation/ModRng.cs)、[ModScheduler.cs](../DotNETPvZ_Shared/Modding/Board/Simulation/ModScheduler.cs)、[ModState.cs](../DotNETPvZ_Shared/Modding/Board/Simulation/ModState.cs)、[ModSimulationRuntime.cs](../DotNETPvZ_Shared/Modding/Board/Simulation/ModSimulationRuntime.cs)
- 自检文件：[ModSimulationSelfTest.cs](../DotNETPvZ_Shared/Modding/SelfTests/ModSimulationSelfTest.cs)（`--mod-verify` 输出“MOD 模拟服务 API 自检”）
- 不需要声明 `add_all` 依赖；任何 MOD 直接调用即可。
- 首次使用的通用约定：`board` 参数传宿主事件/API 给出的棋盘对象（`object`，即 `ModBoardEventArgs.Board`）；**owner 自动取调用方 MOD id，MOD 不需要也不应手写 owner**；名字（streamId / taskId / 状态 key）必须非空、≤128 字符、不以 `@` 开头、不含控制字符；所有入口异常隔离，非法参数只记日志并返回安全值，不会中断游戏。

---

## 1. 三个服务如何分工

| 服务 | 适合保存什么 | 生命周期 |
|---|---|---|
| `ModRng` | 掉落、随机事件、随机 AI 等可复现随机序列 | 流懒创建；随存档恢复内部状态；Owner 卸载/热重载清理 |
| `ModScheduler` | 延迟触发、周期性效果（每 N 个逻辑 tick） | 匿名任务不跨存档；具名任务随存档延续，读档后重新绑定回调 |
| `ModState` | 需要跨存档保留的结构化业务状态（波次加成、叠层、冷却等） | 注册一次；每棋盘独立实例；存取/存读档自动序列化 |

“**持久化状态与临时回调分离**”是共同原则：存档只写入字符串与稳定 ID（随机状态、任务 ID/周期/剩余 ticks、状态版本/数据），**委托回调不序列化**。读档或热重载后，MOD 重新注册/重新绑定即可继续。

---

## 2. ModRng：棋盘级确定性随机流

### 2.1 设计与隔离

- 每个 `(棋盘, owner, streamId)` 一条独立流；**不同棋盘、不同 owner、不同 streamId 互不影响**，不会消耗游戏原版随机数。
- 种子由棋盘 `mBoardRandSeed`、owner、streamId 经稳定哈希（FNV-1a 64 + SplitMix64）派生，与进程、平台、运行次数无关。
- 流在第一次抽取时懒创建；算法为 SplitMix64，内部状态为 64 位值，可序列化为不透明字符串 `r1:<16 位十六进制>`。
- 首次使用时的初始状态由种子决定；之后每次抽取推进状态。同一棋盘上切换 streamId 不会扰动其他流。
- 线程/重入安全：所有操作在可重入锁内完成；回调内重入抽取不会读到半更新状态。
- 热重载/卸载：Owner 清理会移除该 owner 的流；热重载（`preserveData`）会先把当前状态刷新为快照，下一次抽取自动从快照继续。

### 2.2 API

```csharp
using Lawn.Modding;

object board = /* 当前棋盘 */;

int a = ModRng.NextInt(board, "my_mod.loot");             // [0, int.MaxValue)
int b = ModRng.NextInt(board, "my_mod.loot", 100);        // [0, 100)
int c = ModRng.NextInt(board, "my_mod.loot", -5, 5);      // [-5, 5)
float f = ModRng.NextFloat(board, "my_mod.loot");         // [0, 1)
float g = ModRng.NextFloat(board, "my_mod.loot", -2f, 3f); // [-2, 3)
bool coin = ModRng.NextBool(board, "my_mod.loot");        // 约 50%
bool drop = ModRng.Chance(board, "my_mod.loot", 0.25f);   // 25%
ModRng.Shuffle(board, "my_mod.shuffle", myList);          // Fisher–Yates 原地洗牌
```

| 方法 | 说明 |
|---|---|
| `int NextInt(object board, string streamId)` | `[0, int.MaxValue)` |
| `int NextInt(object board, string streamId, int maxExclusive)` | `[0, maxExclusive)`；`maxExclusive <= 0` 记日志返回 0 |
| `int NextInt(object board, string streamId, int minInclusive, int maxExclusive)` | `[min, max)`；区间非法记日志返回 `min` |
| `float NextFloat(object board, string streamId)` | `[0, 1)` |
| `float NextFloat(object board, string streamId, float minInclusive, float maxExclusive)` | `[min, max)`；NaN/无穷/非法区间记日志返回 `min` |
| `bool NextBool(object board, string streamId)` | 约 50% |
| `bool NextBool(object board, string streamId, float probability)` / `bool Chance(object board, string streamId, float probability)` | `probability <= 0` 恒 false、`>= 1` 恒 true（**不创建流、不推进状态**）；NaN 视为 false |
| `void Shuffle<T>(object board, string streamId, IList<T> list)` | 原地 Fisher–Yates；列表为 null 或元素 <2 时不做任何事 |
| `string GetState(object board, string streamId)` | 读取流状态；流不存在且无快照时返回 null |
| `bool SetState(object board, string streamId, string state)` | 恢复/创建流状态；字符串非法返回 false |
| `bool HasStream(object board, string streamId)` | 运行时流或尚未消费的存档快照是否存在 |
| `bool RemoveStream(object board, string streamId)` | 移除运行时流与存档快照；下次从派生种子重新开始 |
| `bool ResetStream(object board, string streamId)` | 等价于移除后重置到初始派生种子 |

### 2.3 手动保存/恢复状态

```csharp
string snapshot = ModRng.GetState(board, "my_mod.loot");
// ... 需要回滚/回放时：
if (!ModRng.SetState(board, "my_mod.loot", snapshot)) { /* 快照损坏，已记日志 */ }
```

`GetState`/`SetState` 仅操作当前 owner 的流；跨棋盘/跨 owner 不共享状态。正常存读档由宿主自动处理，无需手动调用。

---

## 3. ModScheduler：按棋盘逻辑 tick 调度

### 3.1 计时与触发规则

- 计时单位是 `Board.UpdateGameObjects` 的逻辑 tick，**不使用真实时间**；宿主在每个 `UpdateGameObjects` 末尾（全部 MOD 更新 Hook 之后）推进一次调度器。
- `After(n)`：注册后的第 n 个 tick 触发一次；`Every(n)`：注册后的第 n 个 tick 首次触发，之后每 n 个 tick 触发一次。`n <= 0` 按 1 处理。
- 同一 tick 内到期的任务按注册顺序（sequence）执行；回调抛出的异常被隔离并记日志，其余任务继续执行。
- 回调内重入 `Board.UpdateGameObjects` 不会递归推进调度器；回调内可以安全地 `After/Every/Cancel`。
- 回调内调用 `ModState`/`ModRng` 是安全的（同一可重入锁）。

### 3.2 匿名任务（不跨存档）

```csharp
int handle = ModScheduler.After(board, 90, () => { /* 1.5 秒后触发一次（90 tick） */ });
int loop   = ModScheduler.Every(board, 300, () => { /* 每 300 tick 触发 */ });
ModScheduler.Cancel(board, handle);   // 只能取消自己 owner 的任务
```

- 返回 `int` 句柄（>0；注册失败返回 0）。匿名任务不写存档，读档/热重载后不会恢复，适合纯表现或可重建的临时效果。

### 3.3 具名任务（可跨存档延续）

```csharp
// 注册（taskId 在本 MOD 内唯一；可带命名空间）
ModScheduler.After(board, "my_mod.bonus_once", 120, OnBonusOnce);
ModScheduler.Every(board, "my_mod.tick", 300, OnTick);

bool exists   = ModScheduler.HasTask(board, "my_mod.tick");
int  remain   = ModScheduler.GetRemainingTicks(board, "my_mod.tick"); // 不存在返回 -1
string[] ids  = ModScheduler.GetTaskIds(board);
bool removed  = ModScheduler.Cancel(board, "my_mod.tick");
int  cleaned  = ModScheduler.RemoveByOwner(board);                       // 清理自己全部任务（含存档快照）
int  cleaned2 = ModScheduler.RemoveByOwner(board, "other_owner_id");     // 清理指定 owner（管理用途）
```

持久化设计（**任务 ID + 剩余 ticks，回调不序列化**）：

- 存盘快照只记录 `mode(一次/周期) / interval / remaining`；存档前由宿主自动写出，不需要手动保存。
- 读档后任务以**挂起**状态恢复：`HasTask` 为 true、`GetRemainingTicks` 返回保存的剩余 ticks，但**不计时、不触发**。
- MOD 用**相同 taskId** 再次调用 `After/Every` 即绑定/更新回调，并从保存的剩余 ticks 继续，**不会重置进度**：
  - 相同模式：保留剩余 ticks，替换回调；`Every` 用新 interval，若剩余 ticks 大于新 interval 则收敛到新 interval。
  - 模式变化（`After` ↔ `Every`）：按新定义重建并丢弃旧模式快照。
  - 回调为新代码（热重载后）时同样适用。
- 一次性任务触发后自动移除（运行时与快照）；`Cancel` 同时删除运行时任务与快照，避免下次存档复活；`RemoveByOwner` 清理该 owner 的全部匿名/具名任务与任务快照。
- 任务按 `owner + taskId` 隔离：不同 MOD 可以使用相同 taskId，互不影响。

### 3.4 读档/新关卡中的推荐写法

```csharp
// OnModLoaded 中订阅（注意用 ModLevelEventApi，事件参数 Board 为 object）
ModLevelEventApi.LevelStarted += OnLevelStarted;
ModLevelEventApi.LevelLoaded  += OnLevelLoaded;

private static void OnLevelStarted(object sender, ModBoardEventArgs e)
{
    object board = e.Board;
    ModScheduler.Every(board, "my_mod.tick", 300, OnTick);
}

private static void OnLevelLoaded(object sender, ModBoardEventArgs e)
{
    object board = e.Board;
    // 读档后重新绑定同名任务：沿用剩余 ticks；未重新绑定的任务保持挂起并继续随存档保存。
    ModScheduler.Every(board, "my_mod.tick", 300, OnTick);
    ModScheduler.After(board, "my_mod.bonus_once", 120, OnBonusOnce);
}
```

> 读档不会触发 `LevelStarted`；`LevelLoaded` 在调度器/状态恢复之后、`BoardLoaded` 之后触发。只在 `LevelStarted` 注册任务的 MOD，读档后任务会保持挂起（不会丢剩余进度，但也不会执行），直到用相同 ID 重新注册。若希望自动延续，请在 `LevelLoaded`（或 `BoardLoaded` 事件）中重新注册。

### 3.5 生命周期

- 新关卡（`Board.InitLevel`）、读档开始（`Board.LoadFromFile`）、棋盘销毁（`DisposeBoard`）：清空运行时任务，不触碰存档数据。
- Owner 卸载（`ModLoader.CleanupOwnerRuntime`）：移除该 owner 的全部任务与快照；彻底卸载时同时移除存活棋盘上的模拟保留键，存档文件不变。
- 热重载（`preserveData=true`）：先把运行时具名任务刷新为快照再移除运行时；重新加载后重新注册即可从剩余 ticks 继续。匿名任务无法跨热重载。

---

## 4. ModState：结构化棋盘状态

### 4.1 注册与生命周期

```csharp
using Lawn.Modding;

public static class MyMod
{
    private sealed class BonusState { public int BonusWaves; }

    public static void OnModLoaded(ModInfo info)
    {
        ModState.Register<BonusState>(
            "my_mod.bonus",
            create:  () => new BonusState(),
            save:    s => s.BonusWaves.ToString(),
            restore: (s, text) => s.BonusWaves = int.Parse(text),
            version: 1);
    }
}
```

- `Register<T>` 是**全局定义**（按 `owner + key` 存储），每个棋盘各自持有独立实例；不同棋盘、不同 owner 之间完全隔离。
- `T` 必须为**引用类型**（class / interface / 数组等）：`restore` 通过原地修改实例工作。值类型状态请包在可变 class 中。
- 实例**懒创建**：首次 `Get/TryGet/Set` 时调用 `create`；读档/热重载时对已有快照的棋盘也会自动创建并 `restore`。
- `Register` 返回 `IDisposable`：释放时注销注册并清理注册表与内存实例，但会先把活动实例经 `save` 刷新为最新快照并保留，重新注册后可恢复最新值；通常无需手动释放，宿主在 MOD 卸载时自动清理。
- 同一 `owner + key` 重复注册会替换定义并保留现有实例；重复注册不会重置实例，也不会重复应用快照。
- 同名 key 在不同 owner 下互不冲突。

| 方法 | 说明 |
|---|---|
| `IDisposable Register<T>(string key, Func<T> create, Func<T,string> save, Action<T,string> restore, int version = 1, Func<int,string,string> migrate = null)` | 注册状态定义与代码回调 |
| `bool IsRegistered(string key)` | 自己是否已注册该 key |
| `bool Unregister(string key)` | 注销注册；先把活动实例刷新为最新快照，再清注册表与内存实例（快照保留） |
| `T Get<T>(object board, string key)` | 取该棋盘实例；未注册/类型不匹配/创建失败记日志并返回 `default(T)` |
| `bool TryGet<T>(object board, string key, out T value)` | 同上，返回是否成功 |
| `bool Set<T>(object board, string key, T value)` | 替换该棋盘实例；未注册或类型不匹配返回 false |
| `bool Remove(object board, string key)` | 移除该棋盘内存实例与快照；下次 `Get` 重新 `create` |
| `bool Reset(object board, string key)` | 用 `create()` 新建默认实例并移除快照 |

- **类型必须与注册时的 `T` 一致**；`Get<Other>`/`Set<Other>` 安全失败并记日志，不做隐式转换。
- 读取未注册 key 是安全的（`Get` 返回 default、`TryGet` false、`Set` false）；不会抛异常，也不会自动创建注册。
- 每个棋盘独立：在棋盘 A 上 `Set` 不会影响棋盘 B 的默认实例。

### 4.2 保存、恢复与版本迁移

宿主在以下固定时机自动处理，无需 MOD 手动调用：

| 时机 | 行为 |
|---|---|
| 新关卡 `Board.InitLevel` | 清空本棋盘全部状态实例（不触碰存档） |
| 存盘 `Board.SaveToFile` → `WriteSection` **之前** | 对每个已实例化状态调用 `save`，把 `版本 + 字符串` 写入保留快照（随后随现有 MOD 存档段保存） |
| 读档开始 `Board.LoadFromFile` | 清空旧运行时实例 |
| 读档 `ApplyLoaded` **之后**、`BoardLoaded` 事件 **之前** | 对已注册 key：`create` 默认实例 → 校验版本 →（必要时 `migrate`）→ `restore`；未注册 key 的原始快照保留 |
| 棋盘销毁 `DisposeBoard` | 清空运行时实例 |

版本规则（快照中保存 `save` 时的 `version`）：

1. `快照版本 == 当前 version`：直接调用 `restore(instance, payload)`。
2. `快照版本 != 当前 version` 且提供了 `migrate`：调用 `migrate(旧版本, 旧字符串)`；返回非 null 字符串则交给 `restore`；返回 null 或抛异常视为迁移失败。
3. 未提供 `migrate` 或迁移失败：记日志，**回退到 `create()` 新建的默认实例**（不抛异常、不阻断其他状态/读档）。
4. `restore` 抛异常：记日志并回退到新的 `create()` 默认实例；`create` 抛异常：`Get` 返回 default、`TryGet` false，之后 `Set` 仍可写入实例。
5. `save` 抛异常或返回 null：记日志并跳过本次快照（保留上次已保存的快照）；不影响其他状态与存档成功。单值超过 64 KB 或 owner 累计超过 256 KB 时，宿主跳过该快照并记日志（见 §5）。

```csharp
// 版本 1 → 2 的迁移示例：旧格式是纯数字；新格式追加 "|label"。
ModState.Register<BonusState>(
    "my_mod.bonus",
    create: () => new BonusState(),
    save: s => s.BonusWaves + "|" + s.Label,
    restore: (s, text) => { var p = text.Split('|'); s.BonusWaves = int.Parse(p[0]); s.Label = p.Length > 1 ? p[1] : ""; },
    version: 2,
    migrate: (oldVersion, oldPayload) =>
    {
        if (oldVersion != 1) return null;          // 不认识的旧版本 → 回退默认实例
        return oldPayload + "|migrated";            // 返回当前 version 可 restore 的字符串
    });
```

### 4.3 热重载与卸载

- `ModLoader.CleanupOwnerRuntime(owner, assembly, log, preserveData)` 会自动清理模拟服务（宿主步骤名“模拟服务”）：
  - 总是移除该 owner 的 `ModState` 注册表与全部棋盘上的内存实例、RNG 流、调度任务。
  - `preserveData=true`（热重载）：清理前先把活动状态、RNG 状态、具名任务刷新为快照；新版本 `OnModLoaded` 中重新注册相同 key 即自动从快照恢复，RNG/任务在再次使用/重新注册时从快照继续。
  - `preserveData=false`（彻底卸载）：同时移除存活棋盘上该 owner 的模拟保留键（模拟对象已卸载，无代码消费）；**存档文件中的历史数据不变**，之后加载旧存档且该 MOD 再次加载时仍可正常恢复。
- 热重载期间未重新注册的 key：其快照保留在 `board.mModData` 中，重新注册后恢复；未重新绑定的具名任务保持挂起并可继续随存档保存。
- 未注册 key 的读取安全失败，不视为异常。

---

## 5. 持久化位置、体积与兼容性

模拟服务**不改变原版存档布局，也不提升 MOD 段版本号**；它复用既有 `board.mModData` 与 MOD 存档段：

| 保留键 | 值格式 | 内容 |
|---|---|---|
| `$sim$state$<key>` | `1;<version>;<payload>` | `ModState` 的版本与 `save` 字符串 |
| `$sim$rng$<streamId>` | `r1:<16 位十六进制>` | `ModRng` 的 64 位内部状态 |
| `$sim$task$<taskId>` | `1;<mode>;<interval>;<remaining>` | 具名调度任务的模式、周期与剩余 ticks |

- 保留键写入 `board.mModData[owner]`，因此与 `ModSaveApi` 共用现有上限：**单值 ≤ 64 KB、单 owner 单棋盘累计 ≤ 256 KB（key+value 字节）、单存档 MOD 段 ≤ 1 MB**。模拟快照计入该 owner 的 256 KB；状态过大或任务/流过多导致写入失败时，宿主记日志并跳过对应快照，不阻断存档。
- `ModRng` 流/任务/状态按 owner 分账；`ModState` 每个状态一条记录，保存整个状态对象，而非逐字段键。
- 保留键对外隐藏：`ModSaveApi.GetBoardKeys/GetMyBoardKeys` 不返回 `$sim$` 前缀键；`SetBoardData/RemoveBoardData` 拒绝该前缀；`GetBoardData` 按精确 key 仍可读取（格式属于内部实现，不建议依赖）。
- 读档时保留快照被还原为运行时对象并**消费**（从 `mModData` 移除）；下次存盘自动重新写出。未注册 key 的状态快照保留原始字符串，等待注册。
- `ModSaveApi.ClearOwnerBoardData` 会连同模拟快照键一起清空当前棋盘该 owner 的全部数据，但**不会重置模拟服务运行时**（活动状态/流/任务仍在内存中，下次存盘会重新写出）。需要重置模拟状态请用 `ModState.Remove/Reset`、`ModRng.RemoveStream/ResetStream`、`ModScheduler.Cancel/RemoveByOwner`。
- 旧存档没有这些键时等价于“无模拟状态”；新存档中这些只是普通 MOD 数据条目，旧引擎读取时按既有规则忽略追加段。
- 存读档顺序：`Board.SaveToFile` → 原版字段 → `SavePendingWaves` → **`ModSimulationRuntime.OnBoardSaving`** → `ModSavePersistence.WriteSection` → `BoardSaved`；`Board.LoadFromFile` → 原版字段 → `ApplyLoaded` → `RestorePendingWaves`/自定义波次与出怪标志 → `EnsureEntityNextIdAbove` → **`ModSimulationRuntime.OnBoardLoaded`** → `ModSaveEvents.BoardLoaded` → `LevelLoaded`。

---

## 6. 完整示例：跨存档的周期效果 + 随机奖励 + 状态

```csharp
using Lawn;
using Lawn.Modding;

public static class MySimMod
{
    private sealed class MyState { public int BonusWaves; public int TotalRolls; }

    public static void OnModLoaded(ModInfo info)
    {
        ModState.Register<MyState>(
            "my_mod.state",
            create:  () => new MyState(),
            save:    s => s.BonusWaves + "," + s.TotalRolls,
            restore: (s, text) => { var p = text.Split(','); s.BonusWaves = int.Parse(p[0]); s.TotalRolls = int.Parse(p[1]); },
            version: 1);

        ModLevelEventApi.LevelStarted += OnLevelStarted;
        ModLevelEventApi.LevelLoaded  += OnLevelLoaded;
    }

    private static void OnLevelStarted(object sender, ModBoardEventArgs e)
    {
        object board = e.Board;
        ModScheduler.Every(board, "my_mod.tick", 300, () => OnTick(board));
        ModScheduler.After(board, "my_mod.opening_bonus", 180, () => OnOpeningBonus(board));
    }

    private static void OnLevelLoaded(object sender, ModBoardEventArgs e)
    {
        object board = e.Board;
        // 重新绑定同名任务：沿用存档中的剩余 ticks，不重置进度。
        ModScheduler.Every(board, "my_mod.tick", 300, () => OnTick(board));
        ModScheduler.After(board, "my_mod.opening_bonus", 180, () => OnOpeningBonus(board));
    }

    private static void OnTick(object board)
    {
        MyState state = ModState.Get<MyState>(board, "my_mod.state");
        if (state == null) return;
        state.TotalRolls++;
        if (ModRng.Chance(board, "my_mod.reward", 0.1f))
        {
            state.BonusWaves++;
            // 例如：调用宿主波次/阳光 API 施加奖励……
        }
    }

    private static void OnOpeningBonus(object board)
    {
        MyState state = ModState.Get<MyState>(board, "my_mod.state");
        if (state != null) state.BonusWaves++;
        ModRng.Shuffle(board, "my_mod.reward", myRewardPool); // 同一个流、可复现
    }
}
```

要点：`ModState.Get` 每个 tick 返回同一实例引用，状态修改直接作用在该实例上，存盘时由 `save` 一次性序列化；只有 `Set<T>` 会替换实例引用。状态类型请使用可变 class（值类型请包在 class 中）。

---

## 7. 自检覆盖

`--mod-verify` 内置“MOD 模拟服务 API 自检”（68 项断言，DX/GL 两端一致），全部使用独立 owner，结束时清理注册表、运行时与保留快照，不留下常驻注册。覆盖：

- **RNG**：同棋盘种子 + owner + streamId 跨棋盘确定性；不同种子/不同 stream/不同 owner 序列不同；流之间互不扰动；`NextInt/NextFloat` 上下界与非法参数；`Chance` 0/1 短路不推进状态、0.5 双结果；`Shuffle` 确定性与置换合法性；`GetState/SetState` 精确恢复后续序列；`RemoveStream/ResetStream`；热重载保留流状态继续序列、彻底卸载清除流/快照并回到初始种子；随真实 MOD 存档段往返并在存档点后继续序列。
- **Scheduler**：匿名 `After/Every` 的精确触发 tick、取消、回调异常隔离、owner 隔离（不能取消他人任务）；具名任务存在/剩余 ticks、同 ID 不同 owner 独立、重复注册保留剩余 ticks 与替换回调、一次性触发后移除、周期任务按新周期延续、`Cancel` 仅影响自己、`RemoveByOwner`；存档挂起、匿名不跨存档、重新注册从剩余 ticks 继续；普通卸载清理；热重载保留剩余进度并在重新注册后继续。
- **State**：注册/注销、默认值懒创建、每棋盘独立实例、owner 隔离、未注册 key 安全失败、类型不匹配安全失败、`Get/TryGet/Set/Remove/Reset` 语义、随真实 MOD 存档段往返、读档消费快照且 `ModSaveApi` 隐藏/拒绝保留前缀；v1→v2 `migrate` 成功；无 migrate 回退默认实例；`restore`/`create`/`save` 异常隔离与回退；普通卸载清理（不影响其他 owner）；热重载刷新快照后重新注册恢复最新值；`Unregister` 前刷新最新快照并在重新注册后恢复。

自检为纯数据/无头测试，不依赖游戏窗口或真实存档文件；真机存读档与桌面 DX/GL 交互未在自检中覆盖。

---

## 8. 限制与注意事项

- 计时只随 `Board.UpdateGameObjects` 逻辑 tick 前进；暂停/不更新棋盘时任务不推进。
- 匿名任务（`After/Every` 无 taskId）与未具名回调不跨存档；需要跨存档请使用具名任务并在读档后重新绑定。
- `ModState` 的实例状态在内存中是普通 CLR 对象，**实例字段不逐项持久化**；跨存档只认 `save` 返回的字符串与 `version`。修改 `save/restore` 逻辑时请提升 `version` 并提供 `migrate`。
- 被 `Remove`/`Reset` 移除的状态快照会被删除；`Unregister`/卸载不会删除快照（供重新注册恢复或旧存档读取）。
- 模拟快照与 `ModSaveApi` 共用 owner 的 256 KB 配额；超大状态请精简或拆分，超限时宿主记日志并跳过该快照，不会导致存档失败。
- `ModRng` 的随机序列只保证在同一引擎版本下稳定；跨版本若调整算法会另行在文档说明。不要用其生成需要跨版本一致的加密/外部协议随机数。
- 调度回调在宿主逻辑线程、调度器锁内串行执行；回调应避免阻塞或长时间死循环。
- 自检覆盖无头数据路径；实际关卡中的 tick 接入（`Board.UpdateGameObjects` 末尾）与存读档钩子位置已按现有宿主生命周期实现，但仍建议真机通关一次并检查 `mod_save.log` 中的 `[sim]` 日志。
