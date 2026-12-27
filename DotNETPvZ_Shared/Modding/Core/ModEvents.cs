// ============================================================================
// MOD 全局事件总线 —— 仅包含应用级/非局内事件
//
// 全局事件：UpdateFrame / KeyPressed / UIDraw / ModsLoaded / ModUnloading / ModReloaded
// 局内（棋盘作用域）事件：见 ModLevelEventApi（含按 levelKey 过滤、波次时间线见 ModLevelFlowApi、
// 自定义关卡特性钩子见 ModLevelFeatureApi）。二者职责互不重叠。
//
// 设计目标：
//   1. 统一调用：MOD 开发者只订阅强类型事件，不需要关心游戏内部派发细节；
//   2. 避免冲突：多播语义、异常隔离（单订阅者异常只计入 IsolatedExceptionCount）、
//      零开销（无订阅者时 Raise 仅一次判空）；
//   3. 平台无关：纯 C# 多播委托，DX/GL/Android 三端共用同一份代码。
// ============================================================================
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Lawn.Modding
{
	/// <summary>每逻辑帧更新参数。</summary>
	public class ModFrameEventArgs : EventArgs
	{
		public int FrameCount;
	}

	/// <summary>按键参数（KeyCode 的 int 值）。</summary>
	public class ModKeyEventArgs : EventArgs
	{
		public int KeyCode;
		/// <summary>订阅者置 true 表示消费该按键（游戏侧将不再派发给 Widget）。</summary>
		public bool Handled;
	}

	/// <summary>绘制帧参数（覆盖层用）。</summary>
	public class ModDrawEventArgs : EventArgs
	{
		/// <summary>绘制上下文（Sexy.Graphics 实例；该类型 internal，MOD 侧请改用 ModDrawApi）。</summary>
		public object Graphics;
		public GameTime GameTime;
	}

	/// <summary>MOD 加载完成参数。</summary>
	public class ModsLoadedEventArgs : EventArgs
	{
		public IReadOnlyList<ModInfo> Mods;
	}

	/// <summary>MOD 生命周期（卸载/重载）事件参数。</summary>
	public class ModLifecycleEventArgs : EventArgs
	{
		public ModInfo Mod;
		public bool Success;
		public string Error;
	}

	public static class ModEvents
	{
		private static readonly ModOwnedEvent<EventHandler<ModFrameEventArgs>> sUpdateFrame = new ModOwnedEvent<EventHandler<ModFrameEventArgs>>();
		public static event EventHandler<ModFrameEventArgs> UpdateFrame
		{
			add { sUpdateFrame.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sUpdateFrame.Remove(value); }
		}

		private static readonly ModOwnedEvent<EventHandler<ModKeyEventArgs>> sKeyPressed = new ModOwnedEvent<EventHandler<ModKeyEventArgs>>();
		public static event EventHandler<ModKeyEventArgs> KeyPressed
		{
			add { sKeyPressed.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sKeyPressed.Remove(value); }
		}

		private static readonly ModOwnedEvent<EventHandler<ModDrawEventArgs>> sUIDraw = new ModOwnedEvent<EventHandler<ModDrawEventArgs>>();
		public static event EventHandler<ModDrawEventArgs> UIDraw
		{
			add { sUIDraw.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sUIDraw.Remove(value); }
		}

		/// <summary>仅在关卡场景派发的 UIDraw 订阅（drawInNonLevelScenes 默认 false）。</summary>
		private static readonly ModOwnedEvent<EventHandler<ModDrawEventArgs>> sUIDrawLevelOnly = new ModOwnedEvent<EventHandler<ModDrawEventArgs>>();

		/// <summary>
		/// 带场景选项的 UIDraw 订阅：drawInNonLevelScenes 默认 false（仅关卡场景绘制；
		/// 主菜单/禅境花园等非关卡场景要绘制时显式传 true）。取消订阅请用返回的 Action。
		/// </summary>
		public static Action SubscribeUIDraw(EventHandler<ModDrawEventArgs> theHandler, bool drawInNonLevelScenes = false)
		{
			if (theHandler == null) throw new ArgumentNullException("theHandler");
			string owner = ModContext.ResolveSubscriberOwner();
			ModOwnedEvent<EventHandler<ModDrawEventArgs>> bus = drawInNonLevelScenes ? sUIDraw : sUIDrawLevelOnly;
			bus.Add(theHandler, owner);
			return delegate { bus.Remove(theHandler); };
		}

		private static readonly ModOwnedEvent<EventHandler<ModsLoadedEventArgs>> sModsLoaded = new ModOwnedEvent<EventHandler<ModsLoadedEventArgs>>();
		public static event EventHandler<ModsLoadedEventArgs> ModsLoaded
		{
			add { sModsLoaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sModsLoaded.Remove(value); }
		}

		private static readonly ModOwnedEvent<EventHandler<ModLifecycleEventArgs>> sModUnloading = new ModOwnedEvent<EventHandler<ModLifecycleEventArgs>>();
		public static event EventHandler<ModLifecycleEventArgs> ModUnloading
		{
			add { sModUnloading.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sModUnloading.Remove(value); }
		}

		private static readonly ModOwnedEvent<EventHandler<ModLifecycleEventArgs>> sModReloaded = new ModOwnedEvent<EventHandler<ModLifecycleEventArgs>>();
		public static event EventHandler<ModLifecycleEventArgs> ModReloaded
		{
			add { sModReloaded.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sModReloaded.Remove(value); }
		}

		public static int IsolatedExceptionCount;

		public static bool HasSubscribers
		{
			get
			{
				return sUpdateFrame.Count > 0 || sKeyPressed.Count > 0 || sUIDraw.Count > 0 || sUIDrawLevelOnly.Count > 0
					|| sModsLoaded.Count > 0 || sModUnloading.Count > 0 || sModReloaded.Count > 0;
			}
		}

		public static void RaiseUpdateFrame(int theFrameCount)
		{
			KeyValuePair<Delegate, string>[] handler = sUpdateFrame.SnapshotOwnedDelegates();
			if (handler.Length == 0) return;
			SafeInvoke(handler, new ModFrameEventArgs { FrameCount = theFrameCount });
		}

		/// <summary>派发按键事件；返回 true 表示已被 MOD UI 或订阅者消费。</summary>
		public static bool RaiseKeyPressed(int theKeyCode)
		{
			if (ModUIApi.HandleKey(theKeyCode)) return true;
			KeyValuePair<Delegate, string>[] handler = sKeyPressed.SnapshotOwnedDelegates();
			if (handler.Length == 0) return false;
			ModKeyEventArgs args = new ModKeyEventArgs { KeyCode = theKeyCode };
			SafeInvoke(handler, args);
			return args.Handled;
		}

		public static void RaiseUIDraw(object theGraphics, GameTime theGameTime)
		{
			try
			{
				float audioDt = theGameTime != null ? (float)theGameTime.ElapsedGameTime.TotalSeconds : 0f;
				ModAudioApi.Tick(audioDt);
			}
			catch { }
			ModRendering.BeginFrame();
			try
			{
				float dt = theGameTime != null ? (float)theGameTime.ElapsedGameTime.TotalSeconds : 0f;
				ModEffects.Advance(dt);
				ModEffects.DrawAll();
				KeyValuePair<Delegate, string>[] handler = sUIDraw.SnapshotOwnedDelegates();
				if (handler.Length > 0)
					SafeInvoke(handler, new ModDrawEventArgs { Graphics = theGraphics, GameTime = theGameTime });
				if (ModUIApi.IsLevelScene())
				{
					handler = sUIDrawLevelOnly.SnapshotOwnedDelegates();
					if (handler.Length > 0)
						SafeInvoke(handler, new ModDrawEventArgs { Graphics = theGraphics, GameTime = theGameTime });
				}
				ModUIApi.DrawAll(theGraphics);
				ModLevelFeatureApi.Draw(ModDebugApi.CurrentBoard as Board);
			}
			finally
			{
				ModRendering.EndFrame();
			}
		}

		public static void RaiseModsLoaded(IReadOnlyList<ModInfo> theMods)
		{
			KeyValuePair<Delegate, string>[] handler = sModsLoaded.SnapshotOwnedDelegates();
			if (handler.Length == 0) return;
			SafeInvoke(handler, new ModsLoadedEventArgs { Mods = theMods });
		}

		internal static void RaiseModUnloading(ModInfo theMod)
		{
			KeyValuePair<Delegate, string>[] handler = sModUnloading.SnapshotOwnedDelegates();
			if (handler.Length == 0) return;
			SafeInvoke(handler, new ModLifecycleEventArgs { Mod = theMod });
		}

		internal static void RaiseModReloaded(ModInfo theMod, bool theSuccess, string theError)
		{
			KeyValuePair<Delegate, string>[] handler = sModReloaded.SnapshotOwnedDelegates();
			if (handler.Length == 0) return;
			SafeInvoke(handler, new ModLifecycleEventArgs { Mod = theMod, Success = theSuccess, Error = theError });
		}

		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			sUpdateFrame.RemoveByAssembly(theAssembly);
			sKeyPressed.RemoveByAssembly(theAssembly);
			sUIDraw.RemoveByAssembly(theAssembly);
			sUIDrawLevelOnly.RemoveByAssembly(theAssembly);
			sModsLoaded.RemoveByAssembly(theAssembly);
			sModUnloading.RemoveByAssembly(theAssembly);
			sModReloaded.RemoveByAssembly(theAssembly);
		}

		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int removed = 0;
			removed += sUpdateFrame.RemoveByOwner(theOwnerId);
			removed += sKeyPressed.RemoveByOwner(theOwnerId);
			removed += sUIDraw.RemoveByOwner(theOwnerId);
			removed += sUIDrawLevelOnly.RemoveByOwner(theOwnerId);
			removed += sModsLoaded.RemoveByOwner(theOwnerId);
			removed += sModUnloading.RemoveByOwner(theOwnerId);
			removed += sModReloaded.RemoveByOwner(theOwnerId);
			return removed;
		}

		private static void SafeInvoke<TEventArgs>(KeyValuePair<Delegate, string>[] theHandlers, TEventArgs theArgs) where TEventArgs : EventArgs
		{
			for (int i = 0; i < theHandlers.Length; i++)
			{
				Delegate item = theHandlers[i].Key;
				if (item == null) continue;
				try
				{
					string owner = theHandlers[i].Value;
					if (string.IsNullOrEmpty(owner) || string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						try
						{
							Type declaring = item.Method != null ? item.Method.DeclaringType : null;
							if (declaring != null)
								foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
									if (st != null && st.Assembly == declaring.Assembly && st.Info != null) { owner = st.Info.Id; break; }
						}
						catch { }
					}
					if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						using (ModContext.Activate(new ModOwner(owner, owner, null)))
							((EventHandler<TEventArgs>)item)(null, theArgs);
					}
					else ((EventHandler<TEventArgs>)item)(null, theArgs);
				}
				catch (Exception ex)
				{
					IsolatedExceptionCount++;
					System.Diagnostics.Debug.WriteLine("[ModEvents] subscriber exception isolated: " + ex);
					try { ModDiagnostics.Log("ModEvents.Isolated", ex.GetType().Name + ": " + ex.Message); } catch { }
				}
			}
		}
	}
}
