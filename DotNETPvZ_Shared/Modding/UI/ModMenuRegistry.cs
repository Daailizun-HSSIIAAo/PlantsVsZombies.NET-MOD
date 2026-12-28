// ============================================================================
// PvZ.NET MOD 菜单注册表 —— 游戏侧公共注册中心
//
// 为什么在游戏侧而不是 modMenu.dll 内：
//   每个 MOD 在独立 AssemblyLoadContext 中加载，MOD 之间不共享程序集解析；
//   若注册表放在 modMenu.dll 里，其它 MOD 编译期/运行期都无法解析该类型。
//   放在游戏程序集（默认上下文）后，任何 MOD 引用 LAWN 即可注册菜单项。
//
// 用法（其它 MOD 的 OnModLoaded 入口里）：
//   Lawn.Modding.ModMenuRegistry.RegisterItem("my_mod", "我的功能开关", () => { ... });
//
// UI 实现：官方工具 MOD modMenu（Mods\Official\Tools\modMenu），通过原版选项/暂停菜单中的「MOD 菜单」按钮打开；桌面端也可按 F9 发出打开请求。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

// 官方外置 MOD modMenu 是菜单 UI 的唯一实现方；LAWN 只开放内部 UI 原语供其复用（不向普通 MOD 暴露内部类型）。
[assembly: InternalsVisibleTo("modMenu")]

namespace Lawn.Modding
{
	/// <summary>菜单项作用域：用于在面板中区分游戏内功能与全局/管理功能。</summary>
	public enum ModMenuScope
	{
		/// <summary>全局/菜单级功能（MOD 管理、日志输出、配置等，任何场景都可用）。</summary>
		Menu = 0,
		/// <summary>游戏内功能（只在关卡进行中生效，如召唤僵尸、种植/切换植物等）。</summary>
		InGame = 1
	}

	/// <summary>MOD 菜单项。</summary>
	public class ModMenuItem
	{
		/// <summary>唯一标识（同一 Owner 内同 id 重复注册时覆盖；该 id 已被其他 MOD 占用时注册会抛 InvalidOperationException）。</summary>
		public string Id;
		/// <summary>显示文本。</summary>
		public string Label;
		/// <summary>回调（在 MOD 详情面板中点击对应功能项按钮时触发）。</summary>
		public Action Callback;
		internal Action OriginalCallback;
		/// <summary>所属 MOD id（由注册时正在加载的 MOD 自动归属）。</summary>
		public string OwnerId;
		/// <summary>所属 MOD 显示名。</summary>
		public string OwnerName;
		/// <summary>功能作用域：区分游戏内功能与全局/菜单功能。</summary>
		public ModMenuScope Scope;
		/// <summary>true 表示该功能要求玩家先在原版选项中勾选作弊模式（mHasUsedCheatKeys）才可执行。</summary>
		public bool RequiresCheatMode;
	}

	/// <summary>MOD 菜单注册表（游戏侧单例；modMenu 负责绘制与交互）。</summary>
	public static partial class ModMenuRegistry
	{
		private static readonly List<ModMenuItem> sItems = new List<ModMenuItem>();
		private static readonly object sLock = new object();

		/// <summary>面板是否打开（modMenu 维护；其它 MOD 可只读观察）。</summary>
		public static bool IsOpen;
		/// <summary>由外置 MOD modMenu 注入的面板实现回调；LAWN 只保留通用桥接，不引用任何菜单 UI 类型。</summary>
		public static Action OpenHandler;
		public static Action CloseHandler;
		public static Action<string> OpenDetailHandler;

		private static bool sOpenRequested;

		/// <summary>请求在下一帧打开原版风格的 MOD 菜单（供 MOD 的键盘快捷键等调用；移动端请通过原版菜单按钮进入）。</summary>
		public static void RequestOpen()
		{
			sOpenRequested = true;
		}

		internal static bool ConsumeOpenRequest()
		{
			if (!sOpenRequested)
			{
				return false;
			}
			sOpenRequested = false;
			return true;
		}

		internal static void ClearOpenRequest()
		{
			sOpenRequested = false;
		}

		/// <summary>已注册菜单项快照（注册顺序）。</summary>
		public static IReadOnlyList<ModMenuItem> Items
		{
			get
			{
				lock (sLock)
				{
					return sItems.ToArray();
				}
			}
		}

		/// <summary>是否有已注册菜单项。</summary>
		public static bool HasItems
		{
			get
			{
				lock (sLock)
				{
					return sItems.Count > 0;
				}
			}
		}

		/// <summary>注册（或按 id 覆盖）一个菜单项。</summary>
		public static void RegisterItem(string theId, string theLabel, Action theCallback)
		{
			RegisterItem(theId, theLabel, theCallback, ModMenuScope.Menu, false);
		}

		/// <summary>注册（或按 id 覆盖）一个带作用域的菜单项；游戏内功能请传 ModMenuScope.InGame。</summary>
		public static void RegisterItem(string theId, string theLabel, Action theCallback, ModMenuScope theScope)
		{
			RegisterItem(theId, theLabel, theCallback, theScope, false);
		}

