// ============================================================================
// Board 存档/读档事件（通用宿主事件，DX/GL/Android 共用）
//
// Board.SaveToFile / Board.LoadFromFile 本身不是每个 MOD 都能安全用动态 Hook 注入
// （例如 SaveToFile 带 try/catch 会被 ModHooksGen 跳过），因此由宿主在固定位置派发：
//   BoardSaving  : 存档字段序列化前（可在此通过 ModSaveApi 写入 Board KV / 实体 KV）
//   BoardSaved   : SaveToFile 返回前（Success 表示本次是否成功）
//   BoardLoading : LoadFromFile 读取任何字段前
//   BoardLoaded  : MOD 存档段已 ApplyLoaded、实体已 LoadingComplete（早于 LevelLoaded）
//
// 事件订阅自动绑定当前 MOD Owner，卸载/热重载时由 ModLoader 自动退订；
// 每个订阅者异常独立隔离，不影响其它订阅者和原版存档流程。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>Board 存档/读档事件参数。</summary>
	public class ModBoardSaveEventArgs : ModBoardEventArgs
	{
		/// <summary>本次使用的 Sexy.Buffer（可能为 null）。</summary>
		public object Buffer;
		/// <summary>仅 BoardSaved 有意义：true 表示存档成功。</summary>
		public bool Success = true;
	}

	/// <summary>Board 存档/读档事件总线。</summary>
	public static class ModSaveEvents
	{
		private static readonly ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>> sBoardSaving = new ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>> sBoardSaved = new ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>> sBoardLoading = new ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>>();
		private static readonly ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>> sBoardLoaded = new ModOwnedEvent<EventHandler<ModBoardSaveEventArgs>>();

		public static event EventHandler<ModBoardSaveEventArgs> BoardSaving
		{
			add { sBoardSaving.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sBoardSaving.Remove(value); }
		}

		public static event EventHandler<ModBoardSaveEventArgs> BoardSaved
		{
			add { sBoardSaved.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sBoardSaved.Remove(value); }
		}

		public static event EventHandler<ModBoardSaveEventArgs> BoardLoading
		{
			add { sBoardLoading.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sBoardLoading.Remove(value); }
		}

		public static event EventHandler<ModBoardSaveEventArgs> BoardLoaded
		{
			add { sBoardLoaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sBoardLoaded.Remove(value); }
		}

		public static int IsolatedExceptionCount;

		public static bool HasSubscribers
		{
			get
			{
				return sBoardSaving.Count > 0 || sBoardSaved.Count > 0 || sBoardLoading.Count > 0 || sBoardLoaded.Count > 0;
			}
		}

		private static ModBoardSaveEventArgs NewArgs(Board theBoard, object theBuffer, bool theSuccess)
		{
			return new ModBoardSaveEventArgs
			{
				Board = theBoard,
				Level = theBoard != null ? theBoard.mLevel : 0,
				Buffer = theBuffer,
				Success = theSuccess
			};
		}

		internal static void RaiseBoardSaving(Board theBoard, object theBuffer)
		{
			if (sBoardSaving.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sBoardSaving, NewArgs(theBoard, theBuffer, true), "SaveEvents");
		}

		internal static void RaiseBoardSaved(Board theBoard, object theBuffer, bool theSuccess)
		{
			if (sBoardSaved.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sBoardSaved, NewArgs(theBoard, theBuffer, theSuccess), "SaveEvents");
		}

		internal static void RaiseBoardLoading(Board theBoard, object theBuffer)
		{
			if (sBoardLoading.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sBoardLoading, NewArgs(theBoard, theBuffer, true), "SaveEvents");
		}

		internal static void RaiseBoardLoaded(Board theBoard, object theBuffer)
		{
			if (sBoardLoaded.Count == 0) return;
			IsolatedExceptionCount += ModEventDispatch.Invoke(sBoardLoaded, NewArgs(theBoard, theBuffer, true), "SaveEvents");
		}

		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			sBoardSaving.RemoveByAssembly(theAssembly);
			sBoardSaved.RemoveByAssembly(theAssembly);
			sBoardLoading.RemoveByAssembly(theAssembly);
			sBoardLoaded.RemoveByAssembly(theAssembly);
		}

		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			return sBoardSaving.RemoveByOwner(theOwnerId)
				+ sBoardSaved.RemoveByOwner(theOwnerId)
				+ sBoardLoading.RemoveByOwner(theOwnerId)
				+ sBoardLoaded.RemoveByOwner(theOwnerId);
		}
	}

	/// <summary>新事件总线共用的归属感知派发器：异常隔离 + Owner 激活。</summary>
	internal static class ModEventDispatch
	{
		internal static int Invoke<TEventArgs>(ModOwnedEvent<EventHandler<TEventArgs>> theSlot, TEventArgs theArgs, string theCategory) where TEventArgs : EventArgs
		{
			KeyValuePair<Delegate, string>[] handlers = theSlot.SnapshotOwnedDelegates();
			int isolated = 0;
			for (int i = 0; i < handlers.Length; i++)
			{
				Delegate item = handlers[i].Key;
				if (item == null) continue;
				EventHandler<TEventArgs> handler = item as EventHandler<TEventArgs>;
				if (handler == null) continue;
				try
				{
					string owner = handlers[i].Value;
					if (string.IsNullOrEmpty(owner) || string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						try
						{
							Type declaring = item.Method != null ? item.Method.DeclaringType : null;
							if (declaring != null)
							{
								foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
								{
									if (st != null && st.Assembly == declaring.Assembly && st.Info != null) { owner = st.Info.Id; break; }
								}
							}
						}
						catch { }
					}
					if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						using (ModContext.Activate(new ModOwner(owner, owner, null))) handler(null, theArgs);
					}
					else handler(null, theArgs);
				}
				catch (Exception ex)
				{
					isolated++;
					try { ModDiagnostics.Log(theCategory, "subscriber exception isolated: " + ex.GetType().Name + ": " + ex.Message); } catch { }
				}
			}
			return isolated;
		}
	}
}
