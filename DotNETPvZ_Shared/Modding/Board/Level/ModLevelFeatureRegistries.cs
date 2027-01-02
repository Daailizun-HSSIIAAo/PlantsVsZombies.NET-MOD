// ============================================================================
// MOD 关卡特性注册表合集：坟墓模式、锤僵尸模式、出怪时序/无限制出怪。
// 各注册表保持独立类型与独立 owner/优先级/清理语义；本文件仅做物理合并，便于集中维护。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

// ============================================================================
// 源文件：ModGraveModeRegistry.cs
// ============================================================================
// ============================================================================
// MOD 坟墓模式注册表
// * 机制：第一面旗帜波之后每小波在右侧5列长一个墓碑；每旗帜波场上所有已长成墓碑各钻出一个僵尸
//   （普通/路障/铁桶）。全部关卡受此机制影响，但仅一波旗的关卡自然不长墓碑。
// * 右侧5列上限由格位占用自然约束（CanAddGraveStoneAt：水面/占用/坑/梯子均不合格）：
//   长满即停、吞噬后复长，无需显式计数上限；旗帜波不会长墓碑。
// * 关卡例外：泳池场景（含迷雾）与小游戏《植物僵尸》的墓碑不钻僵尸；泳池场景长墓格位自然受限。
// * 指令关闭入口：MasterEnabled 静态总开关（引擎调试按键系统未对 MOD 开放，占位）。
// * 全局单一胜出：owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// * 缝（全部 HasAny 短路，未注册时行为与原版完全等价）：Board.SpawnZombieWave
//   （旗波钻墓 + 终波计数器门控 / 小波右5列长墓）、Board.ModSpawnGraveModeRisers /
//   Board.ModGrowOneGraveStone / Board.ModPickGraveModeRiserType。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条坟墓模式改造。Id 注册前是本地名，Register 返回后是 owner:local。
	/// 三个开关默认 true；全 false 条目等效 no-op（HasAny 仍为 true）。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModGraveModeOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>总开关：关闭时长墓与钻墓均不生效。</summary>
		public bool Enabled = true;
		/// <summary>第一面旗帜波后每小波长一个墓碑。</summary>
		public bool GrowGraves = true;
		/// <summary>每旗帜波场上每个长成的墓碑各钻出一个普僵/路障/铁桶。</summary>
		public bool RiseGraves = true;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModGraveModeRegistry
	{
		/// <summary>
		/// 全局总开关：置 false 后整个机制不生效
		/// （无论是否有注册条目）。引擎调试按键系统未对 MOD 开放，本开关即指令/配置关闭入口（占位）。
		/// </summary>
		public static bool MasterEnabled = true;

		private sealed class Entry
		{
			public ModGraveModeOverride Definition;
			public bool Enabled;
			public bool Grow;
			public bool Rise;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Entry sEffective;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（SpawnZombieWave 两处）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条坟墓模式改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGraveModeOverride Register(ModGraveModeOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("GraveMode override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("GraveMode override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("GraveMode override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("GraveMode override Id belongs to another owner; register under your own local name", "theOverride");
			}
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.Enabled = theOverride.Enabled;
			entry.Grow = theOverride.GrowGraves;
			entry.Rise = theOverride.RiseGraves;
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
			ModDiagnostics.Log("GraveMode", "registered " + normalizedId + " (enabled " + entry.Enabled + ", grow " + entry.Grow + ", rise " + entry.Rise + ", priority " + entry.Priority + ")");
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

		/// <summary>坟墓模式长墓缝：第一面旗帜波后是否每小波长一个墓碑。无改造返回 false（原版不长墓）。</summary>
		internal static bool IsGrowEnabled()
		{
			if (!MasterEnabled || !sHasAny) return false;
			Entry entry = sEffective;
			return entry != null && entry.Enabled && entry.Grow;
		}

		/// <summary>坟墓模式钻墓缝：每旗帜波是否所有墓碑各钻出一个僵尸。无改造返回 false（原版不钻）。</summary>
		internal static bool IsRiseEnabled()
		{
			if (!MasterEnabled || !sHasAny) return false;
			Entry entry = sEffective;
			return entry != null && entry.Enabled && entry.Rise;
		}

		/// <summary>查询生效的坟墓模式定义（胜出条目）；无改造返回 null。</summary>
		public static ModGraveModeOverride GetEffectiveOverride()
		{
			Entry entry = sEffective;
			return entry != null ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGraveModeOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModGraveModeOverride GetOverrideCore(string theId, string theOwner)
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
		public static List<ModGraveModeOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModGraveModeOverride> all = new List<ModGraveModeOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModGraveModeOverride a, ModGraveModeOverride b)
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
			ModDiagnostics.Log("GraveMode", "unregistered " + key);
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
			if (count > 0) ModDiagnostics.Log("GraveMode", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModWhackAZombieRegistry.cs
// ============================================================================
// ============================================================================
// MOD 锤僵尸模式注册表
// * 机制：开局约 20 秒等待（原版 200 tick ≈2 秒，Challenge.StartLevel 锤僵尸分支；仅新开局生效）；
//   每次钻墓事件至少指定数量的墓碑同时钻出（原版基 1、概率驱动 2/3/终波 20；下限先于可用墓碑封顶生效，
//   不足时按实际数降级，0 = 无下限）。墓碑钻后不销毁，可跨事件重复钻出。
// * 关卡范围由引擎 IsWhackAZombieLevel 判定（小游戏《锤僵尸》/ 冒险 2-5 / QUICKPLAY_15）天然覆盖。
// * 全局单一胜出：owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// * 缝（全部 HasAny 短路，未注册时行为与原版完全等价）：Challenge.StartLevel（开局倒计时）、
//   Challenge.WhackAZombieSpawning（钻墓下限定）。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条锤僵尸模式改造。Id 注册前是本地名，Register 返回后是 owner:local。
	/// Enabled 默认 true；关闭时开局等待与双墓碑钻出均回退原版。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModWhackAZombieOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>总开关：关闭时开局等待与双墓碑钻出均不生效（回退原版）。</summary>
		public bool Enabled = true;
		/// <summary>每次钻墓事件的最少墓碑数。默认 2。</summary>
		public int MinRiseGraves = 2;
		/// <summary>开局等待 tick。默认 2000。</summary>
		public int OpeningWaitTicks = 2000;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModWhackAZombieRegistry
	{
		private sealed class Entry
		{
			public ModWhackAZombieOverride Definition;
			public bool Enabled;
			public int MinRise;
			public int OpeningWait;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Entry sEffective;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（StartLevel / WhackAZombieSpawning）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条锤僵尸模式改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModWhackAZombieOverride Register(ModWhackAZombieOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("WhackAZombie override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("WhackAZombie override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("WhackAZombie override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("WhackAZombie override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.MinRiseGraves < 0) throw new ArgumentException("WhackAZombie override MinRiseGraves must be >= 0", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.Enabled = theOverride.Enabled;
			entry.MinRise = theOverride.MinRiseGraves;
			entry.OpeningWait = theOverride.OpeningWaitTicks;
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
			ModDiagnostics.Log("WhackAZombie", "registered " + normalizedId + " (enabled " + entry.Enabled + ", minRise " + entry.MinRise + ", openingWait " + entry.OpeningWait + ", priority " + entry.Priority + ")");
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

		/// <summary>锤僵尸钻墓下限缝：每次钻墓事件的最少墓碑数。无改造/关闭/0 返回 0（原版 num4 基 1）。</summary>
		internal static int ResolveMinRiseGraves()
		{
			if (!sHasAny) return 0;
			Entry entry = sEffective;
			if (entry == null || !entry.Enabled) return 0;
			return entry.MinRise > 0 ? entry.MinRise : 0;
		}

		/// <summary>锤僵尸开局等待缝：开局倒计时 tick。无改造/关闭/<= 0 返回 -1（引擎默认 200 tick）。</summary>
		internal static int ResolveOpeningWaitTicks()
		{
			if (!sHasAny) return -1;
			Entry entry = sEffective;
			if (entry == null || !entry.Enabled || entry.OpeningWait <= 0) return -1;
			return entry.OpeningWait;
		}

		/// <summary>查询生效的锤僵尸模式定义（胜出条目）；无改造返回 null。</summary>
		public static ModWhackAZombieOverride GetEffectiveOverride()
		{
			Entry entry = sEffective;
			return entry != null ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModWhackAZombieOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModWhackAZombieOverride GetOverrideCore(string theId, string theOwner)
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
		public static List<ModWhackAZombieOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModWhackAZombieOverride> all = new List<ModWhackAZombieOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModWhackAZombieOverride a, ModWhackAZombieOverride b)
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
			ModDiagnostics.Log("WhackAZombie", "unregistered " + key);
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
			if (count > 0) ModDiagnostics.Log("WhackAZombie", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModSpawnTimingRegistry.cs
// ============================================================================
// ============================================================================
// MOD 出怪时序注册表
// * 机制：开局首波倒计时覆盖（原版普通关 1800 tick ≈18 秒）；可选取消波次门槛（mFirstAllowedWave
//   首波限制豁免，含生存无尽曲线折减；即"梦幻开局"：不设置部分僵尸的最小允许出现波次）；可选允许超支（僵尸预算上限豁免：直接入选、预算转负即本波结束，
//   槽位上限 MAX_ZOMBIES_IN_WAVE 与 INVALID break 双保险）。
// * 特殊关卡等待由 Challenge.StartLevel 覆盖（晚于 InitZombieWaves）；教学关 2、生存轮间保持原版；
//   锤僵尸约 20 秒由 ModWhackAZombieRegistry 覆盖。
// * 一周目关号解锁门控与本关允许表不受豁免影响；出怪种类沿用原版加权随机池。
// * 全局单一胜出：owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// * 缝（全部 HasAny 短路，未注册时行为与原版完全等价）：Board.InitZombieWaves（首波倒计时）、
//   Board.PickZombieType（波次门槛 + 预算检查两分支）、ModWaveApi 统一选怪。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条出怪时序/无限制出怪改造。Id 注册前是本地名，Register 返回后是 owner:local。
	/// Enabled 默认 true；关闭时三缝均回退原版。
	/// 注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModSpawnTimingOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>总开关：关闭时开局延迟/门槛豁免/超支允许均不生效（回退原版）。</summary>
		public bool Enabled = true;
		/// <summary>开局延迟 tick。默认 200。</summary>
		public int OpeningDelayTicks = 200;
		/// <summary>取消波次门槛（梦幻开局）：开启后原版 mFirstAllowedWave 首波限制不阻选怪（含生存无尽曲线折减）。默认 true。</summary>
		public bool AllowAllWavesFromStart = true;
		/// <summary>无限制出怪（允许超支）：开启后僵尸预算上限不阻选怪，直接入选、预算转负即本波结束。默认 true。</summary>
		public bool UnlimitedBudget = true;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModSpawnTimingRegistry
	{
		private sealed class Entry
		{
			public ModSpawnTimingOverride Definition;
			public bool Enabled;
			public int OpeningDelay;
			public bool NoThreshold;
			public bool Unlimited;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static volatile Entry sEffective;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册改造；原版缝（InitZombieWaves / PickZombieType / ModWaveApi）以此做热路径短路。</summary>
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
		/// 注册或覆盖一条出怪时序/无限制出怪改造。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSpawnTimingOverride Register(ModSpawnTimingOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("SpawnTiming override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("SpawnTiming override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("SpawnTiming override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("SpawnTiming override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.OpeningDelayTicks < 0) throw new ArgumentException("SpawnTiming override OpeningDelayTicks must be >= 0", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.Enabled = theOverride.Enabled;
			entry.OpeningDelay = theOverride.OpeningDelayTicks;
			entry.NoThreshold = theOverride.AllowAllWavesFromStart;
			entry.Unlimited = theOverride.UnlimitedBudget;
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
			ModDiagnostics.Log("SpawnTiming", "registered " + normalizedId + " (enabled " + entry.Enabled + ", openingDelay " + entry.OpeningDelay + ", noThreshold " + entry.NoThreshold + ", unlimited " + entry.Unlimited + ", priority " + entry.Priority + ")");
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

		/// <summary>开局延迟缝：首波倒计时 tick。无改造/关闭/<= 0 返回 -1（引擎默认 1800 tick）。</summary>
		internal static int ResolveOpeningDelayTicks()
		{
			if (!sHasAny) return -1;
			Entry entry = sEffective;
			if (entry == null || !entry.Enabled || entry.OpeningDelay <= 0) return -1;
			return entry.OpeningDelay;
		}

		/// <summary>波次门槛豁免缝：无改造/关闭返回 false（原版 mFirstAllowedWave 限制生效）。</summary>
		internal static bool IsAllWavesAllowedEnabled()
		{
			if (!sHasAny) return false;
			Entry entry = sEffective;
			if (entry == null || !entry.Enabled) return false;
			return entry.NoThreshold;
		}

		/// <summary>无限制出怪（允许超支）缝：无改造/关闭返回 false（原版预算上限生效）。</summary>
		internal static bool IsUnlimitedBudgetEnabled()
		{
			if (!sHasAny) return false;
			Entry entry = sEffective;
			if (entry == null || !entry.Enabled) return false;
			return entry.Unlimited;
		}

		/// <summary>查询生效的出怪时序定义（胜出条目）；无改造返回 null。</summary>
		public static ModSpawnTimingOverride GetEffectiveOverride()
		{
			Entry entry = sEffective;
			return entry != null ? entry.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSpawnTimingOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModSpawnTimingOverride GetOverrideCore(string theId, string theOwner)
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
		public static List<ModSpawnTimingOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModSpawnTimingOverride> all = new List<ModSpawnTimingOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModSpawnTimingOverride a, ModSpawnTimingOverride b)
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
			ModDiagnostics.Log("SpawnTiming", "unregistered " + key);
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
			if (count > 0) ModDiagnostics.Log("SpawnTiming", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}
