# 防具 API 示例（`armor_demo`）

一个**真实可运行、零额外美术资源**的防具 API 示例 MOD：只用 `Lawn.Modding` 公共 API（不引用游戏 `internal` 类型、不引用其它样本 MOD），所有防具 `Visual = null`，不注册任何贴图 / 粒子 / 音效 / 配置文件。

它演示一条完整链路：

> 注册防具（Head + Hand）→ 注册声明了 `ArmorHeadId` / `ArmorHandId` 的僵尸原型 → 刷出时引擎**自动挂装** → `ModArmorBehaviour` 的 `OnEquip / OnStateChange / OnBreak` 回调 → 4 个 `ModArmorEvents` 事件日志 → 菜单里演示退订 / 重订 → 手动 `EquipToSlot` / `RemoveArmor(Scripted)`。

## 文件

| 文件 | 作用 |
| --- | --- |
| `mod.json` | MOD 元数据：`id = armor_demo`、`assembly = ArmorDemoMod.dll`、`order = 50`，无 `dependencies`。 |
| `ArmorDemoMod.csproj` | `netcoreapp3.1` 类库，仅引用 `DotNETPvZ_DX_PC\DotNETPvZ_DX_PC.csproj`（`Private=false`），`AssemblyName = ArmorDemoMod`。 |
| `ArmorDemoMod.cs` | 入口 `OnModLoaded(ModInfo)` / `OnModUnloading(ModInfo)`：注册防具、僵尸原型、订阅事件、登记菜单、所有菜单动作与日志。 |
| `DemoArmorBehaviour.cs` | `ModArmorBehaviour` 子类：`OnEquip` / `OnStateChange` / `OnBreak` 只读 `ModArmorContext` 并写日志。 |
| `README.md` | 本文件。 |

入口约定与其它样本一致：ModLoader 通过反射调用程序集内的 `public static void OnModLoaded(ModInfo)`；**引擎没有 `[ModEntry]` / `[ModMenu]` 特性**，菜单通过 `ModMenuRegistry.RegisterItem(...)` 登记。热重载卸载旧版本时，`ModHotReloader` 会反射调用 `public static void OnModUnloading(ModInfo)`，本示例在那里显式退订事件。

`tools\build_mod_samples.ps1` 已登记本示例：`$mods` 表中 `Id = 'armor_demo'`，`$sampleIds` 中含 `'armor_demo'`（非 `-IncludeSamples` 构建时用于清理已部署的旧样本目录）。

## 构建 / 部署 / 运行

```powershell
# 仓库根目录；示例 MOD 只有加 -IncludeSamples 才会构建并部署（会同时构建其它样本）
pwsh -NoProfile -File tools\build_mod_samples.ps1 -IncludeSamples
# 部署到：DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\Mods\armor_demo\（以及 GL_PC，若其 bin 存在）
# 自检：DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\LAWN.exe --mod-verify
```

