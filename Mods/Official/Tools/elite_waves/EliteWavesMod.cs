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
		private static int sWaveEliteBudgetRemaining; // 本波剩余精英预算池（实际精英转化与抽法术共同从中真扣；区别于 PlanWave 预留后的剩余零头）
		private static int sWaveZombieBudgetRemaining; // 本波普通僵尸点数侧预算：供非精英法术等额外消耗申报扣除，与精英预算完全隔离
		private static int[] sRowPoints = Array.Empty<int>();
		private static string sModDirectory;
		private static int sCurrentWave = -1;
		private static string sLastSummary = "尚未进入关卡";
		private static Random sRng = new Random();
		private static int sPoolRetryCooldown;
		/// <summary>系统1精英点数预算的小数余量（跨波次累积，避免 0.x 点被 int 截断成 0 而永远不出精英）。</summary>
		private static double sEliteBudgetCarry;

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
			ModConfigRegistry.RegisterChoice(BudgetRatioId, "系统1 精英预算倍率", sRatioLabels, 2, OnChoiceChanged);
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
		}

		// ================= 配置读取（回调后下一次使用立即取最新值） =================
		private static int GetConfiguredSystemIndex()
		{
			int v = ModConfigRegistry.GetChoice(SystemId, 0);
			return v == 1 ? 1 : 0;
		}

		private static int GetBudgetRatioIndex()
		{
			int v = ModConfigRegistry.GetChoice(BudgetRatioId, 2);
			return v < 0 || v >= sRatioNum.Length ? 2 : v;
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
			EliteWavesLog.Info("配置变更: " + SystemId + "=" + ModConfigRegistry.GetChoice(SystemId, 0) + ", " + BudgetRatioId + "=" + ModConfigRegistry.GetChoice(BudgetRatioId, 2) + ", " + EliteChanceId + "=" + ModConfigRegistry.GetChoice(EliteChanceId, 2));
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

		// ================= 事件 =================
		private static void OnLevelStarted(object sender, ModBoardEventArgs e)
		{
			if (e == null || e.Board == null) return;
			CleanupPending("新关卡开始清理旧状态");
			sBoard = e.Board;
			ModSaveApi.ClearOwnerBoardData(sBoard);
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
				ApplySystem2ToZombie(e, "[系统2 命中/预览转化]", "[系统2/预览转化]");
				return;
			}
			int initialArchetypeId = ModContentRegistry.GetArchetypeIdOfZombie(e.Zombie);
			// 波次规划阶段已经选定具体 MOD 原型（基础新僵尸或预定精英形态）：不再由精英系统重复转化。
			if (ModWaveApi.IsPreselectedEliteWaveZombie(e.Zombie))
			{
				int kind = sEffective == EliteWavesEffective.System1 ? 1 : 2;
				RunPostSpawnHooks(e, kind, initialArchetypeId, initialArchetypeId, initialArchetypeId > 0);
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
			CleanupPending("读档前清理旧棋盘状态");
			sBoard = e.Board;
			sCurrentWave = -1;
			sRowPoints = new int[ModNativeWorldApi.GetGridRows(sBoard)];
			sCurrentPlan = null;
			sPoolRetryCooldown = 0;
			sEliteBudgetCarry = 0.0;
			int gm = ModSceneQuery.GameMode(sBoard);
			int waves = ModWaveApi.GetNumWaves(sBoard);
			sEffective = ResolveEffectiveSystem(gm, waves, GetConfiguredSystemIndex());
			if (sEffective == EliteWavesEffective.Disabled)
			{
				sPool.Clear();
				EliteWavesLog.Info("LevelLoaded: 我是僵尸模式，精英出怪保持禁用");
				return;
			}
			ResolvePoolForBoard(gm, "LevelLoaded");
			string saved = ModSaveApi.GetBoardData(sBoard, StateKey);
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
				root["v"] = 1;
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
				if (version != 1)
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
				plan.Remaining = root["remaining"] != null ? (int)root["remaining"] : Math.Max(0, plan.PoolPointsBudget - plan.Spent);
				sWaveEliteBudgetRemaining = Math.Clamp((int)(root["waveEliteRemaining"] ?? plan.PoolPointsBudget), 0, Math.Max(0, plan.PoolPointsBudget));
				sWaveZombieBudgetRemaining = root["waveZombieRemaining"] != null ? Math.Max(0, (int)root["waveZombieRemaining"]) : 0;
				sCurrentPlan = plan;
				sCurrentWave = (int)(root["wave"] ?? -1);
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
			CleanupPending("关卡结束");
			sBoard = null;
			sEffective = EliteWavesEffective.Disabled;
			sPool.Clear();
			sCurrentWave = -1;
			sEliteBudgetCarry = 0.0;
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
