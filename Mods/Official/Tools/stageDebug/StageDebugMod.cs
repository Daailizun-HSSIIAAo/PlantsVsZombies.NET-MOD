using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Lawn;
using Lawn.Modding;

namespace StageDebug
{
	/// <summary>
	/// 调试 MOD：进入关卡时输出整关波次规划（每波僵尸点数、精英点数、出怪列表、精英允许池/法术抽取规则），
	/// 每波实际出怪后再输出真实出怪列表、精英转化与每只僵尸当前的法术绑定/触发方式。
	/// 日志同时写入 MOD 目录 stage_debug_log.txt 与 Console。
	/// </summary>
	public static class StageDebugMod
	{
		private const string Owner = "stage_debug";
		private static readonly object sGate = new object();
		private static string sLogPath;
		private static object sBoard;
		private static bool sLoaded;
		private static bool sSmoke;
		private static object sLastPlanBoard;
		private static DateTime sLastPlanAt;
		private static bool sSmokeTriggered;
		private static IDisposable sWaveStartedSub;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			string dir = null;
			try { dir = theInfo != null && !string.IsNullOrEmpty(theInfo.Directory) ? theInfo.Directory : ModLoader.GetModDirectory(Owner); } catch { }
			if (string.IsNullOrEmpty(dir)) dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods", Owner);
			sLogPath = Path.Combine(dir, "stage_debug_log.txt");
			try
			{
				string[] args = Environment.GetCommandLineArgs();
				for (int i = 0; i < args.Length; i++)
					if (args[i] == "--stage-debug-smoke" || args[i] == "--stage-debug-smoke=on") sSmoke = true;
			}
			catch { }
			Log("=== stage_debug 初始化 === 日志=" + sLogPath);

			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModLevelEventApi.LevelLoaded += OnLevelLoaded;
			// 强类型订阅在 elite_waves 之后执行（本 MOD 加载顺序靠后），可在其 OnWaveStarted 选怪后、实际 AddZombie 前输出本波预定精英。
			ModLevelEventApi.WaveStarted += OnWaveStartedTyped;
			// 使用 Flow 上下文读取 ctx.Wave（0 起始），不依赖强类型事件的 Level 字段语义。
			sWaveStartedSub = ModLevelEventApi.On(ModLevelEventKind.WaveStarted, OnWaveStartedFlow);
			ModMenuRegistry.RegisterItem("stage_debug.dump_current", "输出当前关卡波次/法术调试信息", OnMenuDump, ModMenuScope.InGame);
			Log("已订阅 LevelStarted/LevelLoaded/WaveStarted；MOD 菜单可手动重输出当前关卡。");
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			try { ModLevelEventApi.LevelStarted -= OnLevelStarted; } catch { }
			try { ModLevelEventApi.LevelLoaded -= OnLevelLoaded; } catch { }
			try { ModLevelEventApi.WaveStarted -= OnWaveStartedTyped; } catch { }
			try { if (sWaveStartedSub != null) sWaveStartedSub.Dispose(); } catch { }
			sWaveStartedSub = null;
			try { ModMenuRegistry.UnregisterItem("stage_debug.dump_current"); } catch { }
			sBoard = null;
			sLoaded = false;
			sSmoke = false;
			sSmokeTriggered = false;
			sLastPlanBoard = null;
		}

		private static void OnLevelStarted(object theSender, ModBoardEventArgs theArgs)
		{
			if (theArgs == null || theArgs.Board == null) return;
			sBoard = theArgs.Board;
			try
			{
				if (ShouldDumpPlan(theArgs.Board)) DumpLevelPlan(theArgs.Board, false);
				if (sSmoke && !sSmokeTriggered)
				{
					sSmokeTriggered = true;
					object smokeBoard = theArgs.Board;
					ModScheduler.After(smokeBoard, 3, delegate
					{
						try
						{
							MethodInfo spawn = smokeBoard.GetType().GetMethod("SpawnZombieWave", BindingFlags.Instance | BindingFlags.Public);
							if (spawn == null) { Log("[smoke] 找不到 SpawnZombieWave"); return; }
							Log("[smoke] 强制触发下一波（仅 --stage-debug-smoke 测试用）");
							spawn.Invoke(smokeBoard, null);
						}
						catch (Exception ex) { Log("[smoke] SpawnZombieWave 异常: " + ex.Message); }
					});
				}
			}
			catch (Exception ex) { Log("DumpLevelPlan(LevelStarted) 异常: " + ex.Message); }
		}

