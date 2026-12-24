using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
		private const string DemoElitesId = "elite_waves.demo_elites";
		private const string StateKey = "elite_waves.system1_pending_v1";
		private static readonly string[] sRatioLabels = new string[] { "1/10", "1/8", "1/5", "1/4", "1/3", "1/2", "1/1", "2/1" };
		private static readonly int[] sRatioNum = new int[] { 1, 1, 1, 1, 1, 1, 1, 2 };
		private static readonly int[] sRatioDen = new int[] { 10, 8, 5, 4, 3, 2, 1, 1 };
		private static readonly string[] sChanceLabels = new string[] { "1/10", "1/8", "1/5", "1/4", "1/3", "1/2" };
		private static readonly int[] sChanceDen = new int[] { 10, 8, 5, 4, 3, 2 };
		private static readonly string[] sDemoIds = new string[] { "elite_waves.demo_cone", "elite_waves.demo_bucket" };

		private static bool sLoaded;
		private static bool sDemoRegistered;
		private static EliteWavesConfig sConfig = new EliteWavesConfig();
		private static readonly List<EliteWavesPoolEntry> sPool = new List<EliteWavesPoolEntry>();
		private static object sBoard;
		private static EliteWavesEffective sEffective = EliteWavesEffective.Disabled;
		private static EliteWavesWavePlan sCurrentPlan;
		private static int[] sRowPoints = new int[5];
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
			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			string modDir = Path.Combine(modsRoot, "elite_waves");
			EliteWavesLog.Configure(Path.Combine(modDir, "elite_waves_log.txt"));
			EliteWavesLog.Info("=== elite_waves v1.0.0 初始化 ===");
			sRng = new Random(unchecked(Environment.TickCount * 397 ^ (int)DateTime.UtcNow.Ticks));
			sConfig = EliteWavesConfig.LoadOrFallback(Path.Combine(modDir, "config.json"));
			sPool.Clear();
			sBoard = null;
			sEffective = EliteWavesEffective.Disabled;
			sCurrentPlan = null;
			sRowPoints = new int[5];
			sCurrentWave = -1;
			sDemoRegistered = false;
			sPoolRetryCooldown = 0;
			sEliteBudgetCarry = 0.0;

			ModConfigRegistry.RegisterChoice(SystemId, "精英出怪系统", new string[] { "系统1：按波次编排", "系统2：随机出怪" }, 0, OnChoiceChanged);
			ModConfigRegistry.RegisterChoice(BudgetRatioId, "系统1 精英预算倍率", sRatioLabels, 2, OnChoiceChanged);
			ModConfigRegistry.RegisterChoice(EliteChanceId, "系统2 精英化概率", sChanceLabels, 2, OnChoiceChanged);
			ModConfigRegistry.RegisterToggle(UnlimitedId, "无限制出精英怪", false, OnToggleChanged);
			ModConfigItem demoItem = ModConfigRegistry.RegisterToggle(DemoElitesId, "内置演示精英", true, OnDemoToggleChanged);
			if (demoItem.BoolValue) RegisterDemoElites();

			ModEvents.LevelStarted += OnLevelStarted;
			ModEvents.WaveStarted += OnWaveStarted;
			ModEvents.ZombieAdded += OnZombieAdded;
			ModEvents.LevelWon += OnLevelEnded;
			ModEvents.LevelLost += OnLevelEnded;
			ModEvents.LevelLoaded += OnLevelLoaded;
			EliteWavesApi.PreviewEliteResolver = PreviewResolveElite;
			ModMenuRegistry.RegisterItem("elite_waves.inspect", "查看本关精英允许池与最近一波结果", OnMenuInspect);
			ModMenuRegistry.RegisterItem("elite_waves.reload", "重新加载精英配置文件", OnMenuReload);
			EliteWavesSelfTests.RunAll();
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			EliteWavesLog.Info("=== elite_waves 卸载 ===");
			CleanupPending("MOD卸载");
			ModEvents.LevelStarted -= OnLevelStarted;
			ModEvents.WaveStarted -= OnWaveStarted;
			ModEvents.ZombieAdded -= OnZombieAdded;
			ModEvents.LevelWon -= OnLevelEnded;
			ModEvents.LevelLost -= OnLevelEnded;
			ModEvents.LevelLoaded -= OnLevelLoaded;
			EliteWavesApi.PreviewEliteResolver = null;
			sBoard = null;
			sEffective = EliteWavesEffective.Disabled;
			sPool.Clear();
			sRowPoints = new int[5];
			sCurrentWave = -1;
			sLastSummary = "尚未进入关卡";
			sDemoRegistered = false;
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

		private static void OnDemoToggleChanged(bool value)
		{
			EliteWavesLog.Info("配置变更: " + DemoElitesId + "=" + (value ? "开" : "关"));
			if (value) RegisterDemoElites();
			else UnregisterDemoElites();
			// 允许池缓存失效，本波/下一次出怪会重新解析
			sPool.Clear();
			if (sBoard != null && sEffective != EliteWavesEffective.Disabled)
			{
				ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "演示精英开关变更");
			}
		}

		private static void RegisterDemoElites()
		{
			if (sDemoRegistered) return;
			try
			{
				using (ModContext.Activate(new ModOwner("elite_waves", "精英出怪编排", Assembly.GetExecutingAssembly())))
				{
					if (!ModContentRegistry.IsZombieArchetypeActive(ModContentRegistry.GetZombieArchetypeId("elite_waves.demo_cone")))
					{
						ModZombieArchetypeDefinition cone = new ModZombieArchetypeDefinition();
						cone.Id = "elite_waves.demo_cone";
						cone.Name = "演示精英·疾风路障";
						cone.BaseZombieType = (int)ZombieType.ZOMBIE_TRAFFIC_CONE;
						cone.ElitePoints = 1;
						cone.HealthScale = 1.25f;
						cone.BonusHealth = 10;
						cone.SpeedScale = 1.15f;
						cone.TintR = 255; cone.TintG = 205; cone.TintB = 120;
						cone.Description = "elite_waves 内置演示精英：1 点，路障底子，生命 ×1.25+10、速度 ×1.15";
						ModContentRegistry.RegisterZombieArchetype(cone);
					}
					if (!ModContentRegistry.IsZombieArchetypeActive(ModContentRegistry.GetZombieArchetypeId("elite_waves.demo_bucket")))
					{
						ModZombieArchetypeDefinition bucket = new ModZombieArchetypeDefinition();
						bucket.Id = "elite_waves.demo_bucket";
						bucket.Name = "演示精英·鎏金铁桶";
						bucket.BaseZombieType = (int)ZombieType.ZOMBIE_PAIL;
						bucket.ElitePoints = 2;
						bucket.HealthScale = 1.35f;
						bucket.BonusHealth = 25;
						bucket.SpeedScale = 1.1f;
						bucket.TintR = 255; bucket.TintG = 220; bucket.TintB = 110;
						bucket.Description = "elite_waves 内置演示精英：2 点，铁桶底子，生命 ×1.35+25、速度 ×1.1";
						ModContentRegistry.RegisterZombieArchetype(bucket);
					}
				}
				sDemoRegistered = true;
				EliteWavesLog.Info("内置演示精英已注册: elite_waves.demo_cone, elite_waves.demo_bucket");
			}
			catch (Exception ex)
			{
				EliteWavesLog.Error("注册演示精英失败: " + ex.Message);
			}
		}

		private static void UnregisterDemoElites()
		{
			if (!sDemoRegistered) return;
			try
			{
				for (int i = 0; i < sDemoIds.Length; i++) ModContentRegistry.UnregisterZombieArchetype(sDemoIds[i]);
				sDemoRegistered = false;
				EliteWavesLog.Info("内置演示精英已停用");
			}
			catch (Exception ex)
			{
				EliteWavesLog.Error("停用演示精英失败: " + ex.Message);
			}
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
			int denominator = GetEliteChanceDenominator();
			EliteWavesPoolEntry chosen;
			if (!EliteWavesSystem2.TryPickForType(sPool, theZombieType, denominator, NextUnit, out chosen,
				delegate(EliteWavesPoolEntry e) { return ModPoolSpawnApi.CanArchetypeSpawnInRow(theBoard, e.ArchetypeId, theGridY); }) || chosen == null) return 0;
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
			sRowPoints = new int[5];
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
			sRowPoints = new int[5];
			sCurrentWave = wave;
			if (sPool.Count == 0)
			{
				ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "WaveStarted 重试解析");
			}
			// 1) ModWaveApi 返回的该波僵尸点数已经乘过本关“僵尸点数倍率”；2) 先按系统1预算比例算出基础精英点数（保留小数）；3) 再乘本关“精英点数倍率”。
			int originalPoints = ModWaveApi.GetWaveZombiePoints(sBoard, wave);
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
			// 已被自定义波次预算选怪确定为具体 MOD 原型的槽位不参与原版精英再转化，避免浪费系统1精英预算/队列。
			int[] plan = ModWaveApi.GetWaveVanillaZombiePlan(sBoard, wave);
			bool unlimited = GetUnlimited();
			EliteWavesWavePlan result = EliteWavesSystem1.PlanWave(sPool, plan, budget, unlimited, NextUnit);
			sCurrentPlan = result;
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
			sLastSummary = "wave=" + wave + " zombiePointsAfterMult=" + originalPoints + " zombieMult=" + zMult + " eliteMult=" + eliteMult + " rawElitePoints=" + rawElitePoints.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " ratio=" + sRatioLabels[ratioIdx] + " budget=" + budget + " carry=" + sEliteBudgetCarry.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " planCount=" + plan.Length + " selected=" + result.Selected.Count + " spent=" + result.Spent + " remaining=" + result.Remaining + " overdraw=" + result.Overdraw;
			EliteWavesLog.Info("[系统1 选怪] " + sLastSummary);
			EliteWavesLog.Info("[系统1 波次详情] wave=" + wave + " plan=[" + countText.ToString().Trim() + "] selected=[" + selectedText + "] unlimited=" + unlimited + " safetyAborted=" + result.SafetyAborted);
			SaveStateToBoard();
		}

		private static void OnZombieAdded(object sender, ModZombieEventArgs e)
		{
			if (sBoard == null || e == null || e.Zombie == null || e.Board == null || !object.ReferenceEquals(e.Board, sBoard)) return;
			if (sEffective == EliteWavesEffective.Disabled) return;
			// 波次规划阶段已经选定具体 MOD 原型（基础新僵尸或预定精英形态）：不再由精英系统重复转化。
			if (ModWaveApi.IsPreselectedEliteWaveZombie(e.Zombie)) return;
			if (sEffective == EliteWavesEffective.System2)
			{
				ApplySystem2ToZombie(e, "[系统2 命中]", "[系统2]");
				return;
			}
			// 系统1 只处理关卡开始时 mZombiesInWave 预先计划的出怪；关卡中途动态出现的僵尸（召唤、墓碑、空投、额外生成等）改用系统2随机规则，且不消耗系统1待转化队列/行点数。
			if (!ModWaveApi.IsPredeterminedWaveSpawn(e.Zombie))
			{
				ApplySystem2ToZombie(e, "[系统2 命中/系统1动态怪]", "[系统2/系统1动态怪]");
				return;
			}
			// 系统1：ZombieAdded 内同帧转化，按实际出怪类型匹配队首并贪心填入最低行
			if (sCurrentPlan == null) return;
			EliteWavesPoolEntry entry;
			if (!EliteWavesSystem1.TryTakeForRow(sCurrentPlan.Pending, e.ZombieType, e.Row, sRowPoints, out entry,
				delegate(EliteWavesPoolEntry elite) { return ModPoolSpawnApi.CanArchetypeSpawnInRow(e.Board, elite.ArchetypeId, e.Row); })) return;
			bool converted = ModContentRegistry.TransformZombie(e.Zombie, entry.ArchetypeId, true, false);
			if (converted)
			{
				sRowPoints[e.Row] += entry.ElitePoints;
				string msg = "[系统1 转化] wave=" + sCurrentWave + " " + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + entry.Id + "(" + entry.ElitePoints + "点) 当前行点数=[" + sRowPoints[0] + "," + sRowPoints[1] + "," + sRowPoints[2] + "," + sRowPoints[3] + "," + sRowPoints[4] + "]";
				sLastSummary = msg;
				EliteWavesLog.Info(msg);
			}
			else
			{
				EliteWavesLog.Warn("[系统1] TransformZombie 失败，保持普通且不重试: wave=" + sCurrentWave + " type=" + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + entry.Id);
			}
			SaveStateToBoard();
		}

		/// <summary>系统2随机规则：1/N 概率并按基础原型从允许池加权选择；系统2整关与系统1下未预定的动态僵尸共用。</summary>
		private static void ApplySystem2ToZombie(ModZombieEventArgs e, string theHitPrefix, string theWarnPrefix)
		{
			if (sPool.Count == 0)
			{
				if (sPoolRetryCooldown > 0) { sPoolRetryCooldown--; return; }
				ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "ZombieAdded 重试解析");
				sPoolRetryCooldown = 128;
				if (sPool.Count == 0) return;
			}
			int denominator = GetEliteChanceDenominator();
			EliteWavesPoolEntry chosen;
			if (!EliteWavesSystem2.TryPickForType(sPool, e.ZombieType, denominator, NextUnit, out chosen,
				delegate(EliteWavesPoolEntry elite) { return ModPoolSpawnApi.CanArchetypeSpawnInRow(e.Board, elite.ArchetypeId, e.Row); })) return;
			bool ok = ModContentRegistry.TransformZombie(e.Zombie, chosen.ArchetypeId, true, false);
			if (ok)
			{
				string msg = theHitPrefix + " " + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + chosen.Id + "(" + chosen.ElitePoints + "点,base=" + chosen.BaseZombieType + ", chance=1/" + denominator + ")";
				sLastSummary = msg;
				EliteWavesLog.Info(msg);
			}
			else
			{
				EliteWavesLog.Warn(theWarnPrefix + " TransformZombie 失败，保持普通: type=" + ((ZombieType)e.ZombieType) + " row=" + e.Row + " -> " + chosen.Id);
			}
		}

		/// <summary>读档完成（ModSaveApi 数据段还原之后）：恢复系统1本波待转化队列与行点数，读档后继续按原计划转化。</summary>
		private static void OnLevelLoaded(object sender, ModBoardEventArgs e)
		{
			if (e == null || e.Board == null) return;
			CleanupPending("读档前清理旧棋盘状态");
			sBoard = e.Board;
			sCurrentWave = -1;
			sRowPoints = new int[5];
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
						items.Add(new JObject { ["id"] = entry.Id, ["archetypeId"] = entry.ArchetypeId, ["points"] = entry.ElitePoints, ["base"] = entry.BaseZombieType });
					}
					group["items"] = items;
					pending.Add(group);
				}
				root["pending"] = pending;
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
				int[] restoredRows = new int[5];
				if (rows != null)
				{
					for (int i = 0; i < 5 && i < rows.Count; i++) restoredRows[i] = (int)rows[i];
				}
				JArray pending = root["pending"] as JArray;
				int restoredCount = 0;
				if (pending != null)
				{
					foreach (JToken groupToken in pending)
					{
						int baseType = (int)(groupToken["base"] ?? 0);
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
							entry.Id = def.Id; entry.ArchetypeId = archetypeId; entry.BaseZombieType = ModContentRegistry.GetZombieEffectiveBaseType(archetypeId); entry.ElitePoints = def.ElitePoints;
							queue.Enqueue(entry); plan.Selected.Add(entry); restoredCount++;
						}
						if (queue.Count > 0) plan.Pending[baseType] = queue;
					}
				}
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

		private static void OnLevelEnded(object sender, ModBoardEventArgs e)
		{
			if (sBoard == null || e == null || !object.ReferenceEquals(e.Board, sBoard)) return;
			EliteWavesLog.Info("[关卡结束] wave=" + sCurrentWave + " rowElitePoints=[" + sRowPoints[0] + "," + sRowPoints[1] + "," + sRowPoints[2] + "," + sRowPoints[3] + "," + sRowPoints[4] + "] effective=" + sEffective);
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
			sRowPoints = new int[5];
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
			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			string path = Path.Combine(modsRoot, "elite_waves", "config.json");
			sConfig = EliteWavesConfig.LoadOrFallback(path);
			if (sBoard != null && sEffective != EliteWavesEffective.Disabled) ResolvePoolForBoard(ModSceneQuery.GameMode(sBoard), "菜单重载配置");
			OnMenuInspect();
		}
	}
}
