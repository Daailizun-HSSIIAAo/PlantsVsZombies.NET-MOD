using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Lawn;
using Lawn.Modding;

namespace StageDebug
{
	internal sealed class ElitePoolInfo
	{
		public string Id = string.Empty;
		public int ArchetypeId;
		public int BaseZombieType;
		public int ElitePoints;
		public int BaseElitePoints;
		public int Weight;
	}

	/// <summary>
	/// 只读探测 elite_waves 的状态：优先反射其当前关卡池/最近摘要；反射失败时回退到公开 API 与配置项。
	/// 仅用于调试输出，不修改精英系统状态。
	/// </summary>
	internal static class EliteWavesProbe
	{
		private static readonly string[] RatioLabels = { "1/10", "1/8", "1/5", "1/4", "1/3", "1/2", "1/1", "2/1" };
		private static readonly int[] RatioNum = { 1, 1, 1, 1, 1, 1, 1, 2 };
		private static readonly int[] RatioDen = { 10, 8, 5, 4, 3, 2, 1, 1 };
		private static readonly int[] ChanceDen = { 10, 8, 5, 4, 3, 2 };
		private static Type sType;
		private static bool sSearched;

		public static bool IsLoaded
		{
			get
			{
				try { return ModLoader.IsModLoaded("elite_waves"); } catch { return false; }
			}
		}

		private static Type FindType()
		{
			if (sSearched) return sType;
			sSearched = true;
			try
			{
				foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
				{
					try
					{
						Type t = assembly.GetType("EliteWaves.EliteWavesMod", false);
						if (t != null) { sType = t; break; }
					}
					catch { }
				}
			}
			catch { }
			return sType;
		}

		private static object GetStatic(string theName)
		{
			Type t = FindType();
			if (t == null) return null;
			for (Type cur = t; cur != null; cur = cur.BaseType)
			{
				FieldInfo f = cur.GetField(theName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				if (f != null)
				{
					try { return f.GetValue(null); } catch { return null; }
				}
			}
			return null;
		}

		private static object ReadField(object theObject, string theName)
		{
			if (theObject == null) return null;
			try
			{
				FieldInfo f = theObject.GetType().GetField(theName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				return f != null ? f.GetValue(theObject) : null;
			}
			catch { return null; }
		}

		private static int ToInt(object theValue, int theFallback = 0)
		{
			try { return theValue == null ? theFallback : Convert.ToInt32(theValue); } catch { return theFallback; }
		}

		private static bool IsIZombieMode(int theGameMode)
		{
			try
			{
				GameMode mode = (GameMode)theGameMode;
				return mode >= GameMode.GAMEMODE_PUZZLE_I_ZOMBIE_1 && mode <= GameMode.GAMEMODE_PUZZLE_I_ZOMBIE_ENDLESS;
			}
			catch { return false; }
		}

		/// <summary>当前关卡实际生效的精英系统（Disabled/System1/System2）。</summary>
		public static string GetEffective(object theBoard)
		{
			object value = GetStatic("sEffective");
			if (value != null) return value.ToString();
			try
			{
				int mode = ModSceneQuery.GameMode(theBoard);
				if (IsIZombieMode(mode)) return "Disabled";
				int waves = ModWaveApi.GetNumWaves(theBoard);
				if (waves <= 0) return "System2";
				return ModConfigRegistry.GetChoice("elite_waves.system", 0) == 1 ? "System2" : "System1";
			}
			catch { return "Unknown"; }
		}

		public static string GetLastSummary()
		{
			object value = GetStatic("sLastSummary");
			return value as string ?? string.Empty;
		}

