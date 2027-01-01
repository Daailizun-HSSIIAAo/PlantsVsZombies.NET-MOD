// ============================================================================
// 模组生态 A-01 / A-02 / A-13：MOD 清单扩展、内容哈希、打包与校验
//
//   * 清单兼容字段（旧 mod.json 缺省时保持原行为）：
//       schemaVersion  清单结构版本（当前 1）
//       apiVersion     需要的宿主 MOD API 版本 "major.minor"（同主版本且次版本不高于宿主即可）
//       contentHash    打包工具计算的内容哈希 "sha256:<hex>"
//       locale         默认语言/区域，例如 "zh-CN"
//       entry          入口程序集（assembly 的别名）
//       content        数据内容索引路径（默认 content.json，可省略）
//   * contentHash = SHA-256("pvz-mod-content-v1\n" + 规范化清单(去掉 contentHash) + "\n"
//                          + 排序后的每个包内文件路径 + "\n" + 文件 SHA-256 + "\n")；
//     mod.json 本身只通过规范化清单参与，不按原始字节参与。
//   * 本文件同时提供 pack / validate / init 的实现（CLI 入口在 ModPackageCli）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	/// <summary>宿主 MOD API 版本策略：主版本必须一致，次版本只能向后兼容（MOD 要求的次版本不得高于宿主）。</summary>
	public static class ModApiVersionPolicy
	{
		public const int HostMajor = 1;
		public const int HostMinor = 0;
		public static string HostVersion { get { return HostMajor + "." + HostMinor; } }

		public static bool TryParse(string theText, out int theMajor, out int theMinor)
		{
			theMajor = 0; theMinor = 0;
			if (string.IsNullOrWhiteSpace(theText)) return false;
			string s = theText.Trim();
			if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
			string[] parts = s.Split('.');
			if (parts.Length < 1 || parts.Length > 2) return false;
			int major;
			if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major) || major < 0) return false;
			int minor = 0;
			if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor) || minor < 0)) return false;
			theMajor = major; theMinor = minor;
			return true;
		}

		/// <summary>检查清单声明的 apiVersion；空/缺省视为兼容。返回 false 时给出可直接展示的错误信息。</summary>
		public static bool Check(string theDeclared, out string theError, out string theWarning)
		{
			theError = null; theWarning = null;
			if (string.IsNullOrWhiteSpace(theDeclared)) return true;
			int major, minor;
			if (!TryParse(theDeclared, out major, out minor))
			{
				theError = "apiVersion 格式非法（需要 major.minor）: " + theDeclared;
				return false;
			}
			if (major != HostMajor)
			{
				theError = "MOD 需要 MOD API v" + theDeclared + "，宿主提供 v" + HostVersion + "（主版本不兼容）";
				return false;
			}
			if (minor > HostMinor)
			{
				theError = "MOD 需要 MOD API v" + theDeclared + "，宿主仅提供 v" + HostVersion + "（次版本高于宿主）";
				return false;
			}
			if (minor < HostMinor)
			{
				theWarning = "MOD 声明 apiVersion v" + theDeclared + "，宿主提供 v" + HostVersion + "（同主版本向后兼容）";
			}
			return true;
		}
	}

	/// <summary>清单结构常量与字段白名单（供校验器与加载器共用）。</summary>
	public static class ModManifestSchema
	{
		public const int CurrentSchemaVersion = 1;
		public const string DefaultContentFile = "content.json";
		public const int MaxManifestBytes = 1024 * 1024;
		public const int MaxJsonDepth = 32;
		public const int MaxFilesInPackage = 4096;
		public const int MaxSingleFileBytes = 64 * 1024 * 1024;
		public const int MaxPackageBytes = 256 * 1024 * 1024;
		public const int MaxPngDimension = 8192;

		public static readonly string[] KnownFields = new string[]
		{
			"id", "name", "version", "author", "description", "assembly", "entry", "content",
			"order", "enabled", "patchClasses", "shared", "exportedLibraries",
			"dependencies", "optionalDependencies", "interactions", "linkedMods",
			"schemaVersion", "apiVersion", "contentHash", "locale"
		};

		public static bool IsKnownField(string theName)
		{
			for (int i = 0; i < KnownFields.Length; i++) if (string.Equals(KnownFields[i], theName, StringComparison.Ordinal)) return true;
			return false;
		}

		public const int ContentJsonSchemaVersion = 1;

		/// <summary>JSON 最大嵌套深度（对象/数组层数）。超过返回 false。</summary>
		public static bool CheckJsonDepth(JToken theToken, int theMaxDepth, out string theError)
		{
			theError = null;
			return CheckDepthRecursive(theToken, 0, theMaxDepth, out theError);
		}

		private static bool CheckDepthRecursive(JToken theToken, int theDepth, int theMaxDepth, out string theError)
		{
			theError = null;
			if (theToken == null || theToken.Type == JTokenType.Null) return true;
			if (theToken is JObject obj)
			{
				if (theDepth + 1 > theMaxDepth) { theError = "JSON 嵌套深度超过上限 " + theMaxDepth; return false; }
				foreach (JProperty p in obj.Properties())
					if (!CheckDepthRecursive(p.Value, theDepth + 1, theMaxDepth, out theError)) return false;
				return true;
			}
			if (theToken is JArray arr)
			{
				if (theDepth + 1 > theMaxDepth) { theError = "JSON 嵌套深度超过上限 " + theMaxDepth; return false; }
				for (int i = 0; i < arr.Count; i++)
					if (!CheckDepthRecursive(arr[i], theDepth + 1, theMaxDepth, out theError)) return false;
				return true;
			}
			return true;
		}
	}

	/// <summary>校验/打包结果。</summary>
	public sealed class ModPackageReport
	{
		public readonly List<string> Errors = new List<string>();
		public readonly List<string> Warnings = new List<string>();
		public bool DryRun;
		public string Id = string.Empty;
		public string Name = string.Empty;
		public string Version = string.Empty;
		public string Kind = string.Empty; // code / data / resource / hybrid
		public string ContentHash = string.Empty;
		public string DeclaredContentHash = string.Empty;
		public bool ContentHashValid;
		public bool HasDeclaredHash;
		public int FileCount;
		public long TotalBytes;
		public bool Ok { get { return this.Errors.Count == 0; } }

		public string Summary
		{
			get
			{
				StringBuilder sb = new StringBuilder();
				sb.Append(this.Ok ? "PASS" : "FAIL");
				if (this.DryRun) sb.Append(" [dry-run]");
				sb.Append(" id=").Append(this.Id).Append(" version=").Append(this.Version).Append(" kind=").Append(this.Kind);
				sb.Append(" files=").Append(this.FileCount).Append(" hash=").Append(this.ContentHash);
				sb.Append(" errors=").Append(this.Errors.Count).Append(" warnings=").Append(this.Warnings.Count);
				foreach (string e in this.Errors) sb.Append("\n[ERROR] ").Append(e);
				foreach (string w in this.Warnings) sb.Append("\n[WARN] ").Append(w);
				return sb.ToString();
			}
		}
	}

	public sealed class ModPackageValidationOptions
	{
		/// <summary>已安装 MOD 的 id → 版本（用于依赖存在性与版本约束检查）；null 表示跳过依赖存在性检查。</summary>
		public IDictionary<string, string> KnownModVersions;
		public bool SkipDependencies;
		public bool SkipContentValidation;
		public bool CheckDeclaredHash = true;
		/// <summary>校验来源为加载器时放宽：允许缺少 id（回退目录名）等旧行为。</summary>
		public bool LenientLegacy;
	}

	public static class ModContentHasher
	{
		public const string HashPrefix = "sha256:";

		public static string Sha256Hex(byte[] theBytes)
		{
			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(theBytes ?? new byte[0]);
				StringBuilder sb = new StringBuilder(hash.Length * 2);
				for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
				return sb.ToString();
			}
		}

		/// <summary>规范化清单 JSON：按属性名序数排序、无空白、去掉 contentHash 与启用/顺序管理字段。用于哈希与跨平台稳定比较。</summary>
		public static string CanonicalManifestJson(JObject theManifest)
		{
			JObject clone = (JObject)theManifest.DeepClone();
			clone.Remove("contentHash");
			// enabled / order 由管理器/目录启停排序改写，是管理状态而非包内容：剔除后内容哈希在启停、调序后保持稳定，分享归档按 ID+哈希可达。
			clone.Remove("enabled");
			clone.Remove("order");
			JToken sorted = SortToken(clone);
			return sorted.ToString(Formatting.None);
		}

		private static JToken SortToken(JToken theToken)
		{
			if (theToken is JObject obj)
			{
				JObject result = new JObject();
				foreach (JProperty p in obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
				{
					result.Add(p.Name, SortToken(p.Value));
				}
				return result;
			}
			if (theToken is JArray arr)
			{
				JArray result = new JArray();
				foreach (JToken item in arr) result.Add(SortToken(item));
				return result;
			}
			return theToken.DeepClone();
		}

		public static string ComputeHash(JObject theManifestWithoutHash, IEnumerable<KeyValuePair<string, byte[]>> theFiles)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("pvz-mod-content-v1\n");
			sb.Append(CanonicalManifestJson(theManifestWithoutHash)).Append('\n');
			List<KeyValuePair<string, byte[]>> list = new List<KeyValuePair<string, byte[]>>(theFiles ?? Enumerable.Empty<KeyValuePair<string, byte[]>>());
			list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
			foreach (KeyValuePair<string, byte[]> kv in list)
			{
				sb.Append(kv.Key.Replace('\\', '/')).Append('\n').Append(Sha256Hex(kv.Value)).Append('\n');
			}
			return HashPrefix + Sha256Hex(Encoding.UTF8.GetBytes(sb.ToString()));
		}

		public static bool IsHashFormat(string theHash)
		{
			if (string.IsNullOrEmpty(theHash)) return false;
			if (!theHash.StartsWith(HashPrefix, StringComparison.OrdinalIgnoreCase)) return false;
			string hex = theHash.Substring(HashPrefix.Length);
			if (hex.Length != 64) return false;
			for (int i = 0; i < hex.Length; i++)
			{
				char c = hex[i];
				bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
				if (!ok) return false;
			}
			return true;
		}

		// ---------------- 目录 ----------------

		internal static Dictionary<string, byte[]> ReadDirectoryFiles(string theDir, out List<string> theErrors)
		{
			theErrors = new List<string>();
			Dictionary<string, byte[]> files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
			string root;
			string fullRoot;
			try
			{
				fullRoot = Path.GetFullPath(theDir);
				root = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			}
			catch (Exception ex) { theErrors.Add("MOD 目录无效: " + ex.Message); return files; }
			string[] all;
			// 以绝对路径枚举，确保与 root 前缀同形（相对路径传入时 GetFiles 返回相对路径会导致 Substring 越界）
			try { all = Directory.GetFiles(fullRoot, "*", SearchOption.AllDirectories); }
			catch (Exception ex) { theErrors.Add("扫描 MOD 目录失败: " + ex.Message); return files; }
			foreach (string full in all)
			{
				string rel;
				if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) rel = full.Substring(root.Length);
				else if (full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) rel = full.Substring(fullRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				else continue;
				rel = rel.Replace('\\', '/');
				if (string.Equals(rel, "mod.json", StringComparison.OrdinalIgnoreCase)) continue;
				if (theErrors.Count == 0 && files.Count >= ModManifestSchema.MaxFilesInPackage) { theErrors.Add("MOD 文件数超过上限 " + ModManifestSchema.MaxFilesInPackage); return files; }
				try
				{
					FileInfo fi = new FileInfo(full);
					if (fi.Length > ModManifestSchema.MaxSingleFileBytes) { theErrors.Add("单文件超过大小上限(" + ModManifestSchema.MaxSingleFileBytes + "): " + rel); continue; }
					files[rel] = File.ReadAllBytes(full);
				}
				catch (Exception ex) { theErrors.Add("读取文件失败 " + rel + ": " + ex.Message); }
			}
			return files;
		}

		public static string ComputeDirectoryHash(string theDir, JObject theManifest, out List<string> theErrors)
		{
			Dictionary<string, byte[]> files = ReadDirectoryFiles(theDir, out theErrors);
			if (theErrors.Count > 0) return string.Empty;
			return ComputeHash(theManifest, files);
		}

		// ---------------- ZIP 中央目录 ----------------

		internal sealed class RawZipEntry
		{
			public string Name;
			public int Method;
			public long CompressedSize;
			public long UncompressedSize;
			public long LocalHeaderOffset;
		}

		internal static bool ReadCentralDirectory(string theZipPath, List<RawZipEntry> theEntries, out string theError)
		{
			theError = null;
			try
			{
				byte[] bytes = File.ReadAllBytes(theZipPath);
				if (bytes.Length < 22) { theError = "ZIP 文件过小"; return false; }
				int eocd = -1;
				for (int i = bytes.Length - 22; i >= Math.Max(0, bytes.Length - 65557); i--)
				{
					if (bytes[i] == 0x50 && bytes[i + 1] == 0x4b && bytes[i + 2] == 0x05 && bytes[i + 3] == 0x06) { eocd = i; break; }
				}
				if (eocd < 0) { theError = "未找到 ZIP 结束记录（不是有效 ZIP）"; return false; }
				int entryCount = BitConverter.ToUInt16(bytes, eocd + 10);
				long cdOffset = BitConverter.ToUInt32(bytes, eocd + 16);
				long cdSize = BitConverter.ToUInt32(bytes, eocd + 12);
				if (entryCount == 0xFFFF || cdOffset == 0xFFFFFFFFU) { theError = "不支持 ZIP64 归档"; return false; }
				if (cdOffset < 0 || cdOffset + cdSize > bytes.Length) { theError = "ZIP 中央目录偏移非法"; return false; }
				int pos = (int)cdOffset;
				for (int i = 0; i < entryCount; i++)
				{
					if (pos + 46 > bytes.Length || BitConverter.ToUInt32(bytes, pos) != 0x02014b50) { theError = "ZIP 中央目录记录损坏"; return false; }
					RawZipEntry e = new RawZipEntry();
					e.Method = BitConverter.ToUInt16(bytes, pos + 10);
					e.CompressedSize = BitConverter.ToUInt32(bytes, pos + 20);
					e.UncompressedSize = BitConverter.ToUInt32(bytes, pos + 24);
					int nameLen = BitConverter.ToUInt16(bytes, pos + 28);
					int extraLen = BitConverter.ToUInt16(bytes, pos + 30);
					int commentLen = BitConverter.ToUInt16(bytes, pos + 32);
					e.LocalHeaderOffset = BitConverter.ToUInt32(bytes, pos + 42);
					if (pos + 46 + nameLen > bytes.Length) { theError = "ZIP 条目名越界"; return false; }
					e.Name = Encoding.UTF8.GetString(bytes, pos + 46, nameLen).Replace('\\', '/');
					theEntries.Add(e);
					pos += 46 + nameLen + extraLen + commentLen;
					if (theEntries.Count > ModManifestSchema.MaxFilesInPackage * 2) { theError = "ZIP 条目数超过上限"; return false; }
				}
				return true;
			}
			catch (Exception ex) { theError = "读取 ZIP 失败: " + ex.Message; return false; }
		}

		public static string ComputeZipHash(string theZipPath, JObject theManifest, out List<string> theErrors)
		{
			theErrors = new List<string>();
			List<RawZipEntry> entries = new List<RawZipEntry>();
			string err;
			if (!ReadCentralDirectory(theZipPath, entries, out err)) { theErrors.Add(err); return string.Empty; }
			try
			{
				using (ZipArchive zip = ZipFile.OpenRead(theZipPath))
				{
					Dictionary<string, ZipArchiveEntry> byName = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
					foreach (ZipArchiveEntry e in zip.Entries)
					{
						string n = e.FullName.Replace('\\', '/');
						if (n.EndsWith("/", StringComparison.Ordinal) || n.Length == 0) continue;
						byName[n] = e;
					}
					List<KeyValuePair<string, byte[]>> files = new List<KeyValuePair<string, byte[]>>();
					foreach (RawZipEntry raw in entries)
					{
						string n = raw.Name;
						if (n.EndsWith("/", StringComparison.Ordinal) || n.Length == 0) continue;
						if (string.Equals(n, "mod.json", StringComparison.OrdinalIgnoreCase)) continue;
						ZipArchiveEntry ze;
						if (!byName.TryGetValue(n, out ze)) { theErrors.Add("ZIP 条目不可读: " + n); continue; }
						if (ze.Length > ModManifestSchema.MaxSingleFileBytes) { theErrors.Add("单文件超过大小上限: " + n); continue; }
						using (Stream s = ze.Open()) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); files.Add(new KeyValuePair<string, byte[]>(n, ms.ToArray())); }
					}
					if (theErrors.Count > 0) return string.Empty;
					return ComputeHash(theManifest, files);
				}
			}
			catch (Exception ex) { theErrors.Add("读取 ZIP 内容失败: " + ex.Message); return string.Empty; }
		}
	}

	public static class ModPackageValidator
	{
		internal static bool IsSafeRelativePath(string thePath)
		{
			if (string.IsNullOrEmpty(thePath)) return false;
			string p = thePath.Replace('\\', '/');
			if (p.StartsWith("/", StringComparison.Ordinal) || p.IndexOf(':') >= 0 || p.IndexOf('\0') >= 0) return false;
			foreach (string seg in p.Split('/'))
			{
				if (seg.Length == 0 || seg == "." || seg == "..") return false;
			}
			return true;
		}

		public static bool TryParseManifestJson(string theJson, out JObject theManifest, out string theError)
		{
			theManifest = null; theError = null;
			if (string.IsNullOrEmpty(theJson)) { theError = "mod.json 为空"; return false; }
			if (Encoding.UTF8.GetByteCount(theJson) > ModManifestSchema.MaxManifestBytes) { theError = "mod.json 超过 1MB 上限"; return false; }
			try
			{
				JToken tok = JToken.Parse(theJson, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore, LineInfoHandling = LineInfoHandling.Ignore });
				JObject obj = tok as JObject;
				if (obj == null) { theError = "mod.json 根节点必须是 JSON 对象"; return false; }
				string depthErr;
				if (!ModManifestSchema.CheckJsonDepth(obj, ModManifestSchema.MaxJsonDepth, out depthErr)) { theError = depthErr; return false; }
				theManifest = obj;
				return true;
			}
			catch (Exception ex) { theError = "mod.json 解析失败: " + ex.Message; return false; }
		}

		/// <summary>校验清单对象并填充基本信息/错误；加载器与校验器共用同一规则（通过 options.LenientLegacy 兼容旧行为）。</summary>
		public static bool ValidateManifestObject(JObject theManifest, ModPackageValidationOptions theOptions, ModPackageReport theReport, out string theId, out string theContentPath)
		{
			theId = string.Empty; theContentPath = null;
			ModPackageValidationOptions o = theOptions ?? new ModPackageValidationOptions();
			if (theManifest == null) { theReport.Errors.Add("缺少 mod.json 清单"); return false; }
			int errorsBefore = theReport.Errors.Count;

			foreach (JProperty prop in theManifest.Properties())
			{
				if (!ModManifestSchema.IsKnownField(prop.Name)) theReport.Warnings.Add("未知清单字段（已忽略）: " + prop.Name);
			}

			// schemaVersion
			JToken schemaTok = theManifest["schemaVersion"];
			if (schemaTok != null)
			{
				int schema;
				if (schemaTok.Type != JTokenType.Integer || !int.TryParse(schemaTok.ToString(), out schema) || schema < 1)
					theReport.Errors.Add("schemaVersion 必须是正整数");
				else if (schema > ModManifestSchema.CurrentSchemaVersion)
					theReport.Errors.Add("不支持的 schemaVersion: " + schema + "（宿主支持到 " + ModManifestSchema.CurrentSchemaVersion + "）");
			}

			// id
			JToken idTok = theManifest["id"];
			string id = idTok != null && idTok.Type == JTokenType.String ? ((string)idTok).Trim() : null;
			if (string.IsNullOrEmpty(id))
			{
				if (!o.LenientLegacy) theReport.Errors.Add("id 必填且必须是非空字符串");
			}
			else if (id.Length > 64 || id == "." || id == ".." || id.IndexOfAny(new[] { '/', '\\', ':', '\0', ' ' }) >= 0)
			{
				theReport.Errors.Add("id 非法（最多 64 字符，不能含路径分隔符/冒号/空格）: " + id);
			}
			else
			{
				foreach (char c in id)
				{
					if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) { theReport.Errors.Add("id 含非法字符: " + id); break; }
				}
			}
			theId = id ?? string.Empty;
			theReport.Id = theId;

			// name/version/author/description
			foreach (string key in new[] { "name", "version", "author", "description" })
			{
				JToken t = theManifest[key];
				if (t != null && t.Type != JTokenType.String && t.Type != JTokenType.Null) theReport.Errors.Add(key + " 必须是字符串");
			}
			theReport.Name = theManifest["name"] != null && theManifest["name"].Type == JTokenType.String ? (string)theManifest["name"] : theId;
			theReport.Version = theManifest["version"] != null && theManifest["version"].Type == JTokenType.String ? (string)theManifest["version"] : "0.0.0";

			// apiVersion
			JToken apiTok = theManifest["apiVersion"];
			if (apiTok != null && apiTok.Type != JTokenType.Null)
			{
				if (apiTok.Type != JTokenType.String) theReport.Errors.Add("apiVersion 必须是字符串（例如 \"1.0\"）");
				else
				{
					string err, warn;
					if (!ModApiVersionPolicy.Check((string)apiTok, out err, out warn))
					{
						theReport.Errors.Add(err);
					}
					else if (warn != null) theReport.Warnings.Add(warn);
				}
			}

			// locale
			JToken localeTok = theManifest["locale"];
			if (localeTok != null && localeTok.Type != JTokenType.Null)
			{
				if (localeTok.Type != JTokenType.String) theReport.Errors.Add("locale 必须是字符串（例如 \"zh-CN\"）");
				else
				{
					string loc = ((string)localeTok).Trim();
					if (loc.Length > 0 && !IsValidLocale(loc)) theReport.Errors.Add("locale 格式非法: " + loc);
				}
			}

			// entry / assembly
			string entry = null, assembly = null;
			JToken entryTok = theManifest["entry"];
			JToken asmTok = theManifest["assembly"];
			if (entryTok != null && entryTok.Type != JTokenType.Null)
			{
				if (entryTok.Type != JTokenType.String) theReport.Errors.Add("entry 必须是字符串");
				else entry = ((string)entryTok).Trim();
			}
			if (asmTok != null && asmTok.Type != JTokenType.Null)
			{
				if (asmTok.Type != JTokenType.String) theReport.Errors.Add("assembly 必须是字符串");
				else assembly = ((string)asmTok).Trim();
			}
			if (entry != null && entry.Length == 0) entry = null;
			if (assembly != null && assembly.Length == 0) assembly = null;
			if (entry != null && assembly != null && !string.Equals(entry, assembly, StringComparison.OrdinalIgnoreCase))
			{
				theReport.Warnings.Add("同时声明 entry 与 assembly 且不一致，使用 entry=" + entry);
			}
			string effectiveAssembly = entry ?? assembly;
			if (effectiveAssembly != null)
			{
				if (!effectiveAssembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) theReport.Errors.Add("入口程序集必须是 .dll 相对路径: " + effectiveAssembly);
				else if (!IsSafeRelativePath(effectiveAssembly)) theReport.Errors.Add("入口程序集必须是 MOD 目录内的安全相对路径: " + effectiveAssembly);
			}

			// content
			JToken contentTok = theManifest["content"];
			string content = null;
			if (contentTok != null && contentTok.Type != JTokenType.Null)
			{
				if (contentTok.Type != JTokenType.String) theReport.Errors.Add("content 必须是字符串（相对路径）");
				else
				{
					content = ((string)contentTok).Trim();
					if (content.Length == 0) content = null;
					else if (!IsSafeRelativePath(content)) { theReport.Errors.Add("content 必须是 MOD 目录内的安全相对路径: " + content); content = null; }
					else if (!content.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) { theReport.Errors.Add("content 必须是 .json 文件: " + content); content = null; }
				}
			}
			theContentPath = content;

			// order / enabled / shared
			JToken orderTok = theManifest["order"];
			if (orderTok != null && orderTok.Type != JTokenType.Integer) theReport.Errors.Add("order 必须是整数");
			JToken enabledTok = theManifest["enabled"];
			if (enabledTok != null && enabledTok.Type != JTokenType.Boolean) theReport.Errors.Add("enabled 必须是布尔值");
			JToken sharedTok = theManifest["shared"];
			if (sharedTok != null && sharedTok.Type != JTokenType.Boolean) theReport.Errors.Add("shared 必须是布尔值");

			// patchClasses / exportedLibraries / dependencies arrays
			foreach (string key in new[] { "patchClasses", "exportedLibraries", "dependencies", "optionalDependencies" })
			{
				JToken t = theManifest[key];
				if (t != null && t.Type != JTokenType.Array) theReport.Errors.Add(key + " 必须是数组");
			}

			// contentHash format
			JToken hashTok = theManifest["contentHash"];
			if (hashTok != null && hashTok.Type != JTokenType.Null)
			{
				if (hashTok.Type != JTokenType.String || !ModContentHasher.IsHashFormat((string)hashTok))
					theReport.Errors.Add("contentHash 必须是 \"sha256:<64位十六进制>\"");
				else
				{
					theReport.HasDeclaredHash = true;
					theReport.DeclaredContentHash = ((string)hashTok).Trim();
				}
			}

			// dependencies constraints + existence
			if (!o.SkipDependencies)
			{
				JToken depsTok = theManifest["dependencies"];
				if (depsTok is JArray deps)
				{
					foreach (JToken item in deps)
					{
						string depId = null; string constraint = null;
						if (item.Type == JTokenType.String) depId = ((string)item).Trim();
						else if (item.Type == JTokenType.Object)
						{
							depId = ((string)item["mod"] ?? (string)item["id"] ?? string.Empty).Trim();
							JToken vt = item["version"] ?? item["versionRange"];
							if (vt != null && vt.Type == JTokenType.String) constraint = ((string)vt).Trim();
						}
						if (string.IsNullOrEmpty(depId)) { theReport.Errors.Add("dependencies 含空 id"); continue; }
						string knownVer = null;
						bool known = o.KnownModVersions != null && TryGetIgnoreCase(o.KnownModVersions, depId, out knownVer);
						if (o.KnownModVersions != null && !known && !string.Equals(depId, theId, StringComparison.OrdinalIgnoreCase))
						{
							theReport.Errors.Add("缺少依赖 MOD: " + depId);
							continue;
						}
						if (known && !string.IsNullOrEmpty(constraint))
						{
							string verr;
							if (!VersionConstraint.Matches(knownVer, constraint, out verr))
								theReport.Errors.Add("依赖 " + depId + " 版本不满足 " + constraint + "（已安装 " + knownVer + "）" + (verr != null ? ": " + verr : string.Empty));
						}
					}
				}
			}

			return theReport.Errors.Count == errorsBefore;
		}

		private static bool TryGetIgnoreCase(IDictionary<string, string> theMap, string theKey, out string theValue)
		{
			theValue = null;
			if (theMap == null) return false;
			if (theMap.TryGetValue(theKey, out theValue)) return true;
			foreach (KeyValuePair<string, string> kv in theMap)
			{
				if (string.Equals(kv.Key, theKey, StringComparison.OrdinalIgnoreCase)) { theValue = kv.Value; return true; }
			}
			return false;
		}

		public static bool IsValidLocale(string theLocale)
		{
			if (string.IsNullOrEmpty(theLocale) || theLocale.Length > 32) return false;
			string[] parts = theLocale.Split('-', '_');
			if (parts.Length < 1 || parts.Length > 3) return false;
			foreach (string p in parts)
			{
				if (p.Length < 2 || p.Length > 8) return false;
				foreach (char c in p) if (!char.IsLetterOrDigit(c)) return false;
			}
			return true;
		}

		// ---------------- 目录 ----------------

		public static ModPackageReport ValidateDirectory(string theDir, ModPackageValidationOptions theOptions = null)
		{
			ModPackageValidationOptions o = theOptions ?? new ModPackageValidationOptions();
			ModPackageReport report = new ModPackageReport { DryRun = true };
			if (string.IsNullOrEmpty(theDir) || !Directory.Exists(theDir)) { report.Errors.Add("MOD 目录不存在: " + theDir); return report; }
			string manifestPath = Path.Combine(theDir, "mod.json");
			if (!File.Exists(manifestPath)) { report.Errors.Add("缺少 mod.json"); return report; }

			JObject manifest;
			string err;
			try
			{
				string text = File.ReadAllText(manifestPath, Encoding.UTF8);
				if (!TryParseManifestJson(text, out manifest, out err)) { report.Errors.Add(err); return report; }
			}
			catch (Exception ex) { report.Errors.Add("读取 mod.json 失败: " + ex.Message); return report; }

			string id, contentPath;
			ValidateManifestObject(manifest, o, report, out id, out contentPath);

			// 入口程序集存在性
			string entry = (string)manifest["entry"] ?? (string)manifest["assembly"];
			if (!string.IsNullOrEmpty(entry) && IsSafeRelativePath(entry))
			{
				string full = Path.GetFullPath(Path.Combine(theDir, entry));
				string rootFull = Path.GetFullPath(theDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
				if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) report.Errors.Add("入口程序集越出 MOD 目录: " + entry);
				else if (!File.Exists(full)) report.Errors.Add("声明的入口程序集不存在: " + entry);
			}
			bool hasDll = entry != null && File.Exists(Path.Combine(theDir, entry ?? string.Empty));
			if (!hasDll && Directory.Exists(theDir))
			{
				hasDll = Directory.GetFiles(theDir, "*.dll").Any(f => !Path.GetFileName(f).Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("0_", StringComparison.Ordinal));
			}

			// 文件清单校验
			Dictionary<string, byte[]> files = ModContentHasher.ReadDirectoryFiles(theDir, out List<string> fileErrors);
			foreach (string fe in fileErrors) report.Errors.Add(fe);
			report.FileCount = files.Count;
			long total = 0;
			foreach (byte[] b in files.Values) total += b.Length;
			report.TotalBytes = total;
			if (total > ModManifestSchema.MaxPackageBytes) report.Errors.Add("包总体积超过上限 " + ModManifestSchema.MaxPackageBytes);

			// content.json 存在性 / 内容校验
			string contentRel = contentPath ?? (files.Keys.FirstOrDefault(k => string.Equals(k, ModManifestSchema.DefaultContentFile, StringComparison.OrdinalIgnoreCase)));
			bool hasContent = contentRel != null;
			if (contentPath != null && !hasContent) report.Errors.Add("声明的 content 文件不存在: " + contentPath);
			bool hasAssets = files.Keys.Any(k => k.StartsWith("assets/", StringComparison.OrdinalIgnoreCase));
			report.Kind = hasDll && hasContent ? "hybrid" : hasDll ? "code" : hasContent ? "data" : "resource";

			// PNG 尺寸校验（所有 png）
			foreach (KeyValuePair<string, byte[]> kv in files)
			{
				if (!kv.Key.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
				string pngErr;
				if (!ValidatePng(kv.Value, out pngErr)) report.Errors.Add("PNG 校验失败 " + kv.Key + ": " + pngErr);
			}
			// JSON 深度校验（content.json 与其它顶层数据 json，manifest 之外）
			foreach (KeyValuePair<string, byte[]> kv in files)
			{
				if (!kv.Key.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
				if (kv.Key.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
				if (kv.Value.Length > 8 * 1024 * 1024) { report.Errors.Add("JSON 文件过大: " + kv.Key); continue; }
				try
				{
					JToken tok = JToken.Parse(Encoding.UTF8.GetString(kv.Value));
					string derr;
					if (!ModManifestSchema.CheckJsonDepth(tok, ModManifestSchema.MaxJsonDepth, out derr)) report.Errors.Add(kv.Key + ": " + derr);
				}
				catch (Exception ex) { report.Errors.Add("JSON 解析失败 " + kv.Key + ": " + ex.Message); }
			}
			if (hasContent && !o.SkipContentValidation)
			{
				string json = Encoding.UTF8.GetString(files[contentRel]);
				List<string> contentErrors = ModDataContentLoader.ValidateDocumentJson(json, string.IsNullOrEmpty(id) ? "unknown" : id, files);
				foreach (string ce in contentErrors) report.Errors.Add("content: " + ce);
			}

			// 哈希
			if (report.Errors.Count == 0 || files.Count > 0)
			{
				List<string> herrs;
				string computed = ModContentHasher.ComputeDirectoryHash(theDir, manifest, out herrs);
				report.ContentHash = computed;
				if (report.HasDeclaredHash)
				{
					report.ContentHashValid = string.Equals(computed, report.DeclaredContentHash, StringComparison.OrdinalIgnoreCase);
					if (o.CheckDeclaredHash && !report.ContentHashValid && computed.Length > 0)
						report.Errors.Add("contentHash 不匹配（内容被篡改或打包后修改）：声明 " + report.DeclaredContentHash + "，实际 " + computed);
				}
			}
			return report;
		}

		public static bool ValidatePng(byte[] theBytes, out string theError)
		{
			theError = null;
			if (theBytes == null || theBytes.Length < 33) { theError = "PNG 数据不完整"; return false; }
			byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
			for (int i = 0; i < 8; i++) if (theBytes[i] != sig[i]) { theError = "PNG 文件头非法"; return false; }
			if (theBytes[12] != 'I' || theBytes[13] != 'H' || theBytes[14] != 'D' || theBytes[15] != 'R') { theError = "缺少 IHDR 块"; return false; }
			uint width = ((uint)theBytes[16] << 24) | ((uint)theBytes[17] << 16) | ((uint)theBytes[18] << 8) | theBytes[19];
			uint height = ((uint)theBytes[20] << 24) | ((uint)theBytes[21] << 16) | ((uint)theBytes[22] << 8) | theBytes[23];
			if (width == 0 || height == 0 || width > ModManifestSchema.MaxPngDimension || height > ModManifestSchema.MaxPngDimension)
			{
				theError = "PNG 尺寸非法/超过上限 " + width + "x" + height;
				return false;
			}
			return true;
		}

		// ---------------- ZIP ----------------

		public static ModPackageReport ValidateZip(string theZipPath, ModPackageValidationOptions theOptions = null)
		{
			ModPackageValidationOptions o = theOptions ?? new ModPackageValidationOptions();
			ModPackageReport report = new ModPackageReport { DryRun = true };
			if (string.IsNullOrEmpty(theZipPath) || !File.Exists(theZipPath)) { report.Errors.Add("ZIP 文件不存在: " + theZipPath); return report; }
			FileInfo fi = new FileInfo(theZipPath);
			if (fi.Length > ModManifestSchema.MaxPackageBytes + 1024 * 1024) report.Errors.Add("ZIP 文件超过体积上限");

			List<ModContentHasher.RawZipEntry> rawEntries = new List<ModContentHasher.RawZipEntry>();
			string err;
			if (!ModContentHasher.ReadCentralDirectory(theZipPath, rawEntries, out err)) { report.Errors.Add(err); return report; }

			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			int fileCount = 0; long total = 0;
			foreach (ModContentHasher.RawZipEntry e in rawEntries)
			{
				string name = e.Name;
				if (name.EndsWith("/", StringComparison.Ordinal))
				{
					string dirPart = name.TrimEnd('/');
					if (dirPart.Length > 0 && !IsSafeRelativePath(dirPart)) report.Errors.Add("ZIP 目录路径非法/穿越: " + name);
					continue;
				}
				fileCount++;
				if (!IsSafeRelativePath(name)) { report.Errors.Add("ZIP 条目路径非法/穿越: " + name); continue; }
				if (!seen.Add(name)) report.Errors.Add("ZIP 存在重复路径: " + name);
				if (e.Method != 0 && e.Method != 8) report.Errors.Add("ZIP 条目使用不支持的压缩方式(" + e.Method + "): " + name);
				if (e.UncompressedSize > ModManifestSchema.MaxSingleFileBytes) report.Errors.Add("ZIP 单文件超过大小上限: " + name);
				total += e.UncompressedSize;
			}
			if (fileCount > ModManifestSchema.MaxFilesInPackage) report.Errors.Add("ZIP 文件数超过上限 " + ModManifestSchema.MaxFilesInPackage);
			if (total > ModManifestSchema.MaxPackageBytes) report.Errors.Add("ZIP 解压总体积超过上限 " + ModManifestSchema.MaxPackageBytes);
			report.FileCount = Math.Max(0, fileCount - 1);
			report.TotalBytes = total;
			if (report.Errors.Count > 0) return report;
			if (!seen.Contains("mod.json")) { report.Errors.Add("ZIP 根目录缺少 mod.json"); return report; }

			try
			{
				using (ZipArchive zip = ZipFile.OpenRead(theZipPath))
				{
					Dictionary<string, ZipArchiveEntry> map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
					foreach (ZipArchiveEntry ze in zip.Entries)
					{
						string n = ze.FullName.Replace('\\', '/');
						if (!n.EndsWith("/", StringComparison.Ordinal) && n.Length > 0) map[n] = ze;
					}
					ZipArchiveEntry manifestEntry;
					if (!map.TryGetValue("mod.json", out manifestEntry)) { report.Errors.Add("ZIP 根目录缺少 mod.json"); return report; }
					if (manifestEntry.Length > ModManifestSchema.MaxManifestBytes) { report.Errors.Add("mod.json 超过 1MB 上限"); return report; }
					string manifestText;
					using (Stream s = manifestEntry.Open()) using (StreamReader sr = new StreamReader(s, Encoding.UTF8)) manifestText = sr.ReadToEnd();
					JObject manifest;
					if (!TryParseManifestJson(manifestText, out manifest, out err)) { report.Errors.Add(err); return report; }
					string id, contentPath;
					ValidateManifestObject(manifest, o, report, out id, out contentPath);

					string entry = (string)manifest["entry"] ?? (string)manifest["assembly"];
					bool hasDll = entry != null ? map.ContainsKey(entry) : map.Keys.Any(k => k.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !k.Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(k).StartsWith("0_", StringComparison.Ordinal));
					if (entry != null && !map.ContainsKey(entry)) report.Errors.Add("声明的入口程序集不存在: " + entry);

					string contentRel = contentPath ?? (map.ContainsKey(ModManifestSchema.DefaultContentFile) ? ModManifestSchema.DefaultContentFile : null);
					bool hasContent = contentRel != null;
					if (contentPath != null && !hasContent) report.Errors.Add("声明的 content 文件不存在: " + contentPath);
					report.Kind = hasDll && hasContent ? "hybrid" : hasDll ? "code" : hasContent ? "data" : "resource";

					// 读取关键文件做内容校验（避免整包解压到内存）
					byte[] ReadEntry(ZipArchiveEntry ze)
					{
						using (Stream s = ze.Open()) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
					}
					// PNG 尺寸
					foreach (KeyValuePair<string, ZipArchiveEntry> kv in map)
					{
						if (!kv.Key.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
						if (kv.Value.Length > 16 * 1024 * 1024) { report.Errors.Add("PNG 文件过大: " + kv.Key); continue; }
						string perr;
						if (!ValidatePng(ReadEntry(kv.Value), out perr)) report.Errors.Add("PNG 校验失败 " + kv.Key + ": " + perr);
					}
					if (hasContent && !o.SkipContentValidation)
					{
						if (map[contentRel].Length > 4 * 1024 * 1024) report.Errors.Add("content 文件过大: " + contentRel);
						else
						{
							Dictionary<string, byte[]> contentFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
							foreach (KeyValuePair<string, ZipArchiveEntry> kv in map)
							{
								// 体积大的条目只登记 key（文件存在性校验需要），内容读取限 4MB。
								contentFiles[kv.Key] = kv.Value.Length <= 4 * 1024 * 1024 ? ReadEntry(kv.Value) : new byte[0];
							}
							string json = Encoding.UTF8.GetString(contentFiles[contentRel]);
							foreach (string ce in ModDataContentLoader.ValidateDocumentJson(json, string.IsNullOrEmpty(id) ? "unknown" : id, contentFiles)) report.Errors.Add("content: " + ce);
						}
					}

					List<string> herrs;
					string computed = ModContentHasher.ComputeZipHash(theZipPath, manifest, out herrs);
					report.ContentHash = computed;
					foreach (string he in herrs) report.Errors.Add(he);
					if (report.HasDeclaredHash && computed.Length > 0)
					{
						report.ContentHashValid = string.Equals(computed, report.DeclaredContentHash, StringComparison.OrdinalIgnoreCase);
						if (o.CheckDeclaredHash && !report.ContentHashValid) report.Errors.Add("contentHash 不匹配（内容被篡改或打包后修改）：声明 " + report.DeclaredContentHash + "，实际 " + computed);
					}
				}
			}
			catch (Exception ex) { report.Errors.Add("ZIP 校验异常: " + ex.Message); }
			return report;
		}
	}

	/// <summary>简单依赖版本约束：支持 &gt;= &lt;= &gt; &lt; = == 与逗号/空格分隔的组合；空约束恒真。</summary>
	public static class VersionConstraint
	{
		public static bool Matches(string theVersion, string theConstraint, out string theError)
		{
			theError = null;
			int[] actual = ParseVersion(theVersion);
			if (actual == null) { theError = "已安装版本无法解析: " + theVersion; return false; }
			if (string.IsNullOrWhiteSpace(theConstraint)) return true;
			string[] parts = theConstraint.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
			foreach (string raw in parts)
			{
				string part = raw.Trim();
				if (part.Length == 0) continue;
				string op = "=";
				foreach (string candidate in new[] { ">=", "<=", "==", ">", "<", "=" })
				{
					if (part.StartsWith(candidate, StringComparison.Ordinal)) { op = candidate; part = part.Substring(candidate.Length).Trim(); break; }
				}
				if (op == "==") op = "=";
				int[] required = ParseVersion(part);
				if (required == null) { theError = "无法解析版本约束: " + raw; return false; }
				int cmp = CompareVersions(actual, required);
				bool ok = op == "=" ? cmp == 0 : op == ">=" ? cmp >= 0 : op == "<=" ? cmp <= 0 : op == ">" ? cmp > 0 : cmp < 0;
				if (!ok) return false;
			}
			return true;
		}

		private static int[] ParseVersion(string theVersion)
		{
			if (string.IsNullOrWhiteSpace(theVersion)) return null;
			string s = theVersion.Trim();
			if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
			int dash = s.IndexOf('-');
			if (dash >= 0) s = s.Substring(0, dash);
			string[] parts = s.Split('.');
			int[] nums = new int[3];
			for (int i = 0; i < parts.Length && i < 3; i++)
			{
				int n;
				if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n)) return null;
				nums[i] = n;
			}
			return nums;
		}

		private static int CompareVersions(int[] a, int[] b)
		{
			for (int i = 0; i < 3; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
			return 0;
		}
	}

	/// <summary>打包工具：把源目录打包为 ZIP，写入 contentHash 并保持所有文件相对路径。</summary>
	public static class ModPackager
	{
		public static ModPackageReport Pack(string theSourceDir, string theOutZipPath)
		{
			ModPackageReport report = ModPackageValidator.ValidateDirectory(theSourceDir, new ModPackageValidationOptions { SkipDependencies = true });
			if (!report.Ok) return report;
			try
			{
				string manifestPath = Path.Combine(theSourceDir, "mod.json");
				JObject manifest = JObject.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
				string hash = report.ContentHash;
				manifest["contentHash"] = hash;

				Dictionary<string, byte[]> files = ModContentHasher.ReadDirectoryFiles(theSourceDir, out List<string> fileErrors);
				if (fileErrors.Count > 0) { foreach (string fe in fileErrors) report.Errors.Add(fe); return report; }

				string outFull = Path.GetFullPath(theOutZipPath);
				string parent = Path.GetDirectoryName(outFull);
				if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
				if (File.Exists(outFull)) File.Delete(outFull);
				// 按相对路径序数排序写出，保证归档可复现
				using (FileStream fs = File.Create(outFull))
				using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
				{
					ZipArchiveEntry manifestEntry = zip.CreateEntry("mod.json", CompressionLevel.Optimal);
					using (Stream s = manifestEntry.Open()) using (StreamWriter w = new StreamWriter(s, new UTF8Encoding(false))) w.Write(manifest.ToString(Formatting.Indented).Replace("\r\n", "\n"));
					foreach (KeyValuePair<string, byte[]> kv in files.OrderBy(k => k.Key, StringComparer.Ordinal))
					{
						ZipArchiveEntry e = zip.CreateEntry(kv.Key, CompressionLevel.Optimal);
						using (Stream s = e.Open()) s.Write(kv.Value, 0, kv.Value.Length);
					}
				}
				// 打包后自检：ZIP 校验通过且哈希一致
				ModPackageReport verify = ModPackageValidator.ValidateZip(outFull, new ModPackageValidationOptions { SkipDependencies = true });
				foreach (string w in verify.Warnings) report.Warnings.Add(w);
				if (!verify.Ok) { foreach (string e in verify.Errors) report.Errors.Add("打包后校验失败: " + e); return report; }
				report.ContentHash = verify.ContentHash;
				report.DeclaredContentHash = verify.DeclaredContentHash;
				report.ContentHashValid = verify.ContentHashValid;
				report.FileCount = verify.FileCount;
				report.TotalBytes = verify.TotalBytes;
				report.Kind = verify.Kind;
				report.DryRun = false;
			}
			catch (Exception ex) { report.Errors.Add("打包失败: " + ex.Message); }
			return report;
		}
	}

	/// <summary>轻量命令行入口：--mod-pack / --mod-validate / --mod-init（由宿主 Program 在启动游戏前调用）。</summary>
	public static class ModPackageCli
	{
		public static bool IsCommandArg(string theArg)
		{
			return theArg == "--mod-pack" || theArg == "--mod-validate" || theArg == "--mod-init" || theArg == "--mod-manager";
		}

		/// <summary>返回 null 表示不是 CLI 命令；否则返回进程退出码。</summary>
		public static int? TryRun(string[] theArgs, TextWriter theOut)
		{
			if (theArgs == null) return null;
			if (Array.IndexOf(theArgs, "--mod-pack") >= 0) return RunPack(theArgs, theOut);
			if (Array.IndexOf(theArgs, "--mod-validate") >= 0) return RunValidate(theArgs, theOut);
			if (Array.IndexOf(theArgs, "--mod-init") >= 0) return RunInit(theArgs, theOut);
			if (Array.IndexOf(theArgs, "--mod-manager") >= 0) return RunManager(theArgs, theOut);
			return null;
		}

		/// <summary>MOD 管理器命令行（无 UI）：list / import / uninstall / enable / disable / move-up / move-down / apply / profile-*。</summary>
		private static int RunManager(string[] args, TextWriter o)
		{
			int idx = Array.IndexOf(args, "--mod-manager");
			string cmd = idx + 1 < args.Length ? args[idx + 1].ToLowerInvariant() : null;
			string arg1 = idx + 2 < args.Length && !args[idx + 2].StartsWith("--", StringComparison.Ordinal) ? args[idx + 2] : null;
			string arg2 = idx + 3 < args.Length && !args[idx + 3].StartsWith("--", StringComparison.Ordinal) ? args[idx + 3] : null;
			if (string.IsNullOrEmpty(cmd))
			{
				o.WriteLine("用法: --mod-manager <list|import <zip> [--update]|uninstall <id>|enable <id>|disable <id>|move-up <id>|move-down <id>|apply|profile-list|profile-create <name>|profile-use <name>|profile-delete <name>>");
				return 2;
			}
			string baseDir = AppDomain.CurrentDomain.BaseDirectory;
			switch (cmd)
			{
				case "list":
				case "profile-list":
				{
					ModManagerSnapshot snap = ModManagerService.Scan();
					o.WriteLine("当前档案: " + snap.ActiveProfile + "  档案列表: " + string.Join(", ", snap.Profiles.ToArray()));
					foreach (ModManagerEntry e in snap.Entries) o.WriteLine("  " + e.ToLine());
					foreach (ModManagerPendingOp op in snap.Pending) o.WriteLine("  [待应用] " + op.Describe() + (string.IsNullOrEmpty(op.LastError) ? "" : " [上次失败: " + op.LastError + "]"));
					foreach (string err in snap.LoadErrors) o.WriteLine("  [加载错误] " + err);
					if (snap.ImportCandidates.Count > 0) o.WriteLine("Mods/Import/ 待导入 ZIP: " + snap.ImportCandidates.Count + " 个");
					return 0;
				}
				case "import":
				{
					if (string.IsNullOrEmpty(arg1)) { o.WriteLine("缺少 ZIP 路径"); return 2; }
					bool update = Array.IndexOf(args, "--update") >= 0;
					ModManagerService.QueueImport(arg1, update);
					ModManagerApplyReport report = ModManagerService.ApplyPending();
					o.WriteLine(report.Text);
					return report.Ok ? 0 : 2;
				}
				case "uninstall":
				{
					if (string.IsNullOrEmpty(arg1)) return 2;
					ModManagerService.QueueUninstall(arg1);
					ModManagerApplyReport report = ModManagerService.ApplyPending();
					o.WriteLine(report.Text);
					return report.Ok ? 0 : 2;
				}
				case "enable":
				case "disable":
				{
					if (string.IsNullOrEmpty(arg1)) return 2;
					ModManagerService.QueueEnable(arg1, cmd == "enable");
					ModManagerApplyReport report = ModManagerService.ApplyPending();
					o.WriteLine(report.Text);
					return report.Ok ? 0 : 2;
				}
				case "move-up":
				case "move-down":
				{
					if (string.IsNullOrEmpty(arg1)) return 2;
					ModManagerService.QueueMove(arg1, cmd == "move-up" ? -1 : 1);
					ModManagerApplyReport report = ModManagerService.ApplyPending();
					o.WriteLine(report.Text);
					return report.Ok ? 0 : 2;
				}
				case "apply":
				{
					ModManagerApplyReport report = ModManagerService.ApplyPending();
					o.WriteLine(report.Text);
					return report.Ok ? 0 : 2;
				}
				case "profile-create":
				{
					if (string.IsNullOrEmpty(arg1)) return 2;
					string err;
					if (!ModManagerService.CreateProfile(arg1, true, baseDir, out err)) { o.WriteLine("创建档案失败: " + err); return 2; }
					o.WriteLine("已创建档案: " + arg1 + "（复制当前档案列表；使用 profile-use 切换）");
					return 0;
				}
				case "profile-use":
				{
					if (string.IsNullOrEmpty(arg1)) return 2;
					ModManagerService.QueueProfileSwitch(arg1);
					ModManagerApplyReport report = ModManagerService.ApplyPending();
					o.WriteLine(report.Text);
					return report.Ok ? 0 : 2;
				}
				case "profile-delete":
				{
					if (string.IsNullOrEmpty(arg1)) return 2;
					string err;
					if (!ModManagerService.DeleteProfile(arg1, baseDir, out err)) { o.WriteLine("删除档案失败: " + err); return 2; }
					o.WriteLine("已删除档案: " + arg1);
					return 0;
				}
				default:
					o.WriteLine("未知 --mod-manager 子命令: " + cmd);
					return 2;
			}
		}

		private static string ArgAfter(string[] args, string flag)
		{
			int idx = Array.IndexOf(args, flag);
			if (idx < 0 || idx + 1 >= args.Length) return null;
			return args[idx + 1];
		}

		private static int RunPack(string[] args, TextWriter o)
		{
			string src = ArgAfter(args, "--mod-pack");
			int idx = Array.IndexOf(args, "--mod-pack");
			string dst = idx + 2 < args.Length && !args[idx + 2].StartsWith("--", StringComparison.Ordinal) ? args[idx + 2] : null;
			if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(dst))
			{
				o.WriteLine("用法: --mod-pack <源目录> <输出.zip>");
				return 2;
			}
			if (Directory.Exists(dst) || string.IsNullOrEmpty(Path.GetExtension(dst))) dst = Path.Combine(dst, Path.GetFileName(Path.GetFullPath(src).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + ".zip");
			ModPackageReport report = ModPackager.Pack(src, dst);
			o.WriteLine(report.Summary);
			if (report.Ok) o.WriteLine("已生成: " + Path.GetFullPath(dst));
			return report.Ok ? 0 : 2;
		}

		private static int RunValidate(string[] args, TextWriter o)
		{
			string target = ArgAfter(args, "--mod-validate");
			if (string.IsNullOrEmpty(target))
			{
				o.WriteLine("用法: --mod-validate <MOD 目录|ZIP>");
				return 2;
			}
			ModPackageValidationOptions opts = new ModPackageValidationOptions { SkipDependencies = Array.IndexOf(args, "--no-deps") >= 0 };
			if (!opts.SkipDependencies)
			{
				Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
				string modsDir = ModLoader.ModsDirectory;
				if (string.IsNullOrEmpty(modsDir)) modsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
				if (Directory.Exists(modsDir))
				{
					foreach (string d in Directory.GetDirectories(modsDir))
					{
						string mp = Path.Combine(d, "mod.json");
						if (!File.Exists(mp)) continue;
						try
						{
							JObject m = JObject.Parse(File.ReadAllText(mp, Encoding.UTF8));
							string mid = (string)m["id"]; string ver = (string)m["version"];
							if (!string.IsNullOrEmpty(mid)) known[mid] = string.IsNullOrEmpty(ver) ? "0.0.0" : ver;
						}
						catch { }
					}
				}
				opts.KnownModVersions = known;
			}
			ModPackageReport report = Directory.Exists(target)
				? ModPackageValidator.ValidateDirectory(target, opts)
				: ModPackageValidator.ValidateZip(target, opts);
			o.WriteLine(report.Summary);
			return report.Ok ? 0 : 2;
		}

		private static int RunInit(string[] args, TextWriter o)
		{
			int idx = Array.IndexOf(args, "--mod-init");
			if (idx + 2 >= args.Length)
			{
				o.WriteLine("用法: --mod-init <data|resource|code> <目标目录> [modId] [显示名]");
				return 2;
			}
			string kind = args[idx + 1].ToLowerInvariant();
			string dir = args[idx + 2];
			string id = idx + 3 < args.Length && !args[idx + 3].StartsWith("--", StringComparison.Ordinal) ? args[idx + 3] : Path.GetFileName(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToLowerInvariant().Replace(' ', '_');
			string name = idx + 4 < args.Length ? args[idx + 4] : id;
			if (kind != "data" && kind != "resource" && kind != "code")
			{
				o.WriteLine("模板类型必须是 data / resource / code");
				return 2;
			}
			if (string.IsNullOrEmpty(id) || id.IndexOfAny(new[] { '/', '\\', ':', ' ' }) >= 0)
			{
				o.WriteLine("modId 非法: " + id);
				return 2;
			}
			try
			{
				Directory.CreateDirectory(dir);
				JObject manifest = new JObject
				{
					["id"] = id,
					["name"] = name,
					["version"] = "1.0.0",
					["author"] = "Unknown",
					["description"] = kind == "data" ? "纯数据 MOD（由宿主 content.json 数据层加载，无入口 DLL）" : kind == "resource" ? "纯资源 MOD（仅 assets/，无入口 DLL）" : "C# MOD 模板",
					["schemaVersion"] = ModManifestSchema.CurrentSchemaVersion,
					["apiVersion"] = ModApiVersionPolicy.HostVersion,
					["locale"] = "zh-CN"
				};
				if (kind == "code")
				{
					manifest["assembly"] = id + ".dll";
					File.WriteAllText(Path.Combine(dir, id + ".cs"), "using Lawn.Modding;\n\nnamespace " + SanitizeNamespace(id) + "\n{\n\tpublic static class ModEntry\n\t{\n\t\tpublic static void OnModLoaded(ModInfo theInfo)\n\t\t{\n\t\t\tModDiagnostics.Log(\"" + id + "\", \"已加载\");\n\t\t}\n\n\t\tpublic static void OnModUnloading(ModInfo theInfo) { }\n\t}\n}\n", new UTF8Encoding(false));
				}
				if (kind == "data")
				{
					manifest["content"] = "content.json";
					File.WriteAllText(Path.Combine(dir, "content.json"), BuildDataTemplate(id, name), new UTF8Encoding(false));
				}
				if (kind == "resource")
				{
					Directory.CreateDirectory(Path.Combine(dir, "assets", id, "text"));
					File.WriteAllText(Path.Combine(dir, "assets", id, "text", "readme.txt"), "把资源按 assets/<命名空间>/<类型>/<路径> 放置，例如 assets/" + id + "/text/locale.txt。\n", new UTF8Encoding(false));
				}
				File.WriteAllText(Path.Combine(dir, "mod.json"), manifest.ToString(Formatting.Indented).Replace("\r\n", "\n"), new UTF8Encoding(false));
				o.WriteLine("已生成 " + kind + " 模板: " + Path.GetFullPath(dir));
				return 0;
			}
			catch (Exception ex)
			{
				o.WriteLine("初始化失败: " + ex.Message);
				return 2;
			}
		}

		private static string SanitizeNamespace(string id)
		{
			StringBuilder sb = new StringBuilder();
			foreach (char c in id) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
			if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
			return sb.ToString();
		}

		private static string BuildDataTemplate(string id, string name)
		{
			string safe = SanitizeNamespace(id).ToLowerInvariant();
			string projId = id + ".demo_bolt";
			string plantId = id + ".demo_plant";
			string zomId = id + ".demo_zombie";
			JObject doc = new JObject
			{
				["schemaVersion"] = 1,
				["namespace"] = id,
				["locale"] = "zh-CN",
				["projectiles"] = new JArray
				{
					new JObject { ["id"] = projId, ["name"] = name + " 示例子弹", ["visual"] = 0, ["damage"] = 20, ["tint"] = new JArray(180, 240, 255) }
				},
				["plants"] = new JArray
				{
					new JObject { ["id"] = plantId, ["name"] = name + " 示例植物", ["visual"] = 0, ["cost"] = 100, ["maxHealth"] = 300, ["refreshTime"] = 750,
						["shoots"] = new JObject { ["projectile"] = projId, ["every"] = 120, ["shots"] = 1, ["behavior"] = "periodic_fire" } }
				},
				["zombies"] = new JArray
				{
					new JObject { ["id"] = zomId, ["name"] = name + " 示例僵尸", ["base"] = 0, ["elitePoints"] = 1, ["healthScale"] = 1.0, ["speedScale"] = 1.0,
						["throws"] = new JObject { ["projectile"] = projId, ["every"] = 240 } }
				},
				["presentation"] = new JObject { ["defaults"] = new JObject { ["projectileScale"] = 1.0 } },
				["text"] = new JObject { ["zh-CN"] = new JObject { [id + ".greeting"] = "你好，" + name } }
			};
			return doc.ToString(Formatting.Indented).Replace("\r\n", "\n");
		}
	}
}
