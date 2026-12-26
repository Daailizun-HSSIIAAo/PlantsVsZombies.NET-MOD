using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lawn;
using Lawn.Modding;
using Newtonsoft.Json.Linq;

namespace EliteWaves
{
	internal sealed class EliteWavesPoolEntry
	{
		public string Id;
		public int ArchetypeId;
		public int BaseZombieType;
		/// <summary>自定义根基础原型数字 Id（仅当该精英沿 ParentArchetypeId 挂在某个自定义原型下时 &gt;0；纯原版底模精英为 0）。
		/// 用于区分“挂在 new.snow_pea 下的精英（底模普通僵尸）”与“普通僵尸自身的精英”，防止按底模 base=0 互相串槽转化。</summary>
		public int BaseArchetypeId;
		/// <summary>原型自身注册的原始精英点数（未乘关卡倍率）。</summary>
		public int BaseElitePoints;
		/// <summary>精英原型自身花费的点数（原版 1/2/4 点制，不乘任何关卡倍率；关卡倍率作用于系统1的精英点数预算）。</summary>
		public int ElitePoints;
		/// <summary>精英原型注册的固定默认权重 ZombieWeight；权重&lt;=0 不入池，系统2命中后权重=Weight/ElitePoints。</summary>
		public int Weight;
	}

	internal sealed class EliteWavesRule
	{
		public int[] Adventure;
		public string[] GameModes;
		public string CustomLevelId;
		public string[] Allowed;
	}

	/// <summary>关卡允许池 JSON 配置：defaultAllowed + rules（adventure / gamemode / customLevelId，单条 AND、多条并集去重）。</summary>
	internal sealed class EliteWavesConfig
	{
		public string[] DefaultAllowed = new string[0];
		public EliteWavesRule[] Rules = new EliteWavesRule[0];

		public static EliteWavesConfig LoadOrFallback(string thePath)
		{
			try
			{
				if (string.IsNullOrEmpty(thePath) || !File.Exists(thePath))
				{
					EliteWavesLog.Warn("config.json 不存在，按无允许池降级: " + thePath);
					return new EliteWavesConfig();
				}
				string json = File.ReadAllText(thePath);
				EliteWavesConfig config = Parse(json, out string error);
				if (config == null)
				{
					EliteWavesLog.Error("config.json 解析失败，已按无允许池降级: " + error);
					return new EliteWavesConfig();
				}
				EliteWavesLog.Info("config.json 加载成功: defaultAllowed=" + config.DefaultAllowed.Length + " rules=" + config.Rules.Length);
				return config;
			}
			catch (Exception ex)
			{
				EliteWavesLog.Error("config.json 加载异常，已按无允许池降级: " + ex.Message);
				return new EliteWavesConfig();
			}
		}

