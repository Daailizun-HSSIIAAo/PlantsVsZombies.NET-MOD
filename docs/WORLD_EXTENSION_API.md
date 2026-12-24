# 自定义世界扩展 API（格子属性 / 空白关卡 / 自定义场景物品 / 自定义金币）

本扩展面向“完全不使用原版关卡数据”的 MOD 世界：格子属性可自由注册，关卡可用空白模板启动，场景物品与金币/阳光有独立的空白行为模板与运行时生命周期。全部接口在 `Lawn.Modding`，外部 MOD 只引用 `LAWN` 公开类型。

## 1. 空白关卡模板（`ModLevelDefinition.BlankTemplate`）

```csharp
ModLevelRegistry.Register(new ModLevelDefinition
{
    Id = "my_mod.blank_world",
    Name = "我的空白世界",
    Category = ModLevelCategory.MiniGame, // 分类仅用于注册表归档；BlankTemplate 启动时不使用模板关卡数据
    BlankTemplate = true,                 // 关键：完全不依赖 TemplateGameMode 的原版关卡/波次/Challenge
    OnReady = theBoard =>                 // 棋盘初始化完毕时搭建自定义世界
    {
        // 可使用 ModGridApi / ModGridItemApi / ModCoinApi / ModContentRegistry ...
    }
});
```

- 启动时 `LaunchCustomLevel` 自动改用专用 `GameMode.GAMEMODE_MOD_BLANK_TEMPLATE`，忽略 `TemplateGameMode`（即使未设置也不影响）。
- `Board.PickBackground` 使用白天前院背景；默认 9×6 网格、五行普通草地（最后一行泥土，按原版后院/前排逻辑可自行用 API 调整），不加载任何原版关卡选卡/波次数据。
- `Board.InitZombieWaves` 在空白模板下直接令 `mNumWaves=0`、波次计划空、`mZombieCountDown=60000` 并返回，不调用 `InitZombieWavesForLevel` / `mChallenge.InitZombieWaves` / `PickZombieWaves`。
- `GetNumSeedsInBank()` 返回 0；`ChooseSeedsOnCurrentLevel()` 为 false，跳过选卡和选植物界面。
- `mChallenge.InitLevel()`、`mChallenge.StartLevel()`、`mChallenge.Update()` 在空白模板均跳过，不会执行原版小游戏/挑战规则。
- 入口完全由开发者决定：可以在 `ModMenuRegistry.RegisterItem(..., ModMenuScope.Menu)` 中调用 `ModLevelRegistry.LaunchCustomLevel("my_mod.blank_world")`，也可以由其它 MOD 或自己的 UI/Hook 调用。
- `OnReady(board)` 中可自由生成阳光、植物、僵尸、自定义格子属性/场景物品/金币；如果想扩展原版选卡/波次，可按需自行接入 `ModWaveApi` / 自己的逻辑（空白模板**不会**自动规划波次）。

## 2. 格子属性：`ModGridApi`

原版 `GridSquareType` / `PlantRowType` 的扩展不再受枚举限制：MOD 可以注册任意命名属性，存布尔标签或整数层值。

```csharp
string lava = ModGridApi.RegisterGridAttribute(new ModGridAttributeDefinition
{
    Id = "lava", Name = "岩浆", DefaultValue = 0, MinValue = 0, MaxValue = 10
}); // 返回 "my_mod:lava"

ModGridApi.SetCell(board, "lava", gridX: 3, gridY: 2, theValue: 7); // 单格
ModGridApi.SetRow(board, "lava", theRow: 4, theValue: 1);          // 整行默认
bool inLava = ModGridApi.HasCellOrRow(board, lava, 0, 4);          // 行值兜底
int heat = ModGridApi.GetCellOrRow(board, lava, 3, 2);             // 单元格覆盖优先
```

| 方法 | 作用 |
|---|---|
| `RegisterGridAttribute(def)` | 注册/覆盖属性定义，返回 `owner:local`；`DefaultValue` 必须在 `[MinValue,MaxValue]` |
| `UnregisterGridAttribute(id)` / `ClearGridAttributesByOwner(owner)` | 注销，停用 |
| `GetGridAttributeIds()` / `GetGridAttribute(id)` / `GetGridAttributeId(id)` | 查询定义 |
| `SetCell(board,id,gridX,gridY,value=1)` | 写入单格，值自动夹紧到范围；坐标越界/未注册返回 false |
| `GetCell` / `HasCell` / `ClearCell` | 单格读取/判定/恢复默认 |
| `SetRow(board,id,row,value=1)` / `GetRow` / `HasRow` | 整行属性（五行/六行任意属性，如“整行岩浆”“整行沼泽”） |
| `GetCellOrRow` / `HasCellOrRow` | 单元格非默认值优先，否则行值（可做整行属性并逐格覆盖例外） |
| `FillCells(board,id,x0,y0,x1,y1,value=1)` | 矩形区域批量写单格属性，返回写入数 |

