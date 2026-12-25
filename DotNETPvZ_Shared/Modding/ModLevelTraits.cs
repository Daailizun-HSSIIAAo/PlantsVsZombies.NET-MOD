// 关卡总体特性（P2）：一次声明，集中覆盖散落在多处开关的关卡规则。
// 与 ModLevelSpawnApi / ModLevelRegistry 的既有覆盖可叠加；此处仅声明“特性包”，
// 由各游戏生命周期点在 Board 上实际生效，并支持按 levelKey 优先级合并。
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public sealed class ModLevelTraits
	{
		/// <summary>是否自然掉落阳光（null=沿用原版）。</summary>
		public bool? AllowNaturalSun;
		/// <summary>是否生成本行割草机（null=沿用原版）。</summary>
		public bool? AllowLawnMowers;
		/// <summary>是否显示选卡界面（false 等价 SkipSeedSelection）。</summary>
		public bool? AllowSeedSelection;
		/// <summary>是否完全禁止自然出怪（true 等价 SuppressZombieWaves）。</summary>
		public bool? SuppressZombieWaves;
		/// <summary>是否允许使用铲子（null=沿用原版）。</summary>
		public bool? AllowShovel;
		/// <summary>是否使用原版胜负判定（false=仅由自定义胜负条件/特性驱动）。</summary>
		public bool? VanillaWinLose;
		/// <summary>关卡速度倍率（0.25~4，null=1）。</summary>
		public float? GameSpeed;
		/// <summary>开局阳光覆盖（null=沿用原版）。</summary>
		public int? StartingSun;
		/// <summary>自定义胜利条件，逗号分隔全部满足：survive:帧数 / kill:击杀数 / waves:波数。</summary>
		public string CustomWinCondition;
		/// <summary>自定义失败条件，逗号分隔任一满足：kill:植物死亡数 / time:帧数（null=不启用）。</summary>
		public string CustomLoseCondition;
	}

	public static class ModLevelTraitsApi
	{
		private sealed class Entry
		{
			public string OwnerId, LevelKey;
			public ModLevelTraits Traits;
			public int Priority;
			public long Sequence;
		}

		private static readonly object sLock = new object();
		private static readonly List<Entry> sEntries = new List<Entry>();
		private static long sNextSequence;

		// 本关击杀/植物死亡计数（用于 CustomWinCondition/CustomLoseCondition）。
		private static readonly Dictionary<Board, int> sKills = new Dictionary<Board, int>();
		private static readonly Dictionary<Board, int> sPlantDeaths = new Dictionary<Board, int>();
		private static bool sCountersHooked;
		private static void EnsureCounters()
		{
			if (sCountersHooked) return;
			sCountersHooked = true;
			ModLevelEventApi.On(ModLevelEventKind.LevelStarted, delegate(ModLevelFlowContext c)
			{
				Board b = c.Board as Board;
				if (b == null) return;
				lock (sLock) { sKills[b] = 0; sPlantDeaths[b] = 0; }
			});
			ModLevelEventApi.On(ModLevelEventKind.ZombieDied, delegate(ModLevelFlowContext c)
			{
				Board b = c.Board as Board;
				if (b == null) return;
				lock (sLock) { int n; sKills.TryGetValue(b, out n); sKills[b] = n + 1; }
			});
			ModLevelEventApi.On(ModLevelEventKind.PlantDied, delegate(ModLevelFlowContext c)
			{
				Board b = c.Board as Board;
				if (b == null) return;
				lock (sLock) { int n; sPlantDeaths.TryGetValue(b, out n); sPlantDeaths[b] = n + 1; }
			});
		}

		internal static int GetKillCount(Board theBoard)
		{
			if (theBoard == null) return 0;
			lock (sLock) { int n; return sKills.TryGetValue(theBoard, out n) ? n : 0; }
		}

		internal static int GetPlantDeathCount(Board theBoard)
		{
			if (theBoard == null) return 0;
			lock (sLock) { int n; return sPlantDeaths.TryGetValue(theBoard, out n) ? n : 0; }
		}

		/// <summary>按 levelKey 注册特性包；高 priority 覆盖同名字段，同优先级后注册者覆盖先注册者。</summary>
		public static IDisposable SetTraits(string theLevelKey, ModLevelTraits theTraits, int thePriority = 0)
		{
			if (theTraits == null) throw new ArgumentNullException(nameof(theTraits));
			Entry e = new Entry
			{
				OwnerId = ModContext.ResolveSubscriberOwner() ?? "unknown",
				LevelKey = string.IsNullOrWhiteSpace(theLevelKey) ? ModLevelEventApi.AllLevelsKey : theLevelKey.Trim(),
				Traits = theTraits,
				Priority = thePriority,
				Sequence = ++sNextSequence
			};
			lock (sLock) sEntries.Add(e);
			return new DisposableEntry(e);
		}

		private sealed class DisposableEntry : IDisposable
		{
			private readonly Entry mEntry;
			public DisposableEntry(Entry theEntry) { mEntry = theEntry; }
			public void Dispose() { if (mEntry != null) lock (sLock) sEntries.Remove(mEntry); }
		}

		public static bool ClearTraits(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			bool removed;
			lock (sLock)
			{
				removed = false;
				for (int i = sEntries.Count - 1; i >= 0; i--)
					if (string.Equals(sEntries[i].LevelKey, theLevelKey.Trim(), StringComparison.OrdinalIgnoreCase)) { sEntries.RemoveAt(i); removed = true; }
			}
			return removed;
		}

		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = 0;
				for (int i = sEntries.Count - 1; i >= 0; i--)
					if (string.Equals(sEntries[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sEntries.RemoveAt(i); n++; }
				return n;
			}
		}

		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			lock (sLock)
			{
				for (int i = sEntries.Count - 1; i >= 0; i--)
				{
					Type t = sEntries[i].Traits.GetType();
					if (t.Assembly == theAssembly) sEntries.RemoveAt(i);
				}
			}
		}

		/// <summary>按关卡键查询合并后的特性（按 priority 升序、sequence 升序，后者覆盖同名字段）。</summary>
		public static ModLevelTraits GetEffectiveTraits(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return new ModLevelTraits();
			return MergeForLevel(theLevelKey.Trim());
		}

		internal static ModLevelTraits GetEffectiveTraits(Board theBoard)
		{
			string key = ModLevelSpawnApi.GetLevelKeyForBoard(theBoard);
			if (string.IsNullOrEmpty(key)) return new ModLevelTraits();
			return MergeForLevel(key);
		}

		private static ModLevelTraits MergeForLevel(string key)
		{
			Entry[] snapshot;
			lock (sLock)
			{
				List<Entry> list = null;
				for (int i = 0; i < sEntries.Count; i++)
				{
					Entry e = sEntries[i];
					if (!string.Equals(e.LevelKey, ModLevelEventApi.AllLevelsKey, StringComparison.Ordinal)
						&& !string.Equals(e.LevelKey, key, StringComparison.OrdinalIgnoreCase)) continue;
					if (list == null) list = new List<Entry>();
					list.Add(e);
				}
				if (list == null) return new ModLevelTraits();
				list.Sort(delegate(Entry a, Entry b)
				{
					int c = a.Priority.CompareTo(b.Priority);
					return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
				});
				snapshot = list.ToArray();
			}
			ModLevelTraits result = new ModLevelTraits();
			for (int i = 0; i < snapshot.Length; i++)
			{
				ModLevelTraits t = snapshot[i].Traits;
				if (t.AllowNaturalSun.HasValue) result.AllowNaturalSun = t.AllowNaturalSun;
				if (t.AllowLawnMowers.HasValue) result.AllowLawnMowers = t.AllowLawnMowers;
				if (t.AllowSeedSelection.HasValue) result.AllowSeedSelection = t.AllowSeedSelection;
				if (t.SuppressZombieWaves.HasValue) result.SuppressZombieWaves = t.SuppressZombieWaves;
				if (t.AllowShovel.HasValue) result.AllowShovel = t.AllowShovel;
				if (t.VanillaWinLose.HasValue) result.VanillaWinLose = t.VanillaWinLose;
				if (t.GameSpeed.HasValue) result.GameSpeed = t.GameSpeed;
				if (t.StartingSun.HasValue) result.StartingSun = t.StartingSun;
				if (!string.IsNullOrEmpty(t.CustomWinCondition)) result.CustomWinCondition = t.CustomWinCondition;
				if (!string.IsNullOrEmpty(t.CustomLoseCondition)) result.CustomLoseCondition = t.CustomLoseCondition;
			}
			return result;
		}

		internal static bool? AllowNaturalSun(Board theBoard) { return GetEffectiveTraits(theBoard).AllowNaturalSun; }
		internal static bool? AllowLawnMowers(Board theBoard) { return GetEffectiveTraits(theBoard).AllowLawnMowers; }
		internal static bool? AllowShovel(Board theBoard) { return GetEffectiveTraits(theBoard).AllowShovel; }
		internal static bool? VanillaWinLose(Board theBoard) { return GetEffectiveTraits(theBoard).VanillaWinLose; }
		internal static bool? AllowSeedSelection(Board theBoard) { return GetEffectiveTraits(theBoard).AllowSeedSelection; }
		internal static bool? SuppressZombieWaves(Board theBoard) { return GetEffectiveTraits(theBoard).SuppressZombieWaves; }
		internal static int? StartingSun(Board theBoard) { return GetEffectiveTraits(theBoard).StartingSun; }
		internal static float? GameSpeed(Board theBoard) { return GetEffectiveTraits(theBoard).GameSpeed; }

		/// <summary>在 StartLevel 生效一次的开局设置（初始阳光）。</summary>
		internal static void ApplyStartTraits(Board theBoard)
		{
			if (theBoard == null) return;
			ModLevelTraits t = GetEffectiveTraits(theBoard);
			if (t.StartingSun.HasValue)
			{
				theBoard.mSunMoney = Math.Max(0, Math.Min(9990, t.StartingSun.Value));
				ModLevelEventApi.RaiseSunChanged(0, theBoard.mSunMoney);
			}
		}

		internal static void CheckCustomConditions(Board theBoard)
		{
			EnsureCounters();
			if (theBoard == null || theBoard.mLevelComplete || theBoard.mApp == null || theBoard.mApp.mGameScene != GameScenes.SCENE_PLAYING) return;
			ModLevelTraits t = GetEffectiveTraits(theBoard);
			if (!string.IsNullOrEmpty(t.CustomWinCondition) && AllConditionsMet(t.CustomWinCondition, theBoard, true))
			{
				ModLevelFlowContext ctx = new ModLevelFlowContext();
				ctx.Board = theBoard; ctx.LevelKey = ModLevelSpawnApi.GetLevelKeyForBoard(theBoard); ctx.Level = theBoard.mLevel;
				ModLevelFeatureApi.Win(ctx);
				return;
			}
			if (!string.IsNullOrEmpty(t.CustomLoseCondition) && AllConditionsMet(t.CustomLoseCondition, theBoard, false))
			{
				ModLevelFlowContext ctx = new ModLevelFlowContext();
				ctx.Board = theBoard; ctx.LevelKey = ModLevelSpawnApi.GetLevelKeyForBoard(theBoard); ctx.Level = theBoard.mLevel;
				ModLevelFeatureApi.Lose(ctx);
			}
		}

		private static bool AllConditionsMet(string theSpec, Board theBoard, bool theWin)
		{
			string[] parts = theSpec.Split(new char[] { ',', ';', '|', '&' }, StringSplitOptions.RemoveEmptyEntries);
			for (int i = 0; i < parts.Length; i++)
			{
				string[] kv = parts[i].Split(':');
				if (kv.Length != 2) continue;
				int target;
				if (!int.TryParse(kv[1].Trim(), out target)) continue;
				string name = kv[0].Trim().ToLowerInvariant();
				if (name == "survive" && theBoard.mMainCounter < target) return false;
				if (name == "kill" && theWin && GetKillCount(theBoard) < target) return false;
				if (name == "waves" && theBoard.mCurrentWave < target) return false;
				if (!theWin && name == "time" && theBoard.mMainCounter < target) return false;
				if (!theWin && name == "plant" && GetPlantDeathCount(theBoard) < target) return false;
			}
			return true;
		}
	}
}
