# 植物僵尸加强（示例 MOD，`plant_zombie_plus`）

本示例只引用游戏项目并调用公开 API，不包含补丁类、不修改任何游戏源码；源码保留在 GitHub `Mods/Samples`，默认不部署，开发时用 `tools/build_mod_samples.ps1 -IncludeSamples` 构建。

## 内置原版资源覆盖：持铁门僵尸游泳（已修复普通僵尸不可见）

本 MOD 根目录携带 `assets/pvz/reanim/zombie.reanim`（原始 XML，约 4.5 MB），通过资源包的「覆盖原版资源」机制替换原版 `REANIM_ZOMBIE`，把文件放进 MOD 自身，不需要另装外部资源包：

```text
Mods/plant_zombie_plus/assets/pvz/reanim/zombie.reanim
```

该资源在 `zombie.reanim` 的 `anim_swim` 游泳帧区间为持门轨道补上有效帧/贴图：

- `anim_screendoor`：铁门本体（沿用原版三段损伤贴图切换）；
- `zombie_outerarm_screendoor`：持门外侧手臂；
- `zombie_innerarm_screendoor_hand`：持门内侧手。

**资源文件保留，原先普通僵尸不渲染的问题已在引擎侧修复。** 根因不是动画数据：raw XML 重动画定义在启动早期（`AtlasResources` 图集静态字段尚未就绪）就被构建并缓存，`ResourcePackManager` 当时查询 `IMAGE_REANIM_ZOMBIE_*` 全部得到 `null`，导致该定义下所有轨道（包括普通僵尸全身与铁门额外轨道）都没有图片可画。现已修复：

- `Reanimation.GetTransformAtTime` 在首次真正采样某帧时，若 `mImage == null` 且有 `mImageName`，延迟调用 `ReanimatorTransform.ExtractImages()` 从已加载的 `AtlasResources` 解析图集图片；后续帧直接复用已解析结果。
- `ResourcePackManager.ResolveReanimAssetsLocked` 不再对尚未加载的标准 `IMAGE_*` 图集名称提前做注定失败并输出“particle image not found”的查询，保留自定义非 `IMAGE_*` 图片的解析。

因此这份自定义 `zombie.reanim` 覆盖继续生效：普通僵尸、铁门僵尸及游泳动画都能正常显示，同时 MOD 的精英注册、防具、子弹与自检功能不受影响。

## 功能

### 1. 全部植物僵尸的手持防具精英

覆盖 **12 种基础植物僵尸**（原版 6 种植物头僵尸 + 本 MOD 新增 6 种），每种 3 个精英原型，共 **36 个**：

| 精英后缀 | 名称 | ElitePoints | 原版防具字段 | 耐久 |
|---|---|---:|---|---:|
| `.door` | 手持铁门 | **1** | `OriginalShieldType=SHIELDTYPE_DOOR`（原版铁门/护盾） | 1100 |
| `.bucket` | 手持铁桶 | **2** | `OriginalHelmType=HELMTYPE_PAIL`（原版铁桶/头盔） | 1100 |
| `.door_bucket` | 铁门铁桶 | **4** | 原版铁门护盾1100 + 原版铁桶头盔1100，伤害先经过铁门再经过铁桶 | 2200 |

铁门/铁桶不再注册或挂载示例自定义的 Hand 槽防具，而是直接使用原版僵尸的 `mShieldType/mShieldHealth` 与 `mHelmType/mHelmHealth`：拥有原版三段损伤贴图切换（铁门 `SCREENDOOR1/2/3`、铁桶 `BUCKET1/2/3`，分别在低于2/3与1/3耐久时换图）、原版格挡吸收/溢出伤害结算、掉落粒子与音效、持门手臂动画；读档恢复时会按保存的生命值恢复相应阶段。

原型 Id 形如 `plant_zombie_plus:elite.snow_pea.door`。原版植物僵尸基类：

