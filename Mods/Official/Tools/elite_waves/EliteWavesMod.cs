using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Lawn;
using Lawn.Modding;
using Newtonsoft.Json.Linq;

namespace EliteWaves
{
	internal enum EliteWavesEffective
	{
		Disabled = 0,
		System1 = 1,
		System2 = 2
	}

	/// <summary>
	/// 官方 MOD「精英出怪编排」（id: elite_waves）。
	/// 只消费任何 MOD 已注册的僵尸原型（ElitePoints/BaseZombieType），自身不并入 add_all、不向 add_all 添加 API。
	/// </summary>
	public static class EliteWavesMod
	{
		private const string SystemId = "elite_waves.system";
		private const string BudgetRatioId = "elite_waves.budget_ratio";
		private const string EliteChanceId = "elite_waves.elite_chance";
		private const string UnlimitedId = "elite_waves.unlimited";
		private const string StateKey = "elite_waves.system1_pending_v1";
		private static readonly string[] sRatioLabels = new string[] { "1/10", "1/8", "1/5", "1/4", "1/3", "1/2", "1/1", "2/1" };
		private static readonly int[] sRatioNum = new int[] { 1, 1, 1, 1, 1, 1, 1, 2 };
		private static readonly int[] sRatioDen = new int[] { 10, 8, 5, 4, 3, 2, 1, 1 };
		private static readonly string[] sChanceLabels = new string[] { "1/10", "1/8", "1/5", "1/4", "1/3", "1/2" };
		private static readonly int[] sChanceDen = new int[] { 10, 8, 5, 4, 3, 2 };
		private static bool sLoaded;
		private static EliteWavesConfig sConfig = new EliteWavesConfig();
		private static readonly List<EliteWavesPoolEntry> sPool = new List<EliteWavesPoolEntry>();
		private static object sBoard;
		private static EliteWavesEffective sEffective = EliteWavesEffective.Disabled;
		private static EliteWavesWavePlan sCurrentPlan;
		private static int sWaveEliteBudgetRemaining; // 本波剩余精英预算池（实际精英转化与槽位规划扩展额外消耗共同从中真扣；区别于 PlanWave 预留后的剩余零头）
		private static int sWaveZombieBudgetRemaining; // 本波普通僵尸点数侧预算：供非精英槽位规划扩展等额外消耗申报扣除，与精英预算完全隔离
		private static int[] sRowPoints = Array.Empty<int>();
		private static string sModDirectory;
		private static int sCurrentWave = -1;
		private static string sLastSummary = "尚未进入关卡";
		private static Random sRng = new Random();
		private static int sPoolRetryCooldown;
		/// <summary>系统1精英点数预算的小数余量（跨波次累积，避免 0.x 点被 int 截断成 0 而永远不出精英）。</summary>
		private static double sEliteBudgetCarry;
		/// <summary>系统1 预编排元数据：关卡开始时一次性确定整关每波精英并写入槽位计划，WaveStarted 不再随机选怪。</summary>
		private sealed class EliteWavesPreplannedMeta
		{
			public EliteWavesWavePlan Plan;
			public int OriginalPoints;
			public int BudgetBeforeFormula;
			public bool ExplicitElite;
			public string RatioLabel = string.Empty;
			public double RawElitePoints;
			public double CarryAfter;
			public float ZombieMult = 1f;
			public float EliteMult = 1f;
			public int PlanCount;
		}
		private static EliteWavesPreplannedMeta[] sPreplanned;
		private static bool sPreplannedMode;
		private static string sPreplannedLevelKey;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			sModDirectory = !string.IsNullOrEmpty(theInfo?.Directory) ? theInfo.Directory : ModLoader.GetModDirectory("elite_waves");
			EliteWavesLog.Configure(Path.Combine(sModDirectory, "elite_waves_log.txt"));
			EliteWavesLog.Info("=== elite_waves v1.0.0 初始化 ===");
			sRng = new Random(unchecked(Environment.TickCount * 397 ^ (int)DateTime.UtcNow.Ticks));
			sConfig = EliteWavesConfig.LoadOrFallback(Path.Combine(sModDirectory, "config.json"));
			sPool.Clear();
			sBoard = null;
			sEffective = EliteWavesEffective.Disabled;
			sCurrentPlan = null;
			sWaveEliteBudgetRemaining = 0;
			sWaveZombieBudgetRemaining = 0;
			sRowPoints = Array.Empty<int>();
			sCurrentWave = -1;
			sPoolRetryCooldown = 0;
			sEliteBudgetCarry = 0.0;

			ModConfigRegistry.RegisterChoice(SystemId, "精英出怪系统", new string[] { "系统1：按波次编排", "系统2：随机出怪" }, 0, OnChoiceChanged);
			ModConfigRegistry.RegisterChoice(BudgetRatioId, "系统1 精英预算倍率", sRatioLabels, 4, OnChoiceChanged);
			ModConfigRegistry.RegisterChoice(EliteChanceId, "系统2 精英化概率", sChanceLabels, 2, OnChoiceChanged);
			ModConfigRegistry.RegisterToggle(UnlimitedId, "无限制出精英怪", false, OnToggleChanged);

			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModLevelEventApi.WaveStarted += OnWaveStarted;
			ModLevelEventApi.ZombieAdded += OnZombieAdded;
			ModLevelEventApi.LevelWon += OnLevelEnded;
			ModLevelEventApi.LevelLost += OnLevelEnded;
			ModLevelEventApi.LevelLoaded += OnLevelLoaded;
			EliteWavesApi.PreviewEliteResolver = PreviewResolveElite;
			ModMenuRegistry.RegisterItem("elite_waves.inspect", "查看本关精英允许池与最近一波结果", OnMenuInspect);
			ModMenuRegistry.RegisterItem("elite_waves.reload", "重新加载精英配置文件", OnMenuReload);
			EliteWavesSelfTests.RunAll();
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			EliteWavesLog.Info("=== elite_waves 卸载 ===");
			ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
			CleanupPending("MOD卸载");
			ModLevelEventApi.LevelStarted -= OnLevelStarted;
			ModLevelEventApi.WaveStarted -= OnWaveStarted;
			ModLevelEventApi.ZombieAdded -= OnZombieAdded;
			ModLevelEventApi.LevelWon -= OnLevelEnded;
			ModLevelEventApi.LevelLost -= OnLevelEnded;
			ModLevelEventApi.LevelLoaded -= OnLevelLoaded;
			EliteWavesApi.PreviewEliteResolver = null;
			sBoard = null;
			sEffective = EliteWavesEffective.Disabled;
			sPool.Clear();
			sRowPoints = Array.Empty<int>();
			sCurrentWave = -1;
			sLastSummary = "尚未进入关卡";
			sLoaded = false;
			sEliteBudgetCarry = 0.0;
			sPreplanned = null;
			sPreplannedMode = false;
			sPreplannedLevelKey = null;
		}

		// ================= 配置读取（回调后下一次使用立即取最新值） =================
		private static int GetConfiguredSystemIndex()
		{
			int v = ModConfigRegistry.GetChoice(SystemId, 0);
			return v == 1 ? 1 : 0;
		}

		private static int GetBudgetRatioIndex()
		{
			int v = ModConfigRegistry.GetChoice(BudgetRatioId, 4);
			return v < 0 || v >= sRatioNum.Length ? 4 : v;
		}

		private static int GetEliteChanceDenominator()
		{
			int v = ModConfigRegistry.GetChoice(EliteChanceId, 2);
			if (v < 0 || v >= sChanceDen.Length) v = 2;
			return sChanceDen[v];
		}

		private static bool GetUnlimited()
		{
			return ModConfigRegistry.GetBool(UnlimitedId, false);
		}

		private static void OnChoiceChanged(int value)
		{
			EliteWavesLog.Info("配置变更: " + SystemId + "=" + ModConfigRegistry.GetChoice(SystemId, 0) + ", " + BudgetRatioId + "=" + ModConfigRegistry.GetChoice(BudgetRatioId, 4) + ", " + EliteChanceId + "=" + ModConfigRegistry.GetChoice(EliteChanceId, 2));
		}

		private static void OnToggleChanged(bool value)
		{
			EliteWavesLog.Info("配置变更: " + UnlimitedId + "=" + (value ? "开" : "关"));
		}

		// ================= 有效系统与允许池 =================
		internal static EliteWavesEffective ResolveEffectiveSystem(int theGameMode, int theNumWaves, int theConfiguredSystemIndex)
		{
			if (EliteWavesConfig.IsIZombieMode(theGameMode)) return EliteWavesEffective.Disabled;
			if (theNumWaves > 0) return theConfiguredSystemIndex == 1 ? EliteWavesEffective.System2 : EliteWavesEffective.System1;
			return EliteWavesEffective.System2;
		}