		private static void OnLevelLoaded(object theSender, ModBoardEventArgs theArgs)
		{
			if (theArgs == null || theArgs.Board == null) return;
			sBoard = theArgs.Board;
			try
			{
				if (ShouldDumpPlan(theArgs.Board)) DumpLevelPlan(theArgs.Board, true);
			}
			catch (Exception ex) { Log("DumpLevelPlan(LevelLoaded) 异常: " + ex.Message); }
		}

		private static bool ShouldDumpPlan(object theBoard)
		{
			DateTime now = DateTime.UtcNow;
			if (ReferenceEquals(sLastPlanBoard, theBoard) && (now - sLastPlanAt).TotalMilliseconds < 1500) return false;
			sLastPlanBoard = theBoard;
			sLastPlanAt = now;
			return true;
		}

		private static void OnWaveStartedFlow(ModLevelFlowContext theContext)
		{
			if (theContext == null || theContext.Board == null) return;
			object board = theContext.Board;
			int wave = theContext.Wave;
			// WaveStarted 在真正 AddZombie 之前触发；延后 3 tick 等出怪、精英转化与法术绑定全部完成。
			try
			{
				// WaveStarted 在真正 AddZombie 之前触发；延后 6 tick 等出怪、精英转化与法术绑定全部完成。
				ModScheduler.After(board, 6, delegate
				{
					try { DumpWaveActual(board, wave); } catch (Exception ex) { Log("DumpWaveActual wave=" + wave + " 异常: " + ex.Message); }
				});
			}
			catch (Exception ex) { Log("调度 WaveStarted 输出失败 wave=" + wave + ": " + ex.Message); }
		}

		/// <summary>
		/// 强类型 WaveStarted：在本波僵尸真正 AddZombie 之前运行，此时 elite_waves 系统1 已完成 PlanWave。
		/// 系统1 可提前列出本波预定精英队列；系统2 为逐只出怪时随机判定，无提前队列。
		/// </summary>
		private static void OnWaveStartedTyped(object theSender, ModBoardEventArgs theArgs)
		{
			if (theArgs == null || theArgs.Board == null) return;
			try
			{
				int wave = theArgs.Level;
				if (!EliteWavesProbe.IsLoaded)
				{
					Log("---------- wave#" + wave + " 开始（elite_waves 未加载）----------");
					return;
				}
				string system = EliteWavesProbe.GetEffective(theArgs.Board);
				if (system == "System1")
				{
					ElitePoolInfo[] selected = EliteWavesProbe.GetSelectedElites();
					if (selected.Length == 0)
					{
						Log("---------- wave#" + wave + " 精英预选队列(系统1): 无 ----------");
					}
					else
					{
						int totalPoints = 0;
						List<string> parts = new List<string>();
						for (int i = 0; i < selected.Length; i++)
						{
							ElitePoolInfo e = selected[i];
							ModZombieArchetypeDefinition def = e.ArchetypeId > 0 ? ModContentRegistry.GetZombieArchetype(e.ArchetypeId) : null;
							string name = def != null && !string.IsNullOrEmpty(def.Name) ? def.Name : e.Id;
							totalPoints += e.ElitePoints;
							parts.Add(name + "[" + e.Id + "](点=" + e.ElitePoints + ",base=" + ((ZombieType)e.BaseZombieType) + ")");
						}
						Log("---------- wave#" + wave + " 预定精英(系统1，关卡开始时已确定并写入出怪槽位): 共" + selected.Length + "只/" + totalPoints + "点 => " + string.Join("、", parts) + " ----------");
					}
				}
				else if (system == "System2")
				{
					Log("---------- wave#" + wave + " 预定精英: 系统2为逐只出怪时按概率/权重随机，无提前队列 ----------");
				}
				else
				{
					Log("---------- wave#" + wave + " 预定精英: 精英系统" + system + " ----------");
				}
			}
			catch (Exception ex) { Log("OnWaveStartedTyped 异常: " + ex.Message); }
		}

		private static void OnMenuDump()
		{
			object board = ModSceneQuery.CurrentBoard();
			if (board == null) { Log("[手动输出] 当前没有活动棋盘"); return; }
			try
			{
				DumpLevelPlan(board, false);
				int current = ModSceneQuery.Wave(board);
				if (current > 0) DumpWaveActual(board, current - 1);
			}
			catch (Exception ex) { Log("[手动输出] 异常: " + ex.Message); }
		}

