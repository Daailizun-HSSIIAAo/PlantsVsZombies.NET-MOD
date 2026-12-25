// 水路出怪支持：按原版 ZombieType 或 MOD 僵尸/精英原型配置是否可在泳池行生成、是否仅限泳池行。
// 默认完全沿用原版规则；规则按 Owner 清理，热重载/卸载/提交失败回滚自动撤销。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	/// <summary>一条生效中的水路出怪规则快照。</summary>
	public sealed class ModPoolSpawnRule
	{
		public string OwnerId = string.Empty;
		public int Priority;
		/// <summary>true=这条规则作用于 MOD 原型（含精英/自定义僵尸）；false=作用于原版 ZombieType。</summary>
		public bool IsArchetype;
		/// <summary>IsArchetype=false 时对应的原版类型。</summary>
		public ZombieType VanillaZombieType = ZombieType.ZOMBIE_INVALID;
		/// <summary>IsArchetype=true 时对应的完整原型 Id（owner:local）。</summary>
		public string ArchetypeId = string.Empty;
		/// <summary>是否允许在泳池行生成并进入泳池游泳/涉水状态。</summary>
		public bool AllowInPool;
		/// <summary>是否仅可在泳池行生成（为 true 时自动要求 AllowInPool=true）。</summary>
		public bool PoolOnly;
	}

	/// <summary>
	/// 原版与 MOD 僵尸的水路（泳池行）生成支持 API。
	///
	/// 默认不改变原版逻辑：原版仅普通/路障/铁桶/旗帜/潜水/海豚/植物头等既有类型可走水路，
	/// 其它原版类型不能进入泳池行；MOD 原型默认沿用其宿主基础类型的可水路能力。
	///
	/// 开发者可显式为某个原版 ZombieType、自定义僵尸原型或精英原型设置规则：
	///   ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_DOOR, allowInPool: true);
	///   ModPoolSpawnApi.SetArchetypePoolSupport("my_mod.elite.door", allowInPool: true);
	/// 规则在出怪行选择（Board.PickRowForNewZombie / 波次生成）与僵尸进入泳池判定（Zombie.CheckForPool）
	/// 同时生效；PoolOnly=true 时该类型只会被分配到泳池行，不会出现在陆地行。
	/// 同一目标的规则：Priority 大者优先；同 Priority 后注册者优先。卸载 MOD 时其规则自动清理并恢复下层规则或原版。
	/// </summary>
	public static class ModPoolSpawnApi
	{
		private sealed class Entry
		{
			public string OwnerId;
			public bool IsArchetype;
			public ZombieType VanillaZombieType;
			public string ArchetypeId;
			public bool AllowInPool;
			public bool PoolOnly;
			public int Priority;
			public long Sequence;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static long sNextSequence;

		private static string Owner(Assembly theCallingAssembly)
		{
			ModOwner owner = ModContext.ResolveOwner(theCallingAssembly);
			string ownerId = owner != null ? owner.Id : ModContext.CurrentOwnerId;
			if (string.IsNullOrWhiteSpace(ownerId)) throw new InvalidOperationException("A MOD owner context is required to configure water spawn rules.");
			return ownerId;
		}

		private static ModPoolSpawnRule SetVanillaCore(string theOwner, ZombieType theZombieType, bool allowInPool, bool poolOnly, int priority)
		{
			lock (sLock)
			{
				Entry e = new Entry
				{
					OwnerId = theOwner, IsArchetype = false, VanillaZombieType = theZombieType, ArchetypeId = string.Empty,
					AllowInPool = allowInPool, PoolOnly = poolOnly, Priority = priority, Sequence = ++sNextSequence
				};
				sEntries[VanillaKey(theOwner, theZombieType)] = e;
				return Snapshot(e);
			}
		}

		private static ModZombieArchetypeDefinition ResolveActiveArchetype(string theOwner, string theArchetypeId)
		{
			if (string.IsNullOrWhiteSpace(theArchetypeId)) throw new ArgumentException("Archetype id is required.", nameof(theArchetypeId));
			string raw = theArchetypeId.Trim();
			string fullId = raw.IndexOf(':') >= 0 ? raw : theOwner + ":" + raw;
			int numericId;
			if (!ModContentRegistry.TryGetZombieArchetypeId(fullId, out numericId)) throw new ArgumentException("未注册的僵尸/精英原型: " + theArchetypeId, nameof(theArchetypeId));
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(numericId);
			if (def == null || !def.IsActive) throw new ArgumentException("僵尸/精英原型未启用: " + theArchetypeId, nameof(theArchetypeId));
			return def;
		}

		private static ModPoolSpawnRule SetArchetypeCore(string theOwner, ModZombieArchetypeDefinition theDefinition, bool allowInPool, bool poolOnly, int priority)
		{
			string namespacedId = theDefinition.NamespacedId;
			lock (sLock)
			{
				Entry e = new Entry
				{
					OwnerId = theOwner, IsArchetype = true, VanillaZombieType = ZombieType.ZOMBIE_INVALID, ArchetypeId = namespacedId,
					AllowInPool = allowInPool, PoolOnly = poolOnly, Priority = priority, Sequence = ++sNextSequence
				};
				sEntries[ArchetypeKey(theOwner, namespacedId)] = e;
				return Snapshot(e);
			}
		}

		private static string VanillaKey(string theOwner, ZombieType theZombieType)
		{
			return "V|" + ((int)theZombieType).ToString(CultureInfo.InvariantCulture) + "|" + theOwner;
		}

		private static string ArchetypeKey(string theOwner, string theArchetypeId)
		{
			return "A|" + theArchetypeId.ToLowerInvariant() + "|" + theOwner;
		}

		private static ModPoolSpawnRule Snapshot(Entry e)
		{
			return new ModPoolSpawnRule
			{
				OwnerId = e.OwnerId, Priority = e.Priority, IsArchetype = e.IsArchetype,
				VanillaZombieType = e.VanillaZombieType, ArchetypeId = e.ArchetypeId,
				AllowInPool = e.AllowInPool, PoolOnly = e.PoolOnly
			};
		}

		private static void ValidateVanilla(ZombieType theZombieType)
		{
			int value = (int)theZombieType;
			if (value < (int)ZombieType.ZOMBIE_NORMAL || value >= (int)ZombieType.NUM_ZOMBIE_TYPES)
				throw new ArgumentOutOfRangeException(nameof(theZombieType), "无效的原版 ZombieType: " + theZombieType);
		}

		/// <summary>
		/// 设置一个原版 ZombieType 的水路生成规则（取消注册使用 <see cref="ClearVanillaRule"/>）。
		/// allowInPool=false 可显式禁止原本可走水路的原版类型进入泳池行（恢复原版规则需清除规则）。
		/// poolOnly=true 表示只能生成在泳池行；必须同时 allowInPool=true。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPoolSpawnRule SetVanillaZombiePoolSupport(ZombieType theZombieType, bool allowInPool, bool poolOnly = false, int priority = 0)
		{
			ValidateVanilla(theZombieType);
			if (poolOnly && !allowInPool) throw new ArgumentException("poolOnly=true 需要 allowInPool=true。", nameof(poolOnly));
			return SetVanillaCore(Owner(Assembly.GetCallingAssembly()), theZombieType, allowInPool, poolOnly, priority);
		}

		/// <summary>便捷方法：允许指定原版 ZombieType 在泳池行生成。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPoolSpawnRule AllowVanillaZombieInPool(ZombieType theZombieType, int priority = 0)
		{
			ValidateVanilla(theZombieType);
			return SetVanillaCore(Owner(Assembly.GetCallingAssembly()), theZombieType, true, false, priority);
		}

		/// <summary>清除本 MOD 对某原版 ZombieType 的水路规则，恢复下层规则或原版行为。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool ClearVanillaRule(ZombieType theZombieType)
		{
			ValidateVanilla(theZombieType);
			string owner = Owner(Assembly.GetCallingAssembly());
			lock (sLock) return sEntries.Remove(VanillaKey(owner, theZombieType));
		}

		/// <summary>
		/// 设置自定义僵尸原型 / 精英原型的水路生成规则。原型必须已注册；可传本地 Id（同调用 MOD）或完整 owner:local。
		/// 没有直接规则的自定义/精英子原型会沿 ParentArchetypeId 父链继承最近祖先的规则，仍未找到则沿用宿主基础类型的原版/原版覆盖规则。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPoolSpawnRule SetArchetypePoolSupport(string theArchetypeId, bool allowInPool, bool poolOnly = false, int priority = 0)
		{
			if (poolOnly && !allowInPool) throw new ArgumentException("poolOnly=true 需要 allowInPool=true。", nameof(poolOnly));
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetArchetypeCore(owner, ResolveActiveArchetype(owner, theArchetypeId), allowInPool, poolOnly, priority);
		}

		/// <summary>按引擎分配的数字原型 Id 设置水路规则（内部解析为稳定命名空间 Id 保存）。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPoolSpawnRule SetArchetypePoolSupport(int theArchetypeId, bool allowInPool, bool poolOnly = false, int priority = 0)
		{
			if (poolOnly && !allowInPool) throw new ArgumentException("poolOnly=true 需要 allowInPool=true。", nameof(poolOnly));
			string owner = Owner(Assembly.GetCallingAssembly());
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive || string.IsNullOrEmpty(def.NamespacedId)) throw new ArgumentException("未启用或无效的僵尸原型数字 Id: " + theArchetypeId, nameof(theArchetypeId));
			return SetArchetypeCore(owner, def, allowInPool, poolOnly, priority);
		}

		/// <summary>便捷方法：允许指定自定义僵尸/精英原型在泳池行生成。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPoolSpawnRule AllowArchetypeInPool(string theArchetypeId, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetArchetypeCore(owner, ResolveActiveArchetype(owner, theArchetypeId), true, false, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPoolSpawnRule AllowArchetypeInPool(int theArchetypeId, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive || string.IsNullOrEmpty(def.NamespacedId)) throw new ArgumentException("未启用或无效的僵尸原型数字 Id: " + theArchetypeId, nameof(theArchetypeId));
			return SetArchetypeCore(owner, def, true, false, priority);
		}

		/// <summary>清除本 MOD 对某自定义/精英原型的直接水路规则，恢复父链继承或宿主基础类型规则。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool ClearArchetypeRule(string theArchetypeId)
		{
			if (string.IsNullOrWhiteSpace(theArchetypeId)) return false;
			string owner = Owner(Assembly.GetCallingAssembly());
			string raw = theArchetypeId.Trim();
			string fullId = raw.IndexOf(':') >= 0 ? raw : owner + ":" + raw;
			int id;
			string namespacedId = ModContentRegistry.TryGetZombieArchetypeId(fullId, out id) && ModContentRegistry.GetZombieArchetype(id) != null
				? ModContentRegistry.GetZombieArchetype(id).NamespacedId
				: fullId;
			lock (sLock) return sEntries.Remove(ArchetypeKey(owner, namespacedId));
		}

		/// <summary>移除指定 Owner 的全部水路规则（MOD 卸载/热重载/提交回滚清理），返回移除条数。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
					if (string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++) sEntries.Remove(keys[i]);
				return keys.Count;
			}
		}

		/// <summary>全部直接注册规则的快照（不含继承结果）。</summary>
		public static ModPoolSpawnRule[] GetRules()
		{
			lock (sLock)
			{
				List<Entry> list = new List<Entry>(sEntries.Values);
				list.Sort(delegate(Entry a, Entry b) { return a.Sequence.CompareTo(b.Sequence); });
				ModPoolSpawnRule[] result = new ModPoolSpawnRule[list.Count];
				for (int i = 0; i < list.Count; i++) result[i] = Snapshot(list[i]);
				return result;
			}
		}

		private static Entry WinningVanillaLocked(ZombieType theZombieType)
		{
			Entry best = null;
			foreach (Entry e in sEntries.Values)
			{
				if (e.IsArchetype || e.VanillaZombieType != theZombieType) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		private static Entry WinningArchetypeLocked(string theNamespacedId)
		{
			Entry best = null;
			foreach (Entry e in sEntries.Values)
			{
				if (!e.IsArchetype || !string.Equals(e.ArchetypeId, theNamespacedId, StringComparison.OrdinalIgnoreCase)) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		private static Entry WinningEffectiveArchetypeLocked(int theArchetypeId)
		{
			if (theArchetypeId <= 0) return null;
			HashSet<int> visited = new HashSet<int>();
			int current = theArchetypeId;
			while (current > 0 && visited.Add(current))
			{
				ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(current);
				if (def == null || string.IsNullOrEmpty(def.NamespacedId)) return null;
				Entry direct = WinningArchetypeLocked(def.NamespacedId);
				if (direct != null) return direct;
				string parentId = def.ParentNamespacedId;
				int parentNumeric;
				if (string.IsNullOrEmpty(parentId) || !ModContentRegistry.TryGetZombieArchetypeId(parentId, out parentNumeric) || parentNumeric <= 0) return null;
				current = parentNumeric;
			}
			return null;
		}

		/// <summary>查询某原版 ZombieType 最终生效的直接覆盖规则；没有覆盖返回 false（此时按原版行为）。</summary>
		public static bool TryGetEffectiveVanillaRule(ZombieType theZombieType, out ModPoolSpawnRule theRule)
		{
			theRule = null;
			if ((int)theZombieType < (int)ZombieType.ZOMBIE_NORMAL || (int)theZombieType >= (int)ZombieType.NUM_ZOMBIE_TYPES) return false;
			lock (sLock)
			{
				Entry e = WinningVanillaLocked(theZombieType);
				if (e == null) return false;
				theRule = Snapshot(e);
				return true;
			}
		}

		/// <summary>查询自定义/精英原型最终生效的规则（含父链继承）；没有规则返回 false（此时沿用宿主基础类型规则）。</summary>
		public static bool TryGetEffectiveArchetypeRule(int theArchetypeId, out ModPoolSpawnRule theRule)
		{
			theRule = null;
			lock (sLock)
			{
				Entry e = WinningEffectiveArchetypeLocked(theArchetypeId);
				if (e == null) return false;
				theRule = Snapshot(e);
				return true;
			}
		}

		// ---- 引擎内部查询：默认严格保留原版能力表 ----
		private static bool IsVanillaPoolCapableIntrinsic(ZombieType theZombieType)
		{
			return theZombieType == ZombieType.ZOMBIE_NORMAL || theZombieType == ZombieType.ZOMBIE_TRAFFIC_CONE || theZombieType == ZombieType.ZOMBIE_PAIL
				|| theZombieType == ZombieType.ZOMBIE_FLAG || theZombieType == ZombieType.ZOMBIE_SNORKEL || theZombieType == ZombieType.ZOMBIE_DOLPHIN_RIDER
				|| theZombieType == ZombieType.ZOMBIE_PEA_HEAD || theZombieType == ZombieType.ZOMBIE_WALLNUT_HEAD || theZombieType == ZombieType.ZOMBIE_JALAPENO_HEAD
				|| theZombieType == ZombieType.ZOMBIE_GATLING_HEAD || theZombieType == ZombieType.ZOMBIE_TALLNUT_HEAD;
		}

		private static bool IsVanillaPoolOnlyIntrinsic(ZombieType theZombieType)
		{
			return theZombieType == ZombieType.ZOMBIE_SNORKEL || theZombieType == ZombieType.ZOMBIE_DOLPHIN_RIDER;
		}

		internal static bool CanVanillaZombieSpawnInPool(ZombieType theZombieType)
		{
			lock (sLock)
			{
				Entry e = WinningVanillaLocked(theZombieType);
				if (e != null) return e.AllowInPool;
			}
			return IsVanillaPoolCapableIntrinsic(theZombieType);
		}

		internal static bool IsVanillaZombiePoolOnly(ZombieType theZombieType)
		{
			lock (sLock)
			{
				Entry e = WinningVanillaLocked(theZombieType);
				if (e != null) return e.AllowInPool && e.PoolOnly;
			}
			return IsVanillaPoolOnlyIntrinsic(theZombieType);
		}

		internal static bool CanSpawnInPool(ZombieType theHostZombieType, int theArchetypeId)
		{
			if (theArchetypeId > 0)
			{
				lock (sLock)
				{
					Entry e = WinningEffectiveArchetypeLocked(theArchetypeId);
					if (e != null) return e.AllowInPool;
				}
			}
			return CanVanillaZombieSpawnInPool(theHostZombieType);
		}

		internal static bool IsPoolOnly(ZombieType theHostZombieType, int theArchetypeId)
		{
			if (theArchetypeId > 0)
			{
				lock (sLock)
				{
					Entry e = WinningEffectiveArchetypeLocked(theArchetypeId);
					if (e != null) return e.AllowInPool && e.PoolOnly;
				}
			}
			return IsVanillaZombiePoolOnly(theHostZombieType);
		}

		internal static bool CanZombieEnterPool(Zombie theZombie)
		{
			if (theZombie == null) return false;
			return CanSpawnInPool(theZombie.mZombieType, theZombie.mModZombieDefId);
		}

		/// <summary>
		/// 公开行适配查询：某原型（含精英）按当前水路规则是否可以生成在棋盘指定行。
		/// 供精英出怪/选卡预告等系统在决定把普通僵尸转化为自定义/精英原型前过滤候选项。
		/// 未设置原型规则时沿用其宿主基础类型规则；同时遵循原版行限制（已存在的泳池/屋顶/冰道等条件）。
		/// </summary>
		public static bool CanArchetypeSpawnInRow(object theBoard, int theArchetypeId, int theRow)
		{
			Board board = theBoard as Board;
			if (board == null || theRow < 0 || theRow >= Sexy.Constants.MOD_MAX_GRIDSIZEY) return false;
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive) return false;
			int baseType = ModContentRegistry.GetZombieSpawnBaseType(theArchetypeId);
			if (baseType < 0 || baseType >= (int)ZombieType.NUM_ZOMBIE_TYPES) return false;
			return board.RowCanHaveZombieType(theRow, (ZombieType)baseType, theArchetypeId);
		}
	}
}
