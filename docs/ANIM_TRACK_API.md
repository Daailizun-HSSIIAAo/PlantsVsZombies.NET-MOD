# 动画轨道控制 API（`ModAnimTrackApi` / `ModTrackRule`）

面向僵尸原型（含精英）、植物、带附件重动画的子弹等实体的通用 Reanimation 轨道门面。  
隐藏通过将 `ReanimatorTrackInstance.mRenderGroup` 置为 `-1` 实现（与原版锥桶/断臂显隐同构）；不删除轨道、不修改固定 100 槽结构。

## 实体与轨道解析

- `Zombie`：`mBodyReanimID`、`mSpecialHeadReanimID`、`mMoweredReanimID` 及其附件链。
- `Plant`：`mBodyReanimID`、`mHeadReanimID/2/3`、`mBlinkReanimID`、`mLightReanimID`、`mSleepingReanimID` 及附件链。
- `Projectile`：自身挂接的附件链（如火焰挂件）。
- 精确轨道名在首个命中的重动画操作；前缀轨道名在所有命中的重动画/轨道操作。轨道名大小写不敏感。
- 所有方法失败返回 `false`（或查询返回 `null/-1/false`），并在 `mods_log.txt` 写 `[AnimTrack]` 日志，不向 MOD 抛异常。

## 运行时 API

```csharp
// 查询
ModAnimTrackApi.TrackExists(entity, "anim_cone");
ModAnimTrackApi.IsTrackShowing(entity, "anim_cone");
ModAnimTrackApi.GetTrackRenderGroup(entity, "anim_cone"); // -1=隐藏/未知，其他=组号

// 显隐
ModAnimTrackApi.HideTrack(entity, "anim_hair");
ModAnimTrackApi.ShowTrack(entity, "anim_hair");
ModAnimTrackApi.HideTrackPrefix(entity, "anim_hair");
ModAnimTrackApi.ShowTrackPrefix(entity, "anim_hair");
ModAnimTrackApi.ShowOnlyTrack(entity, "anim_cone");

// 分层（实体实际绘制的组号取决于实体 Draw：普通僵尸常用 0/1/3，Boss 另有 4-8）
ModAnimTrackApi.SetTrackRenderGroup(entity, "anim_cone", 1);
ModAnimTrackApi.SetTrackRenderGroupPrefix(entity, "anim_", 3);

// 图像更换：artId 可为本 MOD 注册美术 Id，或原版图集 Id 如 "IMAGE_REANIM_ZOMBIE_CONE2"
ModAnimTrackApi.SetTrackImageOverride(entity, "anim_cone", "IMAGE_REANIM_ZOMBIE_CONE2");
ModAnimTrackApi.GetTrackImageOverride(entity, "anim_cone"); // MOD 美术返回 Id；原版图集覆写不可反查返回 null
ModAnimTrackApi.SetTrackImageOverride(entity, "anim_cone", null); // 清除覆写

// 播放控制
ModAnimTrackApi.PlayTrackAnimation(entity, "anim_cone", ReanimLoopType.REANIM_LOOP, blendTicks: 5, animRate: 20f);
ModAnimTrackApi.SetTrackFrames(entity, "anim_cone");
ModAnimTrackApi.SetTrackTruncateDisappearingFrames(entity, "anim_cone", false);
ModAnimTrackApi.SetAnimRate(entity, 18f);
ModAnimTrackApi.SetLoopType(entity, ReanimLoopType.REANIM_LOOP);

// 颜色通道（不提供单轨 alpha；可用颜色/整体着色替代）
ModAnimTrackApi.SetTrackColor(entity, "anim_cone", new SexyColor(255, 120, 80));
ModAnimTrackApi.SetColorOverride(entity, new SexyColor(200, 220, 255));

// 附件：把 childEntity 的主重动画挂到 parentEntity 指定轨道；Detach 只解除挂接
ModAnimTrackApi.AttachReanimToTrack(parentEntity, "zombie_flaghand", childEntity, dx: 0, dy: 0);
ModAnimTrackApi.DetachReanimFromTrack(parentEntity, "zombie_flaghand");
```

说明：

- `HideTrack` = 渲染组 `-1`；`ShowTrack` = 渲染组 `0`。
- 植物每帧会重套形态/状态着色，`SetColorOverride` 对植物可能被下一帧覆盖；需要稳定单轨色时优先 `SetTrackColor`。
- 运行时单体覆盖是临时状态，不入存档；MOD 可在 Behaviour 回调或 `UIDraw` 中重施加。
- 图像覆写优先查 `ModArtRegistry`，其次原版 `AtlasResources` 图集字符串；均失败时不修改现有覆写并记日志。
- 附件挂接要求父轨道尚无附件、子重动画未是附件且不是父重动画本身；解除后子重动画不再标为附件，实体自身更新/生命周期仍由其所有者管理。

## 真正自定义的新增僵尸 / 新增植物动画（`ModEntityAnimationApi`）