存储按棋盘运行时管理：`Board.InitLevel` 与 `Board` 清空时重置，不污染其它关卡。每个格子的属性值可由 MOD 的行为、Hook 或回调读取，从而实现种植限制、伤害区、生成规则、特殊地形、绘制等任意机制；不会自动改变原版移动/种植规则，避免隐式破坏原版玩法（属性行出怪仅在下述显式注册/开启后生效）。

### 2A. 属性行出怪：`ModGridSpawnApi`

自定义属性可直接约束“带该属性的行能自然生成哪些僵尸”。属性定义新增：

```csharp
public bool DefaultZombieSpawnAllowed = true;
```

- `true`（默认）：属性行默认允许所有僵尸，可显式 `Deny*` 禁止特定类型。
- `false`：属性行默认禁止出怪，必须通过 `ModGridSpawnApi` 显式 `Allow*` 原版僵尸/自定义原型/精英原型。

示例：

```csharp
// 默认禁止：只有显式注册的僵尸/精英能在“岩浆”属性行自然生成
ModGridApi.RegisterGridAttribute(new ModGridAttributeDefinition
{
    Id = "lava", Name = "岩浆", MinValue = 0, MaxValue = 3,
    DefaultZombieSpawnAllowed = false
});
ModGridApi.SetRow(board, "lava", 2, 1);                 // 第 2 行为岩浆属性值 1
ModGridSpawnApi.AllowVanillaZombie("lava", ZombieType.ZOMBIE_FOOTBALL);
ModGridSpawnApi.AllowArchetype("lava", "my_mod.fire_walker"); // 自定义/精英原型

// 默认允许：可以只拉黑某些僵尸
ModGridApi.RegisterGridAttribute(new ModGridAttributeDefinition
{
    Id = "swamp", Name = "沼泽", MinValue = 0, MaxValue = 3 // DefaultZombieSpawnAllowed=true
});
ModGridSpawnApi.DenyVanillaZombie("swamp", ZombieType.ZOMBIE_ZAMBONI);
```

| API | 作用 |
|---|---|
| `SetVanillaZombieRule(attr, zombieType, allowed, attributeValue=0, priority=0)` / `AllowVanillaZombie` / `DenyVanillaZombie` | 为原版 `ZombieType` 注册/覆盖属性行允许或禁止规则，返回 `ModGridZombieRule` 快照 |
| `SetArchetypeRule(attr, archetypeId, allowed, attributeValue=0, priority=0)` / `AllowArchetype` / `DenyArchetype` | 为自定义僵尸或精英原型注册规则；`archetypeId` 可传本地 Id、完整 `owner:local` 或数字原型 Id |
| `ClearVanillaRule(attr, zombieType, attributeValue=0)` / `ClearArchetypeRule(attr, archetypeId, attributeValue=0)` | 清除本 MOD 的对应直接规则 |
| `IsVanillaZombieAllowed(attr, attributeValue, zombieType)` / `IsArchetypeAllowed(attr, attributeValue, archetypeId)` | 查询命中规则/父链继承/默认策略后的结果 |
| `GetRules()` / `RemoveByOwner(owner)` | 规则快照 / 按归属清理（`ModLoader` 自动调用） |

规则匹配语义：

