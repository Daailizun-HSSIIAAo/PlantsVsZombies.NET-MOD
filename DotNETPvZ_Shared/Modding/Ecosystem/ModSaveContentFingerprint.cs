// ============================================================================
// 模组生态 A-12：存档内容指纹
//
// * 关卡存档记录：协议版本、游戏版本、基础内容版本，以及所有“带服务端代码或玩法定义”的 MOD
//   （按加载顺序：Id、版本、内容摘要）。
// * 只含资源/表现定义的 MOD 被排除：无代码且 content.json 不含 gameplay 表（仅 presentation/resources/text）
//   的 MOD、以及纯 assets 资源 MOD 不计入指纹。
// * 读档时不一致：记录明确差异、使 Board.LoadFromFile 失败（由 LawnApp 弹出“无法继续游戏”提示），
//   不静默继续。旧存档（v6 及以前，无指纹块）按兼容处理并在日志中说明。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	/// <summary>指纹中的单个玩法 MOD 条目。</summary>
	public sealed class ModFingerprintEntry
	{
		public string Id = string.Empty;
		public string Version = string.Empty;
		public string Digest = string.Empty;
		public string Kind = "code"; // code（含入口程序集/混合）或 data（content.json 含 gameplay 表）

		public string Describe()
		{
			return this.Id + "@" + this.Version + " [" + this.Kind + "] " + this.Digest;
		}
	}

	/// <summary>关卡存档记录的内容指纹。</summary>
	public sealed class ModContentFingerprint
	{
		public string Protocol = ModSaveContentFingerprint.ProtocolVersion;
		public string GameVersion = string.Empty;
		public string BaseContentVersion = ModSaveContentFingerprint.BaseContentVersion;
		public readonly List<ModFingerprintEntry> Entries = new List<ModFingerprintEntry>();
		public string Hash = string.Empty;

		public string DescribeEntries()
		{
			if (this.Entries.Count == 0) return "(无玩法 MOD)";
			return string.Join("; ", this.Entries.Select(e => e.Id + "@" + e.Version + "#" + ShortDigest(e.Digest)).ToArray());
		}

		public static string ShortDigest(string theDigest)
		{
			if (string.IsNullOrEmpty(theDigest)) return "-";
			string d = theDigest;
			if (d.StartsWith(ModContentHasher.HashPrefix, StringComparison.OrdinalIgnoreCase)) d = d.Substring(ModContentHasher.HashPrefix.Length);
			return d.Length > 12 ? d.Substring(0, 12) : d;
		}
	}

	public static class ModSaveContentFingerprint
	{
		public const string ProtocolVersion = "pvz-save/1";
		/// <summary>基础内容版本：原版内容/宿主数据层 schema 发生破坏性变化时递增。</summary>
		public const string BaseContentVersion = "v1";
		private const int MaxEntries = 512;

		private static readonly string[] sGameplayTables = new string[] { "plants", "zombies", "projectiles", "maps", "levels", "seeds" };

		/// <summary>最近一次读档失败是否由内容指纹不一致引起；供 LawnApp 显示明确原因。</summary>
		private static string sLastFailureDetail;

		public static string ConsumeLastFailureDetail()
		{
			string d = sLastFailureDetail;
			sLastFailureDetail = null;
			return d;
		}

		public static void ClearLastFailureDetail() { sLastFailureDetail = null; }

		// ---------------- 规则：哪些 MOD 计入玩法指纹 ----------------

		/// <summary>判断 MOD 是否属于“带服务端代码或玩法定义”。只含资源/表现定义的 MOD 返回 false。</summary>
		public static bool IsGameplayRelevant(ModInfo theMod)
		{
			if (theMod == null || string.IsNullOrEmpty(theMod.Id)) return false;
			try
			{
				string dir = !string.IsNullOrEmpty(theMod.Directory) ? theMod.Directory : ModLoader.GetModDirectory(theMod.Id);
				if (string.IsNullOrEmpty(dir)) return !string.IsNullOrEmpty(theMod.Assembly);
				if (!ModLoader.IsCodeLessMod(theMod, dir)) return true; // 有入口程序集（代码/混合 MOD）：保守计入
				string contentRel = !string.IsNullOrEmpty(theMod.ContentFile) ? theMod.ContentFile : ModManifestSchema.DefaultContentFile;
				string contentPath = Path.Combine(dir, contentRel.Replace('/', Path.DirectorySeparatorChar));
				if (!File.Exists(contentPath)) return false; // 纯资源 MOD（仅 assets）
				return ContentHasGameplay(contentPath);
			}
			catch
			{
				return true;
			}
		}

		/// <summary>检查 content.json 是否声明了 gameplay 表（plants/zombies/projectiles/maps/levels/seeds）。解析失败时保守视为玩法相关。</summary>
		public static bool ContentHasGameplay(string theContentPath)
		{
			try
			{
				JObject root = JObject.Parse(File.ReadAllText(theContentPath, Encoding.UTF8));
				JObject gameplay = root["gameplay"] as JObject;
				foreach (string table in sGameplayTables)
				{
					if (HasEntries(root[table])) return true;
					if (gameplay != null && HasEntries(gameplay[table])) return true;
				}
				return false;
			}
			catch
			{
				return true;
			}
		}

		private static bool HasEntries(JToken theToken)
		{
			if (theToken == null || theToken.Type == JTokenType.Null) return false;
			if (theToken is JObject obj) return obj.Properties().Any(p => !p.Name.StartsWith("_", StringComparison.Ordinal));
			if (theToken is JArray arr) return arr.Count > 0;
			return false;
		}

		// ---------------- 计算当前指纹 ----------------

		/// <summary>计算单个 MOD 的内容摘要：优先使用清单声明的 contentHash，否则按 manifest/content.json/入口程序集计算稳定摘要。</summary>
		public static string ComputeModDigest(ModInfo theMod)
		{
			if (theMod == null) return string.Empty;
			if (!string.IsNullOrEmpty(theMod.ContentHash)) return theMod.ContentHash.Trim();
			try
			{
				StringBuilder sb = new StringBuilder();
				sb.Append(theMod.Id).Append('\n').Append(string.IsNullOrEmpty(theMod.Version) ? "0.0.0" : theMod.Version).Append('\n');
				string dir = !string.IsNullOrEmpty(theMod.Directory) ? theMod.Directory : ModLoader.GetModDirectory(theMod.Id);
				if (!string.IsNullOrEmpty(dir))
				{
					string manifest = Path.Combine(dir, "mod.json");
					if (File.Exists(manifest)) sb.Append("manifest:").Append(ModContentHasher.Sha256Hex(File.ReadAllBytes(manifest))).Append('\n');
					string contentRel = !string.IsNullOrEmpty(theMod.ContentFile) ? theMod.ContentFile : ModManifestSchema.DefaultContentFile;
					string content = Path.Combine(dir, contentRel.Replace('/', Path.DirectorySeparatorChar));
					if (File.Exists(content)) sb.Append("content:").Append(ModContentHasher.Sha256Hex(File.ReadAllBytes(content))).Append('\n');
					string entry = ResolveEntryAssemblyPath(theMod, dir);
					if (!string.IsNullOrEmpty(entry) && File.Exists(entry)) sb.Append("entry:").Append(ModContentHasher.Sha256Hex(File.ReadAllBytes(entry))).Append('\n');
				}
				return ModContentHasher.HashPrefix + ModContentHasher.Sha256Hex(Encoding.UTF8.GetBytes(sb.ToString()));
			}
			catch
			{
				return ModContentHasher.HashPrefix + ModContentHasher.Sha256Hex(Encoding.UTF8.GetBytes(theMod.Id + "|" + (theMod.Version ?? "0.0.0")));
			}
		}

		private static string ResolveEntryAssemblyPath(ModInfo theMod, string theDir)
		{
			if (theMod == null || string.IsNullOrEmpty(theDir)) return null;
			if (!string.IsNullOrEmpty(theMod.Assembly)) return Path.Combine(theDir, theMod.Assembly.Replace('/', Path.DirectorySeparatorChar));
			try
			{
				foreach (string f in Directory.GetFiles(theDir, "*.dll"))
				{
					string name = Path.GetFileName(f);
					if (name.Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase) || name.StartsWith("0_", StringComparison.Ordinal)) continue;
					return f;
				}
			}
			catch { }
			return null;
		}

		/// <summary>按当前已加载 MOD（加载顺序）计算指纹。</summary>
		public static ModContentFingerprint ComputeCurrent()
		{
			ModContentFingerprint fp = new ModContentFingerprint();
			try { fp.GameVersion = Lawn.LawnApp.AppVersionNumber ?? string.Empty; } catch { fp.GameVersion = string.Empty; }
			fp.BaseContentVersion = BaseContentVersion;
			try
			{
				IReadOnlyList<ModInfo> loaded = ModLoader.LoadedMods;
				for (int i = 0; loaded != null && i < loaded.Count; i++)
				{
					ModInfo mod = loaded[i];
					if (mod == null || string.IsNullOrEmpty(mod.Id) || !IsGameplayRelevant(mod)) continue;
					ModFingerprintEntry e = new ModFingerprintEntry();
					e.Id = mod.Id;
					e.Version = string.IsNullOrEmpty(mod.Version) ? "0.0.0" : mod.Version;
					e.Digest = ComputeModDigest(mod);
					string dir = !string.IsNullOrEmpty(mod.Directory) ? mod.Directory : ModLoader.GetModDirectory(mod.Id);
					e.Kind = !string.IsNullOrEmpty(dir) && ModLoader.IsCodeLessMod(mod, dir) ? "data" : "code";
					fp.Entries.Add(e);
					if (fp.Entries.Count >= MaxEntries) break;
				}
			}
			catch { }
			fp.Hash = ComputeHash(fp);
			return fp;
		}

		private static string ComputeHash(ModContentFingerprint theFingerprint)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("pvz-save-fingerprint-v1\n");
			sb.Append(theFingerprint.Protocol).Append('\n');
			sb.Append(theFingerprint.GameVersion).Append('\n');
			sb.Append(theFingerprint.BaseContentVersion).Append('\n');
			for (int i = 0; i < theFingerprint.Entries.Count; i++)
			{
				ModFingerprintEntry e = theFingerprint.Entries[i];
				sb.Append(e.Id).Append('|').Append(e.Version).Append('|').Append(e.Kind).Append('|').Append(e.Digest).Append('\n');
			}
			return ModContentHasher.HashPrefix + ModContentHasher.Sha256Hex(Encoding.UTF8.GetBytes(sb.ToString()));
		}

		// ---------------- 比较 ----------------

		/// <summary>比较存档指纹与当前指纹。相同返回 true；否则给出明确差异说明。</summary>
		public static bool Compare(ModContentFingerprint theSaved, ModContentFingerprint theCurrent, out string theDetail)
		{
			theDetail = null;
			if (theSaved == null || theCurrent == null) return true;
			if (!string.Equals(theSaved.Hash, theCurrent.Hash, StringComparison.OrdinalIgnoreCase))
			{
				theDetail = DescribeDiff(theSaved, theCurrent);
				return false;
			}
			// 哈希相同仍逐项确认协议/版本字段（防御哈希碰撞/手工拼装的指纹）
			if (!string.Equals(theSaved.Protocol, theCurrent.Protocol, StringComparison.Ordinal) ||
				!string.Equals(theSaved.BaseContentVersion, theCurrent.BaseContentVersion, StringComparison.Ordinal) ||
				!string.Equals(theSaved.GameVersion, theCurrent.GameVersion, StringComparison.Ordinal))
			{
				theDetail = DescribeDiff(theSaved, theCurrent);
				return false;
			}
			return true;
		}

		public static string DescribeDiff(ModContentFingerprint theSaved, ModContentFingerprint theCurrent)
		{
			List<string> lines = new List<string>();
			if (!string.Equals(theSaved.Protocol, theCurrent.Protocol, StringComparison.Ordinal))
				lines.Add("存档协议 " + theSaved.Protocol + " ≠ 当前 " + theCurrent.Protocol);
			if (!string.Equals(theSaved.GameVersion, theCurrent.GameVersion, StringComparison.Ordinal))
				lines.Add("游戏版本 " + (string.IsNullOrEmpty(theSaved.GameVersion) ? "?" : theSaved.GameVersion) + " ≠ 当前 " + theCurrent.GameVersion);
			if (!string.Equals(theSaved.BaseContentVersion, theCurrent.BaseContentVersion, StringComparison.Ordinal))
				lines.Add("基础内容版本 " + theSaved.BaseContentVersion + " ≠ 当前 " + theCurrent.BaseContentVersion);
			Dictionary<string, ModFingerprintEntry> oldById = new Dictionary<string, ModFingerprintEntry>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < theSaved.Entries.Count; i++) oldById[theSaved.Entries[i].Id] = theSaved.Entries[i];
			Dictionary<string, ModFingerprintEntry> newById = new Dictionary<string, ModFingerprintEntry>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < theCurrent.Entries.Count; i++) newById[theCurrent.Entries[i].Id] = theCurrent.Entries[i];
			List<string> added = new List<string>(), removed = new List<string>(), changed = new List<string>();
			foreach (ModFingerprintEntry e in theCurrent.Entries)
			{
				ModFingerprintEntry old;
				if (!oldById.TryGetValue(e.Id, out old)) added.Add(e.Id + "@" + e.Version);
				else if (!string.Equals(old.Version, e.Version, StringComparison.OrdinalIgnoreCase) || !string.Equals(old.Digest, e.Digest, StringComparison.OrdinalIgnoreCase) || !string.Equals(old.Kind, e.Kind, StringComparison.OrdinalIgnoreCase))
					changed.Add(e.Id + " (" + old.Version + "→" + e.Version + ", 内容已变)");
			}
			foreach (ModFingerprintEntry e in theSaved.Entries)
				if (!newById.ContainsKey(e.Id)) removed.Add(e.Id + "@" + e.Version);
			if (added.Count > 0) lines.Add("新增玩法 MOD: " + string.Join(", ", added.ToArray()));
			if (removed.Count > 0) lines.Add("移除玩法 MOD: " + string.Join(", ", removed.ToArray()));
			if (changed.Count > 0) lines.Add("玩法 MOD 变更: " + string.Join(", ", changed.ToArray()));
			// 顺序比较（仅比较共同存在的条目顺序）
			List<string> oldOrder = new List<string>();
			for (int i = 0; i < theSaved.Entries.Count; i++) if (newById.ContainsKey(theSaved.Entries[i].Id)) oldOrder.Add(theSaved.Entries[i].Id);
			List<string> newOrder = new List<string>();
			for (int i = 0; i < theCurrent.Entries.Count; i++) if (oldById.ContainsKey(theCurrent.Entries[i].Id)) newOrder.Add(theCurrent.Entries[i].Id);
			if (!oldOrder.SequenceEqual(newOrder, StringComparer.OrdinalIgnoreCase))
				lines.Add("玩法 MOD 加载顺序变化: " + string.Join(" → ", oldOrder.ToArray()) + " 变为 " + string.Join(" → ", newOrder.ToArray()));
			if (lines.Count == 0)
			{
				lines.Add("存档: " + theSaved.Protocol + " / 游戏 " + theSaved.GameVersion + " / 基础内容 " + theSaved.BaseContentVersion + " / " + theSaved.DescribeEntries());
				lines.Add("当前: " + theCurrent.Protocol + " / 游戏 " + theCurrent.GameVersion + " / 基础内容 " + theCurrent.BaseContentVersion + " / " + theCurrent.DescribeEntries());
			}
			return string.Join("；", lines.ToArray());
		}

		/// <summary>读档时校验指纹：旧存档（无指纹）按兼容处理；不一致返回 false 并记录失败原因。</summary>
		public static bool ValidateLoaded(ModContentFingerprint theSaved, Action<string> theLog)
		{
			if (theSaved == null)
			{
				if (theLog != null) theLog("旧存档未记录内容指纹，按兼容方式读取");
				return true;
			}
			ModContentFingerprint current = ComputeCurrent();
			string detail;
			if (Compare(theSaved, current, out detail)) return true;
			string msg = "存档内容与当前 MOD 不一致，无法继续游戏：" + detail;
			sLastFailureDetail = detail;
			if (theLog != null) theLog(msg);
			try { ModSavePersistence.Log(msg); } catch { }
			return false;
		}

		// ---------------- 序列化（存档段 v7 指纹块） ----------------

		/// <summary>序列化为紧凑 JSON 字符串（供 ModSavePersistence 以字符串写入存档段）。</summary>
		public static string Serialize(ModContentFingerprint theFingerprint)
		{
			if (theFingerprint == null) return string.Empty;
			JObject o = new JObject();
			o["protocol"] = theFingerprint.Protocol ?? string.Empty;
			o["gameVersion"] = theFingerprint.GameVersion ?? string.Empty;
			o["baseContentVersion"] = theFingerprint.BaseContentVersion ?? string.Empty;
			o["hash"] = theFingerprint.Hash ?? string.Empty;
			JArray mods = new JArray();
			for (int i = 0; i < theFingerprint.Entries.Count; i++)
			{
				ModFingerprintEntry e = theFingerprint.Entries[i];
				JObject m = new JObject();
				m["id"] = e.Id ?? string.Empty;
				m["version"] = e.Version ?? string.Empty;
				m["digest"] = e.Digest ?? string.Empty;
				m["kind"] = e.Kind ?? "code";
				mods.Add(m);
			}
			o["mods"] = mods;
			return o.ToString(Newtonsoft.Json.Formatting.None);
		}

		/// <summary>从存档段读取的字符串还原指纹；空/损坏返回 null。</summary>
		public static ModContentFingerprint Deserialize(string theJson)
		{
			if (string.IsNullOrWhiteSpace(theJson)) return null;
			try
			{
				JObject o = JObject.Parse(theJson);
				ModContentFingerprint fp = new ModContentFingerprint();
				fp.Protocol = (string)o["protocol"] ?? string.Empty;
				fp.GameVersion = (string)o["gameVersion"] ?? string.Empty;
				fp.BaseContentVersion = (string)o["baseContentVersion"] ?? string.Empty;
				fp.Hash = (string)o["hash"] ?? string.Empty;
				JArray mods = o["mods"] as JArray;
				if (mods != null)
				{
					for (int i = 0; i < mods.Count && i < MaxEntries; i++)
					{
						JObject m = mods[i] as JObject;
						if (m == null) continue;
						ModFingerprintEntry e = new ModFingerprintEntry();
						e.Id = (string)m["id"] ?? string.Empty;
						e.Version = (string)m["version"] ?? string.Empty;
						e.Digest = (string)m["digest"] ?? string.Empty;
						e.Kind = (string)m["kind"] ?? "code";
						fp.Entries.Add(e);
					}
				}
				return fp;
			}
			catch
			{
				return null;
			}
		}
	}
}
