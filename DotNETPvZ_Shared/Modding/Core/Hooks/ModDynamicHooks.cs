// ============================================================================
// PvZ.NET 自动全量 Hook 运行时桥（构建期 tools\ModHooksGen 自动注入的通用入口）
//
// 与手写 ModHooks（5 个强类型快速点）互补：
//   tools\ModHooksGen 在构建期扫描 LAWN.dll，为所有「安全可注入」的方法在入口/出口
//   自动注入对 ModDynamicHooks.HasAny / HookGate / IsEnabled(id) / RunPrefix / RunPostfix 的调用。
//   外部 MOD 无需改 APK，直接按方法签名 key 运行时注册委托即可热加载：
//     ModDynamicHooks.AddPrefix("Lawn.Board::AddPlant(System.Int32,System.Int32,Lawn.SeedType,Lawn.SeedType,System.Int32)", ctx => {...});
//     ModDynamicHooks.AddPostfix("Lawn.Plant::Update()", ctx => {...});
//   key 格式与构建产物 artifacts\mod_hooks_catalog.json 中的 key 完全一致：
//     <声明类型 Cecil FullName>::<方法名>(<参数类型 Cecil FullName>,...)
//   ID = FNV-1a 32bit(key UTF-8)，注入 IL 只压入 int id，运行时无需名称查找 IL。
//
// 语义（动态层）：
//   Prefix  : ctx.Instance = this（静态方法为 null）；ctx.Args[i] 为第 i 个参数的装箱值，
//             可直接改写（引用类型或值类型，桥在 Prefix 返回后将 Args 回写到参数，仅对可注入签名）。
//             置 ctx.Canceled=true 请求跳过原方法，调用点返回 default(T)/null。
//   Postfix : ctx.Result 为返回值（void 方法为 null），可改写为新值（须与返回类型兼容）；
//             ctx.Args 为原始/被 Prefix 修改后的参数副本值；仅正常返回路径执行（异常路径不执行）。
//   异常隔离：每个处理器独立 try/catch，异常只记录并计数，不影响其它处理器与原方法。
//   热重载：ModHotReloader 卸载旧版本时由 ModLoader 清理流程自动调用 RemoveHandlersByOwner（按真实 Owner）
//           与 RemoveHandlersFromAssembly(旧程序集)。
//
// 分发路径（性能）：注入 IL 的三级检查 =
//   1) HasAny（全局 bool）：无任何注册时 2 条指令短路；
//   2) HookGate[id & 0xFFFF]（64KB bool 桶表）：有注册但本方法所在桶未开放时，
//      ldsfld/ldc.i4/conv.u2/ldelem.u1/brfalse 共 5 条指令、零调用短路（绝大多数方法命中）；
//   3) IsEnabled(id)（字典精确检查）：仅桶开放（可能哈希碰撞）或确有注册时才付出调用开销。
//   门表只置位不清零（单调）：HasAny 与 IsEnabled 才是精确判定，HookGate 仅作快速过滤，
//   残留置位只会造成假阳性（多走一次 IsEnabled），不会漏掉任何已注册的方法。
//
// 边界：构建期自动注入的方法集合固定；接口/抽象方法、值类型及其方法、泛型方法/泛型类型内方法、
//       构造器、byref/out/指针、P/Invoke/内部调用、含异常处理区的方法、Modding 基础设施自身、
//       编译器生成类型/方法（如 async/迭代器状态机、lambda 闭包）以及返回/参数类型不合法的
//       （如泛型实例、ref struct、TypedReference）均不注入；含 jmp/localloc 的方法同样跳过。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Lawn.Modding
{
	/// <summary>动态 Hook 上下文。</summary>
	public sealed class ModDynamicHookArgs
	{
		/// <summary>方法签名 key。</summary>
		public string HookName;
		/// <summary>实例方法为 this，静态方法为 null。</summary>
		public object Instance;
		/// <summary>按声明顺序装箱的参数值；Prefix 中可直接修改。</summary>
		public object[] Args;
		/// <summary>Postfix：被 Hook 方法的返回值（void 方法为 null），可在 Postfix 中改写为新值；Prefix 阶段不使用此字段（取消原方法请用 Canceled）。</summary>
		public object Result;
		/// <summary>仅 Prefix 使用：请求取消原方法。</summary>
		public bool Canceled;
	}

	public static class ModDynamicHooks
	{
		/// <summary>是否存在任意动态 Hook 处理器（注入 IL 首先检查此字段，无订阅者时零字典查找）。</summary>
		public static bool HasAny;

		/// <summary>
		/// 桶门表（65536 项，按 HookId 低 16 位分桶）。注册时置位、永不清零（单调）：
		/// 注入 IL 在 HasAny 之后用 conv.u2 + ldelem.u1 无调用检查本桶；桶关闭即短路。
		/// 精确性由 IsEnabled(id) 字典检查保证，本表仅作快速过滤（假阳性无害、不会漏注册）。
		/// 注意：注册通常发生在游戏线程（MOD 加载/热重载均在主线程），无需额外内存屏障。
		/// </summary>
		public static readonly bool[] HookGate = new bool[65536];

		private static long sNextId;
		private static readonly object sSync = new object();
		private static readonly object sLogLock = new object();
		private static volatile Dictionary<int, Slot> sSlots = new Dictionary<int, Slot>();
		private static int sIsolatedExceptionCount;

		public static int IsolatedExceptionCount
		{
			get { return sIsolatedExceptionCount; }
		}

		private sealed class Entry
		{
			public long Id;
			public Action<ModDynamicHookArgs> Handler;
			public Assembly Owner;
			/// <summary>注册发起时的真实 MOD Owner（含随包辅助 DLL / 共享工具包回调）。</summary>
			public string OwnerId;
		}

		private sealed class Slot
		{
			public string Name;
			public readonly List<Entry> Prefix = new List<Entry>();
			public readonly List<Entry> Postfix = new List<Entry>();
			public Entry[] PrefixSnapshot = Array.Empty<Entry>();
			public Entry[] PostfixSnapshot = Array.Empty<Entry>();
		}

		private sealed class DynamicSubscription : IDisposable
		{
			private int mHookId;
			private long mEntryId;
			private bool mDisposed;

			public DynamicSubscription(int theHookId, long theEntryId)
			{
				this.mHookId = theHookId;
				this.mEntryId = theEntryId;
			}

			public void Dispose()
			{
				if (this.mDisposed)
				{
					return;
				}
				this.mDisposed = true;
				ModDynamicHooks.Unregister(this.mHookId, this.mEntryId);
			}
		}

		/// <summary>由方法签名 key 计算稳定 Hook ID（与构建期生成器一致的 FNV-1a 32bit）。</summary>
		public static int GetHookId(string theMethodKey)
		{
			if (theMethodKey == null)
			{
				throw new ArgumentNullException("theMethodKey");
			}
			uint hash = 2166136261u;
			byte[] bytes = Encoding.UTF8.GetBytes(theMethodKey);
			for (int i = 0; i < bytes.Length; i++)
			{
				hash ^= bytes[i];
				hash *= 16777619u;
			}
			return unchecked((int)hash);
		}

		public static IDisposable AddPrefix(string theMethodKey, Action<ModDynamicHookArgs> theHandler)
		{
			return Register(theMethodKey, true, theHandler);
		}

		public static IDisposable AddPostfix(string theMethodKey, Action<ModDynamicHookArgs> theHandler)
		{
			return Register(theMethodKey, false, theHandler);
		}

		private static IDisposable Register(string theMethodKey, bool thePrefix, Action<ModDynamicHookArgs> theHandler)
		{
			if (string.IsNullOrEmpty(theMethodKey))
			{
				throw new ArgumentNullException("theMethodKey");
			}
			if (theHandler == null)
			{
				throw new ArgumentNullException("theHandler");
			}
			int hookId = GetHookId(theMethodKey);
			long entryId = Interlocked.Increment(ref sNextId);
			Entry entry = new Entry();
			entry.Id = entryId;
			entry.Handler = theHandler;
			Type declaring = theHandler.Method.DeclaringType;
			entry.Owner = declaring != null ? declaring.Assembly : null;
			entry.OwnerId = ModContext.ResolveSubscriberOwner();
			lock (sSync)
			{
				Dictionary<int, Slot> old = sSlots;
				Dictionary<int, Slot> copy = new Dictionary<int, Slot>(old);
				Slot slot;
				if (!copy.TryGetValue(hookId, out slot))
				{
					slot = new Slot();
					slot.Name = theMethodKey;
					copy[hookId] = slot;
				}
				if (thePrefix)
				{
					slot.Prefix.Add(entry);
					slot.PrefixSnapshot = slot.Prefix.ToArray();
				}
				else
				{
					slot.Postfix.Add(entry);
					slot.PostfixSnapshot = slot.Postfix.ToArray();
				}
				sSlots = copy;
				HookGate[unchecked((int)((uint)hookId & 0xFFFFu))] = true;
				HasAny = true;
			}
			return new DynamicSubscription(hookId, entryId);
		}

		private static void Unregister(int theHookId, long theEntryId)
		{
			lock (sSync)
			{
				Dictionary<int, Slot> old = sSlots;
				Slot slot;
				if (!old.TryGetValue(theHookId, out slot))
				{
					return;
				}
				bool removed = slot.Prefix.RemoveAll(delegate(Entry e) { return e.Id == theEntryId; }) > 0;
				removed |= slot.Postfix.RemoveAll(delegate(Entry e) { return e.Id == theEntryId; }) > 0;
				if (!removed)
				{
					return;
				}
				slot.PrefixSnapshot = slot.Prefix.ToArray();
				slot.PostfixSnapshot = slot.Postfix.ToArray();
				Dictionary<int, Slot> copy = new Dictionary<int, Slot>(old);
				if (slot.PrefixSnapshot.Length == 0 && slot.PostfixSnapshot.Length == 0)
				{
					copy.Remove(theHookId);
				}
				sSlots = copy;
				HasAny = copy.Count > 0;
			}
		}

		/// <summary>该 Hook ID 当前是否注册了任意 Prefix/Postfix（注入 IL 在构建参数数组前检查）。</summary>
		public static bool IsEnabled(int theHookId)
		{
			if (!HasAny)
			{
				return false;
			}
			Dictionary<int, Slot> slots = sSlots;
			return slots.ContainsKey(theHookId);
		}

		/// <summary>当前已注册处理器的动态 Hook 数量（调试用）。</summary>
		public static int GetActiveHookCount()
		{
			return sSlots.Count;
		}

		/// <summary>查询某方法当前注册的处理器数（0 表示未注册或该方法未被自动注入）。</summary>
		public static int GetHandlerCount(string theMethodKey, bool thePrefix)
		{
			if (string.IsNullOrEmpty(theMethodKey))
			{
				return 0;
			}
			Slot slot;
			if (!sSlots.TryGetValue(GetHookId(theMethodKey), out slot))
			{
				return 0;
			}
			return thePrefix ? slot.PrefixSnapshot.Length : slot.PostfixSnapshot.Length;
		}

		/// <summary>热重载清理：移除处理器方法声明在指定旧 MOD 程序集中的全部动态 Hook（按处理器程序集匹配）；随包辅助 DLL/共享工具包发起的注册由 RemoveHandlersByOwner 按真实 Owner 清理。</summary>
		internal static void RemoveHandlersFromAssembly(Assembly theAssembly)
		{
			if (theAssembly == null || !HasAny)
			{
				return;
			}
			lock (sSync)
			{
				Dictionary<int, Slot> old = sSlots;
				Dictionary<int, Slot> copy = new Dictionary<int, Slot>();
				foreach (KeyValuePair<int, Slot> pair in old)
				{
					Slot slot = pair.Value;
					slot.Prefix.RemoveAll(delegate(Entry e) { return e.Owner == theAssembly; });
					slot.Postfix.RemoveAll(delegate(Entry e) { return e.Owner == theAssembly; });
					slot.PrefixSnapshot = slot.Prefix.ToArray();
					slot.PostfixSnapshot = slot.Postfix.ToArray();
					if (slot.PrefixSnapshot.Length > 0 || slot.PostfixSnapshot.Length > 0)
					{
						copy[pair.Key] = slot;
					}
				}
				sSlots = copy;
				HasAny = copy.Count > 0;
			}
		}

		/// <summary>按真实 Owner 清理全部动态 Hook（含随包辅助 DLL / 共享工具包声明、由该 MOD 发起注册的委托）。</summary>
		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId) || !HasAny) return 0;
			int removed = 0;
			lock (sSync)
			{
				Dictionary<int, Slot> old = sSlots;
				Dictionary<int, Slot> copy = new Dictionary<int, Slot>();
				foreach (KeyValuePair<int, Slot> pair in old)
				{
					Slot slot = pair.Value;
					int n = slot.Prefix.RemoveAll(delegate(Entry e) { return string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase); });
					n += slot.Postfix.RemoveAll(delegate(Entry e) { return string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase); });
					removed += n;
					slot.PrefixSnapshot = slot.Prefix.ToArray();
					slot.PostfixSnapshot = slot.Postfix.ToArray();
					if (slot.PrefixSnapshot.Length > 0 || slot.PostfixSnapshot.Length > 0) copy[pair.Key] = slot;
				}
				sSlots = copy;
				HasAny = copy.Count > 0;
			}
			return removed;
		}

		// ================= 注入 IL 调用的桥入口 =================

		/// <summary>Prefix 桥：返回 false 表示取消原方法。</summary>
		public static bool RunPrefix(int theHookId, object theInstance, object[] theArgs)
		{
			Slot slot;
			Dictionary<int, Slot> slots = sSlots;
			if (!slots.TryGetValue(theHookId, out slot))
			{
				return true;
			}
			Entry[] entries = slot.PrefixSnapshot;
			if (entries.Length == 0)
			{
				return true;
			}
			ModDynamicHookArgs ctx = new ModDynamicHookArgs();
			ctx.HookName = slot.Name;
			ctx.Instance = theInstance;
			ctx.Args = theArgs;
			for (int i = 0; i < entries.Length; i++)
			{
				object[] argsBackup = ctx.Args != null ? (object[])ctx.Args.Clone() : null;
				ModDynamicHookArgs stateBackup = new ModDynamicHookArgs { HookName = ctx.HookName, Instance = ctx.Instance, Args = ctx.Args, Result = ctx.Result, Canceled = ctx.Canceled };
				try
				{
					string dynOwner = ResolveEntryOwner(entries[i]);
					if (!string.IsNullOrEmpty(dynOwner)) { using (ModContext.Activate(new ModOwner(dynOwner, dynOwner, entries[i].Owner))) entries[i].Handler(ctx); }
					else entries[i].Handler(ctx);
				}
				catch (Exception ex)
				{
					ctx.Canceled = stateBackup.Canceled; ctx.Result = stateBackup.Result; ctx.HookName = stateBackup.HookName; ctx.Instance = stateBackup.Instance; ctx.Args = stateBackup.Args;
					if (argsBackup != null && ctx.Args != null) for (int ai = 0; ai < argsBackup.Length && ai < ctx.Args.Length; ai++) ctx.Args[ai] = argsBackup[ai];
					Interlocked.Increment(ref sIsolatedExceptionCount);
					TryLogIsolated(ex);
				}
			}
			return !ctx.Canceled;
		}

		/// <summary>Postfix 桥：返回处理后的结果（默认为原返回值）。</summary>
		public static object RunPostfix(int theHookId, object theInstance, object[] theArgs, object theResult)
		{
			Slot slot;
			Dictionary<int, Slot> slots = sSlots;
			if (!slots.TryGetValue(theHookId, out slot))
			{
				return theResult;
			}
			Entry[] entries = slot.PostfixSnapshot;
			if (entries.Length == 0)
			{
				return theResult;
			}
			ModDynamicHookArgs ctx = new ModDynamicHookArgs();
			ctx.HookName = slot.Name;
			ctx.Instance = theInstance;
			ctx.Args = theArgs;
			ctx.Result = theResult;
			for (int i = 0; i < entries.Length; i++)
			{
				object[] argsBackup = ctx.Args != null ? (object[])ctx.Args.Clone() : null;
				ModDynamicHookArgs stateBackup = new ModDynamicHookArgs { HookName = ctx.HookName, Instance = ctx.Instance, Args = ctx.Args, Result = ctx.Result };
				try
				{
					string dynOwner = ResolveEntryOwner(entries[i]);
					if (!string.IsNullOrEmpty(dynOwner)) { using (ModContext.Activate(new ModOwner(dynOwner, dynOwner, entries[i].Owner))) entries[i].Handler(ctx); }
					else entries[i].Handler(ctx);
				}
				catch (Exception ex)
				{
					ctx.Result = stateBackup.Result; ctx.HookName = stateBackup.HookName; ctx.Instance = stateBackup.Instance; ctx.Args = stateBackup.Args;
					if (argsBackup != null && ctx.Args != null) for (int ai = 0; ai < argsBackup.Length && ai < ctx.Args.Length; ai++) ctx.Args[ai] = argsBackup[ai];
					Interlocked.Increment(ref sIsolatedExceptionCount);
					TryLogIsolated(ex);
				}
			}
			return ctx.Result;
		}

		private static void TryLogIsolated(Exception theException)
		{
			// 统一有界/去重/每类别96条上限，避免每帧失败的前缀/动态Hook无界同步写盘。
			if (theException == null) return;
			ModDiagnostics.Log("ModDynamicHooks.Isolated", theException.GetType().Name + ": " + theException.Message);
		}

		private static string ResolveOwnerId(Assembly theAssembly)
		{
			if (theAssembly == null) return null;
			try { foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates()) if (st != null && st.Assembly == theAssembly && st.Info != null) return st.Info.Id; } catch { }
			return null;
		}

		private static string ResolveEntryOwner(Entry theEntry)
		{
			if (theEntry == null) return null;
			if (!string.IsNullOrEmpty(theEntry.OwnerId) && !string.Equals(theEntry.OwnerId, "unknown", StringComparison.OrdinalIgnoreCase)) return theEntry.OwnerId;
			return ResolveOwnerId(theEntry.Owner);
		}
	}
}