新增僵尸/植物不再只能复用原版 `ZombieType`/`SeedType` 的整套外观：可先通过 `ModReanimRegistry`（JSON / XNB / legacy `.reanim` / `.compiled`）注册任意自定义重动画，然后在定义里用 `Animations` 替换主体并挂接多个附件；也可以直接引用原版 `ReanimationType` 名（如 `REANIM_SNOWPEA`、`REANIM_CABBAGEPULT`）作为主体或附件。

```csharp
// 1) 自定义重动画可来自 ModReanimRegistry.RegisterReanimFromJson / RegisterReanimFromFile / RegisterReanimFromXnbFile
// id 在定义里可写本地 Id（按原型 Owner 解析）或完整 "owner:local"。
ModZombieArchetypeDefinition def = new ModZombieArchetypeDefinition
{
    Id = "frost_knight", Name = "霜甲僵尸", BaseZombieType = 0,
    AlmanacVisibility = ModAlmanacVisibility.Auto, // 普通新僵尸默认显示；精英默认隐藏
    Animations = new List<ModEntityAnimationBinding>
    {
        // ParentTrack 为空：替换 zombie.mBodyReanimID 的主体定义（保留存活对象/位置/渲染顺序）
        new ModEntityAnimationBinding { ReanimationId = "REANIM_ZOMBIE", PlayTrack = "anim_idle" },
        // 也可以替换为自定义重动画：new ModEntityAnimationBinding { ReanimationId = "my_mod:frost_knight_body", PlayTrack = "anim_idle" },
        // ParentTrack 非空：把动画作为附件挂到主体/附件轨道
        new ModEntityAnimationBinding
        {
            ParentTrack = "anim_head1", ReanimationId = "REANIM_SNOWPEA",
            OffsetX = 65, OffsetY = -8, RotationDegrees = 11.46f, ScaleX = -1f, ScaleY = 1f,
            PlayTrack = "anim_head_idle", LoopType = ReanimLoopType.REANIM_LOOP
        }
    },
    TrackRules = new List<ModTrackRule>
    {
        // 保留 anim_head1 轨道用于绘制附件，仅把原版僵尸头图片换成空白
        new ModTrackRule { TrackName = "anim_head1", ImageOverrideId = "IMAGE_BLANK" },
        new ModTrackRule { TrackName = "anim_hair", Hide = true }
    }
};
ModContentRegistry.RegisterZombieArchetype(def);

// 新增植物同样可替换主体、挂接自定义/原版头部或武器重动画（PlantDefinition.Animations）
ModPlantDefinition plant = new ModPlantDefinition { Id = "frost_flower", Name = "霜甲花", VisualSeedType = 0 };
plant.Animations = new List<ModEntityAnimationBinding>
{
    new ModEntityAnimationBinding { ReanimationId = "my_mod:frost_flower_body", PlayTrack = "anim_idle" },
    new ModEntityAnimationBinding { ParentTrack = "anim_head", ReanimationId = "my_mod:frost_orb", PlayTrack = "anim_spin", ScaleX = 0.8f, ScaleY = 0.8f }
};
ModContentRegistry.RegisterPlant(plant);
```

`ModEntityAnimationBinding` 字段：

| 字段 | 含义 |
|---|---|
| `ReanimationId` | `ModReanimRegistry` 注册的自定义重动画 Id，或原版 `ReanimationType` 名（大小写不敏感，如 `REANIM_CABBAGEPULT`） |
| `ParentTrack` | 空=替换主体；非空=挂到实体主体的该轨道名（如 `anim_head1`、自定义主体里的任意挂点轨道） |
| `OffsetX / OffsetY` | 附件相对挂点的偏移 |
| `ScaleX / ScaleY` | 附件缩放，默认 `1`；可负值镜像（原版植物头常用 `ScaleX=-1`） |
| `RotationDegrees` | 附件旋转角度（度） |
| `PlayTrack` | 初始播放轨道；空时优先 `anim_idle`、其次 `anim_walk`、再退回首轨/原版逻辑回退 |
| `LoopType` | `REANIM_LOOP`（默认）/ 单次 / 单次保持等原版 `ReanimLoopType` |
| `AnimRate` | 播放速度；`0` 使用注册重动画的原生 FPS |

定义级生命周期：

- 僵尸：`ApplyZombieArchetype`（刷出、变形、读档重施加）先应用 `Animations` → 再 `TrackRules` → 防具/Behaviour；子精英 `Animations` 为空时沿父链继承最近父级的列表，`TrackRules` 仍只应用自身定义。
- 植物：`InitPlant`（种下/初始化/读档恢复）应用 `Animations` 后再应用 `TrackRules`。
- 主体替换会移除旧的原版特殊头/原版植物的独立头、闪烁、光照、睡眠重动画，并销毁旧主体轨道上的旧附件；二次替换会回收轨道实例。
- 多附件按 `Animations` 列表顺序挂接；重复的主体绑定只取第一条，重复挂同一父轨道会先断开旧附件再挂新附件。
- 失败安全降级：动画 Id 不存在、父轨道不存在、目标不是 `Zombie/Plant` 返回 `false` 并写 `[EntityAnim]` 日志，不抛异常；无效绑定不影响原版主体渲染。
- 既可在运行时调用 `SetBodyAnimation/AttachAnimation` 动态换装；`ModAnimTrackApi` 的所有轨道显隐/换图/颜色/播放/查询（含 `GetTrackNames(entity)`、`GetAnimationTrackNames(id)`）随后都可作用于自定义主体及附件链。

