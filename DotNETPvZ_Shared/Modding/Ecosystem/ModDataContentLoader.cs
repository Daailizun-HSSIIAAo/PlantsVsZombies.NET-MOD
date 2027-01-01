// ============================================================================
// 模组生态 A-03 / A-07 / A-08 / A-09 / A-10：宿主级 content.json 数据层
//
//   * 无入口 DLL 的 MOD 也可声明 content.json / assets；数据层把 JSON 转为宿主既有注册器调用
//     （ModContentRegistry / ModArtRegistry / ModParticleRegistry / ModSoundRegistry /
//      ModSeedPacketStyleRegistry / ModMapRegistry / ModLevelRegistry），不复制模拟逻辑。
//   * 覆盖语义：新 ID 必须属于自身命名空间（<modId>:<local> 或省略冒号时自动归属自身）；
//     写入其它命名空间已有 ID 视为覆盖已有定义（对象逐字段合并、null 删除字段、
//     数组/标量整体替换、后加载者胜），整 MOD 失败时完整回滚。
//   * 校验：字段白名单/类型/范围、跨表引用、资源与文本；错误给出 表名[ID].字段路径。
//   * 资源/文本/语言：resources 声明随包资源；text 按 声明的 locale 与加载顺序覆盖，
//     最后一个声明 locale 的启用 MOD 成为默认语言。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	/// <summary>数据层声明的随包资源条目。</summary>
	public sealed class ModDeclaredResource
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		public string FullId = string.Empty;
		public string Type = string.Empty;
		public string RelativePath = string.Empty;
	}

	/// <summary>数据层文本/语言覆盖注册表：同 key 按加载顺序后注册者胜；默认语言 = 最后声明 locale 的启用 MOD。</summary>
	public static class ModTextRegistry
	{
		private sealed class Entry
		{
			public string OwnerId;
			public string Locale;
			public string Key;
			public string Value;
			public long Sequence;
		}

		private static readonly object sLock = new object();
		private static readonly List<Entry> sEntries = new List<Entry>();
		private static readonly Dictionary<string, string> sModLocales = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<string> sLocaleOrder = new List<string>();
		private static long sNextSequence;
		private static string sDefaultLocale = "zh-CN";

		public static string DefaultLocale { get { lock (sLock) return sDefaultLocale; } }

		public static void SetDefaultLocale(string theLocale)
		{
			if (string.IsNullOrWhiteSpace(theLocale)) return;
			string loc = theLocale.Trim();
			if (!ModPackageValidator.IsValidLocale(loc)) return;
			lock (sLock)
			{
				sDefaultLocale = loc;
				sLocaleOrder.RemoveAll(l => string.Equals(l, loc, StringComparison.OrdinalIgnoreCase));
				sLocaleOrder.Add(loc);
			}
		}

		/// <summary>MOD 声明自己的 locale：后加载的启用 MOD 覆盖默认语言。</summary>
		public static void SetModLocale(string theOwnerId, string theLocale)
		{
			if (string.IsNullOrEmpty(theOwnerId) || string.IsNullOrWhiteSpace(theLocale)) return;
			string loc = theLocale.Trim();
			if (!ModPackageValidator.IsValidLocale(loc)) return;
			lock (sLock)
			{
				sModLocales[theOwnerId] = loc;
				SetDefaultLocale(loc);
			}
		}

		public static string GetModLocale(string theOwnerId)
		{
			lock (sLock) { string v; return sModLocales.TryGetValue(theOwnerId ?? string.Empty, out v) ? v : null; }
		}

		public static void Register(string theOwnerId, string theLocale, string theKey, string theValue)
		{
			if (string.IsNullOrEmpty(theKey) || theValue == null) return;
			string loc = string.IsNullOrWhiteSpace(theLocale) ? "und" : theLocale.Trim();
			lock (sLock)
			{
				Entry existing = sEntries.FirstOrDefault(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.Locale, loc, StringComparison.OrdinalIgnoreCase) && string.Equals(e.Key, theKey, StringComparison.Ordinal));
				if (existing != null) { existing.Value = theValue; existing.Sequence = ++sNextSequence; return; }
				sEntries.Add(new Entry { OwnerId = theOwnerId ?? "unknown", Locale = loc, Key = theKey, Value = theValue, Sequence = ++sNextSequence });
			}
		}

		public static void UnregisterOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return;
			lock (sLock)
			{
				sEntries.RemoveAll(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				string removedLocale;
				if (sModLocales.TryGetValue(theOwnerId, out removedLocale))
				{
					sModLocales.Remove(theOwnerId);
					// 若卸载的是最后一个声明该 locale 的启用 MOD，则回退到其它仍在的 locale（默认 zh-CN）。
					bool stillUsed = sModLocales.Values.Any(l => string.Equals(l, removedLocale, StringComparison.OrdinalIgnoreCase));
					if (!stillUsed) sLocaleOrder.RemoveAll(l => string.Equals(l, removedLocale, StringComparison.OrdinalIgnoreCase));
					sDefaultLocale = sLocaleOrder.Count > 0 ? sLocaleOrder[sLocaleOrder.Count - 1] : "zh-CN";
				}
			}
		}

		/// <summary>解析文本：显式 locale → 默认 locale → 任意语言最近注册值。</summary>
		public static bool TryResolve(string theKey, out string theValue, string theLocale = null)
		{
			theValue = null;
			if (string.IsNullOrEmpty(theKey)) return false;
			lock (sLock)
			{
				string loc = string.IsNullOrWhiteSpace(theLocale) ? sDefaultLocale : theLocale.Trim();
				Entry best = null;
				foreach (Entry e in sEntries)
				{
					if (!string.Equals(e.Key, theKey, StringComparison.Ordinal)) continue;
					if (string.Equals(e.Locale, loc, StringComparison.OrdinalIgnoreCase)) { if (best == null || e.Sequence > best.Sequence) best = e; }
				}
				if (best == null)
				{
					foreach (Entry e in sEntries)
					{
						if (!string.Equals(e.Key, theKey, StringComparison.Ordinal)) continue;
						if (best == null || e.Sequence > best.Sequence) best = e;
					}
				}
				if (best == null) return false;
				theValue = best.Value;
				return true;
			}
		}

		public static string Resolve(string theKey, string theLocale = null)
		{
			string v;
			return TryResolve(theKey, out v, theLocale) ? v : null;
		}

		public static int Count { get { lock (sLock) return sEntries.Count; } }

		internal static void ResetForSelfTest()
		{
			lock (sLock) { sEntries.Clear(); sModLocales.Clear(); sLocaleOrder.Clear(); sDefaultLocale = "zh-CN"; }
		}
	}

	public static class ModDataContentLoader
	{
		private static readonly object sLock = new object();
		// key = table + "|" + fullId（小写比较）
		private static readonly Dictionary<string, JObject> sDataDefinitions = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
		private static readonly HashSet<string> sCSharpBacked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, JObject> sPresentation = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, ModDeclaredResource> sResources = new Dictionary<string, ModDeclaredResource>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, AppliedRecord> sAppliedByMod = new Dictionary<string, AppliedRecord>(StringComparer.OrdinalIgnoreCase);

		private sealed class AppliedRecord
		{
			public string ModId;
			public string ContentRelPath;
			public List<Action> Undo = new List<Action>();
			public List<string> DefinitionKeys = new List<string>();
			public List<string> PresentationKeys = new List<string>();
			public List<string> ResourceKeys = new List<string>();
			public bool HadLocale;
		}

		public static readonly string[] Tables = new string[] { "projectiles", "art", "sounds", "particles", "plants", "zombies", "seeds", "maps", "levels" };
		private static readonly string[] FieldOrder = new string[] { "projectiles", "art", "sounds", "particles", "plants", "zombies", "seeds", "maps", "levels" };

		private static string Key(string theTable, string theFullId) { return theTable + "|" + (theFullId ?? string.Empty); }
		private static string NormId(string theId) { return (theId ?? string.Empty).Trim().ToLowerInvariant(); }

		// ---------------- 供外部查询 ----------------

		public static bool TryGetMergedDefinition(string theTable, string theFullId, out JObject theDefinition)
		{
			lock (sLock)
			{
				JObject v;
				if (sDataDefinitions.TryGetValue(Key(theTable, theFullId), out v)) { theDefinition = (JObject)v.DeepClone(); return true; }
				theDefinition = null;
				return false;
			}
		}

		public static bool TryGetPresentationOverride(string theFullId, out JObject theOverride)
		{
			lock (sLock)
			{
				JObject v;
				if (sPresentation.TryGetValue(theFullId, out v)) { theOverride = (JObject)v.DeepClone(); return true; }
				theOverride = null;
				return false;
			}
		}

		public static ModDeclaredResource[] GetDeclaredResources()
		{
			lock (sLock) return sResources.Values.OrderBy(r => r.FullId, StringComparer.OrdinalIgnoreCase).ToArray();
		}

		public static bool TryGetDeclaredResource(string theFullId, out ModDeclaredResource theResource)
		{
			lock (sLock)
			{
				ModDeclaredResource v;
				if (sResources.TryGetValue(theFullId ?? string.Empty, out v)) { theResource = v; return true; }
				theResource = null;
				return false;
			}
		}

		public static string GetContentSourceKind(string theModId)
		{
			lock (sLock)
			{
				AppliedRecord r;
				if (sAppliedByMod.TryGetValue(theModId ?? string.Empty, out r) && r != null) return r.ContentRelPath;
				return null;
			}
		}

		public static int AppliedModCount { get { lock (sLock) return sAppliedByMod.Count; } }

		internal static void ResetForSelfTest()
		{
			lock (sLock)
			{
				sDataDefinitions.Clear(); sCSharpBacked.Clear(); sPresentation.Clear(); sResources.Clear(); sAppliedByMod.Clear();
			}
			ModTextRegistry.ResetForSelfTest();
		}

		// ---------------- 文档解析与规范化 ----------------

		private sealed class DocModel
		{
			public JObject Root;
			public string ModId;
			public string Locale;
			public readonly Dictionary<string, List<JObject>> TableEntries = new Dictionary<string, List<JObject>>(StringComparer.OrdinalIgnoreCase);
			public JArray ResourceEntries = new JArray();
			public JObject TextByLocale;
			public JObject Views;
			public JObject PresentationDefaults;
			public readonly List<string> Errors = new List<string>();
			public DocModel() { foreach (string t in Tables) this.TableEntries[t] = new List<JObject>(); }
		}

		private static readonly string[] RootKnown = new string[] { "schemaVersion", "namespace", "locale", "gameplay", "presentation", "resources", "text", "plants", "zombies", "projectiles", "maps", "levels", "art", "particles", "sounds", "seeds", "views", "animations" };
		private static readonly string[] GameplayKnown = new string[] { "plants", "zombies", "projectiles", "maps", "levels", "seeds" };
		private static readonly string[] PresentationKnown = new string[] { "art", "particles", "sounds", "views", "animations", "defaults" };

		private static bool ParseDocument(string theJson, string theModId, bool theDryRun, DocModel theModel, List<string> theErrors)
		{
			if (string.IsNullOrWhiteSpace(theJson)) { theErrors.Add("content 为空"); return false; }
			if (Encoding.UTF8.GetByteCount(theJson) > 4 * 1024 * 1024) { theErrors.Add("content 超过 4MB 上限"); return false; }
			JObject root;
			try { root = JObject.Parse(theJson, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore }); }
			catch (Exception ex) { theErrors.Add("JSON 解析失败: " + ex.Message); return false; }
			string depthErr;
			if (!ModManifestSchema.CheckJsonDepth(root, ModManifestSchema.MaxJsonDepth, out depthErr)) { theErrors.Add(depthErr); return false; }
			theModel.Root = root; theModel.ModId = theModId;
			foreach (JProperty p in root.Properties())
			{
				if (Array.IndexOf(RootKnown, p.Name) < 0 && !p.Name.StartsWith("_", StringComparison.Ordinal))
					theErrors.Add("未知顶层字段: " + p.Name);
			}
			JToken schema = root["schemaVersion"];
			if (schema != null)
			{
				int sv;
				if (schema.Type != JTokenType.Integer || !int.TryParse(schema.ToString(), out sv) || sv != ModManifestSchema.ContentJsonSchemaVersion)
					theErrors.Add("不支持的 schemaVersion: " + schema + "（支持 " + ModManifestSchema.ContentJsonSchemaVersion + "）");
			}
			JToken ns = root["namespace"];
			if (ns != null && ns.Type != JTokenType.Null)
			{
				if (ns.Type != JTokenType.String || !string.Equals(((string)ns).Trim(), theModId, StringComparison.OrdinalIgnoreCase))
					theErrors.Add("namespace 必须与 MOD id 一致（" + theModId + "），不能声明其它命名空间: " + ns);
			}
			JToken locale = root["locale"];
			if (locale != null && locale.Type != JTokenType.Null)
			{
				if (locale.Type != JTokenType.String || !ModPackageValidator.IsValidLocale(((string)locale).Trim()))
					theErrors.Add("locale 格式非法: " + locale);
				else theModel.Locale = ((string)locale).Trim();
			}

			// 收集 gameplay / presentation 子对象
			JObject gameplay = root["gameplay"] as JObject;
			if (root["gameplay"] != null && gameplay == null) theErrors.Add("gameplay 必须是对象");
			if (gameplay != null)
			{
				foreach (JProperty p in gameplay.Properties())
				{
					if (Array.IndexOf(GameplayKnown, p.Name) < 0 && !p.Name.StartsWith("_", StringComparison.Ordinal)) theErrors.Add("gameplay 未知字段: " + p.Name);
				}
			}
			JObject presentation = root["presentation"] as JObject;
			if (root["presentation"] != null && presentation == null) theErrors.Add("presentation 必须是对象");
			if (presentation != null)
			{
				foreach (JProperty p in presentation.Properties())
				{
					if (Array.IndexOf(PresentationKnown, p.Name) < 0 && !p.Name.StartsWith("_", StringComparison.Ordinal)) theErrors.Add("presentation 未知字段: " + p.Name);
				}
				theModel.Views = presentation["views"] as JObject;
				if (presentation["views"] != null && theModel.Views == null) theErrors.Add("presentation.views 必须是对象");
				theModel.PresentationDefaults = presentation["defaults"] as JObject;
				if (presentation["defaults"] != null && theModel.PresentationDefaults == null) theErrors.Add("presentation.defaults 必须是对象");
			}

			foreach (string table in Tables)
			{
				CollectTable(root[table], "gameplay", table, theModel, theErrors);
				if (gameplay != null) CollectTable(gameplay[table], "gameplay", table, theModel, theErrors);
				if (presentation != null && (table == "art" || table == "particles" || table == "sounds")) CollectTable(presentation[table], "presentation", table, theModel, theErrors);
			}
			if (root["views"] != null || presentation == null) { /* 顶层 views 兼容 */ }
			if (theModel.Views == null && root["views"] is JObject topViews) theModel.Views = topViews;

			// resources
			JToken res = root["resources"];
			if (res != null && res.Type != JTokenType.Null)
			{
				if (res is JArray resArr)
				{
					for (int i = 0; i < resArr.Count; i++)
					{
						JObject ro = resArr[i] as JObject;
						if (ro == null) { theErrors.Add("resources[" + i + "] 必须是对象"); continue; }
						theModel.ResourceEntries.Add(ro);
					}
				}
				else if (res is JObject resObj)
				{
					foreach (JProperty p in resObj.Properties())
					{
						JObject ro = p.Value as JObject;
						if (ro == null) { theErrors.Add("resources." + p.Name + " 必须是对象"); continue; }
						JObject copy = (JObject)ro.DeepClone();
						if (copy["id"] == null) copy["id"] = p.Name;
						theModel.ResourceEntries.Add(copy);
					}
				}
				else theErrors.Add("resources 必须是数组或对象");
			}

			// text
			JToken text = root["text"];
			if (text != null && text.Type != JTokenType.Null)
			{
				JObject to = text as JObject;
				if (to == null) theErrors.Add("text 必须是对象（locale → 键值表）");
				else
				{
					bool looksLikeLocaleMap = to.Properties().Any(p => p.Value is JObject);
					if (looksLikeLocaleMap) theModel.TextByLocale = to;
					else
					{
						JObject wrapped = new JObject();
						wrapped[theModel.Locale ?? "und"] = (JObject)to.DeepClone();
						theModel.TextByLocale = wrapped;
					}
				}
			}
			return theErrors.Count == 0;
		}

		private static void CollectTable(JToken theToken, string theSection, string theTable, DocModel theModel, List<string> theErrors)
		{
			if (theToken == null || theToken.Type == JTokenType.Null) return;
			string path = theSection + "." + theTable;
			if (theToken is JArray arr)
			{
				for (int i = 0; i < arr.Count; i++)
				{
					JObject e = arr[i] as JObject;
					if (e == null) { theErrors.Add(path + "[" + i + "] 必须是对象"); continue; }
					if (e["id"] == null || e["id"].Type != JTokenType.String || string.IsNullOrWhiteSpace((string)e["id"])) { theErrors.Add(path + "[" + i + "].id 必填且必须是字符串"); continue; }
					theModel.TableEntries[theTable].Add((JObject)e.DeepClone());
				}
			}
			else if (theToken is JObject obj)
			{
				foreach (JProperty p in obj.Properties())
				{
					JObject e = p.Value as JObject;
					if (e == null) { theErrors.Add(path + "." + p.Name + " 必须是对象"); continue; }
					JObject copy = (JObject)e.DeepClone();
					if (copy["id"] == null) copy["id"] = p.Name;
					theModel.TableEntries[theTable].Add(copy);
				}
			}
			else theErrors.Add(path + " 必须是数组或对象");
		}

		// ---------------- 字段读取校验辅助 ----------------

		private sealed class Reader
		{
			private readonly JObject mObj;
			private readonly string mPath;
			private readonly List<string> mErrors;
			public Reader(JObject theObj, string thePath, List<string> theErrors) { this.mObj = theObj; this.mPath = thePath; this.mErrors = theErrors; }
			public JObject Obj { get { return this.mObj; } }
			public string Path { get { return this.mPath; } }
			public bool Has(string key) { JToken t = this.mObj[key]; return t != null && t.Type != JTokenType.Null; }
			public JToken Raw(string key) { return this.mObj[key]; }
			public void Unknown(IEnumerable<string> allowed)
			{
				foreach (JProperty p in this.mObj.Properties())
				{
					if (p.Name == "id" || p.Name.StartsWith("_", StringComparison.Ordinal)) continue;
					if (!allowed.Contains(p.Name, StringComparer.Ordinal)) this.mErrors.Add(this.mPath + "." + p.Name + ": 未知字段");
				}
			}
			public string Str(string key, string def, bool required = false, bool allowEmpty = true)
			{
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null) { if (required) this.mErrors.Add(this.mPath + "." + key + " 必填"); return def; }
				if (t.Type != JTokenType.String) { this.mErrors.Add(this.mPath + "." + key + " 必须是字符串"); return def; }
				string s = ((string)t).Trim();
				if (!allowEmpty && s.Length == 0) { this.mErrors.Add(this.mPath + "." + key + " 不能为空"); return def; }
				if (required && s.Length == 0) { this.mErrors.Add(this.mPath + "." + key + " 必填"); return def; }
				return s;
			}
			public int Int(string key, int def, int min, int max, bool required = false, bool allowNull = false)
			{
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null)
				{
					if (t != null && t.Type == JTokenType.Null && !allowNull) this.mErrors.Add(this.mPath + "." + key + " 不能为 null");
					else if (required) this.mErrors.Add(this.mPath + "." + key + " 必填");
					return def;
				}
				double n;
				if (t.Type != JTokenType.Integer && !(t.Type == JTokenType.Float && double.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n)))
				{ this.mErrors.Add(this.mPath + "." + key + " 必须为整数"); return def; }
				double d = t.Type == JTokenType.Integer ? (double)(long)t : double.Parse(t.ToString(), CultureInfo.InvariantCulture);
				if (d != Math.Truncate(d) || d < int.MinValue || d > int.MaxValue) { this.mErrors.Add(this.mPath + "." + key + " 必须为 32 位整数"); return def; }
				int v = (int)d;
				if (v < min || v > max) { this.mErrors.Add(this.mPath + "." + key + " 超出范围 " + min + ".." + max + "（" + v + "）"); return def; }
				return v;
			}
			public float Float(string key, float def, float min, float max, float fallbackOut = 0f)
			{
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null) return def;
				double n;
				if (t.Type != JTokenType.Float && t.Type != JTokenType.Integer) { this.mErrors.Add(this.mPath + "." + key + " 必须为数字"); return def; }
				if (!double.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) || double.IsNaN(n) || double.IsInfinity(n)) { this.mErrors.Add(this.mPath + "." + key + " 必须为有限数字"); return def; }
				if (n < min || n > max) { this.mErrors.Add(this.mPath + "." + key + " 超出范围 " + min + ".." + max + "（" + n + "）"); return def; }
				return (float)n;
			}
			public bool Bool(string key, bool def)
			{
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null) return def;
				if (t.Type != JTokenType.Boolean) { this.mErrors.Add(this.mPath + "." + key + " 必须是布尔值"); return def; }
				return (bool)t;
			}
			public bool Tint(string key, out int r, out int g, out int b, int alphaOut = 0)
			{
				r = g = b = 255;
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null) return false;
				if (!(t is JArray arr) || (arr.Count != 3 && arr.Count != 4))
				{
					this.mErrors.Add(this.mPath + "." + key + " 必须为 [r,g,b] 或 [r,g,b,a] 整数数组");
					return false;
				}
				int[] v = new int[arr.Count];
				for (int i = 0; i < arr.Count; i++)
				{
					if (arr[i].Type != JTokenType.Integer) { this.mErrors.Add(this.mPath + "." + key + "[" + i + "] 必须为 0..255 整数"); return false; }
					int iv = (int)arr[i];
					if (iv < 0 || iv > 255) { this.mErrors.Add(this.mPath + "." + key + "[" + i + "] 必须为 0..255 整数"); return false; }
					v[i] = iv;
				}
				r = v[0]; g = v[1]; b = v[2];
				return true;
			}
			public JObject Sub(string key, bool required = false)
			{
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null) { if (required) this.mErrors.Add(this.mPath + "." + key + " 必填"); return null; }
				JObject o = t as JObject;
				if (o == null) { this.mErrors.Add(this.mPath + "." + key + " 必须是对象"); return null; }
				return o;
			}
			public JArray Arr(string key, bool required = false)
			{
				JToken t = this.mObj[key];
				if (t == null || t.Type == JTokenType.Null) { if (required) this.mErrors.Add(this.mPath + "." + key + " 必填"); return null; }
				JArray a = t as JArray;
				if (a == null) { this.mErrors.Add(this.mPath + "." + key + " 必须是数组"); return null; }
				return a;
			}
		}

		private static string CanonicalizeId(string theModId, string theRawId, out string theNamespace, out string theLocal, List<string> theErrors, string thePath)
		{
			theNamespace = null; theLocal = null;
			string raw = (theRawId ?? string.Empty).Trim();
			if (raw.Length == 0 || raw.Length > 96) { theErrors.Add(thePath + ".id 非法/过长"); return null; }
			int colon = raw.IndexOf(':');
			if (colon >= 0)
			{
				if (colon == 0 || colon == raw.Length - 1 || raw.IndexOf(':', colon + 1) >= 0) { theErrors.Add(thePath + ".id 命名空间格式非法: " + raw); return null; }
				theNamespace = raw.Substring(0, colon).Trim();
				theLocal = raw.Substring(colon + 1).Trim();
			}
			else
			{
				theNamespace = theModId;
				theLocal = raw;
			}
			if (theNamespace.Length == 0 || theLocal.Length == 0) { theErrors.Add(thePath + ".id 非法: " + raw); return null; }
			foreach (char c in theLocal) if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-')) { theErrors.Add(thePath + ".id 含非法字符: " + raw); return null; }
			foreach (char c in theNamespace) if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-')) { theErrors.Add(thePath + ".id 命名空间含非法字符: " + raw); return null; }
			return NormId(theNamespace + ":" + theLocal);
		}

		private static string ResolveRef(string theModId, string theRaw)
		{
			if (string.IsNullOrWhiteSpace(theRaw)) return null;
			string raw = theRaw.Trim();
			if (raw.IndexOf(':') >= 0) return NormId(raw);
			return NormId(theModId + ":" + raw);
		}

		// 表字段白名单
		private static readonly string[] ProjectileFields = new string[] { "name", "visual", "visualArtId", "visualFrameCount", "visualFrameTicks", "damage", "fromZombie", "chill", "tint", "splashRadius", "splashDamage", "pierceCount", "lifetimeTicks", "statusEffectId", "statusDurationTicks", "plantChillTicks", "plantButterTicks", "plantChillSpeedMultiplier", "lobbed", "lobFlightTicks", "lobRiseSpeed", "lobGravity", "lobLandingHeight", "lobTargetOffsetX", "lobTargetOffsetY", "lobFallbackDistance", "initialRotationDegrees", "spinDegreesPerTick", "ignoreZombieRow" };
		private static readonly string[] PlantFields = new string[] { "name", "visual", "cost", "maxHealth", "refreshTime", "alwaysAvailable", "sun", "shoots" };
		private static readonly string[] ZombieFields = new string[] { "name", "base", "elitePoints", "zombiePoints", "zombieWeight", "healthScale", "speedScale", "bonusHealth", "tint", "tintA", "description", "throws", "damageCap", "logicUpdateMultiplier", "almanac" };
		private static readonly string[] ArtFields = new string[] { "name", "path", "frameWidth", "frameHeight", "frameCount", "premultiplyAlpha" };
		private static readonly string[] SoundFields = new string[] { "name", "path", "defaultVolume" };
		private static readonly string[] ParticleFields = new string[] { "name", "emitters" };
		private static readonly string[] SeedFields = new string[] { "name", "artId", "frameIndex", "seedTypes", "formIndex", "formIndices", "priority" };
		private static readonly string[] MapFields = new string[] { "name", "columns", "rows", "rowHeight", "entityScale", "backdrop", "cells", "backgroundArtId", "backgroundFrameIndex", "isSandbox" };
		private static readonly string[] LevelFields = new string[] { "name", "category", "templateGameMode", "description", "adventureTemplateLevel", "rewardPlantSeedType", "allowedEliteIds", "zombiePointsMultiplier", "elitePointsMultiplier", "suppressZombieWaves", "forceFrontLawn", "skipSeedSelection", "blankTemplate" };
		private static readonly string[] ViewFields = new string[] { "scale", "offsetX", "offsetY", "rotation", "tint", "alpha", "animation", "layer" };
		private static readonly string[] DefaultsFields = new string[] { "projectileScale", "plantScale", "zombieScale" };
		private static readonly string[] ResourceFields = new string[] { "id", "path", "type" };

		private static readonly string[] CSharpPlantFields = new string[] { "name", "visual", "cost", "maxHealth", "refreshTime", "alwaysAvailable" };
		private static readonly string[] CSharpProjectileFields = new string[] { "name", "visual", "damage", "fromZombie", "chill", "tint", "splashRadius", "splashDamage", "pierceCount", "lifetimeTicks", "plantChillTicks", "plantButterTicks", "ignoreZombieRow" };
		private static readonly string[] CSharpZombieFields = new string[] { "name", "elitePoints", "zombiePoints", "zombieWeight", "healthScale", "speedScale", "bonusHealth", "tint", "tintA", "description", "logicUpdateMultiplier" };

		// ---------------- 计划模型 ----------------

		private sealed class PlannedItem
		{
			public string Table;
			public string FullId;
			public string Namespace;
			public string LocalId;
			public JObject Effective;       // 合并后完整定义
			public bool IsOverride;
			public bool CSharpBacked;       // 覆盖的是 C# 注册的定义
			public JObject BaseSnapshot;    // 数据定义：覆盖前定义；C# 定义：覆盖前标量快照
		}

		private sealed class Plan
		{
			public readonly List<PlannedItem> Items = new List<PlannedItem>();
			public readonly List<ModDeclaredResource> Resources = new List<ModDeclaredResource>();
			public readonly List<KeyValuePair<string, JObject>> PresentationViews = new List<KeyValuePair<string, JObject>>();
			public JObject PresentationDefaults;
			public readonly List<Tuple<string, string, string>> Texts = new List<Tuple<string, string, string>>(); // locale,key,value
			public string Locale;
		}

		// ---------------- 校验（试运行/加载共用） ----------------

		/// <summary>供打包校验器调用：只做解析/字段/引用校验（不写全局注册表）。packageFiles 非空时按其检查文件存在。</summary>
		public static List<string> ValidateDocumentJson(string theJson, string theModId, IDictionary<string, byte[]> thePackageFiles)
		{
			List<string> errors = new List<string>();
			lock (sLock)
			{
				DocModel model = new DocModel();
				if (!ParseDocument(theJson, theModId, true, model, errors)) return errors;
				BuildPlan(model, theModId, null, thePackageFiles, errors, true);
			}
			return errors;
		}

		/// <summary>整 MOD 加载入口：解析并应用 content.json。失败时完整回滚。</summary>
		internal static bool ApplyForMod(ModInfo theMod, string theModDir, Action<string> theLog)
		{
			if (theMod == null || string.IsNullOrEmpty(theMod.Id)) return true;
			string contentRel = theMod.ContentFile;
			string contentPath = null;
			if (!string.IsNullOrEmpty(contentRel))
			{
				if (!ModPackageValidator.IsSafeRelativePath(contentRel))
				{
					Log(theLog, "[错误] MOD " + theMod.Id + " content 路径非法: " + contentRel);
					return false;
				}
				contentPath = Path.Combine(theModDir, contentRel.Replace('/', Path.DirectorySeparatorChar));
				if (!File.Exists(contentPath))
				{
					Log(theLog, "[错误] MOD " + theMod.Id + " 声明的 content 文件不存在: " + contentRel);
					return false;
				}
			}
			else
			{
				string defaultPath = Path.Combine(theModDir, ModManifestSchema.DefaultContentFile);
				if (!File.Exists(defaultPath)) return true; // 没有 content.json 的普通代码 MOD
				contentRel = ModManifestSchema.DefaultContentFile;
				contentPath = defaultPath;
			}
			string json;
			try { json = File.ReadAllText(contentPath, Encoding.UTF8); }
			catch (Exception ex) { Log(theLog, "[错误] MOD " + theMod.Id + " 读取 content 失败: " + ex.Message); return false; }

			lock (sLock)
			{
				List<string> errors = new List<string>();
				DocModel model = new DocModel();
				if (!ParseDocument(json, theMod.Id, false, model, errors))
				{
					foreach (string e in errors) Log(theLog, "[content/" + theMod.Id + "] " + e);
					return false;
				}
				Plan plan = BuildPlan(model, theMod.Id, theModDir, null, errors, false);
				if (errors.Count > 0)
				{
					foreach (string e in errors) Log(theLog, "[content/" + theMod.Id + "][错误] " + e);
					return false;
				}
				AppliedRecord record = new AppliedRecord { ModId = theMod.Id, ContentRelPath = contentRel };
				try
				{
					// 在目标命名空间上下文中注册（供只按 ModContext 取 Owner 的注册表使用）
					foreach (PlannedItem item in plan.Items)
					{
						using (ModContext.Activate(new ModOwner(item.Namespace, item.Namespace, null)))
						{
							RegisterItem(item, theModDir, record);
						}
					}
					// 文本与 locale
					if (!string.IsNullOrEmpty(plan.Locale))
					{
						record.HadLocale = true;
						ModTextRegistry.SetModLocale(theMod.Id, plan.Locale);
					}
					// 文本注册与回滚
					foreach (Tuple<string, string, string> t in plan.Texts)
					{
						string locale = t.Item1, key = t.Item2, value = t.Item3;
						ModTextRegistry.Register(theMod.Id, locale, key, value);
					}
					if (plan.Texts.Count > 0) record.Undo.Add(delegate { ModTextRegistry.UnregisterOwner(theMod.Id); });
					// 资源声明
					foreach (ModDeclaredResource res in plan.Resources)
					{
						sResources[res.FullId] = res;
						record.ResourceKeys.Add(res.FullId);
					}
					// 表现覆盖
					foreach (KeyValuePair<string, JObject> view in plan.PresentationViews)
					{
						JObject existing;
						if (sPresentation.TryGetValue(view.Key, out existing))
						{
							JObject prev = (JObject)existing.DeepClone();
							record.Undo.Add(delegate { sPresentation[view.Key] = prev; });
							sPresentation[view.Key] = MergePatch(existing, view.Value) as JObject ?? (JObject)view.Value.DeepClone();
						}
						else
						{
							string k = view.Key;
							record.Undo.Add(delegate { sPresentation.Remove(k); });
							sPresentation[k] = (JObject)view.Value.DeepClone();
						}
						record.PresentationKeys.Add(view.Key);
					}
					if (plan.PresentationDefaults != null && plan.PresentationDefaults.HasValues)
					{
						PresentationDefaults = (JObject)plan.PresentationDefaults.DeepClone();
					}
					sAppliedByMod[theMod.Id] = record;
					Log(theLog, "[content/" + theMod.Id + "] 已应用: " + plan.Items.Count + " 项定义, " + plan.Resources.Count + " 项资源, " + plan.Texts.Count + " 条文本");
					return true;
				}
				catch (Exception ex)
				{
					Log(theLog, "[content/" + theMod.Id + "][错误] 应用失败并回滚: " + ex.Message);
					RollbackRecord(record);
					return false;
				}
			}
		}

		/// <summary>最近一次成功应用的 presentation.defaults（供视图层/查询使用）。</summary>
		public static JObject PresentationDefaults { get; private set; }

		private static void RollbackRecord(AppliedRecord theRecord)
		{
			if (theRecord == null) return;
			for (int i = theRecord.Undo.Count - 1; i >= 0; i--)
			{
				try { theRecord.Undo[i](); } catch { }
			}
			foreach (string key in theRecord.ResourceKeys) sResources.Remove(key);
			foreach (string key in theRecord.PresentationKeys) sPresentation.Remove(key);
			theRecord.Undo.Clear();
		}

		/// <summary>MOD 卸载/热重载清理：撤销该 MOD 的全部数据定义、资源、文本与语言。</summary>
		internal static void UnloadForMod(string theModId)
		{
			if (string.IsNullOrEmpty(theModId)) return;
			lock (sLock)
			{
				AppliedRecord record;
				if (sAppliedByMod.TryGetValue(theModId, out record))
				{
					RollbackRecord(record);
					sAppliedByMod.Remove(theModId);
				}
				ModTextRegistry.UnregisterOwner(theModId);
				// 清理归属于该 MOD 的残留（防御）
				foreach (string k in sResources.Where(kv => string.Equals(kv.Value.OwnerId, theModId, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToArray()) sResources.Remove(k);
			}
		}

		private static void Log(Action<string> theLog, string theMsg)
		{
			if (theLog != null) theLog(theMsg);
			try { ModDiagnostics.Log("content", theMsg); } catch { }
		}

		private static Plan BuildPlan(DocModel theModel, string theModId, string theModDir, IDictionary<string, byte[]> thePackageFiles, List<string> theErrors, bool theDryRun)
		{
			Plan plan = new Plan();
			plan.Locale = theModel.Locale;
			// 1) 规划每个表的条目（先做字段与结构校验），并记录本包声明的完整 Id 集合
			Dictionary<string, HashSet<string>> declared = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
			foreach (string t in Tables) declared[t] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			List<PlannedItem> all = new List<PlannedItem>();
			foreach (string table in FieldOrder)
			{
				HashSet<string> seenThisDoc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				int idx = 0;
				foreach (JObject raw in theModel.TableEntries[table])
				{
					string rawId = raw["id"] != null ? (string)raw["id"] : null;
					string path = table + "[" + (rawId ?? ("#" + idx)) + "]";
					idx++;
					if (!ModPackageValidator.IsSafeRelativePath("x")) { }
					string ns, local;
					string fullId = CanonicalizeId(theModId, rawId, out ns, out local, theErrors, path);
					if (fullId == null) continue;
					if (!seenThisDoc.Add(fullId)) { theErrors.Add(path + ": 本文件内 ID 重复: " + fullId); continue; }

					bool isNew = string.Equals(ns, theModId, StringComparison.OrdinalIgnoreCase);
					JObject effective;
					JObject baseSnapshot = null;
					bool csharpBacked = false;
					if (isNew)
					{
						effective = (JObject)raw.DeepClone();
						effective["id"] = local;
					}
					else
					{
						string key = Key(table, fullId);
						JObject existingData;
						if (sDataDefinitions.TryGetValue(key, out existingData))
						{
							baseSnapshot = (JObject)existingData.DeepClone();
							csharpBacked = sCSharpBacked.Contains(key);
							if (csharpBacked)
							{
								string unsupportedPrev = CheckCSharpOverrideFields(table, raw);
								if (unsupportedPrev != null) { theErrors.Add(path + ": 覆盖 C# 注册的 " + table + " 定义时不支持修改字段 " + unsupportedPrev + "（请改用数据定义声明）"); continue; }
							}
							effective = MergePatch(existingData, raw) as JObject;
							if (effective == null) { theErrors.Add(path + ": 覆盖合并结果不是对象"); continue; }
							effective["id"] = local;
							// 覆盖其它命名空间时不允许修改 id
						}
						else
						{
							JObject snapshot = SnapshotCSharpDefinition(table, fullId);
							if (snapshot == null)
							{
								theErrors.Add(path + ": 覆盖目标不存在（既非已有数据定义，也非已注册的 " + table + " 定义）: " + fullId);
								continue;
							}
							baseSnapshot = snapshot;
							csharpBacked = true;
							// 检查 patch 是否含 C# 定义不支持的字段
							string unsupported = CheckCSharpOverrideFields(table, raw);
							if (unsupported != null) { theErrors.Add(path + ": 覆盖 C# 注册的 " + table + " 定义时不支持修改字段 " + unsupported + "（请改用数据定义声明）"); continue; }
							effective = MergePatch(snapshot, raw) as JObject;
							if (effective == null) { theErrors.Add(path + ": 覆盖合并结果不是对象"); continue; }
							effective["id"] = local;
						}
					}
					// 字段校验（完整 effective）
					List<string> entryErrors = new List<string>();
					ValidateEntryFields(table, effective, path, entryErrors, isNew || !csharpBacked);
					if (entryErrors.Count > 0)
					{
						theErrors.AddRange(entryErrors);
						continue;
					}
					PlannedItem item = new PlannedItem { Table = table, FullId = fullId, Namespace = ns, LocalId = local, Effective = effective, IsOverride = !isNew, CSharpBacked = csharpBacked, BaseSnapshot = baseSnapshot };
					all.Add(item);
					if (isNew) declared[table].Add(fullId);
				}
			}
			if (theErrors.Count > 0) return plan;

			// 2) 跨表引用校验（使用本包声明集合 + 当前活跃注册表）
			foreach (PlannedItem item in all)
			{
				try
				{
					ValidateReferences(item.Table, item.Effective, item.FullId, theModId, theModDir, declared, thePackageFiles, theErrors);
				}
				catch (Exception ex) { theErrors.Add(item.Table + "[" + item.FullId + "]: 引用校验异常: " + ex.Message); }
			}

			// 3) resources 校验
			HashSet<string> seenRes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (JObject ro in theModel.ResourceEntries)
			{
				Reader r = new Reader(ro, "resources[" + (ro["id"] != null ? (string)ro["id"] : "?") + "]", theErrors);
				r.Unknown(ResourceFields);
				string id = r.Str("id", null, true, false);
				string path = r.Str("path", null, true, false);
				string type = r.Str("type", null, true, false);
				if (id == null || path == null || type == null) continue;
				string fullId = id.IndexOf(':') >= 0 ? NormId(id) : NormId(theModId + ":" + id);
				if (fullId.StartsWith(theModId.ToLowerInvariant() + ":") == false) { theErrors.Add(r.Path + ".id 必须属于本 MOD 命名空间: " + id); continue; }
				if (!seenRes.Add(fullId)) { theErrors.Add(r.Path + ".id 重复: " + fullId); continue; }
				if (!ModPackageValidator.IsSafeRelativePath(path)) { theErrors.Add(r.Path + ".path 必须是包内安全相对路径: " + path); continue; }
				string typeLower = type.ToLowerInvariant();
				string ext = Path.GetExtension(path).ToLowerInvariant();
				string[] allowedExt = typeLower == "image" ? new[] { ".png", ".jpg", ".jpeg" } : typeLower == "font" ? new[] { ".xnb", ".ttf", ".otf" } : typeLower == "reanim" ? new[] { ".json", ".xnb", ".reanim", ".reanim.compiled" } : (typeLower == "sound" || typeLower == "music") ? new[] { ".wav", ".mp3", ".wma" } : typeLower == "text" ? new[] { ".txt", ".json" } : new string[0];
				if (allowedExt.Length == 0) { theErrors.Add(r.Path + ".type 不支持: " + type + "（白名单: image, font, reanim, sound, music, text）"); continue; }
				if (Array.IndexOf(allowedExt, ext) < 0) { theErrors.Add(r.Path + ".path 扩展名 " + ext + " 与 type=" + typeLower + " 不匹配"); continue; }
				bool fileExists;
				if (thePackageFiles != null) fileExists = thePackageFiles.Keys.Any(k => string.Equals(k.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
				else
				{
					string rootFull = Path.GetFullPath(theModDir ?? ".").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
					string full = Path.GetFullPath(Path.Combine(theModDir ?? ".", path.Replace('/', Path.DirectorySeparatorChar)));
					fileExists = full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && File.Exists(full);
				}
				if (!fileExists) { theErrors.Add(r.Path + ".path 引用的随包文件不存在: " + path); continue; }
				plan.Resources.Add(new ModDeclaredResource { OwnerId = theModId, Id = id.IndexOf(':') >= 0 ? id.Substring(id.IndexOf(':') + 1) : id, FullId = fullId, Type = typeLower, RelativePath = path });
			}

			// 4) 表现覆盖校验
			if (theModel.PresentationDefaults != null)
			{
				Reader dr = new Reader(theModel.PresentationDefaults, "presentation.defaults", theErrors);
				dr.Unknown(DefaultsFields);
				foreach (string k in DefaultsFields) dr.Float(k, 1f, 0.1f, 5f);
				if (theErrors.Count == 0) plan.PresentationDefaults = (JObject)theModel.PresentationDefaults.DeepClone();
			}
			if (theModel.Views != null)
			{
				foreach (JProperty p in theModel.Views.Properties())
				{
					string path = "presentation.views." + p.Name;
					JObject vo = p.Value as JObject;
					if (vo == null) { theErrors.Add(path + " 必须是对象"); continue; }
					string fullTarget = ResolveRef(theModId, p.Name);
					bool targetExists = ContentTargetExists(fullTarget, declared);
					if (!targetExists) { theErrors.Add(path + ": 目标内容未声明/未注册: " + p.Name); continue; }
					Reader vr = new Reader(vo, path, theErrors);
					vr.Unknown(ViewFields);
					vr.Float("scale", 1f, 0.1f, 10f);
					vr.Float("offsetX", 0f, -1000f, 1000f);
					vr.Float("offsetY", 0f, -1000f, 1000f);
					vr.Float("rotation", 0f, -3600f, 3600f);
					vr.Float("alpha", 1f, 0f, 1f);
					vr.Int("layer", 0, -100, 100);
					int tr, tg, tb;
					vr.Tint("tint", out tr, out tg, out tb);
					if (vr.Has("animation"))
					{
						string anim = vr.Str("animation", null, false, false);
						string animFull = ResolveRef(theModId, anim);
						if (animFull != null && !ArtExists(animFull, declared)) theErrors.Add(path + ".animation 引用的美术不存在: " + anim);
					}
					plan.PresentationViews.Add(new KeyValuePair<string, JObject>(fullTarget, (JObject)vo.DeepClone()));
				}
			}

			// 5) 文本校验
			if (theModel.TextByLocale != null)
			{
				foreach (JProperty lp in theModel.TextByLocale.Properties())
				{
					string loc = lp.Name;
					if (!ModPackageValidator.IsValidLocale(loc) && loc != "und") { theErrors.Add("text: 非法语言代码 " + loc); continue; }
					JObject keys = lp.Value as JObject;
					if (keys == null) { theErrors.Add("text." + loc + " 必须是键值对象"); continue; }
					foreach (JProperty kp in keys.Properties())
					{
						if (kp.Name.Length == 0 || kp.Name.Length > 200) { theErrors.Add("text." + loc + ": 键名非法"); continue; }
						if (kp.Value.Type != JTokenType.String) { theErrors.Add("text." + loc + "." + kp.Name + " 必须是字符串"); continue; }
						plan.Texts.Add(Tuple.Create(loc, kp.Name, (string)kp.Value));
					}
				}
			}

			if (theErrors.Count == 0) plan.Items.AddRange(all);
			return plan;
		}

		private static bool ContentTargetExists(string theFullId, Dictionary<string, HashSet<string>> theDeclared)
		{
			if (string.IsNullOrEmpty(theFullId)) return false;
			if (theDeclared["plants"].Contains(theFullId) || theDeclared["zombies"].Contains(theFullId) || theDeclared["projectiles"].Contains(theFullId) || theDeclared["art"].Contains(theFullId) || theDeclared["maps"].Contains(theFullId) || theDeclared["levels"].Contains(theFullId)) return true;
			int type;
			if (ModContentRegistry.TryGetPlantSeedTypeById(theFullId, out type) && ModContentRegistry.IsPlantActive(type)) return true;
			if (ModContentRegistry.TryGetProjectileTypeById(theFullId, out type) && ModContentRegistry.IsProjectileActive(type)) return true;
			if (ModContentRegistry.TryGetZombieArchetypeId(theFullId, out type) && ModContentRegistry.IsZombieArchetypeActive(type)) return true;
			ModArtDefinition art;
			if (ModArtRegistry.TryGetArtById(theFullId, out art) && art.IsActive) return true;
			ModMapDefinition map;
			if (ModMapRegistry.TryGetMap(theFullId, out map)) return true;
			return false;
		}

		private static bool ArtExists(string theFullId, Dictionary<string, HashSet<string>> theDeclared)
		{
			if (theDeclared["art"].Contains(theFullId)) return true;
			ModArtDefinition art;
			return ModArtRegistry.TryGetArtById(theFullId, out art) && art.IsActive;
		}

		private static bool ProjectileExists(string theFullId, Dictionary<string, HashSet<string>> theDeclared)
		{
			if (theDeclared["projectiles"].Contains(theFullId)) return true;
			int t;
			return ModContentRegistry.TryGetProjectileTypeById(theFullId, out t) && ModContentRegistry.IsProjectileActive(t);
		}

		private static bool ZombieArchetypeExists(string theFullId, Dictionary<string, HashSet<string>> theDeclared)
		{
			if (theDeclared["zombies"].Contains(theFullId)) return true;
			int t;
			return ModContentRegistry.TryGetZombieArchetypeId(theFullId, out t) && ModContentRegistry.IsZombieArchetypeActive(t);
		}

		// ---------------- 各表字段校验 ----------------

		private static void ValidateEntryFields(string theTable, JObject theEffective, string thePath, List<string> theErrors, bool theFullDefinition)
		{
			Reader r = new Reader(theEffective, thePath, theErrors);
			switch (theTable)
			{
				case "projectiles":
				{
					r.Unknown(ProjectileFields);
					r.Str("name", "", false);
					r.Int("visual", 0, 0, 100);
					r.Str("visualArtId", "");
					r.Int("visualFrameCount", 1, 1, 64);
					r.Int("visualFrameTicks", 1, 1, 600);
					r.Int("damage", 20, 0, 100000);
					r.Bool("fromZombie", false);
					r.Bool("chill", false);
					int tr, tg, tb; r.Tint("tint", out tr, out tg, out tb);
					r.Float("splashRadius", 0f, 0f, 2000f);
					r.Int("splashDamage", 0, 0, 100000);
					r.Int("pierceCount", 0, 0, 50);
					r.Int("lifetimeTicks", 0, 0, 1000000);
					r.Str("statusEffectId", "");
					r.Int("statusDurationTicks", 0, 0, 1000000);
					r.Int("plantChillTicks", 0, 0, 1000000);
					r.Int("plantButterTicks", 0, 0, 1000000);
					r.Float("plantChillSpeedMultiplier", 0.5f, 0.01f, 1f);
					r.Bool("lobbed", false);
					r.Float("lobFlightTicks", 120f, 1f, 10000f);
					r.Float("lobRiseSpeed", 7f, 0f, 1000f);
					r.Float("lobGravity", 0.115f, 0f, 100f);
					r.Float("lobLandingHeight", -25f, -500f, 500f);
					r.Float("lobTargetOffsetX", 0f, -2000f, 2000f);
					r.Float("lobTargetOffsetY", 0f, -2000f, 2000f);
					r.Float("lobFallbackDistance", 700f, 0f, 10000f);
					r.Float("initialRotationDegrees", 0f, -3600f, 3600f);
					r.Float("spinDegreesPerTick", 0f, -3600f, 3600f);
					r.Bool("ignoreZombieRow", false);
					break;
				}
				case "plants":
				{
					r.Unknown(PlantFields);
					r.Str("name", "", false);
					r.Int("visual", 0, 0, 52);
					r.Int("cost", 100, 0, 9999);
					r.Int("maxHealth", 300, 1, 100000);
					r.Int("refreshTime", 750, 0, 100000);
					r.Bool("alwaysAvailable", true);
					JObject sun = r.Sub("sun");
					if (sun != null)
					{
						Reader sr = new Reader(sun, thePath + ".sun", theErrors);
						sr.Unknown(new[] { "amount", "every" });
						sr.Int("amount", 0, 1, 10000, true);
						sr.Int("every", 0, 1, 1000000, true);
					}
					JObject shoots = r.Sub("shoots");
					if (shoots != null)
					{
						Reader sh = new Reader(shoots, thePath + ".shoots", theErrors);
						sh.Unknown(new[] { "projectile", "every", "shots", "behavior" });
						sh.Str("projectile", "", true, false);
						sh.Int("every", 0, 1, 1000000, true);
						sh.Int("shots", 1, 1, 8);
						string beh = sh.Str("behavior", "periodic_fire");
						if (beh != null && beh != "periodic_fire") theErrors.Add(thePath + ".shoots.behavior 不支持: " + beh + "（白名单: periodic_fire）");
					}
					break;
				}
				case "zombies":
				{
					r.Unknown(ZombieFields);
					r.Str("name", "", false);
					int maxBase = Enum.GetValues(typeof(ZombieType)).Cast<int>().Max();
					r.Int("base", 0, 0, maxBase);
					r.Int("elitePoints", 0, 0, 1000);
					r.Int("zombiePoints", 0, 0, 1000);
					r.Int("zombieWeight", 1000, 0, 1000000);
					float hs = r.Float("healthScale", 1f, 0.01f, 100f);
					float ss = r.Float("speedScale", 1f, 0.01f, 100f);
					r.Int("bonusHealth", 0, 0, 1000000);
					int tr, tg, tb; r.Tint("tint", out tr, out tg, out tb);
					r.Int("tintA", 255, 0, 255);
					r.Str("description", "");
					r.Int("damageCap", 0, 0, 1000000);
					r.Float("logicUpdateMultiplier", 1f, 0f, 10f);
					string almanac = r.Str("almanac", "auto");
					if (almanac != null && almanac != "auto" && almanac != "show" && almanac != "hide") theErrors.Add(thePath + ".almanac 不支持: " + almanac + "（白名单: auto, show, hide）");
					JObject th = r.Sub("throws");
					if (th != null)
					{
						Reader tr2 = new Reader(th, thePath + ".throws", theErrors);
						tr2.Unknown(new[] { "projectile", "every" });
						tr2.Str("projectile", "", true, false);
						tr2.Int("every", 0, 1, 1000000, true);
					}
					break;
				}
				case "art":
				{
					r.Unknown(ArtFields);
					r.Str("name", "", false);
					r.Str("path", "", true, false);
					r.Int("frameWidth", 0, 0, 100000);
					r.Int("frameHeight", 0, 0, 100000);
					r.Int("frameCount", 1, 1, 10000);
					r.Bool("premultiplyAlpha", true);
					break;
				}
				case "sounds":
				{
					r.Unknown(SoundFields);
					r.Str("name", "", false);
					r.Str("path", "", true, false);
					r.Float("defaultVolume", 1f, 0f, 1f);
					break;
				}
				case "particles":
				{
					r.Unknown(ParticleFields);
					r.Str("name", "", false);
					JArray emitters = r.Arr("emitters", true);
					if (emitters != null)
					{
						if (emitters.Count == 0) theErrors.Add(thePath + ".emitters 至少需要 1 个 emitter");
						for (int i = 0; i < emitters.Count; i++)
						{
							string at = thePath + ".emitters[" + i + "]";
							JObject eo = emitters[i] as JObject;
							if (eo == null) { theErrors.Add(at + " 必须为对象"); continue; }
							ValidateParticleEmitter(eo, at, theErrors);
						}
					}
					break;
				}
				case "seeds":
				{
					r.Unknown(SeedFields);
					r.Str("name", "", false);
					r.Str("artId", "", true, false);
					r.Int("frameIndex", 0, 0, 100000);
					r.Int("priority", 0, -100000, 100000);
					foreach (string arrKey in new[] { "seedTypes", "formIndices" })
					{
						JArray a = r.Arr(arrKey);
						if (a != null) foreach (JToken t in a) if (t.Type != JTokenType.Integer || (int)t < 0 || (int)t > 100000) theErrors.Add(thePath + "." + arrKey + " 元素必须为非负整数");
					}
					if (r.Has("formIndex") && r.Raw("formIndex").Type != JTokenType.Integer) theErrors.Add(thePath + ".formIndex 必须为整数");
					break;
				}
				case "maps":
				{
					r.Unknown(MapFields);
					r.Str("name", "", false);
					int cols = r.Int("columns", 9, 1, 12);
					int rows = r.Int("rows", 5, 1, 8);
					int rowHeight = r.Int("rowHeight", 0, 0, 120);
					if (rowHeight > 0 && rowHeight < 30) theErrors.Add(thePath + ".rowHeight 必须为 0（自动）或 30..120");
					r.Float("entityScale", 0f, 0f, 1.5f);
					string bd = r.Str("backdrop", "day");
					if (bd != null && Array.IndexOf(new[] { "day", "night", "pool", "fog", "roof", "boss" }, bd) < 0) theErrors.Add(thePath + ".backdrop 不支持: " + bd);
					r.Str("backgroundArtId", "");
					r.Int("backgroundFrameIndex", 0, 0, 100000);
					r.Bool("isSandbox", true);
					JArray cells = r.Arr("cells");
					if (cells != null)
					{
						if (cells.Count != rows) theErrors.Add(thePath + ".cells 行数必须等于 rows（" + rows + "）");
						else
						{
							for (int y = 0; y < cells.Count; y++)
							{
								if (cells[y].Type != JTokenType.String) { theErrors.Add(thePath + ".cells[" + y + "] 必须是字符串行（字符 G/D/P/R）"); continue; }
								string line = ((string)cells[y]).ToUpperInvariant();
								if (line.Length != cols) { theErrors.Add(thePath + ".cells[" + y + "] 长度必须等于 columns（" + cols + "）"); continue; }
								foreach (char c in line) if (c != 'G' && c != 'D' && c != 'P' && c != 'R') { theErrors.Add(thePath + ".cells[" + y + "] 含非法地形字符: " + c); break; }
							}
						}
					}
					break;
				}
				case "levels":
				{
					r.Unknown(LevelFields);
					r.Str("name", "", false);
					string cat = r.Str("category", "minigame");
					if (cat != null && Array.IndexOf(new[] { "minigame", "izombie", "vasebreaker", "adventure" }, cat) < 0) theErrors.Add(thePath + ".category 不支持: " + cat);
					int maxMode = Enum.GetValues(typeof(GameMode)).Cast<int>().Max();
					r.Int("templateGameMode", 0, 0, maxMode);
					r.Str("description", "");
					r.Int("adventureTemplateLevel", 1, 1, 50);
					r.Int("rewardPlantSeedType", -1, -1, 100000);
					r.Float("zombiePointsMultiplier", 1f, 0f, 1000f);
					r.Float("elitePointsMultiplier", 1f, 0f, 1000f);
					r.Bool("suppressZombieWaves", false);
					r.Bool("forceFrontLawn", false);
					r.Bool("skipSeedSelection", false);
					r.Bool("blankTemplate", false);
					JArray elites = r.Arr("allowedEliteIds");
					if (elites != null) foreach (JToken t in elites) if (t.Type != JTokenType.String) theErrors.Add(thePath + ".allowedEliteIds 元素必须为字符串");
					break;
				}
			}
		}

		private static readonly string[] EmitterFields = new[] { "name", "imageId", "imageRow", "imageCol", "imageFrames", "animated", "emitterType", "spawnMinActive", "spawnMaxActive", "spawnMaxLaunched", "emitterOffsetX", "emitterOffsetY", "emitterBoxX", "emitterBoxY", "launchSpeed", "launchAngle", "systemDuration", "crossFadeDuration", "spawnRate", "emitterRadius", "particleDuration", "systemRed", "systemGreen", "systemBlue", "systemAlpha", "systemBrightness" };

		private static void ValidateParticleEmitter(JObject theEmitter, string thePath, List<string> theErrors)
		{
			Reader e = new Reader(theEmitter, thePath, theErrors);
			e.Unknown(EmitterFields);
			e.Str("name", "");
			e.Str("imageId", "", true, false);
			e.Int("imageRow", 0, 0, 100000);
			e.Int("imageCol", 0, 0, 100000);
			e.Int("imageFrames", 1, 1, 10000);
			e.Bool("animated", false);
			string et = e.Str("emitterType", "box");
			if (et != null && Array.IndexOf(new[] { "box", "circle", "boxPath", "circlePath", "circleEvenSpacing" }, et) < 0) theErrors.Add(thePath + ".emitterType 不支持: " + et);
			e.Int("spawnMinActive", 0, 0, 1000000);
			e.Int("spawnMaxActive", 0, 0, 1000000);
			e.Int("spawnMaxLaunched", 0, 0, 1000000);
			foreach (string k in new[] { "emitterOffsetX", "emitterOffsetY", "emitterBoxX", "emitterBoxY", "launchSpeed", "launchAngle" }) e.Float(k, 0f, -100000f, 100000f);
			foreach (string k in new[] { "systemDuration", "crossFadeDuration", "spawnRate", "emitterRadius", "particleDuration", "systemRed", "systemGreen", "systemBlue", "systemAlpha", "systemBrightness" })
			{
				JArray tr = e.Arr(k);
				if (tr == null) continue;
				for (int i = 0; i < tr.Count; i++)
				{
					JObject kf = tr[i] as JObject;
					if (kf == null) { theErrors.Add(thePath + "." + k + "[" + i + "] 必须为 {time,value} 对象"); continue; }
					Reader kr = new Reader(kf, thePath + "." + k + "[" + i + "]", theErrors);
					kr.Unknown(new[] { "time", "value" });
					if (!kf.ContainsKey("time") || !kf.ContainsKey("value")) { theErrors.Add(thePath + "." + k + "[" + i + "] 需要 time/value"); continue; }
					kr.Float("time", 0f, -100000f, 1000000f);
					kr.Float("value", 0f, -1000000f, 1000000f);
				}
			}
		}

		// ---------------- 跨表引用 ----------------

		private static void ValidateReferences(string theTable, JObject theEffective, string theFullId, string theModId, string theModDir, Dictionary<string, HashSet<string>> theDeclared, IDictionary<string, byte[]> thePackageFiles, List<string> theErrors)
		{
			string path = theTable + "[" + theFullId + "]";
			// 未带命名空间的引用按定义所属命名空间解析（覆盖其它命名空间的既有定义时沿用其原命名空间）。
			int nsColon = theFullId != null ? theFullId.IndexOf(':') : -1;
			string defNs = nsColon > 0 ? theFullId.Substring(0, nsColon) : theModId;
			Reader r = new Reader(theEffective, path, theErrors);
			switch (theTable)
			{
				case "plants":
				{
					JObject shoots = r.Sub("shoots");
					if (shoots != null)
					{
						string refId = ResolveRef(defNs, (string)shoots["projectile"]);
						if (refId != null && !ProjectileExists(refId, theDeclared)) theErrors.Add(path + ".shoots.projectile 引用不存在/未声明的子弹: " + (string)shoots["projectile"]);
					}
					break;
				}
				case "zombies":
				{
					JObject th = r.Sub("throws");
					if (th != null)
					{
						string refId = ResolveRef(defNs, (string)th["projectile"]);
						if (refId != null && !ProjectileExists(refId, theDeclared)) theErrors.Add(path + ".throws.projectile 引用不存在/未声明的子弹: " + (string)th["projectile"]);
					}
					break;
				}
				case "art":
				{
					string artPath = (string)theEffective["path"] ?? string.Empty;
					string rel = ("art/images/" + artPath).Replace('\\', '/');
					if (!ModPackageValidator.IsSafeRelativePath(rel))
					{
						theErrors.Add(path + ".path 非法: " + rel);
						return;
					}
					// 随包文件存在性：试运行/打包校验按包内文件，加载阶段按磁盘文件。
					if (thePackageFiles != null)
					{
						if (!thePackageFiles.Keys.Any(k => string.Equals(k.Replace('\\', '/'), rel, StringComparison.OrdinalIgnoreCase)))
							theErrors.Add(path + ".path 引用的随包文件不存在: " + rel);
					}
					break;
				}
				case "sounds":
				{
					string soundPath = (string)theEffective["path"] ?? string.Empty;
					string rel = ("art/sounds/" + soundPath).Replace('\\', '/');
					if (!ModPackageValidator.IsSafeRelativePath(rel)) theErrors.Add(path + ".path 非法: " + rel);
					else if (thePackageFiles != null && !thePackageFiles.Keys.Any(k => string.Equals(k.Replace('\\', '/'), rel, StringComparison.OrdinalIgnoreCase)))
						theErrors.Add(path + ".path 引用的随包文件不存在: " + rel);
					break;
				}
				case "particles":
				{
					JArray emitters = theEffective["emitters"] as JArray;
					if (emitters != null)
					{
						for (int i = 0; i < emitters.Count; i++)
						{
							JObject eo = emitters[i] as JObject;
							if (eo == null) continue;
							string imageRaw = (string)eo["imageId"];
							if (string.IsNullOrWhiteSpace(imageRaw)) continue;
							string imageFull = ResolveRef(defNs, imageRaw);
							if (!ArtExists(imageFull, theDeclared)) theErrors.Add(path + ".emitters[" + i + "].imageId 引用的美术不存在: " + imageRaw);
						}
					}
					break;
				}
				case "seeds":
				{
					string artRaw = r.Str("artId", "");
					if (!string.IsNullOrWhiteSpace(artRaw))
					{
						string artFull = ResolveRef(defNs, artRaw);
						if (!ArtExists(artFull, theDeclared)) theErrors.Add(path + ".artId 引用的美术不存在: " + artRaw);
					}
					break;
				}
				case "maps":
				{
					string bgRaw = r.Str("backgroundArtId", "");
					if (!string.IsNullOrWhiteSpace(bgRaw))
					{
						string bgFull = ResolveRef(defNs, bgRaw);
						if (!ArtExists(bgFull, theDeclared)) theErrors.Add(path + ".backgroundArtId 引用的美术不存在: " + bgRaw);
					}
					break;
				}
				case "levels":
				{
					JArray elites = theEffective["allowedEliteIds"] as JArray;
					if (elites != null)
					{
						for (int i = 0; i < elites.Count; i++)
						{
							string raw = elites[i].Type == JTokenType.String ? (string)elites[i] : null;
							if (string.IsNullOrWhiteSpace(raw)) continue;
							string full = ResolveRef(defNs, raw);
							if (!ZombieArchetypeExists(full, theDeclared)) theErrors.Add(path + ".allowedEliteIds[" + i + "] 引用的僵尸原型不存在: " + raw);
						}
					}
					break;
				}
				case "projectiles":
				{
					string artRaw = r.Str("visualArtId", "");
					if (!string.IsNullOrWhiteSpace(artRaw))
					{
						string artFull = ResolveRef(defNs, artRaw);
						if (!ArtExists(artFull, theDeclared)) theErrors.Add(path + ".visualArtId 引用的美术不存在: " + artRaw);
					}
					break;
				}
			}
			// 数据定义 art/sounds 文件（art/images/... 与 art/sounds/...）在磁盘上必须存在（试运行由打包校验负责）
			if (theModDir != null && (theTable == "art" || theTable == "sounds"))
			{
				string rel = theTable == "art" ? Path.Combine("art", "images", (string)theEffective["path"] ?? string.Empty) : Path.Combine("art", "sounds", (string)theEffective["path"] ?? string.Empty);
				string full = Path.GetFullPath(Path.Combine(theModDir, rel.Replace('/', Path.DirectorySeparatorChar)));
				string rootFull = Path.GetFullPath(theModDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
				if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
					theErrors.Add(path + ".path 引用的文件不存在: " + rel.Replace('\\', '/'));
			}
		}

		// ---------------- C# 定义覆盖 ----------------

		private static string CheckCSharpOverrideFields(string theTable, JObject thePatch)
		{
			string[] allowed = theTable == "plants" ? CSharpPlantFields : theTable == "projectiles" ? CSharpProjectileFields : theTable == "zombies" ? CSharpZombieFields : null;
			if (allowed == null) return "(该表任何字段)";
			List<string> bad = new List<string>();
			foreach (JProperty p in thePatch.Properties())
			{
				if (p.Name == "id") continue;
				if (Array.IndexOf(allowed, p.Name) < 0) bad.Add(p.Name);
				else if (theTable == "zombies" && p.Value.Type == JTokenType.Null) bad.Add(p.Name + "(null)");
			}
			return bad.Count > 0 ? string.Join(",", bad) : null;
		}

		private static JObject SnapshotCSharpDefinition(string theTable, string theFullId)
		{
			JObject o = new JObject();
			if (theTable == "plants")
			{
				int seedType;
				if (!ModContentRegistry.TryGetPlantSeedTypeById(theFullId, out seedType) || !ModContentRegistry.IsPlantActive(seedType)) return null;
				ModPlantDefinition d = ModContentRegistry.GetPlantDefinition(seedType);
				if (d == null) return null;
				o["name"] = d.Name ?? ""; o["visual"] = d.VisualSeedType; o["cost"] = d.Cost; o["maxHealth"] = d.MaxHealth; o["refreshTime"] = d.RefreshTime; o["alwaysAvailable"] = d.AlwaysAvailable;
				return o;
			}
			if (theTable == "projectiles")
			{
				int type;
				if (!ModContentRegistry.TryGetProjectileTypeById(theFullId, out type) || !ModContentRegistry.IsProjectileActive(type)) return null;
				ModProjectileDefinition d = ModContentRegistry.GetProjectileDefinition(type);
				if (d == null) return null;
				o["name"] = d.Name ?? ""; o["visual"] = d.VisualType; o["damage"] = d.Damage; o["fromZombie"] = d.FromZombie; o["chill"] = d.Chill;
				o["tint"] = new JArray(d.TintR, d.TintG, d.TintB); o["splashRadius"] = d.SplashRadius; o["splashDamage"] = d.SplashDamage; o["pierceCount"] = d.PierceCount;
				o["lifetimeTicks"] = d.LifetimeTicks; o["plantChillTicks"] = d.PlantChillTicks; o["plantButterTicks"] = d.PlantButterTicks; o["ignoreZombieRow"] = d.IgnoreZombieRow;
				return o;
			}
			if (theTable == "zombies")
			{
				int id;
				if (!ModContentRegistry.TryGetZombieArchetypeId(theFullId, out id) || !ModContentRegistry.IsZombieArchetypeActive(id)) return null;
				ModZombieArchetypeDefinition d = ModContentRegistry.GetZombieArchetype(id);
				if (d == null) return null;
				o["name"] = d.Name ?? ""; o["elitePoints"] = d.ElitePoints; o["zombiePoints"] = d.ZombiePoints; o["zombieWeight"] = d.ZombieWeight;
				o["healthScale"] = d.HealthScale; o["speedScale"] = d.SpeedScale; o["bonusHealth"] = d.BonusHealth; o["tint"] = new JArray(d.TintR, d.TintG, d.TintB);
				o["tintA"] = d.TintA; o["description"] = d.Description ?? ""; o["logicUpdateMultiplier"] = d.LogicUpdateMultiplier;
				return o;
			}
			return null;
		}

		private static void ApplyCSharpOverride(PlannedItem theItem, JObject theEffective)
		{
			if (theItem.Table == "plants")
			{
				int seedType; ModContentRegistry.TryGetPlantSeedTypeById(theItem.FullId, out seedType);
				ModPlantDefinition d = ModContentRegistry.GetPlantDefinition(seedType);
				d.Name = theEffective["name"] != null ? (string)theEffective["name"] : d.Name;
				d.VisualSeedType = theEffective["visual"] != null ? (int)theEffective["visual"] : d.VisualSeedType;
				d.Cost = theEffective["cost"] != null ? (int)theEffective["cost"] : d.Cost;
				d.MaxHealth = theEffective["maxHealth"] != null ? (int)theEffective["maxHealth"] : d.MaxHealth;
				d.RefreshTime = theEffective["refreshTime"] != null ? (int)theEffective["refreshTime"] : d.RefreshTime;
				d.AlwaysAvailable = theEffective["alwaysAvailable"] != null ? (bool)theEffective["alwaysAvailable"] : d.AlwaysAvailable;
				d.Id = theItem.LocalId;
				ModContentRegistry.RegisterPlant(d, theItem.Namespace);
			}
			else if (theItem.Table == "projectiles")
			{
				int type; ModContentRegistry.TryGetProjectileTypeById(theItem.FullId, out type);
				ModProjectileDefinition d = ModContentRegistry.GetProjectileDefinition(type);
				d.Name = theEffective["name"] != null ? (string)theEffective["name"] : d.Name;
				d.VisualType = theEffective["visual"] != null ? (int)theEffective["visual"] : d.VisualType;
				d.Damage = theEffective["damage"] != null ? (int)theEffective["damage"] : d.Damage;
				d.FromZombie = theEffective["fromZombie"] != null ? (bool)theEffective["fromZombie"] : d.FromZombie;
				d.Chill = theEffective["chill"] != null ? (bool)theEffective["chill"] : d.Chill;
				if (theEffective["tint"] is JArray tint && tint.Count >= 3) { d.TintR = (int)tint[0]; d.TintG = (int)tint[1]; d.TintB = (int)tint[2]; }
				d.SplashRadius = theEffective["splashRadius"] != null ? (float)theEffective["splashRadius"] : d.SplashRadius;
				d.SplashDamage = theEffective["splashDamage"] != null ? (int)theEffective["splashDamage"] : d.SplashDamage;
				d.PierceCount = theEffective["pierceCount"] != null ? (int)theEffective["pierceCount"] : d.PierceCount;
				d.LifetimeTicks = theEffective["lifetimeTicks"] != null ? (int)theEffective["lifetimeTicks"] : d.LifetimeTicks;
				d.PlantChillTicks = theEffective["plantChillTicks"] != null ? (int)theEffective["plantChillTicks"] : d.PlantChillTicks;
				d.PlantButterTicks = theEffective["plantButterTicks"] != null ? (int)theEffective["plantButterTicks"] : d.PlantButterTicks;
				d.IgnoreZombieRow = theEffective["ignoreZombieRow"] != null ? (bool)theEffective["ignoreZombieRow"] : d.IgnoreZombieRow;
				d.Id = theItem.LocalId;
				ModContentRegistry.RegisterProjectile(d, theItem.Namespace);
			}
			else if (theItem.Table == "zombies")
			{
				int id; ModContentRegistry.TryGetZombieArchetypeId(theItem.FullId, out id);
				ModZombieArchetypeDefinition d = ModContentRegistry.GetZombieArchetype(id);
				d.Name = theEffective["name"] != null ? (string)theEffective["name"] : d.Name;
				d.ElitePoints = theEffective["elitePoints"] != null ? (int)theEffective["elitePoints"] : d.ElitePoints;
				d.ZombiePoints = theEffective["zombiePoints"] != null ? (int)theEffective["zombiePoints"] : d.ZombiePoints;
				d.ZombieWeight = theEffective["zombieWeight"] != null ? (int)theEffective["zombieWeight"] : d.ZombieWeight;
				d.HealthScale = theEffective["healthScale"] != null ? (float)theEffective["healthScale"] : d.HealthScale;
				d.SpeedScale = theEffective["speedScale"] != null ? (float)theEffective["speedScale"] : d.SpeedScale;
				d.BonusHealth = theEffective["bonusHealth"] != null ? (int)theEffective["bonusHealth"] : d.BonusHealth;
				if (theEffective["tint"] is JArray tint && tint.Count >= 3) { d.TintR = (int)tint[0]; d.TintG = (int)tint[1]; d.TintB = (int)tint[2]; }
				d.TintA = theEffective["tintA"] != null ? (int)theEffective["tintA"] : d.TintA;
				d.Description = theEffective["description"] != null ? (string)theEffective["description"] : d.Description;
				d.LogicUpdateMultiplier = theEffective["logicUpdateMultiplier"] != null ? (float)theEffective["logicUpdateMultiplier"] : d.LogicUpdateMultiplier;
				d.Id = theItem.LocalId;
				ModContentRegistry.RegisterZombieArchetype(d, theItem.Namespace);
			}
		}

		// ---------------- 应用（注册） ----------------

		private static void RegisterItem(PlannedItem theItem, string theModDir, AppliedRecord theRecord)
		{
			string table = theItem.Table, fullId = theItem.FullId, ns = theItem.Namespace, local = theItem.LocalId;
			JObject eff = theItem.Effective;
			string defKey = Key(table, fullId);
			bool isDataNew = !theItem.IsOverride;
			// 保存用于回滚的数据定义状态
			JObject prevData; bool hadPrev = sDataDefinitions.TryGetValue(defKey, out prevData);
			bool prevCSharp = sCSharpBacked.Contains(defKey);
			string tableKey = defKey;
			if (isDataNew || !theItem.CSharpBacked)
			{
				JObject toStore = (JObject)eff.DeepClone();
				sDataDefinitions[tableKey] = toStore;
				sCSharpBacked.Remove(tableKey);
				theRecord.DefinitionKeys.Add(tableKey);
				theRecord.Undo.Add(delegate
				{
					if (hadPrev) { sDataDefinitions[tableKey] = prevData; if (prevCSharp) sCSharpBacked.Add(tableKey); else sCSharpBacked.Remove(tableKey); }
					else { sDataDefinitions.Remove(tableKey); sCSharpBacked.Remove(tableKey); }
				});
			}
			else
			{
				sDataDefinitions[tableKey] = (JObject)eff.DeepClone();
				sCSharpBacked.Add(tableKey);
				theRecord.DefinitionKeys.Add(tableKey);
				theRecord.Undo.Add(delegate
				{
					if (hadPrev) { sDataDefinitions[tableKey] = prevData; }
					else sDataDefinitions.Remove(tableKey);
					sCSharpBacked.Add(tableKey);
					// 恢复 C# 定义原字段
					try { if (theItem.BaseSnapshot != null) ApplyCSharpOverride(theItem, theItem.BaseSnapshot); } catch { }
				});
			}

			switch (table)
			{
				case "projectiles":
				{
					bool csharp = theItem.IsOverride && theItem.CSharpBacked;
					if (csharp) { ApplyCSharpOverride(theItem, eff); }
					else
					{
						ModProjectileDefinition d = BuildProjectile(eff, fullId, local);
						ModContentRegistry.RegisterProjectile(d, ns);
					}
					JObject prevDef = theItem.IsOverride && !theItem.CSharpBacked ? theItem.BaseSnapshot : null;
					theRecord.Undo.Add(delegate
					{
						if (csharp) return;
						try
						{
							if (prevDef != null) ModContentRegistry.RegisterProjectile(BuildProjectile(prevDef, fullId, local), ns);
							else ModContentRegistry.UnregisterProjectile(fullId);
						}
						catch { }
					});
					break;
				}
				case "plants":
				{
					bool csharp = theItem.IsOverride && theItem.CSharpBacked;
					if (csharp) { ApplyCSharpOverride(theItem, eff); }
					else
					{
						ModPlantDefinition d = BuildPlant(eff, fullId, local);
						ModContentRegistry.RegisterPlant(d, ns);
					}
					JObject prevDefPlant = theItem.IsOverride && !theItem.CSharpBacked ? theItem.BaseSnapshot : null;
					theRecord.Undo.Add(delegate
					{
						if (csharp) return;
						try
						{
							if (prevDefPlant != null) ModContentRegistry.RegisterPlant(BuildPlant(prevDefPlant, fullId, local), ns);
							else ModContentRegistry.UnregisterPlant(fullId);
						}
						catch { }
					});
					break;
				}
				case "zombies":
				{
					bool csharp = theItem.IsOverride && theItem.CSharpBacked;
					if (csharp) { ApplyCSharpOverride(theItem, eff); }
					else
					{
						ModZombieArchetypeDefinition d = BuildZombie(eff, fullId, local);
						ModContentRegistry.RegisterZombieArchetype(d, ns);
					}
					JObject prevDefZombie = theItem.IsOverride && !theItem.CSharpBacked ? theItem.BaseSnapshot : null;
					theRecord.Undo.Add(delegate
					{
						if (csharp) return;
						try
						{
							if (prevDefZombie != null) ModContentRegistry.RegisterZombieArchetype(BuildZombie(prevDefZombie, fullId, local), ns);
							else ModContentRegistry.UnregisterZombieArchetype(fullId);
						}
						catch { }
					});
					break;
				}
				case "art":
				{
					ModArtDefinition d = BuildArt(eff, local, ns);
					using (ModContext.Activate(new ModOwner(ns, ns, null))) ModArtRegistry.RegisterArt(d);
					if (!theItem.IsOverride) theRecord.Undo.Add(delegate { try { ModArtRegistry.UnregisterArt(fullId); } catch { } });
					break;
				}
				case "sounds":
				{
					ModSoundDefinition d = new ModSoundDefinition { Id = local, Name = (string)eff["name"] ?? local, Path = (string)eff["path"] ?? string.Empty, DefaultVolume = eff["defaultVolume"] != null ? (float)eff["defaultVolume"] : 1f };
					using (ModContext.Activate(new ModOwner(ns, ns, null))) ModSoundRegistry.RegisterSound(d);
					if (!theItem.IsOverride) theRecord.Undo.Add(delegate { try { ModSoundRegistry.UnregisterSound(fullId); } catch { } });
					break;
				}
				case "particles":
				{
					ModParticleDefinition d = BuildParticle(eff, local, ns);
					using (ModContext.Activate(new ModOwner(ns, ns, null))) ModParticleRegistry.RegisterParticle(d);
					if (!theItem.IsOverride) theRecord.Undo.Add(delegate { try { ModParticleRegistry.UnregisterParticle(fullId); } catch { } });
					break;
				}
				case "seeds":
				{
					ModSeedPacketStyle d = new ModSeedPacketStyle { Id = local, Name = (string)eff["name"] ?? local, ArtId = NormalizeRefField(ns, (string)eff["artId"]), FrameIndex = eff["frameIndex"] != null ? (int)eff["frameIndex"] : 0, Priority = eff["priority"] != null ? (int)eff["priority"] : 0 };
					if (eff["seedTypes"] is JArray st) d.SeedTypes = st.Select(t => (int)t).ToArray();
					if (eff["formIndex"] != null) d.FormIndex = (int)eff["formIndex"];
					if (eff["formIndices"] is JArray fi) d.FormIndices = fi.Select(t => (int)t).ToArray();
					// 样式注册要求 ArtId 属于调用方 owner；跨命名空间覆盖时使用全 Id 不合法（只有同 owner 数据定义覆盖）
					using (ModContext.Activate(new ModOwner(ns, ns, null))) ModSeedPacketStyleRegistry.Register(d);
					if (!theItem.IsOverride) theRecord.Undo.Add(delegate { try { ModSeedPacketStyleRegistry.Unregister(fullId); } catch { } });
					break;
				}
				case "maps":
				{
					ModMapDefinition d = BuildMap(eff, local, ns);
					using (ModContext.Activate(new ModOwner(ns, ns, null))) ModMapRegistry.Register(d);
					if (!theItem.IsOverride) theRecord.Undo.Add(delegate { try { ModMapRegistry.Unregister(fullId); } catch { } });
					break;
				}
				case "levels":
				{
					ModLevelDefinition d = BuildLevel(eff, local, ns);
					using (ModContext.Activate(new ModOwner(ns, ns, null))) ModLevelRegistry.Register(d);
					if (!theItem.IsOverride) theRecord.Undo.Add(delegate { try { ModLevelRegistry.UnregisterByOwner(ns); } catch { } });
					break;
				}
			}
		}

		private static string NormalizeRefField(string theModId, string theRaw)
		{
			if (string.IsNullOrWhiteSpace(theRaw)) return string.Empty;
			return ResolveRef(theModId, theRaw) ?? string.Empty;
		}

		private static ModProjectileDefinition BuildProjectile(JObject e, string fullId, string local)
		{
			ModProjectileDefinition d = new ModProjectileDefinition();
			d.Id = local; d.Name = (string)e["name"] ?? local;
			d.VisualType = e["visual"] != null ? (int)e["visual"] : 0;
			d.VisualArtId = (string)e["visualArtId"] ?? string.Empty;
			d.VisualFrameCount = e["visualFrameCount"] != null ? (int)e["visualFrameCount"] : 1;
			d.VisualFrameTicks = e["visualFrameTicks"] != null ? (int)e["visualFrameTicks"] : 1;
			d.Damage = e["damage"] != null ? (int)e["damage"] : 20;
			d.FromZombie = e["fromZombie"] != null && (bool)e["fromZombie"];
			d.Chill = e["chill"] != null && (bool)e["chill"];
			if (e["tint"] is JArray tint && tint.Count >= 3) { d.TintR = (int)tint[0]; d.TintG = (int)tint[1]; d.TintB = (int)tint[2]; }
			d.SplashRadius = e["splashRadius"] != null ? (float)e["splashRadius"] : 0f;
			d.SplashDamage = e["splashDamage"] != null ? (int)e["splashDamage"] : 0;
			d.PierceCount = e["pierceCount"] != null ? (int)e["pierceCount"] : 0;
			d.LifetimeTicks = e["lifetimeTicks"] != null ? (int)e["lifetimeTicks"] : 0;
			d.StatusEffectId = (string)e["statusEffectId"] ?? string.Empty;
			d.StatusDurationTicks = e["statusDurationTicks"] != null ? (int)e["statusDurationTicks"] : 0;
			d.PlantChillTicks = e["plantChillTicks"] != null ? (int)e["plantChillTicks"] : 0;
			d.PlantButterTicks = e["plantButterTicks"] != null ? (int)e["plantButterTicks"] : 0;
			d.PlantChillSpeedMultiplier = e["plantChillSpeedMultiplier"] != null ? (float)e["plantChillSpeedMultiplier"] : 0.5f;
			d.Lobbed = e["lobbed"] != null && (bool)e["lobbed"];
			d.LobFlightTicks = e["lobFlightTicks"] != null ? (float)e["lobFlightTicks"] : 120f;
			d.LobRiseSpeed = e["lobRiseSpeed"] != null ? (float)e["lobRiseSpeed"] : 7f;
			d.LobGravity = e["lobGravity"] != null ? (float)e["lobGravity"] : 0.115f;
			d.LobLandingHeight = e["lobLandingHeight"] != null ? (float)e["lobLandingHeight"] : -25f;
			d.LobTargetOffsetX = e["lobTargetOffsetX"] != null ? (float)e["lobTargetOffsetX"] : 0f;
			d.LobTargetOffsetY = e["lobTargetOffsetY"] != null ? (float)e["lobTargetOffsetY"] : 0f;
			d.LobFallbackDistance = e["lobFallbackDistance"] != null ? (float)e["lobFallbackDistance"] : 700f;
			d.InitialRotationDegrees = e["initialRotationDegrees"] != null ? (float)e["initialRotationDegrees"] : 0f;
			d.SpinDegreesPerTick = e["spinDegreesPerTick"] != null ? (float)e["spinDegreesPerTick"] : 0f;
			d.IgnoreZombieRow = e["ignoreZombieRow"] != null && (bool)e["ignoreZombieRow"];
			return d;
		}

		private static ModPlantDefinition BuildPlant(JObject e, string fullId, string local)
		{
			ModPlantDefinition d = new ModPlantDefinition();
			d.Id = local; d.Name = (string)e["name"] ?? local;
			d.VisualSeedType = e["visual"] != null ? (int)e["visual"] : 0;
			d.Cost = e["cost"] != null ? (int)e["cost"] : 100;
			d.MaxHealth = e["maxHealth"] != null ? (int)e["maxHealth"] : 300;
			d.RefreshTime = e["refreshTime"] != null ? (int)e["refreshTime"] : 750;
			d.AlwaysAvailable = e["alwaysAvailable"] == null || (bool)e["alwaysAvailable"];
			List<ModPlantBehaviour> behaviours = new List<ModPlantBehaviour>();
			if (e["sun"] is JObject sun)
			{
				int amount = sun["amount"] != null ? (int)sun["amount"] : 50;
				int every = sun["every"] != null ? (int)sun["every"] : 1500;
				d.ProducesSun = true; d.SunPerCycle = amount; d.SunInterval = every;
				behaviours.Add(new DataSunProducerBehaviour(amount, every));
			}
			if (e["shoots"] is JObject shoots)
			{
				int every = shoots["every"] != null ? (int)shoots["every"] : 120;
				int shots = shoots["shots"] != null ? (int)shoots["shots"] : 1;
				string projRaw = (string)shoots["projectile"];
				string ns = fullId.Substring(0, fullId.IndexOf(':'));
				string projFull = ResolveRef(ns, projRaw);
				int projType = projFull != null && ModContentRegistry.TryGetProjectileTypeById(projFull, out int pt) ? pt : -1;
				d.AttackInterval = every; d.ShotsPerAttack = shots; d.ProjectileType = projType;
				behaviours.Add(new DataPeriodicFireBehaviour(every, shots, projFull, projType));
			}
			if (behaviours.Count == 1) d.Behaviour = behaviours[0];
			else if (behaviours.Count > 1) d.Behaviour = new DataPlantCompositeBehaviour(behaviours.ToArray());
			return d;
		}

		private static ModZombieArchetypeDefinition BuildZombie(JObject e, string fullId, string local)
		{
			ModZombieArchetypeDefinition d = new ModZombieArchetypeDefinition();
			d.Id = local; d.Name = (string)e["name"] ?? local;
			d.BaseZombieType = e["base"] != null ? (int)e["base"] : 0;
			d.ElitePoints = e["elitePoints"] != null ? (int)e["elitePoints"] : 0;
			d.ZombiePoints = e["zombiePoints"] != null ? (int)e["zombiePoints"] : (d.ElitePoints > 0 ? 0 : 1);
			d.ZombieWeight = e["zombieWeight"] != null ? (int)e["zombieWeight"] : 1000;
			d.HealthScale = e["healthScale"] != null ? (float)e["healthScale"] : 1f;
			d.SpeedScale = e["speedScale"] != null ? (float)e["speedScale"] : 1f;
			d.BonusHealth = e["bonusHealth"] != null ? (int)e["bonusHealth"] : 0;
			if (e["tint"] is JArray t && t.Count >= 3) { d.TintR = (int)t[0]; d.TintG = (int)t[1]; d.TintB = (int)t[2]; }
			d.TintA = e["tintA"] != null ? (int)e["tintA"] : 255;
			d.Description = (string)e["description"] ?? string.Empty;
			d.LogicUpdateMultiplier = e["logicUpdateMultiplier"] != null ? (float)e["logicUpdateMultiplier"] : 1f;
			string almanac = (string)e["almanac"] ?? "auto";
			d.AlmanacVisibility = almanac == "show" ? ModAlmanacVisibility.Show : almanac == "hide" ? ModAlmanacVisibility.Hide : ModAlmanacVisibility.Auto;
			List<ModZombieBehaviour> behaviours = new List<ModZombieBehaviour>();
			if (e["throws"] is JObject th)
			{
				int every = th["every"] != null ? (int)th["every"] : 240;
				string projRaw = (string)th["projectile"];
				string ns = fullId.Substring(0, fullId.IndexOf(':'));
				string projFull = ResolveRef(ns, projRaw);
				int projType = projFull != null && ModContentRegistry.TryGetProjectileTypeById(projFull, out int pt) ? pt : -1;
				d.ProjectileType = projType; d.ShootInterval = every;
				behaviours.Add(new DataPeriodicProjectileBehaviour(every, projFull, projType));
			}
			int cap = e["damageCap"] != null ? (int)e["damageCap"] : 0;
			if (cap > 0) behaviours.Add(new DataDamageCapBehaviour(cap));
			if (behaviours.Count == 1) d.Behaviour = behaviours[0];
			else if (behaviours.Count > 1) d.Behaviour = new DataZombieCompositeBehaviour(behaviours.ToArray());
			return d;
		}

		private static ModArtDefinition BuildArt(JObject e, string local, string ns)
		{
			ModArtDefinition d = new ModArtDefinition();
			d.Id = local; d.Name = (string)e["name"] ?? local;
			d.Path = (string)e["path"] ?? string.Empty;
			d.FrameWidth = e["frameWidth"] != null ? (int)e["frameWidth"] : 0;
			d.FrameHeight = e["frameHeight"] != null ? (int)e["frameHeight"] : 0;
			d.FrameCount = e["frameCount"] != null ? (int)e["frameCount"] : 1;
			d.PremultiplyAlpha = e["premultiplyAlpha"] == null || (bool)e["premultiplyAlpha"];
			return d;
		}

		private static ModParticleDefinition BuildParticle(JObject e, string local, string ns)
		{
			ModParticleDefinition d = new ModParticleDefinition { Id = local, Name = (string)e["name"] ?? local, Emitters = new List<ModParticleEmitter>() };
			if (e["emitters"] is JArray emitters)
			{
				foreach (JToken t in emitters)
				{
					JObject eo = t as JObject;
					if (eo == null) continue;
					ModParticleEmitter em = new ModParticleEmitter();
					em.Name = (string)eo["name"] ?? string.Empty;
					string imageId = (string)eo["imageId"] ?? string.Empty;
					em.ImageId = imageId.IndexOf(':') >= 0 ? NormId(imageId) : (string.IsNullOrEmpty(imageId) ? string.Empty : NormId(ns + ":" + imageId));
					em.ImageRow = eo["imageRow"] != null ? (int)eo["imageRow"] : 0;
					em.ImageCol = eo["imageCol"] != null ? (int)eo["imageCol"] : 0;
					em.ImageFrames = eo["imageFrames"] != null ? (int)eo["imageFrames"] : 1;
					em.Animated = eo["animated"] != null && (bool)eo["animated"];
					string et = (string)eo["emitterType"] ?? "box";
					em.EmitterType = et == "circle" ? ModParticleEmitterType.Circle : et == "boxPath" ? ModParticleEmitterType.BoxPath : et == "circlePath" ? ModParticleEmitterType.CirclePath : et == "circleEvenSpacing" ? ModParticleEmitterType.CircleEvenSpacing : ModParticleEmitterType.Box;
					em.SpawnMinActive = eo["spawnMinActive"] != null ? (int)eo["spawnMinActive"] : 0;
					em.SpawnMaxActive = eo["spawnMaxActive"] != null ? (int)eo["spawnMaxActive"] : 0;
					em.SpawnMaxLaunched = eo["spawnMaxLaunched"] != null ? (int)eo["spawnMaxLaunched"] : 0;
					em.EmitterOffsetX = eo["emitterOffsetX"] != null ? (float)eo["emitterOffsetX"] : 0f;
					em.EmitterOffsetY = eo["emitterOffsetY"] != null ? (float)eo["emitterOffsetY"] : 0f;
					em.EmitterBoxX = eo["emitterBoxX"] != null ? (float)eo["emitterBoxX"] : 0f;
					em.EmitterBoxY = eo["emitterBoxY"] != null ? (float)eo["emitterBoxY"] : 0f;
					em.LaunchSpeed = eo["launchSpeed"] != null ? (float)eo["launchSpeed"] : 0f;
					em.LaunchAngle = eo["launchAngle"] != null ? (float)eo["launchAngle"] : 0f;
					em.SystemDuration = ReadTracks(eo["systemDuration"]);
					em.CrossFadeDuration = ReadTracks(eo["crossFadeDuration"]);
					em.SpawnRate = ReadTracks(eo["spawnRate"]);
					em.EmitterRadius = ReadTracks(eo["emitterRadius"]);
					em.ParticleDuration = ReadTracks(eo["particleDuration"]);
					em.SystemRed = ReadTracks(eo["systemRed"]);
					em.SystemGreen = ReadTracks(eo["systemGreen"]);
					em.SystemBlue = ReadTracks(eo["systemBlue"]);
					em.SystemAlpha = ReadTracks(eo["systemAlpha"]);
					em.SystemBrightness = ReadTracks(eo["systemBrightness"]);
					d.Emitters.Add(em);
				}
			}
			return d;
		}

		private static List<ModKeyframe> ReadTracks(JToken theToken)
		{
			List<ModKeyframe> list = new List<ModKeyframe>();
			JArray arr = theToken as JArray;
			if (arr == null) return list;
			foreach (JToken t in arr)
			{
				JObject o = t as JObject;
				if (o == null) continue;
				list.Add(new ModKeyframe { Time = o["time"] != null ? (float)o["time"] : 0f, Value = o["value"] != null ? (float)o["value"] : 0f });
			}
			return list;
		}

		private static ModMapDefinition BuildMap(JObject e, string local, string ns)
		{
			ModMapDefinition d = new ModMapDefinition();
			d.Id = local; d.Name = (string)e["name"] ?? local;
			d.Columns = e["columns"] != null ? (int)e["columns"] : 9;
			d.Rows = e["rows"] != null ? (int)e["rows"] : 5;
			d.RowHeight = e["rowHeight"] != null ? (int)e["rowHeight"] : 0;
			d.EntityScale = e["entityScale"] != null ? (float)e["entityScale"] : 0f;
			string bd = (string)e["backdrop"] ?? "day";
			d.Backdrop = bd == "night" ? ModMapBackdrop.Night : bd == "pool" ? ModMapBackdrop.Pool : bd == "fog" ? ModMapBackdrop.Fog : bd == "roof" ? ModMapBackdrop.Roof : bd == "boss" ? ModMapBackdrop.Boss : ModMapBackdrop.Day;
			if (e["cells"] is JArray rows)
			{
				ModMapCellType[] cells = new ModMapCellType[d.Columns * d.Rows];
				for (int y = 0; y < rows.Count && y < d.Rows; y++)
				{
					string line = ((string)rows[y] ?? string.Empty).ToUpperInvariant();
					for (int x = 0; x < line.Length && x < d.Columns; x++)
					{
						char c = line[x];
						cells[y * d.Columns + x] = c == 'D' ? ModMapCellType.Dirt : c == 'P' ? ModMapCellType.Pool : c == 'R' ? ModMapCellType.Roof : ModMapCellType.Grass;
					}
				}
				d.Cells = cells;
			}
			d.BackgroundArtId = NormalizeRefField(ns, (string)e["backgroundArtId"]);
			d.BackgroundFrameIndex = e["backgroundFrameIndex"] != null ? (int)e["backgroundFrameIndex"] : 0;
			d.IsSandbox = e["isSandbox"] == null || (bool)e["isSandbox"];
			return d;
		}

		private static ModLevelDefinition BuildLevel(JObject e, string local, string ns)
		{
			ModLevelDefinition d = new ModLevelDefinition();
			d.Id = ns + ":" + local; d.Name = (string)e["name"] ?? local;
			string cat = (string)e["category"] ?? "minigame";
			d.Category = cat == "adventure" ? ModLevelCategory.Adventure : cat == "izombie" ? ModLevelCategory.IZombie : cat == "vasebreaker" ? ModLevelCategory.Vasebreaker : ModLevelCategory.MiniGame;
			d.TemplateGameMode = e["templateGameMode"] != null ? (int)e["templateGameMode"] : 0;
			d.Description = (string)e["description"] ?? string.Empty;
			d.AdventureTemplateLevel = e["adventureTemplateLevel"] != null ? (int)e["adventureTemplateLevel"] : 1;
			d.RewardPlantSeedType = e["rewardPlantSeedType"] != null ? (int)e["rewardPlantSeedType"] : -1;
			d.ZombiePointsMultiplier = e["zombiePointsMultiplier"] != null ? (float)e["zombiePointsMultiplier"] : 1f;
			d.ElitePointsMultiplier = e["elitePointsMultiplier"] != null ? (float)e["elitePointsMultiplier"] : 1f;
			d.SuppressZombieWaves = e["suppressZombieWaves"] != null && (bool)e["suppressZombieWaves"];
			d.ForceFrontLawn = e["forceFrontLawn"] != null && (bool)e["forceFrontLawn"];
			d.SkipSeedSelection = e["skipSeedSelection"] != null && (bool)e["skipSeedSelection"];
			d.BlankTemplate = e["blankTemplate"] != null && (bool)e["blankTemplate"];
			if (e["allowedEliteIds"] is JArray elites)
			{
				List<string> ids = new List<string>();
				foreach (JToken t in elites) if (t.Type == JTokenType.String) ids.Add(ResolveRef(ns, (string)t));
				d.AllowedEliteIds = ids.ToArray();
			}
			return d;
		}

		// ---------------- 合并语义 ----------------

		/// <summary>对象逐字段合并；null 删除字段；数组/标量整体替换。</summary>
		private static JToken MergePatch(JToken theBase, JToken thePatch)
		{
			if (thePatch == null) return theBase == null ? null : theBase.DeepClone();
			if (thePatch.Type == JTokenType.Null) return null;
			if (theBase is JObject bo && thePatch is JObject po)
			{
				JObject result = (JObject)bo.DeepClone();
				foreach (JProperty p in po.Properties())
				{
					if (p.Value.Type == JTokenType.Null) { result.Remove(p.Name); continue; }
					JToken existing = result[p.Name];
					if (existing is JObject && p.Value is JObject) result[p.Name] = MergePatch(existing, p.Value);
					else result[p.Name] = p.Value.DeepClone();
				}
				return result;
			}
			return thePatch.DeepClone();
		}

		// ---------------- 数据驱动行为配方 ----------------

		private sealed class DataSunProducerBehaviour : ModPlantBehaviour
		{
			private readonly int mAmount, mInterval;
			public DataSunProducerBehaviour(int theAmount, int theInterval) { this.mAmount = theAmount; this.mInterval = Math.Max(1, theInterval); }
			public override void OnInitialize(ModPlantContext theCtx) { theCtx.Timer2 = Math.Max(1, this.mInterval / 3); }
			public override void OnTick(ModPlantContext theCtx)
			{
				if (theCtx.Timer2 > 0) theCtx.Timer2--;
				if (theCtx.Timer2 > 0) return;
				theCtx.Timer2 = this.mInterval;
				theCtx.ProduceSun(this.mAmount);
			}
		}

		private sealed class DataPeriodicFireBehaviour : ModPlantBehaviour
		{
			private readonly int mInterval, mShots, mProjectileType;
			private readonly string mProjectileId;
			public DataPeriodicFireBehaviour(int theEvery, int theShots, string theProjectileId, int theProjectileType)
			{
				this.mInterval = Math.Max(1, theEvery); this.mShots = Math.Max(1, Math.Min(ModContentLimits.MaxShotsPerAttack, theShots));
				this.mProjectileId = theProjectileId; this.mProjectileType = theProjectileType;
			}
			private int Resolve()
			{
				if (this.mProjectileType >= 0 && (this.mProjectileType < ModContentLimits.ProjectileBase || ModContentRegistry.IsProjectileActive(this.mProjectileType))) return this.mProjectileType;
				int t;
				if (!string.IsNullOrEmpty(this.mProjectileId) && ModContentRegistry.TryGetProjectileTypeById(this.mProjectileId, out t) && ModContentRegistry.IsProjectileActive(t)) return t;
				return -1;
			}
			public override void OnInitialize(ModPlantContext theCtx) { theCtx.Timer = Math.Max(0, this.mInterval / 2); }
			public override void OnTick(ModPlantContext theCtx)
			{
				if (theCtx.Timer > 0) theCtx.Timer--;
				if (theCtx.Timer > 0) return;
				if (!theCtx.HasZombieInRow()) return;
				int type = this.Resolve();
				if (type < 0) return;
				theCtx.Timer = this.mInterval;
				for (int i = 0; i < this.mShots; i++) theCtx.FireProjectileFromMouth(type);
			}
		}

		private sealed class DataPeriodicProjectileBehaviour : ModZombieBehaviour
		{
			private readonly int mInterval, mProjectileType;
			private readonly string mProjectileId;
			public DataPeriodicProjectileBehaviour(int theEvery, string theProjectileId, int theProjectileType) { this.mInterval = Math.Max(1, theEvery); this.mProjectileId = theProjectileId; this.mProjectileType = theProjectileType; }
			private int Resolve()
			{
				if (this.mProjectileType >= 0 && (this.mProjectileType < ModContentLimits.ProjectileBase || ModContentRegistry.IsProjectileActive(this.mProjectileType))) return this.mProjectileType;
				int t;
				if (!string.IsNullOrEmpty(this.mProjectileId) && ModContentRegistry.TryGetProjectileTypeById(this.mProjectileId, out t) && ModContentRegistry.IsProjectileActive(t)) return t;
				return -1;
			}
			public override void OnSpawn(ModZombieContext theCtx) { theCtx.Timer = 0; }
			public override void OnUpdate(ModZombieContext theCtx)
			{
				if (theCtx.IsDead) return;
				theCtx.Timer++;
				if (theCtx.Timer < this.mInterval) return;
				if (!theCtx.HasPlantToLeft()) return;
				int type = this.Resolve();
				if (type < 0) return;
				theCtx.Timer = 0;
				theCtx.FireProjectile(type, -10, 18);
			}
		}

		private sealed class DataDamageCapBehaviour : ModZombieBehaviour
		{
			private readonly int mMax;
			public DataDamageCapBehaviour(int theMax) { this.mMax = Math.Max(0, theMax); }
			public override bool OnTakeDamage(ModZombieContext theCtx, ref int theDamage, ref uint theDamageFlags)
			{
				if (this.mMax > 0 && theDamage > this.mMax) theDamage = this.mMax;
				return false;
			}
		}

		private sealed class DataPlantCompositeBehaviour : ModPlantBehaviour
		{
			private readonly ModPlantBehaviour[] mItems;
			public DataPlantCompositeBehaviour(ModPlantBehaviour[] theItems) { this.mItems = theItems ?? new ModPlantBehaviour[0]; }
			private void Safe(Action<ModPlantBehaviour> theAction)
			{
				for (int i = 0; i < this.mItems.Length; i++)
				{
					if (this.mItems[i] == null) continue;
					try { theAction(this.mItems[i]); } catch (Exception ex) { try { ModDiagnostics.Log("content", "数据行为配方异常: " + ex.Message); } catch { } }
				}
			}
			public override void OnInitialize(ModPlantContext c) { this.Safe(b => b.OnInitialize(c)); }
			public override void OnTick(ModPlantContext c) { this.Safe(b => b.OnTick(c)); }
			public override void OnDie(ModPlantContext c) { this.Safe(b => b.OnDie(c)); }
			public override void OnClick(ModPlantContext c) { this.Safe(b => b.OnClick(c)); }
			public override void OnFormEnter(ModPlantContext c, int oldForm, int newForm) { this.Safe(b => b.OnFormEnter(c, oldForm, newForm)); }
			public override void OnFormExit(ModPlantContext c, int oldForm, int nextForm) { this.Safe(b => b.OnFormExit(c, oldForm, nextForm)); }
			public override void OnFire(ModPlantContext c, ref int projectileType, ref int shots) { foreach (ModPlantBehaviour b in this.mItems) if (b != null) { try { b.OnFire(c, ref projectileType, ref shots); } catch { } } }
		}

		private sealed class DataZombieCompositeBehaviour : ModZombieBehaviour
		{
			private readonly ModZombieBehaviour[] mItems;
			public DataZombieCompositeBehaviour(ModZombieBehaviour[] theItems) { this.mItems = theItems ?? new ModZombieBehaviour[0]; }
			private void Safe(Action<ModZombieBehaviour> theAction)
			{
				for (int i = 0; i < this.mItems.Length; i++)
				{
					if (this.mItems[i] == null) continue;
					try { theAction(this.mItems[i]); } catch (Exception ex) { try { ModDiagnostics.Log("content", "数据僵尸行为配方异常: " + ex.Message); } catch { } }
				}
			}
			public override void OnSpawn(ModZombieContext c) { this.Safe(b => b.OnSpawn(c)); }
			public override void OnUpdate(ModZombieContext c) { this.Safe(b => b.OnUpdate(c)); }
			public override void OnDeath(ModZombieContext c) { this.Safe(b => b.OnDeath(c)); }
			public override bool OnTakeDamage(ModZombieContext c, ref int damage, ref uint flags)
			{
				bool cancel = false;
				foreach (ModZombieBehaviour b in this.mItems)
				{
					if (b == null) continue;
					try { if (b.OnTakeDamage(c, ref damage, ref flags)) cancel = true; } catch { }
				}
				return cancel;
			}
		}
	}
}
