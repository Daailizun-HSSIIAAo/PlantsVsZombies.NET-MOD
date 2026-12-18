// ============================================================================
// MOD 调用上下文与所有权（P0 基础设施）
// * ModLoader 在调用 OnModLoaded / OnModUnloading 时压入作用域；
// * 共享 API（如 add_all）门面可通过 ModContext.Activate(owner) 保持调用方归属；
// * 归属解析优先当前作用域，其次按调用方程序集反查已加载 MOD，最后回退 unknown。
// ============================================================================
using System;
using System.Reflection;
using System.Threading;

namespace Lawn.Modding
{
	public sealed class ModOwner
	{
		public string Id;
		public string Name;
		public Assembly Assembly;

		public ModOwner() { this.Id = "unknown"; this.Name = "其他"; }
		public ModOwner(string theId, string theName, Assembly theAssembly) { this.Id = theId; this.Name = theName; this.Assembly = theAssembly; }
		public override string ToString() { return this.Id ?? "unknown"; }
	}

	internal sealed class ModContextScope : IDisposable
	{
		private readonly ModOwner mPrevious;
		private bool mDisposed;
		internal ModContextScope(ModOwner theOwner) { this.mPrevious = ModContext.sCurrent.Value; ModContext.sCurrent.Value = theOwner; }
		public void Dispose()
		{
			if (this.mDisposed) return;
			this.mDisposed = true;
			ModContext.sCurrent.Value = this.mPrevious;
		}
	}

	public static class ModContext
	{
		internal static readonly AsyncLocal<ModOwner> sCurrent = new AsyncLocal<ModOwner>();

		/// <summary>当前生效的 MOD 所有权；没有显式作用域时为 null。</summary>
		public static ModOwner Current { get { return sCurrent.Value; } }
		public static string CurrentOwnerId { get { return sCurrent.Value != null ? sCurrent.Value.Id : ModLoader.CurrentLoadingModId; } }

		internal static IDisposable Push(string theOwnerId, string theName, Assembly theAssembly)
		{
			return new ModContextScope(new ModOwner(theOwnerId, string.IsNullOrEmpty(theName) ? theOwnerId : theName, theAssembly));
		}

		/// <summary>在指定所有权作用域内执行调用（供共享门面/工具包保留真实调用方归属）。</summary>
		public static IDisposable Activate(ModOwner theOwner)
		{
			return new ModContextScope(theOwner ?? new ModOwner());
		}

		/// <summary>按当前作用域或调用方程序集解析所有权。</summary>
		public static ModOwner ResolveOwner(Assembly theCallerAssembly)
		{
			if (sCurrent.Value != null) return sCurrent.Value;
			string loading = ModLoader.CurrentLoadingModId;
			if (!string.IsNullOrEmpty(loading))
			{
				string name = FindModName(loading);
				return new ModOwner(loading, name, theCallerAssembly);
			}
			if (theCallerAssembly != null)
			{
				foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
				{
					if (st != null && st.Info != null && (ReferenceEquals(st.Assembly, theCallerAssembly) || st.Assembly == theCallerAssembly))
					{
						return new ModOwner(st.Info.Id, string.IsNullOrEmpty(st.Info.Name) ? st.Info.Id : st.Info.Name, st.Assembly);
					}
				}
			}
			return new ModOwner();
		}

		private static string FindModName(string theId)
		{
			foreach (ModInfo mod in ModLoader.LoadedMods)
			{
				if (mod != null && string.Equals(mod.Id, theId, StringComparison.OrdinalIgnoreCase))
					return string.IsNullOrEmpty(mod.Name) ? mod.Id : mod.Name;
			}
			return theId;
		}

		/// <summary>当前活跃玩家存档 Id（用于按玩家隔离的存储）；无玩家信息时返回 "default"。</summary>
		public static string GetActivePlayerId()
		{
			try
			{
				LawnApp app = Sexy.GlobalStaticVars.gLawnApp as LawnApp;
				if (app != null && app.mPlayerInfo != null) return app.mPlayerInfo.mId.ToString();
			}
			catch { }
			return "default";
		}
	}

	/// <summary>按 owner 登记的卸载清理动作（工具包 Lifecycle.OnUnload 的底层）。</summary>
	public static class ModCleanupRegistry
	{
		private static readonly System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<Action>> sActions = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<Action>>(StringComparer.OrdinalIgnoreCase);
		private static readonly object sLock = new object();

		public static void Register(string theOwnerId, Action theAction)
		{
			if (string.IsNullOrEmpty(theOwnerId) || theAction == null) return;
			lock (sLock)
			{
				System.Collections.Generic.List<Action> list;
				if (!sActions.TryGetValue(theOwnerId, out list)) { list = new System.Collections.Generic.List<Action>(); sActions[theOwnerId] = list; }
				list.Add(theAction);
			}
		}

		internal static void RunOwnerCleanup(string theOwnerId, Action<string> theLog)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return;
			Action[] arr;
			lock (sLock)
			{
				System.Collections.Generic.List<Action> list;
				if (!sActions.TryGetValue(theOwnerId, out list)) return;
				arr = list.ToArray();
				sActions.Remove(theOwnerId);
			}
			for (int i = arr.Length - 1; i >= 0; i--)
			{
				try { arr[i](); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] " + theOwnerId + " 卸载清理异常（已隔离）: " + ex.Message); }
			}
		}
	}
}
