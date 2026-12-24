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
| `Slope` | `ModMapSlope` | `null` | 可选坡度：每格垂直偏移（设计像素，正数向下）。`null` 时启用屋顶规则的地图自动沿用原版屋顶坡度，其余为平地；显式提供后完全以 `CellYOffsets` 为准。见下文「坡度」一节。 |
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

“启用屋顶规则”指：只要存在任意一个 `Roof` 格，或 `Backdrop` 为 `Roof`/`Boss`，就按屋顶地图处理，包括屋顶的行高、原版屋顶默认坡度与屋顶种植/出怪规则。水平方向每列宽 80px，从原版 `LAWN_XMIN` 开始排列。

## 坡度：每格垂直偏移（ModMapSlope）

自定义地图可以像原版屋顶一样带“坡度”：由地图逐格提供垂直偏移（设计像素，正数表示向屏幕下方/更靠近玩家，负数向上），用来制作斜坡、阶梯高台、左右倾斜庭院等。**原版屋顶 / 屋顶 Boss 也使用同一套坡度模型**，因此查询 API 对原版关卡与自定义地图完全一致。

### 数据模型与默认行为

- `ModMapSlope.CellYOffsets` 按行优先存放，索引为 `y * Columns + x`，长度必须等于地图的 `Columns * Rows`；`null` 表示全 0。
- 每格偏移是相对平坦网格行顶（`row * RowHeight + LAWN_YMIN`）的总垂直偏移，已包含原版屋顶的 `-10` 基线；`Roof` 格额外的地形高地偏移（`-HIGH_GROUND_HEIGHT`，即 -30）由原版地形规则单独叠加，不包含在坡度值里。
- `ModMapDefinition.Slope == null`（默认）时：
  - 启用屋顶规则（存在 `Roof` 格，或 `Backdrop = Roof/Boss`）的地图自动使用原版屋顶坡度：第 0~4 列偏移依次为 `90/70/50/30/10`，第 5 列起为 `-10`（即 `(5-col)*20 - 10`）；
  - 其余地图为平地（偏移全 0）。
- 显式设置 `Slope` 后**完全以 `CellYOffsets` 为准**，不会自动叠加原版屋顶坡度；`CellYOffsets` 为 null 表示全 0（例如 `Backdrop = Roof` 但想要平屋顶）。显式坡度地图即使 `Backdrop = Day` 也生效；坡度本身不等于屋顶玩法——需要花盆、屋顶僵尸等规则时仍需 `Roof` 格或 `Backdrop = Roof/Boss`。

常用构造方式：

```csharp
// 1) 按列生成斜坡（每列所有行相同），等价于从左到右逐列抬高 40/30/20/10/0
Slope = ModMapSlope.FromColumns(9, 5, new int[] { 40, 30, 20, 10, 0, 0, 0, 0, 0 })

// 2) 与原版屋顶完全相同的 9×5 坡度
Slope = ModMapSlope.Roof(9, 5)

// 3) 整张图统一平移（不是斜坡，只是整体上下偏移）
Slope = ModMapSlope.Uniform(9, 5, -8)

// 4) 逐格自定义（长度必须是 Columns * Rows，行优先）
Slope = new ModMapSlope { CellYOffsets = new int[] { 0, 10, 20, 30, 20, 10, 0, 0, 0,  /* 其余行…… */ } };
```

`Register` 会校验数组长度，不匹配时抛出 `ArgumentException` 且不替换原有注册；注册成功后会把偏移复制成快照并填写 `Slope.Columns/Rows`，之后修改调用方传入的数组或定义对象不会影响已注册地图。

### 引擎如何自动应用坡度

注册带坡度的地图后，原版对象与坐标换算会自动跟随，无需再为屋顶写特判：

