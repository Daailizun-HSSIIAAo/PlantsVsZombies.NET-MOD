# AddAll API 介绍

`add_all` 是 PvZ.NET MOD 版的官方公共开发者 API（当前 **v2.2.0**）。它只提供契约、句柄、构建器、委托适配器与薄门面，**不包含任何具体植物、僵尸、子弹、数值或玩法实现**；具体内容由各个 MOD 自己注册，行为工具与数据包加载由可选工具包 `add_all_kit` 提供。

- API 源码：[addAll](../Mods/Official/API/addAll/)
- 工具包：[addAllKit](../Mods/Official/API/addAllKit/)
- 完整示例：[AddAllDemo](../Mods/Samples/AddAllDemo/)、[EliteFormsDemo](../Mods/Samples/EliteFormsDemo/)、[ContentPackDemo](../Mods/Samples/ContentPackDemo/)、[extraLevels](../Mods/Samples/ExtraLevels/)
- MOD 系统与清单说明：[Mods/README.md](../Mods/README.md)

> 范围说明：音频门面、自定义美术/粒子/音效资源注册、MOD 重动画（原生管线与 `art/reanim/*.json` 配方）以及界面 API 均已实现。本文件只保留 add_all 的契约说明；这些横切门面的完整字段、语义、生命周期与示例统一见 [docs/ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)。

---

## 1. 在 MOD 中接入

### 清单依赖

在 MOD 的 `mod.json` 中声明依赖：

```json
{
  "id": "my_mod",
  "name": "我的 MOD",
  "assembly": "MyMod.dll",
  "dependencies": ["add_all"]
}
```

### 引用工程与版本声明

MOD 工程引用 `Mods/Official/API/addAll/addAll.csproj`（`Private=false`，编译期引用即可）。建议在入口文件声明最低 API 版本：

```csharp
using Lawn.Modding;
using PvZ.Modding.AddAll;

[assembly: AddAllRequiresApi(2, 2)]

public static class MyMod
{
    public static void OnModLoaded(ModInfo info)
    {
        if (!AddAll.EnsureApi(2, 2)) return;
        // 在这里注册内容、行为、关卡等
    }
}
```

`[AddAllRequiresApi]` 会在补丁/入口执行前预检；版本不满足时该 MOD 会被加载器拒绝，其它 MOD 不受影响。

需要 `AddAllKit` 日志、配置、行为配方或数据包时，再引用 `Mods/Official/API/addAllKit/AddAllKit.csproj` 并设置 `Private=true`，构建脚本会把 `AddAllKit.dll` 随 MOD 目录一起部署。

---

## 2. 入口总览

| 门面 | 用途 |
|---|---|
| `AddAll.Content` | 注册/查询自定义植物、子弹、僵尸原型、状态与形态 |
| `AddAll.Levels` | 注册自定义关卡、入口、分页与直接启动 |
| `AddAll.Scene` | 查询当前棋子上的植物/僵尸/子弹与基础对局信息 |
| `AddAllApi` | 版本、能力列表、`EnsureApi` |
| `ModEvents` | 全局事件总线（植物、僵尸、子弹、关卡、阳光、输入、绘制、热重载等） |
| `ModZombieDamageApi` / `ModPlantDamageApi` | 统一伤害事件与受控伤害入口 |
| `ModSpawnApi` | 僵尸生成前注入（改类型/行/波次或取消） |
| `ModStatusRegistry` | 状态效果注册、施加、移除与查询 |
| `ModAlmanacRegistry` / `ModEntityAnimationApi` | 图鉴标题/描述与僵尸可见性；新增僵尸/植物自定义主体重动画与附件动画绑定 |
| `ModHooks` / `ModDynamicHooks` | 运行时 Hook 与自动全量 Hook |

所有注册内容都带有调用方 MOD 的 `OwnerId`；同 Owner 重复 Id 覆盖自己的旧注册，跨 Owner 冲突会被拒绝。MOD 卸载/热重载时框架自动清理其事件、内容、菜单、关卡、状态与配置。

---

## 3. 新增内容

### 3.1 流式构建器 + 强类型句柄

