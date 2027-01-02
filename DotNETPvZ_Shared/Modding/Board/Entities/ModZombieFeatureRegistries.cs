// ============================================================================
// MOD 僵尸特性注册表合集：僵尸属性、僵尸掉落阳光、报纸暴怒、僵尸穿甲、防具优先判定、僵尸魅惑强化。
// 各注册表保持独立类型与独立 owner/优先级/清理语义；本文件仅做物理合并，便于集中维护。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

// ============================================================================
// 源文件：ModZombieStatsRegistry.cs
// ============================================================================
// ============================================================================
// MOD 僵尸属性覆盖注册表（本体 / 头盔 / 盾牌 / 飞行物血量）
// * 与 ModPlantStatsRegistry（植物属性）同约定：owner 作用域、owner:local Id 规范化、
//   Priority 降序/同优先级后注册胜、按 owner 清理。
// * 缝（初始化）：Zombie 构造初始化末尾（mBodyMaxHealth 等同步前、LittleTrouble 血量缩放后），
//   BodyHealth / HelmHealth / ShieldHealth / FlyingHealth 覆盖对应的 mBodyHealth / mHelmHealth /
//   mShieldHealth / mFlyingHealth（各自最大血量同步为同值）；覆盖优先于原版全部特殊分支
//   （如 LittleTrouble 模式血量 ÷4）。为 null 的项不覆盖、保持原版。
// * 未注册任何覆盖时热路径以单个 bool（HasAny）短路，行为与原版完全等价。
// * 单位与原版一致：各血量字段即 mBodyHealth 等充能计数（原版普僵本体 270、铁桶 1100、
//   报纸 150、舞王本体 500、橄榄球头盔 1400、气球 20）。
// * 同一僵尸类型多条注册时仅胜出条目生效（null 字段不跨条目合并）——
//   想覆盖同一僵尸的多项属性请在一条注册里填全字段。
// * 僵尸血量随僵尸存档序列化：覆盖在生成时生效，存档读档后恢复存档值（不重复覆盖）。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条僵尸属性覆盖注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// BodyHealth / HelmHealth / ShieldHealth / FlyingHealth 至少提供一项；为 null 的项不覆盖、保持原版。
	/// 注册后修改定义对象的字段不会改变已生效覆盖，更新请重新 Register。
	/// </summary>
	public sealed class ModZombieStatsOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标僵尸类型（ZombieType 枚举值，含自定义僵尸原型映射到的原版类型）。</summary>
		public int ZombieType = -1;
		/// <summary>本体血量覆盖：初始化时写入 mBodyHealth，mBodyMaxHealth 同步为同值；null 表示不覆盖。非正值拒绝。</summary>
		public int? BodyHealth;
		/// <summary>头盔血量覆盖（写入 mHelmHealth，如铁桶/路障/橄榄球头盔）；null 表示不覆盖。负值拒绝。</summary>
		public int? HelmHealth;
		/// <summary>盾牌血量覆盖（写入 mShieldHealth，如报纸/铁门/梯子）；null 表示不覆盖。负值拒绝。</summary>
		public int? ShieldHealth;
		/// <summary>飞行物血量覆盖（写入 mFlyingHealth，如气球）；null 表示不覆盖。负值拒绝。</summary>
		public int? FlyingHealth;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModZombieStatsRegistry
	{
		private sealed class Entry
		{
			public ModZombieStatsOverride Definition;
			public int ZombieType;
			public int? BodyHealth;
			public int? HelmHealth;
			public int? ShieldHealth;
			public int? FlyingHealth;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 僵尸类型 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sByType = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册覆盖；原版缝（Zombie 初始化）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条僵尸属性。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombieStatsOverride Register(ModZombieStatsOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Zombie stats override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Zombie stats override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Zombie stats override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Zombie stats override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ZombieType < 0) throw new ArgumentException("ZombieType cannot be negative", "theOverride");
			if (theOverride.BodyHealth.HasValue && theOverride.BodyHealth.Value <= 0) throw new ArgumentException("BodyHealth must be positive", "theOverride");
			if (theOverride.HelmHealth.HasValue && theOverride.HelmHealth.Value < 0) throw new ArgumentException("HelmHealth cannot be negative", "theOverride");
			if (theOverride.ShieldHealth.HasValue && theOverride.ShieldHealth.Value < 0) throw new ArgumentException("ShieldHealth cannot be negative", "theOverride");
			if (theOverride.FlyingHealth.HasValue && theOverride.FlyingHealth.Value < 0) throw new ArgumentException("FlyingHealth cannot be negative", "theOverride");
			if (!theOverride.BodyHealth.HasValue && !theOverride.HelmHealth.HasValue && !theOverride.ShieldHealth.HasValue && !theOverride.FlyingHealth.HasValue)
				throw new ArgumentException("At least one of BodyHealth / HelmHealth / ShieldHealth / FlyingHealth must be provided", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ZombieType = theOverride.ZombieType;
			entry.BodyHealth = theOverride.BodyHealth;
			entry.HelmHealth = theOverride.HelmHealth;
			entry.ShieldHealth = theOverride.ShieldHealth;
			entry.FlyingHealth = theOverride.FlyingHealth;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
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
			ModDiagnostics.Log("ZombieStats", "registered " + normalizedId + " (type " + entry.ZombieType + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 僵尸类型→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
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
				if (!next.ContainsKey(entry.ZombieType)) next[entry.ZombieType] = entry;
			}
			sByType = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theZombieType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sByType;
			return snapshot.TryGetValue(theZombieType, out theEntry);
		}

		/// <summary>初始化缝：把 BodyHealth / HelmHealth / ShieldHealth / FlyingHealth 覆盖应用到正在初始化的僵尸（Zombie 构造在 mBodyMaxHealth 同步前调用）。</summary>
		internal static void ApplyInitStats(Zombie theZombie)
		{
			if (theZombie == null) return;
			Entry entry;
			if (!TryGetEntry((int)theZombie.mZombieType, out entry)) return;
			if (entry.BodyHealth.HasValue) theZombie.mBodyHealth = entry.BodyHealth.Value;
			if (entry.HelmHealth.HasValue) theZombie.mHelmHealth = entry.HelmHealth.Value;
			if (entry.ShieldHealth.HasValue) theZombie.mShieldHealth = entry.ShieldHealth.Value;
			if (entry.FlyingHealth.HasValue) theZombie.mFlyingHealth = entry.FlyingHealth.Value;
		}

		/// <summary>查询某僵尸类型的属性覆盖（胜出条目）；无覆盖返回 null。</summary>
		public static ModZombieStatsOverride GetEffectiveOverride(int theZombieType)
		{
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombieStatsOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModZombieStatsOverride GetOverrideCore(string theId, string theOwner)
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

		/// <summary>返回全部活动注册定义的副本（按僵尸类型、Id 排序）。</summary>
		public static List<ModZombieStatsOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModZombieStatsOverride> all = new List<ModZombieStatsOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModZombieStatsOverride a, ModZombieStatsOverride b)
				{
					int byType = a.ZombieType.CompareTo(b.ZombieType);
					return byType != 0 ? byType : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条覆盖（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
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
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ZombieStats", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部覆盖（引擎热重载/卸载清理用）；返回移除条数。</summary>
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
			if (count > 0) ModDiagnostics.Log("ZombieStats", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModZombieSunDropRegistry.cs
// ============================================================================
// ============================================================================
// MOD 僵尸掉落阳光注册表（僵尸战斗死亡概率掉落阳光）
// * 与 ModPlantStatsRegistry（植物属性）/ ModZombieStatsRegistry（僵尸属性）同约定：
//   owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// * 全局机制：不按僵尸类型分桶，而是单一胜出配置——
//   多条注册时仅优先级最高（同优先级后注册）者生效；未注册任何配置时热路径以 HasAny 短路。
// * 缝（僵尸死亡）：Zombie.DieNoLoot 末尾，门控 giveAchievements 且 mFromWave 非 UI/过场
//   （复用原版击杀计数的"真实战斗死亡"判定），命中配置则按概率在僵尸位置生成一枚阳光币。
//   DieNoLoot(false)（清理/UI/预览/过场）与 Cutscene/UI 波次不触发。
// * 概率与币种：DropChancePercent 为每次合格死亡掉落的基础概率；SunCoinType 为单枚掉落币种（null 沿用 COIN_SUN；除 COIN_NONE 外任意 CoinType，含植物卡片），
//   DropAllSunSizes=true 时改为掉落"大中小三个阳光各一个"。
//   "冒险 2-1 起"门槛已实现（MinAdventureWorld：冒险模式 + 世界号 >= N 才掉落）；"概率随惊险程度变化"仍为占位。
// * 阳光币走 Board.AddCoin 原版掉落通道（收取/存档/上限沿用原版），本注册表只决定"是否掉、掉哪种"。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条僵尸掉落阳光配置（全局机制，单一胜出）。Id 注册前是本地名，Register 返回后是 owner:local。
	/// DropChancePercent 必填（0~100）；SunCoinType 可选（null 沿用 COIN_SUN）。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModZombieSunDropOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>每次合格僵尸死亡掉落阳光的基础概率（0~100 整数百分比）；必填。0 表示从不掉落。</summary>
		public int? DropChancePercent;
		/// <summary>掉落币种（CoinType 枚举值，除 COIN_NONE 哨兵外的所有类型，含金币/植物卡片/种子包/礼物等）；null 沿用 COIN_SUN。</summary>
		public int? SunCoinType;
		/// <summary>true = 掉落大中小三个阳光各一个；
		/// false（默认）= 仅掉 SunCoinType 单枚（null 沿用 COIN_SUN）。true 时忽略 SunCoinType。</summary>
		public bool DropAllSunSizes;
		/// <summary>最低冒险世界门槛：&gt; 0 时仅在冒险模式且关卡世界号
		/// （引擎口径 (mLevel-1)/10+1，世界 2 ≈ 2-1 黑夜起）&gt;= 此值时才掉落阳光；&lt;= 0（默认）表示不门槛（全模式全关卡，沿用旧行为）。
		/// 一周目不单独门槛：此为全局僵尸特性，二周目同样生效。</summary>
		public int MinAdventureWorld;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModZombieSunDropRegistry
	{
		private sealed class Entry
		{
			public ModZombieSunDropOverride Definition;
			public int DropChancePercent;
			public int? SunCoinType;
			public bool DropAllSunSizes;
			public int MinAdventureWorld;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 单一胜出条目（Priority 降序、同优先级注册顺序降序）；仅在注册变化时重建（volatile 写），读路径无锁。
		private static volatile Entry sWinner;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册配置；原版缝（Zombie.DieNoLoot）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条僵尸掉落阳光配置。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombieSunDropOverride Register(ModZombieSunDropOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Zombie sun drop override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Zombie sun drop override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Zombie sun drop override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Zombie sun drop override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (!theOverride.DropChancePercent.HasValue) throw new ArgumentException("DropChancePercent is required", "theOverride");
			if (theOverride.DropChancePercent.Value < 0 || theOverride.DropChancePercent.Value > 100)
				throw new ArgumentException("DropChancePercent must be in [0, 100]", "theOverride");
			if (theOverride.SunCoinType.HasValue && !IsValidCoinType(theOverride.SunCoinType.Value))
				throw new ArgumentException("SunCoinType must be a valid CoinType value other than COIN_NONE", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.DropChancePercent = theOverride.DropChancePercent.Value;
			entry.SunCoinType = theOverride.SunCoinType;
			entry.DropAllSunSizes = theOverride.DropAllSunSizes;
			entry.MinAdventureWorld = theOverride.MinAdventureWorld;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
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
			ModDiagnostics.Log("ZombieSunDrop", "registered " + normalizedId + " (chance " + entry.DropChancePercent + "%, priority " + entry.Priority + (entry.DropAllSunSizes ? ", all-sizes" : "") + (entry.MinAdventureWorld > 0 ? ", world>=" + entry.MinAdventureWorld : "") + ")");
			return theOverride;
		}

		// 重建单一胜出条目（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			Entry winner = null;
			foreach (Entry entry in sById.Values)
			{
				if (entry == null || !entry.Definition.IsActive) continue;
				if (winner == null) { winner = entry; continue; }
				int byPriority = entry.Priority.CompareTo(winner.Priority);
				if (byPriority > 0 || (byPriority == 0 && entry.Order > winner.Order)) winner = entry;
			}
			sWinner = winner;
			sHasAny = sById.Count > 0;
		}

		/// <summary>
		/// 僵尸死亡缝：取当前胜出的掉落配置。返回 true 表示有配置（theChancePercent 为概率、theCoinType 为单枚币种、
		/// theDropAllSizes 为 true 时改为掉落大中小各一个），
		/// 调用方按概率掷骰并在僵尸位置生成阳光币；返回 false 表示无配置（原版不掉阳光）。
		/// </summary>
		internal static bool TryGetDropConfig(out int theChancePercent, out CoinType theCoinType, out bool theDropAllSizes, out int theMinAdventureWorld)
		{
			theChancePercent = 0;
			theCoinType = CoinType.COIN_SUN;
			theDropAllSizes = false;
			theMinAdventureWorld = 0;
			if (!sHasAny) return false;
			Entry winner = sWinner;
			if (winner == null) return false;
			theChancePercent = winner.DropChancePercent;
			theCoinType = winner.SunCoinType.HasValue ? (CoinType)winner.SunCoinType.Value : CoinType.COIN_SUN;
			theDropAllSizes = winner.DropAllSunSizes;
			theMinAdventureWorld = winner.MinAdventureWorld;
			return true;
		}

		private static bool IsValidCoinType(int theCoinType)
		{
			return theCoinType > (int)CoinType.COIN_NONE && theCoinType < Enum.GetValues(typeof(CoinType)).Length;
		}

		/// <summary>查询当前胜出的掉落配置；无配置返回 null。</summary>
		public static ModZombieSunDropOverride GetEffectiveOverride()
		{
			Entry winner = sWinner;
			return winner != null ? winner.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombieSunDropOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModZombieSunDropOverride GetOverrideCore(string theId, string theOwner)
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
		public static List<ModZombieSunDropOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModZombieSunDropOverride> all = new List<ModZombieSunDropOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModZombieSunDropOverride a, ModZombieSunDropOverride b)
				{
					return string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条配置（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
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
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ZombieSunDrop", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部配置（引擎热重载/卸载清理用）；返回移除条数。</summary>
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
			if (count > 0) ModDiagnostics.Log("ZombieSunDrop", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModNewspaperRageRegistry.cs
// ============================================================================
// ============================================================================
// MOD 报纸僵尸暴怒配置注册表（破报后无敌窗口 + 硬控暂停计时 + 暴怒速度/伤害倍率 + 破报后脆弱本体）
// * 与 ModZombieStatsRegistry（僵尸属性）同约定：owner 作用域、owner:local Id 规范化、
//   Priority 降序/同优先级后注册胜、按 owner 清理；按僵尸类型分桶（同一类型仅胜出条目生效）。
// * 缝（破报）：Zombie.DropShield 报纸分支进入 PHASE_NEWSPAPER_MADDENING 时，按僵尸类型查询
//   InvincibleTicks 写入 mModNewspaperRageTicks（瞬态、不存档）；Zombie.UpdatePlaying 每逻辑 tick
//   递减，硬控（mChilledCounter/mIceTrapCounter/mButteredCounter > 0）期间暂停递减（被硬控则永远无敌）；
//   Zombie.TakeDamage 在 mModNewspaperRageTicks > 0 时直接返回（免疫伤害）。
// * 缝：破报时本体置 FragileBodyHealth（瞬态标志 mModNewspaperFragile、
//   不存档），单击伤害大于该值时经原版管线直接结算实现秒杀（本体已在脆弱值）；非致命一击先将本体
//   硬化为 RecoveredBodyHealth 再正常结算。
// * 穿透：大嘴花吞食 / 小推车碾压走 DieWithLoot→DieNoLoot，不经 TakeDamage，天然无视无敌帧。
// * 缝（暴怒速度/伤害）：SpeedMultiplier / DamageMultiplier 为可选倍率（null=不修改、保持原版）。速度缝在
//   Zombie.PickRandomSpeed（阅读/行走期捕获 mModNewspaperReadingSpeed，暴怒相位按 倍率 × 阅读步速 重写 mVelX，
//   未捕获阅读步速则保持原版暴怒速度，安全降级）；伤害缝在 Zombie.EatPlant（暴怒相位啃咬伤害 × DamageMultiplier）。
//   两者均按僵尸类型查询胜出条目、未注册时 HasAny 短路。
// * 未注册任何配置时热路径以单个 bool（HasAny）短路，行为与原版完全等价。
// * 单位：InvincibleTicks 为逻辑 tick 计数。逻辑帧率估算约 100 tick/秒（LawnApp.UpdateFrames 的
//   累加器为 100 逻辑帧 / 60 绘制帧、绘制 ≈60fps）；示例"无敌 1.61 秒"折算占位 ≈161 tick，待真机校准。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条报纸僵尸暴怒无敌帧配置。Id 注册前是本地名，Register 返回后是 owner:local。
	/// InvincibleTicks 必填（>0）；FragileBodyHealth / RecoveredBodyHealth / SpeedMultiplier / DamageMultiplier 可选。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModNewspaperRageOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标僵尸类型（ZombieType 枚举值）。当前引擎仅在报纸僵尸破报分支触发；其它类型预留。</summary>
		public int ZombieType = -1;
		/// <summary>破报后无敌窗口时长（逻辑 tick，>0 必填）。硬控期间暂停倒计时。</summary>
		public int InvincibleTicks;
		/// <summary>暴怒后移动速度倍率（相对破报前阅读步速）；null/未设置 = 不修改（保持原版暴怒速度）。设置时须为 >0 的有限值。</summary>
		public float? SpeedMultiplier;
		/// <summary>暴怒后啃咬伤害倍率（相对原版啃咬伤害）；null/未设置 = 不修改（保持原版）。设置时须为 >0 的有限值。</summary>
		public float? DamageMultiplier;
		/// <summary>破报后脆弱本体血量。示例为 270：
		/// 破报后未受到伤害时本体置为此值（单击伤害大于此值经原版管线直接结算，实现秒杀）。</summary>
		public int? FragileBodyHealth;
		/// <summary>脆弱窗口后硬化本体血量（设置时须 >0；null = 不启用）。示例为 720：非致命一击后
		/// 本体先硬化为此值再正常结算（占位解读，见注册表头注释）。</summary>
		public int? RecoveredBodyHealth;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModNewspaperRageRegistry
	{
		private sealed class Entry
		{
			public ModNewspaperRageOverride Definition;
			public int ZombieType;
			public int InvincibleTicks;
			public float? SpeedMultiplier;
			public float? DamageMultiplier;
			public int? FragileBodyHealth;
			public int? RecoveredBodyHealth;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 僵尸类型 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sByType = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册配置；原版缝（破报/受伤）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条报纸僵尸暴怒无敌帧配置。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModNewspaperRageOverride Register(ModNewspaperRageOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Newspaper rage override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Newspaper rage override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Newspaper rage override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Newspaper rage override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ZombieType < 0) throw new ArgumentException("ZombieType cannot be negative", "theOverride");
			if (theOverride.InvincibleTicks <= 0) throw new ArgumentException("InvincibleTicks must be positive", "theOverride");
			if (theOverride.SpeedMultiplier.HasValue)
			{
				float speedMult = theOverride.SpeedMultiplier.Value;
				if (!(speedMult > 0f) || float.IsInfinity(speedMult)) throw new ArgumentException("SpeedMultiplier must be a positive finite value when set", "theOverride");
			}
			if (theOverride.DamageMultiplier.HasValue)
			{
				float damageMult = theOverride.DamageMultiplier.Value;
				if (!(damageMult > 0f) || float.IsInfinity(damageMult)) throw new ArgumentException("DamageMultiplier must be a positive finite value when set", "theOverride");
			}
			if (theOverride.FragileBodyHealth.HasValue && theOverride.FragileBodyHealth.Value <= 0) throw new ArgumentException("FragileBodyHealth must be positive when set", "theOverride");
			if (theOverride.RecoveredBodyHealth.HasValue && theOverride.RecoveredBodyHealth.Value <= 0) throw new ArgumentException("RecoveredBodyHealth must be positive when set", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ZombieType = theOverride.ZombieType;
			entry.InvincibleTicks = theOverride.InvincibleTicks;
			entry.SpeedMultiplier = theOverride.SpeedMultiplier;
			entry.DamageMultiplier = theOverride.DamageMultiplier;
			entry.FragileBodyHealth = theOverride.FragileBodyHealth;
			entry.RecoveredBodyHealth = theOverride.RecoveredBodyHealth;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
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
			ModDiagnostics.Log("NewspaperRage", "registered " + normalizedId + " (type " + entry.ZombieType + ", ticks " + entry.InvincibleTicks + ", speedMult " + (entry.SpeedMultiplier.HasValue ? entry.SpeedMultiplier.Value.ToString() : "-") + ", dmgMult " + (entry.DamageMultiplier.HasValue ? entry.DamageMultiplier.Value.ToString() : "-") + (entry.FragileBodyHealth.HasValue ? ", fragile " + entry.FragileBodyHealth.Value + "->" + (entry.RecoveredBodyHealth.HasValue ? entry.RecoveredBodyHealth.Value.ToString() : "-") : "") + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 僵尸类型→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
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
				if (!next.ContainsKey(entry.ZombieType)) next[entry.ZombieType] = entry;
			}
			sByType = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theZombieType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sByType;
			return snapshot.TryGetValue(theZombieType, out theEntry);
		}

		/// <summary>破报缝：按僵尸类型查询无敌窗口 tick 数；无配置返回 false（theTicks 置 0）。</summary>
		internal static bool TryGetInvincibleTicks(int theZombieType, out int theTicks)
		{
			theTicks = 0;
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return false;
			theTicks = entry.InvincibleTicks;
			return true;
		}

		/// <summary>暴怒速度缝：按僵尸类型查询移动速度倍率；无配置或该条目未设置倍率返回 false（theMultiplier 置 1）。</summary>
		internal static bool TryGetSpeedMultiplier(int theZombieType, out float theMultiplier)
		{
			theMultiplier = 1f;
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return false;
			if (!entry.SpeedMultiplier.HasValue) return false;
			theMultiplier = entry.SpeedMultiplier.Value;
			return true;
		}

		/// <summary>暴怒伤害缝：按僵尸类型查询啃咬伤害倍率；无配置或该条目未设置倍率返回 false（theMultiplier 置 1）。</summary>
		internal static bool TryGetDamageMultiplier(int theZombieType, out float theMultiplier)
		{
			theMultiplier = 1f;
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return false;
			if (!entry.DamageMultiplier.HasValue) return false;
			theMultiplier = entry.DamageMultiplier.Value;
			return true;
		}

		/// <summary>破报后脆弱本体缝：按僵尸类型查询脆弱/硬化本体血量；无配置或该条目未设置脆弱值返回 false（两值置 0）。</summary>
		internal static bool TryGetFragileBody(int theZombieType, out int theFragile, out int theRecovered)
		{
			theFragile = 0;
			theRecovered = 0;
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return false;
			if (!entry.FragileBodyHealth.HasValue) return false;
			theFragile = entry.FragileBodyHealth.Value;
			theRecovered = entry.RecoveredBodyHealth.HasValue ? entry.RecoveredBodyHealth.Value : 0;
			return true;
		}

		/// <summary>查询某僵尸类型的生效配置（胜出条目）；无配置返回 null。</summary>
		public static ModNewspaperRageOverride GetEffectiveOverride(int theZombieType)
		{
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModNewspaperRageOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModNewspaperRageOverride GetOverrideCore(string theId, string theOwner)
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

		/// <summary>返回全部活动注册定义的副本（按僵尸类型、Id 排序）。</summary>
		public static List<ModNewspaperRageOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModNewspaperRageOverride> all = new List<ModNewspaperRageOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModNewspaperRageOverride a, ModNewspaperRageOverride b)
				{
					int byType = a.ZombieType.CompareTo(b.ZombieType);
					return byType != 0 ? byType : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条配置（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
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
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("NewspaperRage", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部配置（引擎热重载/卸载清理用）；返回移除条数。</summary>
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
			if (count > 0) ModDiagnostics.Log("NewspaperRage", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModZombiePierceRegistry.cs
// ============================================================================
// ============================================================================
// MOD 僵尸穿甲配置注册表
// * 与 ModNewspaperRageRegistry（僵尸暴怒）同约定：owner 作用域、owner:local Id 规范化、
//   Priority 降序/同优先级后注册胜、按 owner 清理；按僵尸类型分桶（同一类型仅胜出条目生效）。
// * 语义：盾与盔同时在场、经正常护甲路由（护盾在场且未被 bit0 绕过）的瞬间伤害大于 ThresholdDamage 时，
//   盔连带打掉（血量清零后 DropHelm、不吸收伤害，粒子/轨道沿用原版），溢出伤害经原版管线直入本体
//   （跳过 TakeHelmDamage）。阈值 1100（铁门血量）为常用示例；引擎本体 270 →
//   引擎一致一击秒杀阈值 = 阈值+270（默认 1370），待真机校准。
// * 占位注记："连带打掉"绑定铁门在场——铁门已破（仅余盔）不触发；本注册表基于现行顺序吸收管线
//   （飞→盾→Hand→盔→Head→本体），在全局防具优先判定开启时仍为例外；
//   坚果保龄球例外归保龄球模式，不建模。
// * 缝：Zombie.TakeDamage——护盾块前捕获 armed 标志（modPierceArmed），quirk 块位于 MOD Hand 拆分与
//   原版盔块之间，均按僵尸类型查询、未注册时 HasAny 短路，行为与原版完全等价。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条僵尸穿甲配置。Id 注册前是本地名，Register 返回后是 owner:local。
	/// ZombieType 必填（>=0）；ThresholdDamage 必填（>0）。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModZombiePierceOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标僵尸类型（ZombieType 枚举值）。示例：ZOMBIE_DOOR（三爷；引擎运行时要求盾+盔同时在场）。</summary>
		public int ZombieType = -1;
		/// <summary>瞬间伤害阈值（>0 必填）。本次瞬间伤害大于阈值时盔连带打掉。示例 = 1100（铁门血量）。</summary>
		public int ThresholdDamage;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModZombiePierceRegistry
	{
		private sealed class Entry
		{
			public ModZombiePierceOverride Definition;
			public int ZombieType;
			public int ThresholdDamage;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 僵尸类型 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sByType = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册配置；原版缝（TakeDamage 穿甲块）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条僵尸穿甲配置。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombiePierceOverride Register(ModZombiePierceOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Pierce override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Pierce override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Pierce override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Pierce override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ZombieType < 0) throw new ArgumentException("ZombieType cannot be negative", "theOverride");
			if (theOverride.ThresholdDamage <= 0) throw new ArgumentException("ThresholdDamage must be positive", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ZombieType = theOverride.ZombieType;
			entry.ThresholdDamage = theOverride.ThresholdDamage;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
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
			ModDiagnostics.Log("ZombiePierce", "registered " + normalizedId + " (type " + entry.ZombieType + ", threshold " + entry.ThresholdDamage + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 僵尸类型→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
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
				if (!next.ContainsKey(entry.ZombieType)) next[entry.ZombieType] = entry;
			}
			sByType = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theZombieType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sByType;
			return snapshot.TryGetValue(theZombieType, out theEntry);
		}

		/// <summary>穿甲缝：按僵尸类型查询瞬间伤害阈值；无配置返回 false（theThreshold 置 0）。</summary>
		internal static bool TryGetThreshold(int theZombieType, out int theThreshold)
		{
			theThreshold = 0;
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return false;
			theThreshold = entry.ThresholdDamage;
			return true;
		}

		/// <summary>查询某僵尸类型的生效配置（胜出条目）；无配置返回 null。</summary>
		public static ModZombiePierceOverride GetEffectiveOverride(int theZombieType)
		{
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombiePierceOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModZombiePierceOverride GetOverrideCore(string theId, string theOwner)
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

		/// <summary>返回全部活动注册定义的副本（按僵尸类型、Id 排序）。</summary>
		public static List<ModZombiePierceOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModZombiePierceOverride> all = new List<ModZombiePierceOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModZombiePierceOverride a, ModZombiePierceOverride b)
				{
					int byType = a.ZombieType.CompareTo(b.ZombieType);
					return byType != 0 ? byType : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条配置（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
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
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ZombiePierce", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部配置（引擎热重载/卸载清理用）；返回移除条数。</summary>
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
			if (count > 0) ModDiagnostics.Log("ZombiePierce", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModArmorPriorityRegistry.cs
// ============================================================================
// ============================================================================
// MOD 防具优先判定注册表
// * 二类防具 = 手持/盾牌类（铁门/报纸/梯子 + MOD Hand 槽），一类防具 = 穿戴/头盔类（铁桶/路障 + MOD Head 槽）。
//   引擎 TakeDamage 管线既有顺序（飞→盾→Hand→盔→Head→本体）已符合二类 > 一类，且后池只接溢出；
//   本注册表不改伤害顺序，只提供两处可选开关：
//   ① BlockChillThroughIntactArmor：被完好防具吸收的冰系伤害不对本体施加减速。
//      黄油/辣椒冰爆/寒冰菇等走直接状态路径，不受本开关影响。
//   ② ArmorBlocksAshInstantKill：灰烬/爆炸不再绕防具即死，改走伤害管线顺序吸收
//      （去掉 bit1 溅射标记，使盾也参与顺序溢出折减；保留 bit4 灰烬死标记）。
//      巨人/BOSS（本体 >= 1800）仍走原版 ApplyBurn 的 18U 早退路径，不受本开关影响。
// * 占位注记：本体存活于灰烬时不进入燃烧死亡相位、不清除冰冻/黄油状态；
//   引擎侧植物无防具槽，"僵尸的攻击优先判定防具"无对应缝。
// * 缝（全部 HasAny 短路，未注册时行为与原版完全等价）：Zombie.TakeHelmDamage（减速缝门控）、
//   Zombie.ApplyBurn（即死门控）、Board.KillAllZombiesInRadius（theBurn=false 标志归一）、
//   Plant.BurnRow（冰爆标志归一）。
// * 全局单一胜出：owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条防具优先判定改造。Id 注册前是本地名，Register 返回后是 owner:local。
	/// 两个开关默认 true；全 false 条目等效 no-op（HasAny 仍为 true）。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModArmorPriorityOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>
		/// 被完好防具吸收的冰系伤害不对本体施加减速。缝：Zombie.TakeHelmDamage。默认 true。
		/// </summary>
		public bool BlockChillThroughIntactArmor = true;
		/// <summary>
		/// 灰烬/爆炸不再绕防具即死，改走伤害管线顺序吸收。
		/// 缝：Zombie.ApplyBurn / Board.KillAllZombiesInRadius（theBurn=false）/ Plant.BurnRow（辣椒冰爆）。默认 true。
		/// </summary>
		public bool ArmorBlocksAshInstantKill = true;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModArmorPriorityRegistry
	{
		private sealed class Entry
		{
			public ModArmorPriorityOverride Definition;
			public bool BlockChill;
			public bool AshBlock;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Entry sEffective;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（减速/灰烬四处）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条防具优先判定改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModArmorPriorityOverride Register(ModArmorPriorityOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("ArmorPriority override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("ArmorPriority override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("ArmorPriority override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("ArmorPriority override Id belongs to another owner; register under your own local name", "theOverride");
			}
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.BlockChill = theOverride.BlockChillThroughIntactArmor;
			entry.AshBlock = theOverride.ArmorBlocksAshInstantKill;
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
			ModDiagnostics.Log("ArmorPriority", "registered " + normalizedId + " (chillBlock " + entry.BlockChill + ", ashBlock " + entry.AshBlock + ", priority " + entry.Priority + ")");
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

		/// <summary>防具优先减速缝：被完好防具吸收的冰系伤害是否不对本体施加减速。无改造返回 false（沿用原版）。</summary>
		internal static bool IsChillBlocked()
		{
			if (!sHasAny) return false;
			Entry entry = sEffective;
			return entry != null && entry.BlockChill;
		}

		/// <summary>防具优先灰烬缝：灰烬/爆炸即死是否改走伤害管线顺序吸收。无改造返回 false（沿用原版即死）。</summary>
		internal static bool IsAshInstantKillBlocked()
		{
			if (!sHasAny) return false;
			Entry entry = sEffective;
			return entry != null && entry.AshBlock;
		}

		/// <summary>
		/// 灰烬伤害标志归一：灰烬缝生效时去掉 bit1（溅射标记——原版 quirk：盾吸收后溢出重置为全额，
		/// 盾不参与顺序溢出折减），使灰烬伤害完整经 盾→盔→本体 顺序吸收；其余位（bit4 灰烬死标记等）保留。
		/// 未生效时原样返回。
		/// </summary>
		internal static uint NormalizeAshFlags(uint theFlags)
		{
			if (IsAshInstantKillBlocked() && (theFlags & 2U) != 0U) return theFlags & ~2U;
			return theFlags;
		}

		/// <summary>查询生效的防具优先判定定义（胜出条目）；无改造返回 null。</summary>
		public static ModArmorPriorityOverride GetEffectiveOverride()
		{
			Entry entry = sEffective;
			return entry != null ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModArmorPriorityOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModArmorPriorityOverride GetOverrideCore(string theId, string theOwner)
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
		public static List<ModArmorPriorityOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModArmorPriorityOverride> all = new List<ModArmorPriorityOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModArmorPriorityOverride a, ModArmorPriorityOverride b)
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
			ModDiagnostics.Log("ArmorPriority", "unregistered " + key);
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
			if (count > 0) ModDiagnostics.Log("ArmorPriority", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModZombieCharmRegistry.cs
// ============================================================================
// ============================================================================
// MOD 僵尸魅惑强化注册表（魅惑瞬间：回满血 / 本体与各防具池加血 / 清减速 / 体型放大）
// * 与 ModZombieStatsRegistry 同约定：owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、
//   快照重建、HasAny 短路、按 owner 清理；按僵尸类型分桶（同一类型仅胜出条目生效）。
// * 匹配：ZombieType = -1 为全局条目（所有僵尸）；ZombieType >= 0 为特化条目（仅该类型精确匹配）。
//   特化条目优先于全局条目（不受 Priority 影响）；同桶内 Priority 降序、同优先级后注册胜。
//   未匹配到特化条目时回退全局条目；两者皆无则 null。
// * 缝（魅惑）：Zombie.StartMindControlled 开头记录 wasMindControlled，在 mMindControlled = true 之后、
//   ZOMBIE_DANCER / ZOMBIE_BACKUP_DANCER 早退之前，仅当 !wasMindControlled 调用 ApplyOnCharm(this)。
//   因此舞王/伴舞同样生效，重复魅惑（已在魅惑状态）不叠加。
// * 效果（均在 ApplyOnCharm 内一次性应用，不做动画/粒子）：
//   ① 加血：对本体与每个"现存"防具池（max > 0 或 health > 0）先 max += bonus、health += bonus（bonus = 0 跳过），
//      若 HealToFull 再 health = max；不存在（max <= 0 且 health <= 0）的池不加、不创建。
//   ② ClearChill：仅当 mChilledCounter > 0 时清零；仅清减速，不清 mIceTrapCounter（冰冻是硬控，不是减速）。
//   ③ ScaleMultiplier：mScaleZombie = min(10, 基准 × 倍率)，基准 = mScaleZombie > 0 ? mScaleZombie : 1f
//      （headless/未初始化对象 mScaleZombie 可能为 0）。
// * 数值由 MOD 注册，引擎不硬编码；示例：回满 + 各血池 +200 + 清减速 + 体型 ×1.3。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条僵尸魅惑强化注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// 至少提供一项有效效果（HealToFull / ClearChill / ScaleMultiplier / 任一加血项 &gt; 0），否则注册被拒绝。
	/// 注册后修改定义对象的字段不会改变已生效效果，更新请重新 Register。
	/// </summary>
	public sealed class ModZombieCharmOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标僵尸类型：-1（默认）= 全局条目（所有僵尸）；&gt;= 0 = 特化条目（仅该 ZombieType 精确匹配）。小于 -1 拒绝。</summary>
		public int ZombieType = -1;
		/// <summary>魅惑时直接回满血（本体与每个现存防具池 health = max，含未加血项带来的提升）；默认 false。</summary>
		public bool HealToFull;
		/// <summary>魅惑时本体血量上限与当前血量同时 + 此值；默认 0（不加）。负值拒绝。</summary>
		public int BodyHealthBonus;
		/// <summary>头盔池（mHelmMaxHealth / mHelmHealth）同时 + 此值；默认 0（不加）。负值拒绝。</summary>
		public int HelmHealthBonus;
		/// <summary>盾牌/手持物池（mShieldMaxHealth / mShieldHealth）同时 + 此值；默认 0（不加）。负值拒绝。</summary>
		public int ShieldHealthBonus;
		/// <summary>飞行物池（mFlyingMaxHealth / mFlyingHealth）同时 + 此值；默认 0（不加）。负值拒绝。</summary>
		public int FlyingHealthBonus;
		/// <summary>魅惑时仅清除减速（mChilledCounter）并刷新动画速度，不清冰 Trap / 黄油；默认 false。</summary>
		public bool ClearChill;
		/// <summary>魅惑时体型倍率（乘当前 mScaleZombie，结果上限 10）；null = 不修改。设置时须为 (0, 10] 内有限值。</summary>
		public float? ScaleMultiplier;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModZombieCharmRegistry
	{
		private sealed class Entry
		{
			public ModZombieCharmOverride Definition;
			public int ZombieType;
			public bool HealToFull;
			public int BodyHealthBonus;
			public int HelmHealthBonus;
			public int ShieldHealthBonus;
			public int FlyingHealthBonus;
			public bool ClearChill;
			public float? ScaleMultiplier;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 特化桶：僵尸类型 → 胜出条目；全局桶：ZombieType = -1 的胜出条目。仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sByType = new Dictionary<int, Entry>();
		private static volatile Entry sGlobal;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册强化；原版缝（Zombie.StartMindControlled）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条僵尸魅惑强化。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombieCharmOverride Register(ModZombieCharmOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Zombie charm override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Zombie charm override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Zombie charm override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Zombie charm override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ZombieType < -1) throw new ArgumentException("ZombieType must be -1 (all zombies) or a non-negative zombie type", "theOverride");
			if (theOverride.BodyHealthBonus < 0) throw new ArgumentException("BodyHealthBonus cannot be negative", "theOverride");
			if (theOverride.HelmHealthBonus < 0) throw new ArgumentException("HelmHealthBonus cannot be negative", "theOverride");
			if (theOverride.ShieldHealthBonus < 0) throw new ArgumentException("ShieldHealthBonus cannot be negative", "theOverride");
			if (theOverride.FlyingHealthBonus < 0) throw new ArgumentException("FlyingHealthBonus cannot be negative", "theOverride");
			if (theOverride.ScaleMultiplier.HasValue)
			{
				float scale = theOverride.ScaleMultiplier.Value;
				if (!(scale > 0f) || float.IsNaN(scale) || float.IsInfinity(scale) || scale > 10f)
					throw new ArgumentException("ScaleMultiplier must be a positive finite value in (0, 10] when set", "theOverride");
			}
			bool hasEffect = theOverride.HealToFull || theOverride.ClearChill || theOverride.ScaleMultiplier.HasValue
				|| theOverride.BodyHealthBonus > 0 || theOverride.HelmHealthBonus > 0
				|| theOverride.ShieldHealthBonus > 0 || theOverride.FlyingHealthBonus > 0;
			if (!hasEffect)
				throw new ArgumentException("At least one charm effect is required (HealToFull / ClearChill / ScaleMultiplier / a positive health bonus)", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ZombieType = theOverride.ZombieType;
			entry.HealToFull = theOverride.HealToFull;
			entry.BodyHealthBonus = theOverride.BodyHealthBonus;
			entry.HelmHealthBonus = theOverride.HelmHealthBonus;
			entry.ShieldHealthBonus = theOverride.ShieldHealthBonus;
			entry.FlyingHealthBonus = theOverride.FlyingHealthBonus;
			entry.ClearChill = theOverride.ClearChill;
			entry.ScaleMultiplier = theOverride.ScaleMultiplier;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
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
			ModDiagnostics.Log("ZombieCharm", "registered " + normalizedId + " (type " + (entry.ZombieType < 0 ? "all" : entry.ZombieType.ToString()) + ", heal " + entry.HealToFull + ", chill " + entry.ClearChill + ", scale " + (entry.ScaleMultiplier.HasValue ? entry.ScaleMultiplier.Value.ToString() : "-") + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 特化桶（僵尸类型→胜出条目）与全局桶（-1→胜出条目），Priority 降序、同优先级注册顺序降序，并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			Entry global = null;
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (entry.ZombieType < 0)
				{
					if (global == null) global = entry;
					continue;
				}
				if (!next.ContainsKey(entry.ZombieType)) next[entry.ZombieType] = entry;
			}
			sByType = next;
			sGlobal = global;
			sHasAny = sById.Count > 0;
		}

		// 匹配：特化条目优先（不受优先级影响），未命中回退全局条目；皆无返回 false。
		private static bool TryGetEntry(int theZombieType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			if (theZombieType >= 0)
			{
				Dictionary<int, Entry> snapshot = sByType;
				if (snapshot.TryGetValue(theZombieType, out theEntry) && theEntry != null) return true;
			}
			theEntry = sGlobal;
			return theEntry != null;
		}

		/// <summary>
		/// 魅惑缝：把匹配的强化一次性应用到刚进入魅惑状态的僵尸（Zombie.StartMindControlled，首次魅惑时调用）。
		/// 只改血量上限/当前血量、mChilledCounter、mScaleZombie；不做动画/粒子。headless/未入盘对象无 mApp/mBoard，安全跳过 UpdateAnimSpeed。
		/// </summary>
		internal static void ApplyOnCharm(Zombie theZombie)
		{
			if (theZombie == null || !sHasAny) return;
			Entry entry;
			if (!TryGetEntry((int)theZombie.mZombieType, out entry) || entry == null) return;
			ApplyPool(ref theZombie.mBodyMaxHealth, ref theZombie.mBodyHealth, entry.BodyHealthBonus, entry.HealToFull);
			ApplyPool(ref theZombie.mHelmMaxHealth, ref theZombie.mHelmHealth, entry.HelmHealthBonus, entry.HealToFull);
			ApplyPool(ref theZombie.mShieldMaxHealth, ref theZombie.mShieldHealth, entry.ShieldHealthBonus, entry.HealToFull);
			ApplyPool(ref theZombie.mFlyingMaxHealth, ref theZombie.mFlyingHealth, entry.FlyingHealthBonus, entry.HealToFull);
			if (entry.ClearChill && theZombie.mChilledCounter > 0)
			{
				theZombie.mChilledCounter = 0;
				// 减速计数清零后刷新动画速度；headless/未入盘对象无 mApp/mBoard，跳过调用以免断言/空引用（计数已清零）。
				if (theZombie.mApp != null && theZombie.mBoard != null) theZombie.UpdateAnimSpeed();
			}
			if (entry.ScaleMultiplier.HasValue)
			{
				// mScaleZombie 可能为 0（未初始化/headless）或异常值：非正值按 1f 基准，结果限制在 10f 内。
				float baseScale = theZombie.mScaleZombie > 0f ? theZombie.mScaleZombie : 1f;
				float scaled = baseScale * entry.ScaleMultiplier.Value;
				theZombie.mScaleZombie = Math.Min(10f, scaled);
			}
		}

		// 单个血量池：不存在（上限与当前血量均 <= 0）时不加血、不创建；bonus > 0 时上限与当前血量同时增加；HealToFull 再回满。
		private static void ApplyPool(ref int theMax, ref int theHealth, int theBonus, bool theHealToFull)
		{
			if (theMax <= 0 && theHealth <= 0) return;
			if (theBonus > 0)
			{
				theMax += theBonus;
				theHealth += theBonus;
			}
			if (theHealToFull) theHealth = theMax;
		}

		/// <summary>查询某僵尸类型的生效强化（先特化桶，后全局桶）；无匹配返回 null。</summary>
		public static ModZombieCharmOverride GetEffectiveOverride(int theZombieType)
		{
			Entry entry;
			if (!TryGetEntry(theZombieType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModZombieCharmOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModZombieCharmOverride GetOverrideCore(string theId, string theOwner)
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

		/// <summary>返回全部活动注册定义的副本（按僵尸类型、Id 排序，全局 -1 在前）。</summary>
		public static List<ModZombieCharmOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModZombieCharmOverride> all = new List<ModZombieCharmOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModZombieCharmOverride a, ModZombieCharmOverride b)
				{
					int byType = a.ZombieType.CompareTo(b.ZombieType);
					return byType != 0 ? byType : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条强化（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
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
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("ZombieCharm", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部强化（引擎热重载/卸载清理用）；返回移除条数。</summary>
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
			if (count > 0) ModDiagnostics.Log("ZombieCharm", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}
