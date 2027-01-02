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
		/// <summary>本关僵尸点数（每波随机预算）倍率，默认1；与 ElitePointsMultiplier 独立设置。</summary>
		public float ZombiePointsMultiplier = 1f;
		/// <summary>本关精英点数倍率，默认1；精英点数总倍率 = ZombiePointsMultiplier × ElitePointsMultiplier。</summary>
		public float ElitePointsMultiplier = 1f;
		/// <summary>选卡界面右侧预告中额外展示的自定义僵尸原型 Id（owner:local）；也可用 RegisterPreviewZombies 动态注册。</summary>
		public string[] PreviewZombieArchetypeIds;
		/// <summary>调试/沙盒地图：true 时本关不生成任何自然僵尸波次（用于纯展示、模型/头部调参草坪）。</summary>
		public bool SuppressZombieWaves;
		/// <summary>调试沙盒：强制使用白天前院草坪背景与五行普通草地（即使模板模式对应泳池/夜晚/屋顶）。</summary>
		public bool ForceFrontLawn;
		/// <summary>调试沙盒：跳过选卡/选植物界面，直接进入关卡。</summary>
		public bool SkipSeedSelection;
		/// <summary>
		/// 空白关卡模板：true 时忽略 TemplateGameMode 的关卡数据，使用专用 GAMEMODE_MOD_BLANK_TEMPLATE：
		/// 不初始化原版/挑战波次与选卡，默认白天五行普通草地，由 OnReady 与 ModGridApi/ModGridItemApi/ModCoinApi 自行设计场景。
		/// 空白模板同样支持自然出怪：用 ModLevelSpawnApi.SetAllowedZombieTypes / SetWaveZombiePlan(s) /
		/// SetWavePoints / SetWaveCount 配置波数、每波僵尸点数与精英点数；仅当 SuppressZombieWaves=true 时完全禁怪。
		/// 入口由开发者自行设计（例如 ModMenuRegistry 注册功能调用 ModLevelRegistry.LaunchCustomLevel）。
		/// </summary>
		public bool BlankTemplate;
		/// <summary>由地图注册表创建的内部关卡，不在选关/关卡列表中展示。</summary>
		internal bool Hidden;
	}

	/// <summary>关卡点数倍率注册项：僵尸点数与精英点数分开设置，均支持自定义关卡 Id 与原版关卡键。</summary>
	public sealed class ModLevelPointMultiplier
	{
		public string OwnerId = string.Empty;
		/// <summary>自定义关卡 Id、pvz:adventure:&lt;level&gt; 或 pvz:mode:&lt;GameMode&gt;。</summary>
		public string LevelKey = string.Empty;
		/// <summary>僵尸点数（波次随机预算）倍率，>=0；默认1。</summary>
		public float ZombiePointsMultiplier = 1f;
		/// <summary>精英点数独立倍率，>=0；默认1。精英点数总倍率 = ZombiePointsMultiplier × ElitePointsMultiplier。</summary>
		public float ElitePointsMultiplier = 1f;
		public int Priority;
	}

	/// <summary>选卡界面僵尸预告的额外自定义僵尸原型注册项（普通新僵尸/精英原型均可，预告时由精英系统预览钩子按概率转为精英）。</summary>
	public sealed class ModLevelPreviewRule
	{
		public string OwnerId = string.Empty;
		public string LevelKey = string.Empty;
		public string[] ZombieArchetypeIds = new string[0];
		public int Priority;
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
		private sealed class PointEntry
		{
			public string OwnerId;
			public string LevelKey;
			public float ZombieMultiplier;
			public float EliteMultiplier;
			public int Priority;
			public long Sequence;
		}
		private sealed class PreviewEntry
		{
			public string OwnerId;
			public string LevelKey;
			public string[] Ids;
			public int Priority;
			public long Sequence;
		}
		private static readonly List<ModLevelDefinition> sLevels = new List<ModLevelDefinition>();
		private static readonly List<ModLevelEntryDefinition> sEntries = new List<ModLevelEntryDefinition>();
		private static readonly Dictionary<ModLevelCategory, int> sPageSizes = new Dictionary<ModLevelCategory, int>();
		private static readonly Dictionary<ModLevelCategory, string> sPageOwners = new Dictionary<ModLevelCategory, string>();
		private static readonly object sLock = new object();
		private static ModLevelDefinition sPending;
		// 定义可以一直处于待启动状态，直到 StartLevel 才被消费。只有将它暂存的
		// 那次同步启动流程，才能认领下一个棋盘或绕过原版存档。
		private static bool sLaunching;
		internal static string PendingLevelId => sLaunching ? sPending?.Id : null;

		internal static void EndCustomSession(Board board)
		{
			if (sLaunching || board?.mModSessionLevelId == null) return;
			if (sPending?.Id == board.mModSessionLevelId) sPending = null;
			if (sActiveDef?.Id == board.mModSessionLevelId) sActiveDef = null;
			if (CurrentLevelId == board.mModSessionLevelId) CurrentLevelId = null;
		}
		private static ModLevelDefinition sActiveDef;
		private static readonly HashSet<string> sAdventureCompleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static bool sProgressLoaded;
		private static readonly Dictionary<string, PointEntry> sPointEntries = new Dictionary<string, PointEntry>(StringComparer.OrdinalIgnoreCase);
		private static long sNextPointSequence;
		private static readonly Dictionary<string, PreviewEntry> sPreviewEntries = new Dictionary<string, PreviewEntry>(StringComparer.OrdinalIgnoreCase);
		private static long sNextPreviewSequence;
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
			ValidatePointMultiplier(theDefinition.ZombiePointsMultiplier, "ZombiePointsMultiplier");
			ValidatePointMultiplier(theDefinition.ElitePointsMultiplier, "ElitePointsMultiplier");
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
					existing.ZombiePointsMultiplier = theDefinition.ZombiePointsMultiplier;
					existing.ElitePointsMultiplier = theDefinition.ElitePointsMultiplier;
					existing.PreviewZombieArchetypeIds = NormalizePreviewIds(owner, theDefinition.PreviewZombieArchetypeIds);
					existing.Hidden = theDefinition.Hidden;
					SetOwnedPointEntryLocked(owner, existing.Id, existing.ZombiePointsMultiplier, existing.ElitePointsMultiplier, 0);
					SetOwnedPreviewEntryLocked(owner, existing.Id, existing.PreviewZombieArchetypeIds, 1);
					return existing;
				}
				theDefinition.OwnerId = owner;
				theDefinition.AllowedEliteIds = allowedEliteIds;
				theDefinition.PreviewZombieArchetypeIds = NormalizePreviewIds(owner, theDefinition.PreviewZombieArchetypeIds);
				sLevels.Add(theDefinition);
				SetOwnedPointEntryLocked(owner, theDefinition.Id, theDefinition.ZombiePointsMultiplier, theDefinition.ElitePointsMultiplier, 0);
				SetOwnedPreviewEntryLocked(owner, theDefinition.Id, theDefinition.PreviewZombieArchetypeIds, 1);
				Console.WriteLine("[mod_level] 注册自定义关卡 " + theDefinition.Id + " (" + theDefinition.Name + ") 类别=" + theDefinition.Category + " 模板模式=" + theDefinition.TemplateGameMode);
				return theDefinition;
			}
		}

		/// <summary>
		/// 地图注册表专用：新增或更新一个隐藏的内部关卡。已有同 Id 的普通关卡属于 MOD 时绝不覆盖；
		/// 同一张地图重新注册时复用已有隐藏关卡实例，避免运行中的 Board 与待启动引用失效。
		/// </summary>
		internal static ModLevelDefinition RegisterHiddenLevel(ModLevelDefinition theDefinition, string theOwnerId)
		{
			if (theDefinition == null || string.IsNullOrEmpty(theDefinition.Id)) throw new ArgumentException("隐藏关卡定义与 Id 不能为空");
			if (string.IsNullOrEmpty(theOwnerId)) theOwnerId = "unknown";
			lock (sLock)
			{
				ModLevelDefinition existing = sLevels.FirstOrDefault(l => l != null && string.Equals(l.Id, theDefinition.Id, StringComparison.OrdinalIgnoreCase));
				if (existing != null)
				{
					if (!existing.Hidden)
						throw new InvalidOperationException("地图 Id 冲突: " + theDefinition.Id + " 已是普通关卡，不能被地图注册覆盖");
					if (!string.Equals(existing.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("地图 Id 冲突: " + theDefinition.Id + " 已属于 MOD " + existing.OwnerId);
					existing.OwnerId = theOwnerId;
					existing.Name = theDefinition.Name;
					existing.Description = theDefinition.Description;
					existing.Category = theDefinition.Category;
					existing.TemplateGameMode = theDefinition.TemplateGameMode;
					existing.BlankTemplate = theDefinition.BlankTemplate;
					existing.SuppressZombieWaves = theDefinition.SuppressZombieWaves;
					existing.SkipSeedSelection = theDefinition.SkipSeedSelection;
					existing.OnReady = theDefinition.OnReady;
					existing.Hidden = true;
					return existing;
				}
				theDefinition.OwnerId = theOwnerId;
				theDefinition.Hidden = true;
				sLevels.Add(theDefinition);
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

		// ================= 关卡点数倍率注册（僵尸点数 / 精英点数分开设置；自定义关卡与原版关卡均支持） =================

		private static string[] NormalizePreviewIds(string theOwnerId, string[] theIds)
		{
			if (theIds == null || theIds.Length == 0) return new string[0];
			List<string> list = new List<string>();
			for (int i = 0; i < theIds.Length; i++)
			{
				string id = (theIds[i] ?? string.Empty).Trim();
				if (id.Length == 0) continue;
				if (id.IndexOf(':') < 0 && !string.IsNullOrEmpty(theOwnerId)) id = theOwnerId + ":" + id;
				bool exists = false;
				for (int j = 0; j < list.Count; j++) if (string.Equals(list[j], id, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
				if (!exists) list.Add(id);
			}
			return list.ToArray();
		}

		private static void SetOwnedPreviewEntryLocked(string theOwnerId, string theLevelKey, string[] theIds, int thePriority)
		{
			string key = PointEntryKey(theOwnerId, theLevelKey);
			string[] normalized = NormalizePreviewIds(theOwnerId, theIds);
			if (normalized.Length == 0)
			{
				sPreviewEntries.Remove(key);
				return;
			}
			PreviewEntry e;
			if (!sPreviewEntries.TryGetValue(key, out e)) { e = new PreviewEntry(); sPreviewEntries[key] = e; }
			e.OwnerId = string.IsNullOrEmpty(theOwnerId) ? "unknown" : theOwnerId;
			e.LevelKey = theLevelKey.Trim();
			e.Ids = normalized;
			e.Priority = thePriority;
			e.Sequence = ++sNextPreviewSequence;
		}

		/// <summary>
		/// 为选卡界面右侧“本关将出现的僵尸”预告追加自定义僵尸原型（普通新僵尸或精英原型均可；传入本地 Id 自动按当前 MOD 命名空间补全）。
		/// 同一关卡键可被多个 MOD 追加并去重；levelKey 支持自定义关卡 Id、pvz:adventure:N、pvz:mode:...。
		/// </summary>
		public static ModLevelPreviewRule RegisterPreviewZombies(string theLevelKey, params string[] theZombieArchetypeIds)
		{
			string key = NormalizePointLevelKey(theLevelKey);
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			string[] ids = NormalizePreviewIds(owner, theZombieArchetypeIds);
			lock (sLock)
			{
				SetOwnedPreviewEntryLocked(owner, key, ids, 1);
				PreviewEntry e = sPreviewEntries[PointEntryKey(owner, key)];
				return new ModLevelPreviewRule { OwnerId = owner, LevelKey = e.LevelKey, ZombieArchetypeIds = (string[])e.Ids.Clone(), Priority = e.Priority };
			}
		}

		public static bool ClearPreviewZombies(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock) { return sPreviewEntries.Remove(PointEntryKey(owner, theLevelKey.Trim())); }
		}

		private static List<string> CollectPreviewIdsForContextLocked(int theGameMode, int theLevel, string theCustomLevelId)
		{
			List<string> result = new List<string>();
			List<string> keys = new List<string>();
			if (!string.IsNullOrWhiteSpace(theCustomLevelId)) keys.Add(theCustomLevelId.Trim());
			GameMode mode = (GameMode)theGameMode;
			if ((mode == GameMode.GAMEMODE_ADVENTURE || (mode >= GameMode.GAMEMODE_QUICKPLAY_1 && mode <= GameMode.GAMEMODE_QUICKPLAY_50)) && theLevel >= 1 && theLevel <= 50) keys.Add(ModLevelSpawnApi.AdventureLevelKey(theLevel));
			if (Enum.IsDefined(typeof(GameMode), mode)) keys.Add(ModLevelSpawnApi.GameModeKey(mode));
			// 预告汇总：自定义关卡、冒险关号、模式三层注册到的额外僵尸都展示（与点数的覆盖优先级不同，预告是“会出现什么”的并集）。
			foreach (string key in keys)
			{
				foreach (PreviewEntry e in sPreviewEntries.Values)
				{
					if (e == null || e.Ids == null || !string.Equals(e.LevelKey, key, StringComparison.OrdinalIgnoreCase)) continue;
					for (int i = 0; i < e.Ids.Length; i++)
					{
						bool exists = false;
						for (int j = 0; j < result.Count; j++) if (string.Equals(result[j], e.Ids[i], StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
						if (!exists) result.Add(e.Ids[i]);
					}
				}
			}
			return result;
		}

		/// <summary>查询某上下文选卡预告应额外展示的自定义僵尸原型字符串 Id（去重；无效 Id 保留由调用方过滤）。</summary>
		public static string[] GetPreviewZombieArchetypeIdsForContext(int theGameMode, int theLevel, string theCustomLevelId)
		{
			lock (sLock) return CollectPreviewIdsForContextLocked(theGameMode, theLevel, theCustomLevelId).ToArray();
		}

		internal static int[] GetPreviewZombieArchetypeIdsForBoard(Board theBoard)
		{
			if (theBoard == null || theBoard.mApp == null) return new int[0];
			string[] raw;
			lock (sLock) raw = CollectPreviewIdsForContextLocked((int)theBoard.mApp.mGameMode, theBoard.mLevel, CurrentLevelId).ToArray();
			List<int> ids = new List<int>();
			for (int i = 0; i < raw.Length; i++)
			{
				int id = ModContentRegistry.GetZombieArchetypeId(raw[i]);
				if (id > 0 && ids.IndexOf(id) < 0) ids.Add(id);
			}
			return ids.ToArray();
		}

		/// <summary>当前自定义关卡是否显式声明 SuppressZombieWaves（纯沙盒禁怪）；BlankTemplate 本身不再天然禁怪。</summary>
		internal static bool IsZombieWaveSpawningSuppressed(Board theBoard)
		{
			if (theBoard == null) return false;
			bool? traitSuppress = ModLevelTraitsApi.SuppressZombieWaves(theBoard);
			if (traitSuppress.HasValue) return traitSuppress.Value;
			string id = CurrentLevelId;
			if (string.IsNullOrWhiteSpace(id)) return false;
			lock (sLock)
			{
				for (int i = 0; i < sLevels.Count; i++)
				{
					ModLevelDefinition lv = sLevels[i];
					if (lv != null && lv.SuppressZombieWaves && string.Equals(lv.Id, id, StringComparison.OrdinalIgnoreCase)) return true;
				}
			}
			return false;
		}

		private static bool IsCurrentLevelFlagSet(Func<ModLevelDefinition, bool> theSelector)
		{
			string id = CurrentLevelId;
			if (string.IsNullOrWhiteSpace(id)) return false;
			lock (sLock)
			{
				for (int i = 0; i < sLevels.Count; i++)
				{
					ModLevelDefinition lv = sLevels[i];
					if (lv != null && string.Equals(lv.Id, id, StringComparison.OrdinalIgnoreCase) && theSelector(lv)) return true;
				}
			}
			return false;
		}

		internal static bool IsCurrentLevelForceFrontLawn()
		{
			return IsCurrentLevelFlagSet(lv => lv.ForceFrontLawn || lv.BlankTemplate);
		}

		internal static bool IsCurrentLevelSkipSeedSelection()
		{
			bool? allow = ModLevelTraitsApi.AllowSeedSelection(ModDebugApi.CurrentBoard as Board);
			if (allow.HasValue) return !allow.Value;
			return IsCurrentLevelFlagSet(lv => lv.SkipSeedSelection || lv.BlankTemplate);
		}

		internal static bool IsCurrentLevelBlankTemplate()
		{
			return IsCurrentLevelFlagSet(lv => lv.BlankTemplate);
		}

		private static void ValidatePointMultiplier(float theValue, string theName)
		{
			if (float.IsNaN(theValue) || float.IsInfinity(theValue) || theValue < 0f)
				throw new ArgumentException(theName + " 必须是非负有限数值（可为 0，不能为 NaN/Infinity/负数）", theName);
		}

		private static string NormalizePointLevelKey(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) throw new ArgumentException("关卡键不能为空", nameof(theLevelKey));
			return theLevelKey.Trim();
		}

		private static string PointEntryKey(string theOwnerId, string theLevelKey)
		{
			return (theOwnerId ?? "unknown") + "\u0001" + theLevelKey.Trim().ToLowerInvariant();
		}

		private static void SetOwnedPointEntryLocked(string theOwnerId, string theLevelKey, float theZombieMultiplier, float theEliteMultiplier, int thePriority)
		{
			string key = PointEntryKey(theOwnerId, theLevelKey);
			if (theZombieMultiplier == 1f && theEliteMultiplier == 1f && thePriority == 0)
			{
				sPointEntries.Remove(key);
				return;
			}
			PointEntry e;
			if (!sPointEntries.TryGetValue(key, out e)) { e = new PointEntry(); sPointEntries[key] = e; }
			e.OwnerId = string.IsNullOrEmpty(theOwnerId) ? "unknown" : theOwnerId;
			e.LevelKey = theLevelKey.Trim();
			e.ZombieMultiplier = theZombieMultiplier;
			e.EliteMultiplier = theEliteMultiplier;
			e.Priority = thePriority;
			e.Sequence = ++sNextPointSequence;
		}

		/// <summary>
		/// 注册/更新本 MOD 对某关卡的僵尸点数与精英点数倍率（两者独立、均为非负有限值；默认1）。
		/// levelKey 支持自定义关卡 Id（含其它 MOD 注册的）、原版冒险/QuickPlay 键 "pvz:adventure:N"、GameMode 键 "pvz:mode:GAMEMODE_..."。
		/// 同一 MOD+关卡键再次调用替换自己的旧设置；不同 MOD 冲突时 Priority 大者生效，同 Priority 后注册者生效。
		/// </summary>
		public static ModLevelPointMultiplier RegisterPointMultipliers(string theLevelKey, float theZombiePointsMultiplier, float theElitePointsMultiplier, int priority = 0)
		{
			string key = NormalizePointLevelKey(theLevelKey);
			ValidatePointMultiplier(theZombiePointsMultiplier, "ZombiePointsMultiplier");
			ValidatePointMultiplier(theElitePointsMultiplier, "ElitePointsMultiplier");
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				SetOwnedPointEntryLocked(owner, key, theZombiePointsMultiplier, theElitePointsMultiplier, priority);
				PointEntry e;
				if (!sPointEntries.TryGetValue(PointEntryKey(owner, key), out e))
					e = new PointEntry { OwnerId = owner, LevelKey = key, ZombieMultiplier = theZombiePointsMultiplier, EliteMultiplier = theElitePointsMultiplier, Priority = priority };
				Console.WriteLine("[mod_level] 点数倍率: owner=" + owner + " level=" + key + " zombiePoints=" + theZombiePointsMultiplier + " elitePoints=" + theElitePointsMultiplier + " effectiveElite=" + (theZombiePointsMultiplier * theElitePointsMultiplier) + " priority=" + priority);
				try { ModDiagnostics.Log("mod_level", "点数倍率: owner=" + owner + " level=" + key + " zombiePoints=" + theZombiePointsMultiplier + " elitePoints=" + theElitePointsMultiplier + " effectiveElite=" + (theZombiePointsMultiplier * theElitePointsMultiplier) + " priority=" + priority); } catch { }
				return SnapshotPointEntry(e);
			}
		}

		public static ModLevelPointMultiplier RegisterPointMultipliers(ModLevelPointMultiplier theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			return RegisterPointMultipliers(theDefinition.LevelKey, theDefinition.ZombiePointsMultiplier, theDefinition.ElitePointsMultiplier, theDefinition.Priority);
		}

		private static ModLevelPointMultiplier SnapshotPointEntry(PointEntry e)
		{
			if (e == null) return null;
			return new ModLevelPointMultiplier { OwnerId = e.OwnerId, LevelKey = e.LevelKey, ZombiePointsMultiplier = e.ZombieMultiplier, ElitePointsMultiplier = e.EliteMultiplier, Priority = e.Priority };
		}

		private static PointEntry WinningPointEntryLocked(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return null;
			string key = theLevelKey.Trim();
			PointEntry best = null;
			foreach (PointEntry e in sPointEntries.Values)
			{
				if (e == null || !string.Equals(e.LevelKey, key, StringComparison.OrdinalIgnoreCase)) continue;
				if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Sequence > best.Sequence)) best = e;
			}
			return best;
		}

		/// <summary>清除本 MOD 对某关卡键的点数倍率注册（恢复低优先级注册或默认1倍）。</summary>
		public static bool ClearPointMultipliers(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return false;
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock) { return sPointEntries.Remove(PointEntryKey(owner, theLevelKey.Trim())); }
		}

		/// <summary>按精确关卡键查询最终生效的倍率（返回注册值；effectiveEliteMultiplier = zombieMultiplier × eliteMultiplier）。</summary>
		public static bool TryGetPointMultipliers(string theLevelKey, out float theZombiePointsMultiplier, out float theElitePointsMultiplier, out string theWinningOwner)
		{
			theZombiePointsMultiplier = 1f; theElitePointsMultiplier = 1f; theWinningOwner = null;
			lock (sLock)
			{
				PointEntry e = WinningPointEntryLocked(theLevelKey);
				if (e == null) return false;
				theZombiePointsMultiplier = e.ZombieMultiplier; theElitePointsMultiplier = e.EliteMultiplier; theWinningOwner = e.OwnerId;
				return true;
			}
		}

		/// <summary>按上下文解析（自定义关卡 Id > pvz:adventure:N > pvz:mode:...）；未注册时返回默认 1/1，false。</summary>
		public static bool TryGetPointMultipliersForContext(int theGameMode, int theLevel, string theCustomLevelId, out float theZombiePointsMultiplier, out float theElitePointsMultiplier, out string theWinningOwner)
		{
			theZombiePointsMultiplier = 1f; theElitePointsMultiplier = 1f; theWinningOwner = null;
			lock (sLock)
			{
				if (!string.IsNullOrWhiteSpace(theCustomLevelId))
				{
					PointEntry c = WinningPointEntryLocked(theCustomLevelId.Trim());
					if (c != null) { theZombiePointsMultiplier = c.ZombieMultiplier; theElitePointsMultiplier = c.EliteMultiplier; theWinningOwner = c.OwnerId; return true; }
				}
				GameMode mode = (GameMode)theGameMode;
				if ((mode == GameMode.GAMEMODE_ADVENTURE || (mode >= GameMode.GAMEMODE_QUICKPLAY_1 && mode <= GameMode.GAMEMODE_QUICKPLAY_50)) && theLevel >= 1 && theLevel <= 50)
				{
					PointEntry a = WinningPointEntryLocked(ModLevelSpawnApi.AdventureLevelKey(theLevel));
					if (a != null) { theZombiePointsMultiplier = a.ZombieMultiplier; theElitePointsMultiplier = a.EliteMultiplier; theWinningOwner = a.OwnerId; return true; }
				}
				if (Enum.IsDefined(typeof(GameMode), mode))
				{
					PointEntry m = WinningPointEntryLocked(ModLevelSpawnApi.GameModeKey(mode));
					if (m != null) { theZombiePointsMultiplier = m.ZombieMultiplier; theElitePointsMultiplier = m.EliteMultiplier; theWinningOwner = m.OwnerId; return true; }
				}
			}
			return false;
		}

		internal static bool TryGetPointMultipliersForBoard(Board theBoard, out float theZombiePointsMultiplier, out float theElitePointsMultiplier, out string theWinningOwner)
		{
			theZombiePointsMultiplier = 1f; theElitePointsMultiplier = 1f; theWinningOwner = null;
			if (theBoard == null || theBoard.mApp == null) return false;
			return TryGetPointMultipliersForContext((int)theBoard.mApp.mGameMode, theBoard.mLevel, CurrentLevelId, out theZombiePointsMultiplier, out theElitePointsMultiplier, out theWinningOwner);
		}

		/// <summary>倍率数值工具：僵尸点数缩放（非负整数，四舍五入 AwayFromZero，防溢出）。</summary>
		public static int ScaleZombiePoints(int theBasePoints, float theZombiePointsMultiplier)
		{
			if (theBasePoints <= 0) return 0;
			if (float.IsNaN(theZombiePointsMultiplier) || float.IsInfinity(theZombiePointsMultiplier) || theZombiePointsMultiplier <= 0f) return theZombiePointsMultiplier == 0f ? 0 : theBasePoints;
			double value = Math.Round((double)theBasePoints * theZombiePointsMultiplier, MidpointRounding.AwayFromZero);
			if (double.IsNaN(value) || double.IsInfinity(value) || value >= int.MaxValue) return int.MaxValue;
			return Math.Max(0, (int)value);
		}

		/// <summary>精英点数缩放：基础精英点数 × 僵尸点数倍率 × 精英点数倍率（总倍率即两者相乘）；非负、四舍五入 AwayFromZero、防溢出。</summary>
		public static int ScaleElitePoints(int theBaseElitePoints, float theZombiePointsMultiplier, float theElitePointsMultiplier)
		{
			if (theBaseElitePoints <= 0) return 0;
			if (float.IsNaN(theZombiePointsMultiplier) || float.IsInfinity(theZombiePointsMultiplier) || theZombiePointsMultiplier < 0f) theZombiePointsMultiplier = 1f;
			if (float.IsNaN(theElitePointsMultiplier) || float.IsInfinity(theElitePointsMultiplier) || theElitePointsMultiplier < 0f) theElitePointsMultiplier = 1f;
			double value = Math.Round((double)theBaseElitePoints * theZombiePointsMultiplier * theElitePointsMultiplier, MidpointRounding.AwayFromZero);
			if (double.IsNaN(value) || double.IsInfinity(value) || value >= int.MaxValue) return int.MaxValue;
			return Math.Max(0, (int)value);
		}

		/// <summary>查询上下文下僵尸点数与精英点数实际总倍率：输出 rawEliteMultiplier 与 effectiveEliteMultiplier = zombie × rawElite。</summary>
		public static bool TryGetEffectivePointMultipliersForContext(int theGameMode, int theLevel, string theCustomLevelId, out float theZombiePointsMultiplier, out float theElitePointsMultiplier, out float theEffectiveElitePointsMultiplier, out string theWinningOwner)
		{
			bool hit = TryGetPointMultipliersForContext(theGameMode, theLevel, theCustomLevelId, out theZombiePointsMultiplier, out theElitePointsMultiplier, out theWinningOwner);
			theEffectiveElitePointsMultiplier = theZombiePointsMultiplier * theElitePointsMultiplier;
			return hit;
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
			get { lock (sLock) { return sLevels.Where(l => l != null && !l.Hidden).ToArray(); } }
		}

		public static IReadOnlyList<ModLevelDefinition> GetLevels(ModLevelCategory theCategory)
		{
			lock (sLock) { return sLevels.Where(l => l != null && !l.Hidden && l.Category == theCategory).ToArray(); }
		}

		/// <summary>只移除地图注册表创建的同 Id 隐藏关卡；不会移除 MOD 自己注册的普通关卡。</summary>
		internal static bool RemoveHiddenLevel(string theId, string theOwnerId)
		{
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock)
			{
				for (int i = sLevels.Count - 1; i >= 0; i--)
				{
					ModLevelDefinition lv = sLevels[i];
					if (lv == null || !lv.Hidden || !string.Equals(lv.Id, theId, StringComparison.OrdinalIgnoreCase)) continue;
					if (!string.IsNullOrEmpty(theOwnerId) && !string.Equals(lv.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) continue;
					sLevels.RemoveAt(i);
					if (ReferenceEquals(sPending, lv)) sPending = null;
					if (ReferenceEquals(sActiveDef, lv)) sActiveDef = null;
					return true;
				}
			}
			return false;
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

		/// <summary>配置某类原版入口的每页卡片数；0=保持原版平铺/横向滚动。正数即启用原版选择器分页（常用 1~20，实现本身不限制上限）；负数按 0 处理。</summary>
		public static void SetEntryPageSize(ModLevelCategory theCategory, int thePageSize)
		{
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock) { sPageSizes[theCategory] = Math.Max(0, thePageSize); sPageOwners[theCategory] = owner; }
		}

		/// <summary>注销某 MOD 注册的关卡、入口、点数倍率与预告规则，并恢复它接管的分页设置（热重载/卸载清理）。返回被移除的关卡数量。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int n;
			lock (sLock)
			{
				n = sLevels.RemoveAll(l => l != null && string.Equals(l.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				foreach (string pk in new List<string>(sPointEntries.Keys))
				{
					PointEntry pe;
					if (sPointEntries.TryGetValue(pk, out pe) && pe != null && string.Equals(pe.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) sPointEntries.Remove(pk);
				}
				foreach (string pk in new List<string>(sPreviewEntries.Keys))
				{
					PreviewEntry pe;
					if (sPreviewEntries.TryGetValue(pk, out pe) && pe != null && string.Equals(pe.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) sPreviewEntries.Remove(pk);
				}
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
			// 从 MOD 菜单/详情/原版选项或暂停界面启动关卡时先彻底关闭旧模态与面板，
			// 否则旧对话框会留在新关卡选卡界面之上/抢占焦点，造成卡槽与卡包不可见。
			try { app.KillModDetailDialog(); } catch { }
			try { app.KillModMenuDialog(); } catch { }
			try { app.KillNewOptionsDialog(); } catch { }
			try { app.KillAlmanacDialog(); } catch { }
			try { app.KillLeaderboardDialog(); } catch { }
			try { app.KillDialog(Sexy.Dialogs.DIALOG_PAUSED, true, true); } catch { }
			try { app.KillDialog(Sexy.Dialogs.DIALOG_OPTIONS, true, true); } catch { }
			try { app.FinishModelessDialogs(); } catch { }
			try { Lawn.Modding.ModTextInputApi.Stop(); } catch { }
			app.KillGameSelector();
			sPending = def;
			sActiveDef = def;
			CurrentLevelId = def.Id;
			GameMode launchMode = def.Category == ModLevelCategory.Adventure
				? (GameMode)((int)GameMode.GAMEMODE_QUICKPLAY_1 + Math.Max(1, Math.Min(50, def.AdventureTemplateLevel)) - 1)
				: (GameMode)def.TemplateGameMode;
			if (def.BlankTemplate) launchMode = GameMode.GAMEMODE_MOD_BLANK_TEMPLATE;
			// 自定义关卡复用原版 QuickPlay 模板模式，但该模式的存档属于完全无关的原版关卡：
			// 若允许 TryLoadGame，会弹出「继续之前保存的游戏?」，并恢复旧关卡的植物/小推车/传送带，
			// 与随后注入的自定义地图地形错位。自定义关卡每次都必须从干净的新局开始。
			var previousBoard = app.mBoard;
			bool launching = sLaunching;
			sLaunching = true;
			try
			{
				app.PreNewGame(launchMode, false, false);
				return app.mBoard != previousBoard && app.mBoard?.mModSessionLevelId == def.Id;
			}
			finally
			{
				sLaunching = launching;
				if ((app.mBoard == null || app.mBoard == previousBoard) && ReferenceEquals(sPending, def))
				{
					sPending = null;
					sActiveDef = null;
					CurrentLevelId = null;
				}
			}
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
					// 冒险新篇的序号按已通关自定义冒险数+1 递增；显示时由 GetAdventureStageCode 从第6章起编号（6-1、6-2…，满10关后进入第7章）。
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

		/// <summary>
		/// 由 Board.InitLevel 调用：若待启动关卡是自定义地图，则在开场过场动画前应用地形/背景与 OnReady，
		/// 避免 SCENE_LEVEL_INTRO 镜头平移时绘制模板默认的白天草坪。其它自定义关卡仍留在 StartLevel 应用。
		/// </summary>
		internal static void ApplyPendingMapEarly(Board theBoard)
		{
			ModLevelDefinition def = sPending;
			if (def != null && ModMapRegistry.HasMap(def.Id)) ApplyPendingLevel(theBoard);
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

		/// <summary>由 ModLevelEventApi.RaiseLevelWon 调用：自定义冒险关卡首次通关记录进度并发放奖励植物。</summary>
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