- 豌豆射手僵尸 `ZOMBIE_PEA_HEAD`
- 坚果墙僵尸 `ZOMBIE_WALLNUT_HEAD`
- 火爆辣椒僵尸 `ZOMBIE_JALAPENO_HEAD`
- 机枪射手僵尸 `ZOMBIE_GATLING_HEAD`
- 窝瓜僵尸 `ZOMBIE_SQUASH_HEAD`
- 高坚果僵尸 `ZOMBIE_TALLNUT_HEAD`

防具通过 `ModArmorBehaviour` 在 `OnEquip/OnBreak` 调用公开 `ModAnimTrackApi` 显示/隐藏**本体重动画**里的门/桶轨道（`anim_screendoor`、`Zombie_outerarm_screendoor`、`Zombie_innerarm_screendoor*`、`anim_bucket`），破甲/卸下时恢复普通手臂。普通行走等姿态沿用原版轨道；泳池游泳姿态由本 MOD 内置的 `assets/pvz/reanim/zombie.reanim` 覆盖原版资源补齐，不注入代码。

### 2. 六种新增植物僵尸（可发射子弹）

均注册为普通新僵尸（`ElitePoints = 0`）。使用 `ModEntityAnimationApi` 的定义级 `Animations`：主体复用原版 `REANIM_ZOMBIE` 普通僵尸重动画，再把**对应原版植物重动画**作为头部附件挂到 `anim_head1`（原版轨道播放、偏移/旋转/镜像缩放；`TrackRules` 把原版僵尸头图替换为 `IMAGE_BLANK` 并隐藏头发/第二头轨道）。通过自定义 `PlantZombieRangedBehaviour`（`ModZombieBehaviour`）在左侧有植物时发射僵尸阵营自定义子弹：

| Id（本地） | 名称 | 原版动画基础 | 子弹 | 伤害 | 攻击方式 |
|---|---|---|---|---:|---|
| `new.snow_pea` | 寒冰射手僵尸 | `REANIM_ZOMBIE` 身体 + `REANIM_SNOWPEA` 头部 | `shot.snow_pea` 寒冰豌豆视觉/Chill | 20 | 150 tick 单发 |
| `new.repeater` | 双发射手僵尸 | `REANIM_ZOMBIE` 身体 + `REANIM_REPEATER` 头部 | `shot.repeater_pea` | 20×2 | 150 tick 一次攻击连续两发（间隔10tick） |
| `new.cabbage_pult` | 卷心菜投手僵尸 | `REANIM_ZOMBIE` 身体 + `REANIM_CABBAGEPULT` 头部 | `shot.cabbage` 绿色子弹 | 40 | 180 tick 单发 |
| `new.kernel_pult` | 玉米投手僵尸 | `REANIM_ZOMBIE` 身体 + `REANIM_KERNELPULT` 头部 | `shot.kernel` 黄色子弹 | 20 | 150 tick 单发 |
| `new.melon_pult` | 西瓜投手僵尸 | `REANIM_ZOMBIE` 身体 + `REANIM_MELONPULT` 头部 | `shot.melon` 深绿子弹 | 80 | 180 tick 单发 |
| `new.winter_melon_pult` | 冰西瓜投手僵尸 | `REANIM_ZOMBIE` 身体 + `REANIM_WINTER_MELON` 头部 | `shot.winter_melon` 寒冰豌豆视觉/Chill | 80 | 180 tick 单发 |

说明：不新增自定义 PNG/重动画，全部使用原版身体与对应原版植物头部重动画；头部偏移/镜像/角度参考原版植物头僵尸挂法。精英子原型继承父级的 `Animations`，并各自带有同样的头部隐藏 `TrackRules`。该挂接外观依赖实机加载原版重动画后的实际显示，建议进入关卡用菜单召唤检查。

