# MOD 种子包背景样式 API（ModSeedPacketStyleRegistry）

卡槽里的每一张种子包（也叫卡片/种子卡）通常由原生图集的一格绘制，里面同时印着背景边框和植物头像。`ModSeedPacketStyleRegistry` 允许 MOD 只接管**卡片本体的背景**：用一张自己的图集图片，或者在受限画布上用代码画圆角、渐变、花纹、职业边框等；植物头像、费用条、冷却遮罩、灰化和 Imitater 的绿色叠层仍由游戏原生流程绘制。

公开类型都在 `Lawn.Modding` 命名空间，属于共享程序集 `DotNETPvZ_Shared`。

- 完整示例：[Mods/Samples/SeedPacketStyleDemo](../Mods/Samples/SeedPacketStyleDemo/README.md)。
- 需要改的是原版 PNG 图集资源时，请使用 [美术 API](ART_FX_AUDIO_API.md)；本 API 面向运行时按规则给卡片换背景。

## 快速开始：用美术图替换普通卡背景

准备一张 81×53 的 PNG，放到 MOD 的 `art/images/` 下。示例注册它，并仅对非紫卡、非 Imitater 的卡启用：

```csharp
using Lawn;
using Lawn.Modding;

namespace MyCards
{
    public static class MyCardsMod
    {
        public static void OnModLoaded(ModInfo info)
        {
            ModArtRegistry.RegisterArt(new ModArtDefinition
            {
                Id = "sky_card",
                Name = "晴空普通卡面",
                Path = "sky_card.png",   // 相对于本 MOD 的 art/images/
                FrameWidth = 81,
                FrameHeight = 53,
                FrameCount = 1
            });

            ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
            {
                Id = "sky_normal",
                Name = "晴空·普通卡面",
                ArtId = "sky_card",
                FrameIndex = 0,
                Priority = 0,
                Match = delegate(ModSeedPacketContext ctx)
                {
                    return !ctx.IsPurpleCard && !ctx.IsImitater;
                }
            });
        }
    }
}
```

注册后进入任意使用标准种子包的关卡即可看到效果。`ArtId` 的本地名自动归属当前 MOD；图集加载/帧解析失败时返回原生卡面，不会让游戏崩溃。

## 快速开始：自绘背景并按卡种精确指定

`SeedTypes` 使用**原始** `PacketType`，适合给向日葵或某个紫卡单独做边框。自绘回调只负责背景，不要画植物头像；成功后引擎会补画。

```csharp
using Lawn.Modding;
using Microsoft.Xna.Framework;

// 放在 OnModLoaded 内：只给向日葵画暖色渐变，优先级压过其他通用规则。
ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
{
    Id = "sunflower_gold",
    Name = "向日葵·鎏金卡面",
    SeedTypes = new int[] { (int)Lawn.SeedType.SEED_SUNFLOWER },
    Priority = 20,
    Draw = delegate(ModSeedPacketCanvas canvas, ModSeedPacketContext ctx)
    {
        // 画一个简单的金色圆角内底、顶部亮线。坐标是卡片逻辑坐标，自动裁剪。
        canvas.FillRect(3f, 3f, canvas.Width - 6f, canvas.Height - 6f,
            new Color((byte)255, (byte)210, (byte)96, (byte)255));
        canvas.DrawRect(3f, 3f, canvas.Width - 6f, canvas.Height - 6f,
            new Color((byte)140, (byte)84, (byte)24, (byte)255), 1);
        canvas.FillRect(5f, 5f, canvas.Width - 10f, 2f,
            new Color((byte)255, (byte)245, (byte)196, (byte)180));
    }
});
```

示例工程里的 `DrawGradientCard` 还演示了用 `FillRect` 逐行画纵向渐变。画布坐标左上角为 `(0, 0)`，默认逻辑尺寸 81×53；所有形状都会被裁剪在卡片内，不需要自己处理缩放或 Graphics 变换。

## 生效范围

