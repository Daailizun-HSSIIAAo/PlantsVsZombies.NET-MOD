# MOD 防具 API（头饰与手持）参考

本文覆盖 MOD 防具的数据定义、注册、运行时装配、事件与行为回调、伤害分池顺序、僵尸原型自动挂载、死亡与磁铁偷取、热重载与孤儿实例，以及 v3 存档恢复。API 位于 `Lawn.Modding`（`DotNETPvZ_Shared/Modding/`），外部 MOD 只需引用游戏项目，不需要直接引用 MonoGame 或 Harmony。

文档以当前源码为准，只描述已经存在的公开类型、字段与行为；设计文档里尚未落地的部分统一列在「[v1 限制与已知实现缺口](#11-v1-限制与已知实现缺口)」。

- 可运行示例：[`Mods/Samples/ArmorDemo/`](../Mods/Samples/ArmorDemo/)（[示例 README](../Mods/Samples/ArmorDemo/README.md)、[`ArmorDemoMod.cs`](../Mods/Samples/ArmorDemo/ArmorDemoMod.cs)、[`DemoArmorBehaviour.cs`](../Mods/Samples/ArmorDemo/DemoArmorBehaviour.cs)）
- 引擎内自测：[`DotNETPvZ_Shared/Modding/ModArmorSelfTest.cs`](../DotNETPvZ_Shared/Modding/ModArmorSelfTest.cs)（供维护者回归；最终集成实测（当前源码）为防具套件 187 passed / 0 failed，详见 §11 第 19 条；本文作者未自行执行）
- 相关文档：[MOD 系统文档](../Mods/README.md)、[美术 / 特效 / 音频 API 参考](ART_FX_AUDIO_API.md)

## 目录

- [1. 概览](#1-概览)
- [2. 快速开始](#2-快速开始)
  - [2.1 三步接入](#21-三步接入)
  - [2.2 完整示例一：注册防具并让原型自动挂载](#22-完整示例一注册防具并让原型自动挂载)
  - [2.3 运行官方示例](#23-运行官方示例)
- [3. 定义与注册](#3-定义与注册)
  - [3.1 ModArmorDefinition 字段](#31-modarmordefinition-字段)
  - [3.2 ModArmorState 与状态档](#32-modarmorstate-与状态档)
  - [3.3 ModArmorVisual 视觉](#33-modarmorvisual-视觉)
  - [3.4 注册校验](#34-注册校验)
  - [3.5 注册表操作、注销与重注册](#35-注册表操作注销与重注册)
- [4. 运行时 API](#4-运行时-api)
  - [4.1 查询](#41-查询)
  - [4.2 装备](#42-装备)
  - [4.3 改血与移除](#43-改血与移除)
  - [4.4 偷取](#44-偷取)
  - [4.5 返回值、日志与权限约定](#45-返回值日志与权限约定)
- [5. 事件与 Behaviour](#5-事件与-behaviour)
  - [5.1 四类事件](#51-四类事件)
  - [5.2 事件参数](#52-事件参数)
  - [5.3 Behaviour 回调](#53-behaviour-回调)
  - [5.4 完整示例二：事件订阅与 Behaviour 骨架](#54-完整示例二事件订阅与-behaviour-骨架)
  - [5.5 事件顺序速查](#55-事件顺序速查)
- [6. 伤害结算顺序与 DamageFlags](#6-伤害结算顺序与-damageflags)
  - [6.1 结算顺序](#61-结算顺序)
  - [6.2 DamageFlags 位语义](#62-damageflags-位语义)
  - [6.3 结算示例](#63-结算示例)
- [7. 自动挂载与变形](#7-自动挂载与变形)
- [8. 死亡、磁铁偷取与偷窃规则](#8-死亡磁铁偷取与偷窃规则)
- [9. 热重载、卸载与孤儿实例](#9-热重载卸载与孤儿实例)
- [10. 存档与读档](#10-存档与读档)
  - [10.1 自动保存格式（v3 防具尾）](#101-自动保存格式v3-防具尾)
  - [10.2 读档恢复规则](#102-读档恢复规则)
  - [10.3 与设计文档 §4.7 的差异](#103-与设计文档-47-的差异)
- [11. v1 限制与已知实现缺口](#11-v1-限制与已知实现缺口)
- [12. 日志与排查](#12-日志与排查)
- [13. 相关文件与文档](#13-相关文件与文档)

## 1. 概览

Mod 防具是挂在僵尸身上的**独立于原版护具**的两槽数据：

| 槽 | 枚举 | 说明 |
| --- | --- | --- |
| 头部 | `ModArmorSlot.Head`（0） | 对应原版铁桶/头盔的头部位置，但使用独立的 MOD 槽位 |
| 手持 | `ModArmorSlot.Hand`（1） | 对应原版铁栅门/报纸等手持防护的位置，独立于原版手持物 |

每件防具由两部分组成：

- **定义** `ModArmorDefinition`：通过 `ModArmorRegistry.RegisterArmor` 注册，描述 Id、名称、槽、HP、状态档（`States`）、视觉（`Visual`）、是否可被磁铁偷取（`Stealable`）、破甲粒子/音效资源 Id、Behaviour 回调对象。
- **运行时实例**：装备到某只僵尸后由引擎持有，记录当前 `Health`、`MaxHealth`、`StateIndex` 与定义引用。槽内同一时间只有一件实例；再次装备同槽会先以 `Replaced` 卸下旧件。

主要能力：

- **伤害分池**：走 `Zombie.TakeDamage` 的伤害会按 `flying → 原版盾 → MOD Hand → 原版盔 → MOD Head → body` 的顺序让两层 MOD 防具吸收，并自动处理溢出与降档。
- **四类事件** `ModArmorEvents.ArmorEquipped / ArmorAbsorbed / ArmorStateChanged / ArmorBroken` 与四个 Behaviour 回调 `OnEquip / OnStateChange / OnSteal / OnBreak`。
- **原型自动挂载**：`ModZombieArchetypeDefinition.ArmorHeadId / ArmorHandId` 声明后，刷出（及变形补空槽）时自动调用 `EquipToSlot`。
- **死亡与磁铁**：僵尸死亡时以 `Killed` 清空两槽；磁铁可偷 `Stealable = true` 的防具（以 `Stolen` 移除并触发 `OnSteal`）。
- **存档**：v3 MOD 存档段末尾自动保存每只带甲僵尸的两槽 Id 与 HP，读档自动恢复；不提供也不需要在 MOD 里注册 Save 回调。
- **热重载**：卸载/热重载只注销定义、不摘场上实例；重新注册同名防具时实例自动重绑。

> 防具不读写原版护具的字段（`mHelmType` / `mShieldType` / `mHelmHealth` / `mShieldHealth` 仍由原版逻辑维护），两种护具可以同时存在。但为了统一伤害分池，`Zombie.TakeDamage` 中传给 `TakeShieldDamage` / `TakeHelmDamage` 的伤害已由原始值改为上一层结算后的余量 `num`；因此混用时也按“顺延余额”逐层扣除（`bit1` 例外，详见 §6、§11）。

## 2. 快速开始

### 2.1 三步接入

1. **注册定义**：在 `OnModLoaded`（或 `ModContext.Activate` 作用域）里 `ModArmorRegistry.RegisterArmor(new ModArmorDefinition { ... })`，保存返回值的 `NamespacedId`（如 `my_armor_mod:iron_helm`）。
2. **装配到僵尸**，二选一：
   - 给僵尸原型设置 `ArmorHeadId` / `ArmorHandId`，之后 `SpawnZombie` / `SpawnZombieAt` / `TransformZombie`（或直接 `ApplyZombieArchetype`）刷出时自动挂到空槽；
   - 运行时直接调用 `ModArmorApi.EquipToSlot(zombie, ModArmorSlot.Head, "my_armor_mod:iron_helm")` 或 `ModArmorApi.Equip(zombie, "my_armor_mod:iron_helm")`。
3. **接事件/行为**（可选）：订阅 `ModArmorEvents.*`，或给定义的 `Behaviour` 赋一个 `ModArmorBehaviour` 子类实例。

入口约定：本引擎没有 `[ModEntry]` 特性，程序集内的 `public static void OnModLoaded(ModInfo)` 由加载器反射调用；热重载卸载旧版本时可实现 `public static void OnModUnloading(ModInfo)` 做显式退订。工程引用可参考 [`ArmorDemoMod.csproj`](../Mods/Samples/ArmorDemo/ArmorDemoMod.csproj)：`TargetFramework` 为 `netcoreapp3.1`，`ProjectReference` 指向 `DotNETPvZ_DX_PC.csproj`。

> 下文示例一假定 `mod.json` 的 `id` 为 `my_armor_mod`。实际 Id 以你的 `mod.json` 为准；`my_armor_mod:iron_helm` 这类**全名**在不同 MOD 之间、事件回调、伤害结算里始终可用；**本地 Id**（`iron_helm`）只在注册/装备调用当时处于本 MOD 的上下文（`OnModLoaded` 等）时才会被补全为 `my_armor_mod:iron_helm`。拿不准时一律传 `NamespacedId`。

### 2.2 完整示例一：注册防具并让原型自动挂载

以下是最小可运行 MOD：注册 120 HP 三档头甲与 80 HP 两档手甲，注册一个声明了两件防具的僵尸原型，通过菜单刷出僵尸并自动挂装。纯数值、`Visual = null`、不依赖任何美术/音频文件；把 `mod.json`、编译出的 DLL 放到 `Mods/my_armor_mod/` 即可（`mod.json` 的 `id` 必须与命名空间前缀 `my_armor_mod` 一致）。

```csharp
using System.Collections.Generic;
using Lawn.Modding;

namespace MyArmorMod
{
    /// <summary>
    /// 最小示例：注册两件防具 → 注册带 ArmorHeadId/ArmorHandId 的僵尸原型 →
    /// 菜单召唤僵尸时由引擎自动挂装。
    /// </summary>
    public static class MyArmorMod
    {
        // 本地 Id；注册后的 NamespacedId 为 "my_armor_mod:iron_helm" /
        // "my_armor_mod:iron_buckler"（前缀 = mod.json 的 id）。
        public const string HeadId = "iron_helm";
        public const string HandId = "iron_buckler";
        public const string GuardId = "iron_guard";

        private static string sHeadArmorId;
        private static string sHandArmorId;
        private static int sArchetypeId = -1;
        private static object sBoard;

        /// <summary>ModLoader 入口：注册防具与原型，订阅关卡事件并登记菜单。</summary>
        public static void OnModLoaded(ModInfo theInfo)
        {
            // ---------- 1. 注册两件防具（本地 Id 由当前 MOD 上下文自动归属） ----------
            ModArmorDefinition head = new ModArmorDefinition
            {
                Id = HeadId,
                Name = "铁卫头盔",
                Description = "Head 槽：120 HP，三档。",
                Slot = ModArmorSlot.Head,
                Health = 120,
                States = new List<ModArmorState>
                {
                    // States[0] 必须是满血档且 ThresholdFraction = 1；后续严格降序。
                    // ImageId 留空 = 该档不换图（本示例没有额外美术资源）。
                    new ModArmorState { ThresholdFraction = 1f, ImageId = string.Empty },
                    new ModArmorState { ThresholdFraction = 0.6f, ImageId = string.Empty },
                    new ModArmorState { ThresholdFraction = 0.25f, ImageId = string.Empty },
                },
                Visual = null,                  // 纯数值：不换图、不改动画轨道
                Stealable = false,
                BreakParticleId = string.Empty, // 留空 = 不播破粒子；非空请写完整 owner:id
                BreakSoundId = string.Empty,    // 留空 = 不播破音效；非空请写完整 owner:id
                Behaviour = null,               // 需要行为回调时赋一个 ModArmorBehaviour 子类
            };
            // 以 RegisterArmor 的返回值为准：返回值就是本次注册的 head 对象本身
            // （Id 已归一化为本地名，NamespacedId 已补全为 owner:local，IsActive 为 true）。
            ModArmorDefinition registeredHead = ModArmorRegistry.RegisterArmor(head);
            sHeadArmorId = registeredHead.NamespacedId;

            ModArmorDefinition hand = new ModArmorDefinition
            {
                Id = HandId,
                Name = "铁皮圆盾",
                Description = "Hand 槽：80 HP，两档。",
                Slot = ModArmorSlot.Hand,
                Health = 80,
                States = new List<ModArmorState>
                {
                    new ModArmorState { ThresholdFraction = 1f, ImageId = string.Empty },
                    new ModArmorState { ThresholdFraction = 0.5f, ImageId = string.Empty },
                },
                Visual = null,
                Stealable = false,
                BreakParticleId = string.Empty,
                BreakSoundId = string.Empty,
                Behaviour = null,
            };
            sHandArmorId = ModArmorRegistry.RegisterArmor(hand).NamespacedId;

            // ---------- 2. 注册僵尸原型：ArmorHeadId / ArmorHandId 声明自动挂载 ----------
            ModZombieArchetypeDefinition guard = new ModZombieArchetypeDefinition
            {
                Id = GuardId,
                Name = "铁卫僵尸",
                BaseZombieType = 0, // 普通僵尸底子（不带原版铁桶/铁栅门）
                ElitePoints = 0,
                HealthScale = 1f,
                SpeedScale = 1f,
                ArmorHeadId = HeadId, // 本地 Id：引擎按原型 owner 补全为 my_armor_mod:iron_helm
                ArmorHandId = HandId, // → my_armor_mod:iron_buckler
            };
            sArchetypeId = ModContentRegistry.RegisterZombieArchetype(guard);

            // ---------- 3. 订阅关卡事件缓存 Board，登记游戏内菜单 ----------
            ModEvents.LevelStarted += OnLevelStarted;
            ModEvents.LevelLoaded += OnLevelStarted;
            ModEvents.LevelWon += OnLevelEnded;
            ModEvents.LevelLost += OnLevelEnded;

            ModMenuRegistry.RegisterItem("my_armor_mod.spawn_guard", "召唤铁卫僵尸(自动挂防具)", delegate
            {
                if (sBoard == null || sArchetypeId < 0) return;
                // SpawnZombie 内部会调用 ApplyZombieArchetype：原型声明了两个防具 Id，
                // 因此对同一只僵尸先 Head 后 Hand 自动 EquipToSlot；某槽失败只记日志，不影响刷出。
                object zombie = ModContentRegistry.SpawnZombie(sBoard, 2, sArchetypeId);
                if (zombie == null) return;
                // 如需事后查询：ModArmorApi.GetArmor(zombie, ModArmorSlot.Head) 等。
            }, ModMenuScope.InGame);
        }

        /// <summary>热重载卸载旧版本时由加载器调用：这里只退订自己注册的事件。</summary>
        public static void OnModUnloading(ModInfo theInfo)
        {
            ModEvents.LevelStarted -= OnLevelStarted;
            ModEvents.LevelLoaded -= OnLevelStarted;
            ModEvents.LevelWon -= OnLevelEnded;
            ModEvents.LevelLost -= OnLevelEnded;
            sBoard = null;
        }

        private static void OnLevelStarted(object sender, ModBoardEventArgs e)
        {
            sBoard = e != null ? e.Board : null;
        }

        private static void OnLevelEnded(object sender, ModBoardEventArgs e)
        {
            sBoard = null;
        }
    }
}
```

若不想用原型自动挂载，可以直接装配（任意存活僵尸对象 `zombie`）：

```csharp
// 全名在任何上下文都能解析；也可以传当前 MOD 返回的 NamespacedId。
bool okHead = ModArmorApi.EquipToSlot(zombie, ModArmorSlot.Head, "my_armor_mod:iron_helm");
bool okHand = ModArmorApi.EquipToSlot(zombie, ModArmorSlot.Hand, "my_armor_mod:iron_buckler");

// Equip 不指定槽，取定义的 Slot；因此 "my_armor_mod:iron_helm" 只会进 Head。
bool okAuto = ModArmorApi.Equip(zombie, "my_armor_mod:iron_helm");

// 查询：无防具时 GetArmorHealth / GetArmorStateIndex 返回 -1，GetArmor 返回 null。
int hp = ModArmorApi.GetArmorHealth(zombie, ModArmorSlot.Head);
int state = ModArmorApi.GetArmorStateIndex(zombie, ModArmorSlot.Head);
ModArmorInfo info = ModArmorApi.GetArmor(zombie, ModArmorSlot.Hand);
```

### 2.3 运行官方示例

官方示例位于 [`Mods/Samples/ArmorDemo/`](../Mods/Samples/ArmorDemo/)，id 为 `armor_demo`，已登记在 `tools/build_mod_samples.ps1` 的构建列表中：

| 文件 | 内容 |
| --- | --- |
| [`ArmorDemoMod.cs`](../Mods/Samples/ArmorDemo/ArmorDemoMod.cs) | 入口 `OnModLoaded` / `OnModUnloading`、注册两件防具与原型 `demo_guard`、6 个游戏内菜单项、事件日志 |
| [`DemoArmorBehaviour.cs`](../Mods/Samples/ArmorDemo/DemoArmorBehaviour.cs) | `ModArmorBehaviour` 子类，演示 `OnEquip` / `OnStateChange` / `OnBreak` |
| [`ArmorDemoMod.csproj`](../Mods/Samples/ArmorDemo/ArmorDemoMod.csproj) | `netcoreapp3.1` 工程，引用游戏项目 |
| [`mod.json`](../Mods/Samples/ArmorDemo/mod.json) | `id = armor_demo`、`assembly = ArmorDemoMod.dll`、`order = 50` |
| [`README.md`](../Mods/Samples/ArmorDemo/README.md) | 游戏内观察步骤、预期日志顺序、API 清单与排查 |

示例内容：头甲 `armor_demo:iron_helm`（120 HP，`<72` 进 1 档、`<30` 进 2 档）与手甲 `armor_demo:iron_buckler`（80 HP，`<40` 进 1 档），`Visual = null`、`Stealable = false`、`BreakParticleId/BreakSoundId` 留空；原型 `armor_demo:demo_guard` 声明 `ArmorHeadId="iron_helm"`、`ArmorHandId="iron_buckler"`。示例菜单提供：召唤（自动挂装）、给场上僵尸补装、`45` 伤害测试（对 `ModSceneApi.GetZombies(...)` 返回的 `ModZombieView` 调用实例方法 `view.Damage(45)`）、查看 HP/档位、`RemoveArmor(..., Scripted)` 卸下、退订/重订防具事件。示例日志写入 `Mods/armor_demo/armor_demo_log.txt`。

示例 6 次 45 伤害的预期顺序见 [§6.3 结算示例](#63-结算示例) 与示例 README。最终集成中 `dotnet LAWN.dll --mod-verify` 全量自检实际部署并加载了 `ArmorDemo`（两件防具与原型注册成功、入口执行、热重载卸载清理并重载成功）；但示例的交互式菜单与手工关卡表现未由本文作者实机操作验证，游戏内日志是否与预期一致仍以实际运行为准。

## 3. 定义与注册

### 3.1 ModArmorDefinition 字段

`ModArmorDefinition` 位于 `Lawn.Modding`（`ModArmorRegistry.cs`）。所有字段均可通过对象初始化器设置；`OwnerId`、`NamespacedId`、`IsActive` 由注册表写入/维护，MOD 侧不要手填。

| 成员 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `OwnerId` | `string` | `""` | 注册时由 `ModContext.CurrentOwnerId` 写入。不要手填。 |
| `IsActive` | `bool`（`get; internal set;`） | `false` | 注册后为 `true`；`UnregisterArmor` / `RemoveArmorsByOwner` 后为 `false`。外部只读。 |
| `Id` | `string` | `""` | 注册前可写本地 Id 或 `owner:local`；注册成功后变为**本地部分**（不含 owner）。 |
| `NamespacedId` | `string` | `""` | 注册成功后为 `owner:local`；运行时 Id、事件 `ArmorId`、存档都用它。 |
| `Name` | `string` | `""` | 显示名；`GetArmor` 快照带 `Name`，事件参数不直接带 `Name`。 |
| `Description` | `string` | `""` | 自由文本，仅数据，不参与逻辑。 |
| `Slot` | `ModArmorSlot` | `Head`（0） | `Head` 或 `Hand`。 |
| `Health` | `int` | `100` | 最大 HP，也是刚装备时的初始 HP；必须 `> 0`。 |
| `States` | `List<ModArmorState>` | `null` | `null` 或空列表 = 无档位（`StateIndex` 恒 0）；非空时必须满足 §3.2 的规则。 |
| `Visual` | `ModArmorVisual` | `null` | `null` = 纯数值防具，不换图、不改动画轨道。 |
| `Stealable` | `bool` | `false` | 是否允许被 `TrySteal` / 磁铁偷取。 |
| `BreakParticleId` | `string` | `null` | 破甲粒子资源 Id。空/null = 不播粒子（不报错）。**建议写完整 `owner:id`**，原因见 §3.4 后的提示。 |
| `BreakSoundId` | `string` | `null` | 破甲音效资源 Id。空/null = 不播音效（不报错）。**建议写完整 `owner:id`**。 |
| `Behaviour` | `ModArmorBehaviour` | `null` | 该防具所有实例共享的回调对象；见 §5.3。 |

`ModArmorInfo`（`GetArmor` 返回的只读快照，`sealed class`）字段：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `ArmorId` | `string` | 命名空间全名；孤儿实例为保存/残留的 Id。 |
| `Name` | `string` | `Definition` 引用非 null 时取定义的 `Name`（包括运行中已注销但仍被实例引用的旧定义）；`Definition == null`（读档时定义未注册）时为 `ArmorId`。 |
| `Slot` | `ModArmorSlot` | `Definition` 引用非 null 时取定义 `Slot`；`Definition == null` 的读档孤儿取查询的槽。 |
| `Health` | `int` | 当前 HP。 |
| `MaxHealth` | `int` | 当前最大 HP。 |
| `StateIndex` | `int` | 当前档位下标（0 起）。 |
| `Stealable` | `bool` | `Definition` 引用非 null 时取定义 `Stealable`（包括仍被实例引用的已注销旧定义）；`Definition == null` 时为 `false`。见 §9。 |

快照不会随后续变化自动更新，需要最新值时重新调用 `GetArmor`。

### 3.2 ModArmorState 与状态档

```csharp
public sealed class ModArmorState
{
    public float ThresholdFraction = 1f;
    public string ImageId = string.Empty;
}
```

- `ThresholdFraction`：**低于**该血量分数才进入此档；阈值是相对 `MaxHealth` 的比例，必须在 `(0, 1]` 内。`States[0]` 必须是满血档且 `ThresholdFraction == 1f`；后续阈值必须严格小于前一项（严格降序）。
- `ImageId`：进入该档时要换上的图像。可为该防具 owner 的 MOD 美术 id（本地 id 即可，按防具定义归属解析）、`owner:id` 形式的美术 Id，或原版图集图像名；空串 = 该档不换图。换图只作用于 `Visual.TrackName` 指定的轨道（见 §3.3）。
- 便捷构造：`ModArmorStateDefaults.VanillaThreeForm(string image0, string image1, string image2)` 返回三档 `List<ModArmorState>`，阈值依次为 `1`、`2f/3f`、`1f/3f`，传入的 `null` 图像字符串会转成空串。

`StateIndex` 的判定（`ModArmorApi.CalculateStateIndex`）：

- `States == null`、`States.Count <= 1`、`MaxHealth <= 0` 或定义为空时，恒为 `0`。
- 否则从 `i = 1` 开始按顺序检查：若 `health < States[i].ThresholdFraction * MaxHealth`（用 `double` 比较，**严格小于**），则档位变为 `i`；一旦不满足就停止。`States[0]` 不参与判定，相当于“满血到下一阈值之前”的基准档。
- 因此血量**恰好等于**阈值时仍停留在上一档。例如 120 HP、阈值 `1.0 / 0.6 / 0.25`：

| 档位 `StateIndex` | `States[i].ThresholdFraction` | HP 范围（120 HP） |
| --- | --- | --- |
| 0 | 1.0（满血档） | 72–120 |
| 1 | 0.6（`< 72`） | 30–71 |
| 2 | 0.25（`< 30`） | 0–29 |

档位变化由 `ApplySplit`（吸收后仍存活）或 `SetArmorHealth` 驱动：先换图（`ApplyStateImage`），再 `Behaviour.OnStateChange`，再 `ArmorStateChanged` 事件；见 §5.5。

### 3.3 ModArmorVisual 视觉

`Visual = null` 时防具是纯数值的，装备/移除/降档不会触碰僵尸重动画。非空时：

| 成员 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `TrackName` | `string` | `null` | 目标轨道名。存在时：装备后把该轨道挂到 `RenderGroup`（默认 0）；档位变化/装备/重绑时对其调用 `SetImageOverride` 显示 `States[StateIndex].ImageId`；破甲粒子坐标也取该轨道位置。 |
| `TrackPrefix` | `string` | `null` | 轨道前缀。按 `StartsWith(prefix, OrdinalIgnoreCase)` 找到的所有轨道统一挂到 `RenderGroup`；清视觉时统一恢复为 -1。 |
| `RenderGroup` | `int?` | `null` | 轨道渲染组；`null` 等价于 `0`。 |
| `HideUnderlyingOnEquip` | `bool` | `false` | 为 `true` 时把 `UnderlyingTrackName` 指的原版底层轨道挂到组 `-1`（隐藏）；清视觉时恢复为组 `0`。 |
| `UnderlyingTrackName` | `string` | `null` | 被隐藏的底层轨道名；仅当 `HideUnderlyingOnEquip = true` 时使用。为空只记日志 `underlying-track-missing`。 |

- 注册校验只要求 `TrackName` 与 `TrackPrefix` **至少一个非空白**（`Visual` 非空时）。
- 这些轨道名必须是目标僵尸身体重动画（`mBodyReanimID`）中**真实存在**的轨道；不存在时只记日志（`track-missing:<t>`、`track-prefix-missing:<p>`、`underlying-track-missing:<t>`），不会抛异常，装备仍然成功。
- 视觉作用于僵尸的**身体重动画**；拿不到重动画时记 `visual ... reason=no-reanimation`，装备仍然成功，只是没有视觉变化。
- 只有 `Visual.TrackName` 会应用 `States[i].ImageId` 的换图；只配 `TrackPrefix` 时只改渲染组，不换图。
- 状态图 `ImageId` 的解析按**防具定义的 owner** 进行（先查该 MOD 的美术本地 id，再按全名/原版图集图像名回退），不依赖调用时的 MOD 上下文，因此本地美术 id 可放心写。解析失败记 `visual ... reason=art-unresolved:<imageId>` 并保留旧图，不影响装备与伤害。
- 引擎会记录自己设置的 `AppliedImage`，清视觉时只撤销“仍由自己设置”的图覆盖，并把轨道/底层轨道恢复；不会覆盖其他 MOD 后来改的设置。
- `Visual` 只复用现有重动画的 `AssignRenderGroupToTrack` / `AssignRenderGroupToPrefix` / `SetImageOverride` 能力，**没有新增公开的动画播放/切换门面**（见 §11）。

### 3.4 注册校验

`RegisterArmor` 校验失败会**抛异常**（不会被静默吞掉），调用方应保证定义合法：

```csharp
public static ModArmorDefinition RegisterArmor(ModArmorDefinition theDef)
```

| 条件 | 异常 | 消息（`Message`） |
| --- | --- | --- |
| `theDef == null` | `ArgumentNullException`（参数名 `theDef`） | — |
| `Id` 为空或格式非法（既不是本地合法 Id，也不是 `owner:local`） | `ArgumentException`（参数名 `theDef`） | `Armor Id is required and must be local or owner:local` |
| `Slot` 不是 `Head` / `Hand` | `ArgumentException` | `Armor Slot must be Head or Hand` |
| `Health <= 0` | `ArgumentException` | `Armor Health must be greater than zero` |
| `States` 非空且含 `null` 项 | `ArgumentException` | `Armor States cannot contain null entries` |
| `States[i].ThresholdFraction` 为 NaN / 无穷 / `<= 0` / `> 1` | `ArgumentException` | `Armor State ThresholdFraction must be in (0,1]` |
| `States[0].ThresholdFraction != 1` | `ArgumentException` | `Armor States[0] must be the full-health state with ThresholdFraction = 1` |
| 从 `States[1]` 起阈值未严格小于前一项 | `ArgumentException` | `Armor States thresholds must be strictly descending` |
| `Visual != null` 但 `TrackName` 与 `TrackPrefix` 都空白 | `ArgumentException` | `Armor Visual requires TrackName or TrackPrefix` |

不校验/合法的情况：`States = null` 或空列表；`Visual = null`；`BreakParticleId` / `BreakSoundId` 为空或 `null`（只是不播特效）；`Behaviour = null`；`Name` / `Description` 为空。

Id 规则（注册时归一化）：

- 先 `Trim`。不含 `:` 的本地 Id 会拼上 `ModContext.CurrentOwnerId`；**不在 MOD 上下文（`OnModLoaded` / `ModContext.Activate`）里用本地 Id 注册会得到 `unknown:<id>`**。因此本地 Id 注册一定要在 `OnModLoaded` 里做。
- 含 `:` 时必须形如 `owner:local`（单冒号、两边非空、local 内不再含 `:`），原样作为命名空间 Id。
- 注册表查找（`GetArmorById`、`Equip`、`EquipToSlot` 等）大小写不敏感；本地 Id 与 `owner:local` 都接受。**跨 MOD 或事件/伤害路径请用 `NamespacedId`**。

> **`BreakParticleId` / `BreakSoundId` 请写完整 `owner:id`**：破甲特效在伤害/事件/死亡/磁铁路径触发，这些时刻不一定处于你的 MOD 上下文；`ModParticleApi.SpawnParticle` 与 `ModAudioApi.Play` 对**本地 Id** 是按调用当时的 `ModContext.CurrentOwnerId` 解析的（没有上下文会变成 `unknown:<id>`）。写 `my_armor_mod:helm_break` 这类全名可避免解析失败。粒子与音效资源本身需要先用 `ModParticleRegistry.RegisterParticle` / `ModSoundRegistry.RegisterSound` 注册（见 [ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)）；未注册时只记 `particle-not-found:<id>` 或播放失败日志，不影响破甲。

### 3.5 注册表操作、注销与重注册

```csharp
public static ModArmorDefinition RegisterArmor(ModArmorDefinition theDef);
public static bool UnregisterArmor(string armorId);
public static ModArmorDefinition GetArmorById(string armorId);          // 仅活跃定义；不存在返回 null
public static bool TryGetArmorById(string armorId, out ModArmorDefinition def);
public static void RemoveArmorsByOwner(string ownerId);
```

- `GetArmorById` / `TryGetArmorById` 只查活跃定义；已注销但仍在场上的实例不会因此消失（见 §9）。
- `UnregisterArmor(armorId)`：未知 Id 或非活跃返回 `false`；成功时把定义 `IsActive = false` 并从注册表移除，返回 `true`。**不会移除场上该防具的运行时实例**，也不清视觉。注册表不再保留该定义对象；但只要场上实例还引用它，旧定义（及其 `Behaviour`）就仍存活（见 §9）。
- `RemoveArmorsByOwner(ownerId)`：把该 owner 所有活跃定义置为 `IsActive = false` 并从注册表移除，返回 `void`。热重载与统一卸载流程会自动调用它，一般不需要 MOD 手动调用。
- **重注册同一 `owner + local` Id**：
  - `RegisterArmor` 用本次传入的 `theDef` **替换**注册表中同命名空间 Id（忽略大小写）的定义对象：先把 `theDef` 归一化（写入 `OwnerId`、`Id = 本地名`、`NamespacedId = owner:local`）并置 `IsActive = true`、放入活跃表；若原来已有一个**不同的**对象，旧对象被置 `IsActive = false`，且不再被注册表保留（没有退役定义表）。**返回值就是传入的 `theDef` 本身**（已归一化并置为活跃），请以它为准。
  - 随后调用 `ModArmorApi.RehydrateForDefinition(registered)`：按实例当前的 `ArmorId`（忽略大小写）把场上存量实例重新绑定到新定义（更新 `MaxHealth`、夹取 HP、重算 `StateIndex`、重建视觉）；读档时 `Definition == null` 的孤儿与运行中注销的旧实例都会被重绑。**不会重复触发 `OnEquip` / `ArmorEquipped`**。细节见 §9。
  - 旧定义不会被注册表持有：重绑完成后（旧实例的 `Definition` 改指新对象）或旧实例被移除/死亡/Reset 后，旧定义及其 `Behaviour` 不再被引擎引用，可随旧 `AssemblyLoadContext` 回收；未重绑的孤儿实例会一直持有旧定义引用，直到重绑或实例移除。
  - 若同一个对象已在注册表中（对同一实例重复调用 `RegisterArmor`），它保持活跃并再次执行重绑。若该 Id 从未注册过，则传入对象直接生效（`IsActive = true`）。
- 运行中注销某定义后：`Equip` / `EquipToSlot` / `GetArmorById` 不再接受它（未注册/非活跃）；但场上旧实例仍保留旧对象引用，可继续吸收伤害。

## 4. 运行时 API

`ModArmorApi` 的 `zombie` 参数类型是 `object`（为方便只拿得到 `object` 的调用方），但**必须传入真实的 `Zombie` 实例**；传非 `Zombie`、`null`、已死亡/濒死僵尸或非法槽位时返回 `false` / `null` / `-1`，并记日志（原因 `not-a-zombie` / `dead-zombie` / `invalid-slot`）。

### 4.1 查询

```csharp
public static bool HasArmor(object zombie, ModArmorSlot slot);
public static ModArmorInfo GetArmor(object zombie, ModArmorSlot slot);
public static int GetArmorHealth(object zombie, ModArmorSlot slot);
public static int GetArmorStateIndex(object zombie, ModArmorSlot slot);
public static bool IsStealable(object zombie, ModArmorSlot slot);
```

| API | 返回 | 说明 |
| --- | --- | --- |
| `HasArmor` | `bool` | 槽内有运行时实例即 `true`，**包括**定义已注销/读档时未注册的孤儿实例；目标无效/已死/槽非法为 `false`。 |
| `GetArmor` | `ModArmorInfo` 或 `null` | 返回当前快照；无实例或目标无效为 `null`。`ArmorId` 始终为命名空间形式；读档时定义未注册的孤儿（`Definition == null`）`Name = ArmorId`、`Stealable = false`；运行中注销但实例仍引用旧定义时 `Name`/`Slot`/`Stealable` 仍取旧定义（见 §9）。 |
| `GetArmorHealth` | `int` | 当前 HP；无防具或目标无效返回 **`-1`**（不是 0）。 |
| `GetArmorStateIndex` | `int` | 当前档位下标（0 起）；无防具或目标无效返回 **`-1`**；无 `States` 时为 0。 |
| `IsStealable` | `bool` | `实例存在 && 定义引用非 null && 定义.Stealable`；目标无效或死亡为 `false`。仅反映“是否可偷”，不检查磁铁目标资格。 |

### 4.2 装备

```csharp
public static bool Equip(object zombie, string armorId);
public static bool EquipToSlot(object zombie, ModArmorSlot slot, string armorId);
```

- `Equip`：按 `GetArmorById(armorId)` 取活跃定义，并使用定义自己的 `Slot`。未注册/非活跃 → `false`，日志 `equip armor='<id>' ... reason=unregistered`。
- `EquipToSlot`：指定槽。未注册/非活跃 → `false`（`unregistered`）；`armorId` 对应定义的槽与 `slot` 不一致 → `false`，日志 `... reason=slot-mismatch:def=<Slot>`；非法槽 → `false`（`invalid-slot`）。
- 目标必须是存活僵尸；死亡/非 `Zombie` → `false`（`dead-zombie` / `not-a-zombie`）。失败时不派发任何事件。
- 同槽已有旧件时（无论旧件定义是否还活跃）：**先**以 `ModArmorRemoveReason.Replaced` 移除旧件——清旧视觉、不播破粒子/音效、旧件 `OnBreak(Replaced)`（旧定义仍活跃时）→ `ArmorBroken(旧, Replaced)`；**再**创建新实例（`Health = MaxHealth = 定义.Health`，`StateIndex = 0`）→ 应用视觉 → `OnEquip` → `ArmorEquipped`。另一槽不受影响。
- `ArmorEquipped` 参数：`ArmorId` = 新件命名空间 Id、`Slot` = 槽、`HealthBefore` = 定义 `Health`、`HealthAfter` = 实例当前 HP（`OnEquip` 未改动时与 `HealthBefore` 相同）。`OnEquip` 在事件之前调用。
- 如果旧件移除流程的回调里又给同槽装上了新件，导致准备装备新件时槽已被占，本次 `Equip*` 返回 `false`，日志 `... reason=slot-not-empty`；回调里装上的那一件保留。
- 已装备的实例不会因为同槽再次 `Equip` 同一 Id 而复用：旧件被 `Replaced`，新件满血重新开始。

### 4.3 改血与移除

```csharp
public static bool SetArmorHealth(object zombie, ModArmorSlot slot, int health);
public static bool RemoveArmor(object zombie, ModArmorSlot slot, ModArmorRemoveReason reason);
```

`ModArmorRemoveReason`：`Depleted = 0`、`Stolen = 1`、`Replaced = 2`、`Scripted = 3`、`Killed = 4`。

**`SetArmorHealth`**：

- 目标无效/已死/无防具 → `false`（无防具日志 `set-health ... reason=no-armor`）。
- `health` 会被夹到 `[0, 当前 MaxHealth]`（不报错、不改 `MaxHealth`）。夹取后的值与原值相同 → 直接返回 `true`，**不发任何事件、不换档**。
- 新值 `> 0`：写入后按新 HP 计算档位；档位变化则换图 → `OnStateChange` → `ArmorStateChanged`；返回 `true`。**不会触发 `ArmorAbsorbed`**（这是直接改血，不是伤害吸收）。
- 新值 `<= 0`（夹取到 0）：写入 0 后先按 HP=0 推进档位；若档位变化，**先**换图 → `OnStateChange` → `ArmorStateChanged`；随后**复查**——只有当槽内仍是该实例且 `inst.Health <= 0` 时，才以 `Depleted` 移除（`flags = 0`，会播破粒子/音效）→ `OnBreak(Depleted)` → `ArmorBroken(Depleted)`；返回 `true`。
- **重入保护**：若 `OnStateChange` / `ArmorStateChanged` 处理器在回调里把该实例**治疗回正数**（`inst.Health > 0`，例如再调 `SetArmorHealth`），归零后的破甲会被跳过，实例保留，不会误发 `OnBreak(Depleted)` / `ArmorBroken(Depleted)`；若回调已替换/移除该实例，同样不会重复移除。这两种情况 `SetArmorHealth` 仍返回 `true`。
  - 重入时的档位细节：外层 `AdvanceState` 在调用回调**之前**已把 `StateIndex` 按 HP=0 写入，所以回调内治疗（内层 `SetArmorHealth` → 内层 `AdvanceState`）会按治疗后的 HP 重算档位并派发内层事件；外层 `OnStateChange` 返回后，外层 `ArmorStateChanged` 仍会带着按 0 算出的 `OldState` / `NewState` 发出（`HealthBefore` / `HealthAfter` 为当前 HP），最终 `StateIndex` 以内层重算结果为准。需要严格一致的事件序时，请避免在状态回调里治疗。

**`RemoveArmor`**：

- `reason` 不是上述 5 个枚举值之一 → `false`，日志 `invalid-reason:<reason>`。
- 目标无效/已死/无防具 → `false`（无防具 `no-armor`）。成功移除返回 `true`。
- 内部 `flags = 0`，因此破粒子/音效**不受** `DAMAGE_DOESNT_LEAVE_BODY`（bit4）影响（只要配置了资源且解析成功）。
- 移除顺序（先摘实例、再特效/回调）：清槽与视觉 →（条件满足时）粒子 → 音效 → `OnSteal`（仅 `reason == Stolen` 且定义活跃）→ `OnBreak(reason)`（定义活跃）→ `ArmorBroken(reason)`（**无论定义是否活跃都发**）。
- 资源触发条件：`Replaced` 与 `Killed` 不播破粒子/音效；`Depleted`、`Stolen`、`Scripted` 会播（若配置了 `BreakParticleId` / `BreakSoundId` 且资源可解析）。
- 各原因语义：

| `Reason` | 典型来源 | 粒子/音效 | `OnSteal` | `OnBreak` | `ArmorBroken` |
| --- | --- | --- | --- | --- | --- |
| `Depleted` | 伤害吸收把 HP 打到 0；`SetArmorHealth` 归零 | 播（bit4 可抑制伤害路径） | 否 | 是（定义活跃） | 是 |
| `Stolen` | `TrySteal` 成功；磁铁偷取；或 `RemoveArmor(..., Stolen)` | 播 | 是（定义活跃） | 是（定义活跃） | 是 |
| `Replaced` | 同槽重新装备；或 `RemoveArmor(..., Replaced)` | **不播** | 否 | 是（定义活跃） | 是 |
| `Scripted` | 脚本主动 `RemoveArmor(..., Scripted)` | 播 | 否 | 是（定义活跃） | 是 |
| `Killed` | 僵尸死亡清理；或 `RemoveArmor(..., Killed)` | **不播** | 否 | 是（定义活跃） | 是 |

- `RemoveArmor(..., Stolen)` 与 `TrySteal` 的移除路径相同，但 **`RemoveArmor` 不检查 `Stealable`**：脚本可强制“偷走”不可偷的防具；是否该这么做由调用方负责。
- 移除后实例从槽中摘除；在 `OnSteal` / `OnBreak` / `ArmorBroken` 回调里可以安全地给同一槽重新 `EquipToSlot` / `Equip`（旧实例已不在槽内）。旧实例的 `GetArmor*` 此时已查不到。

### 4.4 偷取

```csharp
public static bool TrySteal(object zombie, ModArmorSlot slot);
```

- 目标无效/已死/无防具，或实例的 `Definition == null`（读档时定义尚未注册的孤儿）→ `false`，日志 `steal ... reason=no-armor`。
- 定义不活跃但实例仍保留旧定义引用（运行中被注销的旧实例）：`Stealable` 仍按旧定义判断；为 `true` 时 `TrySteal` 仍会成功移除，但不调用 `OnSteal` / `OnBreak`（定义非活跃），仍发 `ArmorBroken(Stolen)`。
- `!定义.Stealable` → `false`，日志 `steal ... reason=not-stealable`。
- 成功：以 `Stolen` 移除并返回 `true`；若配置了破粒子/音效（`flags = 0`）会播放；触发 `OnSteal` → `OnBreak(Stolen)` → `ArmorBroken(Stolen)`。
- **`TrySteal` 本身不要求磁铁、不产生任何物品/飞行物/掉落物**；它只是移除防具并触发事件。磁铁的实际调用位置与行为见 §8。

### 4.5 返回值、日志与权限约定

- 所有 `ModArmorApi` 公共方法内部都有 `try/catch`：发生异常时记日志 `<操作> failed: <异常类型>: <消息>`，并返回 `false` / `null` / `-1`，不把异常抛给调用方。`ModArmorRegistry.RegisterArmor` 的校验异常是例外（会抛）。
- 失败原因通常以 `reason=<原因>` 附在日志里（如 `unregistered`、`slot-mismatch:def=Hand`、`dead-zombie`、`not-a-zombie`、`invalid-slot`、`invalid-reason:99`、`no-armor`、`not-stealable`、`slot-not-empty`、`invalid-health:<n>`、`particle-not-found:<id>`、`art-unresolved:<id>`）。
- **不做跨 MOD 权限隔离**：任何 MOD 只要拿到命名空间 Id，就可以对任意僵尸 `Equip*` / `RemoveArmor` / `TrySteal`，读取更是完全开放。`owner` 只用于注册归属、热重载清理、以及原型 `ArmorHeadId/ArmorHandId` 本地 Id 的补全。跨 MOD 使用请传 `owner:id`，并自行保证 Id 存在、槽匹配。
- 所有事件/Behaviour 回调中的 `ArmorId` 都取自实例的命名空间 Id（或孤儿保存的 Id），不是本地 Id。

## 5. 事件与 Behaviour

### 5.1 四类事件

`ModArmorEvents` 是静态类，事件是**单参数 `Action<T>`**（不是 `EventHandler<T>`）：

```csharp
public static event Action<ModArmorEventArgs> ArmorEquipped;
public static event Action<ModArmorDamageEventArgs> ArmorAbsorbed;
public static event Action<ModArmorStateEventArgs> ArmorStateChanged;
public static event Action<ModArmorBrokenEventArgs> ArmorBroken;
```

| 事件 | 参数类型 | 触发时机 | 读档/重绑/对象池 Reset 是否触发 |
| --- | --- | --- | --- |
| `ArmorEquipped` | `ModArmorEventArgs` | `Equip` / `EquipToSlot` 成功：新件已创建、视觉已应用、`OnEquip` 之后。替换时在旧件的 `ArmorBroken(Replaced)` 之后。 | 否 |
| `ArmorAbsorbed` | `ModArmorDamageEventArgs` | `ApplySplit` 实际吸收 `> 0` 的每次伤害；先于降档/破甲事件。 | 否 |
| `ArmorStateChanged` | `ModArmorStateEventArgs` | 档位 `StateIndex` 发生变化（吸伤后仍存活，或 `SetArmorHealth` 改变档位）。 | 否 |
| `ArmorBroken` | `ModArmorBrokenEventArgs` | 任一原因移除（`Depleted` / `Stolen` / `Replaced` / `Scripted` / `Killed`）；**定义已注销/非活跃时仍会发**。 | 否 |

- 订阅/退订用 `+=` / `-=`。每个订阅者被单独调用并 `try/catch`，某个处理器抛异常只记 `event handler failed: <异常类型>: <消息>`，不影响其他订阅者和后续流程。
- 热重载时会按旧程序集自动调用 `ModArmorEvents.RemoveHandlersFromAssembly(old.Assembly)`；仍建议在 `OnModUnloading` 中显式 `-=`（官方示例即如此），并在新版本的 `OnModLoaded` 里重新 `+=`。
- 事件处理器运行在游戏逻辑线程上；不要在其中长时间阻塞。事件里调用 `ModArmorApi` 修改同一槽时要清楚顺序（见 §5.5 的“先摘实例再回调”）。

### 5.2 事件参数

`ModArmorEventArgs` 是其余三个参数类的基类（`public class ModArmorEventArgs : EventArgs`，其余为 `sealed`）：

```csharp
public class ModArmorEventArgs : EventArgs
{
    public object Zombie;
    public string ArmorId;
    public ModArmorSlot Slot;
    public int HealthBefore;
    public int HealthAfter;
}

public sealed class ModArmorDamageEventArgs : ModArmorEventArgs
{
    public int Absorbed;
    public int Overflow;
    public uint DamageFlags;
}

public sealed class ModArmorStateEventArgs : ModArmorEventArgs
{
    public int OldState;
    public int NewState;
}

public sealed class ModArmorBrokenEventArgs : ModArmorEventArgs
{
    public ModArmorRemoveReason Reason;
}
```

| 参数 | 出现事件 | 含义 |
| --- | --- | --- |
| `Zombie` | 全部 | 防具所在僵尸，类型为 `object`，运行时是 `Zombie`。 |
| `ArmorId` | 全部 | 实例的命名空间 Id（或孤儿保存的 Id）。 |
| `Slot` | 全部 | `Head` / `Hand`。 |
| `HealthBefore` / `HealthAfter` | `Equipped` | 装备事件：`HealthBefore` = 定义 `Health`，`HealthAfter` = `OnEquip` 之后的实例 HP（通常相等）。 |
| `HealthBefore` / `HealthAfter` | `Absorbed` | 本次吸收前/后的防具 HP。 |
| `Absorbed` / `Overflow` | `Absorbed` | 本次被该防具吸收的伤害；`Overflow` 是吸收后剩余、留给后续层级的伤害（此时已写入调用方的伤害变量）。 |
| `DamageFlags` | `Absorbed` | 本次伤害传入的原始标志位（`uint`）。 |
| `OldState` / `NewState` | `StateChanged` | 变化前后的 `StateIndex`；`HealthBefore` 与 `HealthAfter` **都等于变化后的当前 HP**（不是伤害前/后）。 |
| `Reason` | `Broken` | 移除原因；`HealthBefore` 与 `HealthAfter` **都等于移除时的剩余 HP**（`Depleted` 为 0；`Scripted`/`Replaced`/`Killed`/`Stolen` 保留当时 HP）。 |

### 5.3 Behaviour 回调

```csharp
public abstract class ModArmorBehaviour
{
    public virtual void OnEquip(ModArmorContext theCtx) { }
    public virtual void OnStateChange(ModArmorContext theCtx, int theOldState, int theNewState) { }
    public virtual void OnBreak(ModArmorContext theCtx, ModArmorRemoveReason theReason) { }
    public virtual void OnSteal(ModArmorContext theCtx) { }
}
```

`ModArmorContext` 是只读快照：`object Zombie`、`string ArmorId`、`ModArmorSlot Slot`、`int Health`、`int MaxHealth`、`int StateIndex`。`Health` 为回调发生时的当前 HP。

| 回调 | 调用时机 | 说明 |
| --- | --- | --- |
| `OnEquip(theCtx)` | 新件装入槽并应用视觉之后、`ArmorEquipped` 事件之前。 | 仅定义活跃。 |
| `OnStateChange(theCtx, oldState, newState)` | 档位变化时：换图之后、`ArmorStateChanged` 事件之前。 | 仅定义活跃。 |
| `OnSteal(theCtx)` | 以 `Stolen` 移除时：实例已从槽摘除、特效之后、`OnBreak` 之前。 | 仅定义活跃；`RemoveArmor(..., Stolen)` 同样会触发（不要求 `Stealable`）。 |
| `OnBreak(theCtx, reason)` | **任何原因**移除时：实例已从槽摘除、`ArmorBroken` 之前。 | 仅定义活跃；包括 `Killed` / `Replaced`。 |

- 所有回调均为空实现，按需 `override`；只对**活跃定义**调用。定义已注销的孤儿实例不调用 Behaviour，但 `ArmorBroken` 事件仍会发给订阅者（`ArmorAbsorbed` / `ArmorStateChanged` 仍按实例状态派发）。
- 回调异常被单独隔离并记日志（如 `OnEquip failed: <异常类型>: <消息>`），不会中断事件派发与伤害流程；但回调里已做的部分修改不会回滚。
- 回调里可以安全读取 `theCtx` 或调用查询 API。由于移除类回调触发时实例已从槽中摘除，可在 `OnSteal` / `OnBreak` 中给同槽重新装备（会再次触发装备流程与事件，注意避免无终止的递归）。`OnEquip` / `OnStateChange` 里修改 HP/装备会重入结算，除明确需要外不建议（`SetArmorHealth` 归零时对重入治疗/替换有复查，见 §4.3 与 §5.5）。
- `Behaviour` 对象挂在定义上，被所有装备该定义的僵尸**共享**；不要用实例字段保存“单只僵尸”的状态，除非自己按 `Zombie` 区分。
- 读档恢复、热重载重绑、对象池 Reset **不会**调用 `OnEquip` / `OnStateChange` 等回调。

### 5.4 完整示例二：事件订阅与 Behaviour 骨架

下面的代码可直接放进你的 MOD 工程（与示例一同一命名空间）。在 `OnModLoaded` 里调用 `ArmorEventHooks.Subscribe()`，给 `ModArmorDefinition.Behaviour` 赋 `new MyArmorBehaviour("铁卫头盔")`，再 `RegisterArmor`；在 `OnModUnloading` 里调用 `ArmorEventHooks.Unsubscribe()`。

```csharp
using System;
using Lawn.Modding;

namespace MyArmorMod
{
    /// <summary>
    /// 四类防具事件的订阅/退订骨架。
    /// 在 OnModLoaded 中调用 Subscribe()，在 OnModUnloading 中调用 Unsubscribe()。
    /// 注意事件是 Action&lt;T&gt;（单参数），不是 EventHandler&lt;T&gt;。
    /// </summary>
    internal static class ArmorEventHooks
    {
        private static bool sHooked;

        public static void Subscribe()
        {
            if (sHooked) return;
            ModArmorEvents.ArmorEquipped += OnArmorEquipped;
            ModArmorEvents.ArmorAbsorbed += OnArmorAbsorbed;
            ModArmorEvents.ArmorStateChanged += OnArmorStateChanged;
            ModArmorEvents.ArmorBroken += OnArmorBroken;
            sHooked = true;
        }

        public static void Unsubscribe()
        {
            if (!sHooked) return;
            ModArmorEvents.ArmorEquipped -= OnArmorEquipped;
            ModArmorEvents.ArmorAbsorbed -= OnArmorAbsorbed;
            ModArmorEvents.ArmorStateChanged -= OnArmorStateChanged;
            ModArmorEvents.ArmorBroken -= OnArmorBroken;
            sHooked = false;
        }

        private static void OnArmorEquipped(ModArmorEventArgs a)
        {
            Log("Equipped armor=" + a.ArmorId + " slot=" + a.Slot
                + " zombie=" + Describe(a.Zombie)
                + " HP " + a.HealthBefore + " -> " + a.HealthAfter);
        }

        private static void OnArmorAbsorbed(ModArmorDamageEventArgs a)
        {
            Log("Absorbed armor=" + a.ArmorId + " slot=" + a.Slot
                + " zombie=" + Describe(a.Zombie)
                + " absorbed=" + a.Absorbed + " overflow=" + a.Overflow
                + " HP " + a.HealthBefore + " -> " + a.HealthAfter
                + " flags=" + a.DamageFlags);
        }

        private static void OnArmorStateChanged(ModArmorStateEventArgs a)
        {
            // HealthBefore 与 HealthAfter 都是变化后的当前 HP。
            Log("StateChanged armor=" + a.ArmorId + " slot=" + a.Slot
                + " zombie=" + Describe(a.Zombie)
                + " state " + a.OldState + " -> " + a.NewState
                + " HP=" + a.HealthAfter);
        }

        private static void OnArmorBroken(ModArmorBrokenEventArgs a)
        {
            // HealthBefore 与 HealthAfter 都是移除时的剩余 HP（Depleted 时为 0）。
            Log("Broken armor=" + a.ArmorId + " slot=" + a.Slot
                + " zombie=" + Describe(a.Zombie)
                + " reason=" + a.Reason + " remainHP=" + a.HealthAfter);
        }

        private static string Describe(object theZombie)
        {
            return theZombie != null ? theZombie.GetType().Name : "null";
        }

        private static void Log(string theMessage)
        {
            // 换成你自己的日志器即可；示例 MOD 写的是 Mods/armor_demo/armor_demo_log.txt。
            Console.WriteLine("[my_armor_mod] " + theMessage);
        }
    }

    /// <summary>
    /// Behaviour 骨架：只覆写需要的回调。挂到 ModArmorDefinition.Behaviour 上；
    /// 同一个 Behaviour 对象会被所有装备该防具的僵尸共享。
    /// </summary>
    internal sealed class MyArmorBehaviour : ModArmorBehaviour
    {
        private readonly string mLabel;

        public MyArmorBehaviour(string theLabel)
        {
            mLabel = theLabel;
        }

        public override void OnEquip(ModArmorContext theCtx)
        {
            // 在 ArmorEquipped 之前；theCtx 是快照。
            Log("OnEquip " + mLabel + " armor=" + theCtx.ArmorId
                + " HP=" + theCtx.Health + "/" + theCtx.MaxHealth
                + " state=" + theCtx.StateIndex);
        }

        public override void OnStateChange(ModArmorContext theCtx, int theOldState, int theNewState)
        {
            // 在 ArmorStateChanged 之前；仅活跃定义会被调用。
            Log("OnStateChange " + mLabel + " armor=" + theCtx.ArmorId
                + " state " + theOldState + " -> " + theNewState
                + " HP=" + theCtx.Health + "/" + theCtx.MaxHealth);
        }

        public override void OnSteal(ModArmorContext theCtx)
        {
            // 仅 reason == ModArmorRemoveReason.Stolen；此时实例已从槽中摘除。
            Log("OnSteal " + mLabel + " armor=" + theCtx.ArmorId);
        }

        public override void OnBreak(ModArmorContext theCtx, ModArmorRemoveReason theReason)
        {
            // 任何移除原因都会调用（Depleted/Stolen/Replaced/Scripted/Killed）；
            // 此时实例已从槽中摘除，可以在这里给同槽重新装备。
            Log("OnBreak " + mLabel + " armor=" + theCtx.ArmorId
                + " reason=" + theReason + " remainHP=" + theCtx.Health);
        }

        private static void Log(string theMessage)
        {
            Console.WriteLine("[my_armor_mod] " + theMessage);
        }
    }
}
```

接入方式（在 `OnModLoaded` 内、`RegisterArmor` 之前）：

```csharp
ArmorEventHooks.Subscribe();

ModArmorDefinition head = new ModArmorDefinition
{
    Id = "iron_helm",
    Name = "铁卫头盔",
    Slot = ModArmorSlot.Head,
    Health = 120,
    Behaviour = new MyArmorBehaviour("铁卫头盔"), // 其余字段同示例一
};
ModArmorDefinition registered = ModArmorRegistry.RegisterArmor(head);
```

### 5.5 事件顺序速查

同一时刻的调用顺序（`Behaviour` 回调总是在对应事件之前；破甲粒子先于音效；移除类都是先摘实例再回调）：

| 场景 | 顺序 |
| --- | --- |
| 首次装备成功 | `OnEquip` → `ArmorEquipped` |
| 同槽替换（旧件仍活跃） | 旧件 `OnBreak(Replaced)` → `ArmorBroken(旧, Replaced)` → 新件 `OnEquip` → `ArmorEquipped(新)`；全程不播粒子/音效 |
| 吸收但未降档、未破甲 | `ArmorAbsorbed` |
| 吸收后仍存活且跨档 | `ArmorAbsorbed` → 换图 → `OnStateChange` → `ArmorStateChanged` |
| 吸收后 HP ≤ 0（破甲） | `ArmorAbsorbed` →（粒子 → 音效）→ `OnBreak(Depleted)` → `ArmorBroken(Depleted)`；**不会再发 `ArmorStateChanged`**（即使 0 血对应更低档位） |
| `SetArmorHealth` 降到非零且跨档 | 换图 → `OnStateChange` → `ArmorStateChanged`（**无** `ArmorAbsorbed`） |
| `SetArmorHealth` 归零且跨档 | 换图 → `OnStateChange` → `ArmorStateChanged` →（若回调后槽内仍是该实例且 HP ≤ 0）粒子 → 音效 → `OnBreak(Depleted)` → `ArmorBroken(Depleted)` |
| `SetArmorHealth` 归零但未跨档（或降到 0 前与当前同档） |（若回调后槽内仍是该实例且 HP ≤ 0）粒子 → 音效 → `OnBreak(Depleted)` → `ArmorBroken(Depleted)` |
| `TrySteal` 成功 / `RemoveArmor(..., Stolen)` |（粒子 → 音效）→ `OnSteal` → `OnBreak(Stolen)` → `ArmorBroken(Stolen)` |
| `RemoveArmor(..., Scripted)` 或 `Depleted` |（粒子 → 音效）→ `OnBreak(reason)` → `ArmorBroken(reason)` |
| `RemoveArmor(..., Replaced / Killed)` | `OnBreak(reason)` → `ArmorBroken(reason)`；不播特效 |
| 僵尸死亡清理（两槽） | 先 Head 后 Hand，各自：`OnBreak(Killed)` → `ArmorBroken(Killed)`；不播特效、不触发 `OnSteal`；空槽跳过 |
| 读档恢复 / 热重载重绑 / 对象池 Reset | 不触发任何 `Armor*` 事件或 Behaviour 回调 |

说明：

- 上表中的 `On*` 仅当对应定义**活跃**时才会调用；`ArmorBroken` 无论定义是否活跃都会派发。`ArmorAbsorbed` / `ArmorStateChanged` 也仍会按实例状态派发。
- 破甲粒子/音效在“移除”路径中位于 `OnBreak` 之前（`RemoveInternal` 先播特效，再 `OnSteal`/`OnBreak`，再 `ArmorBroken`），所以 `OnBreak` 里若重新装备同槽，听到/看到的是旧件破甲特效，然后才是新件装备流程。
- 吸收致破甲时不会经过 `AdvanceState`，因此最后那一击不会额外派发 `ArmorStateChanged`，破甲回调里 `theCtx.StateIndex` 仍是上一档的索引。
- 若 `ArmorAbsorbed` 的订阅者在该事件里把这一槽的实例移除或替换掉：`ApplySplit` 在事件返回后检测到槽里已不是原实例，会直接返回剩余伤害，**不再**做降档/破甲（也不发 `ArmorStateChanged` / `OnBreak` / `ArmorBroken`）；新换上的防具不会在这次伤害里继续吸收（它只从下一层或下一次伤害开始生效）。
- 类似地，若 `ArmorAbsorbed` 的订阅者把该实例血量**治疗回正数**（`inst.Health > 0`）：`ApplySplit` 复查 `inst.Health <= 0` 为假，不会破甲，而是按当前 HP 继续 `AdvanceState`（档位与治疗后的 HP 一致时不发 `ArmorStateChanged`）。
- `SetArmorHealth` 归零时，移除前会**复查**“槽内仍是该实例且 `inst.Health <= 0`”：若 `OnStateChange` / `ArmorStateChanged` 处理器在回调里把该实例治疗回正数（例如再次 `SetArmorHealth`），则不会破甲、不发 `OnBreak` / `ArmorBroken`，实例保留；若处理器已替换或移除实例，也不会重复移除；`SetArmorHealth` 仍返回 `true`。重入时的 `StateIndex` / 事件细节见 §4.3。

## 6. 伤害结算顺序与 DamageFlags

### 6.1 结算顺序

`ModArmorApi` 只负责“把当前剩余伤害按槽位再分池”，实际调用点在 `Zombie.TakeDamage`（`DotNETPvZ_Shared/Lawn/System/Objects/Zombie/Zombie.cs`）。当前实现顺序如下（按源码从上到下）：

| 步骤 | 逻辑 | 对 MOD 防具的影响 |
| --- | --- | --- |
| 0 | 最前面的 `ModHooks` 前缀钩子可改伤害/标志位，或 `Canceled` 直接返回；随后是 `PHASE_JACK_IN_THE_BOX_POPPING` / 已死检查。 | 取消或提前返回时不进入防具。 |
| 1 | `ModZombieDamageApi.ApplyModifiers(this, ref theDamage, ref theDamageFlags)`：派发 `ZombieTakingDamage`（`ModZombieDamageContext` 可改 `Amount` / `DamageFlags` / `Cancel`）；事件返回 `true`（取消）或修改后伤害 `<= 0` 时**直接 return**。 | 不进入防具，也不扣本体。 |
| 2 | `ModContentRegistry.DispatchZombieTakeDamage(this, ref theDamage, ref theDamageFlags)`：僵尸原型的 `Behaviour.OnTakeDamage` 等；返回 `true`（已被拦截/消耗）时**直接 return**。 | 不进入防具。 |
| 3 | `int num = theDamage;` 若 `IsFlying()` → `num = TakeFlyingDamage(theDamage, theDamageFlags)`。 | 飞行伤害先于一切护具；若被飞行吸收/消耗光（`num <= 0`），后续（含 MOD 防具）全部跳过。 |
| 4 | 若 `num > 0` 且 `mShieldType != NONE` 且 `(flags & bit0) == 0`：`num = TakeShieldDamage(num, flags)`；若 `(flags & bit1) != 0` 则 `num = theDamage`。 | 原版盾接收上一层余量 `num` 并返回剩余伤害；若余量为 0，跳过 MOD Hand 及后续。bit0 跳过这一层；bit1 在盾结算后把余量重置为当前 `theDamage`（请求值，见 §6.2）。 |
| 5 | 若 `num > 0`：`num = ModArmorApi.ApplySplit(this, ref num, flags, ModArmorSlot.Hand)`。 | **MOD Hand**：吸收 `min(Hand.HP, num)`，HP 减少；`num` 减去吸收量（即 `theDamage` 被改写为溢出量）。`ArmorAbsorbed` → 降档（若仍存活）或破甲（若 HP 归零）。Hand 且 `(flags & bit0) != 0` 时整层跳过。 |
| 6 | 若 `num > 0` 且 `mHelmType != NONE`：`num = TakeHelmDamage(num, flags)`。 | 原版盔接收 MOD Hand 吸收后的余量 `num` 并返回剩余伤害；与上一层顺延衔接。 |
| 7 | 若 `num > 0`：`num = ModArmorApi.ApplySplit(this, ref num, flags, ModArmorSlot.Head)`。 | **MOD Head**：同 Hand 的规则，但**不受 bit0 影响**。 |
| 8 | 若 `num > 0`：`TakeBodyDamage(num, flags)`。 | 本体承受最终余量。 |
| 9 | `ModEvents.RaiseZombieDamaged(mBoard, this, theDamage, flags)`；随后运行 `ModHooks` 的 TakeDamage 后置钩子（`RunTakeDamagePostfix`）。 | 事件里的 `theDamage` 是**未被护具削减**的请求值（前缀 / `ZombieTakingDamage` / 原型 `OnTakeDamage` 修改后的值），**不是**护具结算后的余量。 |

宏观顺序：**flying → 原版盾 → MOD Hand → 原版盔 → MOD Head → body**。

重要细节：

- **MOD 防具只处理 `num > 0`**；`num == 0` 时后续层（包括 MOD 防具）全部跳过，也不会为 0 伤害派发 `ArmorAbsorbed`。
- `ApplySplit` 只修改调用方传入的 `ref int theDamage` 和防具实例 HP，**不直接扣本体 HP**；本体扣血由步骤 8 完成。每层吸收后 `theDamage` 变成余量（`Overflow`），下一层接收余量。`ArmorAbsorbed.Overflow` 即本次吸收后、准备交给后续层级的余量。
- **原版护具与 MOD 防具共享同一份剩余伤害（顺延）**：`Zombie.TakeDamage` 当前把 `num`（上一层结算后的余量）传给 `TakeShieldDamage` 与 `TakeHelmDamage`，每层返回剩余伤害再交给下一层，因此 `flying → 原版盾 → MOD Hand → 原版盔 → MOD Head → body` 是逐层扣减；各层吸收量之和加本体承受不会超过进入护具结算的 `theDamage`。唯一例外是 **bit1（`DAMAGE_HITS_SHIELD_AND_BODY`）**：原版盾结算后把 `num` 重置为当前 `theDamage`（请求值），后续 MOD Hand / 原版盔 / MOD Head / body 会重新面对全额——这是原版“同时打盾和本体”的语义。
- 为做到顺延，本实现调整了 `Zombie.TakeDamage` 里原版盾/盔的原调用（传参由 `theDamage` 改为 `num`）；`mHelmType` / `mShieldType` / `mHelmHealth` / `mShieldHealth` 等原版字段的维护逻辑没有改动。若你的 MOD 依赖“原版护具永远按原始请求伤害结算”的旧行为，需要知悉这一差异（见 §11 第 6 条）。
- 前缀钩子、`ZombieTakingDamage` 事件、原型 `OnTakeDamage` 任何一步取消/拦截伤害，都不会进入防具结算。
- `IsFlying()` 成立的伤害即便没被飞行吸收掉，后续也照常继续进入盾/防具/本体（只是先经过 `TakeFlyingDamage`）。
- MOD 防具的 `OnBreak`/`ArmorBroken` 在 `ApplySplit` 内同步发生；若回调里给同一槽重新装备，本次 `ApplySplit` 不再处理新件（已经 return），后续层（如 MOD Head）按正常流程继续。

### 6.2 DamageFlags 位语义

`Lawn.DamageFlags` 是 `uint` 标志位（枚举值 0..5 对应 bit0..bit5）。MOD 防具只读取 bit0 与 bit4，其余位原样透传：

| 位 | 值 | 名称 | 对本实现的影响 |
| --- | --- | --- | --- |
| bit0 | `1` | `DAMAGE_BYPASSES_SHIELD` | 跳过**原版盾**，同时 `ApplySplit` 对 `Hand` 也检查 `(flags & 1u) != 0` 并跳过 **MOD Hand**；**不跳过** MOD Head（原版盔也不被跳过）。 |
| bit1 | `2` | `DAMAGE_HITS_SHIELD_AND_BODY` | 仅原版盾分支解释（需 `mShieldType != NONE` 且无 bit0）：`TakeShieldDamage` 之后把 `num` 重置为当前 `theDamage`（请求值），使后续 MOD Hand / 原版盔 / MOD Head / 本体继续面对全额；MOD 防具自身不读 bit1。 |
| bit2 | `4` | 原版使用（冻结类） | MOD 防具不读取。 |
| bit3 | `8` | 原版使用（不触发闪白类） | MOD 防具不读取。 |
| bit4 | `16` | `DAMAGE_DOESNT_LEAVE_BODY` | 本次伤害导致防具被移除时（`ApplySplit` → `RemoveInternal(..., Depleted, flags)`），**抑制破粒子与破音效**；不抑制吸收、扣血、`OnBreak`、`ArmorBroken`。 |
| bit5 | `32` | 原版使用（尖刺类） | MOD 防具不读取。 |

补充：

- bit4 只在“伤害路径移除”时生效；`RemoveArmor` / `TrySteal` / `SetArmorHealth` 内部使用 `flags = 0`，不受 bit4 影响（`SetArmorHealth` 归零仍会播特效）。`Replaced` 与 `Killed` 本就不播特效。
- bit0 不影响 MOD Hand 的 `OnBreak` 等后续事件——它只是直接跳过 Hand 层；若原版/其他伤害随后打到 Head 并破甲，仍按正常流程派发事件（只是该次伤害的 `DamageFlags` 会带着 bit0 出现在 `ArmorAbsorbed.DamageFlags` 与破甲事件所携带的上下文里，`ModArmorBrokenEventArgs` 本身不暴露 flags）。
- `ModArmorBrokenEventArgs` 不带 `DamageFlags`；若需要知道是不是 bit4 抑制了特效，只能在 `ArmorBroken` 之前自己记录或从 `ArmorAbsorbed.DamageFlags` 获取。

### 6.3 结算示例

官方示例的配置：Hand「铁皮圆盾」80 HP，两档 `1.0 / 0.5`（`< 40` 进 1 档）；Head「铁卫头盔」120 HP，三档 `1.0 / 0.6 / 0.25`（`< 72` 进 1 档、`< 30` 进 2 档）。对同一只僵尸连续 6 次各 45 点普通伤害（`DamageFlags = 0`，例如示例菜单里对 `ModZombieView` 调用的 `view.Damage(45)`，`num > 0` 且原版盾/盔为 `NONE`）：

| 第几次 | Hand 吸收 / 结果 | Head 吸收 / 结果 | 本体承受 | 关键事件 |
| --- | --- | --- | --- | --- |
| 初始 | 80 HP · 档 0 | 120 HP · 档 0 | — | — |
| 1（45） | 吸收 45 → 35 HP · 档 0→1（35 < 40） | 未触及，120 HP · 档 0 | 0 | `ArmorAbsorbed(Hand, 45/0)` → `OnStateChange(0→1)` → `ArmorStateChanged` |
| 2（45） | 吸收 35 → 0 HP 破甲（`Depleted`），溢出 10 | 吸收 10 → 110 HP · 档 0 | 0 | `ArmorAbsorbed(Hand, 35/10)` → `OnBreak(Depleted)` → `ArmorBroken`；随后 Head 的 `ArmorAbsorbed(10/0)`（无降档） |
| 3（45） | 已无 | 吸收 45 → 65 HP · 档 0→1（65 < 72） | 0 | `ArmorAbsorbed(Head, 45/0)` → 降档事件 |
| 4（45） | 已无 | 吸收 45 → 20 HP · 档 1→2（20 < 30） | 0 | `ArmorAbsorbed(Head, 45/0)` → 降档事件 |
| 5（45） | 已无 | 吸收 20 → 0 HP 破甲（`Depleted`），溢出 25 | 25 | `ArmorAbsorbed(Head, 20/25)` → `OnBreak(Depleted)` → `ArmorBroken` → `TakeBodyDamage(25)` |
| 6（45） | 已无 | 已无 | 45 | 老防具不再有任何 `Armor*` 事件 |

合计：Hand 吸收 80、Head 吸收 120，共 200；本体承受 70（25 + 45）。第 2 击与第 5 击的破甲都是吸收把 HP 打到 0，**不会**再发 `ArmorStateChanged`。实际伤害若被其他来源（植物、事件、原版护具等）干扰，数值会不同，观察时请以示例日志为准。

若用带 bit0 的伤害：Hand 会被跳过，Head 仍照常吸收；若用带 bit4 的伤害打出破甲：只少了破粒子/音效，`ArmorAbsorbed`、`OnBreak`、`ArmorBroken` 与 HP 变化照旧。

## 7. 自动挂载与变形

在 `ModZombieArchetypeDefinition` 上声明两个字段即可让原型自带防具：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `ArmorHeadId` | `string` | 头部防具 Id。写本地 Id（按原型 `OwnerId` 自动补全为 `owner:local`）或完整 `owner:id`；空/空白 = 不自动装。 |
| `ArmorHandId` | `string` | 手持防具 Id；规则同上。 |

`ModContentRegistry.ApplyZombieArchetype(object theZombie, int theArchetypeId)`（`public`，返回 `bool`）在设置原型数值/生命/速度等之后、调用原型 `Behaviour.OnSpawn` 之前执行：

```csharp
if (!string.IsNullOrWhiteSpace(def.ArmorHeadId) && zombie.mModArmorHead == null)
    ModArmorApi.EquipToSlot(zombie, ModArmorSlot.Head, QualifyOwnedId(def.OwnerId, def.ArmorHeadId));
// Hand 同理，条件为 mModArmorHand == null
```

即：

- **只补空槽**：槽内已有实例（无论是之前装备的、读档恢复的、还是已注销的孤儿）时不会替换；新原型声明的 `ArmorHeadId/ArmorHandId` 对已占用的槽不生效。
- 顺序固定：先 Head、后 Hand；两个槽各自独立；某槽失败（Id 不存在/未激活/槽不匹配/僵尸已死等）只由 `ModArmorApi` 记 `[Armor]` 日志并返回 `false`，不会抛异常，也不影响另一槽、原型数值设置或本次刷出。
- 本地 Id 用**原型定义的 owner**补全（不是调用时的上下文）：`QualifyOwnedId(owner, id)` 在 `id` 为空时返回空；含 `:` 时原样使用；否则返回 `owner + ":" + id`。
- 自动挂装走完整的 `EquipToSlot` 流程：会触发 `OnEquip` → `ArmorEquipped`、应用视觉；因为原型 `OnSpawn` 在其后调用，`OnSpawn` 里可以读到刚装好的两件防具。
- 触发自动挂载的入口：`ModContentRegistry.SpawnZombie(board, row, archetypeId)`、`SpawnZombieAt(board, row, pixelX, archetypeId)`、`TransformZombie(zombie, archetypeId, ...)`，以及直接调用 `ApplyZombieArchetype`。**读档恢复不走自动挂载**：`LoadingComplete` 不挂甲，读档只按存档恢复（见 §10）。
- `SpawnZombie` / `SpawnZombieAt` 失败返回 `null`；成功返回 `object`（实际为 `Zombie`）。

变形：`ModContentRegistry.TransformZombie` 的签名与防具语义：

```csharp
public static bool TransformZombie(object theZombie, int theArchetypeId,
    bool preserveHealthPercent = true, bool clearStatuses = false);
```

- `zombie == null`、已死亡、当前原型已等于目标原型或目标定义无效时返回 `false`。
- 变形**不触碰** `mModArmorHead / mModArmorHand`：已有的防具实例、当前 HP、当前档位原样保留。**即使新原型声明了不同的 `ArmorHeadId / ArmorHandId`，已占用的槽也不会被替换**；新原型只会给空槽补装（随后调用 `ApplyZombieArchetype`，其 `== null` 条件保证不覆盖）。因此“换原型的防具”需要显式处理：
  - 先 `ModArmorApi.RemoveArmor(zombie, slot, ModArmorRemoveReason.Scripted)`，再 `TransformZombie`（空槽会被新原型的 `Armor*Id` 自动补上）；或
  - 变形前后直接 `ModArmorApi.EquipToSlot(zombie, slot, newFullId)`（同槽替换会以 `Replaced` 卸旧件）。
- 新原型没有声明某个槽的防具时，已有的那槽防具仍然保留。
- 直接调用 `ApplyZombieArchetype(zombie, archetypeId)` 也遵循同样规则：只补空槽，不动已有实例。

## 8. 死亡、磁铁偷取与偷窃规则

**死亡清理**

- 在僵尸死亡清理路径（`Zombie.DieNoLoot` 内调用 `ModArmorApi.ReleaseOnZombieDeath(this)`）会依次处理 Head、Hand 两槽；对每个非空槽执行与 `RemoveArmor(..., Killed)` 相同的内部移除：`OnBreak(Killed)` → `ArmorBroken(Killed)`，**不播破粒子/音效**、**不调用 `OnSteal`**，`ArmorBroken.Reason = Killed`、`HealthBefore = HealthAfter = 死亡时剩余 HP`。
- 若致死伤害已经把某槽打空（`Depleted`），槽内已无实例，死亡清理不会再为该槽发 `Killed`。
- 死亡清理后 `HasArmor` / `GetArmor` 对两槽均为 `false` / `null`。对象池 `Reset` 的兜底清理（`ReleaseOrphanedReferencesOnReset`）**静默**释放实例引用：不发事件、不播特效、不调用回调。
- 僵尸死亡后，所有 `Equip*` / `SetArmorHealth` / `RemoveArmor` / `TrySteal` 都会因 `dead-zombie` 返回 `false`；`HasArmor` 等查询返回 `false` / `null` / `-1`。

**磁铁与 `TrySteal` / `Stealable` 的关系**

- 磁铁（`Plant.cs`）在筛选可偷目标时，把 `IsStealable(zombie, Head) || IsStealable(zombie, Hand)` 作为“这只僵尸有可偷 MOD 防具”的条件之一；因此 `Stealable = true` 且目标有效的防具会让原本没有可偷物品的僵尸成为磁铁目标。
- 磁铁实际出手时，在**所有原版偷取分支之后**按如下分支处理：

  ```csharp
  else if (ModArmorApi.TrySteal(theZombie, ModArmorSlot.Head)
        || ModArmorApi.TrySteal(theZombie, ModArmorSlot.Hand))
  {
      // v1: MOD 防具磁铁偷取不生成独立飞行物/物品；只完成移除、事件与音效
  }
  ```

- 具体规则：
  - **优先原版**：若僵尸同时有原版可偷装备与可偷 MOD 防具，走原版分支，MOD 防具不动。
  - **原版分支的适用前提**：跳跳僵尸（`ZOMBIE_POGO`）与矿工僵尸（`ZOMBIE_DIGGER`）的原版偷取分支现在额外要求 `theZombie.mHasObject == true`（身上确实带着原版可偷物件）；只带可偷 MOD 防具、没有原版物件的这两类僵尸不会误走原版分支（不会触发 `PogoBreak` / `DiggerLoseAxe`），会落到 MOD 防具分支。目标筛选一侧同样用 `hasStealableModArmor` 放行这类目标；其它筛选条件（未魅惑、有头、正常高度、非出土阶段、未死亡、在屏幕范围与同行 ±2 行内等）仍照常适用。
  - **一次一件**：Head 可偷则先偷 Head；否则尝试 Hand；短路后不会再处理另一槽。
  - **不生成独立飞行物**：这个分支是空的——不创建磁铁飞行物/掉落物，不设置 `freeMagnetItem` 的类型、坐标或图像，也没有“飞到磁铁/植物”的过程。实际可见效果只有：防具从僵尸槽中移除（`OnSteal` → `OnBreak(Stolen)` → `ArmorBroken(Stolen)`，并处理破甲粒子/音效——纯数值示例无这两项资源，所以看不到特效）。
  - 偷取移除本身**不扣僵尸 HP**（不是伤害）。
  - 可被偷的判定是 `TrySteal` 内检查 `Stealable`；`RemoveArmor(..., Stolen)` 不检查。`IsStealable` 对读档时定义未注册的孤儿返回 `false`（`Definition == null`）；运行中被注销但保留旧定义引用的实例仍可能返回 `true` 并可被 `TrySteal` 偷走，但不会触发 `OnSteal` / `OnBreak`（见 §9）。
  - `TrySteal` 是公开 API，任意代码可直接调用，不要求场上有磁铁，也不会产生任何实体。

## 9. 热重载、卸载与孤儿实例

**卸载/热重载做了什么**

- 热重载旧版本卸载时，加载器在旧 MOD 的上下文里先调用旧程序集的 `OnModUnloading`，随后按 owner 清理内容：`ModContentRegistry.UnregisterByOwner`（连带注销该 owner 的僵尸原型）、`ModArmorRegistry.RemoveArmorsByOwner(oldOwnerId)`（把旧版注册的所有防具定义置 `IsActive = false` 并从注册表移除）。统一卸载路径同样调用 `RemoveArmorsByOwner`。
- 旧程序集的事件处理器会被移除：`ModEvents.RemoveHandlersFromAssembly(old.Assembly)`、`ModArmorEvents.RemoveHandlersFromAssembly(old.Assembly)` 等。仍建议在 `OnModUnloading` 中对自己的事件 `-=`；新版本加载后必须在 `OnModLoaded` 里重新 `+=`（旧订阅不会自动恢复）。
- **注销定义不等于摘掉场上实例**：已经在僵尸身上的防具实例全部保留，`Health`、`ArmorId`（旧命名空间 Id）与旧定义引用不变。`HasArmor` / `GetArmorHealth` / `GetArmor` 仍可查到；`ApplySplit` 仍会吸收伤害；存档仍会保存它们（`TryGetSavedArmor` 只要求实例存在且 `Health > 0`）。
- **旧定义的存活范围**：注册表不保留已注销的旧定义（没有退役定义表）；旧定义只被仍引用它的场上实例（`inst.Definition`）、旧程序集的事件处理器或你自己的引用持有。因此只要孤儿实例还在，旧定义 / 旧 `Behaviour` 就仍存活；重绑（`RehydrateForDefinition` 把 `inst.Definition` 改指新对象）或实例被移除/死亡/Reset 后，引擎不再引用旧定义，可随旧 `AssemblyLoadContext` 回收——这也是热重载不让旧 `Behaviour` 被静态表钉住的原因。
- 旧版 `Behaviour` 对象仍挂在旧定义上（只要旧定义还被孤儿实例引用），但定义 `IsActive == false` 后其 `OnEquip` / `OnStateChange` / `OnSteal` / `OnBreak` **不再被调用**；`ArmorBroken` 事件仍会派发（`ArmorAbsorbed` / `ArmorStateChanged` 也仍按实例状态派发），`ArmorId` 仍为实例的旧 Id。若旧程序集的事件处理器已被移除，旧版自己收不到；新版本订阅了的话会收到这些孤儿实例的事件（新版本应能容忍不认识的 `ArmorId`）。
- 定义非活跃时，`AdvanceState` 仍会更新 `StateIndex` 并派发 `ArmorStateChanged`，但**不会**换图（`ApplyStateImage` 仅在定义活跃时调用），也不再调用 `OnStateChange`；`ApplyEquipVisual` / `ApplyStateImage` 都不会因孤儿而重跑。因此运行中注销的旧实例：视觉保持注销前的样子，档位数值仍会随伤害前进、`ArmorStateChanged` 仍会发给订阅者。
- 孤儿实例的 `GetArmor` 分两种（关键区别在 `Definition` 引用）：
  - **运行中注销**（`UnregisterArmor` / `RemoveArmorsByOwner`，实例仍保留旧定义对象引用，`Definition != null` 但 `IsActive == false`）：`Name` 仍为旧定义 `Name`、`Slot` 仍为旧定义 `Slot`、`Stealable` 仍按旧定义值（所以 `TrySteal` 仍可能成功，见 §4.4/§8）。
  - **读档时定义尚未注册**（`Definition == null`）：`Name = ArmorId`、`Slot = 请求槽`、`Stealable = false`、`StateIndex = 0`，无法 `TrySteal`。

**重新注册与恢复**

- 新版本（或当前版本重新调用）`RegisterArmor` 同一个 owner + local Id 时：注册表用本次传入的新 `ModArmorDefinition` **替换**旧定义对象（旧对象 `IsActive = false`、不再被注册表保留），然后 `RehydrateForDefinition` 遍历运行时实例，**按实例的 `ArmorId`（忽略大小写）**匹配并重绑——不依赖 `inst.Definition`，所以运行中注销后保留旧引用的孤儿与读档时 `Definition == null` 的孤儿都会被重绑：
  - 槽不匹配（当前定义的 `Slot` 与实例所在槽不同）→ 记日志 `rehydrate skipped armor='<id>' reason=slot-mismatch:stored=<槽>,def=<槽>` 并跳过该实例（不重绑，实例留在原槽继续做孤儿）；不匹配时不会清掉实例。
  - 实例的 `Owner` 为空，或该实例已不在 `Owner` 的对应槽里（已被移除/替换）→ 取消对该实例的跟踪（`UntrackInstance`），之后不再参与任何重绑。
  - 匹配：重建视觉（先 `ClearArmorVisual`，再 `ApplyEquipVisual` 按当前档位重设轨道组/图覆盖）；`Definition` 指向新定义对象、`ArmorId = 新定义的 NamespacedId`、`MaxHealth = 新 Health`；当前 `Health` 夹到 `[1, 新 Health]`；`StateIndex` 按新定义与新 HP 重算。
  - **不触发** `OnEquip` / `ArmorEquipped` / `OnStateChange` / `ArmorStateChanged`；若 HP 被新上限夹小或档位重算改变，也不会补发降档事件。
- 因此“热重载保留实例 → 新版本重注册同 Id”是可行的恢复路径：旧实例继续带着旧 HP（夹到新上限）回到活跃定义上，后续伤害/事件重新走新 Behaviour。若新版本改了 `Slot`，旧实例不会被重绑（保留在旧槽成为孤儿/被跳过）。
- 若新版本**不再注册**该 Id：实例继续作为孤儿存在（是否保留取决于新版本设计）；`HasArmor` 仍为真、仍吸收、仍存档；`GetArmor` 的 `Name`/`Slot`/`Stealable` 按上面的两种孤儿区别取值；Behaviour 不再调用；`ArmorBroken` 仍发。对运行中注销的实例，`StateIndex` 仍会前进并派发 `ArmorStateChanged`，只是不换图、不回调；对读档未知的实例（`Definition == null`）档位恒为 0，因此不会有状态变化事件。彻底移除请用 `ModArmorApi.RemoveArmor(zombie, slot, ModArmorRemoveReason.Scripted)`（会触发 `OnBreak(Scripted)`（若定义活跃）与 `ArmorBroken(Scripted)`，并在资源可用时播特效）或等待死亡 `Killed`。
- **返回值**：`RegisterArmor` 返回的就是本次传入的 `theDef` 本身（已写入 `OwnerId`、`Id`、`NamespacedId` 并置 `IsActive = true`）；旧定义对象不会被复用，后续请只使用该返回值（及其 `NamespacedId`）。

## 10. 存档与读档

### 10.1 自动保存格式（v3 防具尾）

防具存档**全自动**，不需要也不存在注册 Save 回调：

- 保存由 `Board` 的原版存盘路径在写入原版校验数 `0x309` 之后调用 `ModSavePersistence.WriteSection(board, this)` 完成。MOD 段 payload 的顺序为：Board 条目 → 实体条目 → `sys` 条目 → 内容条目（v2+）→ **防具条目（v3 新增，位于段尾）**。
- 读档由 `Board` 在读档流程中调用 `ModSavePersistence.ReadSection` → 重映射/实体 `LoadingComplete()` → `ApplyLoaded`（先 board/entity/sys/content，最后恢复防具）→ 修正 `nextId` → 触发 `ModEvents.LevelLoaded`。**`LevelLoaded` 触发时防具已恢复完毕**，处理器里可立即查询 `GetArmor*`；但恢复本身不发任何防具事件/Behaviour 回调。
- 只保存“有运行时实例且 `Health > 0` 且 `ArmorId` 非空”的槽；每只至少有一件可保存防具的僵尸写一条记录。没有防具的僵尸不占记录。
- 每条记录的字段顺序（与设计文档 §4.7 的字段名一致，但载体不是 `@engine` sys，见 §10.3）：

| 顺序 | 字段 | 类型 | 说明 |
| --- | --- | --- | --- |
| 1 | `entityId` | `int` | 僵尸的持久化实体 Id |
| 2 | `headId` | `string` | Head 槽防具的命名空间 Id（UTF-8，长度前缀）；空串表示该槽无防具 |
| 3 | `headHealth` | `int` | Head 当前 HP |
| 4 | `handId` | `string` | Hand 槽防具的命名空间 Id；空串表示无 |
| 5 | `handHealth` | `int` | Hand 当前 HP |

- 段头仍是既有格式（magic、版本、payload 长度）；`SectionVersion = 3`。当前 `sys` 段与内容段的旧版本号常量保持不变（`ContentSectionVersion = 2`、`LegacySectionVersion = 1`）。
- 失败处理（都不影响原版存档）：
  - 单条防具记录若会使 MOD 段超过上限（`MaxSectionPayloadBytes`，即 MOD 段总大小上限 1 MB 减段头），该条被跳过并记日志 `保存时跳过防具条目: zombie entity=<id> reason=MOD段总大小超过1MB`，其余条目继续；
  - 整个 MOD 段超过 1 MB → 记 `MOD 数据段超过 1MB 上限，已跳过写入，原版存档照常保存`，不写 MOD 段；
  - 写入异常 → 记 `写入 MOD 数据段异常（已忽略，原版存档继续）: ...`。
- 版本兼容：读档接受版本 1 / 2 / 3。**v2 旧档没有防具尾，可正常读取**（读后场上没有 MOD 防具，原本由原型自动挂装的角色读档后也不会自动补甲，除非后续重新刷出/变形/手动装备）；v3 才解析防具尾。版本不识别的段会记日志并按长度整段跳过；解析异常整段丢弃，原版存档继续读取。

### 10.2 读档恢复规则

`ApplyLoaded` 的防具恢复循环对每条记录：按 `entityId` 找实体（找不到 → 日志 `还原防具失败：找不到实体 entityId=...（已跳过）`）；不是 `Zombie` → 日志 `还原防具失败：实体不是 Zombie entityId=...（已跳过）`；成功则调用 `ModArmorApi.RestoreSavedSlots(zombie, headId, headHealth, handId, handHealth)` 恢复两槽；单条异常记 `还原防具异常（已跳过该僵尸）: entityId=... error=...` 并继续。

每个槽（先 Head 后 Hand）的恢复规则：

| 存档情况 | 读档结果 |
| --- | --- |
| `savedId` 为空 | 该槽不装（跳过）。 |
| `savedHealth <= 0` | 跳过该槽，日志 `restore ... reason=invalid-health:<n>`。 |
| Id 能解析到**活跃定义**，但定义的 `Slot` 与存档槽不符 | 跳过该槽，日志 `restore ... reason=slot-mismatch:def=<Slot>`。 |
| Id 能解析到活跃定义，槽匹配 | 用定义恢复：`Definition = def`、`ArmorId = def.NamespacedId`、`MaxHealth = def.Health`、`Health = clamp(savedHealth, 1, def.Health)`、`StateIndex = CalculateStateIndex(def, Health, MaxHealth)`；应用当前档位视觉（不会触发事件/回调）。 |
| Id 未注册 / 非活跃（例如对应 MOD 未加载、定义改了 Id） | 保留为**孤儿**：`Definition = null`、`ArmorId = 保存的 Id`、`MaxHealth = max(1, savedHealth)`、`Health = savedHealth`、`StateIndex = 0`；不设视觉；日志 `restore orphan armor='<id>' slot=<Slot> health=<health> (definition not registered)`。实例仍可吸收伤害、仍会被再次保存。 |

- 恢复前先静默清空两槽旧实例（`ReleaseOrphanedReferencesOnReset`），不派发事件/特效；恢复过程**不触发** `ArmorEquipped` / `ArmorStateChanged` / `ArmorBroken`，也**不调用** `OnEquip` / `OnStateChange` 等 Behaviour 回调。
- 读档**不会**调用原型的 `ApplyZombieArchetype` 自动挂装；不会出现“读档先自动装一次、再被存档覆盖”的装备事件。因此 v2 旧档或存档时无甲的僵尸，读档后不会凭 `ArmorHeadId/ArmorHandId` 自动获得防具。
- 孤儿在之后注册同 Id 定义时会通过 `RegisterArmor` → `RehydrateForDefinition` 恢复绑定：按新定义更新 `MaxHealth`、把 HP 夹到 `[1, 新 Health]`、重算 `StateIndex`、重建视觉，不重发 `OnEquip`（见 §9）。若新定义的 `Slot` 与孤儿所在槽不符，则不会被重绑。
- 恢复时若定义 `Health` 比存档 `savedHealth` 小，HP 被夹到新上限；若档位因此或按新阈值改变，`StateIndex` 直接重算，不补发 `ArmorStateChanged`。
- 存档记录只含 `entityId / headId / headHealth / handId / handHealth`，不含 `MaxHealth`、档位或视觉；这些在恢复时按当前注册的定义重算。
- `ModSaveApi` 的自定义数据段与防具尾无关；不要试图用 `ModSaveApi` 手动保存防具（也不会被防具读档逻辑读取）。

### 10.3 与设计文档 §4.7 的差异

设计文档 §4.7 原计划把防具状态放进 `@engine` 的 `sys` 字段（通过 `fieldIndex` 区分）。**实际实现没有采用 `@engine` sys 字段**，原因与真实做法如下：

- 现有 `sys` 段是既有的 `(entityId, fieldIndex, value:int)` 三元组，仅用于承载实体上的 `int` 字段：Zombie 的 4 个 `mMod*` 字段（`fieldIndex` 0..3：`mModZombieDefId` / `mModShootInterval` / `mModShootCounter` / `mModProjectileType`）与 Plant 的 4 个（`fieldIndex` 4..7）。它是 `int` 值，且只有 3 个 `int` 的载荷空间，放不下防具需要的稳定字符串 Id（两槽 Id + 两槽 HP 更不可能）。
- 实际实现改为在 MOD 存档段版本 **v3** 的末尾追加**专用防具尾**：`armorCount` + 每只有防具的僵尸一条 `(entityId, headId, headHealth, handId, handHealth)`（见 §10.1）。字符串 Id 为带长度前缀的 UTF-8。
- 因此**没有** `@engine` sys 字段、没有 `fieldIndex` 约定、也不需要 MOD 注册任何 Save 回调；保存/读档全自动。v2 及更早的存档仍可读（v2 无防具尾，读后无 MOD 防具）；v3 存档由旧版引擎读取时若旧版不识别 v3 会按版本规则整段跳过（这是旧版行为，不是本实现可控制的）。
- 设计文档若描述 `@engine` sys 的字段编号或读取方式，以本节与 §10.1 的实际实现为准。

## 11. v1 限制与已知实现缺口

以下均为核对当前源码后确认的边界；其中若干项与设计文档的预期不同，已在条目中标注「与设计差异」或「实现细节」。

**能力边界（v1 未实现或有意不做）**

1. **磁铁偷取不生成独立飞行物/掉落物**（与设计预期一致，v1 限制）：`Plant.cs` 的磁铁分支只调用 `TrySteal(Head) || TrySteal(Hand)`，分支体为空；不创建 `freeMagnetItem`、不设坐标/图像、无飞行动画（原版 `freeMagnetItem` 相关偏移计算有 `if (freeMagnetItem != null)` 保护）。只有移除、事件与（若配置的）破甲音效；纯数值防具看不到任何“被偷走”的视觉。跳跳僵尸/矿工僵尸的原版偷取分支已加 `mHasObject` 前提，只带 MOD 防具时不会误走原版分支（见 §8）。
2. **破粒子/破音效是“注册 Id 资源”，不是自动贴图或自动音效**：`BreakParticleId` 需先用 `ModParticleRegistry.RegisterParticle` 注册配方、`BreakSoundId` 需先用 `ModSoundRegistry.RegisterSound` 注册音效（见 [ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)）；不配置或注册失败只记日志，不影响破甲。粒子只传位置与层 0；位置默认取僵尸 `mPosX/mPosY`，若 `Visual.TrackName` 有效则优先取该轨道位置。不会依据 `Visual.ImageId` 自动生成粒子/音效。
3. **没有新的公开动画门面**：`Visual` 只复用现有重动画能力（`AssignRenderGroupToTrack` / `AssignRenderGroupToPrefix` / `SetImageOverride`），不提供“给防具播放一段独立重动画/切换动画状态”的 API，也不创建新轨道或独立骨架；只作用于僵尸身体重动画的既有轨道。轨道名必须真实存在，否则只记日志（`track-missing` / `track-prefix-missing` / `underlying-track-missing`），装备仍成功但无视觉变化。一个 `Visual` 只能指定一个 `TrackName` 做换图、一个 `TrackPrefix` 改组、一个 `UnderlyingTrackName` 隐藏。
4. **视觉是“尽力而为”，失败不阻断装备与伤害**：`Visual` 只作用于僵尸身体重动画的既有轨道，不替换/追加重动画定义，也不创建新轨道或独立骨架。目标没有重动画、轨道不存在、美术解析失败都只记 `visual ...` 日志，装备照常成功、伤害照常结算（视觉与换图失败直接 return）。`UnderlyingTrackName` 为空且 `HideUnderlyingOnEquip = true` 时只记 `underlying-track-missing`，不会隐藏任何东西，也不会自动猜测底层轨道名。
5. **不拦截直接调用原版伤害方法的旧代码**：只有走 `Zombie.TakeDamage` 的伤害才会经过 `ApplySplit`。直接调用 `TakeHelmDamage` / `TakeShieldDamage` / `TakeBodyDamage` / `TakeFlyingDamage`（或绕过 `TakeDamage` 的旧路径）不会结算 MOD 防具。示例菜单用的是 `ModZombieView` 的实例方法 `view.Damage(45)`（内部经 `ModZombieDamageApi.Damage` 走 `Zombie.TakeDamage`），所以能看到吸收/降档/破甲。
6. **与原版护具混用时按“顺延余额”结算，bit1 是例外**（实现细节）：`Zombie.TakeDamage` 已把 `num`（上一层余量）传给 `TakeShieldDamage` 与 `TakeHelmDamage`，因此 `flying → 原版盾 → MOD Hand → 原版盔 → MOD Head → body` 逐层扣剩余伤害，合计吸收/承受不超过请求值；这意味着本实现**改动**了原版盾/盔调用点的传参（原来传原始 `theDamage`），依赖旧行为的 MOD 需注意。唯一例外是 `DAMAGE_HITS_SHIELD_AND_BODY`（bit1）：原版盾结算后 `num` 被重置为当前 `theDamage`，后续 MOD Hand / 原版盔 / MOD Head / 本体再次面对全额。这是原版标志位的语义，MOD 防具本身不读 bit1；不想要该效果时不要传 bit1。
7. **bit0 也跳过 MOD Hand，但不跳过 MOD Head；bit4 只抑制特效**（实现语义，需按此设计）：`DAMAGE_BYPASSES_SHIELD` 同时使 Hand 层不吸收，而 Head 仍吸收；`DAMAGE_DOESNT_LEAVE_BODY` 只抑制破粒子/音效，不抑制吸收、扣血、`OnBreak`、`ArmorBroken`。`RemoveArmor` / `TrySteal` / `SetArmorHealth` 内部 `flags = 0`，不受 bit4 影响。
8. **`SetArmorHealth` 不是伤害，归零破甲带重入复查**：不派发 `ArmorAbsorbed`；归零时先按 HP=0 推进档位（档位变化则先发 `OnStateChange` / `ArmorStateChanged`），随后只有在回调结束后槽内仍是该实例且 `inst.Health <= 0` 时才走 `Depleted`（播破粒子/音效，再 `OnBreak(Depleted)` → `ArmorBroken(Depleted)`）。若状态回调里把该实例治疗回正数，则不会误破甲、实例保留（重入细节见 §4.3 / §5.5）。吸收路径把 HP 打到 0 时则**不会**发 `ArmorStateChanged`（直接破甲），破甲回调里的 `StateIndex` 仍是上一档；若 `ArmorAbsorbed` 处理器把 HP 治疗回正数，则 `ApplySplit` 复查后不破甲并按当前 HP 继续 `AdvanceState`。
9. **`RemoveArmor(..., Stolen)` 不检查 `Stealable`**：脚本可强制以“偷取”原因移除不可偷的防具；只有 `TrySteal`（以及磁铁经由它）检查 `Stealable`。请只在确属偷窃语义时使用 `Stolen`。
10. **没有跨 MOD 权限校验**：任何 MOD 用命名空间 Id 都能装备/移除/偷取任意僵尸上的任意已注册防具，也能读取所有防具状态；`owner` 不构成访问控制（§4.5）。
11. **没有 `MaxHealth` 修改 API**：`SetArmorHealth` 只能把当前 HP 夹在现有 `MaxHealth` 内；要改上限需修改定义后重新注册（热重载重绑时会把实例 `MaxHealth` 更新为新定义 `Health`）或移除后重装。
12. **Behaviour 对象共享**：一个定义只有一个 `Behaviour` 实例，被所有装备该定义的僵尸共享（§5.3）；没有按僵尸实例化 Behaviour 的工厂。需要每只僵尸独立数据时请以 `Zombie` 为键自行存储。
13. **读档/重绑/对象池 Reset 不发事件、不调用 Behaviour**：依赖这些回调做初始化/清理的逻辑不会在恢复路径执行；`OnEquip` 不会因读档或热重载重绑而重放。读档也不走原型自动挂装（§10.2）。
14. **孤儿实例的读写行为不一致**（实现细节）：读档时定义未注册的孤儿 `Definition == null` → `IsStealable` 为 `false`、无法 `TrySteal`、`GetArmor` 的 `Name = ArmorId`、`Slot = 请求槽`、`Stealable = false`；运行中注销的旧实例 `Definition` 仍指向旧定义对象（非 null；注册表已不保留它，仅由实例引用而存活）→ `GetArmor` 仍显示旧 `Name/Slot/Stealable`，`TrySteal` 在旧定义 `Stealable = true` 时仍可能成功（但跳过 `OnSteal/OnBreak`，只发 `ArmorBroken(Stolen)`）。孤儿在重新注册同 Id 前不换档图、不触发 Behaviour；但仍会吸收、仍会存档、`ArmorBroken` 仍发。运行中注销的旧实例 `StateIndex` 仍会随伤害推进并派发 `ArmorStateChanged`（只是不换图、不回调）；`Definition == null` 的读档孤儿档位恒为 0，通常不会有状态变化事件。
15. **重注册是“替换定义对象”，不是复用旧对象**：`RegisterArmor` 同 Id 重注册时，注册表以本次传入的 `theDef` 替换旧定义（旧对象 `IsActive = false`、不再被注册表保留；若仍被未重绑的孤儿实例引用则继续存活），返回值就是传入的 `theDef` 本身。旧定义（含旧 `Behaviour`）不会被注册表静态持有，重绑或实例移除后即可随旧程序集回收；`RehydrateForDefinition` 按实例 `ArmorId` 重绑，不再依赖旧定义对象。若新版本改变了 `Slot`，孤儿实例不会被重绑（日志 `rehydrate skipped ... slot-mismatch`）。
16. **`BreakParticleId` / `BreakSoundId` 本地 Id 的上下文风险**（实现细节/已知缺口）：`ModParticleApi.SpawnParticle` / `ModAudioApi.Play` 对本地 Id 按调用时的 `ModContext.CurrentOwnerId` 解析，而破甲通常发生在伤害/事件/死亡/磁铁路径，未必有 MOD 上下文；写本地 Id 可能解析为 `unknown:<id>` 并记 `particle-not-found`。**请写完整 `owner:id`**。相比之下 `States[i].ImageId` 按防具 owner 解析，本地美术 Id 可用（§3.3）。
17. **存档载体与设计 §4.7 不同**：未使用 `@engine` sys，实际为 v3 专用防具尾；全自动、无 Save 回调；v2 旧档可读但读后无防具；MOD 段超过 1 MB 时该条或整段被跳过并记日志（均不影响原版存档）。详情见 §10。
18. **格式与版本只在当前实现**：v3 防具尾是当前引擎内部格式；外部 MOD 不应自行解析/拼装 MOD 存档段，也不要依赖其字节布局做跨版本兼容逻辑；请继续只通过引擎的存档流程自动保存。
19. **构建与验证状态**：本文只做源码核对，作者未自行执行 build，也未做手工关卡/实机操作。最终集成实测（当前源码，含移除退役定义表、`SetArmorHealth` 归零复查、`Plant` 磁吸 `mHasObject` 门控；主代理执行）：Release 构建 0 errors；从输出目录运行 `dotnet LAWN.dll --mod-verify`，退出码 0、`结果: PASS`、`MOD 防具 API 自检: 通过 (187 passed, 0 failed)`；同一次全量自检实际部署并加载了 `ArmorDemo`（两件防具与原型注册成功、入口执行、热重载卸载清理并重载成功）。`ArmorDemo` 的交互式菜单与手工关卡表现、粒子/音效、磁吸飞行动画等实机表现不在 headless 自检覆盖内，本文作者未手工验证；磁吸 `mHasObject` 门控与分支行为仅经代码审查 + 编译验证，未实机测试。

## 12. 日志与排查

- 引擎把防具相关日志写入游戏的 `mods_log.txt`，格式为 `[Armor] <消息>`（来自 `ModDiagnostics.Log("Armor", ...)`；同一消息会去重、按类别限流，因此重复触发只看到一次）。示例 MOD 自己的观察日志在 `Mods/armor_demo/armor_demo_log.txt`（同时输出到控制台）。
- 常见日志与含义：

| 日志片段 | 含义 / 排查 |
| --- | --- |
| `equip armor='<id>' zombie=<Type|null> slot=<Slot> reason=unregistered` | `Equip` / `EquipToSlot` 的 Id 未注册/非活跃。检查注册是否在 `OnModLoaded`、是否用了别的前缀、是否传了本地 Id 但当前不在 MOD 上下文。 |
| `... reason=slot-mismatch:def=<Slot>` | `EquipToSlot` 指定的槽与定义 `Slot` 不符，或读档/重绑遇到槽不符。 |
| `... reason=slot-not-empty` | 旧件清理回调里又给同槽装了新件，本次装备放弃；回调里装的那件保留。 |
| `... reason=dead-zombie` / `not-a-zombie` / `invalid-slot` | 目标无效/已死/非 `Zombie`/槽非法。 |
| `set-health ... reason=no-armor` / `steal ... reason=no-armor` | 目标槽没有运行时实例（或读档孤儿不可偷）。 |
| `steal ... reason=not-stealable` | `Stealable = false`。 |
| `remove ... reason=invalid-reason:<n>` | `RemoveArmor` 传了未定义的 `ModArmorRemoveReason`。 |
| `break-particle armor='<id>' ... reason=particle-not-found:<resId>` | `BreakParticleId` 没有注册、或本地 Id 在无 MOD 上下文时被解析成 `unknown:<resId>`；改用完整 `owner:id` 并先注册粒子。 |
| `break-particle failed:` / `break-sound failed:` | 播放粒子/音效时抛异常（被捕获），不影响破甲。 |
| `visual armor='<id>' zombie=<Type> slot=<Slot> reason=no-reanimation` | 僵尸没有身体重动画，视觉跳过（装备成功）。 |
| `visual ... reason=track-missing:<t>` / `track-prefix-missing:<p>` / `underlying-track-missing:<t>` | `Visual` 里的轨道名在该僵尸重动画中不存在；对照重动画轨道名修正。 |
| `visual ... reason=art-unresolved:<imageId>` | `States[i].ImageId` 解析不到 MOD 美术或原版图集图像；保留旧图。检查美术是否已注册，或改用本 MOD 美术本地 Id / 正确图像名。 |
| `rehydrate skipped armor='<id>' reason=slot-mismatch:stored=<Slot>,def=<Slot>` | 热重载/重注册时旧实例所在槽与新定义 `Slot` 不符，未重绑。 |
| `event handler failed: <ExType>: <msg>` | 某个事件订阅者抛异常（已隔离，不影响其他人）。 |
| `OnEquip failed: ...` / `OnStateChange failed: ...` / `OnSteal failed: ...` / `OnBreak failed: ...` | Behaviour 回调抛异常（已隔离）。 |
| `restore orphan armor='<id>' slot=<Slot> health=<h> (definition not registered)` | 读档时对应防具 Id 尚未注册/非活跃，按孤儿保留；之后 `RegisterArmor` 同 Id 会重绑。 |
| `restore ... reason=invalid-health:<n>` / `restore ... reason=slot-mismatch:def=<Slot>` | 存档槽 Id 对应 HP ≤ 0，或定义槽与存档槽不符，该槽跳过。 |
| `保存时跳过防具条目: zombie entity=<id> reason=MOD段总大小超过1MB` | 该僵尸的防具记录被跳过（MOD 段超限），其余继续；检查实体/内容数据量。 |
| `还原防具失败：找不到实体 entityId=...` / `还原防具失败：实体不是 Zombie entityId=...` | 存档引用的实体不在本局或不是僵尸（存档/内容不一致）。 |
| `解析 MOD 数据段失败，整段丢弃（原版存档继续读取）: ...` | MOD 存档段损坏，防具及其它 MOD 段一并丢弃，原版存档继续。 |

- 自查顺序建议：确认 `mods_log.txt` 里 `[Armor]` 是否有 `unregistered` / `slot-mismatch`；确认用了 `NamespacedId`（`owner:local`）而不是仅在 `OnModLoaded` 里有效的本地 Id；确认目标僵尸存活且是真实 `Zombie`；确认伤害是走 `TakeDamage`（如 `ModZombieView` 的实例方法 `Damage`）而不是直接调原版 `Take*Damage`；确认 `Visual` 轨道名与僵尸重动画匹配；确认破粒子/音效已注册且 Id 为全名。

## 13. 相关文件与文档

**源码（`DotNETPvZ_Shared/Modding/`）**

- [`ModArmorRegistry.cs`](../DotNETPvZ_Shared/Modding/ModArmorRegistry.cs)：`ModArmorSlot`、`ModArmorRemoveReason`、`ModArmorState`、`ModArmorStateDefaults`、`ModArmorVisual`、`ModArmorContext`、`ModArmorBehaviour`、`ModArmorDefinition`、`ModArmorRegistry`。
- [`ModArmorApi.cs`](../DotNETPvZ_Shared/Modding/ModArmorApi.cs)：`ModArmorInfo`、`ModArmorEvents` 与四个参数类、`ModArmorApi`（装备/查询/改血/移除/偷取/伤害分池/存档接缝/重绑/视觉/特效）。
- [`ModSavePersistence.cs`](../DotNETPvZ_Shared/Modding/ModSavePersistence.cs)：MOD 存档段 v3、防具尾的保存/解析/恢复（自动）。
- [`ModContentRegistry.cs`](../DotNETPvZ_Shared/Modding/ModContentRegistry.cs)：`ApplyZombieArchetype` 的 `ArmorHeadId/ArmorHandId` 自动挂装、`SpawnZombie` / `SpawnZombieAt` / `TransformZombie`、`ArmorHeadId/ArmorHandId` 所在的原型定义。
- [`ModArmorSelfTest.cs`](../DotNETPvZ_Shared/Modding/ModArmorSelfTest.cs)：引擎内自测源码（注册校验、装备/替换/移除/死亡/热重载重绑等；最终集成实测 187 passed / 0 failed，详见 §11 第 19 条；本文作者未另行运行）。
- [`Zombie.cs`](../DotNETPvZ_Shared/Lawn/System/Objects/Zombie/Zombie.cs)：`TakeDamage` 的防具分池调用点、死亡/对象池 Reset 清理、`mModArmorHead/mModArmorHand` 字段。
- [`Plant.cs`](../DotNETPvZ_Shared/Lawn/System/Objects/Plant/Plant.cs)：磁铁目标筛选与 `TrySteal` 分支。
- [`ModHotReloader.cs`](../DotNETPvZ_Shared/Modding/ModHotReloader.cs)、[`ModLoader.cs`](../DotNETPvZ_Shared/Modding/ModLoader.cs)：卸载/热重载时按 owner 注销防具定义、按程序集退订事件。
- [`DamageFlags.cs`](../DotNETPvZ_Shared/Lawn/System/Objects/Damage/DamageFlags.cs)：`DAMAGE_BYPASSES_SHIELD` / `DAMAGE_HITS_SHIELD_AND_BODY` / `DAMAGE_DOESNT_LEAVE_BODY` 等标志位定义。

**示例（`Mods/Samples/ArmorDemo/`）**

- [`README.md`](../Mods/Samples/ArmorDemo/README.md)：游戏内观察步骤、6 次 45 伤害的预期日志顺序、API 清单与排查。
- [`ArmorDemoMod.cs`](../Mods/Samples/ArmorDemo/ArmorDemoMod.cs)、[`DemoArmorBehaviour.cs`](../Mods/Samples/ArmorDemo/DemoArmorBehaviour.cs)、[`ArmorDemoMod.csproj`](../Mods/Samples/ArmorDemo/ArmorDemoMod.csproj)、[`mod.json`](../Mods/Samples/ArmorDemo/mod.json)。

**文档**

- [MOD 系统文档](../Mods/README.md)
- [美术 / 特效 / 音频 API 参考](ART_FX_AUDIO_API.md)（粒子、音效、重动画与图像解析）
- [MOD 自定义数据存档 API（ModSaveApi）](MOD_SAVE_API.md)（与防具存档相互独立）
- [命名空间化内容与附加形态、存档标号映射](NAMESPACED_CONTENT.md)
- 设计文档 `MOD_ARMOR_API_DESIGN.md`（仓库外；§4.7 的 `@engine` sys 方案已被实际实现的 v3 防具尾取代，见 §10.3）
# 原型直接使用原版防具体系（铁门 / 铁桶 / 路障帽）

`ModZombieArchetypeDefinition` 除自定义 `ArmorHeadId / ArmorHandId` 外，新增原版防具字段：

| 字段 | 说明 |
|---|---|
| `OriginalHelmType` | 原版 `HelmType`；铁桶用 `HelmType.HELMTYPE_PAIL`、路障帽用 `HelmType.HELMTYPE_TRAFFIC_CONE`，默认 NONE。 |
| `OriginalHelmHealth` | 原版头盔初始/最大生命；铁桶为 1100，路障帽为 370（可按原型覆盖，如 740）。 |
| `OriginalShieldType` | 原版 `ShieldType`；铁门用 `ShieldType.SHIELDTYPE_DOOR`，默认 NONE。 |
| `OriginalShieldHealth` | 原版护盾初始/最大生命；铁门为 1100。 |

`ApplyZombieArchetype`（刷出/变形）会设置 `mHelmType/mHelmHealth/mHelmMaxHealth/mHasHelm` 和 `mShieldType/mShieldHealth/mShieldMaxHealth/mHasShield`，并调用原版 `AttachShield()` / `ReanimShowPrefix("anim_bucket",0)`（路障帽用 `ReanimShowPrefix("anim_cone",0)` 并隐藏 `anim_hair`），生命变化完全由原版 `Zombie.TakeHelmDamage` / `TakeShieldDamage` 处理：

- 三段损伤：铁门用 `IMAGE_REANIM_ZOMBIE_SCREENDOOR1/2/3`，铁桶用 `IMAGE_REANIM_ZOMBIE_BUCKET1/2/3`，路障帽用 `IMAGE_REANIM_ZOMBIE_CONE1/2/3`，在耐久低于 2/3、1/3 时自动切换；
- 路障帽原型（`OriginalHelmType=HELMTYPE_TRAFFIC_CONE`）在 `ApplyZombieArchetype` 时若原版初始化血量（370）或已受损状态与 `OriginalHelmHealth` 不一致（`mHelmMaxHealth != OriginalHelmHealth`、缺少帽或帽血 `<=0`），会重置 `mHelmType/mHelmHealth/mHelmMaxHealth/mHasHelm` 为原型声明值，因此可在原版路障基底上安全覆盖帽血量（如精英怪 740）；读档恢复、击破阶段贴图与泳池/行走动画切换由 `RestoreNativeArmorAfterLoad` / `ApplyNativeArmorVisuals` / `MaintainNativeArmorVisuals` 统一维护（路障帽层 `anim_cone`、隐藏 `anim_hair`）。
- 原版伤害池顺序：先铁门护盾、再铁桶头盔、再本体；击破时保留溢出伤害并触发原版掉落粒子/音效；铁桶脱落后不再对 MOD 僵尸显示原版僵尸头发；
- 同时声明铁门+铁桶时两者独立结算，总耐久 2200；
- 读档由原版保存的 `mHelmHealth/mHelmMaxHealth/mShieldHealth/mShieldMaxHealth/mHasHelm/mHasShield` 恢复数值，`RestoreNativeArmorAfterLoad` 恢复类型与阶段贴图（已击破的不复活），并清理旧版示例自定义槽防具避免叠加。
- `Zombie.UpdateReanim` 每帧调用 `ModContentRegistry.MaintainNativeArmorVisuals`：进入泳池/离开泳池、行走或游泳动画切换后重新确保原版铁门轨道处于 `RENDER_GROUP_SHIELD`、持门手臂显示（进食时除外）、铁桶层 `anim_bucket` 为0且`anim_hair`隐藏，并按当前耐久重设 `SCREENDOOR1/2/3` 或 `BUCKET1/2/3` 阶段贴图，修复持铁门进入水池时铁门被重置隐藏。
- **泳池动画层：** 原版 `REANIM_ZOMBIE` 的 `anim_swim` 游泳层不包含持门姿态；带仍存活原生铁门（`OriginalShieldType=DOOR`）的 MOD 僵尸在 `StartWalkAnim` 中跳过 `anim_swim`，改用鸭子圈+`anim_walk2/anim_walk`，若已在游泳层则在 `MaintainNativeArmorVisuals` 中立即切回行走层，避免铁门与持门手臂随游泳层一起消失。铁门击破后恢复普通泳池动画。

示例 `plant_zombie_plus` 全部36个精英已改用原版铁门/铁桶防具，不再注册 `armor.hand_door / armor.hand_bucket / armor.hand_door_bucket`；自定义 `ModArmorApi` 保留供其它 MOD 使用。
