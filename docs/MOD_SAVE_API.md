# MOD 自定义数据存档 API（ModSaveApi）

`Lawn.Modding.ModSaveApi` 允许 MOD 把关卡级与实体级的自定义数据保存在原版对局存档中：随时写入内存存储，游戏在既有存档点存档时自动全量快照进存档文件，读档时自动还原并广播 `ModEvents.LevelLoaded`。

- 命名空间：`Lawn.Modding`
- 主要文件：[ModSaveApi.cs](../DotNETPvZ_Shared/Modding/ModSaveApi.cs)、[ModSavePersistence.cs](../DotNETPvZ_Shared/Modding/ModSavePersistence.cs)
- 不需要声明 `add_all` 依赖；任何 MOD 直接调用引擎公开 API 即可。

---

## 1. 能保存什么

- **载体**
  - **Board（关卡级）**：`SetBoardData / GetBoardData / ...`
  - **实体级**：`Zombie`、`Plant`、`Projectile`、`Coin` 以及其他 `GameObject` 子类；同时支持非 `GameObject` 的 `LawnMower` 与 `GridItem`。数据挂在实际实体实例上，随实体 id 精确还原。
- **数据形态**：每个 `(载体, owner)` 一个 `key → string` 字典。引擎只存取字符串、不做解析；推荐把 JSON 放进 value，由 MOD 自己序列化/反序列化。
- **owner**：写入时自动取调用方程序集对应的 MOD id，MOD 不需要也不应手写 owner。`@` 开头的 owner / key 是保留命名空间，写入会被拒绝。
- **纯持久化存储**：写进 `ModSaveApi` 的数据都会入档；不需要保存的 UI 态、缓存、每帧中间量等瞬态数据由 MOD 自己持有，不要写入这里。
- **不提供**：手动触发存档、跨关卡存储、跨 owner 写入、二进制值。跨关卡数据请用 `ModConfigRegistry`（`mod_config.ini`）或 MOD 自有文件。

---

## 2. API 一览

### 写入 / 删除 / 清空（仅操作自己的 owner）

```csharp
using Lawn;
using Lawn.Modding;

// 关卡级
ModSaveApi.SetBoardData(board, "my_mod.state", "{\"wave\":3,\"v\":1}");
string value = ModSaveApi.GetBoardData(board, "my_mod.state"); // 读自己的
ModSaveApi.RemoveBoardData(board, "my_mod.state");
ModSaveApi.ClearOwnerBoardData(board);                         // 清空自己在当前关卡的全部 key

// null value 等价于 Remove
ModSaveApi.SetBoardData(board, "my_mod.temp", null);

// 实体级：植物/僵尸/子弹/金币/小车/墓碑物品等均可
ModSaveApi.SetEntityData(zombie, "my_mod.phase", "{\"enraged\":true}");
ModSaveApi.RemoveEntityData(zombie, "my_mod.phase");
ModSaveApi.ClearOwnerEntityData(zombie);
```

- 只能写/删/清 **调用方 MOD 自己 owner** 下的数据，没有跨 owner 写入重载。
- 传错载体类型、空 key、`@` 开头 key、超限都会安全忽略并写日志，不会抛异常中断游戏。

### 读取 / 枚举（全开放）

任何 MOD 都可以读取、发现其他 owner 保存的数据，**不需要数据方提供公开 API**；只需要知道或枚举 owner / key。

```csharp
// 读自己的便捷重载
string mine = ModSaveApi.GetBoardData(board, "my_mod.state");
string entityMine = ModSaveApi.GetEntityData(zombie, "my_mod.phase");

// 读任意 owner（第三方互操作）
string theirs = ModSaveApi.GetBoardData(board, "other_mod", "other_mod.state");
string zombieTheirs = ModSaveApi.GetEntityData(zombie, "elite_waves", "some_key");

// 运行时发现：先枚举 owner，再枚举 key
foreach (string owner in ModSaveApi.GetBoardOwners(board))
{
    foreach (string key in ModSaveApi.GetBoardKeys(board, owner))
    {
        string val = ModSaveApi.GetBoardData(board, owner, key);
        // 按 owner + key + JSON 约定解析；对不存在/格式变化做容错
    }
}

foreach (string owner in ModSaveApi.GetEntityOwners(zombie))
    foreach (string key in ModSaveApi.GetEntityKeys(zombie, owner))
        string val = ModSaveApi.GetEntityData(zombie, owner, key);

string[] myBoardKeys = ModSaveApi.GetMyBoardKeys(board); // 自己的 key
string[] myZombieKeys = ModSaveApi.GetMyEntityKeys(zombie);

int saveId = ModSaveApi.GetEntitySaveId(zombie); // 实体的持久化 id；非 GameObject（LawnMower/GridItem）返回 -1
```

- 读取不存在的载体/owner/key 返回 `null`，枚举不存在的 owner 返回空数组。
- `GameObject` 的实体 id 随存档保存并还原；读档后引擎会把全局 `nextId` 抬到所有已恢复实体最大 id 之上，避免之后新刷实体 id 与旧数据碰撞。
- `LawnMower`、`GridItem` 虽不是 `GameObject`，也支持实体级 `SetEntityData/GetEntityData` 与随存档还原；但 `GetEntitySaveId` 对它们返回 `-1`，不建议用它们做 MOD 侧瞬态 id 键。

### 典型使用：把派生状态重建放在 `LevelLoaded`

读档路径**不会触发 `LevelStarted`**。如果 MOD 的运行时状态可以根据已存数据重建、或需要清空旧瞬态，请订阅 `LevelLoaded`：