样式在 `SeedPacket.DrawSmallSeedPacket` 的**标准小种子包背景分支**接入：

- 进入自定义回调的条件是本次绘制 `theDrawBackground == true`，并且不是那几种特殊图案卡：`SEED_SLOT_MACHINE_SUN`、`SEED_SLOT_MACHINE_DIAMOND`、`SEED_ZOMBIQUARIUM_SNORKEL`、`SEED_ZOMBIQUARIUM_TROPHY`、`SEED_BEGHOULED_BUTTON_SHUFFLE`、`SEED_BEGHOULED_BUTTON_CRATER`。
- `I Zombie` 模式走原生 `DrawIZombieSeedPacket`，不使用本 API 的背景替换。
- 普通关卡卡槽、选卡界面等任何最终调用标准小种子包绘制且要求画背景的位置都共享同一套解析规则。
- 选卡界面右上角特殊的 Imitater 添加按钮也已接入 `DrawSmallSeedPacket`：会使用官方蓝/紫/金或 MOD 覆盖样式、绘制模仿者自身缓存头像，并保留原生绿色叠层；不再直接绘制旧版 `IMAGE_SEEDPACKETS` 第 48 格。
- `theDrawBackground == false` 时不会调用匹配；此时用 `CreateContext` 构造的上下文也返回无样式。
- 仅替换卡片本体背景；费用底条（`DrawCostBackground`）、费用文字、原生冷却/倒计时遮罩、种子关闭时的 `PercentDark` 覆盖、Imitater 的绿色透明叠层、卡片命中与交互都不变。**不要在 `Draw` 里重复画冷却/费用**。
- 换背景后原生整卡 cel 不会被绘制；成功后由引擎叠加植物头像，见下文。

## `ModSeedPacketContext`：匹配与绘制时的只读状态

普通绘制时由引擎填充；也可通过 `ModSeedPacketStyleRegistry.CreateContext(...)` 自行构造用于查询/测试或自绘预览。

| 属性 | 类型 | 含义 |
| --- | --- | --- |
| `PacketType` | `Lawn.SeedType` | 卡片槽里的原始卡种。Imitater 卡是 `SEED_IMITATER`；升级卡、紫卡按此值判断。`SeedTypes` 也是与它比较。 |
| `VisualSeedType` | `Lawn.SeedType` | 实际用于显示头像的视觉卡种，已经解析 Imitater、Lefteater 与自定义植物的 `visualSeedType`。 |
| `ImitaterType` | `Lawn.SeedType` | 原始 Imitater 模仿的卡种；非 Imitater 或未指定时为 `SEED_NONE`。 |
| `IsImitater` | `bool` | `PacketType == SEED_IMITATER`。 |
| `IsCustomPlant` | `bool` | 原始卡种是否注册为 MOD 自定义植物。 |
| `IsUpgrade` | `bool` | 原生 `Plant.IsUpgrade(PacketType)` 的结果。 |
| `IsPurpleCard` | `bool` | 非 Imitater，且 `PacketType >= SEED_GATLINGPEA`。这是原生费用底条使用的紫卡判定，不等同于“升级卡”。 |
| `PercentDark` | `float` | 传入的冷却/不可用压暗比例。标准卡片分底色、卡面、遮罩三趟绘制，背景回调通常收到 `0`；原生黑色冷却条单独绘制。 |
| `Grayness` | `int` | 当前灰化强度，`255` 为正常；小于 255 时颜色变暗。 |
| `DrawBackground` | `bool` | 本次是否要画卡片背景；为 `false` 时不会选择样式。 |
| `DrawCostBackground` | `bool` | 本次是否要画费用底条。 |
| `Width` / `Height` | `int` | 卡片逻辑尺寸；默认取原生图集 cel 宽高（当前为 81×53），画布使用同一尺寸。 |

`CreateContext` 的公开签名为：

```csharp
public static ModSeedPacketContext CreateContext(
    SeedType thePacketType, SeedType theVisualSeedType, SeedType theImitaterType,
    float thePercentDark, int theGrayness,
    bool theDrawBackground, bool theDrawCostBackground);
```