| 位置 | 行为 |
| --- | --- |
| `Board.GridToPixelY(col, row)` | `row * RowHeight + LAWN_YMIN + 该格坡度偏移`（`Roof` 格再叠加地形高地偏移）。植物、格位物品、子弹影子等落点随之移动。 |
| `Board.PixelToGridY(x, y)` | 按该列每格实际绘制带反查行号：显式坡度地图以 `[格顶, 格顶 + RowHeight)` 判定；旧式未显式指定坡度的屋顶地图保持原版拾取基线（`坡度 - 20`）。 |
| `Board.GetPosYBasedOnRow(x, row)` | 沿水平方向连续坡度：以每列左边界偏移为节点线性插值；地图左侧按首两列斜率延伸（复现原版屋顶僵尸/小推车从屏幕外沿斜坡走来），最后一列之后保持末列偏移。僵尸、小推车、抛射物等所有调用该函数的对象自动沿坡面起伏。 |
| `Board.GetCelPosition(col, row)` | 显式坡度地图返回对齐 `GridToPixelY` 格顶与地图行高的格位四边形（种植/选中格高亮、预览等随之贴合）；原版屋顶、泳池等沿用原有分支。 |
| 直射子弹（植物/僵尸/自定义） | 下坡（前进方向地面下降）时自动跟随坡度下降，保持离地高度；上坡时不抬升，沿用原版屋顶阈值在碰到坡度时自动消失（`DoImpact(null)`）。覆盖普通直射、反向直射（僵尸豌豆等）与短程直射；抛投、星星、追踪等非直射轨迹保持各自逻辑。 |
| 格位拾取 `ModNativeWorldApi.TryPickCell` | 以坡度感知的格子可见矩形（与 `GetCellBounds`/选择框一致）拾取格子；原版屋顶旧式 `PixelToGridY` 的 10px 拾取偏差不再导致选偏。魔法版等 UI 选格、格子落点与“场地内”判定均以此为准。 |

### 查询 API（ModMapSlopeApi）

供其他 MOD 对齐绘制、命中检测或自定义移动逻辑；全部坐标均为设计像素（原版 `Board.GridToPixelX/Y` 坐标系），转 800×480 屏幕坐标用 `ModNativeWorldApi.DesignToScreenX/Y`。

| 方法 | 返回值 | 说明 |
| --- | --- | --- |
| `ModMapSlopeApi.HasSlope(object board)` | `bool` | 当前棋盘是否存在有效坡度：原版屋顶/屋顶 Boss、自定义默认屋顶坡度、或显式非零坡度均为 `true`。 |
| `ModMapSlopeApi.TryGetSlope(object board, out ModMapSlope slope)` | `bool` | 取生效坡度的独立快照（含 `Columns/Rows/CellYOffsets`）；原版屋顶返回 9×5 的原版屋顶坡度。无坡度或无效棋盘返回 `false`；修改返回值不影响棋盘。 |
| `ModMapSlopeApi.GetCellYOffset(object board, int row, int col)` | `int` | 某格坡度垂直偏移（含原版屋顶 -10 基线，不含 `Roof` 地形高地 -30）。越界/无坡度返回 0。 |
| `ModMapSlopeApi.GetRowYOffset(object board, int row, float designX)` | `float` | 某行在水平设计坐标 `designX` 处的连续坡度偏移（插值/左延拓/末列保持规则同上）。 |
| `ModMapSlopeApi.GetRowDesignY(object board, int row, float designX)` | `float` | 某行在 `designX` 处的地面设计 Y，等于该行平坦基准 + 连续偏移，与 `Board.GetPosYBasedOnRow` 一致；适合把特效、影子或自定义对象贴合坡面。 |

需要“整格显示位置/视觉框”时继续使用现有 `ModNativeWorldApi.GridToDesignX/Y` 与 `ModNativeWorldApi.GetCellBounds`：它们内部走 `Board.GridToPixelY`，已自动包含坡度与高地偏移。按屏幕坐标拾取格子请使用 `ModNativeWorldApi.TryPickCell(board, pixelX, pixelY, out row, out col)`，它保证“所见即所选”，在显式坡度与原版屋顶地图上都与选择框/高亮矩形完全一致。