		// ================= 关卡入口：整关规划 =================
		private static void DumpLevelPlan(object theBoard, bool theLoaded)
		{
			int mode = ModSceneQuery.GameMode(theBoard);
			int level = ModSceneQuery.Level(theBoard);
			string custom = ModLevelRegistry.CurrentLevelId ?? "-";
			string key = "-";
			try { key = ModLevelSpawnApi.GetLevelKeyForBoard(theBoard); } catch { }
			int waves = ModWaveApi.GetNumWaves(theBoard);
			float zMult = 1f, eMult = 1f, effMult = 1f;
			string multOwner = null;
			try
			{
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext(mode, level, ModLevelRegistry.CurrentLevelId,
					out zMult, out eMult, out effMult, out multOwner);
			}
			catch { }

			Log("========== " + (theLoaded ? "读取关卡" : "进入关卡") + " ==========");
			Log("关卡: key=" + key + " mode=" + (GameMode)mode + " level=" + level + " custom=" + custom + " 波数=" + waves);
			Log("点数倍率: 僵尸×" + FormatFloat(zMult) + " 精英独立×" + FormatFloat(eMult) + " 精英总×" + FormatFloat(effMult)
				+ " 来源=" + (string.IsNullOrEmpty(multOwner) ? "-" : multOwner));
			if (EliteWavesProbe.IsLoaded)
				Log("精英系统: " + EliteWavesProbe.DescribeConfig(theBoard));
			else
				Log("精英系统: elite_waves 未加载（仅输出显式覆盖的精英点数）");

			if (MagicProbe.IsAvailable)
			{
				string[] loadout = MagicProbe.GetAvailableSpellIds(theBoard);
				Log("玩家可用法术(loadout): " + (loadout.Length > 0 ? string.Join(", ", loadout) : "（空）"));
			}
			else
			{
				Log("法术信息: MagicLib 未加载（跳过法术池/绑定输出）");
			}

			ElitePoolInfo[] pool = EliteWavesProbe.GetPool();
			HashSet<string> poolSpellIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			HashSet<string> poolSpellNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (pool.Length > 0)
			{
				Log("精英允许池(本关共" + pool.Length + "个):");
				foreach (ElitePoolInfo elite in pool)
				{
					StringBuilder sb = new StringBuilder();
					sb.Append("  - ").Append(elite.Id)
						.Append(" | 基础=").Append(((ZombieType)elite.BaseZombieType).ToString())
						.Append(" | 精英点数=").Append(elite.ElitePoints)
						.Append(" | 权重=").Append(elite.Weight);
					if (MagicProbe.IsAvailable)
					{
						SpellRuleInfo rule = MagicProbe.DescribeRule(theBoard, elite.BaseZombieType, elite.ArchetypeId);
						sb.Append(" | 法术池=").Append(rule.Text);
						foreach (string id in rule.SpellIds) poolSpellIds.Add(id);
						foreach (string name in rule.SpellNames) poolSpellNames.Add(name);
					}
					Log(sb.ToString());
				}
			}
			else if (EliteWavesProbe.IsLoaded)
			{
				Log("精英允许池: 空（本关无可用精英，或系统为随机/禁用）");
			}
			string poolSpellText = poolSpellNames.Count > 0 ? string.Join("、", poolSpellNames) : "（无）";

			int[] predicted;
			string[] predictNotes;
			string effective = "Unknown";
			bool hasPrediction = EliteWavesProbe.TryPredictBudgets(theBoard, waves, out predicted, out predictNotes, out effective);
			if (!EliteWavesProbe.IsLoaded)
			{
				try { effective = "Disabled(未加载)"; } catch { }
			}
			Log("波次规划总览（0 起始）:");
			for (int w = 0; w < waves; w++)
			{
				int[] plan = ModWaveApi.GetWaveZombiePlan(theBoard, w);
				int[] archPlan = ModWaveApi.GetWaveArchetypePlan(theBoard, w);
				List<string> presetRules = new List<string>();
				List<string> plannedSpellTexts = new List<string>();
				if (MagicProbe.IsAvailable && archPlan != null)
				{
					for (int i = 0; i < archPlan.Length; i++)
					{
						int archId = archPlan[i];
						if (archId <= 0) continue;
						string[] plannedIds;
						int plannedTotal, plannedExtra;
						if (!MagicProbe.TryGetPreplannedSlotInfo(theBoard, w, i, out plannedIds, out plannedTotal, out plannedExtra)) continue;
						ModZombieArchetypeDefinition pdef = ModContentRegistry.GetZombieArchetype(archId);
						string pname = pdef != null ? (pdef.Name ?? pdef.Id) : ("#" + archId);
						int eliteCost = 0;
						try { eliteCost = Math.Max(0, ModContentRegistry.GetElitePoints(archId, theBoard, w)); } catch { }
						string spellPart;
						if (plannedIds.Length == 0) spellPart = "（预抽无法术）";
						else
						{
							List<string> snames = new List<string>();
							foreach (string sid in plannedIds) snames.Add(MagicProbe.GetSpellName(sid));
							spellPart = string.Join("、", snames);
						}
						plannedSpellTexts.Add(pname + "[槽" + i + "=>" + spellPart
							+ " 法耗=" + plannedTotal + ",自身=" + eliteCost + ",额外=" + plannedExtra + "]");
					}
				}
				if (MagicProbe.IsAvailable && archPlan != null)
				{
					HashSet<int> seen = new HashSet<int>();
					for (int i = 0; i < archPlan.Length; i++)
					{
						int archId = archPlan[i];
						if (archId <= 0 || !seen.Add(archId)) continue;
						ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(archId);
						if (def == null) continue;
						SpellRuleInfo rule = MagicProbe.DescribeRule(theBoard, def.BaseZombieType, archId);
						if (rule.SpellIds.Count > 0) presetRules.Add((def.Name ?? def.Id) + " => " + string.Join("、", rule.SpellNames));
					}
				}

				int zombiePoints = ModWaveApi.GetWaveZombiePoints(theBoard, w);
				int explicitElite = ModWaveApi.GetWaveElitePoints(theBoard, w);
				string eliteText;
				if (effective == "System1")
				{
					if (explicitElite >= 0) eliteText = explicitElite + "(显式覆盖)";
					else if (hasPrediction && predicted != null && w < predicted.Length) eliteText = predicted[w] + "(系统1预计 " + predictNotes[w] + ")";
					else eliteText = "?";
				}
				else if (effective == "System2")
				{
					eliteText = "系统2随机(无固定预算" + (explicitElite >= 0 ? "; 显式值=" + explicitElite + "不生效" : "") + ")";
				}
				else if (effective == "Disabled")
				{
					eliteText = "禁用(0)" + (explicitElite >= 0 ? "(覆盖值=" + explicitElite + ")" : "");
				}
				else
				{
					eliteText = (explicitElite >= 0 ? explicitElite + "(显式覆盖)" : "未启用") + (EliteWavesProbe.IsLoaded ? "" : "");
				}

				StringBuilder line = new StringBuilder();
				line.Append("  wave#").Append(w)
					.Append(" | 僵尸点数=").Append(zombiePoints)
					.Append(" | 精英点数=").Append(eliteText)
					.Append(" | 出怪=").Append(FormatPlan(plan, archPlan));
				if (MagicProbe.IsAvailable)
				{
					line.Append(" | 可能法术=").Append(poolSpellText);
					if (presetRules.Count > 0) line.Append(" | 预定原型法术=").Append(string.Join("; ", presetRules));
				}
				if (plannedSpellTexts.Count > 0) line.Append(" | 预抽法术=").Append(string.Join("; ", plannedSpellTexts));
				Log(line.ToString());
			}
			Log("========== 关卡规划结束（每波实际出怪/法术绑定见后续 wave 输出） ==========");
		}

