using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	/// <summary>状态变化通用事件；引擎记录每次订阅的 MOD Owner，热重载/卸载自动退订，回调异常不扩散。</summary>
	public static class ModStatusEvents
	{
		private sealed class Sub { public Delegate Handler; public string Owner; }
		private static readonly object sGate = new object();
		private static readonly List<Sub> sApplied = new List<Sub>(), sExpired = new List<Sub>(), sRemoved = new List<Sub>();
		private static string CallerOwner()
		{
			ModOwner active = ModContext.Current ?? ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			return active != null && !string.IsNullOrEmpty(active.Id) ? active.Id : "unknown";
		}
		private static void Add(List<Sub> list, Delegate handler) { if (handler == null) return; string owner = CallerOwner(); lock (sGate) list.Add(new Sub { Handler = handler, Owner = owner }); }
		private static void Remove(List<Sub> list, Delegate handler) { if (handler == null) return; lock (sGate) for (int i = list.Count - 1; i >= 0; i--) if (list[i].Handler != null && list[i].Handler.Equals(handler)) list.RemoveAt(i); }
		public static event Action<object, string, int, object> StatusApplied { add { Add(sApplied, value); } remove { Remove(sApplied, value); } }
		public static event Action<object, string> StatusExpired { add { Add(sExpired, value); } remove { Remove(sExpired, value); } }
		public static event Action<object, string> StatusRemoved { add { Add(sRemoved, value); } remove { Remove(sRemoved, value); } }
		private static KeyValuePair<Delegate,string>[] Snapshot(List<Sub> list) { lock (sGate) { var a = new KeyValuePair<Delegate,string>[list.Count]; for (int i = 0; i < a.Length; i++) a[i] = new KeyValuePair<Delegate,string>(list[i].Handler, list[i].Owner); return a; } }
		/// <summary>按 MOD Owner 自动退订全部状态事件；由加载失败回滚、禁用和热重载清理调用。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0; int n = 0; lock (sGate)
			{
				foreach (List<Sub> list in new List<Sub>[] { sApplied, sExpired, sRemoved })
					for (int i = list.Count - 1; i >= 0; i--) if (string.Equals(list[i].Owner, theOwnerId, StringComparison.OrdinalIgnoreCase)) { list.RemoveAt(i); n++; }
			}
			return n;
		}
		internal static void RaiseApplied(object theEntity, string theStatusId, int theStacks, object theSource)
		{
			var list = Snapshot(sApplied); if (list.Length == 0) return;
			for (int i = 0; i < list.Length; i++) { try { using (ModContext.Activate(new ModOwner(list[i].Value, list[i].Value, null))) ((Action<object, string, int, object>)list[i].Key)(theEntity, theStatusId, theStacks, theSource); } catch (Exception ex) { ModDiagnostics.Log("StatusEvents", "StatusApplied subscriber exception: " + ex.Message); } }
		}
		internal static void RaiseExpired(object theEntity, string theStatusId)
		{
			var list = Snapshot(sExpired); if (list.Length == 0) return;
			for (int i = 0; i < list.Length; i++) { try { using (ModContext.Activate(new ModOwner(list[i].Value, list[i].Value, null))) ((Action<object, string>)list[i].Key)(theEntity, theStatusId); } catch (Exception ex) { ModDiagnostics.Log("StatusEvents", "StatusExpired subscriber exception: " + ex.Message); } }
		}
		internal static void RaiseRemoved(object theEntity, string theStatusId)
		{
			var list = Snapshot(sRemoved); if (list.Length == 0) return;
			for (int i = 0; i < list.Length; i++) { try { using (ModContext.Activate(new ModOwner(list[i].Value, list[i].Value, null))) ((Action<object, string>)list[i].Key)(theEntity, theStatusId); } catch (Exception ex) { ModDiagnostics.Log("StatusEvents", "StatusRemoved subscriber exception: " + ex.Message); } }
		}
	}
}