		/// <summary>系统1当前/最近一波的实际预算与消耗（来自 elite_waves sCurrentPlan 只读字段）。</summary>
		public static string GetCurrentPlanSummary()
		{
			if (GetEffective(null) != "System1") return string.Empty;
			object plan = GetStatic("sCurrentPlan");
			if (plan == null) return string.Empty;
			try
			{
				int budget = ToInt(ReadField(plan, "PoolPointsBudget"));
				int spent = ToInt(ReadField(plan, "Spent"));
				int remaining = ToInt(ReadField(plan, "Remaining"));
				bool overdraw = ReadField(plan, "Overdraw") is bool && (bool)ReadField(plan, "Overdraw");
				bool unlimited = ReadField(plan, "Unlimited") is bool && (bool)ReadField(plan, "Unlimited");
				bool aborted = ReadField(plan, "SafetyAborted") is bool && (bool)ReadField(plan, "SafetyAborted");
				int discardedCount = ToInt(ReadField(plan, "DiscardedCount"));
				int discardedPoints = ToInt(ReadField(plan, "DiscardedPoints"));
				int selectedCount = 0;
				ICollection selected = ReadField(plan, "Selected") as ICollection;
				if (selected != null) selectedCount = selected.Count;
				int currentWave = ToInt(GetStatic("sCurrentWave"), -1);
				int poolRemaining = ToInt(GetStatic("sWaveEliteBudgetRemaining"), -1);
				int plannerExtra = ToInt(ReadField(plan, "PlannerExtraSpent"));
				int totalConsumed = Math.Max(spent + plannerExtra, budget - Math.Max(0, poolRemaining));
				return "wave=" + currentWave + " budget=" + budget + " eliteReserved=" + spent
					+ " plannerExtraReserved=" + plannerExtra + " remaining=" + poolRemaining
					+ " totalConsumed=" + totalConsumed + " planRemaining=" + remaining
					+ " selected=" + selectedCount
					+ " overdraw=" + (overdraw ? "true" : "false") + " unlimited=" + (unlimited ? "true" : "false")
					+ " safetyAborted=" + (aborted ? "true" : "false")
					+ (discardedCount > 0 || discardedPoints > 0 ? " discarded=" + discardedCount + "/" + discardedPoints : string.Empty);
			}
			catch { return string.Empty; }
		}

		public static string DescribeConfig(object theBoard)
		{
			int sys = 0, ratio = 2, chance = 2;
			bool unlimited = false;
			try { sys = ModConfigRegistry.GetChoice("elite_waves.system", 0); } catch { }
			try { ratio = ModConfigRegistry.GetChoice("elite_waves.budget_ratio", 4); } catch { }
			try { chance = ModConfigRegistry.GetChoice("elite_waves.elite_chance", 2); } catch { }
			try { unlimited = ModConfigRegistry.GetBool("elite_waves.unlimited", false); } catch { }
			if (ratio < 0 || ratio >= RatioLabels.Length) ratio = 4;
			if (chance < 0 || chance >= ChanceDen.Length) chance = 2;
			return "effective=" + GetEffective(theBoard)
				+ " 配置=" + (sys == 1 ? "系统2(随机)" : "系统1(编排)")
				+ " 系统1预算倍率=" + RatioLabels[ratio]
				+ " 系统2概率=1/" + ChanceDen[chance]
				+ " 无限制=" + (unlimited ? "开" : "关");
		}

		/// <summary>读取 elite_waves 已解析的当前关允许池；不可用时返回空数组。</summary>
		public static ElitePoolInfo[] GetPool()
		{
			List<ElitePoolInfo> result = new List<ElitePoolInfo>();
			object pool = GetStatic("sPool");
			IEnumerable list = pool as IEnumerable;
			if (list == null) return result.ToArray();
			try
			{
				foreach (object item in list)
				{
					if (item == null) continue;
					ElitePoolInfo info = new ElitePoolInfo();
					info.Id = ReadField(item, "Id") as string ?? string.Empty;
					info.ArchetypeId = ToInt(ReadField(item, "ArchetypeId"));
					info.BaseZombieType = ToInt(ReadField(item, "BaseZombieType"));
					info.ElitePoints = ToInt(ReadField(item, "ElitePoints"));
					info.BaseElitePoints = ToInt(ReadField(item, "BaseElitePoints"));
					info.Weight = ToInt(ReadField(item, "Weight"));
					if (!string.IsNullOrEmpty(info.Id)) result.Add(info);
				}
			}
			catch { }
			return result.ToArray();
		}

