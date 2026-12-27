using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Graphics;
using Newtonsoft.Json.Linq;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace Lawn.ResourcePacks
{
	/// <summary>Resource-pack metadata shown by the manager UI and resolver.</summary>
	public sealed class ResourcePackInfo
	{
		public string Id = string.Empty;
		public string Name = string.Empty;
		public string Version = string.Empty;
		public string Description = string.Empty;
		public string SourcePath = string.Empty;
		public bool IsZip;
		/// <summary>由已加载 MOD 的内置 assets/ 目录提供的只读资源覆盖（随 MOD 加载/热重载/卸载自动生效/失效）。</summary>
		public bool IsModPack;
		/// <summary>IsModPack 为 true 时对应的 MOD id。</summary>
		public string ModId = string.Empty;
		public bool Enabled;
		public bool EnabledByDefault;
		public string Error;
		public int AssetCount;
		internal float DefaultFontSize = 32f;
		internal Dictionary<string, float> FontSizes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
		internal readonly Dictionary<string, ResourcePackAsset> Assets = new Dictionary<string, ResourcePackAsset>(StringComparer.OrdinalIgnoreCase);
		internal ResourcePackSource Source;
	}

	/// <summary>One winning or shadowed resource candidate for conflict inspection.</summary>
	public sealed class ResourcePackConflict
	{
		public string LogicalId = string.Empty;
		public string WinnerPackId = string.Empty;
		public string RelativePath = string.Empty;
		public string[] CandidatePackIds = new string[0];
	}

	internal sealed class ResourcePackAsset
	{
		internal ResourcePackInfo Pack;
		internal string LogicalId;
		internal string RelativePath;
		internal string Extension;
		internal string FullPath;
	}

	internal abstract class ResourcePackSource : IDisposable
	{
		internal abstract bool TryRead(string theRelativePath, out byte[] theBytes);
		internal virtual string GetPhysicalPath(string theRelativePath) { return null; }
		public virtual void Dispose() { }
	}

	internal sealed class DirectoryPackSource : ResourcePackSource
	{
		private readonly string mRoot;
		internal DirectoryPackSource(string theRoot) { this.mRoot = Path.GetFullPath(theRoot); }
		internal override bool TryRead(string theRelativePath, out byte[] theBytes)
		{
			theBytes = null;
			try { string full = Path.GetFullPath(Path.Combine(this.mRoot, theRelativePath.Replace('/', Path.DirectorySeparatorChar))); if (!full.StartsWith(this.mRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return false; theBytes = File.ReadAllBytes(full); return true; }
			catch { return false; }
		}
		internal override string GetPhysicalPath(string theRelativePath)
		{
			string full = Path.GetFullPath(Path.Combine(this.mRoot, theRelativePath.Replace('/', Path.DirectorySeparatorChar)));
			return full.StartsWith(this.mRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
		}
	}

	internal sealed class ZipPackSource : ResourcePackSource
	{
		private readonly ZipArchive mArchive;
		private readonly Dictionary<string, ZipArchiveEntry> mEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
		internal ZipPackSource(string theZipPath)
		{
			this.mArchive = ZipFile.OpenRead(theZipPath);
		}
		internal void Index()
		{
			foreach (ZipArchiveEntry e in this.mArchive.Entries) { string n = e.FullName.Replace('\\', '/'); if (!n.EndsWith("/", StringComparison.Ordinal)) this.mEntries[n] = e; }
		}
		internal byte[] ReadEntry(string theFullName, int theMaxBytes = 32 * 1024 * 1024)
		{
			ZipArchiveEntry e;
			if (!this.mEntries.TryGetValue(theFullName, out e) || e.Length < 0 || e.Length > theMaxBytes) return null;
			try { using (Stream s = e.Open()) using (MemoryStream ms = new MemoryStream((int)e.Length)) { s.CopyTo(ms); return ms.ToArray(); } }
			catch { return null; }
		}
		internal override bool TryRead(string theRelativePath, out byte[] theBytes) { theBytes = this.ReadEntry(theRelativePath); return theBytes != null; }
		public override void Dispose() { try { this.mArchive.Dispose(); } catch { } }
	}

	/// <summary>
	/// Independent resource pack system (files live in sibling ResourcePacks/, never Mods/):
	/// logical IDs + layered resolver + priorities + conflicts + hot reload + directory/zip sources.
	/// </summary>
	public static class ResourcePackManager
	{
		private const string PackFolderName = "ResourcePacks";
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ResourcePackInfo> sPacks = new Dictionary<string, ResourcePackInfo>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, ResourcePackInfo> sModPacks = new Dictionary<string, ResourcePackInfo>(StringComparer.OrdinalIgnoreCase);
		// 自检注入的 MOD 内置资源根（ModId, Mod 目录）；正常运行时为空，直接读取 ModLoader 已提交状态。
		private static List<KeyValuePair<string, string>> sModPackRootsForTest;
		private static readonly List<ResourcePackInfo> sEnabledHighFirst = new List<ResourcePackInfo>();
		private static readonly Dictionary<string, ResourcePackAsset> sResolved = new Dictionary<string, ResourcePackAsset>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<string> sOrderIds = new List<string>();
		private static bool sInitialized;
		private static string sRoot;
		private static string sRootOverride;
		private static int sGeneration;
		private static volatile bool sHasOverrides;

		private static readonly Dictionary<string, Image> sImages = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Font> sFonts = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
		// 稳定包装器：同一逻辑字体热切换/重新启用时复用同一个 Font 对象，只替换其 mModRenderer。
		// 已创建的 LawnStoneButton/Widget 会缓存 Font 引用；若销毁旧包装器，它们会保留已释放的渲染器，导致文字消失或度量归零崩溃。
		private static readonly Dictionary<string, Font> sFontWrappers = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, SoundEffect> sSounds = new Dictionary<string, SoundEffect>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, ReanimatorDefinition> sReanims = new Dictionary<string, ReanimatorDefinition>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Image> sAtlasOverriddenFields = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Font> sFontOriginalFields = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Font> sFontOverriddenFields = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, IModFontRenderer> sFontBaselineRenderers = new Dictionary<string, IModFontRenderer>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<int, ReanimatorDefinition> sAppliedVanillaReanims = new Dictionary<int, ReanimatorDefinition>();
		private static readonly Dictionary<string, int> sVanillaReanimNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, int> sFoleySfxToSoundName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<int, string> sSoundNumNames = new Dictionary<int, string>();
		private static readonly List<SoundEffectInstance> sPackSoundVoices = new List<SoundEffectInstance>();
		// 原版 Foley 实例可能在资源包热切换后仍持有旧采样直到自然结束/被 Stop；旧的 SoundEffect 保留到进程退出，避免释放仍在播放的句柄。
		private static readonly List<SoundEffect> sRetiredSounds = new List<SoundEffect>();
		private static string sCacheRoot;
		private static bool sSoundNamesBuilt;

		public static int Generation { get { lock (sLock) return sGeneration; } }
		public static string ResourcePacksRoot { get { EnsureInitialized(); lock (sLock) return sRoot; } }

		private static void Log(string msg) { ModDiagnostics.Log("ResourcePack", msg); }

		private static string ComputeRoot()
		{
			if (!string.IsNullOrEmpty(ModLoader.ModsDirectory))
			{
				string parent = Path.GetDirectoryName(Path.GetFullPath(ModLoader.ModsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
				if (!string.IsNullOrEmpty(parent)) return Path.Combine(parent, PackFolderName);
			}
			return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, PackFolderName);
		}

		private static void EnsureInitialized()
		{
			lock (sLock)
			{
				string target = sRootOverride ?? ComputeRoot();
				if (sInitialized && string.Equals(sRoot, target, StringComparison.OrdinalIgnoreCase)) return;
				sInitialized = true;
				LoadFromDiskLocked(target);
			}
		}

		/// <summary>Force rescan of ResourcePacks/ metadata + enabled order, then rebuild resolver and hot-apply.</summary>
		public static void Reload()
		{
			lock (sLock) { sInitialized = true; sRootOverride = null; LoadFromDiskLocked(ComputeRoot()); }
		}

		private static string NormalizeRel(string s)
		{
			s = (s ?? string.Empty).Replace('\\', '/');
			while (s.StartsWith("./", StringComparison.Ordinal)) s = s.Substring(2);
			return s;
		}

		private static bool IsSafeRelative(string s)
		{
			if (string.IsNullOrEmpty(s) || s.StartsWith("/", StringComparison.Ordinal) || s.IndexOf(':') >= 0 || s.IndexOf('\0') >= 0) return false;
			string[] parts = s.Split('/');
			for (int i = 0; i < parts.Length; i++) if (parts[i] == ".." || parts[i] == ".") return false;
			return true;
		}

		private static string LogicalFromAssetPath(string theRelative)
		{
			// assets/<namespace>/<type>/<rest>.<ext>
			if (!theRelative.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) return null;
			string[] parts = theRelative.Split('/');
			if (parts.Length < 4) return null;
			string ns = parts[1].Trim().ToLowerInvariant();
			string type = parts[2].Trim().ToLowerInvariant();
			if (ns.Length == 0 || (type != "image" && type != "font" && type != "reanim" && type != "sound" && type != "music" && type != "text")) return null;
			string ext = FileExtensionForAsset(parts[parts.Length - 1]);
			string rest = string.Join("/", parts, 3, parts.Length - 3);
			if (ext.Length == 0 || rest.Length <= ext.Length) return null;
			rest = rest.Substring(0, rest.Length - ext.Length).ToLowerInvariant();
			if (!ValidExtension(type, ext)) return null;
			return ns + ":" + type + "/" + rest;
		}

		private static bool ValidExtension(string type, string ext)
		{
			if (type == "image") return ext == ".png" || ext == ".jpg" || ext == ".jpeg";
			if (type == "font") return ext == ".xnb" || ext == ".ttf" || ext == ".otf";
			if (type == "reanim") return ext == ".json" || ext == ".xnb" || ModLegacyReanim.IsLegacyExtension(ext);
			if (type == "sound" || type == "music") return ext == ".wav" || ext == ".mp3" || ext == ".wma";
			if (type == "text") return ext == ".txt" || ext == ".json";
			return false;
		}

		private static string FileExtensionForAsset(string thePath)
		{
			string lower = (thePath ?? string.Empty).Trim().ToLowerInvariant();
			if (lower.EndsWith(".reanim.compiled", StringComparison.Ordinal)) return ".reanim.compiled";
			if (lower.EndsWith(".reanim", StringComparison.Ordinal)) return ".reanim";
			return Path.GetExtension(lower);
		}

		private static bool IsReanimExtension(string ext) { return ext == ".json" || ext == ".xnb" || ModLegacyReanim.IsLegacyExtension(ext); }

		private static bool ParseManifest(byte[] bytes, string fallbackId, ResourcePackInfo info)
		{
			try
			{
				if (bytes == null || bytes.Length == 0 || bytes.Length > 1024 * 1024) { info.Error = "pack.json missing/empty/too large"; return false; }
				JObject o = JObject.Parse(Encoding.UTF8.GetString(bytes));
				info.Id = (string)o["id"] ?? fallbackId;
				if (string.IsNullOrWhiteSpace(info.Id) || info.Id.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) { info.Error = "invalid pack id"; return false; }
				info.Id = info.Id.Trim();
				info.Name = (string)o["name"] ?? info.Id;
				info.Version = (string)o["version"] ?? "1.0.0";
				info.Description = (string)o["description"] ?? string.Empty;
				info.EnabledByDefault = o["enabledByDefault"] != null && (bool)o["enabledByDefault"];
				JToken fs = o["fontSize"];
				if (fs != null && (fs.Type == JTokenType.Integer || fs.Type == JTokenType.Float)) info.DefaultFontSize = Math.Max(6f, Math.Min(256f, (float)fs));
				JObject sizes = o["fontSizes"] as JObject;
				if (sizes != null) foreach (JProperty p in sizes.Properties()) { float v = (float)p.Value; if (v >= 6f && v <= 256f) info.FontSizes[p.Name.Trim().ToLowerInvariant()] = v; }
				return true;
			}
			catch (Exception ex) { info.Error = "pack.json: " + ex.Message; return false; }
		}

		private static void ScanDirectoryAssets(ResourcePackInfo info)
		{
			string root = info.SourcePath;
			if (!Directory.Exists(root)) return;
			string assetsRoot = Path.Combine(root, "assets");
			if (!Directory.Exists(assetsRoot)) return;
			string[] files = Directory.GetFiles(assetsRoot, "*", SearchOption.AllDirectories);
			if (files.Length > 8192) { info.Error = "too many files (>8192)"; return; }
			for (int i = 0; i < files.Length; i++)
			{
				string rel = NormalizeRel(files[i].Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
				if (!IsSafeRelative(rel)) continue;
				string logical = LogicalFromAssetPath(rel);
				if (logical == null) continue;
				FileInfo fi = new FileInfo(files[i]);
				if (fi.Length <= 0 || fi.Length > 32 * 1024 * 1024) { Log("skip oversized/empty pack asset " + info.Id + ":" + rel); continue; }
				info.Assets[logical] = new ResourcePackAsset { Pack = info, LogicalId = logical, RelativePath = rel, Extension = FileExtensionForAsset(rel), FullPath = files[i] };
			}
		}

		private static void ScanZipAssets(ResourcePackInfo info, string prefix)
		{
			ZipPackSource zs = (ZipPackSource)info.Source;
			// ZipPackSource.TryRead uses exact entry names; materialize entry names via a small helper.
			FieldInfo entriesField = typeof(ZipPackSource).GetField("mEntries", BindingFlags.Instance | BindingFlags.NonPublic);
			Dictionary<string, ZipArchiveEntry> entries = (Dictionary<string, ZipArchiveEntry>)entriesField.GetValue(zs);
			string assetsPrefix = prefix + "assets/";
			foreach (KeyValuePair<string, ZipArchiveEntry> kv in entries)
			{
				string full = kv.Key;
				if (!full.StartsWith(assetsPrefix, StringComparison.OrdinalIgnoreCase)) continue;
				string rel = NormalizeRel(full.Substring(prefix.Length));
				if (!IsSafeRelative(rel)) continue;
				string logical = LogicalFromAssetPath(rel);
				if (logical == null) continue;
				if (kv.Value.Length <= 0 || kv.Value.Length > 32 * 1024 * 1024) { Log("skip oversized/empty pack asset " + info.Id + ":" + rel); continue; }
				info.Assets[logical] = new ResourcePackAsset { Pack = info, LogicalId = logical, RelativePath = rel, Extension = FileExtensionForAsset(rel), FullPath = full };
			}
		}

		private static void LoadFromDiskLocked(string theRoot)
		{
			LoadFromDiskLocked(theRoot, true);
		}

		private static void LoadFromDiskLocked(string theRoot, bool theIncludeModPacks)
		{
			// hot unload previous engine bindings first
			RestoreBuiltinOverridesLocked();
			DisposeCachesLocked();
			sReanims.Clear();
			RemoveModPacksLocked();
			foreach (ResourcePackInfo old in sPacks.Values) { try { if (old.Source != null) old.Source.Dispose(); } catch { } }
			sPacks.Clear(); sEnabledHighFirst.Clear(); sResolved.Clear(); sOrderIds.Clear();
			sRoot = theRoot;
			try { Directory.CreateDirectory(sRoot); } catch { }
			sCacheRoot = Path.Combine(sRoot, ".cache");
			try { if (Directory.Exists(sCacheRoot)) Directory.Delete(sCacheRoot, true); } catch { }

			// discover directory packs
			try
			{
				foreach (string dir in Directory.GetDirectories(sRoot))
				{
					string name = Path.GetFileName(dir);
					if (name.StartsWith(".", StringComparison.Ordinal)) continue;
					string manifest = Path.Combine(dir, "pack.json");
					if (!File.Exists(manifest)) continue;
					ResourcePackInfo info = new ResourcePackInfo { SourcePath = dir, IsZip = false };
					byte[] mb = null; try { mb = File.ReadAllBytes(manifest); } catch { }
					if (!ParseManifest(mb, name, info)) { sPacks[info.Id + "#" + dir] = info; Log("invalid pack " + dir + ": " + info.Error); continue; }
					info.Source = new DirectoryPackSource(dir);
					ScanDirectoryAssets(info);
					info.AssetCount = info.Assets.Count;
					RegisterDiscoveredPack(info);
				}
			}
			catch (Exception ex) { Log("scan ResourcePacks directories failed: " + ex.Message); }
			// discover zip packs
			try
			{
				foreach (string zip in Directory.GetFiles(sRoot, "*.zip", SearchOption.TopDirectoryOnly))
				{
					string fallback = Path.GetFileNameWithoutExtension(zip);
					ResourcePackInfo info = new ResourcePackInfo { SourcePath = zip, IsZip = true };
					ZipPackSource zs = null;
					try
					{
						zs = new ZipPackSource(zip); zs.Index(); info.Source = zs;
						string manifestName = null, prefix = "";
						if (zs.TryRead("pack.json", out byte[] mb)) manifestName = "pack.json";
						else
						{
							FieldInfo ef = typeof(ZipPackSource).GetField("mEntries", BindingFlags.Instance | BindingFlags.NonPublic);
							Dictionary<string, ZipArchiveEntry> entries = (Dictionary<string, ZipArchiveEntry>)ef.GetValue(zs);
							string found = null;
							foreach (string n in entries.Keys) { int slash = n.IndexOf('/'); if (slash > 0 && string.Equals(n.Substring(slash + 1), "pack.json", StringComparison.OrdinalIgnoreCase)) { found = n; break; } }
							if (found != null) { manifestName = found; prefix = found.Substring(0, found.Length - "pack.json".Length); }
						}
						if (manifestName == null || !zs.TryRead(manifestName, out mb)) { info.Error = "pack.json not found in zip"; Log("invalid zip pack " + zip + ": " + info.Error); zs.Dispose(); continue; }
						if (!ParseManifest(mb, fallback, info)) { Log("invalid zip pack " + zip + ": " + info.Error); zs.Dispose(); continue; }
						ScanZipAssets(info, prefix);
						info.AssetCount = info.Assets.Count;
						RegisterDiscoveredPack(info);
					}
					catch (Exception ex) { info.Error = "zip error: " + ex.Message; try { if (zs != null) zs.Dispose(); } catch { } Log("invalid zip pack " + zip + ": " + info.Error); }
				}
			}
			catch (Exception ex) { Log("scan ResourcePacks zips failed: " + ex.Message); }

			// config order
			string configPath = Path.Combine(sRoot, "enabled.json");
			List<string> configured = null;
			if (File.Exists(configPath))
			{
				try
				{
					JObject cfg = JObject.Parse(File.ReadAllText(configPath, Encoding.UTF8));
					JArray arr = cfg["enabled"] as JArray;
					if (arr != null) { configured = new List<string>(); foreach (JToken t in arr) { string id = (string)t; if (!string.IsNullOrEmpty(id)) configured.Add(id); } }
				}
				catch (Exception ex) { Log("enabled.json invalid: " + ex.Message); }
			}
			if (configured == null)
			{
				configured = new List<string>();
				List<ResourcePackInfo> defaults = new List<ResourcePackInfo>();
				foreach (ResourcePackInfo p in sPacks.Values) if (p.Error == null && p.EnabledByDefault) defaults.Add(p);
				defaults.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
				for (int i = defaults.Count - 1; i >= 0; i--) configured.Add(defaults[i].Id);
			}
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < configured.Count; i++)
			{
				ResourcePackInfo p;
				if (!sPacks.TryGetValue(configured[i], out p) || p.Error != null || !seen.Add(p.Id)) continue;
				p.Enabled = true; sEnabledHighFirst.Add(p); sOrderIds.Add(p.Id);
			}
			if (theIncludeModPacks) AppendModPacksLocked();
			RebuildResolverLocked(true);
			Log("reloaded packs=" + sPacks.Count + " modPacks=" + sModPacks.Count + " enabled=" + sEnabledHighFirst.Count + " root=" + sRoot);
		}

		// ================= MOD 内置资源覆盖 =================
		// 已加载 MOD 根目录下的 assets/ 使用与资源包完全相同的 assets/<ns>/<type>/<file> 布局。
		// 这些资源属于 MOD 自身：随 MOD 提交自动启用、卸载/热重载时重建；外部资源包仍排在它们之前。
		private static void RemoveModPacksLocked()
		{
			if (sModPacks.Count == 0) return;
			foreach (ResourcePackInfo p in sModPacks.Values)
			{
				sEnabledHighFirst.Remove(p);
				try { p.Source?.Dispose(); } catch { }
			}
			sModPacks.Clear();
		}

		private static void AppendModPacksLocked()
		{
			List<KeyValuePair<string, string>> roots = new List<KeyValuePair<string, string>>();
			if (sModPackRootsForTest != null)
			{
				roots.AddRange(sModPackRootsForTest);
			}
			else
			{
				List<ModLoader.LoadedModState> states = ModLoader.SnapshotLoadedStates();
				states.Sort(delegate(ModLoader.LoadedModState a, ModLoader.LoadedModState b)
				{
					int oa = a != null && a.Info != null ? a.Info.Order : 0;
					int ob = b != null && b.Info != null ? b.Info.Order : 0;
					int byOrder = ob.CompareTo(oa); // 更高 order 先加载/后应用，优先
					if (byOrder != 0) return byOrder;
					string ia = a != null && a.Info != null ? a.Info.Id : string.Empty;
					string ib = b != null && b.Info != null ? b.Info.Id : string.Empty;
					return string.Compare(ia, ib, StringComparison.OrdinalIgnoreCase);
				});
				for (int i = 0; i < states.Count; i++)
				{
					ModLoader.LoadedModState st = states[i];
					if (st == null || st.Info == null || string.IsNullOrEmpty(st.Info.Id) || string.IsNullOrEmpty(st.Directory)) continue;
					roots.Add(new KeyValuePair<string, string>(st.Info.Id, st.Directory));
				}
			}
			for (int i = 0; i < roots.Count; i++)
			{
				string modId = roots[i].Key;
				string modDir;
				try { modDir = Path.GetFullPath(roots[i].Value); } catch { continue; }
				if (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(modDir)) continue;
				string assetsRoot = Path.Combine(modDir, "assets");
				if (!Directory.Exists(assetsRoot)) continue;
				string packKey = "mod:" + modId;
				if (sModPacks.ContainsKey(packKey)) continue;
				ResourcePackInfo info = null;
				try
				{
					ModInfo mi = null;
					try { mi = ModLoader.LoadedMods != null ? System.Linq.Enumerable.FirstOrDefault(ModLoader.LoadedMods, m => m != null && string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase)) : null; } catch { }
					info = new ResourcePackInfo
					{
						Id = packKey, Name = (mi != null && !string.IsNullOrEmpty(mi.Name) ? mi.Name : modId) + "（MOD 内置资源）",
						Version = mi != null && !string.IsNullOrEmpty(mi.Version) ? mi.Version : string.Empty,
						Description = "随 MOD " + modId + " 自动启用的内置资源覆盖",
						SourcePath = modDir, IsZip = false, Enabled = true, EnabledByDefault = true, IsModPack = true, ModId = modId,
						Source = new DirectoryPackSource(modDir)
					};
					ScanDirectoryAssets(info);
					info.AssetCount = info.Assets.Count;
					if (info.AssetCount <= 0) { try { info.Source.Dispose(); } catch { } continue; }
					sModPacks[info.Id] = info;
					sEnabledHighFirst.Add(info);
					Log("mod built-in assets: " + modId + " count=" + info.AssetCount + " root=" + modDir);
				}
				catch (Exception ex)
				{
					try { if (info != null && info.Source != null) info.Source.Dispose(); } catch { }
					Log("scan MOD built-in assets failed " + modId + ": " + ex.Message);
				}
			}
		}

		/// <summary>MOD 提交/卸载/热重载或回滚后重建内置资源覆盖并热应用（由 ModLoader 调用）。</summary>
		internal static void RefreshModResourcePacks()
		{
			lock (sLock)
			{
				if (!sInitialized)
				{
					sInitialized = true;
					LoadFromDiskLocked(sRootOverride ?? ComputeRoot());
					return;
				}
				RemoveModPacksLocked();
				AppendModPacksLocked();
				RebuildResolverLocked(true);
			}
		}

		private static void RegisterDiscoveredPack(ResourcePackInfo info)
		{
			if (sPacks.ContainsKey(info.Id)) { info.Error = "duplicate pack id"; Log("duplicate resource pack id " + info.Id + " at " + info.SourcePath + " (ignored)"); try { info.Source?.Dispose(); } catch { } return; }
			sPacks[info.Id] = info;
		}

		private static void RebuildResolverLocked(bool theApplyEngine)
		{
			sGeneration++;
			sResolved.Clear();
			// highest priority first; first occurrence of a logical id wins
			for (int i = 0; i < sEnabledHighFirst.Count; i++)
			{
				ResourcePackInfo p = sEnabledHighFirst[i];
				foreach (KeyValuePair<string, ResourcePackAsset> kv in p.Assets)
					if (!sResolved.ContainsKey(kv.Key)) sResolved[kv.Key] = kv.Value;
			}
			sHasOverrides = sResolved.Count > 0;
			DisposeFontCachesLocked();
			DisposeSoundCachesLocked();
			sReanims.Clear();
			sImages.Clear();
			sNativeReanimCache.Clear();
			try { ModReanimRegistry.OnResourcePacksChanged(); } catch { }
			RestoreBuiltinOverridesLocked();
			RestoreVanillaReanimsLocked();
			if (theApplyEngine) { try { EnsureBuiltinOverridesApplied(); } catch (Exception ex) { Log("apply overrides deferred: " + ex.Message); } }
		}

		private static void DisposeCachesLocked()
		{
			DisposeFontCachesLocked(); DisposeSoundCachesLocked();
			sImages.Clear(); sNativeReanimCache.Clear();
		}

		private static void DisposeFontCachesLocked()
		{
			// 只清空“当前生效代”的缓存；不立即释放渲染器：控件可能仍持有稳定包装器引用，
			// 若资源包被禁用且没有新字体替换，旧渲染器必须继续可用直到这些控件销毁/下次热切换。
			// 同一逻辑字体重新创建渲染器时会在 TryGetFont 中把新渲染器换到稳定包装器上并释放旧渲染器。
			sFonts.Clear();
		}

		private static void DisposeSoundCachesLocked()
		{
			for (int i = sPackSoundVoices.Count - 1; i >= 0; i--) { try { sPackSoundVoices[i].Stop(); sPackSoundVoices[i].Dispose(); } catch { } }
			sPackSoundVoices.Clear();
			foreach (SoundEffect e in sSounds.Values) { if (e != null) sRetiredSounds.Add(e); }
			sSounds.Clear();
		}

		private static void RestoreBuiltinOverridesLocked()
		{
			foreach (KeyValuePair<string, Image> kv in sAtlasOverriddenFields)
			{
				try { FieldInfo fi = typeof(AtlasResources).GetField(kv.Key, BindingFlags.Public | BindingFlags.Static); if (fi != null && fi.FieldType == typeof(Image)) fi.SetValue(null, kv.Value); } catch { }
			}
			sAtlasOverriddenFields.Clear();
			foreach (KeyValuePair<string, Font> kv in sFontOverriddenFields)
			{
				try
				{
					// 内置字体始终保留原 Font 实例；禁用/重载时只解绑替换 renderer，所有已缓存该 Font 的控件立刻恢复原版。
					IModFontRenderer baseline; sFontBaselineRenderers.TryGetValue(kv.Key, out baseline);
					if (kv.Value != null) { kv.Value.mModRenderer = baseline; kv.Value.mScaleX = 1f; kv.Value.mScaleY = 1f; }
					FieldInfo fi = typeof(Resources).GetField(kv.Key, BindingFlags.Public | BindingFlags.Static); if (fi != null && fi.FieldType == typeof(Sexy.Font) && kv.Value != null) fi.SetValue(null, kv.Value);
				}
				catch { }
			}
			sFontOverriddenFields.Clear();
			sFontBaselineRenderers.Clear();
		}

		private static void RestoreVanillaReanimsLocked()
		{
			try
			{
				foreach (KeyValuePair<int, ReanimatorDefinition> kv in sAppliedVanillaReanims)
				{
					if (ReanimatorXnaHelpers.gReanimatorDefArray != null && kv.Key >= 0 && kv.Key < ReanimatorXnaHelpers.gReanimatorDefArray.Length && ReferenceEquals(ReanimatorXnaHelpers.gReanimatorDefArray[kv.Key], kv.Value)) ReanimatorXnaHelpers.gReanimatorDefArray[kv.Key] = null;
				}
			}
			catch { }
			sAppliedVanillaReanims.Clear();
		}

		private static string Key(string logicalId)
		{
			if (string.IsNullOrWhiteSpace(logicalId)) return string.Empty;
			string s = logicalId.Trim().Replace('\\', '/').ToLowerInvariant();
			while (s.Contains("//")) s = s.Replace("//", "/");
			return s;
		}

		public static ResourcePackInfo[] GetPacks()
		{
			EnsureInitialized();
			lock (sLock)
			{
				List<ResourcePackInfo> ordered = new List<ResourcePackInfo>(sEnabledHighFirst);
				List<ResourcePackInfo> disabled = new List<ResourcePackInfo>();
				foreach (ResourcePackInfo p in sPacks.Values) if (!p.Enabled) disabled.Add(p);
				disabled.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
				ordered.AddRange(disabled);
				return ordered.ToArray();
			}
		}

		public static ResourcePackInfo GetPack(string theId)
		{
			EnsureInitialized(); lock (sLock)
			{
				ResourcePackInfo p;
				if (sPacks.TryGetValue(theId ?? string.Empty, out p)) return p;
				sModPacks.TryGetValue(theId ?? string.Empty, out p);
				if (p == null && !string.IsNullOrEmpty(theId)) sModPacks.TryGetValue("mod:" + theId, out p);
				return p;
			}
		}

		private static void SaveConfigLocked()
		{
			try
			{
				JObject o = new JObject(); JArray arr = new JArray();
				foreach (string id in sOrderIds) arr.Add(id);
				o["enabled"] = arr;
				Directory.CreateDirectory(sRoot);
				File.WriteAllText(Path.Combine(sRoot, "enabled.json"), o.ToString(Newtonsoft.Json.Formatting.Indented), new UTF8Encoding(false));
			}
			catch (Exception ex) { Log("save enabled.json failed: " + ex.Message); }
		}

		public static bool SetPackEnabled(string theId, bool theEnabled)
		{
			EnsureInitialized();
			lock (sLock)
			{
				ResourcePackInfo p; if (!sPacks.TryGetValue(theId ?? string.Empty, out p) || p.Error != null) return false;
				if (p.IsModPack) return false; // MOD 内置资源随 MOD 生命周期启用/失效，不能单独禁停
				if (p.Enabled == theEnabled) return true;
				p.Enabled = theEnabled;
				if (theEnabled) { sEnabledHighFirst.Insert(0, p); sOrderIds.Insert(0, p.Id); }
				else { sEnabledHighFirst.Remove(p); sOrderIds.RemoveAll(x => string.Equals(x, p.Id, StringComparison.OrdinalIgnoreCase)); }
				SaveConfigLocked(); RebuildResolverLocked(true); return true;
			}
		}

		public static bool MovePack(string theId, int theDelta)
		{
			EnsureInitialized();
			lock (sLock)
			{
				ResourcePackInfo p; if (!sPacks.TryGetValue(theId ?? string.Empty, out p) || !p.Enabled) return false;
				if (p.IsModPack) return false;
				int idx = sEnabledHighFirst.IndexOf(p); if (idx < 0) return false;
				int externalCount = 0; foreach (ResourcePackInfo x in sEnabledHighFirst) if (!x.IsModPack) externalCount++;
				int target = idx + theDelta; if (target < 0 || target >= externalCount) return false;
				sEnabledHighFirst.RemoveAt(idx); sEnabledHighFirst.Insert(target, p);
				sOrderIds.Clear(); foreach (ResourcePackInfo x in sEnabledHighFirst) if (!x.IsModPack) sOrderIds.Add(x.Id);
				SaveConfigLocked(); RebuildResolverLocked(true); return true;
			}
		}

		public static void ReloadAndApply() { Reload(); }

		public static bool TryResolveFile(string logicalId, out byte[] bytes, out string winningPack, out string relativePath)
		{
			EnsureInitialized();
			bytes = null; winningPack = null; relativePath = null;
			ResourcePackAsset a; lock (sLock) { if (!sResolved.TryGetValue(Key(logicalId), out a)) return false; }
			if (!a.Pack.Source.TryRead(a.RelativePath, out bytes)) { Log("read failed " + a.LogicalId + " from " + a.Pack.Id + ":" + a.RelativePath); return false; }
			winningPack = a.Pack.Id; relativePath = a.RelativePath; return true;
		}

		public static ResourcePackConflict[] GetConflicts()
		{
			EnsureInitialized();
			lock (sLock)
			{
				Dictionary<string, List<string>> map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
				// low priority first for overlap count; using enabled list reversed
				for (int i = sEnabledHighFirst.Count - 1; i >= 0; i--)
				{
					ResourcePackInfo p = sEnabledHighFirst[i];
					foreach (string id in p.Assets.Keys) { List<string> l; if (!map.TryGetValue(id, out l)) { l = new List<string>(); map[id] = l; } l.Insert(0, p.Id); }
				}
				List<ResourcePackConflict> result = new List<ResourcePackConflict>();
				foreach (KeyValuePair<string, List<string>> kv in map)
				{
					if (kv.Value.Count < 2) continue;
					ResourcePackAsset win = sResolved[kv.Key];
					result.Add(new ResourcePackConflict { LogicalId = kv.Key, WinnerPackId = win.Pack.Id, RelativePath = win.RelativePath, CandidatePackIds = kv.Value.ToArray() });
				}
				result.Sort((a, b) => string.Compare(a.LogicalId, b.LogicalId, StringComparison.OrdinalIgnoreCase));
				return result.ToArray();
			}
		}

		public static string[] GetResolvedLogicalIds()
		{
			EnsureInitialized(); lock (sLock) { return new List<string>(sResolved.Keys).ToArray(); }
		}

		// ================= typed resolvers =================
		internal static bool PremultiplyPixels(Span<Color> pixels)
		{
			bool changed = false;
			foreach (ref Color pixel in pixels)
			{
				int alpha = pixel.A;
				if (alpha == 255) continue;
				pixel.R = (byte)((pixel.R * alpha + 127) / 255);
				pixel.G = (byte)((pixel.G * alpha + 127) / 255);
				pixel.B = (byte)((pixel.B * alpha + 127) / 255);
				changed = true;
			}
			return changed;
		}

		internal static bool TryGetImage(string logicalId, out Image image)
		{
			EnsureInitialized(); image = null;
			string key = Key(logicalId); if (key.Length == 0) return false;
			lock (sLock)
			{
				ResourcePackAsset a; if (!sResolved.TryGetValue(key, out a) || a.Extension != ".png" && a.Extension != ".jpg" && a.Extension != ".jpeg") return false;
				if (sImages.TryGetValue(key, out image)) return image != null;
				Texture2D tex = null;
				try
				{
					GraphicsDevice device = GlobalStaticVars.g != null ? GlobalStaticVars.g.GraphicsDevice : null;
					if (device == null) return false;
					if (!a.Pack.Source.TryRead(a.RelativePath, out byte[] bytes)) return false;
					using (MemoryStream ms = new MemoryStream(bytes)) tex = Texture2D.FromStream(device, ms);
					if (tex == null) return false;
					int count = checked(tex.Width * tex.Height);
					var pixels = ArrayPool<Color>.Shared.Rent(count);
					try
					{
						tex.GetData(pixels, 0, count);
						if (PremultiplyPixels(pixels.AsSpan(0, count))) tex.SetData(pixels, 0, count);
					}
					finally { ArrayPool<Color>.Shared.Return(pixels); }
					image = new Image(tex);
					sImages[key] = image; return true;
				}
				catch (Exception ex) { try { if (tex != null) tex.Dispose(); } catch { } Log("image decode failed " + key + ": " + ex.Message); sImages[key] = null; return false; }
			}
		}

		// Hex distinguishes "mod:duck" from "mod_duck" on case-insensitive filesystems.
		private static string CacheComponent(string id)
		{
			return BitConverter.ToString(Encoding.UTF8.GetBytes(id)).Replace("-", "");
		}

		internal static bool TryGetFont(string logicalId, out Font font)
		{
			EnsureInitialized(); font = null;
			string key = Key(logicalId); if (key.Length == 0) return false;
			lock (sLock)
			{
				ResourcePackAsset a; if (!sResolved.TryGetValue(key, out a) || (a.Extension != ".ttf" && a.Extension != ".otf" && a.Extension != ".xnb")) return false;
				if (sFonts.TryGetValue(key, out font)) return font != null;
				Font generated;
				try
				{
					if (!a.Pack.Source.TryRead(a.RelativePath, out byte[] bytes)) throw new IOException("cannot read font");
					float size = a.Pack.DefaultFontSize;
					float configured;
					if (a.Pack.FontSizes.TryGetValue(key, out configured) || a.Pack.FontSizes.TryGetValue(key.Substring(key.IndexOf(':') + 1), out configured)) size = configured;
					string xnbPath = null;
					ModFontKind kind = a.Extension == ".xnb" ? ModFontKind.SpriteFontXnb : ModFontKind.TrueType;
					if (kind == ModFontKind.SpriteFontXnb)
					{
						string dir = Path.Combine(sCacheRoot, "fonts", CacheComponent(a.Pack.Id));
						Directory.CreateDirectory(dir);
						xnbPath = Path.Combine(dir, CacheComponent(key) + "." + sGeneration + ".xnb");
						File.WriteAllBytes(xnbPath, bytes);
					}
					generated = ModFontRegistry.CreatePackFont(key, kind, bytes, xnbPath, size);
				}
				catch (Exception ex)
				{
					Log("font load failed " + key + " from " + a.Pack.Id + ": " + ex.Message);
					sFonts[key] = null;
					return false;
				}
				if (generated == null) { sFonts[key] = null; return false; }
				Font stable;
				if (!sFontWrappers.TryGetValue(key, out stable) || stable == null)
				{
					stable = generated;
					sFontWrappers[key] = stable;
				}
				else
				{
					IModFontRenderer oldRenderer = stable.mModRenderer;
					stable.mModRenderer = generated.mModRenderer;
					generated.mModRenderer = null;
					// Graphics.SetFont/SetScale 会把当前缩放写进共享 Font 实例；热切换复用稳定包装器时必须回到默认缩放，
					// 否则从别的界面带回的 0.5/0.67 倍率会永久留在包装器上，表现为启用/关闭资源包或弹窗后字体持续变小。
					stable.mScaleX = 1f;
					stable.mScaleY = 1f;
					stable.mAscent = generated.mAscent;
					stable.mAscentPadding = generated.mAscentPadding;
					stable.mLineSpacingOffset = generated.mLineSpacingOffset;
					stable.characterOffsetMagic = generated.characterOffsetMagic;
					try { if (oldRenderer != null) oldRenderer.Dispose(); } catch { }
				}
				font = stable;
				sFonts[key] = font; return font != null;
			}
		}

		private static SoundEffect GetSoundLocked(string key)
		{
			SoundEffect effect; if (sSounds.TryGetValue(key, out effect)) return effect;
			ResourcePackAsset a; if (!sResolved.TryGetValue(key, out a)) return null;
			try
			{
				if (!a.Pack.Source.TryRead(a.RelativePath, out byte[] bytes)) { sSounds[key] = null; return null; }
				using (MemoryStream ms = new MemoryStream(bytes)) effect = SoundEffect.FromStream(ms);
				sSounds[key] = effect; return effect;
			}
			catch (Exception ex) { Log("sound decode failed " + key + ": " + ex.Message); sSounds[key] = null; return null; }
		}

		internal static bool TryGetSound(string logicalId, out SoundEffect effect)
		{
			EnsureInitialized(); effect = null; string key = Key(logicalId); if (key.Length == 0) return false;
			lock (sLock) { effect = GetSoundLocked(key); return effect != null; }
		}

		private static void BuildSoundNamesLocked()
		{
			if (sSoundNamesBuilt) return; sSoundNamesBuilt = true;
			try
			{
				foreach (FieldInfo fi in typeof(Resources).GetFields(BindingFlags.Public | BindingFlags.Static))
				{
					if (fi.FieldType != typeof(int) || !fi.Name.StartsWith("SOUND_", StringComparison.Ordinal)) continue;
					int val = (int)fi.GetValue(null); if (!sSoundNumNames.ContainsKey(val)) sSoundNumNames[val] = fi.Name;
				}
			}
			catch { }
		}

		private static void PrunePackVoicesLocked()
		{
			for (int i = sPackSoundVoices.Count - 1; i >= 0; i--)
			{
				SoundEffectInstance v = sPackSoundVoices[i]; bool done = true;
				try { done = v == null || v.State != SoundState.Playing; } catch { done = true; }
				if (done) { try { v.Dispose(); } catch { } sPackSoundVoices.RemoveAt(i); }
			}
		}

		/// <summary>Play highest-priority pack sound for logical id; returns false when no override exists (caller falls back).</summary>
		public static bool TryPlaySoundOverride(string logicalId, float pitch = 1f, float volume = 1f)
		{
			EnsureInitialized(); string key = Key(logicalId); if (key.Length == 0) return false;
			lock (sLock)
			{
				ResourcePackAsset a; if (!sResolved.TryGetValue(key, out a)) return false;
				SoundEffect effect = GetSoundLocked(key); if (effect == null) return true; // override existed but failed: swallow to avoid wrong original
				PrunePackVoicesLocked();
				try
				{
					SoundEffectInstance inst = effect.CreateInstance();
					float p = float.IsNaN(pitch) || float.IsInfinity(pitch) ? 1f : Math.Max(0.5f, Math.Min(2f, pitch));
					float v = float.IsNaN(volume) || float.IsInfinity(volume) ? 1f : Math.Max(0f, Math.Min(1f, volume));
					inst.Pitch = (float)(12.0 * Math.Log(p, 2.0)); inst.Volume = v; inst.Play();
					sPackSoundVoices.Add(inst);
					if (sPackSoundVoices.Count > 32) { try { sPackSoundVoices[0].Dispose(); } catch { } sPackSoundVoices.RemoveAt(0); }
					return true;
				}
				catch (Exception ex) { Log("play override failed " + key + ": " + ex.Message); return true; }
			}
		}

		// ===== 采样层覆盖：原版 Foley / PlaySample 保留循环、变体、防重复、句柄停止等全部行为 =====
		// 只按“原版选中的采样 ID”解析替换的 SoundEffect；绝不在这里直接播放。
		internal static bool TryGetSoundEffectForSampleId(uint theSfxId, out SoundEffect effect)
		{
			EnsureInitialized(); effect = null;
			lock (sLock)
			{
				if (sResolved.Count == 0) return false;
				BuildSoundNamesLocked();
				string sampleName;
				if (!sSoundNumNames.TryGetValue(unchecked((int)theSfxId), out sampleName) || string.IsNullOrEmpty(sampleName)) return false;
				string key = Key("pvz:sound/" + sampleName);
				if (!sResolved.ContainsKey(key)) return false;
				effect = GetSoundLocked(key);
				return effect != null;
			}
		}

		/// <summary>Foley 采样选择：优先精确覆盖该变体的 SOUND_*；槽位未覆盖时可选 FOLEY_* 别名（仍由原版选变体、循环与计数）。</summary>
		internal static bool TryGetSoundEffectForFoley(uint theSelectedSfxId, string theFoleyLogicalId, out SoundEffect effect)
		{
			EnsureInitialized(); effect = null;
			lock (sLock)
			{
				if (sResolved.Count == 0) return false;
				if (TryGetSoundEffectForSampleId(theSelectedSfxId, out effect)) return true;
				string key = Key(theFoleyLogicalId);
				if (!sResolved.ContainsKey(key)) return false;
				effect = GetSoundLocked(key);
				return effect != null;
			}
		}

		/// <summary>测试/诊断用：返回某个原版采样最终命中的覆盖逻辑 Id 与提供包；不解码音频。</summary>
		internal static bool TryResolveFoleySampleLogicalId(uint theSelectedSfxId, string theFoleyLogicalId, out string logicalId, out string winningPackId)
		{
			EnsureInitialized(); logicalId = null; winningPackId = null;
			lock (sLock)
			{
				if (sResolved.Count == 0) return false;
				BuildSoundNamesLocked();
				string sampleName;
				if (sSoundNumNames.TryGetValue(unchecked((int)theSelectedSfxId), out sampleName))
				{
					ResourcePackAsset a;
					string sampleKey = Key("pvz:sound/" + sampleName);
					if (sResolved.TryGetValue(sampleKey, out a)) { logicalId = "pvz:sound/" + sampleName; winningPackId = a.Pack.Id; return true; }
				}
				ResourcePackAsset fa;
				if (sResolved.TryGetValue(Key(theFoleyLogicalId), out fa)) { logicalId = theFoleyLogicalId; winningPackId = fa.Pack.Id; return true; }
				return false;
			}
		}

		// ================= reanimation =================
		private static readonly Dictionary<string, ReanimatorDefinition> sNativeReanimCache = new Dictionary<string, ReanimatorDefinition>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, string> sReanimErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		private static ReanimatorDefinition BuildReanimLocked(string key, ResourcePackAsset a)
		{
			ReanimatorDefinition def; if (sNativeReanimCache.TryGetValue(key, out def)) return def;
			try
			{
				if (!a.Pack.Source.TryRead(a.RelativePath, out byte[] bytes)) return null;
				def = ModReanimRegistry.BuildResourcePackReanim(bytes, a.Extension, key);
				if (def != null) ResolveReanimAssetsLocked(def, key);
				sNativeReanimCache[key] = def; return def;
			}
			catch (Exception ex)
			{
				string msg = "reanim override '" + key + "' from " + a.Pack.Id + " failed: " + ex.Message;
				string old; if (!sReanimErrors.TryGetValue(key, out old) || old != msg) { sReanimErrors[key] = msg; Log(msg); }
				sNativeReanimCache[key] = null; return null;
			}
		}

		private static void ResolveReanimAssetsLocked(ReanimatorDefinition engine, string contextKey)
		{
			if (engine == null || engine.mTracks == null) return;
			Dictionary<string, Image> imgs = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, Font> fonts = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
			int count = Math.Min((int)engine.mTrackCount, engine.mTracks.Length);
			for (int t = 0; t < count; t++)
			{
				ReanimatorTrack tr = engine.mTracks[t]; if (tr == null || tr.mTransforms == null) continue;
				int n = Math.Min((int)tr.mTransformCount, tr.mTransforms.Length);
				for (int f = 0; f < n; f++)
				{
					ReanimatorTransform tx = tr.mTransforms[f]; if (tx == null) continue;
					if (!string.IsNullOrEmpty(tx.mImageName))
					{
						Image img;
						if (!imgs.TryGetValue(tx.mImageName, out img))
						{
							string k = Key(tx.mImageName);
							if (k.IndexOf(':') < 0) k = "pvz:image/" + k; else if (k.IndexOf(":image/", StringComparison.Ordinal) < 0) k = k.Replace(":", ":image/");
							if (!TryGetImage(k, out img))
							{
								try { img = AtlasResources.GetImageInAtlasById(AtlasResources.GetAtlasIdByStringId(tx.mImageName.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase) ? tx.mImageName : "IMAGE_" + tx.mImageName)); } catch { img = null; }
								// 标准原版 IMAGE_* 名称由 ReanimatorTransform.ExtractImages 在首次绘制时按图集解析；
								// 重动画定义可能在 AtlasResources 静态图集字段就绪之前构建，过早查询会永久缓存 null。
								if (img == null && !tx.mImageName.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase)) img = ModArtRegistry.AcquireParticleImage(tx.mImageName);
							}
							imgs[tx.mImageName] = img;
						}
						tx.mImage = img;
					}
					if (!string.IsNullOrEmpty(tx.mFontName))
					{
						Font font;
						if (!fonts.TryGetValue(tx.mFontName, out font))
						{
							if (!TryGetFont("pvz:font/" + tx.mFontName, out font))
							{
								try { font = ModRendering.ResolveFont(tx.mFontName); } catch { font = null; }
							}
							fonts[tx.mFontName] = font;
						}
						if (font != null) tx.mFont = font;
					}
				}
			}
		}

		internal static bool TryGetReanim(string logicalId, out ReanimatorDefinition def)
		{
			EnsureInitialized(); def = null; string key = Key(logicalId); if (key.Length == 0) return false;
			lock (sLock)
			{
				ResourcePackAsset a; if (!sResolved.TryGetValue(key, out a) || !IsReanimExtension(a.Extension)) return false;
				def = BuildReanimLocked(key, a); return def != null;
			}
		}

		private static void BuildVanillaReanimNamesLocked()
		{
			if (sVanillaReanimNames.Count > 0) return;
			foreach (string n in Enum.GetNames(typeof(ReanimationType)))
			{
				sVanillaReanimNames[n.ToLowerInvariant()] = (int)Enum.Parse(typeof(ReanimationType), n);
				if (n.StartsWith("REANIM_", StringComparison.OrdinalIgnoreCase)) sVanillaReanimNames[n.Substring(7).ToLowerInvariant()] = (int)Enum.Parse(typeof(ReanimationType), n);
			}
		}

		private static ReanimatorDefinition ResolveVanillaReanimByTypeLocked(int theType)
		{
			BuildVanillaReanimNamesLocked();
			foreach (KeyValuePair<string, int> kv in sVanillaReanimNames)
			{
				if (kv.Value != theType) continue;
				string key = "pvz:reanim/" + kv.Key;
				ResourcePackAsset a; if (!sResolved.TryGetValue(key, out a) || !IsReanimExtension(a.Extension)) continue;
				ReanimatorDefinition def = BuildReanimLocked(key, a);
				if (def != null) return def;
			}
			return null;
		}

		/// <summary>Hook used by ReanimatorXnaHelpers.ReanimationEnsureDefinitionLoaded for original ReanimationType overrides.</summary>
		internal static ReanimatorDefinition ResolveVanillaReanim(int theType)
		{
			EnsureInitialized(); lock (sLock)
			{
				ReanimatorDefinition def = ResolveVanillaReanimByTypeLocked(theType);
				if (def != null) sAppliedVanillaReanims[theType] = def;
				return def;
			}
		}

		internal static bool HasVanillaReanimOverride(int theType) { EnsureInitialized(); lock (sLock) return sAppliedVanillaReanims.ContainsKey(theType); }

		// ================= built-in fields =================
		/// <summary>Called after engine resource groups load and after pack hot changes: applies atlas image/font fields when graphics is ready.</summary>
		internal static void EnsureBuiltinOverridesApplied()
		{
			EnsureInitialized();
			lock (sLock)
			{
				// Atlas images: map pack logical IDs pvz:image/<FIELD> to public static Image fields.
				foreach (KeyValuePair<string, ResourcePackAsset> kv in sResolved)
				{
					string key = kv.Key; if (!key.StartsWith("pvz:image/", StringComparison.Ordinal)) continue;
					string name = key.Substring("pvz:image/".Length).ToUpperInvariant();
					FieldInfo fi = typeof(AtlasResources).GetField(name, BindingFlags.Public | BindingFlags.Static);
					if (fi == null || fi.FieldType != typeof(Image) || sAtlasOverriddenFields.ContainsKey(name)) continue;
					Image current = fi.GetValue(null) as Image; if (current == null) continue; // atlas group not loaded yet
					Image replacement; if (!TryGetImage(key, out replacement) || replacement == null) continue;
					// Some native sheets (e.g. PEA_SHADOWS, 33px / 2) have trailing padding.
					// Keep their native layout, but reject replacements that introduce a partial cel.
					int cols = current.mNumCols, rows = current.mNumRows;
					if (cols < 1 || rows < 1 || replacement.mWidth < cols || replacement.mHeight < rows ||
						(replacement.mWidth != current.mWidth && replacement.mWidth % cols != 0) ||
						(replacement.mHeight != current.mHeight && replacement.mHeight % rows != 0))
					{
						Log("invalid atlas grid " + key + " " + replacement.mWidth + "x" + replacement.mHeight + " for " + rows + "x" + cols);
						sImages[key] = null;
						continue;
					}
					replacement.CopyAttributes(current);
					sAtlasOverriddenFields[name] = current; fi.SetValue(null, replacement);
				}
				// Built-in FONT_*：不再替换 Resources 字段指针，而是把替换 renderer 绑定到原版 Font 实例本身。
				// LawnDialog/GameButton/ContinueDialog 等会在启动早期缓存 Font 引用；若只替换静态字段，这些缓存会一直指向未覆盖的原版字体，造成读档确认框等场景字体突然变小/不受资源包控制。
				foreach (KeyValuePair<string, ResourcePackAsset> kv in sResolved)
				{
					string key = kv.Key; if (!key.StartsWith("pvz:font/", StringComparison.Ordinal)) continue;
					string raw = key.Substring("pvz:font/".Length).ToUpperInvariant();
					FieldInfo fi = typeof(Resources).GetField(raw, BindingFlags.Public | BindingFlags.Static);
					if (fi == null || fi.FieldType != typeof(Sexy.Font)) continue;
					Font current = fi.GetValue(null) as Font; if (current == null) continue;
					bool alreadyBound = sFontOverriddenFields.ContainsKey(raw);
					if (alreadyBound) { Font original; if (sFontOriginalFields.TryGetValue(raw, out original) && original != null) current = original; }
					Font replacement; if (!TryGetFont(key, out replacement) || replacement == null || replacement.mModRenderer == null) continue;
					if (!alreadyBound) sFontBaselineRenderers[raw] = current.mModRenderer;
					replacement.mScaleX = 1f; replacement.mScaleY = 1f;
					replacement.mAscent = current.mAscent; replacement.mAscentPadding = current.mAscentPadding;
					replacement.mLineSpacingOffset = current.mLineSpacingOffset; replacement.characterOffsetMagic = current.characterOffsetMagic;
					// 同一个原 Font 实例原地切换 renderer：已有弹窗/按钮持有的引用与 Resources.FONT_* 字段始终看到同一份最新实现。
					current.mModRenderer = replacement.mModRenderer;
					current.mGraphicsScaleX = 1f; current.mGraphicsScaleY = 1f;
					current.mScaleX = 1f; current.mScaleY = 1f;
					sFontOriginalFields[raw] = current; sFontOverriddenFields[raw] = current;
				}
				// Vanilla reanimations: populate already allocated fixed array lazily when resource definitions were requested.
				try
				{
					if (ReanimatorXnaHelpers.gReanimatorDefArray != null)
					{
						BuildVanillaReanimNamesLocked();
						HashSet<int> types = new HashSet<int>();
						foreach (KeyValuePair<string, ResourcePackAsset> kv in sResolved)
						{
							if (!kv.Key.StartsWith("pvz:reanim/", StringComparison.Ordinal)) continue;
							int type; if (sVanillaReanimNames.TryGetValue(kv.Key.Substring("pvz:reanim/".Length), out type)) types.Add(type);
						}
						foreach (int type in types)
						{
							ReanimatorDefinition def = ResolveVanillaReanimByTypeLocked(type);
							if (def != null && type >= 0 && type < ReanimatorXnaHelpers.gReanimatorDefArray.Length) { sAppliedVanillaReanims[type] = def; ReanimatorXnaHelpers.gReanimatorDefArray[type] = def; }
						}
					}
				}
				catch { }
			}
		}

		internal static bool TryGetLocalizedFontRenderer(int theLocFont, out IModFontRenderer renderer)
		{
			renderer = null;
			if (!sHasOverrides) { EnsureInitialized(); if (!sHasOverrides) return false; }
			// Loc_Font.kArial -> Arial; otherwise Yahei (localized main font override)
			string en = Enum.GetName(typeof(Loc_Font), theLocFont);
			string name = en != null && en.IndexOf("Arial", StringComparison.OrdinalIgnoreCase) >= 0 ? "Arial" : "Yahei";
			Font f; if (!TryGetFont("pvz:font/" + name, out f) || f == null) return false;
			renderer = f.mModRenderer; return renderer != null;
		}

		internal static bool TryGetLocalizedFont(string theName, out Font font) { return TryGetFont("pvz:font/" + theName, out font); }

		/// <summary>按原版位图字体度量文字宽度；即使原 Font 已原地绑定替换 renderer，也临时测量其原始底层字形。</summary>
		internal static int MeasureOriginalBuiltinFontWidth(string theRawFieldName, Font theFallback, string theText)
		{
			lock (sLock)
			{
				Font original; if (string.IsNullOrEmpty(theRawFieldName) || !sFontOriginalFields.TryGetValue(theRawFieldName.ToUpperInvariant(), out original) || original == null) original = theFallback;
				if (original == null) return 0;
				IModFontRenderer savedRenderer = original.mModRenderer; bool savedSuppress = original.mSuppressPackLocalized;
				try { original.mModRenderer = null; original.mSuppressPackLocalized = true; return original.StringWidth(theText ?? string.Empty); }
				finally { original.mModRenderer = savedRenderer; original.mSuppressPackLocalized = savedSuppress; }
			}
		}

		// ================= self-test helpers =================
		internal static void ResetForSelfTest(string theRoot)
		{
			lock (sLock) { sModPackRootsForTest = null; RestoreBuiltinOverridesLocked(); DisposeCachesLocked(); sReanims.Clear(); RemoveModPacksLocked(); foreach (ResourcePackInfo p in sPacks.Values) { try { p.Source?.Dispose(); } catch { } } sPacks.Clear(); sEnabledHighFirst.Clear(); sResolved.Clear(); sOrderIds.Clear(); sInitialized = true; sRootOverride = theRoot; LoadFromDiskLocked(theRoot, false); }
		}

		/// <summary>自检专用：注入临时 MOD 目录并刷新内置资源覆盖；传 null 恢复真实 ModLoader 状态。</summary>
		internal static void SetModPackRootsForSelfTest(List<KeyValuePair<string, string>> theRoots, string theRoot)
		{
			lock (sLock)
			{
				sModPackRootsForTest = theRoots;
				sRootOverride = theRoot;
				if (!sInitialized) { sInitialized = true; LoadFromDiskLocked(theRoot, false); }
				RemoveModPacksLocked();
				AppendModPacksLocked();
				RebuildResolverLocked(true);
			}
		}
	}
}