		// ================= 每波实际出怪与法术绑定 =================
		private static void DumpWaveActual(object theBoard, int theWave)
		{
			if (theBoard == null) return;
			Log("---------- wave#" + theWave + " 实际出怪 ----------");
			string planSummary = EliteWavesProbe.GetCurrentPlanSummary();
			if (!string.IsNullOrEmpty(planSummary)) Log("精英实际预算: " + planSummary);
			string summary = EliteWavesProbe.GetLastSummary();
			if (!string.IsNullOrEmpty(summary)) Log("精英系统最近摘要: " + summary);

			ModZombieView[] zombies = ModSceneApi.GetZombies(theBoard, true);
			int total = 0, eliteCount = 0, spellTotal = 0;
			Dictionary<int, int> allWaveCounts = new Dictionary<int, int>();
			for (int i = 0; i < zombies.Length; i++)
			{
				ModZombieView z = zombies[i];
				object raw = z.Zombie;
				if (raw == null) continue;
				int rawFromWave = -999;
				try { rawFromWave = ModWaveApi.GetZombieFromWave(raw); } catch { }
				int seen;
				allWaveCounts.TryGetValue(rawFromWave, out seen);
				allWaveCounts[rawFromWave] = seen + 1;
				if (ModWaveApi.IsNonGameplayZombie(raw)) continue;
				int fromWave = -999;
				try { fromWave = ModWaveApi.GetZombieFromWave(raw); } catch { }
				if (fromWave != theWave) continue;

				total++;
				ModZombieArchetypeDefinition def = z.ArchetypeId > 0 ? ModContentRegistry.GetZombieArchetype(z.ArchetypeId) : null;
				bool isElite = def != null && (def.ElitePoints > 0 || !string.IsNullOrEmpty(def.ParentNamespacedId));
				if (isElite) eliteCount++;
				string typeLabel;
				if (def != null)
					typeLabel = (isElite ? "精英:" : "原型:") + (string.IsNullOrEmpty(def.Name) ? def.Id : def.Name) + "[" + def.NamespacedId + "]";
				else
					typeLabel = ((ZombieType)z.ZombieType).ToString();

				List<HeldSpellInfo> spells = MagicProbe.IsAvailable ? MagicProbe.GetHeldSpells(theBoard, raw) : new List<HeldSpellInfo>();
				spellTotal += spells.Count;
				StringBuilder line = new StringBuilder();
				line.Append("  #").Append(total)
					.Append(" row=").Append(z.Row)
					.Append(" ").Append(typeLabel)
					.Append(" | 血量=").Append(z.Health).Append("/").Append(z.MaxHealth)
					.Append(" | 精英点=").Append(def != null ? def.ElitePoints : 0)
					.Append(" | 法术绑定=").Append(FormatSpells(spells));
				Log(line.ToString());
			}
			Log("本波实际合计: 数量=" + total + " 精英=" + eliteCount + " 法术绑定=" + spellTotal);
			if (total == 0)
			{
				List<string> diag = new List<string>();
				foreach (KeyValuePair<int, int> kv in allWaveCounts) diag.Add("fromWave=" + kv.Key + "×" + kv.Value);
				Log("诊断: 当前棋盘僵尸总数=" + zombies.Length + " 来源分布=" + (diag.Count > 0 ? string.Join(", ", diag) : "（无僵尸）") + " 当前mCurrentWave=" + ModSceneQuery.Wave(theBoard));
			}
			Log("---------- wave#" + theWave + " 结束 ----------");
		}

