using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace StageDebug
{
	internal sealed class HeldSpellInfo
	{
		public string Id = string.Empty;
		public string Name = string.Empty;
		public float Power = 1f;
		public string Trigger = string.Empty;
	}

	internal sealed class SpellRuleInfo
	{
		public string Text = "（无规则）";
		public List<string> SpellIds = new List<string>();
		public List<string> SpellNames = new List<string>();
	}

	/// <summary>
	/// 只读探测 MagicLib（可选依赖）：没有 MagicLib 时全部安全降级为空。
	/// 直接调用公开 API：ZombieSpellRollModule.GetHeldSpells / ResolveEffectiveRule / GetEffectiveWeight，
	/// SpellBindings.GetBindingDetails，MagicLevelLoadout.GetAvailableSpellIds，MagicSpellCatalog.Get。
	/// </summary>
	internal static class MagicProbe
	{
		private static readonly Dictionary<string, Type> sTypes = new Dictionary<string, Type>(StringComparer.Ordinal);

		private static Type FindType(string theFullName)
		{
			Type cached;
			if (sTypes.TryGetValue(theFullName, out cached)) return cached;
			Type found = null;
			try
			{
				foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
				{
					try
					{
						Type t = assembly.GetType(theFullName, false);
						if (t != null) { found = t; break; }
					}
					catch { }
				}
			}
			catch { }
			if (found != null) sTypes[theFullName] = found;
			return found;
		}

		private static Type RollType { get { return FindType("MagicEdition.Gameplay.ZombieSpellRollModule"); } }
		private static Type BindingsType { get { return FindType("MagicEdition.Spells.SpellBindings"); } }
		private static Type LoadoutType { get { return FindType("MagicEdition.Gameplay.MagicLevelLoadout"); } }
		private static Type CatalogType { get { return FindType("MagicEdition.Spells.MagicSpellCatalog"); } }

		public static bool IsAvailable { get { return RollType != null; } }

		private static object InvokeStatic(Type theType, string theName, params object[] theArgs)
		{
			if (theType == null) return null;
			try
			{
				foreach (MethodInfo m in theType.GetMethods(BindingFlags.Public | BindingFlags.Static))
				{
					if (m.Name != theName) continue;
					if (m.GetParameters().Length != theArgs.Length) continue;
					try { return m.Invoke(null, theArgs); } catch { }
				}
			}
			catch { }
			return null;
		}

		private static object ReadMember(object theObject, string theName)
		{
			if (theObject == null) return null;
			Type t = theObject.GetType();
			try
			{
				FieldInfo f = t.GetField(theName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (f != null) return f.GetValue(theObject);
				PropertyInfo p = t.GetProperty(theName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				return p != null ? p.GetValue(theObject, null) : null;
			}
			catch { return null; }
		}

		private static string ToText(object theValue, string theFallback = "")
		{
			return theValue != null ? theValue.ToString() : theFallback;
		}

		private static int ToInt(object theValue, int theFallback = 0)
		{
			try { return theValue == null ? theFallback : Convert.ToInt32(theValue); } catch { return theFallback; }
		}

		private static float ToFloat(object theValue, float theFallback = 1f)
		{
			try { return theValue == null ? theFallback : Convert.ToSingle(theValue); } catch { return theFallback; }
		}

		public static string[] GetAvailableSpellIds(object theBoard)
		{
			object result = InvokeStatic(LoadoutType, "GetAvailableSpellIds", theBoard);
			string[] ids = result as string[];
			return ids ?? new string[0];
		}

		private static object GetSpellDefinition(string theSpellId)
		{
			if (string.IsNullOrEmpty(theSpellId)) return null;
			try { return InvokeStatic(CatalogType, "Get", theSpellId); } catch { return null; }
		}

		public static string DescribeSpell(string theSpellId)
		{
			object def = GetSpellDefinition(theSpellId);
			if (def == null) return theSpellId;
			string name = ToText(ReadMember(def, "Name"), theSpellId);
			float power = ToFloat(ReadMember(def, "Power"), 1f);
			string school = ToText(ReadMember(def, "SchoolId"), "");
			return name + "(" + theSpellId + ",P=" + power.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
				+ (string.IsNullOrEmpty(school) ? "" : "," + school) + ")";
		}

		/// <summary>只取法术显示名（无 Magic 或定义缺失时回退 Id），用于预抽结果等紧凑输出。</summary>
		public static string GetSpellName(string theSpellId)
		{
			if (string.IsNullOrEmpty(theSpellId)) return theSpellId;
			object def = GetSpellDefinition(theSpellId);
			if (def == null) return theSpellId;
			string name = ToText(ReadMember(def, "Name"), theSpellId);
			return string.IsNullOrEmpty(name) ? theSpellId : name;
		}

		/// <summary>读取 Magic 写入宿主槽位规划附件的预抽结果（由 Magic 公开 API 提供，调试探针不解析其内部格式）。</summary>
		public static bool TryGetPreplannedSlotInfo(object theBoard, int theWave, int theSlotIndex, out string[] theSpellIds, out int theTotalSpent, out int theExtra)
		{
			theSpellIds = Array.Empty<string>();
			theTotalSpent = 0;
			theExtra = 0;
			if (!IsAvailable || RollType == null) return false;
			try
			{
				Type[] sig = new Type[] { typeof(object), typeof(int), typeof(int), typeof(string[]).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() };
				MethodInfo m = RollType.GetMethod("TryGetPreplannedSlotInfo", BindingFlags.Public | BindingFlags.Static, null, sig, null);
				if (m == null) return false;
				object[] args = new object[] { theBoard, theWave, theSlotIndex, null, 0, 0 };
				bool ok = (bool)m.Invoke(null, args);
				if (!ok) return false;
				theSpellIds = args[3] as string[] ?? Array.Empty<string>();
				theTotalSpent = ToInt(args[4]);
				theExtra = ToInt(args[5]);
				return true;
			}
			catch { return false; }
		}

		private static string FormatTrigger(object theOptions)
		{
			if (theOptions == null) return string.Empty;
			string triggers = ToText(ReadMember(theOptions, "Triggers"), "");
			int interval = ToInt(ReadMember(theOptions, "IntervalTicks"));
			int maxCasts = ToInt(ReadMember(theOptions, "MaxCasts"));
			int cooldown = ToInt(ReadMember(theOptions, "CooldownTicks"));
			int conditionInterval = ToInt(ReadMember(theOptions, "ConditionIntervalTicks"));
			List<string> parts = new List<string>();
			if (!string.IsNullOrEmpty(triggers) && triggers != "None") parts.Add(triggers);
			if (interval > 0 && triggers.IndexOf("Interval", StringComparison.OrdinalIgnoreCase) >= 0) parts.Add("间隔=" + interval + "t");
			if (conditionInterval > 0 && triggers.IndexOf("ConditionPoll", StringComparison.OrdinalIgnoreCase) >= 0) parts.Add("轮询=" + conditionInterval + "t");
			if (maxCasts > 0) parts.Add("最多=" + maxCasts + "次");
			if (cooldown > 0) parts.Add("冷却=" + cooldown + "t");
			return parts.Count > 0 ? string.Join(" ", parts) : string.Empty;
		}

		private static bool DetailTargets(object theDetail, object theRawZombie)
		{
			object raw = ReadMember(theDetail, "RawTarget");
			if (ReferenceEquals(raw, theRawZombie)) return true;
			object target = ReadMember(theDetail, "Target");
			object view = ReadMember(target, "Zombie");
			return ReferenceEquals(ReadMember(view, "Zombie"), theRawZombie);
		}

		public static List<HeldSpellInfo> GetHeldSpells(object theBoard, object theRawZombie)
		{
			List<HeldSpellInfo> result = new List<HeldSpellInfo>();
			if (theBoard == null || theRawZombie == null || !IsAvailable) return result;

			Dictionary<string, string> triggers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			List<KeyValuePair<string, string>> boundSpells = new List<KeyValuePair<string, string>>();
			try
			{
				object details = InvokeStatic(BindingsType, "GetBindingDetails", theBoard);
				IEnumerable list = details as IEnumerable;
				if (list != null)
				{
					foreach (object detail in list)
					{
						if (detail == null || !DetailTargets(detail, theRawZombie)) continue;
						object spell = ReadMember(detail, "Spell");
						string id = ToText(ReadMember(spell, "Id"), "");
						if (string.IsNullOrEmpty(id)) continue;
						string trigger = FormatTrigger(ReadMember(detail, "Options"));
						boundSpells.Add(new KeyValuePair<string, string>(id, trigger));
						if (!triggers.ContainsKey(id)) triggers[id] = trigger;
					}
				}
			}
			catch { }

			try
			{
				object held = InvokeStatic(RollType, "GetHeldSpells", theBoard, theRawZombie);
				IEnumerable list = held as IEnumerable;
				if (list != null)
				{
					foreach (object spell in list)
					{
						if (spell == null) continue;
						HeldSpellInfo info = new HeldSpellInfo();
						info.Id = ToText(ReadMember(spell, "Id"), "");
						info.Name = ToText(ReadMember(spell, "Name"), info.Id);
						info.Power = ToFloat(ReadMember(spell, "Power"), 1f);
						string trigger;
						if (triggers.TryGetValue(info.Id, out trigger)) info.Trigger = trigger;
						if (!string.IsNullOrEmpty(info.Id)) result.Add(info);
					}
				}
			}
			catch { }

			if (result.Count == 0 && boundSpells.Count > 0)
			{
				HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (KeyValuePair<string, string> pair in boundSpells)
				{
					if (!seen.Add(pair.Key)) continue;
					object def = GetSpellDefinition(pair.Key);
					HeldSpellInfo info = new HeldSpellInfo();
					info.Id = pair.Key;
					info.Name = def != null ? ToText(ReadMember(def, "Name"), pair.Key) : pair.Key;
					info.Power = def != null ? ToFloat(ReadMember(def, "Power"), 1f) : 1f;
					info.Trigger = pair.Value;
					result.Add(info);
				}
			}
			return result;
		}

		/// <summary>解析某原型/基础类型当前生效的僵尸法术抽取规则并格式化；无 Magic 时返回空规则。</summary>
		public static SpellRuleInfo DescribeRule(object theBoard, int theBaseZombieType, int theArchetypeId)
		{
			SpellRuleInfo info = new SpellRuleInfo();
			if (!IsAvailable) { info.Text = "MagicLib 未加载"; return info; }
			object rule = null;
			try { rule = InvokeStatic(RollType, "ResolveEffectiveRule", theBoard, theBaseZombieType, theArchetypeId, theArchetypeId); } catch { }
			if (rule == null) { info.Text = "（无规则）"; return info; }

			object enabledObj = ReadMember(rule, "Enabled");
			bool enabled = enabledObj == null || !(enabledObj is bool) || (bool)enabledObj;
			if (!enabled) { info.Text = "禁用抽取"; return info; }

			List<string> parts = new List<string>();
			object spellsObj = ReadMember(rule, "Spells");
			IEnumerable spells = spellsObj as IEnumerable;
			if (spells != null)
			{
				foreach (object entry in spells)
				{
					if (entry == null) continue;
					string id = ToText(ReadMember(entry, "SpellId"), "");
					if (string.IsNullOrEmpty(id)) continue;
					float entryWeight = ToFloat(ReadMember(entry, "Weight"), 1f);
					float effectiveWeight = entryWeight;
					try
					{
						object w = InvokeStatic(RollType, "GetEffectiveWeight", entry);
						if (w != null) effectiveWeight = ToFloat(w, entryWeight);
					}
					catch { }
					object def = GetSpellDefinition(id);
					string name = def != null ? ToText(ReadMember(def, "Name"), id) : id;
					float power = def != null ? ToFloat(ReadMember(def, "Power"), 1f) : 1f;
					parts.Add(name + "(" + id + ",P=" + power.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
						+ ",W=" + effectiveWeight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ")");
					if (!info.SpellIds.Contains(id)) info.SpellIds.Add(id);
					if (!info.SpellNames.Contains(name)) info.SpellNames.Add(name);
				}
			}
			if (parts.Count == 0) { info.Text = "空法术池（不抽法术）"; return info; }

			object probObj = ReadMember(rule, "Probabilities");
			float[] probs = probObj as float[];
			string probText = probs != null && probs.Length > 0 ? string.Join("/", Array.ConvertAll(probs, p => p.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))) : "?";
			int maxDraws = ToInt(ReadMember(rule, "MaxDraws"), 5);
			int interval = ToInt(ReadMember(rule, "CastIntervalTicks"), 180);
			info.Text = "[" + string.Join(", ", parts) + "] 概率=" + probText + " 最多抽=" + maxDraws + " 间隔=" + interval + "t";
			return info;
		}
	}
}
