// ============================================================================
// PvZ.NET MOD 配置注册表（游戏侧公开 API）
//
// MOD 在 OnModLoaded 中登记可调配置项，游戏侧「MOD 菜单」会把它归属到对应 MOD 的专属页面中：
//   * Toggle 开关：点击按钮在 开/关 间切换；
//   * Choice 选择：点击按钮在预设选项间循环切换。
// 每次变更立即调用 MOD 提供的回调并持久化到该 MOD 实际目录的 mod_config.ini
// （通常为 Mods/<modId>/mod_config.ini；若目录名是本地化别名如 Mods/魔法版，则写入实际目录而非新建 Mods/<modId> 幻影目录），
// 下次启动/重新加载时 RegisterXxx 返回已保存的值；热重载不会丢失当前配置。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	public enum ModConfigKind
	{
		Toggle = 0,
		Choice = 1
	}

	/// <summary>一条 MOD 配置项（由 ModConfigRegistry 创建并归属到注册它的 MOD）。</summary>
	public sealed class ModConfigItem
	{
		public string Id;
		public string Label;
		public string OwnerId;
		public string OwnerName;
		/// <summary>true 表示切换该配置前要求已勾选原版作弊模式。</summary>
		public bool RequiresCheatMode;
		public ModConfigKind Kind;
		public bool BoolValue;
		public int IntValue;
		public string[] Options;
		internal Action<bool> OnToggle;
		internal Action<int> OnChoice;

		/// <summary>当前值文本（开/关 或 选项文本）。</summary>
		public string ValueText
		{
			get
			{
				if (this.Kind == ModConfigKind.Toggle) return this.BoolValue ? "开" : "关";
				if (this.Options == null || this.Options.Length == 0) return string.Empty;
				int i = Math.Max(0, Math.Min(this.Options.Length - 1, this.IntValue));
				return this.Options[i];
			}
		}

		public string DisplayText
		{
			get { return this.Label + "：" + this.ValueText; }
		}

		/// <summary>点击切换：Toggle 取反；Choice 切到下一个选项。持久化并触发 MOD 回调。</summary>
		public void Activate()
		{
			if (this.Kind == ModConfigKind.Toggle)
			{
				this.BoolValue = !this.BoolValue;
				this.Save();
				this.InvokeChanged();
				return;
			}
			int count = this.Options != null ? this.Options.Length : 0;
			if (count <= 0) return;
			this.IntValue = (this.IntValue + 1) % count;
			this.Save();
			this.InvokeChanged();
		}

		/// <summary>设置开关值（值未变化时不重复触发回调）。</summary>
		public void SetBool(bool theValue)
		{
			if (this.Kind != ModConfigKind.Toggle || this.BoolValue == theValue) return;
			this.BoolValue = theValue;
			this.Save();
			this.InvokeChanged();
		}

		/// <summary>设置选项索引（越界自动钳制；值未变化时不重复触发回调）。</summary>
		public void SetChoice(int theIndex)
		{
			if (this.Kind != ModConfigKind.Choice || this.Options == null || this.Options.Length == 0) return;
			int v = Math.Max(0, Math.Min(this.Options.Length - 1, theIndex));
			if (this.IntValue == v) return;
			this.IntValue = v;
			this.Save();
			this.InvokeChanged();
		}

		private void InvokeChanged()
		{
			try
			{
				// 回调期间恢复配置所属 MOD 的 Owner 作用域：回调内动态注册美术/粒子/配置等会正确归属，而不会落 unknown 或当前正在加载的其他 MOD。
				using (ModContext.Activate(new ModOwner(this.OwnerId, this.OwnerName, null)))
				{
					if (this.Kind == ModConfigKind.Toggle)
					{
						if (this.OnToggle != null) this.OnToggle(this.BoolValue);
					}
					else if (this.OnChoice != null)
					{
						this.OnChoice(this.IntValue);
					}
				}
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("Config.Callback", ex.GetType().Name + ": " + ex.Message);
			}
		}

		private void Save()
		{
			ModConfigRegistry.SaveOwner(this.OwnerId);
		}
	}

	/// <summary>MOD 配置注册表（游戏侧单例）。</summary>
	public static class ModConfigRegistry
	{
		private static readonly List<ModConfigItem> sItems = new List<ModConfigItem>();
		private static readonly object sLock = new object();

		/// <summary>已注册的配置项快照（注册顺序）。</summary>
		public static IReadOnlyList<ModConfigItem> Items
		{
			get
			{
				lock (sLock) { return sItems.ToArray(); }
			}
		}

		/// <summary>注册开关型配置。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModConfigItem RegisterToggle(string theId, string theLabel, bool theDefaultValue, Action<bool> theOnChanged = null, bool theRequiresCheatMode = false)
		{
			// 必须在直接对外的方法内取调用方；不能在内层私有 Register 中取（那会得到 LAWN 自身）。
			return Register(theId, theLabel, ModConfigKind.Toggle, theDefaultValue, 0, new string[] { "关", "开" }, theOnChanged, null, theRequiresCheatMode, Assembly.GetCallingAssembly());
		}

		/// <summary>注册选择型配置；点击在选项间循环切换。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModConfigItem RegisterChoice(string theId, string theLabel, string[] theOptions, int theDefaultIndex, Action<int> theOnChanged = null, bool theRequiresCheatMode = false)
		{
			if (theOptions == null || theOptions.Length == 0) throw new ArgumentException("选项不能为空");
			int def = Math.Max(0, Math.Min(theOptions.Length - 1, theDefaultIndex));
			return Register(theId, theLabel, ModConfigKind.Choice, false, def, theOptions, null, theOnChanged, theRequiresCheatMode, Assembly.GetCallingAssembly());
		}

		private static ModConfigItem Register(string theId, string theLabel, ModConfigKind theKind, bool theDefaultBool, int theDefaultInt, string[] theOptions, Action<bool> theOnToggle, Action<int> theOnChoice, bool theRequiresCheatMode, Assembly callerAssembly)
		{
			if (string.IsNullOrEmpty(theId)) throw new ArgumentException("配置 Id 不能为空");
			string ownerId;
			string ownerName;
			// 按真实调用方程序集解析归属；不再传 LAWN 自己的哑委托，也支持 Choice 回调在无环境作用域时注册。
			ModOwner owner = ModContext.ResolveOwner(callerAssembly);
			ownerId = owner != null && !string.IsNullOrEmpty(owner.Id) ? owner.Id : "unknown";
			ownerName = owner != null ? owner.Name : string.Empty;
			lock (sLock)
			{
				ModConfigItem existing = sItems.FirstOrDefault(i => string.Equals(i.Id, theId, StringComparison.OrdinalIgnoreCase));
				if (existing != null)
				{
					if (!string.Equals(existing.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("配置 Id 已被其他 MOD 使用: " + theId + " (" + existing.OwnerId + ")");
					// 同 Owner 重新注册视为完整替换定义，同步更新 Kind/默认值/选项并重新读取自身持久化值，避免 Toggle→Choice 半替换错配。
					existing.Label = theLabel;
					existing.OwnerName = ownerName;
					existing.Kind = theKind;
					existing.Options = theOptions;
					existing.BoolValue = theDefaultBool;
					existing.IntValue = theDefaultInt;
					existing.OnToggle = theOnToggle;
					existing.OnChoice = theOnChoice;
					existing.RequiresCheatMode = theRequiresCheatMode;
					LoadPersisted(existing);
					return existing;
				}
				ModConfigItem item = new ModConfigItem();
				item.Id = theId;
				item.Label = theLabel;
				item.OwnerId = ownerId;
				item.OwnerName = ownerName;
				item.Kind = theKind;
				item.Options = theOptions;
				item.BoolValue = theDefaultBool;
				item.IntValue = theDefaultInt;
				item.OnToggle = theOnToggle;
				item.OnChoice = theOnChoice;
				item.RequiresCheatMode = theRequiresCheatMode;
				LoadPersisted(item);
				sItems.Add(item);
				return item;
			}
		}

		public static bool TryGetItem(string theId, out ModConfigItem theItem)
		{
			lock (sLock)
			{
				theItem = sItems.FirstOrDefault(i => string.Equals(i.Id, theId, StringComparison.OrdinalIgnoreCase));
				return theItem != null;
			}
		}

		public static bool GetBool(string theId, bool theFallback)
		{
			ModConfigItem item;
			return TryGetItem(theId, out item) && item.Kind == ModConfigKind.Toggle ? item.BoolValue : theFallback;
		}

		public static int GetChoice(string theId, int theFallback)
		{
			ModConfigItem item;
			return TryGetItem(theId, out item) && item.Kind == ModConfigKind.Choice ? item.IntValue : theFallback;
		}

		private static string OwnerFilePath(string theOwnerId)
		{
			// 优先写入 MOD 实际安装目录（兼容 Mods/魔法版 -> magic_edition 这类别名/本地化目录），
			// 避免在 Mods/<ownerId> 新建只含 mod_config.ini 的目录后被 ModLoader 当成损坏 MOD 扫描报错。
			if (!string.IsNullOrEmpty(theOwnerId))
			{
				try
				{
					string actualDir = ModLoader.GetModDirectory(theOwnerId);
					if (!string.IsNullOrEmpty(actualDir)) return Path.Combine(actualDir, "mod_config.ini");
				}
				catch { }
			}
			string root = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(root)) root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			string safe = string.IsNullOrEmpty(theOwnerId) ? "unknown" : theOwnerId;
			foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
			return Path.Combine(root, safe, "mod_config.ini");
		}

		private static void LoadPersisted(ModConfigItem theItem)
		{
			try
			{
				string path = OwnerFilePath(theItem.OwnerId);
				if (!File.Exists(path)) return;
				foreach (string raw in File.ReadAllLines(path))
				{
					int eq = raw.IndexOf('=');
					if (eq <= 0) continue;
					string key = raw.Substring(0, eq).Trim();
					string val = raw.Substring(eq + 1).Trim();
					if (!string.Equals(key, theItem.Id, StringComparison.OrdinalIgnoreCase)) continue;
					if (theItem.Kind == ModConfigKind.Toggle)
					{
						theItem.BoolValue = val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
					}
					else
					{
						int idx;
						if (int.TryParse(val, out idx) && theItem.Options != null && theItem.Options.Length > 0)
						{
							theItem.IntValue = Math.Max(0, Math.Min(theItem.Options.Length - 1, idx));
						}
					}
					return;
				}
			}
			catch
			{
				// 持久化文件损坏时使用默认值
			}
		}

		internal static void SaveOwner(string theOwnerId)
		{
			try
			{
				StringBuilder sb = new StringBuilder();
				lock (sLock)
				{
					foreach (ModConfigItem it in sItems)
					{
						if (!string.Equals(it.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) continue;
						sb.Append(it.Id).Append('=');
						sb.Append(it.Kind == ModConfigKind.Toggle ? (it.BoolValue ? "1" : "0") : it.IntValue.ToString());
						sb.Append('\n');
					}
				}
				string path = OwnerFilePath(theOwnerId);
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				// 同目录临时文件写完再替换，避免断电/进程退出留下半写配置导致下次解析丢值。
				string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try
				{
					File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
					File.Move(temp, path, true);
				}
				finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("Config.Save", ex.GetType().Name + ": " + ex.Message);
			}
		}

		/// <summary>从内存注册表移除该 owner 的全部配置项，不修改 mod_config.ini（热重载/工具包清理使用，保留文件以便之后重新读取用户原值）。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int n;
			lock (sLock) { n = sItems.RemoveAll(i => i != null && string.Equals(i.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)); }
			// 仅清内存注册，保留 mod_config.ini 使热重载后仍读取用户原值。
			return n;
		}
	}
}