AddAll 构建器对应流式方法：

```csharp
AddAll.Content.Zombie("frost_knight").Name("霜甲僵尸").Base(0)
    .BodyAnimation("my_mod:frost_knight_body", "anim_idle")
    .AttachAnimation("anim_head1", "REANIM_SNOWPEA", dx: 65, dy: -8, playTrack: "anim_head_idle", scaleX: -1f, scaleY: 1f, rotationDegrees: 11.46f)
    .Register();

AddAll.Content.Plant("frost_flower").Name("霜甲花")
    .BodyAnimation("my_mod:frost_flower_body", "anim_idle")
    .AttachAnimation("anim_head", "my_mod:frost_orb", playTrack: "anim_spin", scaleX: 0.8f, scaleY: 0.8f)
    .Register();
```

运行时直接控制：

```csharp
ModEntityAnimationApi.SetBodyAnimation(zombieOrPlant, "my_mod:body", "anim_idle");
ModEntityAnimationApi.AttachAnimation(zombieOrPlant, "anim_head1", "REANIM_CABBAGEPULT", dx: 55, dy: -5, playTrack: "anim_idle", scaleX: -1f, scaleY: 1f, rotationDegrees: 11.46f);
ModEntityAnimationApi.ApplyBindings(zombieOrPlant, bindings, ownerId);
ModAnimTrackApi.GetTrackNames(entity);
ModAnimTrackApi.GetAnimationTrackNames("my_mod:body");

// 只操作某个挂点上的附件重动画（避免 PlayTrackAnimation 先命中主体同名轨道）
bool hasThrow = ModEntityAnimationApi.AttachmentTrackExists(zombie, "anim_head1", "anim_shooting");
string[] headTracks = ModEntityAnimationApi.GetAttachmentTrackNames(zombie, "anim_head1");
ModEntityAnimationApi.PlayAttachmentAnimation(zombie, "anim_head1", "anim_shooting", ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, 35f); // 投手投掷动作
ModEntityAnimationApi.PlayAttachmentAnimation(zombie, "anim_head1", "anim_idle", ReanimLoopType.REANIM_LOOP, 20, 12f); // 播完恢复待机
```

附件层播放说明：`PlayAttachmentAnimation` 只对主体 `ParentTrack` 挂点上的直接附件生效，不会命中僵尸身体上同名的 `anim_idle` 等轨道；`animRate=0` 沿用附件当前速率/原生 FPS。原版投手植物的 `REANIM_CABBAGEPULT / REANIM_KERNELPULT / REANIM_MELONPULT / REANIM_WINTER_MELON` 原生带 `anim_shooting` 投掷动作层和 `anim_idle`；Behaviour 可按原版节奏（约卷心菜32、玉米30、西瓜/冰西瓜36 tick）先播放 `anim_shooting`，到出手帧再生成子弹，然后切回 `anim_idle`。这只继承原版**投掷动画**；自定义子弹的飞行轨迹仍由子弹/弹道行为决定（默认直线或自定义 `ModProjectileBehaviour`）。

**动画对齐发射点：** `ModEntityAnimationApi.TryGetAttachmentWorldPoint(entity, parentTrack, localX, localY, out worldX, out worldY)` 把挂点附件自身重动画坐标系里的局部点（如植物发射口/投掷篮偏移）经附件矩阵（已包含头部 `OffsetX/Y`、`RotationDegrees`、`ScaleX/Y` 与动画姿态）换算为棋盘像素位置；Behaviour 可据此计算 `ctx.FireProjectile(type, (int)(worldX - ctx.X), (int)(worldY - ctx.Y))`，让子弹从动画中的口腔/投掷篮发出而不是固定偏移。示例新植物僵尸的 `FireLocalX/FireLocalY` 参考原版植物发射口：寒冰/双发 `(24,-33)`、卷心菜 `(5,-12)`、玉米 `(19,-37)`、西瓜/冰西瓜 `(25,-46)`。

**读档后附件朝向/镜像稳定性：** 原版附件（植物头挂在 `anim_head1` 等）的偏移/镜像/旋转参数在 `AttachAnimation/ApplyBindings` 时登记；`Zombie.UpdateReanim` 每帧调用 `ModEntityAnimationApi.EnforceAttachmentTransforms` 将声明的变换矩阵写回 `AttachEffect.mOffset`，并立即用父轨道当前矩阵调用 `Attachment.SetMatrix` 合成到子重动画 `mOverlayMatrix`；读档 `ApplyLoadedTrackRules` 重施绑定后也立即执行。读档重建/暂停预览不会继续使用未镜像的旧 overlay，`ScaleX=-1` 的植物头保持朝左。原版植物头僵尸使用独立 `mSpecialHeadReanimID` 且不经过 MOD 重施绑定/替换主体，所以没有此问题。

