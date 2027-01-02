// ============================================================================
// 通用状态效果系统（僵尸 + 植物双实体）：
// 数据定义 + 运行实例 + 统一 tick 管线。支持持续时间、Refresh/Extend/Stack、
// 速度倍率（僵尸=移动速度，植物=作用速率/抑制/加速）、周期伤害、治疗、
// 减伤、原版冰冻兼容、临时着色。状态由 MOD 注册具体内容，不内置具体毒/火/治疗。
// 状态随 MOD 存档段持久化（PersistAcrossSave，默认 true，含引擎内置黄油/冰冻）；不写入原版 Board 存档格式。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public enum ModStatusStackMode
	{
		Refresh = 0,
		Extend = 1,
		Stack = 2
	}

	/// <summary>状态效果倾向：Neutral=中性（默认，兼容既有定义）；Buff=增益；Debuff=负面。由定义者按实际语义显式声明，不根据速度/伤害字段自动猜测。</summary>
	public enum ModStatusPolarity
	{
		Neutral = 0,
		Buff = 1,
		Debuff = 2
	}

	/// <summary>状态作用目标过滤。</summary>
	public enum ModStatusTarget
	{
		Zombie = 0,
		Plant = 1,
		Both = 2
	}

	public sealed class ModStatusDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string Name = string.Empty;
		/// <summary>增益/负面分类。默认为 Neutral（中性）；不影响状态机制本身，供 UI 排序、筛选、驱散/免疫规则读取。</summary>
		public ModStatusPolarity Polarity = ModStatusPolarity.Neutral;
		public bool IsBuff { get { return this.Polarity == ModStatusPolarity.Buff; } }
		public bool IsDebuff { get { return this.Polarity == ModStatusPolarity.Debuff; } }
		/// <summary>持有者无法进行植物索敌/开火（混乱类）。由宿主查找具有该标志的激活状态，不修改 Plant 字段。</summary>
		public bool BlocksPlantTargeting = false;
		/// <summary>持有者无法施放法术。</summary>
		public bool BlocksPlantCasting = false;
		/// <summary>持有者无法回复生命（仅减少不增加），状态周期治疗与内容层治疗入口应检查。</summary>
		public bool BlocksHealing = false;
		/// <summary>持有者无法接受新的增益状态（Buff）；已有状态到期后不再获得增益。</summary>
		public bool BlocksBuffs = false;
		/// <summary>持有者（僵尸）无法进行植物索敌（混乱类）：僵尸无法选中任何植物为目标（不啃食、不碾压、不放置梯子、不越过）。</summary>
		public bool BlocksZombieTargeting = false;
		/// <summary>持有者（植物）被僵尸索敌无视（躲藏/隐匿类）：僵尸选植物目标时跳过该植物（不啃食、不碾压，径直走过）。</summary>
		public bool IgnoredByZombieTargeting = false;
		/// <summary>持有者（僵尸）被植物索敌无视（无形/不可选中类）：植物选僵尸目标时跳过该僵尸（不开火、不啃咬）。</summary>
		public bool IgnoredByPlantTargeting = false;
		public int DurationTicks = 100;
		public int MaxStacks = 1;
		public ModStatusStackMode StackMode = ModStatusStackMode.Refresh;
		/// <summary>速度倍率（僵尸=移动速度；植物=作用速率；1=原速, 0.5=减速一半, 0=抑制, &gt;1 加速；小数累积到逻辑帧）。</summary>
		public float SpeedMultiplier = 1f;
		/// <summary>仅僵尸：SpeedMultiplier 是否作用于实际移动速度（行走位移及行走动画，不改变固定帧率的啃咬动画）。默认 false；植物忽略此开关，始终按作用/更新速率处理。</summary>
		public bool AffectsSpeed = false;
		/// <summary>仅僵尸：SpeedMultiplier 是否作用于逻辑更新次数（按倍率增减 Zombie.Update 调用次数，小数累积）。默认 true；植物忽略此开关，始终按作用/更新速率处理。</summary>
		public bool AffectsLogicUpdates = true;
		/// <summary>仅作用于逻辑更新次数的独立倍率。为 null 时沿用 SpeedMultiplier（兼容旧状态）；显式设置后逻辑更新改为使用本数值，不再与 SpeedMultiplier 相乘。例如 SpeedMultiplier=0.5、LogicUpdateMultiplier=2、两个开关均true：每tick逻辑更新2次且每次行走位移×0.5，啃咬动画翻倍而净行走速度不变。植物始终按更新/作用速率处理：本值非空时用它，否则用 SpeedMultiplier。</summary>
		public float? LogicUpdateMultiplier = null;
		/// <summary>可选公式化的独立逻辑更新倍率；非空时取代 LogicUpdateMultiplier，每tick求值。返回无效值按1处理。</summary>
		public Func<ModStatusContext, float> LogicUpdateMultiplierResolver;
		/// <summary>每次周期伤害值（按层数相乘）；0=无持续伤害。</summary>
		public int DamagePerTick;
		/// <summary>周期伤害/治疗间隔 tick；&lt;=0 且设置了 DamagePerTick、HealPerTick 或对应的公式求值器时，注册阶段默认设为 50。</summary>
		public int TickIntervalTicks;
		/// <summary>僵尸专属：是否同时维持原版冰冻减速/动画（mChilledCounter）；植物 tick 忽略。</summary>
		public bool ApplyChill;
		/// <summary>着色（255,255,255=不着色）。</summary>
		public int TintR = 255;
		public int TintG = 255;
		public int TintB = 255;
		public bool HasTint { get { return this.TintR != 255 || this.TintG != 255 || this.TintB != 255; } }
		/// <summary>作用目标过滤。默认 Both：既有定义行为零变化；Plant=仅植物、Zombie=仅僵尸。</summary>
		public ModStatusTarget TargetEntity = ModStatusTarget.Both;
		/// <summary>植物专属：每周期回复量（按层数相乘），上限 mPlantMaxHealth；0=无回复。</summary>
		public int HealPerTick;
		/// <summary>植物专属：减伤比例 0..1（非 StatusEffect 伤害按最强值减免；DoT 穿透减伤）。</summary>
		public float DamageReduction;
		/// <summary>
		/// 是否随棋盘存档保存/还原（默认 true：MOD 自定义状态自动进入存档，符合 2026-12-23 存档需求）。
		/// 引擎内置黄油/冰冻同样默认持久化：局中退出续玩时实体按存档还原，状态剩余时间随之还原（2026-12-24 起）。
		/// 只想作为纯对局内临时效果的状态（MOD 自定义）可显式设为 false。
		/// 持久化只保存状态 Id/剩余 tick/层数/周期计数，不保存 Definition 引用或任意委托。
		/// </summary>
		public bool PersistAcrossSave = true;
		/// <summary>可选公式化数值：非空时代替固定 DamagePerTick（在周期结算时求值，负数按 0 处理，经 Math.Round 取整后乘以层数；可使用 stacks/remainingTicks/durationTicks/target.* 等变量）。</summary>
		public Func<ModStatusContext, float> DamagePerTickResolver;
		public Func<ModStatusContext, float> HealPerTickResolver;
		/// <summary>可选公式化作用速率倍率；非空时取代 SpeedMultiplier，每 tick 动态求值。</summary>
		public Func<ModStatusContext, float> SpeedMultiplierResolver;
		/// <summary>施加成功钩子（JSON on_apply effectGraph 由此触发）。</summary>
		public Action<ModStatusContext> OnApplyHook;
		/// <summary>自然到期钩子（JSON on_expire effectGraph 由此触发）。</summary>
		public Action<ModStatusContext> OnExpireHook;
		/// <summary>被驱散/手动移除钩子（JSON on_remove effectGraph 可选）。</summary>
		public Action<ModStatusContext> OnRemoveHook;
		/// <summary>引擎内核原生效果的镜像标记：由原版计数器驱动，不参与通用 tick/速度/着色与 MOD 存档重复保存。</summary>
		internal int NativeZombieKind;
		internal bool NativeBacked { get { return this.NativeZombieKind != 0; } }
	}

	public sealed class ModStatusInstance
	{
		public string StatusId;
		public ModStatusDefinition Definition;
		public int RemainingTicks;
		public int Stacks;
		public int NextTickIn;
	}

	/// <summary>状态公式与生命周期钩子上下文：状态定义/实例、实体、棋盘、层数与剩余时长。</summary>
	public sealed class ModStatusContext
	{
		public ModStatusDefinition Definition;
		public ModStatusInstance Instance;
		public object Entity;
		public object Board;
		public bool IsPlant;
		public string StatusId { get { return this.Definition != null ? this.Definition.Id : (this.Instance != null ? this.Instance.StatusId : string.Empty); } }
		public int Stacks { get { return this.Instance != null ? this.Instance.Stacks : 0; } }
		public int RemainingTicks { get { return this.Instance != null ? this.Instance.RemainingTicks : 0; } }
		public int DurationTicks { get { return this.Definition != null ? this.Definition.DurationTicks : 0; } }
	}

	/// <summary>存档中的单条活跃状态（按实体 ModSaveId + 命名空间状态 Id 定位；只保存声明为持久化的状态）。</summary>
	internal sealed class ModStatusSavedState
	{
		public int EntityId;
		public string StatusId = string.Empty;
		public int RemainingTicks;
		public int Stacks;
		public int NextTickIn;
	}

	public static class ModStatusRegistry
	{
		private sealed class Runtime
		{
			internal readonly List<ModStatusInstance> Active = new List<ModStatusInstance>();
			private ModStatusInstance[] snapshot;
			// 状态集合结构性版本：回调未增删状态时恒等，tick 热循环可免去每项 O(活跃状态数) 的 Contains。
			internal int Version;
			// 原生僵尸镜像（冰冻减速/黄油/冰冻定身）位掩码。无原生镜像且原版计数器为 0 时
			// SyncNativeZombieStatuses 可直接返回，不必每 tick 对 3 个 Id 做线性查找/分配闭包。
			internal int NativeMask;
			internal ModStatusInstance[] Snapshot() => snapshot ?? (snapshot = Active.ToArray());
			internal void Add(ModStatusInstance inst)
			{
				snapshot = null; Active.Add(inst); Version++;
				if (inst != null && inst.Definition != null && inst.Definition.NativeBacked) NativeMask |= NativeMaskFor(inst.Definition.NativeZombieKind);
			}
			internal bool Remove(ModStatusInstance inst)
			{
				snapshot = null;
				if (!Active.Remove(inst)) return false;
				Version++;
				if (inst != null && inst.Definition != null && inst.Definition.NativeBacked)
				{
					int kind = inst.Definition.NativeZombieKind;
					int bit = NativeMaskFor(kind);
					NativeMask &= ~bit;
					// 理论上原生镜像 Id 唯一；即使内容层异常插入了重复项，也只在最后一项移除时清位。
					for (int i = 0; i < Active.Count; i++)
						if (Active[i] != null && Active[i].Definition != null && Active[i].Definition.NativeBacked && Active[i].Definition.NativeZombieKind == kind) { NativeMask |= bit; break; }
				}
				return true;
			}
			internal void Clear() { snapshot = null; Active.Clear(); Version++; NativeMask = 0; }
			internal double SpeedCredit;
			internal bool TintApplied;
			internal SexyColor TintColor = new SexyColor(255, 255, 255);
			internal bool TintWasApplied;
		}

		private static int NativeMaskFor(int theNativeKind) { return theNativeKind > 0 && theNativeKind <= 3 ? 1 << (theNativeKind - 1) : 0; }

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModStatusDefinition> sDefs = new Dictionary<string, ModStatusDefinition>(StringComparer.OrdinalIgnoreCase);
		private static readonly ConditionalWeakTable<Zombie, Runtime> sRuntime = new ConditionalWeakTable<Zombie, Runtime>();
		private static readonly ConditionalWeakTable<Plant, Runtime> sPlantRuntime = new ConditionalWeakTable<Plant, Runtime>();
		private static readonly Dictionary<string, int> sTargetRejectLogCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		/// <summary>引擎内置植物冰冻减速状态：Target=Plant、半速、约300 tick、冰蓝着色；由僵尸冰弹命中施加，也可被 MOD 直接查询/清除。</summary>
		public const string PlantChillStatusId = "pvz:core.plant_chill";
		/// <summary>引擎内置植物黄油状态：Target=Plant、默认定身 400 tick（施加时可指定其它时长）、无着色，Plant.Draw 会在植物上覆盖原版黄油贴图。</summary>
		public const string PlantButterStatusId = "pvz:core.plant_butter";
		/// <summary>原版僵尸减速/冰冻减速镜像状态：Debuff、Target=Zombie，剩余时间直接读取 mChilledCounter（普通冰冻1000、冰冻陷阱附带2000）；由原版移动/动画逻辑结算。</summary>
		public const string ZombieChillStatusId = "pvz:core.zombie_chill";
		/// <summary>原版僵尸黄油镜像状态：Debuff、Target=Zombie，定身且原版绘制黄油，剩余时间读取 mButteredCounter（默认400）。</summary>
		public const string ZombieButterStatusId = "pvz:core.zombie_butter";
		/// <summary>原版僵尸冰冻定身镜像状态：Debuff、Target=Zombie，剩余时间读取 mIceTrapCounter（冰瓜/冰冻陷阱的原版冰封，实际时长随命中状态变化）。</summary>
		public const string ZombieFreezeStatusId = "pvz:core.zombie_freeze";

		private const int NativeZombieChill = 1;
		private const int NativeZombieButter = 2;
		private const int NativeZombieFreeze = 3;

		static ModStatusRegistry()
		{
			sDefs[PlantChillStatusId] = CreatePlantChillDefinition(PlantChillStatusId, 0.5f);
			sDefs[PlantButterStatusId] = new ModStatusDefinition
			{
				Id = PlantButterStatusId, Name = "黄油（植物）", OwnerId = "pvz:core", IsActive = true,
				DurationTicks = 400, MaxStacks = 1, StackMode = ModStatusStackMode.Refresh,
				SpeedMultiplier = 0f, TargetEntity = ModStatusTarget.Plant, Polarity = ModStatusPolarity.Debuff
			};
			sDefs[ZombieChillStatusId] = CreateNativeZombieStatusDefinition(ZombieChillStatusId, "冰冻减速（僵尸）", 1000, 0.5f, NativeZombieChill);
			sDefs[ZombieButterStatusId] = CreateNativeZombieStatusDefinition(ZombieButterStatusId, "黄油（僵尸）", 400, 0f, NativeZombieButter);
			sDefs[ZombieFreezeStatusId] = CreateNativeZombieStatusDefinition(ZombieFreezeStatusId, "冰冻（僵尸）", 400, 0f, NativeZombieFreeze);
		}

		private static ModStatusDefinition CreateNativeZombieStatusDefinition(string theId, string theName, int theDurationTicks, float theSpeedMultiplier, int theNativeKind)
		{
			return new ModStatusDefinition
			{
				Id = theId, Name = theName, OwnerId = "pvz:core", IsActive = true,
				DurationTicks = theDurationTicks, MaxStacks = 1, StackMode = ModStatusStackMode.Refresh,
				SpeedMultiplier = theSpeedMultiplier, TargetEntity = ModStatusTarget.Zombie,
				Polarity = ModStatusPolarity.Debuff, PersistAcrossSave = true, NativeZombieKind = theNativeKind
			};
		}

		private static ModStatusDefinition CreatePlantChillDefinition(string theId, float theSpeedMultiplier)
		{
			return new ModStatusDefinition
			{
				Id = theId, Name = "冰冻减速（植物）", OwnerId = "pvz:core", IsActive = true,
				DurationTicks = 300, MaxStacks = 1, StackMode = ModStatusStackMode.Refresh,
				SpeedMultiplier = theSpeedMultiplier, TargetEntity = ModStatusTarget.Plant,
				TintR = 140, TintG = 205, TintB = 255, Polarity = ModStatusPolarity.Debuff
			};
		}
		private static ModStatusContext MakeContext(ModStatusDefinition def, ModStatusInstance inst, object theEntity)
		{
			object board = null;
			try { Zombie z = theEntity as Zombie; if (z != null) board = z.mBoard; else { Plant p = theEntity as Plant; if (p != null) board = p.mBoard; } } catch { }
			return new ModStatusContext { Definition = def, Instance = inst, Entity = theEntity, Board = board, IsPlant = theEntity is Plant };
		}
		private static void InvokeStatusHook(Action<ModStatusContext> hook, ModStatusDefinition def, ModStatusInstance inst, object entity, string hookName)
		{
			if (hook == null) return;
			try { hook(MakeContext(def, inst, entity)); }
			catch (Exception ex) { Console.WriteLine("[mod_status] " + hookName + " 钩子异常(" + (def != null ? def.Id : "?") + "): " + ex.Message); }
		}
		private static float ResolveStatusDamage(ModStatusDefinition def, ModStatusInstance inst, object entity)
		{
			if (def == null || inst == null) return 0f;
			try { return def.DamagePerTickResolver != null ? Math.Max(0f, def.DamagePerTickResolver(MakeContext(def, inst, entity))) : Math.Max(0, def.DamagePerTick); }
			catch (Exception ex) { Console.WriteLine("[mod_status] DamagePerTickResolver 异常(" + def.Id + "): " + ex.Message); return 0f; }
		}
		private static float ResolveStatusHeal(ModStatusDefinition def, ModStatusInstance inst, object entity)
		{
			if (def == null || inst == null) return 0f;
			try { return def.HealPerTickResolver != null ? Math.Max(0f, def.HealPerTickResolver(MakeContext(def, inst, entity))) : Math.Max(0, def.HealPerTick); }
			catch (Exception ex) { Console.WriteLine("[mod_status] HealPerTickResolver 异常(" + def.Id + "): " + ex.Message); return 0f; }
		}
		private static float ResolveStatusSpeed(ModStatusDefinition def, ModStatusInstance inst, object entity)
		{
			if (def == null || inst == null) return 1f;
			try { float v = def.SpeedMultiplierResolver != null ? def.SpeedMultiplierResolver(MakeContext(def, inst, entity)) : def.SpeedMultiplier; return float.IsNaN(v) || float.IsInfinity(v) ? 0f : Math.Max(0f, v); }
			catch (Exception ex) { Console.WriteLine("[mod_status] SpeedMultiplierResolver 异常(" + def.Id + "): " + ex.Message); return 1f; }
		}
		private static float ResolveLogicUpdateMultiplier(ModStatusDefinition def, ModStatusInstance inst, object entity)
		{
			if (def == null || inst == null) return 1f;
			try
			{
				float v;
				if (def.LogicUpdateMultiplierResolver != null) v = def.LogicUpdateMultiplierResolver(MakeContext(def, inst, entity));
				else if (def.LogicUpdateMultiplier.HasValue) v = def.LogicUpdateMultiplier.Value;
				else return ResolveStatusSpeed(def, inst, entity);
				return float.IsNaN(v) || float.IsInfinity(v) || v < 0f ? 1f : v;
			}
			catch (Exception ex) { Console.WriteLine("[mod_status] LogicUpdateMultiplierResolver 异常(" + def.Id + "): " + ex.Message); return 1f; }
		}

		/// <summary>读档时按 Id 重建动态减速变体（pvz:core.plant_chill_&lt;千分率&gt;）：变体定义在首次施加时才创建，
		/// 新会话读档若尚未创建会丢状态；这里按 Id 还原倍率重建，保证存档保真。</summary>
		private static ModStatusDefinition TryCreateCoreChillVariant(string theId)
		{
			const string prefix = "pvz:core.plant_chill_";
			if (theId == null || !theId.StartsWith(prefix, StringComparison.Ordinal)) return null;
			int permille;
			if (!int.TryParse(theId.Substring(prefix.Length), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out permille)) return null;
			if (permille <= 0 || permille >= 1000) return null;
			lock (sLock)
			{
				ModStatusDefinition existing;
				if (sDefs.TryGetValue(theId, out existing) && existing != null && existing.IsActive) return existing;
				ModStatusDefinition variant = CreatePlantChillDefinition(theId, permille / 1000f);
				sDefs[theId] = variant;
				return variant;
			}
		}

		/// <summary>
		/// 对植物施加内置冰冻减速状态（带冰蓝着色、按速度倍率降低 Plant.Update 频率）。ticks&lt;=0 使用默认300；倍率0.5使用标准状态 Id，其它倍率创建/复用对应内置变体。倍率须为 (0,1) 内的有限数：NaN/无穷大按 0.5 处理，&lt;=0 归一为 0.01，&gt;=1 归一为 0.5。
		/// </summary>
		public static bool ApplyPlantChill(object thePlant, int theTicks = 300, float theSpeedMultiplier = 0.5f, object theSource = null)
		{
			Plant p = thePlant as Plant;
			if (p == null || p.mDead) return false;
			if (float.IsNaN(theSpeedMultiplier) || float.IsInfinity(theSpeedMultiplier)) theSpeedMultiplier = 0.5f;
			if (theSpeedMultiplier <= 0f || theSpeedMultiplier >= 1f) theSpeedMultiplier = theSpeedMultiplier <= 0f ? 0.01f : 0.5f;
			int duration = theTicks > 0 ? theTicks : 300;
			string id = Math.Abs(theSpeedMultiplier - 0.5f) < 0.0005f ? PlantChillStatusId : "pvz:core.plant_chill_" + ((int)Math.Round(theSpeedMultiplier * 1000.0)).ToString(System.Globalization.CultureInfo.InvariantCulture);
			lock (sLock)
			{
				if (!sDefs.ContainsKey(id)) sDefs[id] = CreatePlantChillDefinition(id, theSpeedMultiplier);
			}
			return ApplyStatus(p, id, duration, 1, theSource);
		}

		/// <summary>对植物施加原版黄油效果：定身（Plant.Update 暂停）默认 400 tick（ticks&lt;=0 时也使用 400），并在植物上覆盖原版黄油溅射贴图。</summary>
		public static bool ApplyPlantButter(object thePlant, int theTicks = 400, object theSource = null)
		{
			Plant p = thePlant as Plant;
			if (p == null || p.mDead) return false;
			return ApplyStatus(p, PlantButterStatusId, theTicks > 0 ? theTicks : 400, 1, theSource);
		}

		public static bool IsPlantButtered(object thePlant)
		{
			return HasStatus(thePlant, PlantButterStatusId);
		}

		public static ModStatusDefinition RegisterStatus(ModStatusDefinition theDef)
		{
			if (theDef == null || string.IsNullOrEmpty(theDef.Id)) throw new ArgumentException("状态定义与 Id 不能为空");
			if (theDef.DurationTicks <= 0) throw new ArgumentException("状态 DurationTicks 必须 > 0");
			if (theDef.MaxStacks < 1) theDef.MaxStacks = 1;
			if (float.IsNaN(theDef.SpeedMultiplier) || float.IsInfinity(theDef.SpeedMultiplier) || theDef.SpeedMultiplier < 0f) throw new ArgumentException("状态 SpeedMultiplier 必须为非负有限数");
			if (theDef.DamagePerTick < 0) throw new ArgumentException("状态 DamagePerTick 不能为负");
			if (theDef.HealPerTick < 0) throw new ArgumentException("状态 HealPerTick 不能为负");
			if (float.IsNaN(theDef.DamageReduction) || float.IsInfinity(theDef.DamageReduction) || theDef.DamageReduction < 0f || theDef.DamageReduction > 1f) throw new ArgumentException("状态 DamageReduction 必须在 0..1 之间且有限");
			if (!Enum.IsDefined(typeof(ModStatusPolarity), theDef.Polarity)) throw new ArgumentException("状态 Polarity 无效: " + theDef.Polarity);
			if ((theDef.DamagePerTick > 0 || theDef.HealPerTick > 0 || theDef.DamagePerTickResolver != null || theDef.HealPerTickResolver != null) && theDef.TickIntervalTicks <= 0) theDef.TickIntervalTicks = 50;
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				ModStatusDefinition old;
				if (sDefs.TryGetValue(theDef.Id, out old) && old != null && !string.IsNullOrEmpty(old.OwnerId) && !string.Equals(old.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("状态 Id 冲突: " + theDef.Id + " 已属于 MOD " + old.OwnerId + "，拒绝 " + owner + " 覆盖");
				theDef.OwnerId = owner; theDef.IsActive = true;
				sDefs[theDef.Id] = theDef;
				Console.WriteLine("[mod_status] 注册状态 " + theDef.Id + " (" + theDef.Name + ") -> 倾向=" + theDef.Polarity + " 持续=" + theDef.DurationTicks + " 速度=" + theDef.SpeedMultiplier + " 周期伤害=" + theDef.DamagePerTick + "/" + theDef.TickIntervalTicks + " 目标=" + theDef.TargetEntity + " 回复=" + theDef.HealPerTick + " 减伤=" + theDef.DamageReduction);
				return theDef;
			}
		}

		public static bool TryGetStatusDefinition(string theId, out ModStatusDefinition theDef)
		{
			theDef = null;
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock) { return sDefs.TryGetValue(theId, out theDef) && theDef != null && theDef.IsActive; }
		}

		public static ModStatusDefinition GetStatusDefinition(string theId)
		{
			ModStatusDefinition d; return TryGetStatusDefinition(theId, out d) ? d : null;
		}

		public static ModStatusDefinition[] GetStatusDefinitions()
		{
			lock (sLock) { return sDefs.Values.Where(d => d != null && d.IsActive).OrderBy(d => d.Id).ToArray(); }
		}

		public static bool UnregisterStatus(string theId)
		{
			lock (sLock)
			{
				ModStatusDefinition d;
				if (!sDefs.TryGetValue(theId, out d) || d == null) return false;
				d.IsActive = false; sDefs.Remove(theId);
				Console.WriteLine("[mod_status] 注销状态 " + theId);
				return true;
			}
		}

		public static int UnregisterStatusesByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			List<string> ids;
			lock (sLock) { ids = sDefs.Where(kv => kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList(); }
			int n = 0;
			foreach (string id in ids) if (UnregisterStatus(id)) n++;
			return n;
		}

		// ================= 原版僵尸原生状态镜像（黄油 / 减速 / 冰冻定身） =================
		// 原版 Zombie.Update 自己递减 mButteredCounter/mChilledCounter/mIceTrapCounter 并执行定身、减速、动画与贴图；
		// 这里只把这些真实计数器投影成可查询的状态实例，绝不重复 tick 或二次施加效果。原版存档字段负责恢复，镜像不写入 MOD 存档段。
		private static void SyncNativeOne(Zombie theZombie, Runtime theRuntime, string theId, int theRemaining, bool raiseEvents, object theSource)
		{
			ModStatusInstance inst = null;
			List<ModStatusInstance> active = theRuntime.Active;
			for (int i = 0; i < active.Count; i++)
			{
				ModStatusInstance candidate = active[i];
				if (candidate != null && string.Equals(candidate.StatusId, theId, StringComparison.OrdinalIgnoreCase)) { inst = candidate; break; }
			}
			if (theRemaining <= 0)
			{
				if (inst == null) return;
				theRuntime.Remove(inst);
				if (raiseEvents)
				{
					InvokeStatusHook(inst.Definition != null ? inst.Definition.OnExpireHook : null, inst.Definition, inst, theZombie, "OnExpire");
					ModStatusEvents.RaiseExpired(theZombie, theId);
				}
				return;
			}
			ModStatusDefinition def;
			if (!TryGetStatusDefinition(theId, out def) || def == null || !def.NativeBacked) return;
			bool created = inst == null;
			if (created)
			{
				inst = new ModStatusInstance { StatusId = theId, Definition = def, RemainingTicks = theRemaining, Stacks = 1, NextTickIn = 0 };
				theRuntime.Add(inst);
			}
			else
			{
				inst.Definition = def; inst.RemainingTicks = theRemaining; inst.Stacks = 1; inst.NextTickIn = 0;
			}
			if (created && raiseEvents)
			{
				InvokeStatusHook(def.OnApplyHook, def, inst, theZombie, "OnApply");
				ModStatusEvents.RaiseApplied(theZombie, theId, 1, theSource);
			}
		}

		private static void SyncNativeZombieStatuses(Zombie theZombie, bool raiseEvents, object theSource = null)
		{
			if (theZombie == null) return;
			int chill = Math.Max(0, theZombie.mChilledCounter);
			int butter = Math.Max(0, theZombie.mButteredCounter);
			int freeze = Math.Max(0, theZombie.mIceTrapCounter);
			Runtime rt;
			bool hasRuntime = sRuntime.TryGetValue(theZombie, out rt);
			if (!hasRuntime)
			{
				if (chill <= 0 && butter <= 0 && freeze <= 0) return;
				rt = sRuntime.GetOrCreateValue(theZombie);
			}
			int mask = rt.NativeMask;
			if (chill > 0 || (mask & 1) != 0) SyncNativeOne(theZombie, rt, ZombieChillStatusId, chill, raiseEvents, theSource);
			if (butter > 0 || (mask & 2) != 0) SyncNativeOne(theZombie, rt, ZombieButterStatusId, butter, raiseEvents, theSource);
			if (freeze > 0 || (mask & 4) != 0) SyncNativeOne(theZombie, rt, ZombieFreezeStatusId, freeze, raiseEvents, theSource);
		}

		private static bool TryApplyNativeZombieStatus(Zombie theZombie, ModStatusDefinition def, int explicitDurationTicks)
		{
			if (theZombie == null || def == null) return false;
			bool initialized = theZombie.mApp != null && theZombie.mBoard != null;
			switch (def.NativeZombieKind)
			{
				case NativeZombieChill:
					if (!initialized)
					{
						theZombie.mChilledCounter = explicitDurationTicks > 0 ? explicitDurationTicks : def.DurationTicks;
						return true;
					}
					theZombie.ApplyChill(false);
					if (theZombie.mChilledCounter <= 0) return false;
					if (explicitDurationTicks > 0) theZombie.mChilledCounter = explicitDurationTicks;
					return true;
				case NativeZombieButter:
					if (!initialized)
					{
						theZombie.mButteredCounter = explicitDurationTicks > 0 ? explicitDurationTicks : def.DurationTicks;
						return true;
					}
					theZombie.ApplyButter();
					if (theZombie.mButteredCounter <= 0) return false;
					if (explicitDurationTicks > 0) theZombie.mButteredCounter = explicitDurationTicks;
					return true;
				case NativeZombieFreeze:
					if (!initialized)
					{
						theZombie.mIceTrapCounter = explicitDurationTicks > 0 ? explicitDurationTicks : def.DurationTicks;
						theZombie.mChilledCounter = Math.Max(theZombie.mChilledCounter, 2000);
						return true;
					}
					bool frozen = theZombie.HitIceTrap();
					if (!frozen || theZombie.mIceTrapCounter <= 0) return false;
					if (explicitDurationTicks > 0) theZombie.mIceTrapCounter = explicitDurationTicks;
					return true;
				default: return false;
			}
		}

		private static void ClearNativeZombieEffect(Zombie theZombie, string theStatusId)
		{
			if (theZombie == null || string.IsNullOrEmpty(theStatusId)) return;
			bool initialized = theZombie.mApp != null && theZombie.mBoard != null;
			if (string.Equals(theStatusId, ZombieButterStatusId, StringComparison.OrdinalIgnoreCase))
			{
				bool had = theZombie.mButteredCounter > 0 || theZombie.mIsButterShowing;
				theZombie.mButteredCounter = 0;
				if (had && initialized) { try { theZombie.RemoveButter(); } catch { } }
			}
			else if (string.Equals(theStatusId, ZombieFreezeStatusId, StringComparison.OrdinalIgnoreCase))
			{
				if (theZombie.mIceTrapCounter > 0 && initialized) { try { theZombie.RemoveIceTrap(); } catch { theZombie.mIceTrapCounter = 0; } }
				else theZombie.mIceTrapCounter = 0;
			}
			else if (string.Equals(theStatusId, ZombieChillStatusId, StringComparison.OrdinalIgnoreCase))
			{
				if (theZombie.mChilledCounter > 0)
				{
					theZombie.mChilledCounter = 0;
					if (initialized) { try { theZombie.UpdateAnimSpeed(); } catch { } }
				}
			}
		}

		private static void ClearAllNativeZombieEffects(Zombie theZombie)
		{
			if (theZombie == null) return;
			ClearNativeZombieEffect(theZombie, ZombieButterStatusId);
			ClearNativeZombieEffect(theZombie, ZombieFreezeStatusId);
			ClearNativeZombieEffect(theZombie, ZombieChillStatusId);
		}

		private static bool TryResolveExisting(object theEntity, out Runtime theRuntime, out bool theIsPlant)
		{
			theRuntime = null;
			theIsPlant = false;
			Zombie z = theEntity as Zombie;
			if (z != null)
			{
				SyncNativeZombieStatuses(z, true);
				return sRuntime.TryGetValue(z, out theRuntime);
			}
			Plant p = theEntity as Plant;
			if (p != null)
			{
				theIsPlant = true;
				return sPlantRuntime.TryGetValue(p, out theRuntime);
			}
			return false;
		}

		private static bool IsTargetAllowed(ModStatusTarget theTarget, bool theIsPlant)
		{
			if (theTarget == ModStatusTarget.Both) return true;
			if (theTarget == ModStatusTarget.Plant) return theIsPlant;
			if (theTarget == ModStatusTarget.Zombie) return !theIsPlant;
			return false;
		}

		private static void LogTargetRejected(string theStatusId, bool theIsPlant)
		{
			string key = theStatusId + "|" + (theIsPlant ? "Plant" : "Zombie");
			int n;
			lock (sTargetRejectLogCounts)
			{
				sTargetRejectLogCounts.TryGetValue(key, out n);
				n++;
				sTargetRejectLogCounts[key] = n;
			}
			if (n == 1 || n % 100 == 0)
			{
				Console.WriteLine("[mod_status] ApplyStatus 目标不符: " + theStatusId + " 不能作用于 " + (theIsPlant ? "植物" : "僵尸") + " (累计 " + n + " 次)");
			}
		}

		/// <summary>对僵尸或植物施加状态；durationTicks&lt;=0 使用定义默认持续时间。返回是否成功施加。</summary>
		public static bool ApplyStatus(object theEntity, string theStatusId, int theDurationTicks = -1, int theStacks = 1, object theSource = null)
		{
			bool isPlant = false;
			Zombie z = theEntity as Zombie;
			Plant p = theEntity as Plant;
			if (z != null) { if (z.mDead) return false; }
			else if (p != null) { if (p.mDead) return false; isPlant = true; }
			else return false;
			ModStatusDefinition def;
			if (!TryGetStatusDefinition(theStatusId, out def)) return false;
			if (!IsTargetAllowed(def.TargetEntity, isPlant))
			{
				LogTargetRejected(def.Id, isPlant);
				return false;
			}
			if (def.IsBuff && IsBuffBlocked(theEntity)) return false; // 圣光侵蚀/绝罚：禁止获得增益状态
			int duration = theDurationTicks > 0 ? theDurationTicks : def.DurationTicks;
			int addStacks = Math.Max(1, theStacks);
			if (z != null && def.NativeBacked)
			{
				int explicitTicks = theDurationTicks > 0 ? theDurationTicks : 0;
				if (!TryApplyNativeZombieStatus(z, def, explicitTicks)) return false;
				SyncNativeZombieStatuses(z, false, theSource);
				Runtime nativeRt;
				if (!sRuntime.TryGetValue(z, out nativeRt)) return false;
				ModStatusInstance nativeInst = null;
				for (int i = 0; i < nativeRt.Active.Count; i++)
				{
					ModStatusInstance candidate = nativeRt.Active[i];
					if (candidate != null && string.Equals(candidate.StatusId, def.Id, StringComparison.OrdinalIgnoreCase)) { nativeInst = candidate; break; }
				}
				if (nativeInst == null) return false;
				ModStatusEvents.RaiseApplied(theEntity, def.Id, nativeInst.Stacks, theSource);
				if (def.IsActive && nativeRt.Active.Contains(nativeInst)) InvokeStatusHook(def.OnApplyHook, def, nativeInst, theEntity, "OnApply");
				return true;
			}
			if (z != null) SyncNativeZombieStatuses(z, true);
			Runtime rt = z != null ? sRuntime.GetOrCreateValue(z) : sPlantRuntime.GetOrCreateValue(p);
			ModStatusInstance inst = null;
			for (int i = 0; i < rt.Active.Count; i++)
			{
				ModStatusInstance candidate = rt.Active[i];
				if (candidate != null && string.Equals(candidate.StatusId, def.Id, StringComparison.OrdinalIgnoreCase)) { inst = candidate; break; }
			}
			if (inst == null)
			{
				inst = new ModStatusInstance();
				inst.StatusId = def.Id; inst.Definition = def; inst.RemainingTicks = duration; inst.Stacks = Math.Min(def.MaxStacks, addStacks);
				inst.NextTickIn = def.TickIntervalTicks > 0 ? def.TickIntervalTicks : 0;
				rt.Add(inst);
			}
			else
			{
				inst.Definition = def;
				if (def.StackMode == ModStatusStackMode.Refresh)
				{
					inst.RemainingTicks = duration; inst.Stacks = Math.Min(def.MaxStacks, addStacks);
				}
				else if (def.StackMode == ModStatusStackMode.Extend)
				{
					inst.RemainingTicks = Math.Min(duration * 10, inst.RemainingTicks + duration);
					inst.Stacks = Math.Min(def.MaxStacks, Math.Max(inst.Stacks, addStacks));
				}
				else
				{
					inst.Stacks = Math.Min(def.MaxStacks, inst.Stacks + addStacks);
					inst.RemainingTicks = Math.Max(inst.RemainingTicks, duration);
				}
			}
			ModStatusEvents.RaiseApplied(theEntity, def.Id, inst.Stacks, theSource);
			if (def.IsActive && rt.Active.Contains(inst)) InvokeStatusHook(def.OnApplyHook, def, inst, theEntity, "OnApply");
			return true;
		}

		public static bool RemoveStatus(object theEntity, string theStatusId)
		{
			Runtime rt;
			bool isPlant;
			if (theEntity == null || string.IsNullOrEmpty(theStatusId) || !TryResolveExisting(theEntity, out rt, out isPlant)) return false;
			if (!isPlant)
			{
				Zombie z = theEntity as Zombie;
				if (z != null) ClearNativeZombieEffect(z, theStatusId);
			}
			List<ModStatusInstance> removed = null;
			for (int i = 0; i < rt.Active.Count; i++)
			{
				ModStatusInstance candidate = rt.Active[i];
				if (candidate == null || !string.Equals(candidate.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase)) continue;
				(removed ?? (removed = new List<ModStatusInstance>())).Add(candidate);
			}
			if (removed == null) return false;
			foreach (ModStatusInstance inst in removed) rt.Remove(inst);
			foreach (ModStatusInstance inst in removed)
			{
				InvokeStatusHook(inst.Definition?.OnRemoveHook, inst.Definition, inst, theEntity, "OnRemove");
				ModStatusEvents.RaiseRemoved(theEntity, inst.StatusId);
			}
			bool keepsTint = false;
			for (int i = 0; i < rt.Active.Count; i++) if (rt.Active[i] != null && rt.Active[i].Definition != null && rt.Active[i].Definition.HasTint) { keepsTint = true; break; }
			if (!keepsTint) ResetTint(theEntity, rt, isPlant);
			return true;
		}

		public static bool HasStatus(object theEntity, string theStatusId)
		{
			Runtime rt; bool isPlant;
			if (theEntity == null || string.IsNullOrEmpty(theStatusId) || !TryResolveExisting(theEntity, out rt, out isPlant)) return false;
			for (int i = 0; i < rt.Active.Count; i++)
				if (rt.Active[i] != null && string.Equals(rt.Active[i].StatusId, theStatusId, StringComparison.OrdinalIgnoreCase)) return true;
			return false;
		}

		public static int GetStatusStacks(object theEntity, string theStatusId)
		{
			Runtime rt; bool isPlant;
			if (theEntity == null || string.IsNullOrEmpty(theStatusId) || !TryResolveExisting(theEntity, out rt, out isPlant)) return 0;
			for (int i = 0; i < rt.Active.Count; i++)
			{
				ModStatusInstance inst = rt.Active[i];
				if (inst != null && string.Equals(inst.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase)) return inst.Stacks;
			}
			return 0;
		}

		public static int GetStatusRemainingTicks(object theEntity, string theStatusId)
		{
			Runtime rt; bool isPlant;
			if (theEntity == null || string.IsNullOrEmpty(theStatusId) || !TryResolveExisting(theEntity, out rt, out isPlant)) return 0;
			for (int i = 0; i < rt.Active.Count; i++)
			{
				ModStatusInstance inst = rt.Active[i];
				if (inst != null && string.Equals(inst.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase)) return inst.RemainingTicks;
			}
			return 0;
		}

		public static string[] GetActiveStatusIds(object theEntity)
		{
			Runtime rt; bool isPlant;
			if (theEntity == null || !TryResolveExisting(theEntity, out rt, out isPlant) || rt.Active.Count == 0) return new string[0];
			return rt.Active.Select(i => i.StatusId).ToArray();
		}

		public static void ClearStatuses(object theEntity)
		{
			Runtime rt; bool isPlant;
			if (theEntity == null || !TryResolveExisting(theEntity, out rt, out isPlant)) return;
			if (!isPlant) ClearAllNativeZombieEffects(theEntity as Zombie);
			ModStatusInstance[] removedInstances = rt.Active.ToArray();
			string[] removedIds = removedInstances.Select(i => i.StatusId).ToArray();
			rt.Clear(); rt.SpeedCredit = 0; ResetTint(theEntity, rt, isPlant);
			foreach (ModStatusInstance removed in removedInstances) InvokeStatusHook(removed.Definition != null ? removed.Definition.OnRemoveHook : null, removed.Definition, removed, theEntity, "OnRemove");
			for (int i = 0; i < removedIds.Length; i++) ModStatusEvents.RaiseRemoved(theEntity, removedIds[i]);
		}

		/// <summary>
		/// 对象池复用（Plant.Reset / Zombie.Reset）时静默清空旧实例残留的状态、速度累积与着色，不发 Removed 事件。
		/// 防止已被冰瓜减速/黄油定身/其它状态的旧植物销毁后，其 Plant 对象被池复用为新种下的植物时继承旧状态（空地上新植物也受之前弹道影响）。
		/// </summary>
		internal static void ClearForReuse(object theEntity)
		{
			Plant p = theEntity as Plant;
			if (p != null)
			{
				Runtime rt;
				if (!sPlantRuntime.TryGetValue(p, out rt)) return;
				rt.Clear(); rt.SpeedCredit = 0;
				rt.TintApplied = false; rt.TintWasApplied = false; rt.TintColor = new SexyColor(255, 255, 255);
				return;
			}
			Zombie z = theEntity as Zombie;
			if (z != null)
			{
				Runtime zrt;
				if (!sRuntime.TryGetValue(z, out zrt)) return;
				zrt.Clear(); zrt.SpeedCredit = 0; zrt.TintApplied = false; zrt.TintWasApplied = false; zrt.TintColor = new SexyColor(255, 255, 255);
				ApplyColor(z, new SexyColor(255, 255, 255));
			}
		}

		private static void ResetTint(object theEntity, Runtime rt, bool isPlant)
		{
			if (isPlant)
			{
				rt.TintApplied = false;
				rt.TintColor = new SexyColor(255, 255, 255);
				return;
			}
			if (!rt.TintApplied) return;
			rt.TintApplied = false;
			ApplyColor(theEntity as Zombie, new SexyColor(255, 255, 255));
		}

		private static void ApplyColor(Zombie z, SexyColor color)
		{
			if (z == null) return;
			// 不直接写 reanimation.mColorOverride（Zombie.Draw 每帧都会重写）；记录到僵尸实例，由 Draw 与原型/状态色相乘。
			z.mModHasStatusTint = color.mRed != 255 || color.mGreen != 255 || color.mBlue != 255;
			z.mModStatusTintR = color.mRed;
			z.mModStatusTintG = color.mGreen;
			z.mModStatusTintB = color.mBlue;
		}

		/// <summary>由 Board 僵尸更新循环调用：结算状态 tick/DoT/着色，并返回本帧应执行 Zombie.Update 的次数。</summary>
		/// <summary>通用状态语义查询：仅当实体当前拥有由 ModStatusRegistry 施加且尚未到期的对应标志状态时为 true。</summary>
		private static bool HasActiveFlag(object theEntity, int theFlag)
		{
			Runtime rt;
			if (theEntity is Zombie z)
			{
				if (z.mDead || !sRuntime.TryGetValue(z, out rt)) return false;
			}
			else if (theEntity is Plant p)
			{
				if (p.mDead || !sPlantRuntime.TryGetValue(p, out rt)) return false;
			}
			else return false;
			for (int i = 0; i < rt.Active.Count; i++)
			{
				ModStatusInstance inst = rt.Active[i];
				ModStatusDefinition def = inst != null ? inst.Definition : null;
				if (def == null || !def.IsActive || inst.RemainingTicks <= 0) continue;
				switch (theFlag)
				{
					case 1: if (def.BlocksPlantTargeting) return true; break;
					case 2: if (def.BlocksPlantCasting) return true; break;
					case 3: if (def.BlocksHealing) return true; break;
					case 4: if (def.BlocksBuffs) return true; break;
					case 5: if (def.BlocksZombieTargeting) return true; break;
					case 6: if (def.IgnoredByZombieTargeting) return true; break;
					case 7: if (def.IgnoredByPlantTargeting) return true; break;
				}
			}
			return false;
		}

		/// <summary>植物当前是否被状态禁止索敌（例如混乱）。</summary>
		public static bool IsPlantTargetingBlocked(object theEntity) { return HasActiveFlag(theEntity, 1); }
		/// <summary>植物当前是否被状态禁止施法（例如绝罚）。</summary>
		public static bool IsPlantCastingBlocked(object theEntity) { return HasActiveFlag(theEntity, 2); }
		/// <summary>实体当前是否被状态禁止治疗/回血（圣光侵蚀、绝罚、血雾目标检查等）。</summary>
		public static bool IsHealingBlocked(object theEntity) { return HasActiveFlag(theEntity, 3); }
		/// <summary>实体当前是否被状态禁止获得新的 Buff 状态。</summary>
		public static bool IsBuffBlocked(object theEntity) { return HasActiveFlag(theEntity, 4); }
		/// <summary>僵尸当前是否被状态禁止索敌（例如混乱）：无法选中植物目标（不啃食/碾压/放梯）。</summary>
		public static bool IsZombieTargetingBlocked(object theEntity) { return HasActiveFlag(theEntity, 5); }
		/// <summary>植物当前是否被僵尸索敌无视（躲藏/隐匿类）：僵尸不会将其选为啃食/碾压目标。</summary>
		public static bool IsIgnoredByZombieTargeting(object theEntity) { return HasActiveFlag(theEntity, 6); }
		/// <summary>僵尸当前是否被植物索敌无视（无形/不可选中类）：植物不会将其选为开火/啃咬目标。</summary>
		public static bool IsIgnoredByPlantTargeting(object theEntity) { return HasActiveFlag(theEntity, 7); }

		// 仅当回调确实增删过状态（Version 变化）才做 O(n) 成员校验；稳定路径退化为一次整数比较。
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static bool StillActive(Runtime rt, ModStatusInstance inst, ref int seenVersion)
		{
			if (rt.Version == seenVersion) return true;
			seenVersion = rt.Version;
			return rt.Active.Contains(inst);
		}

		internal static int BeforeZombieUpdate(Zombie theZombie)
		{
			if (theZombie == null) return 1;
			// 先同步原版计数器（含原版本次 Update 前的最新值）；原生镜像仅用于查询，下面跳过其通用倒计时/速度/着色处理。
			SyncNativeZombieStatuses(theZombie, true);
			// 原型注册的逻辑更新倍率与状态速度共用同一分数累积器：0.5 -> 每2帧更新1次；2 -> 每帧2次；最终与状态倍率相乘。
			float archetypeUpdates = 1f;
			if (theZombie.mModZombieDefId > 0)
			{
				ModZombieArchetypeDefinition updateDef = ModContentRegistry.GetZombieArchetype(theZombie.mModZombieDefId);
				if (updateDef != null)
				{
					float configured = updateDef.LogicUpdateMultiplier;
					if (!float.IsNaN(configured) && !float.IsInfinity(configured) && configured >= 0f)
						archetypeUpdates = Math.Max(0f, Math.Min(10f, configured));
				}
			}
			Runtime rt;
			if (!sRuntime.TryGetValue(theZombie, out rt))
			{
				if (archetypeUpdates == 1f) return 1;
				rt = sRuntime.GetOrCreateValue(theZombie);
			}
			else if (rt.Active.Count == 0 && archetypeUpdates == 1f) return 1;
			float speed = archetypeUpdates;
			SexyColor? tint = null;
			// 钩子可能在本次更新期间移除或添加状态。
			ModStatusInstance[] snapshot = rt.Snapshot();
			int seenVersion = rt.Version;
			for (int i = snapshot.Length - 1; i >= 0; i--)
			{
				ModStatusInstance inst = snapshot[i];
				if (!StillActive(rt, inst, ref seenVersion)) continue;
				ModStatusDefinition def = inst.Definition;
				if (def != null && def.NativeBacked) continue;
				if (def == null || !def.IsActive) { if (!rt.Remove(inst)) continue; if (def != null) InvokeStatusHook(def.OnRemoveHook, def, inst, theZombie, "OnRemove"); ModStatusEvents.RaiseRemoved(theZombie, inst.StatusId); continue; }
				inst.RemainingTicks--;
				if ((def.DamagePerTick > 0 || def.HealPerTick > 0 || def.DamagePerTickResolver != null || def.HealPerTickResolver != null) && inst.Stacks > 0)
				{
					inst.NextTickIn--;
					if (inst.NextTickIn <= 0)
					{
						inst.NextTickIn = Math.Max(1, def.TickIntervalTicks);
						int dmgPerTick = (int)Math.Round(ResolveStatusDamage(def, inst, theZombie));
						if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
						int healPerTick = (int)Math.Round(ResolveStatusHeal(def, inst, theZombie));
						if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
						if (dmgPerTick > 0) ModZombieDamageApi.Damage(theZombie, dmgPerTick * inst.Stacks, ModZombieDamageKind.StatusEffect, def.Id, 0U);
						if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
						if (healPerTick > 0 && !theZombie.mDead && !IsHealingBlocked(theZombie))
						{
							int max = Math.Max(0, theZombie.mBodyMaxHealth);
							if (theZombie.mBodyHealth < max) theZombie.mBodyHealth = Math.Min(max, theZombie.mBodyHealth + healPerTick * inst.Stacks);
						}
						if (theZombie.mDead || theZombie.IsDeadOrDying()) break;
					}
				}
				if (!StillActive(rt, inst, ref seenVersion)) continue;
				if (inst.RemainingTicks <= 0) { if (!rt.Remove(inst)) continue; InvokeStatusHook(def.OnExpireHook, def, inst, theZombie, "OnExpire"); ModStatusEvents.RaiseExpired(theZombie, inst.StatusId); continue; }
				float factor = ResolveStatusSpeed(def, inst, theZombie);
				if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
				if (def.ApplyChill) theZombie.mChilledCounter = Math.Max(theZombie.mChilledCounter, 2);
				// 逻辑更新倍率只作用于声明了 AffectsLogicUpdates 的状态；仅影响移动速度的状态不占用/不抑制 Update 次数。
				if (def.AffectsLogicUpdates) speed *= ResolveLogicUpdateMultiplier(def, inst, theZombie);
				if (def.HasTint && tint == null) tint = new SexyColor(def.TintR, def.TintG, def.TintB);
			}
			if (tint.HasValue)
			{
				ApplyColor(theZombie, tint.Value); rt.TintApplied = true;
			}
			else if (rt.TintApplied) ResetTint(theZombie, rt, false);
			if (rt.Active.Count == 0 && speed == 1f) { rt.SpeedCredit = 0; return 1; }
			if (speed <= 0f) return 0;
			rt.SpeedCredit += speed;
			int updates = (int)Math.Floor(rt.SpeedCredit);
			rt.SpeedCredit -= updates;
			return Math.Max(0, Math.Min(10, updates));
		}

		/// <summary>僵尸实际行走速度倍率：仅累计显式声明 AffectsSpeed 的激活状态，与逻辑更新次数倍率完全独立。默认无此状态时返回1。</summary>
		internal static float GetZombieMovementSpeedMultiplier(Zombie theZombie)
		{
			if (theZombie == null || !sRuntime.TryGetValue(theZombie, out Runtime rt) || rt.Active.Count == 0) return 1f;
			float speed = 1f;
			ModStatusInstance[] snapshot = rt.Snapshot();
			int seenVersion = rt.Version;
			for (int i = 0; i < snapshot.Length; i++)
			{
				ModStatusInstance inst = snapshot[i];
				if (inst == null || !StillActive(rt, inst, ref seenVersion)) continue;
				ModStatusDefinition def = inst.Definition;
				if (def == null || !def.IsActive || def.NativeBacked || !def.AffectsSpeed) continue;
				float factor = ResolveStatusSpeed(def, inst, theZombie);
				if (!float.IsNaN(factor) && !float.IsInfinity(factor) && factor >= 0f)
				{
					speed *= factor;
					// 移动倍率不参与 Update 循环次数，不存在逻辑更新上限；仅防止浮点溢出。
					if (float.IsInfinity(speed)) return float.MaxValue;
					if (float.IsNaN(speed)) return 1f;
				}
				if (speed <= 0f) return 0f;
			}
			return speed;
		}

		/// <summary>由 Board 植物更新循环调用：结算植物状态（DoT/治疗/作用速率/着色），返回本帧执行 Plant.Update 的次数（0=抑制，小数速率累积，>1=加速，上限10；但生命值已 &lt;=0 时至少返回 1，以便 Update 触发死亡）。</summary>
		internal static int BeforePlantUpdate(Plant thePlant)
		{
			Runtime rt;
			if (thePlant == null || !sPlantRuntime.TryGetValue(thePlant, out rt) || rt.Active.Count == 0) return 1;
			float speed = 1f;
			SexyColor? tint = null;
			// 钩子可能在本次更新期间移除或添加状态。
			ModStatusInstance[] snapshot = rt.Snapshot();
			int seenVersion = rt.Version;
			for (int i = snapshot.Length - 1; i >= 0; i--)
			{
				ModStatusInstance inst = snapshot[i];
				if (!StillActive(rt, inst, ref seenVersion)) continue;
				ModStatusDefinition def = inst.Definition;
				if (def == null || !def.IsActive)
				{
					if (!rt.Remove(inst)) continue;
					if (def != null) InvokeStatusHook(def.OnRemoveHook, def, inst, thePlant, "OnRemove");
					ModStatusEvents.RaiseRemoved(thePlant, inst.StatusId);
					continue;
				}
				inst.RemainingTicks--;
				if ((def.DamagePerTick > 0 || def.HealPerTick > 0 || def.DamagePerTickResolver != null || def.HealPerTickResolver != null) && inst.Stacks > 0)
				{
					inst.NextTickIn--;
					if (inst.NextTickIn <= 0)
					{
						inst.NextTickIn = Math.Max(1, def.TickIntervalTicks);
						int dmgPerTick = (int)Math.Round(ResolveStatusDamage(def, inst, thePlant));
						if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
						int healPerTick = (int)Math.Round(ResolveStatusHeal(def, inst, thePlant));
						if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
						if (dmgPerTick > 0)
						{
							ModPlantDamageApi.Damage(thePlant, dmgPerTick * inst.Stacks, ModPlantDamageKind.StatusEffect, def.Id, 0U);
							if (thePlant.mDead) break;
						}
						if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
						if (healPerTick > 0 && !thePlant.mDead && !IsHealingBlocked(thePlant))
						{
							int max = Math.Max(0, thePlant.mPlantMaxHealth);
							if (thePlant.mPlantHealth < max) thePlant.mPlantHealth = Math.Min(max, thePlant.mPlantHealth + healPerTick * inst.Stacks);
						}
					}
				}
				if (!StillActive(rt, inst, ref seenVersion)) continue;
				if (inst.RemainingTicks <= 0)
				{
					if (!rt.Remove(inst)) continue;
					InvokeStatusHook(def.OnExpireHook, def, inst, thePlant, "OnExpire");
					ModStatusEvents.RaiseExpired(thePlant, inst.StatusId);
					continue;
				}
				float factor = ResolveStatusSpeed(def, inst, thePlant);
				if (!def.IsActive || !StillActive(rt, inst, ref seenVersion)) continue;
				// 植物不区分实际移动速度与逻辑更新：所有速度倍率一律作为更新/作用速率（攻击、生产、行动频率）处理，不受僵尸专用的 AffectsSpeed/AffectsLogicUpdates 开关影响。
				speed *= ResolveLogicUpdateMultiplier(def, inst, thePlant);
				if (def.HasTint && tint == null) tint = new SexyColor(def.TintR, def.TintG, def.TintB);
			}
			if (tint.HasValue)
			{
				rt.TintColor = tint.Value;
				rt.TintApplied = true;
			}
			else if (rt.TintApplied) ResetTint(thePlant, rt, true);
			int updates;
			if (rt.Active.Count == 0) updates = 1;
			else if (speed <= 0f) updates = 0;
			else
			{
				rt.SpeedCredit += speed;
				updates = (int)Math.Floor(rt.SpeedCredit);
				rt.SpeedCredit -= updates;
				updates = Math.Max(0, Math.Min(10, updates));
			}
			// Plant.Update 用 mPlantHealth <= 0 判死：抑制/无更新次数时 DoT 把生命打到 0 或负数也必须给 1 次 Update 触发 Die()。
			if (thePlant.mPlantHealth <= 0 && updates < 1) updates = 1;
			return updates;
		}

		/// <summary>植物当前活跃状态中的最强减伤比例（0..1）；无运行时零开销早退，不乘算叠减。</summary>
		internal static float GetBestDamageReduction(Plant thePlant)
		{
			Runtime rt;
			if (thePlant == null || !sPlantRuntime.TryGetValue(thePlant, out rt) || rt.Active.Count == 0) return 0f;
			float best = 0f;
			for (int i = 0; i < rt.Active.Count; i++)
			{
				ModStatusInstance inst = rt.Active[i];
				if (inst == null || inst.Definition == null || !inst.Definition.IsActive) continue;
				float r = inst.Definition.DamageReduction;
				if (r > best) best = r;
			}
			if (best < 0f) best = 0f;
			if (best > 1f) best = 1f;
			return best;
		}

		/// <summary>由 Plant.UpdateReanimColor 每帧调用：形态色 × 状态色幂等重算；到期后一次性还原形态色/白色。</summary>
		internal static bool ApplyPlantStatusTint(Plant thePlant, Reanimation theBody)
		{
			if (thePlant == null || theBody == null) return false;
			Runtime rt;
			if (!sPlantRuntime.TryGetValue(thePlant, out rt)) return false;
			if (rt.TintApplied)
			{
				SexyColor form = ModContentRegistry.GetPlantFormTintColor(thePlant);
				SexyColor status = rt.TintColor;
				int r = (int)form.mRed * (int)status.mRed / 255;
				int g = (int)form.mGreen * (int)status.mGreen / 255;
				int b = (int)form.mBlue * (int)status.mBlue / 255;
				SexyColor combined = new SexyColor(Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
				rt.TintWasApplied = true;
				if (theBody.mColorOverride != combined)
				{
					theBody.mColorOverride = combined;
					return true;
				}
				return false;
			}
			if (rt.TintWasApplied)
			{
				rt.TintWasApplied = false;
				SexyColor form = ModContentRegistry.GetPlantFormTintColor(thePlant);
				if (theBody.mColorOverride != form)
				{
					theBody.mColorOverride = form;
					return true;
				}
			}
			return false;
		}

		// ================= 存档集成（ModSavePersistence v4 的 status 块调用） =================
		/// <summary>
		/// 导出棋盘上所有植物/僵尸当前活跃且已标记持久化的状态实例。
		/// 仅保存命名空间状态 Id、剩余 tick、层数、下次周期计数；不保存 Definition 引用/内存临时对象。
		/// 只持久化 <see cref="ModStatusDefinition.PersistAcrossSave"/> 为 true 的状态；引擎内置黄油/冰冻默认持久化（局中存档保真）。
		/// </summary>
		internal static List<ModStatusSavedState> ExportBoardStatuses(Board theBoard)
		{
			List<ModStatusSavedState> result = new List<ModStatusSavedState>();
			if (theBoard == null) return result;
			if (theBoard.mPlants != null)
			{
				for (int i = 0; i < theBoard.mPlants.Count; i++)
				{
					Plant p = theBoard.mPlants[i];
					if (p == null || p.mDead) continue;
					Runtime rt;
					if (!sPlantRuntime.TryGetValue(p, out rt) || rt == null || rt.Active.Count == 0) continue;
					AppendSavedStatuses(result, p.ModSaveId, rt);
				}
			}
			if (theBoard.mZombies != null)
			{
				for (int i = 0; i < theBoard.mZombies.Count; i++)
				{
					Zombie z = theBoard.mZombies[i];
					if (z == null || z.mDead || z.IsDeadOrDying()) continue;
					Runtime rt;
					if (!sRuntime.TryGetValue(z, out rt) || rt == null || rt.Active.Count == 0) continue;
					AppendSavedStatuses(result, z.ModSaveId, rt);
				}
			}
			return result;
		}

		private static void AppendSavedStatuses(List<ModStatusSavedState> theResult, int theEntityId, Runtime theRuntime)
		{
			if (theEntityId <= 0 || theRuntime == null) return;
			for (int i = 0; i < theRuntime.Active.Count; i++)
			{
				ModStatusInstance inst = theRuntime.Active[i];
				if (inst == null || inst.Definition == null || !inst.Definition.IsActive || !inst.Definition.PersistAcrossSave || inst.Definition.NativeBacked) continue; // 原版僵尸黄油/减速/冰冻由 Board 原生存档保存计数器，不重复写入 MOD 段
				if (string.IsNullOrEmpty(inst.StatusId) || inst.RemainingTicks <= 0 || inst.Stacks <= 0) continue;
				ModStatusSavedState s = new ModStatusSavedState();
				s.EntityId = theEntityId; s.StatusId = inst.StatusId; s.RemainingTicks = inst.RemainingTicks;
				s.Stacks = Math.Min(inst.Stacks, Math.Max(1, inst.Definition.MaxStacks)); s.NextTickIn = Math.Max(0, inst.NextTickIn);
				theResult.Add(s);
			}
		}

		/// <summary>
		/// 读档还原状态：直接重建运行时实例，不触发 Applied/Expired/Removed 事件，不重复消耗/施加资源。
		/// 未注册、已停用或实体不存在的记录会记录日志后跳过；目标种类不符的记录静默跳过，空值或数值无效的记录直接忽略。单条坏记录不影响其它记录。
		/// </summary>
		internal static int ImportBoardStatuses(Board theBoard, List<ModStatusSavedState> theRecords)
		{
			if (theBoard == null || theRecords == null || theRecords.Count == 0) return 0;
			Dictionary<int, Zombie> zombies = new Dictionary<int, Zombie>();
			Dictionary<int, Plant> plants = new Dictionary<int, Plant>();
			if (theBoard.mZombies != null)
				for (int i = 0; i < theBoard.mZombies.Count; i++)
				{
					Zombie z = theBoard.mZombies[i];
					if (z != null && !z.mDead && z.ModSaveId > 0) zombies[z.ModSaveId] = z;
				}
			if (theBoard.mPlants != null)
				for (int i = 0; i < theBoard.mPlants.Count; i++)
				{
					Plant p = theBoard.mPlants[i];
					if (p != null && !p.mDead && p.ModSaveId > 0) plants[p.ModSaveId] = p;
				}
			int restored = 0;
			for (int i = 0; i < theRecords.Count; i++)
			{
				ModStatusSavedState s = theRecords[i];
				if (s == null || string.IsNullOrEmpty(s.StatusId) || s.RemainingTicks <= 0 || s.Stacks <= 0) continue;
				ModStatusDefinition def;
				if (!TryGetStatusDefinition(s.StatusId, out def) || def == null)
				{
					def = TryCreateCoreChillVariant(s.StatusId);
					if (def == null)
					{
						Console.WriteLine("[mod_status] 读档跳过未知/已停用状态: " + s.StatusId + " entityId=" + s.EntityId);
						continue;
					}
				}
				if (def.NativeBacked) continue; // 原生镜像禁止从 MOD 段伪造，以免与原版计数器重复结算
				Zombie z = null;
				Plant p = null;
				bool isPlant;
				if (zombies.TryGetValue(s.EntityId, out z)) { isPlant = false; }
				else if (plants.TryGetValue(s.EntityId, out p)) { isPlant = true; }
				else
				{
					Console.WriteLine("[mod_status] 读档跳过状态（实体不存在）: " + s.StatusId + " entityId=" + s.EntityId);
					continue;
				}
				if (!IsTargetAllowed(def.TargetEntity, isPlant)) continue;
				Runtime rt = isPlant ? sPlantRuntime.GetOrCreateValue(p) : sRuntime.GetOrCreateValue(z);
				ModStatusInstance inst = rt.Active.FirstOrDefault(x => string.Equals(x.StatusId, def.Id, StringComparison.OrdinalIgnoreCase));
				if (inst == null)
				{
					inst = new ModStatusInstance();
					rt.Add(inst);
				}
				inst.StatusId = def.Id; inst.Definition = def;
				inst.RemainingTicks = s.RemainingTicks;
				inst.Stacks = Math.Max(1, Math.Min(def.MaxStacks, s.Stacks));
				inst.NextTickIn = Math.Max(0, s.NextTickIn);
				if (def.HasTint)
				{
					SexyColor tint = new SexyColor(def.TintR, def.TintG, def.TintB);
					rt.TintColor = tint; rt.TintApplied = true;
					if (!isPlant) ApplyColor(z, tint);
				}
				restored++;
			}
			return restored;
		}
	}
}
