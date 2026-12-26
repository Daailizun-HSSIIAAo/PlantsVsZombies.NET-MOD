using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>引擎代持的委托槽：记录每次订阅的真实 MOD Owner，支持卸载/热重载自动退订与线程安全快照派发。</summary>
	internal interface IModOwnedEvent
	{
		int RemoveByOwner(string owner);
		int RemoveByAssembly(System.Reflection.Assembly assembly);
	}

	internal sealed class ModOwnedEvent<T>  : IModOwnedEvent where T : class
	{
		private sealed class Slot { public T Handler; public string Owner; }
		private readonly object mGate = new object();
		private readonly List<Slot> mSlots = new List<Slot>();
		public void Add(T handler, string owner) { if (handler == null) return; lock (mGate) mSlots.Add(new Slot { Handler = handler, Owner = owner ?? "unknown" }); }
		public void Remove(T handler) { if (handler == null) return; lock (mGate) for (int i = mSlots.Count - 1; i >= 0; i--) if (object.Equals(mSlots[i].Handler, handler)) { mSlots.RemoveAt(i); break; } }
		public T[] Snapshot() { lock (mGate) { T[] r = new T[mSlots.Count]; for (int i = 0; i < r.Length; i++) r[i] = mSlots[i].Handler; return r; } }
		public KeyValuePair<T, string>[] SnapshotOwned() { lock (mGate) { KeyValuePair<T, string>[] r = new KeyValuePair<T, string>[mSlots.Count]; for (int i = 0; i < r.Length; i++) r[i] = new KeyValuePair<T, string>(mSlots[i].Handler, mSlots[i].Owner); return r; } }
		public KeyValuePair<Delegate, string>[] SnapshotOwnedDelegates()
		{
			lock (mGate)
			{
				List<KeyValuePair<Delegate, string>> r = new List<KeyValuePair<Delegate, string>>(mSlots.Count);
				for (int i = 0; i < mSlots.Count; i++)
				{
					Delegate d = mSlots[i].Handler as Delegate;
					if (d != null) r.Add(new KeyValuePair<Delegate, string>(d, mSlots[i].Owner));
				}
				return r.ToArray();
			}
		}
		public int Count { get { lock (mGate) return mSlots.Count; } }
		public int RemoveByOwner(string owner) { if (string.IsNullOrEmpty(owner)) return 0; int n = 0; lock (mGate) for (int i = mSlots.Count - 1; i >= 0; i--) if (string.Equals(mSlots[i].Owner, owner, StringComparison.OrdinalIgnoreCase)) { mSlots.RemoveAt(i); n++; } return n; }
		public int RemoveByAssembly(System.Reflection.Assembly assembly)
		{
			if (assembly == null) return 0;
			int n = 0;
			lock (mGate)
			{
				for (int i = mSlots.Count - 1; i >= 0; i--)
				{
					Delegate d = mSlots[i].Handler as Delegate;
					if (d == null || d.Method == null) continue;
					Type declaring = d.Method.DeclaringType;
					if (declaring != null && declaring.Assembly == assembly) { mSlots.RemoveAt(i); n++; }
				}
			}
			return n;
		}
		public static string CallerOwner() { return ModContext.ResolveSubscriberOwner(); }
	}
}