```csharp
// 1) 先定义状态（可选）
ModStatusDefinition frost = AddAll.Content.Status("my_mod.frost")
    .Name("霜冻")
    .Duration(120)
    .Speed(0.5f)
    .Chill()
    .Tint(150, 210, 255)
    .Register();

// 2) 子弹：伤害、减速、溅射、穿透、寿命、命中附加状态
ProjectileHandle bolt = AddAll.Content.Projectile("my_mod.bolt")
    .Name("寒星弹")
    .Visual(1)                 // 复用原版子弹视觉编号
    .Damage(24)
    .Chill()
    .Splash(70f, 8)
    .Pierce(1)
    .Lifetime(320)
    .AppliesStatus("my_mod.frost", 120)
    .Register();

// 3) 植物：产阳光 + 周期攻击，可单独或组合使用
PlantHandle flower = AddAll.Content.Plant("my_mod.flower")
    .Name("霜光花")
    .Visual(1)
    .Avatar(0, 150, 210, 255)  // 可选：卡槽头像现场合成规则（基础缓存图种子, r, g, b, flipX, scale）
    .Cost(125)
    .Health(300)
    .Refresh(750)
    .Sun(50, 1800)             // 每 1800 tick 产出 50 阳光
    .Attack(150, 1, bolt)      // 每 150 tick 攻击一次，每次 1 发
    .Register();

// 4) 僵尸原型：基础外观 + 数值缩放 + 周期投掷 + 可选自定义行为
ZombieHandle thrower = AddAll.Content.Zombie("my_mod.thrower")
    .Name("寒霜投手")
    .Base(0)
    .ElitePoints(1)
    .ZombiePoints(2)           // 僵尸点数（普通出怪预算消耗，独立于精英点数）
    .ZombieWeight(1600)        // 注册默认权重（基础：波次选怪默认权重；精英：精英池筛选与系统2权重=权重/精英点数）
    .HealthScale(1.15f)
    .Speed(0.9f)
    .BonusHealth(20)
    .Tint(190, 225, 255)
    .Description("周期性投掷寒星弹的精英僵尸")
    .Throws(bolt, 220)
    .Register();
```

句柄 `PlantHandle` / `ProjectileHandle` / `ZombieHandle` 可安全互引，避免手写数字 Id；也可用字符串内容 Id 互引，注册时解析。

### 3.2 自定义行为

```csharp
ModPlantBehaviour logic = AddAllContentApi.PlantBehaviour(
    onTick: ctx => { /* 每 tick 调用；ctx.Timer / ctx.Timer2 / ctx.Board 等 */ },
    onInitialize: ctx => { },
    onFire: ctx => { },
    onDie: ctx => { },
    onClick: ctx => { });

PlantHandle p = AddAll.Content.Plant("my_mod.behaviour_plant")
    .Name("行为植物").Visual(0).Health(300)
    .Behaviour(logic)
    .Register();
```

`add_all_kit` 提供现成行为配方（`AddAllKit.Behaviors`）：

- `PeriodicFire`：使用 `ctx.Timer` 周期开火，可连发、可限定一行有僵尸时触发
- `SunProducer`：使用 `ctx.Timer2` 产阳光，可与 `PeriodicFire` 通过 `ComposePlant` 组合
- `Summoner`：周期召唤僵尸，支持数量上限
- `DamageCap`：单次受伤封顶
- `Deathrattle`：死亡回调
- `PeriodicProjectile`：周期向指定方向发射子弹
- `Compose` / `ComposePlant`：组合多个植物行为而不抢计时器

### 3.3 形态（Form）

```csharp
// 为新手植物登记多形态；点击时按配置循环，冷却/阳光消耗可调
ModPlantFormDefinition[] forms = FormBuilder.Array(
    AddAll.Content.Form("暖阳").Sun(25, 1000).Tint(255, 220, 120),
    AddAll.Content.Form("连珠").Attack(80, 3, bolt).Tint(255, 160, 60),
    AddAll.Content.Form("霜华").Attack(120, 1, bolt).Tint(150, 210, 255).Switch(300, 50).Avatar(5), // 卡面换用寒冰射手缓存图
    AddAll.Content.Form("磐石").Health(900).Tint(160, 170, 180).Avatar(2, 255, 255, 255, false, 1.6f)); // 卡面用坚果放大
PlantFormApi.Register(p, forms);
```