**头部/颈部适配调节（自行微调）**：打开 `PlantZombiePlusMod.cs`，在 `NewZombieSpec` 各项（`snow_pea`、`repeater`、`cabbage_pult`、`kernel_pult`、`melon_pult`、`winter_melon_pult`）中调整：

**当前默认头部参数（已写入 `NewZombieSpec`）：**

| 新增僵尸 | 僵尸点数 ZombiePoints | HeadOffsetX | HeadOffsetY | HeadRotationDegrees | HeadScaleX | HeadScaleY |
|---|---:|---:|---:|---:|---:|---:|
| 寒冰射手僵尸 `snow_pea` | 2 | 49 | -9 | 11.46 | -1.00 | 1.00 |
| 双发射手僵尸 `repeater` | 3 | 49 | -9 | 11.46 | -1.00 | 1.00 |
| 卷心菜投手僵尸 `cabbage_pult` | 3 | 44 | -14 | 17.0 | -0.80 | 0.80 |
| 玉米投手僵尸 `kernel_pult` | 4 | 44 | -16 | 17.0 | -0.80 | 0.80 |
| 西瓜投手僵尸 `melon_pult` | 5 | 44 | -15 | 17.0 | -0.80 | 0.80 |
| 冰西瓜投手僵尸 `winter_melon_pult` | 6 | 44 | -15 | 17.0 | -0.80 | 0.80 |

`ZombiePoints` 只用于普通基础原型的出怪预算消耗；三种精英变体（铁门/铁桶/铁门铁桶）的 `ZombiePoints=0`、`ModContentRegistry.GetZombiePoints(eliteId)=0`，不继承也不重复基础僵尸点数，升级消耗只由独立精英点数 `ElitePoints`（1/2/4）表示。原版六种植物头基础原型按原版 `mZombieValue` 设置（豌豆1、坚果墙4、火爆辣椒3、机枪3、窝瓜3、高坚果4），它们的精英同样 `ZombiePoints=0`。

子弹发射口继续通过 `TryGetAttachmentWorldPoint` 按附件实际矩阵计算，所以修改以上偏移/旋转/缩放后发射位置会自动同步改变，无需另行改 `FireLocalX/Y`（只有希望相对植物头再微调发射口时再改该局部值）。

**可视化实时调参：** 调节器已迁出为独立官方 MOD **`head_tuner`（动画部件可视化调节器）**，见 [官方工具说明](../../Official/headTuner/README.md)。从主菜单 MOD 功能选择「动画部件可视化调节器（进入空白草坪）」即可：进入无自然出怪的空白草坪，通过列表选择僵尸类型与可调部位（头部等整体附件，以及躯干/四肢/防具层等任意身体轨道），实时调整 X/Y/旋转/缩放并输出参数；不再占用示例 MOD 菜单。

- `HeadOffsetX`：头部相对挂点水平偏移（像素，正值向右）；`HeadOffsetY`：垂直偏移（正值向下，负值向上）
- `HeadRotationDegrees`：头部倾斜角度（度；默认 `11.46f` ≈ 原版植物头 0.2 弧度）
- `HeadScaleX / HeadScaleY`：头部缩放；`HeadScaleX = -1f` 为原版植物头镜像朝向，`HeadScaleY = 1f`；可微调为 `-0.95f` / `0.9f` 等
- `PlantHeadPlayTrack`：头部待机轨道（射手 `anim_head_idle`、投手 `anim_idle`）
- `FireLocalX / FireLocalY`：子弹发射口在植物头重动画局部坐标系的偏移（参考原版植物发射口：寒冰/双发 `24,-33`、卷心菜 `5,-12`、玉米 `19,-37`、西瓜/冰西瓜 `25,-46`）；发射时经附件矩阵自动跟随头部 `Offset/Rotation/Scale` 变化，若头部调节后发射点仍想微调可改这两个值

