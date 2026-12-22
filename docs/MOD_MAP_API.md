# MOD 自定义地图 / 场景 API（ModMapRegistry）

`ModMapRegistry` 让 MOD 用代码声明一张可玩的地图：自定义列数、行数、每格的地形，以及白天、黑夜、泳池、浓雾、屋顶或屋顶 Boss 等场景主题，还可以用 MOD 美术替换整张场景背景。注册一张地图会自动附带一个隐藏的空白关卡，MOD 只需注册并使用 `ModMapRegistry.Launch` 就能进入，不必再手写关卡定义。

- 公开类型都在 `Lawn.Modding` 命名空间，位于共享程序集 `DotNETPvZ_Shared`。
- 完整示例：[Mods/Samples/CustomMapDemo](../Mods/Samples/CustomMapDemo/README.md)。
- 需要旧式“自定义关卡 + 逐格修改属性”时，仍使用 [世界扩展文档](WORLD_EXTENSION_API.md)；本 API 面向整张地图的声明与复用。

## 快速开始

下面的 MOD 注册一张 9×6 地图：上下各两行草坪，中间两行水池，使用原版泳池主题背景。保存为 MOD 工程中的 `MyMapsMod.cs`，并让程序集里存在 `OnModLoaded` 入口即可。

```csharp
using Lawn;
using Lawn.Modding;

namespace MyMaps
{
    public static class MyMapsMod
    {
        public static void OnModLoaded(ModInfo info)
        {
            ModMapCellType[] cells = new ModMapCellType[9 * 6];
            for (int y = 0; y < 6; y++)
                for (int x = 0; x < 9; x++)
                    cells[y * 9 + x] = (y == 2 || y == 3)
                        ? ModMapCellType.Pool
                        : ModMapCellType.Grass;

            ModMapDefinition map = ModMapRegistry.Register(new ModMapDefinition
            {
                Id = "lantern_pool",              // 注册后变为 "my_maps_mod:lantern_pool"
                Name = "灯影泳池",
                Columns = 9,
                Rows = 6,
                Backdrop = ModMapBackdrop.Pool,
                Cells = cells
            });

            // 在 MOD 菜单的该 MOD 页面里加一个入口；菜单项按 owner 自动清理。
            ModMenuRegistry.RegisterItem(
                "lantern_pool.play", "游玩「灯影泳池」",
                delegate { ModMapRegistry.Launch(map.Id); },
                ModMenuScope.Menu);
        }
    }
}
```

`Register` 返回的就是传入的定义对象，但其 `Id`、`OwnerId`、`Name`、`Cells` 等已规范化；把 `map.Id` 保存下来并在 `Launch` 中使用最省心。`modMenu` 会显示入口，其他 MOD 也可以调用 `ModMapRegistry.Launch("owner:本地 Id")` 启动。无头模式或没有运行中的游戏应用时，`Launch` 返回 `false`。

## ModMapDefinition 字段

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `OwnerId` | `string` | 空 | 注册时填入调用 MOD 的 owner；只读查询结果可直接使用。 |
| `Id` | `string` | 空 | 必填。可写本地名，或写属于自己的 `owner:local`。注册后统一为 `owner:local`，大小写不敏感。 |
| `Name` | `string` | 空 | 菜单/关卡显示名；为空时使用本地 Id。 |
| `Columns` | `int` | 9 | 可操作列数，1–9。 |
| `Rows` | `int` | 5 | 可操作行数，1–6。 |
| `Backdrop` | `ModMapBackdrop` | `Day` | 场景主题，同时影响行高与屋顶规则，见下表。 |
| `Cells` | `ModMapCellType[]` | `null` | 按行优先存放的地形，索引 `y * Columns + x`。`null` 表示全部 `Grass`；否则长度必须**严格等于** `Columns * Rows`，空数组也会被拒绝。 |
| `BackgroundArtId` | `string` | 空 | 可选。MOD 美术 Id（本地名自动归属当前 MOD）；整张图覆盖展示，加载失败回退主题原生背景。 |
| `BackgroundFrameIndex` | `int` | 0 | 可选背景图集的线性帧索引，按行优先从 0 开始，不能为负。 |
| `OnReady` | `Action<object>` | `null` | 地形与背景应用后的回调，参数是当前 `Board`（`object`）。适用于继续添加墓碑、植物、装饰等。异常写入日志，不破坏地图应用。 |
| `IsActive` | `bool` | — | 注册表生成的状态；被覆盖/注销后为 `false`。 |

