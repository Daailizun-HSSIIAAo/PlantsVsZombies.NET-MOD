using System;
using System.Collections.Generic;
using System.Linq;

namespace Lawn.Modding
{
	/// <summary>MOD 在原版选项面板中贡献按钮的显示范围。</summary>
	public enum ModOptionsButtonScope
	{
		/// <summary>主菜单选项、关卡开场选项、游戏内暂停选项都显示。</summary>
		All = 0,
		/// <summary>仅主菜单（关卡选择界面打开的选项）显示。</summary>
		MainMenu = 1,
		/// <summary>仅关卡开场/游戏内暂停选项显示。</summary>
		InGame = 2
	}

	/// <summary>一个由 MOD 注册到原版选项面板的按钮快照。</summary>
	public sealed class ModOptionsButton
	{
		public string Id;
		public string Label;
		public string OwnerId;
		public string OwnerName;
		public ModOptionsButtonScope Scope;
		public int Priority;
		internal Action OriginalCallback;
	}

	/// <summary>
	/// 原版选项（主菜单 / 关卡开场 / 暂停）附加按钮 API。
	/// 宿主不内置任何具体 MOD 的入口按钮；MOD 在 OnModLoaded 里调用 RegisterButton 后，
	/// 新建的 NewOptionsDialog 才会创建对应按钮，卸载/热重载时由宿主按 Owner 自动回收。
	/// </summary>
	public static class ModOptionsMenuApi
	{
		private sealed class Entry
		{
			public ModOptionsButton Info;
			public Action OriginalCallback;
			public long Sequence;
		}

		private static readonly List<Entry> sButtons = new List<Entry>();
		private static readonly object sLock = new object();
		private static long sNextSequence;

		/// <summary>注册（或按 id 覆盖同 Owner 的）选项按钮，默认所有选项场景可见。</summary>
		public static void RegisterButton(string theId, string theLabel, Action theCallback)
		{
			RegisterButton(theId, theLabel, theCallback, ModOptionsButtonScope.All, 0);
		}

		/// <summary>注册带显示范围与排序优先级的选项按钮；Priority 越大越靠前，同优先级按注册顺序。</summary>
		public static void RegisterButton(string theId, string theLabel, Action theCallback, ModOptionsButtonScope theScope, int thePriority = 0)
		{
			if (string.IsNullOrWhiteSpace(theId) || string.IsNullOrWhiteSpace(theLabel)) return;
			string id = theId.Trim();
			string ownerId, ownerName;
			ModMenuRegistry.ResolveOwner(theCallback, out ownerId, out ownerName);
			lock (sLock)
			{
				Entry existing = sButtons.FirstOrDefault(e => string.Equals(e.Info.Id, id, StringComparison.OrdinalIgnoreCase));
				if (existing != null)
				{
					if (!string.Equals(existing.Info.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("选项按钮 Id 已被其他 MOD 使用: " + id + " (" + existing.Info.OwnerId + ")");
					existing.Info.Label = theLabel;
					existing.Info.OwnerId = ownerId;
					existing.Info.OwnerName = ownerName;
					existing.Info.Scope = theScope;
					existing.Info.Priority = thePriority;
					existing.OriginalCallback = theCallback;
					return;
				}
				ModOptionsButton info = new ModOptionsButton
				{
					Id = id, Label = theLabel, OwnerId = ownerId, OwnerName = ownerName,
					Scope = theScope, Priority = thePriority, OriginalCallback = theCallback
				};
				sButtons.Add(new Entry { Info = info, OriginalCallback = theCallback, Sequence = ++sNextSequence });
			}
		}

		/// <summary>注销一个选项按钮（按 id，不区分大小写）。</summary>
		public static bool UnregisterButton(string theId)
		{
			if (string.IsNullOrWhiteSpace(theId)) return false;
			string id = theId.Trim();
			lock (sLock)
			{
				int n = sButtons.RemoveAll(e => e != null && e.Info != null && string.Equals(e.Info.Id, id, StringComparison.OrdinalIgnoreCase));
				return n > 0;
			}
		}

		/// <summary>卸载/热重载清理：移除指定 Owner 注册的全部选项按钮。</summary>
		public static int RemoveButtonsByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				return sButtons.RemoveAll(e => e != null && e.Info != null && string.Equals(e.Info.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
			}
		}

		/// <summary>供宿主选项面板取当前场景应显示的按钮（按 Priority 降序、注册顺序升序）。</summary>
		internal static ModOptionsButton[] GetButtonsForDialog(bool theFromGameSelector)
		{
			lock (sLock)
			{
				return sButtons
					.Where(e => e != null && e.Info != null &&
						(e.Info.Scope == ModOptionsButtonScope.All ||
						 (theFromGameSelector && e.Info.Scope == ModOptionsButtonScope.MainMenu) ||
						 (!theFromGameSelector && e.Info.Scope == ModOptionsButtonScope.InGame)))
					.OrderByDescending(e => e.Info.Priority).ThenBy(e => e.Sequence)
					.Select(e => e.Info).ToArray();
			}
		}

		/// <summary>宿主按钮点击入口：在注册该按钮的 MOD 上下文中执行回调，异常隔离并写诊断日志。</summary>
		internal static void InvokeButton(ModOptionsButton theButton)
		{
			if (theButton == null || theButton.OriginalCallback == null) return;
			try
			{
				using (ModContext.Activate(new ModOwner(theButton.OwnerId, theButton.OwnerName, null)))
				{
					theButton.OriginalCallback();
				}
			}
			catch (Exception ex)
			{
				try { ModDiagnostics.Log("OptionsMenu", "选项按钮 '" + theButton.Id + "' 回调异常: " + ex); } catch { }
			}
		}
	}
}