```csharp
// 其他 MOD 让一个自定义特效贴在坡面地面高度上
int row = 2;
float designX = 300f;
float groundY = ModMapSlopeApi.GetRowDesignY(board, row, designX);
float screenY = ModNativeWorldApi.DesignToScreenY(board, groundY);
```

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
- `Slope` 为 `null` 表示沿用默认（屋顶地图自动原版屋顶坡度，其他平地）；非 `null` 时其 `CellYOffsets` 允许为 `null`（全 0），否则长度必须恰好 `Columns * Rows`。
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
- **屋顶**：屋顶主要靠 `Roof` 格定义可种植高台，`Backdrop = Roof` 同时让背景与视角匹配并自动套用原版屋顶坡度。想自己设计坡度时直接设置 `Slope`（例如 `ModMapSlope.FromColumns(...)` 生成从左到右递增/递减的斜坡，或逐格 `CellYOffsets` 做阶梯高台）；植物、僵尸、小推车、格位命中与高亮会自动跟随，其他 MOD 用 `ModMapSlopeApi` 查询。斜坡只负责垂直偏移，不改变水平格宽与行高；坡度很大时相邻格可能重叠，建议先小幅度验证。
- **缩小地图**：例如 7×5 屋顶地图的 7 列之外全部被清空为 `None`，格子和种植命中只作用于已定义范围；但原版整张背景仍展示完整场景，右侧未使用区域只是不可操作，不会自动裁掉。用自定义 `BackgroundArtId` 可以自行让背景构图匹配实际可玩区域。
- **空白或泥土地**：`None`/`Dirt` 不可种植，但行高、背景仍按整张地图设置。只含 `None` 的行属于不可用行；混合 `None` 与其他地形的行仍是普通/泳池行，只是空位不可种。
- **场景细节**：墓碑、花盆、装饰、波次与其他交互由其它 API 提供；本 API 的可选 `OnReady` 是合适的接入点。具体可用方法取决于当前加载的扩展 MOD。

## 运行时与热重载

- 地图状态按 `Board` 跟踪；进入新关卡时清除旧棋盘状态，再按隐藏关卡重新应用地图。原版关卡不会被本注册表改写。
- 覆盖注册同一 Id 时旧定义变为非活动；已经启动的棋盘继续使用启动时取得的地图条目，后续进入新关卡时使用新定义。
- `UnregisterByOwner` 会移除地图定义与隐藏关卡，典型调用者是 MOD 卸载/热重载流程，业务 MOD 一般无需自己调用。
- 注册本身无头可测；示例菜单启动需要有运行中的游戏界面。

## 自检与示例

- 引擎自检 `ModMapSelfTest` 覆盖默认尺寸、格数/枚举/列数/行数校验、Id 归属、隐藏关卡、覆盖、清理、应用到棋盘后的地形/背景/几何和回退，以及坡度（`ModMapSlope` 构造与校验、显式坡度坐标/连续插值/反查/格位高亮、原版屋顶纳入统一坡度模型、坡度感知格子拾取 `TryPickCell`、直射子弹下坡跟随/上坡撞坡规则）等，`--mod-verify` 会执行。
- 可运行示例见 [CustomMapDemo](../Mods/Samples/CustomMapDemo/README.md)：`lantern_pool` 为标准 9×6 原生泳池主题，`roof_garden` 为 7×5 窄屋顶。
- 构建并部署示例：

```powershell
pwsh -NoProfile -File tools\build_mod_samples.ps1 -IncludeSamples
```

部署完成后在游戏内打开 MOD 菜单 → 「自定义地图示例」页，即可看到两个入口。鼠标/触屏进入关卡后，可按格子类型在原版规则下种植；自定义地图为场景扩展，不含自动波次与通关流程。
