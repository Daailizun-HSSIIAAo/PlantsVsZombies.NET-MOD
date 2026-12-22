using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>引擎代持的委托槽：记录每次订阅的真实 MOD Owner，支持卸载/热重载自动退订与线程安全快照派发。</summary>
	internal sealed class ModOwnedEvent<T> where T : class
	{
		private sealed class Slot { public T Handler; public string Owner; }
		private readonly object mGate = new object();
		private readonly List<Slot> mSlots = new List<Slot>();
		public void Add(T handler, string owner) { if (handler == null) return; lock (mGate) mSlots.Add(new Slot { Handler = handler, Owner = owner ?? "unknown" }); }
		public void Remove(T handler) { if (handler == null) return; lock (mGate) for (int i = mSlots.Count - 1; i >= 0; i--) if (object.Equals(mSlots[i].Handler, handler)) { mSlots.RemoveAt(i); break; } }
		public T[] Snapshot() { lock (mGate) { T[] r = new T[mSlots.Count]; for (int i = 0; i < r.Length; i++) r[i] = mSlots[i].Handler; return r; } }
		public KeyValuePair<T, string>[] SnapshotOwned() { lock (mGate) { KeyValuePair<T, string>[] r = new KeyValuePair<T, string>[mSlots.Count]; for (int i = 0; i < r.Length; i++) r[i] = new KeyValuePair<T, string>(mSlots[i].Handler, mSlots[i].Owner); return r; } }
		public int RemoveByOwner(string owner) { if (string.IsNullOrEmpty(owner)) return 0; int n = 0; lock (mGate) for (int i = mSlots.Count - 1; i >= 0; i--) if (string.Equals(mSlots[i].Owner, owner, StringComparison.OrdinalIgnoreCase)) { mSlots.RemoveAt(i); n++; } return n; }
		public static string CallerOwner() { ModOwner o = ModContext.Current ?? ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()); return o != null && !string.IsNullOrEmpty(o.Id) ? o.Id : "unknown"; }
	}
}