它是用于只读查询的构造入口，不会主动绘制。想预览某张卡的样式，可传 `theDrawBackground: true` 后调用 `ResolveStyle(ctx)`。

## `ModSeedPacketStyle`：样式定义

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `OwnerId` | `string` | 注册后填入调用者 owner。 |
| `Id` | `string` | 必填。本地名或属于自己的 `owner:local`；注册后规范化为 `owner:local`，不区分大小写。 |
| `Name` | `string` | 可选显示名；为空时使用本地 Id。 |
| `ArtId` | `string` | 可选背景美术 Id。本地名自动归属当前 MOD；填写其他 owner 前缀会被拒绝。美术本身应在 `Draw` 前已注册。 |
| `FrameIndex` | `int` | 当使用 `ArtId` 时的线性帧索引（行优先从 0 开始，默认 0），不能为负。超出总帧数时按总帧数夹取。 |
| `SeedTypes` | `int[]` | 可选的原始卡种筛选；`null` 或空数组表示不限。每个元素须 `>= 0`，存的是 `PacketType` 的整数枚举值。Imitater 填 `SEED_IMITATER`，不是被模仿卡种。 |
| `Match` | `Predicate<ModSeedPacketContext>` | 可选额外条件；若同时给了 `SeedTypes`，两者必须都满足。每次解析都会调用，应保持轻量，不要在里面改注册表或做重 I/O。 |
| `Priority` | `int` | 优先级，数值越大越优先，默认 0。 |
| `Draw` | `Action<ModSeedPacketCanvas, ModSeedPacketContext>` | 可选自绘回调。成功返回（正常结束）即视为已绘制；抛出异常会记日志并回退原生卡面。 |
| `IsActive` | `bool` | 注册表状态；被覆盖、注销或 owner 清理后为 `false`。 |

### ArtId、Draw 与头像

- **至少提供 `ArtId` 或 `Draw` 之一**，否则 `Register` 抛出 `ArgumentException`。两者同时提供时**优先且只调用 `Draw`**，不会在 `Draw` 异常时改用 `ArtId`；`Draw` 异常直接视为本次绘制失败。
- `ArtId` 模式把指定帧整幅缩绘到背景逻辑矩形，适合预先做好的卡框；`FrameIndex` 是按行优先的线性帧号（不是 `DrawArt` 的 `frame/row` 对）。
- `Draw` 模式在受限画布上绘制背景。回调正常返回后，引擎尝试叠加原生缓存的植物头像：
  - 取 `ctx.VisualSeedType` 对应的游戏缓存小图，按卡片尺寸居中、底部留少量边距；`SEED_SPROUT` 用原版万寿菊缓存图。
  - 头像不是从原版种子包 cel 中抠出的插画，不同卡片与背景融合时观感可能与原生略有差异；你无法在 `Draw` 中替换头像，只能改变背景。
  - 若头像缓存图不可用，背景仍然生效，只是可能没有头像。`VisualSeedType` 超出原生可显示范围（如没有有效视觉映射的自定义植物）时也不会画头像。
  - 选了 Imitater 的样式时，原始 `PacketType` 仍是 `SEED_IMITATER`，`VisualSeedType` 是实际显示的植物；绘制完成后原生绿色叠层照常覆盖。
- `Draw` 应只画背景；无需也不应再次绘制植物头像。

## `ModSeedPacketCanvas`：受限绘图画布

