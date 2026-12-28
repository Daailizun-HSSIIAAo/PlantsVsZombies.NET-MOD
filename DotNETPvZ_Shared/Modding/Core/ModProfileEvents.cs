// ============================================================================
// Profile（原版玩家档案）生命周期事件（通用宿主事件）
//
// 覆盖 PlayerInfo / ProfileMgr / LawnApp 的原生档案流程：
//   ProfileManagerLoaded   : ProfileMgr.Load() 结束（Success 标记是否成功）
//   ProfileManagerSaved    : ProfileMgr.Save() 结束（Success 标记是否成功）
//   ProfileLoaded          : PlayerInfo.LoadDetails() 结束（Success 标记是否读到档案）
//   ProfileSaved           : PlayerInfo.SaveDetails() 结束（Success 标记保存过程是否未发生异常；当前实现未检查 WriteBufferToFile 的返回值）
//   ProfileCreated         : ProfileMgr.AddProfile() 新增档案
//   ProfileDeleting        : PlayerInfo.DeleteUserFiles() 删除档案文件前
//   ProfileDeleted         : PlayerInfo.DeleteUserFiles() 删除档案文件后
//   ProfileRemoved         : 档案从档案表移除（ProfileMgr.DeleteProfile() 显式删除，或档案超过上限时 DeleteOldProfiles() 自动淘汰最旧档案）
//   ProfileRenamed         : ProfileMgr.RenameProfile() 改名实际生效（新旧名不同；同名调用直接返回 true，不派发事件）
//   ActiveProfileChanged   : LawnApp.mPlayerInfo 被赋值切换（含创建/选择/清空/删除回退；同一实例且同名时去重，不会仅因改名而派发）
//
// 订阅自动绑定当前 MOD Owner，卸载/热重载时由 ModLoader 自动退订；
// 每个订阅者异常独立隔离，不影响其它订阅者和原版档案流程。
// ============================================================================
using System;

namespace Lawn.Modding
{
	/// <summary>Profile 生命周期事件参数；Profile/OldProfile 为原版 PlayerInfo 实例（object）。</summary>
	public class ModProfileEventArgs : EventArgs
	{
		/// <summary>当前/目标玩家档案实例（Manager* 事件为 null）。</summary>
		public object Profile;
		/// <summary>仅 ActiveProfileChanged：切换前的档案实例。</summary>
		public object OldProfile;
		/// <summary>当前/目标玩家档案 Id（PlayerInfo.mId 的十进制字符串）。</summary>
		public string PlayerId;
		/// <summary>仅 ActiveProfileChanged：切换前的玩家档案 Id。</summary>
		public string OldPlayerId;
		/// <summary>当前/目标玩家档案名。</summary>
		public string Name;
		/// <summary>改名/切换前的名字。</summary>
		public string OldName;
		/// <summary>改名/切换后的名字。</summary>
		public string NewName;
		/// <summary>操作是否成功（对 Loaded/Saved/Manager*/Deleted/Removed 有意义；其余事件保持默认值 true）。</summary>
		public bool Success = true;
		/// <summary>操作完成后的档案数量（Manager*/Created/Removed/Renamed 有意义）。</summary>
		public int ProfileCount;
	}

	/// <summary>Profile 生命周期事件总线。</summary>
	public static class ModProfileEvents
	{
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sManagerLoaded = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sManagerSaved = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileLoaded = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileSaved = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileCreated = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileDeleting = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileDeleted = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileRemoved = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sProfileRenamed = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModProfileEventArgs>> sActiveProfileChanged = new ModOwnedEvent<EventHandler<ModProfileEventArgs>>();