		/// <summary>系统1 在当前波开始时（OnWaveStarted）选定的本波精英队列；系统2/未开始返回空数组。</summary>
		public static ElitePoolInfo[] GetSelectedElites()
		{
			List<ElitePoolInfo> result = new List<ElitePoolInfo>();
			object plan = GetStatic("sCurrentPlan");
			if (plan == null) return result.ToArray();
			object selectedObj = ReadField(plan, "Selected");
			IEnumerable list = selectedObj as IEnumerable;
			if (list == null) return result.ToArray();
			try
			{
				foreach (object item in list)
				{
					if (item == null) continue;
					ElitePoolInfo info = new ElitePoolInfo();
					info.Id = ReadField(item, "Id") as string ?? string.Empty;
					info.ArchetypeId = ToInt(ReadField(item, "ArchetypeId"));
					info.BaseZombieType = ToInt(ReadField(item, "BaseZombieType"));
					info.ElitePoints = ToInt(ReadField(item, "ElitePoints"));
					info.BaseElitePoints = ToInt(ReadField(item, "BaseElitePoints"));
					info.Weight = ToInt(ReadField(item, "Weight"));
					if (!string.IsNullOrEmpty(info.Id)) result.Add(info);
				}
			}
			catch { }
			return result.ToArray();
		}

		/// <summary>
		/// 按 elite_waves 系统1 的同一公式预估每波精英点数预算（系统2/禁用/未加载返回 false）。
		/// 结果用于关卡入口总览；每波实际预算以 elite_waves 的 WaveStarted 摘要为准。
		/// </summary>
		public static bool TryPredictBudgets(object theBoard, int theWaveCount, out int[] theBudgets, out string[] theNotes, out string theSystem)
		{
			theBudgets = null;
			theNotes = null;
			theSystem = GetEffective(theBoard);
			if (!IsLoaded || theSystem != "System1" || theWaveCount <= 0) return false;
			try
			{
				int ratio = ModConfigRegistry.GetChoice("elite_waves.budget_ratio", 4);
				if (ratio < 0 || ratio >= RatioNum.Length) ratio = 4;
				float zMult = 1f, eliteMult = 1f, effectiveElite = 1f;
				string owner = null;
				try
				{
					ModLevelRegistry.TryGetEffectivePointMultipliersForContext(
						ModSceneQuery.GameMode(theBoard), ModSceneQuery.Level(theBoard),
						ModLevelRegistry.CurrentLevelId, out zMult, out eliteMult, out effectiveElite, out owner);
				}
				catch { }
				if (float.IsNaN(eliteMult) || float.IsInfinity(eliteMult) || eliteMult < 0f) eliteMult = 1f;
				double carry = 0.0;
				theBudgets = new int[theWaveCount];
				theNotes = new string[theWaveCount];
				for (int w = 0; w < theWaveCount; w++)
				{
					int explicitElite = ModWaveApi.GetWaveElitePoints(theBoard, w);
					if (explicitElite >= 0)
					{
						theBudgets[w] = explicitElite;
						theNotes[w] = "显式覆盖";
						carry = 0.0;
						continue;
					}
					int zombiePoints = ModWaveApi.GetWaveZombiePoints(theBoard, w);
					double exact = (double)zombiePoints * RatioNum[ratio] / RatioDen[ratio] * eliteMult + carry;
					int budget = (int)Math.Floor(exact + 1e-9);
					carry = exact - budget;
					if (carry < 0.0) carry = 0.0;
					int beforeFormula = budget;
					try { budget = ModLevelSpawnApi.ApplyWavePointsFormula(theBoard, w, budget, true); } catch { }
					theBudgets[w] = budget;
					theNotes[w] = RatioLabels[ratio] + "×" + eliteMult.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
						+ (budget != beforeFormula ? "→公式" + budget : string.Empty);
				}
				return true;
			}
			catch { theBudgets = null; theNotes = null; return false; }
		}
	}
}