| 成员 | 签名与说明 |
| --- | --- |
| `Width` / `Height` | `int` 只读属性，卡片逻辑宽高。 |
| `FillRect` | `void FillRect(float x, float y, float w, float h, Color theColor)`：以卡片相对坐标填充矩形，超出卡片范围的部分自动裁剪。面积/坐标非法或透明 alpha 0 时忽略。 |
| `DrawRect` | `void DrawRect(float x, float y, float w, float h, Color theColor, int theThickness = 1)`：以 `FillRect` 画矩形边框；线宽小于 1 时按 1 处理。 |
| `DrawArt` | `bool DrawArt(string theArtId, float x, float y, float w, float h, int theFrame = 0, int theRow = 0, int theR = 255, int theG = 255, int theB = 255, int theA = 255)`：从已注册美术中取一帧绘制到目标矩形。 |
| `FillRoundedRect` | `void FillRoundedRect(float x, float y, float w, float h, float radius, Color theColor)`：绘制抗锯齿圆角实心矩形；`radius` 为逻辑圆角半径，自动限制在宽高一半内。 |
| `FillRoundedGradient` | `void FillRoundedGradient(float x, float y, float w, float h, float radius, Color top, Color bottom)`：绘制抗锯齿圆角纵向渐变，按物理像素行从 `top` 插值到 `bottom`，用于替代卡面背景。 |
| `DrawRoundedRect` | `void DrawRoundedRect(float x, float y, float w, float h, float radius, Color theColor, int theThickness = 1)`：绘制抗锯齿圆角内描边；与圆角填充共用相同半径与裁剪。 |
| `FillFramedRoundedGradient` | `void FillFramedRoundedGradient(float x, float y, float w, float h, float radius, Color top, Color bottom, Color frameColor, float frameInset = 1.25f, int frameThickness = 2, Color? innerHighlight = null, int innerHighlightThickness = 1, float innerHighlightGap = 0f)`：一步画圆角渐变、内缩深色圆弧外框、以及默认紧贴外框内侧的细内高光圈，用于仿原版卡面的内嵌双线轮廓。 |

`DrawArt` 细节：

- `theFrame` 是**图集列**、`theRow` 是**图集行**，从 0 开始；越界会被夹到可用行列范围。这与样式定义的线性 `FrameIndex` 不同。
- 纹理会按目标矩形缩放，被卡片边界裁剪的部分只绘制对应源子矩形。颜色通道 `0..255` 超出范围时截断；`theA <= 0` 或 Id 为空直接返回 `false`。
- Id 可以是自己的本地名、自己的 `owner:artId` 或可访问的原版 `IMAGE_*` 美术。读取时会短暂取得并释放美术引用；找不到图片、读取失败或异常返回 `false`，不抛出到调用方。
- 自绘如果希望自己贴图，可用 `DrawArt`；图片应先用 `ModArtRegistry.RegisterArt` 注册。文件不存在等注册错误会在美术注册/自检阶段暴露，不应假定任意文件路径可用。美术 API 的 `Path` 相对本 MOD 的 `art/images/`。
- `FillRoundedRect` / `FillRoundedGradient` / `DrawRoundedRect` 用圆角矩形的有符号距离覆盖率抗锯齿，边缘像素带部分 alpha，并在物理像素网格上绘制；不依赖受限画布只有整数矩形填充，也不会改动外层 Graphics 状态。`DrawRoundedRect` 的描边完全位于轮廓内侧。
- `FillFramedRoundedGradient` 是上述底层画笔的组合封装：先铺满 `radius` 外轮廓渐变；`frameInset` 让外框不压住最外沿的底色，外框描边从该路径向内侧生长；内高光圈的外沿再内缩 `frameInset + frameThickness + innerHighlightGap`，各层半径按内缩量同步减小。`innerHighlight` 传 `null`、透明色或线宽小于等于 0 时只画渐变和外框；`innerHighlightGap` 默认 `0`，内高光紧贴外框内沿；传正值才会留渐变间隙。颜色仍按画布 Grayness 压暗并保持 alpha。

颜色与灰化：

- 使用 `FillRect` / `DrawRect` / `DrawArt` 时，RGB 会按当前上下文亮度（`Grayness`；正常时若 `PercentDark > 0` 则为半亮）由画布统一压暗，alpha 不变。**不要预先再乘一次 `ctx.Grayness`**，否则会双重变暗；只需要选正常亮度颜色并相信画布。通过透明度叠加的高光也保持相同规则。
- 画布会保存并恢复游戏的绘制模式、颜色和着色状态；不会永久改动全局 Graphics。所有形状/贴图都被逻辑卡片范围裁剪，标准绘制和其他缩放场景（如 Scary Pot 的小卡）由引擎换算。
- 自绘回调每帧都可能运行，避免分配大对象、做磁盘 I/O、睡眠或修改注册表；只画静态背景/轻量几何。