**运行时实时调参：** `ModEntityAnimationApi.SetAttachmentTransform(entity, parentTrack, offsetX, offsetY, rotationDegrees, scaleX, scaleY)` 支持 float 小数像素偏移，实时修改已挂接附件的偏移/旋转/缩放并立刻写回 offset、合成子重动画 overlay；缩放传负值可镜像。配套 `SetAttachmentColor(entity, parentTrack, color)` 可在若干帧内单独给附件高亮着色（逐帧维护，不会被父体传播色覆盖）。

**任意身体轨道运行时调节：** `ModAnimTrackApi.GetPrimaryTrackNames(entity)` 列主体重动画全部轨道；`SetPrimaryTrackTransform(entity, trackName, offsetX, offsetY, rotationDegrees, scaleX, scaleY)` 只对主体中指定轨道叠加运行时局部变换（`mTransX/Y` 偏移、`mSkewX/Y` 叠加旋转角度、`mScaleX/Y` 乘缩放，围绕轨道自身原点），不修改重动画定义/存档，`ReanimatorTrackInstance.Reset` 对象池复用时自动清除；`ResetPrimaryTrackTransform(entity, trackName)` 清除该轨道调节。它可单独调节躯干、手臂、腿、`anim_screendoor`、`anim_bucket` 等任何轨道，与附件整体调节互补。

**显眼部位高亮：** `ModAnimTrackApi.BeginPartHighlight(entity, partName, isAttachmentPart, SexyColor color)` / `EndPartHighlight(entity)`：快照所有主体轨道渲染组、轨道色与附件颜色，临时隐藏其它全部主体轨道，只保留选中附件挂点或单个身体轨道并以高饱和颜色（官方调节器用亮品红 `255,0,210`）着色约3秒后恢复；原生防具可视化维护在该期间暂停以免干扰隔离。`ModUIApi.SetListItems(handle, items, selectedIndex)` 支持原地更新列表内容并重置滚动，不销毁控件，避免触摸拖动被重建打断。

官方独立工具 MOD **`head_tuner`（动画部件可视化调节器）** 使用以上 API：从 MOD 功能进入 `SuppressZombieWaves=true` 的空白草坪，提供僵尸类型列表、可调部位列表（`[附件]`整体附件 + `[身体]`主体每个轨道，选中黑色高亮约3秒）、精度0.01/0.05/0.1/1.00步进、中文左移/右移/上移/下移面板按钮，并可将参数输出到 `Mods/head_tuner/head_tuner_values.txt`；界面文字统一使用内置思源宋体（Noto Serif SC Regular，SIL OFL 1.1，许可全文 `art/fonts/OFL.txt`）。详见 [Mods/Official/Tools/headTuner/README.md](../Mods/Official/Tools/headTuner/README.md)。

## 自定义子弹抛射（抛物线）与旋转动画

`ModProjectileDefinition` 新增原生抛物线弹道字段，不使用脚本逐帧硬改坐标，而是复用引擎的 `MOTION_LOBBED` 物理与碰撞/落地/格子高度处理：

| 字段 | 默认 | 含义 |
|---|---:|---|
| `Lobbed` | `false` | `true` 启用自动瞄准的反阵营抛物线弹道；默认关闭，既有直线子弹不受影响 |
| `LobFlightTicks` | `120` | 到目标的标称水平飞行 tick，水平速度 `distance / ticks` |
| `LobRiseSpeed` | `7` | 初始上抛速度绝对值（`mVelZ` 初始为负向上） |
| `LobGravity` | `0.115` | 每 tick 垂直加速度（正数向下）；与 RiseSpeed 决定弧度/滞空 |
| `LobLandingHeight` | `-25` | 下降阶段开始检查碰撞的 `posZ` 高度阈值（越接近 0 越低） |
| `LobTargetOffsetX / Y` | `0` | 自动目标落点的像素偏移/高度差修正 |
| `LobFallbackDistance` | `700` | 本行没有目标时的水平兜底落点距离（FromZombie 向左，否则向右） |
| `InitialRotationDegrees` | `0` | 自定义子弹初始旋转角度（度） |
| `SpinDegreesPerTick` | `0` | 每 tick 旋转角速度（度；负值逆时针），由原版绘制管线旋转精灵 |