### 格子类型 `ModMapCellType`

| 值 | 原生对应 | 玩家体验 |
| --- | --- | --- |
| `None` | `GRIDSQUARE_NONE` | 空位，不可种植。位于 `Columns × Rows` 内的空白占位，不绘制特殊地形。 |
| `Grass` | `GRIDSQUARE_GRASS` | 普通草坪，可直接种植。 |
| `Dirt` | `GRIDSQUARE_DIRT` | 泥土地形，不可种植。 |
| `Pool` | `GRIDSQUARE_POOL` | 水池，沿用原版需睡莲等种植规则。若该行全部为 `Pool`，该行被标为泳池行。 |
| `Roof` | `GRIDSQUARE_HIGH_GROUND` | 屋顶高台，沿用原版需花盆等种植规则；与 `Backdrop = Roof/Boss` 共同启用屋顶坐标/斜坡规则。 |

注册时会校验 `Cells` 的每个值属于以上枚举。棋盘其余不在本图范围内的格子被清空为 `None`，对应种植行设为 `Dirt`，因此上一张地图或原版关卡不会残留可种植区域。

### 场景主题 `ModMapBackdrop`

| 值 | 使用的原版背景 | 行高与相关规则 |
| --- | --- | --- |
| `Day` | 白天草坪（`BACKGROUND_1_DAY`） | 通常每行 100px；若 `Rows == 6` 则为 85px。 |
| `Night` | 黑夜草坪（`BACKGROUND_2_NIGHT`） | 同上。 |
| `Pool` | 泳池（`BACKGROUND_3_POOL`） | 每行固定 85px。主题本身不会把格子自动变成水域，格子仍由 `Cells` 决定。 |
| `Fog` | 浓雾（`BACKGROUND_4_FOG`） | 每行固定 85px。主题本身不会自动生成浓雾的波次或额外效果。 |
| `Roof` | 屋顶（`BACKGROUND_5_ROOF`） | 每行固定 85px，启用屋顶规则。 |
| `Boss` | 屋顶 Boss（`BACKGROUND_6_BOSS`） | 每行固定 85px，启用屋顶规则。 |

“启用屋顶规则”指：只要存在任意一个 `Roof` 格，或 `Backdrop` 为 `Roof`/`Boss`，就按屋顶地图处理，包括屋顶的行高、像素换算与原版斜坡坐标约定。水平方向每列宽 80px，从原版 `LAWN_XMIN` 开始排列。

`OnReady` 收到的是 `object`，因为在典型 MOD 工程里 `Board` 是引擎内部类型。需要操作棋盘时可像其他 MOD 一样使用反射，或调用已公开的 MOD API；不要依赖把 `object` 直接强转为 `Board`。回调执行时地图几何已经生效、背景已切换并重新加载；在该回调里抛出的异常会记录到 MOD 日志，不会导致注册失败。

## 注册、启动与清理