## 匹配与优先级

对一次标准种子包背景绘制，注册表按以下顺序处理：

1. 若 `ctx.DrawBackground == false`，直接无匹配。
2. 将当前所有样式按 `Priority` **降序**排序；优先级相同则后注册者优先（内部递增注册顺序降序）。
3. 从高到低逐项检查：若该样式有非空 `SeedTypes`，`ctx.PacketType` 的整数值必须在列表中；若存在 `Match`，调用并必须返回 `true`。
4. 第一个同时通过筛选的样式生效；若 `Draw` 存在就调用它，否则使用 `ArtId` 绘制。若该样式绘制失败，**不会尝试下一个样式**，而是回退原生整张卡面。
5. `Match` 抛异常时记录日志并把此样式视为不匹配，然后继续检查下一个样式；若最终没有样式匹配则使用原生卡面。

因此给向日葵的专用样式需要比通用样式更高的 `Priority`；示例里通用晴空卡为 0、紫卡为 10、向日葵为 20。后注册的通用样式可以覆盖先注册的同优先级通用样式。紫卡判断、Imitater 判断可在 `Match` 中使用内置属性，不需要自己复制枚举阈值。

## 官方内置卡槽样式（无需 MOD 注册）

`ModOfficialSeedPacketStyles` 默认注册两个真实样式到同一个注册表，全部用 `FillFramedRoundedGradient` 实时绘制，不加载固定图片：

| 样式 Id | 匹配上下文 | 渐变/边框 |
| --- | --- | --- |
| `pvz:official_blue` | 非紫卡且非产阳光：`!IsPurpleCard && !IsSunProducer`（包括模仿普通植物的 Imitater） | 顶部 `RGB(108,184,238)` → 底部 `RGB(178,227,250)`，深蓝黑外框 `RGB(20,53,92)` |
| `pvz:official_purple` | 紫卡/升级卡（`IsPurpleCard`），以及模仿紫卡的原版 Imitater；原示例 `violet_premium` 的配色并入官方 | 顶部 `RGB(54,24,97)` → 底部 `RGB(139,82,211)`，深紫黑外框 `RGB(24,11,46)` |
| `pvz:official_gold_sun` | `IsSunProducer`（包括模仿向日葵、双子向日葵、阳光菇或自定义产阳光植物的 Imitater） | 顶部 `RGB(112,72,18)` → 底部 `RGB(255,207,83)`，深棕黑外框 `RGB(52,29,7)` |

两者圆弧半径均为 `9`，外框内缩 `1.25px`、线宽 `2px`；内圈为灰色 `RGB(168,172,180), alpha 190`、线宽 `1px`、`gap = 0` 紧贴外框。

`ModSeedPacketContext.IsSunProducer` 为只读语义属性：

- 原版向日葵 `SEED_SUNFLOWER`、双子向日葵 `SEED_TWINSUNFLOWER`、阳光菇 `SEED_SUNSHROOM` 为 `true`。
- MOD 自定义植物 `ModPlantDefinition.ProducesSun == true`，或其注册形态中 `SunProduction > 0`，为 `true`。
- Imitater 按被模仿的视觉植物判定：模仿向日葵为 `true`，模仿豌豆射手为 `false`。
- 普通植物与仅产金币的植物为 `false`。

官方规则：

