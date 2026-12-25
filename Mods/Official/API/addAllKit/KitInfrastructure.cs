// ============================================================================
// add_all_kit：独立开发工具包（shared=false，随依赖它的内容 MOD 加载/热重载）
// 仅包含通用开发辅助与参数化机制，不含任何具体游戏内容。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Lawn.Modding;

namespace PvZ.Modding.AddAllKit
{
	/// <summary>工具包统一入口：AddAllKit.Log / Config / Storage / Lifecycle / Behaviors / Verify。</summary>
	public static class AddAllKit
	{
		private static readonly KitLog sLog = new KitLog();
		private static readonly KitConfig sConfig = new KitConfig();
		private static readonly KitStorageFactory sStorage = new KitStorageFactory();
		private static readonly KitLifecycle sLifecycle = new KitLifecycle();
		private static readonly KitBehaviors sBehaviors = new KitBehaviors();
		private static readonly KitVerify sVerify = new KitVerify();
		private static readonly KitContentPacks sContentPacks = new KitContentPacks();
		public static KitLog Log { get { return sLog; } }
		public static KitConfig Config { get { return sConfig; } }
		public static KitStorageFactory Storage { get { return sStorage; } }
		public static KitLifecycle Lifecycle { get { return sLifecycle; } }
		public static KitBehaviors Behaviors { get { return sBehaviors; } }
		public static KitVerify Verify { get { return sVerify; } }
		public static KitContentPacks ContentPacks { get { return sContentPacks; } }
	}

	internal static class KitPaths
	{
		internal static string ModsRoot
		{
			get { return !string.IsNullOrEmpty(ModLoader.ModsDirectory) ? ModLoader.ModsDirectory : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"); }
		}
		internal static string SafeName(string theText)
		{
			if (string.IsNullOrEmpty(theText)) return "unknown";
			StringBuilder sb = new StringBuilder(theText.Length);
			foreach (char c in theText)
			{
				bool ok = char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.';
				sb.Append(ok ? c : '_');
			}
			string s = sb.ToString();
			return s == "." || s == ".." ? "_" : s;
		}
		internal static ModOwner Caller() { return ModContext.ResolveOwner(Assembly.GetCallingAssembly()); }
		internal static ModOwner CallerOrActive() { return ModContext.Current ?? Caller(); }
	}

	// ------------------------------------------------------------------ Log
	public sealed class ModLogger
	{
		public readonly string OwnerId;
		public readonly string Tag;
		public readonly string FilePath;
		private readonly object mSync = new object();
		internal ModLogger(string theOwnerId, string theTag)
		{
			this.OwnerId = theOwnerId; this.Tag = string.IsNullOrEmpty(theTag) ? theOwnerId : theTag;
			this.FilePath = Path.Combine(Path.Combine(KitPaths.ModsRoot, KitPaths.SafeName(theOwnerId)), KitPaths.SafeName(this.Tag) + "_log.txt");
		}
		public void Info(string msg) { this.Write("INFO", msg); }
		public void Warn(string msg) { this.Write("WARN", msg); }
		public void Error(string msg) { this.Write("ERROR", msg); }
		private void Write(string level, string msg)
		{
			string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "][" + this.Tag + "] " + (msg ?? string.Empty);
			try { Console.WriteLine("[" + this.OwnerId + "][" + this.Tag + "] " + (msg ?? string.Empty)); } catch { }
			lock (this.mSync)
			{
				try
				{
					string dir = Path.GetDirectoryName(this.FilePath);
					if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
					FileInfo fi = new FileInfo(this.FilePath);
					if (fi.Exists && fi.Length > 512 * 1024)
					{
						string old = this.FilePath + ".old";
						try { if (File.Exists(old)) File.Delete(old); File.Move(this.FilePath, old); } catch { }
					}
					File.AppendAllText(this.FilePath, line + Environment.NewLine, new UTF8Encoding(false));
				}
				catch { }
			}
		}
	}

	public sealed class KitLog
	{
		internal KitLog() { }
		/// <summary>创建归属当前 MOD 的日志器（默认写 Mods/&lt;owner&gt;/&lt;tag&gt;_log.txt + Console）。</summary>
		public ModLogger Create(string tag = null)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			return new ModLogger(owner.Id, string.IsNullOrEmpty(tag) ? owner.Id : tag);
		}
	}

	// --------------------------------------------------------------- Config
	public sealed class BoolBinding
	{
		public readonly ModConfigItem Item;
		internal BoolBinding(ModConfigItem theItem) { this.Item = theItem; }
		public bool Value { get { return this.Item.BoolValue; } set { this.Item.SetBool(value); } }
		public void Toggle() { this.Item.SetBool(!this.Item.BoolValue); }
	}

