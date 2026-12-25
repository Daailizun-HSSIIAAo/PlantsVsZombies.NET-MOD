// 自定义格子属性行的出怪规则：属性定义决定“带该属性的行默认允许还是默认禁止出怪”，
// 本注册表让开发者按属性和值显式允许/禁止原版 ZombieType、自定义僵尸原型与精英原型。
// 规则按 Owner 归属并随热重载/卸载清理；与 ModPoolSpawnApi 的水路/陆地规则独立叠乘（都必须允许）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	/// <summary>一条自定义格子属性出怪规则快照。</summary>
	public sealed class ModGridZombieRule
	{
		public string OwnerId = string.Empty;
		public string AttributeId = string.Empty;
		/// <summary>0=匹配该属性的任意非零值；非零=仅匹配该属性行实际出现的这个值。</summary>
		public int AttributeValue;
		public bool IsArchetype;
		public ZombieType VanillaZombieType = ZombieType.ZOMBIE_INVALID;
		public string ArchetypeId = string.Empty;
		public bool Allowed;
		public int Priority;
	}

	/// <summary>
	/// 自定义格子/行属性出怪注册 API。
	///
	/// 行上某自定义属性生效（任意列或整行值非零）时，按该属性定义的
	/// <see cref="ModGridAttributeDefinition.DefaultZombieSpawnAllowed"/> 决定未命中规则时的默认结果：
	///   true  = 默认允许出怪，可用 Deny* 排除特定僵尸/原型；
	///   false = 默认禁止出怪，必须用 Allow* 显式注册允许的僵尸/原型。
	///
	/// 规则解析顺序（同一属性、同一非零行值）：
	///   1. 候选僵尸若为自定义/精英原型：原型自身规则 → 沿 ParentArchetypeId 父链规则；
	///   2. 宿主基础 ZombieType 的原版类型规则；
	///   3. 以上都无规则时使用属性的 DefaultZombieSpawnAllowed。
	/// 同一目标层级内 Priority 大者优先；同优先级时指定属性值的规则优先于通配(0)，再按后注册者优先。
	/// 一行有多个自定义属性（或同属性多个不同值）时，必须全部允许。
	/// 规则只影响自然出怪选行；显式按行生成仍由调用者负责。
	/// </summary>
	public static class ModGridSpawnApi
	{
		private sealed class Entry
		{
			public string OwnerId, AttributeId, ArchetypeId;
			public int AttributeValue, Priority;
			public bool IsArchetype, Allowed;
			public ZombieType VanillaZombieType;
			public long Sequence;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static long sNextSequence;

		private static string Owner(Assembly theCallingAssembly)
		{
			ModOwner owner = ModContext.ResolveOwner(theCallingAssembly);
			string ownerId = owner != null ? owner.Id : ModContext.CurrentOwnerId;
			if (string.IsNullOrWhiteSpace(ownerId)) throw new InvalidOperationException("A MOD owner context is required to configure grid attribute spawn rules.");
			return ownerId;
		}

		private static ModGridAttributeDefinition ResolveAttribute(string theOwner, string theAttributeId)
		{
			if (string.IsNullOrWhiteSpace(theAttributeId)) throw new ArgumentException("Grid attribute id is required.", nameof(theAttributeId));
			string raw = theAttributeId.Trim();
			string full = raw.IndexOf(':') >= 0 ? raw : theOwner + ":" + raw;
			ModGridAttributeDefinition def = ModGridApi.FindActiveByNamespacedId(full);
			if (def == null) throw new ArgumentException("未注册或未启用的格子属性: " + theAttributeId, nameof(theAttributeId));
			return def;
		}

		private static ModZombieArchetypeDefinition ResolveArchetype(string theOwner, string theArchetypeId)
		{
			if (string.IsNullOrWhiteSpace(theArchetypeId)) throw new ArgumentException("Archetype id is required.", nameof(theArchetypeId));
			string raw = theArchetypeId.Trim();
			string full = raw.IndexOf(':') >= 0 ? raw : theOwner + ":" + raw;
			int numericId;
			if (!ModContentRegistry.TryGetZombieArchetypeId(full, out numericId)) throw new ArgumentException("未注册的僵尸/精英原型: " + theArchetypeId, nameof(theArchetypeId));
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(numericId);
			if (def == null || !def.IsActive) throw new ArgumentException("僵尸/精英原型未启用: " + theArchetypeId, nameof(theArchetypeId));
			return def;
		}

		private static void ValidateVanillaType(ZombieType theZombieType)
		{
			int v = (int)theZombieType;
			if (v < (int)ZombieType.ZOMBIE_NORMAL || v >= (int)ZombieType.NUM_ZOMBIE_TYPES)
				throw new ArgumentOutOfRangeException(nameof(theZombieType), "无效的原版 ZombieType: " + theZombieType);
		}

		private static void ValidateValue(ModGridAttributeDefinition theAttribute, int theValue)
		{
			if (theValue != 0 && (theValue < theAttribute.MinValue || theValue > theAttribute.MaxValue))
				throw new ArgumentOutOfRangeException(nameof(theValue), "属性值 " + theValue + " 不在 " + theAttribute.NamespacedId + " 的 [" + theAttribute.MinValue + "," + theAttribute.MaxValue + "] 范围内（0 表示通配所有非零值）。");
		}

		private static string RuleKey(string theOwner, string theAttributeId, bool theIsArchetype, string theTarget, int theValue)
		{
			return theOwner + "\u0001" + theAttributeId.ToLowerInvariant() + "\u0001" + (theIsArchetype ? "A|" + theTarget.ToLowerInvariant() : "V|" + theTarget)
				+ "\u0001" + theValue.ToString(CultureInfo.InvariantCulture);
		}

		private static ModGridZombieRule Snapshot(Entry e)
		{
			return new ModGridZombieRule
			{
				OwnerId = e.OwnerId, AttributeId = e.AttributeId, AttributeValue = e.AttributeValue,
				IsArchetype = e.IsArchetype, VanillaZombieType = e.VanillaZombieType, ArchetypeId = e.ArchetypeId,
				Allowed = e.Allowed, Priority = e.Priority
			};
		}

		private static ModGridZombieRule SetVanillaCore(string theOwner, ModGridAttributeDefinition theAttribute, ZombieType theZombieType, bool theAllowed, int theValue, int thePriority)
		{
			ValidateVanillaType(theZombieType);
			ValidateValue(theAttribute, theValue);
			string target = ((int)theZombieType).ToString(CultureInfo.InvariantCulture);
			lock (sLock)
			{
				Entry e = new Entry
				{
					OwnerId = theOwner, AttributeId = theAttribute.NamespacedId, AttributeValue = theValue, IsArchetype = false,
					VanillaZombieType = theZombieType, ArchetypeId = string.Empty, Allowed = theAllowed, Priority = thePriority, Sequence = ++sNextSequence
				};
				sEntries[RuleKey(theOwner, theAttribute.NamespacedId, false, target, theValue)] = e;
				return Snapshot(e);
			}
		}

		private static ModGridZombieRule SetArchetypeCore(string theOwner, ModGridAttributeDefinition theAttribute, ModZombieArchetypeDefinition theArchetype, bool theAllowed, int theValue, int thePriority)
		{
			ValidateValue(theAttribute, theValue);
			lock (sLock)
			{
				Entry e = new Entry
				{
					OwnerId = theOwner, AttributeId = theAttribute.NamespacedId, AttributeValue = theValue, IsArchetype = true,
					VanillaZombieType = ZombieType.ZOMBIE_INVALID, ArchetypeId = theArchetype.NamespacedId, Allowed = theAllowed, Priority = thePriority, Sequence = ++sNextSequence
				};
				sEntries[RuleKey(theOwner, theAttribute.NamespacedId, true, theArchetype.NamespacedId, theValue)] = e;
				return Snapshot(e);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule SetVanillaZombieRule(string theAttributeId, ZombieType theZombieType, bool theAllowed, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetVanillaCore(owner, ResolveAttribute(owner, theAttributeId), theZombieType, theAllowed, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule AllowVanillaZombie(string theAttributeId, ZombieType theZombieType, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetVanillaCore(owner, ResolveAttribute(owner, theAttributeId), theZombieType, true, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule DenyVanillaZombie(string theAttributeId, ZombieType theZombieType, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetVanillaCore(owner, ResolveAttribute(owner, theAttributeId), theZombieType, false, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule SetArchetypeRule(string theAttributeId, string theArchetypeId, bool theAllowed, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetArchetypeCore(owner, ResolveAttribute(owner, theAttributeId), ResolveArchetype(owner, theArchetypeId), theAllowed, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule SetArchetypeRule(string theAttributeId, int theArchetypeId, bool theAllowed, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive || string.IsNullOrEmpty(def.NamespacedId)) throw new ArgumentException("未启用或无效的僵尸原型数字 Id: " + theArchetypeId, nameof(theArchetypeId));
			return SetArchetypeCore(owner, ResolveAttribute(owner, theAttributeId), def, theAllowed, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule AllowArchetype(string theAttributeId, string theArchetypeId, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetArchetypeCore(owner, ResolveAttribute(owner, theAttributeId), ResolveArchetype(owner, theArchetypeId), true, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule AllowArchetype(string theAttributeId, int theArchetypeId, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive || string.IsNullOrEmpty(def.NamespacedId)) throw new ArgumentException("未启用或无效的僵尸原型数字 Id: " + theArchetypeId, nameof(theArchetypeId));
			return SetArchetypeCore(owner, ResolveAttribute(owner, theAttributeId), def, true, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModGridZombieRule DenyArchetype(string theAttributeId, string theArchetypeId, int theAttributeValue = 0, int priority = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			return SetArchetypeCore(owner, ResolveAttribute(owner, theAttributeId), ResolveArchetype(owner, theArchetypeId), false, theAttributeValue, priority);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool ClearVanillaRule(string theAttributeId, ZombieType theZombieType, int theAttributeValue = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			ModGridAttributeDefinition attr = ResolveAttribute(owner, theAttributeId);
			ValidateVanillaType(theZombieType); ValidateValue(attr, theAttributeValue);
			lock (sLock) return sEntries.Remove(RuleKey(owner, attr.NamespacedId, false, ((int)theZombieType).ToString(CultureInfo.InvariantCulture), theAttributeValue));
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool ClearArchetypeRule(string theAttributeId, string theArchetypeId, int theAttributeValue = 0)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			ModGridAttributeDefinition attr = ResolveAttribute(owner, theAttributeId);
			string raw = theArchetypeId == null ? string.Empty : theArchetypeId.Trim();
			string full = raw.IndexOf(':') >= 0 ? raw : owner + ":" + raw;
			int numericId;
			string namespaced = ModContentRegistry.TryGetZombieArchetypeId(full, out numericId) && ModContentRegistry.GetZombieArchetype(numericId) != null
				? ModContentRegistry.GetZombieArchetype(numericId).NamespacedId : full;
			ValidateValue(attr, theAttributeValue);
			lock (sLock) return sEntries.Remove(RuleKey(owner, attr.NamespacedId, true, namespaced, theAttributeValue));
		}

		/// <summary>移除指定 Owner 的全部属性出怪规则（MOD 卸载/热重载/提交回滚自动调用）。</summary>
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

		public static ModGridZombieRule[] GetRules()
		{
			lock (sLock)
			{
				List<Entry> list = new List<Entry>(sEntries.Values);
				list.Sort(delegate(Entry a, Entry b) { return a.Sequence.CompareTo(b.Sequence); });
				ModGridZombieRule[] result = new ModGridZombieRule[list.Count];
				for (int i = 0; i < list.Count; i++) result[i] = Snapshot(list[i]);
				return result;
			}
		}

		private static Entry WinningForTargetLocked(string theAttributeId, int theValue, bool theIsArchetype, string theTarget)
		{
			Entry best = null;
			foreach (Entry e in sEntries.Values)
			{
				if (e.IsArchetype != theIsArchetype || !string.Equals(e.AttributeId, theAttributeId, StringComparison.OrdinalIgnoreCase)) continue;
				if (theIsArchetype) { if (!string.Equals(e.ArchetypeId, theTarget, StringComparison.OrdinalIgnoreCase)) continue; }
				else if ((int)e.VanillaZombieType != int.Parse(theTarget, CultureInfo.InvariantCulture)) continue;
				if (e.AttributeValue != 0 && e.AttributeValue != theValue) continue;
				if (best == null || e.Priority > best.Priority
					|| (e.Priority == best.Priority && (e.AttributeValue != 0) && best.AttributeValue == 0)
					|| (e.Priority == best.Priority && ((e.AttributeValue != 0) == (best.AttributeValue != 0)) && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		private static bool IsAllowedByAttribute(ModGridAttributeDefinition theAttribute, int theValue, ZombieType theHostType, int theArchetypeId)
		{
			if (theValue == 0) return theAttribute.DefaultZombieSpawnAllowed;
			lock (sLock)
			{
				if (theArchetypeId > 0)
				{
					HashSet<int> visited = new HashSet<int>();
					int current = theArchetypeId;
					while (current > 0 && visited.Add(current))
					{
						ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(current);
						if (def == null || string.IsNullOrEmpty(def.NamespacedId)) break;
						Entry direct = WinningForTargetLocked(theAttribute.NamespacedId, theValue, true, def.NamespacedId);
						if (direct != null) return direct.Allowed;
						string parentId = def.ParentNamespacedId;
						int parentNumeric;
						if (string.IsNullOrEmpty(parentId) || !ModContentRegistry.TryGetZombieArchetypeId(parentId, out parentNumeric) || parentNumeric <= 0) break;
						current = parentNumeric;
					}
				}
				Entry hostRule = WinningForTargetLocked(theAttribute.NamespacedId, theValue, false, ((int)theHostType).ToString(CultureInfo.InvariantCulture));
				if (hostRule != null) return hostRule.Allowed;
			}
			return theAttribute.DefaultZombieSpawnAllowed;
		}

		/// <summary>引擎内部：该行所有生效自定义属性是否都允许该宿主/原型生成。</summary>
		internal static bool IsZombieAllowedByRowAttributes(Board theBoard, int theRow, ZombieType theHostType, int theArchetypeId)
		{
			int maxRow = theBoard != null && theBoard.mPlantRow != null
				? Math.Min(Sexy.Constants.MOD_MAX_GRIDSIZEY, theBoard.mPlantRow.Length) : 0;
			if (theRow < 0 || theRow >= maxRow) return false;
			List<KeyValuePair<ModGridAttributeDefinition, int>> values = new List<KeyValuePair<ModGridAttributeDefinition, int>>();
			ModGridApi.CollectRowAttributeValues(theBoard, theRow, values);
			for (int i = 0; i < values.Count; i++)
			{
				ModGridAttributeDefinition attr = values[i].Key;
				int value = values[i].Value;
				// 快速路径：默认允许且没有任何可能命中的显式规则时无需进入规则锁扫描。
				bool mayHaveRules;
				lock (sLock) mayHaveRules = sEntries.Count > 0;
				if (mayHaveRules || !attr.DefaultZombieSpawnAllowed)
				{
					if (!IsAllowedByAttribute(attr, value, theHostType, theArchetypeId)) return false;
				}
			}
			return true;
		}

		/// <summary>查询某属性值下（未命中任意规则时回退属性默认）原版 ZombieType 是否允许生成。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool IsVanillaZombieAllowed(string theAttributeId, int theAttributeValue, ZombieType theZombieType)
		{
			ValidateVanillaType(theZombieType);
			string owner = Owner(Assembly.GetCallingAssembly());
			ModGridAttributeDefinition attr = ResolveAttribute(owner, theAttributeId);
			ValidateValue(attr, theAttributeValue);
			return IsAllowedByAttribute(attr, theAttributeValue, theZombieType, 0);
		}

		/// <summary>查询某属性值下自定义/精英原型是否允许生成（含父原型继承与宿主基础类型规则）。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool IsArchetypeAllowed(string theAttributeId, int theAttributeValue, int theArchetypeId)
		{
			string owner = Owner(Assembly.GetCallingAssembly());
			ModGridAttributeDefinition attr = ResolveAttribute(owner, theAttributeId);
			ValidateValue(attr, theAttributeValue);
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive) return false;
			int baseType = ModContentRegistry.GetZombieSpawnBaseType(theArchetypeId);
			if (baseType < 0 || baseType >= (int)ZombieType.NUM_ZOMBIE_TYPES) return false;
			return IsAllowedByAttribute(attr, theAttributeValue, (ZombieType)baseType, theArchetypeId);
		}

		/// <summary>内部：某宿主/原型是否至少存在一个当前可生成的自然出怪行。</summary>
		internal static bool HasAnySpawnRow(Board theBoard, ZombieType theHostType, int theArchetypeId)
		{
			if (theBoard == null) return false;
			int maxRow = theBoard.mPlantRow != null
				? Math.Min(Sexy.Constants.MOD_MAX_GRIDSIZEY, theBoard.mPlantRow.Length) : 0;
			for (int row = 0; row < maxRow; row++)
				if (theBoard.RowCanHaveZombieType(row, theHostType, theArchetypeId)) return true;
			return false;
		}
	}
}