		public static EliteWavesConfig Parse(string theJson, out string theError)
		{
			theError = null;
			try
			{
				JObject root = JObject.Parse(theJson);
				foreach (JProperty p in root.Properties())
				{
					if (p.Name != "defaultAllowed" && p.Name != "rules")
					{
						theError = "未知顶层字段: " + p.Name;
						return null;
					}
				}
				EliteWavesConfig config = new EliteWavesConfig();
				JToken defaultToken = root["defaultAllowed"];
				if (defaultToken != null)
				{
					if (!TryReadStringArray(defaultToken, "defaultAllowed", out config.DefaultAllowed, out theError)) return null;
				}
				JToken rulesToken = root["rules"];
				if (rulesToken != null)
				{
					if (rulesToken.Type != JTokenType.Array) { theError = "rules 必须是数组"; return null; }
					List<EliteWavesRule> rules = new List<EliteWavesRule>();
					int idx = 0;
					foreach (JToken rt in (JArray)rulesToken)
					{
						string prefix = "rules[" + idx + "]";
						if (rt.Type != JTokenType.Object) { theError = prefix + " 必须是对象"; return null; }
						JObject ro = (JObject)rt;
						foreach (JProperty p in ro.Properties())
						{
							if (p.Name != "adventure" && p.Name != "gamemode" && p.Name != "customLevelId" && p.Name != "allowed")
							{
								theError = prefix + " 未知字段: " + p.Name;
								return null;
							}
						}
						EliteWavesRule rule = new EliteWavesRule();
						JToken adv = ro["adventure"];
						if (adv != null)
						{
							if (adv.Type != JTokenType.Array) { theError = prefix + ".adventure 必须是数组"; return null; }
							List<int> list = new List<int>();
							foreach (JToken t in (JArray)adv)
							{
								if (t.Type != JTokenType.Integer) { theError = prefix + ".adventure 只能包含整数"; return null; }
								int v = t.Value<int>();
								if (v < 1 || v > 50) { theError = prefix + ".adventure 关号必须在 1..50"; return null; }
								list.Add(v);
							}
							rule.Adventure = list.ToArray();
						}
						JToken gm = ro["gamemode"];
						if (gm != null)
						{
							if (!TryReadStringArray(gm, prefix + ".gamemode", out rule.GameModes, out theError)) return null;
							foreach (string name in rule.GameModes)
							{
								if (!Enum.IsDefined(typeof(GameMode), name))
								{
									theError = prefix + ".gamemode 含无效枚举名: " + name;
									return null;
								}
							}
						}
						JToken cl = ro["customLevelId"];
						if (cl != null)
						{
							if (cl.Type != JTokenType.String || string.IsNullOrEmpty(cl.Value<string>()))
							{
								theError = prefix + ".customLevelId 必须是非空字符串";
								return null;
							}
							rule.CustomLevelId = cl.Value<string>();
						}
						if (rule.Adventure == null && rule.GameModes == null && rule.CustomLevelId == null)
						{
							theError = prefix + " 至少需要一个 adventure / gamemode / customLevelId 匹配字段";
							return null;
						}
						JToken allowed = ro["allowed"];
						if (allowed == null || !TryReadStringArray(allowed, prefix + ".allowed", out rule.Allowed, out theError)) return null;
						rules.Add(rule);
						idx++;
					}
					config.Rules = rules.ToArray();
				}
				return config;
			}
			catch (Exception ex)
			{
				theError = ex.Message;
				return null;
			}
		}

		private static bool TryReadStringArray(JToken theToken, string theField, out string[] theResult, out string theError)
		{
			theResult = null;
			theError = null;
			if (theToken == null || theToken.Type != JTokenType.Array)
			{
				theError = theField + " 必须是字符串数组";
				return false;
			}
			List<string> list = new List<string>();
			foreach (JToken t in (JArray)theToken)
			{
				if (t.Type != JTokenType.String || string.IsNullOrEmpty(t.Value<string>()))
				{
					theError = theField + " 只能包含非空字符串";
					return false;
				}
				list.Add(t.Value<string>());
			}
			theResult = list.ToArray();
			return true;
		}

		/// <summary>返回本关命中的 allowed Id 列表（单条 AND、多条并集按 id 去重）；无规则命中时使用 defaultAllowed。</summary>
		public string[] MatchAllowedIds(int theGameMode, int theLevel, string theCustomLevelId)
		{
			bool anyRuleMatched;
			string[] matched = MatchRuleAllowedIds(theGameMode, theLevel, theCustomLevelId, out anyRuleMatched);
			if (anyRuleMatched) return matched;
			List<string> defaults = new List<string>();
			for (int i = 0; i < this.DefaultAllowed.Length; i++) AddUnique(defaults, this.DefaultAllowed[i]);
			return defaults.ToArray();
		}

		/// <summary>只汇总 JSON 中命中的规则（不含 defaultAllowed）；anyRuleMatched 表示是否至少命中一条规则。</summary>
		public string[] MatchRuleAllowedIds(int theGameMode, int theLevel, string theCustomLevelId, out bool anyRuleMatched)
		{
			GameMode mode = (GameMode)theGameMode;
			bool adventureLike = mode == GameMode.GAMEMODE_ADVENTURE || (mode >= GameMode.GAMEMODE_QUICKPLAY_1 && mode <= GameMode.GAMEMODE_QUICKPLAY_50);
			List<string> result = new List<string>();
			anyRuleMatched = false;
			for (int i = 0; i < this.Rules.Length; i++)
			{
				EliteWavesRule r = this.Rules[i];
				bool ok = true;
				if (r.Adventure != null)
				{
					if (!adventureLike || Array.IndexOf(r.Adventure, theLevel) < 0) ok = false;
				}
				if (ok && r.GameModes != null)
				{
					string modeName = mode.ToString();
					if (Array.IndexOf(r.GameModes, modeName) < 0) ok = false;
				}
				if (ok && r.CustomLevelId != null)
				{
					if (string.IsNullOrEmpty(theCustomLevelId) || !string.Equals(r.CustomLevelId, theCustomLevelId, StringComparison.Ordinal)) ok = false;
				}
				if (!ok) continue;
				anyRuleMatched = true;
				for (int a = 0; a < r.Allowed.Length; a++) AddUnique(result, r.Allowed[a]);
			}
			return result.ToArray();
		}