- **行值来源**：整行值来自 `ModGridApi.SetRow`；单格 `SetCell` 非默认值优先于该格的行值。一行内任意列最终值为非零即带该属性；同一属性一行出现多个不同非零值时，每个值都必须允许该僵尸（整行覆盖例外时不会因某一格仍允许而放行）。值 `0` 表示不带该属性，不施加属性出怪限制。
- **会作用于哪些类型**：原版 `ZombieType` 直接按类型规则；自定义/精英原型依次查“原型自身规则 → `ParentArchetypeId` 父链规则 → 宿主基础 `BaseZombieType` 的原版类型规则 → 属性默认 `DefaultZombieSpawnAllowed`”。
- **属性值筛选**：`attributeValue` 非零的规则只匹配该属性值；`attributeValue=0` 为通配所有非零值。同一目标层级内 `priority` 大者优先；同优先级时指定值的规则优先于通配规则，再按后注册者优先。
- **多属性叠加**：一行有多个自定义属性时，必须所有属性都允许；它们与 `ModPoolSpawnApi` 的水路/陆地可生成规则、原版泳池/屋顶/冰道等行限制同时生效（AND）。
- **作用范围**：自然出怪的选行（`Board.PickRowForNewZombie` / `RowCanHaveZombieType`）、原版加权选型与模板预计划、`ModWaveApi` 自定义预算池都会跳过没有任何可用生成行的候选；`elite_waves` 系统1/系统2及预告通过 `CanArchetypeSpawnInRow` 自动遵循属性规则。显式按坐标生成（`SpawnZombie` / `SpawnZombieAt` / `AddZombieInRow`）仍按调用者指定行执行，不重选行。
- **归属与跨 MOD**：写规则时属性/原型可写本地 Id（归属当前调用 MOD），也可写完整命名空间 Id 对其它 MOD 的属性/原型添加规则；规则自动归属调用者并在卸载/热重载/提交回滚时清理。属性注销后针对它的规则不会再生效。

### 读取/写入原版格子属性

`ModGridApi` 同时提供不暴露 internal 枚举的整数映射：

| 方法 | 值 |
|---|---|
| `GetNativeTerrain(board,x,y)` / `SetNativeTerrain(...)` | `0=None, 1=Grass, 2=Dirt, 3=Pool, 4=HighGround` |
| `GetNativePlantRow(board,row)` / `SetNativePlantRow(...)` | `0=Dirt, 1=Normal, 2=Pool, 3=HighGround` |

可在 `BlankTemplate.OnReady` 中把某行设为 Pool/HighGround 来在空白关卡自行设计水面或屋顶行；仅修改地形/行走行数据，背景画面仍由默认背景或资源包/自定义绘制决定。

## 3. 自定义场景/格位物品：`ModGridItemApi`（空白模板）

原版 `GridItem` 只支持枚举内的墓碑/梯子/传送门等；自定义物品完全不依赖该枚举或原版 AI。

```csharp
public sealed class ShrineBehaviour : ModGridItemBehaviour
{
    public override void OnSpawn(ModGridItem it) { it.Timer = 0; it.Data = null; }
    public override void OnUpdate(ModGridItem it)
    {
        it.Timer++;
        if (it.Timer >= 120) it.Remove(); // 任意自定义生命周期
    }
    public override void OnDraw(ModGridItem it, ModDrawContext draw)
    {
        // 用自绘或自定义美术：draw.DrawArt("my_mod:shrine", it.X, it.Y, ...)
        ModDrawApi.FillRect((int)it.X, (int)it.Y, 48, 48, new Sexy.SexyColor(120, 90, 200, 230));
    }
    public override void OnDeath(ModGridItem it) { /* 掉落物、爆炸等 */ }
}

ModGridItemApi.RegisterGridItem(new ModGridItemDefinition
{
    Id = "shrine", Name = "自定义神龛", Width = 64, Height = 96, LayerOrder = 5,
    Behaviour = new ShrineBehaviour()
    // 也可不写 Behaviour，直接使用 SpawnCallback / UpdateCallback / DrawCallback / DeathCallback 委托
});
```

```csharp
ModGridItem altar = ModGridItemApi.Spawn(board, "shrine", gridX: 4, gridY: 2);
ModGridItem atPixel = ModGridItemApi.SpawnAtPixel(board, "shrine", 520, 210);
ModGridItem[] all = ModGridItemApi.GetAll(board);
```

`ModGridItem` 字段/动作：`Board`、`DefinitionId`、`GridX/GridY`、`X/Y`（棋盘像素坐标）、`Width/Height`、`LayerOrder`、`Age`（每逻辑帧自动+1）、`Timer/Timer2`、`CustomFloat`、`Data`、`IsDead/IsValid`、`MoveToCell`、`MoveToPixel`、`Remove()`。`OnDeath/DeathCallback` 只触发一次；下一 tick 从 `mModGridItems` 清理。

运行时由 `Board.Update` 自动 Tick（每实例递增 Age 后调用 `Behaviour.OnUpdate` 与 `UpdateCallback`），由 `Board.DrawGameObjects` 按 `LayerOrder` 调用绘制（`Behaviour.OnDraw` 后 `DrawCallback`，使用 `ModDrawContext.DrawArt` 或 `ModDrawApi` 自绘）。回调逐个异常隔离。物品不自动参与原版碰撞/植物占格/鼠标点击；可用 `ModGridApi` 自定义属性 + 自己的 `ModEvents`/Hook 行为做任意规则（例如点击、阻挡、生成阳光/金币、被僵尸攻击等）。空白定义（仅注册 Id/尺寸，无回调无行为）不会产生任何原版效果。

