using System;
using System.Collections.Generic;

namespace EliteWaves
{
	internal sealed class EliteWavesWavePlan
	{
		public readonly List<EliteWavesPoolEntry> Selected = new List<EliteWavesPoolEntry>();
		public readonly Dictionary<int, Queue<EliteWavesPoolEntry>> Pending = new Dictionary<int, Queue<EliteWavesPoolEntry>>();
		public int PoolPointsBudget;
		public int Spent;
		public int Remaining;
		public bool Overdraw;
		public bool SafetyAborted;
		public int DiscardedCount;
		public int DiscardedPoints;
	}

	/// <summary>
	/// 系统1：按波次精英编排（纯算法 + 行平衡队列操作；实际 Transform 由 EliteWavesMod 在 ZombieAdded 中执行）。
	/// </summary>
	internal static class EliteWavesSystem1
	{
		/// <summary>按 §6.2 选怪：全池均匀抽、按 Base 原型数量上限、普通模式点数不足重抽/无限制超支即止。</summary>
		public static EliteWavesWavePlan PlanWave(List<EliteWavesPoolEntry> thePool, int[] thePlan, int theBudget, bool theUnlimited, Func<double> nextUnit)
		{
			EliteWavesWavePlan result = new EliteWavesWavePlan();
			result.PoolPointsBudget = Math.Max(0, theBudget);
			result.Remaining = result.PoolPointsBudget;
			if (thePool == null || thePool.Count == 0 || thePlan == null || thePlan.Length == 0) return result;
			Dictionary<int, int> countByBase = new Dictionary<int, int>();
			for (int i = 0; i < thePlan.Length; i++)
			{
				int t = thePlan[i];
				int c;
				countByBase.TryGetValue(t, out c);
				countByBase[t] = c + 1;
			}
			Dictionary<int, int> selectedByBase = new Dictionary<int, int>();
			int remaining = result.Remaining;
			int spent = 0;
			int safety = 0;
			while (safety++ < 1000)
			{
				int minEligiblePoints = int.MaxValue;
				bool anyEligible = false;
				for (int i = 0; i < thePool.Count; i++)
				{
					EliteWavesPoolEntry e = thePool[i];
					int total, selected;
					countByBase.TryGetValue(e.BaseZombieType, out total);
					selectedByBase.TryGetValue(e.BaseZombieType, out selected);
					if (total > 0 && selected < total)
					{
						anyEligible = true;
						if (e.ElitePoints < minEligiblePoints) minEligiblePoints = e.ElitePoints;
					}
				}
				if (!anyEligible) break;
				if (!theUnlimited && minEligiblePoints > remaining) break; // 无论如何抽不完，弃置余额
				int pick = (int)(nextUnit() * thePool.Count);
				if (pick < 0) pick = 0;
				if (pick >= thePool.Count) pick = thePool.Count - 1;
				EliteWavesPoolEntry chosen = thePool[pick];
				int baseCount, already;
				countByBase.TryGetValue(chosen.BaseZombieType, out baseCount);
				selectedByBase.TryGetValue(chosen.BaseZombieType, out already);
				if (baseCount <= 0 || already >= baseCount) continue; // 原型不在本波或数量已满 → 重抽
				if (chosen.ElitePoints <= remaining)
				{
					remaining -= chosen.ElitePoints;
					spent += chosen.ElitePoints;
					selectedByBase[chosen.BaseZombieType] = already + 1;
					Enqueue(result, chosen);
					continue;
				}
				if (theUnlimited)
				{
					spent += chosen.ElitePoints;
					selectedByBase[chosen.BaseZombieType] = already + 1;
					Enqueue(result, chosen);
					result.Overdraw = true;
					break;
				}
				// 非无限制且点数不足 → 重抽（继续循环）
			}
			if (safety >= 1000) result.SafetyAborted = true;
			result.Spent = spent;
			result.Remaining = remaining;
			return result;
		}

		private static void Enqueue(EliteWavesWavePlan theResult, EliteWavesPoolEntry theEntry)
		{
			Queue<EliteWavesPoolEntry> q;
			if (!theResult.Pending.TryGetValue(theEntry.BaseZombieType, out q))
			{
				q = new Queue<EliteWavesPoolEntry>();
				theResult.Pending[theEntry.BaseZombieType] = q;
			}
			q.Enqueue(theEntry);
			theResult.Selected.Add(theEntry);
		}

		/// <summary>该行精英点数是否为本波五行最低（允许并列）。</summary>
		public static bool IsLowestRow(int[] theRowPoints, int theRow)
		{
			if (theRowPoints == null || theRow < 0 || theRow >= theRowPoints.Length) return false;
			int min = int.MaxValue;
			for (int i = 0; i < theRowPoints.Length; i++) if (theRowPoints[i] < min) min = theRowPoints[i];
			return theRowPoints[theRow] == min;
		}

		/// <summary>
		/// 出怪时尝试取出该实际出怪类型队首的精英：仅当队列非空且该行处于当前最低行（并列允许）时出队。
		/// 调用方必须在 TransformZombie 成功后把候选的 ElitePoints 加到 rowPoints[row]。
		/// </summary>
		public static bool TryTakeForRow(Dictionary<int, Queue<EliteWavesPoolEntry>> thePending, int theZombieType, int theRow, int[] theRowPoints, out EliteWavesPoolEntry theEntry)
		{
			theEntry = null;
			if (thePending == null || theRowPoints == null || theRow < 0 || theRow >= theRowPoints.Length) return false;
			Queue<EliteWavesPoolEntry> q;
			if (!thePending.TryGetValue(theZombieType, out q) || q == null || q.Count == 0) return false;
			if (!IsLowestRow(theRowPoints, theRow)) return false;
			theEntry = q.Dequeue();
			if (q.Count == 0) thePending.Remove(theZombieType);
			return true;
		}

		public static void CountPending(Dictionary<int, Queue<EliteWavesPoolEntry>> thePending, out int theCount, out int thePoints)
		{
			theCount = 0;
			thePoints = 0;
			if (thePending == null) return;
			foreach (Queue<EliteWavesPoolEntry> q in thePending.Values)
			{
				if (q == null) continue;
				foreach (EliteWavesPoolEntry e in q) { theCount++; thePoints += e.ElitePoints; }
			}
		}
	}
}