也可以只构建本示例：`dotnet build Mods\Samples\ArmorDemo\ArmorDemoMod.csproj -c Release`，再把 `bin\Release\ArmorDemoMod.dll` 与 `mod.json` 放到运行目录的 `Mods\armor_demo\`。

运行后，`mods_log.txt` 中应有 `[armor_demo]` / `[Armor]` 相关加载与注册记录；本示例自己的观察日志全部写入：

```
<Mods 根目录>\armor_demo\armor_demo_log.txt        （每行形如：2026-12-19 22:30:00.123 [armor_demo] ...）
```

> 日志目录由 `theInfo.Id`（即 `armor_demo`）决定，与部署目录名无关；同时也会 `Console.WriteLine("[armor_demo] ...")`。写日志失败不会影响游戏逻辑。

## 注册了什么

| 类型 | 本地 Id | 命名空间 Id | 关键字段 |
| --- | --- | --- | --- |
| 防具（Head） | `iron_helm` | `armor_demo:iron_helm` | 名称「铁卫头盔」，`Slot = Head`，`Health = 120` |
| 防具（Hand） | `iron_buckler` | `armor_demo:iron_buckler` | 名称「铁皮圆盾」，`Slot = Hand`，`Health = 80` |
| 僵尸原型 | `demo_guard` | `armor_demo:demo_guard` | 名称「示例·戴甲僵尸」，`BaseZombieType = 0`（普通僵尸），`ElitePoints = 0`，`HealthScale = 1`，`SpeedScale = 1`，`ArmorHeadId = "iron_helm"`，`ArmorHandId = "iron_buckler"` |

防具的档位（`States`，`ImageId` 全为空串 = 该档不换图）：

- **铁卫头盔**（120 HP）：`[0] 1.0` 满血档 → `[1] 0.6`（HP 分数 `< 60%`，即 HP `< 72` 进入）→ `[2] 0.25`（HP `< 30` 进入）。
- **铁皮圆盾**（80 HP）：`[0] 1.0` → `[1] 0.5`（HP `< 50%`，即 HP `< 40` 进入）。

> 引擎按 `health < ThresholdFraction × MaxHealth` 的**严格小于**判定档位，且 `States[0]` 必须是 `ThresholdFraction = 1` 的满血档；上表已按 120 / 80 算好实际 HP 分界。

两件防具共同的其它字段：`Visual = null`、`Stealable = false`、`BreakParticleId = ""`、`BreakSoundId = ""`、`Behaviour = new DemoArmorBehaviour("铁卫头盔" / "铁皮圆盾")`。

`ArmorHeadId` / `ArmorHandId` 填的是**本地 Id**：引擎在刷出时按原型 owner（`armor_demo`）自动补全为 `armor_demo:iron_helm` / `armor_demo:iron_buckler`，然后依次 `EquipToSlot(zombie, Head, ...)`、`EquipToSlot(zombie, Hand, ...)`。由于原型 `BaseZombieType = 0`（普通僵尸底子，不带原版护具），挂到它身上的防具**只有**这两件示例防具。

## 游戏内怎么观察

前提：已加载官方 `modMenu`（提供 F9 菜单界面）。本示例的菜单项都登记为 `ModMenuScope.InGame`，在 MOD 菜单里显示为 `(内) 标签`；未加载 `modMenu` 时只是没有界面入口，防具注册、原型自动挂装与事件日志仍然生效（只是本示例的菜单动作无法点击）。

1. 启动游戏，进入任意一个普通关卡（需要进入关卡：入口会在 `LevelStarted` / `LevelLoaded` 时缓存当前 `Board`，`LevelWon` / `LevelLost` 时清空）。
2. 按 **F9** 打开 MOD 菜单 → 点击 **「防具 API 示例」** 进入详情页，功能项列表里有 6 个按钮：

| 菜单标签 | 调用的 API / 做什么 |
| --- | --- |
| `召唤戴甲僵尸(自动挂装)` | `ModContentRegistry.SpawnZombie(board, row=2, archetypeId)`；原型上的 `ArmorHeadId` / `ArmorHandId` 由引擎在刷出流程中自动挂装，无需手动 `Equip`。 |
| `给场上僵尸补装防具` | 遍历 `ModSceneApi.GetZombies(board)` 中存活的僵尸：空槽调用 `ModArmorApi.EquipToSlot(zombie, slot, "armor_demo:iron_helm" / "armor_demo:iron_buckler")`；已有防具的槽用 `ModArmorApi.HasArmor` 判断后跳过（不会被覆盖，重复点安全）。 |
| `45 伤害测试(吸收/降档/破甲)` | 对场上**每只存活且仍带示例防具的僵尸**调用 `ModZombieView.Damage(45)`（即 `ModZombieDamageApi.Damage(zombie, 45, Generic)`）。走真实 `Zombie.TakeDamage` → 防具分池，所以能看到吸收 / 降档 / 破甲。 |
| `查看场上防具 HP/档位` | 只读：`ModArmorApi.GetArmor(zombie, slot)` 快照 + `ModZombieView.Health / MaxHealth / ArchetypeId`，写一条状态日志。 |
| `卸下示例防具(Scripted)` | 对每只存活僵尸的两槽：`ModArmorApi.GetArmor` 确认是示例防具后调用 `ModArmorApi.RemoveArmor(zombie, slot, ModArmorRemoveReason.Scripted)`。 |
| `退订/重订防具事件` | `ModArmorEvents.* -= handler` / `+= handler`，切换 4 个防具事件是否写示例日志。 |

> 菜单标签由详情面板自动加 `(内) ` 前缀（`ModMenuScope.InGame`）；本示例没有需要作弊模式的功能项。若 `modMenu` 未加载，也可以直接读 `Mods\armor_demo\armor_demo_log.txt` 观察注册/挂装/事件。

### 步骤 A：召唤 + 自动挂装

进入关卡后点一次 **`召唤戴甲僵尸(自动挂装)`**。`SpawnZombie` 把「示例·戴甲僵尸」刷在第 2 行（`row = 2`，0 起始、引擎会钳制到 0..4），返回后立即应看到：

```
... [armor_demo] 已注册僵尸原型「示例·戴甲僵尸」archetypeId=<N>（BaseZombieType=0 普通僵尸，ElitePoints=0；ArmorHeadId=iron_helm → armor_demo:iron_helm；ArmorHandId=iron_buckler → armor_demo:iron_buckler）
... [armor_demo] Behaviour.OnEquip[铁卫头盔]：armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) HP=120/120 档位=0
... [armor_demo] 事件 ArmorEquipped: armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) HP 120 -> 120 [本示例]
... [armor_demo] Behaviour.OnEquip[铁皮圆盾]：armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) HP=80/80 档位=0
... [armor_demo] 事件 ArmorEquipped: armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) HP 80 -> 80 [本示例]
... [armor_demo] 已召唤戴甲僵尸：archetypeId=<N> row=2。预期上方先出现两件防具的 Behaviour.OnEquip，再出现两条 ArmorEquipped 事件；随后可用「45 伤害测试」观察吸收/降档/破甲。
```

（`armor_demo:...` 的 `armorId`、`zombie=Zombie(row=2)`、`HP 120 -> 120` 等均来自引擎实际传入的参数；`OnEquip` 先于对应的 `ArmorEquipped`，且 Head 先于 Hand。）

引擎还会在 `mods_log.txt` 写自己的注册行，例如 `[mod_content] 注册僵尸原型 armor_demo:demo_guard -> archetypeId=...`、`[Armor] ...`；以实际日志为准。

> 观察完步骤 A 也可以直接点 **`查看场上防具 HP/档位`** 或 **`卸下示例防具(Scripted)`**；下面的步骤 B 给出完整的伤害序列。

### 步骤 B：45 伤害测试（预期序列）

在**场上只有一只戴甲僵尸、且期间没有植物豌豆 / 其它伤害来源打到它**的理想条件下，连续点击 **`45 伤害测试(吸收/降档/破甲)`** 6 次。默认伤害标志（`flags = 0`）下，伤害先由 **Hand（二类/盾）** 吸收，余账再给 **Head（一类/头盔）**，最后才落到本体：

| 击数 | Hand（80 HP） | Head（120 HP） | 溢出到本体 | 防具事件 / Behaviour 顺序（每击从上到下） |
| --- | --- | --- | --- | --- |
| 1 | 80 → 35，吸收 45 | 不动 | 0 | `ArmorAbsorbed`(Hand 吸收45 溢出0) → `OnStateChange`(Hand 0→1) → `ArmorStateChanged`(Hand 0→1) |
| 2 | 35 → 0，吸收 35，**破** | 120 → 110，吸收 10 | 0 | `ArmorAbsorbed`(Hand 35/溢出10) → `OnBreak`(Hand `Depleted`) → `ArmorBroken`(Hand `Depleted`, 剩余0) → `ArmorAbsorbed`(Head 吸收10 溢出0；档位仍 0，**不**发 `ArmorStateChanged`) |
| 3 | 已无 | 110 → 65，吸收 45 | 0 | `ArmorAbsorbed`(Head 45/0) → `OnStateChange`(Head 0→1；65 < 72) → `ArmorStateChanged`(Head 0→1) |
| 4 | 已无 | 65 → 20，吸收 45 | 0 | `ArmorAbsorbed`(Head 45/0) → `OnStateChange`(Head 1→2；20 < 30) → `ArmorStateChanged`(Head 1→2) |
| 5 | 已无 | 20 → 0，吸收 20，**破** | **25** | `ArmorAbsorbed`(Head 吸收20 溢出25) → `OnBreak`(Head `Depleted`) → `ArmorBroken`(Head `Depleted`, 剩余0)；随后本体才扣 25 |
| 6 | 已无 | 已无 | **45** | 没有任何防具事件；本体直接扣 45 |

要点：

- 6 击共请求 270 点伤害：防具吸收 **200** 点（80 + 120），本体实际承受 **70** 点（第 5 击溢出 25 + 第 6 击 45）。若普通僵尸本体初始 HP 为 `B`，则日志中本体 HP 依次为 `B → B-25 → B-70`（具体 `B` 以日志首击的 `本体 HP a -> b` 为准；不同底子/加成会不同）。
- 每次 `Damage(45)` 的返回值为「经伤害事件修改后的请求伤害」，**不是**本体实际掉血；本体掉血看 `ModZombieView.Health`（日志里的 `本体 HP a -> b`）。若你的 `45` 被其它 MOD 改写过，以日志实际数为准。
- 第 2 击 Hand 吸收 35 后溢出 10，这 10 点**同一次 `TakeDamage` 内**继续进入 Head（`ArmorAbsorbed` Head 吸收10）；Head 仍满档阈值之上（110 ≥ 72），所以只有 `ArmorAbsorbed` 而没有 `ArmorStateChanged`。
- 破甲时先 `OnBreak` 再 `ArmorBroken`；`ArmorBroken` 的 `HealthBefore = HealthAfter = 移除瞬间的剩余 HP`（`Depleted` 时为 0），`Reason = Depleted`。`ArmorStateChanged` 的 `HealthBefore = HealthAfter = 该次吸收后的 HP`（35 / 65 / 20），`OldState / NewState` 是档位。
- 每击最后会多一行本示例的汇总：`测试伤害 row=2：请求 45，Damage 返回 <R>（经事件修改后的请求值），本体 HP a -> b；当前头甲=...；手甲=...`（`a`/`b` 与上面的事件行对应）。

第 1–3 击的逐行预期（其余击数按上表同理）：

```
... [armor_demo] 事件 ArmorAbsorbed: armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) 吸收=45 溢出=0 HP 80 -> 35 flags=0 [本示例]
... [armor_demo] Behaviour.OnStateChange[铁皮圆盾]：armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) HP=35/80 档位=0 -> 1
... [armor_demo] 事件 ArmorStateChanged: armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) 档位 0 -> 1 HP=35 [本示例]
... [armor_demo] 测试伤害 row=2：请求 45，Damage 返回 <R>（经事件修改后的请求值），本体 HP B -> B；当前头甲=铁卫头盔[armor_demo:iron_helm] HP=120/120 档位=0；手甲=铁皮圆盾[armor_demo:iron_buckler] HP=35/80 档位=1
... [armor_demo] 事件 ArmorAbsorbed: armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) 吸收=35 溢出=10 HP 35 -> 0 flags=0 [本示例]
... [armor_demo] Behaviour.OnBreak[铁皮圆盾]：armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) HP=0/80 档位=1 移除原因=Depleted
... [armor_demo] 事件 ArmorBroken: armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) 原因=Depleted 剩余HP=0 [本示例]
... [armor_demo] 事件 ArmorAbsorbed: armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) 吸收=10 溢出=0 HP 120 -> 110 flags=0 [本示例]
... [armor_demo] 测试伤害 row=2：请求 45，...；当前头甲=铁卫头盔[armor_demo:iron_helm] HP=110/120 档位=0；手甲=无
... [armor_demo] 事件 ArmorAbsorbed: armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) 吸收=45 溢出=0 HP 110 -> 65 flags=0 [本示例]
... [armor_demo] Behaviour.OnStateChange[铁卫头盔]：armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) HP=65/120 档位=0 -> 1
... [armor_demo] 事件 ArmorStateChanged: armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) 档位 0 -> 1 HP=65 [本示例]
... [armor_demo] 测试伤害 row=2：请求 45，...；当前头甲=铁卫头盔[armor_demo:iron_helm] HP=65/120 档位=1；手甲=无
```

**注意（干扰因素）**：示例僵尸刷在第 2 行右侧，若该行有植物，豌豆等会在你点击菜单期间同时造成伤害（每次 20 或更多），日志会出现额外的 `ArmorAbsorbed`、数值不再严格对应上表。要拿到上表的干净序列，可选一个第 2 行没有植物的关卡/时机，或刷出后**立刻连续点 6 次** 45 伤害测试，或直接以日志中的实际数值核对逻辑。其它 MOD 的伤害/减速/秒杀同样会改变序列。场上若有多只带示例防具的僵尸（多点了召唤，或对场上僵尸补装过），每次点击会对**每只**分别结算一遍，日志按 `GetZombies` 返回顺序逐只输出。

### 步骤 C：查看状态 / Scripted 卸下

- **`查看场上防具 HP/档位`**：只读日志，例如 `防具状态 row=2：本体 HP=.../...（archetypeId=<N>）；Head=铁卫头盔[armor_demo:iron_helm] HP=110/120 档位=0；Hand=无`。
- **`卸下示例防具(Scripted)`**：对每只存活僵尸按 Head → Hand 顺序移除**仍存在**的示例防具。例如在步骤 A 之后立刻点击（两件都在）：
  ```
  Behaviour.OnBreak[铁卫头盔]：armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) HP=120/120 档位=0 移除原因=Scripted
  事件 ArmorBroken: armor=armor_demo:iron_helm slot=Head zombie=Zombie(row=2) 原因=Scripted 剩余HP=120 [本示例]
  Behaviour.OnBreak[铁皮圆盾]：armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) HP=80/80 档位=0 移除原因=Scripted
  事件 ArmorBroken: armor=armor_demo:iron_buckler slot=Hand zombie=Zombie(row=2) 原因=Scripted 剩余HP=80 [本示例]
  ```
  然后才是本示例的汇总行 `卸下示例防具完成：共移除 2 件（原因 Scripted；...）`。**Scripted 卸下不扣僵尸本体 HP**（`Scripted` 不属于 `Depleted`）；不产生破损粒子/音效（本示例两项都为空）。若 Hand 已在步骤 B 破掉，则只移除 Head。
- 僵尸被击杀时引擎的死亡清理会以 `Killed` 调 `OnBreak` / `ArmorBroken`（本示例同样会记日志），这是正常行为，可用于顺便观察。

### 步骤 D：退订 / 重订事件

点一次 **`退订/重订防具事件`** → 日志 `已手动退订 4 个防具事件（...）`。此后再次做伤害测试或 Scripted 卸下：

- `Behaviour.OnEquip / OnStateChange / OnBreak[...]` **仍然会写**（Behaviour 是防具定义上的回调，不走事件订阅）；
- 所有 `事件 ArmorEquipped / ArmorAbsorbed / ArmorStateChanged / ArmorBroken` 行**消失**。

再点一次 → 日志 `已重新订阅 4 个防具事件：...`，之后的事件行恢复。这演示了 `ModArmorEvents.* += / -=` 的正常退订方式；另外热重载时 `ModHotReloader` 也会按旧程序集自动移除事件处理器（`ModArmorEvents.RemoveHandlersFromAssembly`），本示例在 `OnModUnloading` 里还额外显式退订了一次（幂等，按 `sArmorEventsHooked` 判断）。

> 说明：`ArmorStateChanged` 只在**档位真的变化**时触发；`ArmorAbsorbed` 每次有防具参与吸收都会触发（即使档位不变）；`ArmorEquipped` 只在成功装到槽位时触发；`ArmorBroken` 在 `Depleted / Stolen / Replaced / Scripted / Killed` 任一移除路径都会触发。

## 用到的公开 API

- 防具定义 / 注册（`Lawn.Modding`）：
  - `ModArmorDefinition`（`Id / Name / Description / Slot / Health / States / Visual / Stealable / BreakParticleId / BreakSoundId / Behaviour`）
  - `ModArmorState { ThresholdFraction, ImageId }`、`ModArmorSlot { Head, Hand }`、`ModArmorRemoveReason { Depleted, Stolen, Replaced, Scripted, Killed }`
  - `ModArmorRegistry.RegisterArmor(ModArmorDefinition)` → 返回带 `NamespacedId`（如 `armor_demo:iron_helm`）的注册定义；**`Visual = null` 是合法注册**（只有 `Visual != null` 时才要求 `TrackName` / `TrackPrefix`）。
  - `ModArmorBehaviour` 抽象类：重写 `OnEquip(ModArmorContext)`、`OnStateChange(ModArmorContext, int oldState, int newState)`、`OnBreak(ModArmorContext, ModArmorRemoveReason)`；`ModArmorContext` 只读快照字段 `Zombie / ArmorId / Slot / Health / MaxHealth / StateIndex`。本示例不重写 `OnSteal`（两件防具 `Stealable = false`，不会走偷取）。
- 事件（`ModArmorEvents`，单参数 `Action<T>` 事件，异常逐个隔离）：
  - `ArmorEquipped`（`ModArmorEventArgs`：`Zombie/ArmorId/Slot/HealthBefore/HealthAfter`）
  - `ArmorAbsorbed`（`ModArmorDamageEventArgs`：另含 `Absorbed/Overflow/DamageFlags`）
  - `ArmorStateChanged`（`ModArmorStateEventArgs`：另含 `OldState/NewState`）
  - `ArmorBroken`（`ModArmorBrokenEventArgs`：另含 `Reason`）
- 防具查询 / 操作（`ModArmorApi`）：`EquipToSlot(object zombie, ModArmorSlot, string armorId)`、`HasArmor`、`GetArmor`、`RemoveArmor(..., ModArmorRemoveReason.Scripted)`。未在示例中调用但同族的还有 `Equip / GetArmorHealth / GetArmorStateIndex / SetArmorHealth / TrySteal / IsStealable`。
- 僵尸原型 / 刷出（`ModContentRegistry`）：`ModZombieArchetypeDefinition`（`Id / Name / BaseZombieType / ElitePoints / HealthScale / SpeedScale / Description / ArmorHeadId / ArmorHandId`）、`RegisterZombieArchetype(def)` → `int archetypeId`、`SpawnZombie(object board, int row, int archetypeId)` → `object`。
- 场景查询（`ModSceneApi` / `ModZombieView`）：`GetZombies(object board, bool includeDead = false)`、`IsAlive / Zombie / Row / Health / MaxHealth / ArchetypeId / Damage(int)`。`ModZombieView.Damage(45)` = `ModZombieDamageApi.Damage(zombie, 45, ModZombieDamageKind.Generic, null, 0)`，走真实 `Zombie.TakeDamage`。
- 事件 / 菜单 / 日志：`ModEvents.LevelStarted / LevelLoaded / LevelWon / LevelLost`（`EventHandler<ModBoardEventArgs>`，`e.Board`）、`ModMenuRegistry.RegisterItem(id, label, Action, ModMenuScope.InGame)`、`ModLoader.ModsDirectory`、`ModInfo.Id`。

## 限制与排查

- **加载失败**先看 `mods_log.txt` 的 `[ModLoader]` / `[armor_demo]` / `[Armor]` 行：`mod.json` 的 `id` 与目录名建议一致（`armor_demo`）；`assembly` 必须是 `ArmorDemoMod.dll`（csproj 的 `AssemblyName`）；csproj 的 `ProjectReference` 是相对路径 `..\..\..\DotNETPvZ_DX_PC\DotNETPvZ_DX_PC.csproj`，移动目录后需同步调整。
- **菜单里没有「防具 API 示例」**：确认 `-IncludeSamples` 已把 `ArmorDemoMod.dll` + `mod.json` 部署到运行目录 `Mods\armor_demo\`，且 `modMenu` 正常加载；`armor_demo_log.txt` 里若有 `已加载：...` 行说明 MOD 本身已运行。
- **点菜单提示「跳过：当前不在关卡中」**：`LevelStarted / LevelLoaded` 尚未触发或关卡已结束；进入一个关卡后再开 F9。
- **日志数值和上表不同**：最常见是该行植物/其它 MOD 也在打僵尸（见步骤 B 的干扰因素），或场上有多只带示例防具的僵尸；以 `ArmorAbsorbed` 行的 `吸收 / 溢出 / HP before -> after` 为准逐步核对。
- **没有额外美术**：两件防具 `Visual = null`，所以戴甲僵尸外观与普通僵尸相同；这是有意为之（纯数值防具），不代表挂装失败——以 `ArmorEquipped` 日志、`查看场上防具 HP/档位` 和实际吸收/破甲行为为准。需要换图/挂动画轨道的示例不在本样本范围（参见 `docs/MOD_ARMOR_API.md`）。
- 日志文件追加写入不自动清空；重复测试时请按时间或行号区分本次运行。热重载后模块会重新 `OnModLoaded`（日志里会再出现一行 `已加载：...`）。
