// Deterministic SplitMix64 RNG shared by gameplay code.
// * Replaces System.Random so the stream can be seeded from the multiplayer
//   session seed and captured/restored inside board snapshots (lockstep resync).
// * Presentation-only code (particles, cut-scene visuals, UI foley, cursor
//   previews, reanimation shake) uses the isolated presentation stream below so
//   visual randomness on one peer never desyncs the logical stream of another.
using System;

internal static class RandomNumbers
{
	private static ulong sState;
	private static bool sSeeded;
	private static ulong sPresentationState;
	private static bool sPresentationSeeded;

	private static ulong MakeDefaultSeed()
	{
		ulong seed = (ulong)DateTime.UtcNow.Ticks ^ ((ulong)(uint)Environment.TickCount << 32) ^ 0x9E3779B97F4A7C15UL;
		if (seed == 0UL) seed = 0x9E3779B97F4A7C15UL;
		return seed;
	}

	private static ulong Scramble(ulong theSeed)
	{
		ulong z = theSeed + 0x9E3779B97F4A7C15UL;
		z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
		z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
		return z ^ (z >> 31);
	}

	private static ulong NextRaw(ref ulong theState)
	{
		theState += 0x9E3779B97F4A7C15UL;
		ulong z = theState;
		z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
		z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
		return z ^ (z >> 31);
	}

	private static ulong EnsureState()
	{
		if (!sSeeded)
		{
			sState = MakeDefaultSeed();
			sSeeded = true;
		}
		return sState;
	}

	private static ulong EnsurePresentationState()
	{
		if (!sPresentationSeeded)
		{
			sPresentationState = MakeDefaultSeed() ^ 0xD1B54A32D192ED03UL;
			if (sPresentationState == 0UL) sPresentationState = 0x94D049BB133111EBUL;
			sPresentationSeeded = true;
		}
		return sPresentationState;
	}

	private static double NextDouble(ref ulong theState)
	{
		return (NextRaw(ref theState) >> 11) * (1.0 / 9007199254740992.0);
	}

	private static int NextBounded(ref ulong theState, int theCeiling)
	{
		if (theCeiling < 0) throw new ArgumentOutOfRangeException("ceiling");
		if (theCeiling <= 1) return 0;
		ulong value = NextRaw(ref theState);
		return (int)(((UInt128)value * (ulong)theCeiling) >> 64);
	}

	// ================= 逻辑随机流（模拟唯一使用的流） =================
	internal static int NextNumber()
	{
		ulong state = EnsureState();
		int value = (int)(NextRaw(ref state) >> 33);
		sState = state;
		return value;
	}

	internal static int NextNumber(int ceiling)
	{
		ulong state = EnsureState();
		int value = NextBounded(ref state, ceiling);
		sState = state;
		return value;
	}

	internal static float NextNumber(float ceiling)
	{
		ulong state = EnsureState();
		float value = (float)NextDouble(ref state) * ceiling;
		sState = state;
		return value;
	}

	internal static void Seed()
	{
		sState = MakeDefaultSeed();
		sSeeded = true;
	}

	internal static void Seed(int seed)
	{
		Seed((long)seed);
	}

	internal static void Seed(long seed)
	{
		ulong scrambled = Scramble((ulong)seed);
		sState = scrambled == 0UL ? 0x9E3779B97F4A7C15UL : scrambled;
		sSeeded = true;
	}

	/// <summary>捕获当前逻辑随机流内部状态（用于棋盘快照/锁步恢复）。</summary>
	internal static long CaptureState()
	{
		return (long)EnsureState();
	}

	/// <summary>恢复逻辑随机流内部状态；与 CaptureState 成对使用。</summary>
	internal static void RestoreState(long theState)
	{
		ulong state = (ulong)theState;
		if (state == 0UL) state = 0x9E3779B97F4A7C15UL;
		sState = state;
		sSeeded = true;
	}

	// ================= 呈现随机流（粒子/过场/UI 音效等纯表现，不影响模拟） =================
	internal static int NextPresentationNumber()
	{
		ulong state = EnsurePresentationState();
		int value = (int)(NextRaw(ref state) >> 33);
		sPresentationState = state;
		return value;
	}

	internal static int NextPresentationNumber(int ceiling)
	{
		ulong state = EnsurePresentationState();
		int value = NextBounded(ref state, ceiling);
		sPresentationState = state;
		return value;
	}

	internal static float NextPresentationNumber(float ceiling)
	{
		ulong state = EnsurePresentationState();
		float value = (float)NextDouble(ref state) * ceiling;
		sPresentationState = state;
		return value;
	}

	internal static float NextPresentationRangeFloat(float theMin, float theMax)
	{
		return theMin + NextPresentationNumber(theMax - theMin);
	}

	internal static int NextPresentationRangeInt(int theMin, int theMax)
	{
		return theMin + NextPresentationNumber(theMax - theMin + 1);
	}
}
