using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	/// <summary>引擎代持的进程级可写策略：按 MOD Owner 记录各自最后写入的值，并以全局最后写入者的值生效；卸载/热重载时自动移除该 Owner 的写入并按剩余 Owner 重算。</summary>
	public static class ModOwnedRuntimeSettings
	{
		private sealed class Slot { public bool Bool; public int Int; public long Order; }
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Slot> sPause = new Dictionary<string, Slot>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Slot> sSpeed = new Dictionary<string, Slot>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Slot> sSlots = new Dictionary<string, Slot>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Slot> sSunCap = new Dictionary<string, Slot>(StringComparer.OrdinalIgnoreCase);
		private static long sOrder;
		private const int VanillaSunCap = 9990;
		private static volatile int sSunCapEffective = VanillaSunCap;
		// caller 必须是真正对外 API 所在方法捕获的调用方程序集；不能在本类里 GetCallingAssembly（那只会得到 LAWN，导致全部记到 unknown）。
		private static string Caller(Assembly caller) { try { ModOwner active = ModContext.Current; if (active != null && !string.IsNullOrEmpty(active.Id)) return active.Id; ModOwner o = ModContext.ResolveOwner(caller ?? Assembly.GetCallingAssembly()); if (o != null && !string.IsNullOrEmpty(o.Id)) return o.Id; } catch { } return "unknown"; }
		internal static bool SetPause(bool v, Assembly caller) { string o = Caller(caller); lock (sLock) { sPause[o] = new Slot { Bool = v, Order = ++sOrder }; return Recompute(sPause, false); } }
		internal static int SetSpeed(int v, Assembly caller) { string o = Caller(caller); lock (sLock) { sSpeed[o] = new Slot { Int = v, Order = ++sOrder }; return Recompute(sSpeed, 1); } }
		internal static int SetExtraSlots(int v, Assembly caller) { string o = Caller(caller); lock (sLock) { sSlots[o] = new Slot { Int = v, Order = ++sOrder }; return Recompute(sSlots, 0); } }
		internal static int SetSunCap(int v, Assembly caller) { if (v < 0) v = 0; string o = Caller(caller); lock (sLock) { sSunCap[o] = new Slot { Int = v, Order = ++sOrder }; sSunCapEffective = Recompute(sSunCap, VanillaSunCap); } return sSunCapEffective; }
		internal static int EffectiveSunCap { get { return sSunCapEffective; } }
		private static bool Recompute(Dictionary<string, Slot> map, bool fallback) { Slot best = null; foreach (Slot x in map.Values) if (best == null || x.Order > best.Order) best = x; return best != null ? best.Bool : fallback; }
		private static int Recompute(Dictionary<string, Slot> map, int fallback) { Slot best = null; foreach (Slot x in map.Values) if (best == null || x.Order > best.Order) best = x; return best != null ? best.Int : fallback; }
		public static int UnregisterByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return 0; int n = 0; lock (sLock)
			{
				if (sPause.Remove(ownerId)) { n++; ModDebugApi.RestoreOwnedPause(Recompute(sPause, false)); }
				if (sSpeed.Remove(ownerId)) { n++; ModDebugApi.RestoreOwnedSpeed(Recompute(sSpeed, 1)); }
				if (sSlots.Remove(ownerId)) { n++; ModLayoutConfig.RestoreOwnedExtraSlots(Recompute(sSlots, 0)); }
				if (sSunCap.Remove(ownerId)) { n++; sSunCapEffective = Recompute(sSunCap, VanillaSunCap); }
			}
			return n;
		}
	}
}
