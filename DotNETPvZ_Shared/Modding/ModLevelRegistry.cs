// ============================================================================
// 关卡新增 API（MOD 外置内容通过公开注册表扩展原版选关入口）
// * 支持迷你游戏 / 我是僵尸(I, Zombie) / 砸罐子(Vasebreaker) / 冒险模式；
// * 每个自定义关卡绑定一个原版模板 GameMode 启动（完整复用对应规则/资源），并在
//   棋盘初始化后通过 OnReady(board) 回调注入自定义内容（阳光、植物、僵尸、状态等）；
// * 入口布局可配置：默认接在原版卡片列表尾部；调用 SetEntryPageSize(category, n)
//   后原版 MiniGamesWidget 切换为 n 张/页的翻页模式（上一页/下一页/页码）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;

namespace Lawn.Modding
{
	public enum ModLevelCategory
	{
		MiniGame = 0,
		IZombie = 1,
		Vasebreaker = 2,
		Adventure = 3
	}

	public sealed class ModLevelDefinition
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		public string Name = string.Empty;
		public ModLevelCategory Category;
		/// <summary>原版 GameMode 的 int 值（例如 16=第一张迷你游戏；60=我是僵尸第一关；50=砸罐子第一关）。</summary>
		public int TemplateGameMode;
		public string Description = string.Empty;
		/// <summary>关卡棋盘 StartLevel 初始化完成后回调；参数为当前 Board（object），可调用公开 API 定制关卡内容。</summary>
		public Action<object> OnReady;
		/// <summary>冒险模式专用：复用的原版冒险关卡布局/波次模板编号（1~50，以原版 QuickPlay 模式独立运行，不污染主线进度）。</summary>
		public int AdventureTemplateLevel = 1;
		/// <summary>冒险模式通关奖励植物（SeedType int；原版基础植物或商店植物；-1=无奖励）。首次通关自动解锁并保存。</summary>
		public int RewardPlantSeedType = -1;
		/// <summary>
		/// 本自定义关卡自己的精英允许白名单（最高优先级，替换而不是合并其它来源）：
		/// null=未声明，按原有精英自身规则/config/defaultAllowed 解析；非 null=仅允许此列表中的精英（空数组=本关禁止所有精英）。
		/// 可在此初始化，或注册关卡后调用 ModLevelRegistry.RegisterAllowedElites / ClearAllowedElites。
		/// </summary>
		public string[] AllowedEliteIds;
	}

	/// <summary>自定义关卡入口：不依赖原版四类选关页，直接注册为指定 MOD 的功能项（标签/作用域/需作弊模式可配）。</summary>
	public sealed class ModLevelEntryDefinition
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		public string Label = string.Empty;
		public string Description = string.Empty;
		/// <summary>点击入口时启动的自定义关卡 Id；若 OnActivate 非空则优先调用 OnActivate。</summary>
		public string LevelId = string.Empty;
		/// <summary>完全自定义的入口动作（可打开自定义 UI/商店/大地图等）；为空时启动 LevelId。</summary>
		public Action OnActivate;
		public ModMenuScope Scope = ModMenuScope.Menu;
		public bool RequiresCheatMode;
	}

	public static class ModLevelRegistry
	{
		private static readonly List<ModLevelDefinition> sLevels = new List<ModLevelDefinition>();
		private static readonly List<ModLevelEntryDefinition> sEntries = new List<ModLevelEntryDefinition>();
		private static readonly Dictionary<ModLevelCategory, int> sPageSizes = new Dictionary<ModLevelCategory, int>();
		private static readonly Dictionary<ModLevelCategory, string> sPageOwners = new Dictionary<ModLevelCategory, string>();
		private static readonly object sLock = new object();
		private static ModLevelDefinition sPending;
		private static ModLevelDefinition sActiveDef;
		private static readonly HashSet<string> sAdventureCompleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static bool sProgressLoaded;
		/// <summary>为 true 且主线已通关时，原版冒险按钮优先进入下一个未通关的自定义冒险关卡；全通关后回退原版。</summary>
		public static bool EnableAdventureEntry;
		public static string CurrentLevelId;

		private static string ProgressFile
		{
			get { return System.IO.Path.Combine("Mods", "custom_level_progress.txt"); }
		}

		private static void LoadProgress()
		{
			if (sProgressLoaded) return;
			sProgressLoaded = true;
			try
			{
				if (System.IO.File.Exists(ProgressFile))
				{
					foreach (string line in System.IO.File.ReadAllLines(ProgressFile))
					{
						string id = line.Trim();
						if (id.Length > 0) sAdventureCompleted.Add(id);
					}
				}
			}
			catch { }
		}

		public static bool IsAdventureLevelCompleted(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock) { LoadProgress(); return sAdventureCompleted.Contains(theId); }
		}

		/// <summary>注册（或按 Id 覆盖）一个自定义关卡，返回定义。</summary>
		public static ModLevelDefinition Register(ModLevelDefinition theDefinition)
		{
			if (theDefinition == null || string.IsNullOrEmpty(theDefinition.Id)) throw new ArgumentException("关卡定义与 Id 不能为空");
			string[] allowedEliteIds = NormalizeAllowedEliteIds(theDefinition.AllowedEliteIds);
			if (string.IsNullOrEmpty(theDefinition.Name)) theDefinition.Name = theDefinition.Id;
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			int[] vals = (int[])Enum.GetValues(typeof(GameMode));
			int max = vals.Length > 0 ? vals.Max() : 0;
			if (theDefinition.Category == ModLevelCategory.Adventure)
			{
				theDefinition.AdventureTemplateLevel = Math.Max(1, Math.Min(50, theDefinition.AdventureTemplateLevel));
			}
			else if (theDefinition.TemplateGameMode < 0 || theDefinition.TemplateGameMode > max)
				throw new ArgumentException("无效的 TemplateGameMode: " + theDefinition.TemplateGameMode);
			lock (sLock)
			{
				ModLevelDefinition existing = sLevels.FirstOrDefault(l => string.Equals(l.Id, theDefinition.Id, StringComparison.OrdinalIgnoreCase));
				if (existing != null)
				{
					if (!string.IsNullOrEmpty(existing.OwnerId) && !string.Equals(existing.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("关卡 Id 冲突: " + theDefinition.Id + " 已属于 MOD " + existing.OwnerId + "，拒绝 " + owner + " 覆盖");
					existing.OwnerId = owner;
					existing.Name = theDefinition.Name; existing.Category = theDefinition.Category; existing.TemplateGameMode = theDefinition.TemplateGameMode;
					existing.Description = theDefinition.Description; existing.OnReady = theDefinition.OnReady;
					existing.AdventureTemplateLevel = theDefinition.AdventureTemplateLevel;
					existing.RewardPlantSeedType = theDefinition.RewardPlantSeedType;
					existing.AllowedEliteIds = allowedEliteIds;
					return existing;
				}
				theDefinition.OwnerId = owner;
				theDefinition.AllowedEliteIds = allowedEliteIds;
				sLevels.Add(theDefinition);
				Console.WriteLine("[mod_level] 注册自定义关卡 " + theDefinition.Id + " (" + theDefinition.Name + ") 类别=" + theDefinition.Category + " 模板模式=" + theDefinition.TemplateGameMode);
				return theDefinition;
			}
		}

		/// <summary>
		/// 为已注册的自定义关卡声明自己的精英允许白名单（最高优先级：覆盖精英自身定义、config/code 规则与兜底池）。
		/// 只允许该关卡所属 MOD 修改；空列表表示本关明确禁止所有精英。列表去重并保留副本，运行时修改传入数组不会生效。
		/// </summary>
		public static ModLevelDefinition RegisterAllowedElites(string theLevelId, params string[] theEliteIds)
		{
			if (string.IsNullOrEmpty(theLevelId)) throw new ArgumentException("自定义关卡 Id 不能为空", nameof(theLevelId));
			string[] normalized = NormalizeAllowedEliteIds(theEliteIds ?? new string[0]);
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				ModLevelDefinition def = sLevels.FirstOrDefault(l => l != null && string.Equals(l.Id, theLevelId, StringComparison.OrdinalIgnoreCase));
				if (def == null) throw new ArgumentException("未注册的自定义关卡: " + theLevelId, nameof(theLevelId));
				if (!string.IsNullOrEmpty(def.OwnerId) && !string.Equals(def.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("自定义关卡 " + def.Id + " 属于 MOD " + def.OwnerId + "，拒绝 " + owner + " 修改允许精英列表");
				def.AllowedEliteIds = normalized;
				return def;
			}
		}

		/// <summary>清除本自定义关卡的精英白名单覆盖（恢复为 null，回到精英自身规则/config/defaultAllowed）；只允许关卡所属 MOD 调用。</summary>
		public static bool ClearAllowedElites(string theLevelId)
		{
			if (string.IsNullOrEmpty(theLevelId)) return false;
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				ModLevelDefinition def = sLevels.FirstOrDefault(l => l != null && string.Equals(l.Id, theLevelId, StringComparison.OrdinalIgnoreCase));
				if (def == null) return false;
				if (!string.IsNullOrEmpty(def.OwnerId) && !string.Equals(def.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("自定义关卡 " + def.Id + " 属于 MOD " + def.OwnerId + "，拒绝 " + owner + " 清除允许精英列表");
				def.AllowedEliteIds = null;
				return true;
			}
		}

		/// <summary>查询自定义关卡是否声明了自己的精英白名单；true 时 ids 为克隆列表（可为空数组=禁止精英），false 表示未声明或关卡不存在。</summary>
		public static bool TryGetAllowedEliteIdsForLevel(string theLevelId, out string[] theEliteIds)
		{
			theEliteIds = null;
			if (string.IsNullOrEmpty(theLevelId)) return false;
			lock (sLock)
			{
				ModLevelDefinition def = sLevels.FirstOrDefault(l => l != null && string.Equals(l.Id, theLevelId, StringComparison.OrdinalIgnoreCase));
				if (def == null || def.AllowedEliteIds == null) return false;
				theEliteIds = (string[])def.AllowedEliteIds.Clone();
				return true;
			}
		}

		private static string[] NormalizeAllowedEliteIds(string[] theIds)
		{
			if (theIds == null) return null;
			List<string> result = new List<string>();
			for (int i = 0; i < theIds.Length; i++)
			{
				string id = (theIds[i] ?? string.Empty).Trim();
				if (id.Length == 0) throw new ArgumentException("AllowedEliteIds 不能包含空 Id", "AllowedEliteIds");
				bool exists = false;
				for (int j = 0; j < result.Count; j++) if (string.Equals(result[j], id, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
				if (!exists) result.Add(id);
			}
			return result.ToArray();
		}

		public static IReadOnlyList<ModLevelDefinition> AllLevels
		{
			get { lock (sLock) { return sLevels.ToArray(); } }
		}

		public static IReadOnlyList<ModLevelDefinition> GetLevels(ModLevelCategory theCategory)
		{
			lock (sLock) { return sLevels.Where(l => l.Category == theCategory).ToArray(); }
		}

		/// <summary>取自定义关卡显示名（未找到/空 id 返回 null）；用于 HUD 关卡标题等统一显示，不再让 QuickPlay 模板自定义冒险显示空白。</summary>
		public static string GetLevelName(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return null;
			lock (sLock)
			{
				ModLevelDefinition def = sLevels.FirstOrDefault(l => string.Equals(l.Id, theId, StringComparison.OrdinalIgnoreCase));
				if (def == null) return null;
				return string.IsNullOrEmpty(def.Name) ? def.Id : def.Name;
			}
		}

		/// <summary>
		/// 注册自定义关卡入口：自动在 MOD 菜单对应 MOD 功能页生成入口项；默认点击启动 LevelId，亦可提供 OnActivate 自定义行为。
		/// 返回入口定义；同 owner 同 Id 覆盖更新，不同 owner 冲突拒绝。
		/// </summary>
		public static ModLevelEntryDefinition RegisterEntry(ModLevelEntryDefinition theEntry)
		{
			if (theEntry == null || string.IsNullOrEmpty(theEntry.Id)) throw new ArgumentException("入口定义与 Id 不能为空");
			if (string.IsNullOrEmpty(theEntry.Label)) theEntry.Label = theEntry.Id;
			if (theEntry.OnActivate == null && string.IsNullOrEmpty(theEntry.LevelId)) throw new ArgumentException("自定义关卡入口必须指定 LevelId 或 OnActivate");
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			ModLevelEntryDefinition stored;
			lock (sLock)
			{
				ModLevelEntryDefinition existing = sEntries.FirstOrDefault(e => string.Equals(e.Id, theEntry.Id, StringComparison.OrdinalIgnoreCase));
				if (existing != null)
				{
					if (!string.IsNullOrEmpty(existing.OwnerId) && !string.Equals(existing.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("关卡入口 Id 冲突: " + theEntry.Id + " 已属于 MOD " + existing.OwnerId);
					sEntries.Remove(existing);
				}
				theEntry.OwnerId = owner;
				sEntries.Add(theEntry);
				stored = theEntry;
			}
			// 通过 MOD 菜单的功能项提供自定义入口（owner 作用域确保归属真实 MOD）。
			Action activate = delegate
			{
				try
				{
					if (stored.OnActivate != null) { stored.OnActivate(); return; }
					if (!string.IsNullOrEmpty(stored.LevelId)) LaunchCustomLevel(stored.LevelId);
				}
				catch (Exception ex) { Console.WriteLine("[mod_level] 自定义入口 " + stored.Id + " 执行异常: " + ex.Message); }
			};
			using (ModContext.Activate(new ModOwner(owner, owner, System.Reflection.Assembly.GetCallingAssembly())))
				ModMenuRegistry.RegisterItem("modlevel.entry." + theEntry.OwnerId + "." + theEntry.Id, theEntry.Label, activate, theEntry.Scope, theEntry.RequiresCheatMode);
			Console.WriteLine("[mod_level] 注册自定义关卡入口 " + theEntry.Id + " (" + theEntry.Label + ") -> " + (theEntry.OnActivate != null ? "自定义动作" : theEntry.LevelId));
			return stored;
		}

		public static IReadOnlyList<ModLevelEntryDefinition> Entries { get { lock (sLock) { return sEntries.ToArray(); } } }

		/// <summary>配置某类原版入口的每页卡片数；0=保持原版平铺/横向滚动。设置 1~20 即启用原版选择器分页。</summary>
		public static void SetEntryPageSize(ModLevelCategory theCategory, int thePageSize)
		{
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock) { sPageSizes[theCategory] = Math.Max(0, thePageSize); sPageOwners[theCategory] = owner; }
		}

		/// <summary>注销某 MOD 注册的关卡并恢复它接管的分页设置（热重载/卸载清理）。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int n;
			lock (sLock)
			{
				n = sLevels.RemoveAll(l => l != null && string.Equals(l.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				List<ModLevelEntryDefinition> ownedEntries = sEntries.Where(e => e != null && string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)).ToList();
				foreach (ModLevelEntryDefinition e in ownedEntries)
				{
					sEntries.Remove(e);
					ModMenuRegistry.UnregisterItem("modlevel.entry." + e.OwnerId + "." + e.Id);
				}
				foreach (ModLevelCategory cat in new List<ModLevelCategory>(sPageOwners.Keys))
				{
					string po;
					if (sPageOwners.TryGetValue(cat, out po) && string.Equals(po, theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						sPageOwners.Remove(cat);
						sPageSizes.Remove(cat);
					}
				}
				if (sPending != null && string.Equals(sPending.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) sPending = null;
				if (sActiveDef != null && string.Equals(sActiveDef.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) sActiveDef = null;
			}
			if (n > 0) Console.WriteLine("[mod_level] 已注销 MOD " + theOwnerId + " 的自定义关卡 " + n + " 个");
			return n;
		}

		public static int GetEntryPageSize(ModLevelCategory theCategory)
		{
			lock (sLock) { int n; return sPageSizes.TryGetValue(theCategory, out n) ? n : 0; }
		}

		/// <summary>直接启动指定 Id 的自定义关卡（使用其模板模式）。</summary>
		public static bool LaunchCustomLevel(string theId)
		{
			ModLevelDefinition def;
			lock (sLock) { def = sLevels.FirstOrDefault(l => string.Equals(l.Id, theId, StringComparison.OrdinalIgnoreCase)); }
			LawnApp app = Sexy.GlobalStaticVars.gLawnApp as LawnApp;
			if (def == null || app == null) return false;
			app.KillGameSelector();
			sPending = def;
			sActiveDef = def;
			CurrentLevelId = def.Id;
			GameMode launchMode = def.Category == ModLevelCategory.Adventure
				? (GameMode)((int)GameMode.GAMEMODE_QUICKPLAY_1 + Math.Max(1, Math.Min(50, def.AdventureTemplateLevel)) - 1)
				: (GameMode)def.TemplateGameMode;
			app.PreNewGame(launchMode, true);
			return true;
		}

		/// <summary>原版冒险入口扩展：主线通关后进入下一个未通关的自定义冒险关卡；无可用关卡时返回 false 回退原版。</summary>
		public static bool TryEnterNextAdventureLevel()
		{
			if (!EnableAdventureEntry) return false;
			LawnApp app = Sexy.GlobalStaticVars.gLawnApp as LawnApp;
			if (app == null || app.mPlayerInfo == null || !app.HasFinishedAdventure()) return false;
			ModLevelDefinition next;
			int ordinal, total;
			return TryGetNextAdventureLevel(out next, out ordinal, out total) && next != null && LaunchCustomLevel(next.Id);
		}

		/// <summary>取下一个待通关的自定义冒险关卡及 1 起始序号（用于主界面冒险模式关卡号显示与入口判断）。</summary>
		public static bool TryGetNextAdventureLevel(out ModLevelDefinition theDefinition, out int theOrdinal, out int theTotal)
		{
			theDefinition = null; theOrdinal = 0; theTotal = 0;
			if (!EnableAdventureEntry) return false;
			IReadOnlyList<ModLevelDefinition> levels = GetLevels(ModLevelCategory.Adventure);
			theTotal = levels.Count;
			int completedCount = 0;
			for (int i = 0; i < levels.Count; i++) if (IsAdventureLevelCompleted(levels[i].Id)) completedCount++;
			for (int i = 0; i < levels.Count; i++)
			{
				if (!IsAdventureLevelCompleted(levels[i].Id))
				{
					theDefinition = levels[i];
					// 冒险新篇统一显示为第6章：6-1、6-2…（按已通关自定义冒险数+1 递增）。
					theOrdinal = completedCount + 1;
					return true;
				}
			}
			return false;
		}

		/// <summary>自定义冒险序号对应的主界面章节关卡编号：1→6-1 … 10→6-10，11→7-1（与原版逢十进一一致）。</summary>
		public static string GetAdventureStageCode(int theOrdinal)
		{
			int n = Math.Max(1, Math.Min(40, theOrdinal));
			int chapter = 6 + (n - 1) / 10;
			int stage = (n - 1) % 10 + 1;
			return chapter + "-" + stage;
		}

		/// <summary>每个注册过冒险模式的 MOD 给出其下一个未通关的冒险关卡（按注册顺序），用于主界面多 MOD 冒险选择。</summary>
		public static IReadOnlyList<ModLevelDefinition> GetAdventureEntryOptions()
		{
			List<ModLevelDefinition> options = new List<ModLevelDefinition>();
			if (!EnableAdventureEntry) return options;
			IReadOnlyList<ModLevelDefinition> levels = GetLevels(ModLevelCategory.Adventure);
			HashSet<string> seenOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < levels.Count; i++)
			{
				ModLevelDefinition candidate = levels[i];
				string ownerKey = string.IsNullOrEmpty(candidate.OwnerId) ? candidate.Id : candidate.OwnerId;
				if (!seenOwners.Add(ownerKey)) continue;
				for (int j = i; j < levels.Count; j++)
				{
					ModLevelDefinition other = levels[j];
					string otherKey = string.IsNullOrEmpty(other.OwnerId) ? other.Id : other.OwnerId;
					if (!string.Equals(otherKey, ownerKey, StringComparison.OrdinalIgnoreCase)) continue;
					if (!IsAdventureLevelCompleted(other.Id)) { options.Add(other); break; }
				}
			}
			return options;
		}

		/// <summary>由 Board.StartLevel 在初始化完成后调用，执行当前自定义关卡的 OnReady 定制回调。</summary>
		internal static void ApplyPendingLevel(Lawn.Board theBoard)
		{
			ModLevelDefinition def = sPending;
			sPending = null;
			sActiveDef = def;
			if (def == null)
			{
				// 普通/原版关卡开始时清除上一次自定义关卡 id，避免 customLevelId 规则错误命中旧关卡。
				CurrentLevelId = null;
				return;
			}
			CurrentLevelId = def.Id;
			Console.WriteLine("[mod_level] 进入自定义关卡：" + def.Name + " (" + def.Id + ") 类别=" + def.Category + " 模板=" + (int)theBoard.mApp.mGameMode);
			if (def.OnReady != null)
			{
				try { def.OnReady(theBoard); }
				catch (Exception ex) { Console.WriteLine("[mod_level] 自定义关卡 OnReady 异常（已隔离）: " + ex.Message); }
			}
		}

		/// <summary>由 ModEvents.RaiseLevelWon 调用：自定义冒险关卡首次通关记录进度并发放奖励植物。</summary>
		internal static void HandleLevelWon(Lawn.Board theBoard)
		{
			ModLevelDefinition def = sActiveDef;
			if (def == null || def.Category != ModLevelCategory.Adventure) return;
			sActiveDef = null;
			bool first = false;
			lock (sLock)
			{
				LoadProgress();
				first = sAdventureCompleted.Add(def.Id);
				if (first)
				{
					try { System.IO.Directory.CreateDirectory("Mods"); System.IO.File.AppendAllText(ProgressFile, def.Id + Environment.NewLine); }
					catch { }
				}
			}
			Console.WriteLine("[mod_level] 通关自定义冒险关卡：" + def.Id + (first ? "（首次通关）" : "（重复通关）"));
			if (first && def.RewardPlantSeedType >= 0) GrantRewardPlant(def.RewardPlantSeedType, def.Name);
		}

		private static void GrantRewardPlant(int theSeedType, string theLevelName)
		{
			LawnApp app = Sexy.GlobalStaticVars.gLawnApp as LawnApp;
			if (app == null || app.mPlayerInfo == null) return;
			if (theSeedType < 0 || theSeedType > 48) return;
			PlayerInfo pi = app.mPlayerInfo;
			int shopIndex = -1;
			switch ((SeedType)theSeedType)
			{
				case SeedType.SEED_GATLINGPEA: shopIndex = 0; break;
				case SeedType.SEED_TWINSUNFLOWER: shopIndex = 1; break;
				case SeedType.SEED_GLOOMSHROOM: shopIndex = 2; break;
				case SeedType.SEED_CATTAIL: shopIndex = 3; break;
				case SeedType.SEED_WINTERMELON: shopIndex = 4; break;
				case SeedType.SEED_GOLD_MAGNET: shopIndex = 5; break;
				case SeedType.SEED_SPIKEROCK: shopIndex = 6; break;
				case SeedType.SEED_COBCANNON: shopIndex = 7; break;
				case SeedType.SEED_IMITATER: shopIndex = 8; break;
			}
			if (shopIndex >= 0 && shopIndex < pi.mPurchases.Length) pi.mPurchases[shopIndex] = Math.Max(1, pi.mPurchases[shopIndex]);
			else if (30 + theSeedType < pi.mPurchases.Length) pi.mPurchases[30 + theSeedType] = 1;
			try { pi.SaveDetails(); } catch { }
			Console.WriteLine("[mod_level] 关卡「" + theLevelName + "」奖励植物 seed=" + theSeedType + " 已解锁");
		}

		/// <summary>冒险关卡奖励给玩家的额外基础植物解锁检查。</summary>
		internal static bool IsRewardSeedUnlocked(PlayerInfo thePlayer, SeedType theSeedType)
		{
			int seed = (int)theSeedType;
			if (thePlayer == null || thePlayer.mPurchases == null || seed < 0 || seed > 48) return false;
			int idx = 30 + seed;
			return idx < thePlayer.mPurchases.Length && thePlayer.mPurchases[idx] != 0;
		}
	}
}