		public static event EventHandler<ModProfileEventArgs> ProfileManagerLoaded
		{
			add { sManagerLoaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sManagerLoaded.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileManagerSaved
		{
			add { sManagerSaved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sManagerSaved.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileLoaded
		{
			add { sProfileLoaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileLoaded.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileSaved
		{
			add { sProfileSaved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileSaved.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileCreated
		{
			add { sProfileCreated.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileCreated.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileDeleting
		{
			add { sProfileDeleting.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileDeleting.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileDeleted
		{
			add { sProfileDeleted.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileDeleted.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileRemoved
		{
			add { sProfileRemoved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileRemoved.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ProfileRenamed
		{
			add { sProfileRenamed.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sProfileRenamed.Remove(value); }
		}

		public static event EventHandler<ModProfileEventArgs> ActiveProfileChanged
		{
			add { sActiveProfileChanged.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sActiveProfileChanged.Remove(value); }
		}

		public static int IsolatedExceptionCount;

		public static bool HasSubscribers
		{
			get
			{
				return sManagerLoaded.Count > 0 || sManagerSaved.Count > 0 || sProfileLoaded.Count > 0 || sProfileSaved.Count > 0
					|| sProfileCreated.Count > 0 || sProfileDeleting.Count > 0 || sProfileDeleted.Count > 0
					|| sProfileRemoved.Count > 0 || sProfileRenamed.Count > 0 || sActiveProfileChanged.Count > 0;
			}
		}

		private static void FillProfile(ModProfileEventArgs theArgs, PlayerInfo theProfile)
		{
			if (theArgs == null || theProfile == null) return;
			theArgs.Profile = theProfile;
			theArgs.PlayerId = theProfile.mId.ToString();
			theArgs.Name = theProfile.mName;
		}

		private static ModProfileEventArgs NewProfileArgs(PlayerInfo theProfile)
		{
			ModProfileEventArgs args = new ModProfileEventArgs();
			FillProfile(args, theProfile);
			return args;
		}

		internal static void RaiseProfileManagerLoaded(bool theSuccess, int theProfileCount)
		{
			if (sManagerLoaded.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sManagerLoaded, new ModProfileEventArgs { Success = theSuccess, ProfileCount = theProfileCount }, "ProfileEvents");
		}

		internal static void RaiseProfileManagerSaved(bool theSuccess, int theProfileCount)
		{
			if (sManagerSaved.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sManagerSaved, new ModProfileEventArgs { Success = theSuccess, ProfileCount = theProfileCount }, "ProfileEvents");
		}

		internal static void RaiseProfileLoaded(PlayerInfo theProfile, bool theSuccess)
		{
			if (sProfileLoaded.Count == 0) return;
			ModProfileEventArgs args = NewProfileArgs(theProfile);
			args.Success = theSuccess;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileLoaded, args, "ProfileEvents");
		}

		internal static void RaiseProfileSaved(PlayerInfo theProfile, bool theSuccess)
		{
			if (sProfileSaved.Count == 0) return;
			ModProfileEventArgs args = NewProfileArgs(theProfile);
			args.Success = theSuccess;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileSaved, args, "ProfileEvents");
		}

		internal static void RaiseProfileCreated(PlayerInfo theProfile, int theProfileCount)
		{
			if (sProfileCreated.Count == 0) return;
			ModProfileEventArgs args = NewProfileArgs(theProfile);
			args.ProfileCount = theProfileCount;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileCreated, args, "ProfileEvents");
		}

		internal static void RaiseProfileDeleting(PlayerInfo theProfile)
		{
			if (sProfileDeleting.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileDeleting, NewProfileArgs(theProfile), "ProfileEvents");
		}

		internal static void RaiseProfileDeleted(PlayerInfo theProfile, bool theSuccess)
		{
			if (sProfileDeleted.Count == 0) return;
			ModProfileEventArgs args = NewProfileArgs(theProfile);
			args.Success = theSuccess;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileDeleted, args, "ProfileEvents");
		}

		internal static void RaiseProfileRemoved(PlayerInfo theProfile, bool theSuccess, int theProfileCount)
		{
			if (sProfileRemoved.Count == 0) return;
			ModProfileEventArgs args = NewProfileArgs(theProfile);
			args.Success = theSuccess;
			args.ProfileCount = theProfileCount;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileRemoved, args, "ProfileEvents");
		}

		internal static void RaiseProfileRenamed(PlayerInfo theProfile, string theOldName, string theNewName, int theProfileCount)
		{
			if (sProfileRenamed.Count == 0) return;
			ModProfileEventArgs args = NewProfileArgs(theProfile);
			args.OldName = theOldName;
			args.NewName = theNewName;
			args.ProfileCount = theProfileCount;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sProfileRenamed, args, "ProfileEvents");
		}

		internal static void RaiseActiveProfileChanged(PlayerInfo theOldProfile, PlayerInfo theNewProfile, string theOldName = null)
		{
			if (sActiveProfileChanged.Count == 0) return;
			if (theOldProfile == null && theNewProfile == null) return;
			string oldName = theOldName ?? (theOldProfile != null ? theOldProfile.mName : null);
			string newName = theNewProfile != null ? theNewProfile.mName : null;
			if (object.ReferenceEquals(theOldProfile, theNewProfile)
				&& string.Equals(oldName ?? string.Empty, newName ?? string.Empty, StringComparison.Ordinal)) return;
			ModProfileEventArgs args = NewProfileArgs(theNewProfile);
			args.OldProfile = theOldProfile;
			args.OldPlayerId = theOldProfile != null ? theOldProfile.mId.ToString() : null;
			args.OldName = oldName;
			args.NewName = newName;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sActiveProfileChanged, args, "ProfileEvents");
		}

		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			sManagerLoaded.RemoveByAssembly(theAssembly);
			sManagerSaved.RemoveByAssembly(theAssembly);
			sProfileLoaded.RemoveByAssembly(theAssembly);
			sProfileSaved.RemoveByAssembly(theAssembly);
			sProfileCreated.RemoveByAssembly(theAssembly);
			sProfileDeleting.RemoveByAssembly(theAssembly);
			sProfileDeleted.RemoveByAssembly(theAssembly);
			sProfileRemoved.RemoveByAssembly(theAssembly);
			sProfileRenamed.RemoveByAssembly(theAssembly);
			sActiveProfileChanged.RemoveByAssembly(theAssembly);
		}

		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			return sManagerLoaded.RemoveByOwner(theOwnerId)
				+ sManagerSaved.RemoveByOwner(theOwnerId)
				+ sProfileLoaded.RemoveByOwner(theOwnerId)
				+ sProfileSaved.RemoveByOwner(theOwnerId)
				+ sProfileCreated.RemoveByOwner(theOwnerId)
				+ sProfileDeleting.RemoveByOwner(theOwnerId)
				+ sProfileDeleted.RemoveByOwner(theOwnerId)
				+ sProfileRemoved.RemoveByOwner(theOwnerId)
				+ sProfileRenamed.RemoveByOwner(theOwnerId)
				+ sActiveProfileChanged.RemoveByOwner(theOwnerId);
		}
	}
}