| 方法 | 返回值 | 说明 |
| --- | --- | --- |
| `ModMapRegistry.Register(ModMapDefinition)` | 规范化后的同一定义对象 | 注册或覆盖地图，并创建/复用同 Id 的隐藏关卡。 |
| `ModMapRegistry.GetMap(string id)` | `ModMapDefinition` 或 `null` | 查询当前已注册地图。传本地 Id 时按调用方 owner 补全。 |
| `ModMapRegistry.TryGetMap(string id, out ModMapDefinition def)` | `bool` | `TryGet` 风格查询。 |
| `ModMapRegistry.GetMaps()` | `ModMapDefinition[]` | 当前全部地图的快照。 |
| `ModMapRegistry.Launch(string id)` | `bool` | 启动地图对应的隐藏关卡；Id 不存在、不属于可访问范围或当前没有运行中的游戏时返回 `false`。本地 Id 同样按调用方 owner 补全。 |
| `ModMapRegistry.Unregister(string id)` | `bool` | 只能注销调用方自己的地图；同时移除其隐藏关卡，不影响该 MOD 的普通关卡。 |
| `ModMapRegistry.UnregisterByOwner(string ownerId)` | `int` | 清理该 owner 的全部地图，返回数量；主要用于热重载/卸载，由引擎自动调用。 |
| `ModMapRegistry.TryGetAppliedMap(object board, out ModMapDefinition def)` | `bool` | 查询某块棋盘上当前生效的地图。 |

### 命名与归属

- 本地名 `lantern_pool` 注册后成为 `<你的 MOD owner>:lantern_pool`。也可以显式填写属于自己的前缀；填写其他 MOD 的前缀、空 Id、以冒号开头或结尾、超过一个冒号的 Id 都会抛出 `ArgumentException`。
- 不同 MOD 可使用相同本地名而互不覆盖；`Unregister`/`UnregisterByOwner` 只能清理自己的注册。
- 同一 Id 重新注册会覆盖旧定义并把旧对象 `IsActive` 置为 `false`；地图只在 `Launch` 时应用，下一张地图启动会使用覆盖后的定义。注册失败（校验、冲突、异常）不会替换原有注册。

### 注册校验一览

- `Columns` 必须在 1–9（`Constants.GRIDSIZEX`），`Rows` 必须在 1–6（`Constants.MAX_GRIDSIZEY`）。
- `Cells` 为 `null` 表示全部草地；非 `null` 时必须恰好 `Columns * Rows` 项，且每项是合法枚举值。
- `Backdrop` 必须是已定义的枚举值；`BackgroundFrameIndex >= 0`。
- 地图 Id 不能与同 owner 的普通关卡冲突，也不能占用另一个 owner 已拥有的地图。隐藏关卡使用同一个 `owner:local` Id。
- 传入的 `Cells` 会被复制，之后修改原数组不会改变已注册地图。若想改布局或背景，重新 `Register` 一个新定义即可。

### 自动生成的隐藏关卡

`Register` 通过 `ModLevelRegistry` 创建一个 BlankTemplate 自定义关卡，配置为：

- 空白模板、跳过选卡、不自动生成原版僵尸波次（适合先布置自己的场景）；
- 分类 `MiniGame`，不会出现在 `ModLevelRegistry.GetLevels()` / 普通可选关卡列表中；
- 启动时先由引擎应用地图的尺寸、每格地形、场景主题与可选背景，再调用 `OnReady`。

如果地图被注销或所属 MOD 被热重载，引擎会按 owner 清理对应隐藏关卡。普通自定义关卡不受影响。该 API 解决的是地形与场景，**不是**原版关卡配置的替代品：它不会自动替你安排波次、选卡、阳光/金币奖励、胜利目标或剧情流程；需要完整关卡玩法时，可结合 `OnReady` 与其他 MOD API 自行布置内容，或使用 `ModLevelRegistry` 的普通自定义关卡并在其上使用本 API 的地形设计。

## 使用自定义背景美术

`BackgroundArtId` 引用已通过 `ModArtRegistry` 注册的美术；本地 Id 会自动补上 owner 前缀。美术文件查找、图集行长和校验规则见 [ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)。