	public sealed class ChoiceBinding
	{
		public readonly ModConfigItem Item;
		internal ChoiceBinding(ModConfigItem theItem) { this.Item = theItem; }
		public int Index { get { return this.Item.IntValue; } set { this.Item.SetChoice(value); } }
		public string Text { get { return this.Item.ValueText; } }
		public void Next() { this.Item.Activate(); }
	}

	public sealed class KitConfig
	{
		internal KitConfig() { }
		public BoolBinding BindToggle(string id, string label, bool defaultValue, Action<bool> onChange = null, bool requiresCheatMode = false)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			ModConfigItem item;
			using (ModContext.Activate(owner)) item = ModConfigRegistry.RegisterToggle(id, label, defaultValue, onChange, requiresCheatMode);
			return new BoolBinding(item);
		}
		public ChoiceBinding BindChoice(string id, string label, string[] options, int defaultIndex, Action<int> onChange = null, bool requiresCheatMode = false)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			ModConfigItem item;
			using (ModContext.Activate(owner)) item = ModConfigRegistry.RegisterChoice(id, label, options, defaultIndex, onChange, requiresCheatMode);
			return new ChoiceBinding(item);
		}
	}

	// ------------------------------------------------------------ Lifecycle
	public sealed class KitLifecycle
	{
		internal KitLifecycle() { }
		/// <summary>登记当前 MOD 卸载/热重载前要执行的清理动作（异常隔离、幂等）。</summary>
		public void OnUnload(Action action)
		{
			if (action == null) return;
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			ModCleanupRegistry.Register(owner.Id, action);
		}
	}

	// -------------------------------------------------------------- Storage
	public sealed class KitStorageFactory
	{
		internal KitStorageFactory() { }
		/// <summary>打开当前 MOD 的全局作用域存储（name=data → Mods/&lt;owner&gt;/data.json）。</summary>
		public ModStorage Open(string name = "data", bool perPlayer = false)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			return new ModStorage(owner.Id, name, perPlayer);
		}
		public ModStorage OpenForPlayer(string name = "data") { ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()); return new ModStorage(owner.Id, name, true); }
	}

	/// <summary>按 MOD 归属的键值持久化（JSON 字符串字典；原子写入 + .bak 回退；损坏不会覆盖原文件）。</summary>
	public sealed class ModStorage
	{
		public readonly string OwnerId;
		public readonly string FilePath;
		public string LastError { get; private set; }
		private readonly Dictionary<string, string> mValues = new Dictionary<string, string>(StringComparer.Ordinal);
		private readonly object mSync = new object();

		internal ModStorage(string theOwnerId, string theName, bool thePerPlayer)
		{
			this.OwnerId = string.IsNullOrEmpty(theOwnerId) ? "unknown" : theOwnerId;
			string dir = Path.Combine(KitPaths.ModsRoot, KitPaths.SafeName(this.OwnerId));
			string fileName = string.IsNullOrEmpty(theName) || theName == "data" ? "data" : KitPaths.SafeName(theName);
			if (thePerPlayer) fileName += "_player_" + KitPaths.SafeName(ModContext.GetActivePlayerId());
			this.FilePath = Path.Combine(dir, fileName + ".json");
			this.Load();
		}

		private void Load()
		{
			this.LastError = null;
			try
			{
				if (!File.Exists(this.FilePath)) return;
				string text = File.ReadAllText(this.FilePath, Encoding.UTF8);
				Dictionary<string, string> parsed = JsonStringMap.Parse(text);
				lock (this.mSync) { this.mValues.Clear(); foreach (KeyValuePair<string, string> kv in parsed) this.mValues[kv.Key] = kv.Value; }
			}
			catch (Exception ex) { this.LastError = "加载失败: " + ex.Message; }
		}

		public string Get(string key, string fallback = null) { lock (this.mSync) { string v; return key != null && this.mValues.TryGetValue(key, out v) ? v : fallback; } }
		public int GetInt(string key, int fallback = 0) { int v; return int.TryParse(this.Get(key, null), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback; }
		public bool GetBool(string key, bool fallback = false) { string s = this.Get(key, null); if (s == null) return fallback; return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase); }
		public void Set(string key, string value) { if (string.IsNullOrEmpty(key)) return; lock (this.mSync) { if (value == null) this.mValues.Remove(key); else this.mValues[key] = value; } this.Save(); }
		public void SetInt(string key, int value) { this.Set(key, value.ToString(CultureInfo.InvariantCulture)); }
		public void SetBool(string key, bool value) { this.Set(key, value ? "1" : "0"); }
		public bool Remove(string key) { bool removed; lock (this.mSync) { removed = key != null && this.mValues.Remove(key); } if (removed) this.Save(); return removed; }
		public string[] Keys { get { lock (this.mSync) { return new List<string>(this.mValues.Keys).ToArray(); } } }
		public void Reload() { this.Load(); }
		public void Clear() { lock (this.mSync) { this.mValues.Clear(); } this.Save(); }

		public void Save()
		{
			lock (this.mSync)
			{
				this.LastError = null;
				string json = JsonStringMap.Serialize(this.mValues);
				string tmp = this.FilePath + ".tmp";
				try
				{
					string dir = Path.GetDirectoryName(this.FilePath);
					if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
					File.WriteAllText(tmp, json, new UTF8Encoding(false));
					if (File.Exists(this.FilePath))
					{
						string bak = this.FilePath + ".bak";
						try
						{
							if (File.Exists(bak)) File.Delete(bak);
							File.Replace(tmp, this.FilePath, bak);
						}
						catch
						{
							File.Copy(this.FilePath, bak, true);
							File.Delete(this.FilePath);
							File.Move(tmp, this.FilePath);
						}
					}
					else File.Move(tmp, this.FilePath);
				}
				catch (Exception ex)
				{
					this.LastError = "保存失败: " + ex.Message;
					try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
				}
			}
		}
	}

	internal static class JsonStringMap
	{
		internal static string Serialize(Dictionary<string, string> theValues)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append('{');
			bool first = true;
			foreach (KeyValuePair<string, string> kv in theValues)
			{
				if (!first) sb.Append(',');
				first = false;
				AppendEscaped(sb, kv.Key); sb.Append(':'); AppendEscaped(sb, kv.Value ?? string.Empty);
			}
			sb.Append('}');
			return sb.ToString();
		}
		private static void AppendEscaped(StringBuilder sb, string s)
		{
			sb.Append('"');
			foreach (char c in s)
			{
				switch (c)
				{
					case '"': sb.Append("\\\""); break;
					case '\\': sb.Append("\\\\"); break;
					case '\b': sb.Append("\\b"); break;
					case '\f': sb.Append("\\f"); break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					default:
						if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
						else sb.Append(c);
						break;
				}
			}
			sb.Append('"');
		}
		internal static Dictionary<string, string> Parse(string s)
		{
			Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
			if (string.IsNullOrEmpty(s)) return result;
			int i = 0; SkipWs(s, ref i);
			if (i >= s.Length || s[i] != '{') throw new FormatException("JSON 根必须是对象");
			i++; SkipWs(s, ref i);
			if (i < s.Length && s[i] == '}') return result;
			while (i < s.Length)
			{
				string key = ReadString(s, ref i); SkipWs(s, ref i);
				if (i >= s.Length || s[i] != ':') throw new FormatException("JSON 缺少 ':' pos=" + i);
				i++; SkipWs(s, ref i);
				string val = ReadString(s, ref i);
				result[key] = val;
				SkipWs(s, ref i);
				if (i < s.Length && s[i] == ',') { i++; SkipWs(s, ref i); continue; }
				if (i < s.Length && s[i] == '}') { i++; break; }
				throw new FormatException("JSON 对象分隔符错误 pos=" + i);
			}
			SkipWs(s, ref i);
			if (i != s.Length) throw new FormatException("JSON 末尾存在多余内容 pos=" + i);
			return result;
		}
		private static void SkipWs(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
		private static string ReadString(string s, ref int i)
		{
			if (i >= s.Length || s[i] != '"') throw new FormatException("JSON 期望字符串 pos=" + i);
			i++; StringBuilder sb = new StringBuilder();
			while (i < s.Length)
			{
				char c = s[i++];
				if (c == '"') return sb.ToString();
				if (c != '\\') { sb.Append(c); continue; }
				if (i >= s.Length) throw new FormatException("JSON 转义不完整");
				char e = s[i++];
				switch (e)
				{
					case '"': sb.Append('"'); break;
					case '\\': sb.Append('\\'); break;
					case '/': sb.Append('/'); break;
					case 'b': sb.Append('\b'); break;
					case 'f': sb.Append('\f'); break;
					case 'n': sb.Append('\n'); break;
					case 'r': sb.Append('\r'); break;
					case 't': sb.Append('\t'); break;
					case 'u':
						if (i + 4 > s.Length) throw new FormatException("JSON \\u 转义不完整");
						sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber)); i += 4; break;
					default: throw new FormatException("JSON 不支持的转义: \\" + e);
				}
			}
			throw new FormatException("JSON 字符串未闭合");
		}
	}
}
