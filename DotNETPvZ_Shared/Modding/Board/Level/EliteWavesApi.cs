// ============================================================================
// 精英出怪编排的代码级允许池贡献 API（与 elite_waves/config.json 互补）。
// 内容 MOD 可在 OnModLoaded 中直接声明自己的精英原型在哪些冒险关号 / GameMode / 自定义关卡出没，
// 无需修改全局 config.json；注册按调用方程序集 Owner 归属，热重载/卸载自动清理。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Lawn.Modding
{
	/// <summary>代码注册的精英允许规则：Adventure / GameModes / CustomLevelIds 同一规则内 AND，多条规则并集去重。</summary>
	public sealed class EliteWaveSpawnRule
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		public string[] Allowed = new string[0];
		public int[] Adventure;
		public string[] GameModes;
		public string[] CustomLevelIds;
	}

	public static class EliteWavesApi
	{
		/// <summary>
		/// 选卡界面僵尸预告的精英化预览钩子（由精英系统 MOD 注册；例如 elite_waves 用系统2的 1/N 概率 + 1/精英点数权重，从当前关卡允许池选择精英）。
		/// 参数：(board, 原版/基础 ZombieType int, 预告格X, 预告格Y)；返回要替代展示的自定义原型数值 id，返回 &lt;=0 表示保持普通。
		/// </summary>
		public static Func<object, int, int, int, int> PreviewEliteResolver;

		internal static int ResolvePreviewElite(object theBoard, int theZombieType, int theGridX, int theGridY)
		{
			Func<object, int, int, int, int> resolver = PreviewEliteResolver;
			if (resolver == null || theBoard == null) return 0;
			try
			{
				string owner = ModContext.ResolveDelegateOwner(resolver);
				if (!string.IsNullOrEmpty(owner))
				{
					using (ModContext.Activate(new ModOwner(owner, owner, null)))
						return resolver(theBoard, theZombieType, theGridX, theGridY);
				}
				return resolver(theBoard, theZombieType, theGridX, theGridY);
			}
			catch { return 0; }
		}

		private static readonly object sLock = new object();
		private static readonly List<EliteWaveSpawnRule> sRules = new List<EliteWaveSpawnRule>();
		private sealed class DefaultEntry { public string OwnerId; public string EliteId; }
		private static readonly List<DefaultEntry> sDefaults = new List<DefaultEntry>();

		/// <summary>
		/// 声明某个自定义精英在指定关卡出没（从调用 MOD 程序集自动归属 Owner）。
		/// 至少提供 adventure / gameModes / customLevelIds 中一个；同一规则内多个条件为 AND。
		/// 例：<c>EliteWavesApi.RegisterAllowed("my_mod.elite", adventure: new[] { 1, 2, 3 });</c>
		/// </summary>
		public static EliteWaveSpawnRule RegisterAllowed(string theEliteId, int[] adventure = null, string[] gameModes = null, string[] customLevelIds = null)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			if (string.IsNullOrEmpty(theEliteId)) throw new ArgumentException("精英原型 Id 不能为空", nameof(theEliteId));
			if ((adventure == null || adventure.Length == 0) && (gameModes == null || gameModes.Length == 0) && (customLevelIds == null || customLevelIds.Length == 0))
				throw new ArgumentException("至少需要 adventure / gameModes / customLevelIds 之一；若要对所有未匹配关卡生效请使用 RegisterDefaultAllowed");
			return RegisterRuleCore(caller, null, new string[] { theEliteId }, adventure, gameModes, customLevelIds);
		}

		/// <summary>
		/// 注册一条多精英允许规则。同一 Owner 内相同 ruleId 覆盖旧规则；不同 Owner 之间相互隔离。
		/// ruleId 为空时自动生成唯一规则 Id。至少提供 adventure / gameModes / customLevelIds 中一个。
		/// </summary>
		public static EliteWaveSpawnRule RegisterRule(string ruleId, string[] allowedEliteIds, int[] adventure = null, string[] gameModes = null, string[] customLevelIds = null)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			if (allowedEliteIds == null || allowedEliteIds.Length == 0) throw new ArgumentException("allowedEliteIds 不能为空", nameof(allowedEliteIds));
			if ((adventure == null || adventure.Length == 0) && (gameModes == null || gameModes.Length == 0) && (customLevelIds == null || customLevelIds.Length == 0))
				throw new ArgumentException("至少需要 adventure / gameModes / customLevelIds 之一");
			return RegisterRuleCore(caller, ruleId, allowedEliteIds, adventure, gameModes, customLevelIds);
		}

		/// <summary>无任何规则命中时兜底使用的全局允许精英 Id（与 config.json 的 defaultAllowed 合并）。</summary>
		public static void RegisterDefaultAllowed(params string[] theEliteIds)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			ValidateIds(theEliteIds, nameof(theEliteIds));
			string owner = ModContext.ResolveOwner(caller).Id;
			lock (sLock)
			{
				for (int i = 0; i < theEliteIds.Length; i++)
				{
					if (!sDefaults.Exists(d => d.OwnerId == owner && string.Equals(d.EliteId, theEliteIds[i], StringComparison.OrdinalIgnoreCase)))
						sDefaults.Add(new DefaultEntry { OwnerId = owner, EliteId = theEliteIds[i] });
				}
			}
		}

		private static EliteWaveSpawnRule RegisterRuleCore(Assembly theCaller, string theRuleId, string[] theAllowed, int[] theAdventure, string[] theGameModes, string[] theCustomLevelIds)
		{
			string owner = ModContext.ResolveOwner(theCaller).Id;
			ValidateIds(theAllowed, "allowedEliteIds");
			int[] adventure = ValidateAdventure(theAdventure);
			string[] gameModes = ValidateGameModes(theGameModes);
			string[] customIds = ValidateStrings(theCustomLevelIds, "customLevelIds");
			EliteWaveSpawnRule rule = new EliteWaveSpawnRule();
			rule.OwnerId = owner;
			rule.Id = string.IsNullOrEmpty(theRuleId) ? (owner + ".rule." + Guid.NewGuid().ToString("N")) : theRuleId;
			rule.Allowed = Dedupe(theAllowed);
			rule.Adventure = adventure;
			rule.GameModes = gameModes;
			rule.CustomLevelIds = customIds;
			lock (sLock)
			{
				int existing = sRules.FindIndex(r => r.OwnerId == owner && string.Equals(r.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
				if (existing >= 0) sRules[existing] = rule; else sRules.Add(rule);
			}
			return rule;
		}

		/// <summary>当前所有已注册的代码规则（快照副本）。</summary>
		public static EliteWaveSpawnRule[] GetRules()
		{
			lock (sLock) { return sRules.Select(Clone).ToArray(); }
		}

		public static int RemoveRule(string theRuleId)
		{
			if (string.IsNullOrEmpty(theRuleId)) return 0;
			lock (sLock) return sRules.RemoveAll(r => string.Equals(r.Id, theRuleId, StringComparison.OrdinalIgnoreCase) || string.Equals(r.OwnerId + "." + r.Id, theRuleId, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>热重载/卸载清理：移除该 Owner 注册的全部规则与兜底允许项。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = sRules.RemoveAll(r => string.Equals(r.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				n += sDefaults.RemoveAll(d => string.Equals(d.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				// 单播扩展槽保持 public field ABI；仅当当前委托的方法/闭包确实属于被清理 Owner（含随包辅助 DLL/共享工具包）时清空，避免误清后来接管者。
				Func<object, int, int, int, int> resolver = PreviewEliteResolver;
				try
				{
					if (resolver != null && string.Equals(ModContext.ResolveDelegateOwner(resolver), theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						PreviewEliteResolver = null; n++;
					}
				}
				catch { }
				return n;
			}
		}

		/// <summary>
		/// 供 elite_waves 运行时调用：按当前关卡上下文汇总所有代码规则命中的允许精英 Id（并集去重）；
		/// 若任一代码规则命中，anyRuleMatched=true。没有命中时应由调用方回退到 config/code 的 defaultAllowed。
		/// 最高优先级：ModLevelSpawnApi.SetEliteTypes 的按关卡精英覆盖（可来自任意 MOD，跨 MOD 修改自定义关卡）；
		/// 其次：若 theCustomLevelId 对应的自定义关卡声明了自己的 AllowedEliteIds（含显式空数组），则直接返回该关卡白名单
		/// （anyRuleMatched=true）并完全忽略精英自身规则/config/default；它低于 ModLevelSpawnApi 的跨 MOD 按关卡覆盖，高于精英自身规则。
		/// </summary>
		public static string[] GetAllowedIdsForContext(int theGameMode, int theLevel, string theCustomLevelId, out bool anyRuleMatched)
		{
			anyRuleMatched = false;
			string[] spawnOverride; string spawnOwner;
			if (ModLevelSpawnApi.TryGetEliteTypesForContext(theGameMode, theLevel, theCustomLevelId, out spawnOverride, out spawnOwner))
			{
				anyRuleMatched = true;
				return (string[])spawnOverride.Clone();
			}
			string[] levelAllowed;
			if (ModLevelRegistry.TryGetAllowedEliteIdsForLevel(theCustomLevelId, out levelAllowed))
			{
				anyRuleMatched = true;
				return (string[])levelAllowed.Clone();
			}
			List<string> result = new List<string>();
			GameMode mode = (GameMode)theGameMode;
			bool adventureLike = mode == GameMode.GAMEMODE_ADVENTURE || (mode >= GameMode.GAMEMODE_QUICKPLAY_1 && mode <= GameMode.GAMEMODE_QUICKPLAY_50);
			EliteWaveSpawnRule[] snapshot;
			lock (sLock) { snapshot = sRules.ToArray(); }
			for (int i = 0; i < snapshot.Length; i++)
			{
				EliteWaveSpawnRule r = snapshot[i];
				bool ok = true;
				if (r.Adventure != null && r.Adventure.Length > 0)
				{
					if (!adventureLike || Array.IndexOf(r.Adventure, theLevel) < 0) ok = false;
				}
				if (ok && r.GameModes != null && r.GameModes.Length > 0)
				{
					if (Array.IndexOf(r.GameModes, mode.ToString()) < 0) ok = false;
				}
				if (ok && r.CustomLevelIds != null && r.CustomLevelIds.Length > 0)
				{
					if (string.IsNullOrEmpty(theCustomLevelId) || Array.IndexOf(r.CustomLevelIds, theCustomLevelId) < 0) ok = false;
				}
				if (!ok) continue;
				anyRuleMatched = true;
				for (int a = 0; a < r.Allowed.Length; a++) AddUnique(result, r.Allowed[a]);
			}
			return result.ToArray();
		}

		/// <summary>代码注册的全局兜底允许精英 Id（去重）。</summary>
		public static string[] GetDefaultAllowedIds()
		{
			List<string> result = new List<string>();
			lock (sLock) { for (int i = 0; i < sDefaults.Count; i++) AddUnique(result, sDefaults[i].EliteId); }
			return result.ToArray();
		}

		private static EliteWaveSpawnRule Clone(EliteWaveSpawnRule r)
		{
			return new EliteWaveSpawnRule
			{
				OwnerId = r.OwnerId, Id = r.Id, Allowed = (string[])r.Allowed.Clone(),
				Adventure = r.Adventure != null ? (int[])r.Adventure.Clone() : null,
				GameModes = r.GameModes != null ? (string[])r.GameModes.Clone() : null,
				CustomLevelIds = r.CustomLevelIds != null ? (string[])r.CustomLevelIds.Clone() : null
			};
		}

		private static void ValidateIds(string[] theIds, string theName)
		{
			if (theIds == null || theIds.Length == 0) throw new ArgumentException(theName + " 不能为空", theName);
			for (int i = 0; i < theIds.Length; i++)
			{
				if (string.IsNullOrEmpty(theIds[i])) throw new ArgumentException(theName + " 不能包含空 Id", theName);
			}
		}

		private static int[] ValidateAdventure(int[] theAdventure)
		{
			if (theAdventure == null || theAdventure.Length == 0) return null;
			int[] copy = new int[theAdventure.Length];
			for (int i = 0; i < theAdventure.Length; i++)
			{
				if (theAdventure[i] < 1 || theAdventure[i] > 50) throw new ArgumentOutOfRangeException("adventure", "冒险关号必须在 1..50");
				copy[i] = theAdventure[i];
			}
			return copy;
		}

		private static string[] ValidateGameModes(string[] theGameModes)
		{
			if (theGameModes == null || theGameModes.Length == 0) return null;
			for (int i = 0; i < theGameModes.Length; i++)
			{
				if (string.IsNullOrEmpty(theGameModes[i]) || !Enum.IsDefined(typeof(GameMode), theGameModes[i]))
					throw new ArgumentException("无效的 GameMode 名称: " + theGameModes[i], nameof(theGameModes));
			}
			return (string[])theGameModes.Clone();
		}

		private static string[] ValidateStrings(string[] theValues, string theName)
		{
			if (theValues == null || theValues.Length == 0) return null;
			for (int i = 0; i < theValues.Length; i++)
			{
				if (string.IsNullOrEmpty(theValues[i])) throw new ArgumentException(theName + " 不能包含空字符串", theName);
			}
			return (string[])theValues.Clone();
		}

		private static string[] Dedupe(string[] theValues)
		{
			List<string> result = new List<string>();
			for (int i = 0; i < theValues.Length; i++) AddUnique(result, theValues[i]);
			return result.ToArray();
		}

		private static void AddUnique(List<string> theList, string theId)
		{
			for (int i = 0; i < theList.Count; i++)
				if (string.Equals(theList[i], theId, StringComparison.OrdinalIgnoreCase)) return;
			theList.Add(theId);
		}
	}
}