修改后重新构建示例并部署（`dotnet build Mods\Samples\PlantZombiePlus\PlantZombiePlus.csproj -c Release`，再把 `PlantZombiePlus.dll` 推到设备 `Mods/plant_zombie_plus/` 重启游戏）。精英子原型继承父级 `Animations`，所以调整某个新僵尸基础项会同时作用于它的铁门/铁桶/铁门铁桶精英。新增精英固定白色 `Tint=255,255,255`，不染色；只有新增普通僵尸保留识别色。

**投手投掷动画与抛射弹道**：四个投手僵尸（卷心菜/玉米/西瓜/冰西瓜）的远程行为 `PlantZombieRangedBehaviour` 不只循环待机：每次攻击会通过 `ModEntityAnimationApi.PlayAttachmentAnimation` 对 `anim_head1` 上的植物头挂件播放原版 `anim_shooting`（`PLAY_ONCE_AND_HOLD`，35fps），按原版出手节奏等待卷心菜31 / 玉米29 / 西瓜35 / 冰西瓜35 tick 后在出手帧生成子弹，然后切回 `anim_idle`（`REANIM_LOOP`，12fps）。这继承的是原版**投手投掷动画**，不是向前的射手射击姿势；寒冰射手/双发射手仍直接采用待机头部的普通发射节奏。四个投手的自定义子弹通过 `ModProjectileDefinition.Lobbed=true` 使用引擎 `MOTION_LOBBED` 抛物线弹道，自动瞄准同排左侧最近的存活植物，并通过 `InitialRotationDegrees/SpinDegreesPerTick` 让菜/玉米/瓜翻滚自旋，不再直线平射。该弹道为纯公开 API 配置，不改游戏源码。

**子弹命中特效**：寒冰射手与冰西瓜子弹带 `PlantChillTicks=300 / PlantChillSpeedMultiplier=0.5`，命中时施加内置植物冰冻状态 `pvz:core.plant_chill`（半速约5秒并染冰蓝色，过期/移除后还原）；西瓜与冰西瓜带 `SplashRadius=100 / SplashDamage=26`，对同排邻近其它存活植物造成溅射，冰西瓜溅射也附带减速状态。音效/粒子：寒冰用雪豌豆碎裂、卷心菜用卷心菜碎裂、西瓜用西瓜碎裂 + `FOLEY_MELONIMPACT`、冰西瓜用冰西瓜碎裂 + `FOLEY_MELONIMPACT` + `FOLEY_FROZEN`、玉米粒用 `FOLEY_KERNEL_SPLAT`、黄油用黄油碎裂 + `FOLEY_BUTTER`。新增普通僵尸与精英均不再染色（`Tint=255,255,255`）。自定义植物僵尸死亡时只销毁植物头挂件、不生成原版僵尸头掉落粒子。原版 `REANIM_ZOMBIE` 的鸭子救生圈图层在泳池行/进入水域时恢复显示。读档恢复时 `ApplyLoadedTrackRules` 会先重施自定义主体/头部附件再施加隐藏轨规则，修复保存重进后新植物僵尸无头的问题。

**玉米投手僵尸的玉米粒/黄油切换与植物黄油效果**：原版 `REANIM_KERNELPULT` 同时有 `Cornpult_kernal` 与 `Cornpult_butter` 两层，默认用 `TrackRules` 隐藏黄油层；每次攻击按 1/4 概率决定投黄油或玉米粒，并只显示对应挂件层，投出后恢复玉米粒层。黄油子弹为 `shot.butter`（原版黄油图 `VisualType=12`、40伤害、抛物线旋转、`PlantButterTicks=400`），命中植物施加内置状态 `pvz:core.plant_butter`：植物定身约400 tick，并在植物上覆盖原版 `IMAGE_REANIM_CORNPULT_BUTTER_SPLAT` 黄油贴图（不是染色），同时播放 `PARTICLE_BUTTER_SPLAT` 与 `FOLEY_BUTTER`；其余攻击仍为20伤害玉米粒子弹（`FOLEY_KERNEL_SPLAT`）。