自动瞄准规则（初始化时快照，之后飞行中不追踪）：`FromZombie = true` 时瞄准同一行、位于发射点左侧最近的存活植物（排除死亡/其它行）；`FromZombie = false` 时瞄准同一行、位于右侧最近的存活僵尸。`LobTargetOffsetX/Y` 会叠加到目标点；随后在传递 `Behaviour.OnInitialize` 之前写入 `mMotionType = MOTION_LOBBED`、`mVelX/mVelY/mVelZ/mAccZ`，所以 Behaviour 可以读取或进一步覆盖速度。`FromZombie=true` 的自定义抛射物在下降至落地阈值后使用 `FindCollisionTargetPlant()` 命中植物并结算原版 `ModPlantDamageApi`；植物阵营抛射物走原版 `DoImpact(zombie)`，可继续带 Splash/Pierce/Lifetime 等数据字段。上升阶段（`mVelZ < 0`）不会误触碰撞；到 `LobLandingHeight` 后才开始检查并最终落地销毁。

```csharp
// 僵尸阵营投手子弹：自动向左抛向最近植物，并自旋翻滚
ModProjectileDefinition cabbage = new ModProjectileDefinition
{
    Id = "shot.cabbage", Name = "卷心菜子弹", VisualType = 0, Damage = 40, FromZombie = true,
    TintR = 120, TintG = 220, TintB = 120,
    Lobbed = true, LobFlightTicks = 120f, LobRiseSpeed = 7f, LobGravity = 0.115f, LobLandingHeight = -25f,
    InitialRotationDegrees = 30f, SpinDegreesPerTick = -1.5f
};
ModContentRegistry.RegisterProjectile(cabbage);
```

AddAll 构建器对应方法：

```csharp
AddAll.Content.Projectile("my_mod.lob_bomb").Name("抛射炸弹").Damage(60).FromZombie()
    .Lob(flightTicks: 120f, riseSpeed: 7f, gravity: 0.115f, landingHeight: -25f, targetOffsetX: 0f, targetOffsetY: 0f, fallbackDistance: 700f)
    .Spin(initialDegrees: 30f, degreesPerTick: -1.5f)
    .Register();
```

自定义原生自检 **14 passed**（「自定义子弹抛射行为自检」）：僵尸阵营自动瞄准左侧最近植物、偏移/初速度/重力、前 10 tick 上升抛物线且 posZ 变负、初始旋转与角速度、无目标兜底距离、植物阵营自动瞄准右侧最近存活僵尸、Lob 初始化早于 `Behaviour.OnInitialize`、定义字段。

**自定义子弹外观（VisualType）：** `ModProjectileDefinition.VisualType` 支持原版对应子弹图像：`0` 豌豆、`1` 冰豌豆、`2` 卷心菜、`3` 西瓜、`5` 冰西瓜、`7` 星星、`8` 仙人掌刺、`9` 篮球、`10` 玉米粒、`12` 黄油；不再只显示豌豆/冰豌豆。`TintR/G/B=255` 时保持原图本色。

**行标记开关（`ModProjectileDefinition.IgnoreZombieRow`，默认 `false`）：** 原版与自定义子弹命中僵尸时沿用发射时写入的 `Projectile.mRow`，只判定 `zombie.mRow == projectile.mRow` 的本行僵尸（Boss 除外），即使弹体当前像素坐标与另一行僵尸矩形重叠也不会命中。将该字段设为 `true` 后，下列僵尸碰撞全部不再读取发射行标记，只看当前弹体矩形 `GetProjectileRect()` 与所有僵尸当前矩形 `GetZombieRect()` 的坐标重叠（仍保留受伤资格、星星/潜水等特殊规则、高地对伤害范围的过滤等非行判定）：直接命中 `FindCollisionTarget()`、僵尸豌豆的心灵控制僵尸目标 `FindCollisionMindControlledTarget()`、溅射 `IsZombieHitBySplash()`（不再限制与弹体行相差 ≤1，也不限制火焰球必须同行）。适合斜向、曲线、传送、换行或逐帧自定义轨迹子弹。AddAll 对应 `.IgnoreZombieRow(true)`；未设置时完全保持原版只打本行行为。该开关控制的是**命中僵尸**；僵尸阵营子弹命中植物仍按植物行逻辑。引擎 `ModProjectileLobSelfTest` 扩为 **14 passed**，包含默认同行限制与开启后跨行坐标命中、溅射、心灵控制目标回归断言。

**自定义子弹图像（`VisualArtId`）：** `ModProjectileDefinition.VisualArtId` 可填本 MOD 注册的美术 Id（`ModArtRegistry.RegisterArt` 的 PNG/JPEG 图集，或原版 `IMAGE_*`/资源包图像）。非空且能解析时优先于 `VisualType`；解析失败自动回退 `VisualType`。`VisualFrameCount` 指定横向帧列数（默认1，最多256），`VisualFrameTicks` 指定每帧持续 tick（默认1），即可播放逐帧动画。AddAll：`.CustomImage("my_mod.shot_art", frameCount: 4, frameTicks: 4)`。

