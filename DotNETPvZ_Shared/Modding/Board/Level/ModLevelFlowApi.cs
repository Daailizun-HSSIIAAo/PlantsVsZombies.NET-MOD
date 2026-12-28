// 关卡波次时间线 API（P1）：按 levelKey + 波号 + 阶段编排动作。
// 规划阶段顺序（Board.PickZombieWaves）：计算各波基础预算 → 应用关卡僵尸点数倍率 → 原版旗波预置/模式倍率等修正 →
//           点数公式 → SetWavePoints 绝对覆盖 → 选怪填充槽位。
// 运行时顺序：WaveStarted → BeforeSpawn → 按规划槽位刷怪 → AfterSpawn → 波次清空 → WaveCleared + Cleared 动作。
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public static class ModLevelFlowApi
	{
		private sealed class WaveAction
		{
			public string OwnerId;
			public string LevelKey;
			public int Wave = -1; // -1 = 每一波
			public ModWavePhase Phase;
			public Action<ModLevelFlowContext> Action;
			public int Priority;
			public long Sequence;
		}

		private sealed class Subscription : IDisposable
		{
			private readonly WaveAction mEntry;
			public Subscription(WaveAction theEntry) { mEntry = theEntry; }
			public void Dispose() { if (mEntry != null) lock (sLock) sEntries.Remove(mEntry); }
		}

		private static readonly object sLock = new object();
		private static readonly List<WaveAction> sEntries = new List<WaveAction>();
		private static long sNextSequence;

		public static int IsolatedExceptionCount;
		public static int LastFiredCount;

		public static IDisposable OnWave(string theLevelKey, int theWave, ModWavePhase thePhase, Action<ModLevelFlowContext> theAction, int thePriority = 0)
		{
			if (theAction == null) throw new ArgumentNullException(nameof(theAction));
			WaveAction e = new WaveAction
			{
				OwnerId = ModContext.ResolveSubscriberOwner() ?? "unknown",
				LevelKey = string.IsNullOrWhiteSpace(theLevelKey) ? ModLevelEventApi.AllLevelsKey : theLevelKey.Trim(),
				Wave = theWave,
				Phase = thePhase,
				Action = theAction,
				Priority = thePriority,
				Sequence = ++sNextSequence
			};
			lock (sLock) sEntries.Add(e);
			return new Subscription(e);
		}

		public static IDisposable OnEveryWave(string theLevelKey, ModWavePhase thePhase, Action<ModLevelFlowContext> theAction, int thePriority = 0)
		{
			return OnWave(theLevelKey, -1, thePhase, theAction, thePriority);
		}

		public static void ClearLevel(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return;
			lock (sLock)
			{
				for (int i = sEntries.Count - 1; i >= 0; i--)
					if (string.Equals(sEntries[i].LevelKey, theLevelKey.Trim(), StringComparison.OrdinalIgnoreCase)) sEntries.RemoveAt(i);
			}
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
					Delegate d = sEntries[i].Action;
					if (d != null && d.Method != null && d.Method.DeclaringType != null && d.Method.DeclaringType.Assembly == theAssembly) sEntries.RemoveAt(i);
				}
			}
		}

		/// <summary>按当前阶段执行匹配的动作（priority 高者优先，同优先级按注册顺序）。</summary>
		internal static void FireWavePhase(Board theBoard, int theWave, ModWavePhase thePhase)
		{
			if (theBoard == null) return;
			string key = ModLevelSpawnApi.GetLevelKeyForBoard(theBoard);
			if (string.IsNullOrEmpty(key)) key = ModLevelEventApi.AllLevelsKey;
			WaveAction[] snapshot;
			lock (sLock)
			{
				List<WaveAction> list = null;
				for (int i = 0; i < sEntries.Count; i++)
				{
					WaveAction e = sEntries[i];
					if (e.Phase != thePhase) continue;
					if (e.Wave >= 0 && e.Wave != theWave) continue;
					if (!string.Equals(e.LevelKey, ModLevelEventApi.AllLevelsKey, StringComparison.Ordinal)
						&& !string.Equals(e.LevelKey, key, StringComparison.OrdinalIgnoreCase)) continue;
					if (list == null) list = new List<WaveAction>();
					list.Add(e);
				}
				if (list == null) { LastFiredCount = 0; return; }
				list.Sort(delegate(WaveAction a, WaveAction b)
				{
					int c = b.Priority.CompareTo(a.Priority);
					return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
				});
				snapshot = list.ToArray();
			}
			ModLevelFlowContext ctx = null;
			for (int i = 0; i < snapshot.Length; i++)
			{
				WaveAction e = snapshot[i];
				try
				{
					if (ctx == null)
					{
						ctx = new ModLevelFlowContext();
						ctx.Board = theBoard;
						ctx.LevelKey = key;
						ctx.Level = theBoard.mLevel;
						ctx.Wave = theWave;
						ctx.Phase = thePhase;
						ctx.Kind = thePhase == ModWavePhase.Cleared ? ModLevelEventKind.WaveCleared : ModLevelEventKind.WaveStarted;
						ctx.Frame = theBoard.mMainCounter;
					}
					if (!string.IsNullOrEmpty(e.OwnerId) && !string.Equals(e.OwnerId, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerId, null))) e.Action(ctx);
					}
					else e.Action(ctx);
				}
				catch (Exception ex)
				{
					IsolatedExceptionCount++;
					try { ModDiagnostics.Log("ModLevelFlowApi.Isolated", e.OwnerId + "/W" + theWave + "/" + thePhase + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
				}
			}
			LastFiredCount = snapshot.Length;
		}
	}
}