		/// <summary>注册（或按 id 覆盖）一个带作用域与可选「需要作弊模式」开关的菜单项。</summary>
		public static void RegisterItem(string theId, string theLabel, Action theCallback, ModMenuScope theScope, bool theRequiresCheatMode)
		{
			if (string.IsNullOrEmpty(theId))
			{
				return;
			}
			string ownerId;
			string ownerName;
			ResolveOwner(theCallback, out ownerId, out ownerName);
			Action original = theCallback;
			Action scopedCallback = null;
			if (original != null)
			{
				scopedCallback = delegate
				{
					using (ModContext.Activate(new ModOwner(ownerId, ownerName, null))) original();
				};
			}
			lock (sLock)
			{
				ModMenuItem existing = sItems.FirstOrDefault(i => i.Id == theId);
				if (existing != null)
				{
					if (!string.Equals(existing.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("菜单项 Id 已被其他 MOD 使用: " + theId + " (" + existing.OwnerId + ")");
					existing.Label = theLabel;
					existing.Callback = scopedCallback;
					existing.OriginalCallback = original;
					existing.OwnerName = ownerName;
					existing.Scope = theScope;
					existing.RequiresCheatMode = theRequiresCheatMode;
					return;
				}
				sItems.Add(new ModMenuItem { Id = theId, Label = theLabel, Callback = scopedCallback, OriginalCallback = original, OwnerId = ownerId, OwnerName = ownerName, Scope = theScope, RequiresCheatMode = theRequiresCheatMode });
			}
		}

		/// <summary>当前是否已勾选原版作弊模式（供菜单执行前校验）。</summary>
		public static bool IsCheatModeEnabled()
		{
			return ModDebugApi.IsCheatModeEnabled();
		}

		/// <summary>按当前正在加载的 MOD（或回调委托所在程序集）解析归属。</summary>
		internal static void ResolveOwner(Action theCallback, out string theOwnerId, out string theOwnerName)
		{
			theOwnerId = "unknown";
			theOwnerName = "其他";
			ModOwner ctxOwner = ModContext.Current;
			if (ctxOwner != null && !string.IsNullOrEmpty(ctxOwner.Id))
			{
				theOwnerId = ctxOwner.Id;
				theOwnerName = string.IsNullOrEmpty(ctxOwner.Name) ? ctxOwner.Id : ctxOwner.Name;
				return;
			}
			string resolved = ModContext.ResolveSubscriberOwner();
			if (!string.IsNullOrEmpty(resolved) && !string.Equals(resolved, "unknown", StringComparison.OrdinalIgnoreCase))
			{
				theOwnerId = resolved;
			}
			else if (theCallback != null && theCallback.Method != null && theCallback.Method.DeclaringType != null)
			{
				System.Reflection.Assembly asm = theCallback.Method.DeclaringType.Assembly;
				foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
				{
					if (st != null && st.Assembly == asm && st.Info != null)
					{
						theOwnerId = st.Info.Id;
						break;
					}
				}
			}
			foreach (ModInfo mod in ModLoader.LoadedMods)
			{
				if (mod != null && string.Equals(mod.Id, theOwnerId, StringComparison.OrdinalIgnoreCase))
				{
					theOwnerName = string.IsNullOrEmpty(mod.Name) ? mod.Id : mod.Name;
					return;
				}
			}
			theOwnerName = theOwnerId;
		}

		/// <summary>注销一个菜单项。</summary>
		public static void UnregisterItem(string theId)
		{
			lock (sLock)
			{
				sItems.RemoveAll(i => i.Id == theId);
			}
		}

		/// <summary>按 owner 注销全部菜单项（热重载/工具包清理使用）。</summary>
		public static int RemoveItemsByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int n;
			lock (sLock) { n = sItems.RemoveAll(i => i != null && string.Equals(i.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)); }
			n += RemovePagesByOwner(theOwnerId);
			// 公开单播桥接字段保持 ABI；清除确属被卸载 Owner（含其辅助 DLL/共享工具包闭包）的旧处理器，防止旧代码在热重载后继续响应。
			try
			{
				if (OpenHandler != null && string.Equals(ModContext.ResolveDelegateOwner(OpenHandler), theOwnerId, StringComparison.OrdinalIgnoreCase)) OpenHandler = null;
				if (CloseHandler != null && string.Equals(ModContext.ResolveDelegateOwner(CloseHandler), theOwnerId, StringComparison.OrdinalIgnoreCase)) CloseHandler = null;
				if (OpenDetailHandler != null && string.Equals(ModContext.ResolveDelegateOwner(OpenDetailHandler), theOwnerId, StringComparison.OrdinalIgnoreCase)) OpenDetailHandler = null;
			}
			catch { }
			return n;
		}

		/// <summary>热重载清理：移除回调委托属于指定（旧）MOD 程序集的全部菜单项。</summary>
		internal static void RemoveItemsFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null)
			{
				return;
			}
			lock (sLock)
			{
				sItems.RemoveAll(delegate(ModMenuItem i)
				{
					if (i == null || i.Callback == null)
					{
						return false;
					}
					Action original = i.OriginalCallback ?? i.Callback;
					if (original == null) return false;
					Type declaring = original.Method != null ? original.Method.DeclaringType : null;
					return declaring != null && declaring.Assembly == theAssembly;
				});
			}
		}
	}
}
