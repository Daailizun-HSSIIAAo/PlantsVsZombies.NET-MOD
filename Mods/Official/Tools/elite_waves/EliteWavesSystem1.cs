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
		/// <summary>槽位预规划扩展（ModWavePlanExtensions 规划器）申报的额外消耗总和（已从 PoolPointsBudget 扣除；Spent 仍只统计精英自身点数）。</summary>
		public int PlannerExtraSpent;
		public int Remaining;
		public bool Overdraw;
		public bool Unlimited;
		public bool SafetyAborted;
		public int DiscardedCount;
		public int DiscardedPoints;

		public bool CanAfford(EliteWavesPoolEntry entry, int remaining)
		{
			return Unlimited || entry.ElitePoints <= remaining;
		}
	}

	/// <summary>
	/// 系统1：按波次精英编排（纯算法 + 行平衡队列操作；实际 Transform 由 EliteWavesMod 在 ZombieAdded 中执行）。
	/// </summary>
	internal static class EliteWavesSystem1
	{
		/// <summary>
		/// 按 §6.2 选怪：在“基础原型本波仍有可用数量且注册 ZombieWeight &gt; 0”的候选中按固定权重加权随机；
		/// 系统1不按精英点数反比加权（那是系统2规则），但仍按 ElitePoints 扣精英预算。
		/// 普通模式只从剩余预算可负担的合格候选中加权抽取；无限制模式从全部合格候选加权抽取，抽到超预算者即超支并停止。
		/// </summary>
		/// <summary>槽位/队列键：无自定义父原型的精英（及原版槽位）用原版 ZombieType（>=0）；挂在自定义基础原型下的精英与自定义槽位用 -BaseArchetypeId 区分，避免共用普通僵尸底模 base 时串槽。</summary>
		public static int EntrySlotKey(EliteWavesPoolEntry theEntry)
		{
			if (theEntry == null) return 0;
			return theEntry.BaseArchetypeId > 0 ? -theEntry.BaseArchetypeId : theEntry.BaseZombieType;
		}

		/// <summary>thePlan 元素为槽位键（原版 ZombieType >=0，或自定义基础原型的 -archetypeId）。</summary>
		public static EliteWavesWavePlan PlanWave(List<EliteWavesPoolEntry> thePool, int[] thePlan, int theBudget, bool theUnlimited, Func<double> nextUnit)
		{
			EliteWavesWavePlan result = new EliteWavesWavePlan();
			result.PoolPointsBudget = Math.Max(0, theBudget);
			result.Unlimited = theUnlimited;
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
				// 第一遍求当前合格候选的总权重：基础原型有剩余名额、ZombieWeight>0；普通模式还要求本只花费<=剩余预算。
				double totalWeight = 0.0;
				for (int i = 0; i < thePool.Count; i++)
				{
					EliteWavesPoolEntry e = thePool[i];
					if (e == null || e.Weight <= 0) continue;
					int slotKey = EntrySlotKey(e);
					int total, selected;
					countByBase.TryGetValue(slotKey, out total);
					selectedByBase.TryGetValue(slotKey, out selected);
					if (total <= 0 || selected >= total) continue;
					if (!theUnlimited && e.ElitePoints > remaining) continue;
					totalWeight += e.Weight;
				}
				if (totalWeight <= 0.0) break;
				double roll = nextUnit() * totalWeight;
				if (double.IsNaN(roll) || roll < 0.0) roll = 0.0;
				EliteWavesPoolEntry chosen = null;
				EliteWavesPoolEntry fallback = null;
				double cumulative = 0.0;
				for (int i = 0; i < thePool.Count; i++)
				{
					EliteWavesPoolEntry e = thePool[i];
					if (e == null || e.Weight <= 0) continue;
					int slotKey = EntrySlotKey(e);
					int total, selected;
					countByBase.TryGetValue(slotKey, out total);
					selectedByBase.TryGetValue(slotKey, out selected);
					if (total <= 0 || selected >= total) continue;
					if (!theUnlimited && e.ElitePoints > remaining) continue;
					fallback = e;
					cumulative += e.Weight;
					if (roll < cumulative) { chosen = e; break; }
				}
				if (chosen == null) chosen = fallback;
				if (chosen == null) break;
				int chosenKey = EntrySlotKey(chosen);
				int already;
				selectedByBase.TryGetValue(chosenKey, out already);
				if (chosen.ElitePoints <= remaining)
				{
					remaining -= chosen.ElitePoints;
					spent += chosen.ElitePoints;
					selectedByBase[chosenKey] = already + 1;
					Enqueue(result, chosen);
					continue;
				}
				// 仅无限制模式可能选到超预算者：记录超支，不扣 remaining，立即停止。
				spent += chosen.ElitePoints;
				selectedByBase[chosenKey] = already + 1;
				Enqueue(result, chosen);
				result.Overdraw = true;
				break;
			}
			if (safety >= 1000) result.SafetyAborted = true;
			result.Spent = spent;
			result.Remaining = remaining;
			return result;
		}

		private static void Enqueue(EliteWavesWavePlan theResult, EliteWavesPoolEntry theEntry)
		{
			Queue<EliteWavesPoolEntry> q;
			int key = EntrySlotKey(theEntry);
			if (!theResult.Pending.TryGetValue(key, out q))
			{
				q = new Queue<EliteWavesPoolEntry>();
				theResult.Pending[key] = q;
			}
			q.Enqueue(theEntry);
			theResult.Selected.Add(theEntry);
		}

		/// <summary>该行精英点数是否为所有可用行中最低（允许并列）。</summary>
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
			return TryTakeForRow(thePending, theZombieType, theRow, theRowPoints, out theEntry, null);
		}

		/// <summary>可选 theEligible 过滤：按实际生成行选择队首可用的精英，不适配当前行的候选保留在队列中等待合适行。</summary>
		public static bool TryTakeForRow(Dictionary<int, Queue<EliteWavesPoolEntry>> thePending, int theZombieType, int theRow, int[] theRowPoints, out EliteWavesPoolEntry theEntry, Func<EliteWavesPoolEntry, bool> theEligible)
		{
			return TryTakeForRow(thePending, theZombieType, theRow, theRowPoints, out theEntry, theEligible, null);
		}

		public static bool TryTakeForRow(Dictionary<int, Queue<EliteWavesPoolEntry>> thePending, int theZombieType, int theRow, int[] theRowPoints, out EliteWavesPoolEntry theEntry, Func<EliteWavesPoolEntry, bool> theEligible, Func<EliteWavesPoolEntry, int, bool> canSpawn)
		{
			theEntry = null;
			if (thePending == null || theRowPoints == null || theRow < 0 || theRow >= theRowPoints.Length) return false;
			Queue<EliteWavesPoolEntry> q;
			if (!thePending.TryGetValue(theZombieType, out q) || q == null || q.Count == 0) return false;
			if (canSpawn == null && !IsLowestRow(theRowPoints, theRow)) return false;
			if (theEligible == null && canSpawn == null)
			{
				theEntry = q.Dequeue();
			}
			else
			{
				// 每个槽位独立，即使同一个原型对象多次入队，也只移除一个合格槽位。
				int count = q.Count;
				for (int i = 0; i < count; i++)
				{
					EliteWavesPoolEntry candidate = q.Dequeue();
					bool take = false;
					if (theEntry == null && candidate != null)
					{
						try
						{
							take = (theEligible == null || theEligible(candidate)) && (canSpawn == null || canSpawn(candidate, theRow));
							if (take && canSpawn != null)
								for (int r = 0; r < theRowPoints.Length; r++)
									if (theRowPoints[r] < theRowPoints[theRow] && canSpawn(candidate, r)) { take = false; break; }
						}
						catch { take = false; }
					}
					if (take) theEntry = candidate;
					else q.Enqueue(candidate);
				}
				if (theEntry == null) return false;
			}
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