		private static void ResolvePoolForBoard(int theGameMode, string theStage)
		{
			sPool.Clear();
			if (sBoard == null) return;
			int level = ModSceneQuery.Level(sBoard);
			string customId = ModLevelRegistry.CurrentLevelId;
			List<string> ids = new List<string>();
			bool configMatched = false, codeMatched = false, levelOverride = false, spawnOverride = false;
			string[] levelAllowedIds = null, spawnAllowedIds = null; string spawnOverrideOwner = null;
			spawnOverride = ModLevelSpawnApi.TryGetEliteTypesForContext(theGameMode, level, customId, out spawnAllowedIds, out spawnOverrideOwner);
			levelOverride = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(customId, out levelAllowedIds);
			if (spawnOverride)
			{
				// 跨 MOD 的按关卡精英类型覆盖优先级最高（任何 MOD 都可修改自定义关卡或原版关卡）；替换关卡自身白名单/精英规则/config/兜底。
				for (int i = 0; i < spawnAllowedIds.Length; i++) AddIdUnique(ids, spawnAllowedIds[i]);
			}
			else if (levelOverride)
			{
				// 自定义关卡自己的允许精英白名单优先级最高：替换（不合并）精英自身规则、config 规则、代码规则与兜底池。
				for (int i = 0; i < levelAllowedIds.Length; i++) AddIdUnique(ids, levelAllowedIds[i]);
			}
			else
			{
				string[] configRuleIds = sConfig.MatchRuleAllowedIds(theGameMode, level, customId, out configMatched);
				string[] codeRuleIds = EliteWavesApi.GetAllowedIdsForContext(theGameMode, level, customId, out codeMatched);
				if (configMatched || codeMatched)
				{
					// 配置文件规则与各 MOD 代码注册的规则取并集并按 id 去重。
					for (int i = 0; i < configRuleIds.Length; i++) AddIdUnique(ids, configRuleIds[i]);
					for (int i = 0; i < codeRuleIds.Length; i++) AddIdUnique(ids, codeRuleIds[i]);
				}
				else
				{
					// 无任何规则命中：config.json defaultAllowed 与代码注册的全局兜底允许项合并。
					for (int i = 0; i < sConfig.DefaultAllowed.Length; i++) AddIdUnique(ids, sConfig.DefaultAllowed[i]);
					string[] codeDefaults = EliteWavesApi.GetDefaultAllowedIds();
					for (int i = 0; i < codeDefaults.Length; i++) AddIdUnique(ids, codeDefaults[i]);
				}
			}
			float zombiePointsMult, elitePointsMult, effectiveEliteMult; string pointsOwner;
			ModLevelRegistry.TryGetEffectivePointMultipliersForContext(theGameMode, level, customId, out zombiePointsMult, out elitePointsMult, out effectiveEliteMult, out pointsOwner);
			List<EliteWavesPoolEntry> resolved = EliteWavesConfig.ResolvePool(ids.ToArray(), zombiePointsMult, elitePointsMult);
			sPool.AddRange(resolved);
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < sPool.Count; i++)
			{
				if (i > 0) sb.Append(", ");
				sb.Append(sPool[i].Id).Append("(base=").Append(sPool[i].BaseZombieType).Append(",points=").Append(sPool[i].ElitePoints).Append(",basePoints=").Append(sPool[i].BaseElitePoints).Append(")");
			}
			EliteWavesLog.Info("[" + theStage + "] 允许池解析: mode=" + ((GameMode)theGameMode) + " level=" + level + " custom=" + (customId ?? "-") + " zombiePointsMult=" + zombiePointsMult + " elitePointsMult=" + elitePointsMult + " effectiveEliteMult=" + effectiveEliteMult + " pointsOwner=" + (pointsOwner ?? "-") + " spawnOverride=" + spawnOverride + " spawnOwner=" + (spawnOverrideOwner ?? "-") + " levelOverride=" + levelOverride + " configMatched=" + configMatched + " codeMatched=" + codeMatched + " ids=" + ids.Count + " resolved=" + sPool.Count + (sb.Length > 0 ? " -> " + sb : ""));
		}

		/// <summary>选卡界面预告：使用系统2机制（1/N 概率，命中后按 注册权重/生效精英点数）从本关允许池选一个与基础原型匹配的精英用于展示，不改动实际出怪状态。</summary>
		private static int PreviewResolveElite(object theBoard, int theZombieType, int theGridX, int theGridY)
		{
			if (theBoard == null) return 0;
			int gm = ModSceneQuery.GameMode(theBoard);
			if (!object.ReferenceEquals(sBoard, theBoard) || sPool.Count == 0)
			{
				sBoard = theBoard;
				sPool.Clear();
				ResolvePoolForBoard(gm, "选卡预告");
			}
			if (sPool.Count == 0) return 0;
			RefreshPoolDynamicPoints();
			int denominator = GetEliteChanceDenominator();
			EliteWavesPoolEntry chosen;
			// 预告回调只传原版 ZombieType：仅匹配无自定义父原型的精英，避免植物头精英等子精英替换到原版预览僵尸身上。
			if (!EliteWavesSystem2.TryPickForType(sPool, theZombieType, denominator, NextUnit, out chosen,
				delegate(EliteWavesPoolEntry e) { return ModPoolSpawnApi.CanArchetypeSpawnInRow(theBoard, e.ArchetypeId, theGridY); }, 0) || chosen == null) return 0;
			EliteWavesLog.Info("[选卡预告 系统2] base=" + ((ZombieType)theZombieType) + " grid=" + theGridX + "," + theGridY + " -> " + chosen.Id + "(" + chosen.ElitePoints + "点, chance=1/" + denominator + ")");
			return chosen.ArchetypeId;
		}

		private static void AddIdUnique(List<string> theIds, string theId)
		{
			for (int i = 0; i < theIds.Count; i++)
				if (string.Equals(theIds[i], theId, StringComparison.OrdinalIgnoreCase)) return;
			theIds.Add(theId);
		}

		/// <summary>
		/// 系统1 关卡开始时预编排整关精英：按各波预算一次性随机选出精英并分配到具体出怪槽位，
		/// 写入 Board.mModWaveArchetypes 并随关卡存档持久化。之后 WaveStarted 不再随机选怪，
		/// 出怪直接由 Board.SpawnZombieWave 按预定原型生成（与自定义基础原型的波次计划一致）。
		/// </summary>
		private static void PreplanAllWaves(int theWaves)
		{
			if (sBoard == null || theWaves <= 0)
			{
				sPreplanned = null;
				sPreplannedMode = false;
				return;
			}
			ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
			EliteWavesPreplannedMeta[] metas = new EliteWavesPreplannedMeta[theWaves];
			int gm = ModSceneQuery.GameMode(sBoard);
			int level = ModSceneQuery.Level(sBoard);
			float zMult = 1f, eliteMult = 1f, effectiveMult = 1f;
			string multOwner = null;
			ModLevelRegistry.TryGetEffectivePointMultipliersForContext(gm, level, ModLevelRegistry.CurrentLevelId, out zMult, out eliteMult, out effectiveMult, out multOwner);
			if (float.IsNaN(eliteMult) || float.IsInfinity(eliteMult) || eliteMult < 0f) eliteMult = 1f;
			int ratioIdx = GetBudgetRatioIndex();
			bool unlimited = GetUnlimited();
			double carry = 0.0;
			bool allWritten = true;
			int totalSelected = 0, totalPlannedPoints = 0, totalPlanExtra = 0;
			for (int w = 0; w < theWaves; w++)
			{
				sCurrentWave = w;
				RefreshPoolDynamicPoints();
				int originalPoints = ModWaveApi.GetWaveZombiePoints(sBoard, w);
				int explicitElite = ModWaveApi.GetWaveElitePoints(sBoard, w);
				double rawElitePoints;
				int budget;
				bool explicitUse = explicitElite >= 0;
				if (explicitUse)
				{
					rawElitePoints = explicitElite;
					budget = explicitElite;
					carry = 0.0;
				}
				else
				{
					rawElitePoints = (double)originalPoints * sRatioNum[ratioIdx] / sRatioDen[ratioIdx] * eliteMult + carry;
					budget = (int)Math.Floor(rawElitePoints + 1e-9);
					carry = rawElitePoints - budget;
					if (carry < 0.0) carry = 0.0;
				}
				int budgetBeforeFormula = budget;
				if (!explicitUse) budget = ModLevelSpawnApi.ApplyWavePointsFormula(sBoard, w, budget, true);
				int[] zPlan = ModWaveApi.GetWaveZombiePlan(sBoard, w);
				int[] aPlan = ModWaveApi.GetWaveArchetypePlan(sBoard, w);
				int[] rowArchetypes = new int[zPlan.Length];
				List<int> keys = new List<int>();
				List<int> indices = new List<int>();
				for (int i = 0; i < zPlan.Length; i++)
				{
					int archId = i < aPlan.Length ? aPlan[i] : 0;
					rowArchetypes[i] = archId;
					if (archId > 0)
					{
						ModZombieArchetypeDefinition cd = ModContentRegistry.GetZombieArchetype(archId);
						if (cd != null && (cd.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(archId) >= 0)) continue;
						keys.Add(-EliteWavesConfig.GetRootCustomArchetypeId(archId));
					}
					else keys.Add(zPlan[i]);
					indices.Add(i);
				}
				EliteWavesWavePlan result = EliteWavesSystem1.PlanWave(sPool, keys.ToArray(), budget, unlimited, NextUnit);
				int[] slotOrigArch = (int[])rowArchetypes.Clone();
				EliteWavesPoolEntry[] slotElites = new EliteWavesPoolEntry[zPlan.Length];
				bool[] used = new bool[keys.Count];
				for (int s = 0; s < result.Selected.Count; s++)
				{
					EliteWavesPoolEntry entry = result.Selected[s];
					int slotKey = EliteWavesSystem1.EntrySlotKey(entry);
					int pick = -1;
					for (int k = 0; k < keys.Count; k++)
						if (!used[k] && keys[k] == slotKey) { pick = k; break; }
					if (pick < 0)
					{
						EliteWavesLog.Warn("[预编排] wave=" + w + " 精英 " + entry.Id + " 找不到匹配的出怪槽位，已跳过");
						continue;
					}
					used[pick] = true;
					slotElites[indices[pick]] = entry;
					rowArchetypes[indices[pick]] = entry.ArchetypeId;
				}
				// 槽位计划即最终名单：清空待转化队列，出怪时由宿主直接生成预定精英原型，不再按行贪心转化。
				result.Pending.Clear();

				// 与各 MOD 注册的槽位预规划扩展（宿主 ModWavePlanExtensions）共同竞争同一笔本波预算：
				// 仍先按原权重选出候选精英并匹配槽位，再按实际出怪槽位顺序逐只处理。每只精英先预留自身
				// ElitePoints，剩余预算交给宿主的槽位规划扩展依次申报额外消耗；若前面扩展的额外消耗导致
				// 后面候选精英已付不起自身点数，则取消该候选（槽位恢复原基础原型），保证正常模式下
				// 本波 精英自身点数 + 规划扩展额外消耗 <= 预算。elite_waves 不依赖任何具体扩展 MOD。
				List<EliteWavesPoolEntry> keptElites = new List<EliteWavesPoolEntry>();
				int remainingBudget = Math.Max(0, budget);
				int planExtraTotal = 0;
				int cancelledByPlanner = 0;
				for (int i = 0; i < zPlan.Length; i++)
				{
					EliteWavesPoolEntry entry = slotElites[i];
					if (entry == null) continue;
					int eliteCost = Math.Max(0, entry.ElitePoints);
					if (!unlimited && eliteCost > remainingBudget)
					{
						rowArchetypes[i] = slotOrigArch[i];
						cancelledByPlanner++;
						EliteWavesLog.Info("[预编排] wave=" + w + " 槽位#" + i + " " + entry.Id + "(" + eliteCost + "点) 因前面规划扩展额外消耗后预算不足，取消预定精英");
						continue;
					}
					// 自身点数已从本槽位预留，剩余共享预算交给规划扩展；扩展可用总容量为 自身点数 + 当前剩余预算。
					ModWaveSlotPlanContext plannerContext = new ModWaveSlotPlanContext(sBoard, w, i, entry.ArchetypeId, entry.BaseZombieType,
						eliteCost, Math.Max(0, remainingBudget - eliteCost));
					int plannerExtra = ModWavePlanExtensions.RunSlotPlanners(plannerContext);
					remainingBudget -= eliteCost + plannerExtra;
					if (remainingBudget < 0 && unlimited) result.Overdraw = true;
					planExtraTotal += plannerExtra;
					keptElites.Add(entry);
					EliteWavesLog.Info("[预编排] wave=" + w + " 槽位#" + i + " " + entry.Id + "(" + eliteCost + "点) 规划扩展额外消耗=" + plannerExtra
						+ " 预算剩余=" + Math.Max(0, remainingBudget));
				}
				result.Selected.Clear();
				result.Selected.AddRange(keptElites);
				result.Spent = 0;
				for (int s = 0; s < result.Selected.Count; s++) result.Spent += Math.Max(0, result.Selected[s].ElitePoints);
				result.PlannerExtraSpent = planExtraTotal;
				result.Remaining = Math.Max(0, remainingBudget);
				if (!unlimited && remainingBudget < 0) result.Overdraw = true;
				bool wrote = ModWaveApi.SetWaveArchetypePlan(sBoard, w, rowArchetypes, false);
				if (!wrote)
				{
					allWritten = false;
					EliteWavesLog.Warn("[预编排] wave=" + w + " 写入槽位计划失败，将回退到 WaveStarted 临时选怪");
				}
				EliteWavesPreplannedMeta meta = new EliteWavesPreplannedMeta();
				meta.Plan = result;
				meta.OriginalPoints = originalPoints;
				meta.BudgetBeforeFormula = budgetBeforeFormula;
				meta.ExplicitElite = explicitUse;
				meta.RatioLabel = explicitUse ? "explicit" : sRatioLabels[ratioIdx];
				meta.RawElitePoints = rawElitePoints;
				meta.CarryAfter = carry;
				meta.ZombieMult = zMult;
				meta.EliteMult = eliteMult;
				meta.PlanCount = keys.Count;
				metas[w] = meta;
				totalSelected += result.Selected.Count;
				totalPlannedPoints += result.Spent;
				totalPlanExtra += planExtraTotal;
				EliteWavesLog.Info("[预编排] wave=" + w + " zombiePoints=" + originalPoints + " eliteMult=" + eliteMult.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
					+ " raw=" + rawElitePoints.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " ratio=" + meta.RatioLabel
					+ " budget=" + budget + (budget != budgetBeforeFormula ? " beforeFormula=" + budgetBeforeFormula : string.Empty)
					+ " selected=" + result.Selected.Count + " spent=" + result.Spent + " plannerExtra=" + planExtraTotal
					+ " remaining=" + result.Remaining + " carry=" + carry.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
					+ (cancelledByPlanner > 0 ? " cancelledByPlanner=" + cancelledByPlanner : string.Empty));
			}
			sCurrentWave = -1;
			sEliteBudgetCarry = carry;
			if (allWritten)
			{
				ModWaveApi.SaveWaveArchetypePlan(sBoard);
				sPreplanned = metas;
				sPreplannedMode = true;
				sPreplannedLevelKey = ModLevelSpawnApi.GetLevelKeyForBoard(sBoard);
				EliteWavesLog.Info("[预编排] 完成: waves=" + theWaves + " selectedTotal=" + totalSelected + " plannedPoints=" + totalPlannedPoints
					+ " plannerExtraTotal=" + totalPlanExtra + " (整关精英槽位已写入计划，槽位规划扩展附件随棋盘存档持久化，WaveStarted 不再随机选怪)");
			}
			else
			{
				ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
				sPreplanned = null;
				sPreplannedMode = false;
				sPreplannedLevelKey = null;
				sEliteBudgetCarry = 0.0;
			}
		}

		// ================= 事件 =================
		private static void OnLevelStarted(object sender, ModBoardEventArgs e)
		{
			if (e == null || e.Board == null) return;
			// 某些运行路径（如测试 MOD 手动 StartPlaying）会在同一关卡重复触发 StartLevel；
			// 已有同棋盘/同关卡的预编排计划时直接复用，避免把已预定精英的槽位当作普通槽位再次编排。
			string currentLevelKey = null;
			try { currentLevelKey = ModLevelSpawnApi.GetLevelKeyForBoard(e.Board); } catch { }
			if (sPreplannedMode && sPreplanned != null && ReferenceEquals(sBoard, e.Board)
				&& string.Equals(sPreplannedLevelKey, currentLevelKey, StringComparison.OrdinalIgnoreCase))
			{
				EliteWavesLog.Info("LevelStarted: 同一棋盘/关卡的重复事件，保留已有预编排计划 key=" + currentLevelKey);
				return;
			}
			CleanupPending("新关卡开始清理旧状态");
			sBoard = e.Board;
			ModSaveApi.ClearOwnerBoardData(sBoard);
			ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
			sPreplanned = null;
			sPreplannedMode = false;
			sPreplannedLevelKey = null;
			sCurrentWave = -1;
			sWaveEliteBudgetRemaining = 0;
			sWaveZombieBudgetRemaining = 0;
			sRowPoints = new int[ModNativeWorldApi.GetGridRows(sBoard)];
			int gm = ModSceneQuery.GameMode(sBoard);
			int waves = ModWaveApi.GetNumWaves(sBoard);
			sEffective = ResolveEffectiveSystem(gm, waves, GetConfiguredSystemIndex());
			sPoolRetryCooldown = 0;
			sEliteBudgetCarry = 0.0;
			sLastSummary = "关卡已开始，等待波次";
			if (sEffective == EliteWavesEffective.Disabled)
			{
				sPool.Clear();
				EliteWavesLog.Info("LevelStarted: mode=" + ((GameMode)gm) + " -> 我是僵尸模式，精英出怪完全排除");
				return;
			}
			ResolvePoolForBoard(gm, "LevelStarted");
			EliteWavesLog.Info("LevelStarted: mode=" + (GameMode)gm + " level=" + ModSceneQuery.Level(sBoard) + " waves=" + waves + " effective=" + sEffective + " pool=" + sPool.Count);
			if (sEffective == EliteWavesEffective.System1) PreplanAllWaves(waves);
		}

		private static void OnWaveStarted(object sender, ModBoardEventArgs e)
		{
			if (sBoard == null || e == null || !object.ReferenceEquals(e.Board, sBoard)) return;
			if (sEffective != EliteWavesEffective.System1) return;
			int wave = e.Level; // WaveStarted 的 args.Level 承载波次号
			CleanupPending("WaveStarted 清理上一波");
			sRowPoints = new int[ModNativeWorldApi.GetGridRows(sBoard)];
			sCurrentWave = wave;
			if (sPool.Count == 0)
			{
				ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "WaveStarted 重试解析");
			}
			if (sPreplannedMode && sPreplanned != null && wave >= 0 && wave < sPreplanned.Length && sPreplanned[wave] != null)
			{
				EliteWavesPreplannedMeta meta = sPreplanned[wave];
				sCurrentPlan = meta.Plan;
				// 关卡开始时精英自身点数与各槽位规划扩展申报的额外消耗都已计入计划；
				// sCurrentPlan.Remaining 即本波剩余可用预算（旧版无规划扩展的预编排存档重建后同样为 budget - Spent）。
				sWaveEliteBudgetRemaining = Math.Max(0, sCurrentPlan.Remaining);
				sCurrentPlan.Remaining = sWaveEliteBudgetRemaining;
				sWaveZombieBudgetRemaining = Math.Max(0, meta.OriginalPoints);
				sEliteBudgetCarry = meta.CarryAfter;
				StringBuilder selText = new StringBuilder();
				for (int s = 0; s < sCurrentPlan.Selected.Count; s++)
				{
					if (s > 0) selText.Append(", ");
					EliteWavesPoolEntry entry = sCurrentPlan.Selected[s];
					selText.Append(entry.Id).Append("(").Append(entry.ElitePoints).Append("点,base=").Append(entry.BaseZombieType).Append(")");
				}
				sLastSummary = "wave=" + wave + " zombiePointsAfterMult=" + meta.OriginalPoints + " zombieMult=" + meta.ZombieMult
					+ " eliteMult=" + meta.EliteMult.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
					+ " rawElitePoints=" + meta.RawElitePoints.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
					+ " ratio=" + meta.RatioLabel + " budget=" + sCurrentPlan.PoolPointsBudget
					+ (sCurrentPlan.PoolPointsBudget != meta.BudgetBeforeFormula ? " budgetBeforeFormula=" + meta.BudgetBeforeFormula : string.Empty)
					+ " carry=" + meta.CarryAfter.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
					+ " planCount=" + meta.PlanCount + " selected=" + sCurrentPlan.Selected.Count
					+ " plannedElite=" + sCurrentPlan.Spent + " plannerExtra=" + sCurrentPlan.PlannerExtraSpent
					+ " remaining=" + sWaveEliteBudgetRemaining + " overdraw=" + sCurrentPlan.Overdraw;
				EliteWavesLog.Info("[系统1 选怪/预编排] " + sLastSummary);
				EliteWavesLog.Info("[系统1 波次详情/预编排] wave=" + wave + " selected=[" + selText + "] 已在关卡开始时写入出怪槽位（规划扩展额外消耗已计入预算），出怪时直接生成预定精英");
				SaveStateToBoard();
				return;
			}
			// 1) ModWaveApi 返回的该波僵尸点数已经过点数公式与绝对覆盖；2) 先按系统1预算比例算出基础精英点数（保留小数）；
			// 3) 再乘本关“精英点数倍率”；4) 应用精英点数公式；若 SetWavePoints 为该波显式指定了精英点数，则最后直接覆盖。
			int originalPoints = ModWaveApi.GetWaveZombiePoints(sBoard, wave);
			sWaveZombieBudgetRemaining = Math.Max(0, originalPoints);
			int explicitElitePoints = ModWaveApi.GetWaveElitePoints(sBoard, wave);
			int ratioIdx = GetBudgetRatioIndex();
			float zMult, eliteMult, effectiveMult; string multOwner;
			int gm = ModSceneQuery.GameMode(sBoard);
			int level = ModSceneQuery.Level(sBoard);
			ModLevelRegistry.TryGetEffectivePointMultipliersForContext(gm, level, ModLevelRegistry.CurrentLevelId, out zMult, out eliteMult, out effectiveMult, out multOwner);
			if (float.IsNaN(eliteMult) || float.IsInfinity(eliteMult) || eliteMult < 0f) eliteMult = 1f;
			double rawElitePoints = (double)originalPoints * sRatioNum[ratioIdx] / sRatioDen[ratioIdx];
			double exactBudget = rawElitePoints * eliteMult + sEliteBudgetCarry;
			int budget = (int)Math.Floor(exactBudget + 1e-9);
			sEliteBudgetCarry = exactBudget - budget;
			if (sEliteBudgetCarry < 0.0) sEliteBudgetCarry = 0.0;
			// 精英点数公式：对上面算出的本波精英预算做相对变换（可引用 x/wave/w/n/t），未注册公式时原样返回。
			int budgetBeforeFormula = budget;
			budget = ModLevelSpawnApi.ApplyWavePointsFormula(sBoard, wave, budget, true);
			// 绝对覆盖（最后生效）：SetWavePoints 显式指定精英点数时直接取代公式结果，跳过比例/倍率与跨波小数余量。
			if (explicitElitePoints >= 0)
			{
				rawElitePoints = explicitElitePoints;
				budget = explicitElitePoints;
				sEliteBudgetCarry = 0.0;
			}
			// 已被自定义波次预算选怪确定为具体 MOD 原型的槽位不参与原版精英再转化，避免浪费系统1精英预算/队列。
			// 自定义基础原型槽位用 -根原型数字Id 作为独立槽位键，只接受其自身子精英升级；原版槽位仍用 ZombieType。
			int[] plan = GetWaveUpgradeSlotKeys(sBoard, wave);
			bool unlimited = GetUnlimited();
			RefreshPoolDynamicPoints();
			EliteWavesWavePlan result = EliteWavesSystem1.PlanWave(sPool, plan, budget, unlimited, NextUnit);
			sCurrentPlan = result;
			sWaveEliteBudgetRemaining = Math.Max(0, result.PoolPointsBudget);
			StringBuilder countText = new StringBuilder();
			Dictionary<int, int> counts = new Dictionary<int, int>();
			for (int i = 0; i < plan.Length; i++)
			{
				int c; counts.TryGetValue(plan[i], out c); counts[plan[i]] = c + 1;
			}
			foreach (KeyValuePair<int, int> kv in counts) countText.Append(((ZombieType)kv.Key) + "x" + kv.Value + " ");
			StringBuilder selectedText = new StringBuilder();
			for (int i = 0; i < result.Selected.Count; i++)
			{
				if (i > 0) selectedText.Append(", ");
				selectedText.Append(result.Selected[i].Id).Append("(").Append(result.Selected[i].ElitePoints).Append("点,base=").Append(result.Selected[i].BaseZombieType).Append(")");
			}
			sLastSummary = "wave=" + wave + " zombiePointsAfterMult=" + originalPoints + " zombieMult=" + zMult + " eliteMult=" + eliteMult + " rawElitePoints=" + rawElitePoints.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " ratio=" + (explicitElitePoints >= 0 ? "explicit" : sRatioLabels[ratioIdx]) + " budget=" + budget + (budget != budgetBeforeFormula ? " budgetBeforeFormula=" + budgetBeforeFormula : "") + " carry=" + sEliteBudgetCarry.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " planCount=" + plan.Length + " selected=" + result.Selected.Count + " spent=" + result.Spent + " remaining=" + result.Remaining + " overdraw=" + result.Overdraw;
			EliteWavesLog.Info("[系统1 选怪] " + sLastSummary);
			EliteWavesLog.Info("[系统1 波次详情] wave=" + wave + " plan=[" + countText.ToString().Trim() + "] selected=[" + selectedText + "] unlimited=" + unlimited + " safetyAborted=" + result.SafetyAborted);
			SaveStateToBoard();
		}

		private static void OnZombieAdded(object sender, ModZombieEventArgs e)
		{
			if (sBoard == null || e == null || e.Zombie == null || e.Board == null || !object.ReferenceEquals(e.Board, sBoard)) return;
			if (sEffective == EliteWavesEffective.Disabled) return;
			// 关卡预览（CutScene 街头预告，mFromWave=-2）与 UI 展示僵尸（mFromWave=-3）：
			// 转化是故意的——仍按系统2概率/规则转化为精英以提供出怪外观预览；
			// 但不消耗系统1队列/预算，也不跑 PostSpawnHooks（不挂自动施法等玩法逻辑，RunPostSpawnHooks 内亦有兜底拦截）。
			ModZombieElitePolicy elitePolicy = e.ElitePolicy;
			if (ModWaveApi.IsNonGameplayZombie(e.Zombie))
			{
				if (elitePolicy == ModZombieElitePolicy.MustNotBeElite) return;
				// 已预编排的精英在选卡预告里直接按预定原型展示，不再做系统2随机替换/二次转化。
				int previewArchId = ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie);
				if (ModWaveApi.IsPreselectedEliteWaveZombie(e.Zombie) || previewArchId > 0)
				{
					ModZombieArchetypeDefinition previewDef = previewArchId > 0 ? ModContentRegistry.GetZombieArchetype(previewArchId) : null;
					if (previewDef != null && (previewDef.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(previewArchId) >= 0)) return;
				}
				ApplySystem2ToZombie(e, "[系统2 命中/预览转化]", "[系统2/预览转化]");
				return;
			}
			int initialArchetypeId = ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie);
			// 波次规划阶段已经选定具体 MOD 原型（基础新僵尸或预定精英形态）：不再由精英系统重复转化。
			if (ModWaveApi.IsPreselectedEliteWaveZombie(e.Zombie))
			{
				int kind = sEffective == EliteWavesEffective.System1 ? 1 : 2;
				if (kind == 1 && sPreplannedMode)
				{
					int plannedCost = Math.Max(0, ModContentRegistry.GetElitePoints(initialArchetypeId, sBoard, sCurrentWave));
					// 精英自身点数与各槽位规划扩展申报的额外消耗已在关卡入口计入预算；此处只记录行点数。
					sRowPoints[e.Row] += plannedCost;
					if (sCurrentPlan != null) sCurrentPlan.Remaining = sWaveEliteBudgetRemaining;
					string plannedMsg = "[系统1 预定精英出怪] wave=" + sCurrentWave + " " + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + initialArchetypeId
						+ "(自身" + plannedCost + "点已计入预留) 剩余可用预算=" + sWaveEliteBudgetRemaining;
					sLastSummary = plannedMsg;
					EliteWavesLog.Info(plannedMsg);
				}
				RunPostSpawnHooks(e, kind, initialArchetypeId, initialArchetypeId, initialArchetypeId > 0);
				if (kind == 1 && sPreplannedMode) SaveStateToBoard();
				return;
			}
			if (elitePolicy == ModZombieElitePolicy.MustNotBeElite)
			{
				bool predetermined = ModWaveApi.IsPredeterminedWaveSpawn(e.Zombie);
				int kind = (sEffective == EliteWavesEffective.System1 && predetermined) ? 1 : 2;
				if (kind == 1 && sCurrentPlan != null)
				{
					// 系统1 已为这个预定槽位排队了精英，但调用方明确要求非精英：消耗掉对应队列项，避免后续僵尸错配。
					RefreshPoolDynamicPoints();
					int discardKey = SlotKeyOfZombie(initialArchetypeId, e.ZombieType);
					EliteWavesPoolEntry discarded;
					if (EliteWavesSystem1.TryTakeForRow(sCurrentPlan.Pending, discardKey, e.Row, sRowPoints, out discarded,
						null, (elite, row) => ModPoolSpawnApi.CanArchetypeSpawnInRow(e.Board, elite.ArchetypeId, row)))
					{
						EliteWavesLog.Info("[系统1 跳过精英/强制非精英] wave=" + sCurrentWave + " " + ((ZombieType)e.ZombieType) + " row=" + e.Row + " 丢弃预定精英 " + (discarded != null ? discarded.Id : "?"));
						SaveStateToBoard();
					}
				}
				RunPostSpawnHooks(e, kind, initialArchetypeId, initialArchetypeId, false);
				return;
			}
			if (elitePolicy == ModZombieElitePolicy.MustBeElite)
			{
				bool forced = ApplySystem2ToZombie(e, "[强制精英]", "[强制精英]");
				int forcedFinalId = forced ? ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie) : 0;
				RunPostSpawnHooks(e, 2, initialArchetypeId, forcedFinalId, forced);
				return;
			}
			if (sEffective == EliteWavesEffective.System2)
			{
				bool ok = ApplySystem2ToZombie(e, "[系统2 命中]", "[系统2]");
				int finalId = ok ? ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie) : 0;
				RunPostSpawnHooks(e, 2, initialArchetypeId, finalId, ok);
				return;
			}
			// 系统1 只处理关卡开始时 mZombiesInWave 预先计划的出怪；关卡中途动态出现的僵尸（召唤、墓碑、空投、额外生成等）改用系统2随机规则，且不消耗系统1待转化队列/行点数。
			if (!ModWaveApi.IsPredeterminedWaveSpawn(e.Zombie))
			{
				bool ok = ApplySystem2ToZombie(e, "[系统2 命中/系统1动态怪]", "[系统2/系统1动态怪]");
				int finalId = ok ? ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie) : 0;
				RunPostSpawnHooks(e, 2, initialArchetypeId, finalId, ok);
				return;
			}
			// 预编排模式：本波精英已按槽位预定，普通槽位保持普通，不再在 WaveStarted/ZombieAdded 临时选怪或行配平转化。
			if (sEffective == EliteWavesEffective.System1 && sPreplannedMode)
			{
				RunPostSpawnHooks(e, 1, initialArchetypeId, 0, false);
				SaveStateToBoard();
				return;
			}
			// 系统1：ZombieAdded 内同帧转化，按实际出怪的槽位身份（原版类型或自定义根原型）匹配队首并贪心填入最低行
			if (sCurrentPlan == null) { RunPostSpawnHooks(e, 1, initialArchetypeId, 0, false); return; }
			RefreshPoolDynamicPoints();
			EliteWavesPoolEntry entry;
			int slotKey = SlotKeyOfZombie(initialArchetypeId, e.ZombieType);
			EliteWavesWavePlan plan = sCurrentPlan;
			if (!EliteWavesSystem1.TryTakeForRow(plan.Pending, slotKey, e.Row, sRowPoints, out entry,
				elite => plan.CanAfford(elite, sWaveEliteBudgetRemaining),
				(elite, row) => ModPoolSpawnApi.CanArchetypeSpawnInRow(e.Board, elite.ArchetypeId, row)))
			{
				// 未排到精英转化的普通波次僵尸：仍触发系统1后处理钩子（若外部配置抽取，消耗当前波剩余预算）。
				RunPostSpawnHooks(e, 1, initialArchetypeId, 0, false);
				return;
			}
			// TransformZombie 可在回调中触发新的出怪。先留出本次费用，失败只退本次预留。
			int cost = Math.Max(0, entry.ElitePoints);
			int reserved = Math.Min(sWaveEliteBudgetRemaining, cost);
			sWaveEliteBudgetRemaining -= reserved;
			bool converted = false;
			try { converted = ModContentRegistry.TransformZombie(e.Zombie, entry.ArchetypeId, true, false); }
			finally
			{
				if (!converted && ReferenceEquals(plan, sCurrentPlan)) sWaveEliteBudgetRemaining += reserved;
			}
			if (!ReferenceEquals(plan, sCurrentPlan)) return;
			if (converted)
			{
				sRowPoints[e.Row] += cost;
				string msg = "[系统1 转化] wave=" + sCurrentWave + " " + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + entry.Id + "(" + cost + "点) 当前行点数=[" + string.Join(",", sRowPoints) + "]";
				sLastSummary = msg;
				EliteWavesLog.Info(msg);
			}
			else
			{
				EliteWavesLog.Warn("[系统1] TransformZombie 失败，保持普通且不重试: wave=" + sCurrentWave + " type=" + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + entry.Id);
			}
			RunPostSpawnHooks(e, 1, initialArchetypeId, converted ? entry.ArchetypeId : 0, converted);
			SaveStateToBoard();
		}

		/// <summary>该僵尸在系统1队列中对应的槽位键：自定义原型僵尸按其根自定义原型 Id 取负数键，原版僵尸按 ZombieType。</summary>
		private static int SlotKeyOfZombie(int theInitialArchetypeId, int theZombieType)
		{
			if (theInitialArchetypeId <= 0) return theZombieType;
			return -EliteWavesConfig.GetRootCustomArchetypeId(theInitialArchetypeId);
		}

		/// <summary>生成与 GetWaveVanillaZombiePlan 同语义但保留自定义基础原型身份的槽位键数组。</summary>
		private static int[] GetWaveUpgradeSlotKeys(object theBoard, int theWaveIndex)
		{
			int[] zPlan = ModWaveApi.GetWaveZombiePlan(theBoard, theWaveIndex);
			int[] aPlan = ModWaveApi.GetWaveArchetypePlan(theBoard, theWaveIndex);
			List<int> keys = new List<int>();
			for (int i = 0; i < zPlan.Length; i++)
			{
				int archId = i < aPlan.Length ? aPlan[i] : 0;
				if (archId > 0)
				{
					ModZombieArchetypeDefinition cd = ModContentRegistry.GetZombieArchetype(archId);
					if (cd != null && (cd.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(archId) >= 0)) continue;
					keys.Add(-EliteWavesConfig.GetRootCustomArchetypeId(archId));
				}
				else
				{
					keys.Add(zPlan[i]);
				}
			}
			return keys.ToArray();
		}

		/// <summary>每次使用前把精英池的点数刷新为动态点数（原型 ElitePointsProvider 实时生效），避免建池快照过期。</summary>
		private static void RefreshPoolDynamicPoints()
		{
			int wave = sCurrentWave;
			for (int i = 0; i < sPool.Count; i++)
			{
				EliteWavesPoolEntry e = sPool[i];
				if (e == null || e.ArchetypeId <= 0) continue;
				try { e.ElitePoints = Math.Max(0, ModContentRegistry.GetElitePoints(e.ArchetypeId, sBoard, wave)); } catch { }
			}
		}

		/// <summary>是否允许触发精英后处理钩子：关卡预览（-2）/ UI 展示（-3）僵尸只允许转化外观，不触发玩法后处理。</summary>
		internal static bool ShouldRunPostSpawnHooks(object zombie) { return !ModWaveApi.IsNonGameplayZombie(zombie); }

		private static void RunPostSpawnHooks(ModZombieEventArgs e, int theSystemKind, int theInitialArchetypeId, int theFinalArchetypeId, bool theConverted)
		{
			if (EliteWavesPostSpawnHooks.Count == 0) return;
			if (e == null || !ShouldRunPostSpawnHooks(e.Zombie)) return;
			EliteWavesPostSpawnContext ctx = new EliteWavesPostSpawnContext
			{
				Board = e.Board,
				Zombie = e.Zombie,
				Row = e.Row,
				Wave = sCurrentWave,
				SystemKind = theSystemKind,
				ConvertedToElite = theConverted,
				BaseZombieType = e.ZombieType,
				InitialArchetypeId = theInitialArchetypeId,
				FinalArchetypeId = theFinalArchetypeId,
				RemainingBudget = (sEffective == EliteWavesEffective.System1) ? Math.Max(0, sWaveEliteBudgetRemaining) : 0,
				RemainingZombieBudget = (sEffective == EliteWavesEffective.System1) ? Math.Max(0, sWaveZombieBudgetRemaining) : 0
			};
			if (theSystemKind != 1 || sEffective != EliteWavesEffective.System1)
			{
				EliteWavesPostSpawnHooks.InvokeAll(ctx);
				return;
			}
			// 整个钩子链独占调用前的余额。嵌套出怪不能再支取同一笔预算。
			var plan = sCurrentPlan;
			int available = sWaveEliteBudgetRemaining;
			int availableZombie = sWaveZombieBudgetRemaining;
			sWaveEliteBudgetRemaining = 0;
			sWaveZombieBudgetRemaining = 0;
			int spent = 0;
			try { spent = EliteWavesPostSpawnHooks.InvokeAll(ctx); }
			finally
			{
				if (ReferenceEquals(plan, sCurrentPlan) && ReferenceEquals(e.Board, sBoard))
				{
					sWaveEliteBudgetRemaining = Math.Max(0, available - spent);
					sWaveZombieBudgetRemaining = Math.Max(0, availableZombie - Math.Max(0, ctx.ZombiePointsSpent));
					if (plan != null) plan.Remaining = sWaveEliteBudgetRemaining;
					if (spent > 0 || ctx.ZombiePointsSpent > 0) SaveStateToBoard();
				}
			}
		}

		/// <summary>系统2随机规则：1/N 概率并按基础原型从允许池加权选择；系统2整关与系统1下未预定的动态僵尸共用。返回是否成功转化为精英。</summary>
		private static bool ApplySystem2ToZombie(ModZombieEventArgs e, string theHitPrefix, string theWarnPrefix)
		{
			if (e != null && e.ElitePolicy == ModZombieElitePolicy.MustNotBeElite) return false;
			if (sPool.Count == 0)
			{
				if (sPoolRetryCooldown > 0) { sPoolRetryCooldown--; return false; }
				ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "ZombieAdded 重试解析");
				sPoolRetryCooldown = 128;
				if (sPool.Count == 0) return false;
			}
			RefreshPoolDynamicPoints();
			int denominator = GetEliteChanceDenominator();
			EliteWavesPoolEntry chosen;
			int zombieArchetypeId = ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie);
			int baseArchetypeId = zombieArchetypeId > 0 ? EliteWavesConfig.GetRootCustomArchetypeId(zombieArchetypeId) : 0;
			bool forcedPick = e.ElitePolicy == ModZombieElitePolicy.MustBeElite;
			bool picked = forcedPick
				? EliteWavesSystem2.TryPickForTypeForced(sPool, e.ZombieType, NextUnit, out chosen,
					delegate(EliteWavesPoolEntry elite) { return ModPoolSpawnApi.CanArchetypeSpawnInRow(e.Board, elite.ArchetypeId, e.Row); }, baseArchetypeId)
				: EliteWavesSystem2.TryPickForType(sPool, e.ZombieType, denominator, NextUnit, out chosen,
					delegate(EliteWavesPoolEntry elite) { return ModPoolSpawnApi.CanArchetypeSpawnInRow(e.Board, elite.ArchetypeId, e.Row); }, baseArchetypeId);
			if (!picked)
			{
				if (forcedPick)
				{
					EliteWavesLog.Warn(theWarnPrefix + " 无法强制精英（无匹配基础原型的可用精英），保持普通: type=" + ((ZombieType)e.ZombieType) + " row=" + e.Row);
				}
				return false;
			}
			bool ok = ModContentRegistry.TransformZombie(e.Zombie, chosen.ArchetypeId, true, false);
			if (ok)
			{
				string chanceText = forcedPick ? "forced" : ("1/" + denominator);
				string msg = theHitPrefix + " " + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + chosen.Id + "(" + chosen.ElitePoints + "点,base=" + chosen.BaseZombieType + ", chance=" + chanceText + ")";
				sLastSummary = msg;
				EliteWavesLog.Info(msg);
			}
			else
			{
				EliteWavesLog.Warn(theWarnPrefix + " TransformZombie 失败，保持普通: type=" + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + chosen.Id);
			}
			return ok;
		}

		/// <summary>读档完成（ModSaveApi 数据段还原之后）：恢复系统1本波待转化队列与行点数，读档后继续按原计划转化。</summary>
		private static void OnLevelLoaded(object sender, ModBoardEventArgs e)
		{
			if (e == null || e.Board == null) return;
			// 先读取刚由 ApplyLoaded 还原的存档状态：CleanupPending 会清掉旧棋盘状态，先清理会误删本次读档状态。
			string saved = null;
			try { saved = ModSaveApi.GetBoardData(e.Board, "elite_waves", StateKey); } catch { }
			CleanupPending("读档前清理旧棋盘状态");
			sBoard = e.Board;
			sCurrentWave = -1;
			sRowPoints = new int[ModNativeWorldApi.GetGridRows(sBoard)];
			sCurrentPlan = null;
			sPoolRetryCooldown = 0;
			sEliteBudgetCarry = 0.0;
			sPreplanned = null;
			sPreplannedMode = false;
			sPreplannedLevelKey = null;
			int gm = ModSceneQuery.GameMode(sBoard);
			int waves = ModWaveApi.GetNumWaves(sBoard);
			sEffective = ResolveEffectiveSystem(gm, waves, GetConfiguredSystemIndex());
			if (sEffective != EliteWavesEffective.System1) ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
			if (sEffective == EliteWavesEffective.Disabled)
			{
				sPool.Clear();
				EliteWavesLog.Info("LevelLoaded: 我是僵尸模式，精英出怪保持禁用");
				return;
			}
			ResolvePoolForBoard(gm, "LevelLoaded");
			bool savedPreplanned = false;
			if (!string.IsNullOrEmpty(saved))
			{
				try
				{
					JObject root = JObject.Parse(saved);
					savedPreplanned = root["preplanned"] != null && (bool)root["preplanned"];
				}
				catch { }
			}
			if (sEffective == EliteWavesEffective.System1)
			{
				// 旧版 v1 存档：没有预编排队列，继续走旧的 WaveStarted 临时选怪 + 行配平转化。
				if (!string.IsNullOrEmpty(saved) && !savedPreplanned)
				{
					ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
					sPreplannedMode = false;
					if (!RestoreStateFromJson(saved)) ModSaveApi.RemoveBoardData(sBoard, StateKey);
					else SaveStateToBoard();
					EliteWavesLog.Info("LevelLoaded: 恢复旧版系统1状态（无预编排，保持兼容）");
					return;
				}
				bool boardHasElite = BoardPlanHasElite();
				if (!string.IsNullOrEmpty(saved) || boardHasElite)
				{
					BuildPreplannedFromBoard(waves);
					sPreplannedMode = sPreplanned != null;
					sPreplannedLevelKey = ModLevelSpawnApi.GetLevelKeyForBoard(sBoard);
					if (!string.IsNullOrEmpty(saved))
					{
						if (RestoreStateFromJson(saved))
						{
							if (sPreplannedMode && sCurrentWave >= 0 && sCurrentWave < sPreplanned.Length && sPreplanned[sCurrentWave] != null)
							{
								sCurrentPlan = sPreplanned[sCurrentWave].Plan;
								sCurrentPlan.Remaining = sWaveEliteBudgetRemaining;
							}
							SaveStateToBoard();
						}
						else ModSaveApi.RemoveBoardData(sBoard, StateKey);
					}
					string owners = string.Empty;
					try { owners = string.Join(",", ModSaveApi.GetBoardOwners(sBoard)); } catch { }
					EliteWavesLog.Info("LevelLoaded: 已恢复系统1预编排计划 waves=" + waves + " boardHasElite=" + boardHasElite + " savedPreplanned=" + savedPreplanned
						+ " savedLen=" + (saved != null ? saved.Length : 0) + " owners=[" + owners + "] currentWave=" + sCurrentWave);
					return;
				}
				// 读档时既无存档状态也无预编排槽位（例如旧档在首波前保存）：按当前关卡立即生成整关预编排。
				PreplanAllWaves(waves);
				EliteWavesLog.Info("LevelLoaded: 无旧状态，按当前关卡生成系统1预编排 waves=" + waves + " preplanned=" + sPreplannedMode);
				return;
			}
			if (string.IsNullOrEmpty(saved))
			{
				EliteWavesLog.Info("LevelLoaded: mode=" + (GameMode)gm + " waves=" + waves + " effective=" + sEffective + " 无已保存的系统1待转化状态");
				return;
			}
			if (!RestoreStateFromJson(saved))
			{
				ModSaveApi.RemoveBoardData(sBoard, StateKey);
			}
		}

		private static bool IsEliteArchetype(ModZombieArchetypeDefinition theDef, int theArchetypeId)
		{
			return theDef != null && (theDef.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(theArchetypeId) >= 0);
		}

		private static bool BoardPlanHasElite()
		{
			if (sBoard == null) return false;
			int waves = ModWaveApi.GetNumWaves(sBoard);
			for (int w = 0; w < waves; w++)
			{
				int[] aPlan = ModWaveApi.GetWaveArchetypePlan(sBoard, w);
				for (int i = 0; i < aPlan.Length; i++)
				{
					int id = aPlan[i];
					if (id > 0 && IsEliteArchetype(ModContentRegistry.GetZombieArchetype(id), id)) return true;
				}
			}
			return false;
		}

		/// <summary>读档/已有槽位计划时重建整关元数据（不消耗随机数、不改写棋盘计划）：仅从槽位中的预定精英与确定性预算公式恢复。</summary>
		private static void BuildPreplannedFromBoard(int theWaves)
		{
			if (sBoard == null || theWaves <= 0) { sPreplanned = null; sPreplannedMode = false; return; }
			EliteWavesPreplannedMeta[] metas = new EliteWavesPreplannedMeta[theWaves];
			int gm = ModSceneQuery.GameMode(sBoard);
			int level = ModSceneQuery.Level(sBoard);
			float zMult = 1f, eliteMult = 1f, effectiveMult = 1f;
			string multOwner = null;
			ModLevelRegistry.TryGetEffectivePointMultipliersForContext(gm, level, ModLevelRegistry.CurrentLevelId, out zMult, out eliteMult, out effectiveMult, out multOwner);
			if (float.IsNaN(eliteMult) || float.IsInfinity(eliteMult) || eliteMult < 0f) eliteMult = 1f;
			int ratioIdx = GetBudgetRatioIndex();
			bool unlimited = GetUnlimited();
			double carry = 0.0;
			for (int w = 0; w < theWaves; w++)
			{
				int originalPoints = ModWaveApi.GetWaveZombiePoints(sBoard, w);
				int explicitElite = ModWaveApi.GetWaveElitePoints(sBoard, w);
				double rawElitePoints;
				int budget;
				bool explicitUse = explicitElite >= 0;
				if (explicitUse)
				{
					rawElitePoints = explicitElite;
					budget = explicitElite;
					carry = 0.0;
				}
				else
				{
					rawElitePoints = (double)originalPoints * sRatioNum[ratioIdx] / sRatioDen[ratioIdx] * eliteMult + carry;
					budget = (int)Math.Floor(rawElitePoints + 1e-9);
					carry = rawElitePoints - budget;
					if (carry < 0.0) carry = 0.0;
				}
				int budgetBeforeFormula = budget;
				if (!explicitUse) budget = ModLevelSpawnApi.ApplyWavePointsFormula(sBoard, w, budget, true);
				EliteWavesWavePlan plan = new EliteWavesWavePlan();
				plan.PoolPointsBudget = Math.Max(0, budget);
				plan.Unlimited = unlimited;
				plan.Remaining = plan.PoolPointsBudget;
				int[] zPlan = ModWaveApi.GetWaveZombiePlan(sBoard, w);
				int[] aPlan = ModWaveApi.GetWaveArchetypePlan(sBoard, w);
				for (int i = 0; i < zPlan.Length; i++)
				{
					int archId = i < aPlan.Length ? aPlan[i] : 0;
					if (archId <= 0) continue;
					ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(archId);
					if (!IsEliteArchetype(def, archId)) continue;
					EliteWavesPoolEntry entry = new EliteWavesPoolEntry();
					entry.Id = string.IsNullOrEmpty(def.NamespacedId) ? def.Id : def.NamespacedId;
					entry.ArchetypeId = archId;
					entry.BaseZombieType = ModContentRegistry.GetZombieEffectiveBaseType(archId);
					entry.BaseArchetypeId = EliteWavesConfig.GetEliteBaseArchetypeId(archId);
					entry.BaseElitePoints = def.ElitePoints;
					entry.ElitePoints = Math.Max(0, ModContentRegistry.GetElitePoints(archId, sBoard, w));
					entry.Weight = def.ZombieWeight;
					plan.Selected.Add(entry);
					plan.Spent += entry.ElitePoints;
				}
				plan.PlannerExtraSpent = ModWavePlanExtensions.GetWaveClaimedBudget(sBoard, w);
				plan.Remaining = Math.Max(0, plan.PoolPointsBudget - plan.Spent - plan.PlannerExtraSpent);
				if (plan.PoolPointsBudget < plan.Spent + plan.PlannerExtraSpent) plan.Overdraw = true;
				EliteWavesPreplannedMeta meta = new EliteWavesPreplannedMeta();
				meta.Plan = plan;
				meta.OriginalPoints = originalPoints;
				meta.BudgetBeforeFormula = budgetBeforeFormula;
				meta.ExplicitElite = explicitUse;
				meta.RatioLabel = explicitUse ? "explicit" : sRatioLabels[ratioIdx];
				meta.RawElitePoints = rawElitePoints;
				meta.CarryAfter = carry;
				meta.ZombieMult = zMult;
				meta.EliteMult = eliteMult;
				meta.PlanCount = zPlan.Length;
				metas[w] = meta;
			}
			sPreplanned = metas;
			sEliteBudgetCarry = carry;
		}

		/// <summary>把系统1当前波待转化队列 + 五行精英点数 + 最近摘要实时写入关卡级 MOD 数据（随后自动随存档持久化）。</summary>
		private static void SaveStateToBoard()
		{
			if (sBoard == null) return;
			if (sEffective != EliteWavesEffective.System1 || sCurrentPlan == null)
			{
				ModSaveApi.RemoveBoardData(sBoard, StateKey);
				return;
			}
			try
			{
				JObject root = new JObject();
				root["v"] = 3;
				root["preplanned"] = sPreplannedMode;
				root["wave"] = sCurrentWave;
				JArray rows = new JArray();
				for (int i = 0; i < sRowPoints.Length; i++) rows.Add(sRowPoints[i]);
				root["rowPoints"] = rows;
				JArray pending = new JArray();
				foreach (KeyValuePair<int, Queue<EliteWavesPoolEntry>> kv in sCurrentPlan.Pending)
				{
					if (kv.Value == null || kv.Value.Count == 0) continue;
					JObject group = new JObject();
					group["base"] = kv.Key;
					JArray items = new JArray();
					foreach (EliteWavesPoolEntry entry in kv.Value)
					{
						// 原型本地名可能在不同 MOD 中重复。保存完整标识，旧档仍可按唯一短名恢复。
						string id = ModContentRegistry.GetZombieArchetype(entry.ArchetypeId)?.NamespacedId;
						if (string.IsNullOrEmpty(id)) id = entry.Id;
						items.Add(new JObject { ["id"] = id, ["archetypeId"] = entry.ArchetypeId, ["points"] = entry.ElitePoints, ["base"] = entry.BaseZombieType });
					}
					group["items"] = items;
					pending.Add(group);
				}
				root["pending"] = pending;
				root["poolBudget"] = sCurrentPlan.PoolPointsBudget;
				root["waveEliteRemaining"] = sWaveEliteBudgetRemaining;
				root["waveZombieRemaining"] = sWaveZombieBudgetRemaining;
				root["unlimited"] = sCurrentPlan.Unlimited;
				root["remaining"] = sCurrentPlan.Remaining;
				root["spent"] = sCurrentPlan.Spent;
				root["plannerExtra"] = sCurrentPlan.PlannerExtraSpent;
				root["eliteBudgetCarry"] = sEliteBudgetCarry;
				root["summary"] = sLastSummary ?? string.Empty;
				string json = root.ToString(Newtonsoft.Json.Formatting.None);
				ModSaveApi.SetBoardData(sBoard, StateKey, json);
			}
			catch (Exception ex)
			{
				EliteWavesLog.Warn("保存系统1待转化状态异常（已忽略）: " + ex.Message);
			}
		}

		private static bool RestoreStateFromJson(string theJson)
		{
			try
			{
				JObject root = JObject.Parse(theJson);
				int version = (int)(root["v"] ?? 1);
				if (version != 1 && version != 2 && version != 3)
				{
					EliteWavesLog.Warn("LevelLoaded 状态版本不识别，忽略: v=" + version);
					return false;
				}
				EliteWavesWavePlan plan = new EliteWavesWavePlan();
				JArray rows = root["rowPoints"] as JArray;
				int[] restoredRows = RestoreRowPoints(ModNativeWorldApi.GetGridRows(sBoard), rows);
				plan.Unlimited = root["unlimited"] != null ? (bool)root["unlimited"] : GetUnlimited();
				JArray pending = root["pending"] as JArray;
				int restoredCount = 0;
				if (pending != null)
				{
					foreach (JToken groupToken in pending)
					{
						JArray items = groupToken["items"] as JArray;
						if (items == null) continue;
						Queue<EliteWavesPoolEntry> queue = new Queue<EliteWavesPoolEntry>();
						foreach (JToken item in items)
						{
							string id = (string)item["id"];
							if (string.IsNullOrEmpty(id)) continue;
							int archetypeId = ModContentRegistry.GetZombieArchetypeId(id);
							ModZombieArchetypeDefinition def = archetypeId >= 0 ? ModContentRegistry.GetZombieArchetype(archetypeId) : null;
							if (def == null || !def.IsActive)
							{
								EliteWavesLog.Warn("LevelLoaded 恢复队列跳过未注册/未激活精英: " + id);
								continue;
							}
							EliteWavesPoolEntry entry = new EliteWavesPoolEntry();
							entry.Id = string.IsNullOrEmpty(def.NamespacedId) ? def.Id : def.NamespacedId;
							entry.ArchetypeId = archetypeId;
							entry.BaseZombieType = ModContentRegistry.GetZombieEffectiveBaseType(archetypeId);
							entry.BaseArchetypeId = EliteWavesConfig.GetEliteBaseArchetypeId(archetypeId);
							entry.BaseElitePoints = def.ElitePoints;
							entry.ElitePoints = Math.Max(0, (int)(item["points"] ?? def.ElitePoints));
							entry.Weight = def.ZombieWeight;
							queue.Enqueue(entry); plan.Selected.Add(entry); restoredCount++;
						}
						// 按条目当前真实的槽位键重新归组（兼容修复前旧存档中挂错队列的条目），避免把子精英排到原版槽位键下。
						if (queue.Count > 0)
						{
							foreach (EliteWavesPoolEntry entry in queue)
							{
								int sk = EliteWavesSystem1.EntrySlotKey(entry);
								Queue<EliteWavesPoolEntry> target;
								if (!plan.Pending.TryGetValue(sk, out target)) { target = new Queue<EliteWavesPoolEntry>(); plan.Pending[sk] = target; }
								target.Enqueue(entry);
							}
						}
					}
				}
				plan.PoolPointsBudget = root["poolBudget"] != null ? (int)root["poolBudget"] : 0;
				plan.Spent = root["spent"] != null ? (int)root["spent"] : 0;
				plan.PlannerExtraSpent = root["plannerExtra"] != null ? Math.Max(0, (int)root["plannerExtra"]) : 0;
				plan.Remaining = root["remaining"] != null ? (int)root["remaining"] : Math.Max(0, plan.PoolPointsBudget - plan.Spent);
				sWaveEliteBudgetRemaining = Math.Clamp((int)(root["waveEliteRemaining"] ?? plan.PoolPointsBudget), 0, Math.Max(0, plan.PoolPointsBudget));
				sWaveZombieBudgetRemaining = root["waveZombieRemaining"] != null ? Math.Max(0, (int)root["waveZombieRemaining"]) : 0;
				sCurrentPlan = plan;
				sCurrentWave = (int)(root["wave"] ?? -1);
				if (sPreplannedMode && sPreplanned != null && sCurrentWave >= 0 && sCurrentWave < sPreplanned.Length && sPreplanned[sCurrentWave] != null)
				{
					sPreplanned[sCurrentWave].Plan.PlannerExtraSpent = plan.PlannerExtraSpent;
					sPreplanned[sCurrentWave].Plan.Spent = plan.Spent;
				}
				sRowPoints = restoredRows;
				sEliteBudgetCarry = root["eliteBudgetCarry"] != null ? (double)root["eliteBudgetCarry"] : 0.0;
				if (double.IsNaN(sEliteBudgetCarry) || double.IsInfinity(sEliteBudgetCarry) || sEliteBudgetCarry < 0.0 || sEliteBudgetCarry >= 1.0) sEliteBudgetCarry = 0.0;
				sLastSummary = (string)(root["summary"] ?? string.Empty);
				EliteWavesLog.Info("LevelLoaded 已恢复系统1待转化状态: wave=" + sCurrentWave + " pending=" + restoredCount + " rowPoints=[" + string.Join(",", sRowPoints) + "]");
				return true;
			}
			catch (Exception ex)
			{
				EliteWavesLog.Warn("LevelLoaded 恢复系统1状态失败，已清空该状态: " + ex.Message);
				return false;
			}
		}

		internal static int[] RestoreRowPoints(int count, JArray rows)
		{
			int[] restored = new int[count];
			if (rows != null)
				for (int i = 0; i < restored.Length && i < rows.Count; i++) restored[i] = Math.Max(0, (int)rows[i]);
			return restored;
		}

		private static void OnLevelEnded(object sender, ModBoardEventArgs e)
		{
			if (sBoard == null || e == null || !object.ReferenceEquals(e.Board, sBoard)) return;
			EliteWavesLog.Info("[关卡结束] wave=" + sCurrentWave + " rowElitePoints=[" + string.Join(",", sRowPoints) + "] effective=" + sEffective);
			ModWavePlanExtensions.ClearSlotPlanAttachments(sBoard);
			CleanupPending("关卡结束");
			sBoard = null;
			sEffective = EliteWavesEffective.Disabled;
			sPool.Clear();
			sCurrentWave = -1;
			sEliteBudgetCarry = 0.0;
			sPreplanned = null;
			sPreplannedMode = false;
			sPreplannedLevelKey = null;
		}

		private static void CleanupPending(string theReason)
		{
			if (sCurrentPlan != null)
			{
				int count, points;
				EliteWavesSystem1.CountPending(sCurrentPlan.Pending, out count, out points);
				if (count > 0)
				{
					EliteWavesLog.Info("[弃置] " + theReason + ": 剩余未转化精英 " + count + " 只，点数 " + points + "（波次=" + sCurrentWave + "）");
				}
				sCurrentPlan.Pending.Clear();
				sCurrentPlan = null;
			}
			sWaveEliteBudgetRemaining = 0;
			sWaveZombieBudgetRemaining = 0;
			sRowPoints = Array.Empty<int>();
			if (sBoard != null) ModSaveApi.RemoveBoardData(sBoard, StateKey);
		}

		private static double NextUnit()
		{
			return sRng.NextDouble();
		}

		// ================= 调试菜单 =================
		private static void OnMenuInspect()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("elite_waves 状态: ");
			if (sBoard == null) sb.Append("当前不在关卡");
			else sb.Append("system=").Append(sEffective).Append(" wave=").Append(sCurrentWave).Append(" pool=").Append(sPool.Count).Append(" effectiveRowPoints=[").Append(string.Join(",", sRowPoints)).Append("]");
			sb.Append(" | ").Append(sLastSummary);
			EliteWavesLog.Info("[菜单查看] " + sb.ToString());
			Console.WriteLine("[elite_waves] " + sb.ToString());
		}

		private static void OnMenuReload()
		{
			string path = Path.Combine(sModDirectory, "config.json");
			sConfig = EliteWavesConfig.LoadOrFallback(path);
			if (sBoard != null && sEffective != EliteWavesEffective.Disabled) ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "菜单重载配置");
			OnMenuInspect();
		}
	}
}