```csharp
public static void OnModLoaded(ModInfo info)
{
    ModArtRegistry.RegisterArt(new ModArtDefinition
    {
        Id = "paper_garden",
        Name = "纸花园背景",
        Path = "paper_garden.png",       // 相对于本 MOD 的 art/images/
        FrameWidth = 800,
        FrameHeight = 600,
        FrameCount = 1
    });

    ModMapRegistry.Register(new ModMapDefinition
    {
        Id = "paper_stage",
        Name = "纸花园小径",
        Columns = 7,
        Rows = 5,
        Backdrop = ModMapBackdrop.Day,
        BackgroundArtId = "paper_garden", // 注册后为 "my_maps_mod:paper_garden"
        BackgroundFrameIndex = 0
    });
}
```

背景图会被整幅绘制在原版场景的背景展示区域，替换主题原生整张背景，而不是逐格替换草地/水池/屋顶纹理。美术未注册、帧解析失败或加载失败时，记录日志并继续显示 `Backdrop` 选的原生主题背景；这不会阻止地图本身启动。通常按你想要的主题行高准备 16:9 或接近原版比例的全幅图：

- 5 行白天/黑夜：行高 100px；
- 6 行、泳池、浓雾或屋顶：行高 85px。

## 布局与视觉建议

- **自然泳池**：像示例一样让水域占据整行（甚至整段连续行），这些行会被标为 `PLANTROW_POOL`；如果一行里混合 `Pool` 和 `Grass`，该行是 `NORMAL` 行，原版按整行判断游泳/行走的逻辑未必逐格正确。需要逐格混合地形时建议仅作静态场景，并自行验证僵尸路径和泳池视觉。
- **屋顶**：屋顶主要靠 `Roof` 格定义可种植高台，`Backdrop = Roof` 同时让背景与视角匹配。屋顶斜坡坐标沿用原生规则，建议先在标准 5 行屋顶布局下验证，再尝试大幅改变行数或混搭低地。
- **缩小地图**：例如 7×5 屋顶地图的 7 列之外全部被清空为 `None`，格子和种植命中只作用于已定义范围；但原版整张背景仍展示完整场景，右侧未使用区域只是不可操作，不会自动裁掉。用自定义 `BackgroundArtId` 可以自行让背景构图匹配实际可玩区域。
- **空白或泥土地**：`None`/`Dirt` 不可种植，但行高、背景仍按整张地图设置。只含 `None` 的行属于不可用行；混合 `None` 与其他地形的行仍是普通/泳池行，只是空位不可种。
- **场景细节**：墓碑、花盆、装饰、波次与其他交互由其它 API 提供；本 API 的可选 `OnReady` 是合适的接入点。具体可用方法取决于当前加载的扩展 MOD。

## 运行时与热重载

- 地图状态按 `Board` 跟踪；进入新关卡时清除旧棋盘状态，再按隐藏关卡重新应用地图。原版关卡不会被本注册表改写。
- 覆盖注册同一 Id 时旧定义变为非活动；已经启动的棋盘继续使用启动时取得的地图条目，后续进入新关卡时使用新定义。
- `UnregisterByOwner` 会移除地图定义与隐藏关卡，典型调用者是 MOD 卸载/热重载流程，业务 MOD 一般无需自己调用。
- 注册本身无头可测；示例菜单启动需要有运行中的游戏界面。

## 自检与示例

- 引擎自检 `ModMapSelfTest` 覆盖默认尺寸、格数/枚举/列数/行数校验、Id 归属、隐藏关卡、覆盖、清理、应用到棋盘后的地形/背景/几何和回退等，`--mod-verify` 会执行。
- 可运行示例见 [CustomMapDemo](../Mods/Samples/CustomMapDemo/README.md)：`lantern_pool` 为标准 9×6 原生泳池主题，`roof_garden` 为 7×5 窄屋顶。
- 构建并部署示例：

```powershell
pwsh -NoProfile -File tools\build_mod_samples.ps1 -IncludeSamples
```

部署完成后在游戏内打开 MOD 菜单 → 「自定义地图示例」页，即可看到两个入口。鼠标/触屏进入关卡后，可按格子类型在原版规则下种植；自定义地图为场景扩展，不含自动波次与通关流程。
