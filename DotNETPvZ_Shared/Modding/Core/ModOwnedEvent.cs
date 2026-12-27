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

	internal sealed class ModOwnedEvent<T> : IModOwnedEvent where T : class
	{
		private readonly object mGate = new object();
		private readonly List<KeyValuePair<T, string>> mSlots = new List<KeyValuePair<T, string>>();

		// Published arrays are read-only. An in-flight dispatch keeps its own snapshot,
		// while a nested dispatch sees subscriptions changed by the current callback.
		private volatile KeyValuePair<T, string>[] mOwned = Array.Empty<KeyValuePair<T, string>>();
		private volatile KeyValuePair<Delegate, string>[] mDelegates = Array.Empty<KeyValuePair<Delegate, string>>();

		private void InvalidateLocked()
		{
			// Drop references immediately on unload, even if this event never fires again.
			mOwned = null;
			mDelegates = null;
		}

		public void Add(T handler, string owner)
		{
			if (handler == null) return;
			lock (mGate)
			{
				mSlots.Add(new KeyValuePair<T, string>(handler, owner ?? "unknown"));
				InvalidateLocked();
			}
		}

		public void Remove(T handler)
		{
			if (handler == null) return;
			lock (mGate)
			{
				for (int i = mSlots.Count - 1; i >= 0; i--)
				{
					if (!object.Equals(mSlots[i].Key, handler)) continue;
					mSlots.RemoveAt(i);
					InvalidateLocked();
					break;
				}
			}
		}

		public T[] Snapshot()
		{
			var slots = SnapshotOwned();
			if (slots.Length == 0) return Array.Empty<T>();
			var handlers = new T[slots.Length];
			for (int i = 0; i < slots.Length; i++) handlers[i] = slots[i].Key;
			return handlers;
		}

		public KeyValuePair<T, string>[] SnapshotOwned()
		{
			var snapshot = mOwned;
			if (snapshot != null) return snapshot;
			lock (mGate)
			{
				return mOwned ?? (mOwned = mSlots.ToArray());
			}
		}

		public KeyValuePair<Delegate, string>[] SnapshotOwnedDelegates()
		{
			var snapshot = mDelegates;
			if (snapshot != null) return snapshot;
			lock (mGate)
			{
				if (mDelegates != null) return mDelegates;
				if (mSlots.Count == 0) return mDelegates = Array.Empty<KeyValuePair<Delegate, string>>();
				snapshot = new KeyValuePair<Delegate, string>[mSlots.Count];
				int count = 0;
				for (int i = 0; i < mSlots.Count; i++)
				{
					if (mSlots[i].Key is Delegate d)
						snapshot[count++] = new KeyValuePair<Delegate, string>(d, mSlots[i].Value);
				}
				if (count != snapshot.Length) Array.Resize(ref snapshot, count);
				return mDelegates = snapshot;
			}
		}
		public int Count { get { lock (mGate) return mSlots.Count; } }
		public int RemoveByOwner(string owner)
		{
			if (string.IsNullOrEmpty(owner)) return 0;
			int n = 0;
			lock (mGate)
			{
				for (int i = mSlots.Count - 1; i >= 0; i--)
				{
					if (!string.Equals(mSlots[i].Value, owner, StringComparison.OrdinalIgnoreCase)) continue;
					mSlots.RemoveAt(i);
					n++;
				}
				if (n > 0) InvalidateLocked();
			}
			return n;
		}
		public int RemoveByAssembly(System.Reflection.Assembly assembly)
		{
			if (assembly == null) return 0;
			int n = 0;
			lock (mGate)
			{
				for (int i = mSlots.Count - 1; i >= 0; i--)
				{
					Delegate d = mSlots[i].Key as Delegate;
					if (d == null || d.Method == null) continue;
					Type declaring = d.Method.DeclaringType;
					if (declaring != null && declaring.Assembly == assembly)
					{
						mSlots.RemoveAt(i);
						n++;
					}
				}
				if (n > 0) InvalidateLocked();
			}
			return n;
		}
		public static string CallerOwner() { return ModContext.ResolveSubscriberOwner(); }
	}
}