- **紫卡/升级卡**：直接使用官方紫晶渐变，不再需要示例 MOD 注册 `violet_premium`；向日葵类产阳光卡如果同时满足紫卡/升级分类，仍优先用金色。
- **Imitater**：按被模仿植物获得官方蓝色、紫色或金色渐变；绘制完成后原生绿色半透明叠层照常覆盖，因此仍保留 Imitater 的绿色识别特征。Imitater 的 `PacketType` 是 `SEED_IMITATER`、`IsPurpleCard` 为 `false`，但官方主题解析会检查其 `VisualSeedType`；MOD 仍可用 `IsImitater` / `ImitaterType` / `VisualSeedType` 单独覆盖。

`ModOfficialSeedPacketStyles.TryGetOfficialTheme(ctx, out theme)` 可查询上下文应使用的官方主题；`ModOfficialSeedPacketStyles.Draw(canvas, theme)` 可在自己的样式里复用官方蓝色/金色背景。

### MOD 如何替换官方样式

官方三个定义的 owner 是保留值 `pvz`，优先级是 `BluePriority` / `PurplePriority` / `GoldPriority`（远低于普通 MOD 优先级）：

1. 通过公开 `ModSeedPacketStyleRegistry.Register` 注册自己的样式即可；任何正常优先级（默认 `0`）的匹配 MOD 样式都会先于官方内置被选中。
2. 替换普通蓝卡：注册一个普通卡 `Match` 或通配样式，绘制自己的背景。
3. 只替换紫色卡：`Match = ctx => ctx.IsPurpleCard`，或按 `VisualSeedType`/`ImitaterType` 精确限定。
4. 只替换金色产阳光卡：`Match = ctx => ctx.IsSunProducer`；若不想替换模仿产阳光植物的 Imitater，再加 `&& !ctx.IsImitater`。
5. 替换某张卡或渲染优先级更高的专用主题：提高 `Priority`，或把 `SeedTypes` 限定到目标卡。
6. 取消替换：调用自己的 `Unregister` / 由卸载清理；之后自动看到官方内置样式。
7. `pvz` 是保留 owner：MOD 不能用 `pvz:*` 作为自己的 Id，`UnregisterByOwner("pvz")` 返回 `0`，`Unregister("pvz:official_*")` 返回 `false`；官方样式不能被 MOD 删除，只能被更高优先级样式覆盖。

### 多个 MOD 同时修改同一张卡会怎样

解析顺序是确定的：

```text
Priority 降序 → 同 Priority 时注册顺序降序（后注册者胜出）
```

只有**第一个同时通过 SeedTypes 与 Match 的样式**会被选中并绘制，不会叠加多个 MOD 的背景，也不会按“专用优先于通用”自动排序；专用样式要稳定压过某个通用样式，应给它更高 `Priority`（或使用相同的优先级但确保更晚注册）。

若匹配到的高优先级样式 `Match` 抛异常，会记录日志并当作不匹配，继续检查下一个样式；若已选中的样式 `Draw` 抛异常，则本次绘制回退原生卡面，**不会**继续尝试下一优先级样式。`Unregister` 掉当前胜出者后，会自然回落到下一个匹配项；所有 MOD 样式都不匹配时才是官方内置蓝/紫/金兜底（Imitater 同样按官方主题绘制并叠加原生绿色）。

## 注册表 API 与生命周期

| 方法 | 返回值 | 说明 |
| --- | --- | --- |
| `Register(ModSeedPacketStyle style)` | 规范化后的同一定义对象 | 注册或覆盖样式；校验失败抛 `ArgumentException`，空定义抛 `ArgumentNullException`。 |
| `GetStyle(string styleId)` | `ModSeedPacketStyle` 或 `null` | 按 Id 查询；本地 Id 按调用方 owner 补全。 |
| `TryGetStyle(string styleId, out ModSeedPacketStyle style)` | `bool` | `TryGet` 风格查询。 |
| `GetStyles()` | `ModSeedPacketStyle[]` | 当前全部样式定义的快照。 |
| `Unregister(string styleId)` | `bool` | 只能注销调用方自己的样式；Id 不存在或属于别家时返回 `false`。 |
| `UnregisterByOwner(string ownerId)` | `int` | 清理该 owner 全部样式并返回数量；由引擎在卸载/热重载时调用。 |
| `CreateContext(...)` | `ModSeedPacketContext` | 构造只读上下文，供查询/测试/预览。 |
| `ResolveStyle(ModSeedPacketContext ctx)` | `ModSeedPacketStyle` 或 `null` | 只按优先级/条件选出样式，不绘制。注意 `ctx.DrawBackground` 必须为 `true`，否则返回 `null`。 |