```csharp
public static void OnModLoaded(ModInfo info)
{
    ModEvents.LevelLoaded += OnLevelLoaded;
}

private static void OnLevelLoaded(object sender, ModBoardEventArgs e)
{
    // 此时：原版实体已 LoadingComplete；MOD 字符串数据、mMod* 系统字段与 nextId 均已还原
    // 重新解析 JSON、重建缓存、清空只在本次会话有效的状态
}
```

- `LevelStarted = 新关卡开始`；`LevelLoaded = 读档完成`。需要同时响应两者时请分别订阅。
- 读档还原顺序：原版 `Board.LoadFromFile` → `LoadingComplete` → 还原 MOD 数据段 → 修复 `nextId` → 触发 `ModSaveEvents.BoardLoaded` → 触发 `LevelLoaded`。
- 需要在保存前写入派生状态或感知保存/读档生命周期时，可订阅宿主通用事件 `ModSaveEvents.BoardSaving / BoardSaved / BoardLoading / BoardLoaded`（`Board.SaveToFile` 含 `try/catch`，不会被 `ModHooksGen` 注入，应使用这些宿主事件）；玩家档案相关事件见 [MOD_HOST_EVENTS.md](MOD_HOST_EVENTS.md)。

---

## 3. 体积与其他保障

| 限制 | 数值 | 行为 |
|---|---|---|
| 单个 value（UTF-8） | ≤ 64 KB | `Set*` 时拒绝并写日志 |
| 单 owner 在单关卡或单实体上的累计数据 | ≤ 256 KB | `Set*` 时拒绝并写日志（按 key+value 字节计） |
| 单存档的 MOD 段总计 | ≤ 1 MB | 序列化时超出预算的条目跳过并写日志，原版存档照常成功 |

- 所有 MOD 段写入、读取、还原异常均内部隔离并记日志，**绝不会导致原版存档/读档失败**。
- 存档日志：`Documents\userdata\mod_save.log`（不可用时回退 `Mods/mod_save.log`）。
- MOD 数据段追加在原版存档校验数 `0x309` 之后，是自描述二进制段（段魔数 `MDS1`、版本、长度、Board/实体/系统条目）。**原版字段与实体字节布局零改动**。
- 旧存档没有该段：正常读取，MOD 数据为空。
- 新存档被旧引擎读取：旧引擎在原 `0x309` 处结束，追加段被忽略。
- 段损坏/长度越界/未知版本：安全丢弃整个 MOD 段并记日志，不影响原版读档。

---

## 4. 生命周期与清理

- **写入载体**：Board 在 `InitLevel` 清空已有 MOD 数据；`GameObject`、`LawnMower`、`GridItem` 缓存池回收重置时清空 `mModData`，防止复用实体带上上一任的数据。
- **MOD 热重载 / 卸载**：内存中该 owner 在存活 Board/实体上的数据自动清除；**存档文件中的历史数据保留**。如果 MOD 重新启用并读档，或第三方 MOD 开放读取，该 owner 的历史数据仍可还原/读取。
- **存档文件中的孤儿数据**：不会主动删除；体积由上限兜底。重新加载原 MOD 后仍可读回。
- **MOD 配置与跨关卡数据**：不受影响，仍分别存于 `mod_config.ini` 和 MOD 自有文件。
- **无存档模式关卡**（禅境花园、商店、开场动画等被 `NeedSaveGame` 排除的关卡）：数据只存在内存，离开关卡即消失，属正常行为。

---

## 5. 顺带修复的原版 MOD 字段

以前 MOD 僵尸/植物的 `mMod*` 字段不写入 `Plant/Zombie.SaveToFile`，读档后会丢形态、射击状态和计时器。现在它们作为 `@engine` 系统内置条目，仅非默认值时写入同一个追加段：

| 实体 | 字段 |
|---|---|
| `Zombie` | `mModZombieDefId`、`mModShootInterval`、`mModShootCounter`、`mModProjectileType` |
| `Plant` | `mModFormIndex`、`mModFormSwitchCooldown`、`mModFormSunCounter`、`mModFormAttackCounter` |

读档后 MOD 僵尸/植物保留精英原型、射击间隔/计数/弹道类型、植物当前形态与形态计时器。系统条目不进入开放字符串存储，第三方 `Get*Data` 读不到它们。

---

## 6. 内置消费示例：`elite_waves`

`elite_waves` 的系统1（按波次编排）已接入 `ModSaveApi`：

- 每波选怪完成后把本波待转化队列、五行累计精英点数、当前波次与最近摘要写入 Board 的 `elite_waves.system1_pending_v1`；每次转化更新。
- 中途存档再读档后，`LevelLoaded` 恢复队列和点数，**本波剩余的普通怪仍会按原计划转化为精英**。
- 波次结束/关卡结束/卸载时清理本波待转化状态；系统2 本身无状态，无需存档。

源码参考：[Mods/Official/Tools/elite_waves/EliteWavesMod.cs](../Mods/Official/Tools/elite_waves/EliteWavesMod.cs)。

---

## 7. 开发建议

- value 推荐 JSON，并带版本字段（如 `{"v":1,...}`）；读取方按 owner + key + schema 约定做防御性解析。
- 不需要跨存档的数据不要写入 `mModData`；瞬态字典可用 `GetEntitySaveId(zombie)` 为键，并在 `ZombieRemoved/PlantRemoved` 清理。
- 热重载时旧 owner 的内存数据会被清除，新版本可在 `LevelLoaded` 或关卡开始时重新读取需要的数据。
- 开发期可借助 `p0_selftest`、PC `LAWN.exe --mod-verify` 的「MOD 自定义存档自检」以及 `mod_save.log` 核对写入/还原情况。
