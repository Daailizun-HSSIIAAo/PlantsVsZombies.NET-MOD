// ============================================================================
// 波次规划 API：
// 1) 只读查询：波数、每波僵尸点数预算、每波计划怪名单/自定义原型计划快照；
// 2) 自定义波次选怪：按关卡注册候选规则，将原版出怪池与 MOD 普通基础原型放进同一个预算选怪循环。
//    只抽基础原型、只消耗 ZombiePoints；精英形态不进入随机原型池，升级只消耗独立的 ElitePoints。
// 预算在 Board.PickZombieWaves 规划时持久化；自定义原型槽位随 MOD 存档段保存并在读档后恢复。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace Lawn.Modding
{
	/// <summary>自定义波次候选项：仅接受普通基础原型（ElitePoints=0 且无父级）；精英形态不参与随机原型抽取，由独立精英点数/精英系统在出怪时升级。</summary>
	public sealed class ModWaveZombieOption
	{
		/// <summary>完整命名空间原型 Id（owner:local），或由注册调用方 Owner 解析的本地 Id。</summary>
		public string ArchetypeId = string.Empty;
		/// <summary>权重覆盖；&lt;=0（默认0）时使用原型注册的默认权重 ZombieWeight（若默认权重也 &lt;=0，则该原型不参与随机抽取）。与同规则原版候选权重一起加权随机。</summary>
		public int Weight = 0;
		/// <summary>最早可出现波次（0 起始，含）。</summary>
		public int MinWave = 0;
		/// <summary>最晚可出现波次（0 起始，含）；-1 表示不限。</summary>
		public int MaxWave = -1;
	}

	/// <summary>按自定义关卡 Id 注册的波次选怪规则。同一关卡多条规则时 Priority 大者生效。</summary>
	public sealed class ModWavePlanDefinition
	{
		public string Id = string.Empty;
		/// <summary>ModLevelRegistry.CurrentLevelId；例如 plant_zombie_plus.mini3。</summary>
		public string LevelKey = string.Empty;
		public int Priority = 0;
		/// <summary>是否把当前关卡原版 mZombieAllowed 出怪池一并放入统一预算选怪（花费取 ModContentRegistry.GetVanillaZombiePoints，默认是僵尸定义的 mZombieValue，可被点数提供者覆盖；权重取僵尸定义的 mPickWeight）。</summary>
		public bool IncludeVanillaPool = true;
		public List<ModWaveZombieOption> Options = new List<ModWaveZombieOption>();
	}

	public static class ModWaveApi
	{
		private const string PlanOwner = "pvz:core.mod_wave";
		private const string PlanKey = "custom_wave_plan_v1";
		private const string FlagsKey = "spawn_override_flags_v1";

		private sealed class RegisteredPlan
		{
			public string OwnerId;
			public string Id;
			public string NamespacedId;
			public ModWavePlanDefinition Definition;
			public bool IsActive;
		}
		private sealed class WaveCandidate
		{
			public bool IsCustom;
			public ZombieType VanillaType;
			public int ArchetypeId;
			public int Cost;
			public int Weight;
			public int MinWave;
			public int MaxWave;
		}

		private static readonly object sPlanLock = new object();
		private static readonly List<RegisteredPlan> sPlans = new List<RegisteredPlan>();

		/// <summary>注册自定义波次选怪规则；返回 owner:id。规则仅匹配 LevelKey 指定的自定义关卡。</summary>
		public static string RegisterWavePlan(ModWavePlanDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			if (string.IsNullOrWhiteSpace(theDefinition.Id)) throw new ArgumentException("Wave plan Id is required.", "theDefinition");
			if (string.IsNullOrWhiteSpace(theDefinition.LevelKey)) throw new ArgumentException("Wave plan LevelKey is required.", "theDefinition");
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			string ownerId = owner != null ? owner.Id : ModContext.CurrentOwnerId;
			if (string.IsNullOrWhiteSpace(ownerId)) throw new InvalidOperationException("A MOD owner context is required to register a wave plan.");
			string ns = ownerId + ":" + theDefinition.Id;
			lock (sPlanLock)
			{
				for (int i = sPlans.Count - 1; i >= 0; i--)
				{
					if (sPlans[i] != null && string.Equals(sPlans[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) sPlans.RemoveAt(i);
				}
				sPlans.Add(new RegisteredPlan { OwnerId = ownerId, Id = theDefinition.Id, NamespacedId = ns, Definition = theDefinition, IsActive = true });
			}
			return ns;
		}

		public static bool UnregisterWavePlan(string theId)
		{
			if (string.IsNullOrWhiteSpace(theId)) return false;
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			string ownerId = owner != null ? owner.Id : ModContext.CurrentOwnerId;
			string full = theId.IndexOf(':') >= 0 ? theId : ownerId + ":" + theId;
			lock (sPlanLock)
			{
				for (int i = sPlans.Count - 1; i >= 0; i--)
				{
					if (sPlans[i] != null && string.Equals(sPlans[i].NamespacedId, full, StringComparison.OrdinalIgnoreCase)) { sPlans.RemoveAt(i); return true; }
				}
			}
			return false;
		}

		public static int ClearWavePlansByOwner(string theOwnerId)
		{
			int count = 0;
			lock (sPlanLock)
			{
				for (int i = sPlans.Count - 1; i >= 0; i--)
				{
					if (sPlans[i] != null && string.Equals(sPlans[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sPlans.RemoveAt(i); count++; }
				}
			}
			return count;
		}

		private static RegisteredPlan FindPlanForLevel(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return null;
			RegisteredPlan best = null;
			lock (sPlanLock)
			{
				for (int i = 0; i < sPlans.Count; i++)
				{
					RegisteredPlan p = sPlans[i];
					if (p == null || !p.IsActive || p.Definition == null || !string.Equals(p.Definition.LevelKey, theLevelKey, StringComparison.OrdinalIgnoreCase)) continue;
					if (best == null || p.Definition.Priority >= best.Definition.Priority) best = p;
				}
			}
			return best;
		}

		/// <summary>当前关卡实际生效的波次规则命名空间 Id；无则 null。</summary>
		public static string GetActiveWavePlanId(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) return null;
			RegisteredPlan p = FindPlanForLevel(ModLevelRegistry.CurrentLevelId);
			return p != null ? p.NamespacedId : null;
		}

		/// <summary>已注册的波次规则命名空间 Id 列表（用于诊断/自检）。</summary>
		public static string[] GetRegisteredWavePlanIds()
		{
			lock (sPlanLock)
			{
				List<string> ids = new List<string>();
				for (int i = 0; i < sPlans.Count; i++) if (sPlans[i] != null && sPlans[i].IsActive) ids.Add(sPlans[i].NamespacedId);
				return ids.ToArray();
			}
		}

		/// <summary>
		/// 普通基础原型在自定义波次预算选怪中的花费=ZombiePoints。
		/// 精英形态不参与原型随机抽取，返回 0；精英升级只消耗独立的 ElitePoints（由 elite_waves 等升级机制处理）。
		/// 原型不存在/未激活返回 0。
		/// </summary>
		public static int GetCustomZombieWaveCost(int theArchetypeId)
		{
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive) return 0;
			if (def.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(theArchetypeId) >= 0) return 0;
			int cost = ModContentRegistry.GetZombiePoints(theArchetypeId);
			return cost > 0 ? cost : 1;
		}

		private static void AddCustomCandidate(List<WaveCandidate> theList, HashSet<int> theAdded, int theArchetypeId, int theWeight, int theMinWave, int theMaxWave)
		{
			if (theArchetypeId < 0 || !theAdded.Add(theArchetypeId)) return;
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive) return;
			int cost = GetCustomZombieWaveCost(theArchetypeId);
			// 精英形态绝不进入随机原型池；只抽普通基础原型。
			if (cost <= 0) { theAdded.Remove(theArchetypeId); return; }
			theList.Add(new WaveCandidate { IsCustom = true, ArchetypeId = theArchetypeId, Cost = cost, Weight = Math.Max(1, theWeight), MinWave = Math.Max(0, theMinWave), MaxWave = theMaxWave });
		}

		private static bool CandidateHasSpawnRow(Board theBoard, WaveCandidate theCandidate)
		{
			if (theBoard == null || theCandidate == null) return false;
			if (!theCandidate.IsCustom) return ModGridSpawnApi.HasAnySpawnRow(theBoard, theCandidate.VanillaType, 0);
			int baseType = ModContentRegistry.GetZombieSpawnBaseType(theCandidate.ArchetypeId);
			if (baseType < 0 || baseType >= (int)ZombieType.NUM_ZOMBIE_TYPES) return false;
			return ModGridSpawnApi.HasAnySpawnRow(theBoard, (ZombieType)baseType, theCandidate.ArchetypeId);
		}

		private static bool BuildCandidates(Board theBoard, RegisteredPlan thePlan, List<WaveCandidate> theCandidates)
		{
			ModWavePlanDefinition def = thePlan.Definition;
			HashSet<int> customAdded = new HashSet<int>();
			for (int i = 0; i < def.Options.Count; i++)
			{
				ModWaveZombieOption opt = def.Options[i];
				if (opt == null || string.IsNullOrWhiteSpace(opt.ArchetypeId)) continue;
				int id;
				if (!ModContentRegistry.TryGetZombieArchetypeId(opt.ArchetypeId, out id))
				{
					string qualified = opt.ArchetypeId.IndexOf(':') >= 0 ? opt.ArchetypeId : thePlan.OwnerId + ":" + opt.ArchetypeId;
					if (!ModContentRegistry.TryGetZombieArchetypeId(qualified, out id)) continue;
				}
				ModZombieArchetypeDefinition ad = ModContentRegistry.GetZombieArchetype(id);
				if (ad == null || !ad.IsActive) continue;
				// 候选项未显式指定权重时读取原型注册默认权重；注册权重<=0 表示该原型不参与随机原型池。
				int registeredWeight = ModContentRegistry.GetZombieWeight(id);
				int weight = opt.Weight > 0 ? opt.Weight : registeredWeight;
				if (weight <= 0) continue;
				int minWave = Math.Max(0, opt.MinWave);
				int maxWave = opt.MaxWave;
				AddCustomCandidate(theCandidates, customAdded, id, weight, minWave, maxWave);
			}
			if (def.IncludeVanillaPool && theBoard.mZombieAllowed != null)
			{
				int maxVanilla = Math.Min((int)ZombieType.NUM_ZOMBIE_TYPES, theBoard.mZombieAllowed.Length);
				for (int t = 0; t < maxVanilla; t++)
				{
					if (!theBoard.mZombieAllowed[t]) continue;
					ZombieType zt = (ZombieType)t;
					if (zt == ZombieType.ZOMBIE_INVALID) continue;
					try
					{
						ZombieDefinition zd = Zombie.GetZombieDefinition(zt);
						if (zd == null || zd.mZombieValue <= 0 || zd.mPickWeight <= 0) continue;
						// MOD 出怪时序：波次门槛豁免——原版候选 minWave 构建时置 0
						//（自定义选项显式 MinWave 为作者意图，保留）。
						bool modNoThreshold = theBoard.mModZombieAllowedOverridden || (Lawn.Modding.ModSpawnTimingRegistry.HasAny && Lawn.Modding.ModSpawnTimingRegistry.IsAllWavesAllowedEnabled());
						int minWave = modNoThreshold ? 0 : Math.Max(0, zd.mFirstAllowedWave - 1);
						int vanillaCost = ModContentRegistry.GetVanillaZombiePoints(zt, theBoard, theBoard != null ? theBoard.mCurrentWave : -1, zd.mZombieValue);
						if (vanillaCost <= 0) continue;
						theCandidates.Add(new WaveCandidate { IsCustom = false, VanillaType = zt, Cost = vanillaCost, Weight = zd.mPickWeight, MinWave = minWave, MaxWave = -1 });
					}
					catch { }
				}
			}
			return theCandidates.Count > 0;
		}

		/// <summary>供 Board.PickZombieWaves 调用：若当前关卡有生效规则则按统一预算填满本波（含原版+自定义），返回 true；否则 false 走原版循环。</summary>
		internal static bool TryPlanConfiguredWave(Board theBoard, int theWaveIndex, ZombiePicker thePicker)
		{
			try
			{
				RegisteredPlan plan = FindPlanForLevel(ModLevelRegistry.CurrentLevelId);
				if (plan == null) return false;
				List<WaveCandidate> candidates = new List<WaveCandidate>();
				if (!BuildCandidates(theBoard, plan, candidates)) return false;
				// MOD 出怪时序：无限制出怪（允许超支）——成本检查豁免，
				// 直接入选、预算转负即本波结束（槽位上限与 guard 双保险，无死循环）。
				bool modUnlimitedBudget = Lawn.Modding.ModSpawnTimingRegistry.HasAny && Lawn.Modding.ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled();
				int guard = 0;
				while (thePicker.mZombiePoints > 0 && thePicker.mZombieCount < GameConstants.MAX_ZOMBIES_IN_WAVE && guard++ < 5000)
				{
					long totalWeight = 0;
					for (int i = 0; i < candidates.Count; i++)
					{
						WaveCandidate c = candidates[i];
						if (!modUnlimitedBudget && c.Cost > thePicker.mZombiePoints) continue;
						if (theWaveIndex < c.MinWave) continue;
						if (c.MaxWave >= 0 && theWaveIndex > c.MaxWave) continue;
						if (!CandidateHasSpawnRow(theBoard, c)) continue;
						totalWeight += c.Weight;
					}
					if (totalWeight <= 0) break;
					int roll = RandomNumbers.NextNumber((int)Math.Min(totalWeight, int.MaxValue));
					WaveCandidate chosen = null;
					for (int i = 0; i < candidates.Count; i++)
					{
						WaveCandidate c = candidates[i];
						if (!modUnlimitedBudget && c.Cost > thePicker.mZombiePoints) continue;
						if (theWaveIndex < c.MinWave) continue;
						if (c.MaxWave >= 0 && theWaveIndex > c.MaxWave) continue;
						if (!CandidateHasSpawnRow(theBoard, c)) continue;
						roll -= c.Weight;
						if (roll < 0) { chosen = c; break; }
					}
					if (chosen == null) break;
					if (!chosen.IsCustom)
					{
						theBoard.PutZombieInWave(chosen.VanillaType, theWaveIndex, thePicker);
					}
					else
					{
						int slot = thePicker.mZombieCount;
						if (slot >= GameConstants.MAX_ZOMBIES_IN_WAVE) break;
						theBoard.mZombiesInWave[theWaveIndex, slot] = (ZombieType)ModContentRegistry.GetZombieSpawnBaseType(chosen.ArchetypeId);
						theBoard.mModWaveArchetypes[theWaveIndex, slot] = chosen.ArchetypeId;
						thePicker.mZombieCount++;
						if (thePicker.mZombieCount <= GameConstants.MAX_ZOMBIES_IN_WAVE) theBoard.mZombiesInWave[theWaveIndex, thePicker.mZombieCount] = ZombieType.ZOMBIE_INVALID;
						thePicker.mZombiePoints -= chosen.Cost;
					}
				}
				return true;
			}
			catch (Exception ex)
			{
				try { ModDiagnostics.Log("ModWave", "自定义波次规划失败，回退原版: " + ex.Message); } catch { }
				return false;
			}
		}

		// ================= 存档恢复 =================
		internal static void SaveCustomPlanToBoard(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				Dictionary<int, string> tokens = new Dictionary<int, string>();
				StringBuilder mapLines = new StringBuilder();
				StringBuilder slots = new StringBuilder();
				int customCount = 0;
				int waves = Math.Min(100, theBoard.mModWaveArchetypes.GetLength(0));
				int maxSlots = Math.Min(GameConstants.MAX_ZOMBIES_IN_WAVE, theBoard.mModWaveArchetypes.GetLength(1));
				for (int w = 0; w < waves; w++)
				{
					bool wroteWave = false;
					for (int s = 0; s < maxSlots; s++)
					{
						int id = theBoard.mModWaveArchetypes[w, s];
						if (id <= 0) continue;
						string token;
						if (!tokens.TryGetValue(id, out token))
						{
							ModZombieArchetypeDefinition d = ModContentRegistry.GetZombieArchetype(id);
							if (d == null || string.IsNullOrEmpty(d.NamespacedId)) continue;
							token = "A" + (tokens.Count + 1);
							tokens[id] = token;
							mapLines.Append(token).Append('=').Append(d.NamespacedId).Append('\n');
						}
						if (!wroteWave) { if (slots.Length > 0) slots.Append(';'); slots.Append(w).Append(':'); wroteWave = true; }
						else slots.Append(',');
						slots.Append(s).Append('=').Append(token);
						customCount++;
					}
				}
				if (theBoard.mModData == null) theBoard.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				Dictionary<string, string> map;
				if (!theBoard.mModData.TryGetValue(PlanOwner, out map) || map == null) { map = new Dictionary<string, string>(StringComparer.Ordinal); theBoard.mModData[PlanOwner] = map; }
				if (customCount == 0) { map.Remove(PlanKey); return; }
				string data = mapLines.ToString() + slots.ToString();
				// 128 个自定义槽 × 100 波的计划文本会超过旧的 60000 字节预算，扩容以允许完整恢复满槽计划。
				if (Encoding.UTF8.GetByteCount(data) > 262144) { map.Remove(PlanKey); return; }
				map[PlanKey] = data;
			}
			catch { }
		}

		internal static void RestoreCustomPlanFromBoard(Board theBoard)
		{
			if (theBoard == null) return;
			theBoard.mModWaveArchetypes = new int[100, GameConstants.ZOMBIE_WAVE_SLOT_CAPACITY];
			try
			{
				Dictionary<string, string> map;
				if (theBoard.mModData == null || !theBoard.mModData.TryGetValue(PlanOwner, out map) || map == null) return;
				string data;
				if (!map.TryGetValue(PlanKey, out data) || string.IsNullOrEmpty(data)) return;
				Dictionary<string, int> tokens = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
				string[] lines = data.Replace(';', '\n').Split('\n');
				for (int li = 0; li < lines.Length; li++)
				{
					string line = lines[li];
					if (string.IsNullOrEmpty(line)) continue;
					int eq = line.IndexOf('=');
					if (line[0] == 'A' && eq > 0)
					{
						string token = line.Substring(0, eq);
						string ns = line.Substring(eq + 1);
						int id = ModContentRegistry.GetZombieArchetypeId(ns);
						ModZombieArchetypeDefinition d = id >= 0 ? ModContentRegistry.GetZombieArchetype(id) : null;
						if (d != null && d.IsActive) tokens[token] = id;
						continue;
					}
					int colon = line.IndexOf(':');
					if (colon <= 0) continue;
					int wave;
					if (!int.TryParse(line.Substring(0, colon), out wave) || wave < 0 || wave >= 100) continue;
					string[] parts = line.Substring(colon + 1).Split(',');
					for (int pi = 0; pi < parts.Length; pi++)
					{
						int e = parts[pi].IndexOf('=');
						if (e <= 0) continue;
						int slot, id;
						if (!int.TryParse(parts[pi].Substring(0, e), out slot) || slot < 0 || slot >= GameConstants.MAX_ZOMBIES_IN_WAVE) continue;
						if (tokens.TryGetValue(parts[pi].Substring(e + 1), out id)) theBoard.mModWaveArchetypes[wave, slot] = id;
					}
				}
			}
			catch { theBoard.mModWaveArchetypes = new int[100, GameConstants.ZOMBIE_WAVE_SLOT_CAPACITY]; }
		}

		// 出怪覆盖开关（自定义出怪表/出怪计划是否已接管运行时选怪）：随关卡初始化写入 Board KV，
		// 与波次计划同载体；读档后由 RestoreSpawnOverrideFlags 恢复。缺省 false 保证旧档安全降级。
		internal static void SaveSpawnOverrideFlags(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				bool planOv = theBoard.mModSpawnPlanOverridden;
				bool allowedOv = theBoard.mModZombieAllowedOverridden;
				if (!planOv && !allowedOv)
				{
					Dictionary<string, string> existing;
					if (theBoard.mModData != null && theBoard.mModData.TryGetValue(PlanOwner, out existing) && existing != null) existing.Remove(FlagsKey);
					return;
				}
				if (theBoard.mModData == null) theBoard.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				Dictionary<string, string> map;
				if (!theBoard.mModData.TryGetValue(PlanOwner, out map) || map == null) { map = new Dictionary<string, string>(StringComparer.Ordinal); theBoard.mModData[PlanOwner] = map; }
				map[FlagsKey] = (planOv ? "1" : "0") + (allowedOv ? "1" : "0");
			}
			catch { }
		}

		internal static void RestoreSpawnOverrideFlags(Board theBoard)
		{
			if (theBoard == null) return;
			theBoard.mModSpawnPlanOverridden = false;
			theBoard.mModZombieAllowedOverridden = false;
			try
			{
				Dictionary<string, string> map;
				if (theBoard.mModData == null || !theBoard.mModData.TryGetValue(PlanOwner, out map) || map == null) return;
				string data;
				if (!map.TryGetValue(FlagsKey, out data) || data == null || data.Length < 2) return;
				theBoard.mModSpawnPlanOverridden = data[0] == '1';
				theBoard.mModZombieAllowedOverridden = data[1] == '1';
			}
			catch { theBoard.mModSpawnPlanOverridden = false; theBoard.mModZombieAllowedOverridden = false; }
		}

		// ================= 查询 =================
		/// <summary>本关总波数（Board.mNumWaves）。无波次关卡为 0。</summary>
		public static int GetNumWaves(object theBoard)
		{
			Board board = theBoard as Board;
			return board != null ? board.mNumWaves : 0;
		}

		/// <summary>
		/// 指定波次规划时用于随机出怪的僵尸点数预算。越界或无效棋盘返回 0。
		/// </summary>
		public static int GetWaveZombiePoints(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100) return 0;
			return board.GetWaveZombiePointsAt(theWaveIndex);
		}

		/// <summary>
		/// 指定波次由 ModLevelSpawnApi.SetWavePoints 显式覆盖的精英点数预算；-1 表示未覆盖，走精英系统自身比例公式。
		/// </summary>
		public static int GetWaveElitePoints(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100) return -1;
			int zombiePoints, elitePoints; string owner;
			if (!ModLevelSpawnApi.TryGetWavePointsForBoard(board, theWaveIndex, out zombiePoints, out elitePoints, out owner)) return -1;
			return elitePoints;
		}

		/// <summary>
		/// 指定波次的计划怪类型名单快照（ZombieType 的 int，按槽位顺序，不含终止项）。
		/// 自定义原型槽位返回其占位宿主基础类型；需要具体原型 Id 时使用 GetWaveArchetypePlan。
		/// </summary>
		public static int[] GetWaveZombiePlan(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100 || board.mZombiesInWave == null) return new int[0];
			int length = 0;
			int max = Math.Min(GameConstants.MAX_ZOMBIES_IN_WAVE, board.mZombiesInWave.GetLength(1));
			while (length < max && board.mZombiesInWave[theWaveIndex, length] != ZombieType.ZOMBIE_INVALID) length++;
			int[] result = new int[length];
			for (int i = 0; i < length; i++) result[i] = (int)board.mZombiesInWave[theWaveIndex, i];
			return result;
		}

		/// <summary>
		/// 指定波次可供原版精英升级系统处理的名单快照：包含原版槽位与自定义基础原型槽位（以宿主基础类型表示），
		/// 仅跳过在波次规划时已经是具体精英形态的槽位（避免对预定精英二次转化）。
		/// </summary>
		public static int[] GetWaveVanillaZombiePlan(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100 || board.mZombiesInWave == null) return new int[0];
			System.Collections.Generic.List<int> list = new System.Collections.Generic.List<int>();
			int max = Math.Min(GameConstants.MAX_ZOMBIES_IN_WAVE, board.mZombiesInWave.GetLength(1));
			for (int i = 0; i < max; i++)
			{
				ZombieType z = board.mZombiesInWave[theWaveIndex, i];
				if (z == ZombieType.ZOMBIE_INVALID) break;
				int customId = board.mModWaveArchetypes != null && i < board.mModWaveArchetypes.GetLength(1) ? board.mModWaveArchetypes[theWaveIndex, i] : 0;
				if (customId > 0)
				{
					ModZombieArchetypeDefinition cd = ModContentRegistry.GetZombieArchetype(customId);
					if (cd != null && (cd.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(customId) >= 0)) continue;
				}
				list.Add((int)z);
			}
			return list.ToArray();
		}

		/// <summary>
		/// 指定波次每个槽位的自定义原型 Id 快照：与 GetWaveZombiePlan 槽位一一对应，0 表示该槽位是原版僵尸，正值为 MOD 原型数字 Id。
		/// </summary>
		public static int[] GetWaveArchetypePlan(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100 || board.mZombiesInWave == null || board.mModWaveArchetypes == null) return new int[0];
			int length = 0;
			int max = Math.Min(GameConstants.MAX_ZOMBIES_IN_WAVE, board.mZombiesInWave.GetLength(1));
			while (length < max && board.mZombiesInWave[theWaveIndex, length] != ZombieType.ZOMBIE_INVALID) length++;
			int[] result = new int[length];
			int arrMax = Math.Min(length, board.mModWaveArchetypes.GetLength(1));
			for (int i = 0; i < arrMax; i++) result[i] = board.mModWaveArchetypes[theWaveIndex, i];
			return result;
		}

		/// <summary>
		/// 写入指定波次的完整原型槽位计划（数组下标=槽位，0=原版槽位，&gt;0=该槽位直接生成自定义基础/精英原型）。
		/// 主要用于精英系统在关卡开始时预编排整关精英；会覆盖该波全部槽位并默认立即持久化到关卡存档。
		/// 只接受已注册且 IsActive 的原型；非法波次/原型返回 false 且不修改原计划。
		/// </summary>
		public static bool SetWaveArchetypePlan(object theBoard, int theWaveIndex, int[] theArchetypes, bool thePersist = true)
		{
			Board board = theBoard as Board;
			if (board == null || board.mModWaveArchetypes == null || board.mZombiesInWave == null) return false;
			if (theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= board.mModWaveArchetypes.GetLength(0)) return false;
			int capacity = Math.Min(GameConstants.MAX_ZOMBIES_IN_WAVE, Math.Min(board.mModWaveArchetypes.GetLength(1), board.mZombiesInWave.GetLength(1)));
			int length = theArchetypes != null ? Math.Min(theArchetypes.Length, capacity) : 0;
			for (int i = 0; i < length; i++)
			{
				int id = theArchetypes[i];
				if (id < 0) return false;
				if (id > 0)
				{
					ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(id);
					if (def == null || !def.IsActive) return false;
				}
			}
			for (int i = 0; i < capacity; i++) board.mModWaveArchetypes[theWaveIndex, i] = i < length ? theArchetypes[i] : 0;
			if (thePersist) SaveCustomPlanToBoard(board);
			return true;
		}

		/// <summary>把当前棋盘的完整原型槽位计划（mModWaveArchetypes）写入关卡 MOD 存档数据；多次 SetWaveArchetypePlan(..., false) 后调用一次即可。</summary>
		public static bool SaveWaveArchetypePlan(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null || board.mModWaveArchetypes == null) return false;
			SaveCustomPlanToBoard(board);
			return true;
		}

		/// <summary>该僵尸是否由波次开始时的初始 mZombiesInWave 计划直接出场；false 表示关卡进行中动态出现的僵尸（召唤、墓碑、空投、额外追加等）。</summary>
		public static bool IsPredeterminedWaveSpawn(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null && z.mModFromInitialWavePlan;
		}

		/// <summary>该僵尸由波次计划的自定义原型槽位（含预定精英）直接出怪时的真实槽位索引（0 起始）；原版计划槽位/动态生成/读档后既有僵尸/非僵尸返回 -1。</summary>
		public static int GetPlannedSlotIndex(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null ? z.mModWaveSlotIndex : -1;
		}

		/// <summary>该僵尸是否是在波次规划阶段已选定具体 MOD 原型（基础新僵尸或预定精英形态）并直接出场的计划僵尸。</summary>
		public static bool IsPreselectedCustomWaveZombie(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null && z.mModFromInitialWavePlan && z.mModZombieDefId > 0;
		}

		/// <summary>该僵尸是否是在波次规划阶段已选定为精英形态的计划僵尸（精英系统必须跳过，不能二次转化）。</summary>
		public static bool IsPreselectedEliteWaveZombie(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			if (z == null || !z.mModFromInitialWavePlan || z.mModZombieDefId <= 0) return false;
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(z.mModZombieDefId);
			return def != null && (def.ElitePoints > 0 || ModContentRegistry.GetZombieParentArchetypeId(z.mModZombieDefId) >= 0);
		}

		/// <summary>原版 GameConstants.ZOMBIE_WAVE_CUTSCENE：关卡预览（CutScene 街头预告）僵尸的 mFromWave 值。</summary>
		public const int FromWaveCutscenePreview = -2;
		/// <summary>原版 GameConstants.ZOMBIE_WAVE_UI：UI 展示僵尸的 mFromWave 值。</summary>
		public const int FromWaveUi = -3;

		/// <summary>获取僵尸的原始 mFromWave 来源标记（&gt;=0 波次索引，-1 调试刷怪，-2 关卡预览，-3 UI 展示，-4 进屋胜利僵尸）；非僵尸对象返回 int.MinValue。</summary>
		public static int GetZombieFromWave(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null ? z.mFromWave : int.MinValue;
		}

		/// <summary>该僵尸是否为关卡开始前的街头预告/选卡预览僵尸（CutScene，mFromWave=-2）。</summary>
		public static bool IsCutscenePreviewZombie(object theZombie) { return GetZombieFromWave(theZombie) == FromWaveCutscenePreview; }

		/// <summary>该僵尸是否为界面展示僵尸（UI 展示，mFromWave=-3）。</summary>
		public static bool IsUiDisplayZombie(object theZombie) { return GetZombieFromWave(theZombie) == FromWaveUi; }

		/// <summary>
		/// 该僵尸是否为非关卡实战的展示单位（关卡预览 -2 或 UI 展示 -3；不含 -1 调试刷怪，null/非僵尸返回 false）。
		/// 注意：预览怪允许被 MOD 转化原型/外观以提供出怪预览；但玩法逻辑（自动施法、法术绑定、亡语、派系能量、击杀统计、ZombieDied 计数等）应过滤这类单位——
		/// 原版在预览结束时 RemoveCutsceneZombies 会对它们统一 DieNoLoot，不过滤会误触发死亡召唤/奖励。
		/// </summary>
		public static bool IsNonGameplayZombie(object theZombie)
		{
			int wave = GetZombieFromWave(theZombie);
			return wave == FromWaveCutscenePreview || wave == FromWaveUi;
		}
	}
}
