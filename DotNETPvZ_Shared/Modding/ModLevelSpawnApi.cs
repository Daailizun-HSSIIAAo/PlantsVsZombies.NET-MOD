// Per-level spawn type overrides: ordinary ZombieType plans and elite archetype allowlists.
// Rules are independent per contribution field, owner-scoped for cleanup, and may target
// both vanilla levels and other MODs' custom levels (no level-owner restriction).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace Lawn.Modding
{
	/// <summary>Snapshot of one per-level spawn contribution (either ZombieTypes or EliteTypes is non-null).</summary>
	public sealed class ModLevelSpawnRule
	{
		public string OwnerId = string.Empty;
		public string LevelKey = string.Empty;
		public int Priority;
		/// <summary>Non-null: this rule replaces the level's ordinary wave zombie types (empty = no regular zombies).</summary>
		public int[] ZombieTypes;
		/// <summary>Non-null: this rule replaces the level's original weighted picker allowed-type table (empty = no randomly picked/forced preplanned zombies).</summary>
		public int[] AllowedZombieTypes;
		/// <summary>Non-null: this rule replaces the level's allowed elite archetype ids (empty = no elites).</summary>
		public string[] EliteTypes;
		/// <summary>非负：本规则是某一波（0 起始）的精确出怪列表。</summary>
		public int WaveIndex = -1;
		/// <summary>非 null：该波精确出怪列表（可含重复类型，保留数量与顺序；空数组=清空该波）。</summary>
		public int[] WaveZombiePlan;
	}

	/// <summary>
	/// Public per-level spawn override registry.
	/// Target keys: any registered/unregistered custom level id, or helper keys from
	/// <see cref="AdventureLevelKey"/>/<see cref="GameModeKey"/>.
	/// Ordinary zombie types and elite type lists resolve independently; among rules for the same
	/// field, higher Priority wins, equal Priority means most recent registration wins.
	/// </summary>
	public static class ModLevelSpawnApi
	{
		public const string AdventureKeyPrefix = "pvz:adventure:";
		public const string GameModeKeyPrefix = "pvz:mode:";

		private sealed class Entry
		{
			public string OwnerId, LevelKey;
			public bool IsElite;
			public int Priority;
			public long Sequence;
			public int[] ZombieTypes;
			public int[] AllowedZombieTypes;
			public string[] EliteTypes;
			public int WaveIndex = -1;
			public int[] WaveZombiePlan;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static long sNextSequence;

		private static void Log(string msg) { try { ModDiagnostics.Log("Spawn", msg); } catch { } }

		/// <summary>原版冒险/QuickPlay 1..50 关键："pvz:adventure:&lt;level&gt;"。</summary>
		public static string AdventureLevelKey(int theLevel)
		{
			if (theLevel < 1 || theLevel > 50) throw new ArgumentOutOfRangeException(nameof(theLevel), "冒险/QuickPlay 关号必须在 1..50");
			return AdventureKeyPrefix + theLevel.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		/// <summary>原版 GameMode 关键："pvz:mode:&lt;GameMode枚举名&gt;"（覆盖该模式关卡；冒险/QuickPlay 更推荐按关号键）。</summary>
		public static string GameModeKey(GameMode theMode)
		{
			if (!Enum.IsDefined(typeof(GameMode), theMode)) throw new ArgumentException("无效的 GameMode: " + theMode, nameof(theMode));
			return GameModeKeyPrefix + theMode.ToString();
		}

		/// <summary>当前棋盘对应的关卡键：自定义关卡返回其注册 Id，原版冒险/QuickPlay 返回 pvz:adventure:level，其它返回 pvz:mode:模式名。</summary>
		public static string GetLevelKeyForBoard(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null || board.mApp == null) return null;
			string custom = ModLevelRegistry.CurrentLevelId;
			if (!string.IsNullOrEmpty(custom)) return custom.Trim();
			GameMode mode = board.mApp.mGameMode;
			if (mode == GameMode.GAMEMODE_ADVENTURE || (mode >= GameMode.GAMEMODE_QUICKPLAY_1 && mode <= GameMode.GAMEMODE_QUICKPLAY_50))
			{
				int lv = Math.Max(1, Math.Min(50, board.mLevel));
				return AdventureLevelKey(lv);
			}
			return GameModeKey(mode);
		}

		private static string NormalizeLevelKey(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) throw new ArgumentException("关卡键不能为空", nameof(theLevelKey));
			return theLevelKey.Trim();
		}

		private static int[] NormalizeZombieTypes(int[] theTypes)
		{
			if (theTypes == null) throw new ArgumentException("ZombieTypes 不能为 null；移除覆盖请用 ClearZombieTypes/ClearLevelOverride", nameof(theTypes));
			List<int> result = new List<int>();
			int max = (int)ZombieType.NUM_ZOMBIE_TYPES;
			for (int i = 0; i < theTypes.Length; i++)
			{
				int v = theTypes[i];
				if (v < 0 || v >= max) throw new ArgumentOutOfRangeException(nameof(theTypes), "出怪类型必须是有效的原版 ZombieType（0..NUM_ZOMBIE_TYPES-1），收到: " + v);
				if (!result.Contains(v)) result.Add(v);
			}
			return result.ToArray();
		}

		private static string[] NormalizeEliteTypes(string[] theIds)
		{
			if (theIds == null) throw new ArgumentException("EliteTypes 不能为 null；移除覆盖请用 ClearEliteTypes/ClearLevelOverride", nameof(theIds));
			List<string> result = new List<string>();
			for (int i = 0; i < theIds.Length; i++)
			{
				string id = (theIds[i] ?? string.Empty).Trim();
				if (id.Length == 0) throw new ArgumentException("EliteTypes 不能包含空 Id", nameof(theIds));
				bool exists = false;
				for (int j = 0; j < result.Count; j++) if (string.Equals(result[j], id, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
				if (!exists) result.Add(id);
			}
			return result.ToArray();
		}

		private static int[] NormalizeExactWavePlan(int[] theTypes)
		{
			if (theTypes == null) throw new ArgumentOutOfRangeException(nameof(theTypes), "精确波次出怪列表不能为 null；清空该波请传空数组");
			if (theTypes.Length > 49) throw new ArgumentOutOfRangeException(nameof(theTypes), "每波精确出怪列表最多 49 个僵尸（预留终止槽位）");
			int max = (int)ZombieType.NUM_ZOMBIE_TYPES;
			int[] result = new int[theTypes.Length];
			for (int i = 0; i < theTypes.Length; i++)
			{
				int v = theTypes[i];
				if (v < 0 || v >= max) throw new ArgumentOutOfRangeException(nameof(theTypes), "出怪类型必须是有效的原版 ZombieType（0..NUM_ZOMBIE_TYPES-1），收到: " + v);
				result[i] = v;
			}
			return result;
		}

		private static void ValidateWaveIndex(int theWaveIndex)
		{
			if (theWaveIndex < 0 || theWaveIndex >= 100) throw new ArgumentOutOfRangeException(nameof(theWaveIndex), "波次索引（0 起始）必须在 0..99");
		}

		private static string EntryKey(string owner, string levelKey, bool elite) { return owner + "\u0001" + levelKey.ToLowerInvariant() + (elite ? "\u0001E" : "\u0001Z"); }
		private static string AllowedEntryKey(string owner, string levelKey) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001A"; }
		private static string WaveEntryKey(string owner, string levelKey, int waveIndex) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001W" + waveIndex.ToString(System.Globalization.CultureInfo.InvariantCulture); }

		/// <summary>
		/// 声明本 MOD 对某关卡普通波次出怪类型的覆盖（替换该关全部预计划普通僵尸类型，替代原关卡模板/原版名单）。
		/// 相同 Owner+关卡再次调用覆盖自己的旧值；传空数组表示该关不生成预计划普通波次（适合纯脚本出怪关）。
		/// Priority 越高越优先；同 Priority 后注册者优先。不同 MOD 可对同一关卡（包括别人的自定义关卡）各自注册。
		/// </summary>
		public static ModLevelSpawnRule SetZombieTypes(string theLevelKey, int[] theZombieTypes, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			int[] types = NormalizeZombieTypes(theZombieTypes);
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Entry e;
				string key = EntryKey(owner, levelKey, false);
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey, IsElite = false }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.ZombieTypes = types; e.EliteTypes = null;
				Log("SetZombieTypes owner=" + owner + " level=" + levelKey + " priority=" + priority + " types=" + types.Length);
				return Snapshot(e);
			}
		}

		/// <summary>
		/// 自定义本关"允许出现的出怪表"：覆盖原版 Board.mZombieAllowed 加权随机候选表，在 Board.PickZombieWaves 规划前生效。
		/// 原版会继续按预算/波次权重从这份表随机选怪；表中未列出的类型不会被随机选中，原版固定插入的预计划僵尸也会被过滤。
		/// 保留原版各波随机数量与预算节奏（不同于 SetZombieTypes 的生成后数量轮转替换，也不同于 SetWaveZombiePlan 的逐波精确列表）。
		/// 自动去重并保存副本；空数组=本关不允许任何普通预计划僵尸。Priority 越高越优先，同优先级后注册者优先。
		/// </summary>
		public static ModLevelSpawnRule SetAllowedZombieTypes(string theLevelKey, int[] theAllowedZombieTypes, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			int[] types = NormalizeZombieTypes(theAllowedZombieTypes);
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Entry e;
				string key = AllowedEntryKey(owner, levelKey);
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey, IsElite = false }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.AllowedZombieTypes = types; e.ZombieTypes = null; e.EliteTypes = null;
				Log("SetAllowedZombieTypes owner=" + owner + " level=" + levelKey + " priority=" + priority + " allowed=" + types.Length);
				return Snapshot(e);
			}
		}

		/// <summary>移除本 MOD 对某关卡的允许出怪表覆盖（恢复下层 MOD 覆盖或原版/模板 mZombieAllowed）。</summary>
		public static bool ClearAllowedZombieTypes(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			string key = AllowedEntryKey(owner, theLevelKey.Trim());
			lock (sLock)
			{
				return sEntries.Remove(key);
			}
		}

		/// <summary>
		/// 声明本 MOD 对某关卡精英怪类型的覆盖（允许池白名单，最高优先级：替换关卡自身 AllowedEliteIds、精英自身规则、config 规则与 default）。
		/// 相同 Owner+关卡再次调用覆盖自己的旧值；空数组=本关禁止所有精英。Priority 越高越优先；同 Priority 后注册者优先。
		/// ID 为已注册僵尸原型命名空间 Id（如 elite_waves.demo_cone / my_mod.elite_captain）；运行时未激活 Id 会被忽略。
		/// </summary>
		public static ModLevelSpawnRule SetEliteTypes(string theLevelKey, string[] theEliteTypeIds, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			string[] ids = NormalizeEliteTypes(theEliteTypeIds);
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Entry e;
				string key = EntryKey(owner, levelKey, true);
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey, IsElite = true }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.EliteTypes = ids; e.ZombieTypes = null;
				Log("SetEliteTypes owner=" + owner + " level=" + levelKey + " priority=" + priority + " elites=" + ids.Length);
				return Snapshot(e);
			}
		}

		/// <summary>
		/// 直接替换某关卡指定波次（0 起始）的完整出怪列表：数组元素顺序和重复次数即实际生成顺序/数量（0..49 个）。
		/// 空数组清空该波；精确波次列表优先于 SetZombieTypes 的类型轮转（无论优先级）。同一 Owner+关卡+波次再次调用替换自己的旧列表；不同 MOD 按 Priority、同优先级后注册胜出。
		/// </summary>
		public static ModLevelSpawnRule SetWaveZombiePlan(string theLevelKey, int theWaveIndex, int[] theZombieTypes, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			ValidateWaveIndex(theWaveIndex);
			int[] plan = NormalizeExactWavePlan(theZombieTypes);
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Entry e;
				string key = WaveEntryKey(owner, levelKey, theWaveIndex);
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.WaveIndex = theWaveIndex; e.WaveZombiePlan = plan; e.ZombieTypes = null; e.EliteTypes = null;
				Log("SetWaveZombiePlan owner=" + owner + " level=" + levelKey + " wave=" + theWaveIndex + " priority=" + priority + " count=" + plan.Length);
				return Snapshot(e);
			}
		}

		/// <summary>
		/// 一次设置某关卡多波精确出怪列表：plans[i] 对应第 i 波（0 起始），null 表示该波不设置精确列表（回落 SetZombieTypes 或原版计划）。
		/// 本调用替换此 Owner 在该关卡的全部旧精确波次列表；返回已设置的非 null 波次规则快照。
		/// </summary>
		public static ModLevelSpawnRule[] SetWaveZombiePlans(string theLevelKey, int[][] theWavePlans, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			if (theWavePlans == null) throw new ArgumentNullException(nameof(theWavePlans));
			if (theWavePlans.Length > 100) throw new ArgumentOutOfRangeException(nameof(theWavePlans), "波次列表长度不能超过 100");
			int[][] prepared = new int[theWavePlans.Length][];
			for (int i = 0; i < theWavePlans.Length; i++) if (theWavePlans[i] != null) prepared[i] = NormalizeExactWavePlan(theWavePlans[i]);
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry old = kv.Value;
					if (old.WaveZombiePlan != null && string.Equals(old.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && string.Equals(old.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) oldKeys.Add(kv.Key);
				}
				for (int i = 0; i < oldKeys.Count; i++) sEntries.Remove(oldKeys[i]);
				List<ModLevelSpawnRule> result = new List<ModLevelSpawnRule>();
				for (int i = 0; i < prepared.Length; i++)
				{
					if (prepared[i] == null) continue;
					Entry e = new Entry { OwnerId = owner, LevelKey = levelKey, Priority = priority, Sequence = ++sNextSequence, WaveIndex = i, WaveZombiePlan = prepared[i] };
					sEntries[WaveEntryKey(owner, levelKey, i)] = e;
					result.Add(Snapshot(e));
				}
				Log("SetWaveZombiePlans owner=" + owner + " level=" + levelKey + " priority=" + priority + " exactWaves=" + result.Count);
				return result.ToArray();
			}
		}

		/// <summary>移除本 MOD 对某关卡某一波的精确出怪列表。</summary>
		public static bool ClearWaveZombiePlan(string theLevelKey, int theWaveIndex)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey) || theWaveIndex < 0 || theWaveIndex >= 100) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id; string key = WaveEntryKey(owner, theLevelKey.Trim(), theWaveIndex);
			lock (sLock) return sEntries.Remove(key);
		}

		/// <summary>移除本 MOD 对某关卡的全部精确波次出怪列表，返回移除数量。</summary>
		public static int ClearWaveZombiePlans(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return 0;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id; string levelKey = theLevelKey.Trim(); int removed = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry e = kv.Value;
					if (e.WaveZombiePlan != null && string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++) { sEntries.Remove(keys[i]); removed++; }
			}
			return removed;
		}

		/// <summary>移除本 MOD 对某关卡的普通出怪类型覆盖（不含精确波次列表，后者用 ClearWaveZombiePlans/ClearLevelOverride）。</summary>
		public static bool ClearZombieTypes(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id; string key = EntryKey(owner, theLevelKey.Trim(), false);
			lock (sLock) return sEntries.Remove(key);
		}

		/// <summary>移除本 MOD 对某关卡的精英类型覆盖。</summary>
		public static bool ClearEliteTypes(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id; string key = EntryKey(owner, theLevelKey.Trim(), true);
			lock (sLock) return sEntries.Remove(key);
		}

		/// <summary>移除本 MOD 对某关卡的全部普通类型、精英类型与精确波次列表覆盖（恢复低优先级 MOD 或关卡自身/原版规则）。</summary>
		public static bool ClearLevelOverride(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			string levelKey = theLevelKey.Trim();
			lock (sLock)
			{
				bool a = sEntries.Remove(EntryKey(owner, levelKey, false));
				bool b = sEntries.Remove(EntryKey(owner, levelKey, true));
				bool allowed = sEntries.Remove(AllowedEntryKey(owner, levelKey));
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry e = kv.Value;
					if (e.WaveZombiePlan != null && string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++) sEntries.Remove(keys[i]);
				return a || b || allowed || keys.Count > 0;
			}
		}

		/// <summary>热重载/卸载清理：移除指定 Owner 的全部关卡类型覆盖，返回移除条目数。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			List<string> keys = new List<string>();
			lock (sLock)
			{
				foreach (KeyValuePair<string, Entry> kv in sEntries) if (string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++) sEntries.Remove(keys[i]);
			}
			return keys.Count;
		}

		/// <summary>全部有效覆盖快照（每条仅 ZombieTypes、AllowedZombieTypes、EliteTypes 或 WaveZombiePlan 之一非 null）。</summary>
		public static ModLevelSpawnRule[] GetRules()
		{
			lock (sLock)
			{
				List<ModLevelSpawnRule> list = new List<ModLevelSpawnRule>();
				foreach (Entry e in sEntries.Values) list.Add(Snapshot(e));
				return list.ToArray();
			}
		}

		private static ModLevelSpawnRule Snapshot(Entry e)
		{
			return new ModLevelSpawnRule
			{
				OwnerId = e.OwnerId, LevelKey = e.LevelKey, Priority = e.Priority,
				ZombieTypes = e.ZombieTypes != null ? (int[])e.ZombieTypes.Clone() : null,
				EliteTypes = e.EliteTypes != null ? (string[])e.EliteTypes.Clone() : null,
				AllowedZombieTypes = e.AllowedZombieTypes != null ? (int[])e.AllowedZombieTypes.Clone() : null,
				WaveIndex = e.WaveIndex,
				WaveZombiePlan = e.WaveZombiePlan != null ? (int[])e.WaveZombiePlan.Clone() : null
			};
		}

		private static Entry WinningEntryLocked(string levelKey, bool elite)
		{
			Entry best = null;
			foreach (KeyValuePair<string, Entry> kv in sEntries)
			{
				Entry e = kv.Value;
				if (!string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (e.WaveZombiePlan != null) continue;
				if (elite && e.EliteTypes == null) continue;
				if (!elite && e.ZombieTypes == null) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		private static Entry WinningWaveEntryLocked(string levelKey, int waveIndex)
		{
			Entry best = null;
			foreach (KeyValuePair<string, Entry> kv in sEntries)
			{
				Entry e = kv.Value;
				if (e.WaveZombiePlan == null || e.WaveIndex != waveIndex) continue;
				if (!string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		private static Entry WinningAllowedEntryLocked(string levelKey)
		{
			Entry best = null;
			foreach (KeyValuePair<string, Entry> kv in sEntries)
			{
				Entry e = kv.Value;
				if (e.AllowedZombieTypes == null || !string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		/// <summary>查询某关卡键最终生效的"允许出怪表"覆盖（原版加权随机候选表）。</summary>
		public static bool TryGetEffectiveAllowedZombieTypes(string theLevelKey, out int[] theAllowedZombieTypes, out string theWinningOwner)
		{
			theAllowedZombieTypes = null; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			lock (sLock)
			{
				Entry e = WinningAllowedEntryLocked(theLevelKey.Trim());
				if (e == null) return false;
				theAllowedZombieTypes = (int[])e.AllowedZombieTypes.Clone(); theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>查询某关卡键、某一波最终生效的精确出怪列表覆盖。</summary>
		public static bool TryGetEffectiveWaveZombiePlan(string theLevelKey, int theWaveIndex, out int[] theZombieTypes, out string theWinningOwner)
		{
			theZombieTypes = null; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey) || theWaveIndex < 0 || theWaveIndex >= 100) return false;
			lock (sLock)
			{
				Entry e = WinningWaveEntryLocked(theLevelKey.Trim(), theWaveIndex);
				if (e == null) return false;
				theZombieTypes = (int[])e.WaveZombiePlan.Clone(); theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>查询某关卡键最终生效的普通出怪类型覆盖（供运行时/调试）。</summary>
		public static bool TryGetEffectiveZombieTypes(string theLevelKey, out int[] theZombieTypes, out string theWinningOwner)
		{
			theZombieTypes = null; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string key = theLevelKey.Trim();
			lock (sLock)
			{
				Entry e = WinningEntryLocked(key, false);
				if (e == null) return false;
				theZombieTypes = (int[])e.ZombieTypes.Clone(); theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>查询某关卡键最终生效的精英类型覆盖（供运行时/调试）。</summary>
		public static bool TryGetEffectiveEliteTypes(string theLevelKey, out string[] theEliteTypeIds, out string theWinningOwner)
		{
			theEliteTypeIds = null; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string key = theLevelKey.Trim();
			lock (sLock)
			{
				Entry e = WinningEntryLocked(key, true);
				if (e == null) return false;
				theEliteTypeIds = (string[])e.EliteTypes.Clone(); theWinningOwner = e.OwnerId; return true;
			}
		}

		private static IEnumerable<string> ContextKeys(int theGameMode, int theLevel, string theCustomLevelId)
		{
			if (!string.IsNullOrWhiteSpace(theCustomLevelId)) yield return theCustomLevelId.Trim();
			GameMode mode = (GameMode)theGameMode;
			if (!Enum.IsDefined(typeof(GameMode), mode)) yield break;
			if ((mode == GameMode.GAMEMODE_ADVENTURE || (mode >= GameMode.GAMEMODE_QUICKPLAY_1 && mode <= GameMode.GAMEMODE_QUICKPLAY_50)) && theLevel >= 1 && theLevel <= 50)
				yield return AdventureLevelKey(theLevel);
			yield return GameModeKey(mode);
		}

		private static Entry WinningForContextLocked(int gameMode, int level, string customLevelId, bool elite)
		{
			foreach (string key in ContextKeys(gameMode, level, customLevelId))
			{
				Entry e = WinningEntryLocked(key, elite);
				if (e != null) return e;
			}
			return null;
		}

		/// <summary>按上下文解析普通出怪类型覆盖：优先自定义关卡 Id，其次原版冒险关号键，最后 GameMode 键。</summary>
		public static bool TryGetZombieTypesForContext(int theGameMode, int theLevel, string theCustomLevelId, out int[] theZombieTypes, out string theWinningOwner)
		{
			theZombieTypes = null; theWinningOwner = null;
			lock (sLock)
			{
				Entry e = WinningForContextLocked(theGameMode, theLevel, theCustomLevelId, false);
				if (e == null) return false;
				theZombieTypes = (int[])e.ZombieTypes.Clone(); theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>按上下文解析精英类型覆盖：优先自定义关卡 Id，其次原版冒险关号键，最后 GameMode 键；供 elite_waves 等运行时调用。</summary>
		public static bool TryGetEliteTypesForContext(int theGameMode, int theLevel, string theCustomLevelId, out string[] theEliteTypeIds, out string theWinningOwner)
		{
			theEliteTypeIds = null; theWinningOwner = null;
			lock (sLock)
			{
				Entry e = WinningForContextLocked(theGameMode, theLevel, theCustomLevelId, true);
				if (e == null) return false;
				theEliteTypeIds = (string[])e.EliteTypes.Clone(); theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>按上下文解析指定波次的精确出怪列表：优先自定义关卡 Id，其次冒险/QuickPlay 关号键，最后 GameMode 键；同键按 Priority/后注册。</summary>
		public static bool TryGetWaveZombiePlanForContext(int theGameMode, int theLevel, string theCustomLevelId, int theWaveIndex, out int[] theZombieTypes, out string theWinningOwner)
		{
			theZombieTypes = null; theWinningOwner = null;
			if (theWaveIndex < 0 || theWaveIndex >= 100) return false;
			lock (sLock)
			{
				foreach (string key in ContextKeys(theGameMode, theLevel, theCustomLevelId))
				{
					Entry e = WinningWaveEntryLocked(key, theWaveIndex);
					if (e == null) continue;
					theZombieTypes = (int[])e.WaveZombiePlan.Clone(); theWinningOwner = e.OwnerId; return true;
				}
			}
			return false;
		}

		/// <summary>按上下文解析本关"允许出怪表"覆盖：优先自定义关卡 Id，其次冒险/QuickPlay 关号键，最后 GameMode 键。</summary>
		public static bool TryGetAllowedZombieTypesForContext(int theGameMode, int theLevel, string theCustomLevelId, out int[] theAllowedZombieTypes, out string theWinningOwner)
		{
			theAllowedZombieTypes = null; theWinningOwner = null;
			lock (sLock)
			{
				foreach (string key in ContextKeys(theGameMode, theLevel, theCustomLevelId))
				{
					Entry e = WinningAllowedEntryLocked(key);
					if (e == null) continue;
					theAllowedZombieTypes = (int[])e.AllowedZombieTypes.Clone(); theWinningOwner = e.OwnerId; return true;
				}
			}
			return false;
		}

		/// <summary>内部/测试：将允许类型列表转为原版 mZombieAllowed 风格的 bool[100] 表。</summary>
		internal static bool[] BuildAllowedZombieTable(int[] theAllowedTypes)
		{
			bool[] table = new bool[100];
			if (theAllowedTypes == null) return table;
			for (int i = 0; i < theAllowedTypes.Length; i++)
			{
				int v = theAllowedTypes[i];
				if (v >= 0 && v < (int)ZombieType.NUM_ZOMBIE_TYPES) table[v] = true;
			}
			return table;
		}

		internal static bool TryGetAllowedZombieTypesForBoard(Board theBoard, out int[] theAllowedZombieTypes, out string theWinningOwner)
		{
			theAllowedZombieTypes = null; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			string custom = ModLevelRegistry.CurrentLevelId;
			return TryGetAllowedZombieTypesForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, custom, out theAllowedZombieTypes, out theWinningOwner);
		}

		internal static bool TryGetZombieTypesForBoard(Board theBoard, out int[] theZombieTypes, out string theWinningOwner)
		{
			theZombieTypes = null; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			string custom = ModLevelRegistry.CurrentLevelId;
			return TryGetZombieTypesForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, custom, out theZombieTypes, out theWinningOwner);
		}

		internal static bool TryGetEliteTypesForBoard(Board theBoard, out string[] theEliteTypeIds, out string theWinningOwner)
		{
			theEliteTypeIds = null; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			string custom = ModLevelRegistry.CurrentLevelId;
			return TryGetEliteTypesForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, custom, out theEliteTypeIds, out theWinningOwner);
		}

		internal static bool TryGetWaveZombiePlanForBoard(Board theBoard, int theWaveIndex, out int[] theZombieTypes, out string theWinningOwner)
		{
			theZombieTypes = null; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			string custom = ModLevelRegistry.CurrentLevelId;
			return TryGetWaveZombiePlanForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, custom, theWaveIndex, out theZombieTypes, out theWinningOwner);
		}

		/// <summary>内部/测试：将一组已计划的普通僵尸类型按覆盖列表重写；保留槽位数，按 (slot + waveIndex) 轮转分配，空列表=清空本波。</summary>
		internal static int[] RewriteWavePlan(int[] theOriginalPlan, int[] theOverrideTypes, int theWaveIndex)
		{
			if (theOverrideTypes == null) return theOriginalPlan != null ? (int[])theOriginalPlan.Clone() : new int[0];
			if (theOverrideTypes.Length == 0) return new int[0];
			int length = theOriginalPlan != null ? theOriginalPlan.Length : 0;
			int[] result = new int[length];
			int offset = ((theWaveIndex % theOverrideTypes.Length) + theOverrideTypes.Length) % theOverrideTypes.Length;
			for (int i = 0; i < length; i++) result[i] = theOverrideTypes[(offset + i) % theOverrideTypes.Length];
			return result;
		}

		/// <summary>内部/测试：单波最终列表优先采用精确列表（higher specificity），否则使用 SetZombieTypes 的轮转重写，否则保留原计划。</summary>
		internal static int[] ResolveWavePlan(int[] theOriginalPlan, int[] theBroadOverrideTypes, int theWaveIndex, int[] theExactPlan)
		{
			if (theExactPlan != null) return (int[])theExactPlan.Clone();
			return RewriteWavePlan(theOriginalPlan, theBroadOverrideTypes, theWaveIndex);
		}
	}
}