```csharp
// art/images/shots.png 可为 4 帧横向图集（FrameWidth/Height 配好）
ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "shot_art", Name = "飞弹图集", Path = "shots.png", FrameWidth = 48, FrameHeight = 48, FrameCount = 4 });
ModProjectileDefinition shot = new ModProjectileDefinition { Id = "my_mod.custom_shot", Name = "自绘飞弹", Damage = 30, FromZombie = true, VisualArtId = "shot_art", VisualFrameCount = 4, VisualFrameTicks = 4 };
ModContentRegistry.RegisterProjectile(shot);
```

**选卡界面右侧僵尸预告（普通新僵尸 + 系统2精英预览）：** 预告自动读取实际波次计划：`CutScene.PlaceStreetZombies` 统计 `Board.mModWaveArchetypes` 中会出的自定义普通原型并按比例在右侧街景实例化（应用自定义重动画/头部/防具），占位宿主槽位不会重复计入原版僵尸；一般无需手动注册。`ModLevelDefinition.PreviewZombieArchetypeIds` / `ModLevelRegistry.RegisterPreviewZombies` 仅保留为旧的手动补充规则（已经由实际计划自动展示的 Id 自动跳过）。官方 `elite_waves` 注册 `EliteWavesApi.PreviewEliteResolver`：对每个预告僵尸按**系统2**机制用当前配置的 `1/N` 概率判定，命中后从本关允许池中按 `ZombieWeight / ElitePoints`（注册固定权重 / 原始精英点数）选一个同基础原型精英，以该精英原型展示（仅预览，不改实际波次计划/不占系统1队列；权重<=0的精英不在池中）。未命中保持普通/自定义基础原型。

### 任意自定义轨迹（sin / cos / 螺旋 / 追踪等）

抛物线之外，可给 `ModProjectileDefinition` 设置轨迹回调，由引擎每 tick 接管位移：

```csharp
public ModProjectileTrajectory Trajectory;                 // 面向对象轨迹对象（优先）
public Action<ModProjectileContext> TrajectoryInitialize; // 委托模式：初始化一次
public Action<ModProjectileContext> TrajectoryUpdate;     // 委托模式：每 tick 设置最终坐标
```

或继承 `ModProjectileTrajectory`：

```csharp
public abstract class ModProjectileTrajectory
{
    public virtual void OnInitialize(ModProjectileContext theCtx) { }
    public abstract void OnUpdate(ModProjectileContext theCtx);
}
```

回调上下文新增/可用成员：`OriginX / OriginY / OriginZ`（初始化瞬间坐标）、`X / Y / Z`（当前位置，`Z` 对应高度偏移 `mPosZ`，负值向上）、`Age`（当前 tick）、`FromZombie`、`Timer/Timer2/CustomFloat/Data`（每发子弹独立状态）。在 `TrajectoryUpdate` 中直接写 `ctx.X/Y/Z` 即为最终位置；引擎在 `Behaviour.OnUpdate` 之后执行轨迹回调，再提交 `mX=(int)X`、`mY=(int)(Y+Z)` 并调用原版 `CheckForCollision()`（支持僵尸/植物命中、Pierce、Splash、离屏销毁等），**不再叠加原生直线位移或 Lob 物理**。若同时配置 `Lobbed` 与自定义轨迹，自定义轨迹优先。

```csharp
// 正弦横向蛇形弹（僵尸阵营向左飞，Y 不变；Z 高度呈 sin 曲线）
ModProjectileDefinition sine = new ModProjectileDefinition
{
    Id = "shot.sin_wave", Name = "正弦弹", VisualType = 1, Damage = 20, FromZombie = true,
    TrajectoryUpdate = ctx =>
    {
        int t = ctx.Age;
        ctx.X = ctx.OriginX - 5f * t;
        ctx.Y = ctx.OriginY;
        ctx.Z = (float)(Math.Sin(t * Math.PI / 10.0) * 40.0);
    }
};

// 余弦双曲线 / 水平+竖直复合轨迹对象
public sealed class CosineTrajectory : ModProjectileTrajectory
{
    public override void OnUpdate(ModProjectileContext ctx)
    {
        int t = ctx.Age;
        ctx.X = ctx.OriginX - 3f * t;
        ctx.Y = ctx.OriginY + 2f * t;
        ctx.Z = (float)(Math.Cos(t * Math.PI / 12.0) * 25.0);
    }
}
```

AddAll：`.Trajectory(ctx => { ... })` 或 `.Trajectory(cosineTrajectory)`。轨迹自检 **4 passed**：委托初始化/更新、`ModProjectileTrajectory` 子类、`Origin` 与 `Age`、sin Z 曲线逐 tick 位置（tick5 到峰值、tick10 回0）、cos 复合移动、像素坐标提交、优先于 `Lobbed`。

## 定义级规则 `ModTrackRule`

