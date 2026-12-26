using System;
using System.Collections.Generic;

namespace EliteWaves
{
	/// <summary>系统2：每只原型怪 1/N 概率精英化；命中后按“注册固定权重 ZombieWeight / ElitePoints”从基础原型一致且权重>0的允许池中抽选（0点按分母1处理）。</summary>
	internal static class EliteWavesSystem2
	{
		public static bool RollElite(int theChanceDenominator, Func<double> nextUnit)
		{
			if (theChanceDenominator <= 0) return false;
			double v = nextUnit();
			if (v < 0.0) v = 0.0;
			if (v >= 1.0) v = 0.999999999999;
			return v < 1.0 / (double)theChanceDenominator;
		}

		public static EliteWavesPoolEntry PickWeighted(List<EliteWavesPoolEntry> theCandidates, Func<double> nextUnit)
		{
			if (theCandidates == null || theCandidates.Count == 0) return null;
			double total = 0.0;
			for (int i = 0; i < theCandidates.Count; i++)
			{
				EliteWavesPoolEntry e = theCandidates[i];
				total += Weight(e);
			}
			if (total <= 0.0) return theCandidates[0];
			double roll = nextUnit() * total;
			if (roll < 0.0) roll = 0.0;
			double cumulative = 0.0;
			for (int i = 0; i < theCandidates.Count; i++)
			{
				cumulative += Weight(theCandidates[i]);
				if (roll < cumulative) return theCandidates[i];
			}
			return theCandidates[theCandidates.Count - 1];
		}

		private static double Weight(EliteWavesPoolEntry theEntry)
		{
			double fixedWeight = theEntry.Weight > 0 ? theEntry.Weight : 0.0;
			if (fixedWeight <= 0.0) return 0.0;
			return fixedWeight / (double)Math.Max(1, theEntry.ElitePoints);
		}

		public static List<EliteWavesPoolEntry> CandidatesForBase(List<EliteWavesPoolEntry> thePool, int theBaseZombieType)
		{
			return CandidatesForBase(thePool, theBaseZombieType, 0);
		}

		public static List<EliteWavesPoolEntry> CandidatesForBase(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, int theBaseArchetypeId)
		{
			List<EliteWavesPoolEntry> list = new List<EliteWavesPoolEntry>();
			if (thePool == null) return list;
			for (int i = 0; i < thePool.Count; i++)
			{
				if (thePool[i].BaseZombieType == theBaseZombieType && thePool[i].BaseArchetypeId == theBaseArchetypeId) list.Add(thePool[i]);
			}
			return list;
		}

		public static bool TryPickForType(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, int theChanceDenominator, Func<double> nextUnit, out EliteWavesPoolEntry theChosen)
		{
			return TryPickForType(thePool, theBaseZombieType, theChanceDenominator, nextUnit, out theChosen, null, 0);
		}

		public static bool TryPickForType(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, int theChanceDenominator, Func<double> nextUnit, out EliteWavesPoolEntry theChosen, int theBaseArchetypeId)
		{
			return TryPickForType(thePool, theBaseZombieType, theChanceDenominator, nextUnit, out theChosen, null, theBaseArchetypeId);
		}

		/// <summary>可选 theEligible 过滤（例如按实际出怪行过滤仅支持水路/陆地生成的精英原型）；先过滤再掷概率，无可用候选时不消耗随机数。</summary>
		public static bool TryPickForType(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, int theChanceDenominator, Func<double> nextUnit, out EliteWavesPoolEntry theChosen, Func<EliteWavesPoolEntry, bool> theEligible)
		{
			return TryPickForType(thePool, theBaseZombieType, theChanceDenominator, nextUnit, out theChosen, theEligible, 0);
		}

		public static bool TryPickForType(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, int theChanceDenominator, Func<double> nextUnit, out EliteWavesPoolEntry theChosen, Func<EliteWavesPoolEntry, bool> theEligible, int theBaseArchetypeId)
		{
			theChosen = null;
			List<EliteWavesPoolEntry> candidates = CollectEligible(thePool, theBaseZombieType, theEligible, theBaseArchetypeId);
			if (candidates.Count == 0) return false;
			if (!RollElite(theChanceDenominator, nextUnit)) return false;
			theChosen = PickWeighted(candidates, nextUnit);
			return theChosen != null;
		}

		/// <summary>强制精英抽取：无视 1/N 概率，直接从与该基础原型一致的可用精英中按权重选 1 只。</summary>
		public static bool TryPickForTypeForced(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, Func<double> nextUnit, out EliteWavesPoolEntry theChosen, Func<EliteWavesPoolEntry, bool> theEligible, int theBaseArchetypeId)
		{
			theChosen = null;
			List<EliteWavesPoolEntry> candidates = CollectEligible(thePool, theBaseZombieType, theEligible, theBaseArchetypeId);
			if (candidates.Count == 0) return false;
			theChosen = PickWeighted(candidates, nextUnit);
			return theChosen != null;
		}

		private static List<EliteWavesPoolEntry> CollectEligible(List<EliteWavesPoolEntry> thePool, int theBaseZombieType, Func<EliteWavesPoolEntry, bool> theEligible, int theBaseArchetypeId)
		{
			List<EliteWavesPoolEntry> candidates = CandidatesForBase(thePool, theBaseZombieType, theBaseArchetypeId);
			if (theEligible != null && candidates.Count > 0)
			{
				List<EliteWavesPoolEntry> filtered = new List<EliteWavesPoolEntry>(candidates.Count);
				for (int i = 0; i < candidates.Count; i++)
				{
					bool ok;
					try { ok = theEligible(candidates[i]); } catch { ok = false; }
					if (ok) filtered.Add(candidates[i]);
				}
				candidates = filtered;
			}
			return candidates;
		}
	}
}
