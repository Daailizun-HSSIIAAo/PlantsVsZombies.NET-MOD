// ============================================================================
// PvZ.NET 可扩展内容注册表（游戏侧公开 API）
//
// 供外部 MOD 在不重编译游戏的前提下，真正新增：
//   * 新植物（新的 SeedType 数值、独立费用/冷却/生命、专属行为，可出现在选卡界面）
//   * 新子弹（新 ProjectileType 数值、独立伤害/视觉/阵营，僵尸子弹可真实伤害植物）
//   * 新僵尸原型 / 精英怪（基于原版僵尸战斗逻辑，可叠加精英点数、生命/速度/着色/防具等修正；远程攻击等主动逻辑由 Behaviour 实现）
//   * 植物多形态（同一株植物拥有多套可设计的数值与机制：阳光产量/间隔、攻速、连发数、
//     切换冷却、切换阳光消耗、生命上限、形态配色等；点击植物循环切换）
//
// 设计原则：
//   1. 自定义种子使用独立的数值区间（100+），不改变原版枚举与任何原版数组索引；
//   2. 未注册任何内容时，游戏各集成点仅做一次静态字典判空，几乎零开销；
//   3. 热重载：按 Id 重复注册会覆盖原定义并复用同一个数值，不会导致数值膨胀。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>自定义内容容量常量。</summary>
	public static class ModContentLimits
	{
		public const int SeedBase = 100;
		public const int SeedArraySize = 128;
		public const int ProjectileBase = 200;
		public const int MaxShotsPerAttack = 8;
	}

	/// <summary>自定义子弹定义。</summary>
	public sealed class ModProjectileDefinition
	{
		/// <summary>注册时解析出的所属 MOD Id（由注册表写入）。</summary>
		public string OwnerId = string.Empty;
		/// <summary>是否仍处于启用状态（注销后为 false；同 Id 重新注册复用数字 Id 并恢复启用）。</summary>
		public bool IsActive { get; internal set; }
		/// <summary>唯一标识（重复注册覆盖）。</summary>
		public string Id = string.Empty;
		/// <summary>引擎分配的命名空间稳定 Id：ownerId:localId；存档按此恢复，不依赖数字 ProjectileType。</summary>
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		/// <summary>视觉基线：原版 ProjectileType 的 int 值（0=豌豆,1=冰豌豆,7=星星,2=卷心菜,3=西瓜等）。</summary>
		public int VisualType = 0;
		/// <summary>自定义子弹图像：ModArtRegistry 注册的美术 Id（owner:local 或本地 Id，也可为原版 IMAGE_* 资源）；非空且可解析时优先于 VisualType。</summary>
		public string VisualArtId = string.Empty;
		/// <summary>自定义子弹图集帧数（横向帧列数，默认1；需与美术图集 FrameWidth/FrameHeight 匹配）。</summary>
		public int VisualFrameCount = 1;
		/// <summary>自定义子弹逐帧动画每帧持续 tick（仅 VisualFrameCount&gt;1 生效，默认1）。</summary>
		public int VisualFrameTicks = 1;
		public int Damage = 20;
		/// <summary>true=僵尸阵营子弹（向左飞行并伤害植物）；false=植物阵营子弹。</summary>
		public bool FromZombie;
		/// <summary>
		/// 默认false：子弹命中僵尸时沿用发射时标记的 mRow，只判定本行僵尸（原版行为）。
		/// true：碰撞僵尸时完全忽略该行标记，改为只用当前弹体矩形与所有僵尸的当前矩形坐标重叠判定直接命中/心灵控制目标/溅射；适合斜射、弯曲、传送或换行弹道。
		/// </summary>
		public bool IgnoreZombieRow;
		/// <summary>是否附带冰冻减速：为 true 时给自定义子弹的伤害标志置上冰冻位，命中僵尸后按原版冰冻伤害流程施加减速（并影响命中特效选择）。</summary>
		public bool Chill;
		/// <summary>着色（255,255,255 为原色）。</summary>
		public int TintR = 255;
		public int TintG = 255;
		public int TintB = 255;
		// ---- P2-16 子弹数据字段扩展（通用机制，默认值保持原版行为） ----
		/// <summary>
		/// 命中时对主目标周围目标造成溅射伤害的横向半径（像素，&lt;=0 关闭；主目标自身不再受溅射）。两类阵营的范围规则不同：
		/// 植物阵营子弹（FromZombie=false）溅射僵尸：以弹体当前位置为中心，其他存活僵尸满足 |ΔX|&lt;=半径且 |ΔY|&lt;=140；
		/// 僵尸阵营子弹（FromZombie=true）命中植物后溅射植物：以被直接命中的植物为中心，其他存活植物须在同列或上下相邻行（|ΔRow|&lt;=1）且 |ΔX|&lt;=半径。
		/// </summary>
		public float SplashRadius;
		/// <summary>溅射伤害值（&lt;=0 且 SplashRadius&gt;0 时使用基础 Damage 的一半，至少 1）。</summary>
		public int SplashDamage;
		/// <summary>额外穿透目标数（0=命中即销毁；1=可穿过第一个目标再命中第二个）。</summary>
		public int PierceCount;
		/// <summary>存活 tick 上限：&gt;0 时每 tick 增加弹体年龄，年龄超过该值即销毁（实际约在第 LifetimeTicks+1 次更新时销毁）；&lt;=0 不按寿命销毁。</summary>
		public int LifetimeTicks;
		/// <summary>命中僵尸时施加的已注册状态 Id（空、未注册或与目标类型不匹配则不施加）；作用于主目标及植物阵营子弹溅射波及的其他僵尸，时长由 StatusDurationTicks 决定。僵尸阵营子弹命中植物不走此字段，请改用 PlantChillTicks/PlantButterTicks。</summary>
		public string StatusEffectId;
		/// <summary>FromZombie=true 击中植物时施加的冰冻减速持续 tick（0=不减速；默认减速倍率0.5）。</summary>
		public int PlantChillTicks;
		/// <summary>
		/// 植物冰冻减速倍率，仅 PlantChillTicks&gt;0 生效（同时作用于主目标与溅射波及的植物）。实际有效的减速倍率必须在 (0,1) 内：0.5 为半速，越小越慢；
		/// &lt;=0、NaN 或无穷大按 0.5 处理，&gt;1 先夹到 1；而 ApplyPlantChill 会把 &gt;=1 归一为 0.5，因此填 1 或更大的有限值不会保持正常速度，而是半速。
		/// </summary>
		public float PlantChillSpeedMultiplier = 0.5f;
		/// <summary>FromZombie=true 击中植物时施加的原版黄油定身持续 tick（0=不施加；默认效果400 tick并绘制黄油覆盖贴图）。</summary>
		public int PlantButterTicks;
		/// <summary>StatusEffectId 状态的持续时间覆盖 tick（&lt;=0 用状态定义默认值）。</summary>
		public int StatusDurationTicks;
		// ---- 自定义抛射/旋转动画（默认关闭，保持既有直线弹道与原版行为） ----
		/// <summary>true=启用原版式抛物线抛射：自动瞄准本行最近的相反阵营目标（FromZombie 向左找植物，否则向右找僵尸），按 LobFlightTicks/RiseSpeed/Gravity 飞行。</summary>
		public bool Lobbed;
		/// <summary>到自动目标的标称水平飞行 tick（默认 120）；决定水平速度，实际落地由抛物线物理与 LobLandingHeight 决定。</summary>
		public float LobFlightTicks = 120f;
		/// <summary>初始向上速度绝对值（默认 7；posZ 向负方向上升）；与 LobGravity 共同决定弧度与滞空时间。</summary>
		public float LobRiseSpeed = 7f;
		/// <summary>每 tick 垂直加速度（默认 0.115；正数使抛射物下降）。</summary>
		public float LobGravity = 0.115f;
		/// <summary>下降阶段允许碰撞/落地的 posZ 阈值（默认 -25；越接近 0 越低）。</summary>
		public float LobLandingHeight = -25f;
		/// <summary>自动目标 X 偏移（像素；可在目标前后微调落点）。</summary>
		public float LobTargetOffsetX;
		/// <summary>自动目标 Y/高度差偏移（像素，叠加到 targetY；屏幕坐标向下为正）：正值把目标点下移并减小初始上升速度 mVelZ，弧线更低；负值把目标点上移、上升更快，弧线更高。</summary>
		public float LobTargetOffsetY;
		/// <summary>本行没有目标时的默认水平落点距离（像素，默认 700；FromZombie 向左，否则向右）。</summary>
		public float LobFallbackDistance = 700f;
		/// <summary>自定义子弹初始旋转角度（度；0=不旋转）。</summary>
		public float InitialRotationDegrees;
		/// <summary>自定义子弹每 tick 旋转角度（度；负值逆时针，0=不旋转）。</summary>
		public float SpinDegreesPerTick;
		/// <summary>可选自定义轨迹对象；非 null 时每 tick 在 Behaviour.OnUpdate 之后、原生位移之前调用其 OnUpdate，并由其写出的 ctx.X/Y/Z 接管本 tick 最终位移（优先于 TrajectoryUpdate 委托与 Lobbed 抛物线），不再叠加原生位移。</summary>
		public ModProjectileTrajectory Trajectory;
		/// <summary>可选轨迹初始化委托（仅使用 TrajectoryUpdate 委托时调用一次）。</summary>
		public Action<ModProjectileContext> TrajectoryInitialize;
		/// <summary>可选自定义轨迹委托（lambda/方法）：每 tick 设置 ctx.X/Y/Z，支持 sin/cos 等任意曲线；优先于 Lobbed 抛物线。</summary>
		public Action<ModProjectileContext> TrajectoryUpdate;
		/// <summary>可选的行为对象（模仿 Lawn.Projectile 生命周期方法）；为 null 时仅依赖数据字段与各回调驱动。</summary>
		public ModProjectileBehaviour Behaviour;
		// ---- 通用空类型（VisualType = ModEmptyType.Value）及完全自定义回调：不填回调时保持既有字段驱动行为 ----
		public Action<ModProjectileContext> InitializeCallback;
		public Action<ModProjectileContext> UpdateCallback;
		public ModProjectileImpactCallback ImpactCallback;
		public ModProjectilePlantHitCallback PlantHitCallback;
		public Action<ModProjectileContext> DieCallback;
		public Action<ModProjectileContext, ModDrawContext> DrawCallback;
	}

	/// <summary>
	/// 种子包/卡槽头像规则，可用于 MOD 新增植物与多形态。未配置时按 VisualSeedType/原始卡种自动推导，或使用植物主体动画的快照；
	/// 配置后优先使用本规则：可用 ArtId 直接指定 MOD 美术、用 AnimationId 指定重动画快照，或用 SourceVisualSeed 指定基础植物缓存图后再染色、水平翻转、缩放。
	/// </summary>
	public sealed class ModPlantAvatarRule
	{
		/// <summary>
		/// 自定义头像美术 Id（ModArtRegistry 注册的图片 / 资源包图片 / IMAGE_*）；未设置（null）时不使用自定义美术。
		/// 非空且非空白时卡面底图直接使用该美术（可复用场上植物同一张图），优先级高于 AnimationId，并忽略 SourceVisualSeed；本规则的染色/翻转/缩放仍然生效。注册校验会拒绝空白、超过 200 字符或含空白/控制字符的值。
		/// </summary>
		public string ArtId;
		/// <summary>ArtId 为分帧图集（FrameWidth/FrameHeight 已配置且可切成多帧）时使用的帧索引，从 0 开始，默认 0；注册校验拒绝负值，超出帧数上限时按最后一帧取图；整图或无法切片的图使用整张图。</summary>
		public int ArtFrame;
		/// <summary>
		/// 动画快照头像：指定用于生成卡面的重动画 Id（ModReanimRegistry 注册 Id 或原版 REANIM_* 名）。
		/// 设置且未设置 ArtId 时优先按该动画渲染卡面（ArtId 优先级更高）；留空且未设置 ArtId 时自动取植物 Animations 里的主体动画绑定，没有可用绑定或 VisualSeedType 为原版时回退缓存图推导。
		/// </summary>
		public string AnimationId;
		/// <summary>动画快照播放的轨道/动画层名。留空时：显式 AnimationId 若与植物主体动画绑定相同则沿用其 PlayTrack；否则依次取存在的 anim_idle、anim_walk，再回退原版动画的 anim_idle 或定义首轨。</summary>
		public string AnimationTrack;
		/// <summary>动画快照取帧时间点（秒，默认 0，取该时刻的一帧渲染成卡面头像）。</summary>
		public float AnimationTime;
		/// <summary>设为 true 关闭“按植物主体动画自动生成卡面头像”，回退原版缓存图推导（不影响显式 AnimationId/ArtId）。</summary>
		public bool DisableAnimationSnapshot;
		/// <summary>基础植物缓存图种子：0..48（对应 SEED_PEASHOOTER..SEED_IMITATER），设置后直接用该缓存图作底图并跳过自动动画快照；-1 表示不指定基础图，此时若有主体重动画绑定会先生成动画快照（除非禁用），否则沿用植物 VisualSeedType/原始卡种走原版特殊种子规则或缓存植物图。</summary>
		public int SourceVisualSeed = -1;
		/// <summary>RGB 色调覆盖（默认 255,255,255 不变色）；与基础配方的色调（原版特殊种子规则色调或白色默认）按通道相乘，但形态未单独配置 AvatarRule 时，非白色的形态 Tint 会在最后整体替换该色调。</summary>
		public int TintR = 255;
		public int TintG = 255;
		public int TintB = 255;
		/// <summary>是否水平翻转头像（如左向射手）。</summary>
		public bool FlipX;
		/// <summary>头像相对底图的缩放倍率（默认 1，注册校验要求为正有限数）；叠加后最终倍率夹到 0.05..16，最终倍率 &gt;1 时在卡槽内居中放大，否则靠底部对齐，超出部分裁剪到卡槽。</summary>
		public float Scale = 1f;
	}

	/// <summary>自定义植物定义：身份、外观基线、基础数值元数据与定义级行为/渲染/头像规则。</summary>
	public sealed class ModPlantDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		/// <summary>引擎分配的命名空间稳定 Id：ownerId:localId；存档按此恢复，不依赖数字 SeedType。</summary>
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		/// <summary>外观/动画复用的原版植物 SeedType int 值（0~52）；填 ModEmptyType.Value（-1）表示完全自定义空外观，跳过全部原版植物绘制。</summary>
		public int VisualSeedType = 0;
		public int Cost = 100;
		public int RefreshTime = 750;
		public int MaxHealth = 300;
		/// <summary>声明默认形态是否产阳光，以及每周期产量与间隔（tick，60=1 秒）。这些值会复制到自动生成的首形态，并用于官方卡面主题判定与初始化形态的阳光计数；运行期（包括默认形态）不会自动产出阳光，需由 Behaviour.OnTick 实现。</summary>
		public bool ProducesSun;
		public int SunPerCycle = 50;
		public int SunInterval = 1500;
		/// <summary>声明默认形态的攻击间隔（tick；0=不攻击）、每次发射数与子弹类型（自定义 ProjectileType 数值或原版 ProjectileType int）。这些值会复制到自动生成的首形态（ShotsPerAttack 在自动首形态中夹到 1~8），仅作为供 Behaviour 读取的元数据与初始化计数的依据，引擎不会自动射击。</summary>
		public int AttackInterval;
		public int ShotsPerAttack = 1;
		public int ProjectileType = -1;
		/// <summary>为 true 时无视玩家进度始终出现在选卡界面。</summary>
		public bool AlwaysAvailable = true;
		/// <summary>可选的行为对象（同时作为默认形态的行为）；RegisterPlantForms 可用各形态自己的 Behaviour 覆盖。</summary>
		public ModPlantBehaviour Behaviour;
		/// <summary>定义级动画轨道规则：植物放置/初始化后按序施加（隐藏/换图/分层/播放/单轨色）。</summary>
		public System.Collections.Generic.List<ModTrackRule> TrackRules;
		/// <summary>定义级自定义实体动画绑定（P2 动画扩展）：可替换主体重动画并挂接多个附件；支持 MOD 注册重动画或原版 ReanimationType。</summary>
		public System.Collections.Generic.List<ModEntityAnimationBinding> Animations;
		/// <summary>完全自定义渲染：VisualSeedType=ModEmptyType.Value 时默认植物绘制全部跳过，每帧调用此回调；非空外观时作为额外覆盖层回调。</summary>
		public Action<ModPlantContext, ModDrawContext> DrawCallback;
		/// <summary>卡槽/选卡头像规则（自定义美术、动画快照或基础缓存图合成+染色/翻转/缩放）；null 时按 VisualSeedType 与植物主体动画自动推导。形态可用自己的 AvatarRule 覆盖。</summary>
		public ModPlantAvatarRule AvatarRule;
		public Action<ModPlantContext> InitializeCallback;
		public Action<ModPlantContext> TickCallback;
		public Action<ModPlantContext> DieCallback;
	}

	/// <summary>植物形态定义：声明该形态的生命、切换消耗/冷却、阳光/攻击元数据、头像规则与着色，并提供专属 Behaviour；产阳光、射击等主动机制由 Behaviour 实现。</summary>
	public sealed class ModPlantFormDefinition
	{
		public string OwnerId = string.Empty;
		/// <summary>Owner 命名空间内的稳定形态本地 Id；为空时注册阶段自动使用 form&lt;本贡献内序号&gt;。存档按 NamespacedId 恢复形态，不依赖运行时索引。</summary>
		public string Id = string.Empty;
		/// <summary>引擎分配的全局唯一命名空间形态 Id：ownerId:localFormId；随关卡存档记录以抵抗加载顺序/新增 MOD 引起的变化。</summary>
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public string Mechanic = string.Empty;
		/// <summary>声明的每周期阳光产量元数据（0=不产阳光，50=普通阳光，100=双阳光）。&gt;0 时会影响官方卡面主题（金色），并在初始化/切换时设置 mModFormSunCounter 的初值；但引擎不会据此自动产出阳光，需在 Behaviour.OnTick 中实现。</summary>
		public int SunProduction;
		/// <summary>声明的阳光产出间隔（tick）；仅用于写入声明数据，以及 SunProduction&gt;0 时初始化阳光计数器初值（取间隔一半，初始化时在 min(300, 半周期)..半周期 之间随机）；不会自动计时或产出阳光。</summary>
		public int SunInterval = 1500;
		/// <summary>声明的攻击间隔（tick；0=不攻击），仅用于元数据以及初始化攻击计数器的半周期初值（AttackInterval&gt;0 时）。引擎不再内置射击/攻速逻辑，实际攻击节奏须由 Behaviour.OnTick 实现。</summary>
		public int AttackInterval;
		/// <summary>声明的每次攻击连发数元数据（1~8；由植物定义自动生成首形态时会把越界值夹到该范围，直接注册的形态定义不做改写）；引擎不会自动连发，需由 Behaviour 读取并实现。</summary>
		public int ShotsPerAttack = 1;
		/// <summary>声明的子弹类型元数据（自定义 ProjectileType 数值或原版 ProjectileType int），-1 表示未声明攻击；仅由自动首形态复制、供 Behaviour 读取，不会自动开火。</summary>
		public int ProjectileType = -1;
		/// <summary>该形态的生命上限（<=0 时沿用植物基础生命）。</summary>
		public int MaxHealth;
		/// <summary>切换到该形态后的再次切换冷却（tick）。</summary>
		public int SwitchCooldown;
		/// <summary>切换到该形态需要消耗的阳光（0=免费）。</summary>
		public int SwitchSunCost;
		public int TintR = 255;
		public int TintG = 255;
		public int TintB = 255;
		/// <summary>
		/// 该形态在卡槽/选卡上的头像规则（自定义美术、动画快照或缓存图合成+染色/翻转/缩放）；null 时沿用植物 AvatarRule（或按视觉种子/主体动画推导），
		/// 且当本形态未单独配置 AvatarRule 时，非白色的本形态 Tint 会替换卡面头像色调（与场上 ApplyFormTint 一致）。
		/// </summary>
		public ModPlantAvatarRule AvatarRule;
		/// <summary>该形态专属行为对象；MOD 形态的内建阳光/射击更新已被跳过，须在 OnTick 中实现任意机制（产阳光/射击/召唤/治疗等）。历史回调 OnFire 当前已不再被调用。</summary>
		public ModPlantBehaviour Behaviour;
		public Action<ModPlantContext> InitializeCallback;
		public Action<ModPlantContext> TickCallback;
		public Action<ModPlantContext> DieCallback;
		public Action<ModPlantContext, ModDrawContext> DrawCallback;
	}

	/// <summary>自定义僵尸原型在图鉴中的显示策略。Auto：普通新僵尸默认显示、精英原型默认隐藏。</summary>
	public enum ModAlmanacVisibility
	{
		Auto = 0,
		Show = 1,
		Hide = 2
	}

	/// <summary>动态僵尸点数 / 精英点数回调上下文。</summary>
	public sealed class ModZombiePointContext
	{
		/// <summary>当前棋盘对象（无棋盘上下文查询时为 null）。</summary>
		public object Board;
		/// <summary>自定义原型数字 Id（纯原版僵尸覆盖回调中为 -1）。</summary>
		public int ArchetypeId = -1;
		/// <summary>基础原版 ZombieType int 值。</summary>
		public int BaseZombieType;
		/// <summary>本次是否为原版僵尸类型（ZombieType）直接查询。</summary>
		public bool IsVanillaZombie;
		/// <summary>原版僵尸类型（IsVanillaZombie=false 或原型有基础类型时仍有参考意义）。</summary>
		public ZombieType ZombieType;
		/// <summary>当前波次：显式传入非负 theWave 时优先取该值；否则有棋盘上下文时取 Board.mCurrentWave，无棋盘且未指定时为 -1。</summary>
		public int Wave = -1;
		public GameMode GameMode;
		public int Level;
	}

	/// <summary>自定义僵尸原型 / 精英怪定义。</summary>
	public sealed class ModZombieArchetypeDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		/// <summary>引擎分配的命名空间稳定 Id：ownerId:localId；存档按此恢复，不依赖数字原型 Id。</summary>
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		/// <summary>基础战斗逻辑与原版 ZombieType int 值（默认 0=普通僵尸）。</summary>
		public int BaseZombieType = 0;
		/// <summary>可选父自定义僵尸原型：本地 Id（同 Owner，自动加 owner:）或完整 owner:local；填写后本原型成为其子精英，最终基础类型沿父链继承；未填时仍使用 BaseZombieType。</summary>
		public string ParentArchetypeId = string.Empty;
		/// <summary>注册阶段由引擎解析的父原型命名空间 Id（owner:local）；父级未加载时保留引用但不生效，加载后可自动解析。</summary>
		public string ParentNamespacedId = string.Empty;
		/// <summary>精英点数：模仿原版“精英点数/威胁值”的注册元数据，供后续出现机制按点数编排。若设置 <see cref="ElitePointsProvider"/>，动态回调优先于此静态值。</summary>
		public int ElitePoints = 1;
		/// <summary>
		/// 僵尸点数（仅普通基础原型的出怪预算消耗）：普通新僵尸应显式填写正整数，例如普通僵尸=1、路障=2、铁桶=4。
		/// 精英形态不参与僵尸点数（保持 0 或被忽略），其升级消耗只由 ElitePoints 表示，两种点数互不重复计算。
		/// 若设置 <see cref="ZombiePointsProvider"/>，动态回调优先于此静态值。
		/// </summary>
		public int ZombiePoints = 1;
		/// <summary>可选：动态僵尸点数回调（按关卡/波次/棋盘上下文实时返回点数）。返回 ≥0 时覆盖 ZombiePoints；返回负数或抛异常时回退静态值。</summary>
		public Func<ModZombiePointContext, int> ZombiePointsProvider;
		/// <summary>可选：动态精英点数回调（不影响是否为精英的分类，仅改变本次消耗/结算的精英点数）。返回 ≥0 时覆盖 ElitePoints；返回负数或抛异常时回退静态值。</summary>
		public Func<ModZombiePointContext, int> ElitePointsProvider;
		/// <summary>
		/// 默认权重：普通基础原型用于 ModWaveApi 波次选怪候选项（ModWaveZombieOption.Weight&lt;=0 时取此值），例如普通4000/路障4000/铁桶3000。
		/// 精英形态用于精英怪池筛选与系统2权重（ZombieWeight / ElitePoints）；&lt;=0 表示该原型不进入对应随机池。
		/// </summary>
		public int ZombieWeight = 1000;
		/// <summary>图鉴显示策略：Auto=精英默认不显示、普通新僵尸默认显示；Show=强制显示（可用自动文案或 ModAlmanacEntry 自写文案）；Hide=强制隐藏。</summary>
		public ModAlmanacVisibility AlmanacVisibility = ModAlmanacVisibility.Auto;
		/// <summary>是否出现在选卡界面的僵尸预览中：普通新僵尸默认显示（即使 AlmanacVisibility=Hide 不进图鉴，也可在选卡预览展示）；精英默认仅当在图鉴可见时出现。设为 false 可从预览隐藏。</summary>
		public bool ShowInSeedPreview = true;
		public float HealthScale = 1f;
		public int BonusHealth;
		public float SpeedScale = 1f;
		/// <summary>
		/// 逻辑更新次数倍率（1=原版每游戏tick执行1次Update，2=加速执行2次，0.5=每2tick执行1次，0=暂停逻辑更新），最终与状态速度倍率相乘并钳制在0~10次/tick。
		/// 与直接改mVelX不同：它像状态速度一样缩放整只僵尸的逻辑更新频率，位置移动、行走动画与啃咬节拍同步加速/减速。
		/// </summary>
		public float LogicUpdateMultiplier = 1f;
		/// <summary>声明的远程攻击子弹类型（自定义 ProjectileType 数值或原版 int）；&gt;=0 时 ApplyZombieArchetype 会把本值与 ShootInterval 写入僵尸实例的 mModProjectileType/mModShootInterval/mModShootCounter 字段，-1 表示未声明远程攻击。引擎不会自动开火或递减这些字段，需在 Behaviour.OnTick 中实现远程攻击。</summary>
		public int ProjectileType = -1;
		/// <summary>声明的远程攻击间隔（tick）；仅当 ProjectileType&gt;=0 时写入实例字段（至少取 1），初值为间隔一半；不会自动计时或开火。</summary>
		public int ShootInterval = 300;
		/// <summary>精英外观着色（255,255,255 表示不改变）；与基础颜色相乘。</summary>
		public int TintR = 255;
		public int TintG = 255;
		public int TintB = 255;
		/// <summary>精英外观不透明度（255=不透明，越小越透明；与基础 alpha 相乘，原版 reanim.mColorOverride.mAlpha 机制）。</summary>
		public int TintA = 255;
		public string Description = string.Empty;
		/// <summary>行为对象（模仿 Lawn.Zombie 生命周期方法）；可实现定时召唤、受伤上限、亡语等复杂机制。</summary>
		public ModZombieBehaviour Behaviour;
		/// <summary>一类防具 Id（头饰，刷出时自动装备；空=不装备）。本地 Id 按本原型 owner 解析。</summary>
		public string ArmorHeadId = string.Empty;
		/// <summary>二类防具 Id（手持，刷出时自动装备；空=不装备）。本地 Id 按本原型 owner 解析。</summary>
		public string ArmorHandId = string.Empty;
		/// <summary>使用原版僵尸防具系统：原版头盔类型（铁桶 HELMTYPE_PAIL、路障帽 HELMTYPE_TRAFFIC_CONE，自带三段损伤贴图与掉落粒子）。NONE=不使用。</summary>
		public HelmType OriginalHelmType = HelmType.HELMTYPE_NONE;
		/// <summary>原版头盔初始/最大生命（铁桶=1100，路障帽=370）。仅当 OriginalHelmType 为受支持的原生头盔类型且本值&gt;0 时才装配原生头盔。</summary>
		public int OriginalHelmHealth;
		/// <summary>使用原版僵尸防具系统：原版护盾类型（如 ShieldType.SHIELDTYPE_DOOR 铁门，自带三段损伤贴图、持门手臂与掉落粒子）。NONE=不使用。</summary>
		public ShieldType OriginalShieldType = ShieldType.SHIELDTYPE_NONE;
		/// <summary>原版护盾初始/最大生命（铁门=1100）。仅当 OriginalShieldType 为受支持的 SHIELDTYPE_DOOR 且本值&gt;0 时才装配原生护盾。</summary>
		public int OriginalShieldHealth;
		/// <summary>定义级动画轨道规则：刷出/变形/读档恢复后按序施加（在 OnSpawn 前，便于 Behaviour 覆盖）。</summary>
		public System.Collections.Generic.List<ModTrackRule> TrackRules;
		/// <summary>定义级自定义实体动画绑定：可替换主体重动画并挂接多个附件；子精英未配置时继承父原型绑定。</summary>
		public System.Collections.Generic.List<ModEntityAnimationBinding> Animations;
		/// <summary>完全自定义渲染：BaseZombieType=ModEmptyType.Value 时空模板只生成占位实例并跳过原版绘制/阴影，每帧调用此回调；非空外观时作为额外覆盖层回调。</summary>
		public Action<ModZombieContext, ModDrawContext> DrawCallback;
		public Action<ModZombieContext> SpawnCallback;
		public Action<ModZombieContext> UpdateCallback;
		public Action<ModZombieContext> DeathCallback;
		public ModZombieTakeDamageCallback TakeDamageCallback;
	}

	/// <summary>植物形态切换事件参数（局内事件，经 ModLevelEventApi.PlantFormChanged 派发）。</summary>
	public class ModPlantFormChangedEventArgs : ModPlantEventArgs
	{
		public int OldFormIndex;
		public int NewFormIndex;
		public string FormName;
		public string Mechanic;
	}

	/// <summary>可扩展内容注册表与运行时驱动（游戏侧单例）。</summary>
	public static class ModContentRegistry
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, int> sPlantIds = new Dictionary<string, int>(StringComparer.Ordinal);
		private static readonly Dictionary<int, ModPlantDefinition> sPlants = new Dictionary<int, ModPlantDefinition>();
		private static readonly Dictionary<int, PlantDefinition> sEnginePlantDefs = new Dictionary<int, PlantDefinition>();
		private static readonly Dictionary<int, ModPlantFormDefinition[]> sForms = new Dictionary<int, ModPlantFormDefinition[]>();
		private sealed class FormContribution { public string OwnerId; public ModPlantFormDefinition[] Forms; public bool AutoBase; }
		private static readonly Dictionary<int, List<FormContribution>> sFormContributions = new Dictionary<int, List<FormContribution>>();
		private static readonly Dictionary<int, ModPlantFormPoolDefinition> sFormPools = new Dictionary<int, ModPlantFormPoolDefinition>();
		// 每个 Owner 独立保存自己的 FormPool 贡献；sFormPools 仅是按贡献顺序合并出的运行期只读投影，撤销某 Owner 不会破坏其他 Owner。
		private static readonly Dictionary<int, Dictionary<string, ModPlantFormPoolDefinition>> sFormPoolContributions = new Dictionary<int, Dictionary<string, ModPlantFormPoolDefinition>>();
		// 缺失内容墓碑：读档时发现内容当前未加载，把其旧数字 Id 记为不可被其他命名空间复用的墓碑；
		// 若之后同命名空间内容重新加载，可优先认领回自己的旧号段。Kind: 0 植物,1 子弹,2 僵尸原型。
		private static readonly Dictionary<int, string>[] sContentTombstones = new Dictionary<int, string>[]
		{
			new Dictionary<int, string>(), new Dictionary<int, string>(), new Dictionary<int, string>()
		};

		private static readonly Dictionary<string, int> sProjectileIds = new Dictionary<string, int>(StringComparer.Ordinal);
		private static readonly Dictionary<int, ModProjectileDefinition> sProjectiles = new Dictionary<int, ModProjectileDefinition>();
		private static readonly Dictionary<int, ProjectileDefinition> sEngineProjectileDefs = new Dictionary<int, ProjectileDefinition>();

		private static readonly Dictionary<string, int> sZombieIds = new Dictionary<string, int>(StringComparer.Ordinal);
		private static readonly Dictionary<int, ModZombieArchetypeDefinition> sZombies = new Dictionary<int, ModZombieArchetypeDefinition>();
		private static int sZombieBulletHits;
		private static readonly HashSet<int> sDisabledFormSeeds = new HashSet<int>();
		private static bool sFormTintEnabled = true;
		private static readonly ConditionalWeakTable<Zombie, ModZombieContext> sZombieCtx = new ConditionalWeakTable<Zombie, ModZombieContext>();
		private static readonly ConditionalWeakTable<Plant, ModPlantContext> sPlantCtx = new ConditionalWeakTable<Plant, ModPlantContext>();
		private static readonly ConditionalWeakTable<Projectile, ModProjectileContext> sProjectileCtx = new ConditionalWeakTable<Projectile, ModProjectileContext>();
		private sealed class ProjectileModState
		{
			internal readonly HashSet<Zombie> HitZombies = new HashSet<Zombie>();
		}
		private static readonly ConditionalWeakTable<Projectile, ProjectileModState> sProjectileModState = new ConditionalWeakTable<Projectile, ProjectileModState>();

		private static int sNextPlantSeed = ModContentLimits.SeedBase;
		private static int sNextProjectileType = ModContentLimits.ProjectileBase;
		private static int sNextZombieId = 1;
		private static int[] sSelectableCache;

		/// <summary>记录缺失内容的墓碑（旧数字 Id 属于哪个命名空间 Id），并让分配器跳过这些号段。</summary>
		internal static void TombstoneContent(int theKind, int theOldTypeId, string theNamespacedId)
		{
			if (theKind < 0 || theKind > 2 || string.IsNullOrEmpty(theNamespacedId)) return;
			lock (sLock)
			{
				if (!sContentTombstones[theKind].ContainsKey(theOldTypeId))
					sContentTombstones[theKind][theOldTypeId] = theNamespacedId;
			}
		}

		internal static bool IsContentTombstoned(int theKind, int theTypeId, out string theNamespacedId)
		{
			theNamespacedId = null;
			if (theKind < 0 || theKind > 2) return false;
			lock (sLock) { return sContentTombstones[theKind].TryGetValue(theTypeId, out theNamespacedId); }
		}

		internal static int GetTombstoneCount(int theKind)
		{
			if (theKind < 0 || theKind > 2) return 0;
			lock (sLock) { return sContentTombstones[theKind].Count; }
		}

		/// <summary>分配数字 Id：先尝试为重新加载的同命名空间内容认领回自己的墓碑号段，再跳过仍被墓碑占用的号。</summary>
		private static int AllocateNumericIdLocked(int theKind, Dictionary<int, bool> theOccupied, ref int theNext, int theMaxExclusive, string theNamespacedKey)
		{
			Dictionary<int, string> tombstones = sContentTombstones[theKind];
			List<int> matching = null;
			foreach (KeyValuePair<int, string> kv in tombstones)
			{
				if (!string.Equals(kv.Value, theNamespacedKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (matching == null) matching = new List<int>();
				matching.Add(kv.Key);
			}
			if (matching != null)
			{
				matching.Sort();
				for (int i = 0; i < matching.Count; i++)
				{
					int candidate = matching[i];
					tombstones.Remove(candidate);
					if (!theOccupied.ContainsKey(candidate))
					{
						if (candidate >= theNext) theNext = candidate + 1;
						return candidate;
					}
				}
			}
			while (theNext < theMaxExclusive && (theOccupied.ContainsKey(theNext) || tombstones.ContainsKey(theNext))) theNext++;
			if (theNext >= theMaxExclusive) throw new InvalidOperationException("自定义内容数字 Id 已耗尽");
			int id = theNext++;
			return id;
		}

		/// <summary>仅当命名空间内容当前存在且处于活动状态时解析数字 Id（缺失/停用内容不参与映射）。</summary>
		internal static bool TryResolveActiveContentId(int theKind, string theNamespacedId, out int theNumericId)
		{
			theNumericId = -1;
			if (string.IsNullOrEmpty(theNamespacedId)) return false;
			lock (sLock)
			{
				int id;
				if (theKind == 0)
				{
					if (!TryResolveNamespacedId(sPlantIds, theNamespacedId, out id)) return false;
					ModPlantDefinition def; if (!sPlants.TryGetValue(id, out def) || def == null || !def.IsActive) return false;
				}
				else if (theKind == 1)
				{
					if (!TryResolveNamespacedId(sProjectileIds, theNamespacedId, out id)) return false;
					ModProjectileDefinition def; if (!sProjectiles.TryGetValue(id, out def) || def == null || !def.IsActive) return false;
				}
				else if (theKind == 2)
				{
					if (!TryResolveNamespacedId(sZombieIds, theNamespacedId, out id)) return false;
					ModZombieArchetypeDefinition def; if (!sZombies.TryGetValue(id, out def) || def == null || !def.IsActive) return false;
				}
				else return false;
				theNumericId = id;
				return true;
			}
		}

		// ================= 注册 API =================

		/// <summary>引擎命名空间规范化：所有 MOD 内容/形态的稳定键为 ownerId:localId；同一本地名在不同 MOD 下天然隔离。</summary>
		private static string CanonicalNamespacedId(string theOwner, string theLocalId)
		{
			string owner = string.IsNullOrEmpty(theOwner) ? "unknown" : theOwner;
			string raw = theLocalId ?? string.Empty;
			string prefix = owner + ":";
			if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(prefix.Length);
			return owner + ":" + raw;
		}

		private static void RebuildFormsLocked(int theSeedType)
		{
			sSelectableCache = null;
			ModPlantFormDefinition[] oldForms;
			sForms.TryGetValue(theSeedType, out oldForms);
			List<FormContribution> contribs;
			if (!sFormContributions.TryGetValue(theSeedType, out contribs) || contribs == null || contribs.Count == 0)
			{
				sForms.Remove(theSeedType);
				MigrateFormIndicesLocked(theSeedType, oldForms, null);
				return;
			}
			List<ModPlantFormDefinition> merged = new List<ModPlantFormDefinition>();
			for (int c = 0; c < contribs.Count; c++)
			{
				if (contribs[c] != null && contribs[c].Forms != null) merged.AddRange(contribs[c].Forms);
			}
			if (merged.Count == 0) sForms.Remove(theSeedType);
			else sForms[theSeedType] = merged.ToArray();
			ModPlantFormDefinition[] newForms; sForms.TryGetValue(theSeedType, out newForms);
			MigrateFormIndicesLocked(theSeedType, oldForms, newForms);
		}

		/// <summary>形态段重排/撤销后按稳定 NamespacedId 迁移存活植物与种子包的形态索引；引用已移除形态的实体回退首形态并刷新生命。</summary>
		private static void MigrateFormIndicesLocked(int theSeedType, ModPlantFormDefinition[] oldForms, ModPlantFormDefinition[] newForms)
		{
			if (oldForms == null || oldForms.Length == 0 || newForms == null || newForms.Length == 0 || object.ReferenceEquals(oldForms, newForms)) return;
			Func<int, int> mapIndex = delegate(int oldIndex)
			{
				if (oldIndex < 0 || oldIndex >= oldForms.Length) return 0;
				ModPlantFormDefinition old = oldForms[oldIndex];
				if (old == null) return 0;
				int found = -1;
				for (int i = 0; i < newForms.Length; i++)
				{
					ModPlantFormDefinition nf = newForms[i]; if (nf == null) continue;
					if (object.ReferenceEquals(old, nf) || (!string.IsNullOrEmpty(old.NamespacedId) && string.Equals(old.NamespacedId, nf.NamespacedId, StringComparison.OrdinalIgnoreCase))) { found = i; break; }
				}
				return found;
			};
			try
			{
				LawnApp app = Sexy.GlobalStaticVars.gLawnApp as LawnApp;
				Board board = app != null ? app.mBoard : null;
				if (board != null)
				{
					if (board.mPlants != null) foreach (Plant p in board.mPlants)
					{
						if (p == null || (int)p.mSeedType != theSeedType) continue;
						int mapped = mapIndex(p.mModFormIndex);
						if (mapped == p.mModFormIndex) continue;
						p.mModFormIndex = mapped < 0 ? 0 : mapped;
						if (mapped < 0)
						{
							// 被使用形态已撤销：回退首形态基础计数/生命，避免继续引用不存在的旧形态。
							ModPlantFormDefinition fallback = newForms[0];
							p.mModFormSwitchCooldown = 0;
							p.mModFormSunCounter = fallback.SunProduction > 0 ? Math.Max(1, fallback.SunInterval / 2) : 0;
							p.mModFormAttackCounter = fallback.AttackInterval > 0 ? fallback.AttackInterval / 2 : 0;
							ApplyFormHealth(p, fallback, 1f);
						}
					}
					if (board.mSeedBank != null && board.mSeedBank.mSeedPackets != null) foreach (SeedPacket packet in board.mSeedBank.mSeedPackets)
					{
						if (packet == null || (int)packet.mPacketType != theSeedType || packet.mModEntryFormIndex < 0) continue;
						int mapped = mapIndex(packet.mModEntryFormIndex);
						packet.mModEntryFormIndex = mapped < 0 ? 0 : mapped;
					}
				}
			}
			catch (Exception ex) { LogBehaviourError("MigrateFormIndices", ex); }
		}

		private static void SetFormContributionLocked(int theSeedType, string theOwner, ModPlantFormDefinition[] theForms, bool theAutoBaseOnly = false)
		{
			if (theForms == null || theForms.Length == 0) throw new ArgumentException("至少需要一个形态");
			string owner = string.IsNullOrEmpty(theOwner) ? "unknown" : theOwner;
			List<FormContribution> contribs;
			if (!sFormContributions.TryGetValue(theSeedType, out contribs) || contribs == null)
			{
				contribs = new List<FormContribution>();
				sFormContributions[theSeedType] = contribs;
			}
			FormContribution existing = contribs.Find(c => c != null && string.Equals(c.OwnerId, owner, StringComparison.OrdinalIgnoreCase));
			// 自定义植物注册时自动生成的首形态代表“最原始的样子”；同 Owner 再追加形态时保留它作为 0 号形态，除非显式提供同 Id("base") 的形态替换。
			ModPlantFormDefinition preservedBase = null;
			List<ModPlantFormDefinition> supplied = new List<ModPlantFormDefinition>(theForms);
			if (!theAutoBaseOnly && existing != null && existing.AutoBase && existing.Forms != null && existing.Forms.Length > 0)
			{
				preservedBase = existing.Forms[0];
				for (int i = 0; i < supplied.Count; i++)
				{
					if (supplied[i] != null && !string.IsNullOrEmpty(supplied[i].Id) && string.Equals(supplied[i].Id, preservedBase.Id, StringComparison.OrdinalIgnoreCase))
					{
						preservedBase = supplied[i];
						supplied.RemoveAt(i);
						break;
					}
				}
			}
			HashSet<string> localIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string prefix = owner + ":";
			for (int i = 0; i < supplied.Count; i++)
			{
				if (supplied[i] == null) throw new ArgumentException("形态列表不能包含 null");
				string localId = supplied[i].Id;
				if (string.IsNullOrEmpty(localId)) localId = "form" + i;
				if (localId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) localId = localId.Substring(prefix.Length);
				if (!localIds.Add(localId)) throw new InvalidOperationException("同一 MOD 对植物 seed=" + theSeedType + " 注册了重复形态本地 Id: " + localId);
				supplied[i].OwnerId = owner;
				supplied[i].Id = localId;
				supplied[i].NamespacedId = owner + ":" + localId;
			}
			ModPlantFormDefinition[] finalForms;
			if (preservedBase != null)
			{
				string baseLocalId = string.IsNullOrEmpty(preservedBase.Id) ? "base" : preservedBase.Id;
				if (baseLocalId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) baseLocalId = baseLocalId.Substring(prefix.Length);
				preservedBase.OwnerId = owner; preservedBase.Id = baseLocalId; preservedBase.NamespacedId = owner + ":" + baseLocalId;
				List<ModPlantFormDefinition> merged = new List<ModPlantFormDefinition>();
				merged.Add(preservedBase);
				merged.AddRange(supplied);
				finalForms = merged.ToArray();
			}
			else
			{
				finalForms = supplied.ToArray();
			}
			FormContribution newContribution = new FormContribution { OwnerId = owner, Forms = finalForms, AutoBase = theAutoBaseOnly || preservedBase != null };
			if (existing != null) contribs[contribs.IndexOf(existing)] = newContribution;
			else contribs.Add(newContribution);
			RebuildFormsLocked(theSeedType);
		}

		/// <summary>校验头像合成规则；SourceVisualSeed 必须为 -1 或 0..48，Scale 必须为正有限数。</summary>
		private static void ValidateAvatarRule(ModPlantAvatarRule theRule, string theContext)
		{
			if (theRule == null) return;
			if (theRule.ArtId != null)
			{
				string artId = theRule.ArtId.Trim();
				if (artId.Length == 0 || artId.Length > 200)
					throw new ArgumentException(theContext + " 的 AvatarRule.ArtId 不能为空白或超过 200 字符");
				for (int i = 0; i < artId.Length; i++)
				{
					if (char.IsWhiteSpace(artId[i]) || char.IsControl(artId[i]))
						throw new ArgumentException(theContext + " 的 AvatarRule.ArtId 不能包含空白或控制字符");
				}
				theRule.ArtId = artId;
			}
			if (theRule.ArtFrame < 0)
				throw new ArgumentOutOfRangeException("AvatarRule.ArtFrame", theContext + " 的 AvatarRule.ArtFrame 不能为负数");
			if (theRule.AnimationId != null)
			{
				string animId = theRule.AnimationId.Trim();
				if (animId.Length == 0) theRule.AnimationId = null;
				else
				{
					if (animId.Length > 200) throw new ArgumentException(theContext + " 的 AvatarRule.AnimationId 超过 200 字符");
					for (int i = 0; i < animId.Length; i++)
					{
						if (char.IsWhiteSpace(animId[i]) || char.IsControl(animId[i]))
							throw new ArgumentException(theContext + " 的 AvatarRule.AnimationId 不能包含空白或控制字符");
					}
					theRule.AnimationId = animId;
				}
			}
			if (theRule.AnimationTrack != null)
			{
				string track = theRule.AnimationTrack.Trim();
				if (track.Length == 0) theRule.AnimationTrack = null;
				else
				{
					if (track.Length > 200) throw new ArgumentException(theContext + " 的 AvatarRule.AnimationTrack 超过 200 字符");
					for (int i = 0; i < track.Length; i++)
						if (char.IsControl(track[i])) throw new ArgumentException(theContext + " 的 AvatarRule.AnimationTrack 不能包含控制字符");
					theRule.AnimationTrack = track;
				}
			}
			if (float.IsNaN(theRule.AnimationTime) || float.IsInfinity(theRule.AnimationTime) || theRule.AnimationTime < 0f)
				throw new ArgumentOutOfRangeException("AvatarRule.AnimationTime", theContext + " 的 AvatarRule.AnimationTime 必须为不小于 0 的有限数");
			if (theRule.SourceVisualSeed < -1 || theRule.SourceVisualSeed > (int)SeedType.SEED_IMITATER)
				throw new ArgumentOutOfRangeException("AvatarRule.SourceVisualSeed", theContext + " 的 AvatarRule.SourceVisualSeed 必须为 -1 或 0..48（原版缓存植物头像种子）");
			if (float.IsNaN(theRule.Scale) || float.IsInfinity(theRule.Scale) || theRule.Scale <= 0f)
				throw new ArgumentOutOfRangeException("AvatarRule.Scale", theContext + " 的 AvatarRule.Scale 必须为大于 0 的有限数");
		}

		/// <summary>解析某植物在指定形态索引下实际生效的形态定义；未启用多形态/无形态时返回 null。</summary>
		internal static ModPlantFormDefinition GetResolvedFormDefinition(int theSeedType, int theFormIndex)
		{
			if (!IsPlantFormsEnabled(theSeedType)) return null;
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return null;
			int idx = theFormIndex >= 0 && theFormIndex < forms.Length ? theFormIndex : 0;
			return forms[idx];
		}

		/// <summary>注册新植物，返回分配给它的自定义 SeedType 数值（>=100）。</summary>
	public static int RegisterPlant(ModPlantDefinition theDef) { return RegisterPlant(theDef, null); }
	public static int RegisterPlant(ModPlantDefinition theDef, string ownerOverride)
		{
			if (theDef == null || string.IsNullOrEmpty(theDef.Id))
			{
				throw new ArgumentException("植物定义与 Id 不能为空");
			}
			ValidateAvatarRule(theDef.AvatarRule, "植物 " + theDef.Id);
			string owner = !string.IsNullOrWhiteSpace(ownerOverride) ? ownerOverride.Trim() : ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			string namespacedKey = CanonicalNamespacedId(owner, theDef.Id);
			lock (sLock)
			{
				int existing;
				if (sPlantIds.TryGetValue(namespacedKey, out existing))
				{
					theDef.OwnerId = owner; theDef.NamespacedId = namespacedKey; theDef.IsActive = true;
					sPlants[existing] = theDef;
					ModPlantFormDefinition form = FromPlantDefinition(theDef); form.OwnerId = owner; form.Id = "base";
					SetFormContributionLocked(existing, owner, new ModPlantFormDefinition[] { form }, true);
					sEnginePlantDefs[existing] = BuildEnginePlantDef(existing, theDef);
					sDisabledFormSeeds.Remove(existing);
					sSelectableCache = null;
					return existing;
				}
				if (sNextPlantSeed >= ModContentLimits.SeedArraySize)
				{
					throw new InvalidOperationException("自定义植物数量已达上限");
				}
				Dictionary<int, bool> occupiedPlants = new Dictionary<int, bool>();
				foreach (int existingId in sPlants.Keys) occupiedPlants[existingId] = true;
				int seedId = AllocateNumericIdLocked(0, occupiedPlants, ref sNextPlantSeed, ModContentLimits.SeedArraySize, namespacedKey);
				theDef.OwnerId = owner; theDef.NamespacedId = namespacedKey; theDef.IsActive = true;
				sPlantIds[namespacedKey] = seedId;
				sPlants[seedId] = theDef;
				ModPlantFormDefinition firstForm = FromPlantDefinition(theDef); firstForm.OwnerId = owner; firstForm.Id = "base";
				SetFormContributionLocked(seedId, owner, new ModPlantFormDefinition[] { firstForm }, true);
				sEnginePlantDefs[seedId] = BuildEnginePlantDef(seedId, theDef);
				sSelectableCache = null;
				Console.WriteLine("[mod_content] 注册新植物 " + namespacedKey + " -> seedId=" + seedId + " (" + theDef.Name + ")");
				return seedId;
			}
		}

		/// <summary>
		/// 为调用方 Owner 注册或替换其对该植物的形态贡献段：同 Owner 再次调用会在原位置替换自己的段，其他 Owner 已注册的段原样保留，新 Owner 的段追加到末尾。
		/// 若该 Owner 现有的段来自自定义植物自动生成的基础形态，则会把那个 0 号基础形态保留在本段最前，除非本次显式提供同 Id（通常为 "base"）的形态将其替换。
		/// 注册后该植物恢复启用形态（移除禁用标记）；若该 SeedType 对应自定义植物定义，还会用本次传入的 theForms[0].MaxHealth（仅当其为正数，否则沿用原值）更新植物定义的 MaxHealth，结果至少为 1。参数为空或校验失败时抛出异常。
		/// </summary>
		public static void RegisterPlantForms(int theSeedType, params ModPlantFormDefinition[] theForms)
		{
			if (theForms == null || theForms.Length == 0)
			{
				throw new ArgumentException("至少需要一个形态");
			}
			for (int i = 0; i < theForms.Length; i++)
			{
				if (theForms[i] != null) ValidateAvatarRule(theForms[i].AvatarRule, "形态 " + (string.IsNullOrEmpty(theForms[i].Name) ? i.ToString() : theForms[i].Name));
			}
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				// 命名空间化附加形态：每个 Owner 贡献自己的形态段；同 Owner 重注册替换自己的段，不同 Owner 追加共存，不再整槽冲突。
				SetFormContributionLocked(theSeedType, owner, theForms);
				sDisabledFormSeeds.Remove(theSeedType);
				// 形态可用性变化会改变选卡可选项；所有形态注册入口统一使派生缓存失效。
				sSelectableCache = null;
				ModPlantDefinition plantDef;
				if (sPlants.TryGetValue(theSeedType, out plantDef))
				{
					plantDef.MaxHealth = Math.Max(1, FirstFormMaxHealth(theForms, plantDef.MaxHealth));
				}
			}
		}

		/// <summary>
		/// 注册/更新调用方 Owner（按调用程序集归属）为该植物配置的通用 FormPool 切换池。会克隆传入的 LoadoutForms/SeedBankChildren/ClickGroups：LoadoutForms 为空数组时视为 null；
		/// SeedBankChildren 的次形态列表为空、ClickGroups 含空组或任何形态索引为负/越界时抛出异常。可先于 RegisterPlantForms 调用：若该植物当前已有形态，则立即按实际形态数校验索引；
		/// 若尚无形态，则暂存索引（只拒绝负值），待形态注册后由各运行时查询按实际形态数安全过滤。
		/// </summary>
		public static void RegisterPlantFormPool(int theSeedType, ModPlantFormPoolDefinition thePool)
		{
			if (thePool == null) throw new ArgumentNullException(nameof(thePool));
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			ModPlantFormDefinition[] forms;
			bool hasForms = sForms.TryGetValue(theSeedType, out forms) && forms != null && forms.Length > 0;
			int count = hasForms ? forms.Length : int.MaxValue;
			int[] loadout = thePool.LoadoutForms != null ? (int[])thePool.LoadoutForms.Clone() : null;
			if (loadout != null)
			{
				for (int i = 0; i < loadout.Length; i++)
				{
					if (loadout[i] < 0 || loadout[i] >= count) throw new ArgumentOutOfRangeException(nameof(thePool), "LoadoutForms 包含非法形态索引: " + loadout[i]);
				}
				if (loadout.Length == 0) loadout = null;
			}
			Dictionary<int, int[]> children = new Dictionary<int, int[]>();
			if (thePool.SeedBankChildren != null)
			{
				foreach (KeyValuePair<int, int[]> kv in thePool.SeedBankChildren)
				{
					if (kv.Key < 0 || kv.Key >= count) throw new ArgumentOutOfRangeException(nameof(thePool), "SeedBankChildren 主形态索引非法: " + kv.Key);
					if (kv.Value == null || kv.Value.Length == 0) throw new ArgumentException("SeedBankChildren 的次形态列表不能为空: " + kv.Key, nameof(thePool));
					int[] kids = (int[])kv.Value.Clone();
					for (int i = 0; i < kids.Length; i++)
					{
						if (kids[i] < 0 || kids[i] >= count) throw new ArgumentOutOfRangeException(nameof(thePool), "SeedBankChildren 次形态索引非法: " + kids[i]);
					}
					children[kv.Key] = kids;
				}
			}
			List<int[]> clickGroups = new List<int[]>();
			if (thePool.ClickGroups != null)
			{
				foreach (int[] group in thePool.ClickGroups)
				{
					if (group == null || group.Length == 0) throw new ArgumentException("ClickGroups 不能包含空组", nameof(thePool));
					int[] copy = (int[])group.Clone();
					for (int i = 0; i < copy.Length; i++)
					{
						if (copy[i] < 0 || copy[i] >= count) throw new ArgumentOutOfRangeException(nameof(thePool), "ClickGroups 形态索引非法: " + copy[i]);
					}
					clickGroups.Add(copy);
				}
			}
			lock (sLock)
			{
				Dictionary<string, ModPlantFormPoolDefinition> contribs;
				if (!sFormPoolContributions.TryGetValue(theSeedType, out contribs) || contribs == null) { contribs = new Dictionary<string, ModPlantFormPoolDefinition>(StringComparer.OrdinalIgnoreCase); sFormPoolContributions[theSeedType] = contribs; }
				ModPlantFormPoolDefinition stored = new ModPlantFormPoolDefinition();
				stored.OwnerId = owner;
				stored.ContributorOwners.Add(owner);
				stored.LoadoutForms = loadout;
				stored.SeedBankChildren = children;
				stored.ClickGroups = clickGroups.ToArray();
				contribs[owner] = stored;
				RebuildFormPoolLocked(theSeedType);
			}
		}

		/// <summary>按各 Owner 独立贡献重建合并视图；清除/替换一个 Owner 不会丢失或误删其他 Owner 的池配置。</summary>
		private static void RebuildFormPoolLocked(int theSeedType)
		{
			Dictionary<string, ModPlantFormPoolDefinition> contribs;
			if (!sFormPoolContributions.TryGetValue(theSeedType, out contribs) || contribs == null || contribs.Count == 0)
			{
				sFormPools.Remove(theSeedType);
				return;
			}
			ModPlantFormPoolDefinition merged = new ModPlantFormPoolDefinition();
			List<int> loadout = new List<int>();
			List<int[]> groups = new List<int[]>();
			bool anyLoadout = false;
			foreach (ModPlantFormPoolDefinition c in contribs.Values)
			{
				if (c == null) continue;
				if (string.IsNullOrEmpty(merged.OwnerId)) merged.OwnerId = c.OwnerId;
				merged.ContributorOwners.Add(c.OwnerId);
				if (c.LoadoutForms != null && c.LoadoutForms.Length > 0)
				{
					anyLoadout = true;
					foreach (int v in c.LoadoutForms) if (!loadout.Contains(v)) loadout.Add(v);
				}
				if (c.SeedBankChildren != null)
				foreach (KeyValuePair<int, int[]> kv in c.SeedBankChildren)
				{
					int[] old; List<int> kids;
					if (merged.SeedBankChildren.TryGetValue(kv.Key, out old) && old != null) kids = new List<int>(old); else kids = new List<int>();
					if (kv.Value != null) foreach (int v in kv.Value) if (!kids.Contains(v)) kids.Add(v);
					merged.SeedBankChildren[kv.Key] = kids.ToArray();
				}
				if (c.ClickGroups != null) foreach (int[] g in c.ClickGroups) if (g != null) groups.Add((int[])g.Clone());
			}
			merged.LoadoutForms = anyLoadout && loadout.Count > 0 ? loadout.ToArray() : null;
			merged.ClickGroups = groups.ToArray();
			sFormPools[theSeedType] = merged;
		}

		/// <summary>清除调用方 Owner 为指定植物配置的 FormPool 贡献并重建合并视图；仅当已无其他 Owner 的贡献时才移除池配置并恢复旧版扁平全形态循环。</summary>
		public static void ClearPlantFormPool(int theSeedType)
		{
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Dictionary<string, ModPlantFormPoolDefinition> contribs;
				if (sFormPoolContributions.TryGetValue(theSeedType, out contribs) && contribs != null && contribs.Remove(owner)) RebuildFormPoolLocked(theSeedType);
			}
		}

		public static ModPlantFormPoolDefinition GetPlantFormPool(int theSeedType)
		{
			lock (sLock)
			{
				ModPlantFormPoolDefinition pool;
				return sFormPools.TryGetValue(theSeedType, out pool) ? pool : null;
			}
		}

		/// <summary>注册新子弹，返回分配给它的自定义 ProjectileType 数值（>=200）。</summary>
	public static int RegisterProjectile(ModProjectileDefinition theDef) { return RegisterProjectile(theDef, null); }
	public static int RegisterProjectile(ModProjectileDefinition theDef, string ownerOverride)
		{
			if (theDef == null || string.IsNullOrEmpty(theDef.Id))
			{
				throw new ArgumentException("子弹定义与 Id 不能为空");
			}
			string owner = !string.IsNullOrWhiteSpace(ownerOverride) ? ownerOverride.Trim() : ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			string namespacedKey = CanonicalNamespacedId(owner, theDef.Id);
			lock (sLock)
			{
				int existing;
				if (sProjectileIds.TryGetValue(namespacedKey, out existing))
				{
					theDef.OwnerId = owner; theDef.NamespacedId = namespacedKey; theDef.IsActive = true;
					sProjectiles[existing] = theDef;
					sEngineProjectileDefs[existing] = new ProjectileDefinition((ProjectileType)existing, 0, theDef.Damage);
					return existing;
				}
				Dictionary<int, bool> occupiedProjectiles = new Dictionary<int, bool>();
				foreach (int existingId in sProjectiles.Keys) occupiedProjectiles[existingId] = true;
				int typeId = AllocateNumericIdLocked(1, occupiedProjectiles, ref sNextProjectileType, int.MaxValue, namespacedKey);
				theDef.OwnerId = owner; theDef.NamespacedId = namespacedKey; theDef.IsActive = true;
				sProjectileIds[namespacedKey] = typeId;
				sProjectiles[typeId] = theDef;
				sEngineProjectileDefs[typeId] = new ProjectileDefinition((ProjectileType)typeId, 0, theDef.Damage);
				Console.WriteLine("[mod_content] 注册新子弹 " + namespacedKey + " -> projectileType=" + typeId + " (" + theDef.Name + ", damage=" + theDef.Damage + ", fromZombie=" + theDef.FromZombie + ")");
				return typeId;
			}
		}

		/// <summary>注册僵尸原型/精英怪，返回原型 Id（>=1）。</summary>
	public static int RegisterZombieArchetype(ModZombieArchetypeDefinition theDef) { return RegisterZombieArchetype(theDef, null); }
	public static int RegisterZombieArchetype(ModZombieArchetypeDefinition theDef, string ownerOverride)
		{
			if (theDef == null || string.IsNullOrEmpty(theDef.Id))
			{
				throw new ArgumentException("僵尸原型定义与 Id 不能为空");
			}
			string owner = !string.IsNullOrWhiteSpace(ownerOverride) ? ownerOverride.Trim() : ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			string namespacedKey = CanonicalNamespacedId(owner, theDef.Id);
			string parentKey = string.Empty;
			if (!string.IsNullOrWhiteSpace(theDef.ParentArchetypeId))
			{
				string rawParent = theDef.ParentArchetypeId.Trim();
				if (rawParent.StartsWith(owner + ":", StringComparison.OrdinalIgnoreCase)) parentKey = owner + ":" + rawParent.Substring(owner.Length + 1);
				else if (rawParent.Contains(":")) parentKey = rawParent;
				else parentKey = owner + ":" + rawParent;
				if (string.Equals(parentKey, namespacedKey, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("僵尸原型不能以自己为父级: " + namespacedKey);
			}
			lock (sLock)
			{
				int existing;
				ModZombieArchetypeDefinition previous = null;
				if (sZombieIds.TryGetValue(namespacedKey, out existing))
				{
					sZombies.TryGetValue(existing, out previous);
					theDef.OwnerId = owner; theDef.NamespacedId = namespacedKey; theDef.IsActive = true;
					theDef.ParentNamespacedId = parentKey;
					sZombies[existing] = theDef;
					if (HasZombieParentCycleLocked(namespacedKey))
					{
						if (previous != null) sZombies[existing] = previous; else sZombies.Remove(existing);
						throw new InvalidOperationException("僵尸原型父级循环: " + namespacedKey + " -> " + parentKey);
					}
					return existing;
				}
				Dictionary<int, bool> occupiedZombies = new Dictionary<int, bool>();
				foreach (int existingId in sZombies.Keys) occupiedZombies[existingId] = true;
				int id = AllocateNumericIdLocked(2, occupiedZombies, ref sNextZombieId, int.MaxValue, namespacedKey);
				theDef.OwnerId = owner; theDef.NamespacedId = namespacedKey; theDef.IsActive = true;
				theDef.ParentNamespacedId = parentKey;
				sZombieIds[namespacedKey] = id;
				sZombies[id] = theDef;
				if (HasZombieParentCycleLocked(namespacedKey))
				{
					sZombies.Remove(id); sZombieIds.Remove(namespacedKey);
					throw new InvalidOperationException("僵尸原型父级循环: " + namespacedKey + " -> " + parentKey);
				}
				Console.WriteLine("[mod_content] 注册僵尸原型 " + namespacedKey + " -> archetypeId=" + id + " (" + theDef.Name + ", 精英点数=" + theDef.ElitePoints + (parentKey.Length > 0 ? ", parent=" + parentKey : string.Empty) + ")");
				try { ModDiagnostics.Log("mod_content", "注册僵尸原型 " + namespacedKey + " -> archetypeId=" + id + " (" + theDef.Name + ", 精英点数=" + theDef.ElitePoints + (parentKey.Length > 0 ? ", parent=" + parentKey : string.Empty) + ")"); } catch { }
				return id;
			}
		}

		// ================= 查询 API（公开） =================

		/// <summary>构建关卡存档内容表：每个自定义植物/子弹/僵尸原型及每种形态的“运行时数字标号 → owner:local 稳定 Id”。</summary>
		internal static List<SavedContentId> BuildSaveContentManifest()
		{
			List<SavedContentId> list = new List<SavedContentId>();
			lock (sLock)
			{
				foreach (KeyValuePair<string, int> kv in sPlantIds) list.Add(new SavedContentId { Kind = 0, TypeId = kv.Value, SubId = 0, NamespacedId = kv.Key });
				foreach (KeyValuePair<string, int> kv in sProjectileIds) list.Add(new SavedContentId { Kind = 1, TypeId = kv.Value, SubId = 0, NamespacedId = kv.Key });
				foreach (KeyValuePair<string, int> kv in sZombieIds) list.Add(new SavedContentId { Kind = 2, TypeId = kv.Value, SubId = 0, NamespacedId = kv.Key });
				foreach (KeyValuePair<int, ModPlantFormDefinition[]> kv in sForms)
				{
					if (kv.Value == null) continue;
					for (int i = 0; i < kv.Value.Length; i++)
					{
						ModPlantFormDefinition form = kv.Value[i];
						if (form == null || string.IsNullOrEmpty(form.NamespacedId)) continue;
						list.Add(new SavedContentId { Kind = 3, TypeId = kv.Key, SubId = i, NamespacedId = form.NamespacedId });
					}
				}
			}
			return list;
		}

		private static string GetZombieParentKeyLocked(ModZombieArchetypeDefinition theDef)
		{
			if (theDef == null) return string.Empty;
			if (!string.IsNullOrEmpty(theDef.ParentNamespacedId)) return theDef.ParentNamespacedId;
			if (string.IsNullOrWhiteSpace(theDef.ParentArchetypeId)) return string.Empty;
			string raw = theDef.ParentArchetypeId.Trim();
			if (raw.Contains(":")) return raw;
			string owner = string.IsNullOrEmpty(theDef.OwnerId) ? "unknown" : theDef.OwnerId;
			return owner + ":" + raw;
		}

		private static ModZombieArchetypeDefinition GetZombieParentLocked(ModZombieArchetypeDefinition theDef)
		{
			string key = GetZombieParentKeyLocked(theDef);
			if (string.IsNullOrEmpty(key)) return null;
			int pid;
			ModZombieArchetypeDefinition parent;
			return sZombieIds.TryGetValue(key, out pid) && sZombies.TryGetValue(pid, out parent) ? parent : null;
		}

		private static bool HasZombieParentCycleLocked(string theStartKey)
		{
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string cur = theStartKey;
			while (!string.IsNullOrEmpty(cur))
			{
				if (!seen.Add(cur)) return true;
				int id;
				ModZombieArchetypeDefinition def;
				if (!sZombieIds.TryGetValue(cur, out id) || !sZombies.TryGetValue(id, out def) || def == null) break;
				cur = GetZombieParentKeyLocked(def);
			}
			return false;
		}

		/// <summary>父自定义原型数字 Id；无父级或父级当前未加载返回 -1。</summary>
		public static int GetZombieParentArchetypeId(int theArchetypeId)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition def;
				if (!sZombies.TryGetValue(theArchetypeId, out def) || def == null) return -1;
				string key = GetZombieParentKeyLocked(def);
				int pid;
				return !string.IsNullOrEmpty(key) && sZombieIds.TryGetValue(key, out pid) ? pid : -1;
			}
		}

		/// <summary>沿父链解析最终原版基础 ZombieType；父级缺失/循环时安全回退到当前定义自身的 BaseZombieType。</summary>
		public static int GetZombieEffectiveBaseType(int theArchetypeId)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition def;
				if (!sZombies.TryGetValue(theArchetypeId, out def) || def == null) return 0;
				HashSet<int> visited = new HashSet<int>();
				ModZombieArchetypeDefinition cur = def;
				while (cur != null && visited.Add(GetZombieArchetypeNumericIdLocked(cur)))
				{
					ModZombieArchetypeDefinition parent = GetZombieParentLocked(cur);
					if (parent == null) break;
					cur = parent;
				}
				return cur != null ? cur.BaseZombieType : def.BaseZombieType;
			}
		}

		/// <summary>
		/// 解析基础原型的僵尸点数：未知原型或精英形态（静态 ElitePoints&gt;0 或声明了父级）返回 0，精英绝不继承/重复基础僵尸点数，也不会调用 ZombiePointsProvider。
		/// 非精英优先执行动态 ZombiePointsProvider（成功返回并夹到 ≥0 即采用）；其次静态 ZombiePoints（仅 &gt;0 时采用）；两者都未给出有效值时回退到基础原版 ZombieType 的动态点数（含原版 mZombieValue 覆盖回调），仍无效（≤0）则返回 1。
		/// </summary>
		public static int GetZombiePoints(int theArchetypeId)
		{
			return GetZombiePoints(theArchetypeId, null, -1);
		}

		/// <summary>返回僵尸实例当前绑定的自定义原型数字 Id；未绑定自定义原型（纯原版僵尸）返回 0。</summary>
		public static int GetArchetypeIdOfZombie(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null ? z.mModZombieDefId : 0;
		}

		public static int GetZombiePoints(int theArchetypeId, object theBoard, int theWave)
		{
			ModZombieArchetypeDefinition def;
			int staticPoints;
			int baseType;
			lock (sLock)
			{
				if (!sZombies.TryGetValue(theArchetypeId, out def) || def == null) return 1;
				// 精英形态只消耗 ElitePoints，不携带也不继承 ZombiePoints（动态静态分类一致，避免身份跳变）。
				bool isElite = def.ElitePoints > 0 || !string.IsNullOrEmpty(GetZombieParentKeyLocked(def));
				if (isElite) return 0;
				staticPoints = def.ZombiePoints;
				baseType = def.BaseZombieType;
			}
			ModZombiePointContext ctx = BuildPointContext(theArchetypeId, baseType, false, theBoard, theWave);
			int dynamicValue;
			if (TryInvokePointProvider(def.ZombiePointsProvider, ctx, out dynamicValue)) return Math.Max(0, dynamicValue);
			if (staticPoints > 0) return staticPoints;
			if (baseType >= 0 && baseType < (int)ZombieType.NUM_ZOMBIE_TYPES)
			{
				int v = GetVanillaZombiePoints((ZombieType)baseType, theBoard, theWave);
				if (v > 0) return v;
			}
			return 1;
		}

		/// <summary>读取原型当前生效的精英点数：优先动态 ElitePointsProvider，其次静态 ElitePoints。仅返回点数，不改变精英身份分类。</summary>
		public static int GetElitePoints(int theArchetypeId)
		{
			return GetElitePoints(theArchetypeId, null, -1);
		}

		public static int GetElitePoints(int theArchetypeId, object theBoard, int theWave)
		{
			ModZombieArchetypeDefinition def;
			int staticPoints;
			int baseType;
			lock (sLock)
			{
				if (!sZombies.TryGetValue(theArchetypeId, out def) || def == null) return 0;
				staticPoints = def.ElitePoints;
				baseType = def.BaseZombieType;
			}
			if (def.ElitePointsProvider != null)
			{
				int v;
				if (TryInvokePointProvider(def.ElitePointsProvider, BuildPointContext(theArchetypeId, baseType, false, theBoard, theWave), out v))
					return Math.Max(0, v);
			}
			return staticPoints;
		}

		private static ModZombiePointContext BuildPointContext(int archetypeId, int baseType, bool isVanilla, object boardObj, int wave)
		{
			ModZombiePointContext ctx = new ModZombiePointContext();
			ctx.ArchetypeId = archetypeId; ctx.BaseZombieType = baseType; ctx.IsVanillaZombie = isVanilla;
			ctx.ZombieType = (ZombieType)baseType;
			Board board = boardObj as Board;
			ctx.Board = boardObj;
			if (board != null)
			{
				ctx.Wave = wave >= 0 ? wave : board.mCurrentWave;
				if (board.mApp != null)
				{
					ctx.GameMode = board.mApp.mGameMode;
					try { ctx.Level = board.mApp.mPlayerInfo != null ? board.mApp.mPlayerInfo.mLevel : 0; } catch { }
				}
			}
			else ctx.Wave = wave;
			return ctx;
		}

		private static bool TryInvokePointProvider(Func<ModZombiePointContext, int> provider, ModZombiePointContext ctx, out int value)
		{
			value = 0;
			if (provider == null) return false;
			try { value = provider(ctx); return value >= 0; }
			catch { return false; }
		}

		// ================= 原版僵尸 mZombieValue 动态覆盖（按 ZombieType + Priority + 后注册优先） =================
		private sealed class VanillaPointProviderEntry
		{
			public int Token;
			public string OwnerId = string.Empty;
			public ZombieType Type;
			public int Priority;
			public long Sequence;
			public Func<ModZombiePointContext, int> Provider;
		}

		private static readonly List<VanillaPointProviderEntry> sVanillaPointProviders = new List<VanillaPointProviderEntry>();
		private static int sNextVanillaPointToken;
		private static long sVanillaPointSequence;

		/// <summary>
		/// 注册原版僵尸 mZombieValue 的动态覆盖回调。回调按调用程序集归属的 Owner 记录（用于按 Owner 清理），但求值时所有 Owner 的规则共同参与：
		/// 同类型多条规则先按 Priority 降序、同优先级再按后注册优先求值，与当前 ModContext 的 Owner 无关。
		/// 回调返回 ≥0 时立即采用为本次点数；返回负数或抛异常表示本条不覆盖，继续尝试下一条，全部不覆盖时回退到传入的兜底值（默认取原版 mZombieValue，无效则为 1）。
		/// 返回递增的注册令牌，可用 UnregisterVanillaZombiePointsProvider 注销。
		/// </summary>
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
		public static int RegisterVanillaZombiePointsProvider(ZombieType theType, Func<ModZombiePointContext, int> theProvider, int thePriority = 0)
		{
			if (theProvider == null) throw new ArgumentNullException("theProvider");
			if (theType < ZombieType.ZOMBIE_INVALID || theType >= ZombieType.NUM_ZOMBIE_TYPES) throw new ArgumentOutOfRangeException("theType");
			string owner = "unknown";
			try { owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id; } catch { }
			lock (sLock)
			{
				int token = ++sNextVanillaPointToken;
				sVanillaPointProviders.Add(new VanillaPointProviderEntry { Token = token, OwnerId = owner, Type = theType, Priority = thePriority, Sequence = ++sVanillaPointSequence, Provider = theProvider });
				return token;
			}
		}

		public static bool UnregisterVanillaZombiePointsProvider(int theToken)
		{
			lock (sLock) return sVanillaPointProviders.RemoveAll(e => e.Token == theToken) > 0;
		}

		public static int ClearVanillaZombiePointsProvidersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock) return sVanillaPointProviders.RemoveAll(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) ;
		}

		public static int ClearAllVanillaZombiePointsProviders()
		{
			lock (sLock) { int n = sVanillaPointProviders.Count; sVanillaPointProviders.Clear(); return n; }
		}

		public static int GetVanillaZombiePoints(ZombieType theType)
		{
			return GetVanillaZombiePoints(theType, null, -1);
		}

		public static int GetVanillaZombiePoints(ZombieType theType, object theBoard, int theWave)
		{
			int fallback = 1;
			try { ZombieDefinition zd = Zombie.GetZombieDefinition(theType); if (zd != null && zd.mZombieValue > 0) fallback = zd.mZombieValue; } catch { }
			return GetVanillaZombiePoints(theType, theBoard, theWave, fallback);
		}

		public static int GetVanillaZombiePoints(ZombieType theType, object theBoard, int theWave, int theFallback)
		{
			VanillaPointProviderEntry[] entries;
			lock (sLock)
			{
				entries = sVanillaPointProviders.Where(e => e.Type == theType).OrderByDescending(e => e.Priority).ThenByDescending(e => e.Sequence).ToArray();
			}
			if (entries.Length > 0)
			{
				ModZombiePointContext ctx = BuildPointContext(-1, (int)theType, true, theBoard, theWave);
				for (int i = 0; i < entries.Length; i++)
				{
					int v;
					if (TryInvokePointProvider(entries[i].Provider, ctx, out v)) return Math.Max(0, v);
				}
			}
			return Math.Max(0, theFallback);
		}

		/// <summary>原型的注册默认权重；不存在返回0。基础原型用于波次选怪默认权重，精英原型用于精英池筛选与系统2（权重/精英点数）。</summary>
		public static int GetZombieWeight(int theArchetypeId)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition def;
				return sZombies.TryGetValue(theArchetypeId, out def) && def != null ? def.ZombieWeight : 0;
			}
		}

		/// <summary>刷出占位原版类型：Empty 基线（-1）或越界值时使用普通僵尸作为宿主，由 DrawCallback/行为完全接管外观与逻辑。</summary>
		internal static int GetZombieSpawnBaseType(int theArchetypeId)
		{
			int b = GetZombieEffectiveBaseType(theArchetypeId);
			return (b < 0 || b >= (int)ZombieType.NUM_ZOMBIE_TYPES) ? (int)ZombieType.ZOMBIE_NORMAL : b;
		}

		private static int GetZombieArchetypeNumericIdLocked(ModZombieArchetypeDefinition theDef)
		{
			foreach (KeyValuePair<int, ModZombieArchetypeDefinition> kv in sZombies)
			{
				if (object.ReferenceEquals(kv.Value, theDef)) return kv.Key;
			}
			return -1;
		}

		/// <summary>直接子精英原型数字 Id（当前已注册且激活）；父级未加载的子定义不会出现在任何父级下。</summary>
		public static int[] GetZombieChildArchetypeIds(int theParentArchetypeId)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition parent;
				if (!sZombies.TryGetValue(theParentArchetypeId, out parent) || parent == null) return new int[0];
				List<int> list = new List<int>();
				foreach (KeyValuePair<int, ModZombieArchetypeDefinition> kv in sZombies)
				{
					ModZombieArchetypeDefinition child = kv.Value;
					if (child == null || !child.IsActive) continue;
					ModZombieArchetypeDefinition resolved = GetZombieParentLocked(child);
					if (resolved != null && object.ReferenceEquals(resolved, parent)) list.Add(kv.Key);
				}
				list.Sort();
				return list.ToArray();
			}
		}

		/// <summary>返回僵尸原型解析后的动画绑定列表的新列表副本（含父级继承，供工具/编辑器枚举可调附件部位）；元素仍是原定义中共享的绑定对象，请勿修改。原型不存在时返回空列表。</summary>
		public static System.Collections.Generic.List<ModEntityAnimationBinding> GetZombieResolvedAnimationBindings(int theArchetypeId)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition def;
				if (!sZombies.TryGetValue(theArchetypeId, out def) || def == null) return new System.Collections.Generic.List<ModEntityAnimationBinding>();
				System.Collections.Generic.List<ModEntityAnimationBinding> src = ResolveZombieAnimations(def);
				return src != null ? new System.Collections.Generic.List<ModEntityAnimationBinding>(src) : new System.Collections.Generic.List<ModEntityAnimationBinding>();
			}
		}

		/// <summary>判断某原型是否为指定祖先原型的后代（沿父链）；自身不算自己的后代。</summary>
		public static bool IsZombieArchetypeDescendantOf(int theArchetypeId, int theAncestorId)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition cur;
				if (!sZombies.TryGetValue(theArchetypeId, out cur) || cur == null) return false;
				HashSet<int> visited = new HashSet<int>();
				while (cur != null)
				{
					int curId = GetZombieArchetypeNumericIdLocked(cur);
					if (curId == theAncestorId) return curId != theArchetypeId;
					if (curId < 0 || !visited.Add(curId)) return false;
					cur = GetZombieParentLocked(cur);
				}
				return false;
			}
		}

		/// <summary>解析原型实际使用的 Behaviour：自身未提供时沿父链继承最近父级 Behaviour（子级可显式覆盖）。</summary>
		internal static ModZombieBehaviour ResolveZombieBehaviour(ModZombieArchetypeDefinition theDef)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition cur = theDef;
				HashSet<ModZombieArchetypeDefinition> visited = new HashSet<ModZombieArchetypeDefinition>();
				while (cur != null && visited.Add(cur))
				{
					if (cur.Behaviour != null) return cur.Behaviour;
					cur = GetZombieParentLocked(cur);
				}
				return null;
			}
		}

		/// <summary>解析原型实际使用的自定义动画绑定：自身未提供时沿父链继承最近父级列表（子级可完整覆盖）。</summary>
		internal static System.Collections.Generic.List<ModEntityAnimationBinding> ResolveZombieAnimations(ModZombieArchetypeDefinition theDef)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition cur = theDef;
				HashSet<ModZombieArchetypeDefinition> visited = new HashSet<ModZombieArchetypeDefinition>();
				while (cur != null && visited.Add(cur))
				{
					if (cur.Animations != null && cur.Animations.Count > 0) return cur.Animations;
					cur = GetZombieParentLocked(cur);
				}
				return null;
			}
		}

		/// <summary>返回实际提供动画列表的定义 Owner（跨 Owner 继承时裸本地重动画 Id 必须按父定义 Owner 解释）。</summary>
		internal static string ResolveZombieAnimationOwner(ModZombieArchetypeDefinition theDef)
		{
			lock (sLock)
			{
				ModZombieArchetypeDefinition cur = theDef;
				HashSet<ModZombieArchetypeDefinition> visited = new HashSet<ModZombieArchetypeDefinition>();
				while (cur != null && visited.Add(cur))
				{
					if (cur.Animations != null && cur.Animations.Count > 0) return cur.OwnerId;
					cur = GetZombieParentLocked(cur);
				}
				return theDef != null ? theDef.OwnerId : null;
			}
		}

		public static bool IsCustomPlant(int theSeedType)
		{
			if (sPlants.Count == 0) return false;
			return sPlants.ContainsKey(theSeedType);
		}

		public static bool IsCustomProjectile(int theProjectileType)
		{
			if (sProjectiles.Count == 0) return false;
			return sProjectiles.ContainsKey(theProjectileType);
		}

		public static bool IsPlantAlwaysAvailable(int theSeedType)
		{
			ModPlantDefinition def;
			return sPlants.TryGetValue(theSeedType, out def) && def != null && def.IsActive && def.AlwaysAvailable;
		}

		public static string GetPlantName(int theSeedType)
		{
			ModPlantDefinition def;
			return sPlants.TryGetValue(theSeedType, out def) ? def.Name : null;
		}

		/// <summary>当前处于启用状态（IsActive=true）的自定义植物 SeedType 数值列表，按数值升序；已软停用的植物不包含在内。</summary>
		public static int[] GetCustomPlantSeedTypes()
		{
			lock (sLock) { return sPlants.Where(kv => kv.Value != null && kv.Value.IsActive).Select(kv => kv.Key).OrderBy(k => k).ToArray(); }
		}

		/// <summary>选卡候选种子列表（带缓存）：原版 0~48 + 全部处于启用状态的自定义植物（按数值升序），不含已软停用的植物；解锁/进度等可用性由选卡界面在此基础上另行筛选。</summary>
		public static int[] GetSelectableSeedTypes()
		{
			lock (sLock)
			{
				if (sSelectableCache == null)
				{
					List<int> list = new List<int>(49 + sPlants.Count);
					for (int i = 0; i < 49; i++) list.Add(i);
					foreach (int id in sPlants.Where(kv => kv.Value != null && kv.Value.IsActive).Select(kv => kv.Key).OrderBy(k => k)) list.Add(id);
					sSelectableCache = list.ToArray();
				}
				return sSelectableCache;
			}
		}

		public static ModPlantDefinition GetPlantDefinition(int theSeedType)
		{
			ModPlantDefinition def;
			return sPlants.TryGetValue(theSeedType, out def) ? def : null;
		}

		/// <summary>查询植物当前注册的形态数组（定义对象只读使用；无则返回空数组）。</summary>
		public static ModPlantFormDefinition[] GetPlantForms(int theSeedType)
		{
			ModPlantFormDefinition[] forms;
			return sForms.TryGetValue(theSeedType, out forms) && forms != null ? (ModPlantFormDefinition[])forms.Clone() : new ModPlantFormDefinition[0];
		}

		/// <summary>指定形态当前是否可用（未绑定解锁规则的形态默认可用；绑定后按解锁规则判定）。</summary>
		public static bool IsPlantFormAvailable(int theSeedType, int theFormIndex)
		{
			return ModAwardUnlockApi.IsPlantFormUnlocked(theSeedType, theFormIndex, Sexy.GlobalStaticVars.gLawnApp);
		}

		/// <summary>从 theStart 起环形查找首个可用形态索引；无可用时回退到合法的 theStart（越界为 0）。</summary>
		private static int FirstAvailableFormIndex(int theSeedType, ModPlantFormDefinition[] theForms, int theStart = 0)
		{
			if (theForms == null || theForms.Length == 0) return 0;
			int start = (theStart >= 0 && theStart < theForms.Length) ? theStart : 0;
			for (int i = 0; i < theForms.Length; i++)
			{
				int idx = (start + i) % theForms.Length;
				if (theForms[idx] != null && IsPlantFormAvailable(theSeedType, idx)) return idx;
			}
			return start;
		}

		/// <summary>按给定顺序过滤出合法且当前可用的形态索引。</summary>
		private static List<int> FilterAvailableFormIndices(int theSeedType, int[] theCandidates, ModPlantFormDefinition[] theForms)
		{
			List<int> list = new List<int>();
			if (theCandidates == null) return list;
			for (int i = 0; i < theCandidates.Length; i++)
			{
				int idx = theCandidates[i];
				if (theForms == null || idx < 0 || idx >= theForms.Length || theForms[idx] == null) continue;
				if (!IsPlantFormAvailable(theSeedType, idx)) continue;
				if (!list.Contains(idx)) list.Add(idx);
			}
			return list;
		}

		private static bool HasMultipleAvailableForms(int theSeedType, ModPlantFormDefinition[] theForms)
		{
			if (theForms == null || theForms.Length <= 1) return false;
			int available = 0;
			for (int i = 0; i < theForms.Length; i++)
			{
				if (theForms[i] != null && IsPlantFormAvailable(theSeedType, i) && ++available > 1) return true;
			}
			return false;
		}

		internal static int GetNextAvailableFormIndex(int theSeedType, int theCurrentFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return theCurrentFormIndex;
			int cur = (theCurrentFormIndex >= 0 && theCurrentFormIndex < forms.Length) ? theCurrentFormIndex : 0;
			for (int step = 1; step <= forms.Length; step++)
			{
				int idx = (cur + step) % forms.Length;
				if (forms[idx] != null && IsPlantFormAvailable(theSeedType, idx)) return idx;
			}
			return cur;
		}

		// ================= P1-11：形态查询与直接设置 =================

		public static int GetFormCount(object thePlant) { Plant p = thePlant as Plant; return p != null ? GetFormCount((int)p.mSeedType) : 0; }
		public static int GetFormCount(int theSeedType)
		{
			if (!IsPlantFormsEnabled(theSeedType)) return 0;
			ModPlantFormDefinition[] forms;
			return sForms.TryGetValue(theSeedType, out forms) && forms != null ? forms.Length : 0;
		}

		public static string[] GetFormNames(object thePlant) { Plant p = thePlant as Plant; return p != null ? GetFormNames((int)p.mSeedType) : new string[0]; }
		public static string[] GetFormNames(int theSeedType)
		{
			ModPlantFormDefinition[] forms = GetPlantForms(theSeedType);
			string[] names = new string[forms.Length];
			for (int i = 0; i < forms.Length; i++) names[i] = forms[i] != null ? forms[i].Name : null;
			return names;
		}

		public static int GetForm(object thePlant) { Plant p = thePlant as Plant; return p != null ? p.mModFormIndex : -1; }

		/// <summary>直接设置植物形态（默认强制：绕过切换冷却且不扣阳光；仍触发 OnFormExit/OnFormEnter 与 PlantFormChanged 事件）。</summary>
		public static bool SetForm(object thePlant, int theIndex)
		{
			return SetForm(thePlant, theIndex, true, false, false);
		}

		/// <summary>
		/// 直接设置植物形态。bypassCooldown=false 时遵守剩余切换冷却；paySun=true 时按目标形态 SwitchSunCost 扣阳光（不足失败）。
		/// 触发旧形态 OnFormExit、重置形态计数/生命上限比例/着色、触发新形态 OnFormEnter 与 PlantFormChanged；不触发 OnClick。
		/// </summary>
		public static bool SetForm(object thePlant, int theIndex, bool bypassCooldown, bool paySun, bool playSound = false)
		{
			Plant p = thePlant as Plant;
			if (p == null || p.mDead || p.mBoard == null) return false;
			if (!IsPlantFormsEnabled((int)p.mSeedType)) return false;
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)p.mSeedType, out forms) || forms == null || forms.Length == 0) return false;
			if (theIndex < 0 || theIndex >= forms.Length) return false;
			int oldIndex = p.mModFormIndex;
			if (oldIndex < 0 || oldIndex >= forms.Length) oldIndex = 0;
			if (oldIndex == theIndex) return false;
			if (!bypassCooldown && p.mModFormSwitchCooldown > 0) return false;
			ModPlantFormDefinition oldForm = forms[oldIndex];
			ModPlantFormDefinition target = forms[theIndex];
			if (target == null) return false;
			if (!IsPlantFormAvailable((int)p.mSeedType, theIndex)) return false;
			if (paySun && target.SwitchSunCost > 0)
			{
				if (!p.mBoard.TakeSunMoney(target.SwitchSunCost)) return false;
			}
			if (oldForm != null && oldForm.Behaviour != null)
			{
				try { oldForm.Behaviour.OnFormExit(GetPlantContext(p), oldIndex, theIndex); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnFormExit", ex); }
			}
			p.mModFormIndex = theIndex;
			p.mModFormSwitchCooldown = Math.Max(0, target.SwitchCooldown);
			p.mModFormSunCounter = target.SunProduction > 0 ? Math.Min(300, Math.Max(1, target.SunInterval / 2)) : 0;
			p.mModFormAttackCounter = 0;
			ApplyFormHealth(p, target, 1f);
			ApplyFormTint(p, target);
			if (target.Behaviour != null)
			{
				ModPlantContext nctx = GetPlantContext(p);
				try { target.Behaviour.OnFormEnter(nctx, oldIndex, theIndex); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnFormEnter", ex); }
			}
			if (playSound) p.mApp.PlaySample(Resources.SOUND_TAP);
			Console.WriteLine("[mod_forms] SetForm " + p.mSeedType + " (" + p.mPlantCol + "," + p.mRow + ") 形态 " + oldIndex + " -> " + theIndex + " 「" + target.Name + "」");
			ModLevelEventApi.RaisePlantFormChanged(p.mBoard, p, oldIndex, theIndex, target.Name, target.Mechanic);
			return true;
		}

		public static ModProjectileDefinition GetProjectileDefinition(int theProjectileType)
		{
			ModProjectileDefinition def;
			return sProjectiles.TryGetValue(theProjectileType, out def) ? def : null;
		}

		public static ModZombieArchetypeDefinition GetZombieArchetype(int theArchetypeId)
		{
			ModZombieArchetypeDefinition def;
			return sZombies.TryGetValue(theArchetypeId, out def) ? def : null;
		}

		/// <summary>当前处于启用状态（IsActive=true）的自定义僵尸原型列表（含普通原型与精英怪），先按静态 ElitePoints 升序、再按 Id 排序；已软停用的原型不包含在内。</summary>
		public static ModZombieArchetypeDefinition[] GetZombieArchetypes()
		{
			lock (sLock) { return sZombies.Values.Where(z => z != null && z.IsActive).OrderBy(z => z.ElitePoints).ThenBy(z => z.Id).ToArray(); }
		}

		// ================= P0：公开 Id 解析、启用状态与注销 =================

		private static bool TryResolveNamespacedId(Dictionary<string, int> theIds, string theInput, out int theNumericId)
		{
			theNumericId = -1;
			if (string.IsNullOrEmpty(theInput)) return false;
			if (theIds.TryGetValue(theInput, out theNumericId)) return true;
			// 兼容旧写法/本地名：唯一匹配 "owner:local" 后缀时解析；不同 MOD 同名时未限定查询视为歧义失败，必须使用 owner:local。
			int found = -1, count = 0;
			string suffix = ":" + theInput;
			foreach (KeyValuePair<string, int> kv in theIds)
			{
				if (kv.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { found = kv.Value; count++; }
			}
			if (count == 1) { theNumericId = found; return true; }
			return false;
		}

		public static bool TryGetPlantSeedTypeById(string theId, out int theSeedType)
		{
			theSeedType = -1;
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock) { return TryResolveNamespacedId(sPlantIds, theId, out theSeedType); }
		}

		public static int GetPlantSeedTypeById(string theId) { int id; return TryGetPlantSeedTypeById(theId, out id) ? id : -1; }

		public static bool TryGetProjectileTypeById(string theId, out int theProjectileType)
		{
			theProjectileType = -1;
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock) { return TryResolveNamespacedId(sProjectileIds, theId, out theProjectileType); }
		}

		public static int GetProjectileTypeById(string theId) { int id; return TryGetProjectileTypeById(theId, out id) ? id : -1; }

		public static bool TryGetZombieArchetypeId(string theId, out int theArchetypeId)
		{
			theArchetypeId = -1;
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock) { return TryResolveNamespacedId(sZombieIds, theId, out theArchetypeId); }
		}

		public static int GetZombieArchetypeId(string theId) { int id; return TryGetZombieArchetypeId(theId, out id) ? id : -1; }

		public static bool IsPlantActive(int theSeedType) { ModPlantDefinition d; return sPlants.TryGetValue(theSeedType, out d) && d != null && d.IsActive; }
		public static bool IsProjectileActive(int theProjectileType) { ModProjectileDefinition d; return sProjectiles.TryGetValue(theProjectileType, out d) && d != null && d.IsActive; }
		public static bool IsZombieArchetypeActive(int theArchetypeId) { ModZombieArchetypeDefinition d; return sZombies.TryGetValue(theArchetypeId, out d) && d != null && d.IsActive; }
		public static string GetPlantOwner(int theSeedType) { ModPlantDefinition d; return sPlants.TryGetValue(theSeedType, out d) && d != null ? d.OwnerId : null; }
		public static string GetProjectileOwner(int theProjectileType) { ModProjectileDefinition d; return sProjectiles.TryGetValue(theProjectileType, out d) && d != null ? d.OwnerId : null; }
		public static string GetZombieArchetypeOwner(int theArchetypeId) { ModZombieArchetypeDefinition d; return sZombies.TryGetValue(theArchetypeId, out d) && d != null ? d.OwnerId : null; }
		public static ModPlantDefinition[] GetAllPlantDefinitions() { lock (sLock) { return sPlants.Values.Where(d => d != null).OrderBy(d => d.Id).ToArray(); } }
		public static ModProjectileDefinition[] GetAllProjectileDefinitions() { lock (sLock) { return sProjectiles.Values.Where(d => d != null).OrderBy(d => d.Id).ToArray(); } }
		public static ModZombieArchetypeDefinition[] GetAllZombieDefinitions() { lock (sLock) { return sZombies.Values.Where(d => d != null).OrderBy(d => d.Id).ToArray(); } }

		/// <summary>软停用植物：从选卡/新关卡移除并清空行为引用；数字 Id 与定义保留给已有植株收尾，同 Id 重注册复用原数字 Id。</summary>
		public static bool UnregisterPlant(string theId)
		{
			lock (sLock)
			{
				int seed;
				if (!TryResolveNamespacedId(sPlantIds, theId, out seed)) return false;
				ModPlantDefinition def;
				string owner = null;
				if (sPlants.TryGetValue(seed, out def) && def != null)
				{
					owner = def.OwnerId;
					def.IsActive = false; def.Behaviour = null; def.DrawCallback = null; def.InitializeCallback = null; def.TickCallback = null; def.DieCallback = null;
					def.TrackRules = null; def.Animations = null; def.AvatarRule = null;
				}
				ModPlantFormDefinition[] forms;
				if (sForms.TryGetValue(seed, out forms) && forms != null)
				{
					for (int i = 0; i < forms.Length; i++)
					{
						ModPlantFormDefinition f = forms[i]; if (f == null || !string.Equals(f.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) continue;
						f.Behaviour = null; f.DrawCallback = null; f.InitializeCallback = null; f.TickCallback = null; f.DieCallback = null; f.AvatarRule = null;
					}
				}
				sDisabledFormSeeds.Add(seed);
				sSelectableCache = null;
				Console.WriteLine("[mod_content] 软停用植物 " + theId + " -> seed=" + seed + "（数字 Id 保留）");
				return true;
			}
		}

		public static bool UnregisterProjectile(string theId)
		{
			lock (sLock)
			{
				int type;
				if (!TryResolveNamespacedId(sProjectileIds, theId, out type)) return false;
				ModProjectileDefinition def;
				if (sProjectiles.TryGetValue(type, out def) && def != null)
				{
					def.IsActive = false; def.Behaviour = null; def.Trajectory = null;
					def.TrajectoryInitialize = null; def.TrajectoryUpdate = null; def.InitializeCallback = null; def.UpdateCallback = null;
					def.ImpactCallback = null; def.PlantHitCallback = null; def.DieCallback = null; def.DrawCallback = null;
				}
				Console.WriteLine("[mod_content] 软停用子弹 " + theId + " -> projectileType=" + type + "（数字 Id 保留）");
				return true;
			}
		}

		public static bool UnregisterZombieArchetype(string theId)
		{
			lock (sLock)
			{
				int id;
				if (!TryResolveNamespacedId(sZombieIds, theId, out id)) return false;
				ModZombieArchetypeDefinition def;
				if (sZombies.TryGetValue(id, out def) && def != null)
				{
					def.IsActive = false; def.Behaviour = null; def.DrawCallback = null; def.SpawnCallback = null;
					def.UpdateCallback = null; def.DeathCallback = null; def.TakeDamageCallback = null; def.TrackRules = null; def.Animations = null;
				}
				Console.WriteLine("[mod_content] 软停用僵尸原型 " + theId + " -> archetypeId=" + id + "（数字 Id 保留）");
				return true;
			}
		}

		/// <summary>按 owner 停用其内容并清空委托引用；数字 Id 保留用于稳定重载。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int n = 0;
			List<string> plantIds, projIds, zombieIds;
			List<int> ownedFormSeeds;
			lock (sLock)
			{
				plantIds = sPlantIds.Where(kv => kv.Key.StartsWith(theOwnerId + ":", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
				projIds = sProjectileIds.Where(kv => kv.Key.StartsWith(theOwnerId + ":", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
				zombieIds = sZombieIds.Where(kv => kv.Key.StartsWith(theOwnerId + ":", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
				ownedFormSeeds = sFormContributions.Where(kv => kv.Value != null && kv.Value.Any(c => c != null && string.Equals(c.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))).Select(kv => kv.Key).ToList();
				sVanillaPointProviders.RemoveAll(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
			}
			foreach (string id in plantIds) if (UnregisterPlant(id)) n++;
			foreach (string id in projIds) if (UnregisterProjectile(id)) n++;
			foreach (string id in zombieIds) if (UnregisterZombieArchetype(id)) n++;
			lock (sLock)
			{
				foreach (int seed in ownedFormSeeds)
				{
					ModPlantDefinition p;
					if (sPlants.TryGetValue(seed, out p) && p != null) continue;
					List<FormContribution> contribs;
					if (sFormContributions.TryGetValue(seed, out contribs) && contribs != null)
					{
						int removed = contribs.RemoveAll(c => c != null && string.Equals(c.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
						if (removed > 0)
						{
							RebuildFormsLocked(seed);
							if (!sForms.ContainsKey(seed)) { sFormContributions.Remove(seed); sDisabledFormSeeds.Remove(seed); }
							Dictionary<string, ModPlantFormPoolDefinition> poolContribs;
							if (sFormPoolContributions.TryGetValue(seed, out poolContribs) && poolContribs != null && poolContribs.Remove(theOwnerId)) RebuildFormPoolLocked(seed);
							n += removed;
						}
					}
				}
				sSelectableCache = null;
			}
			if (n > 0) Console.WriteLine("[mod_content] 已清理 MOD " + theOwnerId + " 的内容注册 " + n + " 项（软停用/保留 Id）");
			return n;
		}

		/// <summary>启停某个 SeedType 的多形态行为（关闭后该植物恢复原版逻辑，例如原版豌豆射手）。</summary>
		public static void SetPlantFormsEnabled(int theSeedType, bool theEnabled)
		{
			lock (sLock)
			{
				if (theEnabled) sDisabledFormSeeds.Remove(theSeedType);
				else sDisabledFormSeeds.Add(theSeedType);
			}
		}

		public static bool IsPlantFormsEnabled(int theSeedType)
		{
			return !sDisabledFormSeeds.Contains(theSeedType);
		}

		/// <summary>是否启用形态的持久着色高亮（关闭后所有形态显示原版颜色）。</summary>
		public static void SetFormTintEnabled(bool theEnabled)
		{
			sFormTintEnabled = theEnabled;
		}

		public static bool IsFormTintEnabled()
		{
			return sFormTintEnabled;
		}

		// ================= 引擎内部使用 =================

		internal static PlantDefinition GetEnginePlantDef(int theSeedType)
		{
			PlantDefinition def;
			return sEnginePlantDefs.TryGetValue(theSeedType, out def) ? def : null;
		}

		internal static ProjectileDefinition GetEngineProjectileDef(int theProjectileType)
		{
			ProjectileDefinition def;
			return sEngineProjectileDefs.TryGetValue(theProjectileType, out def) ? def : null;
		}

		internal static int GetVisualSeedType(int theSeedType)
		{
			ModPlantDefinition def;
			if (sPlants.TryGetValue(theSeedType, out def) && def != null && def.VisualSeedType == ModEmptyType.Value) return (int)SeedType.SEED_PEASHOOTER;
			if (sPlants.TryGetValue(theSeedType, out def) && def.VisualSeedType >= 0 && def.VisualSeedType <= 52)
			{
				return def.VisualSeedType;
			}
			return theSeedType;
		}

		internal static ModPlantFormDefinition[] GetForms(int theSeedType)
		{
			ModPlantFormDefinition[] forms;
			return sForms.TryGetValue(theSeedType, out forms) ? forms : null;
		}

		private static ModPlantFormDefinition FromPlantDefinition(ModPlantDefinition theDef)
		{
			ModPlantFormDefinition form = new ModPlantFormDefinition();
			form.Name = theDef.Name;
			form.SunProduction = theDef.ProducesSun ? theDef.SunPerCycle : 0;
			form.SunInterval = theDef.SunInterval > 0 ? theDef.SunInterval : 1500;
			form.AttackInterval = theDef.AttackInterval;
			form.ShotsPerAttack = Math.Max(1, Math.Min(ModContentLimits.MaxShotsPerAttack, theDef.ShotsPerAttack));
			form.ProjectileType = theDef.ProjectileType;
			form.MaxHealth = theDef.MaxHealth;
			form.Behaviour = theDef.Behaviour;
			form.InitializeCallback = theDef.InitializeCallback;
			form.TickCallback = theDef.TickCallback;
			form.DieCallback = theDef.DieCallback;
			form.DrawCallback = theDef.DrawCallback;
			form.Mechanic = theDef.ProducesSun ? "阳光生产" : (theDef.AttackInterval > 0 ? "射手" : "基础");
			return form;
		}

		private static int FirstFormMaxHealth(ModPlantFormDefinition[] theForms, int theFallback)
		{
			return theForms[0] != null && theForms[0].MaxHealth > 0 ? theForms[0].MaxHealth : theFallback;
		}

		private static PlantDefinition BuildEnginePlantDef(int theSeedId, ModPlantDefinition theDef)
		{
			int visual = Math.Max(0, Math.Min((int)SeedType.SEED_LEFTPEATER, theDef.VisualSeedType));
			PlantDefinition vd = GameConstants.gPlantDefs[visual];
			return new PlantDefinition((SeedType)theSeedId, null, vd.mReanimationType, vd.mPacketIndex,
				Math.Max(0, theDef.Cost), Math.Max(0, theDef.RefreshTime), PlantSubClass.SUBCLASS_NORMAL, 0, theDef.Name);
		}

		// ================= 植物运行时 =================

		/// <summary>
		/// 植物初始化时调用：消费一次入场形态 mModEntryFormIndex（越界、未选择或未解锁时回退首个可用形态），套用该形态的生命上限/当前生命（按比例）、阳光/攻击计数初值与配色，
		/// 并依次触发其 Behaviour.OnInitialize、InitializeCallback，以及植物定义级 Animations 绑定和 TrackRules（后两者仅在定义存在时施加）。
		/// </summary>
		internal static void InitPlant(Plant thePlant)
		{
			if (thePlant == null || sForms.Count == 0) return;
			if (!IsPlantFormsEnabled((int)thePlant.mSeedType)) return;
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)thePlant.mSeedType, out forms) || forms == null || forms.Length == 0) return;
			// 选卡带入形态：仅在植物首次初始化时消费一次 EntryForm；默认 0，越界/未选择/未解锁回退首个可用形态。
			int initialForm = 0;
			if (thePlant.mModEntryFormIndex >= 0 && thePlant.mModEntryFormIndex < forms.Length) initialForm = thePlant.mModEntryFormIndex;
			if (!IsPlantFormAvailable((int)thePlant.mSeedType, initialForm)) initialForm = FirstAvailableFormIndex((int)thePlant.mSeedType, forms, 0);
			thePlant.mModEntryFormIndex = -1;
			ModPlantFormDefinition form = forms[initialForm];
			if (form == null)
			{
				int fallback = FirstAvailableFormIndex((int)thePlant.mSeedType, forms, 0);
				if (fallback >= 0 && fallback < forms.Length && forms[fallback] != null) { initialForm = fallback; form = forms[fallback]; }
				else { form = forms[0]; initialForm = 0; }
			}
			thePlant.mModFormIndex = initialForm;
			thePlant.mModFormSwitchCooldown = 0;
			thePlant.mModFormSunCounter = form.SunProduction > 0 ? TodCommon.RandRangeInt(Math.Min(300, Math.Max(1, form.SunInterval / 2)), Math.Max(1, form.SunInterval / 2)) : 0;
			thePlant.mModFormAttackCounter = form.AttackInterval > 0 ? form.AttackInterval / 2 : 0;
			thePlant.mState = PlantState.STATE_READY;
			ApplyFormHealth(thePlant, form, 1f);
			ApplyFormTint(thePlant, form);
			if (form.Behaviour != null)
			{
				try { form.Behaviour.OnInitialize(GetPlantContext(thePlant)); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnInitialize", ex); }
			}
			if (form.InitializeCallback != null)
			{
				try { form.InitializeCallback(GetPlantContext(thePlant)); }
				catch (Exception ex) { LogBehaviourError("Plant.InitializeCallback", ex); }
			}
			ModPlantDefinition plantDef = GetPlantDefinition((int)thePlant.mSeedType);
			if (plantDef != null)
			{
				if (plantDef.Animations != null && plantDef.Animations.Count > 0)
				{
					try { ModEntityAnimationApi.ApplyBindings(thePlant, plantDef.Animations, plantDef.OwnerId); }
					catch (Exception ex) { LogBehaviourError("PlantAnimations", ex); }
				}
				if (plantDef.TrackRules != null && plantDef.TrackRules.Count > 0)
				{
					ModAnimTrackApi.ApplyTrackRules(thePlant, plantDef.TrackRules);
				}
			}
		}

		/// <summary>植物每 tick 驱动自定义形态行为；返回 true 表示该植物由本系统全权驱动（跳过原版分支）。</summary>
internal static bool TickPlant(Plant thePlant)
		{
			if (thePlant == null) return false;
			if (sForms.Count == 0 || !IsPlantFormsEnabled((int)thePlant.mSeedType)) return TickVanillaPlantOverride(thePlant);
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)thePlant.mSeedType, out forms) || forms == null || forms.Length == 0) return TickVanillaPlantOverride(thePlant);
			int idx = thePlant.mModFormIndex;
			if (idx < 0 || idx >= forms.Length) idx = 0;
			ModPlantFormDefinition form = forms[idx];
			if (form == null) return false;
			if (thePlant.mModFormSwitchCooldown > 0) thePlant.mModFormSwitchCooldown--;
			// 引擎不再内置任何阳光/射击/僵尸行为；具体机制全部由 MOD 绑定的 Behaviour 在公开上下文上实现。
			if (form.Behaviour != null)
			{
				try { form.Behaviour.OnTick(GetPlantContext(thePlant)); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnTick", ex); }
			}
			if (form.TickCallback != null)
			{
				try { form.TickCallback(GetPlantContext(thePlant)); }
				catch (Exception ex) { LogBehaviourError("Plant.TickCallback", ex); }
			}
			return true;
		}


		/// <summary>该植物是否启用了形态系统且当前有至少两个可用形态（官方长按手势只对这类植物生效，兼容单形态自定义植物）；植物为空、死亡与否不影响判断，未启用或只有一个可用形态时返回 false。</summary>
		public static bool HasMultiplePlantForms(object thePlant)
		{
			Plant p = thePlant as Plant;
			if (p == null || sForms.Count == 0) return false;
			if (!IsPlantFormsEnabled((int)p.mSeedType)) return false;
			ModPlantFormDefinition[] forms;
			return sForms.TryGetValue((int)p.mSeedType, out forms) && HasMultipleAvailableForms((int)p.mSeedType, forms);
		}

		/// <summary>指定 SeedType 是否启用了形态系统且当前有至少两个可用形态（选卡长按按 Seed 查询，无需植物实例）；已解锁可用的形态不足两个时返回 false。</summary>
		public static bool HasMultiplePlantFormsForSeed(int theSeedType)
		{
			if (sForms.Count == 0 || !IsPlantFormsEnabled(theSeedType)) return false;
			ModPlantFormDefinition[] forms;
			return sForms.TryGetValue(theSeedType, out forms) && HasMultipleAvailableForms(theSeedType, forms);
		}

		/// <summary>选卡阶段循环切换要带入的形态索引；不修改 ChosenSeed/SeedPacket，仅返回下一个合法索引。</summary>
		public static int CycleLoadoutEntryForm(int theSeedType, int theCurrentFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return 0;
			int cur = (theCurrentFormIndex >= 0 && theCurrentFormIndex < forms.Length) ? theCurrentFormIndex : 0;
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool != null && pool.LoadoutForms != null && pool.LoadoutForms.Length > 0)
			{
				List<int> loadout = FilterAvailableFormIndices(theSeedType, pool.LoadoutForms, forms);
				if (loadout.Count > 0)
				{
					int pos = loadout.IndexOf(cur);
					return loadout[(pos + 1) % loadout.Count];
				}
			}
			// 未配置 FormPool（或池内形态全部未解锁）时：沿整个形态数组顺序循环，只切到当前可用形态。
			for (int step = 1; step <= forms.Length; step++)
			{
				int idx = (cur + step) % forms.Length;
				if (forms[idx] != null && IsPlantFormAvailable(theSeedType, idx)) return idx;
			}
			return cur;
		}

		private static bool PoolContains(int[] theList, int theValue)
		{
			if (theList == null) return false;
			for (int i = 0; i < theList.Length; i++) if (theList[i] == theValue) return true;
			return false;
		}

		/// <summary>
		/// 关卡内卡槽实际将种下的形态：形态系统未启用/无形态时原样返回配置值；否则把配置值规范化到合法索引后，若 FormPool 的 SeedBankChildren 含有该主形态，
		/// 取其候选次形态列表中首个可用者；该列表无任何可用次形态时从当前主形态起环形回退到首个可用形态。未命中主形态映射时，若当前形态可用则保持当前值，否则同样环形回退到首个可用形态。
		/// </summary>
		public static int GetEffectiveSeedBankEntryForm(int theSeedType, int theConfiguredFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return theConfiguredFormIndex;
			int cur = (theConfiguredFormIndex >= 0 && theConfiguredFormIndex < forms.Length) ? theConfiguredFormIndex : 0;
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool != null && pool.SeedBankChildren != null && pool.SeedBankChildren.Count > 0)
			{
				int[] kids;
				if (pool.SeedBankChildren.TryGetValue(cur, out kids) && kids != null && kids.Length > 0)
				{
					for (int i = 0; i < kids.Length; i++)
					{
						int idx = kids[i];
						if (idx >= 0 && idx < forms.Length && forms[idx] != null && IsPlantFormAvailable(theSeedType, idx)) return idx;
					}
					return FirstAvailableFormIndex(theSeedType, forms, cur);
				}
			}
			return IsPlantFormAvailable(theSeedType, cur) ? cur : FirstAvailableFormIndex(theSeedType, forms, cur);
		}

		/// <summary>关卡内卡槽长按循环池：配置 SeedBankChildren 后，只在当前主形态对应的次形态列表中循环；未配置保持旧版整个形态数组循环。</summary>
		public static int CycleSeedBankEntryForm(int theSeedType, int theCurrentConfiguredIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return theCurrentConfiguredIndex;
			int cur = (theCurrentConfiguredIndex >= 0 && theCurrentConfiguredIndex < forms.Length) ? theCurrentConfiguredIndex : 0;
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool == null || pool.SeedBankChildren == null || pool.SeedBankChildren.Count == 0)
			{
				for (int step = 1; step <= forms.Length; step++)
				{
					int idx = (cur + step) % forms.Length;
					if (forms[idx] != null && IsPlantFormAvailable(theSeedType, idx)) return idx;
				}
				return cur;
			}
			int[] kids;
			if (pool.SeedBankChildren.TryGetValue(cur, out kids) && kids != null && kids.Length > 0)
			{
				// 配置值还是主形态时，卡槽实际显示/将种下首个可用次形态；首次长按切到下一个可用次形态。
				List<int> availableKids = FilterAvailableFormIndices(theSeedType, kids, forms);
				if (availableKids.Count == 0) return FirstAvailableFormIndex(theSeedType, forms, cur);
				if (availableKids.Count == 1) return availableKids[0];
				return availableKids[1];
			}
			foreach (KeyValuePair<int, int[]> kv in pool.SeedBankChildren)
			{
				int[] list = kv.Value;
				if (list == null || list.Length == 0) continue;
				if (Array.IndexOf(list, cur) < 0) continue;
				List<int> availableList = FilterAvailableFormIndices(theSeedType, list, forms);
				if (availableList.Count == 0)
				{
					// 当前次形态列表内没有可用形态：退回首个可用形态（避免锁死在未解锁形态）。
					return FirstAvailableFormIndex(theSeedType, forms, cur);
				}
				int pos = availableList.IndexOf(cur);
				if (pos >= 0) return availableList[(pos + 1) % availableList.Count];
				return availableList[0];
			}
			return IsPlantFormAvailable(theSeedType, cur) ? cur : FirstAvailableFormIndex(theSeedType, forms, cur);
		}

		/// <summary>从运行期/次形态索引反查选卡 Loadout 主形态（用于生存模式重新选卡与卡槽锚点推断）：形态系统未启用/无形态时返回 max(0,当前索引)；无 SeedBankChildren 时返回规范化后的当前索引；当前索引本身是某个主形态键时返回它；若是某个主形态的次形态则返回对应主形态键；否则原样返回当前索引。</summary>
		public static int GetLoadoutRootForm(int theSeedType, int theCurrentFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return Math.Max(0, theCurrentFormIndex);
			int cur = (theCurrentFormIndex >= 0 && theCurrentFormIndex < forms.Length) ? theCurrentFormIndex : 0;
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool == null || pool.SeedBankChildren == null || pool.SeedBankChildren.Count == 0) return cur;
			if (pool.SeedBankChildren.ContainsKey(cur)) return cur;
			foreach (KeyValuePair<int, int[]> kv in pool.SeedBankChildren)
			{
				if (PoolContains(kv.Value, cur)) return kv.Key;
			}
			if (pool.LoadoutForms != null && PoolContains(pool.LoadoutForms, cur)) return cur;
			return cur;
		}

		/// <summary>
		/// 植物点击/长按的下一形态：配置了非空 ClickGroups 时，在当前索引所属的循环组内按可用形态环形前进（当前索引被锁定不在可用列表时取该组首个可用形态，组内全部不可用时回退全形态数组的首个可用形态，当前索引不在任何组中则返回原值）；
		/// 未配置 ClickGroups（或无 FormPool）时沿整个形态数组顺序查找下一个可用形态。
		/// </summary>
		public static int GetClickNextFormIndex(int theSeedType, int theCurrentFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return theCurrentFormIndex;
			int cur = (theCurrentFormIndex >= 0 && theCurrentFormIndex < forms.Length) ? theCurrentFormIndex : 0;
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool == null || pool.ClickGroups == null || pool.ClickGroups.Length == 0) return GetNextAvailableFormIndex(theSeedType, cur);
			for (int g = 0; g < pool.ClickGroups.Length; g++)
			{
				int[] group = pool.ClickGroups[g];
				if (group == null || group.Length == 0) continue;
				if (Array.IndexOf(group, cur) < 0) continue;
				List<int> availableGroup = FilterAvailableFormIndices(theSeedType, group, forms);
				if (availableGroup.Count == 0) return FirstAvailableFormIndex(theSeedType, forms, cur);
				int pos = availableGroup.IndexOf(cur);
				if (pos >= 0) return availableGroup[(pos + 1) % availableGroup.Count];
				return availableGroup[0];
			}
			return cur;
		}

		/// <summary>沿整个形态数组顺序查找下一个可用形态（不应用 FormPool 分支分组）。</summary>
		public static int GetNextFormIndex(int theSeedType, int theCurrentFormIndex)
		{
			return GetNextAvailableFormIndex(theSeedType, theCurrentFormIndex);
		}

		/// <summary>官方长按植物切换的下一形态；沿用 ClickGroups 循环组配置语义。</summary>
		public static int GetLongPressNextFormIndex(int theSeedType, int theCurrentFormIndex)
		{
			return GetClickNextFormIndex(theSeedType, theCurrentFormIndex);
		}

		/// <summary>选卡界面显示的形态序号，从 1 开始：若存在非空 LoadoutForms 且当前形态在该池的可用形态子序列中，返回其在该子序列中的位置+1；否则回退为统计整个形态数组中从 0 到当前索引（含）的可用形态数量（至少为 1）。不直接使用注册索引（避免 1 跳到 3）。</summary>
		public static int GetLoadoutDisplayNumber(int theSeedType, int theCurrentFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return 1;
			int cur = (theCurrentFormIndex >= 0 && theCurrentFormIndex < forms.Length) ? theCurrentFormIndex : 0;
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool != null && pool.LoadoutForms != null && pool.LoadoutForms.Length > 0)
			{
				List<int> loadout = FilterAvailableFormIndices(theSeedType, pool.LoadoutForms, forms);
				int pos = loadout.IndexOf(cur);
				if (pos >= 0) return pos + 1;
			}
			int ordinal = 0;
			for (int i = 0; i <= cur && i < forms.Length; i++)
			{
				if (forms[i] != null && IsPlantFormAvailable(theSeedType, i)) ordinal++;
			}
			return Math.Max(1, ordinal);
		}

		/// <summary>关卡内卡槽显示的形态序号，从 1 开始：先解析实际生效形态（GetEffectiveSeedBankEntryForm）；若配置了 SeedBankChildren，则依次在各次形态列表的可用子序列中查找该生效形态，命中则返回其位置+1；未命中时回退为统计整个形态数组中从 0 到生效索引（含）的可用形态数量（至少为 1）。</summary>
		public static int GetSeedBankDisplayNumber(int theSeedType, int theConfiguredFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!IsPlantFormsEnabled(theSeedType) || !sForms.TryGetValue(theSeedType, out forms) || forms == null || forms.Length == 0) return 1;
			int effective = GetEffectiveSeedBankEntryForm(theSeedType, theConfiguredFormIndex);
			ModPlantFormPoolDefinition pool;
			lock (sLock) sFormPools.TryGetValue(theSeedType, out pool);
			if (pool != null && pool.SeedBankChildren != null && pool.SeedBankChildren.Count > 0)
			{
				foreach (KeyValuePair<int, int[]> kv in pool.SeedBankChildren)
				{
					int[] list = kv.Value;
					if (list == null) continue;
					List<int> availableList = FilterAvailableFormIndices(theSeedType, list, forms);
					int pos = availableList.IndexOf(effective);
					if (pos >= 0) return pos + 1;
				}
			}
			int ordinal = 0;
			for (int i = 0; i <= effective && i < forms.Length; i++)
			{
				if (forms[i] != null && IsPlantFormAvailable(theSeedType, i)) ordinal++;
			}
			return Math.Max(1, ordinal);
		}

		public static string GetPlantFormName(int theSeedType, int theFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue(theSeedType, out forms) || forms == null || theFormIndex < 0 || theFormIndex >= forms.Length || forms[theFormIndex] == null) return string.Empty;
			return forms[theFormIndex].Name ?? string.Empty;
		}

		/// <summary>查询指定植物形态的命名空间稳定 Id；不存在返回空字符串。</summary>
		public static string GetPlantFormId(int theSeedType, int theFormIndex)
		{
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue(theSeedType, out forms) || forms == null || theFormIndex < 0 || theFormIndex >= forms.Length || forms[theFormIndex] == null) return string.Empty;
			if (!string.IsNullOrEmpty(forms[theFormIndex].NamespacedId)) return forms[theFormIndex].NamespacedId;
			string owner = string.IsNullOrEmpty(forms[theFormIndex].OwnerId) ? "unknown" : forms[theFormIndex].OwnerId;
			string local = string.IsNullOrEmpty(forms[theFormIndex].Id) ? "form" + theFormIndex : forms[theFormIndex].Id;
			return owner + ":" + local;
		}

		/// <summary>
		/// 官方长按已种下植物切换：按 ClickGroups/全形态顺序求下一可用形态，并以不绕过冷却、实际扣除目标形态 SwitchSunCost、播放点击音效且触发 OnClick 的完整语义请求切换。
		/// 返回 true 表示由形态系统消费了该长按：包括切换成功，也包括冷却中、阳光不足、目标无效被拒绝或目标未解锁（后几类会播放蜂鸣），以及 newIndex==oldIndex 时不切换直接消费；植物为空、形态系统未启用或形态数不足两个时返回 false（交由其他逻辑处理）。
		/// </summary>
		internal static bool HandlePlantLongPress(Plant thePlant)
		{
			if (thePlant == null || sForms.Count == 0) return false;
			if (!IsPlantFormsEnabled((int)thePlant.mSeedType)) return false;
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)thePlant.mSeedType, out forms) || forms == null || forms.Length <= 1) return false;
			int oldIndex = thePlant.mModFormIndex;
			if (oldIndex < 0 || oldIndex >= forms.Length) oldIndex = 0;
			int newIndex = GetLongPressNextFormIndex((int)thePlant.mSeedType, oldIndex);
			if (newIndex == oldIndex) return true; // 无法切到其他形态（如当前形态不在任何 ClickGroups 循环组，或组内仅它可用）：仍消费长按但不切换
			ModPlantFormSwitchOutcome outcome = SwitchFormCore(thePlant, newIndex, ModPlantFormSwitch.TriggerPlantLongPress, false, true, true, true);
			if (outcome == ModPlantFormSwitchOutcome.Cooldown || outcome == ModPlantFormSwitchOutcome.InsufficientSun || outcome == ModPlantFormSwitchOutcome.Rejected || outcome == ModPlantFormSwitchOutcome.Locked)
			{
				if (thePlant.mApp != null) thePlant.mApp.PlaySample(Resources.SOUND_BUZZER);
			}
			return true;
		}

		/// <summary>旧名称兼容别名：现在等同于长按植物切换；短按点击不再调用本入口。</summary>
		internal static bool HandlePlantClick(Plant thePlant)
		{
			return HandlePlantLongPress(thePlant);
		}

		/// <summary>统一形态切换核心：官方长按已种下植物切换与第三方触发器共用同一请求语义（选卡/关卡内卡槽长按只配置种子包 EntryForm，不进入此核心）。</summary>
		internal static ModPlantFormSwitchOutcome SwitchFormCore(Plant thePlant, int theNewIndex, string theTriggerId, bool theBypassCooldown, bool thePaySun, bool thePlaySound, bool theInvokeOnClick)
		{
			if (thePlant == null || thePlant.mDead || thePlant.mBoard == null) return ModPlantFormSwitchOutcome.InvalidCarrier;
			if (sForms.Count == 0 || !IsPlantFormsEnabled((int)thePlant.mSeedType)) return ModPlantFormSwitchOutcome.FormsDisabled;
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)thePlant.mSeedType, out forms) || forms == null || forms.Length == 0) return ModPlantFormSwitchOutcome.FormsDisabled;
			if (theNewIndex < 0 || theNewIndex >= forms.Length) return ModPlantFormSwitchOutcome.InvalidTargetIndex;
			int oldIndex = thePlant.mModFormIndex;
			if (oldIndex < 0 || oldIndex >= forms.Length) oldIndex = 0;
			if (oldIndex == theNewIndex) return ModPlantFormSwitchOutcome.SameForm;
			ModPlantFormDefinition oldForm = forms[oldIndex];
			ModPlantFormDefinition target = forms[theNewIndex];
			if (target == null) return ModPlantFormSwitchOutcome.InvalidTargetIndex;
			if (!IsPlantFormAvailable((int)thePlant.mSeedType, theNewIndex)) return ModPlantFormSwitchOutcome.Locked;
			if (!theBypassCooldown && thePlant.mModFormSwitchCooldown > 0) return ModPlantFormSwitchOutcome.Cooldown;
			if (thePaySun && target.SwitchSunCost > 0)
			{
				if (!thePlant.mBoard.TakeSunMoney(target.SwitchSunCost)) return ModPlantFormSwitchOutcome.InsufficientSun;
			}
			if (oldForm != null && oldForm.Behaviour != null)
			{
				try { oldForm.Behaviour.OnFormExit(GetPlantContext(thePlant), oldIndex, theNewIndex); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnFormExit", ex); }
			}
			thePlant.mModFormIndex = theNewIndex;
			thePlant.mModFormSwitchCooldown = Math.Max(0, target.SwitchCooldown);
			thePlant.mModFormSunCounter = target.SunProduction > 0 ? Math.Min(300, Math.Max(1, target.SunInterval / 2)) : 0;
			thePlant.mModFormAttackCounter = 0;
			ApplyFormHealth(thePlant, target, 1f);
			ApplyFormTint(thePlant, target);
			if (target.Behaviour != null)
			{
				ModPlantContext nctx = GetPlantContext(thePlant);
				try { target.Behaviour.OnFormEnter(nctx, oldIndex, theNewIndex); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnFormEnter", ex); }
				if (theInvokeOnClick)
				{
					try { target.Behaviour.OnClick(nctx); }
					catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnClick", ex); }
				}
			}
			if (thePlaySound && thePlant.mApp != null) thePlant.mApp.PlaySample(Resources.SOUND_TAP);
			string trigger = string.IsNullOrEmpty(theTriggerId) ? "custom" : theTriggerId;
			Console.WriteLine("[mod_forms] " + thePlant.mSeedType + " (" + thePlant.mPlantCol + "," + thePlant.mRow + ") 形态 " + oldIndex + " -> " + theNewIndex + " 「" + target.Name + "」 trigger=" + trigger + (string.IsNullOrEmpty(target.Mechanic) ? string.Empty : " [" + target.Mechanic + "]"));
			ModLevelEventApi.RaisePlantFormChanged(thePlant.mBoard, thePlant, oldIndex, theNewIndex, target.Name, target.Mechanic);
			return ModPlantFormSwitchOutcome.Success;
		}

		private static void ApplyFormHealth(Plant thePlant, ModPlantFormDefinition theForm, float theFactor)
		{
			if (thePlant.mModFormBaseMaxHealth <= 0) thePlant.mModFormBaseMaxHealth = thePlant.mPlantMaxHealth > 0 ? thePlant.mPlantMaxHealth : 300;
			int newMax = theForm.MaxHealth > 0 ? theForm.MaxHealth : thePlant.mModFormBaseMaxHealth;
			if (newMax <= 0) newMax = thePlant.mModFormBaseMaxHealth > 0 ? thePlant.mModFormBaseMaxHealth : 300;
			int oldMax = Math.Max(1, thePlant.mPlantMaxHealth);
			int newHealth = (int)((long)Math.Max(1, thePlant.mPlantHealth) * newMax / oldMax);
			if (newHealth > newMax) newHealth = newMax;
			if (newHealth < 1) newHealth = 1;
			thePlant.mPlantMaxHealth = newMax;
			thePlant.mPlantHealth = newHealth;
		}

		private static void ApplyFormTint(Plant thePlant, ModPlantFormDefinition theForm)
		{
			if (!sFormTintEnabled) return;
			SexyColor color = new SexyColor(Math.Max(0, Math.Min(255, theForm.TintR)), Math.Max(0, Math.Min(255, theForm.TintG)), Math.Max(0, Math.Min(255, theForm.TintB)));
			Reanimation[] reanims = new Reanimation[]
			{
				thePlant.mApp.ReanimationTryToGet(thePlant.mBodyReanimID),
				thePlant.mApp.ReanimationTryToGet(thePlant.mHeadReanimID),
				thePlant.mApp.ReanimationTryToGet(thePlant.mHeadReanimID2),
				thePlant.mApp.ReanimationTryToGet(thePlant.mHeadReanimID3)
			};
			for (int i = 0; i < reanims.Length; i++)
			{
				if (reanims[i] != null)
				{
					reanims[i].mColorOverride = color;
				}
			}
		}

		/// <summary>每帧由 Plant.UpdateReanimColor 调用：原版受击/升级闪光逻辑会重置组件颜色，这里为植物主体重新套用当前形态的持久着色（仅当 sFormTintEnabled 且颜色发生变化时返回 true，由调用方据此把颜色传播到头部等附件）。</summary>
		internal static bool ApplyPlantFormTint(Plant thePlant, Reanimation theBody)
		{
			if (!sFormTintEnabled) return false;
			if (thePlant == null || theBody == null || sForms.Count == 0) return false;
			SexyColor color = GetPlantFormTintColor(thePlant);
			if (theBody.mColorOverride != color)
			{
				theBody.mColorOverride = color;
				return true;
			}
			return false;
		}

		/// <summary>返回植物当前形态着色（无形态/未启用/无效 → 白色 255,255,255）；供植物状态着色幂接缝与还原使用。</summary>
		internal static SexyColor GetPlantFormTintColor(Plant thePlant)
		{
			SexyColor white = new SexyColor(255, 255, 255);
			if (!sFormTintEnabled || thePlant == null || sForms.Count == 0) return white;
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)thePlant.mSeedType, out forms) || forms == null || forms.Length == 0) return white;
			int idx = thePlant.mModFormIndex;
			if (idx < 0 || idx >= forms.Length) idx = 0;
			ModPlantFormDefinition form = forms[idx];
			if (form == null) return white;
			return new SexyColor(Math.Max(0, Math.Min(255, form.TintR)), Math.Max(0, Math.Min(255, form.TintG)), Math.Max(0, Math.Min(255, form.TintB)));
		}

		// ================= 僵尸原型 / 精英怪运行时 =================

		/// <summary>按原型 Id 在指定行生成一只僵尸（真实加入棋盘），默认精英策略为 MayBeElite。行号夹到当前棋盘有效行范围；棋盘/原型无效或原型未激活返回 null。若 ZombieAdded 等事件已把新实例转化为自定义原型，则不再覆盖其原型绑定。</summary>
		public static object SpawnZombie(object theBoard, int theRow, int theArchetypeId)
		{
			return SpawnZombie(theBoard, theRow, theArchetypeId, ModZombieElitePolicy.MayBeElite);
		}

		/// <summary>按原型 Id 在指定行生成僵尸，并指定精英化策略（传给 AddZombieInRow；事件处理仍可能把实例转化为精英）。返回值与无效条件同三参数重载。</summary>
		public static object SpawnZombie(object theBoard, int theRow, int theArchetypeId, ModZombieElitePolicy theElitePolicy)
		{
			Board board = theBoard as Board;
			ModZombieArchetypeDefinition def = GetZombieArchetype(theArchetypeId);
			if (board == null || def == null || !def.IsActive) return null;
			int row = Math.Max(0, Math.Min(Math.Max(0, board.ActiveGridRows - 1), theRow));
			Zombie zombie = board.AddZombieInRow((ZombieType)GetZombieSpawnBaseType(theArchetypeId), row, board.mCurrentWave, theElitePolicy);
			// ZombieAdded 事件（精英系统2 / 系统1动态怪规则 / 其它 MOD 拦截）可能在 AddZombieInRow 内已把该实例转化为精英；
			// 仅在仍未被转化时套用调用方指定的基础原型，避免把刚抽中的精英覆盖回普通僵尸。
			if (zombie != null && zombie.mModZombieDefId <= 0)
			{
				ApplyZombieArchetype(zombie, theArchetypeId);
			}
			return zombie;
		}

		/// <summary>
		/// 把原型/精英修正套用到指定僵尸实例上：绑定原型 Id 并写入远程攻击字段，按 HealthScale/BonusHealth 缩放当前生命并令其成为生命上限，按 SpeedScale 缩放当前水平速度，写入持久着色，
		/// 重新应用继承的动画绑定、声明式自定义防具（仅补空槽）、TrackRules 与原生防具，重置行为上下文后调用新原型的 Behaviour.OnSpawn 与 SpawnCallback。僵尸为空或原型不存在返回 false。
		/// 注意每次调用都会再次缩放当前生命与速度；对已绑定过的实例重复调用并非幂等。若要对存活僵尸安全转换，请使用 TransformZombie。
		/// </summary>
		public static bool ApplyZombieArchetype(object theZombie, int theArchetypeId)
		{
			Zombie zombie = theZombie as Zombie;
			ModZombieArchetypeDefinition def = GetZombieArchetype(theArchetypeId);
			if (zombie == null || def == null) return false;
			zombie.mModZombieDefId = theArchetypeId;
			zombie.mModShootInterval = def.ProjectileType >= 0 ? Math.Max(1, def.ShootInterval) : 0;
			zombie.mModShootCounter = zombie.mModShootInterval > 0 ? zombie.mModShootInterval / 2 : 0;
			zombie.mModProjectileType = def.ProjectileType;
			float scale = def.HealthScale > 0f ? def.HealthScale : 1f;
			zombie.mBodyHealth = Math.Max(1, (int)(zombie.mBodyHealth * scale) + def.BonusHealth);
			zombie.mBodyMaxHealth = zombie.mBodyHealth;
			float speed = def.SpeedScale > 0f ? def.SpeedScale : 1f;
			zombie.mVelX *= speed;
			// 位置速度已放大时同步重算走路动画播放速率；否则首次绑定时动画仍保持初始化阶段按基础速度算出的慢速率，呈现滑步。
			if (speed != 1f)
			{
				try { zombie.UpdateAnimSpeed(); } catch { }
			}
			// 持久原型着色写入 Zombie 字段，由 Zombie.Draw 每帧与基础颜色相乘；不再只写一次 reanim.mColorOverride（会被原版绘制覆盖）。
			SetZombieArchetypeTint(zombie, def);
			Console.WriteLine("[mod_content] 僵尸原型应用: " + def.Name + " 精英点数=" + def.ElitePoints + " 生命=" + zombie.mBodyHealth + " 远程子弹=" + def.ProjectileType + " 间隔=" + zombie.mModShootInterval);
			// 自定义实体动画：先替换主体/挂接附件，再让声明式 TrackRules/防具/Behaviour 在此动画上继续控制轨道。
			System.Collections.Generic.List<ModEntityAnimationBinding> animationBindings = ResolveZombieAnimations(def);
			if (animationBindings != null && animationBindings.Count > 0)
			{
				try { ModEntityAnimationApi.ApplyBindings(zombie, animationBindings, ResolveZombieAnimationOwner(def)); }
				catch (Exception ex) { LogBehaviourError("ZombieAnimations", ex); }
			}
			// 声明式防具：刷出时两个槽各装一件；变形时只补空槽，已装配实例及当前 HP 保留。
			if (!string.IsNullOrWhiteSpace(def.ArmorHeadId) && zombie.mModArmorHead == null)
				ModArmorApi.EquipToSlot(zombie, ModArmorSlot.Head, QualifyOwnedId(def.OwnerId, def.ArmorHeadId));
			if (!string.IsNullOrWhiteSpace(def.ArmorHandId) && zombie.mModArmorHand == null)
				ModArmorApi.EquipToSlot(zombie, ModArmorSlot.Hand, QualifyOwnedId(def.OwnerId, def.ArmorHandId));
			if (def.TrackRules != null && def.TrackRules.Count > 0) ModAnimTrackApi.ApplyTrackRules(zombie, def.TrackRules);
			ApplyNativeArmorOnArchetype(zombie, def);
			ModZombieBehaviour effectiveBehaviour = ResolveZombieBehaviour(def);
			if (effectiveBehaviour != null)
			{
				try
				{
					ModZombieContext zctx = GetZombieContext(zombie);
					zctx.Timer = 0;
					zctx.Timer2 = 0;
					zctx.Data = null;
					zctx.CustomFloat = 0f;
					effectiveBehaviour.OnSpawn(zctx);
				}
				catch (Exception ex) { LogBehaviourError("ZombieBehaviour.OnSpawn", ex); }
			}
			try
			{
				if (def.SpawnCallback != null)
				{
					ModZombieContext zctx = GetZombieContext(zombie);
					if (effectiveBehaviour == null) { zctx.Timer = 0; zctx.Timer2 = 0; zctx.CustomFloat = 0f; zctx.Data = null; }
					def.SpawnCallback(zctx);
				}
			}
			catch (Exception ex) { LogBehaviourError("Zombie.SpawnCallback", ex); }
			return true;
		}

		/// <summary>原生防具系统支持的头盔类型：铁桶与路障帽（均自带三段损伤贴图与掉落粒子）。</summary>
		private static bool IsSupportedNativeHelmType(HelmType theType)
		{
			return theType == HelmType.HELMTYPE_PAIL || theType == HelmType.HELMTYPE_TRAFFIC_CONE;
		}

		/// <summary>原型刷出/变形时装配声明使用的原版头盔/护盾（铁桶 HELMTYPE_PAIL / 路障帽 HELMTYPE_TRAFFIC_CONE / 铁门 SHIELDTYPE_DOOR），要求对应生命声明值&gt;0 且仅支持这些类型，沿用原版三段损伤、格挡吸收与掉落。只要声明了任一有效原生防具，就先移除两个旧的自定义防具槽以避免与原生防具叠加。</summary>
		internal static void ApplyNativeArmorOnArchetype(Zombie theZombie, ModZombieArchetypeDefinition theDef)
		{
			if (theZombie == null || theDef == null || theZombie.mApp == null) return;
			bool wantHelm = IsSupportedNativeHelmType(theDef.OriginalHelmType) && theDef.OriginalHelmHealth > 0;
			bool wantShield = theDef.OriginalShieldType == ShieldType.SHIELDTYPE_DOOR && theDef.OriginalShieldHealth > 0;
			if (!wantHelm && (theZombie.mHelmType == HelmType.HELMTYPE_PAIL || theZombie.mHelmType == HelmType.HELMTYPE_TRAFFIC_CONE))
			{
				// 原型没有声明原生头盔（例如铁桶精英1用矮坚果护甲替换原版铁桶）时，清除底型自带头盔的数值与标记。
				// 若该原型同时装配了自定义头部防具，轨道 anim_bucket 归自定义防具接管；否则隐藏原版桶/路障轨道。
				HelmType oldHelm = theZombie.mHelmType;
				theZombie.mHelmType = HelmType.HELMTYPE_NONE;
				theZombie.mHelmHealth = 0;
				theZombie.mHelmMaxHealth = 0;
				theZombie.mHasHelm = false;
				if (theZombie.mModArmorHead == null)
				{
					try
					{
						if (oldHelm == HelmType.HELMTYPE_PAIL) theZombie.ReanimShowPrefix("anim_bucket", -1);
						else if (oldHelm == HelmType.HELMTYPE_TRAFFIC_CONE) theZombie.ReanimShowPrefix("anim_cone", -1);
					}
					catch { }
				}
			}
			if (!wantHelm && !wantShield) return;
			try
			{
				// 迁移旧示例存档：旧版自定义槽防具与原生防具不能叠加。
				if (theZombie.mModArmorHand != null) ModArmorApi.RemoveArmor(theZombie, ModArmorSlot.Hand, ModArmorRemoveReason.Replaced);
				if (theZombie.mModArmorHead != null) ModArmorApi.RemoveArmor(theZombie, ModArmorSlot.Head, ModArmorRemoveReason.Replaced);
				if (wantShield && (theZombie.mShieldType == ShieldType.SHIELDTYPE_NONE || !theZombie.mHasShield))
				{
					theZombie.mShieldType = ShieldType.SHIELDTYPE_DOOR;
					theZombie.mShieldHealth = theZombie.mShieldMaxHealth = theDef.OriginalShieldHealth;
					theZombie.mHasShield = true;
				}
				if (wantHelm && (theZombie.mHelmType != theDef.OriginalHelmType || !theZombie.mHasHelm || theZombie.mHelmHealth <= 0 || theZombie.mHelmMaxHealth != theDef.OriginalHelmHealth))
				{
					theZombie.mHelmType = theDef.OriginalHelmType;
					theZombie.mHelmHealth = theZombie.mHelmMaxHealth = theDef.OriginalHelmHealth;
					theZombie.mHasHelm = true;
				}
				ApplyNativeArmorVisuals(theZombie);
			}
			catch (Exception ex) { LogBehaviourError("NativeArmor.Apply", ex); }
		}

		/// <summary>读档后恢复原生头盔/护盾类型与保存的生命值（已击破的不复活）并重施三段外观。仅在原型声明了受支持且生命声明值&gt;0 的原生防具时执行；执行时会清理旧版自定义防具槽并避免与原生防具叠加。</summary>
		internal static void RestoreNativeArmorAfterLoad(Zombie theZombie, ModZombieArchetypeDefinition theDef)
		{
			if (theZombie == null || theDef == null || theZombie.mApp == null) return;
			bool wantHelm = IsSupportedNativeHelmType(theDef.OriginalHelmType) && theDef.OriginalHelmHealth > 0;
			bool wantShield = theDef.OriginalShieldType == ShieldType.SHIELDTYPE_DOOR && theDef.OriginalShieldHealth > 0;
			if (!wantHelm && !wantShield) return;
			try
			{
				if (theZombie.mModArmorHand != null) ModArmorApi.RemoveArmor(theZombie, ModArmorSlot.Hand, ModArmorRemoveReason.Replaced);
				if (theZombie.mModArmorHead != null) ModArmorApi.RemoveArmor(theZombie, ModArmorSlot.Head, ModArmorRemoveReason.Replaced);
				if (wantShield)
				{
					if (theZombie.mShieldMaxHealth <= 0)
					{
						theZombie.mShieldMaxHealth = theDef.OriginalShieldHealth;
						theZombie.mShieldHealth = theDef.OriginalShieldHealth;
						theZombie.mShieldType = ShieldType.SHIELDTYPE_DOOR;
						theZombie.mHasShield = true;
					}
					else if (theZombie.mShieldHealth <= 0 || !theZombie.mHasShield)
					{
						theZombie.mShieldType = ShieldType.SHIELDTYPE_NONE;
						theZombie.mShieldHealth = 0;
						theZombie.mHasShield = false;
					}
					else
					{
						theZombie.mShieldType = ShieldType.SHIELDTYPE_DOOR;
						theZombie.mHasShield = true;
					}
				}
				if (wantHelm)
				{
					if (theZombie.mHelmMaxHealth <= 0)
					{
						theZombie.mHelmMaxHealth = theDef.OriginalHelmHealth;
						theZombie.mHelmHealth = theDef.OriginalHelmHealth;
						theZombie.mHelmType = theDef.OriginalHelmType;
						theZombie.mHasHelm = true;
					}
					else if (theZombie.mHelmHealth <= 0 || !theZombie.mHasHelm)
					{
						theZombie.mHelmType = HelmType.HELMTYPE_NONE;
						theZombie.mHelmHealth = 0;
						theZombie.mHasHelm = false;
					}
					else
					{
						theZombie.mHelmType = theDef.OriginalHelmType;
						theZombie.mHasHelm = true;
					}
				}
				ApplyNativeArmorVisuals(theZombie);
			}
			catch (Exception ex) { LogBehaviourError("NativeArmor.Restore", ex); }
		}

		private static void ApplyNativeArmorVisuals(Zombie theZombie)
		{
			if (theZombie == null || theZombie.mApp == null) return;
			Reanimation anim = theZombie.mApp.ReanimationTryToGet(theZombie.mBodyReanimID);
			if (anim == null || anim.mDead) return;
			if (theZombie.mShieldType == ShieldType.SHIELDTYPE_DOOR && theZombie.mHasShield && theZombie.mShieldHealth > 0)
			{
				theZombie.AttachShield();
				int stage = theZombie.GetShieldDamageIndex();
				Image doorImage = stage == 1 ? AtlasResources.IMAGE_REANIM_ZOMBIE_SCREENDOOR2 : (stage == 2 ? AtlasResources.IMAGE_REANIM_ZOMBIE_SCREENDOOR3 : AtlasResources.IMAGE_REANIM_ZOMBIE_SCREENDOOR1);
				try { anim.SetImageOverride("anim_screendoor", doorImage); } catch { }
			}
			if (theZombie.mHelmType == HelmType.HELMTYPE_PAIL && theZombie.mHasHelm && theZombie.mHelmHealth > 0)
			{
				theZombie.ReanimShowPrefix("anim_bucket", 0);
				theZombie.ReanimShowPrefix("anim_hair", -1);
				int stage = theZombie.GetHelmDamageIndex();
				Image bucketImage = stage == 1 ? AtlasResources.IMAGE_REANIM_ZOMBIE_BUCKET2 : (stage == 2 ? AtlasResources.IMAGE_REANIM_ZOMBIE_BUCKET3 : AtlasResources.IMAGE_REANIM_ZOMBIE_BUCKET1);
				try { anim.SetImageOverride("anim_bucket", bucketImage); } catch { }
			}
			else if (theZombie.mHelmType == HelmType.HELMTYPE_TRAFFIC_CONE && theZombie.mHasHelm && theZombie.mHelmHealth > 0)
			{
				theZombie.ReanimShowPrefix("anim_cone", 0);
				theZombie.ReanimShowPrefix("anim_hair", -1);
				int stage = theZombie.GetHelmDamageIndex();
				Image coneImage = stage == 1 ? AtlasResources.IMAGE_REANIM_ZOMBIE_CONE2 : (stage == 2 ? AtlasResources.IMAGE_REANIM_ZOMBIE_CONE3 : AtlasResources.IMAGE_REANIM_ZOMBIE_CONE1);
				try { anim.SetImageOverride("anim_cone", coneImage); } catch { }
			}
		}

		/// <summary>
		/// 每帧轻量维护 MOD 僵尸的原生铁门/铁桶/路障帽外观：确保铁门轨道处于 RENDER_GROUP_SHIELD、持门手臂可见（进食时除外，手臂外轨置 OVER_SHIELD）
		/// 以及铁桶/路障帽/铁门当前损伤阶段的贴图覆盖正确；高亮部件激活时跳过，不干预游泳/行走动画选择：是否可进水路及动画轨显示由开发者配置和美术定义决定。
		/// </summary>
		internal static void MaintainNativeArmorVisuals(Zombie theZombie)
		{
			if (theZombie == null || theZombie.mApp == null || theZombie.mModZombieDefId <= 0) return;
			if (ModAnimTrackApi.IsPartHighlightActive(theZombie)) return;
			ModZombieArchetypeDefinition def;
			if (!sZombies.TryGetValue(theZombie.mModZombieDefId, out def) || def == null || !def.IsActive) return;
			if (def.OriginalShieldType != ShieldType.SHIELDTYPE_DOOR && !IsSupportedNativeHelmType(def.OriginalHelmType)) return;
			try
			{
				Reanimation anim = theZombie.mApp.ReanimationTryToGet(theZombie.mBodyReanimID);
				if (anim == null || anim.mDead) return;
				if (def.OriginalShieldType == ShieldType.SHIELDTYPE_DOOR && theZombie.mShieldType == ShieldType.SHIELDTYPE_DOOR && theZombie.mHasShield && theZombie.mShieldHealth > 0 && anim.TrackExists("anim_screendoor"))
				{
					ReanimatorTrackInstance doorTrack = anim.GetTrackInstanceByName("anim_screendoor");
					if (doorTrack != null)
					{
						int stage = theZombie.GetShieldDamageIndex();
						Image expected = stage == 1 ? AtlasResources.IMAGE_REANIM_ZOMBIE_SCREENDOOR2 : (stage == 2 ? AtlasResources.IMAGE_REANIM_ZOMBIE_SCREENDOOR3 : AtlasResources.IMAGE_REANIM_ZOMBIE_SCREENDOOR1);
						if (doorTrack.mRenderGroup != GameConstants.RENDER_GROUP_SHIELD) doorTrack.mRenderGroup = GameConstants.RENDER_GROUP_SHIELD;
						if (!ReferenceEquals(doorTrack.mImageOverride, expected)) doorTrack.mImageOverride = expected;
					}
					if (!theZombie.mIsEating)
					{
						theZombie.ShowDoorArms(true);
						anim.AssignRenderGroupToPrefix("Zombie_outerarm_screendoor", GameConstants.RENDER_GROUP_OVER_SHIELD);
					}
				}
				if (def.OriginalHelmType == HelmType.HELMTYPE_PAIL && theZombie.mHelmType == HelmType.HELMTYPE_PAIL && theZombie.mHasHelm && theZombie.mHelmHealth > 0 && anim.TrackExists("anim_bucket"))
				{
					theZombie.ReanimShowPrefix("anim_bucket", 0);
					theZombie.ReanimShowPrefix("anim_hair", -1);
					ReanimatorTrackInstance bucketTrack = anim.GetTrackInstanceByName("anim_bucket");
					if (bucketTrack != null)
					{
						int stage = theZombie.GetHelmDamageIndex();
						Image expected = stage == 1 ? AtlasResources.IMAGE_REANIM_ZOMBIE_BUCKET2 : (stage == 2 ? AtlasResources.IMAGE_REANIM_ZOMBIE_BUCKET3 : AtlasResources.IMAGE_REANIM_ZOMBIE_BUCKET1);
						if (!ReferenceEquals(bucketTrack.mImageOverride, expected)) bucketTrack.mImageOverride = expected;
					}
				}
				else if (def.OriginalHelmType == HelmType.HELMTYPE_TRAFFIC_CONE && theZombie.mHelmType == HelmType.HELMTYPE_TRAFFIC_CONE && theZombie.mHasHelm && theZombie.mHelmHealth > 0 && anim.TrackExists("anim_cone"))
				{
					theZombie.ReanimShowPrefix("anim_cone", 0);
					theZombie.ReanimShowPrefix("anim_hair", -1);
					ReanimatorTrackInstance coneTrack = anim.GetTrackInstanceByName("anim_cone");
					if (coneTrack != null)
					{
						int stage = theZombie.GetHelmDamageIndex();
						Image expected = stage == 1 ? AtlasResources.IMAGE_REANIM_ZOMBIE_CONE2 : (stage == 2 ? AtlasResources.IMAGE_REANIM_ZOMBIE_CONE3 : AtlasResources.IMAGE_REANIM_ZOMBIE_CONE1);
						if (!ReferenceEquals(coneTrack.mImageOverride, expected)) coneTrack.mImageOverride = expected;
					}
				}
			}
			catch { }
		}

		private static string QualifyOwnedId(string theOwnerId, string theId)
		{
			string id = (theId ?? string.Empty).Trim();
			if (id.Length == 0 || id.IndexOf(':') >= 0) return id;
			return (theOwnerId ?? string.Empty) + ":" + id;
		}

		private static void SetZombieArchetypeTint(Zombie theZombie, ModZombieArchetypeDefinition theDefinition)
		{
			if (theZombie == null) return;
			bool hasTint = theDefinition != null && (theDefinition.TintR != 255 || theDefinition.TintG != 255 || theDefinition.TintB != 255 || theDefinition.TintA != 255);
			theZombie.mModHasTint = hasTint;
			theZombie.mModTintR = hasTint ? Math.Max(0, Math.Min(255, theDefinition.TintR)) : 255;
			theZombie.mModTintG = hasTint ? Math.Max(0, Math.Min(255, theDefinition.TintG)) : 255;
			theZombie.mModTintB = hasTint ? Math.Max(0, Math.Min(255, theDefinition.TintB)) : 255;
			theZombie.mModTintA = hasTint ? Math.Max(0, Math.Min(255, theDefinition.TintA)) : 255;
		}

		/// <summary>读档恢复 mModZombieDefId 后重新套用该原型的持久着色（不重复缩放生命/速度）。</summary>
		internal static void ReapplyZombieTintFromArchetype(Zombie theZombie)
		{
			if (theZombie == null) return;
			ModZombieArchetypeDefinition def = null;
			if (theZombie.mModZombieDefId != 0) sZombies.TryGetValue(theZombie.mModZombieDefId, out def);
			SetZombieArchetypeTint(theZombie, def);
		}

		/// <summary>
		/// P2-19 僵尸变形：把存活僵尸转换为另一个已注册且处于激活状态的原型（多阶段 Boss 支持）。僵尸为空、已死亡/濒死、目标未注册/未激活或与当前原型相同时返回 false。
		/// 保留位置/行以及代码未改动的状态字段；clearStatuses=true 时先清空该僵尸的全部 MOD 状态。preserveHealthPercent=true（默认）按旧生命百分比映射到新原型生命上限（由原最大生命乘以新 HealthScale 加 BonusHealth 得出），false 则回满新上限。
		/// 会清除旧着色并为新原型重施属性、外观/动画/防具/轨道规则，重置行为上下文后触发新原型的 OnSpawn/回调；此后每帧只驱动新原型的 Behaviour，旧原型行为不再执行。成功返回 true。
		/// </summary>
		public static bool TransformZombie(object theZombie, int theArchetypeId, bool preserveHealthPercent = true, bool clearStatuses = false)
		{
			Zombie z = theZombie as Zombie;
			ModZombieArchetypeDefinition def;
			if (z == null || z.mDead || z.IsDeadOrDying() || z.mModZombieDefId == theArchetypeId) return false;
			if (!sZombies.TryGetValue(theArchetypeId, out def) || def == null || !def.IsActive) return false;
			int oldHealth = Math.Max(1, z.mBodyHealth);
			int oldMax = Math.Max(1, z.mBodyMaxHealth);
			if (clearStatuses) ModStatusRegistry.ClearStatuses(z);
			// 清掉旧原型的着色覆盖，再让 ApplyZombieArchetype 按新定义重新着色。
			if (z.mApp != null)
			{
				Reanimation b = z.mApp.ReanimationTryToGet(z.mBodyReanimID);
				Reanimation h = z.mApp.ReanimationTryToGet(z.mSpecialHeadReanimID);
				if (b != null) b.mColorOverride = new SexyColor(255, 255, 255);
				if (h != null) h.mColorOverride = new SexyColor(255, 255, 255);
			}
			// ApplyZombieArchetype 会对输入生命再缩放并触发 OnSpawn；先反算输入，使 OnSpawn 看到接近最终目标的过渡值。
			float prevScale = def.HealthScale > 0f ? def.HealthScale : 1f;
			int targetMaxPreview = Math.Max(1, (int)((long)oldMax * (double)prevScale) + Math.Max(0, def.BonusHealth));
			int targetHealthPreview = preserveHealthPercent ? (int)((long)oldHealth * targetMaxPreview / oldMax) : targetMaxPreview;
			double seedHealthExact = ((double)targetHealthPreview - Math.Max(0, def.BonusHealth)) / prevScale;
			z.mBodyHealth = Math.Max(1, (int)Math.Round(seedHealthExact, MidpointRounding.AwayFromZero));
			ApplyZombieArchetype(z, theArchetypeId);
			int newMax = Math.Max(1, (int)((long)oldMax * (double)prevScale) + Math.Max(0, def.BonusHealth));
			z.mBodyMaxHealth = newMax;
			int newHealth = preserveHealthPercent ? (int)((long)oldHealth * newMax / oldMax) : newMax;
			z.mBodyHealth = Math.Max(1, Math.Min(newMax, newHealth));
			Console.WriteLine("[mod_content] 僵尸变形 " + z.mZombieType + " -> 原型 " + def.Name + " (#" + theArchetypeId + ") 生命 " + oldHealth + "/" + oldMax + " -> " + z.mBodyHealth + "/" + newMax);
			return true;
		}

		/// <summary>穿透子弹：同一目标重复重叠帧返回 true，表示跳过本次命中结算。</summary>
		internal static bool IsDuplicatePierceHit(Projectile theProjectile, Zombie theZombie)
		{
			if (theProjectile == null || theZombie == null) return false;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || def.PierceCount <= 0) return false;
			ProjectileModState state = sProjectileModState.GetOrCreateValue(theProjectile);
			return state.HitZombies.Contains(theZombie);
		}

		/// <summary>穿透子弹：记录本次命中目标；返回 true 表示穿透尚有余额应继续飞行，false 表示应销毁。</summary>
		internal static bool ShouldProjectilePierce(Projectile theProjectile, Zombie theZombie)
		{
			if (theProjectile == null || theZombie == null) return false;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || def.PierceCount <= 0) return false;
			ProjectileModState state = sProjectileModState.GetOrCreateValue(theProjectile);
			if (!state.HitZombies.Add(theZombie)) return true;
			return state.HitZombies.Count <= def.PierceCount;
		}

		/// <summary>在指定行 / 像素 X 生成僵尸原型（用于“原地/指定位置召唤”类机制），默认精英策略 MayBeElite。行号夹到有效行范围，像素 X 夹到 -100..1000 并同步写入 mX；棋盘/原型无效或未激活返回 null。若事件已转化该实例则不再覆盖其原型绑定。</summary>
		public static object SpawnZombieAt(object theBoard, int theRow, int thePixelX, int theArchetypeId)
		{
			return SpawnZombieAt(theBoard, theRow, thePixelX, theArchetypeId, ModZombieElitePolicy.MayBeElite);
		}

		/// <summary>在指定行 / 像素 X 生成僵尸原型，并指定精英化策略（事件仍可能把实例转化为精英）。行号与像素 X 的夹取、返回值及无效条件同四参数重载。</summary>
		public static object SpawnZombieAt(object theBoard, int theRow, int thePixelX, int theArchetypeId, ModZombieElitePolicy theElitePolicy)
		{
			Board board = theBoard as Board;
			ModZombieArchetypeDefinition def = GetZombieArchetype(theArchetypeId);
			if (board == null || def == null || !def.IsActive) return null;
			int row = Math.Max(0, Math.Min(Math.Max(0, board.ActiveGridRows - 1), theRow));
			Zombie z = board.AddZombieInRow((ZombieType)GetZombieSpawnBaseType(theArchetypeId), row, board.mCurrentWave, theElitePolicy);
			if (z == null) return null;
			float x = Math.Max(-100f, Math.Min(1000f, (float)thePixelX));
			z.mPosX = x;
			z.mX = (int)x;
			if (z.mModZombieDefId <= 0) ApplyZombieArchetype(z, theArchetypeId);
			return z;
		}

		/// <summary>在指定行 / 像素 X 生成原版僵尸（不套用自定义原型；指定精英策略后仍可能由精英系统转化为精英），默认策略 MayBeElite。僵尸类型须在 ZOMBIE_NORMAL..NUM_ZOMBIE_TYPES-1 范围内、棋盘非空且生成成功，否则返回 null；行号夹到有效行范围，像素 X 夹到 -100..1000 并同步写入 mX。</summary>
		public static object SpawnVanillaZombieAt(object theBoard, int theRow, int thePixelX, int theZombieType, ModZombieElitePolicy theElitePolicy = ModZombieElitePolicy.MayBeElite)
		{
			if (theZombieType < (int)ZombieType.ZOMBIE_NORMAL || theZombieType >= (int)ZombieType.NUM_ZOMBIE_TYPES) return null;
			Board board = theBoard as Board;
			if (board == null) return null;
			int row = Math.Max(0, Math.Min(Math.Max(0, board.ActiveGridRows - 1), theRow));
			Zombie z = board.AddZombieInRow((ZombieType)theZombieType, row, board.mCurrentWave, theElitePolicy);
			if (z == null) return null;
			float x = Math.Max(-100f, Math.Min(1000f, (float)thePixelX));
			z.mPosX = x;
			z.mX = (int)x;
			return z;
		}

		/// <summary>在指定行生成原版僵尸（像素 X 固定为 0），并指定精英化策略；其余语义同 SpawnVanillaZombieAt。</summary>
		public static object SpawnVanillaZombie(object theBoard, int theRow, int theZombieType, ModZombieElitePolicy theElitePolicy = ModZombieElitePolicy.MayBeElite)
		{
			return SpawnVanillaZombieAt(theBoard, theRow, 0, theZombieType, theElitePolicy);
		}

		/// <summary>把生成格位夹取到棋盘活动范围（行/列各自夹到 0..max-1；max&lt;=0 时夹到 0）。提取为内部静态便于自检。</summary>
		internal static void ClampSpawnGrid(int theMaxRows, int theMaxCols, ref int theRow, ref int theCol)
		{
			theRow = Math.Max(0, Math.Min(Math.Max(0, theMaxRows - 1), theRow));
			theCol = Math.Max(0, Math.Min(Math.Max(0, theMaxCols - 1), theCol));
		}

		/// <summary>
		/// 在指定行/列生成原版植物。走 Board.AddPlant 语义：经过 ModHooks.AddPlant 可取消前缀、播放种植效果、
		/// 计入挑战/成就统计；不扣阳光、不校验格位占用与水域/花盆规则——与 SpawnVanillaZombieAt 同样的宽松语义，
		/// 调用方应自行校验棋盘规则。种子类型须在 SEED_PEASHOOTER..NUM_SEED_TYPES-1 范围内；
		/// 棋盘为空或种子类型非法返回 null；行/列夹取到活动范围（ActiveGridRows/ActiveGridCols）。
		/// 返回 AddPlant 结果（AddPlant 钩子取消时为 null）。模仿者类型按 AddPlant/PlantInitialize 语义解析。
		/// </summary>
		public static object SpawnVanillaPlantAt(object theBoard, int theRow, int theCol, int theSeedType, int theImitaterType = 0, int theEntryFormIndex = -1)
		{
			if (theSeedType < (int)SeedType.SEED_PEASHOOTER || theSeedType >= (int)SeedType.NUM_SEED_TYPES) return null;
			Board board = theBoard as Board;
			if (board == null) return null;
			int row = theRow;
			int col = theCol;
			ClampSpawnGrid(board.ActiveGridRows, board.ActiveGridCols, ref row, ref col);
			return board.AddPlant(col, row, (SeedType)theSeedType, (SeedType)theImitaterType, theEntryFormIndex);
		}

		/// <summary>在指定行/列生成原版植物（无模仿者）；其余语义同 SpawnVanillaPlantAt。</summary>
		public static object SpawnVanillaPlant(object theBoard, int theRow, int theCol, int theSeedType)
		{
			return SpawnVanillaPlantAt(theBoard, theRow, theCol, theSeedType);
		}

		/// <summary>
		/// 在指定行 / 像素 X 生成原版僵尸，可使用扩展召唤选项：自定义精英怪库（原型 Id/内容 Id）、各候选权重、成为精英的概率。僵尸类型/棋盘/生成失败时返回 null；行号与像素 X 夹取同 SpawnVanillaZombieAt。
		/// theOptions 为 null 时等同旧重载（ElitePolicy=MayBeElite）。精英库非空时：无论是否命中都把传给 AddZombieInRow 的策略固定为 MustNotBeElite，避免默认精英规则改写；随后按 EliteChance 掷骰（NaN/&lt;=0 不命中，&lt;1 用 NextUnit 判定，&gt;=1 必命中），命中后仅在已注册且激活、权重为正有限、最终宿主基础类型与本次 theZombieType 相同的候选中按权重选择，并作为 forcedArchetype 传入 AddZombieInRow（宿主在广播事件前套用）。未命中或没有有效候选时保持非精英。
		/// 精英库为空时：若 options.EliteChance 为 NaN 或 &lt;=0 则强制 MustNotBeElite；否则沿用 options.ElitePolicy（旧三态策略，默认 MayBeElite）。
		/// </summary>
		public static object SpawnVanillaZombieAt(object theBoard, int theRow, int thePixelX, int theZombieType, ModVanillaZombieSpawnOptions theOptions)
		{
			if (theZombieType < (int)ZombieType.ZOMBIE_NORMAL || theZombieType >= (int)ZombieType.NUM_ZOMBIE_TYPES) return null;
			Board board = theBoard as Board;
			if (board == null) return null;
			if (theOptions == null) return SpawnVanillaZombieAt(theBoard, theRow, thePixelX, theZombieType, ModZombieElitePolicy.MayBeElite);

			bool customPool = theOptions.ElitePool != null && theOptions.ElitePool.Count > 0;
			ModZombieElitePolicy policy = theOptions.ElitePolicy;
			int forcedArchetypeId = 0;
			if (customPool)
			{
				// 自定义精英库：无论是否命中都传 MustNotBeElite，避免 elite_waves 再按默认池随机改写；命中时宿主已在广播事件前套用选中原型。
				policy = ModZombieElitePolicy.MustNotBeElite;
				ModVanillaZombieSummonApi.TryPickEliteArchetype(theOptions, theZombieType, out forcedArchetypeId);
			}
			else if (float.IsNaN(theOptions.EliteChance) || theOptions.EliteChance <= 0f)
			{
				policy = ModZombieElitePolicy.MustNotBeElite;
			}

			int row = Math.Max(0, Math.Min(Math.Max(0, board.ActiveGridRows - 1), theRow));
			Zombie z = board.AddZombieInRow((ZombieType)theZombieType, row, board.mCurrentWave, policy, forcedArchetypeId);
			if (z == null) return null;
			float x = Math.Max(-100f, Math.Min(1000f, (float)thePixelX));
			z.mPosX = x;
			z.mX = (int)x;
			return z;
		}

		/// <summary>在指定行生成原版僵尸（像素 X 固定为 0），可使用精英怪库/权重/精英概率扩展选项；其余语义同带扩展选项的 SpawnVanillaZombieAt。</summary>
		public static object SpawnVanillaZombie(object theBoard, int theRow, int theZombieType, ModVanillaZombieSpawnOptions theOptions)
		{
			return SpawnVanillaZombieAt(theBoard, theRow, 0, theZombieType, theOptions);
		}

		/// <summary>
		/// 僵尸每逻辑帧驱动行为（仅在棋盘上、未死亡且未被移除的僵尸会执行）。已套用自定义原型且该原型仍启用时：先调用沿父链解析出的有效 Behaviour.OnUpdate，再调用原型自身的 UpdateCallback。
		/// 未绑定自定义原型的纯原版僵尸：若通过 ModVanillaObjectApi 绑定了原版僵尸行为，则首次按当前版本补调其 OnSpawn（重置上下文）并每帧调用 OnUpdate；没有绑定时直接返回。
		/// </summary>
		internal static void TickZombie(Zombie theZombie)
		{
			if (theZombie == null || theZombie.mDead || theZombie.mBoard == null || !theZombie.IsOnBoard()) return;
			if (theZombie.mModZombieDefId <= 0)
			{
				ModZombieBehaviour vanilla = ModVanillaObjectApi.ZombieFor((int)theZombie.mZombieType, out long version);
				if (vanilla != null)
				{
					try
					{
						ModZombieContext vctx = GetZombieContext(theZombie);
						if (ModVanillaObjectApi.MarkInitializedOnce(theZombie, version)) { vctx.CustomFloat = 0f; vctx.Timer = 0; vctx.Timer2 = 0; vctx.Data = null; vanilla.OnSpawn(vctx); }
						vanilla.OnUpdate(vctx);
					}
					catch (Exception ex) { LogBehaviourError("VanillaZombieBehaviour.OnUpdate", ex); }
				}
				return;
			}
			ModZombieArchetypeDefinition archetype;
			sZombies.TryGetValue(theZombie.mModZombieDefId, out archetype);
			if (archetype == null || !archetype.IsActive) return;
			ModZombieBehaviour effectiveBehaviour = archetype != null ? ResolveZombieBehaviour(archetype) : null;
			if (effectiveBehaviour != null)
			{
				try { effectiveBehaviour.OnUpdate(GetZombieContext(theZombie)); }
				catch (Exception ex) { LogBehaviourError("ZombieBehaviour.OnUpdate", ex); }
			}
			if (archetype != null && archetype.UpdateCallback != null)
			{
				try { archetype.UpdateCallback(GetZombieContext(theZombie)); }
				catch (Exception ex) { LogBehaviourError("Zombie.UpdateCallback", ex); }
			}
		}

		/// <summary>供 MOD 测试或脚本使用：直接在棋盘指定行列种下一株植物（含自定义植物），返回 AddPlant 的结果（失败时为 null）。棋盘为空返回 null；行、列分别夹到当前棋盘有效行列范围后再调用 AddPlant(col,row,seed,SEED_NONE)。</summary>
		public static object PlacePlant(object theBoard, int theSeedType, int theRow, int theCol)
		{
			Board board = theBoard as Board;
			if (board == null) return null;
			int row = Math.Max(0, Math.Min(Math.Max(0, board.ActiveGridRows - 1), theRow));
			int col = Math.Max(0, Math.Min(Math.Max(0, board.ActiveGridCols - 1), theCol));
			return board.AddPlant(col, row, (SeedType)theSeedType, SeedType.SEED_NONE);
		}

		/// <summary>让当前棋盘的卡槽栏立即按 ModLayoutConfig.ExtraSeedSlots 扩容并重排分页（已有卡槽保留）。</summary>
		public static void ResizeSeedBankForLayout(object theBoard)
		{
			Board board = theBoard as Board;
			if (board != null) board.ResizeSeedBankForLayout();
		}

		/// <summary>依次触发棋盘上所有多形态植物的下一次形态切换（与长按植物走同一逻辑，含冷却/阳光消耗校验）。返回发生切换的植物株数。</summary>
		public static int CycleFormPlants(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return 0;
			int switched = 0;
			for (int i = 0; i < board.mPlants.Count; i++)
			{
				Plant p = board.mPlants[i];
				if (p == null || p.mDead) continue;
				ModPlantFormDefinition[] forms;
				if (!sForms.TryGetValue((int)p.mSeedType, out forms) || forms == null || forms.Length <= 1) continue;
				int before = p.mModFormIndex;
				if (HandlePlantLongPress(p) && p.mModFormIndex != before) switched++;
			}
			return switched;
		}

		/// <summary>僵尸阵营自定义子弹命中植物时的累计次数（调试/验证用）。</summary>
		public static int ZombieBulletHitCount
		{
			get { return sZombieBulletHits; }
		}

		internal static void NotifyZombieBulletHit(int theDamage, int theRemainingHealth)
		{
			int count = System.Threading.Interlocked.Increment(ref sZombieBulletHits);
			if (count <= 8 || count % 25 == 0)
			{
				Console.WriteLine("[mod_content] 僵尸子弹命中植物：伤害=" + theDamage + " 植物剩余生命=" + theRemainingHealth + "（累计 " + count + " 次）");
			}
		}

		// ================= 行为类运行时：上下文缓存与生命周期分发 =================
		private static int sBehaviourErrors;

		private static void LogBehaviourError(string theWhere, Exception theException)
		{
			int n = System.Threading.Interlocked.Increment(ref sBehaviourErrors);
			if (n <= 20)
			{
				Console.WriteLine("[mod_behaviour] " + theWhere + " 异常（已隔离）: " + theException.Message);
				ModDiagnostics.Log("Behaviour.Isolated", theWhere + ": " + theException.GetType().Name + ": " + theException.Message);
			}
		}

		internal static ModZombieContext GetZombieContext(Zombie theZombie)
		{
			return sZombieCtx.GetValue(theZombie, delegate(Zombie z) { return new ModZombieContext(z); });
		}

		private static bool TickVanillaPlantOverride(Plant thePlant)
		{
			if (thePlant == null) return false;
			ModPlantBehaviour behaviour = ModVanillaObjectApi.PlantFor((int)thePlant.mSeedType, out long version);
			if (behaviour == null) return false;
			ModPlantContext ctx = GetPlantContext(thePlant);
			try
			{
				if (ModVanillaObjectApi.MarkInitializedOnce(thePlant, version))
				{
					ctx.Timer = ctx.Timer2 = 0;
					ctx.CustomFloat = 0f;
					ctx.Data = null;
					ctx.UseDefaultUpdate = true;
					behaviour.OnInitialize(ctx);
				}
				ctx.UseDefaultUpdate = true;
				behaviour.OnTick(ctx);
			}
			catch (Exception ex) { LogBehaviourError("VanillaPlantBehaviour.OnTick", ex); }
			// UseDefaultUpdate=false 时与原版形态相同语义：跳过原版 UpdateShooting，由 MOD 完全接管行为。
			return !ctx.UseDefaultUpdate;
		}

		internal static ModPlantContext GetPlantContext(Plant thePlant)
		{
			return sPlantCtx.GetValue(thePlant, delegate(Plant p) { return new ModPlantContext(p); });
		}

		internal static ModProjectileContext GetProjectileContext(Projectile theProjectile)
		{
			return sProjectileCtx.GetValue(theProjectile, delegate(Projectile p) { return new ModProjectileContext(p); });
		}

		/// <summary>对象池复用（Plant/Zombie/Projectile.Reset）时清空 MOD 行为上下文与穿透命中记录，防止新实例继承旧 Timer/Data/HitZombies。</summary>
		internal static void ClearEntityRuntimeForReuse(object theEntity)
		{
			ModVanillaObjectApi.ResetInitialization(theEntity);
			Zombie z = theEntity as Zombie;
			if (z != null)
			{
				ModZombieContext zc;
				if (sZombieCtx.TryGetValue(z, out zc) && zc != null) { zc.Timer = 0; zc.Timer2 = 0; zc.CustomFloat = 0f; zc.Data = null; }
				return;
			}
			Plant p = theEntity as Plant;
			if (p != null)
			{
				ModPlantContext pc;
				if (sPlantCtx.TryGetValue(p, out pc) && pc != null) { pc.Timer = 0; pc.Timer2 = 0; pc.CustomFloat = 0f; pc.Data = null; pc.UseDefaultUpdate = true; }
				return;
			}
			Projectile proj = theEntity as Projectile;
			if (proj != null)
			{
				ModProjectileContext prc;
				if (sProjectileCtx.TryGetValue(proj, out prc) && prc != null) { prc.Timer = 0; prc.Timer2 = 0; prc.CustomFloat = 0f; prc.Data = null; prc.mOriginX = 0f; prc.mOriginY = 0f; prc.mOriginZ = 0f; }
				ProjectileModState ps;
				if (sProjectileModState.TryGetValue(proj, out ps) && ps != null) ps.HitZombies.Clear();
			}
		}

		internal static ModDrawContext CreateDrawContext(Graphics theGraphics, Board theBoard, string theOwnerId, object theEntity)
		{
			return new ModDrawContext(theGraphics, theBoard, theOwnerId, theEntity);
		}

		/// <summary>调用 MOD 子弹自定义渲染回调；失败仅记录诊断不中断绘制。</summary>
		internal static void DispatchProjectileDraw(Projectile theProjectile, Graphics theGraphics, ModProjectileDefinition theDef)
		{
			if (theProjectile == null || theGraphics == null || theDef == null || theDef.DrawCallback == null) return;
			try { theDef.DrawCallback(GetProjectileContext(theProjectile), new ModDrawContext(theGraphics, theProjectile.mBoard, theDef.OwnerId, theProjectile)); }
			catch (Exception ex) { LogBehaviourError("Projectile.DrawCallback", ex); }
		}

		/// <summary>植物自定义渲染：返回 true 表示原型声明了 Empty 基线，调用方应跳过全部原版植物绘制。</summary>
		internal static bool DispatchPlantDraw(Plant thePlant, Graphics theGraphics)
		{
			if (thePlant == null || theGraphics == null) return false;
			ModPlantDefinition def = GetPlantDefinition((int)thePlant.mSeedType);
			if (def == null || !def.IsActive) return false;
			Action<ModPlantContext, ModDrawContext> callback = null;
			ModPlantFormDefinition[] forms;
			if (sForms.TryGetValue((int)thePlant.mSeedType, out forms) && forms != null && forms.Length > 0)
			{
				int idx = thePlant.mModFormIndex;
				if (idx < 0 || idx >= forms.Length) idx = 0;
				ModPlantFormDefinition form = forms[idx];
				if (form != null) callback = form.DrawCallback;
			}
			if (callback == null) callback = def.DrawCallback;
			bool empty = def.VisualSeedType == ModEmptyType.Value;
			if (empty && callback != null)
			{
				try { callback(GetPlantContext(thePlant), new ModDrawContext(theGraphics, thePlant.mBoard, def.OwnerId, thePlant)); }
				catch (Exception ex) { LogBehaviourError("Plant.DrawCallback", ex); }
			}
			return empty;
		}

		/// <summary>非空植物外观的额外渲染回调（在默认植物绘制之后调用）。</summary>
		internal static void DispatchPlantOverlayDraw(Plant thePlant, Graphics theGraphics)
		{
			if (thePlant == null || theGraphics == null || thePlant.mDead) return;
			ModPlantDefinition def = GetPlantDefinition((int)thePlant.mSeedType);
			if (def == null || !def.IsActive || def.VisualSeedType == ModEmptyType.Value) return;
			Action<ModPlantContext, ModDrawContext> callback = null;
			ModPlantFormDefinition[] forms;
			if (sForms.TryGetValue((int)thePlant.mSeedType, out forms) && forms != null && forms.Length > 0)
			{
				int idx = thePlant.mModFormIndex;
				if (idx < 0 || idx >= forms.Length) idx = 0;
				ModPlantFormDefinition form = forms[idx];
				if (form != null) callback = form.DrawCallback;
			}
			if (callback == null) callback = def.DrawCallback;
			if (callback == null) return;
			try { callback(GetPlantContext(thePlant), new ModDrawContext(theGraphics, thePlant.mBoard, def.OwnerId, thePlant)); }
			catch (Exception ex) { LogBehaviourError("Plant.DrawCallbackOverlay", ex); }
		}

		/// <summary>僵尸自定义渲染：返回 true 表示原型使用 Empty 空模板，调用方应跳过原版僵尸绘制（含阴影）。</summary>
		internal static bool DispatchZombieDraw(Zombie theZombie, Graphics theGraphics, bool theShadowPass)
		{
			if (theZombie == null || theGraphics == null || theZombie.mModZombieDefId <= 0) return false;
			ModZombieArchetypeDefinition def;
			if (!sZombies.TryGetValue(theZombie.mModZombieDefId, out def) || def == null || !def.IsActive) return false;
			bool empty = GetZombieEffectiveBaseType(theZombie.mModZombieDefId) == ModEmptyType.Value;
			if (!empty && theShadowPass) return false;
			if (!empty && def.DrawCallback == null) return false;
			if (empty && !theShadowPass && def.DrawCallback != null)
			{
				try { def.DrawCallback(GetZombieContext(theZombie), new ModDrawContext(theGraphics, theZombie.mBoard, def.OwnerId, theZombie)); }
				catch (Exception ex) { LogBehaviourError("Zombie.DrawCallback", ex); }
			}
			return empty;
		}

		/// <summary>非空僵尸外观的额外渲染回调（在默认僵尸本体/护具绘制之后、清除裁剪矩形之前调用）。</summary>
		internal static void DispatchZombieOverlayDraw(Zombie theZombie, Graphics theGraphics)
		{
			if (theZombie == null || theGraphics == null || theZombie.mModZombieDefId <= 0) return;
			ModZombieArchetypeDefinition def;
			if (!sZombies.TryGetValue(theZombie.mModZombieDefId, out def) || def == null || !def.IsActive || def.DrawCallback == null) return;
			if (GetZombieEffectiveBaseType(theZombie.mModZombieDefId) == ModEmptyType.Value) return;
			try { def.DrawCallback(GetZombieContext(theZombie), new ModDrawContext(theGraphics, theZombie.mBoard, def.OwnerId, theZombie)); }
			catch (Exception ex) { LogBehaviourError("Zombie.DrawCallbackOverlay", ex); }
		}

		/// <summary>僵尸受伤前分发：行为可改伤害/标志；返回 true 取消整次受伤。</summary>
		internal static bool DispatchZombieTakeDamage(Zombie theZombie, ref int theDamage, ref uint theDamageFlags)
		{
			if (theZombie == null) return false;
			if (theZombie.mModZombieDefId <= 0)
			{
				ModZombieBehaviour vanilla = ModVanillaObjectApi.ZombieFor((int)theZombie.mZombieType);
				if (vanilla == null) return false;
				try { return vanilla.OnTakeDamage(GetZombieContext(theZombie), ref theDamage, ref theDamageFlags); }
				catch (Exception ex) { LogBehaviourError("VanillaZombieBehaviour.OnTakeDamage", ex); return false; }
			}
			ModZombieArchetypeDefinition def;
			if (!sZombies.TryGetValue(theZombie.mModZombieDefId, out def) || def == null || !def.IsActive) return false;
			if (def.TakeDamageCallback != null)
			{
				try { if (def.TakeDamageCallback(GetZombieContext(theZombie), ref theDamage, ref theDamageFlags)) return true; }
				catch (Exception ex) { LogBehaviourError("Zombie.TakeDamageCallback", ex); }
			}
			ModZombieBehaviour effectiveDamageBehaviour = ResolveZombieBehaviour(def);
			if (effectiveDamageBehaviour != null)
			{
				try { return effectiveDamageBehaviour.OnTakeDamage(GetZombieContext(theZombie), ref theDamage, ref theDamageFlags); }
				catch (Exception ex)
				{
					LogBehaviourError("ZombieBehaviour.OnTakeDamage", ex);
					return false;
				}
			}
			return false;
		}

		internal static void DispatchZombieDeath(Zombie theZombie)
		{
			if (theZombie == null) return;
			if (theZombie.mModZombieDefId <= 0)
			{
				ModZombieBehaviour vanilla = ModVanillaObjectApi.ZombieFor((int)theZombie.mZombieType);
				if (vanilla != null) { try { vanilla.OnDeath(GetZombieContext(theZombie)); } catch (Exception ex) { LogBehaviourError("VanillaZombieBehaviour.OnDeath", ex); } }
				return;
			}
			ModZombieArchetypeDefinition def;
			if (!sZombies.TryGetValue(theZombie.mModZombieDefId, out def) || def == null || !def.IsActive) return;
			ModZombieBehaviour effectiveDeathBehaviour = ResolveZombieBehaviour(def);
			if (effectiveDeathBehaviour != null)
			{
				try { effectiveDeathBehaviour.OnDeath(GetZombieContext(theZombie)); }
				catch (Exception ex) { LogBehaviourError("ZombieBehaviour.OnDeath", ex); }
			}
			if (def.DeathCallback != null)
			{
				try { def.DeathCallback(GetZombieContext(theZombie)); }
				catch (Exception ex) { LogBehaviourError("Zombie.DeathCallback", ex); }
			}
		}

		internal static void DispatchPlantDie(Plant thePlant)
		{
			if (thePlant == null) return;
			if (sForms.Count == 0 || !IsPlantFormsEnabled((int)thePlant.mSeedType))
			{
				ModPlantBehaviour vanilla = ModVanillaObjectApi.PlantFor((int)thePlant.mSeedType);
				if (vanilla != null) { try { vanilla.OnDie(GetPlantContext(thePlant)); } catch (Exception ex) { LogBehaviourError("VanillaPlantBehaviour.OnDie", ex); } }
				return;
			}
			ModPlantFormDefinition[] forms;
			if (!sForms.TryGetValue((int)thePlant.mSeedType, out forms) || forms == null || forms.Length == 0)
			{
				ModPlantBehaviour vanilla = ModVanillaObjectApi.PlantFor((int)thePlant.mSeedType);
				if (vanilla != null) { try { vanilla.OnDie(GetPlantContext(thePlant)); } catch (Exception ex) { LogBehaviourError("VanillaPlantBehaviour.OnDie", ex); } }
				return;
			}
			int idx = thePlant.mModFormIndex;
			if (idx < 0 || idx >= forms.Length) idx = 0;
			ModPlantFormDefinition form = forms[idx];
			if (form == null) return;
			if (form.Behaviour != null)
			{
				try { form.Behaviour.OnDie(GetPlantContext(thePlant)); }
				catch (Exception ex) { LogBehaviourError("PlantBehaviour.OnDie", ex); }
			}
			if (form.DieCallback != null)
			{
				try { form.DieCallback(GetPlantContext(thePlant)); }
				catch (Exception ex) { LogBehaviourError("Plant.DieCallback", ex); }
			}
		}

		internal static void DispatchProjectileInitialize(Projectile theProjectile)
		{
			if (theProjectile == null) return;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || !def.IsActive)
			{
				ModProjectileBehaviour vanilla = ModVanillaObjectApi.ProjectileFor((int)theProjectile.mProjectileType);
				if (vanilla != null)
				{
					ModProjectileContext vctx = GetProjectileContext(theProjectile);
					vctx.mOriginX = theProjectile.mPosX; vctx.mOriginY = theProjectile.mPosY; vctx.mOriginZ = theProjectile.mPosZ;
					try { vanilla.OnInitialize(vctx); } catch (Exception ex) { LogBehaviourError("VanillaProjectileBehaviour.OnInitialize", ex); }
				}
				return;
			}
			// 类定义上的 IgnoreZombieRow 只作为新实例的默认值；此后每枚子弹独立保存/修改。
			theProjectile.mIgnoreZombieRowCollision = def.IgnoreZombieRow;
			if (def.Lobbed) InitializeProjectileLob(theProjectile, def);
			if (def.InitialRotationDegrees != 0f || def.SpinDegreesPerTick != 0f)
			{
				if (Finite(def.InitialRotationDegrees)) theProjectile.mRotation = def.InitialRotationDegrees * (float)Math.PI / 180f;
				if (Finite(def.SpinDegreesPerTick)) theProjectile.mRotationSpeed = def.SpinDegreesPerTick * (float)Math.PI / 180f;
			}
			if (def.VisualFrameCount > 1)
			{
				theProjectile.mNumFrames = Math.Max(1, Math.Min(256, def.VisualFrameCount));
				theProjectile.mAnimTicksPerFrame = Math.Max(1, def.VisualFrameTicks);
				theProjectile.mAnimCounter = 0; theProjectile.mFrame = 0;
			}
			ModProjectileContext initCtx = GetProjectileContext(theProjectile);
			initCtx.mOriginX = theProjectile.mPosX; initCtx.mOriginY = theProjectile.mPosY; initCtx.mOriginZ = theProjectile.mPosZ;
			if (def.Trajectory != null)
			{
				try { def.Trajectory.OnInitialize(initCtx); } catch (Exception ex) { LogBehaviourError("ProjectileTrajectory.OnInitialize", ex); }
			}
			else if (def.TrajectoryUpdate != null && def.TrajectoryInitialize != null)
			{
				try { def.TrajectoryInitialize(initCtx); } catch (Exception ex) { LogBehaviourError("ProjectileTrajectoryInitialize", ex); }
			}
			if (def.Behaviour != null)
			{
				try { def.Behaviour.OnInitialize(initCtx); }
				catch (Exception ex) { LogBehaviourError("ProjectileBehaviour.OnInitialize", ex); }
			}
			if (def.InitializeCallback != null)
			{
				try { def.InitializeCallback(initCtx); }
				catch (Exception ex) { LogBehaviourError("Projectile.InitializeCallback", ex); }
			}
		}

		internal static bool HasCustomProjectileTrajectory(ModProjectileDefinition theDef)
		{
			return theDef != null && (theDef.Trajectory != null || theDef.TrajectoryUpdate != null);
		}

		internal static void DispatchProjectileTrajectoryUpdate(Projectile theProjectile)
		{
			if (theProjectile == null) return;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || !HasCustomProjectileTrajectory(def)) return;
			try
			{
				ModProjectileContext ctx = GetProjectileContext(theProjectile);
				if (def.Trajectory != null) def.Trajectory.OnUpdate(ctx);
				else def.TrajectoryUpdate(ctx);
			}
			catch (Exception ex) { LogBehaviourError("ProjectileTrajectory.OnUpdate", ex); }
		}

		private static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

		/// <summary>为声明 Lobbed 的自定义子弹初始化原版式抛物线：自动瞄准本行最近相反阵营目标并设置初速度/重力。</summary>
		internal static void InitializeProjectileLob(Projectile theProjectile, ModProjectileDefinition theDef)
		{
			if (theProjectile == null || theDef == null || !theDef.Lobbed) return;
			try
			{
				float startX = theProjectile.mPosX;
				float startY = theProjectile.mPosY;
				float direction = theDef.FromZombie ? -1f : 1f;
				float fallback = Finite(theDef.LobFallbackDistance) && Math.Abs(theDef.LobFallbackDistance) >= 40f ? Math.Abs(theDef.LobFallbackDistance) : 700f;
				float targetX = startX + direction * fallback;
				float targetY = startY;
				Board board = theProjectile.mBoard;
				if (theDef.FromZombie)
				{
					Plant best = null;
					if (board != null && board.mPlants != null)
					{
						for (int i = 0; i < board.mPlants.Count; i++)
						{
							Plant p = board.mPlants[i];
							if (p == null || p.mDead || p.mRow != theProjectile.mRow) continue;
							if (p.mX <= startX && (best == null || p.mX > best.mX)) best = p;
						}
					}
					if (best != null) { targetX = best.mX; targetY = best.mY; }
				}
				else
				{
					Zombie best = null;
					if (board != null && board.mZombies != null)
					{
						for (int i = 0; i < board.mZombies.Count; i++)
						{
							Zombie z = board.mZombies[i];
							if (z == null || z.mDead || z.mRow != theProjectile.mRow) continue;
							if (z.mX + 40f >= startX && (best == null || z.mX < best.mX)) best = z;
						}
					}
					if (best != null)
					{
						targetX = best.mX + 40f;
						try { TRect r = best.GetZombieRect(); targetY = r.mY; } catch { targetY = startY; }
					}
				}
				if (Finite(theDef.LobTargetOffsetX)) targetX += theDef.LobTargetOffsetX;
				if (Finite(theDef.LobTargetOffsetY)) targetY += theDef.LobTargetOffsetY;
				float distance = targetX - startX;
				if (Math.Abs(distance) < 40f) distance = direction * 40f;
				float ticks = Finite(theDef.LobFlightTicks) && theDef.LobFlightTicks >= 1f ? theDef.LobFlightTicks : 120f;
				float rise = Finite(theDef.LobRiseSpeed) && theDef.LobRiseSpeed > 0.0001f ? theDef.LobRiseSpeed : 7f;
				float gravity = Finite(theDef.LobGravity) && theDef.LobGravity > 0.0001f ? theDef.LobGravity : 0.115f;
				theProjectile.mMotionType = ProjectileMotion.MOTION_LOBBED;
				theProjectile.mVelX = distance / ticks;
				theProjectile.mVelY = 0f;
				theProjectile.mVelZ = -rise + (targetY - startY) / ticks;
				theProjectile.mAccZ = gravity;
			}
			catch (Exception ex) { LogBehaviourError("ProjectileLob.Initialize", ex); }
		}

		internal static void DispatchProjectileUpdate(Projectile theProjectile)
		{
			if (theProjectile == null) return;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || !def.IsActive)
			{
				ModProjectileBehaviour vanilla = ModVanillaObjectApi.ProjectileFor((int)theProjectile.mProjectileType);
				if (vanilla != null) { try { vanilla.OnUpdate(GetProjectileContext(theProjectile)); } catch (Exception ex) { LogBehaviourError("VanillaProjectileBehaviour.OnUpdate", ex); } }
				return;
			}
			ModProjectileContext updateCtx = GetProjectileContext(theProjectile);
			if (def.Behaviour != null)
			{
				try { def.Behaviour.OnUpdate(updateCtx); }
				catch (Exception ex) { LogBehaviourError("ProjectileBehaviour.OnUpdate", ex); }
			}
			if (def.UpdateCallback != null)
			{
				try { def.UpdateCallback(updateCtx); }
				catch (Exception ex) { LogBehaviourError("Projectile.UpdateCallback", ex); }
			}
		}

		internal static void DispatchProjectileImpact(Projectile theProjectile, Zombie theTarget, ref int theDamage)
		{
			if (theProjectile == null) return;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || !def.IsActive)
			{
				ModProjectileBehaviour vanilla = ModVanillaObjectApi.ProjectileFor((int)theProjectile.mProjectileType);
				if (vanilla != null) { try { vanilla.OnImpact(GetProjectileContext(theProjectile), theTarget != null ? GetZombieContext(theTarget) : null, ref theDamage); } catch (Exception ex) { LogBehaviourError("VanillaProjectileBehaviour.OnImpact", ex); } }
				return;
			}
			ModZombieContext targetCtx = theTarget != null ? GetZombieContext(theTarget) : null;
			if (def.Behaviour != null)
			{
				try { def.Behaviour.OnImpact(GetProjectileContext(theProjectile), targetCtx, ref theDamage); }
				catch (Exception ex) { LogBehaviourError("ProjectileBehaviour.OnImpact", ex); }
			}
			if (def.ImpactCallback != null)
			{
				try { def.ImpactCallback(GetProjectileContext(theProjectile), targetCtx, ref theDamage); }
				catch (Exception ex) { LogBehaviourError("Projectile.ImpactCallback", ex); }
			}
		}

		internal static void DispatchProjectilePlantHit(Projectile theProjectile, Plant thePlant, ref int theDamage)
		{
			if (theProjectile == null || thePlant == null) return;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || !def.IsActive)
			{
				ModProjectileBehaviour vanilla = ModVanillaObjectApi.ProjectileFor((int)theProjectile.mProjectileType);
				if (vanilla != null) { try { vanilla.OnPlantHit(GetProjectileContext(theProjectile), GetPlantContext(thePlant), ref theDamage); } catch (Exception ex) { LogBehaviourError("VanillaProjectileBehaviour.OnPlantHit", ex); } }
				return;
			}
			ModPlantContext plantCtx = GetPlantContext(thePlant);
			if (def.Behaviour != null)
			{
				try { def.Behaviour.OnPlantHit(GetProjectileContext(theProjectile), plantCtx, ref theDamage); }
				catch (Exception ex) { LogBehaviourError("ProjectileBehaviour.OnPlantHit", ex); }
			}
			if (def.PlantHitCallback != null)
			{
				try { def.PlantHitCallback(GetProjectileContext(theProjectile), plantCtx, ref theDamage); }
				catch (Exception ex) { LogBehaviourError("Projectile.PlantHitCallback", ex); }
			}
		}

		internal static void DispatchProjectileDie(Projectile theProjectile)
		{
			if (theProjectile == null) return;
			ModProjectileDefinition def;
			if (!sProjectiles.TryGetValue((int)theProjectile.mProjectileType, out def) || def == null || !def.IsActive)
			{
				ModProjectileBehaviour vanilla = ModVanillaObjectApi.ProjectileFor((int)theProjectile.mProjectileType);
				if (vanilla != null) { try { vanilla.OnDie(GetProjectileContext(theProjectile)); } catch (Exception ex) { LogBehaviourError("VanillaProjectileBehaviour.OnDie", ex); } }
				return;
			}
			ModProjectileContext dieCtx = GetProjectileContext(theProjectile);
			if (def.Behaviour != null)
			{
				try { def.Behaviour.OnDie(dieCtx); }
				catch (Exception ex) { LogBehaviourError("ProjectileBehaviour.OnDie", ex); }
			}
			if (def.DieCallback != null)
			{
				try { def.DieCallback(dieCtx); }
				catch (Exception ex) { LogBehaviourError("Projectile.DieCallback", ex); }
			}
		}
	}
}