```csharp
def.TrackRules = new List<ModTrackRule>
{
    new ModTrackRule { TrackName = "anim_hair", Hide = true },
    new ModTrackRule { TrackName = "anim_cone", RenderGroup = 1, HasTrackColor = true, TrackColorR = 220, TrackColorG = 180, TrackColorB = 140 },
    new ModTrackRule { TrackName = "anim_cone", ImageOverrideId = "IMAGE_REANIM_ZOMBIE_CONE2" },
    new ModTrackRule { TrackPrefix = "anim_eye", Hide = false },
    new ModTrackRule { TrackName = "anim_arm", PlayLoopType = ReanimLoopType.REANIM_LOOP, BlendTicks = 5, AnimRate = 18f }
};
```

- 字段：`TrackName` / `TrackPrefix`（二选一）、`Hide`、`RenderGroup`（非空优先于 Hide）、`ImageOverrideId`、`PlayLoopType`、`BlendTicks`、`AnimRate`、`HasTrackColor` 与 `TrackColorR/G/B`。
- `ModZombieArchetypeDefinition.TrackRules`：刷出/敌人在 `ApplyZombieArchetype` 时施加（在 `Behaviour.OnSpawn` 前，Behaviour 可再覆盖）；`TransformZombie` 走同一施加路径；读档恢复后重施加。
- `ModPlantDefinition.TrackRules`：植物初始化/种下时施加；形态切换不销毁重动画，规则持续有效；读档恢复后重施加。
- 同一轨道被多条规则命中时按列表顺序后者生效；未配置规则的路径零额外开销。
- 定义注销后既有实体保持已施加视觉，新刷出不再施加；运行时重载可重新注册。

## 示例 MOD

`Mods/Samples/AnimTrackDemo`（id `anim_track_demo`，仅 GitHub 示例，默认不部署）：

- 注册「裂甲路障」僵尸原型：`anim_cone` 图像替换为 `IMAGE_REANIM_ZOMBIE_CONE2`，隐藏 `anim_hair`。
- 若加载 `modmenu`，MOD 菜单内提供生成与切换路障轨显隐的调试入口。

## 自检

`LAWN.exe --mod-verify` 内置「动画轨道控制 API 自检」：**30 passed**，覆盖查询、单轨/前缀显隐、渲染组与 ShowOnly、图像缺失降级、单轨/整体色、变速/循环/播放/帧层、定义级规则、僵尸与植物施加、载档重施加、附件挂接脱离、卸载保持。

「自定义实体动画 API 自检」：**20 passed**，覆盖自定义重动画注册/轨道查询、`SetBodyAnimation` 替换僵尸与植物主体（保留 `mIsAttachment` 防止实体主体被 EffectSystem 在左上角重复绘制；按 `_ground` 是否存在选择行走层或回退 `mVelX` 位移；替换后重套 `Zombie.SetupReanimLayers` 并隐藏 `zombie_butter`，防止原版路障/铁桶/黄油等隐藏图层默认露出）、`AttachAnimation` 挂接自定义头部及偏移/镜像/旋转、附件层轨道查询与 `PlayAttachmentAnimation` 投掷层→待机层切换、二次替换回收旧轨道/旧附件、定义级 `Animations` 在 `ApplyZombieArchetype` / `InitPlant` 的集成、读档 `ApplyLoadedTrackRules` 先重施自定义主体/头部再施规则（修复读档后无头）、子精英继承、非法轨道/Id 安全拒绝。

**僵尸阵营自定义子弹命中植物特效：** `ModProjectileDefinition` 的 `PlantChillTicks`（命中植物后减速持续 tick，0 关闭）与 `PlantChillSpeedMultiplier`（默认0.5=半速）现在通过**真正的植物状态效果**实现：`ModStatusRegistry.ApplyPlantChill(plant, ticks, multiplier, source)` 施加内置状态 `ModStatusRegistry.PlantChillStatusId = "pvz:core.plant_chill"`（Target=Plant、SpeedMultiplier=0.5、默认300 tick、StackMode=Refresh、冰蓝着色 `Tint=140,205,255`）；其它倍率自动使用对应内置变体。减速由 `BeforePlantUpdate` 按状态速率降低 `Plant.Update` 频率，染色由状态系统施加并在过期/移除后还原；可用 `HasStatus/GetStatusStacks/RemoveStatus` 查询或清除。`SplashRadius / SplashDamage` 对 `FromZombie=true` 子弹命中同排邻近植物并附带同款状态减速。命中粒子/音效按 `VisualType` 区分：寒冰 `SNOWPEA_SPLAT`、卷心菜 `CABBAGE_SPLAT`、西瓜 `MELONSPLASH + FOLEY_MELONIMPACT`、冰西瓜 `WINTERMELON + FOLEY_MELONIMPACT + FOLEY_FROZEN`、玉米粒 `FOLEY_KERNEL_SPLAT`、黄油 `BUTTER_SPLAT + FOLEY_BUTTER`，其余 `PEA_SPLAT + FOLEY_SPLAT`。自定义主体替换后若僵尸在泳池行/进入水域会恢复原版 `Zombie_duckytube` 救生圈图层；自定义植物头僵尸死亡时摘下并销毁头部附件、不生成原版掉落头颅粒子。

