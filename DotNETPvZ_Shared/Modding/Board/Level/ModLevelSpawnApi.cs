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
		/// <summary>非负：本规则作用于某一波（0 起始），用于精确出怪列表或逐波点数覆盖。</summary>
		public int WaveIndex = -1;
		/// <summary>非 null：该波精确出怪列表（可含重复类型，保留数量与顺序；空数组=清空该波）。</summary>
		public int[] WaveZombiePlan;
		/// <summary>逐波僵尸点数覆盖（WaveIndex 对应波次）；-1 表示不覆盖，保留引擎计算值。</summary>
		public int WaveZombiePoints = -1;
		/// <summary>逐波精英点数覆盖（WaveIndex 对应波次）；-1 表示不覆盖，保留精英系统比例公式。</summary>
		public int WaveElitePoints = -1;
		/// <summary>非负：关卡总波数覆盖（0=无波次）；仅 WaveCount 字段生效时非 null。</summary>
		public int? WaveCount;
		/// <summary>非 null：僵尸点数公式（作用于当前预算 x；null 表示不覆盖）。</summary>
		public string ZombiePointsFormula;
		/// <summary>非 null：精英点数公式（作用于当前预算 x；null 表示不覆盖）。</summary>
		public string ElitePointsFormula;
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
			public int WaveZombiePoints = -1;
			public int WaveElitePoints = -1;
			public int? WaveCount;
			public string ZombiePointsFormula;
			public string ElitePointsFormula;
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

		private static int ValidateWavePoints(int theValue, string theName)
		{
			if (theValue < -1 || theValue > 100000) throw new ArgumentOutOfRangeException(theName, "点数必须为 -1（不覆盖）或 0..100000，收到: " + theValue);
			return theValue;
		}

		private static string EntryKey(string owner, string levelKey, bool elite) { return owner + "\u0001" + levelKey.ToLowerInvariant() + (elite ? "\u0001E" : "\u0001Z"); }
		private static string AllowedEntryKey(string owner, string levelKey) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001A"; }
		private static string WaveEntryKey(string owner, string levelKey, int waveIndex) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001W" + waveIndex.ToString(System.Globalization.CultureInfo.InvariantCulture); }
		private static string WavePointsEntryKey(string owner, string levelKey, int waveIndex) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001P" + waveIndex.ToString(System.Globalization.CultureInfo.InvariantCulture); }
		private static string WaveCountEntryKey(string owner, string levelKey) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001C"; }
		private static string PointsFormulaEntryKey(string owner, string levelKey) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001F"; }
		private static string WavePointsFormulaEntryKey(string owner, string levelKey, int waveIndex) { return owner + "\u0001" + levelKey.ToLowerInvariant() + "\u0001G" + waveIndex.ToString(System.Globalization.CultureInfo.InvariantCulture); }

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
		/// ID 为已注册僵尸原型命名空间 Id（如 my_mod.elite_guardian / my_mod.elite_captain）；运行时未激活 Id 会被忽略。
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

		/// <summary>
		/// 设置某关卡指定波次（0 起始）的僵尸点数与精英点数预算。
		/// 两项独立：-1 表示不覆盖（保留引擎/精英系统原计算值），>=0 表示显式指定；不能两项同时为 -1。
		/// 僵尸点数直接作为该波随机选怪的预算；精英点数直接作为精英系统（系统1）该波精英预算，不经过比例与倍率换算。
		/// 相同 Owner+关卡+波次再次调用覆盖旧值；不同 MOD 按 Priority、同优先级后注册胜出。
		/// </summary>
		public static ModLevelSpawnRule SetWavePoints(string theLevelKey, int theWaveIndex, int theZombiePoints, int theElitePoints, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			ValidateWaveIndex(theWaveIndex);
			int zombiePoints = ValidateWavePoints(theZombiePoints, nameof(theZombiePoints));
			int elitePoints = ValidateWavePoints(theElitePoints, nameof(theElitePoints));
			if (zombiePoints < 0 && elitePoints < 0) throw new ArgumentException("僵尸点数与精英点数不能同时为 -1", nameof(theZombiePoints));
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Entry e;
				string key = WavePointsEntryKey(owner, levelKey, theWaveIndex);
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.WaveIndex = theWaveIndex;
				e.WaveZombiePoints = zombiePoints; e.WaveElitePoints = elitePoints;
				e.WaveZombiePlan = null; e.ZombieTypes = null; e.AllowedZombieTypes = null; e.EliteTypes = null; e.WaveCount = null;
				Log("SetWavePoints owner=" + owner + " level=" + levelKey + " wave=" + theWaveIndex + " priority=" + priority + " zombiePoints=" + zombiePoints + " elitePoints=" + elitePoints);
				return Snapshot(e);
			}
		}

		/// <summary>
		/// 一次设置某关卡多波的僵尸/精英点数：theZombiePoints[i] / theElitePoints[i] 对应第 i 波（0 起始），-1 表示该分量不覆盖。
		/// 两个数组至少一个非 null；均非 null 时长度必须一致（最多 100 波）。本调用替换此 Owner 在该关卡的全部旧逐波点数覆盖。
		/// </summary>
		public static ModLevelSpawnRule[] SetWavePoints(string theLevelKey, int[] theZombiePoints, int[] theElitePoints, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			if (theZombiePoints == null && theElitePoints == null) throw new ArgumentNullException(nameof(theZombiePoints), "至少需要提供一个点数数组");
			int count = theZombiePoints != null ? theZombiePoints.Length : theElitePoints.Length;
			if (count > 100) throw new ArgumentOutOfRangeException(nameof(theZombiePoints), "波次点数数组长度不能超过 100");
			if (theZombiePoints != null && theElitePoints != null && theZombiePoints.Length != theElitePoints.Length)
				throw new ArgumentException("僵尸点数与精英点数数组长度必须一致", nameof(theElitePoints));
			int[] z = new int[count];
			int[] e = new int[count];
			for (int i = 0; i < count; i++)
			{
				z[i] = theZombiePoints != null ? ValidateWavePoints(theZombiePoints[i], nameof(theZombiePoints)) : -1;
				e[i] = theElitePoints != null ? ValidateWavePoints(theElitePoints[i], nameof(theElitePoints)) : -1;
				if (z[i] < 0 && e[i] < 0) throw new ArgumentException("第 " + i + " 波的僵尸点数与精英点数不能同时为 -1", nameof(theZombiePoints));
			}
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry old = kv.Value;
					if ((old.WaveZombiePoints >= 0 || old.WaveElitePoints >= 0)
						&& string.Equals(old.OwnerId, owner, StringComparison.OrdinalIgnoreCase)
						&& string.Equals(old.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) oldKeys.Add(kv.Key);
				}
				for (int i = 0; i < oldKeys.Count; i++) sEntries.Remove(oldKeys[i]);
				List<ModLevelSpawnRule> result = new List<ModLevelSpawnRule>();
				for (int i = 0; i < count; i++)
				{
					Entry entry = new Entry { OwnerId = owner, LevelKey = levelKey, Priority = priority, Sequence = ++sNextSequence, WaveIndex = i, WaveZombiePoints = z[i], WaveElitePoints = e[i] };
					sEntries[WavePointsEntryKey(owner, levelKey, i)] = entry;
					result.Add(Snapshot(entry));
				}
				Log("SetWavePoints batch owner=" + owner + " level=" + levelKey + " priority=" + priority + " waves=" + result.Count);
				return result.ToArray();
			}
		}

		/// <summary>移除本 MOD 对某关卡某一波的僵尸/精英点数覆盖。</summary>
		public static bool ClearWavePoints(string theLevelKey, int theWaveIndex)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey) || theWaveIndex < 0 || theWaveIndex >= 100) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			string key = WavePointsEntryKey(owner, theLevelKey.Trim(), theWaveIndex);
			lock (sLock) return sEntries.Remove(key);
		}

		/// <summary>移除本 MOD 对某关卡的全部逐波僵尸/精英点数覆盖，返回移除数量。</summary>
		public static int ClearWavePoints(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return 0;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id; string levelKey = theLevelKey.Trim(); int removed = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry e = kv.Value;
					if ((e.WaveZombiePoints >= 0 || e.WaveElitePoints >= 0)
						&& string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase)
						&& string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++) { sEntries.Remove(keys[i]); removed++; }
			}
			return removed;
		}

		/// <summary>设置某关卡的总波数覆盖（0..100）；用于空白模板等无原版波数定义的关卡。</summary>
		public static ModLevelSpawnRule SetWaveCount(string theLevelKey, int theWaveCount, int priority = 0)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			if (theWaveCount < 0 || theWaveCount > 100) throw new ArgumentOutOfRangeException(nameof(theWaveCount), "总波数必须在 0..100");
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				Entry e;
				string key = WaveCountEntryKey(owner, levelKey);
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.WaveIndex = -1; e.WaveCount = theWaveCount;
				e.WaveZombiePlan = null; e.WaveZombiePoints = -1; e.WaveElitePoints = -1;
				e.ZombieTypes = null; e.AllowedZombieTypes = null; e.EliteTypes = null;
				Log("SetWaveCount owner=" + owner + " level=" + levelKey + " priority=" + priority + " count=" + theWaveCount);
				return Snapshot(e);
			}
		}

		/// <summary>移除本 MOD 对某关卡的总波数覆盖。</summary>
		public static bool ClearWaveCount(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock) return sEntries.Remove(WaveCountEntryKey(owner, theLevelKey.Trim()));
		}

		/// <summary>
		/// 设置某关卡全部波次的僵尸点数 / 精英点数公式（对当前预算 x 做相对变换，例如 "*=4" 或 "x*1.5+3"）。
		/// 支持简写 "+=" "-=" "*=" "/=" "%="，以及表达式变量 x（当前点数，别名 p/zombiePoints/elitepoints）、
		/// w（波次 0 起始）、n（总波数），运算符 + - * / % ( ) 与函数 min/max/clamp/abs/floor/ceil/round。
		/// null 或空白表示该分量不设置；结果四舍五入到非负整数并防溢出。逐波公式优先于关卡级公式。
		/// </summary>
		public static ModLevelSpawnRule SetPointsFormula(string theLevelKey, string theZombiePointsFormula, string theElitePointsFormula, int priority = 0)
		{
			return SetPointsFormulaInternal(theLevelKey, -1, theZombiePointsFormula, theElitePointsFormula, priority, false);
		}

		/// <summary>设置某关卡指定波次（0 起始）的僵尸/精英点数公式；优先于 SetPointsFormula 的关卡级公式。</summary>
		public static ModLevelSpawnRule SetWavePointsFormula(string theLevelKey, int theWaveIndex, string theZombiePointsFormula, string theElitePointsFormula, int priority = 0)
		{
			return SetPointsFormulaInternal(theLevelKey, theWaveIndex, theZombiePointsFormula, theElitePointsFormula, priority, true);
		}

		private static ModLevelSpawnRule SetPointsFormulaInternal(string theLevelKey, int theWaveIndex, string theZombieFormula, string theEliteFormula, int priority, bool perWave)
		{
			string levelKey = NormalizeLevelKey(theLevelKey);
			if (perWave) ValidateWaveIndex(theWaveIndex);
			string zombieFormula = NormalizePointsFormula(theZombieFormula, "theZombiePointsFormula");
			string eliteFormula = NormalizePointsFormula(theEliteFormula, "theElitePointsFormula");
			if (zombieFormula == null && eliteFormula == null) throw new ArgumentException("僵尸点数公式与精英点数公式不能同时为空", "theZombiePointsFormula");
			if (zombieFormula != null) EvaluatePointsFormula(zombieFormula, 1, 0, 1);
			if (eliteFormula != null) EvaluatePointsFormula(eliteFormula, 1, 0, 1);
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				string key = perWave ? WavePointsFormulaEntryKey(owner, levelKey, theWaveIndex) : PointsFormulaEntryKey(owner, levelKey);
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) { e = new Entry { OwnerId = owner, LevelKey = levelKey }; sEntries[key] = e; }
				e.Priority = priority; e.Sequence = ++sNextSequence; e.WaveIndex = theWaveIndex;
				e.ZombiePointsFormula = zombieFormula; e.ElitePointsFormula = eliteFormula;
				e.WaveZombiePlan = null; e.WaveZombiePoints = -1; e.WaveElitePoints = -1; e.WaveCount = null;
				e.ZombieTypes = null; e.AllowedZombieTypes = null; e.EliteTypes = null;
				Log("SetPointsFormula owner=" + owner + " level=" + levelKey + " wave=" + theWaveIndex + " priority=" + priority + " zombie=" + (zombieFormula ?? "-") + " elite=" + (eliteFormula ?? "-"));
				return Snapshot(e);
			}
		}

		private static string NormalizePointsFormula(string theFormula, string theParamName)
		{
			if (theFormula == null) return null;
			string s = theFormula.Trim();
			if (s.Length == 0) return null;
			if (s.Length > 256) throw new ArgumentException("点数公式长度不能超过 256 字符", theParamName);
			int eq = s.IndexOf('=');
			if (eq > 0 && (eq + 1 >= s.Length || s[eq + 1] != '='))
			{
				string lhs = s.Substring(0, eq).Trim().ToLowerInvariant();
				if (lhs == "zombiepoints" || lhs == "zombiepoint" || lhs == "elitepoints" || lhs == "elitepoint" || lhs == "x" || lhs == "p")
				{
					s = s.Substring(eq + 1).Trim();
					if (s.Length == 0) throw new ArgumentException("点数公式缺少右值", theParamName);
				}
			}
			if (s.Length > 2 && char.ToLowerInvariant(s[0]) == 'x'
				&& (s[1] == '*' || s[1] == '+' || s[1] == '-' || s[1] == '/' || s[1] == '%') && s[2] == '=')
				s = s.Substring(1).Trim();
			string[] ops = { "+=", "-=", "*=", "/=", "%=" };
			for (int i = 0; i < ops.Length; i++)
			{
				if (s.StartsWith(ops[i], StringComparison.Ordinal))
				{
					string rhs = s.Substring(ops[i].Length).Trim();
					if (rhs.Length == 0) throw new ArgumentException("点数公式缺少右值: " + s, theParamName);
					return "(x" + ops[i].Substring(0, 1) + "(" + rhs + "))";
				}
			}
			return s;
		}

		/// <summary>求值点数公式：x 为当前点数，w 为波次索引，n 为总波数；返回非负四舍五入整数，非法公式抛 ArgumentException。</summary>
		public static int EvaluatePointsFormula(string theFormula, int theCurrentPoints, int theWaveIndex = 0, int theTotalWaves = 0)
		{
			string expr = NormalizePointsFormula(theFormula, nameof(theFormula));
			if (expr == null) return Math.Max(0, theCurrentPoints);
			PointsFormulaParser parser = new PointsFormulaParser(expr, theCurrentPoints, theWaveIndex, theTotalWaves);
			double value = parser.ParseExpression();
			if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0) return 0;
			double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
			if (rounded >= int.MaxValue) return int.MaxValue;
			return (int)rounded;
		}

		private sealed class PointsFormulaParser
		{
			private readonly string sText;
			private readonly double sX, sW, sN;
			private int sPos, sDepth;
			public PointsFormulaParser(string theText, int theX, int theW, int theN)
			{
				sText = theText; sX = theX; sW = theW; sN = theN;
			}
			public double ParseExpression()
			{
				double v = ParseAddSub();
				SkipSpaces();
				if (sPos < sText.Length) throw new ArgumentException("点数公式存在无法解析的字符（位置 " + sPos + "）: " + sText);
				return v;
			}
			private double ParseAddSub()
			{
				double v = ParseMulDiv();
				while (true)
				{
					SkipSpaces();
					if (sPos >= sText.Length) return v;
					char c = sText[sPos];
					if (c != '+' && c != '-') return v;
					sPos++;
					double rhs = ParseMulDiv();
					v = c == '+' ? v + rhs : v - rhs;
				}
			}
			private double ParseMulDiv()
			{
				double v = ParseUnary();
				while (true)
				{
					SkipSpaces();
					if (sPos >= sText.Length) return v;
					char c = sText[sPos];
					if (c != '*' && c != '/' && c != '%') return v;
					sPos++;
					double rhs = ParseUnary();
					if (c == '*') v *= rhs;
					else if (c == '/') v = rhs == 0.0 ? 0.0 : v / rhs;
					else v = rhs == 0.0 ? 0.0 : v % rhs;
				}
			}
			private double ParseUnary()
			{
				SkipSpaces();
				if (sPos < sText.Length && sText[sPos] == '+') { sPos++; return ParseUnary(); }
				if (sPos < sText.Length && sText[sPos] == '-') { sPos++; return -ParseUnary(); }
				return ParsePrimary();
			}
			private double ParsePrimary()
			{
				SkipSpaces();
				if (sPos >= sText.Length) throw new ArgumentException("点数公式意外结束: " + sText);
				if (++sDepth > 16) throw new ArgumentException("点数公式嵌套过深: " + sText);
				try
				{
					char c = sText[sPos];
					if (c == '(')
					{
						sPos++;
						double v = ParseAddSub();
						SkipSpaces();
						if (sPos >= sText.Length || sText[sPos] != ')') throw new ArgumentException("点数公式缺少右括号: " + sText);
						sPos++;
						return v;
					}
					if ((c >= '0' && c <= '9') || c == '.')
					{
						int start = sPos;
						bool dot = false;
						while (sPos < sText.Length)
						{
							char d = sText[sPos];
							if (d >= '0' && d <= '9') { sPos++; continue; }
							if (d == '.' && !dot) { dot = true; sPos++; continue; }
							break;
						}
						double parsed;
						if (!double.TryParse(sText.Substring(start, sPos - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed))
							throw new ArgumentException("点数公式数字无效: " + sText);
						return parsed;
					}
					if (char.IsLetter(c))
					{
						int start = sPos;
						while (sPos < sText.Length && (char.IsLetterOrDigit(sText[sPos]) || sText[sPos] == '_')) sPos++;
						string name = sText.Substring(start, sPos - start).ToLowerInvariant();
						SkipSpaces();
						if (sPos < sText.Length && sText[sPos] == '(')
						{
							sPos++;
							List<double> args = new List<double>();
							SkipSpaces();
							if (sPos < sText.Length && sText[sPos] == ')') sPos++;
							else
							{
								while (true)
								{
									args.Add(ParseAddSub());
									SkipSpaces();
									if (sPos < sText.Length && sText[sPos] == ',') { sPos++; continue; }
									if (sPos < sText.Length && sText[sPos] == ')') { sPos++; break; }
									throw new ArgumentException("点数公式函数调用格式错误: " + name);
								}
							}
							return CallFunction(name, args);
						}
						if (name == "x" || name == "p" || name == "zombiepoints" || name == "zombiepoint" || name == "elitepoints" || name == "elitepoint") return sX;
						if (name == "w" || name == "wave") return sW;
						if (name == "wave1") return sW + 1.0;
						if (name == "n" || name == "waves") return sN;
						if (name == "t" || name == "progress") return sN > 1.0 ? sW / (sN - 1.0) : 0.0;
						throw new ArgumentException("点数公式未知变量: " + name);
					}
					throw new ArgumentException("点数公式存在无法解析的字符（位置 " + sPos + "）: " + sText);
				}
				finally { sDepth--; }
			}
			private static double CallFunction(string theName, List<double> theArgs)
			{
				switch (theName)
				{
					case "min": if (theArgs.Count == 2) return Math.Min(theArgs[0], theArgs[1]); break;
					case "max": if (theArgs.Count == 2) return Math.Max(theArgs[0], theArgs[1]); break;
					case "clamp": if (theArgs.Count == 3) return Math.Max(theArgs[1], Math.Min(theArgs[2], theArgs[0])); break;
					case "abs": if (theArgs.Count == 1) return Math.Abs(theArgs[0]); break;
					case "floor": if (theArgs.Count == 1) return Math.Floor(theArgs[0]); break;
					case "ceil": if (theArgs.Count == 1) return Math.Ceiling(theArgs[0]); break;
					case "round": if (theArgs.Count == 1) return Math.Round(theArgs[0], MidpointRounding.AwayFromZero); break;
				}
				throw new ArgumentException("点数公式未知函数或参数个数错误: " + theName + "(" + theArgs.Count + ")");
			}
			private void SkipSpaces() { while (sPos < sText.Length && char.IsWhiteSpace(sText[sPos])) sPos++; }
		}

		/// <summary>移除本 MOD 对某关卡的全部点数公式（关卡级与逐波级）。</summary>
		public static bool ClearPointsFormula(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id; string levelKey = theLevelKey.Trim();
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry e = kv.Value;
					if ((e.ZombiePointsFormula != null || e.ElitePointsFormula != null)
						&& string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase)
						&& string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++) sEntries.Remove(keys[i]);
				return keys.Count > 0;
			}
		}

		/// <summary>移除本 MOD 对某关卡指定波次的点数公式。</summary>
		public static bool ClearWavePointsFormula(string theLevelKey, int theWaveIndex)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey) || theWaveIndex < 0 || theWaveIndex >= 100) return false;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock) return sEntries.Remove(WavePointsFormulaEntryKey(owner, theLevelKey.Trim(), theWaveIndex));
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
				bool count = sEntries.Remove(WaveCountEntryKey(owner, levelKey));
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
				{
					Entry e = kv.Value;
					if ((e.WaveZombiePlan != null || e.WaveZombiePoints >= 0 || e.WaveElitePoints >= 0
						|| e.ZombiePointsFormula != null || e.ElitePointsFormula != null)
						&& string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++) sEntries.Remove(keys[i]);
				return a || b || allowed || count || keys.Count > 0;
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

		/// <summary>全部有效覆盖快照（每条对应一种覆盖字段：类型、允许表、精确波次列表、逐波点数或总波数）。</summary>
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
				WaveZombiePlan = e.WaveZombiePlan != null ? (int[])e.WaveZombiePlan.Clone() : null,
				WaveZombiePoints = e.WaveZombiePoints,
				WaveElitePoints = e.WaveElitePoints,
				WaveCount = e.WaveCount,
				ZombiePointsFormula = e.ZombiePointsFormula,
				ElitePointsFormula = e.ElitePointsFormula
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

		private static Entry WinningWavePointsEntryLocked(string levelKey, int waveIndex)
		{
			Entry best = null;
			foreach (KeyValuePair<string, Entry> kv in sEntries)
			{
				Entry e = kv.Value;
				if ((e.WaveZombiePoints < 0 && e.WaveElitePoints < 0) || e.WaveIndex != waveIndex) continue;
				if (!string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		private static Entry WinningWaveCountEntryLocked(string levelKey)
		{
			Entry best = null;
			foreach (KeyValuePair<string, Entry> kv in sEntries)
			{
				Entry e = kv.Value;
				if (e.WaveCount == null || !string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		/// <summary>同一关卡键内解析点数公式：逐波（WaveIndex>=0）优先于关卡级（WaveIndex=-1），同级按 Priority/后注册。</summary>
		private static Entry WinningPointsFormulaEntryLocked(string levelKey, int waveIndex)
		{
			Entry best = null;
			foreach (KeyValuePair<string, Entry> kv in sEntries)
			{
				Entry e = kv.Value;
				if (e.ZombiePointsFormula == null && e.ElitePointsFormula == null) continue;
				if (!string.Equals(e.LevelKey, levelKey, StringComparison.OrdinalIgnoreCase)) continue;
				if (e.WaveIndex >= 0 && (waveIndex < 0 || e.WaveIndex != waveIndex)) continue;
				if (best == null || e.WaveIndex > best.WaveIndex
					|| (e.WaveIndex == best.WaveIndex && (e.Priority > best.Priority
						|| (e.Priority == best.Priority && e.Sequence > best.Sequence)))) best = e;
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

		/// <summary>查询某关卡键、某一波最终生效的僵尸/精英点数覆盖；-1 的分量表示不覆盖。</summary>
		public static bool TryGetEffectiveWavePoints(string theLevelKey, int theWaveIndex, out int theZombiePoints, out int theElitePoints, out string theWinningOwner)
		{
			theZombiePoints = -1; theElitePoints = -1; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey) || theWaveIndex < 0 || theWaveIndex >= 100) return false;
			lock (sLock)
			{
				Entry e = WinningWavePointsEntryLocked(theLevelKey.Trim(), theWaveIndex);
				if (e == null) return false;
				theZombiePoints = e.WaveZombiePoints; theElitePoints = e.WaveElitePoints; theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>查询某关卡键最终生效的总波数覆盖。</summary>
		public static bool TryGetEffectiveWaveCount(string theLevelKey, out int theWaveCount, out string theWinningOwner)
		{
			theWaveCount = 0; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			lock (sLock)
			{
				Entry e = WinningWaveCountEntryLocked(theLevelKey.Trim());
				if (e == null) return false;
				theWaveCount = e.WaveCount.Value; theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>查询某关卡键、某一波最终生效的点数公式（null 分量表示不覆盖）；逐波优先于关卡级。</summary>
		public static bool TryGetEffectivePointsFormula(string theLevelKey, int theWaveIndex, out string theZombieFormula, out string theEliteFormula, out string theWinningOwner)
		{
			theZombieFormula = null; theEliteFormula = null; theWinningOwner = null;
			if (string.IsNullOrWhiteSpace(theLevelKey) || theWaveIndex < -1 || theWaveIndex >= 100) return false;
			lock (sLock)
			{
				Entry e = WinningPointsFormulaEntryLocked(theLevelKey.Trim(), theWaveIndex);
				if (e == null) return false;
				theZombieFormula = e.ZombiePointsFormula; theEliteFormula = e.ElitePointsFormula; theWinningOwner = e.OwnerId; return true;
			}
		}

		/// <summary>按上下文解析点数公式：优先自定义关卡 Id，其次冒险/QuickPlay 关号键，最后 GameMode 键；逐波优先于关卡级。</summary>
		public static bool TryGetPointsFormulaForContext(int theGameMode, int theLevel, string theCustomLevelId, int theWaveIndex, out string theZombieFormula, out string theEliteFormula, out string theWinningOwner)
		{
			theZombieFormula = null; theEliteFormula = null; theWinningOwner = null;
			if (theWaveIndex < -1 || theWaveIndex >= 100) return false;
			lock (sLock)
			{
				foreach (string key in ContextKeys(theGameMode, theLevel, theCustomLevelId))
				{
					Entry e = WinningPointsFormulaEntryLocked(key, theWaveIndex);
					if (e == null) continue;
					theZombieFormula = e.ZombiePointsFormula; theEliteFormula = e.ElitePointsFormula; theWinningOwner = e.OwnerId; return true;
				}
			}
			return false;
		}

		/// <summary>对当前点数应用生效的公式；未命中公式时原样返回。公式可引用 x（当前点数）、w/wave（波次 0 起始）、wave1（1 起始）、n/waves（总波数）、t/progress（进度 0..1）。</summary>
		internal static int ApplyWavePointsFormulaForContext(int theGameMode, int theLevel, string theCustomLevelId, int theWaveIndex, int theTotalWaves, int theCurrentPoints, bool theElite)
		{
			string zf, ef, owner;
			if (!TryGetPointsFormulaForContext(theGameMode, theLevel, theCustomLevelId, theWaveIndex, out zf, out ef, out owner)) return theCurrentPoints;
			string formula = theElite ? ef : zf;
			if (string.IsNullOrEmpty(formula)) return theCurrentPoints;
			int result = EvaluatePointsFormula(formula, theCurrentPoints, theWaveIndex, theTotalWaves);
			Log("ApplyWavePointsFormula owner=" + owner + " wave=" + theWaveIndex + " elite=" + theElite + " from=" + theCurrentPoints + " to=" + result + " formula=" + formula);
			return result;
		}

		/// <summary>公开入口：对某棋盘当前波次的点数应用生效公式（供 elite_waves 等 MOD 对精英预算做相对变换）。</summary>
		public static int ApplyWavePointsFormula(object theBoard, int theWaveIndex, int theCurrentPoints, bool theElite)
		{
			return ApplyWavePointsFormulaForBoard(theBoard as Board, theWaveIndex, theCurrentPoints, theElite);
		}

		internal static int ApplyWavePointsFormulaForBoard(Board theBoard, int theWaveIndex, int theCurrentPoints, bool theElite)
		{
			if (theBoard == null || theBoard.mApp == null) return theCurrentPoints;
			return ApplyWavePointsFormulaForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, ModLevelRegistry.CurrentLevelId,
				theWaveIndex, theBoard.mNumWaves, theCurrentPoints, theElite);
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

		/// <summary>按上下文解析指定波次的僵尸/精英点数覆盖：优先自定义关卡 Id，其次冒险/QuickPlay 关号键，最后 GameMode 键；-1 表示不覆盖。</summary>
		public static bool TryGetWavePointsForContext(int theGameMode, int theLevel, string theCustomLevelId, int theWaveIndex, out int theZombiePoints, out int theElitePoints, out string theWinningOwner)
		{
			theZombiePoints = -1; theElitePoints = -1; theWinningOwner = null;
			if (theWaveIndex < 0 || theWaveIndex >= 100) return false;
			lock (sLock)
			{
				foreach (string key in ContextKeys(theGameMode, theLevel, theCustomLevelId))
				{
					Entry e = WinningWavePointsEntryLocked(key, theWaveIndex);
					if (e == null) continue;
					theZombiePoints = e.WaveZombiePoints; theElitePoints = e.WaveElitePoints; theWinningOwner = e.OwnerId; return true;
				}
			}
			return false;
		}

		/// <summary>按上下文解析本关总波数覆盖：优先自定义关卡 Id，其次冒险/QuickPlay 关号键，最后 GameMode 键。</summary>
		public static bool TryGetWaveCountForContext(int theGameMode, int theLevel, string theCustomLevelId, out int theWaveCount, out string theWinningOwner)
		{
			theWaveCount = 0; theWinningOwner = null;
			lock (sLock)
			{
				foreach (string key in ContextKeys(theGameMode, theLevel, theCustomLevelId))
				{
					Entry e = WinningWaveCountEntryLocked(key);
					if (e == null) continue;
					theWaveCount = e.WaveCount.Value; theWinningOwner = e.OwnerId; return true;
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

		internal static bool TryGetWavePointsForBoard(Board theBoard, int theWaveIndex, out int theZombiePoints, out int theElitePoints, out string theWinningOwner)
		{
			theZombiePoints = -1; theElitePoints = -1; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			string custom = ModLevelRegistry.CurrentLevelId;
			return TryGetWavePointsForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, custom, theWaveIndex, out theZombiePoints, out theElitePoints, out theWinningOwner);
		}

		internal static bool TryGetWaveCountForBoard(Board theBoard, out int theWaveCount, out string theWinningOwner)
		{
			theWaveCount = 0; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			string custom = ModLevelRegistry.CurrentLevelId;
			return TryGetWaveCountForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, custom, out theWaveCount, out theWinningOwner);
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
