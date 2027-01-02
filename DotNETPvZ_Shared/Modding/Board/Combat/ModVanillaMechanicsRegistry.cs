// ============================================================================
// MOD 原版机制改造注册表（巨人砸击伤害 / 磁力菇选目标过滤）
// * 与 ModPlantStatsRegistry（植物属性）、ModPlantTransformRegistry（植物变身）同约定：
//   owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理、
//   HasAny 短路原版热路径（未注册时行为与原版完全等价）。
// * 本文件集中定义"原版机制类改造"（共 12 组，均以通用数据配置为主、默认保持原版行为）：
//   巨人砸击、磁力菇选目标、大嘴花吞噬、阳光菇成长产量、整行效果（火爆辣椒等）、黄油命中效果、
//   土豆地雷出土爆炸、胆小菇躲藏状态、植物攻击范围、三叶草增强、火炬树桩转换、原版子弹调优。
//   以下保留前两组早期说明；其余各组字段与缝见对应小节及 docs/MOD_PLANT_API.md。
// * 前两组缝：
//   ① 巨人砸击（ModGargantuarSmashRegistry）：缝在 Zombie.UpdateZombieGargantuar 的
//      PHASE_GARGANTUAR_SMASHING 分支。原版对非地刺王植物一击秒杀（SquishAllInSquare）、
//      对地刺王固定 50 伤；注册 SmashDamage 后改为"伤害结算"：巨人按 ReflectDamage 反伤、
//      植物按 SmashDamage 扣血（经 ModPlantDamageApi，掉血≤0 由 Plant.Update 原生 Die），
//      可选 TransformOnLethalSeedType 让"致命一击"不死亡而是变身。
//      地刺王原版分支（SpikeRockTakeDamage 尖刺视觉/SpikeweedAttack）仅在未注册时沿用。
//   ② 磁力菇选目标（ModMagnetTargetRegistry）：缝在 Plant.UpdateMagnetShroom 的选目标循环。
//      注册 ExcludeHelmTypeMask（HelmType 位掩码）后，佩戴被屏蔽头盔的僵尸整体不进入候选；
//      多条注册按位取并集。
// * 巨人砸击缝语义细节：
//   - SmashDamage 必填（改造的核心是"秒杀→伤害结算"）；ReflectDamage / TransformOnLethalSeedType 可选。
//   - "致命一击"判定用注册时的原始 SmashDamage 与植物当前血量比较。致命且配置了变身 → 写 mSeedType + 重置 STATE_NOTREADY（血量保持为
//     变身前的正值，倭瓜继承该血量完成碾压序列后原生死亡）；非致命 → 经伤害管道扣血。
//   - 变身复用 ModPlantTransformRegistry 的同一动作形态（写卡种 + STATE_NOTREADY），引擎下一
//     tick 起原生分派目标卡种状态机；秒杀类交互（未注册时）不受影响。
// * 磁力菇缝语义细节：
//   - 屏蔽判定在候选有效性检查之后、特殊阶段分支之前执行；被屏蔽僵尸整体跳过（磁力菇转而
//     锁定次近的可吸目标，不会"空吸"）。
//   - 位掩码 = 1 << (int)HelmType；如屏蔽橄榄球头盔用 1 << (int)HelmType.HELMTYPE_FOOTBALL。
//   - 本注册表为"过滤规则集合"（并集语义），不做同卡种单胜出仲裁；Priority 字段保留仅为与
//     其余注册表形态一致，不参与裁决。
// * 植物核心类型（Lawn.Plant / Lawn.Zombie）为 internal，外部 MOD 无法自行读写字段，故判定与
//   改造都在引擎缝内完成；MOD 只注册数据（与其余注册表同形态）。
// * 同一目标多条注册时仅胜出条目生效（字段不跨条目合并）——想覆盖同一植物的多项属性请在
//   一条注册里填全字段。
// * 典型用途：
//   - 地刺王：血量 16200（ModPlantStatsRegistry）+ 巨人砸击 SmashDamage=1800 / ReflectDamage=20
//     （16200÷1800=9 击，与原版 450÷50=9 击同节奏，血量/伤害同比放大 36 倍）。
//   - 高坚果：巨人砸击 SmashDamage=1800 / ReflectDamage=20 / TransformOnLethalSeedType=倭瓜
//     （8000÷1800≈4.4，硬吃 4 击后第 5 击致命→变身倭瓜砸下，而非被秒杀）。
//   - 磁力菇：ExcludeHelmTypeMask 屏蔽橄榄球头盔。
// ==========================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	// ============================== ① 巨人砸击 ==============================

	/// <summary>
	/// 一条巨人砸击改造注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType / SmashDamage 必填；ReflectDamage / TransformOnLethalSeedType 可选。
	/// 注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModGargantuarSmashOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（SeedType 枚举值，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>砸击对植物造成的伤害（替代原版一击秒杀）。必填、非负。</summary>
		public int? SmashDamage;
		/// <summary>每次砸击反伤巨人的血量；null 表示不反伤。非负。</summary>
		public int? ReflectDamage;
		/// <summary>反伤巨人时使用的伤害标志（默认 32U，即原版反伤标志）；设置时须 &gt;= 0。</summary>
		public int? ReflectDamageFlags;
		/// <summary>砸击植物时传给 ModPlantDamageApi 的伤害标志（默认 0U）；设置时须 &gt;= 0。</summary>
		public int? SmashDamageFlags;
		/// <summary>
		/// 致命一击的变身目标卡种：当本次砸击会把植物打到血量≤0 时，不死亡而是变身为此卡种
		/// （血量保持为变身前的正值）。null / 负值表示致命时照常死亡。
		/// </summary>
		public int? TransformOnLethalSeedType;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModGargantuarSmashRegistry
	{
		private sealed class Entry
		{
			public ModGargantuarSmashOverride Definition;
			public int SeedType;
			public int? SmashDamage;
			public int? ReflectDamage;
			public int? ReflectDamageFlags;
			public int? SmashDamageFlags;
			public int? TransformOnLethalSeedType;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 卡种 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（UpdateZombieGargantuar）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条巨人砸击改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGargantuarSmashOverride Register(ModGargantuarSmashOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Gargantuar smash override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Gargantuar smash override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Gargantuar smash override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Gargantuar smash override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (!theOverride.SmashDamage.HasValue || theOverride.SmashDamage.Value < 0)
				throw new ArgumentException("SmashDamage is required and cannot be negative", "theOverride");
			if (theOverride.ReflectDamage.HasValue && theOverride.ReflectDamage.Value < 0)
				throw new ArgumentException("ReflectDamage cannot be negative", "theOverride");
			if (theOverride.ReflectDamageFlags.HasValue && theOverride.ReflectDamageFlags.Value < 0)
				throw new ArgumentException("ReflectDamageFlags cannot be negative", "theOverride");
			if (theOverride.SmashDamageFlags.HasValue && theOverride.SmashDamageFlags.Value < 0)
				throw new ArgumentException("SmashDamageFlags cannot be negative", "theOverride");
			if (theOverride.TransformOnLethalSeedType.HasValue && theOverride.TransformOnLethalSeedType.Value < -1)
				throw new ArgumentException("TransformOnLethalSeedType cannot be below -1", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.SmashDamage = theOverride.SmashDamage;
			entry.ReflectDamage = theOverride.ReflectDamage;
			entry.ReflectDamageFlags = theOverride.ReflectDamageFlags;
			entry.SmashDamageFlags = theOverride.SmashDamageFlags;
			entry.TransformOnLethalSeedType = theOverride.TransformOnLethalSeedType;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("GargantuarSmash", "registered " + normalizedId + " (seed " + entry.SeedType + ", smashDamage " + entry.SmashDamage.Value
				+ (entry.ReflectDamage.HasValue ? ", reflect " + entry.ReflectDamage.Value : string.Empty)
				+ (entry.TransformOnLethalSeedType.HasValue && entry.TransformOnLethalSeedType.Value >= 0 ? ", transformOnLethal " + entry.TransformOnLethalSeedType.Value : string.Empty)
				+ ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 卡种→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 巨人砸击缝：处理一次砸击。返回 true 表示已按改造结算（调用方不再走原版分支）；
		/// 返回 false 表示该卡种无改造（调用方沿用原版：地刺王尖刺分支 / 其余秒杀）。
		/// </summary>
		internal static bool TryHandleGargantuarSmash(Zombie theGargantuar, Plant thePlant)
		{
			if (theGargantuar == null || thePlant == null || thePlant.mDead || thePlant.mPlantHealth <= 0) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return false;
			if (!entry.SmashDamage.HasValue) return false;
			int from = (int)thePlant.mSeedType;
			int smashDamage = entry.SmashDamage.Value;
			if (entry.ReflectDamage.HasValue)
			{
				uint reflectFlags = entry.ReflectDamageFlags.HasValue ? (uint)entry.ReflectDamageFlags.Value : 32U;
				theGargantuar.TakeDamage(entry.ReflectDamage.Value, reflectFlags);
			}
			int transformSeed = entry.TransformOnLethalSeedType.HasValue ? entry.TransformOnLethalSeedType.Value : -1;
			if (transformSeed >= 0 && thePlant.mPlantHealth - smashDamage <= 0)
			{
				// 致命一击 → 变身（血量保持为变身前的正值，目标卡种状态机下一 tick 原生接管）。
				thePlant.mSeedType = (SeedType)transformSeed;
				thePlant.mState = PlantState.STATE_NOTREADY;
				ModDiagnostics.Log("GargantuarSmash", "lethal smash transformed seed " + from + " -> " + transformSeed + " at health " + thePlant.mPlantHealth);
			}
			else
			{
				// 非致命（或未配置变身）→ 经统一伤害管道扣血；血量≤0 由 Plant.Update 原生 Die。
				uint smashFlags = entry.SmashDamageFlags.HasValue ? (uint)entry.SmashDamageFlags.Value : 0U;
				ModPlantDamageApi.Apply(thePlant, smashDamage, ModPlantDamageKind.Generic, theGargantuar, smashFlags);
			}
			return true;
		}

		/// <summary>查询某卡种的砸击改造；无改造返回 false。</summary>
		public static bool TryGetSmashDamage(int theSeedType, out int theSmashDamage)
		{
			theSmashDamage = 0;
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return false;
			if (!entry.SmashDamage.HasValue) return false;
			theSmashDamage = entry.SmashDamage.Value;
			return true;
		}

		/// <summary>查询某卡种的改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModGargantuarSmashOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGargantuarSmashOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModGargantuarSmashOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModGargantuarSmashOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModGargantuarSmashOverride> all = new List<ModGargantuarSmashOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModGargantuarSmashOverride a, ModGargantuarSmashOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("GargantuarSmash", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("GargantuarSmash", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ② 磁力菇选目标 ==============================

	/// <summary>
	/// 一条磁力菇选目标过滤规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// ExcludeHelmTypeMask 必填且须至少置一位。注册后修改定义对象的字段不会改变已生效规则。
	/// </summary>
	public sealed class ModMagnetTargetOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>
		/// 屏蔽的头盔类型位掩码：1 &lt;&lt; (int)HelmType 的按位或。佩戴被屏蔽头盔的僵尸整体
		/// 不进入磁力菇候选。必填、须 &gt; 0。
		/// </summary>
		public int ExcludeHelmTypeMask;
		/// <summary>按僵尸类型整体屏蔽（ZombieType 枚举值数组，可选）；与 ExcludeHelmTypeMask 取并集。非空数组时允许 ExcludeHelmTypeMask=0。</summary>
		public int[] ExcludeZombieTypes;
		/// <summary>优先级（保留字段，过滤规则为并集语义、不参与裁决）。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModMagnetTargetRegistry
	{
		private sealed class Entry
		{
			public ModMagnetTargetOverride Definition;
			public int ExcludeHelmTypeMask;
			public int[] ExcludeZombieTypes;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 全部活动规则的屏蔽位并集；仅在注册变化时重建（volatile 写），读路径无锁。
		private static volatile int sExcludeHelmMask;
		private static volatile int[] sExcludeZombieTypes = new int[0];
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册过滤规则；原版缝（UpdateMagnetShroom）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条磁力菇选目标过滤规则。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModMagnetTargetOverride Register(ModMagnetTargetOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Magnet target override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Magnet target override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Magnet target override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Magnet target override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ExcludeHelmTypeMask < 0) throw new ArgumentException("ExcludeHelmTypeMask cannot be negative", "theOverride");
			int[] excludeZombieTypes = null;
			if (theOverride.ExcludeZombieTypes != null)
			{
				if (theOverride.ExcludeZombieTypes.Length == 0) throw new ArgumentException("ExcludeZombieTypes cannot be empty when set", "theOverride");
				excludeZombieTypes = (int[])theOverride.ExcludeZombieTypes.Clone();
				for (int i = 0; i < excludeZombieTypes.Length; i++)
					if (excludeZombieTypes[i] < 0 || excludeZombieTypes[i] >= (int)ZombieType.NUM_ZOMBIE_TYPES)
						throw new ArgumentException("ExcludeZombieTypes contains an invalid ZombieType value", "theOverride");
			}
			if (theOverride.ExcludeHelmTypeMask == 0 && (excludeZombieTypes == null || excludeZombieTypes.Length == 0))
				throw new ArgumentException("ExcludeHelmTypeMask must be positive (1 << (int)HelmType) or ExcludeZombieTypes must be provided", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ExcludeHelmTypeMask = theOverride.ExcludeHelmTypeMask;
			entry.ExcludeZombieTypes = excludeZombieTypes;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("MagnetTarget", "registered " + normalizedId + " (excludeHelmMask 0x" + entry.ExcludeHelmTypeMask.ToString("X") + ")");
			return theOverride;
		}

		// 重建屏蔽位并集并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			int mask = 0;
			HashSet<int> zombieTypes = new HashSet<int>();
			foreach (Entry entry in sById.Values)
			{
				if (entry == null || entry.Definition == null || !entry.Definition.IsActive) continue;
				mask |= entry.ExcludeHelmTypeMask;
				if (entry.ExcludeZombieTypes != null)
					for (int i = 0; i < entry.ExcludeZombieTypes.Length; i++) zombieTypes.Add(entry.ExcludeZombieTypes[i]);
			}
			sExcludeHelmMask = mask;
			int[] types = new int[zombieTypes.Count];
			zombieTypes.CopyTo(types);
			sExcludeZombieTypes = types;
			sHasAny = sById.Count > 0;
		}

		/// <summary>
		/// 磁力菇选目标缝：该僵尸是否被任何活动规则屏蔽（佩戴被屏蔽头盔）。未注册时短路返回 false。
		/// </summary>
		internal static bool IsMagnetTargetExcluded(Zombie theZombie)
		{
			if (theZombie == null) return false;
			int[] excludedTypes = sExcludeZombieTypes;
			for (int i = 0; i < excludedTypes.Length; i++)
				if (excludedTypes[i] == (int)theZombie.mZombieType) return true;
			int mask = sExcludeHelmMask;
			if (mask == 0) return false;
			int helmType = (int)theZombie.mHelmType;
			if (helmType < 0 || helmType >= 31) return false;
			return (mask & (1 << helmType)) != 0;
		}

		/// <summary>查询某僵尸当前是否被屏蔽（含诊断用）。</summary>
		public static bool IsExcluded(int theHelmTypeValue)
		{
			int mask = sExcludeHelmMask;
			if (mask == 0) return false;
			if (theHelmTypeValue < 0 || theHelmTypeValue >= 31) return false;
			return (mask & (1 << theHelmTypeValue)) != 0;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModMagnetTargetOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModMagnetTargetOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按 Id 排序）。</summary>
		public static List<ModMagnetTargetOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModMagnetTargetOverride> all = new List<ModMagnetTargetOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModMagnetTargetOverride a, ModMagnetTargetOverride b)
				{
					return string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条规则（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("MagnetTarget", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部规则（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("MagnetTarget", "unregistered " + count + " rule(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ③ 大嘴花吞噬规则 ==============================

	/// <summary>
	/// 一条大嘴花吞噬规则改造。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType 必填；BiteInsteadOfSwallowZombieTypes / DigestionCountdown / BiteDamage 可选（至少填一项才有意义）。
	/// 注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModChomperOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（大嘴花，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>
		/// "啃咬而不吞噬"的僵尸类型集合（ZombieType 枚举值数组）：命中的僵尸不被秒杀，改为造成啃咬伤害。
		/// null 表示沿用原版集合 {巨人, 红眼巨人, 僵王}。示例：{巨人, 红眼巨人, 橄榄球(大爷)}，僵王改为可吞。
		/// </summary>
		public int[] BiteInsteadOfSwallowZombieTypes;
		/// <summary>
		/// 消化倒计时覆盖（STATE_CHOMPER_DIGESTING 的 mStateCountdown 初值）。null 表示原版 4000。
		/// 单位与引擎充能计数一致（100 ≈ 1 秒）；示例消化 25 秒 → 2500。
		/// </summary>
		public int? DigestionCountdown;
		/// <summary>"啃咬而不吞噬"时每次造成的伤害（默认 40）；须 &gt;= 0。null 沿用原版 40。</summary>
		public int? BiteDamage;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModChomperRegistry
	{
		private sealed class Entry
		{
			public ModChomperOverride Definition;
			public int SeedType;
			public int[] BiteInsteadOfSwallowZombieTypes;
			public int? DigestionCountdown;
			public int? BiteDamage;
			public int Priority;
			public long Order;
		}

		private const int VanillaDigestionCountdown = 4000;

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（UpdateChomper）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条大嘴花吞噬规则。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModChomperOverride Register(ModChomperOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Chomper override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Chomper override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Chomper override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Chomper override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.DigestionCountdown.HasValue && theOverride.DigestionCountdown.Value <= 0)
				throw new ArgumentException("DigestionCountdown must be positive when set", "theOverride");
			if (theOverride.BiteDamage.HasValue && theOverride.BiteDamage.Value < 0)
				throw new ArgumentException("BiteDamage cannot be negative", "theOverride");
			if (theOverride.BiteInsteadOfSwallowZombieTypes != null)
			{
				foreach (int zt in theOverride.BiteInsteadOfSwallowZombieTypes)
					if (zt < 0) throw new ArgumentException("BiteInsteadOfSwallowZombieTypes cannot contain negative zombie types", "theOverride");
			}
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.BiteInsteadOfSwallowZombieTypes = theOverride.BiteInsteadOfSwallowZombieTypes != null ? (int[])theOverride.BiteInsteadOfSwallowZombieTypes.Clone() : null;
			entry.DigestionCountdown = theOverride.DigestionCountdown;
			entry.BiteDamage = theOverride.BiteDamage;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("Chomper", "registered " + normalizedId + " (seed " + entry.SeedType
				+ (entry.BiteInsteadOfSwallowZombieTypes != null ? ", biteTypes " + entry.BiteInsteadOfSwallowZombieTypes.Length : string.Empty)
				+ (entry.DigestionCountdown.HasValue ? ", digestion " + entry.DigestionCountdown.Value : string.Empty)
				+ ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 大嘴花吞噬缝：取该大嘴花的"啃咬而不吞噬"僵尸类型集合。返回 true 表示存在改造且定义了集合
		/// （theTypes 为注册时的集合副本，调用方按集合判定，命中→啃咬、未命中→吞噬）；返回 false 表示
		/// 无改造或改造未定义集合（BiteInsteadOfSwallowZombieTypes=null），调用方沿用原版集合
		/// {巨人, 红眼巨人, 僵王}。这样"改造定义了集合但僵尸不在其中"不会错误回退原版。
		/// </summary>
		internal static bool TryGetBiteInsteadOfSwallowTypes(Plant theChomper, out int[] theTypes)
		{
			theTypes = null;
			if (theChomper == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)theChomper.mSeedType, out entry)) return false;
			if (entry.BiteInsteadOfSwallowZombieTypes == null) return false;
			theTypes = (int[])entry.BiteInsteadOfSwallowZombieTypes.Clone();
			return true;
		}

		/// <summary>大嘴花吞噬缝：该大嘴花的消化倒计时初值；无改造时返回原版 4000。</summary>
		internal static int GetDigestionCountdown(Plant theChomper)
		{
			if (theChomper == null) return VanillaDigestionCountdown;
			if (!sHasAny) return VanillaDigestionCountdown;
			Entry entry;
			if (!TryGetEntry((int)theChomper.mSeedType, out entry)) return VanillaDigestionCountdown;
			return entry.DigestionCountdown.HasValue ? entry.DigestionCountdown.Value : VanillaDigestionCountdown;
		}

		/// <summary>大嘴花吞噬缝：该大嘴花啃咬而不吞噬时的单次伤害；无改造/未设置时返回原版 40。</summary>
		internal static int GetBiteDamage(Plant theChomper)
		{
			if (theChomper == null || !sHasAny) return 40;
			Entry entry;
			if (!TryGetEntry((int)theChomper.mSeedType, out entry)) return 40;
			return entry.BiteDamage.HasValue ? entry.BiteDamage.Value : 40;
		}

		/// <summary>查询某卡种的吞噬规则定义（胜出条目）；无改造返回 null。</summary>
		public static ModChomperOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModChomperOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModChomperOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModChomperOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModChomperOverride> all = new List<ModChomperOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModChomperOverride a, ModChomperOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("Chomper", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("Chomper", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ④ 阳光菇成长与产量 ==============================

	/// <summary>
	/// 一条阳光菇成长/产量改造规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType 必填；GrowthCountdown / SmallSunCoinType / BigSunCoinType 可选（至少填一项才有意义）。
	/// 注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModSunShroomOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（阳光菇，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>
		/// 成长倒计时覆盖（STATE_SUNSHROOM_SMALL 的 mStateCountdown 初值）。null 表示原版 12000（120 秒）。
		/// 单位与引擎充能计数一致（100 ≈ 1 秒）；示例成长 90 秒 → 9000。设置时须 > 0。
		/// </summary>
		public int? GrowthCountdown;
		/// <summary>
		/// 幼苗期（STATE_SUNSHROOM_SMALL）阳光币种覆盖（CoinType 枚举值）。null 表示原版 COIN_SMALLSUN（15）。
		/// 示例幼苗产 25 → COIN_SUN。
		/// </summary>
		public int? SmallSunCoinType;
		/// <summary>
		/// 成熟期（STATE_SUNSHROOM_BIG）阳光币种覆盖（CoinType 枚举值）。null 表示原版 COIN_SUN（25）。
		/// 示例成熟产 50 → COIN_LARGESUN。
		/// </summary>
		public int? BigSunCoinType;
		/// <summary>幼苗期每次产出的阳光币数量（默认 1）；须 &gt; 0。</summary>
		public int? SmallSunDropCount;
		/// <summary>成熟期每次产出的阳光币数量（默认 1）；须 &gt; 0。</summary>
		public int? BigSunDropCount;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModSunShroomRegistry
	{
		private sealed class Entry
		{
			public ModSunShroomOverride Definition;
			public int SeedType;
			public int? GrowthCountdown;
			public int? SmallSunCoinType;
			public int? BigSunCoinType;
			public int? SmallSunDropCount;
			public int? BigSunDropCount;
			public int Priority;
			public long Order;
		}

		private const int VanillaGrowthCountdown = 12000;

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（UpdateSunShroom 成长 / UpdateProductionPlant 产量）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条阳光菇改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSunShroomOverride Register(ModSunShroomOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Sun shroom override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Sun shroom override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Sun shroom override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Sun shroom override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.GrowthCountdown.HasValue && theOverride.GrowthCountdown.Value <= 0)
				throw new ArgumentException("GrowthCountdown must be positive when set", "theOverride");
			if (theOverride.SmallSunCoinType.HasValue && (theOverride.SmallSunCoinType.Value < 0 || theOverride.SmallSunCoinType.Value >= Enum.GetValues(typeof(CoinType)).Length))
				throw new ArgumentException("SmallSunCoinType is not a valid CoinType value", "theOverride");
			if (theOverride.BigSunCoinType.HasValue && (theOverride.BigSunCoinType.Value < 0 || theOverride.BigSunCoinType.Value >= Enum.GetValues(typeof(CoinType)).Length))
				throw new ArgumentException("BigSunCoinType is not a valid CoinType value", "theOverride");
			if (theOverride.SmallSunDropCount.HasValue && theOverride.SmallSunDropCount.Value <= 0)
				throw new ArgumentException("SmallSunDropCount must be positive when set", "theOverride");
			if (theOverride.BigSunDropCount.HasValue && theOverride.BigSunDropCount.Value <= 0)
				throw new ArgumentException("BigSunDropCount must be positive when set", "theOverride");
			if (!theOverride.GrowthCountdown.HasValue && !theOverride.SmallSunCoinType.HasValue && !theOverride.BigSunCoinType.HasValue)
				throw new ArgumentException("At least one of GrowthCountdown / SmallSunCoinType / BigSunCoinType must be provided", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.GrowthCountdown = theOverride.GrowthCountdown;
			entry.SmallSunCoinType = theOverride.SmallSunCoinType;
			entry.BigSunCoinType = theOverride.BigSunCoinType;
			entry.SmallSunDropCount = theOverride.SmallSunDropCount;
			entry.BigSunDropCount = theOverride.BigSunDropCount;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("SunShroom", "registered " + normalizedId + " (seed " + entry.SeedType
				+ (entry.GrowthCountdown.HasValue ? ", growth " + entry.GrowthCountdown.Value : string.Empty)
				+ (entry.SmallSunCoinType.HasValue ? ", smallCoin " + entry.SmallSunCoinType.Value : string.Empty)
				+ (entry.BigSunCoinType.HasValue ? ", bigCoin " + entry.BigSunCoinType.Value : string.Empty)
				+ ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 阳光菇成长缝：该阳光菇的成长倒计时初值。无改造时返回原版 12000；有改造但未设 GrowthCountdown
		/// 时也返回原版 12000（只覆盖产量时成长时间不变）。
		/// </summary>
		internal static int GetGrowthCountdown(Plant theSunShroom)
		{
			if (theSunShroom == null) return VanillaGrowthCountdown;
			if (!sHasAny) return VanillaGrowthCountdown;
			Entry entry;
			if (!TryGetEntry((int)theSunShroom.mSeedType, out entry)) return VanillaGrowthCountdown;
			return entry.GrowthCountdown.HasValue ? entry.GrowthCountdown.Value : VanillaGrowthCountdown;
		}

		/// <summary>
		/// 阳光菇产量缝：按当前状态（幼苗/成熟）取阳光币种覆盖。返回 true 表示该状态设置了币种覆盖
		/// （theCoin 为覆盖币种，调用方直接使用）；返回 false 表示无改造或该状态未设覆盖（调用方沿用原版
		/// 幼苗 COIN_SMALLSUN / 成熟 COIN_SUN）。
		/// </summary>
		internal static bool TryGetProductionCoin(Plant theSunShroom, out CoinType theCoin)
		{
			theCoin = CoinType.COIN_SUN;
			if (theSunShroom == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)theSunShroom.mSeedType, out entry)) return false;
			bool isSmall = theSunShroom.mState == PlantState.STATE_SUNSHROOM_SMALL;
			int? coinValue = isSmall ? entry.SmallSunCoinType : entry.BigSunCoinType;
			if (!coinValue.HasValue) return false;
			theCoin = (CoinType)coinValue.Value;
			return true;
		}

		/// <summary>阳光菇生产缝：本次产出的阳光币数量（幼苗/成熟分别配置，默认 1）。</summary>
		internal static int GetProductionDropCount(Plant theSunShroom)
		{
			if (theSunShroom == null || !sHasAny) return 1;
			Entry entry;
			if (!TryGetEntry((int)theSunShroom.mSeedType, out entry)) return 1;
			bool isSmall = theSunShroom.mState == PlantState.STATE_SUNSHROOM_SMALL;
			int? count = isSmall ? entry.SmallSunDropCount : entry.BigSunDropCount;
			return count.HasValue && count.Value > 0 ? count.Value : 1;
		}

		/// <summary>查询某卡种的阳光菇改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModSunShroomOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSunShroomOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModSunShroomOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModSunShroomOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModSunShroomOverride> all = new List<ModSunShroomOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModSunShroomOverride a, ModSunShroomOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("SunShroom", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("SunShroom", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑤ 整行效果改造（火爆辣椒等） ==============================

	/// <summary>
	/// 一条整行效果改造规则（用于火爆辣椒及自定义卡种）。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType / Damage 必填；其余字段可选，默认值保持原版火爆辣椒的当前行/灰烬旗标/清梯子语义。
	/// 注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModJalapenoOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（火爆辣椒，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>
		/// 对本行僵尸造成的伤害（替代原版"低于 1800 血即死、否则扣 1800"的灰烬即死）。必填、非负。
	/// 默认沿用原版火爆辣椒的灰烬伤害通道（TakeDamage 18U 标志）；配合 RowRange / DamageFlags / 附加状态可构造任意整行效果。
		/// </summary>
		public int Damage;
		/// <summary>
		/// 幸存者冰冻时长（tick，100 ≈ 1 秒）：造成上述伤害后仍存活的僵尸被冰冻该时长（复用原版僵尸冰冻镜像状态）。
		/// null 或 &lt;= 0 表示不冰冻。示例冰冻 7 秒 → 700。设置时须 &gt; 0。
		/// </summary>
		public int? FreezeTicks;
		/// <summary>效果波及的行范围（0=仅当前行，1=上下各一行，以此类推）；默认 0。负值拒绝。</summary>
		public int RowRange;
		/// <summary>覆盖伤害标志（位掩码，如 18U=灰烬伤害+溅射标记）；null 表示沿用防具优先归一后的灰烬标志。设置时须 &gt;= 0。</summary>
		public int? DamageFlags;
		/// <summary>冻结状态 Id（已注册状态）；为空/未设置时沿用内核僵尸冰冻状态 ModStatusRegistry.ZombieFreezeStatusId。</summary>
		public string FreezeStatusId = string.Empty;
		/// <summary>伤害后对幸存者施加的纯减速 tick（100≈1秒；走 ApplyChill，不附带定身）；null/&lt;=0 不施加。</summary>
		public int? SlowTicks;
		/// <summary>伤害后对幸存者施加的任意已注册僵尸状态 Id；空 = 不施加。</summary>
		public string StatusEffectId = string.Empty;
		/// <summary>StatusEffectId 的持续 tick；null 使用状态定义默认时长，设置时须 &gt; 0。</summary>
		public int? StatusDurationTicks;
		/// <summary>造成伤害前是否先清除目标已有寒冷/冰封效果（原版火爆辣椒路径默认清除）；默认 false（不改动既有状态）。</summary>
		public bool ClearColdEffects;
		/// <summary>是否顺手销毁效果行上的梯子（原版火爆辣椒行为）；默认 true。</summary>
		public bool DestroyLadders = true;
		/// <summary>是否同时影响同行（按 RowRange）倒戈到僵尸阵营的魅惑植物（原版行为）；默认 true。</summary>
		public bool AffectHostilePlants = true;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	/// <summary>整行效果改造的快照配置（引擎缝读取；由 ModJalapenoRegistry.TryGetConfig(Plant, out ModJalapenoConfig) 返回）。</summary>
	internal sealed class ModJalapenoConfig
	{
		public int Damage;
		public int FreezeTicks;
		public int RowRange;
		public bool HasDamageFlags;
		public int DamageFlags;
		public string FreezeStatusId = string.Empty;
		public int SlowTicks;
		public string StatusEffectId = string.Empty;
		public int? StatusDurationTicks;
		public bool ClearColdEffects;
		public bool DestroyLadders;
		public bool AffectHostilePlants;
	}

	public static class ModJalapenoRegistry
	{
		private sealed class Entry
		{
			public ModJalapenoOverride Definition;
			public int SeedType;
			public int Damage;
			public int? FreezeTicks;
			public int RowRange;
			public int? DamageFlags;
			public string FreezeStatusId;
			public int? SlowTicks;
			public string StatusEffectId;
			public int? StatusDurationTicks;
			public bool ClearColdEffects;
			public bool DestroyLadders;
			public bool AffectHostilePlants;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（Plant.BurnRow）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条火爆辣椒改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModJalapenoOverride Register(ModJalapenoOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Jalapeno override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Jalapeno override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Jalapeno override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Jalapeno override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.Damage < 0) throw new ArgumentException("Damage cannot be negative", "theOverride");
			if (theOverride.FreezeTicks.HasValue && theOverride.FreezeTicks.Value <= 0)
				throw new ArgumentException("FreezeTicks must be positive when set", "theOverride");
			if (theOverride.RowRange < 0) throw new ArgumentException("RowRange cannot be negative", "theOverride");
			if (theOverride.DamageFlags.HasValue && theOverride.DamageFlags.Value < 0)
				throw new ArgumentException("DamageFlags cannot be negative", "theOverride");
			if (theOverride.SlowTicks.HasValue && theOverride.SlowTicks.Value <= 0)
				throw new ArgumentException("SlowTicks must be positive when set", "theOverride");
			if (theOverride.StatusDurationTicks.HasValue && theOverride.StatusDurationTicks.Value <= 0)
				throw new ArgumentException("StatusDurationTicks must be positive when set", "theOverride");
			if (!string.IsNullOrWhiteSpace(theOverride.FreezeStatusId))
			{
				if (!ModStatusRegistry.TryGetStatusDefinition(theOverride.FreezeStatusId.Trim(), out _))
					throw new ArgumentException("FreezeStatusId must reference a registered status", "theOverride");
			}
			if (!string.IsNullOrWhiteSpace(theOverride.StatusEffectId))
			{
				if (!ModStatusRegistry.TryGetStatusDefinition(theOverride.StatusEffectId.Trim(), out _))
					throw new ArgumentException("StatusEffectId must reference a registered status", "theOverride");
			}
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.Damage = theOverride.Damage;
			entry.FreezeTicks = theOverride.FreezeTicks;
			entry.RowRange = theOverride.RowRange;
			entry.DamageFlags = theOverride.DamageFlags;
			entry.FreezeStatusId = string.IsNullOrWhiteSpace(theOverride.FreezeStatusId) ? string.Empty : theOverride.FreezeStatusId.Trim();
			entry.SlowTicks = theOverride.SlowTicks;
			entry.StatusEffectId = string.IsNullOrWhiteSpace(theOverride.StatusEffectId) ? string.Empty : theOverride.StatusEffectId.Trim();
			entry.StatusDurationTicks = theOverride.StatusDurationTicks;
			entry.ClearColdEffects = theOverride.ClearColdEffects;
			entry.DestroyLadders = theOverride.DestroyLadders;
			entry.AffectHostilePlants = theOverride.AffectHostilePlants;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("Jalapeno", "registered " + normalizedId + " (seed " + entry.SeedType
				+ ", damage " + entry.Damage
				+ (entry.FreezeTicks.HasValue ? ", freeze " + entry.FreezeTicks.Value : string.Empty)
				+ ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>整行效果缝：取该植物的完整快照配置；返回 false 表示无改造（调用方沿用原版灰烬即死）。</summary>
		internal static bool TryGetConfig(Plant theJalapeno, out ModJalapenoConfig theConfig)
		{
			theConfig = null;
			if (theJalapeno == null || !sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)theJalapeno.mSeedType, out entry)) return false;
			theConfig = new ModJalapenoConfig
			{
				Damage = entry.Damage,
				FreezeTicks = entry.FreezeTicks.HasValue ? entry.FreezeTicks.Value : 0,
				RowRange = entry.RowRange,
				HasDamageFlags = entry.DamageFlags.HasValue,
				DamageFlags = entry.DamageFlags.HasValue ? entry.DamageFlags.Value : 0,
				FreezeStatusId = entry.FreezeStatusId ?? string.Empty,
				SlowTicks = entry.SlowTicks.HasValue ? entry.SlowTicks.Value : 0,
				StatusEffectId = entry.StatusEffectId ?? string.Empty,
				StatusDurationTicks = entry.StatusDurationTicks,
				ClearColdEffects = entry.ClearColdEffects,
				DestroyLadders = entry.DestroyLadders,
				AffectHostilePlants = entry.AffectHostilePlants
			};
			return true;
		}

		/// <summary>
		/// 兼容查询：取该植物的伤害与冰冻时长（0 表示不冰冻）。完整配置请使用 TryGetConfig(Plant, out ModJalapenoConfig)。
		/// </summary>
		internal static bool TryGetConfig(Plant theJalapeno, out int theDamage, out int theFreezeTicks)
		{
			theDamage = 0;
			theFreezeTicks = 0;
			if (theJalapeno == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)theJalapeno.mSeedType, out entry)) return false;
			theDamage = entry.Damage;
			theFreezeTicks = entry.FreezeTicks.HasValue ? entry.FreezeTicks.Value : 0;
			return true;
		}

		/// <summary>查询某卡种的火爆辣椒改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModJalapenoOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModJalapenoOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModJalapenoOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModJalapenoOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModJalapenoOverride> all = new List<ModJalapenoOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModJalapenoOverride a, ModJalapenoOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("Jalapeno", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("Jalapeno", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑤b 黄油命中效果改造（玉米投手等） ==============================

	/// <summary>
	/// 一条黄油命中效果改造规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// FreezeTicks 必填（&gt; 0）；冻结状态、减速与追加状态可选。注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// 黄油投射物（PROJECTILE_BUTTER）全局唯一由玉米投手产生，故本改造为全局配置（不区分卡种）。
	/// </summary>
	public sealed class ModKernelPultOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>
		/// 黄油命中后僵尸被冰冻的时长（tick，100 ≈ 1 秒）：替代原版黄油眩晕（mButteredCounter=400）。
		/// 复用原版僵尸冰冻镜像状态（pvz:core.zombie_freeze：命中时设冰冻定身 mIceTrapCounter 并附带减速 mChilledCounter），
		/// 即“冰冻并减速”。必填、须 &gt; 0。占位 400（与原版黄油眩晕时长一致，精确时长待校准）。
		/// </summary>
		public int FreezeTicks;
		/// <summary>冻结状态 Id（已注册状态）；为空/未设置时沿用核心冰冻状态 ModStatusRegistry.ZombieFreezeStatusId。</summary>
		public string FreezeStatusId = string.Empty;
		/// <summary>冻结后附加的纯减速 tick（100≈1秒；走 ApplyChill，不附带定身）；null/&lt;=0 不施加。</summary>
		public int? SlowTicks;
		/// <summary>命中后附加的任意已注册僵尸状态 Id；空 = 不施加。</summary>
		public string StatusEffectId = string.Empty;
		/// <summary>StatusEffectId 的持续 tick；null 使用状态定义默认时长，设置时须 &gt; 0。</summary>
		public int? StatusDurationTicks;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	/// <summary>黄油命中效果改造的快照配置（引擎缝读取；由 ModKernelPultRegistry.TryGetConfig(out ModKernelPultConfig) 返回）。</summary>
	public sealed class ModKernelPultConfig
	{
		public int FreezeTicks;
		public string FreezeStatusId = string.Empty;
		public int SlowTicks;
		public string StatusEffectId = string.Empty;
		public int? StatusDurationTicks;
	}

	public static class ModKernelPultRegistry
	{
		private sealed class Entry
		{
			public ModKernelPultOverride Definition;
			public int FreezeTicks;
			public string FreezeStatusId;
			public int? SlowTicks;
			public string StatusEffectId;
			public int? StatusDurationTicks;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Entry sEffective;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（Projectile 黄油命中）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条黄油命中效果改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModKernelPultOverride Register(ModKernelPultOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("KernelPult override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("KernelPult override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("KernelPult override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("KernelPult override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.FreezeTicks <= 0) throw new ArgumentException("FreezeTicks must be positive", "theOverride");
			if (theOverride.SlowTicks.HasValue && theOverride.SlowTicks.Value <= 0)
				throw new ArgumentException("SlowTicks must be positive when set", "theOverride");
			if (theOverride.StatusDurationTicks.HasValue && theOverride.StatusDurationTicks.Value <= 0)
				throw new ArgumentException("StatusDurationTicks must be positive when set", "theOverride");
			if (!string.IsNullOrWhiteSpace(theOverride.FreezeStatusId))
			{
				if (!ModStatusRegistry.TryGetStatusDefinition(theOverride.FreezeStatusId.Trim(), out _))
					throw new ArgumentException("FreezeStatusId must reference a registered status", "theOverride");
			}
			if (!string.IsNullOrWhiteSpace(theOverride.StatusEffectId))
			{
				if (!ModStatusRegistry.TryGetStatusDefinition(theOverride.StatusEffectId.Trim(), out _))
					throw new ArgumentException("StatusEffectId must reference a registered status", "theOverride");
			}
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.FreezeTicks = theOverride.FreezeTicks;
			entry.FreezeStatusId = string.IsNullOrWhiteSpace(theOverride.FreezeStatusId) ? string.Empty : theOverride.FreezeStatusId.Trim();
			entry.SlowTicks = theOverride.SlowTicks;
			entry.StatusEffectId = string.IsNullOrWhiteSpace(theOverride.StatusEffectId) ? string.Empty : theOverride.StatusEffectId.Trim();
			entry.StatusDurationTicks = theOverride.StatusDurationTicks;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("KernelPult", "registered " + normalizedId + " (freeze " + entry.FreezeTicks + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			sEffective = null;
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				sEffective = entry;
				break;
			}
			sHasAny = sEffective != null;
		}

		/// <summary>
		/// 玉米投手黄油缝：取全局冰冻配置。返回 true 表示注册了改造（theFreezeTicks 为冰冻时长），调用方按此结算；
		/// 返回 false 表示无改造（调用方沿用原版黄油眩晕）。
		/// </summary>
		internal static bool TryGetFreezeTicks(out int theFreezeTicks)
		{
			theFreezeTicks = 0;
			if (!sHasAny) return false;
			Entry entry = sEffective;
			if (entry == null) return false;
			theFreezeTicks = entry.FreezeTicks;
			return true;
		}

		/// <summary>黄油命中缝：取完整快照配置；返回 false 表示无改造（调用方沿用原版黄油眩晕）。</summary>
		public static bool TryGetConfig(out ModKernelPultConfig theConfig)
		{
			theConfig = null;
			if (!sHasAny) return false;
			Entry entry = sEffective;
			if (entry == null) return false;
			theConfig = new ModKernelPultConfig
			{
				FreezeTicks = entry.FreezeTicks,
				FreezeStatusId = entry.FreezeStatusId ?? string.Empty,
				SlowTicks = entry.SlowTicks.HasValue ? entry.SlowTicks.Value : 0,
				StatusEffectId = entry.StatusEffectId ?? string.Empty,
				StatusDurationTicks = entry.StatusDurationTicks
			};
			return true;
		}

		/// <summary>查询生效的黄油命中效果改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModKernelPultOverride GetEffectiveOverride()
		{
			Entry entry = sEffective;
			return entry != null ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModKernelPultOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModKernelPultOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按 Id 排序）。</summary>
		public static List<ModKernelPultOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModKernelPultOverride> all = new List<ModKernelPultOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModKernelPultOverride a, ModKernelPultOverride b)
				{
					return string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("KernelPult", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("KernelPult", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑥ 土豆地雷出土与爆炸改造 ==============================

	/// <summary>
	/// 一条土豆地雷改造规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType 必填；EmergeCountdown / ExplosionRadius / ExplosionRowRange / ExplosionDamage / ExplosionDamageFlags / DestroyLadders 可选。
	/// 注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModPotatoMineOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（土豆地雷，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>
		/// 出土（arming）倒计时初值（tick，100 ≈ 1 秒）：STATE_NOTREADY 期间 mStateCountdown 的初值，归零后钻出地面进入待击状态。
		/// null 表示原版 1500（15 秒）。示例出土 10 秒 → 1000。设置时须 &gt; 0。
		/// </summary>
		public int? EmergeCountdown;
		/// <summary>
		/// 爆炸半径（像素）：取代原版 KillAllZombiesInRadius 的 60，以土豆地雷自身为中心、该半径的圆内僵尸受伤害。
		/// null 表示原版 60。示例与樱桃炸弹相同 → 115（约 1.5 格）。设置时须 &gt; 0。
		/// </summary>
		public int? ExplosionRadius;
		/// <summary>
		/// 爆炸行范围：爆炸波及的上下行数（0 = 仅本行）。null 表示原版 0。示例与樱桃炸弹相同 → 1（波及相邻行）。设置时须 &gt;= 0。
		/// </summary>
		public int? ExplosionRowRange;
		/// <summary>爆炸伤害（默认 1800）；须 &gt;= 0。null 沿用原版 1800。与 ExplosionDamageFlags 一起可替代灰烬即死语义。</summary>
		public int? ExplosionDamage;
		/// <summary>爆炸伤害标志（位掩码，如 18=原版灰烬+溅射标记）；null 沿用防具优先归一后的灰烬标志。设置时须 &gt;= 0。</summary>
		public int? ExplosionDamageFlags;
		/// <summary>爆炸是否销毁范围内的梯子（原版 KillAllZombiesInRadius 行为）；默认 true。</summary>
		public bool DestroyLadders = true;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModPotatoMineRegistry
	{
		private sealed class Entry
		{
			public ModPotatoMineOverride Definition;
			public int SeedType;
			public int? EmergeCountdown;
			public int? ExplosionRadius;
			public int? ExplosionRowRange;
			public int? ExplosionDamage;
			public int? ExplosionDamageFlags;
			public bool DestroyLadders;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（Plant 初始化出土倒计时 / DoSpecial 爆炸）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条土豆地雷改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPotatoMineOverride Register(ModPotatoMineOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Potato mine override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Potato mine override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Potato mine override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Potato mine override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.EmergeCountdown.HasValue && theOverride.EmergeCountdown.Value <= 0)
				throw new ArgumentException("EmergeCountdown must be positive when set", "theOverride");
			if (theOverride.ExplosionRadius.HasValue && theOverride.ExplosionRadius.Value <= 0)
				throw new ArgumentException("ExplosionRadius must be positive when set", "theOverride");
			if (theOverride.ExplosionRowRange.HasValue && theOverride.ExplosionRowRange.Value < 0)
				throw new ArgumentException("ExplosionRowRange cannot be negative", "theOverride");
			if (theOverride.ExplosionDamage.HasValue && theOverride.ExplosionDamage.Value < 0)
				throw new ArgumentException("ExplosionDamage cannot be negative", "theOverride");
			if (theOverride.ExplosionDamageFlags.HasValue && theOverride.ExplosionDamageFlags.Value < 0)
				throw new ArgumentException("ExplosionDamageFlags cannot be negative", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.EmergeCountdown = theOverride.EmergeCountdown;
			entry.ExplosionRadius = theOverride.ExplosionRadius;
			entry.ExplosionRowRange = theOverride.ExplosionRowRange;
			entry.ExplosionDamage = theOverride.ExplosionDamage;
			entry.ExplosionDamageFlags = theOverride.ExplosionDamageFlags;
			entry.DestroyLadders = theOverride.DestroyLadders;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PotatoMine", "registered " + normalizedId + " (seed " + entry.SeedType
				+ (entry.EmergeCountdown.HasValue ? ", emerge " + entry.EmergeCountdown.Value : string.Empty)
				+ (entry.ExplosionRadius.HasValue ? ", radius " + entry.ExplosionRadius.Value : string.Empty)
				+ (entry.ExplosionRowRange.HasValue ? ", rowRange " + entry.ExplosionRowRange.Value : string.Empty)
				+ ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 土豆地雷缝（出土）：取该植物的出土倒计时。返回 true 表示注册了改造（theCountdown 为生效出土倒计时，
		/// 未设 EmergeCountdown 时为原版 1500），调用方以此初始化 mStateCountdown；返回 false 表示无改造（原版 1500）。
		/// </summary>
		internal static bool TryGetEmergeCountdown(Plant thePotato, out int theCountdown)
		{
			theCountdown = 1500;
			if (thePotato == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)thePotato.mSeedType, out entry)) return false;
			if (entry.EmergeCountdown.HasValue) theCountdown = entry.EmergeCountdown.Value;
			return true;
		}

		/// <summary>
		/// 土豆地雷缝（爆炸）：取该植物的爆炸半径与行范围。返回 true 表示注册了改造（theRadius / theRowRange 为生效值，
		/// 未设对应字段时为原版 60 / 0），调用方以此调用 KillAllZombiesInRadius；返回 false 表示无改造（原版 60 / 0）。
		/// </summary>
		internal static bool TryGetExplosionConfig(Plant thePotato, out int theRadius, out int theRowRange)
		{
			int damage, damageFlags;
			bool destroyLadders;
			return TryGetExplosionConfig(thePotato, out theRadius, out theRowRange, out damage, out damageFlags, out destroyLadders);
		}

		/// <summary>
		/// 土豆地雷缝（爆炸完整配置）：半径/行范围/伤害/伤害标志/是否清梯子。
		/// 未设字段回退原版：半径 60、行范围 0、伤害 1800、标志 -1（调用方以防具优先归一灰烬标志）、清梯子 true。
		/// </summary>
		internal static bool TryGetExplosionConfig(Plant thePotato, out int theRadius, out int theRowRange, out int theDamage, out int theDamageFlags, out bool theDestroyLadders)
		{
			theRadius = 60;
			theRowRange = 0;
			theDamage = 1800;
			theDamageFlags = -1;
			theDestroyLadders = true;
			if (thePotato == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)thePotato.mSeedType, out entry)) return false;
			if (entry.ExplosionRadius.HasValue) theRadius = entry.ExplosionRadius.Value;
			if (entry.ExplosionRowRange.HasValue) theRowRange = entry.ExplosionRowRange.Value;
			if (entry.ExplosionDamage.HasValue) theDamage = entry.ExplosionDamage.Value;
			if (entry.ExplosionDamageFlags.HasValue) theDamageFlags = entry.ExplosionDamageFlags.Value;
			theDestroyLadders = entry.DestroyLadders;
			return true;
		}

		/// <summary>查询某卡种的土豆地雷改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModPotatoMineOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPotatoMineOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModPotatoMineOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModPotatoMineOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModPotatoMineOverride> all = new List<ModPotatoMineOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModPotatoMineOverride a, ModPotatoMineOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PotatoMine", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("PotatoMine", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑦ 胆小菇躲藏状态改造 ==============================

	/// <summary>
	/// 一条胆小菇躲藏状态改造规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType / HideStatusId 必填。注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModScaredyShroomOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（胆小菇，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>
		/// 躲藏期间施加给该植物的状态 Id（须已注册且携带 ModStatusDefinition.IgnoredByZombieTargeting = true）。
		/// 胆小菇进入躲藏状态（lowering / scared / raising）时引擎对它施加此状态，回到 ready 时移除，
		/// 从而使僵尸索敌无视躲藏中的胆小菇（不啃食、不碾压，径直走过）。必填、非空。
		/// </summary>
		public string HideStatusId = string.Empty;
		/// <summary>躲藏状态施加时长（tick，100≈1秒）；null 沿用默认 HideStatusDurationTicks（离开躲藏时由状态机主动移除）。设置时须 &gt; 0。</summary>
		public int? HideStatusDurationTicks;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModScaredyShroomRegistry
	{
		private sealed class Entry
		{
			public ModScaredyShroomOverride Definition;
			public int SeedType;
			public string HideStatusId;
			public int? HideStatusDurationTicks;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>躲藏状态的引擎施加时长（tick）：胆小菇躲藏期间持续有效、离开躲藏即由状态机移除，故取大额定值覆盖任意躲藏时长。</summary>
		public const int HideStatusDurationTicks = 1000000;

		/// <summary>是否存在任何已注册改造；胆小菇躲藏缝（Plant.UpdateScaredyShroom）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条胆小菇改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModScaredyShroomOverride Register(ModScaredyShroomOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Scaredy shroom override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Scaredy shroom override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Scaredy shroom override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Scaredy shroom override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (string.IsNullOrEmpty((theOverride.HideStatusId ?? string.Empty).Trim()))
				throw new ArgumentException("HideStatusId is required", "theOverride");
			string hideStatusId = theOverride.HideStatusId.Trim();
			ModStatusDefinition hideStatus = ModStatusRegistry.GetStatusDefinition(hideStatusId);
			if (hideStatus == null)
				throw new ArgumentException("HideStatusId must reference a registered status", "theOverride");
			if (hideStatus.TargetEntity != ModStatusTarget.Plant && hideStatus.TargetEntity != ModStatusTarget.Both)
				throw new ArgumentException("HideStatusId must target plants", "theOverride");
			if (!hideStatus.IgnoredByZombieTargeting)
				throw new ArgumentException("HideStatusId must set IgnoredByZombieTargeting=true", "theOverride");
			if (theOverride.HideStatusDurationTicks.HasValue && theOverride.HideStatusDurationTicks.Value <= 0)
				throw new ArgumentException("HideStatusDurationTicks must be positive when set", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.HideStatusId = hideStatusId;
			entry.HideStatusDurationTicks = theOverride.HideStatusDurationTicks;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ScaredyShroom", "registered " + normalizedId + " (seed " + entry.SeedType
				+ ", hideStatus " + entry.HideStatusId + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 胆小菇躲藏缝：取该植物躲藏期间应施加的状态 Id。返回 true 表示注册了改造（theStatusId 为生效状态 Id），
		/// 调用方在进入躲藏时施加、离开躲藏时移除；返回 false 表示无改造（原版：躲藏仍会被啃食）。
		/// </summary>
		internal static bool TryGetHideStatusId(Plant theShroom, out string theStatusId)
		{
			theStatusId = null;
			if (theShroom == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)theShroom.mSeedType, out entry)) return false;
			if (string.IsNullOrEmpty(entry.HideStatusId)) return false;
			theStatusId = entry.HideStatusId;
			return true;
		}

		/// <summary>胆小菇躲藏缝：取该植物躲藏状态的施加时长；无改造/未设置时返回默认 HideStatusDurationTicks。</summary>
		internal static int GetHideStatusDuration(Plant theShroom)
		{
			if (theShroom == null || !sHasAny) return HideStatusDurationTicks;
			Entry entry;
			if (!TryGetEntry((int)theShroom.mSeedType, out entry)) return HideStatusDurationTicks;
			return entry.HideStatusDurationTicks.HasValue ? entry.HideStatusDurationTicks.Value : HideStatusDurationTicks;
		}

		/// <summary>给定植物状态是否属于胆小菇躲藏状态（lowering / scared / raising）。</summary>
		internal static bool IsHidingState(PlantState theState)
		{
			return theState == PlantState.STATE_SCAREDYSHROOM_LOWERING
				|| theState == PlantState.STATE_SCAREDYSHROOM_SCARED
				|| theState == PlantState.STATE_SCAREDYSHROOM_RAISING;
		}

		/// <summary>查询某卡种的胆小菇改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModScaredyShroomOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModScaredyShroomOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModScaredyShroomOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModScaredyShroomOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModScaredyShroomOverride> all = new List<ModScaredyShroomOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModScaredyShroomOverride a, ModScaredyShroomOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ScaredyShroom", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("ScaredyShroom", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑧ 植物攻击范围改造 ==============================

	/// <summary>
	/// 一条植物攻击范围改造规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType 必填；ForwardWidth 可选。注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModPlantAttackRangeOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标植物卡种（含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>
		/// 前方攻击宽度（像素）：覆盖 GetPlantAttackRect 返回矩形的宽度（保留原版 mX / mY / mHeight），
		/// 即前方（僵尸来袭方向）的索敌距离。null 表示原版宽度。1 格 = 80 像素。
		/// 示例大嘴花"前方2.5格" → 200。设置时须 &gt; 0。
		/// </summary>
		public int? ForwardWidth;
		/// <summary>相对原版攻击矩形的 X 偏移（像素，可负）；默认 0。</summary>
		public int? XOffset;
		/// <summary>相对原版攻击矩形的 Y 偏移（像素，可负）；默认 0。</summary>
		public int? YOffset;
		/// <summary>攻击矩形宽度（像素，覆盖原版宽度；与 ForwardWidth 二选一，Width 优先）；null 保持原版宽度。设置时须 &gt; 0。</summary>
		public int? Width;
		/// <summary>攻击矩形高度（像素，覆盖原版高度）；null 保持原版高度。设置时须 &gt; 0。</summary>
		public int? Height;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModPlantAttackRangeRegistry
	{
		private sealed class Entry
		{
			public ModPlantAttackRangeOverride Definition;
			public int SeedType;
			public int? ForwardWidth;
			public int? XOffset;
			public int? YOffset;
			public int? Width;
			public int? Height;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>每格水平像素数："格"换算像素宽度的基准（原版格子宽 80 像素）。</summary>
		public const int TileWidthPixels = 80;

		/// <summary>是否存在任何已注册改造；植物攻击范围缝（Plant.GetPlantAttackRect）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条攻击范围改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantAttackRangeOverride Register(ModPlantAttackRangeOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Plant attack range override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Plant attack range override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Plant attack range override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Plant attack range override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.ForwardWidth.HasValue && theOverride.ForwardWidth.Value <= 0)
				throw new ArgumentException("ForwardWidth must be positive when set", "theOverride");
			if (theOverride.Width.HasValue && theOverride.Width.Value <= 0)
				throw new ArgumentException("Width must be positive when set", "theOverride");
			if (theOverride.Height.HasValue && theOverride.Height.Value <= 0)
				throw new ArgumentException("Height must be positive when set", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.ForwardWidth = theOverride.ForwardWidth;
			entry.XOffset = theOverride.XOffset;
			entry.YOffset = theOverride.YOffset;
			entry.Width = theOverride.Width;
			entry.Height = theOverride.Height;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantAttackRange", "registered " + normalizedId + " (seed " + entry.SeedType
				+ ", forwardWidth " + (entry.ForwardWidth.HasValue ? entry.ForwardWidth.Value.ToString() : "vanilla") + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 植物攻击范围缝：取该植物的前方攻击宽度。返回 true 表示注册了改造（theForwardWidth 为生效前方宽度像素），
		/// 调用方以此覆盖攻击矩形宽度（保留原版 mX / mY / mHeight）；返回 false 表示无改造（原版宽度）。
		/// </summary>
		internal static bool TryGetForwardWidth(Plant thePlant, out int theForwardWidth)
		{
			theForwardWidth = 0;
			if (thePlant == null) return false;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return false;
			if (!entry.ForwardWidth.HasValue) return false;
			theForwardWidth = entry.ForwardWidth.Value;
			return true;
		}

		/// <summary>
		/// 攻击矩形改造缝：取 X/Y 偏移与宽高覆盖。返回 true 表示至少覆盖了偏移/宽高之一；
		/// 未设置项以 0 返回（调用方对 width/height &lt;= 0 保持原版值）。仅设置 ForwardWidth 的旧规则返回 false（走 TryGetForwardWidth）。
		/// </summary>
		internal static bool TryGetRectOverride(Plant thePlant, out int theXOffset, out int theYOffset, out int theWidth, out int theHeight)
		{
			theXOffset = 0;
			theYOffset = 0;
			theWidth = 0;
			theHeight = 0;
			if (thePlant == null || !sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return false;
			if (!entry.XOffset.HasValue && !entry.YOffset.HasValue && !entry.Width.HasValue && !entry.Height.HasValue) return false;
			theXOffset = entry.XOffset.HasValue ? entry.XOffset.Value : 0;
			theYOffset = entry.YOffset.HasValue ? entry.YOffset.Value : 0;
			theWidth = entry.Width.HasValue ? entry.Width.Value : 0;
			theHeight = entry.Height.HasValue ? entry.Height.Value : 0;
			return true;
		}

		/// <summary>查询某卡种的攻击范围改造定义（胜出条目）；无改造返回 null。</summary>
		public static ModPlantAttackRangeOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantAttackRangeOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModPlantAttackRangeOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModPlantAttackRangeOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModPlantAttackRangeOverride> all = new List<ModPlantAttackRangeOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModPlantAttackRangeOverride a, ModPlantAttackRangeOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条改造（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantAttackRange", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部改造（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("PlantAttackRange", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑨ 火炬树桩弹道转换 ==============================

	/// <summary>
	/// 一条火炬树桩弹道转换规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// FromProjectileType / ToProjectileType 必填且不同；同一 FromProjectileType 仅胜出条目生效。
	/// ChillBypassArmorZombieTypes 仅在 ToProjectileType = PROJECTILE_ICEFIRE 时允许设置：冰火豌豆命中这些僵尸类型时
	/// 即使防具完好也施加/刷新减速（其余僵尸仍受全局"完好防具阻减速"约束；不传或空数组 = 无例外）。
	/// 注册后修改定义对象的字段不会改变已生效规则，更新请重新 Register。
	/// </summary>
	public sealed class ModTorchwoodConversionOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>源弹种（ProjectileType 枚举值，必填）。经过火炬树桩时按当前弹种查找规则。</summary>
		public int FromProjectileType = -1;
		/// <summary>目标弹种（ProjectileType 枚举值，必填且不能与来源相同）。</summary>
		public int ToProjectileType = -1;
		/// <summary>冰火豌豆可穿透完好防具减速的僵尸类型列表（ZombieType 枚举值）；仅目标为 PROJECTILE_ICEFIRE 时可设置。</summary>
		public int[] ChillBypassArmorZombieTypes;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModTorchwoodConversionRegistry
	{
		private sealed class Entry
		{
			public ModTorchwoodConversionOverride Definition;
			public int FromProjectileType;
			public int ToProjectileType;
			public int[] BypassZombieTypes;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 源弹种 → 胜出规则；读路径无锁快照。
		private static volatile Dictionary<int, Entry> sByFrom = new Dictionary<int, Entry>();
		private static volatile int[] sBypassZombieTypes = new int[0];
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何火炬转换规则；火炬树桩/飞弹拦截缝以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>注册或覆盖一条火炬转换规则；成功后返回同一定义，Id 已规范化为 owner:local。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModTorchwoodConversionOverride Register(ModTorchwoodConversionOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Torchwood conversion override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Torchwood conversion override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Torchwood conversion override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Torchwood conversion override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (!IsValidProjectileType(theOverride.FromProjectileType))
				throw new ArgumentException("FromProjectileType must be a valid ProjectileType value", "theOverride");
			if (!IsValidProjectileType(theOverride.ToProjectileType))
				throw new ArgumentException("ToProjectileType must be a valid ProjectileType value", "theOverride");
			if (theOverride.FromProjectileType == theOverride.ToProjectileType)
				throw new ArgumentException("FromProjectileType and ToProjectileType must differ", "theOverride");
			int[] bypass = null;
			if (theOverride.ChillBypassArmorZombieTypes != null)
			{
				if (theOverride.ToProjectileType != (int)ProjectileType.PROJECTILE_ICEFIRE && theOverride.ChillBypassArmorZombieTypes.Length > 0)
					throw new ArgumentException("ChillBypassArmorZombieTypes is only supported when ToProjectileType is PROJECTILE_ICEFIRE", "theOverride");
				bypass = (int[])theOverride.ChillBypassArmorZombieTypes.Clone();
				for (int i = 0; i < bypass.Length; i++)
					if (bypass[i] < 0 || bypass[i] >= (int)ZombieType.NUM_ZOMBIE_TYPES)
						throw new ArgumentException("ChillBypassArmorZombieTypes contains an invalid ZombieType value", "theOverride");
			}
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.FromProjectileType = theOverride.FromProjectileType;
			entry.ToProjectileType = theOverride.ToProjectileType;
			entry.BypassZombieTypes = bypass;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("TorchwoodConversion", "registered " + normalizedId + " (" + entry.FromProjectileType + " -> " + entry.ToProjectileType + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			HashSet<int> bypassSet = new HashSet<int>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.FromProjectileType)) next[entry.FromProjectileType] = entry;
				if (entry.BypassZombieTypes != null)
					for (int j = 0; j < entry.BypassZombieTypes.Length; j++) bypassSet.Add(entry.BypassZombieTypes[j]);
			}
			int[] bypass = new int[bypassSet.Count];
			bypassSet.CopyTo(bypass);
			sByFrom = next;
			sBypassZombieTypes = bypass;
			sHasAny = sById.Count > 0;
		}

		private static bool IsValidProjectileType(int theProjectileType)
		{
			return theProjectileType >= 0 && theProjectileType < (int)ProjectileType.NUM_PROJECTILES;
		}

		/// <summary>转换缝：查询某源弹种的胜出转换目标；无规则返回 false（保持原弹种）。</summary>
		internal static bool TryGetConversion(int theFromProjectileType, out int theToProjectileType)
		{
			theToProjectileType = -1;
			if (!sHasAny) return false;
			Entry entry;
			if (!sByFrom.TryGetValue(theFromProjectileType, out entry) || entry == null) return false;
			theToProjectileType = entry.ToProjectileType;
			return true;
		}

		/// <summary>减速例外缝：冰火豌豆（带 bit6 标记）命中该僵尸类型时，是否允许穿透完好防具施加/刷新减速。</summary>
		public static bool IsChillBypassAllowed(int theZombieType)
		{
			if (!sHasAny) return false;
			int[] bypass = sBypassZombieTypes;
			for (int i = 0; i < bypass.Length; i++) if (bypass[i] == theZombieType) return true;
			return false;
		}

		/// <summary>查询某源弹种的胜出规则；无规则返回 null。</summary>
		public static ModTorchwoodConversionOverride GetEffectiveOverride(int theFromProjectileType)
		{
			if (!sHasAny) return null;
			Entry entry;
			return sByFrom.TryGetValue(theFromProjectileType, out entry) && entry != null ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		public static ModTorchwoodConversionOverride GetOverride(string overrideId)
		{
			if (string.IsNullOrEmpty(overrideId)) return null;
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string fullId = overrideId;
			if (fullId.IndexOf(':') < 0 && !string.IsNullOrEmpty(owner)) fullId = owner + ":" + fullId;
			Entry entry;
			return sById.TryGetValue(fullId, out entry) && entry != null ? entry.Definition : null;
		}

		/// <summary>列出全部活动规则（诊断/测试用）。</summary>
		public static List<ModTorchwoodConversionOverride> GetOverrides()
		{
			List<ModTorchwoodConversionOverride> all = new List<ModTorchwoodConversionOverride>();
			lock (sLock)
			{
				foreach (Entry entry in sById.Values)
					if (entry != null && entry.Definition.IsActive) all.Add(entry.Definition);
			}
			all.Sort(delegate(ModTorchwoodConversionOverride a, ModTorchwoodConversionOverride b) { return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase); });
			return all;
		}

		/// <summary>注销一条规则（仅允许调用方自己的 owner 前缀；本地名自动补全）。</summary>
		public static bool Unregister(string overrideId)
		{
			if (string.IsNullOrEmpty(overrideId)) return false;
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string fullId = overrideId;
			if (fullId.IndexOf(':') < 0) fullId = owner + ":" + fullId;
			lock (sLock)
			{
				Entry entry;
				if (!sById.TryGetValue(fullId, out entry) || entry == null) return false;
				if (!string.Equals(entry.Definition.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) return false;
				sById.Remove(fullId);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			return true;
		}

		/// <summary>按 owner 清理全部规则；返回移除数量。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("TorchwoodConversion", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}

	// ============================== ⑩ 原版子弹调优 ==============================

	/// <summary>
	/// 原版子弹命中后的附加效果规则（可多条）：命中僵尸后按顺序施加一个已注册状态。
	/// 与 ModProjectileTuningOverride.Effects 配合使用；不会改变原版弹种伤害/结算流程。
	/// </summary>
	public sealed class ModProjectileEffectRule
	{
		/// <summary>要施加的已注册状态 Id（须 TargetEntity 为 Zombie 或 Both）；必填。</summary>
		public string StatusEffectId = string.Empty;
		/// <summary>状态持续时长（tick，100≈1秒）；null 使用状态定义默认时长，设置时须 &gt; 0。</summary>
		public int? DurationTicks;
		/// <summary>施加层数（默认 1）；设置时须 &gt; 0。</summary>
		public int? Stacks;
		/// <summary>可选目标过滤：仅对这些 ZombieType 生效；null/空 = 所有僵尸。</summary>
		public int[] ZombieTypes;
	}

	/// <summary>
	/// 一条原版子弹调优规则。Id 注册前是本地名，Register 返回后是 owner:local。
	/// ProjectileType 必填；Damage / LifetimeTicks / IgnoreZombieRow / AddDamageFlags / Effects /
	/// StraightenAfterAgeTicks / 帧伤至少填一项，同一弹种仅胜出条目生效。
	/// StraightenAfterAgeTicks 仅对 MOTION_STAR 弹道生效（如 PROJECTILE_STAR）：达到该弹龄后垂直速度归零、
	/// 水平速度改为 StraightenSpeedX（默认 3.33），并把 mRow 更新为当前所在行；适用于"杨桃星星飞约2格后改直线"。
	/// </summary>
	public sealed class ModProjectileTuningOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标弹种（ProjectileType 枚举值，必填）。</summary>
		public int ProjectileType = -1;
		/// <summary>可选：仅当子弹当前弹道类型（ProjectileMotion 枚举值）匹配时生效；null = 任意弹道（通配）。同一弹种的精确弹道规则优先于通配规则。</summary>
		public int? RequiredMotionType;
		/// <summary>基础伤害覆盖（>=0）；null 沿用原版 ProjectileDefinition.mDamage。</summary>
		public int? Damage;
		/// <summary>弹体寿命上限（tick，&gt;0）：超过即销毁；null 表示不按寿命销毁。对所有弹道生效。</summary>
		public int? LifetimeTicks;
		/// <summary>是否忽略发射行做碰撞判定（true=按实际坐标跨行命中）；默认 false（保持原版行判定）。</summary>
		public bool IgnoreZombieRow;
		/// <summary>命中时额外按位或进伤害标志的位掩码（如 4=冰冻减速 bit2、16=灰烬 bit4、任意组合）；null/0 不改。</summary>
		public int? AddDamageFlags;
		/// <summary>命中后附加的任意状态效果列表（可多条，按顺序施加；空/null=无）。每条规则命中僵尸后走 ModStatusRegistry.ApplyStatus。</summary>
		public List<ModProjectileEffectRule> Effects;
		/// <summary>MOTION_STAR 弹道变轨弹龄（>0，100≈1 秒）；达到后 mVelY=0、mVelX=StraightenSpeedX、mRow 锁定当前行。null 不变轨。</summary>
		public int? StraightenAfterAgeTicks;
		/// <summary>变轨后的水平速度（默认 3.33；设置时须 >0 且为有限值，并且必须同时设置 StraightenAfterAgeTicks）。</summary>
		public float? StraightenSpeedX;
		/// <summary>帧伤：尖刺/子弹附着目标后每 tick 造成的伤害（必填 >0 才启用帧伤）；null 不启用。</summary>
		public int? FrameDamagePerTick;
		/// <summary>帧伤总预算（每根尖刺最多造成多少伤害，默认 64；须 >= FrameDamagePerTick）。预算耗尽即消失。</summary>
		public int? FrameDamageTotal;
		/// <summary>帧伤最多可命中多少个目标（默认 1；仙人掌 3、香蒲 2）。目标在预算耗尽前死亡时可继续攻击下一个目标。</summary>
		public int? FrameDamageMaxTargets;
		/// <summary>帧伤目标死亡后是否重新追踪下一个目标（香蒲 true；仙人掌 false，保持直行）。仅启用帧伤时有效。</summary>
		public bool RetargetAfterTarget;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModProjectileTuningRegistry
	{
		private sealed class Entry
		{
			public ModProjectileTuningOverride Definition;
			public int ProjectileType;
			public int? RequiredMotionType;
			public int? Damage;
			public int? LifetimeTicks;
			public bool IgnoreZombieRow;
			public int? AddDamageFlags;
			public ModProjectileEffectRule[] Effects;
			public int? StraightenAfterAgeTicks;
			public float StraightenSpeedX;
			public int? FrameDamagePerTick;
			public int? FrameDamageTotal;
			public int? FrameDamageMaxTargets;
			public bool RetargetAfterTarget;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Dictionary<int, Entry> sByTypeAny = new Dictionary<int, Entry>();
		private static volatile Dictionary<long, Entry> sByTypeMotion = new Dictionary<long, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何子弹调优；原版子弹伤害/星形弹道缝以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>注册或覆盖一条原版子弹调优规则；成功后返回同一定义，Id 已规范化为 owner:local。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModProjectileTuningOverride Register(ModProjectileTuningOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Projectile tuning override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Projectile tuning override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Projectile tuning override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Projectile tuning override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ProjectileType < 0 || theOverride.ProjectileType >= (int)ProjectileType.NUM_PROJECTILES)
				throw new ArgumentException("ProjectileType must be a valid ProjectileType value", "theOverride");
			if (theOverride.RequiredMotionType.HasValue && (theOverride.RequiredMotionType.Value < 0 || theOverride.RequiredMotionType.Value > (int)ProjectileMotion.MOTION_HOMING))
				throw new ArgumentException("RequiredMotionType must be a valid ProjectileMotion value", "theOverride");
			if (theOverride.Damage.HasValue && theOverride.Damage.Value < 0)
				throw new ArgumentException("Damage cannot be negative", "theOverride");
			if (theOverride.LifetimeTicks.HasValue && theOverride.LifetimeTicks.Value <= 0)
				throw new ArgumentException("LifetimeTicks must be positive when set", "theOverride");
			if (theOverride.AddDamageFlags.HasValue && theOverride.AddDamageFlags.Value < 0)
				throw new ArgumentException("AddDamageFlags cannot be negative", "theOverride");
			ModProjectileEffectRule[] effectSnapshot = null;
			if (theOverride.Effects != null && theOverride.Effects.Count > 0)
			{
				effectSnapshot = new ModProjectileEffectRule[theOverride.Effects.Count];
				for (int i = 0; i < theOverride.Effects.Count; i++)
				{
					ModProjectileEffectRule rule = theOverride.Effects[i];
					if (rule == null) throw new ArgumentException("Effects cannot contain null entries", "theOverride");
					if (string.IsNullOrWhiteSpace(rule.StatusEffectId))
						throw new ArgumentException("Effects.StatusEffectId is required", "theOverride");
					string statusId = rule.StatusEffectId.Trim();
					ModStatusDefinition statusDef = ModStatusRegistry.GetStatusDefinition(statusId);
					if (statusDef == null) throw new ArgumentException("Effects.StatusEffectId must reference a registered status", "theOverride");
					if (statusDef.TargetEntity != ModStatusTarget.Zombie && statusDef.TargetEntity != ModStatusTarget.Both)
						throw new ArgumentException("Effects.StatusEffectId must target zombies", "theOverride");
					if (rule.DurationTicks.HasValue && rule.DurationTicks.Value <= 0)
						throw new ArgumentException("Effects.DurationTicks must be positive when set", "theOverride");
					if (rule.Stacks.HasValue && rule.Stacks.Value <= 0)
						throw new ArgumentException("Effects.Stacks must be positive when set", "theOverride");
					int[] zombieTypes = null;
					if (rule.ZombieTypes != null && rule.ZombieTypes.Length > 0)
					{
						zombieTypes = (int[])rule.ZombieTypes.Clone();
						for (int z = 0; z < zombieTypes.Length; z++)
							if (zombieTypes[z] < 0 || zombieTypes[z] >= (int)ZombieType.NUM_ZOMBIE_TYPES)
								throw new ArgumentException("Effects.ZombieTypes contains an invalid ZombieType value", "theOverride");
					}
					ModProjectileEffectRule copy = new ModProjectileEffectRule();
					copy.StatusEffectId = statusId;
					copy.DurationTicks = rule.DurationTicks;
					copy.Stacks = rule.Stacks;
					copy.ZombieTypes = zombieTypes;
					effectSnapshot[i] = copy;
				}
			}
			if (theOverride.StraightenAfterAgeTicks.HasValue && theOverride.StraightenAfterAgeTicks.Value <= 0)
				throw new ArgumentException("StraightenAfterAgeTicks must be positive when set", "theOverride");
			if (theOverride.StraightenSpeedX.HasValue)
			{
				if (!theOverride.StraightenAfterAgeTicks.HasValue)
					throw new ArgumentException("StraightenSpeedX requires StraightenAfterAgeTicks", "theOverride");
				float sx = theOverride.StraightenSpeedX.Value;
				if (float.IsNaN(sx) || float.IsInfinity(sx) || sx <= 0f)
					throw new ArgumentException("StraightenSpeedX must be a positive finite value", "theOverride");
			}
			bool hasFrameConfig = theOverride.FrameDamagePerTick.HasValue || theOverride.FrameDamageTotal.HasValue || theOverride.FrameDamageMaxTargets.HasValue;
			if (hasFrameConfig)
			{
				if (!theOverride.FrameDamagePerTick.HasValue || theOverride.FrameDamagePerTick.Value <= 0)
					throw new ArgumentException("FrameDamagePerTick must be positive when frame damage is configured", "theOverride");
				int frameTotal = theOverride.FrameDamageTotal.HasValue ? theOverride.FrameDamageTotal.Value : 64;
				if (frameTotal < theOverride.FrameDamagePerTick.Value)
					throw new ArgumentException("FrameDamageTotal must be >= FrameDamagePerTick", "theOverride");
				int frameTargets = theOverride.FrameDamageMaxTargets.HasValue ? theOverride.FrameDamageMaxTargets.Value : 1;
				if (frameTargets < 1 || frameTargets > 16)
					throw new ArgumentException("FrameDamageMaxTargets must be in [1, 16]", "theOverride");
			}
			else if (theOverride.RetargetAfterTarget)
			{
				throw new ArgumentException("RetargetAfterTarget requires FrameDamagePerTick", "theOverride");
			}
			if (!theOverride.Damage.HasValue && !theOverride.StraightenAfterAgeTicks.HasValue && !hasFrameConfig
				&& !theOverride.LifetimeTicks.HasValue && !theOverride.IgnoreZombieRow && !theOverride.AddDamageFlags.HasValue
				&& effectSnapshot == null && !theOverride.RetargetAfterTarget)
				throw new ArgumentException("At least one of Damage / LifetimeTicks / IgnoreZombieRow / AddDamageFlags / Effects / StraightenAfterAgeTicks / FrameDamagePerTick must be provided", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ProjectileType = theOverride.ProjectileType;
			entry.RequiredMotionType = theOverride.RequiredMotionType;
			entry.Damage = theOverride.Damage;
			entry.LifetimeTicks = theOverride.LifetimeTicks;
			entry.IgnoreZombieRow = theOverride.IgnoreZombieRow;
			entry.AddDamageFlags = theOverride.AddDamageFlags;
			entry.Effects = effectSnapshot;
			entry.StraightenAfterAgeTicks = theOverride.StraightenAfterAgeTicks;
			entry.StraightenSpeedX = theOverride.StraightenSpeedX.HasValue ? theOverride.StraightenSpeedX.Value : 3.33f;
			entry.FrameDamagePerTick = theOverride.FrameDamagePerTick;
			entry.FrameDamageTotal = theOverride.FrameDamageTotal;
			entry.FrameDamageMaxTargets = theOverride.FrameDamageMaxTargets;
			entry.RetargetAfterTarget = theOverride.RetargetAfterTarget;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ProjectileTuning", "registered " + normalizedId + " (projectile " + entry.ProjectileType + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> nextAny = new Dictionary<int, Entry>();
			Dictionary<long, Entry> nextMotion = new Dictionary<long, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (entry.RequiredMotionType.HasValue)
				{
					long key = ((long)entry.ProjectileType << 32) | (uint)entry.RequiredMotionType.Value;
					if (!nextMotion.ContainsKey(key)) nextMotion[key] = entry;
				}
				else if (!nextAny.ContainsKey(entry.ProjectileType))
				{
					nextAny[entry.ProjectileType] = entry;
				}
			}
			sByTypeAny = nextAny;
			sByTypeMotion = nextMotion;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theProjectileType, int theMotionType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			long key = ((long)theProjectileType << 32) | (uint)theMotionType;
			if (sByTypeMotion.TryGetValue(key, out theEntry) && theEntry != null) return true;
			return sByTypeAny.TryGetValue(theProjectileType, out theEntry) && theEntry != null;
		}

		private static bool TryGetAnyEntry(int theProjectileType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			return sByTypeAny.TryGetValue(theProjectileType, out theEntry) && theEntry != null;
		}

		/// <summary>伤害缝：命中结算时取生效基础伤害；未注册或未设 Damage 时返回原版值。</summary>
		internal static int GetEffectiveDamage(int theProjectileType, int theMotionType, int theBaseDamage)
		{
			if (!sHasAny) return theBaseDamage;
			Entry entry;
			if (!TryGetEntry(theProjectileType, theMotionType, out entry) || !entry.Damage.HasValue) return theBaseDamage;
			return entry.Damage.Value;
		}

		/// <summary>伤害缝（按任意弹道查询的兼容入口；存在弹道通配规则时生效）。</summary>
		internal static int GetEffectiveDamage(int theProjectileType, int theBaseDamage)
		{
			if (!sHasAny) return theBaseDamage;
			Entry entry;
			if (!TryGetAnyEntry(theProjectileType, out entry) || !entry.Damage.HasValue) return theBaseDamage;
			return entry.Damage.Value;
		}

		/// <summary>寿命/行/伤害标志调优查询：返回生效规则是否存在，以及 LifetimeTicks（0=不限）、IgnoreZombieRow、AddDamageFlags（0=无）。</summary>
		public static bool TryGetExtraBehavior(int theProjectileType, int theMotionType, out int theLifetimeTicks, out bool theIgnoreZombieRow, out int theAddDamageFlags)
		{
			theLifetimeTicks = 0;
			theIgnoreZombieRow = false;
			theAddDamageFlags = 0;
			Entry entry;
			if (!TryGetEntry(theProjectileType, theMotionType, out entry)) return false;
			theLifetimeTicks = entry.LifetimeTicks.HasValue ? entry.LifetimeTicks.Value : 0;
			theIgnoreZombieRow = entry.IgnoreZombieRow;
			theAddDamageFlags = entry.AddDamageFlags.HasValue ? entry.AddDamageFlags.Value : 0;
			return theLifetimeTicks > 0 || theIgnoreZombieRow || theAddDamageFlags != 0;
		}

		/// <summary>
		/// 命中附加效果缝：按生效规则顺序向目标僵尸施加 Effects 中的任意已注册状态；
		/// 支持 ZombieTypes 过滤、DurationTicks/Stacks 覆盖；无 Effects 时零开销返回。
		/// </summary>
		internal static void ApplyEffects(int theProjectileType, int theMotionType, Zombie theZombie, object theSource)
		{
			if (theZombie == null || !sHasAny) return;
			Entry entry;
			if (!TryGetEntry(theProjectileType, theMotionType, out entry)) return;
			ModProjectileEffectRule[] effects = entry.Effects;
			if (effects == null || effects.Length == 0) return;
			for (int i = 0; i < effects.Length; i++)
			{
				if (theZombie.mDead || theZombie.IsDeadOrDying()) return;
				ModProjectileEffectRule rule = effects[i];
				if (rule == null) continue;
				if (rule.ZombieTypes != null && rule.ZombieTypes.Length > 0)
				{
					bool matched = false;
					for (int z = 0; z < rule.ZombieTypes.Length; z++)
						if (rule.ZombieTypes[z] == (int)theZombie.mZombieType) { matched = true; break; }
					if (!matched) continue;
				}
				ModStatusRegistry.ApplyStatus(theZombie, rule.StatusEffectId, rule.DurationTicks ?? -1, rule.Stacks ?? 1, theSource);
			}
		}

		/// <summary>查询某弹种是否设置了伤害覆盖。</summary>
		public static bool TryGetDamage(int theProjectileType, out int theDamage)
		{
			theDamage = 0;
			Entry entry;
			if (!TryGetAnyEntry(theProjectileType, out entry) || !entry.Damage.HasValue) return false;
			theDamage = entry.Damage.Value;
			return true;
		}

		/// <summary>星形弹道变轨缝/查询：命中有效规则时返回 true 与变轨弹龄/水平速度；无规则或未设变轨返回 false。</summary>
		public static bool TryGetStraighten(int theProjectileType, out int theStraightenAfterAgeTicks, out float theStraightenSpeedX)
		{
			theStraightenAfterAgeTicks = 0;
			theStraightenSpeedX = 0f;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry(theProjectileType, (int)ProjectileMotion.MOTION_STAR, out entry) || !entry.StraightenAfterAgeTicks.HasValue) return false;
			theStraightenAfterAgeTicks = entry.StraightenAfterAgeTicks.Value;
			theStraightenSpeedX = entry.StraightenSpeedX;
			return true;
		}

		/// <summary>星形弹道变轨缝：按当前弹道解析规则（变轨仅用于 MOTION_STAR）。</summary>
		internal static bool TryGetStraighten(int theProjectileType, int theMotionType, out int theStraightenAfterAgeTicks, out float theStraightenSpeedX)
		{
			theStraightenAfterAgeTicks = 0;
			theStraightenSpeedX = 0f;
			if (!sHasAny) return false;
			Entry entry;
			if (!TryGetEntry(theProjectileType, theMotionType, out entry) || !entry.StraightenAfterAgeTicks.HasValue) return false;
			theStraightenAfterAgeTicks = entry.StraightenAfterAgeTicks.Value;
			theStraightenSpeedX = entry.StraightenSpeedX;
			return true;
		}

		/// <summary>帧伤配置查询：启用帧伤时返回 true 与每 tick 伤害 / 总预算 / 最大目标数 / 是否重新追踪。</summary>
		public static bool TryGetFrameDamage(int theProjectileType, out int thePerTick, out int theTotal, out int theMaxTargets, out bool theRetarget)
		{
			thePerTick = 0;
			theTotal = 0;
			theMaxTargets = 0;
			theRetarget = false;
			Entry entry;
			if (!TryGetAnyEntry(theProjectileType, out entry) || !entry.FrameDamagePerTick.HasValue) return false;
			thePerTick = entry.FrameDamagePerTick.Value;
			theTotal = entry.FrameDamageTotal.HasValue ? entry.FrameDamageTotal.Value : 64;
			theMaxTargets = entry.FrameDamageMaxTargets.HasValue ? entry.FrameDamageMaxTargets.Value : 1;
			theRetarget = entry.RetargetAfterTarget;
			return true;
		}

		/// <summary>帧伤配置缝：按当前弹道解析规则（精确弹道规则优先于通配）。</summary>
		internal static bool TryGetFrameDamage(int theProjectileType, int theMotionType, out int thePerTick, out int theTotal, out int theMaxTargets, out bool theRetarget)
		{
			thePerTick = 0;
			theTotal = 0;
			theMaxTargets = 0;
			theRetarget = false;
			Entry entry;
			if (!TryGetEntry(theProjectileType, theMotionType, out entry) || !entry.FrameDamagePerTick.HasValue) return false;
			thePerTick = entry.FrameDamagePerTick.Value;
			theTotal = entry.FrameDamageTotal.HasValue ? entry.FrameDamageTotal.Value : 64;
			theMaxTargets = entry.FrameDamageMaxTargets.HasValue ? entry.FrameDamageMaxTargets.Value : 1;
			theRetarget = entry.RetargetAfterTarget;
			return true;
		}

		/// <summary>查询某弹种的胜出调优规则；无规则返回 null。</summary>
		public static ModProjectileTuningOverride GetEffectiveOverride(int theProjectileType)
		{
			Entry entry;
			return TryGetAnyEntry(theProjectileType, out entry) ? entry.Definition : null;
		}

		/// <summary>按弹道查询某弹种的胜出调优规则（精确弹道优先，其次通配）；无规则返回 null。</summary>
		public static ModProjectileTuningOverride GetEffectiveOverride(int theProjectileType, int theMotionType)
		{
			Entry entry;
			return TryGetEntry(theProjectileType, theMotionType, out entry) ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		public static ModProjectileTuningOverride GetOverride(string overrideId)
		{
			if (string.IsNullOrEmpty(overrideId)) return null;
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string fullId = overrideId;
			if (fullId.IndexOf(':') < 0 && !string.IsNullOrEmpty(owner)) fullId = owner + ":" + fullId;
			Entry entry;
			return sById.TryGetValue(fullId, out entry) && entry != null ? entry.Definition : null;
		}

		/// <summary>列出全部活动规则（诊断/测试用）。</summary>
		public static List<ModProjectileTuningOverride> GetOverrides()
		{
			List<ModProjectileTuningOverride> all = new List<ModProjectileTuningOverride>();
			lock (sLock)
			{
				foreach (Entry entry in sById.Values)
					if (entry != null && entry.Definition.IsActive) all.Add(entry.Definition);
			}
			all.Sort(delegate(ModProjectileTuningOverride a, ModProjectileTuningOverride b) { return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase); });
			return all;
		}

		/// <summary>注销一条规则（仅允许调用方自己的 owner 前缀；本地名自动补全）。</summary>
		public static bool Unregister(string overrideId)
		{
			if (string.IsNullOrEmpty(overrideId)) return false;
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string fullId = overrideId;
			if (fullId.IndexOf(':') < 0) fullId = owner + ":" + fullId;
			lock (sLock)
			{
				Entry entry;
				if (!sById.TryGetValue(fullId, out entry) || entry == null) return false;
				if (!string.Equals(entry.Definition.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) return false;
				sById.Remove(fullId);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			return true;
		}

		/// <summary>按 owner 清理全部规则；返回移除数量。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("ProjectileTuning", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}