**植物黄油状态（原版覆盖贴图）：** `ModProjectileDefinition.PlantButterTicks > 0` 时，僵尸阵营自定义子弹命中植物（及溅射目标）会调用 `ModStatusRegistry.ApplyPlantButter(plant, ticks, source)` 施加内置状态 `ModStatusRegistry.PlantButterStatusId = "pvz:core.plant_butter"`：Target=Plant、SpeedMultiplier=0（定身，`Plant.Update` 暂停）、默认400 tick、Refresh。`Plant.Draw` 在状态期间用原版 `IMAGE_REANIM_CORNPULT_BUTTER_SPLAT` 在植物上覆盖黄油贴图（不是简单染色）；过期/`RemoveStatus` 后消失。可用 `ModStatusRegistry.IsPlantButtered(plant)` 查询。

**投手抛物线命中矮植株：** 僵尸阵营 `FromZombie=true && Lobbed=true` 的抛物线子弹在下降阶段允许命中矮植株/贴地植物（小喷菇、海蘑菇、阳光菇、土豆雷、地刺、地刺王、睡莲、墓碑吞噬者、花盆等）；僵尸平直飞行的普通/自定义子弹仍按原版规则从它们上方飞过。

**投手命中伤害与溅射状态：** 自定义抛物线子弹落地时以 `ModProjectileDefinition.Damage` 为主目标伤害（至少1），并走 `DispatchProjectilePlantHit` 与僵尸子弹命中统计；`SplashRadius/SplashDamage` 以直接命中植物为中心对称生效：同排左右两侧及上下相邻一行、水平距离在半径内的存活植物都会立即受到溅射伤害，并立即施加配置的 `PlantChillTicks`（冰冻状态）或 `PlantButterTicks`（黄油定身）状态；不再只影响某一侧或延迟到后续 tick。引擎自检 `ModProjectileLobSelfTest` 扩为 **14 passed**，含西瓜/冰西瓜对主目标左右两侧邻格同时造成26溅射伤害、冰西瓜同时对三株植物立即施加 `pvz:core.plant_chill` 的回归断言。

**统一植物伤害与致命一击：** 僵尸子弹（平直/抛物线/溅射）、僵尸啃咬（`Zombie.EatPlant` 的两次 `TICKS_BETWEEN_EATS`）、植物状态 DoT 全部走 `ModPlantDamageApi.Apply`。植物生命扣到 **0** 也视为死亡：`Plant.Update` 改为 `mPlantHealth <= 0` 时调用 `Die()`，植物状态抑制/无更新次数时 `BeforePlantUpdate` 对 `<=0` 强制给1次更新兜底，修复子弹恰好把植物血量扣到0时卡住不死的问题；僵尸啃咬在同一统一入口后按其原逻辑立即判定击杀。

**对象池复用必须清理状态：** `Plant.Reset` / `Zombie.Reset` 调用 `ModStatusRegistry.ClearForReuse`，静默清空旧实例残留的状态列表、速度累积、染色覆盖，不发 Removed 事件；同时三者（含 `Projectile.Reset`）调用 `ModContentRegistry.ClearEntityRuntimeForReuse` 清空 MOD 行为上下文 Timer/Timer2/CustomFloat/Data/UseDefaultUpdate 与穿透子弹 HitZombies 记录。修复旧植物被冰弹/冰西瓜命中销毁后，其 `Plant` 对象回到对象池再被新种下的植物复用时继承旧的冰冻减速/染色（空地上新植物像被之前的弹道命中），并防止僵尸/子弹池复用继承旧状态或旧行为数据；同时自定义僵尸冰弹/西瓜落地空爆时不再对僵尸侧执行溅射（`FromZombie` 的植物溅射只在命中植物时由 `ApplyCustomZombiePlantHitEffects` 处理）。

**玉米投手原版挂件双层轨道：** `REANIM_KERNELPULT` 同时含 `Cornpult_kernal` 与 `Cornpult_butter` 轨道；Attach 后须默认隐藏 `Cornpult_butter`（示例通过 `TrackRules` 的 `TrackPrefix="Cornpult_butter", Hide=true`）。`ModEntityAnimationApi.SetAttachmentTrackPrefixRenderGroup(entity,parentTrack,prefix,renderGroup)` 可只切换挂件层：本次攻击投玉米粒时显示 `Cornpult_kernal` 隐藏 `Cornpult_butter`，抽中黄油时反过来显示黄油层，投出后恢复玉米粒层。示例玉米投手僵尸每次攻击 1/4 概率改用黄油子弹（`VisualType=12, Damage=40, PlantButterTicks=400, Lobbed=true`），否则仍为玉米粒子弹（`VisualType=10, Damage=20`）。

「自定义子弹抛射行为自检」：**14 passed**（范围见上节）。原版式抛物线物理与落地/碰撞/格子高度使用引擎 `UpdateLobMotion()` 真实路径；自动瞄准与旋转仅为初始化覆盖，无窗口环境未对真实关卡渲染逐帧目测。