多形态卡面头像同样走现场合成：形态未写 `.Avatar(...)` 时自动沿用植物规则并套用 `.Tint(...)`；写了则按形态规则（基础缓存图种子、染色、翻转、缩放）合成。完全自定义外观的新植物可用 `.AvatarArt("my_card_art", frame, ...)`（或 `AvatarRule.ArtId` / `ArtFrame`）直接拿自己注册的美术图当卡面；主体用重动画（`.BodyAnimation(...)`）的植物不用写任何规则，卡面会自动用该动画的一帧渲染成头像，也可用 `.AvatarAnimation("my_reanim", "anim_idle", 0.1f)` 指定动画/轨道/时刻。非构建器写法可在 `ModPlantDefinition.AvatarRule` / `ModPlantFormDefinition.AvatarRule` 直接赋值，或给 `DefinePlant` / `DefineForm` 追加可选的 `ModPlantAvatarRule` 参数。规则字段与优先级见 [种子包样式 API](MOD_SEED_PACKET_STYLE_API.md#新增植物与多形态用规则定义头像)。

也支持给**原版植物**登记形态（例如给豌豆射手增加不同子弹/间隔的形态）。可用 `ModContentRegistry.GetFormCount / GetFormNames` 查询，`SetPlantForm` / `ModContentRegistry.SetForm` 直接切换；切换会触发 `OnFormExit → OnFormEnter` 与 `ModEvents.PlantFormChanged`。

### 3.4 僵尸变形与状态

```csharp
// 形态/状态查询
bool hasFrost = ModStatusRegistry.HasStatus(zombie, "my_mod.frost");
ModStatusRegistry.ApplyStatus(zombie, "my_mod.frost", 120, stacks: 1, source: projectile);

// 变形为另一个已注册原型（默认保留当前生命百分比）
ModContentRegistry.TransformZombie(zombie, thrower, preserveHealthPercent: true, clearStatuses: false);
```

状态支持 `Refresh / Extend / Stack` 叠层、速度倍率（加速/减速/眩晕）、周期伤害、冰冻兼容、临时着色；状态是单局临时数据，不写入原版存档。常用状态查询也通过 `ModZombieView` 提供（`ApplyStatus / RemoveStatus / HasStatus / GetStatusStacks / GetStatusRemainingTicks / ClearStatuses`）。

### 3.5 图鉴条目（可选）

自定义植物自动出现在原版植物图鉴。自定义僵尸原型按 `ModZombieArchetypeDefinition.AlmanacVisibility` 决定是否进入僵尸图鉴：

- `ModAlmanacVisibility.Auto`（默认）：**精英原型默认隐藏**（`ElitePoints > 0` 或设置了 `ParentArchetypeId` 的子精英）；普通新僵尸（`ElitePoints = 0` 且无父级）默认显示。
- `ModAlmanacVisibility.Show`：强制显示（精英也可展示）。
- `ModAlmanacVisibility.Hide`：强制隐藏（新僵尸也可不进图鉴）。
- `ShowInSeedPreview`（默认 `true`）：选卡界面僵尸预览的独立开关。普通新僵尸即使在图鉴 `Hide` 也会默认出现在选卡预览；精英默认仅在图鉴可见（`Show`）时出现；设 `false` 可从预览隐藏。AddAll 构建器提供 `.ShowInSeedPreview(bool)`。

```csharp
// 精英默认隐藏；想让它在图鉴展示：
eliteDef.AlmanacVisibility = ModAlmanacVisibility.Show;

// 普通新僵尸默认显示；本示例希望不放入图鉴：
newZombieDef.AlmanacVisibility = ModAlmanacVisibility.Hide;

// AddAll 构建器：
var h = AddAll.Content.Zombie("my_mod.elite_guard").Name("铁门守卫").ElitePoints(1).HideInAlmanac().Register();
var h2 = AddAll.Content.Zombie("my_mod.elite_captain").Name("铁桶队长").ElitePoints(2).ShowInAlmanac().Register();

// 运行时调整（本地 Id 或 owner:local）：
ModAlmanacRegistry.SetZombieVisibility("my_mod.elite_guard", ModAlmanacVisibility.Show);
bool visible = ModAlmanacRegistry.IsZombieVisibleInAlmanac(archetypeId);
```

显示后的标题/描述默认自动生成（名称、说明、精英点数、基础原型等）；可注册 `ModAlmanacEntry` 自写标题/描述覆盖，只写部分字段时其余仍回退自动文案：

```csharp
AddAllContentApi.RegisterAlmanacEntry(new ModAlmanacEntry
{
    Id = "my_mod.almanac.flower",
    Kind = "plant",                       // "plant" 或 "zombie"
    TargetContentId = "my_mod.flower",
    Title = "霜光花",
    Description = "每轮产出 50 阳光，并发射带霜冻的寒星弹。"
});
```

条目按 Owner 清理，不修改原版图鉴数据。

### 3.6 新增僵尸/植物的自定义动画（可选）

`ModPlantDefinition.Animations` 与 `ModZombieArchetypeDefinition.Animations` 接受 `List<ModEntityAnimationBinding>`：可把主体替换为 `ModReanimRegistry` 注册的自定义重动画或原版 `ReanimationType` 名，并把多个自定义/原版重动画挂到主体轨道作为头部、手臂、武器等附件，支持偏移、缩放、旋转、播放轨道、循环方式与速度。AddAll 构建器提供 `.Animation(binding)`、`.BodyAnimation(id, ...)`、`.AttachAnimation(parentTrack, id, dx, dy, playTrack, loopType, animRate, scaleX, scaleY, rotationDegrees)`；运行时可用 `ModEntityAnimationApi.SetBodyAnimation / AttachAnimation / ApplyBindings`。自定义子弹可用 `.Lob(...)`/`.Lobbed()` 启用抛物线抛射、`.Spin(initialDegrees, degreesPerTick)` 设置自旋动画；详见 [ANIM_TRACK_API.md](ANIM_TRACK_API.md)。

自定义子弹图像可用 `ModProjectileDefinition.VisualArtId / VisualFrameCount / VisualFrameTicks`（AddAll `.CustomImage(artId, frameCount, frameTicks)`），填入 `ModArtRegistry.RegisterArt` 注册的自定义图集即可；未指定/解析失败时回退原版 `VisualType` 图像。子弹命中僵尸默认只打发射行；可用 `ModProjectileDefinition.IgnoreZombieRow = true`（AddAll `.IgnoreZombieRow(true)`）改为完全按当前弹体与僵尸坐标矩形重叠判定。选卡界面僵尸预告自动从实际波次计划统计会出的普通自定义原型（无需额外注册）；`EliteWavesApi.PreviewEliteResolver` 提供精英预览钩子。旧的手动补充接口 `PreviewZombieArchetypeIds` / `RegisterPreviewZombies` 仍兼容。

**自定义格子属性 / 空白关卡 / 自定义场景物品与金币：** 见 [WORLD_EXTENSION_API.md](WORLD_EXTENSION_API.md)。`ModGridApi` 注册任意命名格子/行属性；`ModLevelDefinition.BlankTemplate=true` 使用 `GAMEMODE_MOD_BLANK_TEMPLATE` 完全零原版关卡/波次/挑战数据；`ModGridItemApi` 与 `ModCoinApi` 提供空白 `ModGridItemBehaviour` / `ModCoinBehaviour` 模板、回调、生命周期与自绘。示例入口见 `Mods/Samples/CustomWorldDemo`。

**通用空类型：** 子弹 `VisualType`、植物 `VisualSeedType`、僵尸 `BaseZombieType` 支持 `ModEmptyType.Value = -1` 空哨兵，跳过任何原版默认外观/自动命中特效，并可用内联 `DrawCallback / InitializeCallback / UpdateCallback / ImpactCallback / PlantHitCallback / DieCallback / TakeDamageCallback` 等完全自定义；详见 [CUSTOM_CONTENT_EMPTY_API.md](CUSTOM_CONTENT_EMPTY_API.md)。

---

## 4. 只读场景视图与受控动作

```csharp
using Lawn.Modding;

foreach (ModZombieView z in AddAll.Scene.Zombies())
{
    if (!z.IsAlive) continue;
    // z.Row / z.X / z.Y / z.Health / z.MaxHealth / z.ArchetypeId / z.IsElite / z.ElitePoints ...
    if (z.X < 200f)
    {
        ModStatusRegistry.ApplyStatus(z.Zombie, "my_mod.frost", 120);
    }
}
```

- `AddAll.Scene.Plants() / Zombies() / Projectiles()`：返回安全快照数组，默认过滤已死亡对象。
- `PlantsInRow(row)`、`ZombiesInRow(row)`、`ZombiesNear(x, radius, row)`、`PlantAt(row, col)`。
- `ForEachPlant / ForEachZombie / ForEachProjectile`：不分配列表的只读遍历。
- 视图支持受控动作：`Damage / Heal / ApplyStatus / RemoveStatus / ClearStatuses / Kill`，`ModZombieView.Transform(...)` 等。

`ModZombieDamageApi.ZombieTakingDamage` / `ModPlantDamageApi.PlantTakingDamage` 可观察伤害并修改数值、标志或取消；标准来源伤害统一走该管线。`ModSpawnApi.OnSpawning` 在僵尸实际加入棋盘前派发，可修改类型/行/波次或取消。

---

## 5. 关卡与自定义入口

```csharp
// 在原版迷你游戏选关追加自定义关卡（模板为有效 GameMode int；OnReady 可调整棋盘/预置植物）
AddAll.Levels.RegisterMiniGame(
    "my_mod.demo",
    "我的试炼",
    16,
    board => {
        ModDebugApi.SetSun(board, 300);
        ModContentRegistry.PlacePlant(board, 0, 2, 1);
    },
    "通过 AddAll.Levels 注册的自定义关卡");

// 自定义入口：不依赖原版选关页，直接在 MOD 菜单生成功能项
AddAll.Levels.RegisterCustomEntry(
    "my_mod.entry",
    "进入我的试炼",
    "my_mod.demo",
    "从 MOD 菜单直达自定义关卡");

// 本自定义关卡自己的精英允许白名单（最高优先级：替换精英自身规则/config/default）
// 也支持在 ModLevelDefinition.AllowedEliteIds 中初始化
AddAll.Levels.RegisterAllowedElites("my_mod.demo", "elite_forms.elite_summoner", "my_mod.elite_captain");
// AddAll.Levels.ClearAllowedElites("my_mod.demo"); // 清除覆盖，恢复普通精英规则

// 也支持完全自定义点击行为
AddAll.Levels.RegisterCustomEntry(
    "my_mod.entry_action",
    "自定义动作入口",
    () => Console.WriteLine("由 MOD 自行决定做什么"));
```

其它能力：

- `RegisterIZombie` / `RegisterVasebreaker`：扩展对应原版入口。
- `RegisterAdventure`：冒险模板关卡（建议使用普通白天关卡模板，如 `1/2/3/4/6/7/8/9`；奖励植物首次通关自动解锁）。`EnableAdventureEntry = true` 后主线通关时原版冒险按钮依次进入未完成的自定义冒险。
- `SetPageSize(category, pageSize)`：原版入口每页卡片数。
- `Launch(id)`：直接启动已注册关卡；`All` / `Get(category)` / `IsAdventureCompleted(id)` / `Entries` 查询。
- 入口与关卡归属真实 MOD，卸载时自动清理；菜单项位于「MOD 菜单」对应 MOD 页。

完整示例见 [extraLevels](../Mods/Samples/ExtraLevels/ExtraLevelsMod.cs)。

---

## 6. 数据驱动内容包（add_all_kit）

不编写 C# 行为时，可用 JSON 声明内容。最小示例：

```json
{
  "schemaVersion": 1,
  "projectiles": [
    { "id": "my_mod.pack.bolt", "name": "数据弹", "visual": 1, "damage": 18, "chill": true, "tint": [170, 225, 255] }
  ],
  "plants": [
    {
      "id": "my_mod.pack.plant", "name": "霜莲", "visual": 1,
      "cost": 125, "maxHealth": 300, "refreshTime": 600,
      "sun": { "amount": 75, "every": 2000 },
      "shoots": { "projectile": "my_mod.pack.bolt", "every": 140, "shots": 1, "behavior": "periodic_fire" }
    }
  ],
  "zombies": [
    {
      "id": "my_mod.pack.zombie", "name": "投冰者", "base": 0,
      "elitePoints": 2, "healthScale": 1.3, "speedScale": 0.9, "bonusHealth": 40,
      "throws": { "projectile": "my_mod.pack.bolt", "every": 220 },
      "damageCap": 30
    }
  ]
}
```

```csharp
ContentPackResult result = AddAllKit.ContentPacks.LoadFromFile(path, dryRun: false);
if (!result.Ok)
{
    var log = AddAllKit.Log.Create("my_mod");
    foreach (string error in result.Errors) log.Error(error);
}
```

- `LoadFromString(json, dryRun, sourceName)` 与 `LoadFromFile(path, dryRun)`；`dryRun: true` 只校验不注册、不产生副作用，`ContentPackResult.Summary` 会带 `[dry-run]` 标记。
- `schemaVersion` 支持 `1` 与 `2`：`1` 只有 `projectiles` / `plants` / `zombies`；`2` 在此基础上新增可选的 `art[]`、`particles[]`、`sounds[]`（v1 仍兼容）。**重动画不在内容包内**——请用独立的 `art/reanim/*.json` 配方或 C# `ModReanimRegistry.RegisterReanim`。
- 校验未知字段、类型/范围、重复 Id、缺失引用、已存在活跃 Id、路径穿越、文件大小与 JSON 深度；`ContentPackResult.Summary` 形如 `PASS (projectiles=1, plants=2, zombies=1, errors=0, warnings=0, art=0, particles=0, sounds=0)`。
- 实际注册按 子弹 → 植物 → 僵尸 → 美术 → 粒子 → 音效 执行；任一步抛错则停止，对本次已成功的条目按注册顺序逐项 `Unregister*` 回滚（不触碰此前已存在的注册），`Errors` 追加「注册失败并回滚: …」。
- 当前白名单配方：植物产阳光、周期射击（可组合）及 `periodic_fire`；僵尸周期投掷、可选受伤封顶。字段详见 [ContentPackDemo/content_pack.json](../Mods/Samples/ContentPackDemo/content_pack.json)。
- v2 资源条目的白名单字段、默认值、引用规则，以及重动画独立配方的 schema 见 [docs/ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)「资源 JSON 与 addAll 内容包」；内容包中 `art`/`particles`/`sounds` 的字段与 `ModArtDefinition` / `ModParticleEmitter` / `ModSoundDefinition` 一一对应，`particles[].emitters[].imageId` 可引用同一包内 `art`、本 MOD 已注册美术或原版图集名。

---

## 7. 工具包 `add_all_kit` 速览

`AddAllKit` 是可选的编译期库，不单独作为 MOD 运行：

| 模块 | 作用 |
|---|---|
| `AddAllKit.Log` | 按 MOD 命名的轮转日志，异常隔离 |
| `AddAllKit.Config` | 绑定 `ModConfigRegistry` 的配置封装 |
| `AddAllKit.Storage` | 按 Owner/玩家划分的 JSON 作用域存储，原子写与损坏回退 |
| `AddAllKit.Lifecycle` | 接入引擎 `ModCleanupRegistry` 的清理钩子 |
| `AddAllKit.Verify` | 校验本 MOD 的内容引用、行为、API 版本 |
| `AddAllKit.Behaviors` | 上文的可组合行为配方 |
| `AddAllKit.ContentPacks` | 数据驱动内容包加载器 |

脚手架可直接生成带 Kit/API 的最小 MOD：

```powershell
pwsh -NoProfile -File tools\New-Mod.ps1 -Id my_mod -Name "我的MOD" -Depends add_all -WithKit
```

---

## 8. 约定与注意

- **时间单位**：周期/持续时间均以逻辑 tick 计（通常 100 tick ≈ 1 秒，实际随对局速度倍率）。
- **生命周期**：所有注册均绑定调用方程序集 Owner；热重载/卸载自动清理事件、菜单、内容与状态。对局内临时状态不入存档。
- **内容定义归属**：`add_all` 不内置具体内容；`add_all_kit` 只提供通用配方/工具，内容数值由 MOD 传入。
- **异常隔离**：事件订阅者、行为回调、自定义关卡 `OnReady` 等均有异常隔离，单个 MOD 出错不会拖垮游戏主循环；开发时请查看 `Mods/<modId>/*_log.txt` 或 logcat。
- **平台差异**：Android 无运行时 Harmony，补丁型 MOD 需走完整 `tools\build_android_patched.ps1` 管线；`AddAll` API/事件型 MOD 在 PC 与 Android 行为一致。

---

需要可直接运行的完整内容示例，请从 [AddAllDemo](../Mods/Samples/AddAllDemo/AddAllDemoMod.cs)、[EliteFormsDemo](../Mods/Samples/EliteFormsDemo/EliteFormsMod.cs) 与 [ContentPackDemo](../Mods/Samples/ContentPackDemo/) 开始阅读。