## 4. 自定义金币/阳光：`ModCoinApi`（空白模板）

原版 `CoinType` 外的自定义货币投影同样独立注册与生命周期：

```csharp
ModCoinApi.RegisterCoin(new ModCoinDefinition
{
    Id = "crystal_currency", Name = "水晶阳光", Width = 32, Height = 32,
    SunValue = 25, MoneyValue = 7,          // Collect() 默认加到棋盘阳光 / 玩家金币
    ApplyVelocity = true, Gravity = 0.1f,   // 可选默认运动；false 可完全由回调写坐标
    LifetimeTicks = 600, AutoAwardOnCollect = true,
    UpdateCallback = c => { c.Timer++; /* 自定义悬浮/弹跳/追踪 */ },
    DrawCallback = (c, draw) => { ModDrawApi.FillRect((int)c.X, (int)c.Y, 24, 26, new Sexy.SexyColor(70, 200, 255)); },
    CollectCallback = c => { /* 自定义收集特效/奖励；AutoAwardOnCollect=false 时自行结算 */ }
});

ModCoin sun = ModCoinApi.Spawn(board, "crystal_currency", 360f, 180f, 0.8f, -1.2f);
sun.Collect(); // 触发收集回调，按定义自动加阳光/金币（若开启），移除并触发一次死亡回调
```

字段/动作：

- 定义：`Id/Name/Width/Height/SunValue/MoneyValue/LifetimeTicks/ApplyVelocity/Gravity/AutoAwardOnCollect/LayerOrder`，`Behaviour`（继承 `ModCoinBehaviour`：`OnSpawn/OnUpdate/OnCollect/OnDraw/OnDeath` 全为空模板）及 `SpawnCallback/UpdateCallback/CollectCallback/DrawCallback/DeathCallback`。
- 实例：`Board/DefinitionId/X/Y/VelocityX/VelocityY/Width/Height/SunValue/MoneyValue/UseDefaultMotion/Age/Timer/Timer2/CustomFloat/Data/IsDead/IsCollected/IsValid`；`MoveTo`、`Collect()`、`Remove()`。
- 默认运动：`UseDefaultMotion` 初始=定义 `ApplyVelocity`；每 tick `VelocityY += Gravity; X += VelocityX; Y += VelocityY`（可设 false 由 `OnUpdate` 完全接管）。
- `LifetimeTicks>0` 且 `Age>=LifetimeTicks` 自动 `Remove()`；死亡回调只一次。
- `Collect()` 触发 `Behaviour.OnCollect` + `CollectCallback`；若回调未先 `Remove()` 且 `AutoAwardOnCollect=true`，`SunValue` 加到 `Board.mSunMoney`、`MoneyValue` 加到 `PlayerInfo.mCoins`，随后移除。收集不会再次触发。
- 列表由 `Board.Update` 驱动、`Board.DrawGameObjects` 按 `LayerOrder` 绘制；`ModCoinApi.GetAll/Count/RemoveAll` 可供 MOD 自定义拾取/磁吸/点击/碰撞逻辑。空白定义无默认贴图/无自动收集，完全自行实现。

## 5. 生命周期与自检

- 三个注册表均按 MOD Owner 隔离；卸载/热重载时 `ModLoader` 与 `ModHotReloader` 自动清理对应 Owner 的定义（`Clear*ByOwner`）以及 `ModGridSpawnApi` 属性出怪规则，运行时新关卡清空实例列表/属性存储。
- 运行时自定义场景物品/金币不进原版存档段，需持久化时由 MOD 使用 `ModSaveApi` 自行保存生成参数；格子属性当前为棋盘运行时数据，新关卡清空。
- 自检 `ModWorldExtensionSelfTest.Run` 已接入 PC `LAWN.exe --mod-verify`：**21 passed, 0 failed**（格子属性注册/单格·整行·组合读写/夹紧与坐标校验/清空/原版地形与行走行读写；场景物品空白模板生成/回调/运动/死亡一次/卸载；自定义金币运动·寿命·收集结算；空白关卡模板字段及专用 GameMode）。
- 属性行出怪自检 `ModGridSpawnSelfTest.Run`：**28 passed, 0 failed**（默认允许/默认禁止、显式允许禁止原版类型、属性值与通配优先级、多属性 AND、单格覆盖与多值约束、自定义原型/精英父链继承与独立覆盖、跨 MOD 优先级和清理）。