		private static void AddUnique(List<string> theList, string theId)
		{
			for (int i = 0; i < theList.Count; i++)
			{
				if (string.Equals(theList[i], theId, StringComparison.OrdinalIgnoreCase)) return;
			}
			theList.Add(theId);
		}

		/// <summary>解析允许池 Id → 当前活跃、合法（ElitePoints >= 0）的僵尸原型。</summary>
		public static List<EliteWavesPoolEntry> ResolvePool(string[] theIds, float theZombiePointsMultiplier = 1f, float theElitePointsMultiplier = 1f)
		{
			List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry>();
			HashSet<int> seen = new HashSet<int>();
			if (theIds == null) return pool;
			for (int i = 0; i < theIds.Length; i++)
			{
				string id = theIds[i];
				int archetypeId = ModContentRegistry.GetZombieArchetypeId(id);
				if (archetypeId < 0)
				{
					EliteWavesLog.Warn("允许池 id 未注册，已跳过: " + id);
					continue;
				}
				ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(archetypeId);
				if (def == null || !def.IsActive)
				{
					EliteWavesLog.Warn("允许池原型未激活，已跳过: " + id);
					continue;
				}
				if (def.ElitePoints < 0)
				{
					EliteWavesLog.Warn("允许池原型 ElitePoints < 0，非法配置已剔除: " + id + " (" + def.ElitePoints + ")");
					continue;
				}
				if (def.ZombieWeight <= 0)
				{
					EliteWavesLog.Warn("允许池原型 ZombieWeight <= 0，按权重筛选剔除: " + id + " (" + def.ZombieWeight + ")");
					continue;
				}
				if (!seen.Add(archetypeId)) continue;
				EliteWavesPoolEntry e = new EliteWavesPoolEntry();
				e.Id = def.Id;
				e.ArchetypeId = archetypeId;
				e.BaseZombieType = ModContentRegistry.GetZombieEffectiveBaseType(archetypeId);
				e.BaseArchetypeId = GetEliteBaseArchetypeId(archetypeId);
				e.BaseElitePoints = def.ElitePoints;
				// 花费保持原型原始点数；关卡僵尸点数/精英点数倍率仅放大“精英点数预算”，不抬高单个精英的价格。
				e.ElitePoints = def.ElitePoints;
				e.Weight = def.ZombieWeight;
				pool.Add(e);
			}
			return pool;
		}

		/// <summary>沿 ParentArchetypeId 走到最顶层自定义原型数字 Id；无父级或自身就是根时返回自身（输入 &lt;=0 返回 0）。</summary>
		public static int GetRootCustomArchetypeId(int archetypeId)
		{
			if (archetypeId <= 0) return 0;
			int cur = archetypeId;
			for (int i = 0; i < 32; i++)
			{
				int p = ModContentRegistry.GetZombieParentArchetypeId(cur);
				if (p < 0) return cur;
				cur = p;
			}
			return cur;
		}

		/// <summary>精英对应的“父基础原型”：无自定义父原型时返回 0（表示从原版 ZombieType 槽位转化）；有自定义父原型时返回其父链根自定义原型 Id。</summary>
		public static int GetEliteBaseArchetypeId(int eliteArchetypeId)
		{
			if (eliteArchetypeId <= 0) return 0;
			if (ModContentRegistry.GetZombieParentArchetypeId(eliteArchetypeId) < 0) return 0;
			return GetRootCustomArchetypeId(eliteArchetypeId);
		}

		public static bool IsIZombieMode(int theGameMode)
		{
			if (theGameMode < 0) return false;
			GameMode mode = (GameMode)theGameMode;
			return mode >= GameMode.GAMEMODE_PUZZLE_I_ZOMBIE_1 && mode <= GameMode.GAMEMODE_PUZZLE_I_ZOMBIE_ENDLESS;
		}
	}
}