投手类抛物线子弹（卷心菜/玉米粒/黄油/西瓜/冰西瓜）下降时可正常命中矮植株与贴地植物（包括小喷菇、阳光菇、土豆雷、地刺、睡莲、花盆等），不会再从它们头顶飞过；寒冰/双发等平直子弹仍按原版规则越过矮植株。

读档稳定性：植物头附件的偏移/镜像/旋转会在 `Zombie.UpdateReanim` 每帧重新写回附件 offset，并在读档重施绑定后立即执行，重进存档后新增植物僵尸头部保持与正常游戏一致的镜像朝向，不会再朝右。

状态生命周期：被冰弹/冰西瓜减速的旧植物死亡后，其对象回到对象池再被复用为新植物时，`Plant.Reset` 会调用 `ModStatusRegistry.ClearForReuse` 清空旧冰冻/黄油状态、速度累积与染色，避免空地上新放的植物莫名减速；植物生命精确扣到0也会由 `Plant.Update` 判死，保证子弹能正常击杀植物。

西瓜投手僵尸与冰西瓜投手僵尸落地造成80点主目标伤害，并以命中植物为中心对称溅射：同排左右相邻植物及上下相邻行一定水平范围内的存活植物立即受到26点伤害；冰西瓜的溅射同时立即施加 `pvz:core.plant_chill` 半速+冰蓝染色状态（主目标与所有溅射目标一致，不分前后方向）。

### 3. 精英可出怪范围（仅限「植物僵尸3」）

**不做全关卡兜底注册**：不调用 `EliteWavesApi.RegisterDefaultAllowed`，36 个植物僵尸精英不会进入全局默认允许池，不会自然出现在冒险关、原版「植物僵尸 / 植物僵尸2」或其它未显式指定它们的关卡。只允许在本 MOD 小游戏 **「植物僵尸3」**（`plant_zombie_plus.plant_zombies_3`）出现：关卡 `ModLevelDefinition.AllowedEliteIds` 与 `EliteWavesApi.RegisterRule(..., customLevelIds: new[] { MiniGame3LevelId })` 双重限定到该关卡。其它关卡若由关卡作者显式使用 `EliteWavesApi.RegisterAllowed` / `ModLevelSpawnApi.SetEliteTypes` 加入，属于外部显式编排；MOD 菜单里的手动召唤按钮仍可随时召唤（手动调试召唤不属于自然出怪）。

### 4. 图鉴行为

- 36 个精英原型保持 `AlmanacVisibility = ModAlmanacVisibility.Auto`：按新默认规则精英默认**不进入僵尸图鉴画廊**。
- 6 个新增普通僵尸显式设置 `AlmanacVisibility = ModAlmanacVisibility.Hide`：本 MOD 的新增植物僵尸不显示在图鉴里（包括图鉴自动布局/点击/详情路径）。
- 如需在图鉴展示某个精英：设置 `AlmanacVisibility = ModAlmanacVisibility.Show`；标题/描述可留空使用通用自动生成文案（名称、说明、精英点数、基础原型），或注册 `ModAlmanacEntry`（`Kind="zombie"`, `TargetContentId=命名空间Id`, 自定义 `Title/Description`；留空的字段仍回退自动文案）。

可用 `AddAll.ZombieBuilder` 的 `.AlmanacVisibility(...)` / `.ShowInAlmanac()` / `.HideInAlmanac()`，或直接设置 `ModZombieArchetypeDefinition.AlmanacVisibility`，运行时可用 `ModAlmanacRegistry.SetZombieVisibility(id, visibility)`。

### 5. MOD 菜单演示

加载后 MOD 菜单提供六个新僵尸的召唤入口，以及“寒冰射手僵尸·铁门/铁桶/铁门铁桶”的三种精英召唤入口（进入关卡后可用）。菜单主界面还提供 **“进入小游戏：植物僵尸3”** 启动入口。日志写入 `Mods/plant_zombie_plus/plant_zombie_plus_log.txt`，包含示例自检结果（PASS 118 passed）与注册摘要。