命名、归属和覆盖规则：

- 样式 Id 的格式规则与地图一致：本地名或 `owner:local`，只能用自己的 owner 前缀；规范化后不区分大小写。覆盖同 Id 时旧定义的 `IsActive` 变为 `false`。
- 注册时会把 `ArtId`、`SeedTypes`、`Match`、`Draw`、`Priority` 等复制进内部条目，并记录注册顺序。之后修改原定义对象的字段**不会**改变已生效样式；更新时请修改并重新调用 `Register`。同一个定义对象以不同 Id 重新注册时，旧键会被移除，避免留下重复项。
- `ArtId` 不要求注册时已经存在（允许先注册样式后加载美术），但真正绘制时找不到图就回退原生。
- 美术与样式都按 owner 管理。`OnModUnloading` 可只重置示例自己的静态标志；引擎会自动清理样式（以及对已注册美术的 owner 清理），业务 MOD 通常无需手动 `Unregister`。若要在运行中临时关闭某样式，使用 `Unregister` 并可用同一或新定义重新注册。

## 原生外观的边界

- **替换范围**：只是标准小种子包的背景 cel。带太阳/钻石/奖杯/保龄球等特殊图标的卡不走此路径；I Zombie、边栏大图选卡/植物图鉴条目不是这里的背景替换目标。
- **植物头像不是自定义图片**：`Draw` 模式下系统统一叠加缓存植物图，无法通过背景回调替换为别的头像；若想整张卡连头像一起重绘，需要使用其他 UI 绘制机制或原版美术替换，而不是本 API。`ArtId` 模式同样会追加缓存头像；背景图不要自带头像，除非你刻意想要叠层。
- **冷却与价格**：原生黑色冷却/不可用条、费用底条和数字由外层继续绘制，会盖在自定义背景上；不要在自己背景中画它们，否则会重叠。
- **灰化**：颜色压暗由画布工具统一处理，原生的遮罩仍会绘制。本 API 不改变以上原生状态机。
- **性能**：`Match`/`Draw` 可每帧随界面刷新被调用，只做轻量判断和绘制；不要在其中修改 `ModSeedPacketStyleRegistry` 的集合或做阻塞工作。
- **异常隔离**：注册校验失败以异常告知开发错误；运行期匹配/绘制/美术错误会记录 `mods_log.txt` 并回退原生，不会破坏费用条与游戏主循环。

## 自检与示例

- 引擎自检 `ModSeedPacketStyleSelfTest` 覆盖上下文属性（普通/紫卡/升级/Imitater/自定义植物）、优先级与 Match/SeedTypes 组合、归属隔离、重新注册与清理、画布裁剪与灰化、缺失美术和回调异常回退等，会随 `--mod-verify` 执行。
- 可运行示例：[SeedPacketStyleDemo](../Mods/Samples/SeedPacketStyleDemo/README.md) 原本的普通蓝卡、紫卡、向日葵金色三套样式均已并入官方；示例现不再注册覆盖，并在 README 中展示如何注册自定义样式替换官方兜底。
- 构建并部署示例：

```powershell
pwsh -NoProfile -File tools\build_mod_samples.ps1 -IncludeSamples
```

部署后进入任意标准关卡，在卡槽/选卡界面即可观察普通卡晴空蓝背景、向日葵/阳光菇/双子向日葵金色渐变和紫卡/升级卡紫色渐变。Imitater 使用对应被模仿植物的官方蓝/紫/金主题，并覆盖原生绿色半透明叠层。验证以引擎自检报告和游戏实际渲染为准；该特性不依赖外部服务。
