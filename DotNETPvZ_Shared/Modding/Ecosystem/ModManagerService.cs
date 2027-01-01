// ============================================================================
// 模组生态 A-04 / A-05 / A-06：MOD 管理器服务（无 UI 依赖，可在 --mod-verify 中测试）
//
// * 扫描 Mods/<dir>/mod.json（含错误清单）、Mods/Import/*.zip、Mods/.manager/ 下的：
//     - mod_profiles.json  玩家档案：每个档案保存已安装 MOD 的 id/version/contentHash/kind/启用/顺序
//     - pending.json       待应用操作队列（导入/更新/卸载/启停/移动/切换档案）；应用失败保留可重试
//     - archives/<id>/<hash>.zip  按 ID + 内容哈希共享存储的归档
// * 首次运行（无 mod_profiles.json）时从现有 Mods/*/mod.json 的 enabled/order 迁移为 "default" 档案，旧行为不突变。
// * 应用操作直接写盘（mod.json 的 enabled/order 并重算 contentHash）；
//   游戏内管理器应用后调用 ModHotReloader.HotRestart 热重启 MOD 运行时使其立即生效
//   （共享契约 MOD 变更无法在运行中替换，降级为需完整重启并由管理器提示）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public sealed class ModManagerEntry
	{
		public string Id = string.Empty;
		public string Name = string.Empty;
		public string Version = string.Empty;
		public string Author = string.Empty;
		public string Description = string.Empty;
		/// <summary>Mods/ 下的目录名（仅磁盘目录 MOD 有值）。</summary>
		public string Directory = string.Empty;
		public bool Enabled = true;
		public int Order;
		public string ContentHash = string.Empty;
		public string Kind = "code";
		public bool InstalledOnDisk;
		public string ArchivePath = string.Empty;
		public string Error = string.Empty;
		public int PendingOps;

		public string StatusLabel()
		{
			if (!string.IsNullOrEmpty(this.Error)) return "[错误]";
			if (!this.InstalledOnDisk) return "[仅档案]";
			return this.Enabled ? "[已启用]" : "[已停用]";
		}

		public string ToLine()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append(this.StatusLabel()).Append(' ').Append(string.IsNullOrEmpty(this.Name) ? this.Id : this.Name);
			sb.Append(" v").Append(this.Version).Append(" (").Append(this.Id).Append(")");
			sb.Append(" 作者=").Append(string.IsNullOrEmpty(this.Author) ? "未知" : this.Author);
			sb.Append(" 顺序=").Append(this.Order);
			if (!string.IsNullOrEmpty(this.Kind)) sb.Append(" 类型=").Append(this.Kind);
			if (this.PendingOps > 0) sb.Append(" [待应用 ").Append(this.PendingOps).Append(" 项]");
			if (!string.IsNullOrEmpty(this.Error)) sb.Append(" [").Append(this.Error).Append("]");
			return sb.ToString();
		}
	}

	public sealed class ModManagerProfileMod
	{
		public string Id = string.Empty;
		public string Version = string.Empty;
		public string ContentHash = string.Empty;
		public string Kind = "code";
		public bool Enabled = true;
		public int Order;
		public string Directory = string.Empty;
	}

	public sealed class ModManagerProfile
	{
		public string Name = string.Empty;
		public readonly List<ModManagerProfileMod> Mods = new List<ModManagerProfileMod>();

		public ModManagerProfileMod Find(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return null;
			for (int i = 0; i < this.Mods.Count; i++)
				if (this.Mods[i] != null && string.Equals(this.Mods[i].Id, theId, StringComparison.OrdinalIgnoreCase)) return this.Mods[i];
			return null;
		}
	}

	public sealed class ModManagerPendingOp
	{
		public string Op = string.Empty; // import / uninstall / enable / disable / move_up / move_down / profile_switch
		public string ModId = string.Empty;
		public string ZipPath = string.Empty;
		public bool Update;
		public string Profile = string.Empty;
		public string CreatedAt = string.Empty;
		public string LastError = string.Empty;

		public string Describe()
		{
			switch (this.Op)
			{
				case "import": return (this.Update ? "更新 " : "导入 ") + Path.GetFileName(this.ZipPath ?? string.Empty);
				case "uninstall": return "卸载 " + this.ModId;
				case "enable": return "启用 " + this.ModId;
				case "disable": return "停用 " + this.ModId;
				case "move_up": return "上移 " + this.ModId;
				case "move_down": return "下移 " + this.ModId;
				case "profile_switch": return "切换档案 → " + this.Profile;
				default: return this.Op + " " + this.ModId;
			}
		}
	}

	public sealed class ModManagerApplyReport
	{
		public readonly List<string> Applied = new List<string>();
		public readonly List<string> Failed = new List<string>();
		public readonly List<string> Warnings = new List<string>();
		public bool Ok { get { return this.Failed.Count == 0; } }
		public string Text { get; set; }

		public string BuildText()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append(this.Failed.Count == 0 ? "应用完成" : "应用完成（有失败项，已保留在待应用队列）");
			sb.Append("：成功 ").Append(this.Applied.Count).Append(" 项，失败 ").Append(this.Failed.Count).Append(" 项");
			foreach (string s in this.Applied) sb.Append("\n[成功] ").Append(s);
			foreach (string s in this.Failed) sb.Append("\n[失败] ").Append(s);
			foreach (string s in this.Warnings) sb.Append("\n[提示] ").Append(s);
			this.Text = sb.ToString();
			return this.Text;
		}
	}

	public sealed class ModManagerSnapshot
	{
		public string ActiveProfile = "default";
		public readonly List<string> Profiles = new List<string>();
		public readonly List<ModManagerEntry> Entries = new List<ModManagerEntry>();
		public readonly List<ModManagerPendingOp> Pending = new List<ModManagerPendingOp>();
		public readonly List<string> ImportCandidates = new List<string>();
		public readonly List<string> LoadErrors = new List<string>();
	}

	public static class ModManagerService
	{
		private const string ProfilesFileName = "mod_profiles.json";
		private const string PendingFileName = "pending.json";
		private const string ArchivesDirName = "archives";
		private const string ImportDirName = "Import";
		public const string DefaultProfileName = "default";

		/// <summary>测试/无头调用可覆盖游戏根目录（默认 AppDomain.CurrentDomain.BaseDirectory）。</summary>
		public static string BaseDirectoryOverride;

		public static string ResolveBaseDirectory(string theBaseDir = null)
		{
			if (!string.IsNullOrEmpty(theBaseDir)) return theBaseDir;
			if (!string.IsNullOrEmpty(BaseDirectoryOverride)) return BaseDirectoryOverride;
			return AppDomain.CurrentDomain.BaseDirectory;
		}

		public static string GetModsDirectory(string theBaseDir = null)
		{
			return Path.Combine(ResolveBaseDirectory(theBaseDir), "Mods");
		}

		public static string GetManagerDirectory(string theBaseDir = null)
		{
			return Path.Combine(GetModsDirectory(theBaseDir), ".manager");
		}

		public static string GetImportDirectory(string theBaseDir = null)
		{
			return Path.Combine(GetModsDirectory(theBaseDir), ImportDirName);
		}

		public static string GetArchivesDirectory(string theBaseDir = null)
		{
			return Path.Combine(GetManagerDirectory(theBaseDir), ArchivesDirName);
		}

		// ================= 扫描 =================

		public static ModManagerSnapshot Scan(string theBaseDir = null)
		{
			string baseDir = ResolveBaseDirectory(theBaseDir);
			ModManagerSnapshot snap = new ModManagerSnapshot();
			string modsDir = GetModsDirectory(baseDir);
			try { Directory.CreateDirectory(modsDir); } catch { }
			// 启动加载错误（来自 mods_log 同源的 ModLoader.LastLoadErrors）
			try
			{
				foreach (string err in ModLoader.LastLoadErrors) if (!string.IsNullOrEmpty(err)) snap.LoadErrors.Add(err);
			}
			catch { }

			List<string> profileErrors;
			ProfileStore store = LoadProfiles(baseDir, true, out profileErrors);
			foreach (string e in profileErrors) snap.LoadErrors.Add(e);
			snap.ActiveProfile = store.ActiveProfile;
			foreach (ModManagerProfile p in store.Profiles) snap.Profiles.Add(p.Name);

			List<ModManagerEntry> diskEntries = ScanDiskEntries(baseDir);
			ModManagerProfile active = store.Find(store.ActiveProfile);
			HashSet<string> diskIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (ModManagerEntry e in diskEntries)
			{
				diskIds.Add(e.Id);
				// 将启动加载报错归属到对应 MOD
				if (string.IsNullOrEmpty(e.Error))
				{
					foreach (string loadErr in snap.LoadErrors)
					{
						if (loadErr.StartsWith(e.Id + ":", StringComparison.OrdinalIgnoreCase) || loadErr.StartsWith(e.Directory + ":", StringComparison.OrdinalIgnoreCase))
						{ e.Error = loadErr; break; }
					}
				}
				// 档案与磁盘不一致时以磁盘实际 enabled/order 为准（旧行为不突变）
				if (active != null)
				{
					ModManagerProfileMod pm = active.Find(e.Id);
					if (pm != null)
					{
						pm.Version = e.Version; pm.ContentHash = e.ContentHash; pm.Kind = e.Kind; pm.Directory = e.Directory;
					}
				}
				snap.Entries.Add(e);
			}
			// 档案中引用但磁盘缺失的条目（仅显示，切换档案应用时可从归档恢复）
			if (active != null)
			{
				foreach (ModManagerProfileMod pm in active.Mods)
				{
					if (pm == null || string.IsNullOrEmpty(pm.Id) || diskIds.Contains(pm.Id)) continue;
					ModManagerEntry e = new ModManagerEntry();
					e.Id = pm.Id; e.Name = pm.Id; e.Version = pm.Version; e.Enabled = pm.Enabled; e.Order = pm.Order;
					e.ContentHash = pm.ContentHash; e.Kind = pm.Kind; e.InstalledOnDisk = false;
					e.ArchivePath = FindArchiveFile(baseDir, pm.Id, pm.ContentHash) ?? string.Empty;
					if (string.IsNullOrEmpty(e.ArchivePath)) e.Error = "档案已记录但未安装且缺少归档";
					snap.Entries.Add(e);
				}
			}
			snap.Entries.Sort((a, b) => { int c = a.Order.CompareTo(b.Order); return c != 0 ? c : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase); });

			snap.Pending.AddRange(LoadPending(baseDir));
			foreach (ModManagerPendingOp op in snap.Pending)
			{
				if (string.IsNullOrEmpty(op.ModId)) continue;
				foreach (ModManagerEntry e in snap.Entries)
					if (string.Equals(e.Id, op.ModId, StringComparison.OrdinalIgnoreCase)) e.PendingOps++;
			}
			try
			{
				string importDir = GetImportDirectory(baseDir);
				if (Directory.Exists(importDir))
				{
					foreach (string zip in Directory.GetFiles(importDir, "*.zip")) snap.ImportCandidates.Add(zip);
					snap.ImportCandidates.Sort(StringComparer.OrdinalIgnoreCase);
				}
			}
			catch { }
			return snap;
		}

		/// <summary>读取 Mods/ 下所有含 mod.json 的目录；清单损坏时返回带 Error 的条目（不抛出）。</summary>
		public static List<ModManagerEntry> ScanDiskEntries(string theBaseDir)
		{
			List<ModManagerEntry> list = new List<ModManagerEntry>();
			string modsDir = GetModsDirectory(theBaseDir);
			if (!Directory.Exists(modsDir)) return list;
			string[] dirs;
			try { dirs = Directory.GetDirectories(modsDir); }
			catch { return list; }
			Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
			Dictionary<string, int> idCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (string fullDir in dirs)
			{
				string dirName = Path.GetFileName(fullDir);
				if (dirName.StartsWith(".", StringComparison.Ordinal)) continue;
				string manifestPath = Path.Combine(fullDir, "mod.json");
				if (!File.Exists(manifestPath)) continue;
				ModManagerEntry entry = new ModManagerEntry { Directory = dirName, InstalledOnDisk = true };
				try
				{
					JObject root = JObject.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
					string id = (string)root["id"];
					if (string.IsNullOrEmpty(id)) id = dirName;
					entry.Id = id;
					entry.Name = (string)root["name"] ?? id;
					entry.Version = (string)root["version"] ?? "0.0.0";
					entry.Author = (string)root["author"] ?? string.Empty;
					entry.Description = (string)root["description"] ?? string.Empty;
					JToken order = root["order"]; entry.Order = order != null ? order.Value<int>() : 0;
					JToken enabled = root["enabled"]; entry.Enabled = enabled == null || enabled.Value<bool>();
					ModInfo info = BuildModInfo(root, entry.Id, entry.Version, fullDir);
					entry.ContentHash = ModSaveContentFingerprint.ComputeModDigest(info);
					entry.Kind = DetermineKind(root, fullDir);
					int count;
					idCounts.TryGetValue(entry.Id, out count);
					idCounts[entry.Id] = count + 1;
					if (count > 0) entry.Error = "MOD id 重复，加载器将拒载全部重复项";
				}
				catch (Exception ex)
				{
					entry.Id = dirName; entry.Name = dirName; entry.Enabled = false;
					entry.Error = "mod.json 解析失败: " + ex.Message;
				}
				list.Add(entry);
			}
			return list;
		}

		private static ModInfo BuildModInfo(JObject root, string id, string version, string fullDir)
		{
			ModInfo info = new ModInfo();
			info.Id = id;
			info.Version = version;
			info.Directory = fullDir;
			info.Assembly = (string)root["assembly"];
			if (string.IsNullOrEmpty(info.Assembly)) info.Assembly = (string)root["entry"];
			string contentFile = (string)root["content"];
			info.ContentFile = string.IsNullOrEmpty(contentFile) ? null : contentFile.Replace('\\', '/');
			string contentHash = (string)root["contentHash"];
			info.ContentHash = string.IsNullOrEmpty(contentHash) ? null : contentHash.Trim();
			return info;
		}

		private static string DetermineKind(JObject root, string fullDir)
		{
			bool hasCode = false;
			try
			{
				string declared = (string)root["assembly"];
				if (string.IsNullOrEmpty(declared)) declared = (string)root["entry"];
				if (!string.IsNullOrEmpty(declared)) hasCode = true;
				else
				{
					foreach (string f in Directory.GetFiles(fullDir, "*.dll"))
					{
						string n = Path.GetFileName(f);
						if (n.Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase) || n.StartsWith("0_", StringComparison.Ordinal)) continue;
						hasCode = true; break;
					}
				}
			}
			catch { }
			bool hasData = false;
			try
			{
				string contentRel = (string)root["content"];
				if (string.IsNullOrEmpty(contentRel)) contentRel = ModManifestSchema.DefaultContentFile;
				hasData = File.Exists(Path.Combine(fullDir, contentRel.Replace('/', Path.DirectorySeparatorChar)));
			}
			catch { }
			if (hasCode && hasData) return "hybrid";
			if (hasCode) return "code";
			if (hasData) return "data";
			return "resource";
		}

		// ================= 档案读写 =================

		private sealed class ProfileStore
		{
			public string ActiveProfile = DefaultProfileName;
			public readonly List<ModManagerProfile> Profiles = new List<ModManagerProfile>();

			public ModManagerProfile Find(string theName)
			{
				if (string.IsNullOrEmpty(theName)) return null;
				for (int i = 0; i < this.Profiles.Count; i++)
					if (string.Equals(this.Profiles[i].Name, theName, StringComparison.OrdinalIgnoreCase)) return this.Profiles[i];
				return null;
			}

			public ModManagerProfile Ensure(string theName)
			{
				ModManagerProfile p = this.Find(theName);
				if (p != null) return p;
				p = new ModManagerProfile { Name = string.IsNullOrEmpty(theName) ? DefaultProfileName : theName };
				this.Profiles.Add(p);
				return p;
			}
		}

		private static string ProfilesPath(string baseDir) { return Path.Combine(GetManagerDirectory(baseDir), ProfilesFileName); }
		private static string PendingPath(string baseDir) { return Path.Combine(GetManagerDirectory(baseDir), PendingFileName); }

		private static ProfileStore LoadProfiles(string baseDir, bool migrateIfMissing, out List<string> errors)
		{
			errors = new List<string>();
			string path = ProfilesPath(baseDir);
			ProfileStore store = null;
			if (File.Exists(path))
			{
				try { store = ParseProfiles(File.ReadAllText(path, Encoding.UTF8)); }
				catch (Exception ex) { errors.Add("mod_profiles.json 解析失败（将按目录 MOD 迁移）：" + ex.Message); }
			}
			if (store == null)
			{
				store = new ProfileStore();
				store.ActiveProfile = DefaultProfileName;
				if (migrateIfMissing)
				{
					// 首次迁移：现有目录 MOD 的 enabled/order 作为 default 档案来源，旧行为不突变。
					ModManagerProfile def = store.Ensure(DefaultProfileName);
					foreach (ModManagerEntry e in ScanDiskEntries(baseDir))
					{
						if (!string.IsNullOrEmpty(e.Error)) continue;
						ModManagerProfileMod pm = new ModManagerProfileMod();
						pm.Id = e.Id; pm.Version = e.Version; pm.ContentHash = e.ContentHash; pm.Kind = e.Kind;
						pm.Enabled = e.Enabled; pm.Order = e.Order; pm.Directory = e.Directory;
						def.Mods.Add(pm);
					}
				}
				else
				{
					store.Ensure(DefaultProfileName);
				}
				try { SaveProfiles(baseDir, store); } catch (Exception ex) { errors.Add("写入 mod_profiles.json 失败: " + ex.Message); }
			}
			if (store.Profiles.Count == 0) store.Ensure(DefaultProfileName);
			if (string.IsNullOrEmpty(store.ActiveProfile) || store.Find(store.ActiveProfile) == null) store.ActiveProfile = store.Profiles[0].Name;
			return store;
		}

		private static ProfileStore ParseProfiles(string theJson)
		{
			JObject root = JObject.Parse(theJson);
			ProfileStore store = new ProfileStore();
			store.ActiveProfile = (string)root["activeProfile"] ?? DefaultProfileName;
			JObject profiles = root["profiles"] as JObject;
			if (profiles != null)
			{
				foreach (JProperty p in profiles.Properties())
				{
					ModManagerProfile prof = new ModManagerProfile { Name = p.Name };
					JArray mods = (p.Value as JObject)?["mods"] as JArray;
					if (mods == null && p.Value is JArray direct) mods = direct;
					if (mods != null)
					{
						foreach (JToken item in mods)
						{
							JObject m = item as JObject;
							if (m == null) continue;
							string id = (string)m["id"];
							if (string.IsNullOrEmpty(id)) continue;
							ModManagerProfileMod pm = new ModManagerProfileMod();
							pm.Id = id;
							pm.Version = (string)m["version"] ?? "0.0.0";
							pm.ContentHash = (string)m["contentHash"] ?? string.Empty;
							pm.Kind = (string)m["kind"] ?? "code";
							JToken en = m["enabled"]; pm.Enabled = en == null || en.Value<bool>();
							JToken ord = m["order"]; pm.Order = ord != null ? ord.Value<int>() : 0;
							pm.Directory = (string)m["directory"] ?? string.Empty;
							prof.Mods.Add(pm);
						}
					}
					store.Profiles.Add(prof);
				}
			}
			return store;
		}

		private static void SaveProfiles(string baseDir, ProfileStore theStore)
		{
			string dir = GetManagerDirectory(baseDir);
			Directory.CreateDirectory(dir);
			JObject root = new JObject();
			root["schemaVersion"] = 1;
			root["activeProfile"] = theStore.ActiveProfile ?? DefaultProfileName;
			JObject profiles = new JObject();
			foreach (ModManagerProfile prof in theStore.Profiles)
			{
				JArray mods = new JArray();
				foreach (ModManagerProfileMod pm in prof.Mods.OrderBy(m => m.Order).ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
				{
					JObject m = new JObject();
					m["id"] = pm.Id; m["version"] = pm.Version ?? "0.0.0"; m["contentHash"] = pm.ContentHash ?? string.Empty;
					m["kind"] = pm.Kind ?? "code"; m["enabled"] = pm.Enabled; m["order"] = pm.Order;
					if (!string.IsNullOrEmpty(pm.Directory)) m["directory"] = pm.Directory;
					mods.Add(m);
				}
				JObject po = new JObject();
				po["mods"] = mods;
				profiles[prof.Name] = po;
			}
			root["profiles"] = profiles;
			File.WriteAllText(ProfilesPath(baseDir), root.ToString(Formatting.Indented).Replace("\r\n", "\n"), new UTF8Encoding(false));
		}

		private static List<ModManagerPendingOp> LoadPending(string baseDir)
		{
			List<ModManagerPendingOp> list = new List<ModManagerPendingOp>();
			string path = PendingPath(baseDir);
			if (!File.Exists(path)) return list;
			try
			{
				JObject root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
				JArray ops = root["ops"] as JArray;
				if (ops == null) return list;
				foreach (JToken t in ops)
				{
					JObject o = t as JObject;
					if (o == null) continue;
					ModManagerPendingOp op = new ModManagerPendingOp();
					op.Op = (string)o["op"] ?? string.Empty;
					op.ModId = (string)o["modId"] ?? string.Empty;
					op.ZipPath = (string)o["zipPath"] ?? string.Empty;
					JToken up = o["update"]; op.Update = up != null && up.Value<bool>();
					op.Profile = (string)o["profile"] ?? string.Empty;
					op.CreatedAt = (string)o["createdAt"] ?? string.Empty;
					op.LastError = (string)o["lastError"] ?? string.Empty;
					if (!string.IsNullOrEmpty(op.Op)) list.Add(op);
				}
			}
			catch { }
			return list;
		}

		private static void SavePending(string baseDir, List<ModManagerPendingOp> theOps)
		{
			string dir = GetManagerDirectory(baseDir);
			Directory.CreateDirectory(dir);
			JObject root = new JObject();
			root["schemaVersion"] = 1;
			JArray ops = new JArray();
			foreach (ModManagerPendingOp op in theOps)
			{
				JObject o = new JObject();
				o["op"] = op.Op; o["modId"] = op.ModId ?? string.Empty;
				if (!string.IsNullOrEmpty(op.ZipPath)) o["zipPath"] = op.ZipPath;
				if (op.Update) o["update"] = true;
				if (!string.IsNullOrEmpty(op.Profile)) o["profile"] = op.Profile;
				if (!string.IsNullOrEmpty(op.CreatedAt)) o["createdAt"] = op.CreatedAt;
				if (!string.IsNullOrEmpty(op.LastError)) o["lastError"] = op.LastError;
				ops.Add(o);
			}
			root["ops"] = ops;
			File.WriteAllText(PendingPath(baseDir), root.ToString(Formatting.Indented).Replace("\r\n", "\n"), new UTF8Encoding(false));
		}

		// ================= 待应用队列 =================

		private static ModManagerPendingOp AppendPending(string baseDir, ModManagerPendingOp theOp)
		{
			List<ModManagerPendingOp> ops = LoadPending(baseDir);
			theOp.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
			ops.Add(theOp);
			SavePending(baseDir, ops);
			return theOp;
		}

		public static ModManagerPendingOp QueueImport(string theZipPath, bool theUpdate, string theBaseDir = null)
		{
			return AppendPending(ResolveBaseDirectory(theBaseDir), new ModManagerPendingOp { Op = "import", ZipPath = Path.GetFullPath(theZipPath), Update = theUpdate });
		}

		public static ModManagerPendingOp QueueUninstall(string theModId, string theBaseDir = null)
		{
			return AppendPending(ResolveBaseDirectory(theBaseDir), new ModManagerPendingOp { Op = "uninstall", ModId = (theModId ?? string.Empty).Trim() });
		}

		public static ModManagerPendingOp QueueEnable(string theModId, bool theEnabled, string theBaseDir = null)
		{
			return AppendPending(ResolveBaseDirectory(theBaseDir), new ModManagerPendingOp { Op = theEnabled ? "enable" : "disable", ModId = (theModId ?? string.Empty).Trim() });
		}

		public static ModManagerPendingOp QueueMove(string theModId, int theDelta, string theBaseDir = null)
		{
			return AppendPending(ResolveBaseDirectory(theBaseDir), new ModManagerPendingOp { Op = theDelta < 0 ? "move_up" : "move_down", ModId = (theModId ?? string.Empty).Trim() });
		}

		public static ModManagerPendingOp QueueProfileSwitch(string theProfileName, string theBaseDir = null)
		{
			return AppendPending(ResolveBaseDirectory(theBaseDir), new ModManagerPendingOp { Op = "profile_switch", Profile = (theProfileName ?? string.Empty).Trim() });
		}

		/// <summary>新建档案；cloneFromActive 时复制当前档案的 MOD 列表（同一批 MOD 不同启用/顺序组合）。</summary>
		public static bool CreateProfile(string theName, bool theCloneFromActive, string theBaseDir, out string theError)
		{
			theError = null;
			string name = (theName ?? string.Empty).Trim();
			if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0) { theError = "档案名非法"; return false; }
			ProfileStore store = LoadProfiles(theBaseDir, true, out _);
			if (store.Find(name) != null) { theError = "档案已存在: " + name; return false; }
			ModManagerProfile prof = store.Ensure(name);
			if (theCloneFromActive)
			{
				ModManagerProfile active = store.Find(store.ActiveProfile);
				if (active != null)
				{
					foreach (ModManagerProfileMod pm in active.Mods)
					{
						prof.Mods.Add(new ModManagerProfileMod { Id = pm.Id, Version = pm.Version, ContentHash = pm.ContentHash, Kind = pm.Kind, Enabled = pm.Enabled, Order = pm.Order, Directory = pm.Directory });
					}
				}
			}
			SaveProfiles(theBaseDir, store);
			return true;
		}

		public static bool DeleteProfile(string theName, string theBaseDir, out string theError)
		{
			theError = null;
			string name = (theName ?? string.Empty).Trim();
			ProfileStore store = LoadProfiles(theBaseDir, true, out _);
			ModManagerProfile prof = store.Find(name);
			if (prof == null) { theError = "档案不存在: " + name; return false; }
			if (store.Profiles.Count <= 1) { theError = "至少保留一个档案"; return false; }
			store.Profiles.Remove(prof);
			if (string.Equals(store.ActiveProfile, name, StringComparison.OrdinalIgnoreCase)) store.ActiveProfile = store.Profiles[0].Name;
			SaveProfiles(theBaseDir, store);
			PruneUnreferencedArchives(theBaseDir, store);
			return true;
		}

		/// <summary>执行待应用队列；成功项移出队列，失败项保留（带 LastError）以便重试。</summary>
		public static ModManagerApplyReport ApplyPending(string theBaseDir = null)
		{
			string baseDir = ResolveBaseDirectory(theBaseDir);
			ModManagerApplyReport report = new ModManagerApplyReport();
			List<ModManagerPendingOp> ops = LoadPending(baseDir);
			if (ops.Count == 0)
			{
				report.BuildText();
				return report;
			}
			ProfileStore store = LoadProfiles(baseDir, true, out _);
			List<ModManagerPendingOp> remaining = new List<ModManagerPendingOp>();
			foreach (ModManagerPendingOp op in ops)
			{
				string opError = null;
				try
				{
					if (ExecuteOp(baseDir, store, op, report.Warnings, out opError))
					{
						report.Applied.Add(op.Describe());
						try { SaveProfiles(baseDir, store); } catch (Exception ex) { report.Warnings.Add("保存档案失败: " + ex.Message); }
						continue;
					}
				}
				catch (Exception ex)
				{
					opError = ex.Message;
				}
				op.LastError = opError ?? "未知错误";
				report.Failed.Add(op.Describe() + ": " + op.LastError);
				remaining.Add(op);
			}
			SavePending(baseDir, remaining);
			try { SaveProfiles(baseDir, store); } catch { }
			// 清理未被任何档案引用的归档
			try { PruneUnreferencedArchives(baseDir, store); } catch { }
			report.BuildText();
			return report;
		}

		private static bool ExecuteOp(string baseDir, ProfileStore store, ModManagerPendingOp op, List<string> warnings, out string error)
		{
			error = null;
			ModManagerProfile active = store.Ensure(store.ActiveProfile);
			switch (op.Op)
			{
				case "import":
					return ExecuteImport(baseDir, store, active, op, warnings, out error);
				case "uninstall":
					return ExecuteUninstall(baseDir, store, active, op.ModId, out error);
				case "enable":
				case "disable":
				{
					ModManagerProfileMod pm = active.Find(op.ModId);
					if (pm == null) { error = "当前档案(" + active.Name + ")未包含 MOD: " + op.ModId; return false; }
					pm.Enabled = op.Op == "enable";
					string dir = ResolveInstalledDirectory(baseDir, active, pm);
					if (!string.IsNullOrEmpty(dir)) WriteManifestFlags(dir, pm.Enabled, null, out error);
					return true;
				}
				case "move_up":
				case "move_down":
				{
					ModManagerProfileMod pm = active.Find(op.ModId);
					if (pm == null) { error = "当前档案(" + active.Name + ")未包含 MOD: " + op.ModId; return false; }
					List<ModManagerProfileMod> ordered = active.Mods.OrderBy(m => m.Order).ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
					int idx = ordered.IndexOf(pm);
					int target = idx + (op.Op == "move_up" ? -1 : 1);
					if (idx >= 0 && target >= 0 && target < ordered.Count)
					{
						ordered[idx] = ordered[target];
						ordered[target] = pm;
						for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i * 10;
						foreach (ModManagerProfileMod m in ordered)
						{
							string d = ResolveInstalledDirectory(baseDir, active, m);
							if (!string.IsNullOrEmpty(d))
							{
								string werr;
								if (!WriteManifestFlags(d, null, m.Order, out werr)) warnings.Add("写入顺序失败 " + m.Id + ": " + werr);
							}
						}
					}
					return true;
				}
				case "profile_switch":
				{
					ModManagerProfile target = store.Find(op.Profile);
					if (target == null) { error = "档案不存在: " + op.Profile; return false; }
					store.ActiveProfile = target.Name;
					return SyncDiskToProfile(baseDir, store, target, warnings, out error);
				}
				default:
					error = "未知操作: " + op.Op;
					return false;
			}
		}

		// ================= 操作实现 =================

		private static bool ExecuteImport(string baseDir, ProfileStore store, ModManagerProfile active, ModManagerPendingOp op, List<string> warnings, out string error)
		{
			error = null;
			string zipPath = op.ZipPath;
			if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath)) { error = "ZIP 文件不存在: " + zipPath; return false; }
			// 依赖版本表：当前磁盘已安装 MOD + 各档案记录的版本
			Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (ModManagerProfile prof in store.Profiles)
				foreach (ModManagerProfileMod m in prof.Mods)
					if (!string.IsNullOrEmpty(m.Id)) known[m.Id] = string.IsNullOrEmpty(m.Version) ? "0.0.0" : m.Version;
			foreach (ModManagerEntry e in ScanDiskEntries(baseDir))
				if (!string.IsNullOrEmpty(e.Id) && string.IsNullOrEmpty(e.Error)) known[e.Id] = e.Version;
			ModPackageValidationOptions vopts = new ModPackageValidationOptions { KnownModVersions = known, CheckDeclaredHash = true };
			ModPackageReport vr = ModPackageValidator.ValidateZip(zipPath, vopts);
			if (!vr.Ok)
			{
				error = "包校验失败: " + string.Join("; ", vr.Errors.ToArray());
				return false;
			}
			if (string.IsNullOrEmpty(vr.Id) || vr.Id.IndexOfAny(new[] { '/', '\\', ':', '\0', ' ' }) >= 0) { error = "包清单 id 非法: " + vr.Id; return false; }
			ModManagerProfileMod existing = active.Find(vr.Id);
			if (existing != null && !op.Update)
			{
				error = "MOD 已安装: " + vr.Id + "（同 ID 更新请使用更新）";
				return false;
			}
			// 解压到临时目录并定位清单根（支持 ZIP 顶层直接是 mod.json 或单层文件夹）
			string tmpRoot = Path.Combine(GetManagerDirectory(baseDir), "tmp", Guid.NewGuid().ToString("N"));
			try
			{
				Directory.CreateDirectory(tmpRoot);
				ZipFile.ExtractToDirectory(zipPath, tmpRoot);
				string srcRoot = tmpRoot;
				if (!File.Exists(Path.Combine(srcRoot, "mod.json")))
				{
					string[] subs = Directory.GetDirectories(srcRoot);
					string found = subs.FirstOrDefault(d => File.Exists(Path.Combine(d, "mod.json")));
					if (found == null) { error = "ZIP 内未找到 mod.json"; return false; }
					srcRoot = found;
				}
				// 目标目录：已有同 id 目录则沿用其目录名，否则使用 Mods/<id>
				string existingDir = ResolveInstalledDirectory(baseDir, active, existing ?? new ModManagerProfileMod { Id = vr.Id });
				string targetDir = existingDir ?? Path.Combine(GetModsDirectory(baseDir), SanitizeDirectoryName(vr.Id));
				string modsRoot = Path.GetFullPath(GetModsDirectory(baseDir)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
				string targetFull = Path.GetFullPath(targetDir);
				if (!targetFull.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase)) { error = "目标目录越出 Mods/: " + targetFull; return false; }
				if (Directory.Exists(targetFull)) SafeDeleteDirectory(targetFull, modsRoot);
				CopyDirectory(srcRoot, targetFull);
				string dirName = Path.GetFileName(targetFull);
				// 归档：按 ID + 内容哈希共享存储
				string hash = vr.ContentHash;
				SaveArchive(baseDir, vr.Id, hash, zipPath);
				// 更新当前档案条目
				if (existing == null)
				{
					existing = new ModManagerProfileMod { Id = vr.Id, Enabled = true, Order = active.Mods.Count == 0 ? 0 : active.Mods.Max(m => m.Order) + 10 };
					active.Mods.Add(existing);
				}
				existing.Version = vr.Version;
				existing.ContentHash = hash;
				existing.Kind = vr.Kind;
				existing.Directory = dirName;
				string flagError;
				if (!WriteManifestFlags(targetFull, existing.Enabled, existing.Order, out flagError))
				{
					warnings.Add("写入 enabled/order 失败（" + vr.Id + "）: " + flagError);
					// 重新读取重算后的 contentHash，保持档案与磁盘一致
				}
				ModManagerEntry refreshed = ScanDiskEntries(baseDir).FirstOrDefault(e => string.Equals(e.Directory, dirName, StringComparison.OrdinalIgnoreCase));
				if (refreshed != null)
				{
					existing.ContentHash = refreshed.ContentHash;
					existing.Version = refreshed.Version;
					existing.Kind = refreshed.Kind;
				}
				if (!string.IsNullOrEmpty(op.ZipPath))
				{
					// 若 ZIP 来自 Mods/Import/，导入成功后移入已处理子目录避免重复提示
					try
					{
						string importDir = Path.GetFullPath(GetImportDirectory(baseDir)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
						if (Path.GetFullPath(zipPath).StartsWith(importDir, StringComparison.OrdinalIgnoreCase))
						{
							string doneDir = Path.Combine(GetImportDirectory(baseDir), "imported");
							Directory.CreateDirectory(doneDir);
							string dest = Path.Combine(doneDir, Path.GetFileName(zipPath));
							if (File.Exists(dest)) File.Delete(dest);
							File.Move(zipPath, dest);
						}
					}
					catch { }
				}
				return true;
			}
			finally
			{
				try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { }
			}
		}

		private static bool ExecuteUninstall(string baseDir, ProfileStore store, ModManagerProfile active, string theModId, out string error)
		{
			error = null;
			ModManagerProfileMod pm = active.Find(theModId);
			string dir = !string.IsNullOrEmpty(theModId) ? FindInstalledDirectoryById(baseDir, theModId) : null;
			if (pm == null && dir == null) { error = "MOD 未安装或不在当前档案中: " + theModId; return false; }
			if (pm != null) active.Mods.Remove(pm);
			if (dir != null)
			{
				string modsRoot = Path.GetFullPath(GetModsDirectory(baseDir)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
				string full = Path.GetFullPath(dir);
				if (!full.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase)) { error = "卸载目录越出 Mods/: " + full; return false; }
				SafeDeleteDirectory(full, modsRoot);
			}
			return true;
		}

		/// <summary>把磁盘上的 enabled/order 同步为目标档案定义：档案内 MOD 启用并写顺序，档案外的 MOD 全部停用。</summary>
		private static bool SyncDiskToProfile(string baseDir, ProfileStore store, ModManagerProfile target, List<string> warnings, out string error)
		{
			error = null;
			foreach (ModManagerProfileMod pm in target.Mods.OrderBy(m => m.Order).ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
			{
				string dir = ResolveInstalledDirectory(baseDir, target, pm);
				if (string.IsNullOrEmpty(dir))
				{
					// 从共享归档恢复
					string archive = FindArchiveFile(baseDir, pm.Id, pm.ContentHash);
					if (archive == null)
					{
						warnings.Add("档案 " + target.Name + " 引用的 " + pm.Id + " 缺失且无归档，跳过");
						continue;
					}
					string targetDir = Path.Combine(GetModsDirectory(baseDir), SanitizeDirectoryName(pm.Id));
					string tmpRoot = Path.Combine(GetManagerDirectory(baseDir), "tmp", Guid.NewGuid().ToString("N"));
					try
					{
						Directory.CreateDirectory(tmpRoot);
						ZipFile.ExtractToDirectory(archive, tmpRoot);
						string srcRoot = tmpRoot;
						if (!File.Exists(Path.Combine(srcRoot, "mod.json")))
						{
							string found = Directory.GetDirectories(srcRoot).FirstOrDefault(d => File.Exists(Path.Combine(d, "mod.json")));
							if (found != null) srcRoot = found;
						}
						if (!File.Exists(Path.Combine(srcRoot, "mod.json"))) { warnings.Add("归档内缺少 mod.json，跳过恢复: " + pm.Id); continue; }
						if (Directory.Exists(targetDir)) SafeDeleteDirectory(targetDir, Path.GetFullPath(GetModsDirectory(baseDir)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
						CopyDirectory(srcRoot, targetDir);
						dir = targetDir;
					}
					catch (Exception ex) { warnings.Add("归档恢复失败 " + pm.Id + ": " + ex.Message); continue; }
					finally { try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { } }
				}
				string flagError;
				if (!WriteManifestFlags(dir, pm.Enabled, pm.Order, out flagError)) warnings.Add("写入 enabled/order 失败 " + pm.Id + ": " + flagError);
				ModManagerEntry actual = ScanDiskEntryAt(baseDir, Path.GetFileName(dir));
				if (actual != null)
				{
					pm.Version = actual.Version;
					pm.ContentHash = actual.ContentHash;
					pm.Kind = actual.Kind;
					pm.Directory = actual.Directory;
				}
			}
			// 档案外目录 MOD 一律停用（保持磁盘存在，切回其它档案可重新启用）
			foreach (ModManagerEntry e in ScanDiskEntries(baseDir))
			{
				if (string.IsNullOrEmpty(e.Id) || e.Enabled == false) continue;
				if (target.Find(e.Id) != null) continue;
				string flagError;
				if (!WriteManifestFlags(Path.Combine(GetModsDirectory(baseDir), e.Directory), false, null, out flagError)) warnings.Add("停用档案外 MOD 失败 " + e.Id + ": " + flagError);
			}
			return true;
		}

		private static ModManagerEntry ScanDiskEntryAt(string baseDir, string theDirectoryName)
		{
			string dir = Path.Combine(GetModsDirectory(baseDir), theDirectoryName);
			if (!Directory.Exists(dir)) return null;
			string manifestPath = Path.Combine(dir, "mod.json");
			if (!File.Exists(manifestPath)) return null;
			try
			{
				JObject root = JObject.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
				string id = (string)root["id"]; if (string.IsNullOrEmpty(id)) id = theDirectoryName;
				ModManagerEntry e = new ModManagerEntry();
				e.Id = id; e.Name = (string)root["name"] ?? id; e.Version = (string)root["version"] ?? "0.0.0";
				e.Directory = theDirectoryName; e.InstalledOnDisk = true;
				JToken en = root["enabled"]; e.Enabled = en == null || en.Value<bool>();
				JToken ord = root["order"]; e.Order = ord != null ? ord.Value<int>() : 0;
				e.ContentHash = ModSaveContentFingerprint.ComputeModDigest(BuildModInfo(root, id, e.Version, dir));
				e.Kind = DetermineKind(root, dir);
				return e;
			}
			catch { return null; }
		}

		// ================= 磁盘辅助 =================

		private static string ResolveInstalledDirectory(string baseDir, ModManagerProfile active, ModManagerProfileMod pm)
		{
			if (pm == null || string.IsNullOrEmpty(pm.Id)) return null;
			string dir = FindInstalledDirectoryById(baseDir, pm.Id);
			if (!string.IsNullOrEmpty(dir)) return dir;
			if (!string.IsNullOrEmpty(pm.Directory))
			{
				string candidate = Path.Combine(GetModsDirectory(baseDir), pm.Directory);
				if (File.Exists(Path.Combine(candidate, "mod.json"))) return candidate;
			}
			return null;
		}

		private static string FindInstalledDirectoryById(string baseDir, string theModId)
		{
			if (string.IsNullOrEmpty(theModId)) return null;
			string modsDir = GetModsDirectory(baseDir);
			if (!Directory.Exists(modsDir)) return null;
			foreach (string d in Directory.GetDirectories(modsDir))
			{
				if (Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal)) continue;
				string mp = Path.Combine(d, "mod.json");
				if (!File.Exists(mp)) continue;
				try
				{
					JObject root = JObject.Parse(File.ReadAllText(mp, Encoding.UTF8));
					string id = (string)root["id"];
					if (string.IsNullOrEmpty(id)) id = Path.GetFileName(d);
					if (string.Equals(id, theModId, StringComparison.OrdinalIgnoreCase)) return d;
				}
				catch { }
			}
			return null;
		}

		/// <summary>写入 mod.json 的 enabled/order 并重算 contentHash，保持清单校验自洽。</summary>
		private static bool WriteManifestFlags(string theModDir, bool? theEnabled, int? theOrder, out string theError)
		{
			theError = null;
			try
			{
				string mp = Path.Combine(theModDir, "mod.json");
				if (!File.Exists(mp)) { theError = "缺少 mod.json"; return false; }
				JObject root = JObject.Parse(File.ReadAllText(mp, Encoding.UTF8));
				bool changed = false;
				if (theEnabled.HasValue && (bool?)root["enabled"] != theEnabled.Value) { root["enabled"] = theEnabled.Value; changed = true; }
				if (theOrder.HasValue && (int?)root["order"] != theOrder.Value) { root["order"] = theOrder.Value; changed = true; }
				if (!changed) return true;
				root.Remove("contentHash");
				List<string> hashErrors;
				string hash = ModContentHasher.ComputeDirectoryHash(theModDir, root, out hashErrors);
				if (hashErrors != null && hashErrors.Count > 0) { theError = string.Join("; ", hashErrors.ToArray()); return false; }
				root["contentHash"] = hash;
				File.WriteAllText(mp, root.ToString(Formatting.Indented).Replace("\r\n", "\n"), new UTF8Encoding(false));
				return true;
			}
			catch (Exception ex) { theError = ex.Message; return false; }
		}

		private static string SanitizeDirectoryName(string theId)
		{
			StringBuilder sb = new StringBuilder();
			foreach (char c in theId ?? string.Empty)
			{
				if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.') sb.Append(c);
				else sb.Append('_');
			}
			string s = sb.ToString().Trim('.');
			return s.Length == 0 ? "mod" : s;
		}

		private static string HashHex(string theHash)
		{
			if (string.IsNullOrEmpty(theHash)) return "unknown";
			string h = theHash;
			int colon = h.IndexOf(':');
			if (colon >= 0) h = h.Substring(colon + 1);
			StringBuilder sb = new StringBuilder();
			foreach (char c in h) if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) sb.Append(char.ToLowerInvariant(c));
			string hex = sb.ToString();
			if (hex.Length == 0) hex = ModContentHasher.Sha256Hex(Encoding.UTF8.GetBytes(theHash));
			return hex.Length > 48 ? hex.Substring(0, 48) : hex;
		}

		private static string ArchiveDirectoryFor(string baseDir, string theModId)
		{
			return Path.Combine(GetArchivesDirectory(baseDir), SanitizeDirectoryName(theModId));
		}

		private static string SaveArchive(string baseDir, string theModId, string theContentHash, string theZipPath)
		{
			string dir = ArchiveDirectoryFor(baseDir, theModId);
			Directory.CreateDirectory(dir);
			string dest = Path.Combine(dir, HashHex(theContentHash) + ".zip");
			if (!string.Equals(Path.GetFullPath(dest), Path.GetFullPath(theZipPath), StringComparison.OrdinalIgnoreCase))
				File.Copy(theZipPath, dest, true);
			return dest;
		}

		private static string FindArchiveFile(string baseDir, string theModId, string theContentHash)
		{
			string dir = ArchiveDirectoryFor(baseDir, theModId);
			if (!Directory.Exists(dir)) return null;
			if (!string.IsNullOrEmpty(theContentHash))
			{
				string exact = Path.Combine(dir, HashHex(theContentHash) + ".zip");
				if (File.Exists(exact)) return exact;
			}
			string[] zips = Directory.GetFiles(dir, "*.zip");
			if (zips.Length == 0) return null;
			Array.Sort(zips, StringComparer.OrdinalIgnoreCase);
			return zips[zips.Length - 1];
		}

		private static void PruneUnreferencedArchives(string baseDir, ProfileStore theStore)
		{
			string archivesRoot = GetArchivesDirectory(baseDir);
			if (!Directory.Exists(archivesRoot)) return;
			HashSet<string> referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (ModManagerProfile prof in theStore.Profiles)
				foreach (ModManagerProfileMod pm in prof.Mods)
					if (!string.IsNullOrEmpty(pm.Id) && !string.IsNullOrEmpty(pm.ContentHash))
						referenced.Add(Path.GetFullPath(Path.Combine(ArchiveDirectoryFor(baseDir, pm.Id), HashHex(pm.ContentHash) + ".zip")));
			foreach (string idDir in Directory.GetDirectories(archivesRoot))
			{
				foreach (string zip in Directory.GetFiles(idDir, "*.zip"))
				{
					if (referenced.Contains(Path.GetFullPath(zip))) continue;
					try { File.Delete(zip); } catch { }
				}
				try { if (Directory.GetFiles(idDir).Length == 0 && Directory.GetDirectories(idDir).Length == 0) Directory.Delete(idDir); } catch { }
			}
		}

		private static void SafeDeleteDirectory(string theDir, string theRequiredRootPrefix)
		{
			string full = Path.GetFullPath(theDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			string root = Path.GetFullPath(theRequiredRootPrefix).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("拒绝删除 Mods/ 之外的目录: " + full);
			if (Directory.Exists(full)) Directory.Delete(full, true);
		}

		private static void CopyDirectory(string theSource, string theTarget)
		{
			Directory.CreateDirectory(theTarget);
			foreach (string file in Directory.GetFiles(theSource))
				File.Copy(file, Path.Combine(theTarget, Path.GetFileName(file)), true);
			foreach (string dir in Directory.GetDirectories(theSource))
				CopyDirectory(dir, Path.Combine(theTarget, Path.GetFileName(dir)));
		}
	}
}