		// ================= 格式化 =================
		private static string FormatPlan(int[] thePlan, int[] theArchPlan)
		{
			if (thePlan == null || thePlan.Length == 0) return "（空）";
			List<string> runs = new List<string>();
			string last = null;
			int count = 0;
			for (int i = 0; i < thePlan.Length; i++)
			{
				int archId = theArchPlan != null && i < theArchPlan.Length ? theArchPlan[i] : 0;
				string label;
				if (archId > 0)
				{
					ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(archId);
					if (def != null)
					{
						bool elite = def.ElitePoints > 0 || !string.IsNullOrEmpty(def.ParentNamespacedId);
						label = (elite ? "精英:" : "原型:") + (string.IsNullOrEmpty(def.Name) ? def.Id : def.Name) + "[" + def.NamespacedId + "]";
					}
					else label = "Arch#" + archId;
				}
				else
				{
					label = ((ZombieType)thePlan[i]).ToString();
				}
				if (label == last) count++;
				else
				{
					if (last != null) runs.Add(count > 1 ? last + "×" + count : last);
					last = label;
					count = 1;
				}
			}
			if (last != null) runs.Add(count > 1 ? last + "×" + count : last);
			return string.Join(" + ", runs);
		}

		private static string FormatSpells(List<HeldSpellInfo> theSpells)
		{
			if (theSpells == null || theSpells.Count == 0) return "（无）";
			List<string> parts = new List<string>();
			for (int i = 0; i < theSpells.Count; i++)
			{
				HeldSpellInfo s = theSpells[i];
				StringBuilder sb = new StringBuilder();
				sb.Append(string.IsNullOrEmpty(s.Name) ? s.Id : s.Name).Append("[")
					.Append(s.Id).Append(",P=").Append(FormatFloat(s.Power));
				if (!string.IsNullOrEmpty(s.Trigger)) sb.Append(",触发=").Append(s.Trigger);
				sb.Append("]");
				parts.Add(sb.ToString());
			}
			return string.Join("、", parts);
		}

		private static string FormatFloat(float theValue)
		{
			return theValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
		}

		private static void Log(string theMessage)
		{
			string line = "[stage_debug] " + theMessage;
			try { Console.WriteLine(line); } catch { }
			try
			{
				if (string.IsNullOrEmpty(sLogPath)) return;
				lock (sGate)
				{
					string dir = Path.GetDirectoryName(sLogPath);
					if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
					File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + Environment.NewLine);
				}
			}
			catch { }
		}
	}
}