### 6. 新增小游戏「植物僵尸3」

- 注册 Id `plant_zombie_plus.plant_zombies_3`，名称“植物僵尸3”，类别 `ModLevelCategory.MiniGame`，出现在原版小游戏选关列表（`TemplateGameMode = GAMEMODE_CHALLENGE_WAR_AND_PEAS_2`，沿用植物头僵尸小游戏规则/场景，玩家选卡与波次节奏由该模板提供）。
- **点数预算统一选怪（只抽基础原型，不再固定追加）**：通过 `ModWaveApi.RegisterWavePlan` 为 `plant_zombie_plus.plant_zombies_3` 注册规则 `mini3_point_budget`。每波僵尸预算沿用原版公式 × 本关 `ZombiePointsMultiplier=4`；候选池 = 模板原版允许池 + 六种新增**普通基础原型**，绝不包含精英原型。基础花费 `ZombiePoints`（寒冰2/双发3/卷心菜3/玉米4/西瓜5/冰西瓜6）；默认权重写在原型注册字段 `ZombieWeight`：寒冰1600/双发1400/卷心菜1400/玉米1200/西瓜1000/冰西瓜800（规则的 `ModWaveZombieOption.Weight` 留默认0自动读取注册默认权重），最早出现波次依次0/1/2/3/5/7。预算不足时停止抽取。每只计划僵尸在 `ZombieAdded` 前已套用基础原型；精英变体（铁门1/铁桶2/铁门铁桶4点，`ZombieWeight=1000`）**不在随机原型池中**，而是由官方 `elite_waves` 使用独立的精英点数预算把已出场的基础僵尸升级而成，`ZombiePoints` 与 `ElitePoints` 不重复扣费。
- **点数倍率**：`ZombiePointsMultiplier = 4f`、`ElitePointsMultiplier = 4f`（通过 `ModLevelDefinition` 字段注册）。先计算乘过僵尸点数倍率的每波僵尸点数（×4），再按系统1比例算精英点数预算（浮点保留小数，跨波累积余量），最后乘精英点数独立倍率（×4），**精英点数总预算倍率 = 4×4 = 16**；精英自身造价仍为原版1/2/4点，不再同步乘以倍率抵消预算效果。系统2随机精英化按配置概率判定，命中后按注册固定权重/精英点数加权：示例精英 `ZombieWeight=1000`，铁门权重1000/1=1000、铁桶1000/2=500、铁门铁桶1000/4=250；`ZombieWeight<=0` 的精英在解析池时直接剔除。
- 本关允许精英池通过 `AllowedEliteIds` 固定为本 MOD 全部36个植物僵尸精英；模板波次中的原版植物头僵尸可被对应精英替换，手动追加的新植物僵尸由 `elite_waves` 动态规则处理。
- 选卡界面右侧僵尸预告无需手动注册：`CutScene.PlaceStreetZombies` 自动读取实际波次计划 `mModWaveArchetypes` 中会出现的自定义基础原型（按总数比例展示，占位宿主不重复算入原版），因此显示的是这一局真实会出的新僵尸；官方 `elite_waves` 的系统2预览钩子再对每个预告僵尸按配置概率（默认 `1/N`）和 `ZombieWeight/ElitePoints` 权重随机展示为允许池中的精英原型（只影响预览，不改实际波次）。本示例已移除 `PreviewZombieArchetypeIds` 手动注册。新增普通僵尸与精英均不染色。
- 已配置可在主菜单 MOD 菜单或原版迷你游戏列表进入；该小游戏依赖引擎新增的 `ModLevelDefinition.ZombiePointsMultiplier / ElitePointsMultiplier` 及官方 `elite_waves` 对有效精英点数的接入，示例自身只调用公开 API。
